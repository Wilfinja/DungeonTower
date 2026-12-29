using System.Collections.Generic;
using DungeonTower.Items;
using TMPro;
using UnityEngine;

namespace DungeonTower.UI
{
    /// <summary>
    /// The Potion Maker's panel, one list of upgrade rows:
    ///   Belt slots     - every hero's belt starts with 2 slots; buy up to 4.
    ///   Potion upgrades - swap a starting potion for a better one
    ///                     (e.g. Minor Health Potion -> Health Potion).
    /// Put this on the panel; it refreshes itself whenever the panel is shown.
    /// Uses the same row prefab as the Blacksmith.
    /// </summary>
    public sealed class PotionMakerView : MonoBehaviour
    {
        [SerializeField] private UpgradeRowView _rowPrefab;
        [Tooltip("Rows are created here: the Content object of a Scroll View.")]
        [SerializeField] private Transform _rowContainer;
        [SerializeField] private TextMeshProUGUI _gemsLabel;
        [Tooltip("Optional. Says why a purchase didn't happen.")]
        [SerializeField] private TextMeshProUGUI _messageLabel;

        [Tooltip("The potion upgrades for sale. Leave empty to sell only belt slots.")]
        [SerializeField] private PotionUpgradesSO _potionUpgrades;

        [Header("Belt slots (placeholder numbers, tune freely)")]
        [Tooltip("Gems for the first extra slot.")]
        [SerializeField, Min(0)] private int _beltBaseCost = 25;
        [Tooltip("Extra gems for each slot already bought.")]
        [SerializeField, Min(0)] private int _beltCostPerLevel = 25;

        private void OnEnable()
        {
            Say(string.Empty);
            Refresh();
        }

        public void Refresh()
        {
            if (_gemsLabel != null) _gemsLabel.text = $"Gems: {ProfileService.Gems}";
            if (_rowContainer == null || _rowPrefab == null) return;

            for (int i = _rowContainer.childCount - 1; i >= 0; i--)
                Destroy(_rowContainer.GetChild(i).gameObject);

            BuildBeltRow();
            BuildPotionRows();
        }

        private void AddRow(string title, string level, string effect, string buyText, bool canBuy, System.Action onBuy)
        {
            Instantiate(_rowPrefab, _rowContainer).Bind(title, level, effect, buyText, canBuy, onBuy);
        }

        // ---- Belt slots ------------------------------------------------------------

        private int MaxBeltLevel => TownUpgrades.MaxBeltSlots - TownUpgrades.BaseBeltSlots;
        private int BeltCost(int level) => _beltBaseCost + _beltCostPerLevel * level;

        private void BuildBeltRow()
        {
            int level = TownUpgrades.BeltLevel;
            bool maxed = level >= MaxBeltLevel;
            int cost = BeltCost(level);

            AddRow("Belt slots", $"{TownUpgrades.BeltSlots}/{TownUpgrades.MaxBeltSlots} slots",
                maxed ? "Every hero carries a full belt." : $"Every hero's belt holds one more item (next: {TownUpgrades.BeltSlots + 1})",
                maxed ? "Maxed" : $"Upgrade ({cost} gems)",
                !maxed && ProfileService.Gems >= cost,
                BuyBeltSlot);
        }

        private void BuyBeltSlot()
        {
            int level = TownUpgrades.BeltLevel;
            if (level >= MaxBeltLevel) return;
            if (!Pay(BeltCost(level))) return;

            ProfileService.SetUpgradeLevel(TownUpgrades.BeltKey, level + 1);
            Say($"Belts now hold {TownUpgrades.BeltSlots} items.");
            Refresh();
        }

        // ---- Potion upgrades -------------------------------------------------------

        private void BuildPotionRows()
        {
            if (_potionUpgrades == null) return;

            foreach (var entry in _potionUpgrades.Entries)
            {
                if (entry == null || entry.From == null || entry.To == null) continue;
                var captured = entry;
                bool owned = TownUpgrades.OwnsPotion(entry.To);

                // A step in a chain needs the step before it first.
                var before = _potionUpgrades.Before(entry);
                bool locked = before != null && !TownUpgrades.OwnsPotion(before.To);

                string buyText = owned ? "Owned" : locked ? "Locked" : $"Upgrade ({entry.GemCost} gems)";
                string effect = locked
                    ? $"Buy {before.To.Name} first."
                    : $"Heroes who start with a {entry.From.Name} start with a {entry.To.Name} instead.";

                AddRow(entry.To.Name, owned ? "Owned" : "", effect, buyText,
                    !owned && !locked && ProfileService.Gems >= entry.GemCost,
                    () => BuyPotion(captured));
            }
        }

        private void BuyPotion(PotionUpgradesSO.Entry entry)
        {
            if (TownUpgrades.OwnsPotion(entry.To)) return;
            if (!Pay(entry.GemCost)) return;

            ProfileService.SetUpgradeLevel(TownUpgrades.PotionKey(entry.To), 1);
            Say($"{entry.To.Name} unlocked.");
            Refresh();
        }

        // ---- Small helpers ---------------------------------------------------------

        private bool Pay(int gems)
        {
            if (ProfileService.TrySpendGems(gems)) return true;
            Say("Not enough gems.");
            Refresh();
            return false;
        }

        private void Say(string text)
        {
            if (_messageLabel != null) _messageLabel.text = text;
        }
    }
}
