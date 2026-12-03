using UnityEngine;

// Draws a marker for every point of interest on top of the tile view, so the sixteen of them stay visible at any zoom (a
// 1x1 dungeon would otherwise vanish when the tile levels pool together). Zoomed in the marker is the footprint itself; zoomed
// out it is a small square with the first letter of the kind. Plain IMGUI, like TileInspector. Lives on the TileMap object.
public class PointOfInterestMarkers : MonoBehaviour
{
    [Tooltip("Smallest marker size in screen pixels.")]
    [Min(4f)] public float minMarkerPixels = 12f;
    [Tooltip("Show the name above a marker once its footprint is at least this many pixels wide.")]
    public float nameFromPixels = 36f;

    TileMap tileMap;
    Texture2D white;
    GUIStyle letterStyle, nameStyle;
    int styleVersion = -1;

    void Start() { tileMap = GetComponent<TileMap>(); }

    void OnDestroy() { if (white != null) Destroy(white); }

    void OnGUI()
    {
        if (tileMap == null || !tileMap.HasMap || !tileMap.ViewVisible || ShipScreen.IsOpen) return;
        Camera cam = Camera.main;
        if (cam == null) return;
        EnsureStyles();

        float ts = tileMap.TileSize;
        FogOfWar fog = GetComponent<FogOfWar>();
        foreach (PointOfInterest poi in tileMap.PointsOfInterest)
        {
            if (fog != null && fog.Ready && !fog.IsTileVisible(poi.Center.y * tileMap.Resolution + poi.Center.x)) continue;     // still in the fog
            Vector3 a = cam.WorldToScreenPoint(transform.TransformPoint(new Vector3(poi.x * ts, poi.y * ts, 0f)));
            Vector3 b = cam.WorldToScreenPoint(transform.TransformPoint(new Vector3((poi.x + poi.width) * ts, (poi.y + poi.height) * ts, 0f)));
            float w = Mathf.Abs(b.x - a.x), h = Mathf.Abs(b.y - a.y);
            Vector2 center = new Vector2((a.x + b.x) * 0.5f, Screen.height - (a.y + b.y) * 0.5f);
            float sw = Mathf.Max(w, minMarkerPixels), sh = Mathf.Max(h, minMarkerPixels);
            if (center.x < -sw || center.y < -sh || center.x > Screen.width + sw || center.y > Screen.height + sh) continue;

            Rect r = new Rect(center.x - sw * 0.5f, center.y - sh * 0.5f, sw, sh);
            Color color = poi.type.color;
            bool onlyMarker = w < minMarkerPixels || h < minMarkerPixels;
            if (onlyMarker)
            {
                Fill(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), new Color(0f, 0f, 0f, 0.85f));   // dark rim
                Fill(r, color);
                GUI.Label(r, poi.type.displayName.Substring(0, 1), letterStyle);
            }
            else
            {
                Outline(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), new Color(0f, 0f, 0f, 0.9f), 3f);
                Outline(r, Color.Lerp(color, Color.white, 0.35f), 2f);
            }
            if (w >= nameFromPixels) GUI.Label(new Rect(r.x - 40f, r.y - 20f, r.width + 80f, 18f), poi.type.displayName, nameStyle);
        }

        // the player's crash site: a bright marker with a P, bigger than the others so it is never lost
        PlayerBase playerBase = tileMap.PlayerBase;
        if (playerBase != null)
        {
            RectInt c = playerBase.crater;
            Vector3 a = cam.WorldToScreenPoint(transform.TransformPoint(new Vector3(c.x * ts, c.y * ts, 0f)));
            Vector3 b = cam.WorldToScreenPoint(transform.TransformPoint(new Vector3(c.xMax * ts, c.yMax * ts, 0f)));
            float w = Mathf.Abs(b.x - a.x);
            Vector2 center = new Vector2((a.x + b.x) * 0.5f, Screen.height - (a.y + b.y) * 0.5f);
            float size = Mathf.Max(w, minMarkerPixels + 4f);
            if (center.x > -size && center.y > -size && center.x < Screen.width + size && center.y < Screen.height + size)
            {
                Rect r = new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size);
                Outline(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), new Color(0f, 0f, 0f, 0.9f), 4f);
                Outline(r, new Color(0.3f, 1f, 0.9f), 2f);
                if (w < minMarkerPixels + 4f) { Fill(r, new Color(0.3f, 1f, 0.9f, 0.85f)); GUI.Label(r, "P", letterStyle); }
                else GUI.Label(new Rect(r.x - 40f, r.y - 20f, r.width + 80f, 18f), "Crash site", nameStyle);
            }
        }
    }

    void Fill(Rect r, Color c)
    {
        Color old = GUI.color; GUI.color = c; GUI.DrawTexture(r, white); GUI.color = old;
    }

    void Outline(Rect r, Color c, float t)
    {
        Fill(new Rect(r.x, r.y, r.width, t), c);
        Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
        Fill(new Rect(r.x, r.y, t, r.height), c);
        Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
    }

    void EnsureStyles()
    {
        if (white == null)
        {
            white = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            white.SetPixel(0, 0, Color.white);
            white.Apply();
        }
        if (letterStyle != null && styleVersion == FontSettings.Version) return;
        letterStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
        nameStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
        if (FontSettings.Instance != null)
        {
            FontSettings.Instance.StyleOccupant(letterStyle, 12);            // the letter inside a marker is a tile occupant
            FontSettings.Instance.StyleDescriptor(nameStyle, 16);            // the name above it is a descriptor
        }
        styleVersion = FontSettings.Version;    }
}
