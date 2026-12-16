using System.Collections.Generic;
using System.Linq;
using DungeonTower.Core;
using DungeonTower.Items;

namespace DungeonTower.UI
{
    /// <summary>A hero type's starting weapons and armor. Any of them can be empty.</summary>
    public struct Gear
    {
        public WeaponSO Main;
        public WeaponSO Off;
        public ArmorSO Armor;
    }

    /// <summary>
    /// The rules for choosing a hero type's starting gear at the blacksmith:
    /// what's unlocked, what it costs in gear points, what fits the hero, and
    /// what the budget allows. The Blacksmith screen uses it to decide what to
    /// offer, and TownFlow uses it to equip heroes when a run starts, so both
    /// always agree. A saved loadout that no longer passes the rules is ignored
    /// and the hero type's own gear is used instead.
    /// </summary>
    public static class Loadouts
    {
        // ---- Budget and cost ------------------------------------------------

        public static int Budget(StarterKitSO kit)
            => (kit != null ? kit.Budget : 0) + TownUpgrades.BudgetLevel * TownUpgrades.BudgetPerLevel;

        public static int PointCost(StarterKitSO kit, WeaponSO weapon)
        {
            var entry = weapon != null && kit != null ? kit.FindWeapon(weapon) : null;
            return entry != null ? entry.Cost : 0;
        }

        public static int PointCost(StarterKitSO kit, ArmorSO armor)
        {
            var entry = armor != null && kit != null ? kit.FindArmor(armor) : null;
            return entry != null ? entry.Cost : 0;
        }

        public static int Points(StarterKitSO kit, Gear gear)
            => PointCost(kit, gear.Main) + PointCost(kit, gear.Off) + PointCost(kit, gear.Armor);

        // ---- Unlocks ----------------------------------------------------------

        // Gear is free to use if it isn't sold in the kit, costs no gems, is something a
        // hero type starts with, or has been bought. Everything else stays locked.
        public static bool IsUnlocked(StarterKitSO kit, HeroTypeRegistrySO types, WeaponSO weapon)
        {
            if (weapon == null) return true;
            var entry = kit != null ? kit.FindWeapon(weapon) : null;
            if (entry == null || entry.GemCost <= 0) return true;
            if (types != null && types.Types.Any(t => t != null && (t.Weapon == weapon || t.OffHand == weapon))) return true;
            return ProfileService.GetUpgradeLevel(TownUpgrades.GearKey(weapon)) > 0;
        }

        public static bool IsUnlocked(StarterKitSO kit, HeroTypeRegistrySO types, ArmorSO armor)
        {
            if (armor == null) return true;
            var entry = kit != null ? kit.FindArmor(armor) : null;
            if (entry == null || entry.GemCost <= 0) return true;
            if (types != null && types.Types.Any(t => t != null && t.Armor == armor)) return true;
            return ProfileService.GetUpgradeLevel(TownUpgrades.GearKey(armor)) > 0;
        }

        // ---- What can be chosen ------------------------------------------------

        // Everything the hero type could start with: the kit's gear plus its own.
        public static List<WeaponSO> Weapons(StarterKitSO kit, HeroTypeSO type)
        {
            var list = new List<WeaponSO>();
            if (kit != null)
                foreach (var entry in kit.Weapons)
                    if (entry.Item != null && !list.Contains(entry.Item)) list.Add(entry.Item);
            if (type.Weapon != null && !list.Contains(type.Weapon)) list.Add(type.Weapon);
            if (type.OffHand != null && !list.Contains(type.OffHand)) list.Add(type.OffHand);
            return list;
        }

        public static List<ArmorSO> Armors(StarterKitSO kit, HeroTypeSO type)
        {
            var list = new List<ArmorSO>();
            if (kit != null)
                foreach (var entry in kit.Armors)
                    if (entry.Item != null && !list.Contains(entry.Item)) list.Add(entry.Item);
            if (type.Armor != null && !list.Contains(type.Armor)) list.Add(type.Armor);
            return list;
        }

        public static Gear DefaultGear(HeroTypeSO type)
            => new Gear { Main = type.Weapon, Off = type.OffHand, Armor = type.Armor };

        // The gear this hero type starts a run with: the saved loadout if it is
        // still allowed, otherwise the hero type's own gear.
        public static Gear Resolve(StarterKitSO kit, HeroTypeRegistrySO types, HeroTypeSO type)
        {
            var fallback = DefaultGear(type);
            var saved = ProfileService.GetLoadout(type.Id);
            if (saved == null) return fallback;

            var gear = new Gear
            {
                Main = FindWeapon(Weapons(kit, type), saved.weapon),
                Off = FindWeapon(Weapons(kit, type), saved.offHand),
                Armor = FindArmor(Armors(kit, type), saved.armor)
            };

            // A name that no longer matches any asset means the loadout is stale.
            if (!string.IsNullOrEmpty(saved.weapon) && gear.Main == null) return fallback;
            if (!string.IsNullOrEmpty(saved.offHand) && gear.Off == null) return fallback;
            if (!string.IsNullOrEmpty(saved.armor) && gear.Armor == null) return fallback;

            return Problem(kit, types, type, gear) == null ? gear : fallback;
        }

        // Why this gear can't be used by this hero type, or null if it's fine.
        public static string Problem(StarterKitSO kit, HeroTypeRegistrySO types, HeroTypeSO type, Gear gear)
        {
            var stats = type.Stats;

            if (gear.Main != null)
            {
                if (!IsUnlocked(kit, types, gear.Main)) return $"{gear.Main.Name} is still locked.";
                if (!HandRules.Fits(gear.Main, HandSlot.Main, gear.Off, out var why)) return $"{gear.Main.Name}: {why}.";
                if (!HandRules.MeetsRequirements(gear.Main, stats)) return $"{type.DisplayName} can't use {gear.Main.Name}.";
            }
            if (gear.Off != null)
            {
                if (!IsUnlocked(kit, types, gear.Off)) return $"{gear.Off.Name} is still locked.";
                if (!HandRules.Fits(gear.Off, HandSlot.Off, gear.Main, out var why)) return $"{gear.Off.Name}: {why}.";
                if (!HandRules.MeetsRequirements(gear.Off, stats)) return $"{type.DisplayName} can't use {gear.Off.Name}.";
            }
            if (gear.Armor != null)
            {
                if (!IsUnlocked(kit, types, gear.Armor)) return $"{gear.Armor.Name} is still locked.";
                if (!gear.Armor.CanEquip(stats)) return $"{type.DisplayName} can't wear {gear.Armor.Name}.";
            }

            int abilities = (gear.Main != null ? gear.Main.Abilities.Count : 0)
                          + (gear.Off != null ? gear.Off.Abilities.Count : 0);
            if (abilities > HandRules.MaxAbilities) return "That's more abilities than two hands can use.";

            int over = Points(kit, gear) - Budget(kit);
            if (over > 0) return $"Needs {over} more gear point{(over == 1 ? "" : "s")}.";

            return null;
        }

        // Puts the hero type's chosen gear onto the hero a run is about to start with.
        // With no kit assigned, heroes just keep the gear on their hero type asset.
        public static void Apply(HeroSetup setup, HeroTypeSO type, StarterKitSO kit, HeroTypeRegistrySO types)
        {
            if (kit == null) return;
            var gear = Resolve(kit, types, type);
            setup.Weapon = gear.Main;
            setup.OffHand = gear.Off;
            setup.Armor = gear.Armor;
        }

        // ---- Name lookups (loadouts are saved by asset name) ---------------------

        public static string NameOf(UnityEngine.Object asset) => asset != null ? asset.name : string.Empty;

        private static WeaponSO FindWeapon(List<WeaponSO> pool, string assetName)
            => string.IsNullOrEmpty(assetName) ? null : pool.FirstOrDefault(w => w.name == assetName);

        private static ArmorSO FindArmor(List<ArmorSO> pool, string assetName)
            => string.IsNullOrEmpty(assetName) ? null : pool.FirstOrDefault(a => a.name == assetName);
    }
}
