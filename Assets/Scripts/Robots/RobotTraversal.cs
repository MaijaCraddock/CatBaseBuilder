using System.Collections.Generic;
using UnityEngine;

// How a kind of robot moves over the tile map, as designer facing numbers: what each terrain costs to enter (1 = normal travel, 2 = twice as slow),
// whether it may cross mountains or water at all, and its speed in particular biomes. The default robot cannot cross mountains or water; an upgrade
// sets canCrossMountains / canCrossWater, and even then those tiles stay slower than normal ground (mountainCost, waterCost).
//
// "Mountain" means the high mountains (the Alpine and Peaks tiers of the default biome table, see TileClassMap): the foothills below are walkable.
// The searches do not use this class directly: MovementProfile turns it into a small cost table, and that table is what gets cached per kind of robot.
[System.Serializable]
public class RobotTraversal
{
    [System.Serializable]
    public class BiomeSpeed
    {
        [Tooltip("A biome name from the BiomeTable, for example Desert.")]
        public string biome = "Desert";
        [Tooltip("How fast the robot is there compared with normal: 2 = twice as fast, 0.5 = half as fast. Only time changes, fuel use does not (see RobotConfig.fuelRatio).")]
        [Min(0.05f)] public float speed = 1f;
    }

    public string name = "Default robot";

    [Header("Terrain cost (1 = normal travel)")]
    public float grass = 1.0f;
    public float sand = 1.25f;
    public float wood = 1.5f;
    public float snow = 1.8f;
    public float foothills = 1.3f;

    [Header("Mountains and water (need an upgrade)")]
    public bool canCrossMountains = false;
    public bool canCrossWater = false;
    [Tooltip("Cost of high mountains once the robot may cross them: still a bit slower than normal travel.")]
    public float mountainCost = 1.5f;
    [Tooltip("Cost of water once the robot may cross it.")]
    public float waterCost = 1.3f;

    [Header("Biomes")]
    [Tooltip("Speed in particular biomes, on top of the terrain: a desert runner has Desert at 2.")]
    public List<BiomeSpeed> biomeSpeeds = new List<BiomeSpeed>();

    public static RobotTraversal Default() { return new RobotTraversal(); }

    // an independent copy (upgrades change one robot's copy, never the shared design)
    public RobotTraversal Clone()
    {
        var copy = (RobotTraversal)MemberwiseClone();
        copy.biomeSpeeds = new List<BiomeSpeed>(biomeSpeeds);
        return copy;
    }
}

// One robot design: how it moves, how much fuel it burns for that, its tank and its load. fuelRatio is a ratio of normal: 1 burns one fuel per cost unit
// (the standard robot), 0.5 is an efficient robot that goes twice as far on a tank, 2 a thirsty one that goes half as far. Two designs that only differ
// in fuel ratio, tank, speed or load share the same routes: only the traversal decides where a robot can go and how long it takes.
[System.Serializable]
public class RobotConfig
{
    public string name = "Robot";
    public RobotTraversal traversal = RobotTraversal.Default();
    [Tooltip("Fuel burned per cost unit travelled, as a ratio of normal. 1 = standard, below 1 efficient, above 1 thirsty.")]
    [Min(0f)] public float fuelRatio = 1f;
    [Tooltip("Tank size.")]
    [Min(1f)] public float fuelCapacity = 300f;
    [Tooltip("Tiles per second on ground of cost 1. Rougher terrain divides it by its cost.")]
    [Min(0.1f)] public float speedTilesPerSecond = 5f;
    [Tooltip("How much the robot carries. It keeps gathering until it is full, the way home would use up all its fuel, or there is nothing left in sight. Explorers carry nothing.")]
    [Min(0)] public int capacity = 12;
    [Tooltip("Keep out of every region that is KNOWN (outside the fog) to hold a barbarian. This is a separate kind of robot for route caching: its routes are cached together with the set of contested regions they were made for, and made again when the barbarians have moved. A barbarian in the fog does not count.")]
    public bool avoidContestedLand = false;
    [Tooltip("The letter the robot is drawn as.")]
    public string glyph = "@";

    // the name the robot list groups by: the design plus the options that make it a separate kind of robot
    public string Label { get { return name + upgradeTag + (avoidContestedLand ? " (avoids contested land)" : ""); } }

    // the upgrades this robot was given, e.g. " [Fuel Tank 2, Mountain Boots 1]" (set by UpgradeManager.Apply; empty for the plain design)
    [System.NonSerialized] public string upgradeTag = "";

    // added to the launch price refund share by return upgrades (see LaunchCostSO.baseRefundShare)
    [System.NonSerialized] public float refundBonus;

    // a copy that later changes to the design (the avoid button) do not touch: robots remember the design they were built with
    public RobotConfig Snapshot() { return (RobotConfig)MemberwiseClone(); }

    public static RobotConfig Gatherer() { return new RobotConfig(); }
    public static RobotConfig Explorer()
    {
        return new RobotConfig { name = "Explorer", fuelCapacity = 600f, glyph = "E", capacity = 0 };
    }
}
