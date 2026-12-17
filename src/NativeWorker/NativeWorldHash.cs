using System.Numerics;
using Terraria.Utilities;
using Terraria.WorldBuilding;

// OTAPI 1.4.6.2 retains an array local in the parallel hash callback even
// though tile storage is now ICollection<ITile>. Read through its typed indexer.
// Keep the native snapshot normalization, column order and 32-bit overflow.
internal static class NativeWorldHash
{
    static uint Mix(uint state, uint value) =>
        unchecked(BitOperations.RotateLeft(state ^ value, 13) * 5 + 0xE6546B64u);

    internal static uint Compute()
    {
        var tiles = Terraria.Main.tile;
        int height = Terraria.Main.maxTilesY;
        var columns = new uint[Terraria.Main.maxTilesX];
        WorldGenerator._hashTime.Start();
        try
        {
            Parallel.For(0, columns.Length, x =>
            {
                uint hash = 0;
                for (int y = 0; y < height; y++)
                {
                    Terraria.ITile tile = tiles[x, y];
                    var snapshot = TileSnapshot.TileStruct.From(tile);
                    hash = Mix(hash, unchecked((uint)snapshot.GetHashCode()));
                }
                columns[x] = hash;
            });
            uint result = 0;
            foreach (uint column in columns) result = Mix(result, column);
            return result;
        }
        finally { WorldGenerator._hashTime.Stop(); }
    }
}