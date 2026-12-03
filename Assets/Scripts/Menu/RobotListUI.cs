using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The robot button (top left, round, Robot.png) and the drop down it opens: one header per robot configuration with the number of robots of it alive;
// clicking a header opens it into one row per robot (what it is doing, Fuel and Capacity). Clicking a row selects that robot, double clicking moves the
// map view to it. Rows keep their text up to date a few times a second and are rebuilt only when the set of robots or the open headers change.
//
// The layout is in the scene (HUD Canvas: the button, the Robot List panel with its scroll view) and in two prefabs (RobotListHeader, RobotListRow);
// this script only holds the references and fills the list.
public class RobotListUI : MonoBehaviour
{
    [SerializeField] RobotManager robotManager;
    [SerializeField] RoundButtonUI robotButton;
    [SerializeField] Sprite robotSprite;
    [SerializeField] Vector2 iconFocus = new Vector2(0.42f, 0.55f);
    [SerializeField] float iconZoom = 1.05f;

    [SerializeField] RectTransform dropdown;             // the panel that opens (its height follows the list)
    [SerializeField] RectTransform content;              // where the rows go (a vertical layout inside a scroll view)
    [SerializeField] Text emptyText;                     // shown in the content when no robot is alive
    [SerializeField] RobotListRow headerPrefab;
    [SerializeField] RobotListRow rowPrefab;
    [SerializeField] float dropdownMaxHeight = 640f;
    [SerializeField] float refreshSeconds = 0.25f;

    readonly HashSet<string> expanded = new HashSet<string>();
    readonly List<Robot> shownRobots = new List<Robot>();
    readonly List<string> shownGroups = new List<string>();
    readonly Dictionary<Robot, Text> rowTexts = new Dictionary<Robot, Text>();
    readonly Dictionary<string, Text> headerTexts = new Dictionary<string, Text>();
    readonly Dictionary<string, List<Robot>> groups = new Dictionary<string, List<Robot>>();
    readonly List<string> groupOrder = new List<string>();
    float nextRefresh;
    bool open, dirty;

    public bool IsOpen { get { return open; } }

    void Start()
    {
        if (robotManager == null) robotManager = FindAnyObjectByType<RobotManager>();
        robotButton.SetIcon(robotSprite, iconFocus, iconZoom);
        robotButton.Button.onClick.AddListener(Toggle);
        dropdown.gameObject.SetActive(false);
    }

    public void Toggle()
    {
        open = !open;
        dropdown.gameObject.SetActive(open);
        dirty = true;
        nextRefresh = 0f;
    }

    void Update()
    {
        if (!open || robotManager == null) return;
        if (Time.unscaledTime < nextRefresh && !dirty) return;
        nextRefresh = Time.unscaledTime + refreshSeconds;
        Collect();
        if (dirty || StructureChanged()) Rebuild();
        dirty = false;
        UpdateTexts();
    }

    // the living robots, grouped by configuration
    void Collect()
    {
        groups.Clear(); groupOrder.Clear();
        foreach (Robot r in robotManager.Robots)
        {
            if (r == null || r.Finished) continue;
            string key = r.Config != null ? r.Config.Label : "Robot";
            List<Robot> list;
            if (!groups.TryGetValue(key, out list)) { list = new List<Robot>(); groups[key] = list; groupOrder.Add(key); }
            list.Add(r);
        }
        groupOrder.Sort(System.StringComparer.Ordinal);
    }

    // the rows that should be on screen, compared with those that are
    bool StructureChanged()
    {
        int g = 0, i = 0;
        foreach (string key in groupOrder)
        {
            if (g >= shownGroups.Count || shownGroups[g] != key) return true;
            g++;
            if (!expanded.Contains(key)) continue;
            foreach (Robot r in groups[key]) { if (i >= shownRobots.Count || shownRobots[i] != r) return true; i++; }
        }
        int expectedRows = 0;
        foreach (string key in groupOrder) if (expanded.Contains(key)) expectedRows += groups[key].Count;
        return g != shownGroups.Count || expectedRows != shownRobots.Count;
    }

    void Rebuild()
    {
        for (int c = content.childCount - 1; c >= 0; c--)
            if (content.GetChild(c).GetComponent<RobotListRow>() != null) Destroy(content.GetChild(c).gameObject);
        shownGroups.Clear(); shownRobots.Clear(); rowTexts.Clear(); headerTexts.Clear();
        foreach (string key in groupOrder)
        {
            shownGroups.Add(key);
            MakeHeader(key);
            if (!expanded.Contains(key)) continue;
            foreach (Robot r in groups[key]) { shownRobots.Add(r); MakeRow(r); }
        }
        emptyText.gameObject.SetActive(groupOrder.Count == 0);
        emptyText.transform.SetAsLastSibling();
        LayoutRebuilder.ForceRebuildLayoutImmediate(content);
        dropdown.sizeDelta = new Vector2(dropdown.sizeDelta.x, Mathf.Min(content.sizeDelta.y, dropdownMaxHeight));
    }

    void MakeHeader(string key)
    {
        RobotListRow header = Instantiate(headerPrefab, content);
        string captured = key;
        header.Button.onClick.AddListener(() => { if (!expanded.Remove(captured)) expanded.Add(captured); dirty = true; });
        headerTexts[key] = header.Label;
    }

    void MakeRow(Robot robot)
    {
        RobotListRow row = Instantiate(rowPrefab, content);
        Robot captured = robot;
        row.Click.onClick = clicks =>
        {
            if (captured == null) return;
            if (clicks == 1) robotManager.Select(captured);
            else if (clicks >= 2) { robotManager.Select(captured); FocusOn(captured); }
        };
        rowTexts[robot] = row.Label;
    }

    void UpdateTexts()
    {
        foreach (string key in shownGroups)
        {
            Text t;
            if (!headerTexts.TryGetValue(key, out t) || t == null) continue;
            int count = groups.ContainsKey(key) ? groups[key].Count : 0;
            t.text = (expanded.Contains(key) ? "v  " : ">  ") + key + "   x" + count + " alive";
        }
        foreach (Robot r in shownRobots)
        {
            Text t;
            if (r == null || !rowTexts.TryGetValue(r, out t) || t == null) continue;
            string cargo = r.Capacity > 0 ? r.carried + "/" + r.Capacity : "-";
            t.text = r.resourceName + "  " + r.state + "   Fuel " + r.fuel.ToString("F0") + "/" + r.fuelCapacity.ToString("F0") + "   Capacity " + cargo;
        }
    }

    // moves the map view to the robot (keeping the zoom, but never farther out than about 60 tiles across)
    void FocusOn(Robot robot)
    {
        Camera cam = Camera.main;
        MapCamera mapCamera = cam != null ? cam.GetComponent<MapCamera>() : null;
        if (mapCamera != null) mapCamera.FocusOn(robot.WorldPosition, 30);
    }
}
