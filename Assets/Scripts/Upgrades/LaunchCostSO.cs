using System.Collections.Generic;
using UnityEngine;

// What launching a robot costs, as data (edit it in the Inspector, the Code Monkey way: Assets > Create > CatBaseBuilder > Launch Cost).
// The price is paid from the stock when the robot leaves. Every upgrade the player owns that the kind of robot receives makes it dearer: with n = the
// upgrade's frequency in steps of 10% (50% = 5), the upgrade adds EACH resource of `upgradeBaseIncrease` times
//     upgradeMultiplier^(n - 1)        (n = 0: nothing)
// so an increase of "2 Wood, 1 Copper" with multiplier 1.2 adds 2 Wood + 1 Copper at 10%, 2.4 Wood + 1.2 Copper at 20% and about 10 Wood + 5 Copper at
// 100%. The increases of all upgrades are added to the base price and every resource is rounded up at the end.
[CreateAssetMenu(fileName = "LaunchCost", menuName = "CatBaseBuilder/Launch Cost")]
public class LaunchCostSO : ScriptableObject
{
    [Tooltip("Price of a gatherer robot (any resource).")]
    public ResourceCost[] gathererCost = { new ResourceCost("Wood", 5) };
    [Tooltip("Share of its launch price a gatherer brings back (as stock) when it returns to the ship, on top of its cargo. Return upgrades (the ReturnRefund effect) add to it, up to 100%. Explorers are free and never return.")]
    [Range(0f, 1f)] public float baseRefundShare = 0.25f;

    [Header("What upgrades add (see the formula above)")]
    [Tooltip("Which resources an upgrade that appears on 10% of the robots adds to the launch price, and how much of each.")]
    public ResourceCost[] upgradeBaseIncrease = { new ResourceCost("Wood", 2) };
    [Tooltip("Each further 10% of appearance multiplies that increase by this (1.2 = 20% more per step).")]
    [Min(1f)] public float upgradeMultiplier = 1.2f;

    // the multiple of the base increase one upgrade that appears with this chance (0..1) adds: 0 at 0%, 1 at 10%, then x multiplier per 10%
    public float Steps(float frequency)
    {
        int n = Mathf.RoundToInt(Mathf.Clamp01(frequency) * 10f);
        return n <= 0 ? 0f : Mathf.Pow(upgradeMultiplier, n - 1);
    }

    // the price of a kind ("Explorer" or a resource name) with the owned upgrades (their frequencies) raising it, every amount rounded up
    public ResourceCost[] Price(string kind, List<float> upgradeFrequencies)
    {
        if (kind == RobotManager.ExplorerKind) return new ResourceCost[0];           // explorers are free
        var total = new Dictionary<string, float>();
        var order = new List<string>();
        ResourceCost[] baseCost = gathererCost;
        if (baseCost != null) foreach (ResourceCost c in baseCost) Add(total, order, c.resource, c.amount);
        float steps = 0f;
        foreach (float f in upgradeFrequencies) steps += Steps(f);
        if (upgradeBaseIncrease != null && steps > 0f)
            foreach (ResourceCost c in upgradeBaseIncrease) Add(total, order, c.resource, c.amount * steps);
        var price = new ResourceCost[order.Count];
        for (int i = 0; i < price.Length; i++) price[i] = new ResourceCost(order[i], Mathf.CeilToInt(total[order[i]] - 0.0001f));
        return price;
    }

    static void Add(Dictionary<string, float> total, List<string> order, string resource, float amount)
    {
        if (string.IsNullOrEmpty(resource)) return;
        if (!total.ContainsKey(resource)) { total[resource] = 0f; order.Add(resource); }
        total[resource] += amount;
    }
}
