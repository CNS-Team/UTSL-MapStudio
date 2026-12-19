using System.Drawing;
using TEdit.Terraria;

namespace ThreeWorlds;

// Plan each junction before editing any world. The six native shores can differ
// by more than a hundred tiles, even on different sides of the same world.
internal sealed class LandSeams
{
    private readonly int[] levels = new int[6];
    private readonly List<Tile[,]> bands = [];
    public int Sea => Math.Min(levels[0], levels[5]) + Math.Min(12, Math.Abs(levels[0] - levels[5]) / 2);

    public LandSeams(string[] inputs, Options options, CancellationToken ct)
    {
        int width = options.Width, height = options.Height, overlap = options.Overlap;
        for (int i = 0; i < 3; ++i)
        {
            ct.ThrowIfCancellationRequested();
            var w = WorldIO.Load(inputs[i]);
            if (w.TilesWide != width || w.TilesHigh != height)
                throw new InvalidDataException("三张接缝地图必须同尺寸。");
            levels[2 * i] = NormalWorlds.FindSea(w, options.EdgeInset);
            levels[2 * i + 1] = NormalWorlds.FindSea(w, width - 1 - options.EdgeInset);
            // One contiguous, frame-free strip per junction, in global X order.
            // This preserves real cave shapes instead of extruding one column.
            foreach (int start in i == 0 ? new[]{ 0 } : i == 1 ? new[]{ 0, width - overlap } : Array.Empty<int>())
            {
                var band = new Tile[overlap,height];
                for (int x = 0; x < overlap; x++)
                for (int y = 0; y < height; y++)
                    band[x,y] = NormalWorlds.Natural(w.Tiles[start+x,y], w);
                bands.Add(band);
            }
            w.Tiles = null!;
            WorldIO.Collect();
        }
    }

    private static bool Water(Tile t) => !t.IsActive && t.LiquidAmount > 0 && t.LiquidType == LiquidType.Water;
    private static bool Ground(Tile t) => t.IsActive && t.Type is 0 or 1 or 2 or 53 or 397 or 396 or 23 or 199;
    private static double Ease(double t) => t * t * (3 - 2 * t);

    public long Prepare(World w, int index, int overlap, FrameRelocation[] moved)
    {
        long changed = 0;
        foreach (bool east in new[] { false, true })
        {
            int side = index * 2 + (east ? 1 : 0);
            int seam = ((side + 1) / 2) % 3;
            bool ocean = seam == 0;
            int sourceSea = levels[side];
            int target = ocean ? Sea : Math.Min(levels[2 * seam - 1], levels[2 * seam]);
            int X(int d) => east ? w.TilesWide - 1 - d : d;
            int limit = Math.Min(480, w.TilesWide / 3);
            int end = overlap;
            // Trace the original waterline through small interruptions (plants, floating debris).
            for (int d = overlap; d < limit && d <= end + 4; ++d)
                if (Enumerable.Range(sourceSea - 2, 5).Any(y => Water(w.Tiles[X(d),y]))) end = d + 1;
            if (end >= limit || end < overlap + 24)
                throw new InvalidDataException($"{w.Title} 海岸长度超出安全范围 {end}，请更换种子。");
            int shore = Enumerable.Range(Math.Max(20, sourceSea - 12), 48).FirstOrDefault(y => Ground(w.Tiles[X(end),y]));
            if (shore == 0) shore = sourceSea;

            var objects = moved.Select(m => m.To).Concat(w.Chests.Select(c => new Rectangle(c.X,c.Y,2,3)))
                .Concat(w.Signs.Select(s => new Rectangle(s.X,s.Y,2,3)))
                .Concat(w.TileEntities.Select(t => new Rectangle(t.PosX,t.PosY,3,4)))
                .Concat(w.PressurePlates.Select(t => new Rectangle(t.PosX,t.PosY,1,2)))
                .Where(a => east ? a.Right >= w.TilesWide - end - 2 : a.Left <= end + 2).ToArray();
            int beach = Math.Clamp(end - Math.Max(16, shore - target + 12), overlap + 8, end - 5);
            int last = 0;
            for (int d = 0; d < end; ++d)
            {
                int x = X(d);
                int global = east ? overlap - 1 - d : d;
                if (d < overlap)
                {
                    for (int y = 0; y < w.TilesHigh; y++)
                    {
                        var shared = bands[seam][global,y];
                        if (w.Tiles[x,y].Equals(shared)) continue;
                        w.Tiles[x,y] = shared;
                        changed++;
                    }
                }
                var keep = objects.Where(a => x >= a.Left - 1 && x <= a.Right).ToArray();
                // Blend the entire old shoreline into the shared grass ridge or a closed sand beach.
                double slope = Ease(Math.Max(0, d - overlap) / (double)(end - overlap));
                double rise = 10 + 3 * Math.Sin(global * .071 + seam * 2) + 2 * Math.Sin(global * .137);
                int floor = (int)Math.Round((target - rise) * (1 - slope) + shore * slope);
                if (ocean)
                {
                    double t = Math.Clamp((d - overlap) / (double)(beach - overlap), 0, 1);
                    floor = d < beach ? target + (int)Math.Round(46 - 51 * Ease(t))
                        : target - 5 + (int)Math.Round((shore - target + 5) * Ease((double)(d - beach) / (end - beach)));
                }

                int original = d < overlap ? levels[seam == 0 ? 0 : seam + 1] : sourceSea;
                int top = Math.Min(Math.Min(original, target), floor) - 5;
                int bottom = Math.Min(w.TilesHigh - 1, Math.Max(original, target) + 160);
                for (int y = top; y < bottom; ++y)
                {
                    var t = w.Tiles[x,y];
                    if (Ground(t)) break;
                    if (t.LiquidAmount > 0 && !Water(t)) break;
                    if (keep.Any(a => y >= a.Top - 2 && y < a.Bottom)) continue;
                    if (t.IsActive || t.WireRed || t.WireBlue || t.WireGreen || t.WireYellow || t.Actuator) continue;
                    bool submerged = ocean && d < beach && y >= target;
                    Tile replacement;
                    if (y >= floor)
                    {
                        if (!Water(t) && y > Math.Max(sourceSea, target) + 5 && d >= overlap) break;
                        ushort type = ocean ? (ushort)53 : y == floor ? (ushort)2 :
                            y > floor + 20 + (int)(4 * Math.Sin(global * .17)) ? (ushort)1 : (ushort)0;
                        replacement = new Tile { IsActive = true, Type = type };
                    }
                    else if (submerged) replacement = new Tile { LiquidAmount = 255, LiquidType = LiquidType.Water };
                    else if (Water(t)) replacement = new Tile();
                    else continue;
                    if (!t.Equals(replacement)) { w.Tiles[x,y] = replacement; changed++; }
                }
                if (!ocean)
                {
                    int surface = Enumerable.Range(top, bottom - top).FirstOrDefault(y => Ground(w.Tiles[x,y]));
                    if (surface == 0 || (last != 0 && Math.Abs(last - surface) > 2)
                        || Enumerable.Range(top, surface - top).Any(y => Water(w.Tiles[x,y])))
                        throw new InvalidDataException($"{w.Title} 海岸过渡不连续 x={x}, y={surface}, 上一列={last}。");
                    last = surface;
                }
            }
        }
        return changed;
    }

    internal static void Verify(World w, int index, int inset, int sea)
    {
        foreach (bool east in new[] { false, true })
        {
            bool ocean = east ? index == 2 : index == 0;
            if (ocean)
            {
                if (NormalWorlds.FindSea(w, east ? w.TilesWide - inset - 1 : inset) != sea)
                    throw new InvalidDataException("外海高度不匹配。");
                continue;
            }
            for (int d = 0; d < inset * 2; d++)
            {
                int x = east ? w.TilesWide - 1 - d : d;
                bool dry = false;
                for (int y = 20; y < w.TilesHigh / 2; y++)
                {
                    var t = w.Tiles[x,y];
                    if (t.LiquidAmount > 0) throw new InvalidDataException($"内侧接缝仍有水面 {x},{y}");
                    if (t.IsActive && t.Type == 2) { dry = true; break; }
                }
                if (!dry) throw new InvalidDataException($"内侧接缝缺少陆地 {x}");
            }
        }
    }
}
