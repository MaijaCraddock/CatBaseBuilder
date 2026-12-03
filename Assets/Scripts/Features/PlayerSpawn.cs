using UnityEngine;

// Where the player starts: a 2x2 spaceship that crash landed in the middle of a 6x6 crater.
//
// The base goes into one of the two corners of the board that hold neither the pole nor the equator (those two sit in opposite
// corners, see PlanetAxis; one of the other two is picked at random, the other is the fallback). Within that corner the base
// is put on the land closest to the corner that satisfies:
//   - every tile of the crater is at least `clearance` tiles (15) away from any water, in every direction (exact Euclidean
//     distance, so not even a diagonal inlet comes closer),
//   - the crater is on a real landmass (one of the landmasses counted by the world rules) and on a continent, not on a
//     volcanic island or other oceanic crust.
// Being 15 tiles from the water also keeps it off the board edge, which is always ocean.
// If neither corner has such a place the map cannot host the player: Find returns false and VoronoiCellObjects discards the
// map and generates the next seed.
public class PlayerBase
{
    public RectInt crater;               // 6 x 6 tiles
    public RectInt ship;                 // 2 x 2 tiles, in the middle of the crater
    public int corner;                   // 0 = bottom left, 1 = bottom right, 2 = top left, 3 = top right
    public int continentId;
    public float clearance;              // distance in tiles from the nearest crater tile to water
    public Vector2Int Center { get { return new Vector2Int(crater.x + crater.width / 2, crater.y + crater.height / 2); } }
    public bool Contains(int x, int y) { return crater.Contains(new Vector2Int(x, y)); }
    public bool InShip(int x, int y) { return ship.Contains(new Vector2Int(x, y)); }

    public static string CornerName(int corner)
    {
        switch (corner) { case 0: return "bottom left"; case 1: return "bottom right"; case 2: return "top left"; default: return "top right"; }
    }
}

public static class PlayerSpawn
{
    public static bool Find(TileMap map, out PlayerBase result, out string report)
    {
        result = null;
        report = "";
        int res = map.Resolution, n = res * res;
        if (!map.HasMap || map.Terrain.Length != n) { report = "no tiles"; return false; }
        byte[] terrain = map.Terrain;
        int crater = Mathf.Max(2, map.craterSize), ship = Mathf.Clamp(map.shipSize, 1, crater);
        float clearance = Mathf.Max(0f, map.spawnClearanceTiles);

        // the corners that are free: not the pole's, and not the equator's (the opposite one)
        Vector2 pole = PlanetAxis.Instance != null ? PlanetAxis.Instance.Pole : Vector2.zero;
        int poleCorner = CornerOf(pole, map.WorldSize);
        int equatorCorner = 3 - poleCorner;
        int first = -1, second = -1;
        for (int c = 0; c < 4; c++)
        {
            if (c == poleCorner || c == equatorCorner) continue;
            if (first < 0) first = c; else second = c;
        }
        if (Random.value < 0.5f) { int t = first; first = second; second = t; }

        // distance to the nearest water, squared, for every tile (exact)
        float[] d2 = DistanceToWaterSquared(terrain, res);

        // landmasses worth living on: the same size rule as the world rules
        int[] landmass = map.LandmassOf;
        int landmassCount = 0, landTiles = 0;
        for (int i = 0; i < n; i++) { if (landmass[i] >= landmassCount) landmassCount = landmass[i] + 1; if (terrain[i] != (byte)TileTerrainType.Water) landTiles++; }
        var area = new int[Mathf.Max(landmassCount, 1)];
        for (int i = 0; i < n; i++) if (landmass[i] >= 0) area[landmass[i]]++;

        foreach (int corner in new[] { first, second })
        {
            PlayerBase found = Search(map, d2, landmass, area, landTiles, corner, crater, ship, clearance);
            if (found != null) { result = found; report = "player base in the " + PlayerBase.CornerName(corner) + " corner"; return true; }
        }
        report = "no place " + map.spawnClearanceTiles + " tiles from water in the " + PlayerBase.CornerName(first) + " or " + PlayerBase.CornerName(second) + " corner";
        return false;
    }

    // the best crater site for one corner, or null
    static PlayerBase Search(TileMap map, float[] d2, int[] landmass, int[] area, int landTiles, int corner, int crater, int ship, float clearance)
    {
        int res = map.Resolution;
        float world = map.WorldSize, tile = map.TileSize;
        Vector2 cornerPoint = new Vector2((corner & 1) != 0 ? world : 0f, (corner & 2) != 0 ? world : 0f);
        float need = clearance * clearance;
        float bestDist = float.MaxValue;
        int bestX = -1, bestY = -1;

        for (int y = 0; y <= res - crater; y++)
            for (int x = 0; x <= res - crater; x++)
            {
                if (d2[y * res + x] < need) continue;                                  // cheap rejection with one corner of the crater
                // every tile of the crater must keep the clearance
                bool ok = true;
                for (int yy = y; yy < y + crater && ok; yy++)
                    for (int xx = x; xx < x + crater; xx++)
                        if (d2[yy * res + xx] < need) { ok = false; break; }
                if (!ok) continue;

                int cx = x + crater / 2, cy = y + crater / 2;
                int lm = landmass[cy * res + cx];
                if (lm < 0 || area[lm] < landTiles * map.minLandmassShare) continue;   // a real landmass
                if (map.OwnerCell(cx, cy).continentId < 0) continue;                   // on a continent, not oceanic crust

                Vector2 center = new Vector2(x + crater * 0.5f, y + crater * 0.5f) * tile;
                float dist = (center - cornerPoint).sqrMagnitude;
                if (dist < bestDist) { bestDist = dist; bestX = x; bestY = y; }
            }
        if (bestX < 0) return null;

        int sx = bestX + (crater - ship) / 2, sy = bestY + (crater - ship) / 2;
        float minD2 = float.MaxValue;
        for (int yy = bestY; yy < bestY + crater; yy++)
            for (int xx = bestX; xx < bestX + crater; xx++) minD2 = Mathf.Min(minD2, d2[yy * res + xx]);
        return new PlayerBase
        {
            crater = new RectInt(bestX, bestY, crater, crater),
            ship = new RectInt(sx, sy, ship, ship),
            corner = corner,
            continentId = map.OwnerCell(bestX + crater / 2, bestY + crater / 2).continentId,
            clearance = Mathf.Sqrt(minD2)
        };
    }

    // 0 = bottom left, 1 = bottom right, 2 = top left, 3 = top right: the corner of the board nearest to p
    public static int CornerOf(Vector2 p, float world)
    {
        return (p.x > world * 0.5f ? 1 : 0) + (p.y > world * 0.5f ? 2 : 0);
    }

    // Exact squared Euclidean distance (in tiles) from every tile to the nearest water tile (Felzenszwalb and Huttenlocher).
    // Water tiles are 0. The board edge is ocean anyway, so no edge handling is needed.
    public static float[] DistanceToWaterSquared(byte[] terrain, int res)
    {
        const float Inf = 1e7f;                                                        // far above any real squared distance (< 2.2 million)
        var d = new float[res * res];
        for (int i = 0; i < d.Length; i++) d[i] = terrain[i] == (byte)TileTerrainType.Water ? 0f : Inf;
        var f = new float[res]; var g = new float[res]; var v = new int[res]; var z = new float[res + 1];
        for (int x = 0; x < res; x++)                                                  // columns
        {
            for (int y = 0; y < res; y++) f[y] = d[y * res + x];
            Transform1D(f, g, res, v, z);
            for (int y = 0; y < res; y++) d[y * res + x] = g[y];
        }
        for (int y = 0; y < res; y++)                                                  // rows
        {
            for (int x = 0; x < res; x++) f[x] = d[y * res + x];
            Transform1D(f, g, res, v, z);
            for (int x = 0; x < res; x++) d[y * res + x] = g[x];
        }
        return d;
    }

    static void Transform1D(float[] f, float[] d, int n, int[] v, float[] z)
    {
        int k = 0;
        v[0] = 0; z[0] = float.NegativeInfinity; z[1] = float.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            float s;
            while (true)
            {
                int p = v[k];
                s = ((f[q] + (float)q * q) - (f[p] + (float)p * p)) / (2f * q - 2f * p);
                if (s <= z[k] && k > 0) k--; else break;
            }
            if (s <= z[k]) { v[k] = q; z[k] = float.NegativeInfinity; z[k + 1] = float.PositiveInfinity; continue; }   // k == 0 and q is lower
            k++;
            v[k] = q; z[k] = s; z[k + 1] = float.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            float dx = q - v[k];
            d[q] = dx * dx + f[v[k]];
        }
    }
}
