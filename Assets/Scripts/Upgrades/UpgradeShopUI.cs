using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The shop (middle of the ship screen): two columns. Left, the list of upgrades (UpgradeItemUI rows with their level rectangles). Right, the selected
// upgrade: description, what it does now, the price of the next level with a Buy button, a slider for how often a robot gets it, and a check mark per
// kind of robot (explorer, one per resource) that says who receives it. Prices and effects are in the UpgradeSO assets; the layout is in the scene.
public class UpgradeShopUI : MonoBehaviour
{
    [SerializeField] UpgradeManager manager;
    [SerializeField] RobotManager robotManager;

    [Header("Left column")]
    [SerializeField] RectTransform listContent;
    [SerializeField] UpgradeItemUI itemPrefab;

    [Header("Right column")]
    [SerializeField] Text titleText;
    [SerializeField] Text descriptionText;
    [SerializeField] Text effectText;
    [SerializeField] Text costText;
    [SerializeField] Button buyButton;
    [SerializeField] Text buyLabel;
    [SerializeField] Slider frequencySlider;
    [SerializeField] Text frequencyText;
    [SerializeField] RectTransform receiverContent;
    [SerializeField] Toggle receiverPrefab;
    [SerializeField] GameObject detailRoot;               // hidden until an upgrade is selected
    [SerializeField] Text stockText;

    readonly Dictionary<UpgradeSO, UpgradeItemUI> items = new Dictionary<UpgradeSO, UpgradeItemUI>();
    readonly Dictionary<string, Toggle> toggles = new Dictionary<string, Toggle>();
    UpgradeSO selected;
    bool refreshing;
    float nextStock;

    void Awake()
    {
        buyButton.onClick.AddListener(() => { if (selected != null) manager.TryBuy(selected); });
        frequencySlider.minValue = 0f; frequencySlider.maxValue = 1f; frequencySlider.wholeNumbers = false;
        frequencySlider.onValueChanged.AddListener(v => { if (!refreshing && selected != null) manager.SetFrequency(selected, Mathf.Round(v * 20f) / 20f); });
    }

    void OnEnable()
    {
        if (manager == null) manager = FindAnyObjectByType<UpgradeManager>();
        if (robotManager == null) robotManager = FindAnyObjectByType<RobotManager>();
        manager.OnChanged += OnChanged;
        BuildList();
        if (selected == null && manager.Upgrades.Count > 0) selected = manager.Upgrades[0];
        RefreshAll();
    }

    void OnDisable() { if (manager != null) manager.OnChanged -= OnChanged; }

    void OnChanged(object sender, System.EventArgs e) { RefreshAll(); }

    void Update()
    {
        if (Time.unscaledTime < nextStock) return;
        nextStock = Time.unscaledTime + 0.25f;
        RefreshStockAndBuy();
    }

    void BuildList()
    {
        foreach (UpgradeItemUI old in items.Values) if (old != null) Destroy(old.gameObject);
        items.Clear();
        foreach (UpgradeSO upgrade in manager.Upgrades)
        {
            if (upgrade == null) continue;
            UpgradeItemUI item = Instantiate(itemPrefab, listContent);
            item.Setup(upgrade);
            UpgradeSO captured = upgrade;
            item.Button.onClick.AddListener(() => { selected = captured; RefreshAll(); });
            items[upgrade] = item;
        }
    }

    void RefreshAll()
    {
        refreshing = true;
        foreach (var pair in items) pair.Value.Refresh(manager.Level(pair.Key), pair.Key == selected);
        detailRoot.SetActive(selected != null);
        if (selected != null)
        {
            titleText.text = selected.displayName;
            descriptionText.text = selected.description;
            int owned = manager.Level(selected);
            effectText.text = owned > 0 ? "Now: " + selected.EffectText(owned) : "Not bought yet. Each level: " + selected.EffectText(1);
            frequencySlider.value = manager.Frequency(selected);
            frequencyText.text = "Appears on " + Mathf.RoundToInt(manager.Frequency(selected) * 100f) + "% of robots";
            BuildReceivers();
        }
        refreshing = false;
        RefreshStockAndBuy();
    }

    // one check mark per kind of robot: Explorer and each resource
    void BuildReceivers()
    {
        List<string> kinds = manager.ReceiverKinds();
        bool rebuild = toggles.Count != kinds.Count;
        if (!rebuild) foreach (string k in kinds) if (!toggles.ContainsKey(k)) { rebuild = true; break; }
        if (rebuild)
        {
            foreach (Toggle old in toggles.Values) if (old != null) Destroy(old.gameObject);
            toggles.Clear();
            foreach (string kind in kinds)
            {
                Toggle t = Instantiate(receiverPrefab, receiverContent);
                t.GetComponentInChildren<Text>().text = kind == RobotManager.ExplorerKind ? "Explorer" : kind + " gatherer";
                string captured = kind;
                t.onValueChanged.AddListener(on => { if (!refreshing && selected != null) manager.SetReceives(selected, captured, on); });
                toggles[kind] = t;
            }
        }
        foreach (string kind in kinds) toggles[kind].SetIsOnWithoutNotify(manager.Receives(selected, kind));
    }

    void RefreshStockAndBuy()
    {
        if (robotManager != null && stockText != null)
        {
            var parts = new List<string>();
            foreach (var pair in robotManager.Stock) if (pair.Value > 0) parts.Add(pair.Value + " " + pair.Key);
            stockText.text = "Stock: " + (parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "empty");
        }
        if (selected == null) return;
        bool maxed = manager.IsMaxed(selected);
        costText.text = maxed ? "Fully upgraded" : "Next level costs: " + UpgradeSO.CostText(manager.NextCosts(selected));
        buyButton.interactable = manager.CanAfford(selected);
        buyLabel.text = maxed ? "Maxed" : "Buy level " + (manager.Level(selected) + 1);
    }
}
