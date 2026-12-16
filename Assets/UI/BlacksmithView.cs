using System.Collections.Generic;
using System.Linq;
using DungeonTower.Core;
using DungeonTower.Items;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DungeonTower.UI
{
    /// <summary>
    /// The blacksmith's panel, three tabs sharing one list of rows:
    ///   Weapons   - weapon-group mastery, +1 damage per level for every hero.
    ///   Armory    - unlock better starting gear with gems, and raise the gear budget.
    ///   Loadouts  - pick each hero type's starting weapons and armor, within the budget.
    /// Put this on the panel; it refreshes itself whenever the panel is shown.
    /// The tab buttons are optional: without them only the Weapons tab shows.
    /// </summary>
    public sealed class BlacksmithView : MonoBehaviour
    {
        private enum Tab { Weapons, Armory, Loadouts }
        private enum Slot { Main, Off, Armor }

        [SerializeField] private UpgradeRowView _rowPrefab;
        [Tooltip("Rows are created here. A Vertical Layout Group works well.")]
        [SerializeField] private Transform _rowContainer;
        [SerializeField] private TextMeshProUGUI _gemsLabel;
        [Tooltip("Optional. Says why a purchase didn't happen.")]
        [SerializeField] private TextMeshProUGUI _messageLabel;

        [Header("Tabs (optional)")]
        [SerializeField] private Button _weaponsTab;
        [SerializeField] private Button _armoryTab;
        [SerializeField] private Button _loadoutsTab;

        [Header("Gear (needed for the Armory and Loadouts tabs)")]
        [Tooltip("The list of gear for sale, its point costs and the base budget.")]
        [SerializeField] private StarterKitSO _starterKit;
        [Tooltip("Every hero type, so loadouts can be picked for each one.")]
        [SerializeField] private HeroTypeRegistrySO _heroTypes;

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

        [Header("Gear budget upgrades (placeholder numbers, tune freely)")]
        [SerializeField, Min(1)] private int _maxBudgetLevel = 5;
        [SerializeField, Min(0)] private int _budgetBaseCost = 15;
        [SerializeField, Min(0)] private int _budgetCostPerLevel = 15;

        private Tab _tab = Tab.Weapons;
        private HeroTypeSO _editing;          // the hero type open on the Loadouts tab, if any
        private Slot _editSlot = Slot.Main;

        private void Awake()
        {
            Wire(_weaponsTab, Tab.Weapons);
            Wire(_armoryTab, Tab.Armory);
            Wire(_loadoutsTab, Tab.Loadouts);
        }

        private void Wire(Button button, Tab tab)
        {
            if (button != null) button.onClick.AddListener(() => ShowTab(tab));
        }

        private void OnEnable()
        {
            _editing = null;
            Say(string.Empty);
            Refresh();
        }

        private void ShowTab(Tab tab)
        {
            _tab = tab;
            _editing = null;
            Say(string.Empty);
            Refresh();
        }

        public void Refresh()
        {
            if (_gemsLabel != null) _gemsLabel.text = $"Gems: {ProfileService.Gems}";

            if (_weaponsTab != null) _weaponsTab.interactable = _tab != Tab.Weapons;
            if (_armoryTab != null) _armoryTab.interactable = _tab != Tab.Armory;
            if (_loadoutsTab != null) _loadoutsTab.interactable = _tab != Tab.Loadouts;

            if (_rowContainer == null || _rowPrefab == null) return;
            for (int i = _rowContainer.childCount - 1; i >= 0; i--)
                Destroy(_rowContainer.GetChild(i).gameObject);

            switch (_tab)
            {
                case Tab.Weapons: BuildWeaponRows(); break;
                case Tab.Armory: BuildArmoryRows(); break;
                case Tab.Loadouts: BuildLoadoutRows(); break;
            }
        }

        private void AddRow(string title, string level, string effect, string buyText, bool canBuy, System.Action onBuy)
        {
            Instantiate(_rowPrefab, _rowContainer).Bind(title, level, effect, buyText, canBuy, onBuy);
        }

        // ---- Weapons tab: mastery ----------------------------------------------

        // Level 0 -> 1 costs the base; every level after costs a bit more.
        private int CostFor(int currentLevel) => _baseCost + _costPerLevel * currentLevel;

        private void BuildWeaponRows()
        {
            foreach (var group in _groups)
            {
                var captured = group;   // the click runs later, so keep this loop's value
                int level = TownUpgrades.WeaponLevel(group);
                bool maxed = level >= _maxLevel;
                int cost = CostFor(level);

                AddRow(
                    $"{Name(group)} mastery",
                    $"Level {level}/{_maxLevel}",
                    $"+{level} damage with {Name(group)} weapons" + (maxed ? "" : $"  (next: +{level + 1})"),
                    maxed ? "Maxed" : $"Upgrade ({cost} gems)",
                    !maxed && ProfileService.Gems >= cost,
                    () => BuyMastery(captured));
            }
        }

        private void BuyMastery(WeaponId group)
        {
            int level = TownUpgrades.WeaponLevel(group);
            if (level >= _maxLevel) return;
            if (!Pay(CostFor(level))) return;

            ProfileService.SetUpgradeLevel(TownUpgrades.WeaponKey(group), level + 1);
            Say($"{Name(group)} mastery is now level {level + 1}.");
            Refresh();
        }

        // ---- Armory tab: unlock gear, raise the budget ---------------------------

        private void BuildArmoryRows()
        {
            if (_starterKit == null)
            {
                Say("The Blacksmith has no gear list yet (assign a Starter Kit).");
                return;
            }

            // The budget first, since it decides what a hero can carry.
            int budgetLevel = TownUpgrades.BudgetLevel;
            bool budgetMaxed = budgetLevel >= _maxBudgetLevel;
            int budgetCost = _budgetBaseCost + _budgetCostPerLevel * budgetLevel;
            AddRow(
                "Gear budget",
                $"Level {budgetLevel}/{_maxBudgetLevel}",
                $"Each hero can start with {Loadouts.Budget(_starterKit)} points of gear" + (budgetMaxed ? "" : $"  (next: +{TownUpgrades.BudgetPerLevel})"),
                budgetMaxed ? "Maxed" : $"Upgrade ({budgetCost} gems)",
                !budgetMaxed && ProfileService.Gems >= budgetCost,
                BuyBudget);

            foreach (var entry in _starterKit.Weapons)
            {
                if (entry.Item == null) continue;
                var weapon = entry.Item;
                bool unlocked = Loadouts.IsUnlocked(_starterKit, _heroTypes, weapon);
                AddRow(weapon.Name, $"{entry.Cost} pts", $"{HandRules.Describe(weapon.Hands)} weapon, {Name(weapon.Group)}",
                    unlocked ? "Unlocked" : $"Unlock ({entry.GemCost} gems)",
                    !unlocked && ProfileService.Gems >= entry.GemCost,
                    () => Unlock(weapon, weapon.Name, entry.GemCost));
            }

            foreach (var entry in _starterKit.Armors)
            {
                if (entry.Item == null) continue;
                var armor = entry.Item;
                bool unlocked = Loadouts.IsUnlocked(_starterKit, _heroTypes, armor);
                AddRow(armor.Name, $"{entry.Cost} pts", "Armor",
                    unlocked ? "Unlocked" : $"Unlock ({entry.GemCost} gems)",
                    !unlocked && ProfileService.Gems >= entry.GemCost,
                    () => Unlock(armor, armor.Name, entry.GemCost));
            }
        }

        private void BuyBudget()
        {
            int level = TownUpgrades.BudgetLevel;
            if (level >= _maxBudgetLevel) return;
            if (!Pay(_budgetBaseCost + _budgetCostPerLevel * level)) return;

            ProfileService.SetUpgradeLevel(TownUpgrades.BudgetKey, level + 1);
            Say($"Gear budget is now {Loadouts.Budget(_starterKit)} points.");
            Refresh();
        }

        private void Unlock(Object gear, string displayName, int gemCost)
        {
            if (!Pay(gemCost)) return;
            ProfileService.SetUpgradeLevel(TownUpgrades.GearKey(gear), 1);
            Say($"{displayName} unlocked.");
            Refresh();
        }

        // ---- Loadouts tab -----------------------------------------------------------

        private void BuildLoadoutRows()
        {
            if (_starterKit == null || _heroTypes == null)
            {
                Say("Assign the Starter Kit and Hero Types on the Blacksmith to pick loadouts.");
                return;
            }

            if (_editing == null) BuildHeroList();
            else BuildGearEditor(_editing);
        }

        private void BuildHeroList()
        {
            int budget = Loadouts.Budget(_starterKit);
            foreach (var type in _heroTypes.Types)
            {
                if (type == null || !ProfileService.IsUnlocked(type)) continue;
                var captured = type;
                var gear = Loadouts.Resolve(_starterKit, _heroTypes, type);

                AddRow(type.DisplayName, $"{Loadouts.Points(_starterKit, gear)}/{budget} pts", Summary(gear),
                    "Edit", true, () => { _editing = captured; _editSlot = Slot.Main; Say(string.Empty); Refresh(); });
            }
        }

        private void BuildGearEditor(HeroTypeSO type)
        {
            var current = Loadouts.Resolve(_starterKit, _heroTypes, type);
            int budget = Loadouts.Budget(_starterKit);
            var stats = type.Stats;

            AddRow($"< {type.DisplayName}", $"{Loadouts.Points(_starterKit, current)}/{budget} pts",
                $"Body {stats.Body}  Mind {stats.Mind}  Spirit {stats.Spirit}",
                "Back", true, () => { _editing = null; Say(string.Empty); Refresh(); });

            AddSlotRow("Main hand", Slot.Main, current.Main != null ? current.Main.Name : "empty");
            AddSlotRow("Off hand", Slot.Off, current.Off != null ? current.Off.Name : "empty");
            AddSlotRow("Armor", Slot.Armor, current.Armor != null ? current.Armor.Name : "empty");

            // What can go in the selected slot.
            if (_editSlot != Slot.Main) AddChoice(type, current, null, null);
            if (_editSlot == Slot.Armor)
            {
                foreach (var armor in Loadouts.Armors(_starterKit, type))
                    if (Loadouts.IsUnlocked(_starterKit, _heroTypes, armor)) AddChoice(type, current, null, armor);
            }
            else
            {
                foreach (var weapon in Loadouts.Weapons(_starterKit, type))
                {
                    if (!Loadouts.IsUnlocked(_starterKit, _heroTypes, weapon)) continue;
                    if (_editSlot == Slot.Main && weapon.Hands == HandUse.OffHand) continue;   // never fits here
                    if (_editSlot == Slot.Off && weapon.Hands == HandUse.TwoHanded) continue;
                    AddChoice(type, current, weapon, null);
                }
            }

            if (ProfileService.GetLoadout(type.Id) != null)
                AddRow("Reset", "", $"Go back to {type.DisplayName}'s own gear", "Reset", true, () =>
                {
                    ProfileService.ClearLoadout(type.Id);
                    Say("Back to the default gear.");
                    Refresh();
                });
        }

        private void AddSlotRow(string label, Slot slot, string itemName)
        {
            bool selected = _editSlot == slot;
            AddRow($"{label}: {itemName}", selected ? "choosing" : "", selected ? "Pick from the list below." : "",
                selected ? "Selected" : "Change", !selected, () => { _editSlot = slot; Refresh(); });
        }

        // One candidate for the selected slot: a weapon, an armor, or neither (= empty the slot).
        private void AddChoice(HeroTypeSO type, Gear current, WeaponSO weapon, ArmorSO armor)
        {
            var next = current;
            switch (_editSlot)
            {
                case Slot.Main:
                    next.Main = weapon;
                    if (weapon != null && weapon.Hands == HandUse.TwoHanded) next.Off = null;   // needs both hands
                    break;
                case Slot.Off: next.Off = weapon; break;
                case Slot.Armor: next.Armor = armor; break;
            }

            bool isCurrent = _editSlot == Slot.Armor ? current.Armor == armor
                : _editSlot == Slot.Main ? current.Main == weapon : current.Off == weapon;

            string title = weapon != null ? weapon.Name : armor != null ? armor.Name : "None";
            int points = weapon != null ? Loadouts.PointCost(_starterKit, weapon)
                : armor != null ? Loadouts.PointCost(_starterKit, armor) : 0;

            string problem = isCurrent ? null : Loadouts.Problem(_starterKit, _heroTypes, type, next);
            string detail = problem ?? Describe(weapon, armor);

            AddRow(title, $"{points} pts", detail,
                isCurrent ? "Equipped" : problem != null ? "Can't" : "Equip",
                !isCurrent && problem == null,
                () =>
                {
                    ProfileService.SetLoadout(type.Id, Loadouts.NameOf(next.Main), Loadouts.NameOf(next.Off), Loadouts.NameOf(next.Armor));
                    Say($"{type.DisplayName} will start with {title}.");
                    Refresh();
                });
        }

        // ---- Small helpers ------------------------------------------------------------

        private bool Pay(int gems)
        {
            if (ProfileService.TrySpendGems(gems)) return true;
            Say("Not enough gems.");
            Refresh();
            return false;
        }

        private static string Summary(Gear gear)
        {
            string main = gear.Main != null ? gear.Main.Name : "no weapon";
            string off = gear.Off != null ? ", " + gear.Off.Name : "";
            string armor = gear.Armor != null ? ", " + gear.Armor.Name : ", no armor";
            return main + off + armor;
        }

        private static string Describe(WeaponSO weapon, ArmorSO armor)
        {
            if (weapon != null)
            {
                var abilities = weapon.Abilities.Select(a => a.Name);
                return $"{HandRules.Describe(weapon.Hands)}: {string.Join(", ", abilities)}";
            }
            return armor != null ? "Armor" : "Leave this slot empty";
        }

        // "WarAxe" -> "War Axe"
        private static string Name(WeaponId group) => group == WeaponId.WarAxe ? "War Axe" : group.ToString();

        private void Say(string text)
        {
            if (_messageLabel != null) _messageLabel.text = text;
        }
    }
}
