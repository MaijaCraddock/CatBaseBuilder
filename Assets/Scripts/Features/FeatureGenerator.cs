using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using Random = UnityEngine.Random;

// Fills the feature layer of the tile map: resources (trees, minerals) from the ResourceTable, then the points of interest on
// top of them. It runs after TileTerrain, reads the terrain and elevation and never changes them, so every world rule
// (70% land, landmasses, ocean ring) is untouched.
//
// Feature ids: 0 = nothing, 1..120 = the ResourceTable entries (index + 1), TileMap.PoiFeatureBase (128) + n = the n-th
// point of interest type. FeatureAmount holds the amount of a resource tile (0 for a point of interest).
public static class FeatureGenerator
{
    // a stable pseudo random number in 0..1 for a tile and a resource (no shared state, so it is safe inside the parallel loop)
    static float Hash01(int x, int y, int d, uint salt)
    {
        uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)d * 2147483647u + salt;
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0xFFFFFFu) / 16777216f;
    }

    public static void Generate(TileMap map)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int res = map.Resolution, n = res * res;
        map.EnsureFeatureArrays(n);
        System.Array.Clear(map.Feature, 0, n);
        System.Array.Clear(map.FeatureAmount, 0, n);
        System.Array.Clear(map.FeatureCapacity, 0, n);
        map.PointsOfInterest.Clear();
        if (map.Terrain.Length != n) return;

        ResourceTable table = map.ActiveResourceTable;
        int defCount = Mathf.Min(table.resources.Count, ResourceTable.MaxResources);
        var offsets = new float2[defCount];
        for (int d = 0; d < defCount; d++) offsets[d] = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f));

        // biome restrictions: the names a resource lists, turned into ids of the biome table
        BiomeTable biomeTable = map.ActiveBiomeTable;
        var biomeAllowed = new bool[defCount][];
        for (int d = 0; d < defCount; d++)
        {
            List<string> names = table.resources[d].biomes;
            if (names == null || names.Count == 0) continue;                                // null = any biome
            biomeAllowed[d] = new bool[256];
            for (int b = 0; b < biomeTable.biomes.Count; b++)
                foreach (string biomeName in names)
                    if (string.Equals(biomeTable.biomes[b].name, biomeName, System.StringComparison.OrdinalIgnoreCase)) biomeAllowed[d][b] = true;
        }
        uint salt = (uint)Random.Range(0, int.MaxValue);                                    // for the tile by tile density picks
        byte[] biomeOf = map.Biome;

        // resources: every row is independent, so rows run in parallel (no random numbers are drawn inside)
        byte[] terrain = map.Terrain, feature = map.Feature;
        ushort[] amount = map.FeatureAmount, capacity = map.FeatureCapacity;
        float[] height = map.Height;
        float sea = map.SeaLevel, feetPerUnit = map.FeetPerHeightUnit, tile = map.TileSize, world = map.WorldSize;
        var defs = table.resources;
        Parallel.For(0, res, y =>
        {
            for (int x = 0; x < res; x++)
            {
                int i = y * res + x;
                byte terr = terrain[i];
                if (terr == (byte)TileTerrainType.Water) continue;
                float feet = (height[i] - sea) * feetPerUnit;
                int bit = 1 << terr;
                float2 q = new float2((x + 0.5f) * tile / world, (y + 0.5f) * tile / world);
                for (int d = 0; d < defCount; d++)
                {
                    ResourceTable.ResourceDef def = defs[d];
                    if (((int)def.terrains & bit) == 0 || feet < def.minFeet || feet > def.maxFeet) continue;
                    if (biomeAllowed[d] != null && !biomeAllowed[d][biomeOf[i]]) continue;
                    float field = 0.5f + 0.5f * noise.snoise(q * def.noiseScale + offsets[d]);
                    if (field < def.threshold) continue;
                    if (def.density < 1f && Hash01(x, y, d, salt) >= def.density) continue;     // thinned out tile by tile
                    float strength = def.threshold >= 0.999f ? 1f : Mathf.Clamp01((field - def.threshold) / (1f - def.threshold));
                    feature[i] = (byte)(d + 1);
                    amount[i] = (ushort)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(def.amountMin, def.amountMax, strength)), 0, ushort.MaxValue);
                    capacity[i] = amount[i];
                    break;
                }
            }
        });

        // the player's crash site: a crater with the ship in its middle replaces whatever resource stood there
        PlayerBase playerBase = map.PlayerBase;
        RectInt? reserved = null;
        if (playerBase != null)
        {
            for (int yy = playerBase.crater.y; yy < playerBase.crater.yMax; yy++)
                for (int xx = playerBase.crater.x; xx < playerBase.crater.xMax; xx++)
                {
                    int i = yy * res + xx;
                    feature[i] = playerBase.InShip(xx, yy) ? (byte)TileMap.ShipFeature : (byte)TileMap.CraterFeature;
                    amount[i] = 0;
                    capacity[i] = 0;
                }
            const int Margin = 4;                                    // points of interest keep this many tiles away from the crater
            reserved = new RectInt(playerBase.crater.x - Margin, playerBase.crater.y - Margin, playerBase.crater.width + 2 * Margin, playerBase.crater.height + 2 * Margin);
        }

        // points of interest, one per cell of the placement grid; they overwrite whatever resource they cover
        var types = map.ActivePointOfInterestTypes;
        map.PointsOfInterest.AddRange(PointOfInterestPlacer.Place(map, types, map.poiGridSide, map.freePoiLandShare, reserved));
        foreach (PointOfInterest poi in map.PointsOfInterest)
        {
            byte id = (byte)(TileMap.PoiFeatureBase + poi.typeIndex);
            for (int yy = poi.y; yy < poi.y + poi.height; yy++)
                for (int xx = poi.x; xx < poi.x + poi.width; xx++)
                {
                    int i = yy * res + xx;
                    feature[i] = id;
                    amount[i] = 0;
                    capacity[i] = 0;
                }
            poi.type.OnPlaced(poi);
        }

        // summary
        var counts = new int[defCount];
        for (int i = 0; i < n; i++) { int f = feature[i]; if (f >= 1 && f <= defCount) counts[f - 1]++; }
        var sb = new System.Text.StringBuilder("features:");
        for (int d = 0; d < defCount; d++) sb.Append(' ').Append(defs[d].name).Append(' ').Append(counts[d]);
        sb.Append(" | points of interest ").Append(map.PointsOfInterest.Count);
        map.FeatureSummary = sb.ToString();
        map.FeatureMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
    }
}
