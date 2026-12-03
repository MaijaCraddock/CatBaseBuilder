using System;
using System.Collections.Generic;
using UnityEngine;

// What the player has bought and how it is dealt out. The prices and effects are data (UpgradeSO); this keeps, for each upgrade, the level owned, how often
// a robot gets it (0..100%) and which kinds of robot get it (an explorer, or a gatherer for each resource), and turns that into robot designs:
// RobotManager asks Apply for the design of every robot it launches. Buying takes the cost from the stock (RobotManager.TrySpend).
public class UpgradeManager : MonoBehaviour
{
    [SerializeField] UpgradeListSO list;
    [SerializeField] RobotManager robotManager;
    [SerializeField] LaunchCostSO launchCost;

    public event EventHandler OnChanged;                      // something was bought or tuned

    class State
    {
        public int level;
        public float frequency;
        public readonly HashSet<string> excluded = new HashSet<string>();   // kinds that do NOT get it (so a resource added later is included)
    }

    readonly Dictionary<UpgradeSO, State> states = new Dictionary<UpgradeSO, State>();

    public IReadOnlyList<UpgradeSO> Upgrades { get { return list != null ? list.upgrades : new List<UpgradeSO>(); } }

    RobotManager Robots { get { if (robotManager == null) robotManager = FindAnyObjectByType<RobotManager>(); return robotManager; } }

    State StateOf(UpgradeSO upgrade)
    {
        State s;
        if (states.TryGetValue(upgrade, out s)) return s;
        s = new State { frequency = upgrade.defaultFrequency };
        if (!upgrade.defaultForExplorer) s.excluded.Add(RobotManager.ExplorerKind);
        if (!upgrade.defaultForGatherers && Robots != null) foreach (string name in Robots.RobotResourceNames()) s.excluded.Add(name);
        states[upgrade] = s;
        return s;
    }

    // ---------------- buying ----------------

    public int Level(UpgradeSO upgrade) { return StateOf(upgrade).level; }
    public bool IsMaxed(UpgradeSO upgrade) { return Level(upgrade) >= upgrade.LevelCount; }
    public ResourceCost[] NextCosts(UpgradeSO upgrade) { return IsMaxed(upgrade) ? null : upgrade.levels[Level(upgrade)].costs; }
    public bool CanAfford(UpgradeSO upgrade) { return !IsMaxed(upgrade) && Robots != null && Robots.CanAfford(NextCosts(upgrade)); }

    // buys the next level if the stock has the cost; false when maxed or too poor
    public bool TryBuy(UpgradeSO upgrade)
    {
        if (IsMaxed(upgrade) || Robots == null || !Robots.TrySpend(NextCosts(upgrade))) return false;
        StateOf(upgrade).level++;
        Changed();
        return true;
    }

    // ---------------- tuning ----------------

    public float Frequency(UpgradeSO upgrade) { return StateOf(upgrade).frequency; }

    public void SetFrequency(UpgradeSO upgrade, float frequency)
    {
        StateOf(upgrade).frequency = Mathf.Clamp01(frequency);
        Changed();
    }

    // the kinds a robot can be: "Explorer" and one per resource
    public List<string> ReceiverKinds()
    {
        var kinds = new List<string> { RobotManager.ExplorerKind };
        if (Robots != null) kinds.AddRange(Robots.RobotResourceNames());
        return kinds;
    }

    public bool Receives(UpgradeSO upgrade, string kind) { return !StateOf(upgrade).excluded.Contains(kind); }

    public void SetReceives(UpgradeSO upgrade, string kind, bool receives)
    {
        State s = StateOf(upgrade);
        if (receives) s.excluded.Remove(kind); else s.excluded.Add(kind);
        Changed();
    }

    void Changed() { if (OnChanged != null) OnChanged(this, EventArgs.Empty); }

    // ---------------- what a launch costs ----------------

    // what launching a robot of this kind costs now (empty when there is no LaunchCostSO): the base price plus, for every owned upgrade this kind
    // receives, the increase set in the LaunchCostSO scaled by the upgrade's frequency
    public ResourceCost[] LaunchCost(string kind)
    {
        if (launchCost == null) return new ResourceCost[0];
        var frequencies = new List<float>();
        foreach (UpgradeSO upgrade in Upgrades)
        {
            if (upgrade == null) continue;
            State s = StateOf(upgrade);
            if (s.level > 0 && !s.excluded.Contains(kind)) frequencies.Add(s.frequency);
        }
        return launchCost.Price(kind, frequencies);
    }

    // what a gatherer built from this design brings back when it returns: the share (base + its return upgrades, at most 100%) of its launch price
    public ResourceCost[] Refund(RobotConfig config, ResourceCost[] paid)
    {
        if (launchCost == null || paid == null) return new ResourceCost[0];
        float share = Mathf.Clamp01(launchCost.baseRefundShare + config.refundBonus);
        var refund = new ResourceCost[paid.Length];
        for (int i = 0; i < refund.Length; i++) refund[i] = new ResourceCost(paid[i].resource, Mathf.RoundToInt(paid[i].amount * share));
        return refund;
    }

    // ---------------- dealing them out ----------------

    // The design of a robot of `kind` ("Explorer" or a resource name) about to be launched from `baseConfig`: each owned upgrade that this kind receives
    // is applied with the upgrade's chance (its frequency). Returns baseConfig itself when nothing applied, else a changed copy tagged with the upgrades
    // (so the robot list shows them as a separate configuration).
    public RobotConfig Apply(RobotConfig baseConfig, string kind)
    {
        RobotConfig config = null;
        string tag = "";
        foreach (UpgradeSO upgrade in Upgrades)
        {
            if (upgrade == null) continue;
            State s = StateOf(upgrade);
            if (s.level <= 0 || s.excluded.Contains(kind)) continue;
            if (s.frequency < 1f && UnityEngine.Random.value >= s.frequency) continue;
            if (config == null) { config = baseConfig.Snapshot(); config.traversal = baseConfig.traversal.Clone(); }
            float total = upgrade.TotalValue(s.level);
            switch (upgrade.effect)
            {
                case UpgradeSO.Effect.FuelCapacity: config.fuelCapacity += total; break;
                case UpgradeSO.Effect.CargoCapacity: if (config.capacity > 0) config.capacity += Mathf.RoundToInt(total); break;
                case UpgradeSO.Effect.Speed: config.speedTilesPerSecond += total; break;
                case UpgradeSO.Effect.FuelEfficiency: config.fuelRatio = Mathf.Max(0.05f, config.fuelRatio * (1f - Mathf.Min(total, 0.8f))); break;
                case UpgradeSO.Effect.ReturnRefund: config.refundBonus += total; break;
                case UpgradeSO.Effect.CrossMountains: config.traversal.canCrossMountains = true; break;
                case UpgradeSO.Effect.CrossWater: config.traversal.canCrossWater = true; break;
            }
            tag += (tag.Length == 0 ? "" : ", ") + upgrade.displayName + " " + s.level;
        }
        if (config == null) return baseConfig;
        config.upgradeTag = " [" + tag + "]";
        return config;
    }
}
