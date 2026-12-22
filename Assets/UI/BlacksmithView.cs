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
    /// The Loadouts tab doesn't use the row list; it shows three columns instead
    /// (Main Hand, Off Hand, Armor), each with its equipped slot and a scrolling list.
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

        [Header("Loadouts tab (needed for the Loadouts tab)")]
        [Tooltip("The Scroll View that holds the row container. Hidden on the Loadouts tab.")]
        [SerializeField] private GameObject _listRoot;
        [Tooltip("Everything on the Loadouts tab. Only shown on that tab.")]
        [SerializeField] private GameObject _loadoutPanel;
        [Tooltip("One button per unlocked hero type is created here (a Horizontal Layout Group works well).")]
        [SerializeField] private Transform _heroButtonContainer;
        [Tooltip("A Button with a TextMeshPro label somewhere inside it.")]
        [SerializeField] private Button _heroButtonPrefab;
        [Tooltip("Hero name, stats and points used.")]
        [SerializeField] private TextMeshProUGUI _loadoutTitleLabel;
        [SerializeField] private Button _resetButton;
        [SerializeField] private LoadoutColumnView _mainColumn;
        [SerializeField] private LoadoutColumnView _offColumn;
        [SerializeField] private LoadoutColumnView _armorColumn;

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
        private HeroTypeSO _editing;          // the hero type shown on the Loadouts tab

        private void Awake()
        {
            Wire(_weaponsTab, Tab.Weapons);
            Wire(_armoryTab, Tab.Armory);
            Wire(_loadoutsTab, Tab.Loadouts);
            if (_resetButton != null) _resetButton.onClick.AddListener(ResetLoadout);
        }

        private void Wire(Button button, Tab tab)
        {
            if (button != null) button.onClick.AddListener(() => ShowTab(tab));
        }

        private void OnEnable()
        {
            Say(string.Empty);
            Refresh();
        }

        private void ShowTab(Tab tab)
        {
            _tab = tab;
            Say(string.Empty);
            Refresh();
        }

        public void Refresh()
        {
            if (_gemsLabel != null) _gemsLabel.text = $"Gems: {ProfileService.Gems}";

            if (_weaponsTab != null) _weaponsTab.interactable = _tab != Tab.Weapons;
            if (_armoryTab != null) _armoryTab.interactable = _tab != Tab.Armory;
            if (_loadoutsTab != null) _loadoutsTab.interactable = _tab != Tab.Loadouts;

            bool loadouts = _tab == Tab.Loadouts;
            if (_listRoot != null) _listRoot.SetActive(!loadouts);
            if (_loadoutPanel != null) _loadoutPanel.SetActive(loadouts);
            if (loadouts) { RefreshLoadouts(); return; }

            if (_rowContainer == null || _rowPrefab == null) return;
            for (int i = _rowContainer.childCount - 1; i >= 0; i--)
                Destroy(_rowContainer.GetChild(i).gameObject);

            switch (_tab)
            {
                case Tab.Weapons: BuildWeaponRows(); break;
                case Tab.Armory: BuildArmoryRows(); break;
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

        // ---- Loadouts tab: three columns --------------------------------------------

        private void RefreshLoadouts()
        {
            if (_starterKit == null || _heroTypes == null)
            {
                Say("Assign the Starter Kit and Hero Types on the Blacksmith to pick loadouts.");
                return;
            }

            var types = _heroTypes.Types.Where(t => t != null && ProfileService.IsUnlocked(t)).ToList();
            if (_editing == null || !types.Contains(_editing)) _editing = types.FirstOrDefault();

            BuildHeroButtons(types);

            if (_editing == null)
            {
                if (_loadoutTitleLabel != null) _loadoutTitleLabel.text = "No heroes unlocked yet.";
                if (_resetButton != null) _resetButton.interactable = false;
                foreach (var column in new[] { _mainColumn, _offColumn, _armorColumn })
                    if (column != null) { column.ClearList(); column.SetSlot("", "", "", null); }
                return;
            }

            var type = _editing;
            var current = Loadouts.Resolve(_starterKit, _heroTypes, type);
            var stats = type.Stats;

            if (_loadoutTitleLabel != null)
                _loadoutTitleLabel.text = $"{type.DisplayName}   Body {stats.Body}  Mind {stats.Mind}  Spirit {stats.Spirit}   " +
                                          $"{Loadouts.Points(_starterKit, current)}/{Loadouts.Budget(_starterKit)} pts";
            if (_resetButton != null) _resetButton.interactable = ProfileService.GetLoadout(type.Id) != null;

            bool twoHanded = current.Main != null && current.Main.Hands == HandUse.TwoHanded;

            // Main hand can't be emptied (every hero needs a weapon); the other two can.
            BuildColumn(_mainColumn, "Main Hand", Slot.Main, type, current,
                current.Main != null ? current.Main.Name : "Empty", Describe(current.Main, null), false);
            BuildColumn(_offColumn, "Off Hand", Slot.Off, type, current,
                current.Off != null ? current.Off.Name : "Empty",
                current.Off != null ? Describe(current.Off, null) : twoHanded ? "Main hand uses both hands" : "Click an item to equip it",
                current.Off != null);
            BuildColumn(_armorColumn, "Armor", Slot.Armor, type, current,
                current.Armor != null ? current.Armor.Name : "Empty",
                current.Armor != null ? "Armor" : "Click an item to equip it", current.Armor != null);
        }

        private void BuildHeroButtons(List<HeroTypeSO> types)
        {
            if (_heroButtonContainer == null || _heroButtonPrefab == null) return;
            for (int i = _heroButtonContainer.childCount - 1; i >= 0; i--)
                Destroy(_heroButtonContainer.GetChild(i).gameObject);

            foreach (var type in types)
            {
                var captured = type;
                var button = Instantiate(_heroButtonPrefab, _heroButtonContainer);
                var label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null) label.text = type.DisplayName;
                button.interactable = type != _editing;     // the open hero looks "pressed"
                button.onClick.AddListener(() => { _editing = captured; Say(string.Empty); Refresh(); });
            }
        }

        // Fills one column: the equipped slot on top, then everything you own that fits it.
        private void BuildColumn(LoadoutColumnView column, string header, Slot slot, HeroTypeSO type, Gear current,
            string equippedName, string equippedDetail, bool canEmpty)
        {
            if (column == null) return;

            System.Action onClear = null;
            if (canEmpty)
            {
                onClear = () =>
                {
                    var next = current;
                    if (slot == Slot.Off) next.Off = null;
                    else if (slot == Slot.Armor) next.Armor = null;
                    Save(type, next, $"{type.DisplayName} will start with no {header.ToLower()} item.");
                };
            }
            column.SetSlot(header, equippedName, equippedDetail, onClear);

            column.ClearList();
            if (slot == Slot.Armor)
            {
                foreach (var armor in Loadouts.Armors(_starterKit, type))
                    if (Loadouts.IsUnlocked(_starterKit, _heroTypes, armor))
                        AddChoice(column, slot, type, current, null, armor);
            }
            else
            {
                foreach (var weapon in Loadouts.Weapons(_starterKit, type))
                {
                    if (!Loadouts.IsUnlocked(_starterKit, _heroTypes, weapon)) continue;
                    if (slot == Slot.Main && weapon.Hands == HandUse.OffHand) continue;     // never fits here
                    if (slot == Slot.Off && weapon.Hands == HandUse.TwoHanded) continue;
                    AddChoice(column, slot, type, current, weapon, null);
                }
            }
        }

        // One item in a column's list. Items that can't be equipped stay in the list, greyed, with the reason.
        private void AddChoice(LoadoutColumnView column, Slot slot, HeroTypeSO type, Gear current, WeaponSO weapon, ArmorSO armor)
        {
            var next = current;
            switch (slot)
            {
                case Slot.Main:
                    next.Main = weapon;
                    if (weapon != null && weapon.Hands == HandUse.TwoHanded) next.Off = null;   // needs both hands
                    break;
                case Slot.Off: next.Off = weapon; break;
                case Slot.Armor: next.Armor = armor; break;
            }

            bool isCurrent = slot == Slot.Armor ? current.Armor == armor
                : slot == Slot.Main ? current.Main == weapon : current.Off == weapon;

            string title = weapon != null ? weapon.Name : armor.Name;
            int points = weapon != null ? Loadouts.PointCost(_starterKit, weapon) : Loadouts.PointCost(_starterKit, armor);

            string problem = isCurrent ? null : Loadouts.Problem(_starterKit, _heroTypes, type, next);
            string detail = problem ?? Describe(weapon, armor);

            column.AddRow(title, $"{points} pts", detail,
                isCurrent ? "Equipped" : problem != null ? "Can't" : "Equip",
                !isCurrent && problem == null,
                () => Save(type, next, $"{type.DisplayName} will start with {title}."));
        }

        private void Save(HeroTypeSO type, Gear gear, string message)
        {
            ProfileService.SetLoadout(type.Id, Loadouts.NameOf(gear.Main), Loadouts.NameOf(gear.Off), Loadouts.NameOf(gear.Armor));
            Say(message);
            Refresh();
        }

        private void ResetLoadout()
        {
            if (_editing == null) return;
            ProfileService.ClearLoadout(_editing.Id);
            Say($"{_editing.DisplayName} is back to the default gear.");
            Refresh();
        }

        // ---- Small helpers ------------------------------------------------------------

        private bool Pay(int gems)
        {
            if (ProfileService.TrySpendGems(gems)) return true;
            Say("Not enough gems.");
            Refresh();
            return false;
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
