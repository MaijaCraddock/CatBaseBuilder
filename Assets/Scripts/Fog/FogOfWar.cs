using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

// Fog of war over the tile map. Lives on the TileMap object; TileMap.Generate calls Initialize after every world.
//
// What is hidden: everything starts in fog, drawn flat grey, and every region that is still fogged carries a "[?]" label (FogLabelRenderer).
//
// How it is cleared:
//  - Reveal(tile) clears every tile within revealRadiusTiles (20) of a tile. The robots call it each time they step on a new tile,
//    and the crash site is cleared at the start. Cleared tiles are always visible.
//  - A LAND region becomes completely visible once revealCellShare (40%) of its tiles have been cleared.
//  - An OCEAN region (one whose tiles are mostly water, which includes the always-ocean perimeter) becomes completely visible when its
//    closest land region is revealed; if several land regions are equally close, any one of them is enough.
//
// Drawing: a per-tile fog texture (255 = fog, 0 = clear, with mip levels so it follows the zoom) is read by the Unlit/TileMap shader, and the
// region meshes of the zoomed-out view are tinted grey while fogged (VoronoiCell.SetFogged).
//
// What the robots know: the same mask (FogData, 0 = known) is the one and only copy of "what is known": the explorers' search jobs combine it with a
// robot's own cost table. The fog also keeps the edge of the known area (known tiles that touch the fog) up to date as tiles clear, so nobody rescans
// the map. Gameplay code (gatherers) does not look at the fog: it is only what the player gets to see, and what the explorers can plan with.
public class FogOfWar : MonoBehaviour
{
    [Header("Clearing")]
    [Tooltip("A robot clears every tile within this many tiles of itself, each time it steps on a new tile.")]
    [Min(1f)] public float revealRadiusTiles = 20f;
    [Tooltip("A land region is shown completely once this share of its tiles has been cleared.")]
    [Range(0.05f, 1f)] public float revealCellShare = 0.4f;

    [Header("Look")]
    public bool fogEnabled = true;
    public Color fogColor = new Color(0.50f, 0.50f, 0.53f, 1f);
    public bool showLabels = true;
    public string labelText = "[?]";
    public Color labelColor = new Color(0.22f, 0.22f, 0.25f, 1f);
    [Tooltip("Label size in pixels (scaled per font so capitals match the reference font).")]
    public int labelFontSize = 16;

    TileMap map;
    int res;
    NativeArray<byte> fogData;         // per tile: 255 = fog, 0 = known (this is what the shader and the planner jobs read)
    bool[] tileCleared;
    int[] clearedCount;                // cleared tiles per region
    bool[] cellRevealed;
    bool[] cellIsLand;
    int[] cellBounds;                  // per region: the tile rectangle it lies in (x0, y0, x1, y1), to find its tiles without a list of all of them
    int[][] oceanSources;              // for an ocean region: the land regions that reveal it (the closest ones)
    List<int>[] dependents;            // for a land region: the ocean regions it reveals
    Vector3[] sitePositions;
    Texture2D fogTexture;
    bool dirty;
    float nextUpload;
    int revealedCells;
    byte[] edgeFlags;                  // 1 = a known tile with an unknown 4-neighbour
    int knownVersion, cacheVersion = -1;
    readonly List<int> edgeAll = new List<int>();

    public bool Ready { get { return fogData.IsCreated; } }
    public int RevealedCellCount { get { return revealedCells; } }
    public int CellCount { get { return cellRevealed != null ? cellRevealed.Length : 0; } }

    // for FogLabelRenderer: the regions that are still fogged and where their labels go
    public int KnownVersion { get { return knownVersion; } }
    public int RegionCount { get { return cellRevealed != null ? cellRevealed.Length : 0; } }
    public bool IsRegionRevealed(int region) { return cellRevealed != null && cellRevealed[region]; }
    public Vector2 SiteOf(int region) { return sitePositions[region]; }
    public bool IsSiteKnown(int region)
    {
        int tx = Mathf.Clamp((int)(sitePositions[region].x / map.TileSize), 0, res - 1), ty = Mathf.Clamp((int)(sitePositions[region].y / map.TileSize), 0, res - 1);
        return fogData[ty * res + tx] == 0;
    }

    // The known tiles that touch the fog (read only; rebuilt when something was cleared since).
    public IReadOnlyList<int> EdgeAll { get { RefreshEdgeCache(); return edgeAll; } }

    void RefreshEdgeCache()
    {
        if (cacheVersion == knownVersion || edgeFlags == null) return;
        edgeAll.Clear();
        for (int i = 0; i < edgeFlags.Length; i++) if (edgeFlags[i] != 0) edgeAll.Add(i);
        cacheVersion = knownVersion;
    }

    // one tile becomes known
    void MarkKnown(int i)
    {
        if (fogData[i] == 0) return;
        fogData[i] = 0;
        dirty = true;
        knownVersion++;
        int x = i % res, y = i / res;
        UpdateEdge(i, x, y);
        if (x > 0) UpdateEdge(i - 1, x - 1, y);
        if (x < res - 1) UpdateEdge(i + 1, x + 1, y);
        if (y > 0) UpdateEdge(i - res, x, y - 1);
        if (y < res - 1) UpdateEdge(i + res, x, y + 1);
    }

    void UpdateEdge(int i, int x, int y)
    {
        if (fogData[i] != 0) { edgeFlags[i] = 0; return; }
        bool touchesFog = (x > 0 && fogData[i - 1] != 0) || (x < res - 1 && fogData[i + 1] != 0) || (y > 0 && fogData[i - res] != 0) || (y < res - 1 && fogData[i + res] != 0);
        edgeFlags[i] = (byte)(touchesFog ? 1 : 0);
    }

    // ---- queries ----

    // What a robot knows, whether or not the fog is drawn: a tile is known once it has been cleared (or its region was revealed).
    public bool IsKnown(int tile) { return fogData.IsCreated && fogData[tile] == 0; }
    public NativeArray<byte> FogData { get { return fogData; } }       // 0 = known, 255 = unknown; read only please

    public bool IsTileVisible(int tile) { return !fogEnabled || !fogData.IsCreated || fogData[tile] == 0; }
    public bool IsCellRevealed(int cell) { return !fogEnabled || cellRevealed == null || cellRevealed[cell]; }
    public float ClearedShare(int cell) { return clearedCount == null ? 0f : clearedCount[cell] / (float)Mathf.Max(map.TilesPerCell[cell], 1); }

    // ---- setup ----

    // Called by TileMap.Generate once the tiles, the view and the player base exist. Everything goes back into fog, then the crash site is cleared.
    public void Initialize(TileMap tileMap)
    {
        map = tileMap;
        res = map.Resolution;
        int n = res * res, cellCount = map.Cells.Count;
        if (fogData.IsCreated) fogData.Dispose();
        if (cellCount == 0 || map.Terrain.Length != n) return;

        // where each region lies
        cellBounds = new int[cellCount * 4];
        float ts = map.TileSize;
        for (int c = 0; c < cellCount; c++)
        {
            VoronoiCell cell = map.Cells[c];
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (Vector2 corner in cell.corners)
            {
                Vector3 local = map.transform.InverseTransformPoint(cell.transform.TransformPoint(corner));
                minX = Mathf.Min(minX, local.x); maxX = Mathf.Max(maxX, local.x); minY = Mathf.Min(minY, local.y); maxY = Mathf.Max(maxY, local.y);
            }
            cellBounds[c * 4] = Mathf.Max(0, (int)(minX / ts) - 1);
            cellBounds[c * 4 + 1] = Mathf.Max(0, (int)(minY / ts) - 1);
            cellBounds[c * 4 + 2] = Mathf.Min(res - 1, (int)(maxX / ts) + 1);
            cellBounds[c * 4 + 3] = Mathf.Min(res - 1, (int)(maxY / ts) + 1);
        }

        // land or ocean: a region is land when most of its tiles are
        cellIsLand = new bool[cellCount];
        var landTiles = new int[cellCount];
        for (int i = 0; i < n; i++) if (map.Terrain[i] != (byte)TileTerrainType.Water) landTiles[map.Owner[i]]++;
        for (int c = 0; c < cellCount; c++) cellIsLand[c] = landTiles[c] * 2 > map.TilesPerCell[c] && !map.Cells[c].isPerimeter;

        // the closest land region(s) of every ocean region
        var landCells = new List<int>();
        for (int c = 0; c < cellCount; c++) if (cellIsLand[c]) landCells.Add(c);
        oceanSources = new int[cellCount][];
        dependents = new List<int>[cellCount];
        for (int c = 0; c < cellCount; c++) dependents[c] = new List<int>();
        for (int o = 0; o < cellCount; o++)
        {
            if (cellIsLand[o] || landCells.Count == 0) continue;
            Vector2 site = map.Cells[o].site;
            float best = float.MaxValue;
            foreach (int l in landCells) { float d = (map.Cells[l].site - site).sqrMagnitude; if (d < best) best = d; }
            var closest = new List<int>();
            foreach (int l in landCells) if ((map.Cells[l].site - site).sqrMagnitude <= best * 1.0001f + 1e-12f) closest.Add(l);   // equal distances are all kept
            oceanSources[o] = closest.ToArray();
            foreach (int l in closest) dependents[l].Add(o);
        }

        sitePositions = new Vector3[cellCount];
        for (int c = 0; c < cellCount; c++) sitePositions[c] = map.Cells[c].site;

        // everything in fog
        fogData = new NativeArray<byte>(n, Allocator.Persistent);
        for (int i = 0; i < n; i++) fogData[i] = 255;
        tileCleared = new bool[n];
        edgeFlags = new byte[n];
        knownVersion++;
        clearedCount = new int[cellCount];
        cellRevealed = new bool[cellCount];
        revealedCells = 0;
        for (int c = 0; c < cellCount; c++) map.Cells[c].SetFogged(fogEnabled, fogColor);

        if (fogTexture == null || fogTexture.width != res)
        {
            if (fogTexture != null) Destroy(fogTexture);
            // one byte per tile, linear (it is data, not a color), with a mip chain so the shader can follow the zoom: a coarser level is the share of fog
            fogTexture = new Texture2D(res, res, TextureFormat.R8, true, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "Tile Fog" };
        }
        PushMaterial();

        PlayerBase playerBase = map.PlayerBase;
        if (playerBase != null) Reveal(playerBase.Center.x, playerBase.Center.y);
        Upload();
    }

    void PushMaterial()
    {
        Material material = map.TileMaterial;
        if (material == null) return;
        material.SetTexture("_FogTex", fogTexture);
        material.SetColor("_FogColor", fogColor);
        material.SetFloat("_FogOn", fogEnabled ? 1f : 0f);
    }

    // ---- clearing ----

    public void Reveal(int tile) { Reveal(tile % res, tile / res); }

    // Clears the tiles within revealRadiusTiles of (cx, cy), and reveals the regions that thereby reach their share.
    public void Reveal(int cx, int cy)
    {
        if (!fogData.IsCreated) return;
        int r = Mathf.CeilToInt(revealRadiusTiles);
        float r2 = revealRadiusTiles * revealRadiusTiles;
        int y0 = Mathf.Max(cy - r, 0), y1 = Mathf.Min(cy + r, res - 1), x0 = Mathf.Max(cx - r, 0), x1 = Mathf.Min(cx + r, res - 1);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy > r2) continue;
                int i = y * res + x;
                if (tileCleared[i]) continue;
                tileCleared[i] = true;
                MarkKnown(i);
                int cell = map.Owner[i];
                clearedCount[cell]++;
                if (!cellRevealed[cell] && cellIsLand[cell] && clearedCount[cell] >= revealCellShare * map.TilesPerCell[cell]) RevealCell(cell);
            }
    }

    // a whole region becomes visible; a land region also reveals the ocean regions it is the closest land of
    void RevealCell(int cell)
    {
        if (cellRevealed[cell]) return;
        cellRevealed[cell] = true;
        revealedCells++;
        for (int y = cellBounds[cell * 4 + 1]; y <= cellBounds[cell * 4 + 3]; y++)
            for (int x = cellBounds[cell * 4]; x <= cellBounds[cell * 4 + 2]; x++)
            {
                int i = y * res + x;
                if (map.Owner[i] == cell) MarkKnown(i);
            }
        map.Cells[cell].SetFogged(false, fogColor);
        dirty = true;
        if (cellIsLand[cell])
            foreach (int ocean in dependents[cell]) RevealCell(ocean);
    }

    [ContextMenu("Reveal everything")]
    public void RevealAll()
    {
        if (!fogData.IsCreated) return;
        for (int c = 0; c < cellRevealed.Length; c++) RevealCell(c);
        Upload();
    }

    // ---- showing it ----

    void Start()
    {
        GameInput.GetOrCreate().OnToggleFogAction += GameInput_OnToggleFogAction;
    }

    void GameInput_OnToggleFogAction(object sender, System.EventArgs e) { SetEnabled(!fogEnabled); }

    void Update()
    {
        if (fogData.IsCreated && dirty && Time.unscaledTime >= nextUpload) Upload();
    }

    void Upload()
    {
        if (!fogData.IsCreated || fogTexture == null) return;
        fogTexture.SetPixelData(fogData, 0);
        fogTexture.Apply(true, false);                      // true: rebuild the mip levels
        dirty = false;
        nextUpload = Time.unscaledTime + 0.08f;
    }

    public void SetEnabled(bool enabledNow)
    {
        fogEnabled = enabledNow;
        if (!fogData.IsCreated) return;
        for (int c = 0; c < cellRevealed.Length; c++) map.Cells[c].SetFogged(fogEnabled && !cellRevealed[c], fogColor);
        PushMaterial();
    }

    void OnValidate() { if (Application.isPlaying && fogData.IsCreated) SetEnabled(fogEnabled); }

    void OnDestroy()
    {
        if (GameInput.Instance != null) GameInput.Instance.OnToggleFogAction -= GameInput_OnToggleFogAction;
        if (fogTexture != null) Destroy(fogTexture);
        if (fogData.IsCreated) fogData.Dispose();
    }
}
