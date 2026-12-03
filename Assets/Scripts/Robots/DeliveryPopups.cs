using System.Collections.Generic;
using UnityEngine;

// The "+3 Iron" messages that float above the player's ship when a robot delivers its cargo.
//
// A new message appears right above the crater, in the color of the resource. When another delivery comes in, the older messages are
// shoved one line up (they slide, they do not jump) and the new one takes the bottom spot. Each message fades out linearly and is gone
// after `lifetime` seconds (2). Drawn with IMGUI in the same pixel font as the map letters, at a size that does not change with the zoom,
// and it follows the ship when the camera pans or zooms. Lives on the TileMap object (RobotManager adds it).
public class DeliveryPopups : MonoBehaviour
{
    [Tooltip("Seconds a message takes to fade away.")]
    [Min(0.1f)] public float lifetime = 2f;
    [Tooltip("Text size in pixels. Multiples of 16 keep the pixel font sharp.")]
    public int fontSize = 32;
    [Tooltip("Vertical distance between two stacked messages, in pixels.")]
    public float lineHeight = 38f;
    [Tooltip("How quickly older messages slide up when a new one arrives (higher = snappier).")]
    public float slideSpeed = 14f;
    [Min(1)] public int maxMessages = 12;

    class Popup { public string text; public Color color; public float born; public float offset; }

    readonly List<Popup> popups = new List<Popup>();                  // oldest first
    TileMap map;
    GUIStyle style;
    int styleVersion = -1;

    public int Count { get { return popups.Count; } }

    void Start() { map = GetComponent<TileMap>(); }

    // a new message at the bottom of the stack
    public void Add(string text, Color color)
    {
        popups.Add(new Popup { text = text, color = color, born = Time.unscaledTime, offset = 0f });
        while (popups.Count > maxMessages) popups.RemoveAt(0);
    }

    public void Clear() { popups.Clear(); }

    void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || ShipScreen.IsOpen) return;
        float now = Time.unscaledTime;
        popups.RemoveAll(p => now - p.born >= lifetime);
        if (popups.Count == 0) return;
        if (map == null) map = GetComponent<TileMap>();
        PlayerBase playerBase = map != null ? map.PlayerBase : null;
        Camera cam = Camera.main;
        if (playerBase == null || cam == null || !map.ViewVisible) return;
        EnsureStyle();

        // the spot above the ship: above the top of the crater when it is big on screen, at least a little above the ship when it is tiny
        float ts = map.TileSize;
        Vector3 shipScreen = cam.WorldToScreenPoint(map.transform.TransformPoint(new Vector3((playerBase.ship.x + playerBase.ship.width * 0.5f) * ts, (playerBase.ship.y + playerBase.ship.height * 0.5f) * ts, 0f)));
        Vector3 craterTop = cam.WorldToScreenPoint(map.transform.TransformPoint(new Vector3((playerBase.ship.x + playerBase.ship.width * 0.5f) * ts, playerBase.crater.yMax * ts, 0f)));
        float shipY = Screen.height - shipScreen.y, topY = Screen.height - craterTop.y;
        float baseY = Mathf.Min(shipY - 30f, topY - 40f);          // clear of the crash site label that sits just above the crater
        float dt = Time.unscaledDeltaTime;
        float follow = 1f - Mathf.Exp(-slideSpeed * dt);

        for (int i = 0; i < popups.Count; i++)
        {
            Popup p = popups[i];
            int rank = popups.Count - 1 - i;                          // 0 = the newest, at the bottom
            p.offset += (rank * lineHeight - p.offset) * follow;
            float alpha = Mathf.Clamp01(1f - (now - p.born) / lifetime);
            var rect = new Rect(shipScreen.x - 200f, baseY - p.offset - lineHeight * 0.5f, 400f, lineHeight);
            style.normal.textColor = new Color(0f, 0f, 0f, alpha * 0.85f);
            GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), p.text, style);
            style.normal.textColor = new Color(p.color.r, p.color.g, p.color.b, alpha);
            GUI.Label(rect, p.text, style);
        }
    }

    void EnsureStyle()
    {
        if (style != null && styleVersion == FontSettings.Version) return;
        style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Overflow, wordWrap = false };
        if (FontSettings.Instance != null) FontSettings.Instance.StyleDescriptor(style, fontSize);
        else { style.font = map.GlyphFont; style.fontStyle = map.GlyphFontStyle; style.fontSize = fontSize; }
        styleVersion = FontSettings.Version;
    }}
