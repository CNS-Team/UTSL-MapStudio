using Microsoft.Xna.Framework;
using Terraria;

// Translation of this pinned engine's mfwh_nextCount, with recursion replaced
// by a reverse-pushed stack. DFS visitation/counter order and early-outs match.
// Not a generic flood-fill and not installed into any live server.
internal static class NativeFloodCount
{
    public static void Count(int startX, int startY, bool jungle, bool lavaOk)
    {
        var pending = new Stack<Point>(); pending.Push(new(startX, startY));
        while (pending.TryPop(out var p))
        {
            int x = p.X, y = p.Y;
            if (WorldGen.numTileCount >= WorldGen.maxTileCount) { pending.Clear(); break; }
            if (x <= 1 || x >= Main.maxTilesX - 1 || y <= 1 || y >= Main.maxTilesY - 1)
            { WorldGen.numTileCount = WorldGen.maxTileCount; continue; }
            if (WorldGen.CountedTiles.ContainsKey(p)) continue;
            var t = Main.tile[x, y];
            if (t.wall == 244 || (t.shimmer() && t.liquid > 0)) { WorldGen.numTileCount = WorldGen.maxTileCount; continue; }
            if (!jungle)
            {
                if (t.wall != 0) { WorldGen.numTileCount = WorldGen.maxTileCount; continue; }
                if (t.lava() && t.liquid > 0)
                {
                    WorldGen.lavaCount++;
                    if (!lavaOk) { WorldGen.numTileCount = WorldGen.maxTileCount; continue; }
                }
            }
            if (t.active())
            {
                if (t.type == 70) WorldGen.shroomCount++;
                if (t.type == 1) WorldGen.rockCount++;
                if (t.type is 147 or 161) WorldGen.iceCount++;
                if (t.type is 53 or 396 or 397) WorldGen.sandCount++;
            }
            if (WorldGen.SolidTile(x, y)) continue;
            WorldGen.CountedTiles.Add(p, true); WorldGen.numTileCount++;
            pending.Push(new(x, y + 1)); pending.Push(new(x, y - 1));
            pending.Push(new(x + 1, y)); pending.Push(new(x - 1, y));
        }
    }
}
