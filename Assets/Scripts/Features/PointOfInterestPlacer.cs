using System.Collections.Generic;
using UnityEngine;

// Places the points of interest. The board is split into grid x grid cells (4 x 4 = sixteenths) and every cell gets exactly one
// point of interest, so they are spread over the whole map and never overlap (a footprint stays inside its own cell).
//
// The kinds come from the PointOfInterestType assets (see there for the counts). The cells are given out in this order:
//   1. the REQUIRED ones: for every continent perContinentMin of each kind, plus inOceanCount of each kind in the ocean. A cell
//      is picked at random among the cells that hold enough of that continent's land (or water), the scarcest continent first,
//      and the point is placed fully on that continent's land (or fully on water).
//   2. the OPTIONAL ones: up to perContinentMax of each kind on each continent, while cells are left.
//   3. every remaining cell gets a random kind by fillerWeight, anywhere in the cell (land or water is fine).
// A continent is the crust a region sits on (VoronoiCell.continentId). Same seed, same placement (UnityEngine.Random only).
public static class PointOfInterestPlacer
{
    const int AnyLand = -3;                 // wanted kind: land of any continent (or none)
    const int OceanRole = -2;               // role "in the ocean"
    const int MinTilesForCell = 64;         // a cell needs this many tiles of the continent (or water) to take a role

    class Role { public int type; public int continent; public bool optional; }

    public static List<PointOfInterest> Place(TileMap map, IList<PointOfInterestType> types, int grid, float fillerLandShare = 0.65f, RectInt? reserved = null)
    {
        var result = new List<PointOfInterest>();
        if (types == null || types.Count == 0 || !map.HasMap) return result;
        grid = Mathf.Max(1, grid);
        int res = map.Resolution, cellCount = grid * grid;
        byte[] terrain = map.Terrain;

        // ---- what each cell holds: water tiles, and land tiles per continent ----
        var cellOfX = new int[res]; var cellOfY = new int[res];
        for (int k = 0; k < res; k++) { cellOfX[k] = Mathf.Min(k * grid / res, grid - 1); cellOfY[k] = Mathf.Min(k * grid / res, grid - 1); }
        var water = new int[cellCount];
        var landAny = new int[cellCount];                                      // land tiles per cell, whatever the continent
        var land = new Dictionary<int, int[]>();                               // continent id -> land tiles per cell
        for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
            {
                int cell = cellOfY[y] * grid + cellOfX[x];
                if (terrain[y * res + x] == (byte)TileTerrainType.Water) { water[cell]++; continue; }
                landAny[cell]++;
                int c = map.OwnerCell(x, y).continentId;
                if (c < 0) continue;
                int[] arr;
                if (!land.TryGetValue(c, out arr)) { arr = new int[cellCount]; land[c] = arr; }
                arr[cell]++;
            }
        var continents = new List<int>(land.Keys);
        continents.Sort();
        // keep real continents only (a sliver of land that no cell can hold gets no required points)
        continents.RemoveAll(c => CellsWith(land[c], MinTilesForCell) == 0);

        // ---- the roles ----
        var roles = new List<Role>();
        foreach (int c in continents)
            for (int t = 0; t < types.Count; t++)
            {
                int lo = types[t].perContinentMin, hi = Mathf.Max(lo, types[t].perContinentMax);
                int count = Random.Range(lo, hi + 1);
                for (int k = 0; k < count; k++) roles.Add(new Role { type = t, continent = c, optional = k >= lo });
            }
        for (int t = 0; t < types.Count; t++)
            for (int k = 0; k < types[t].inOceanCount; k++) roles.Add(new Role { type = t, continent = OceanRole });

        // required first (scarcest continent first), then the optional ones
        roles.Sort((a, b) =>
        {
            if (a.optional != b.optional) return a.optional ? 1 : -1;
            int sa = Scarcity(a, land, water), sb = Scarcity(b, land, water);
            return sa != sb ? sa.CompareTo(sb) : a.type.CompareTo(b.type);
        });

        // ---- give out the cells ----
        var used = new bool[cellCount];
        var cellRole = new Role[cellCount];
        int skipped = 0;
        foreach (Role role in roles)
        {
            int[] tiles = role.continent == OceanRole ? water : land[role.continent];
            int cell = PickCell(tiles, used, MinTilesForCell);
            if (cell < 0) cell = PickCell(tiles, used, 1);
            if (cell < 0) { if (!role.optional) skipped++; continue; }
            used[cell] = true;
            cellRole[cell] = role;
        }

        // ---- place the required ones first, so they get the best spots ----
        float fillerTotal = 0f;
        for (int t = 0; t < types.Count; t++) fillerTotal += types[t].fillerWeight;
        var fillerCells = new List<int>();
        for (int cell = 0; cell < cellCount; cell++)
        {
            if (cellRole[cell] == null) { fillerCells.Add(cell); continue; }
            PointOfInterest poi = PlaceInCell(map, types[cellRole[cell].type], cellRole[cell].type, cell, grid, cellRole[cell].continent, reserved);
            if (poi != null) result.Add(poi);
        }

        // ---- the free ones (fillers): most of the cells that hold land are placed on land, and the whole set is rolled again until at
        //      least fillerLandShare of them lie mostly (half or more of the footprint) on land. They may still land at sea. ----
        List<PointOfInterest> best = null;
        float bestShare = -1f;
        for (int attempt = 0; attempt < 40; attempt++)
        {
            var trial = new List<PointOfInterest>();
            int onLand = 0;
            foreach (int cell in fillerCells)
            {
                int typeIndex = PickFiller(types, fillerTotal);
                bool wantLand = landAny[cell] >= MinTilesForCell && Random.value < 0.6f;
                PointOfInterest poi = PlaceInCell(map, types[typeIndex], typeIndex, cell, grid, wantLand ? AnyLand : int.MinValue, reserved);
                if (poi == null) continue;
                trial.Add(poi);
                if (LandFraction(map, poi) >= 0.5f) onLand++;
            }
            float share = trial.Count == 0 ? 1f : onLand / (float)trial.Count;
            if (share > bestShare) { bestShare = share; best = trial; }
            if (share >= fillerLandShare) break;
        }
        if (best != null) result.AddRange(best);
        if (bestShare >= 0f && bestShare < fillerLandShare) Debug.LogWarning("Points of interest: only " + Mathf.RoundToInt(bestShare * 100f) + "% of the free ones are on land (wanted " + Mathf.RoundToInt(fillerLandShare * 100f) + "%).");        if (skipped > 0) Debug.LogWarning("Points of interest: " + skipped + " required point(s) found no free cell.");
        return result;
    }

    static int Scarcity(Role role, Dictionary<int, int[]> land, int[] water)
    {
        return CellsWith(role.continent == OceanRole ? water : land[role.continent], MinTilesForCell);
    }

    static int CellsWith(int[] tiles, int min)
    {
        int count = 0;
        for (int i = 0; i < tiles.Length; i++) if (tiles[i] >= min) count++;
        return count;
    }

    // a random free cell, weighted by how much of the wanted tiles it holds
    static int PickCell(int[] tiles, bool[] used, int min)
    {
        long total = 0;
        for (int i = 0; i < tiles.Length; i++) if (!used[i] && tiles[i] >= min) total += tiles[i];
        if (total <= 0) return -1;
        long pick = (long)(Random.value * total);
        for (int i = 0; i < tiles.Length; i++)
        {
            if (used[i] || tiles[i] < min) continue;
            pick -= tiles[i];
            if (pick < 0) return i;
        }
        for (int i = tiles.Length - 1; i >= 0; i--) if (!used[i] && tiles[i] >= min) return i;
        return -1;
    }

    static int PickFiller(IList<PointOfInterestType> types, float total)
    {
        if (total <= 0f) return Random.Range(0, types.Count);
        float pick = Random.value * total;
        for (int t = 0; t < types.Count; t++)
        {
            pick -= types[t].fillerWeight;
            if (pick < 0f && types[t].fillerWeight > 0f) return t;
        }
        for (int t = types.Count - 1; t >= 0; t--) if (types[t].fillerWeight > 0f) return t;
        return 0;
    }

    // what a tile is for a role: the continent id for land (-1 = land with no continent), OceanRole for water
    // share of the footprint tiles that are land
    public static float LandFraction(TileMap map, PointOfInterest poi)
    {
        int land = 0;
        for (int y = poi.y; y < poi.y + poi.height; y++)
            for (int x = poi.x; x < poi.x + poi.width; x++)
                if (map.Terrain[y * map.Resolution + x] != (byte)TileTerrainType.Water) land++;
        return land / (float)(poi.width * poi.height);
    }

    static bool Overlaps(RectInt? reserved, int x, int y, Vector2Int size)
    {
        return reserved.HasValue && reserved.Value.Overlaps(new RectInt(x, y, size.x, size.y));
    }

    static bool Matches(int kind, int wanted)
    {
        return wanted == AnyLand ? kind != OceanRole : kind == wanted;
    }

    static int KindOf(TileMap map, int x, int y)
    {
        if (map.Terrain[y * map.Resolution + x] == (byte)TileTerrainType.Water) return OceanRole;
        return map.OwnerCell(x, y).continentId;
    }

    static PointOfInterest PlaceInCell(TileMap map, PointOfInterestType type, int typeIndex, int cell, int grid, int wanted, RectInt? reserved)
    {
        int res = map.Resolution;
        int gx = cell % grid, gy = cell / grid;
        int x0 = gx * res / grid, x1 = (gx + 1) * res / grid;          // [x0, x1)
        int y0 = gy * res / grid, y1 = (gy + 1) * res / grid;
        Vector2Int size = type.RollSize();
        size.x = Mathf.Clamp(size.x, 1, x1 - x0);
        size.y = Mathf.Clamp(size.y, 1, y1 - y0);
        int maxX = x1 - size.x, maxY = y1 - size.y;                    // bottom left range, footprint stays inside the cell

        int px = -1, py = -1;
        bool anywhere = wanted == int.MinValue;
        if (anywhere)
        {
            for (int attempt = 0; attempt < 60; attempt++)
            {
                px = Random.Range(x0, maxX + 1); py = Random.Range(y0, maxY + 1);
                if (!Overlaps(reserved, px, py, size)) break;
            }
        }
        else
        {
            // strict: the whole footprint on the wanted kind; then relaxed: most of it; last resort: one wanted tile
            for (int attempt = 0; attempt < 600 && px < 0; attempt++)
            {
                int x = Random.Range(x0, maxX + 1), y = Random.Range(y0, maxY + 1);
                if (Overlaps(reserved, x, y, size)) continue;
                int matching = 0;
                for (int yy = y; yy < y + size.y; yy++)
                    for (int xx = x; xx < x + size.x; xx++) if (Matches(KindOf(map, xx, yy), wanted)) matching++;
                int area = size.x * size.y;
                bool ok = attempt < 300 ? matching == area : matching * 10 >= area * 7 && Matches(KindOf(map, x + size.x / 2, y + size.y / 2), wanted);
                if (ok) { px = x; py = y; }
            }
            for (int attempt = 0; attempt < 4000 && px < 0; attempt++)
            {
                int x = Random.Range(x0, x1), y = Random.Range(y0, y1);
                int fx = Mathf.Min(x, maxX), fy = Mathf.Min(y, maxY);
                if (Matches(KindOf(map, x, y), wanted) && !Overlaps(reserved, fx, fy, size)) { px = fx; py = fy; }
            }
            if (px < 0) return null;
        }

        int cx = px + size.x / 2, cy = py + size.y / 2;
        int kind = KindOf(map, cx, cy);
        if (kind == AnyLand) kind = -1;
        return new PointOfInterest
        {
            type = type, typeIndex = typeIndex, x = px, y = py, width = size.x, height = size.y, gridCell = cell,
            inOcean = kind == OceanRole, continentId = kind >= 0 ? kind : -1
        };
    }
}
