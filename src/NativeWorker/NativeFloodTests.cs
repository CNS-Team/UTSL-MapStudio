using System.Text.Json;
using Terraria;
using Terraria.WorldBuilding;
using ModFramework;

internal static class NativeFloodTests
{
    static void CreateTiles(int width, int height)
    {
        Main.tile = DefaultCollection<ITile>.CreateCollection(width, height, "offline-test");
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
                Main.tile[x, y] ??= OTAPI.Hooks.Tile.InvokeCreate();
    }

    public static int Run()
    {
        var results = new List<object>(); int passed = 0, failed = 0;
        void Check(string name, Func<bool> test)
        {
            try { if (!test()) throw new Exception("assertion false"); results.Add(new { name, pass = true }); passed++; }
            catch (Exception ex) { results.Add(new { name, pass = false, error = ex.ToString() }); failed++; }
        }
        Check("world_hash_distinguishes_tile_content_and_position", () =>
        {
            Main.maxTilesX = 3; Main.maxTilesY = 2;
            CreateTiles(3, 2);
            uint initial = WorldGenerator.HashWorld();
            var tile = Main.tile[2, 1];
            tile.active(true); tile.type = 1; Main.tile[2, 1] = tile;
            uint changed = WorldGenerator.HashWorld();
            Main.tile[2, 1] = Main.tile[0, 0]; Main.tile[0, 0] = tile;
            uint moved = WorldGenerator.HashWorld();
            // Reference values from the pinned native 3 x 2 fixture before installing the hook.
            return initial == 493091542u && changed == 3512990412u && moved == 493633372u && moved == WorldGenerator.HashWorld();
        });
        Check("world_hash_full_size_parallel_scan", () =>
        {
            Main.maxTilesX = 4200; Main.maxTilesY = 1200;
            CreateTiles(4200, 1200);
            uint first = WorldGenerator.HashWorld();
            return first == WorldGenerator.HashWorld();
        });
        void Reset() { WorldGen.numTileCount = WorldGen.shroomCount = WorldGen.lavaCount = WorldGen.iceCount = WorldGen.sandCount = WorldGen.rockCount = 0; WorldGen.CountedTiles.Clear(); }
        string State() => JsonSerializer.Serialize(new { WorldGen.numTileCount, WorldGen.shroomCount, WorldGen.lavaCount, WorldGen.iceCount, WorldGen.sandCount, WorldGen.rockCount,
            order = WorldGen.CountedTiles.Keys.Select(p => new { p.X, p.Y }) });
        foreach (int pattern in Enumerable.Range(0, 10)) foreach (bool jungle in new[] { false, true }) foreach (bool lava in new[] { false, true })
            Check($"native_recursive_vs_iterative_pattern{pattern}_jungle{jungle}_lava{lava}", () =>
            {
                Main.maxTilesX = 40; Main.maxTilesY = 40; CreateTiles(40, 40);
                Main.tileSolid[1] = true; Main.tileSolid[147] = true; Main.tileSolid[53] = true;
                for (int x = 0; x < 40; x++) for (int y = 0; y < 40; y++)
                {
                    var t = Main.tile[x, y]; bool solid = x < 8 || x > 23 || y < 8 || y > 23 || (x * 7 + y * 11 + pattern) % 7 == 0;
                    t.active(solid); t.type = (ushort)(new[] { 1, 70, 147, 53, 161, 396 }[(x + y + pattern) % 6]);
                    if (x == 12 && y == 13) { t.wall = (ushort)(pattern % 3 == 0 ? 244 : pattern % 3 == 1 ? 2 : 0); }
                    if (x == 14 && y == 15) { t.liquid = 123; t.lava(pattern % 2 == 0); t.shimmer(pattern % 2 != 0); }
                    Main.tile[x, y] = t;
                }
                WorldGen.maxTileCount = 200; Reset(); WorldGen.mfwh_nextCount(15, 15, jungle, lava); string old = State();
                Reset(); NativeFloodCount.Count(15, 15, jungle, lava); return old == State();
            });
        Check("100k_empty_tiles_no_recursive_stack_and_exact_limit", () =>
        {
            Main.maxTilesX = 600; Main.maxTilesY = 600; CreateTiles(600, 600);
            for (int x = 0; x < 600; x++) for (int y = 0; y < 600; y++) if (x < 10 || x > 589 || y < 10 || y > 589) { var t = Main.tile[x, y]; t.active(true); t.type = 1; Main.tile[x, y] = t; }
            WorldGen.maxTileCount = 100000; Reset(); NativeFloodCount.Count(300, 300, false, false);
            if (WorldGen.numTileCount != 100000 || WorldGen.CountedTiles.Count != 100000) throw new Exception($"num={WorldGen.numTileCount},keys={WorldGen.CountedTiles.Count},max={WorldGen.maxTileCount},borderSolid={WorldGen.SolidTile(5,5)},centerSolid={WorldGen.SolidTile(300,300)},wall={Main.tile[300,300].wall}");
            return true;
        });
        Check("world_border_earlyout_preserved", () => { Reset(); NativeFloodCount.Count(1, 30, false, false); return WorldGen.numTileCount == WorldGen.maxTileCount && WorldGen.CountedTiles.Count == 0; });
        File.WriteAllText("flood-tests.json", JsonSerializer.Serialize(new { passed, failed, results, worker = typeof(NativeFloodTests).Assembly.Location,
            networkStarted = false, scope = "actual pinned native recursive body vs iterative DFS order/counters on bounded fixtures; deep fixture iterative-only" }, new JsonSerializerOptions { WriteIndented = true }));
        return failed == 0 ? 0 : 1;
    }
}
