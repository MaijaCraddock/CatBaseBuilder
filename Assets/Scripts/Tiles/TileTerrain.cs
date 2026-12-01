using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using Random = UnityEngine.Random;   // Unity.Mathematics has a Random too; generation must stay on the seeded UnityEngine.Random

public enum TileTerrainType : byte { Water, Grass, Wood, Mountain, Sand, Snow }

// Builds the tile values (height, temperature, precipitation, biome, terrain) on a TileMap, climate first:
//
//   1. height        the heights of nearby regions blended smoothly, plus simplex detail (ridged near mountain belts)
//   2. sea level     set on the tile grid so exactly WorldSettings.landFraction of the playable tiles (everything outside
//                    the perimeter regions) is land. Tiles deep inside a strait region and tiles of perimeter regions are
//                    always water, so the region level rules (ocean ring, continents kept apart) carry down to tiles.
//   3. landmasses    the land is flood filled; the generation is retried with new noise if fewer than 2 real landmasses exist
//   4. temperature   warm at the equator line, cold towards the pole (both from PlanetAxis), latitude warped by noise, plus
//                    a little noise and a drop with height
//   5. precipitation wet and dry latitude bands (wet at the equator, dry in the subtropics, wet at mid latitudes, dry at the
//                    pole), drier far from water, wetter uphill, modulated by noise. No wind.
//   6. biome         a classification of temperature and precipitation (Alpine on the highest land)
//   7. terrain       water / grass / wood / mountain / sand / snow from biome, height and noise
//
// The per tile work runs as Burst compiled parallel jobs. Everything is deterministic for a seed.
public static class TileTerrain
{
    public static void Generate(TileMap map)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int res = map.Resolution, n = res * res, regionCount = map.Cells.Count;
        float world = map.WorldSize, tile = map.TileSize;
        float landFraction = WorldSettings.Instance.landFraction;
        if (regionCount == 0 || map.Owner.Length != n) return;

        // ---- region data for the jobs ----
        var site = new NativeArray<float2>(regionCount, Allocator.TempJob);
        var regionHeight = new NativeArray<float>(regionCount, Allocator.TempJob);
        var regionMask = new NativeArray<float>(regionCount, Allocator.TempJob);
        var regionFlags = new NativeArray<byte>(regionCount, Allocator.TempJob);
        float reliefScale = 1e-6f;
        Tectonics tectonics = map.GetComponent<Tectonics>();
        if (tectonics != null) reliefScale = Mathf.Max(tectonics.BoundaryHeightScale, 1e-6f);
        for (int i = 0; i < regionCount; i++)
        {
            VoronoiCell c = map.Cells[i];
            site[i] = new float2(c.site.x, c.site.y);
            regionHeight[i] = c.height;
            // how much mountain building (an active belt or an old one) acts on this region; only continental crust has any
            regionMask[i] = c.isContinental ? Mathf.Max(c.fossilHeight, Mathf.Clamp01(c.tectonicHeight / reliefScale)) : 0f;
            regionFlags[i] = (byte)((c.isPerimeter ? 1 : 0) | (c.isStrait ? 2 : 0));
        }
        var owner = new NativeArray<int>(map.Owner, Allocator.TempJob);
        var bucketStart = new NativeArray<int>(map.BucketStart, Allocator.TempJob);
        var bucketItems = new NativeArray<int>(map.BucketItems, Allocator.TempJob);
        var heightNative = new NativeArray<float>(n, Allocator.TempJob);
        var naturalNative = new NativeArray<float>(n, Allocator.TempJob);
        float[] natural = new float[n];                            // the height before any strait is forced to be water
        var straitnessNative = new NativeArray<float>(n, Allocator.TempJob);
        float[] straitness = new float[n];                         // 0..1: how much of the surrounding regions are strait regions

        // tiles of perimeter regions are never part of the playable area
        var perimeter = new bool[n];
        int playableCount = 0;
        for (int i = 0; i < n; i++) { perimeter[i] = (regionFlags[map.Owner[i]] & 1) != 0; if (!perimeter[i]) playableCount++; }

        float spacing = world / Mathf.Sqrt(regionCount);

        float[] height = new float[n];
        bool[] land = new bool[n];
        float seaLevel = 0f;
        int bigMasses = 0, attempts = 0;
        float landAreaShare = 0f;
        var landmassArea = new List<int>();
        var landmassOf = new int[n];
        var queue = new int[n];

        while (true)
        {
            // new noise each attempt (a retry only happens if the landmass rule fails)
            float2 offA = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f));
            float2 offB = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f));

            var heightJob = new HeightJob
            {
                res = res, tile = tile, world = world,
                site = site, regionHeight = regionHeight, regionMask = regionMask, regionFlags = regionFlags,
                owner = owner, bucketStart = bucketStart, bucketItems = bucketItems,
                bucketsPerSide = map.BucketsPerSide, bucketSize = map.BucketSize,
                sigma = map.blendSigma * spacing,
                detailAmplitude = map.detailAmplitude, ridgeAmplitude = map.ridgeAmplitude, detailScale = map.detailScale,
                straitThreshold = map.straitThreshold,
                offA = offA, offB = offB,
                height = heightNative, naturalHeight = naturalNative, straitnessOut = straitnessNative
            };
            heightJob.Schedule(n, 4096).Complete();
            heightNative.CopyTo(height);
            naturalNative.CopyTo(natural);
            straitnessNative.CopyTo(straitness);

            // ---- sea level: the highest landFraction of the playable tiles become land (exactly, tiles are equal area) ----
            var playableHeights = new float[playableCount];
            int k = 0;
            for (int i = 0; i < n; i++) if (!perimeter[i]) playableHeights[k++] = height[i];
            System.Array.Sort(playableHeights);
            int landCount = Mathf.Clamp(Mathf.RoundToInt(landFraction * playableCount), 0, playableCount);
            int cut = playableCount - landCount;                                   // tiles below this index are water
            seaLevel = landCount == 0 ? float.MaxValue : (cut > 0 ? 0.5f * (playableHeights[cut - 1] + playableHeights[cut]) : playableHeights[0] - 1e-4f);

            int landTiles = 0;
            for (int i = 0; i < n; i++)
            {
                land[i] = !perimeter[i] && height[i] >= seaLevel;
                if (land[i]) landTiles++;
                else if (height[i] >= seaLevel) height[i] = seaLevel - 1e-3f;          // a perimeter tile above sea level is pushed under
            }
            landAreaShare = playableCount > 0 ? landTiles / (float)playableCount : 0f;

            // ---- landmasses (4 connected) ----
            for (int i = 0; i < n; i++) landmassOf[i] = -1;
            landmassArea.Clear();
            for (int start = 0; start < n; start++)
            {
                if (!land[start] || landmassOf[start] >= 0) continue;
                int id = landmassArea.Count, head = 0, tail = 0, area = 0;
                landmassOf[start] = id;
                queue[tail++] = start;
                while (head < tail)
                {
                    int t = queue[head++];
                    area++;
                    int tx = t % res, ty = t / res;
                    if (tx > 0 && land[t - 1] && landmassOf[t - 1] < 0) { landmassOf[t - 1] = id; queue[tail++] = t - 1; }
                    if (tx < res - 1 && land[t + 1] && landmassOf[t + 1] < 0) { landmassOf[t + 1] = id; queue[tail++] = t + 1; }
                    if (ty > 0 && land[t - res] && landmassOf[t - res] < 0) { landmassOf[t - res] = id; queue[tail++] = t - res; }
                    if (ty < res - 1 && land[t + res] && landmassOf[t + res] < 0) { landmassOf[t + res] = id; queue[tail++] = t + res; }
                }
                landmassArea.Add(area);
            }
            bigMasses = 0;
            foreach (int a in landmassArea) if (a >= landTiles * map.minLandmassShare) bigMasses++;

            attempts++;
            if (bigMasses >= 2 || attempts >= 8) break;
        }

        map.LandmassCount = bigMasses;
        map.GenerationAttempts = attempts;
        map.LandShare = landAreaShare;
        map.SeaLevel = seaLevel;

        // ---- water depth follows the distance from land, so it can never jump from shallow to deep between two neighbours ----
        ApplyShelfDepth(height, natural, straitness, land, perimeter, res, tile, seaLevel, map.shelfSlope, map.straitThreshold, map.straitSoftness);
        SmoothWaterDepth(height, land, res, map.waterSmoothingRadius, 2);

        // ---- mountain level: the top mountainShare of the land ----
        int landN = 0; for (int i = 0; i < n; i++) if (land[i]) landN++;
        float mountainLevel = float.MaxValue, maxHeight = seaLevel;
        if (landN > 0)
        {
            var landHeights = new float[landN];
            int k = 0;
            for (int i = 0; i < n; i++) if (land[i]) landHeights[k++] = height[i];
            System.Array.Sort(landHeights);
            maxHeight = landHeights[landN - 1];
            mountainLevel = landHeights[Mathf.Clamp(Mathf.FloorToInt(landN * (1f - map.mountainShare)), 0, landN - 1)];
        }
        float heightRange = Mathf.Max(maxHeight - seaLevel, 1e-3f);
        map.LandHeightRange = heightRange;
        map.MountainLevel = mountainLevel;

        // ---- moisture: the water mask blurred outward, so land near the sea (or a big lake) is wetter and the far interior drier.
        //      It is isotropic (no wind), and it has no straight edges the way a distance field has ----
        var moistureArray = BlurredWater(land, res, Mathf.Max(1, Mathf.RoundToInt(map.moistureReach * res)));

        // ---- a small random climate offset per region: neighbouring regions stop sharing one smooth gradient, which breaks the
        //      latitude strips into a patchwork (and gives biome borders that follow the region polygons) ----
        var regionTempOffset = new NativeArray<float>(regionCount, Allocator.TempJob);
        var regionRainOffset = new NativeArray<float>(regionCount, Allocator.TempJob);
        for (int i = 0; i < regionCount; i++)
        {
            regionTempOffset[i] = Random.Range(-1f, 1f) * map.regionTemperatureOffset;
            regionRainOffset[i] = Random.Range(-1f, 1f) * map.regionRainOffset;
        }

        // ---- climate, biome and terrain ----
        PlanetAxis axis = PlanetAxis.Instance;
        Vector2 pole = axis != null ? axis.Pole : new Vector2(world * 0.8f, world * 0.9f);
        Vector2 axisDir = axis != null ? axis.AxisDirection : Vector2.down;
        float equatorDistance = axis != null ? Mathf.Max(axis.EquatorDistance, 1e-3f) : world * 0.95f;

        var heightFinal = new NativeArray<float>(height, Allocator.TempJob);
        var waterNative = new NativeArray<byte>(n, Allocator.TempJob);
        var moistureNative = new NativeArray<float>(moistureArray, Allocator.TempJob);
        for (int i = 0; i < n; i++) waterNative[i] = (byte)(land[i] ? 0 : 1);
        var temperature = new NativeArray<float>(n, Allocator.TempJob);
        var precipitation = new NativeArray<float>(n, Allocator.TempJob);
        var biome = new NativeArray<byte>(n, Allocator.TempJob);
        var terrain = new NativeArray<byte>(n, Allocator.TempJob);

        // the biome table, flattened into arrays the job can read
        BiomeTable table = map.ActiveBiomeTable;
        int biomeTotal = Mathf.Max(table.biomes.Count, 1), ruleTotal = table.rules.Count;
        var ruleTMin = new NativeArray<float>(ruleTotal, Allocator.TempJob);
        var ruleTMax = new NativeArray<float>(ruleTotal, Allocator.TempJob);
        var ruleRMin = new NativeArray<float>(ruleTotal, Allocator.TempJob);
        var ruleRMax = new NativeArray<float>(ruleTotal, Allocator.TempJob);
        var ruleEMin = new NativeArray<float>(ruleTotal, Allocator.TempJob);
        var ruleEMax = new NativeArray<float>(ruleTotal, Allocator.TempJob);
        var ruleBiome = new NativeArray<byte>(ruleTotal, Allocator.TempJob);
        var ruleMountain = new NativeArray<byte>(ruleTotal, Allocator.TempJob);
        for (int k = 0; k < ruleTotal; k++)
        {
            BiomeTable.Rule rule = table.rules[k];
            ruleTMin[k] = rule.temperatureMin; ruleTMax[k] = rule.temperatureMax;
            ruleRMin[k] = rule.rainfallMin; ruleRMax[k] = rule.rainfallMax;
            ruleEMin[k] = rule.mountainElevationMin; ruleEMax[k] = rule.mountainElevationMax;
            ruleBiome[k] = (byte)Mathf.Clamp(rule.biome, 0, biomeTotal - 1);
            ruleMountain[k] = (byte)rule.mountain;
        }
        var biomeTerrain = new NativeArray<byte>(biomeTotal, Allocator.TempJob);
        var biomeColdTerrain = new NativeArray<byte>(biomeTotal, Allocator.TempJob);
        var biomeTreeDensity = new NativeArray<float>(biomeTotal, Allocator.TempJob);
        var biomeColdBelow = new NativeArray<float>(biomeTotal, Allocator.TempJob);
        for (int k = 0; k < table.biomes.Count; k++)
        {
            BiomeTable.BiomeDef def = table.biomes[k];
            biomeTerrain[k] = (byte)def.terrain; biomeColdTerrain[k] = (byte)def.coldTerrain;
            biomeTreeDensity[k] = def.treeDensity; biomeColdBelow[k] = def.coldBelowTemperature;
        }

        var climateJob = new ClimateJob
        {
            ruleCount = ruleTotal, fallbackBiome = Mathf.Clamp(table.fallbackBiome, 0, biomeTotal - 1),
            ruleTMin = ruleTMin, ruleTMax = ruleTMax, ruleRMin = ruleRMin, ruleRMax = ruleRMax, ruleEMin = ruleEMin, ruleEMax = ruleEMax, ruleBiome = ruleBiome, ruleMountain = ruleMountain,
            biomeTerrain = biomeTerrain, biomeColdTerrain = biomeColdTerrain, biomeTreeDensity = biomeTreeDensity, biomeColdBelow = biomeColdBelow,
            res = res, tile = tile, world = world, seaLevel = seaLevel, heightRange = heightRange, mountainLevel = mountainLevel,
            pole = new float2(pole.x, pole.y), axisDir = new float2(axisDir.x, axisDir.y), equatorDistance = equatorDistance,
            offA = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f)),
            offB = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f)),
            offC = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f)),
            offD = new float2(Random.Range(0f, 900f), Random.Range(0f, 900f)),
            latitudeWarp = map.latitudeWarp, lapseRate = map.lapseRate,
            temperatureNoise = map.temperatureNoise, temperatureNoiseScale = map.temperatureNoiseScale,
            rainNoiseWeight = map.rainNoiseWeight, coastMoistureWeight = map.coastMoistureWeight, latitudeRainBias = map.latitudeRainBias,
            rainNoiseScale = map.rainNoiseScale, orographicRain = map.orographicRain, rainContrast = map.rainContrast,
            offsetSigma = map.regionOffsetSoftness * spacing,
            bucketsPerSide = map.BucketsPerSide, bucketSize = map.BucketSize,
            site = site, owner = owner, bucketStart = bucketStart, bucketItems = bucketItems,
            regionTempOffset = regionTempOffset, regionRainOffset = regionRainOffset,
            height = heightFinal, water = waterNative, moisture = moistureNative,
            temperature = temperature, precipitation = precipitation, biome = biome, terrain = terrain
        };
        climateJob.Schedule(n, 4096).Complete();

        map.EnsureTileArrays(n);
        System.Array.Copy(height, map.Height, n);
        temperature.CopyTo(map.Temperature);
        precipitation.CopyTo(map.Precipitation);
        biome.CopyTo(map.Biome);
        terrain.CopyTo(map.Terrain);
        map.SetLandmassLabels(landmassOf);

        // ---- summary ----
        var terrainCount = new int[6];
        var biomeCount = new int[biomeTotal];
        for (int i = 0; i < n; i++) { terrainCount[map.Terrain[i]]++; biomeCount[map.Biome[i]]++; }
        map.TerrainCounts = terrainCount;
        map.BiomeCounts = biomeCount;

        site.Dispose(); regionHeight.Dispose(); regionMask.Dispose(); regionFlags.Dispose(); owner.Dispose();
        bucketStart.Dispose(); bucketItems.Dispose(); heightNative.Dispose(); naturalNative.Dispose(); straitnessNative.Dispose(); heightFinal.Dispose(); waterNative.Dispose();
        moistureNative.Dispose(); regionTempOffset.Dispose(); regionRainOffset.Dispose();
        ruleTMin.Dispose(); ruleTMax.Dispose(); ruleRMin.Dispose(); ruleRMax.Dispose(); ruleEMin.Dispose(); ruleEMax.Dispose(); ruleBiome.Dispose(); ruleMountain.Dispose();
        biomeTerrain.Dispose(); biomeColdTerrain.Dispose(); biomeTreeDensity.Dispose(); biomeColdBelow.Dispose();
        temperature.Dispose(); precipitation.Dispose(); biome.Dispose(); terrain.Dispose();

        float landTilesShare = landN / (float)n;
        map.TerrainMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
        map.TerrainSummary = $"tiles: land {landAreaShare * 100f:F1}% of playable | landmasses {bigMasses}"
            + $" | wood {terrainCount[(int)TileTerrainType.Wood] * 100f / n:F0}% grass {terrainCount[(int)TileTerrainType.Grass] * 100f / n:F0}% mountain {terrainCount[(int)TileTerrainType.Mountain] * 100f / n:F0}%"
            + (attempts > 1 ? $" | noise retried x{attempts - 1}" : "");
    }

    // Water is only as deep as its distance from the nearest land allows: depth <= shelfSlope * distance (world units). The
    // natural heights stay where they are shallower than that. The limit is continuous, so the depth ramps up from the coast
    // and narrow channels (a strait, a gulf) come out shallow while open ocean far from any land is as deep as it was. This
    // removes the jumps the forced strait water used to make next to the deepest basins. Land is untouched, so the land
    // share, the coastline and the landmasses do not change.
    static void ApplyShelfDepth(float[] height, float[] natural, float[] straitness, bool[] land, bool[] perimeter, int res, float tileSize,
        float seaLevel, float shelfSlope, float straitThreshold, float straitSoftness)
    {
        float[] distance = DistanceToLand(land, res);
        float perTile = shelfSlope * tileSize;
        const float perimeterBand = 0.06f;                         // how far below sea level a perimeter tile starts to be pulled to the shelf depth
        for (int i = 0; i < height.Length; i++)
        {
            if (land[i]) continue;
            float limit = seaLevel - perTile * distance[i];         // the deepest this tile is allowed to be

            // The depth comes from the natural height, never from the value that was forced to decide land and water.
            float baseHeight = Mathf.Max(natural[i], limit);        // natural depth, but never deeper than the shelf allows

            // Where water was forced (a strait, or a perimeter tile that would have been land) the depth must be the shelf depth.
            // The weight w rises smoothly from 0 (the natural depth) to 1 (the shelf depth) as the tile gets closer to the forced
            // zone, so the forced water and the natural water around it meet without a step.
            float w = Smooth(straitThreshold - straitSoftness, straitThreshold, straitness[i]);
            if (perimeter[i]) w = Mathf.Max(w, Smooth(seaLevel - perimeterBand, seaLevel, natural[i]));
            if (height[i] < -5f) w = 1f;
            height[i] = Mathf.Lerp(baseHeight, limit, w);
        }
    }

    // A light blur of the water depth only: each water tile becomes the average of the water tiles around it. Land is neither read
    // nor changed, so the coastline, the land share and the landmasses stay exactly as they were (water stays below sea level,
    // being an average of water). It removes the small steps that remain where the natural terrain is steep.
    static void SmoothWaterDepth(float[] height, bool[] land, int res, int radius, int passes)
    {
        if (radius <= 0) return;
        int n = res * res;
        var sum = new float[n];
        var weight = new float[n];
        for (int pass = 0; pass < passes; pass++)
        {
            for (int i = 0; i < n; i++) { if (land[i]) { sum[i] = 0f; weight[i] = 0f; } else { sum[i] = height[i]; weight[i] = 1f; } }
            BoxBlur(sum, res, radius);
            BoxBlur(weight, res, radius);
            for (int i = 0; i < n; i++) if (!land[i] && weight[i] > 1e-4f) height[i] = sum[i] / weight[i];
        }
    }

    // box blur in place, horizontal then vertical, with a window clamped at the edges
    static void BoxBlur(float[] a, int res, int radius)
    {
        var tmp = new float[a.Length];
        var prefix = new float[res + 1];
        for (int y = 0; y < res; y++)
        {
            int row = y * res;
            prefix[0] = 0f;
            for (int x = 0; x < res; x++) prefix[x + 1] = prefix[x] + a[row + x];
            for (int x = 0; x < res; x++)
            {
                int lo = Mathf.Max(x - radius, 0), hi = Mathf.Min(x + radius, res - 1);
                tmp[row + x] = (prefix[hi + 1] - prefix[lo]) / (hi - lo + 1);
            }
        }
        for (int x = 0; x < res; x++)
        {
            prefix[0] = 0f;
            for (int y = 0; y < res; y++) prefix[y + 1] = prefix[y] + tmp[y * res + x];
            for (int y = 0; y < res; y++)
            {
                int lo = Mathf.Max(y - radius, 0), hi = Mathf.Min(y + radius, res - 1);
                a[y * res + x] = (prefix[hi + 1] - prefix[lo]) / (hi - lo + 1);
            }
        }
    }

    static float Smooth(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / Mathf.Max(b - a, 1e-5f));
        return t * t * (3f - 2f * t);
    }

    // distance in tiles from each tile to the nearest land tile (0 on land): a two pass 3-4 chamfer
    static float[] DistanceToLand(bool[] land, int res)
    {
        int n = res * res;
        var d = new int[n];
        const int far = int.MaxValue / 2;
        for (int i = 0; i < n; i++) d[i] = land[i] ? 0 : far;
        for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
            {
                int i = y * res + x, best = d[i];
                if (best == 0) continue;
                if (x > 0) best = Mathf.Min(best, d[i - 1] + 3);
                if (y > 0)
                {
                    best = Mathf.Min(best, d[i - res] + 3);
                    if (x > 0) best = Mathf.Min(best, d[i - res - 1] + 4);
                    if (x < res - 1) best = Mathf.Min(best, d[i - res + 1] + 4);
                }
                d[i] = best;
            }
        for (int y = res - 1; y >= 0; y--)
            for (int x = res - 1; x >= 0; x--)
            {
                int i = y * res + x, best = d[i];
                if (best == 0) continue;
                if (x < res - 1) best = Mathf.Min(best, d[i + 1] + 3);
                if (y < res - 1)
                {
                    best = Mathf.Min(best, d[i + res] + 3);
                    if (x < res - 1) best = Mathf.Min(best, d[i + res + 1] + 4);
                    if (x > 0) best = Mathf.Min(best, d[i + res - 1] + 4);
                }
                d[i] = best;
            }
        var result = new float[n];
        for (int i = 0; i < n; i++) result[i] = d[i] >= far ? res : d[i] / 3f;
        return result;
    }

    // 1 on water, 0 on land, blurred outward with three box passes (about a Gaussian of radius `radius` tiles). The result is
    // how much water is nearby, 0..1, with no straight edges and no wind direction.
    static float[] BlurredWater(bool[] land, int res, int radius)
    {
        int n = res * res;
        var a = new float[n];
        var b = new float[n];
        for (int i = 0; i < n; i++) a[i] = land[i] ? 0f : 1f;
        var prefix = new float[res + 1];
        for (int pass = 0; pass < 3; pass++)
        {
            // horizontal: a -> b
            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                prefix[0] = 0f;
                for (int x = 0; x < res; x++) prefix[x + 1] = prefix[x] + a[row + x];
                for (int x = 0; x < res; x++)
                {
                    int lo = Mathf.Max(x - radius, 0), hi = Mathf.Min(x + radius, res - 1);
                    b[row + x] = (prefix[hi + 1] - prefix[lo]) / (hi - lo + 1);
                }
            }
            // vertical: b -> a
            for (int x = 0; x < res; x++)
            {
                prefix[0] = 0f;
                for (int y = 0; y < res; y++) prefix[y + 1] = prefix[y] + b[y * res + x];
                for (int y = 0; y < res; y++)
                {
                    int lo = Mathf.Max(y - radius, 0), hi = Mathf.Min(y + radius, res - 1);
                    a[y * res + x] = (prefix[hi + 1] - prefix[lo]) / (hi - lo + 1);
                }
            }
        }
        return a;
    }

    // ---- noise helpers (Burst compatible) ----

    // fractal simplex noise in [-1, 1]
    public static float Fbm(float2 p, int octaves)
    {
        float sum = 0f, amp = 1f, total = 0f;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * noise.snoise(p);
            total += amp;
            amp *= 0.5f;
            p *= 2f;
        }
        return sum / total;
    }

    // ridged fractal noise in [0, 1]: sharp crests where the simplex noise crosses zero
    public static float Ridged(float2 p, int octaves)
    {
        float sum = 0f, amp = 1f, total = 0f;
        for (int o = 0; o < octaves; o++)
        {
            float r = 1f - math.abs(noise.snoise(p));
            sum += amp * r * r;
            total += amp;
            amp *= 0.5f;
            p *= 2f;
        }
        return sum / total;
    }

    [BurstCompile(CompileSynchronously = true)]
    struct HeightJob : IJobParallelFor
    {
        public int res, bucketsPerSide;
        public float tile, world, bucketSize, sigma, detailAmplitude, ridgeAmplitude, detailScale, straitThreshold;
        public float2 offA, offB;
        [ReadOnly] public NativeArray<float2> site;
        [ReadOnly] public NativeArray<float> regionHeight, regionMask;
        [ReadOnly] public NativeArray<byte> regionFlags;
        [ReadOnly] public NativeArray<int> owner, bucketStart, bucketItems;
        [WriteOnly] public NativeArray<float> height, naturalHeight, straitnessOut;

        public void Execute(int i)
        {
            int x = i % res, y = i / res;
            float2 p = new float2((x + 0.5f) * tile, (y + 0.5f) * tile);
            int bx = math.clamp((int)(p.x / bucketSize), 0, bucketsPerSide - 1);
            int by = math.clamp((int)(p.y / bucketSize), 0, bucketsPerSide - 1);

            // smooth blend of the nearby regions' values (Gaussian weights), and the two nearest distances
            float inv = 1f / (2f * sigma * sigma);
            float wSum = 0f, hSum = 0f, mSum = 0f, straitSum = 0f;
            for (int yy = math.max(by - 2, 0); yy <= math.min(by + 2, bucketsPerSide - 1); yy++)
                for (int xx = math.max(bx - 2, 0); xx <= math.min(bx + 2, bucketsPerSide - 1); xx++)
                {
                    int b = yy * bucketsPerSide + xx;
                    for (int k = bucketStart[b]; k < bucketStart[b + 1]; k++)
                    {
                        int j = bucketItems[k];
                        float2 dv = site[j] - p;
                        float dsq = math.dot(dv, dv);
                        float w = math.exp(-dsq * inv);
                        wSum += w; hSum += w * regionHeight[j]; mSum += w * regionMask[j];
                        if ((regionFlags[j] & 2) != 0) straitSum += w;
                    }
                }
            int own = owner[i];
            float h = wSum > 1e-9f ? hSum / wSum : regionHeight[own];
            float mask = wSum > 1e-9f ? mSum / wSum : regionMask[own];

            // tile scale detail: hills everywhere, sharp ridges where mountains are being (or were) built
            float2 q = p / world;
            h += detailAmplitude * Fbm(q * detailScale + offA, 4);
            h += ridgeAmplitude * mask * (Ridged(q * detailScale * 0.6f + offB, 4) - 0.35f);

            // Wherever the surrounding regions are mostly strait regions the tile is always water. The strait weight is blended
            // like the height, so it is continuous along a whole chain of strait regions (including across the border between
            // two of them), and two continents can never be joined by a thin land bridge across a channel.
            float straitness = wSum > 1e-9f ? straitSum / wSum : ((regionFlags[own] & 2) != 0 ? 1f : 0f);
            // The natural height is kept (the water depth is computed from it later, see ApplyShelfDepth); the height used to
            // decide land and water is the lowest value there is wherever the tile is forced to be water.
            naturalHeight[i] = h;
            straitnessOut[i] = straitness;
            if (straitness > straitThreshold) h = -10f;
            height[i] = h;
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    struct ClimateJob : IJobParallelFor
    {
        public int res, bucketsPerSide;
        public float tile, world, seaLevel, heightRange, mountainLevel, equatorDistance, bucketSize, offsetSigma;
        public float2 pole, axisDir, offA, offB, offC, offD;
        public float latitudeWarp, lapseRate, temperatureNoise, temperatureNoiseScale;
        public float rainNoiseWeight, coastMoistureWeight, latitudeRainBias, rainNoiseScale, orographicRain, rainContrast;
        [ReadOnly] public NativeArray<float> height, moisture, regionTempOffset, regionRainOffset;
        [ReadOnly] public NativeArray<byte> water;
        [ReadOnly] public NativeArray<float2> site;
        [ReadOnly] public NativeArray<int> owner, bucketStart, bucketItems;
        [WriteOnly] public NativeArray<float> temperature, precipitation;
        [WriteOnly] public NativeArray<byte> biome, terrain;

        // the biome table, flattened: the rules (tried in order, the first that fits wins) and what each biome looks like
        public int ruleCount, fallbackBiome;
        [ReadOnly] public NativeArray<float> ruleTMin, ruleTMax, ruleRMin, ruleRMax, ruleEMin, ruleEMax, biomeTreeDensity, biomeColdBelow;
        [ReadOnly] public NativeArray<byte> ruleBiome, ruleMountain, biomeTerrain, biomeColdTerrain;

        public void Execute(int i)
        {
            int x = i % res, y = i / res;
            float2 p = new float2((x + 0.5f) * tile, (y + 0.5f) * tile);
            float2 q = p / world;
            bool isWater = water[i] != 0;
            float h = height[i];
            float above = isWater ? 0f : math.clamp((h - seaLevel) / heightRange, 0f, 1f);   // 0 at the coast .. 1 at the highest peak
            // only highlands change the climate: the lowest fifth of the height range counts as flat, so the coast, water and
            // lowlands share one climate and no ribbon shows up along a shore or a strait
            float highland = math.clamp((above - 0.2f) / 0.8f, 0f, 1f);

            // this tile's regional climate offset: the owner's, or (offsetSigma > 0) a Gaussian blend over the regions around it
            float tOff, rOff;
            if (offsetSigma < 1e-4f)
            {
                tOff = regionTempOffset[owner[i]];
                rOff = regionRainOffset[owner[i]];
            }
            else
            {
                int bx = math.clamp((int)(p.x / bucketSize), 0, bucketsPerSide - 1);
                int by = math.clamp((int)(p.y / bucketSize), 0, bucketsPerSide - 1);
                float inv = 1f / (2f * offsetSigma * offsetSigma);
                float wSum = 0f, tSum = 0f, rSum = 0f;
                for (int yy = math.max(by - 2, 0); yy <= math.min(by + 2, bucketsPerSide - 1); yy++)
                    for (int xx = math.max(bx - 2, 0); xx <= math.min(bx + 2, bucketsPerSide - 1); xx++)
                    {
                        int bk = yy * bucketsPerSide + xx;
                        for (int k = bucketStart[bk]; k < bucketStart[bk + 1]; k++)
                        {
                            int j = bucketItems[k];
                            float2 dv = site[j] - p;
                            float w = math.exp(-math.dot(dv, dv) * inv);
                            wSum += w; tSum += w * regionTempOffset[j]; rSum += w * regionRainOffset[j];
                        }
                    }
                tOff = wSum > 1e-9f ? tSum / wSum : regionTempOffset[owner[i]];
                rOff = wSum > 1e-9f ? rSum / wSum : regionRainOffset[owner[i]];
            }

            // latitude: 0 on the equator line, 1 at the pole. The position is warped first (two scales of noise), so the
            // isotherms meander instead of running as straight strips.
            float2 warpVec = new float2(Fbm(q * 2f + offA, 3), Fbm(q * 2f + offB, 3));
            float2 warped = p + latitudeWarp * world * warpVec;
            float s = math.dot(warped - pole, axisDir);                       // distance along the axis from the pole
            float lat = math.abs(s - equatorDistance) / equatorDistance;
            float latClamped = math.min(lat, 1f);
            float latitudeFactor = math.cos(latClamped * 1.5707964f);         // 1 at the equator .. 0 at the pole

            // temperature (0 cold .. 1 hot): the latitude gradient is only a bias, an independent noise field pulls against it
            float t = latitudeFactor;
            t += temperatureNoise * Fbm(q * temperatureNoiseScale + offC, 5);
            t -= lapseRate * highland;
            t += tOff;
            t = math.clamp(t, 0f, 1f);

            // precipitation (0 dry .. 1 wet): an independent moisture field, moisture carried inland from the water, and only a
            // weak latitude bias, plus extra rain on high ground. Cold air holds less moisture.
            float baseNoise = 0.5f + 0.5f * Fbm(q * rainNoiseScale + offD, 5);
            float r = rainNoiseWeight * baseNoise + coastMoistureWeight * moisture[i] + latitudeRainBias * latitudeFactor;
            r += orographicRain * highland;
            r *= 0.55f + 0.45f * t;
            r = 0.42f + (r - 0.42f) * rainContrast;                           // blending several fields squeezes the range; this spreads it back out
            r += rOff;
            r = math.clamp(r, 0f, 1f);

            temperature[i] = t;
            precipitation[i] = r;

            if (isWater) { biome[i] = (byte)BiomeTable.OceanBiome; terrain[i] = (byte)TileTerrainType.Water; return; }

            // biome from the table: the first rule whose temperature, rainfall and mountain conditions all hold
            bool mountain = h >= mountainLevel;
            // how high up the mountain: 0 at the mountain line, 1 at the highest peak of the world (0 off the mountains)
            float elev = mountain ? math.saturate((h - mountainLevel) / math.max(seaLevel + heightRange - mountainLevel, 1e-4f)) : 0f;
            int b = fallbackBiome;
            for (int k = 0; k < ruleCount; k++)
            {
                byte mode = ruleMountain[k];                                  // 0 any, 1 only on mountains, 2 never on mountains
                if ((mode == 1 && !mountain) || (mode == 2 && mountain)) continue;
                if (t < ruleTMin[k] || (t >= ruleTMax[k] && ruleTMax[k] < 1f)) continue;     // a maximum of 1 includes 1
                if (r < ruleRMin[k] || (r >= ruleRMax[k] && ruleRMax[k] < 1f)) continue;
                if (elev < ruleEMin[k] || (elev >= ruleEMax[k] && ruleEMax[k] < 1f)) continue;
                b = ruleBiome[k];
                break;
            }
            biome[i] = (byte)b;

            // terrain from the biome: its base terrain, patches of trees where the noise is below its tree density, and a snow line
            float n01 = 0.5f + 0.5f * (Fbm(q * 40f + offD * 1.7f, 2) * 1.6f);
            byte tt = biomeTerrain[b];
            if (t < biomeColdBelow[b]) tt = biomeColdTerrain[b];
            else if (biomeTreeDensity[b] > 0f && n01 < biomeTreeDensity[b]) tt = (byte)TileTerrainType.Wood;
            terrain[i] = tt;
        }
    }
}
