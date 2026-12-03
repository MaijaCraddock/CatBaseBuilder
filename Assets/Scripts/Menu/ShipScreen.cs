using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The ship button (top left, round: Ship_Base.png, Ship_Upgraded.png once `upgraded`) and the ship screen it opens: a full screen UI panel where resources
// will be spent on robot upgrades and new configurations. It is an overlay on the same scene, not a second scene: the simulation (robots, barbarians,
// the planner) lives in this scene's objects and must keep running, which an overlay does for free; a second scene would have to be loaded additively
// and the world kept alive anyway. While it is open the world camera draws nothing (its culling mask is empty), the world's own GUI stays quiet
// (ShipScreen.IsOpen), and the map camera is switched off, so the open screen costs the UI only.
//
// The layout is in the scene (Ship Screen Canvas > Panel, the button in the HUD Canvas); this script holds the references and does the work. While the
// screen is open the Ship button shows Embark.png and goes back to the map. The big picture button launches a random robot and clicks like a pen
// (PenClick: it shrinks, greys, and is back to neutral and clickable again after about a second).
public class ShipScreen : MonoBehaviour
{
    public static bool IsOpen { get; private set; }

    [SerializeField] RobotManager robotManager;
    [SerializeField] RoundButtonUI shipButton;
    [SerializeField] GameObject panel;
    [SerializeField] Image backgroundArt;
    [SerializeField] AspectRatioFitter backgroundFitter;
    [SerializeField] Button launchButton;
    [SerializeField] PenClick launchPen;
    [SerializeField] Text launchLabel;
    [SerializeField] Text statusText;
    [SerializeField] Button backButton;

    [Header("Button cluster: the launch circle with the explorer and modifications circles beside it")]
    [SerializeField] RectTransform cluster;
    [SerializeField] Button explorerButton;
    [SerializeField] PenClick explorerPen;
    [SerializeField] Button modsButton;
    [SerializeField] GameObject shopRoot;
    [SerializeField] Vector2 clusterCenterPosition = Vector2.zero;
    [SerializeField] Vector2 clusterLeftPosition = new Vector2(-640f, 0f);
    [SerializeField] float slideSeconds = 0.45f;
    bool shopOpen;
    float slide;                                      // 0 = cluster in the middle, 1 = at the left with the shop open

    [SerializeField] Sprite baseSprite, upgradedSprite, embarkSprite;
    [Tooltip("Set when the ship has been upgraded (later: by the upgrade screen): the button and the background show Ship_Upgraded.")]
    public bool upgraded;
    [SerializeField] Vector2 shipIconFocus = new Vector2(0.60f, 0.52f);
    [SerializeField] float shipIconZoom = 1.5f;
    [SerializeField] Vector2 embarkIconFocus = new Vector2(0.45f, 0.58f);
    [SerializeField] float embarkIconZoom = 1.5f;

    bool shownUpgraded, shownEmbark;
    string lastResult;
    float nextRefresh;
    int cameraMaskBefore;
    MapCamera mapCamera;

    void Start()
    {
        IsOpen = false;
        if (robotManager == null) robotManager = FindAnyObjectByType<RobotManager>();
        shipButton.Button.onClick.AddListener(() => { if (IsOpen) Close(); else Open(); });         // the same button goes back to the map while the screen is open
        backButton.onClick.AddListener(Close);
        launchButton.onClick.AddListener(LaunchRandom);
        explorerButton.onClick.AddListener(LaunchExplorer);
        modsButton.onClick.AddListener(() => { shopOpen = !shopOpen; if (shopOpen) shopRoot.SetActive(true); });
        ShowShipPicture();
        shownUpgraded = upgraded; shownEmbark = false;
        shopRoot.SetActive(false);
        panel.SetActive(false);
    }

    void OnDestroy() { if (IsOpen) Close(); }

    public void Open()
    {
        if (IsOpen) return;
        IsOpen = true;
        Camera cam = Camera.main;
        if (cam != null)
        {
            cameraMaskBefore = cam.cullingMask;
            cam.cullingMask = 0;                                    // nothing is drawn: the simulation goes on, unseen
            mapCamera = cam.GetComponent<MapCamera>();
            if (mapCamera != null) mapCamera.enabled = false;
        }
        panel.SetActive(true);
        nextRefresh = 0f;
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Camera cam = Camera.main;
        if (cam != null) cam.cullingMask = cameraMaskBefore;
        if (mapCamera != null) mapCamera.enabled = true;
        if (panel != null) panel.SetActive(false);
    }

    void Update()
    {
        // the button's picture: the ship (base or upgraded) on the map, Embark while the ship screen is open
        bool embark = IsOpen && embarkSprite != null;
        if (upgraded != shownUpgraded || embark != shownEmbark)
        {
            shownUpgraded = upgraded; shownEmbark = embark;
            if (embark) shipButton.SetIcon(embarkSprite, embarkIconFocus, embarkIconZoom);
            else ShowShipPicture();
            RefreshBackground();
        }
        if (IsOpen) SlideCluster();
        if (!IsOpen || Time.unscaledTime < nextRefresh) return;
        nextRefresh = Time.unscaledTime + 1f;           // the check scans the map once per resource, so once a second is plenty
        RefreshLaunchable();
    }

    // the modifications button slides every button to the left middle of the screen and opens the shop in the middle (and back)
    void SlideCluster()
    {
        slide = Mathf.MoveTowards(slide, shopOpen ? 1f : 0f, Time.unscaledDeltaTime / Mathf.Max(slideSeconds, 0.01f));
        float eased = slide * slide * (3f - 2f * slide);                       // smoothstep
        cluster.anchoredPosition = Vector2.Lerp(clusterCenterPosition, clusterLeftPosition, eased);
        if (!shopOpen && slide <= 0f && shopRoot.activeSelf) shopRoot.SetActive(false);
        var group = shopRoot.GetComponent<CanvasGroup>();
        if (group != null) group.alpha = eased;
    }

    void LaunchExplorer()
    {
        if (robotManager == null) return;
        robotManager.LaunchExplorer();
        nextRefresh = 0f;
    }

    void ShowShipPicture()
    {
        shipButton.SetIcon(upgraded && upgradedSprite != null ? upgradedSprite : baseSprite, shipIconFocus, shipIconZoom);
        RefreshBackground();
    }

    // the screen's background is the ship picture the button shows on the map (Ship_Upgraded once `upgraded`, else Ship_Base), cropped to fill
    void RefreshBackground()
    {
        Sprite s = upgraded && upgradedSprite != null ? upgradedSprite : baseSprite;
        backgroundArt.sprite = s;
        backgroundArt.enabled = s != null;
        if (s != null) backgroundFitter.aspectRatio = s.rect.width / s.rect.height;
    }

    // greys the big button out when nothing can be launched, and lists what could be
    void RefreshLaunchable()
    {
        if (robotManager == null) return;
        List<string> kinds = robotManager.LaunchableKinds();                   // can be paid for
        List<string> inSight = robotManager.LaunchableKinds(false);            // could go, if it were paid for
        bool gatherersAvailable = kinds.Exists(k => k != RobotManager.ExplorerKind);
        launchPen.Available = gatherersAvailable;
        explorerPen.Available = kinds.Contains(RobotManager.ExplorerKind);
        launchLabel.color = gatherersAvailable ? Color.white : new Color(1f, 1f, 1f, 0.45f);
        // every gatherer costs the same (explorers are free): one price, for the first gatherer kind
        string gatherer = inSight.Find(k => k != RobotManager.ExplorerKind);
        if (gatherer == null) { List<string> names = robotManager.RobotResourceNames(); gatherer = names.Count > 0 ? names[0] : null; }
        string can;
        if (inSight.Count == 0) can = "Nothing can be launched yet: explore the fog first.";
        else if (gatherer == null) can = "Explorers are free.";
        else
        {
            ResourceCost[] price = robotManager.LaunchPrice(gatherer);
            can = "Launch cost: " + UpgradeSO.CostText(price) + (robotManager.CanAfford(price) ? "" : "  (not enough)");
        }
        statusText.text = (string.IsNullOrEmpty(lastResult) ? "" : lastResult + "\n") + can;
    }

    // the big button: one random robot out of everything that can be launched right now (an iron robot only when iron is in sight, for example)
    void LaunchRandom()
    {
        if (robotManager == null) return;
        robotManager.LaunchRandom(out lastResult);
        RefreshLaunchable();
        nextRefresh = Time.unscaledTime + 1f;
    }
}
