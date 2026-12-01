using System.Collections.Generic;
using UnityEngine;

public class Tectonics : MonoBehaviour
{
    [Header("Plate propagation")]
    [Tooltip("Chance (0..1) that a plate fails to claim a neighbor on a given attempt. Gives ragged, random-walk like borders.")]
    [Range(0f, 0.95f)] public float stallChance = 0.3f;
    [Tooltip("The world is split into 4^n quadrants (2^n x 2^n). Any quadrant without a plate seed gets one.")]
    [Range(0, 5)] public int quadrantExponent = 1;

    [Header("Plate movement")]
    [Tooltip("Typical (median) plate speed at the plate's centroid, world units per unit time. Speeds are lognormal around this.")]
    public float medianPlateSpeed = 0.4f;
    [Tooltip("Spread of the speeds (sigma of the log). 0 = every plate moves at the median speed, higher = a few very fast plates and many slow ones.")]
    [Range(0f, 1.5f)] public float plateSpeedSpread = 0.5f;
    [Tooltip("Each plate's Euler pole is random within the board grown by this fraction of the world size on every side. Poles far outside make plates move nearly straight, poles inside make them turn.")]
    [Range(0f, 3f)] public float eulerPoleMargin = 1f;
    [Tooltip("Optional planet spin about PlanetAxis' pole, radians per unit time, added to every plate after the net motion is removed. Positive = counterclockwise on the board. Changes no relative motion, only the overall drift. 0 = off.")]
    public float planetSpin = 0f;
    [Tooltip("Length of the line drawn on each cell, in cell widths per unit of speed (so it fits at any site count). Display only.")]
    public float arrowLengthInCells = 1f;

    [Header("Plate boundaries")]
    [Tooltip("How far a border's height reaches into the plates: it decays as exp(-distance / this), as a fraction of the world size. Low = a narrow ridge or rift, high = a broad one. Measured in world units, so it looks the same at any site count.")]
    [Range(0.005f, 0.2f)] public float heightDecayLength = 0.04f;

    [Header("Crust (continents)")]
    [Tooltip("How many continents to grow (at least 2). Each starts on a separate plate and never touches another: oceanic plates are left between them.")]
    [Min(2)] public int continentCount = 3;
    [Tooltip("Continental crust covers (WorldSettings.landFraction + this) of the playable area. The extra is trimmed by sea level, which gives continental shelves and flooded rifts instead of land on oceanic crust.")]
    [Range(0f, 0.3f)] public float continentCoverageMargin = 0.15f;
    [Tooltip("Continents stop growing while this many plates are still unclaimed, so there is always some oceanic crust.")]
    [Min(0)] public int minOceanicPlates = 1;
    [Tooltip("A plate must hold at least this share of the playable area to start a continent.")]
    [Range(0f, 0.1f)] public float minContinentSeedShare = 0.03f;
    [Tooltip("Continents prefer to grow over plates that converge with them (0 = ignore plate motion, 1 = strongly prefer), so divergent borders end up between continents.")]
    [Range(0f, 1f)] public float convergentGrowthBias = 0.7f;
    [Tooltip("Crust view color for continental plates.")]
    public Color continentalColor = new Color(0.78f, 0.68f, 0.42f, 1f);
    [Tooltip("Crust view color for oceanic plates.")]
    public Color oceanicColor = new Color(0.18f, 0.38f, 0.68f, 1f);

    [Header("Fossil sutures (old inland mountain belts, like the Appalachians)")]
    [Tooltip("How many borders between plates of the same continent become an old collision belt, per continent. 0 = none.")]
    [Range(0, 6)] public int fossilBeltsPerContinent = 2;
    [Tooltip("Strength of the oldest belts relative to the youngest (1). Belts get a random age, older = lower and wider.")]
    [Range(0f, 1f)] public float fossilStrengthMin = 0.4f;
    [Tooltip("Decay length of the youngest belts, as a fraction of the world size.")]
    [Range(0.01f, 0.3f)] public float fossilWidthMin = 0.05f;
    [Tooltip("Decay length of the oldest belts, as a fraction of the world size.")]
    [Range(0.01f, 0.3f)] public float fossilWidthMax = 0.12f;
    [Tooltip("How much noise breaks a belt into ranges and gaps (0 = a smooth ridge).")]
    [Range(0f, 1f)] public float fossilVariation = 0.4f;

    [Header("Boundary view colors")]
    [Tooltip("Color of cells with no boundary height (the lerp starts here).")]
    public Color neutralColor = new Color(0.82f, 0.82f, 0.82f, 1f);
    [Tooltip("Tint for converging plates (uplift): warm orange.")]
    public Color convergentColor = new Color(1f, 0.5f, 0.08f, 1f);
    [Tooltip("Tint for diverging plates (rift): navy blue.")]
    public Color divergentColor = new Color(0.03f, 0.1f, 0.5f, 1f);
    [Tooltip("How far the neutral color is lerped towards the tint at a strong border (0..1).")]
    [Range(0f, 1f)] public float tintStrength = 1f;

    // plate index -> its cells (index 0 of each list is the seed)
    private List<List<VoronoiCell>> tectonicPlates = new List<List<VoronoiCell>>();
    // plate index -> its area weighted mean movement vector (cells carry their own, which vary across a plate)
    private List<Vector2> plateVelocities = new List<Vector2>();
    // plate index -> its Euler pole (board space) and angular rate (radians per unit time, + = counterclockwise)
    private List<Vector2> eulerPoles = new List<Vector2>();
    private List<float> eulerRates = new List<float>();

    public IReadOnlyList<List<VoronoiCell>> Plates => tectonicPlates;
    public IReadOnlyList<Vector2> PlateVelocities => plateVelocities;
    public IReadOnlyList<Vector2> EulerPoles => eulerPoles;
    public IReadOnlyList<float> EulerRates => eulerRates;
    // largest |tectonicHeight| over all cells (the tint is relative to this)
    public float MaxTectonicHeight { get; private set; }
    // a strong border's height (90th percentile of the border cells): the scale for tints and relief
    public float BoundaryHeightScale { get; private set; }

    // cell -> its neighbors (cells whose clipped polygons share an edge), built with the plates
    private Dictionary<VoronoiCell, List<VoronoiCell>> cellNeighbors = new Dictionary<VoronoiCell, List<VoronoiCell>>();
    public IReadOnlyDictionary<VoronoiCell, List<VoronoiCell>> Neighbors => cellNeighbors;
    // plate pair -> (sum of closing speed * edge length, sum of edge length) over the cell borders between them
    private Dictionary<long, Vector2> plateBorders = new Dictionary<long, Vector2>();
    // plate index -> continent index, -1 = oceanic crust
    private List<int> plateContinent = new List<int>();
    public IReadOnlyList<int> PlateContinent => plateContinent;
    public int ContinentCount { get; private set; }

    public void GenerateTectonics(Transform VoronoiCellHolder)
    {
        PropagateTectonics(VoronoiCellHolder, WorldSettings.Instance.tectonicCount, stallChance, quadrantExponent);
    }

    public void ClearTectonics()
    {
        tectonicPlates.Clear();
        plateVelocities.Clear();
        eulerPoles.Clear();
        eulerRates.Clear();
        cellNeighbors = new Dictionary<VoronoiCell, List<VoronoiCell>>();
        plateBorders.Clear();
        plateContinent.Clear();
        ContinentCount = 0;
    }

    // Picks ~seedCount random seed cells (plus one for every empty quadrant), then grows every plate
    // outward with a BFS. Each round, every plate expands its current frontier by one step; every attempt
    // to claim a neighbor fails with probability stallChance (the cell is retried on a later round).
    public void PropagateTectonics(Transform cellHolder, int seedCount, float stallChance, int quadrantExponent)
    {
        tectonicPlates.Clear();
        plateVelocities.Clear();
        stallChance =Mathf.Clamp(stallChance, 0f, 0.95f);   // 1 would never terminate

        // cells by child; a face whose polygon was clipped away has no object, so index by VoronoiCell, not child index
        var cells = new List<VoronoiCell>();
        var byFace = new Dictionary<Face, VoronoiCell>();
        for (int i = 0; i < cellHolder.childCount; i++)
        {
            VoronoiCell cell = cellHolder.GetChild(i).GetComponent<VoronoiCell>();
            if (cell == null || cell.face == null) continue;   // not built by this run (face is not serialized)
            cell.plateId = -1;
            cells.Add(cell);
            byFace[cell.face] = cell;
        }
        if (cells.Count == 0) return;

        // perimeter cells touch the board edge; they are always ocean
        float boardSize = WorldSettings.Instance.worldSize;
        foreach (VoronoiCell cell in cells) cell.isPerimeter = TouchesBoardEdge(cell, boardSize);

        // The DCEL is unclipped: outer cells reach far outside the play area and are "adjacent" to cells
        // they only touch out there. Only count a neighbor if the clipped polygons share a visible edge.
        var neighbors = new Dictionary<VoronoiCell, List<VoronoiCell>>();
        foreach (VoronoiCell cell in cells)
        {
            var list = new List<VoronoiCell>();
            HalfEdge first = cell.face.incidentEdge, e = first;
            do
            {
                Face nf = e.twin != null ? e.twin.incidentFace : null;   // null = outside the diagram
                if (nf != null && byFace.TryGetValue(nf, out VoronoiCell nb) && !list.Contains(nb) && SharesEdge(cell, nb))
                    list.Add(nb);
                e = e.next;
            } while (e != null && e != first);
            neighbors[cell] = list;
        }
        cellNeighbors = neighbors;

        //seed points
        var seeds = new List<VoronoiCell>();
        var seeded = new HashSet<VoronoiCell>();
        seedCount = Mathf.Clamp(seedCount, 1, cells.Count);
        while (seeds.Count < seedCount)
        {
            VoronoiCell c = cells[Random.Range(0, cells.Count)];   // int upper bound is exclusive
            if (seeded.Add(c)) seeds.Add(c);
        }

        // every quadrant must hold a seed: if one has none, drop a random point in it and seed the cell that contains it
        int grid = 1 << quadrantExponent;                          // 2^n per side, 4^n quadrants
        float size = WorldSettings.Instance.worldSize;
        float quadSize = size / grid;
        var covered = new bool[grid * grid];
        foreach (VoronoiCell s in seeds) covered[QuadrantIndex(s.site, quadSize, grid)] = true;

        for (int q = 0; q < covered.Length && seeded.Count < cells.Count; q++)
        {
            if (covered[q]) continue;
            Vector2 p = new Vector2((q % grid + Random.value) * quadSize, (q / grid + Random.value) * quadSize);
            VoronoiCell nearest = null;                            // the Voronoi cell containing p is the one with the nearest site
            float best = float.MaxValue;
            foreach (VoronoiCell c in cells)
            {
                if (seeded.Contains(c)) continue;
                float d = (c.site - p).sqrMagnitude;
                if (d < best) { best = d; nearest = c; }
            }
            if (nearest == null) break;
            seeded.Add(nearest);
            seeds.Add(nearest);
            covered[q] = true;
            covered[QuadrantIndex(nearest.site, quadSize, grid)] = true;   // the cell may sit in a neighboring quadrant
        }

        // BFS propagates from seed points
        var queues = new List<Queue<VoronoiCell>>();
        for (int plate = 0; plate < seeds.Count; plate++)
        {
            tectonicPlates.Add(new List<VoronoiCell> { seeds[plate] });
            seeds[plate].SetPlate(plate, PlateColor(plate, seeds.Count));
            var queue = new Queue<VoronoiCell>();
            queue.Enqueue(seeds[plate]);
            queues.Add(queue);
        }

        bool anyActive = true;
        while (anyActive)
        {
            anyActive = false;
            for (int plate = 0; plate < queues.Count; plate++)
            {
                Queue<VoronoiCell> queue = queues[plate];
                int frontier = queue.Count;                        // only this round's cells, so plates grow at the same pace
                for (int n = 0; n < frontier; n++)
                {
                    VoronoiCell cell = queue.Dequeue();
                    bool skipped = false;

                    foreach (VoronoiCell neighbor in neighbors[cell])
                    {
                        if (neighbor.plateId >= 0) continue;
                        if (Random.value < stallChance)
                        {
                            skipped = true;                        // not claimed this time, retry later
                        }
                        else
                        {
                            neighbor.SetPlate(plate, PlateColor(plate, seeds.Count));
                            tectonicPlates[plate].Add(neighbor);
                            queue.Enqueue(neighbor);
                        }
                    }

                    if (skipped) queue.Enqueue(cell);
                }
                if (queue.Count > 0) anyActive = true;
            }
        }

        // the pole is rolled after the plates (it uses Random), so it never changes the plate layout
        PlanetAxis.Instance.GeneratePole();
        AssignVelocities();
        ComputeBoundaryHeights(neighbors);
        AssignCrust(neighbors);
    }

    static bool TouchesBoardEdge(VoronoiCell cell, float size)
    {
        const float eps = 1e-3f;
        foreach (Vector2 c in cell.corners)
        {
            Vector2 w = cell.site + c;
            if (w.x < eps || w.x > size - eps || w.y < eps || w.y > size - eps) return true;
        }
        return false;
    }

    // Classifies every plate border by its relative motion and turns that into a height.
    //
    // For a cell and a neighbor on another plate, n is the unit normal of their shared edge pointing from the cell to the
    // neighbor and v_rel is the neighbor's velocity minus the cell's. The closing speed is -dot(v_rel, n):
    //   > 0 the plates move towards each other (convergence, uplift)    < 0 they move apart (divergence, rift)
    // The part of v_rel along the edge is shear (a transform border) and adds no height.
    // A border cell's height is the closing speeds over its cross-plate edges, weighted by edge length. The height then
    // spreads into the plate interior, decaying with distance (heightDecayLength), so borders become ridges
    // and rifts that fade inland. The boundary view lerps a neutral color towards orange (+) or navy (-) with it.
    void ComputeBoundaryHeights(Dictionary<VoronoiCell, List<VoronoiCell>> neighbors)
    {
        MaxTectonicHeight = 0f;
        plateBorders.Clear();
        var height = new Dictionary<VoronoiCell, float>();
        var sources = new List<VoronoiCell>();

        foreach (var pair in neighbors)
        {
            VoronoiCell cell = pair.Key;
            float sum = 0f, edgeTotal = 0f;
            foreach (VoronoiCell other in pair.Value)
            {
                if (other.plateId == cell.plateId) continue;
                if (!TryGetSharedEdge(cell, other, out Vector2 p, out Vector2 q)) continue;
                float len = (q - p).magnitude;
                Vector2 normal = new Vector2(-(q - p).y, (q - p).x) / len;
                if (Vector2.Dot(normal, other.site - cell.site) < 0f) normal = -normal;   // point towards the neighbor
                float closing = -Vector2.Dot(other.plateVelocity - cell.plateVelocity, normal);
                sum += closing * len;
                edgeTotal += len;

                long key = PlatePairKey(cell.plateId, other.plateId);
                plateBorders.TryGetValue(key, out Vector2 acc);
                plateBorders[key] = acc + new Vector2(closing * len, len);
            }
            if (edgeTotal > 0f)
            {
                height[cell] = sum / edgeTotal;
                sources.Add(cell);
            }
        }

        // strongest borders first, so where two borders are equally close the stronger one wins
        sources.Sort((a, b) => Mathf.Abs(height[b]).CompareTo(Mathf.Abs(height[a])));
        // the tint is relative to a strong border (90th percentile), not the single strongest cell, so a lone outlier
        // does not wash out every other border
        float tintScale = sources.Count > 0 ? Mathf.Abs(height[sources[sources.Count / 10]]) : 0f;
        BoundaryHeightScale = tintScale;
        // Spread the border heights into the plates. A cell's height is the strongest border height reaching it, each
        // attenuated by exp(-distance / decay) over the distance travelled between cell centers. It is measured in
        // world units (a fraction of the world size), not in cell steps, so ridges and rifts keep the same width
        // however many sites there are. Strongest-first, so the first value to reach a cell is its largest.
        float decay = Mathf.Max(heightDecayLength * WorldSettings.Instance.worldSize, 1e-4f);
        float cutoff = 0.02f * tintScale;                                // below this a ridge has faded out
        var open = new SortedSet<(float negMagnitude, int id)>();
        var spreadCells = new List<VoronoiCell>(neighbors.Keys);
        var spreadIndex = new Dictionary<VoronoiCell, int>(spreadCells.Count);
        for (int i = 0; i < spreadCells.Count; i++) spreadIndex[spreadCells[i]] = i;
        var spread = new float[spreadCells.Count];
        var reached = new bool[spreadCells.Count];
        foreach (VoronoiCell source in sources)
        {
            int i = spreadIndex[source];
            spread[i] = height[source];
            reached[i] = true;
            open.Add((-Mathf.Abs(spread[i]), i));
        }
        while (open.Count > 0)
        {
            var top = open.Min;
            open.Remove(top);
            int i = top.id;
            VoronoiCell cell = spreadCells[i];
            foreach (VoronoiCell other in neighbors[cell])
            {
                if (other.plateId != cell.plateId) continue;
                int j = spreadIndex[other];
                float value = spread[i] * Mathf.Exp(-(other.site - cell.site).magnitude / decay);
                if (Mathf.Abs(value) < cutoff || (reached[j] && Mathf.Abs(value) <= Mathf.Abs(spread[j]))) continue;
                if (reached[j]) open.Remove((-Mathf.Abs(spread[j]), j));
                spread[j] = value;
                reached[j] = true;
                open.Add((-Mathf.Abs(value), j));
            }
        }
        for (int i = 0; i < spreadCells.Count; i++) if (reached[i]) height[spreadCells[i]] = spread[i];

        foreach (float h in height.Values) MaxTectonicHeight = Mathf.Max(MaxTectonicHeight, Mathf.Abs(h));
        foreach (VoronoiCell cell in neighbors.Keys)
        {
            height.TryGetValue(cell, out float h);
            float amount = tintScale > 0f ? tintStrength * Mathf.Clamp01(Mathf.Abs(h) / tintScale) : 0f;
            cell.SetTectonicHeight(h, neutralColor, h >= 0f ? convergentColor : divergentColor, amount);
        }
    }

    // picks different continents for the same plates (used by Heightmap when a layout cannot meet the landmass rule)
    public void RerollCrust()
    {
        if (cellNeighbors.Count > 0) AssignCrust(cellNeighbors);
    }

    static long PlatePairKey(int a, int b) { return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; }

    // mean closing speed over the border between two plates (+ converging, - diverging, 0 = no border)
    float MeanClosing(int a, int b)
    {
        return plateBorders.TryGetValue(PlatePairKey(a, b), out Vector2 acc) && acc.y > 0f ? acc.x / acc.y : 0f;
    }

    // Crust stage: decides which plates are continental.
    //  1. at least 2 seed plates, far apart and not touching, each the start of a continent
    //  2. the continents grow plate by plate over the plate adjacency graph until continental crust covers
    //     (landFraction + continentCoverageMargin) of the playable area (everything except perimeter cells)
    //  3. a plate may only join a continent if none of its neighbors belongs to ANOTHER continent, so the continents
    //     do not touch: the plates left over between them are oceanic and keep the landmasses apart. If that leaves
    //     too little room to reach the target, the rule is dropped and the Heightmap stage cuts a strait where
    //     continents touch
    //  4. among the plates that may join, ones that converge with the continent are preferred, so the gaps between
    //     continents tend to be divergent borders (spreading ridges)
    // Plates are about 5% of the area each, so this only approximates the area; Heightmap sets sea level for the exact share.
    void AssignCrust(Dictionary<VoronoiCell, List<VoronoiCell>> neighbors)
    {
        int plateCount = tectonicPlates.Count;
        plateContinent.Clear();
        for (int p = 0; p < plateCount; p++) plateContinent.Add(-1);
        ContinentCount = 0;

        // per plate: playable area, centroid, adjacent plates
        var area = new float[plateCount];
        var centroid = new Vector2[plateCount];
        float totalArea = 0f;
        for (int p = 0; p < plateCount; p++)
        {
            foreach (VoronoiCell cell in tectonicPlates[p])
            {
                centroid[p] += cell.site;
                if (cell.isPerimeter) continue;
                area[p] += cell.area;
                totalArea += cell.area;
            }
            centroid[p] /= tectonicPlates[p].Count;
        }
        var adjacent = new HashSet<int>[plateCount];
        for (int p = 0; p < plateCount; p++) adjacent[p] = new HashSet<int>();
        foreach (var pair in neighbors)
            foreach (VoronoiCell other in pair.Value)
                if (other.plateId != pair.Key.plateId) { adjacent[pair.Key.plateId].Add(other.plateId); adjacent[other.plateId].Add(pair.Key.plateId); }

        if (totalArea <= 0f) { ApplyCrust(); return; }
        float target = Mathf.Clamp01(WorldSettings.Instance.landFraction + continentCoverageMargin) * totalArea;

        // ---- seeds: farthest point sampling over plates big enough to hold a continent ----
        int wanted = Mathf.Min(Mathf.Max(2, continentCount), plateCount);
        var eligible = new List<int>();
        for (int p = 0; p < plateCount; p++) if (area[p] >= minContinentSeedShare * totalArea) eligible.Add(p);
        if (eligible.Count < wanted)                                    // too few big plates: take the biggest ones
        {
            eligible.Clear();
            for (int p = 0; p < plateCount; p++) eligible.Add(p);
            eligible.Sort((a, b) => area[b].CompareTo(area[a]));
            eligible.RemoveRange(wanted, eligible.Count - wanted);
        }

        var seeds = new List<int> { eligible[Random.Range(0, eligible.Count)] };
        while (seeds.Count < wanted)
        {
            // the farthest plate from the seeds so far, preferring one that does not touch a seed; if every remaining plate
            // touches one, take the farthest anyway (the Heightmap stage cuts a strait wherever continents touch), so there
            // are always at least 2 continents
            int best = -1, bestTouching = -1;
            float bestDistance = -1f, bestTouchingDistance = -1f;
            foreach (int p in eligible)
            {
                if (seeds.Contains(p)) continue;
                bool touching = false;
                float nearest = float.MaxValue;
                foreach (int s in seeds)
                {
                    if (adjacent[p].Contains(s)) touching = true;
                    nearest = Mathf.Min(nearest, (centroid[p] - centroid[s]).sqrMagnitude);
                }
                if (touching) { if (nearest > bestTouchingDistance) { bestTouchingDistance = nearest; bestTouching = p; } continue; }
                if (nearest > bestDistance) { bestDistance = nearest; best = p; }
            }
            if (best < 0) best = bestTouching;
            if (best < 0) break;
            seeds.Add(best);
        }

        // ---- growth ----
        var owner = new int[plateCount];
        for (int p = 0; p < plateCount; p++) owner[p] = -1;
        var members = new List<List<int>>();
        float landArea = 0f;
        for (int c = 0; c < seeds.Count; c++)
        {
            owner[seeds[c]] = c;
            members.Add(new List<int> { seeds[c] });
            landArea += area[seeds[c]];
        }

        var candidates = new List<int>();
        var weights = new List<float>();
        // Growth has two goals. It must reach the hard target (landFraction + a little, enough for the straits) whatever
        // it takes. Past that it keeps growing towards the full coverage target only while at least minOceanicPlates
        // plates stay unclaimed, so there is always oceanic crust but never at the cost of the land share.
        int claimed = seeds.Count;
        int maxClaimed = Mathf.Max(seeds.Count, plateCount - minOceanicPlates);
        float hardTarget = Mathf.Min(target, Mathf.Clamp01(WorldSettings.Instance.landFraction + 0.08f) * totalArea);
        System.Func<bool> needMore = () => landArea < hardTarget || (landArea < target && claimed < maxClaimed);
        bool progress = true, strict = true;   // strict: a plate may not touch another continent. Relaxed only if growth would stall.
        while (needMore())
        {
            if (!progress)
            {
                if (!strict) break;                                  // nothing left to claim even without the rule
                strict = false;                                      // 70% land does not always leave room for ocean plates between continents;
            }                                                        // the Heightmap stage cuts a strait wherever two continents touch
            progress = false;
            for (int c = 0; c < seeds.Count && needMore(); c++)
            {
                candidates.Clear();
                foreach (int p in members[c])
                    foreach (int q in adjacent[p])
                        if (owner[q] < 0 && !candidates.Contains(q) && (!strict || CanJoinContinent(q, c, owner, adjacent))) candidates.Add(q);
                if (candidates.Count == 0) continue;

                weights.Clear();
                float totalWeight = 0f;
                foreach (int q in candidates)
                {
                    // how strongly q converges with this continent (0..1)
                    float closing = 0f, border = 0f;
                    foreach (int p in members[c])
                        if (plateBorders.TryGetValue(PlatePairKey(p, q), out Vector2 acc)) { closing += acc.x; border += acc.y; }
                    float convergence = border > 0f ? Mathf.Clamp01(closing / border / Mathf.Max(medianPlateSpeed, 1e-4f)) : 0f;
                    float w = Mathf.Lerp(1f, 0.15f + convergence, convergentGrowthBias);
                    if (landArea + area[q] > target * 1.1f) w *= 0.1f;   // avoid overshooting the target
                    weights.Add(w);
                    totalWeight += w;
                }

                float roll = Random.value * totalWeight;
                int pick = candidates.Count - 1;
                for (int i = 0; i < candidates.Count; i++) { roll -= weights[i]; if (roll <= 0f) { pick = i; break; } }

                int chosen = candidates[pick];
                owner[chosen] = c;
                members[c].Add(chosen);
                landArea += area[chosen];
                claimed++;
                progress = true;
            }
        }

        for (int p = 0; p < plateCount; p++) plateContinent[p] = owner[p];
        ContinentCount = seeds.Count;
        ApplyCrust();
        ComputeFossilSutures();
    }

    // Fossil sutures: old collision belts inside a continent (think Appalachians). A few long borders between plates of
    // the SAME continent are chosen at random, whatever their current motion, and each gets a random age. A belt's
    // strength falls off with distance (over the continent's cells) from the border as strength * exp(-d / width), and
    // older belts are weaker and wider, as erosion would leave them. The result is cell.fossilHeight (0..1); Heightmap
    // turns it into relief. Belts never leave their continent, so they cannot bridge a strait.
    void ComputeFossilSutures()
    {
        foreach (List<VoronoiCell> plate in tectonicPlates) foreach (VoronoiCell cell in plate) cell.fossilHeight = 0f;
        if (fossilBeltsPerContinent <= 0 || ContinentCount == 0 || cellNeighbors.Count == 0) return;

        float size = WorldSettings.Instance.worldSize;
        var cells = new List<VoronoiCell>(cellNeighbors.Keys);
        var index = new Dictionary<VoronoiCell, int>(cells.Count);
        for (int i = 0; i < cells.Count; i++) index[cells[i]] = i;
        float noiseX = Random.Range(0f, 1000f), noiseY = Random.Range(0f, 1000f);

        // candidate borders per continent: plate pairs inside one continent, with their length
        var candidates = new List<KeyValuePair<long, float>>[ContinentCount];
        for (int c = 0; c < ContinentCount; c++) candidates[c] = new List<KeyValuePair<long, float>>();
        foreach (var pair in plateBorders)
        {
            int a = (int)(pair.Key >> 32), b = (int)(pair.Key & 0xFFFFFFFFL);
            int continent = plateContinent[a];
            if (continent < 0 || continent != plateContinent[b]) continue;
            candidates[continent].Add(new KeyValuePair<long, float>(pair.Key, pair.Value.y));
        }

        var dist = new float[cells.Count];
        for (int continent = 0; continent < ContinentCount; continent++)
        {
            var list = candidates[continent];
            for (int belt = 0; belt < fossilBeltsPerContinent && list.Count > 0; belt++)
            {
                // longer borders are more likely to become a belt
                float total = 0f;
                foreach (var kv in list) total += kv.Value;
                float roll = Random.value * total;
                int pick = list.Count - 1;
                for (int i = 0; i < list.Count; i++) { roll -= list[i].Value; if (roll <= 0f) { pick = i; break; } }
                long key = list[pick].Key;
                list.RemoveAt(pick);
                int plateA = (int)(key >> 32), plateB = (int)(key & 0xFFFFFFFFL);

                float age = Random.value;
                float strength = Mathf.Lerp(1f, fossilStrengthMin, age);
                float width = Mathf.Lerp(fossilWidthMin, fossilWidthMax, age) * size;

                // distance (along the continent's cells) from the border between the two plates
                for (int i = 0; i < dist.Length; i++) dist[i] = float.MaxValue;
                var open = new SortedSet<(float d, int i)>();
                for (int i = 0; i < cells.Count; i++)
                {
                    VoronoiCell cell = cells[i];
                    if (cell.continentId != continent || (cell.plateId != plateA && cell.plateId != plateB)) continue;
                    int other = cell.plateId == plateA ? plateB : plateA;
                    foreach (VoronoiCell nb in cellNeighbors[cell])
                        if (nb.plateId == other) { dist[i] = 0f; open.Add((0f, i)); break; }
                }
                while (open.Count > 0)
                {
                    var top = open.Min;
                    open.Remove(top);
                    if (top.d > dist[top.i]) continue;
                    foreach (VoronoiCell nb in cellNeighbors[cells[top.i]])
                    {
                        int j = index[nb];
                        if (cells[j].continentId != continent) continue;
                        float nd = top.d + (cells[j].site - cells[top.i].site).magnitude;
                        if (nd >= dist[j]) continue;
                        if (dist[j] < float.MaxValue) open.Remove((dist[j], j));
                        dist[j] = nd;
                        open.Add((nd, j));
                    }
                }
                for (int i = 0; i < cells.Count; i++)
                    if (dist[i] < float.MaxValue)
                        cells[i].fossilHeight = Mathf.Max(cells[i].fossilHeight, strength * Mathf.Exp(-dist[i] / width));
            }
        }

        // break the belts into ranges and gaps
        if (fossilVariation > 0f)
            foreach (VoronoiCell cell in cells)
                if (cell.fossilHeight > 0f)
                    cell.fossilHeight *= 1f - fossilVariation * Mathf.PerlinNoise(cell.site.x / size * 6f + noiseX, cell.site.y / size * 6f + noiseY);
    }

    // a plate may join continent c if no neighbor belongs to a different continent
    static bool CanJoinContinent(int plate, int continent, int[] owner, HashSet<int>[] adjacent)
    {
        foreach (int r in adjacent[plate]) if (owner[r] >= 0 && owner[r] != continent) return false;
        return true;
    }

    // hands the crust type to every cell
    void ApplyCrust()
    {
        for (int p = 0; p < tectonicPlates.Count; p++)
        {
            int continent = plateContinent[p];
            Color color = continent >= 0 ? continentalColor : oceanicColor;
            foreach (VoronoiCell cell in tectonicPlates[p]) cell.SetCrust(continent, color);
        }
    }

    // the two corners two neighboring (clipped) cells have in common, in diagram space
    static bool TryGetSharedEdge(VoronoiCell a, VoronoiCell b, out Vector2 p, out Vector2 q)
    {
        const float eps = 1e-3f;
        p = q = default;
        int matches = 0;
        foreach (Vector2 pa in a.corners)
        {
            Vector2 wa = a.site + pa;
            foreach (Vector2 pb in b.corners)
            {
                if ((wa - (b.site + pb)).sqrMagnitude > eps * eps) continue;
                if (matches == 0) { p = wa; matches = 1; }
                else if ((wa - p).sqrMagnitude > eps * eps) { q = wa; return true; }
                break;
            }
        }
        return false;
    }

    // Every plate rotates rigidly about its own Euler pole (a point on or off the board). Right hand rule: the angular
    // velocity vector is w = (0, 0, rate) and a point at r (from the plate's pole) moves at v = w x r = rate * (-r.y, r.x),
    // counterclockwise on the board for a positive rate. A pole near the plate makes it visibly turn, a pole far away
    // makes it move almost straight. Velocity is evaluated per cell, so it varies across a plate.
    //
    //  1. each plate draws a speed (lognormal: most plates slow, a few fast) and a random sign; its rate is that speed
    //     divided by the distance from the plate's centroid to its pole, so the speed at the centroid is the drawn one
    //  2. the net motion of all cells (area weighted translation + rotation about the center of mass) is removed, so the
    //     plates only move relative to each other
    //  3. the planet's own spin about PlanetAxis' pole is added back (planetSpin, 0 = off); it is common to every plate,
    //     so it changes no relative motion at the borders
    void AssignVelocities()
    {
        plateVelocities.Clear();
        eulerPoles.Clear();
        eulerRates.Clear();

        float size = WorldSettings.Instance.worldSize;
        float margin = eulerPoleMargin * size;
        float minPoleDistance = 0.2f * size;               // a pole sitting on the plate would give an absurd rate

        // per cell data, flat
        var cellList = new List<VoronoiCell>();
        var velocity = new List<Vector2>();
        var weight = new List<float>();

        for (int plate = 0; plate < tectonicPlates.Count; plate++)
        {
            List<VoronoiCell> cells = tectonicPlates[plate];
            Vector2 centroid = Vector2.zero;
            foreach (VoronoiCell cell in cells) centroid += cell.site;
            centroid /= cells.Count;

            Vector2 pole = new Vector2(Random.Range(-margin, size + margin), Random.Range(-margin, size + margin));
            float speed = medianPlateSpeed * Mathf.Exp(plateSpeedSpread * Gaussian());
            float sign = Random.value < 0.5f ? -1f : 1f;
            float rate = sign * speed / Mathf.Max((centroid - pole).magnitude, minPoleDistance);
            eulerPoles.Add(pole);
            eulerRates.Add(rate);

            foreach (VoronoiCell cell in cells)
            {
                Vector2 r = cell.site - pole;
                cellList.Add(cell);
                velocity.Add(new Vector2(-r.y, r.x) * rate);       // w x r
                weight.Add(CellArea(cell));
            }
        }

        // remove net translation and net rotation (area weighted; r is measured from the center of mass)
        float totalWeight = 0f;
        Vector2 center = Vector2.zero, meanVelocity = Vector2.zero;
        for (int i = 0; i < cellList.Count; i++)
        {
            totalWeight += weight[i];
            center += cellList[i].site * weight[i];
            meanVelocity += velocity[i] * weight[i];
        }
        if (totalWeight > 0f)
        {
            center /= totalWeight;
            meanVelocity /= totalWeight;
            float angularMomentum = 0f, inertia = 0f;
            for (int i = 0; i < cellList.Count; i++)
            {
                Vector2 r = cellList[i].site - center, v = velocity[i] - meanVelocity;
                angularMomentum += weight[i] * (r.x * v.y - r.y * v.x);
                inertia += weight[i] * r.sqrMagnitude;
            }
            float netRotation = inertia > 0f ? angularMomentum / inertia : 0f;
            for (int i = 0; i < cellList.Count; i++)
            {
                Vector2 r = cellList[i].site - center;
                velocity[i] = velocity[i] - meanVelocity - new Vector2(-r.y, r.x) * netRotation;
            }
        }

        // optional planet spin about the pole, the same for every plate
        if (planetSpin != 0f)
        {
            Vector2 axisPole = PlanetAxis.Instance.Pole;
            for (int i = 0; i < cellList.Count; i++)
            {
                Vector2 r = cellList[i].site - axisPole;
                velocity[i] += new Vector2(-r.y, r.x) * planetSpin;
            }
        }

        // hand the result to the cells, and keep each plate's area weighted mean vector
        float arrowScale = arrowLengthInCells * Mathf.Sqrt(totalWeight / Mathf.Max(cellList.Count, 1));   // length per unit speed, from the mean cell width
        var plateSum = new Vector2[tectonicPlates.Count];
        var plateWeight = new float[tectonicPlates.Count];
        for (int i = 0; i < cellList.Count; i++)
        {
            cellList[i].SetVelocity(velocity[i], arrowScale);
            plateSum[cellList[i].plateId] += velocity[i] * weight[i];
            plateWeight[cellList[i].plateId] += weight[i];
        }
        for (int plate = 0; plate < tectonicPlates.Count; plate++)
            plateVelocities.Add(plateWeight[plate] > 0f ? plateSum[plate] / plateWeight[plate] : Vector2.zero);
    }

    // polygon area of the cell (corners are relative to the site), used as a weight
    static float CellArea(VoronoiCell cell)
    {
        float a = 0f;
        Vector2[] c = cell.corners;
        for (int i = 0; i < c.Length; i++)
        {
            Vector2 p = c[i], q = c[(i + 1) % c.Length];
            a += p.x * q.y - q.x * p.y;
        }
        return Mathf.Abs(a) * 0.5f;
    }

    // standard normal (Box-Muller) from UnityEngine.Random, so it stays seeded
    static float Gaussian()
    {
        float u1 = Mathf.Max(Random.value, 1e-7f), u2 = Random.value;
        return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
    }

    // two cells are neighbors if their (clipped) polygons share two distinct corners, i.e. an edge of real length
    static bool SharesEdge(VoronoiCell a, VoronoiCell b)
    {
        const float eps = 1e-3f;
        Vector2 first = default;
        int matches = 0;
        foreach (Vector2 pa in a.corners)
        {
            Vector2 wa = a.site + pa;
            foreach (Vector2 pb in b.corners)
            {
                if ((wa - (b.site + pb)).sqrMagnitude > eps * eps) continue;
                if (matches == 0) { first = wa; matches = 1; }
                else if ((wa - first).sqrMagnitude > eps * eps) return true;
                break;
            }
        }
        return false;
    }

    // hues spread evenly over the wheel (stepped by a stride coprime to the plate count so neighbors in
    // index order are far apart in hue), with saturation/value alternating so close hues still differ
    static Color PlateColor(int plate, int plateCount)
    {
        int stride = Mathf.Max(1, Mathf.RoundToInt(plateCount * 0.618f));
        while (GreatestCommonDivisor(stride, plateCount) != 1) stride++;
        float hue = (plate * stride % plateCount) / (float)plateCount;
        float s = (plate % 2 == 0) ? 0.75f : 0.5f;
        float v = (plate % 3 == 0) ? 0.95f : (plate % 3 == 1) ? 0.8f : 0.65f;
        return Color.HSVToRGB(hue, s, v);
    }

    static int GreatestCommonDivisor(int a, int b) { return b == 0 ? a : GreatestCommonDivisor(b, a % b); }

    static int QuadrantIndex(Vector2 p, float quadSize, int grid)
    {
        int x = Mathf.Clamp((int)(p.x / quadSize), 0, grid - 1);
        int y = Mathf.Clamp((int)(p.y / quadSize), 0, grid - 1);
        return y * grid + x;
    }
}
