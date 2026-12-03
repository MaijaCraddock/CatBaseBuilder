using UnityEngine;

// The "[?]" labels of the regions still in the fog, drawn by the GPU: one mesh with a quad per character, and the shader (Unlit/GlyphBatch in screen
// space mode) places each corner a fixed number of PIXELS from the label's anchor in the world, so the labels keep their size at every zoom without any
// per frame work. The mesh is rebuilt (about ten times a second at most) only when something was cleared. The font is the Descriptors font of
// FontSettings. Lives on the TileMap object (VoronoiCellObjects adds it).
public class FogLabelRenderer : MonoBehaviour
{
    FogOfWar fog;
    TileMap map;
    Mesh mesh;
    Material material;
    MeshRenderer meshRenderer;
    int builtKnownVersion = -1, builtGlyphVersion = -1, builtFontVersion = -1;
    string builtText;
    float nextRebuild;
    readonly System.Collections.Generic.List<Vector3> vertices = new System.Collections.Generic.List<Vector3>();
    readonly System.Collections.Generic.List<Vector2> uvs = new System.Collections.Generic.List<Vector2>();
    readonly System.Collections.Generic.List<Vector2> offsets = new System.Collections.Generic.List<Vector2>();
    readonly System.Collections.Generic.List<Color32> colors = new System.Collections.Generic.List<Color32>();
    readonly System.Collections.Generic.List<int> triangles = new System.Collections.Generic.List<int>();

    void Awake()
    {
        fog = GetComponent<FogOfWar>();
        map = GetComponent<TileMap>();
        var go = new GameObject("Fog Labels", typeof(MeshFilter), typeof(MeshRenderer));
        // not a child of the world object: regenerating the world destroys all of its children
        owned = go;
        mesh = new Mesh { name = "Fog Labels" };
        mesh.MarkDynamic();
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        material = new Material(Shader.Find("Unlit/GlyphBatch"));
        material.SetFloat("_ScreenSpace", 1f);
        meshRenderer = go.GetComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = material;
        meshRenderer.sortingOrder = 100;
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void LateUpdate()
    {
        TileGlyphs glyphs = map.DescriptorGlyphs;
        bool show = fog.Ready && fog.fogEnabled && fog.showLabels && map.ViewVisible && !ShipScreen.IsOpen && glyphs.Atlas != null && glyphs.Chars.Count > 0;
        meshRenderer.enabled = show;
        if (!show) return;

        material.SetTexture("_MainTex", glyphs.Atlas);
        material.SetFloat("_CoverageRed", glyphs.CoverageInRed ? 1f : 0f);

        bool stale = builtKnownVersion != fog.KnownVersion || builtGlyphVersion != glyphs.Version || builtFontVersion != FontSettings.Version || builtText != fog.labelText;
        if (!stale || Time.unscaledTime < nextRebuild && builtGlyphVersion == glyphs.Version) return;
        nextRebuild = Time.unscaledTime + 0.1f;
        Rebuild(glyphs);
    }

    void Rebuild(TileGlyphs glyphs)
    {
        builtKnownVersion = fog.KnownVersion; builtGlyphVersion = glyphs.Version; builtFontVersion = FontSettings.Version; builtText = fog.labelText;

        // the label is `size` pixels tall on screen (the descriptor font scaled so its capitals match the reference font's)
        int size = FontSettings.Instance != null ? FontSettings.Instance.SizeFor(FontSettings.Instance.Get(FontSettings.Kind.Descriptors), fog.labelFontSize) : fog.labelFontSize;
        float k = size / (float)glyphs.AtlasFontSize;                                    // screen pixels per atlas pixel
        string text = fog.labelText ?? "";
        float width = 0f;
        foreach (char ch in text) { TileGlyphs.CharGlyph g; if (glyphs.TryGet(ch, out g)) width += g.advance * k; }
        float baseline = -glyphs.CapHeight * k * 0.5f;                                   // the capitals are centered on the anchor
        Color32 color = fog.labelColor.linear;

        vertices.Clear(); uvs.Clear(); offsets.Clear(); colors.Clear();
        int regions = fog.RegionCount;
        for (int r = 0; r < regions; r++)
        {
            if (fog.IsRegionRevealed(r) || fog.IsSiteKnown(r)) continue;                  // revealed, or the middle of it is already in view
            Vector2 site = fog.SiteOf(r);
            Vector3 anchor = new Vector3(site.x, site.y, -0.6f);
            float pen = -width * 0.5f;
            foreach (char ch in text)
            {
                TileGlyphs.CharGlyph g;
                if (!glyphs.TryGet(ch, out g)) continue;
                if (g.height > 0f)
                {
                    float left = pen + g.minX * k, right = pen + g.maxX * k, bottom = baseline + g.minY * k, top = baseline + g.maxY * k;
                    Add(anchor, g.uvBL, new Vector2(left, bottom), color);
                    Add(anchor, g.uvBL + g.uvDU, new Vector2(right, bottom), color);
                    Add(anchor, g.uvBL + g.uvDU + g.uvDV, new Vector2(right, top), color);
                    Add(anchor, g.uvBL + g.uvDV, new Vector2(left, top), color);
                }
                pen += g.advance * k;
            }
        }

        int quads = vertices.Count / 4;
        triangles.Clear();
        for (int q = 0; q < quads; q++) { int v = q * 4; triangles.Add(v); triangles.Add(v + 1); triangles.Add(v + 2); triangles.Add(v); triangles.Add(v + 2); triangles.Add(v + 3); }
        mesh.Clear();
        mesh.indexFormat = vertices.Count > 60000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetUVs(1, offsets);
        mesh.SetColors(colors);
        mesh.SetTriangles(triangles, 0, false);
        mesh.bounds = new Bounds(new Vector3(map.WorldSize * 0.5f, map.WorldSize * 0.5f, 0f), new Vector3(map.WorldSize * 2f, map.WorldSize * 2f, 10f));
    }

    void Add(Vector3 anchor, Vector2 uv, Vector2 pixelOffset, Color32 color)
    {
        vertices.Add(anchor);
        uvs.Add(uv);
        offsets.Add(pixelOffset);
        colors.Add(color);
    }

    GameObject owned;

    void OnDestroy()
    {
        if (owned != null) Destroy(owned);
        if (mesh != null) Destroy(mesh);
        if (material != null) Destroy(material);
    }
}
