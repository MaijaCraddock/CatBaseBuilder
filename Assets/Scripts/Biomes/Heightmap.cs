using System.Collections.Generic;
using UnityEngine;

// Heightmap stage. Runs after Tectonics (plates, boundaries, crust) and gives every cell a height and a land / ocean
// flag. Lives on the same GameObject as Tectonics and VoronoiCellObjects.
//
//   height = crust base (continental high, oceanic low)
//          + boundary relief (convergence raises continental crust into mountains, divergence cuts rifts)
//          + noise
//          - a drop towards the board edge
//
// Sea level is then set from the cell areas so that exactly WorldSettings.landFraction of the playable area (everything
// except the perimeter cells, which are always ocean) is land. Land is flood filled into connected landmasses, and if
// fewer than minLandmasses of a meaningful size exist, the most flooded continent is raised until they do.
public class Heightmap : MonoBehaviour
{
    [Header("Crust")]
    [Tooltip("Base height of continental crust.")]
    public float continentalBase = 0.55f;
    [Tooltip("Base height of oceanic crust. Keep it below continentalBase minus the relief and noise, so oceanic crust stays under water.")]
    public float oceanicBase = 0.10f;

    [Header("Relief")]
    [Tooltip("Height added at a strong convergent border on continental crust (mountain belts).")]
    public float mountainHeight = 0.35f;
    [Tooltip("Height added at the core of a young fossil suture (an old collision belt inside a continent). Lower than mountainHeight: they are eroded.")]
    public float fossilMountainHeight = 0.25f;
    [Tooltip("Height removed at a strong divergent border (rifts and basins).")]
    public float riftDepth = 0.30f;

    [Header("Noise")]
    [Tooltip("Peak height added or removed by noise.")]
    public float noiseAmplitude = 0.12f;
    [Tooltip("Noise features across the board.")]
    public float noiseScale = 4f;
    [Range(1, 5)] public int noiseOctaves = 3;

    [Header("Board edge")]
    [Tooltip("Width of the drop towards the board edge, as a fraction of the world size.")]
    [Range(0f, 0.3f)] public float edgeFalloffWidth = 0.08f;
    [Tooltip("How much lower the height is right at the edge.")]
    public float edgeDrop = 0.25f;

    [Header("Landmasses")]
    [Tooltip("At least this many separate landmasses must exist.")]
    [Min(1)] public int minLandmasses = 2;
    [Tooltip("A landmass only counts if it holds at least this share of the land, so a one cell island does not satisfy the rule.")]
    [Range(0f, 0.5f)] public float minLandmassShare = 0.05f;
    [Tooltip("How far below sea level a strait (the channel cut where two continents touch) lies once the land is decided.")]
    public float straitDepth = 0.04f;
    [Tooltip("How much a flooded continent is raised on each repair step.")]
    public float continentBoost = 0.15f;
    [Min(0)] public int maxRepairSteps = 12;
    [Tooltip("If raising a flooded continent does not give enough landmasses, the continents are re-rolled up to this many times.")]
    [Min(0)] public int maxCrustRerolls = 30;

    [Header("Heightmap view colors")]
    public Color deepOceanColor = new Color(0.04f, 0.13f, 0.42f, 1f);
    public Color shallowOceanColor = new Color(0.30f, 0.62f, 0.86f, 1f);
    public Color lowlandColor = new Color(0.36f, 0.62f, 0.30f, 1f);
    public Color highlandColor = new Color(0.62f, 0.55f, 0.32f, 1f);
    public Color mountainColor = new Color(0.50f, 0.48f, 0.47f, 1f);
    public Color snowColor = new Color(0.97f, 0.97f, 0.97f, 1f);

    public float SeaLevel { get; private set; }
    public int LandmassCount { get; private set; }             // landmasses that count (at least minLandmassShare of the land)
    public float LandShare { get; private set; }               // land area / playable area, should equal landFraction
    public string Summary { get; private set; } = "";

    // Builds the heightmap. The landmass rule is a hard constraint, so if a crust layout cannot satisfy it (with very few,
    // large plates a continent can end up boxed in as one small plate that never holds a meaningful share of the land),
    // the crust stage is re-rolled and the heightmap recomputed. Everything draws from UnityEngine.Random, so a seed
    // still gives the same world.
    public void Generate()
    {
        Tectonics tectonics = GetComponent<Tectonics>();
        int rerolls = 0;
        while (!Compute(tectonics) && rerolls < maxCrustRerolls)
        {
            tectonics.RerollCrust();
            rerolls++;
        }
        if (rerolls > 0) Summary += $" | crust rerolled x{rerolls}";
        if (LandmassCount < minLandmasses) Summary += " | LANDMASS RULE NOT MET";
    }

    // one heightmap pass over the current crust. Returns whether at least minLandmasses landmasses exist.
    bool Compute(Tectonics tectonics)
    {
        var neighbors = tectonics.Neighbors;
        var cells = new List<VoronoiCell>(neighbors.Keys);
        int n = cells.Count;
        if (n == 0) { Summary = ""; LandmassCount = 0; return true; }

        float size = WorldSettings.Instance.worldSize;
        float noiseOffsetX = Random.Range(0f, 1000f), noiseOffsetY = Random.Range(0f, 1000f);
        float reliefScale = Mathf.Max(tectonics.BoundaryHeightScale, 1e-6f);

        // height before any continent boost
        var baseHeight = new float[n];
        var index = new Dictionary<VoronoiCell, int>(n);
        for (int i = 0; i < n; i++)
        {
            VoronoiCell cell = cells[i];
            index[cell] = i;

            float h = cell.isContinental ? continentalBase : oceanicBase;

            float t = Mathf.Clamp(cell.tectonicHeight / reliefScale, -1f, 1f);   // -1 strong divergence .. +1 strong convergence
            // uplift is the higher of the active mountain belt and an old (fossil) one; oceanic crust gets none, so it stays under water
            float uplift = Mathf.Max(t > 0f ? t * mountainHeight : 0f, cell.fossilHeight * fossilMountainHeight);
            if (cell.isContinental) h += uplift;
            if (t < 0f) h += t * riftDepth;

            h += (Fbm(cell.site / size * noiseScale, noiseOffsetX, noiseOffsetY) - 0.5f) * 2f * noiseAmplitude;

            float edgeDistance = Mathf.Min(Mathf.Min(cell.site.x, size - cell.site.x), Mathf.Min(cell.site.y, size - cell.site.y)) / size;
            if (edgeFalloffWidth > 0f) h -= edgeDrop * (1f - Mathf.SmoothStep(0f, 1f, edgeDistance / edgeFalloffWidth));

            baseHeight[i] = h;
        }

        // Continental crust never drops below the highest oceanic crust (rifts, noise and the edge drop would otherwise push
        // some continental cells under the oceanic ones), so land only reaches oceanic crust if continental crust is short.
        float continentalFloor = oceanicBase + noiseAmplitude + 0.01f;
        for (int i = 0; i < n; i++) if (cells[i].isContinental && baseHeight[i] < continentalFloor) baseHeight[i] = continentalFloor;

        // Continents that touch (the crust stage allows it when 70% land leaves no room for ocean plates between them)
        // are kept apart by a strait: for every pair of adjacent cells of different continents the lower one is forced to
        // ocean. No land edge can then connect two continents, so each continent is its own landmass(es).
        var strait = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (cells[i].continentId < 0) continue;
            foreach (VoronoiCell other in neighbors[cells[i]])
            {
                int j = index[other];
                if (cells[j].continentId < 0 || cells[j].continentId == cells[i].continentId) continue;
                strait[baseHeight[i] <= baseHeight[j] ? i : j] = true;
            }
        }
        for (int i = 0; i < n; i++) if (strait[i]) baseHeight[i] = oceanicBase - 0.05f;

        // playable area and the cells in it, for the sea level
        float playableArea = 0f;
        var playable = new List<int>();
        for (int i = 0; i < n; i++) if (!cells[i].isPerimeter) { playable.Add(i); playableArea += cells[i].area; }

        int continents = tectonics.ContinentCount;
        var boost = new float[Mathf.Max(continents, 1)];
        var height = new float[n];
        var land = new bool[n];
        var landmass = new int[n];
        var landmassArea = new List<float>();
        float landArea = 0f;
        int repairs = 0;

        while (true)
        {
            for (int i = 0; i < n; i++) height[i] = baseHeight[i] + (cells[i].continentId >= 0 && !strait[i] ? boost[cells[i].continentId] : 0f);

            // sea level: the highest cells of the playable area become land until they fill landFraction of it
            playable.Sort((a, b) => height[b].CompareTo(height[a]));
            float target = WorldSettings.Instance.landFraction * playableArea;
            System.Array.Clear(land, 0, n);
            landArea = 0f;
            int lastLand = -1;
            for (int k = 0; k < playable.Count; k++)
            {
                int i = playable[k];
                if (landArea >= target) break;
                land[i] = true;
                landArea += cells[i].area;
                lastLand = k;
            }
            SeaLevel = lastLand >= 0
                ? (lastLand + 1 < playable.Count ? 0.5f * (height[playable[lastLand]] + height[playable[lastLand + 1]]) : height[playable[lastLand]] - 1e-4f)
                : float.MaxValue;

            // connected landmasses (flood fill over the cell adjacency)
            LandmassCount = FloodFillLandmasses(cells, neighbors, index, land, landmass, landmassArea, landArea);
            if (LandmassCount >= minLandmasses || continents == 0 || repairs >= maxRepairSteps) break;

            // too few landmasses: raise the continent with the least land so it stands out of the water, and try again
            // (the sea level then drops elsewhere to keep landFraction)
            var continentLand = new float[continents];
            for (int i = 0; i < n; i++) if (land[i] && cells[i].continentId >= 0) continentLand[cells[i].continentId] += cells[i].area;
            int weakest = 0;
            for (int c = 1; c < continents; c++) if (continentLand[c] < continentLand[weakest]) weakest = c;
            boost[weakest] += continentBoost;
            repairs++;
        }

        // The strait cells were forced to the lowest height so they could never become land. Now that the land is decided,
        // lift them to just under the sea level so a strait reads as a shallow channel, not a deep trench.
        for (int i = 0; i < n; i++) if (strait[i] && !land[i]) height[i] = Mathf.Max(height[i], SeaLevel - straitDepth);

        // colors and per cell results
        float minHeight = float.MaxValue, maxHeight = float.MinValue;
        for (int i = 0; i < n; i++) { minHeight = Mathf.Min(minHeight, height[i]); maxHeight = Mathf.Max(maxHeight, height[i]); }
        for (int i = 0; i < n; i++)
        {
            VoronoiCell cell = cells[i];
            bool isLand = land[i];
            cell.isStrait = strait[i];
            cell.SetHeight(height[i], isLand, isLand ? landmass[i] : -1, HeightColor(height[i], isLand, minHeight, maxHeight));
        }

        LandShare = playableArea > 0f ? landArea / playableArea : 0f;
        int crustContinents = tectonics.ContinentCount;
        Summary = $"land {LandShare * 100f:F1}% | landmasses {LandmassCount} | continents {crustContinents}" + (repairs > 0 ? $" | repaired x{repairs}" : "");
        return LandmassCount >= minLandmasses;
    }

    // labels every land cell with its connected component and returns how many components count
    int FloodFillLandmasses(List<VoronoiCell> cells, IReadOnlyDictionary<VoronoiCell, List<VoronoiCell>> neighbors,
        Dictionary<VoronoiCell, int> index, bool[] land, int[] landmass, List<float> landmassArea, float landArea)
    {
        for (int i = 0; i < landmass.Length; i++) landmass[i] = -1;
        landmassArea.Clear();
        var queue = new Queue<int>();
        for (int start = 0; start < cells.Count; start++)
        {
            if (!land[start] || landmass[start] >= 0) continue;
            int id = landmassArea.Count;
            float area = 0f;
            landmass[start] = id;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                area += cells[i].area;
                foreach (VoronoiCell other in neighbors[cells[i]])
                {
                    int j = index[other];
                    if (land[j] && landmass[j] < 0) { landmass[j] = id; queue.Enqueue(j); }
                }
            }
            landmassArea.Add(area);
        }

        // only landmasses holding a meaningful share of the land count
        int count = 0;
        foreach (float a in landmassArea) if (a >= landArea * minLandmassShare) count++;
        return count;
    }

    // fractal Perlin noise in 0..1
    float Fbm(Vector2 p, float offsetX, float offsetY)
    {
        float sum = 0f, amplitude = 1f, total = 0f, frequency = 1f;
        for (int o = 0; o < noiseOctaves; o++)
        {
            sum += amplitude * Mathf.PerlinNoise(p.x * frequency + offsetX + o * 31.7f, p.y * frequency + offsetY + o * 17.3f);
            total += amplitude;
            amplitude *= 0.5f;
            frequency *= 2f;
        }
        return sum / total;
    }

    Color HeightColor(float h, bool isLand, float minHeight, float maxHeight)
    {
        if (!isLand)
        {
            // ocean (including the always-ocean perimeter, whatever its height): deeper = darker
            float depth = Mathf.Clamp01((SeaLevel - Mathf.Min(h, SeaLevel)) / Mathf.Max(SeaLevel - minHeight, 1e-4f));
            return Color.Lerp(shallowOceanColor, deepOceanColor, Mathf.Sqrt(depth));
        }
        float t = Mathf.Clamp01((h - SeaLevel) / Mathf.Max(maxHeight - SeaLevel, 1e-4f));
        if (t < 0.25f) return Color.Lerp(lowlandColor, highlandColor, t / 0.25f);
        if (t < 0.65f) return Color.Lerp(highlandColor, mountainColor, (t - 0.25f) / 0.4f);
        return Color.Lerp(mountainColor, snowColor, (t - 0.65f) / 0.35f);
    }
}
