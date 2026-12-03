using System;
using System.Collections.Generic;
using UnityEngine;

// Left click a tile to see what it is. A small panel appears next to the clicked tile, with a square marking the tile.
// The panel stays attached to the tile (it follows panning and zooming and is hidden if the tile leaves the screen), shows
// fresh values when the world is regenerated, and goes away when you click outside the board.
//
// Zoomed far out (the tiles have faded into the flat regions) a click picks the whole Voronoi region instead: its outline is
// drawn and the panel describes the averages over its tiles. The mode follows the zoom, so zooming out turns a tile selection
// into a selection of the region that tile belongs to.
//
// It is plain IMGUI on purpose: one component, no prefabs or canvas. The click arrives through GameInput like every other
// input. Lives on the same GameObject as TileMap (VoronoiCellObjects adds it if it is missing).
public class TileInspector : MonoBehaviour
{
    [Tooltip("Width of the panel in pixels.")]
    public float panelWidth = 250f;
    [Tooltip("Color of the square drawn around the selected tile.")]
    public Color selectionColor = new Color(1f, 0.9f, 0.2f, 1f);

    TileMap tileMap;
    bool hasSelection;
    int selectedX, selectedY;
    [Tooltip("Below this share of tile visibility (see TileMap.TileAlpha) a selection is a whole region, not a tile.")]
    [Range(0f, 1f)] public float regionModeBelowTileAlpha = 0.5f;
    int statsRegion = -1; float statsStamp; List<string> statsLines = new List<string>();
    Texture2D white, softLine;
    GUIStyle boxStyle, titleStyle, lineStyle;
    int styleVersion = -1;

    public bool HasSelection { get { return hasSelection; } }
    public bool RegionMode { get { return tileMap != null && tileMap.TileAlpha < regionModeBelowTileAlpha; } }
    public Vector2Int SelectedTile { get { return new Vector2Int(selectedX, selectedY); } }

    bool pointerOverUi;                                               // sampled once a frame: asking from inside the input callback is unreliable

    void Update()
    {
        pointerOverUi = UnityEngine.EventSystems.EventSystem.current != null && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();
    }

    void Start()
    {
        tileMap = GetComponent<TileMap>();
        GameInput.GetOrCreate().OnSelectAction += GameInput_OnSelectAction;
    }

    void OnDestroy()
    {
        if (GameInput.Instance != null) GameInput.Instance.OnSelectAction -= GameInput_OnSelectAction;
        if (white != null) Destroy(white);
    }

    // left click: select the tile under the pointer, or clear the selection when the pointer is not over the board
    void GameInput_OnSelectAction(object sender, EventArgs e)
    {
        GameInput input = GameInput.Instance;
        // a click on a UI button, panel or list is not a tile click (asked of the UI right now, not from last frame's flag), nor is any click on the ship screen
        if (pointerOverUi || ShipScreen.IsOpen || (input != null && UiKit.IsOverUi(input.GetPointerPosition()))) return;
        Camera cam = Camera.main;
        if (input == null || cam == null || tileMap == null || !tileMap.HasMap || !input.IsPointerInsideScreen()) { hasSelection = false; return; }

        Vector2 pointer = input.GetPointerPosition();
        Vector3 world = cam.ScreenToWorldPoint(new Vector3(pointer.x, pointer.y, 0f));
        Vector3 local = transform.InverseTransformPoint(world);                  // the tile map lives in the board's own space
        RobotManager robots = GetComponent<RobotManager>();
        if (tileMap.TryWorldToTile(new Vector2(local.x, local.y), out int x, out int y))
        {
            Select(x, y);
            if (robots != null)
            {
                float tilesPerPixel = 2f * cam.orthographicSize / Mathf.Max(cam.pixelHeight, 1) / tileMap.TileSize;
                robots.Select(robots.FindRobotNear(x, y, Mathf.Max(1.5f, 14f * tilesPerPixel)));   // a robot within a few pixels of the click
            }
        }
        else { hasSelection = false; if (robots != null) robots.Select(null); }
    }

    public void Select(int x, int y)
    {
        hasSelection = true;
        selectedX = x;
        selectedY = y;
    }

    public void Clear() { hasSelection = false; }

    // The lines of the panel, first line is the title. Reads the current tile arrays, so it is never stale.
    public List<string> Describe()
    {
        var lines = new List<string>();
        if (!hasSelection || tileMap == null || !tileMap.HasMap || selectedX < 0 || selectedY < 0 || selectedX >= tileMap.Resolution || selectedY >= tileMap.Resolution) return lines;

        RobotManager robotsHere = GetComponent<RobotManager>();
        if (robotsHere != null && robotsHere.Selected != null)
        {
            lines.AddRange(robotsHere.Selected.Describe().Split('\n'));
            lines.Add("");
        }
        if (RegionMode) { lines.AddRange(DescribeRegion()); return lines; }
        int i = tileMap.IndexOf(selectedX, selectedY);
        VoronoiCell region = tileMap.OwnerCell(selectedX, selectedY);
        FogOfWar fog = GetComponent<FogOfWar>();
        if (fog != null && fog.Ready && fog.fogEnabled)                    // what the fog hides cannot be inspected
        {
            if (RegionMode && !fog.IsCellRevealed(region.cellId)) { lines.Add("Region " + region.cellId); lines.Add("[?] Unexplored"); lines.Add(Mathf.RoundToInt(fog.ClearedShare(region.cellId) * 100f) + "% cleared"); return lines; }
            if (!RegionMode && !fog.IsTileVisible(i)) { lines.Add("Tile " + selectedX + ", " + selectedY); lines.Add("[?] Unexplored"); return lines; }
        }
        bool haveValues = tileMap.Terrain.Length == tileMap.Owner.Length;

        lines.Add("Tile " + selectedX + ", " + selectedY);
        if (haveValues)
        {
            var terrain = (TileTerrainType)tileMap.Terrain[i];
            lines.Add("Terrain: " + terrain);
            lines.Add("Biome: " + tileMap.ActiveBiomeTable.NameOf(tileMap.Biome[i]));
            int feature = tileMap.Feature.Length == tileMap.Owner.Length ? tileMap.Feature[i] : 0;
            if (feature == TileMap.CraterFeature || feature == TileMap.ShipFeature)
            {
                lines.Add(tileMap.FeatureName(feature) + " (player's crash site)");
                PlayerBase pb = tileMap.PlayerBase;
                if (pb != null) lines.Add(pb.clearance.ToString("F0") + " tiles from water");
            }
            else if (feature >= TileMap.PoiFeatureBase)
            {
                foreach (PointOfInterest poi in tileMap.PointsOfInterest)
                    if (poi.Contains(selectedX, selectedY))
                    {
                        lines.Add(poi.type.Describe(poi));
                        lines.Add("Footprint from tile " + poi.x + ", " + poi.y + (poi.inOcean ? "  (at sea)" : poi.continentId >= 0 ? "  (continent " + poi.continentId + ")" : ""));
                        break;
                    }
            }
            else if (feature > 0) lines.Add("Resource: " + tileMap.FeatureName(feature) + ", amount " + tileMap.FeatureAmount[i].ToString("N0") + " of " + tileMap.FeatureCapacity[i].ToString("N0"));

            float feet = tileMap.ElevationFeet(i);
            lines.Add(terrain == TileTerrainType.Water
                ? "Depth: " + Mathf.Abs(feet).ToString("N0") + " ft below sea level"
                : "Elevation: " + feet.ToString("N0") + " ft above sea level");
            lines.Add("Temperature: " + tileMap.Temperature[i].ToString("F2") + "   Rainfall: " + tileMap.Precipitation[i].ToString("F2"));

            int landmass = tileMap.LandmassOf.Length == tileMap.Owner.Length ? tileMap.LandmassOf[i] : -1;
            lines.Add("Landmass: " + (landmass >= 0 ? landmass.ToString() : "-"));
        }
        string crust = region.isContinental ? "continental " + region.continentId : "oceanic";
        lines.Add("Region " + region.cellId + "  Plate " + region.plateId + "  Crust: " + crust);
        if (region.isPerimeter) lines.Add("Region on the board edge (always ocean)");
        else if (region.isStrait) lines.Add("Region is a strait between continents");
        return lines;
    }

    // The averages over every tile of the selected region. Cached until the world is regenerated, since it scans the tile arrays.
    List<string> DescribeRegion()
    {
        var lines = new List<string>();
        VoronoiCell region = tileMap.OwnerCell(selectedX, selectedY);
        FogOfWar regionFog = GetComponent<FogOfWar>();
        if (regionFog != null && regionFog.Ready && regionFog.fogEnabled && !regionFog.IsCellRevealed(region.cellId))
            return new List<string> { "Region " + region.cellId, "[?] Unexplored", Mathf.RoundToInt(regionFog.ClearedShare(region.cellId) * 100f) + "% cleared" };
        if (statsRegion == region.cellId && statsStamp == tileMap.TerrainMilliseconds && statsLines.Count > 0) return statsLines;

        int n = tileMap.Owner.Length, count = 0, landCount = 0;
        var featureTotals = new long[256];
        bool haveFeatures = tileMap.Feature.Length == n;
        double temp = 0, rain = 0, elevSum = 0, waterSum = 0; float maxElev = float.MinValue;
        int biomes = tileMap.ActiveBiomeTable.Count;
        var biomeTiles = new int[Mathf.Max(biomes, 1)]; var terrainTiles = new int[6];
        bool values = tileMap.Terrain.Length == n;
        int cellId = region.cellId;
        for (int i = 0; i < n; i++)
        {
            if (tileMap.Owner[i] != cellId) continue;
            count++;
            if (!values) continue;
            float ft = tileMap.ElevationFeet(i);
            temp += tileMap.Temperature[i]; rain += tileMap.Precipitation[i];
            if (tileMap.Terrain[i] != (byte)TileTerrainType.Water) { landCount++; elevSum += ft; if (ft > maxElev) maxElev = ft; }
            else waterSum += ft;
            if (tileMap.Biome[i] < biomeTiles.Length) biomeTiles[tileMap.Biome[i]]++;
            terrainTiles[tileMap.Terrain[i]]++;
            if (haveFeatures && tileMap.Feature[i] > 0 && tileMap.Feature[i] < TileMap.PoiFeatureBase) featureTotals[tileMap.Feature[i]] += tileMap.FeatureAmount[i];
        }

        lines.Add("Region " + cellId + "  (" + count + " tiles)");
        if (values && count > 0)
        {
            int topBiome = 0, topTerrain = 0;
            for (int b = 0; b < biomeTiles.Length; b++) if (biomeTiles[b] > biomeTiles[topBiome]) topBiome = b;
            for (int k = 0; k < 6; k++) if (terrainTiles[k] > terrainTiles[topTerrain]) topTerrain = k;
            lines.Add("Biome: " + tileMap.ActiveBiomeTable.NameOf(topBiome) + " (" + Mathf.RoundToInt(100f * biomeTiles[topBiome] / count) + "%)");
            lines.Add("Terrain: " + (TileTerrainType)topTerrain + " (" + Mathf.RoundToInt(100f * terrainTiles[topTerrain] / count) + "%)");
            lines.Add("Land: " + Mathf.RoundToInt(100f * landCount / count) + "% of the region");
            if (landCount * 2 >= count)
            {
                lines.Add("Avg elevation: " + (elevSum / landCount).ToString("N0") + " ft");
                lines.Add("Highest: " + maxElev.ToString("N0") + " ft");
            }
            else lines.Add("Avg depth: " + (-waterSum / Mathf.Max(count - landCount, 1)).ToString("N0") + " ft");
            lines.Add("Avg temperature: " + (temp / count).ToString("F2"));
            lines.Add("Avg rainfall: " + (rain / count).ToString("F2"));
            var top = new List<int>();
            for (int f = 1; f < TileMap.PoiFeatureBase; f++) if (featureTotals[f] > 0) top.Add(f);
            top.Sort((a, b) => featureTotals[b].CompareTo(featureTotals[a]));
            for (int k = 0; k < Mathf.Min(top.Count, 3); k++) lines.Add(tileMap.FeatureName(top[k]) + ": " + featureTotals[top[k]].ToString("N0"));
            foreach (PointOfInterest poi in tileMap.PointsOfInterest)
                if (tileMap.Owner[poi.Center.y * tileMap.Resolution + poi.Center.x] == cellId) lines.Add("Point of interest: " + poi.type.displayName);
        }
        string crust = region.isContinental ? "continental " + region.continentId : "oceanic";
        lines.Add("Plate " + region.plateId + "  Crust: " + crust);
        if (region.isPerimeter) lines.Add("On the board edge (always ocean)");
        else if (region.isStrait) lines.Add("A strait between continents");
        statsRegion = region.cellId; statsStamp = tileMap.TerrainMilliseconds; statsLines = lines;
        return lines;
    }

    // outline of the selected region, in GUI space
    void DrawRegionOutline(VoronoiCell region)
    {
        Camera cam = Camera.main;
        Vector2[] c = region.corners;
        if (c == null || c.Length < 3) return;
        Vector2 prev = ToGui(cam, region.transform.TransformPoint(new Vector3(c[c.Length - 1].x, c[c.Length - 1].y, 0f)));
        for (int k = 0; k < c.Length; k++)
        {
            Vector2 cur = ToGui(cam, region.transform.TransformPoint(new Vector3(c[k].x, c[k].y, 0f)));
            DrawLine(prev, cur, new Color(0f, 0f, 0f, 0.9f), 5f);
            prev = cur;
        }
        prev = ToGui(cam, region.transform.TransformPoint(new Vector3(c[c.Length - 1].x, c[c.Length - 1].y, 0f)));
        for (int k = 0; k < c.Length; k++)
        {
            Vector2 cur = ToGui(cam, region.transform.TransformPoint(new Vector3(c[k].x, c[k].y, 0f)));
            DrawLine(prev, cur, selectionColor, 3f);
            prev = cur;
        }
    }

    static Vector2 ToGui(Camera cam, Vector3 world)
    {
        Vector3 s = cam.WorldToScreenPoint(world);
        return new Vector2(s.x, Screen.height - s.y);
    }

    void DrawLine(Vector2 a, Vector2 b, Color color, float width)
    {
        Vector2 d = b - a; float len = d.magnitude;
        if (len < 0.01f) return;
        Matrix4x4 old = GUI.matrix; Color oldColor = GUI.color;
        GUI.color = color;
        GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
        // the line texture fades out across its last pixel on each side (bilinear), which antialiases the diagonal edges;
        // it is one pixel wider on each side to hold the fade, and the ends overlap by a pixel so corners stay closed
        float soft = width + 2f;
        GUI.DrawTexture(new Rect(a.x - 1f, a.y - soft * 0.5f, len + 2f, soft), softLine);
        GUI.matrix = old; GUI.color = oldColor;
    }

    void OnGUI()
    {
        if (ShipScreen.IsOpen) return;
        RobotManager robotManager = GetComponent<RobotManager>();
        if (robotManager != null && robotManager.Selected != null && hasSelection) { Vector2Int at = robotManager.Selected.CurrentTile; selectedX = at.x; selectedY = at.y; }   // it follows the robot
        if (!hasSelection || tileMap == null || !tileMap.HasMap) return;
        Camera cam = Camera.main;
        if (cam == null) return;

        EnsureStyles();
        bool regionMode = RegionMode;
        VoronoiCell selectedRegion = tileMap.OwnerCell(selectedX, selectedY);

        // the selected tile on screen (GUI space has y going down, screen space y going up)
        float ts = tileMap.TileSize;
        Vector3 a = cam.WorldToScreenPoint(transform.TransformPoint(new Vector3(selectedX * ts, selectedY * ts, 0f)));
        Vector3 b = cam.WorldToScreenPoint(transform.TransformPoint(new Vector3((selectedX + 1) * ts, (selectedY + 1) * ts, 0f)));
        Vector2 center = new Vector2((a.x + b.x) * 0.5f, Screen.height - (a.y + b.y) * 0.5f);
        float size = Mathf.Max(Mathf.Abs(b.x - a.x), 8f);                                  // never smaller than 8 px, so it can be seen zoomed out
        if (center.x < -size || center.y < -size || center.x > Screen.width + size || center.y > Screen.height + size) return;   // tile is off screen

        if (regionMode)
        {
            DrawRegionOutline(selectedRegion);
            center = ToGui(cam, selectedRegion.transform.TransformPoint(Vector3.zero));
            size = 6f;
        }
        else DrawSquare(new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size), selectionColor);

        List<string> lines = Describe();
        if (lines.Count == 0) return;
        const float pad = 8f, lineHeight = 21f;
        float height = pad * 2f + lines.Count * lineHeight + 2f;
        Rect panel = new Rect(center.x + size * 0.5f + 10f, center.y - 12f, panelWidth, height);
        if (panel.xMax > Screen.width - 4f) panel.x = center.x - size * 0.5f - 10f - panelWidth;      // flip to the other side near the edge
        panel.x = Mathf.Clamp(panel.x, 4f, Mathf.Max(4f, Screen.width - panelWidth - 4f));
        panel.y = Mathf.Clamp(panel.y, 4f, Mathf.Max(4f, Screen.height - height - 4f));

        GUI.Box(panel, GUIContent.none, boxStyle);
        for (int k = 0; k < lines.Count; k++)
            GUI.Label(new Rect(panel.x + pad, panel.y + pad + k * lineHeight, panel.width - pad * 2f, lineHeight + 2f), lines[k], k == 0 ? titleStyle : lineStyle);
    }

    void EnsureStyles()
    {
        if (white == null)
        {
            white = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            white.SetPixel(0, 0, Color.white);
            white.Apply();
        }
        if (softLine == null)
        {
            // 1 x 4 vertical profile (clear, solid, solid, clear) stretched over the line: bilinear filtering ramps each edge over a quarter
            // of the quad, which is about 1.25 px for the 3 px line and 1.75 px for the 5 px one
            const int h = 4;
            softLine = new Texture2D(1, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            for (int i = 0; i < h; i++) softLine.SetPixel(0, i, new Color(1f, 1f, 1f, (i == 0 || i == h - 1) ? 0f : 1f));
            softLine.Apply();
        }
        if (boxStyle != null && styleVersion == FontSettings.Version) return;
        var back = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        back.SetPixel(0, 0, new Color(0.05f, 0.06f, 0.09f, 0.88f));
        back.Apply();
        boxStyle = new GUIStyle(GUI.skin.box) { normal = { background = back } };
        lineStyle = new GUIStyle(GUI.skin.label) { normal = { textColor = Color.white }, clipping = TextClipping.Overflow };
        titleStyle = new GUIStyle(lineStyle) { normal = { textColor = new Color(1f, 0.9f, 0.4f) } };
        if (FontSettings.Instance != null)
        {
            FontSettings.Instance.StyleDescriptor(lineStyle, 16);
            FontSettings.Instance.StyleDescriptor(titleStyle, 16);
        }
        styleVersion = FontSettings.Version;    }

    // a square outline, dark under light so it shows on any terrain
    void DrawSquare(Rect r, Color color)
    {
        Color old = GUI.color;
        DrawOutline(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), new Color(0f, 0f, 0f, 0.9f), 3f);
        DrawOutline(r, color, 2f);
        GUI.color = old;
    }

    void DrawOutline(Rect r, Color color, float thickness)
    {
        GUI.color = color;
        GUI.DrawTexture(new Rect(r.x, r.y, r.width, thickness), white);
        GUI.DrawTexture(new Rect(r.x, r.yMax - thickness, r.width, thickness), white);
        GUI.DrawTexture(new Rect(r.x, r.y, thickness, r.height), white);
        GUI.DrawTexture(new Rect(r.xMax - thickness, r.y, thickness, r.height), white);
    }
}
