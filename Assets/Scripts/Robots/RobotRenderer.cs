using System.Collections.Generic;
using UnityEngine;

// Draws every robot as a letter in ONE batched mesh (a shadow quad and a letter quad each), from the glyph atlas of the tile occupants' font.
// Hundreds of robots cost one draw call and a few thousand vertices a frame. The letter is as tall as the resource letters (0.8 of a tile, the box the
// tile shader fits them in), and at least about 14 screen pixels when the map is far out so a robot can still be followed.
// Lives on the TileMap object (RobotManager adds it).
public class RobotRenderer : MonoBehaviour
{
    [Tooltip("Smallest height of a robot letter in screen pixels.")]
    [Min(4f)] public float minPixels = 14f;
    [Tooltip("Height of a robot letter in tiles when the tiles are big on screen: the same as the resource letters.")]
    public float tileHeight = 0.8f;

    RobotManager manager;
    TileMap map;
    Mesh mesh;
    Material material;
    MeshRenderer meshRenderer;
    readonly List<Vector3> vertices = new List<Vector3>();
    readonly List<Vector2> uvs = new List<Vector2>();
    readonly List<Color32> colors = new List<Color32>();
    readonly List<int> triangles = new List<int>();
    int builtQuads = -1;

    void Awake()
    {
        manager = GetComponent<RobotManager>();
        map = GetComponent<TileMap>();
        var go = new GameObject("Robot Letters", typeof(MeshFilter), typeof(MeshRenderer));
        // not a child of the world object: regenerating the world destroys all of its children
        owned = go;
        mesh = new Mesh { name = "Robot Letters" };
        mesh.MarkDynamic();
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        material = new Material(Shader.Find("Unlit/GlyphBatch"));
        meshRenderer = go.GetComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = material;
        meshRenderer.sortingOrder = 200;
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void LateUpdate()
    {
        TileGlyphs glyphs = map.Glyphs;
        IReadOnlyList<Robot> robots = manager.Robots;
        Camera cam = Camera.main;
        bool show = robots.Count > 0 && glyphs.Atlas != null && glyphs.Chars.Count > 0 && cam != null && map.ViewVisible && !ShipScreen.IsOpen;
        meshRenderer.enabled = show;
        if (!show) return;

        material.SetTexture("_MainTex", glyphs.Atlas);
        material.SetFloat("_CoverageRed", glyphs.CoverageInRed ? 1f : 0f);

        float ts = map.TileSize;
        float pixelWorld = cam.orthographic && cam.pixelHeight > 0 ? 2f * cam.orthographicSize / cam.pixelHeight : ts;
        float height = Mathf.Max(ts * tileHeight, pixelWorld * minPixels);                   // the letter's box, world units tall

        vertices.Clear(); uvs.Clear(); colors.Clear();
        // all the shadows first, then all the letters, so no robot's shadow lands on another's letter
        for (int pass = 0; pass < 2; pass++)
            foreach (Robot robot in robots)
            {
                if (robot == null) continue;
                TileGlyphs.CharGlyph g;
                if (!glyphs.TryGet(robot.GlyphChar, out g) || g.height <= 0f) continue;
                Vector3 p = robot.WorldPosition;
                float w = height * g.Aspect, h = height;
                Color32 color;
                if (pass == 0) { p += new Vector3(h * 0.06f, -h * 0.06f, 0.01f); color = new Color32(0, 0, 0, 215); }
                else color = robot.Tint.linear;
                AddQuad(p, w * 0.5f, h * 0.5f, g, color);
            }

        int quads = vertices.Count / 4;
        if (quads != builtQuads)                                                             // the triangle list only changes with the number of quads
        {
            triangles.Clear();
            for (int q = 0; q < quads; q++) { int v = q * 4; triangles.Add(v); triangles.Add(v + 1); triangles.Add(v + 2); triangles.Add(v); triangles.Add(v + 2); triangles.Add(v + 3); }
            builtQuads = quads;
        }
        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetColors(colors);
        mesh.SetTriangles(triangles, 0, false);
        mesh.bounds = new Bounds(new Vector3(map.WorldSize * 0.5f, map.WorldSize * 0.5f, 0f), new Vector3(map.WorldSize * 2f, map.WorldSize * 2f, 10f));
    }

    void AddQuad(Vector3 center, float halfW, float halfH, TileGlyphs.CharGlyph g, Color32 color)
    {
        vertices.Add(center + new Vector3(-halfW, -halfH, 0f)); uvs.Add(g.uvBL);
        vertices.Add(center + new Vector3(halfW, -halfH, 0f)); uvs.Add(g.uvBL + g.uvDU);
        vertices.Add(center + new Vector3(halfW, halfH, 0f)); uvs.Add(g.uvBL + g.uvDU + g.uvDV);
        vertices.Add(center + new Vector3(-halfW, halfH, 0f)); uvs.Add(g.uvBL + g.uvDV);
        for (int i = 0; i < 4; i++) colors.Add(color);
    }

    GameObject owned;

    void OnDestroy()
    {
        if (owned != null) Destroy(owned);
        if (mesh != null) Destroy(mesh);
        if (material != null) Destroy(material);
    }
}
