using System.Collections.Generic;
using DungeonTower.Core;
using TMPro;
using UnityEngine;

namespace DungeonTower.UI
{
    /// <summary>
    /// The blacksmith's panel. For now: buy weapon-group upgrades, +1 damage
    /// per level for every hero using that weapon group. Put this on the
    /// panel; it refreshes itself whenever the panel is shown.
    /// </summary>
    public sealed class BlacksmithView : MonoBehaviour
    {
        [SerializeField] private UpgradeRowView _rowPrefab;
        [Tooltip("Rows are created here. A Vertical Layout Group works well.")]
        [SerializeField] private Transform _rowContainer;
        [SerializeField] private TextMeshProUGUI _gemsLabel;
        [Tooltip("Optional. Says why a purchase didn't happen.")]
        [SerializeField] private TextMeshProUGUI _messageLabel;

        [Header("Weapon upgrades (placeholder numbers, tune freely)")]
        [Tooltip("Which weapon groups can be upgraded, in the order shown.")]
        [SerializeField] private List<WeaponId> _groups = new List<WeaponId>
        {
            WeaponId.Sword, WeaponId.Mace, WeaponId.Axe, WeaponId.WarAxe,
            WeaponId.Spear, WeaponId.Bow, WeaponId.Staff, WeaponId.Wand, WeaponId.Shield
        };
        [SerializeField, Min(1)] private int _maxLevel = 5;
        [Tooltip("Gems for the first level.")]
        [SerializeField, Min(0)] private int _baseCost = 10;
        [Tooltip("Extra gems for each level already bought.")]
        [SerializeField, Min(0)] private int _costPerLevel = 10;

        private void OnEnable()
        {
            Say(string.Empty);
            Refresh();
        }

        // Level 0 -> 1 costs the base; every level after costs a bit more.
        private int CostFor(int currentLevel) => _baseCost + _costPerLevel * currentLevel;

        private void Buy(WeaponId group)
        {
            int level = TownUpgrades.WeaponLevel(group);
            if (level >= _maxLevel) return;

            if (!ProfileService.TrySpendGems(CostFor(level)))
            {
                Say("Not enough gems.");
                Refresh();
                return;
            }

            ProfileService.SetUpgradeLevel(TownUpgrades.WeaponKey(group), level + 1);
            Say($"{Name(group)} mastery is now level {level + 1}.");
            Refresh();
        }

        public void Refresh()
        {
            if (_gemsLabel != null) _gemsLabel.text = $"Gems: {ProfileService.Gems}";
            if (_rowContainer == null || _rowPrefab == null) return;

            for (int i = _rowContainer.childCount - 1; i >= 0; i--)
                Destroy(_rowContainer.GetChild(i).gameObject);

            foreach (var group in _groups)
            {
                var captured = group;   // the click runs later, so keep this loop's value
                int level = TownUpgrades.WeaponLevel(group);
                bool maxed = level >= _maxLevel;
                int cost = CostFor(level);

                var row = Instantiate(_rowPrefab, _rowContainer);
                row.Bind(
                    $"{Name(group)} mastery",
                    $"Level {level}/{_maxLevel}",
                    $"+{level} damage with {Name(group)} weapons" + (maxed ? "" : $"  (next: +{level + 1})"),
                    maxed ? "Maxed" : $"Upgrade ({cost} gems)",
                    !maxed && ProfileService.Gems >= cost,
                    () => Buy(captured));
            }
        }

        // "WarAxe" -> "War Axe"
        private static string Name(WeaponId group) => group == WeaponId.WarAxe ? "War Axe" : group.ToString();

        private void Say(string text)
        {
            if (_messageLabel != null) _messageLabel.text = text;
        }
    }
}
