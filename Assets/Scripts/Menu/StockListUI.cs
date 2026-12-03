using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The stock button (bottom right of the world view, round) and the drop down it opens upwards: one line per resource the player can gather, written in
// the resource's own color from the world view and in the chosen Descriptors font, with the amount in the stock. Resources at zero are shown too, but
// faded (85% transparent). The layout is in the scene (HUD Canvas) and in the StockRow prefab; this script fills it. Hidden while the ship screen is open.
public class StockListUI : MonoBehaviour
{
    [SerializeField] RobotManager robotManager;
    [SerializeField] RoundButtonUI button;
    [SerializeField] Sprite icon;
    [SerializeField] Vector2 iconFocus = new Vector2(0.6f, 0.52f);
    [SerializeField] float iconZoom = 1.5f;
    [SerializeField] GameObject dropdown;
    [SerializeField] RectTransform content;
    [SerializeField] Text rowPrefab;
    [SerializeField, Range(0f, 1f)] float emptyAlpha = 0.15f;         // 85% transparent
    [SerializeField] float refreshSeconds = 0.25f;

    [Header("Layout (pixels at the 1920x1080 reference, from the bottom right corner)")]
    [SerializeField] float worldButtonRightOffset = 340f;
    [SerializeField] float shipButtonRightOffset = 452f;       // left of the ship screen's Back button
    [SerializeField] float bottomMargin = 24f;
    [SerializeField] float gap = 12f;
    [SerializeField] int worldColumns = 2;
    [SerializeField] int shipColumns = 4;
    bool layoutApplied, layoutForShip;

    readonly List<string> names = new List<string>();
    readonly List<Text> rows = new List<Text>();
    readonly List<Color> colors = new List<Color>();
    bool open;
    float next;

    void Start()
    {
        if (robotManager == null) robotManager = FindAnyObjectByType<RobotManager>();
        button.SetIcon(icon, iconFocus, iconZoom);
        button.Button.onClick.AddListener(() => { open = !open; next = 0f; });
        dropdown.SetActive(false);
    }

    void Update()
    {
        if (!layoutApplied || ShipScreen.IsOpen != layoutForShip) ApplyLayout(ShipScreen.IsOpen);
        if (dropdown.activeSelf != open) dropdown.SetActive(open);
        if (!open || Time.unscaledTime < next) return;
        next = Time.unscaledTime + refreshSeconds;
        Refresh();
    }

    // Bottom right in both views. In the world view the list opens UPWARDS from just above the button, in two columns (the old Send buttons fill the far
    // corner, so the button sits left of them). On the ship screen the shop covers the right side down to about 130 px from the bottom and the Back
    // button the corner, so there the button moves left of the Back button and the list becomes a low strip to ITS left: four columns, under the shop.
    void ApplyLayout(bool ship)
    {
        layoutApplied = true; layoutForShip = ship;
        var b = (RectTransform)button.transform;
        var p = (RectTransform)dropdown.transform;
        b.anchorMin = b.anchorMax = b.pivot = new Vector2(1f, 0f);
        p.anchorMin = p.anchorMax = p.pivot = new Vector2(1f, 0f);
        float buttonRight = ship ? shipButtonRightOffset : worldButtonRightOffset;
        b.anchoredPosition = new Vector2(-buttonRight, bottomMargin);
        if (ship) p.anchoredPosition = new Vector2(-(buttonRight + b.rect.width + gap), bottomMargin);
        else p.anchoredPosition = new Vector2(-buttonRight, bottomMargin + b.rect.height + gap);
        var grid = dropdown.GetComponent<GridLayoutGroup>();
        if (grid != null) grid.constraintCount = ship ? shipColumns : worldColumns;
        if (open && rows.Count > 0) LayoutRebuilder.ForceRebuildLayoutImmediate(p);
    }

    void Refresh()
    {
        List<string> current = robotManager.RobotResourceNames();
        if (!SameList(current)) Rebuild(current);
        for (int i = 0; i < rows.Count; i++)
        {
            int amount;
            robotManager.Stock.TryGetValue(names[i], out amount);
            rows[i].text = names[i] + "  " + amount;
            Color c = colors[i];
            c.a = amount > 0 ? 1f : emptyAlpha;
            rows[i].color = c;
            Outline outline = rows[i].GetComponent<Outline>();
            if (outline != null) outline.effectColor = new Color(0f, 0f, 0f, amount > 0 ? 0.9f : emptyAlpha);
        }
    }

    bool SameList(List<string> current)
    {
        if (current.Count != names.Count) return false;
        for (int i = 0; i < names.Count; i++) if (names[i] != current[i]) return false;
        return true;
    }

    void Rebuild(List<string> current)
    {
        foreach (Text old in rows) if (old != null) Destroy(old.gameObject);
        rows.Clear(); names.Clear(); colors.Clear();
        TileMap map = robotManager.GetComponent<TileMap>();
        foreach (string name in current)
        {
            names.Add(name);
            Color color = Color.white;
            if (map != null)
                foreach (ResourceTable.ResourceDef def in map.ActiveResourceTable.resources)
                    if (def.consumable && string.Equals(def.RobotName, name, System.StringComparison.OrdinalIgnoreCase)) { color = def.color; break; }
            colors.Add(color);
            rows.Add(Instantiate(rowPrefab, content));
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(content);
    }
}
