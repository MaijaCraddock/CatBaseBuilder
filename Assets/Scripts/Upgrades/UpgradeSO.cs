using UnityEngine;

// One kind of robot upgrade as data (a ScriptableObject, the Code Monkey way: create more with Assets > Create > CatBaseBuilder > Upgrade, list them in the
// UpgradeListSO). Every price lives here: each level has its own list of resource costs, edit them in the Inspector. An upgrade has N levels (the
// rectangles under it in the shop); the player buys them in order and the effect is the sum of the values of the levels owned.
[CreateAssetMenu(fileName = "NewUpgrade", menuName = "CatBaseBuilder/Upgrade")]
public class UpgradeSO : ScriptableObject
{
    public enum Effect
    {
        FuelCapacity,        // + value fuel in the tank
        CargoCapacity,       // + value items carried (gatherers)
        Speed,               // + value tiles per second
        FuelEfficiency,      // value = share of the fuel NOT burned (0.15 = 15% less), all levels added, at most 80%
        CrossMountains,      // the robot may cross high mountains (any level)
        CrossWater,          // the robot may cross water (any level)
        ReturnRefund,        // + value (0.15 = 15 points) to the share of its launch price a returning gatherer brings back; the total is capped at 100%
    }

    [System.Serializable]
    public class Level
    {
        [Tooltip("What this level costs, taken from the stock. Empty = free.")]
        public ResourceCost[] costs;
        [Tooltip("What this level adds (see Effect). Ignored by the crossing upgrades.")]
        public float value = 1f;
    }

    public string displayName = "Upgrade";
    [TextArea(3, 8)] public string description = "";
    public Effect effect;
    [Tooltip("One entry per level: the price and the value of that level. The number of entries is the number of rectangles in the shop.")]
    public Level[] levels = new Level[] { new Level() };

    [Header("Defaults the shop starts with (the player can change them)")]
    [Range(0f, 1f)] public float defaultFrequency = 1f;
    public bool defaultForGatherers = true;
    public bool defaultForExplorer = true;

    public int LevelCount { get { return levels != null ? levels.Length : 0; } }

    // the sum of the values of the first `owned` levels
    public float TotalValue(int owned)
    {
        float sum = 0f;
        for (int i = 0; i < owned && i < LevelCount; i++) sum += levels[i].value;
        return sum;
    }

    // what the upgrade does at `owned` levels, for the shop's description
    public string EffectText(int owned)
    {
        float v = TotalValue(owned);
        switch (effect)
        {
            case Effect.FuelCapacity: return "+" + v.ToString("0.#") + " fuel in the tank";
            case Effect.CargoCapacity: return "+" + v.ToString("0.#") + " items carried";
            case Effect.Speed: return "+" + v.ToString("0.#") + " tiles per second";
            case Effect.FuelEfficiency: return Mathf.RoundToInt(Mathf.Min(v, 0.8f) * 100f) + "% less fuel burned";
            case Effect.ReturnRefund: return "+" + Mathf.RoundToInt(v * 100f) + " points of the launch price brought back (max 100% in all)";
            case Effect.CrossMountains: return "can cross high mountains";
            default: return "can cross water";
        }
    }

    public static string CostText(ResourceCost[] costs)
    {
        if (costs == null || costs.Length == 0) return "free";
        var parts = new System.Collections.Generic.List<string>();
        foreach (ResourceCost c in costs) parts.Add(c.amount + " " + c.resource);
        return string.Join(", ", parts.ToArray());
    }
}
