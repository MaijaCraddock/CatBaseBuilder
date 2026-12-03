using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

// The mouse wheel over a slider steps it by 5%.
public class SliderWheel : MonoBehaviour, IScrollHandler
{
    public Slider slider;
    public void OnScroll(PointerEventData e)
    {
        if (slider == null || !slider.interactable || Mathf.Abs(e.scrollDelta.y) < 0.001f) return;
        slider.value = Mathf.Clamp01(Mathf.Round(slider.value * 20f + Mathf.Sign(e.scrollDelta.y)) / 20f);
    }
}

// A small settings screen, opened with the Settings button (top right) or Esc. It has one tab for now, Font, with a picker for each kind of text:
// Descriptors (all the words and numbers) and Tile Occupants (the letters standing on tiles: resources, robots). Each picker has < and > buttons that
// step through the options of FontSettings and a sample line drawn in the chosen font; a change applies at once everywhere and is saved.
// Built in code with Unity UI, like the other temporary controls. Lives on the TileMap object (VoronoiCellObjects adds it).
public class SettingsMenu : MonoBehaviour
{
    GameObject panel;
    Text gridToggleLabel, gridValue;
    Slider gridSlider;
    Text descriptorName, occupantName, descriptorSample, occupantSample, title, tabLabel, closeLabel, openLabel, descriptorCaption, occupantCaption, note;
    readonly System.Collections.Generic.List<Text> descriptorTexts = new System.Collections.Generic.List<Text>();
    bool built;
    [Tooltip("Show the small Settings button in the top right corner (off on the start screen, which has its own).")]
    public bool showOpenButton = true;

    public bool IsOpen { get { return panel != null && panel.activeSelf; } }

    void Start()
    {
        BuildUi();
        FontSettings.Changed += Refresh;
        GameInput.GetOrCreate().OnToggleSettingsAction += GameInput_OnToggleSettingsAction;
    }

    void OnDestroy()
    {
        FontSettings.Changed -= Refresh;
        if (GameInput.Instance != null) GameInput.Instance.OnToggleSettingsAction -= GameInput_OnToggleSettingsAction;
    }

    void GameInput_OnToggleSettingsAction(object sender, System.EventArgs e) { Toggle(); }

    public void Toggle() { if (panel != null) { panel.SetActive(!panel.activeSelf); Refresh(); } }

    void BuildUi()
    {
        if (built || GameObject.Find("Settings Canvas") != null) return;
        built = true;
        if (EventSystem.current == null && FindAnyObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            es.GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
        }

        var canvasObject = new GameObject("Settings Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 20;
        var scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        // the button that opens it
        openLabel = MakeButton(canvasObject.transform, "Settings Button", new Vector2(1f, 1f), new Vector2(-20f, -20f), new Vector2(180f, 48f), new Color(0.2f, 0.22f, 0.28f, 0.95f), 20, Toggle);
        openLabel.text = "Settings";
        if (!showOpenButton) openLabel.transform.parent.gameObject.SetActive(false);        // the start screen has its own Settings box

        // the panel
        panel = new GameObject("Settings Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(canvasObject.transform, false);
        var panelRect = (RectTransform)panel.transform;
        panelRect.anchorMin = panelRect.anchorMax = panelRect.pivot = new Vector2(0.5f, 0.5f);
        panelRect.sizeDelta = new Vector2(760f, 600f);
        panel.GetComponent<Image>().color = new Color(0.07f, 0.08f, 0.11f, 0.97f);

        title = MakeText(panel.transform, "Title", new Vector2(0f, 1f), new Vector2(24f, -20f), new Vector2(400f, 40f), 32, TextAnchor.UpperLeft);
        title.text = "Settings";

        // tabs: only Font for now
        tabLabel = MakeButton(panel.transform, "Font Tab", new Vector2(0f, 1f), new Vector2(24f, -76f), new Vector2(140f, 40f), new Color(0.25f, 0.35f, 0.55f, 1f), 20, null);
        tabLabel.text = "Font";

        // the two pickers
        descriptorCaption = MakeText(panel.transform, "Descriptors Caption", new Vector2(0f, 1f), new Vector2(24f, -140f), new Vector2(700f, 30f), 20, TextAnchor.UpperLeft);
        descriptorCaption.text = "Descriptors  (names, numbers and messages)";
        MakePicker(panel.transform, new Vector2(24f, -176f), FontSettings.Kind.Descriptors, out descriptorName);
        descriptorSample = MakeText(panel.transform, "Descriptors Sample", new Vector2(0f, 1f), new Vector2(24f, -224f), new Vector2(700f, 36f), 24, TextAnchor.UpperLeft);

        occupantCaption = MakeText(panel.transform, "Occupants Caption", new Vector2(0f, 1f), new Vector2(24f, -278f), new Vector2(700f, 30f), 20, TextAnchor.UpperLeft);
        occupantCaption.text = "Tile Occupants  (the letters on tiles: resources, robots)";
        MakePicker(panel.transform, new Vector2(24f, -314f), FontSettings.Kind.TileOccupants, out occupantName);
        occupantSample = MakeText(panel.transform, "Occupants Sample", new Vector2(0f, 1f), new Vector2(24f, -362f), new Vector2(700f, 44f), 32, TextAnchor.UpperLeft);

        // the Voronoi grid kept visible over the tiles: an on/off button and the opacity at full zoom (0 - 100%, the mouse wheel steps it by 5% over the slider)
        var gridCaption = MakeText(panel.transform, "Grid Caption", new Vector2(0f, 1f), new Vector2(24f, -432f), new Vector2(700f, 30f), 20, TextAnchor.UpperLeft);
        gridCaption.text = "Voronoi grid  (keep the region borders visible when zoomed in)";
        gridToggleLabel = MakeButton(panel.transform, "Grid Toggle", new Vector2(0f, 1f), new Vector2(24f, -468f), new Vector2(150f, 40f), new Color(0.25f, 0.28f, 0.36f, 1f), 20, () => { VoronoiGridOverlay.KeepVisible = !VoronoiGridOverlay.KeepVisible; Refresh(); });
        gridSlider = MakeSlider(panel.transform, "Grid Opacity", new Vector2(0f, 1f), new Vector2(194f, -468f), new Vector2(380f, 40f));
        gridSlider.onValueChanged.AddListener(v => { VoronoiGridOverlay.Opacity = v; if (gridValue != null) gridValue.text = Mathf.RoundToInt(v * 100f) + "%"; });
        gridValue = MakeText(panel.transform, "Grid Value", new Vector2(0f, 1f), new Vector2(594f, -468f), new Vector2(90f, 40f), 22, TextAnchor.MiddleLeft);

        closeLabel = MakeButton(panel.transform, "Close Button", new Vector2(1f, 0f), new Vector2(-24f, 20f), new Vector2(140f, 40f), new Color(0.35f, 0.2f, 0.2f, 1f), 20, Toggle);
        closeLabel.text = "Close";
        note = MakeText(panel.transform, "Note", new Vector2(0f, 0f), new Vector2(24f, 20f), new Vector2(520f, 40f), 16, TextAnchor.LowerLeft);
        note.text = "Esc opens and closes this screen";

        panel.SetActive(false);
        Refresh();
    }

    // [<] name [>] for one kind of text
    void MakePicker(Transform parent, Vector2 anchoredFromTopLeft, FontSettings.Kind kind, out Text nameText)
    {
        MakeButton(parent, kind + " Previous", new Vector2(0f, 1f), anchoredFromTopLeft, new Vector2(44f, 40f), new Color(0.25f, 0.28f, 0.36f, 1f), 22, () => Step(kind, -1)).text = "<";
        nameText = MakeText(parent, kind + " Name", new Vector2(0f, 1f), anchoredFromTopLeft + new Vector2(56f, 0f), new Vector2(560f, 40f), 24, TextAnchor.MiddleLeft);
        MakeButton(parent, kind + " Next", new Vector2(0f, 1f), anchoredFromTopLeft + new Vector2(630f, 0f), new Vector2(44f, 40f), new Color(0.25f, 0.28f, 0.36f, 1f), 22, () => Step(kind, 1)).text = ">";
    }

    void Step(FontSettings.Kind kind, int direction)
    {
        FontSettings fonts = FontSettings.Instance;
        if (fonts != null) fonts.Set(kind, fonts.IndexOf(kind) + direction);
    }

    // shows the current choices, and draws all the menu's text in the descriptor font
    void Refresh()
    {
        FontSettings fonts = FontSettings.Instance;
        if (fonts == null || !built || panel == null) return;
        FontSettings.Option d = fonts.Get(FontSettings.Kind.Descriptors), o = fonts.Get(FontSettings.Kind.TileOccupants);
        foreach (Text t in panel.GetComponentsInChildren<Text>(true)) fonts.StyleDescriptor(t, DescriptorBase(t));
        fonts.StyleDescriptor(openLabel, 20);
        bool grid = VoronoiGridOverlay.KeepVisible;
        gridToggleLabel.text = grid ? "Grid: On" : "Grid: Off";
        gridSlider.SetValueWithoutNotify(VoronoiGridOverlay.Opacity);
        gridSlider.interactable = grid;
        gridValue.text = Mathf.RoundToInt(VoronoiGridOverlay.Opacity * 100f) + "%";
        gridValue.color = grid ? Color.white : new Color(1f, 1f, 1f, 0.4f);
        descriptorName.text = d.name;
        occupantName.text = o.name;
        descriptorSample.text = "Archive   Ruins   Crash site   [?]   +4 Iron   Fuel 212 / 300";
        occupantSample.text = "@  x  E     G I C K S     t T     O     " + (char)0x2248;
        // the occupant sample is drawn in the occupants' font, at the size that matches the reference
        occupantSample.font = o.font;
        occupantSample.fontStyle = FontSettings.StyleOf(o);
        occupantSample.fontSize = fonts.SizeFor(o, 32);
    }

    int DescriptorBase(Text t)
    {
        // the size each text was given when it was built, taken from its name
        string n = t.gameObject.name;
        if (n == "Title") return 32;
        if (n.EndsWith("Name")) return 24;
        if (n.EndsWith("Sample")) return 24;
        if (n == "Note") return 16;
        return 20;
    }

    static Text MakeText(Transform parent, string name, Vector2 anchor, Vector2 anchored, Vector2 size, int fontSize, TextAnchor alignment)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = anchored;
        rect.sizeDelta = size;
        var text = go.GetComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = fontSize;
        text.alignment = alignment;
        text.color = Color.white;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        return text;
    }

    static Slider MakeSlider(Transform parent, string name, Vector2 anchor, Vector2 anchored, Vector2 size)
    {
        var root = new GameObject(name, typeof(RectTransform), typeof(Slider), typeof(SliderWheel));
        root.transform.SetParent(parent, false);
        var rect = (RectTransform)root.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = anchored;
        rect.sizeDelta = size;

        var back = new GameObject("Background", typeof(RectTransform), typeof(Image));
        back.transform.SetParent(root.transform, false);
        var backRect = (RectTransform)back.transform;
        backRect.anchorMin = new Vector2(0f, 0.5f); backRect.anchorMax = new Vector2(1f, 0.5f);
        backRect.offsetMin = new Vector2(0f, -5f); backRect.offsetMax = new Vector2(0f, 5f);
        back.GetComponent<Image>().color = new Color(0.2f, 0.22f, 0.28f, 1f);

        var fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(root.transform, false);
        var fillAreaRect = (RectTransform)fillArea.transform;
        fillAreaRect.anchorMin = new Vector2(0f, 0.5f); fillAreaRect.anchorMax = new Vector2(1f, 0.5f);
        fillAreaRect.offsetMin = new Vector2(0f, -5f); fillAreaRect.offsetMax = new Vector2(0f, 5f);
        var fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(fillArea.transform, false);
        var fillRect = (RectTransform)fill.transform;
        fillRect.anchorMin = Vector2.zero; fillRect.anchorMax = Vector2.one; fillRect.offsetMin = fillRect.offsetMax = Vector2.zero;   // the slider sets the right edge
        fill.GetComponent<Image>().color = new Color(0.35f, 0.55f, 0.9f, 1f);

        var handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
        handleArea.transform.SetParent(root.transform, false);
        var handleAreaRect = (RectTransform)handleArea.transform;
        handleAreaRect.anchorMin = Vector2.zero; handleAreaRect.anchorMax = Vector2.one;
        handleAreaRect.offsetMin = new Vector2(10f, 0f); handleAreaRect.offsetMax = new Vector2(-10f, 0f);
        var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
        handle.transform.SetParent(handleArea.transform, false);
        var handleRect = (RectTransform)handle.transform;
        handleRect.anchorMin = new Vector2(0f, 0f); handleRect.anchorMax = new Vector2(0f, 1f);                                      // full height, the slider moves it sideways
        handleRect.offsetMin = new Vector2(-10f, 0f); handleRect.offsetMax = new Vector2(10f, 0f);
        handle.GetComponent<Image>().color = Color.white;

        var slider = root.GetComponent<Slider>();
        slider.fillRect = (RectTransform)fill.transform;
        slider.handleRect = (RectTransform)handle.transform;
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0f; slider.maxValue = 1f;
        slider.value = VoronoiGridOverlay.Opacity;
        root.GetComponent<SliderWheel>().slider = slider;
        return slider;
    }

    static Text MakeButton(Transform parent, string name, Vector2 anchor, Vector2 anchored, Vector2 size, Color color, int fontSize, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = anchored;
        rect.sizeDelta = size;
        var image = go.GetComponent<Image>();
        image.color = color;
        var button = go.GetComponent<Button>();
        button.targetGraphic = image;
        if (onClick != null) button.onClick.AddListener(onClick);

        var text = MakeText(go.transform, "Label", new Vector2(0.5f, 0.5f), Vector2.zero, size, fontSize, TextAnchor.MiddleCenter);
        var textRect = (RectTransform)text.transform;
        textRect.anchorMin = Vector2.zero; textRect.anchorMax = Vector2.one; textRect.offsetMin = textRect.offsetMax = Vector2.zero;
        return text;
    }
}
