using System.Collections.Generic;
using UnityEngine;

// Draws the barbarians: the settlements as flat colored squares (an outline, the body and a lighter roof corner per building, in a mesh with vertex colors)
// and the units as letters from the tile occupants' glyph atlas ('b' gatherer, 's' scout, 'S' soldier, in one batched mesh like the robots). Anything in the
// fog of war is hidden. Abandoned settlements fade to grey and lose buildings as they decay. Lives on the TileMap object (BarbarianManager adds it).
public class BarbarianRenderer : MonoBehaviour
{
    [Tooltip("Smallest height of a unit's letter in screen pixels.")]
    [Min(4f)] public float minPixels = 12f;
    public float tileHeight = 0.8f;

    BarbarianManager manager;
    TileMap map;
    FogOfWar fog;
    GameObject buildingObject, unitObject, anchorObject;
    Mesh buildingMesh, unitMesh;
    Material buildingMaterial, unitMaterial;
    MeshRenderer unitRenderer;
    readonly List<Vector3> bv = new List<Vector3>();
    readonly List<Color32> bc = new List<Color32>();
    readonly List<int> bt = new List<int>();
    readonly List<Vector3> uv = new List<Vector3>();
    readonly List<Vector2> uu = new List<Vector2>();
    readonly List<Color32> uc = new List<Color32>();
    readonly List<int> ut = new List<int>();
    int unitQuadsBuilt = -1;

    static readonly Color Small = new Color(0.55f, 0.36f, 0.20f), Medium = new Color(0.66f, 0.43f, 0.22f), Large = new Color(0.82f, 0.30f, 0.20f);

    void Awake()
    {
        manager = GetComponent<BarbarianManager>();
        map = GetComponent<TileMap>();
        // not children of the world object: regenerating the world destroys all of its children
        buildingObject = new GameObject("Barbarian Buildings", typeof(MeshFilter), typeof(MeshRenderer));
        buildingMesh = new Mesh { name = "Barbarian Buildings" };
        buildingMesh.MarkDynamic();
        buildingObject.GetComponent<MeshFilter>().sharedMesh = buildingMesh;
        buildingMaterial = new Material(Shader.Find("Sprites/Default"));
        var br = buildingObject.GetComponent<MeshRenderer>();
        br.sharedMaterial = buildingMaterial;
        br.sortingOrder = 120;
        br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        unitObject = new GameObject("Barbarian Units", typeof(MeshFilter), typeof(MeshRenderer));
        unitMesh = new Mesh { name = "Barbarian Units" };
        unitMesh.MarkDynamic();
        unitObject.GetComponent<MeshFilter>().sharedMesh = unitMesh;
        unitMaterial = new Material(Shader.Find("Unlit/GlyphBatch"));
        unitRenderer = unitObject.GetComponent<MeshRenderer>();
        unitRenderer.sharedMaterial = unitMaterial;
        unitRenderer.sortingOrder = 190;
        unitRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void LateUpdate()
    {
        Camera cam = Camera.main;
        bool show = map.HasMap && map.ViewVisible && cam != null && !ShipScreen.IsOpen && (manager.Tribes.Count > 0 || manager.Abandoned.Count > 0);
        buildingObject.SetActive(show);
        unitObject.SetActive(show);
        if (!show) return;
        if (fog == null) fog = GetComponent<FogOfWar>();
        int res = map.Resolution;
        float ts = map.TileSize;

        // ---- buildings ----
        bv.Clear(); bc.Clear(); bt.Clear();
        foreach (BarbarianManager.Tribe t in manager.Tribes) AddSettlement(t.settlement, res, ts);
        foreach (BarbarianManager.Settlement s in manager.Abandoned) AddSettlement(s, res, ts);
        buildingMesh.Clear();
        buildingMesh.SetVertices(bv);
        buildingMesh.SetColors(bc);
        buildingMesh.SetTriangles(bt, 0, false);
        buildingMesh.bounds = Bounds();

        // ---- units ----
        TileGlyphs glyphs = map.Glyphs;
        bool unitsOk = glyphs.Atlas != null && glyphs.Chars.Count > 0;
        unitRenderer.enabled = unitsOk;
        if (!unitsOk) return;
        unitMaterial.SetTexture("_MainTex", glyphs.Atlas);
        unitMaterial.SetFloat("_CoverageRed", glyphs.CoverageInRed ? 1f : 0f);
        float pixelWorld = cam.orthographic && cam.pixelHeight > 0 ? 2f * cam.orthographicSize / cam.pixelHeight : ts;
        float height = Mathf.Max(ts * tileHeight, pixelWorld * minPixels);
        uv.Clear(); uu.Clear(); uc.Clear();
        for (int pass = 0; pass < 2; pass++)
            foreach (BarbarianManager.Tribe t in manager.Tribes)
                foreach (BarbarianManager.Unit u in t.units)
                {
                    if (fog != null && !fog.IsTileVisible(u.tile)) continue;
                    TileGlyphs.CharGlyph g;
                    if (!glyphs.TryGet(u.Glyph, out g) || g.height <= 0f) continue;
                    Vector3 p = map.transform.TransformPoint(new Vector3((u.tile % res + 0.5f) * ts, (u.tile / res + 0.5f) * ts, -0.4f));
                    float w = height * g.Aspect, h = height;
                    Color32 color;
                    if (pass == 0) { p += new Vector3(h * 0.06f, -h * 0.06f, 0.01f); color = new Color32(0, 0, 0, 215); }
                    else color = UnitColor(u).linear;
                    AddGlyph(p, w * 0.5f, h * 0.5f, g, color);
                }
        // the captured robots: a dark red 'x' where it lies, carried along by the soldier hauling it
        TileGlyphs.CharGlyph wg;
        if (glyphs.TryGet('x', out wg) && wg.height > 0f)
            for (int pass = 0; pass < 2; pass++)
                foreach (BarbarianManager.Tribe t in manager.Tribes)
                    foreach (BarbarianManager.Wreck w in t.wrecks)
                    {
                        int tile = w.Tile;
                        if (fog != null && !fog.IsTileVisible(tile)) continue;
                        Vector3 p = map.transform.TransformPoint(new Vector3((tile % res + 0.5f) * ts, (tile / res + 0.5f) * ts, -0.39f));
                        float ww = height * wg.Aspect, wh = height;
                        Color32 color;
                        if (pass == 0) { p += new Vector3(wh * 0.06f, -wh * 0.06f, 0.01f); color = new Color32(0, 0, 0, 215); }
                        else color = new Color(0.65f, 0.08f, 0.08f).linear;
                        AddGlyph(p, ww * 0.5f, wh * 0.5f, wg, color);
                    }
        int quads = uv.Count / 4;
        if (quads != unitQuadsBuilt)
        {
            ut.Clear();
            for (int q = 0; q < quads; q++) { int v = q * 4; ut.Add(v); ut.Add(v + 1); ut.Add(v + 2); ut.Add(v); ut.Add(v + 2); ut.Add(v + 3); }
            unitQuadsBuilt = quads;
        }
        unitMesh.Clear();
        unitMesh.SetVertices(uv);
        unitMesh.SetUVs(0, uu);
        unitMesh.SetColors(uc);
        unitMesh.SetTriangles(ut, 0, false);
        unitMesh.bounds = Bounds();
    }

    Bounds Bounds() { return new Bounds(new Vector3(map.WorldSize * 0.5f, map.WorldSize * 0.5f, 0f), new Vector3(map.WorldSize * 2f, map.WorldSize * 2f, 10f)); }

    // soldiers turn bright red while they have a robot in their sights
    static Color UnitColor(BarbarianManager.Unit u)
    {
        if (u.kind == BarbarianManager.Kind.Gatherer) return new Color(0.95f, 0.62f, 0.20f);
        if (u.kind == BarbarianManager.Kind.Scout) return new Color(1f, 0.92f, 0.35f);
        return u.Aggro ? new Color(1f, 0.15f, 0.1f) : new Color(0.75f, 0.2f, 0.2f);
    }

    void AddSettlement(BarbarianManager.Settlement s, int res, float ts)
    {
        if (s == null) return;
        foreach (BarbarianManager.Building b in s.buildings)
        {
            if (s.decay > b.decayAt) continue;                                                  // fallen down
            int center = (b.y + b.size / 2) * res + b.x + b.size / 2;
            if (fog != null && !fog.IsTileVisible(center)) continue;
            Color body = b.size >= 4 ? Large : b.size == 3 ? Medium : Small;
            float grey = s.decay;
            body = Color.Lerp(body, new Color(0.38f, 0.37f, 0.35f), grey);
            // everything is cut on tile boundaries: the building covers whole tiles and so does its lighter corner
            Vector3 lo = map.transform.TransformPoint(new Vector3(b.x * ts, b.y * ts, -0.3f));
            Vector3 hi = map.transform.TransformPoint(new Vector3((b.x + b.size) * ts, (b.y + b.size) * ts, -0.3f));
            AddRect(lo, hi, body);
            int corner = Mathf.Max(1, b.size / 2);                                             // 1 tile on a 2x2 and a 3x3, 2x2 tiles on the 4x4
            Vector3 roofHi = map.transform.TransformPoint(new Vector3((b.x + corner) * ts, (b.y + corner) * ts, -0.3f));
            AddRect(lo, roofHi, Color.Lerp(body, Color.white, 0.22f));
        }
    }

    void AddRect(Vector3 lo, Vector3 hi, Color color)
    {
        int v = bv.Count;
        bv.Add(new Vector3(lo.x, lo.y, lo.z)); bv.Add(new Vector3(hi.x, lo.y, lo.z)); bv.Add(new Vector3(hi.x, hi.y, lo.z)); bv.Add(new Vector3(lo.x, hi.y, lo.z));
        Color32 c = color;
        for (int i = 0; i < 4; i++) bc.Add(c);
        bt.Add(v); bt.Add(v + 2); bt.Add(v + 1); bt.Add(v); bt.Add(v + 3); bt.Add(v + 2);
    }

    void AddGlyph(Vector3 center, float halfW, float halfH, TileGlyphs.CharGlyph g, Color32 color)
    {
        uv.Add(center + new Vector3(-halfW, -halfH, 0f)); uu.Add(g.uvBL);
        uv.Add(center + new Vector3(halfW, -halfH, 0f)); uu.Add(g.uvBL + g.uvDU);
        uv.Add(center + new Vector3(halfW, halfH, 0f)); uu.Add(g.uvBL + g.uvDU + g.uvDV);
        uv.Add(center + new Vector3(-halfW, halfH, 0f)); uu.Add(g.uvBL + g.uvDV);
        for (int i = 0; i < 4; i++) uc.Add(color);
    }

    void OnDestroy()
    {
        if (buildingObject != null) Destroy(buildingObject);
        if (unitObject != null) Destroy(unitObject);
        if (buildingMesh != null) Destroy(buildingMesh);
        if (unitMesh != null) Destroy(unitMesh);
        if (buildingMaterial != null) Destroy(buildingMaterial);
        if (unitMaterial != null) Destroy(unitMaterial);
    }
}
