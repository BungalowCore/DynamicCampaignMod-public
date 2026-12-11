using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework P7, package B) A wrong peak warning names a neighbouring sea region) The sectors whose sea touches a sector's sea (a sea pixel
    // beside a sea pixel of the other, 4 neighbours), in index order; made once per map on first use (one pass over the raster), never per step.
    // Kept apart from SectorMap.cs, whose source is hashed into every sectors.bin bake (SectorMap.ToolHashOf).
    internal static class SectorNeighbours
    {
        private static readonly ConditionalWeakTable<SectorMap, int[][]> Cache = new ConditionalWeakTable<SectorMap, int[][]>();

        public static IReadOnlyList<int> Neighbours(this SectorMap map, int index)
        {
            if (map == null || index < 0 || index >= map.SectorIds.Length)
                return Array.Empty<int>();
            return Cache.GetValue(map, Build)[index];
        }

        private static int[][] Build(SectorMap map)
        {
            int n = map.SectorIds.Length;
            var touch = new bool[n, n];
            void Touch(int a, byte there)
            {
                int b = SectorMap.SectorOf(there);
                if (SectorMap.IsSea(there) && b != a && a >= 0 && b >= 0 && a < n && b < n)
                    touch[a, b] = touch[b, a] = true;
            }
            for (int row = 0; row < map.Rows; row++)
                for (int col = 0; col < map.Cols; col++)
                {
                    byte here = map.Raster[row * map.Cols + col];
                    if (!SectorMap.IsSea(here))
                        continue;
                    int a = SectorMap.SectorOf(here);
                    Touch(a, map.At(row, col + 1));
                    Touch(a, map.At(row + 1, col));
                }
            var made = new int[n][];
            for (int a = 0; a < n; a++)
                made[a] = Enumerable.Range(0, n).Where(b => touch[a, b]).ToArray();
            return made;
        }
    }
}
