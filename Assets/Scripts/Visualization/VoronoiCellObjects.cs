using System.Collections.Generic;
using UnityEngine;

public class VoronoiCellObjects : MonoBehaviour
{
    [Header("Appearance")]
    public Shader shader;
    public float perimeterWidth = 0.01f;
    public Color perimeterColor = new Color(0.05f, 0.05f, 0.08f, 1f);
    [Tooltip("Nothing uses physics (picking reads the tile arrays), so the 2000+ mesh colliders only cost cooking time and memory. Off by default.")]
    public bool addColliders = false;
    public bool fitCamera = true;
    [Tooltip("Tectonic view overlay: radius of the pole marker and width of the equator band (positions come from PlanetAxis).")]
    public float poleRadius = 0.4f;
    public float equatorWidth = 0.3f;
    public enum ViewMode { Voronoi, Tectonic, Boundaries, Crust, Heightmap, Tiles }
    [Tooltip("Voronoi: one color per cell. Tectonic: one color per plate. Boundaries: converging (orange) and diverging (navy) borders on a neutral base. Crust: continental vs oceanic plates. Heightmap: ocean depth and land elevation. Tiles: the tile grid, one pixel per tile, colored by the owning region. T cycles through them in play mode.")]
    public ViewMode viewMode = ViewMode.Voronoi;

    Material material;
    public Material CellMaterial { get { return material; } }          // the one material every region mesh shares
    GameObject guides;
    string status = "";

    
    void Start()
    {
        // zoom and pan the map with the mouse (MapCamera); added here if the scene's camera does not have it yet
        if (fitCamera && Camera.main != null && Camera.main.orthographic && Camera.main.GetComponent<MapCamera>() == null)
            Camera.main.gameObject.AddComponent<MapCamera>();
        if (GetComponent<FontSettings>() == null) gameObject.AddComponent<FontSettings>();                         // which font each kind of text uses
        if (GetComponent<TileInspector>() == null) gameObject.AddComponent<TileInspector>();       // left click a tile to see what it is
        if (GetComponent<PointOfInterestMarkers>() == null) gameObject.AddComponent<PointOfInterestMarkers>();   // markers for the points of interest
        if (GetComponent<FogOfWar>() == null) gameObject.AddComponent<FogOfWar>();
        if (GetComponent<FogLabelRenderer>() == null) gameObject.AddComponent<FogLabelRenderer>();                // the [?] labels, drawn by the GPU
        if (GetComponent<SettingsMenu>() == null) gameObject.AddComponent<SettingsMenu>();                        // Esc / the Settings button                               // everything unexplored is hidden
        if (GetComponent<BarbarianManager>() == null) gameObject.AddComponent<BarbarianManager>();                // wandering barbarian tribes
        if (GetComponent<BarbarianRenderer>() == null) gameObject.AddComponent<BarbarianRenderer>();
        if (GetComponent<VoronoiGridOverlay>() == null) gameObject.AddComponent<VoronoiGridOverlay>();
        if (GetComponent<RobotManager>() == null) gameObject.AddComponent<RobotManager>();                       // gathering robots and their temporary button
        GameInput input = GameInput.GetOrCreate();
        input.OnRegenerateAction += GameInput_OnRegenerateAction;
        input.OnCycleViewAction += GameInput_OnCycleViewAction;
        input.OnCycleTileLayerAction += GameInput_OnCycleTileLayerAction;
        Generate();
    }

    void OnDestroy()
    {
        if (GameInput.Instance == null) return;
        GameInput.Instance.OnRegenerateAction -= GameInput_OnRegenerateAction;
        GameInput.Instance.OnCycleViewAction -= GameInput_OnCycleViewAction;
        GameInput.Instance.OnCycleTileLayerAction -= GameInput_OnCycleTileLayerAction;
    }

    // R: a new seed and a new world
    void GameInput_OnRegenerateAction(object sender, System.EventArgs e)
    {
        WorldSettings.Instance.SetSeed();
        WorldNoise.Instance.SetOffsets();
        Generate();
    }

    // T: next view
    void GameInput_OnCycleViewAction(object sender, System.EventArgs e)
    {
        viewMode = (ViewMode)(((int)viewMode + 1) % System.Enum.GetValues(typeof(ViewMode)).Length);
        if (material != null) PushMaterialSettings();
    }

    // Y: next tile layer in the Tiles view
    void GameInput_OnCycleTileLayerAction(object sender, System.EventArgs e)
    {
        TileMap tm = GetComponent<TileMap>();
        if (tm != null) tm.CycleLayer();
    }

    GUIStyle statusStyle;
    int statusStyleVersion = -1;

    // {view} is replaced with the current view mode, so the label follows the T key between generations
    void OnGUI()
    {
        if (ShipScreen.IsOpen) return;                    // the ship screen covers the world
        TileMap tm = GetComponent<TileMap>();
        string text = status.Replace("{view}", viewMode.ToString()).Replace("{layer}", tm != null ? tm.layer.ToString() : "");
        if (statusStyle == null || statusStyleVersion != FontSettings.Version)
        {
            statusStyle = new GUIStyle(GUI.skin.label) { wordWrap = false, clipping = TextClipping.Overflow };
            if (FontSettings.Instance != null) FontSettings.Instance.StyleDescriptor(statusStyle, 16);
            statusStyleVersion = FontSettings.Version;
        }
        GUI.Label(new Rect(10, 10, 1900, 28), text, statusStyle);
    }

    // live tweaking from the inspector while playing
    void OnValidate() { if (material != null) PushMaterialSettings(); }



    // Builds a world. A map whose player cannot crash land (no spot 15 tiles from water on a continent in a free corner, see
    // PlayerSpawn) is thrown away and the next seed is tried; the seed shown is the one that was kept. The same starting seed
    // always ends on the same world.
    [ContextMenu("Regenerate")]
    public void Generate()
    {
        TileMap tm = GetComponent<TileMap>();
        int limit = tm != null ? tm.spawnDiscardLimit : 1;
        int discarded = 0;
        string firstReason = "";
        for (int attempt = 0; attempt < limit; attempt++)
        {
            GenerateOnce();
            if (tm == null || tm.SpawnFound) break;
            if (discarded == 0) firstReason = tm.SpawnReport;
            discarded++;
            Debug.Log("Seed " + WorldSettings.Instance.seed + " discarded: " + tm.SpawnReport);
            if (attempt == limit - 1) { Debug.LogWarning("No map with a valid crash site in " + limit + " seeds; keeping seed " + WorldSettings.Instance.seed + " without a player."); break; }
            WorldSettings.Instance.SetSeed();
            WorldNoise.Instance.SetOffsets();
        }
        if (discarded > 0 && tm != null && tm.SpawnFound) status += " | " + discarded + " map(s) discarded (" + firstReason + ")";
        else if (tm != null && !tm.SpawnFound) status += " | NO CRASH SITE";
    }

    // how long each stage of the last world took
    public string Timings { get; private set; } = "";

    void GenerateOnce()
    {
        var stages = new StageTimer();
        RobotManager robotManager = GetComponent<RobotManager>();
        if (robotManager != null) robotManager.Clear();
        BarbarianManager barbarians = GetComponent<BarbarianManager>();
        if (barbarians != null) barbarians.Clear();
        Clear();
        stages.Lap("clear");
        //Select sites from a Poisson Disc sample
        List<Vector2> sites = PoissonDiscSampler.GenerateN(WorldSettings.Instance.worldSize, WorldSettings.Instance.worldSize, WorldSettings.Instance.siteCount);
        //create voronoi from sites, with play area as bounding box
        stages.Lap("poisson sites");
        DCEL diagram = new Voronoi().GenerateVoronoiDiagram(sites, new Vector2(WorldSettings.Instance.worldSize, WorldSettings.Instance.worldSize), new Vector2(0, 0));
        stages.Lap("voronoi");
        
        EnsureMaterial();

        Vector2 areaMin = new Vector2(0, 0), areaMax = new Vector2(WorldSettings.Instance.worldSize, WorldSettings.Instance.worldSize);
        int built = 0;
        for (int id = 0; id < diagram.faceList.Count; id++)
        {
            Face face = diagram.faceList[id];
            // cells on the outside of the diagram can have corners thousands of units away, so clip to the play area
            List<Vector2> poly = CellClip.ClipToRect(CellClip.Boundary(face), areaMin, areaMax);
            if (poly == null) continue;
            CreateCell(id, face, poly);
            built++;
        }
        stages.Lap("cell objects");
        GetComponent<Tectonics>().GenerateTectonics(transform);
        stages.Lap("tectonics");
        Heightmap heightmap = GetComponent<Heightmap>();
        if (heightmap != null) heightmap.Generate();
        stages.Lap("heightmap");
        TileMap tileMap = GetComponent<TileMap>();
        if (tileMap != null)
        {
            var regions = new List<VoronoiCell>();
            for (int i = 0; i < transform.childCount; i++)
            {
                VoronoiCell region = transform.GetChild(i).GetComponent<VoronoiCell>();
                if (region != null && region.face != null) regions.Add(region);
            }
            tileMap.Generate(regions, WorldSettings.Instance.worldSize);
        }
        stages.Lap("tile map");
        if (barbarians != null) barbarians.Generate();
        stages.Lap("barbarians");
        BuildGuides();
        UpdateArrows();
        FitCamera();
        stages.Lap("guides");
        Timings = stages.ToString() + (tileMap != null ? "  [tile map: " + tileMap.Timings + "]" : "");
        status = $"seed {WorldSettings.Instance.seed} | {built} cell objects | R = new seed | T = toggle view ({{view}})"
               + (heightmap != null ? " | " + heightmap.Summary : "")
               + (tileMap != null ? " | Y = tile layer ({layer}) | " + tileMap.TerrainSummary + " | " + tileMap.SpawnReport : "");
    }

    void CreateCell(int id, Face face, List<Vector2> poly)
    {
        Vector2 site = face.site;

        var go = new GameObject("Cell " + id, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(transform, false);
        go.transform.localPosition = new Vector3(site.x, site.y, 0f);

        // corners relative to the site, because the object's origin is the site
        var local = new List<Vector2>(poly.Count);
        foreach (Vector2 corner in poly) local.Add(corner - site);

        Mesh mesh = BuildMesh(local);
        mesh.name = go.name;
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = material;

        var cell = go.AddComponent<VoronoiCell>();
        cell.Init(id, face, site, local, CellColor(id), Hash((uint)WorldSettings.Instance.seed, (uint)id));

        if (addColliders) go.AddComponent<MeshCollider>().sharedMesh = mesh;
    }

    // a fan of triangles (center, a, b) for every edge a -> b. The cell is convex, so the fan tiles it exactly.
    // Each triangle gets its own 3 vertices because the shader data differs per triangle:
    //   uv.y: 0 at the center, 1 along the cell's edge uv.z: distance from the center to that edge
    // uv.y is linear across the triangle, so (1 - uv.y) * uv.z is the distance from a pixel to the perimeter
    static Mesh BuildMesh(List<Vector2> local)
    {
        var verts = new List<Vector3>();
        var uvs = new List<Vector3>();
        var tris = new List<int>();

        Vector2 center = CellClip.Center(local);
        int n = local.Count;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = local[i], b = local[(i + 1) % n];
            Vector2 ab = b - a;
            float len = ab.magnitude;
            if (len < 1e-6f) continue;                                      // zero length edge, nothing to draw

            float h = Mathf.Abs(ab.x * (center.y - a.y) - ab.y * (center.x - a.x)) / len;

            int i0 = verts.Count;
            verts.Add(new Vector3(center.x, center.y, 0)); uvs.Add(new Vector3(0, 0, h));
            verts.Add(new Vector3(a.x, a.y, 0));           uvs.Add(new Vector3(0, 1, h));
            verts.Add(new Vector3(b.x, b.y, 0));           uvs.Add(new Vector3(0, 1, h));
            tris.Add(i0); tris.Add(i0 + 1); tris.Add(i0 + 2);
        }

        var mesh = new Mesh();
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // a different color for every cell: hue, saturation and value each step by an irrational amount (the R3
    // low discrepancy sequence), so no two cells share a color and neighbors end up well separated.
    // fractional parts are taken in double so the colors stay distinct for large cell counts
    public static Color CellColor(int id)
    {
        float h = Fraction(0.5 + id * 0.8191725133961645);
        float s = 0.45f + 0.35f * Fraction(0.5 + id * 0.6710436067037893);
        float v = 0.70f + 0.25f * Fraction(0.5 + id * 0.5497004779019703);
        return Color.HSVToRGB(h, s, v);
    }

    static float Fraction(double x) { return (float)(x - System.Math.Floor(x)); }

    static uint Hash(uint a, uint b)
    {
        unchecked
        {
            uint h = (a ^ 0x9E3779B1u) * 0x85EBCA6Bu + b * 0xC2B2AE35u + 0x165667B1u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
            return h;
        }
    }

    void EnsureMaterial()
    {
        if (material == null)
            material = new Material(shader != null ? shader : Shader.Find("Unlit/VoronoiCell"));
        PushMaterialSettings();
    }

    void PushMaterialSettings()
    {
        material.SetFloat("_EdgeWidth", perimeterWidth);
        material.SetColor("_EdgeColor", perimeterColor);
        material.SetFloat("_Mode", (float)viewMode);
        UpdateArrows();
    }

    // plate movement arrows are only shown in the tectonic plate view
    void UpdateArrows()
    {
        bool show = viewMode == ViewMode.Tectonic || viewMode == ViewMode.Boundaries;   // the plate motion views
        if (guides != null) guides.SetActive(show);
        TileMap tileMap = GetComponent<TileMap>();
        if (tileMap != null) tileMap.SetViewVisible(viewMode == ViewMode.Tiles);
        for (int i = 0; i < transform.childCount; i++)
        {
            VoronoiCell cell = transform.GetChild(i).GetComponent<VoronoiCell>();
            if (cell != null) cell.SetArrowVisible(show);
        }
    }

    // Semi-transparent equator band and pole marker, shown in the tectonic view. They live on their own root
    // object (not under this one) so Clear() and the cell child order are not affected.
    void BuildGuides()
    {
        if (guides != null) DestroyAny(guides);
        PlanetAxis axis = PlanetAxis.Instance;
        guides =new GameObject("Tectonic Guides");
        const float z = -0.5f;
        Material equatorMat = new Material(Shader.Find("Sprites/Default")) { color = new Color(0.1f, 0.85f, 1f, 0.4f) };
        Material poleMat = new Material(Shader.Find("Sprites/Default")) { color = new Color(1f, 1f, 1f, 0.5f) };

        // equator: the part of the equator line that lies on the board
        if (axis != null && axis.TryGetEquatorSegment(out Vector2 eqStart, out Vector2 eqEnd))
        {
            var eq = new GameObject("Equator").AddComponent<LineRenderer>();
            eq.transform.SetParent(guides.transform, false);
            eq.useWorldSpace = true;
            eq.sharedMaterial = equatorMat;
            eq.startWidth = eq.endWidth = equatorWidth;
            eq.numCapVertices = 0;
            eq.positionCount = 2;
            eq.SetPosition(0, transform.TransformPoint(new Vector3(eqStart.x, eqStart.y, z)));
            eq.SetPosition(1, transform.TransformPoint(new Vector3(eqEnd.x, eqEnd.y, z)));
        }
        if (axis == null) return;

        // pole: a filled disc
        Vector2 p = axis.Pole;
        var verts = new List<Vector3> { Vector3.zero };
        var tris = new List<int>();
        const int segments = 32;
        for (int i = 0; i < segments; i++)
        {
            float a = i * Mathf.PI * 2f / segments;
            verts.Add(new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f) * poleRadius);
            tris.Add(0); tris.Add(1 + i); tris.Add(1 + (i + 1) % segments);
        }
        var mesh = new Mesh { name = "Pole" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        var pole = new GameObject("Pole", typeof(MeshFilter), typeof(MeshRenderer));
        pole.transform.SetParent(guides.transform, false);
        pole.transform.position = transform.TransformPoint(new Vector3(p.x, p.y, z));
        pole.GetComponent<MeshFilter>().sharedMesh = mesh;
        pole.GetComponent<MeshRenderer>().sharedMaterial = poleMat;
    }

    void Clear()
    {
        if (guides != null) { DestroyAny(guides); guides = null; }
        TileMap tileMapToClear = GetComponent<TileMap>();
        if (tileMapToClear != null) tileMapToClear.Clear();
        GetComponent<Tectonics>().ClearTectonics();
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            GameObject child = transform.GetChild(i).gameObject;
            MeshFilter filter = child.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null) DestroyAny(filter.sharedMesh);   // meshes are not freed with the object
            // Destroy is deferred to the end of the frame while playing. Detach first, so the old cells are no longer
            // children (and not seen by Tectonics or the cell-index lookups) while the new ones are built this frame.
            child.transform.SetParent(null, false);
            DestroyAny(child);
        }
    }

    static void DestroyAny(Object o)
    {
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }

    void FitCamera()
    {
        Camera cam = Camera.main;
        if (!fitCamera || cam == null || !cam.orthographic) return;

        Vector3 center = transform.TransformPoint(new Vector3(WorldSettings.Instance.worldSize * 0.5f, WorldSettings.Instance.worldSize * 0.5f, 0f));
        cam.transform.position = new Vector3(center.x, center.y, -10f);
        cam.orthographicSize = Mathf.Max(WorldSettings.Instance.worldSize * 0.5f, WorldSettings.Instance.worldSize * 0.5f / cam.aspect) * 1.05f;
    }
}
