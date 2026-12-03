using System.Collections.Generic;
using UnityEngine;

// Keeps the Voronoi region borders visible over the tile map when zoomed in. The region meshes sit behind the opaque tile quad, so on their own the
// borders only show once the tiles have faded out; this draws one combined mesh of all the regions (built from their meshes, rebuilt after a
// regenerate) in front of the tiles with a shader that draws only the border, a fixed number of pixels wide, at the opacity set in the Settings screen.
// The opacity is the "full zoom" value: zooming out it hands over to the regions' own outlines (TileMap.OutlineVisibility goes 0 -> 1), so the line is
// never doubled. Opacity 0 (or the option off) is the old behaviour. Lives on the TileMap object (VoronoiCellObjects adds it).
public class VoronoiGridOverlay : MonoBehaviour
{
    const string EnabledKey = "GridOverlayEnabled", OpacityKey = "GridOverlayOpacity";

    static bool loaded, enabledSetting;
    static float opacitySetting = 0.5f;

    // the option and the opacity at full zoom (0..1), saved in PlayerPrefs
    public static bool KeepVisible { get { Load(); return enabledSetting; } set { Load(); enabledSetting = value; PlayerPrefs.SetInt(EnabledKey, value ? 1 : 0); } }
    public static float Opacity { get { Load(); return opacitySetting; } set { Load(); opacitySetting = Mathf.Clamp01(value); PlayerPrefs.SetFloat(OpacityKey, opacitySetting); } }

    static void Load()
    {
        if (loaded) return;
        loaded = true;
        enabledSetting = PlayerPrefs.GetInt(EnabledKey, 0) != 0;
        opacitySetting = Mathf.Clamp01(PlayerPrefs.GetFloat(OpacityKey, 0.5f));
    }

    TileMap map;
    GameObject go;
    Mesh mesh;
    Material material;
    MeshRenderer meshRenderer;
    int builtChildCount = -1;
    Transform builtFirst;
    readonly List<Vector3> verts = new List<Vector3>();
    readonly List<Vector3> uvs = new List<Vector3>();
    readonly List<int> tris = new List<int>();
    readonly List<Vector3> cellVerts = new List<Vector3>();
    readonly List<Vector3> cellUvs = new List<Vector3>();
    readonly List<int> cellTris = new List<int>();

    void Awake()
    {
        map = GetComponent<TileMap>();
        // not a child of the world object: regenerating the world destroys all of its children
        go = new GameObject("Voronoi Grid Overlay", typeof(MeshFilter), typeof(MeshRenderer));
        mesh = new Mesh { name = "Voronoi Grid Overlay" };
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        material = new Material(Shader.Find("Unlit/VoronoiGridOverlay"));
        meshRenderer = go.GetComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = material;
        meshRenderer.sortingOrder = 5;                                 // over the tile map, under the markers, buildings and robots
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        go.SetActive(false);
    }

    void LateUpdate()
    {
        float alpha = KeepVisible ? Opacity * (1f - map.OutlineVisibility) : 0f;
        bool show = alpha > 0.002f && map.HasMap && map.ViewVisible && !ShipScreen.IsOpen;
        if (go.activeSelf != show) go.SetActive(show);
        if (!show) return;
        if (NeedsRebuild()) Rebuild();
        go.transform.SetPositionAndRotation(transform.position, transform.rotation);
        go.transform.localScale = transform.lossyScale;
        material.SetFloat("_Opacity", alpha);
    }

    bool NeedsRebuild()
    {
        int count = transform.childCount;
        Transform first = count > 0 ? transform.GetChild(0) : null;
        return count != builtChildCount || first != builtFirst;          // a regenerate destroys the old children, so a new first child means a new world
    }

    void Rebuild()
    {
        builtChildCount = transform.childCount;
        builtFirst = builtChildCount > 0 ? transform.GetChild(0) : null;
        verts.Clear(); uvs.Clear(); tris.Clear();
        for (int c = 0; c < transform.childCount; c++)
        {
            Transform child = transform.GetChild(c);
            if (child.GetComponent<VoronoiCell>() == null) continue;
            MeshFilter filter = child.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            Mesh m = filter.sharedMesh;
            cellVerts.Clear(); cellUvs.Clear(); cellTris.Clear();
            m.GetVertices(cellVerts); m.GetUVs(0, cellUvs); m.GetTriangles(cellTris, 0);
            int baseIndex = verts.Count;
            Vector3 at = child.localPosition;
            for (int i = 0; i < cellVerts.Count; i++) verts.Add(new Vector3(at.x + cellVerts[i].x, at.y + cellVerts[i].y, -0.25f));   // a little in front of the tile quad (-0.2)
            uvs.AddRange(cellUvs);
            for (int i = 0; i < cellTris.Count; i++) tris.Add(baseIndex + cellTris[i]);
        }
        mesh.Clear();
        mesh.indexFormat = verts.Count > 60000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0, false);
        mesh.bounds = new Bounds(new Vector3(map.WorldSize * 0.5f, map.WorldSize * 0.5f, 0f), new Vector3(map.WorldSize * 2f, map.WorldSize * 2f, 10f));
    }

    void OnDestroy()
    {
        if (go != null) Destroy(go);
        if (mesh != null) Destroy(mesh);
        if (material != null) Destroy(material);
    }
}
