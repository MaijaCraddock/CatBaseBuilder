using System.Collections.Generic;
using UnityEngine;

// The upgrades the shop offers, in the order it lists them. Add an UpgradeSO here to put it in the shop.
[CreateAssetMenu(fileName = "UpgradeList", menuName = "CatBaseBuilder/Upgrade List")]
public class UpgradeListSO : ScriptableObject
{
    public List<UpgradeSO> upgrades = new List<UpgradeSO>();
}
