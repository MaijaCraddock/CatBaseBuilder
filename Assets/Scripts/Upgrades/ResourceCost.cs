using UnityEngine;

// An amount of one resource, as the robots and the stock call it (RobotResourceNames: "Wood", "Iron", ...). Used for the price of an upgrade level.
[System.Serializable]
public struct ResourceCost
{
    [Tooltip("A resource name as the stock shows it: Wood, Copper, Coal, Stone, Iron, Gold, Oil, Oasis.")]
    public string resource;
    [Min(0)] public int amount;

    public ResourceCost(string resource, int amount) { this.resource = resource; this.amount = amount; }
}
