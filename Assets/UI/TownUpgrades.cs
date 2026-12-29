using System;
using DungeonTower.Combat;
using DungeonTower.Core;

namespace DungeonTower.UI
{
    /// <summary>
    /// What the town's upgrades mean in the dungeon. One place for the key
    /// names and for turning levels into bonuses, so the town screens and
    /// the battle code always agree. The Potion Maker and Arcanist will add
    /// their own keys here.
    /// </summary>
    public static class TownUpgrades
    {
        // The key stored in profile.json, e.g. "weapon:Sword".
        public static string WeaponKey(WeaponId group) => "weapon:" + group;

        public static int WeaponLevel(WeaponId group)
            => ProfileService.GetUpgradeLevel(WeaponKey(group));

        // Gear budget: every level adds BudgetPerLevel points to the points a hero
        // can spend on starting gear at the blacksmith.
        public const string BudgetKey = "gearBudget";
        public const int BudgetPerLevel = 2;

        public static int BudgetLevel => ProfileService.GetUpgradeLevel(BudgetKey);

        // A piece of gear is unlocked once this has any level. Takes the asset's name.
        public static string GearKey(UnityEngine.Object gear) => "gear:" + gear.name;

        // Potion Maker: belts start with BaseBeltSlots and each level adds one, up to MaxBeltSlots.
        public const string BeltKey = "beltSlots";
        public const int BaseBeltSlots = 2;
        public const int MaxBeltSlots = 4;

        public static int BeltLevel => ProfileService.GetUpgradeLevel(BeltKey);
        public static int BeltSlots => UnityEngine.Mathf.Clamp(BaseBeltSlots + BeltLevel, BaseBeltSlots, MaxBeltSlots);

        // A potion upgrade is bought once; this takes the potion it makes (the To of an entry).
        public static string PotionKey(UnityEngine.Object potion) => "potion:" + potion.name;
        public static bool OwnsPotion(UnityEngine.Object potion) => ProfileService.GetUpgradeLevel(PotionKey(potion)) > 0;

        // Swaps each potion a hero would start with for its bought upgrade.
        // Call once per hero, as the run starts (after the hero's gear is set).
        public static void UpgradePotions(HeroSetup setup, DungeonTower.Items.PotionUpgradesSO upgrades)
        {
            if (upgrades == null) return;
            for (int i = 0; i < setup.BeltPotions.Count; i++)
            {
                if (setup.BeltPotions[i] is DungeonTower.Items.PotionSO potion)
                    setup.BeltPotions[i] = upgrades.Resolve(potion, OwnsPotion);
            }
        }

        // +1 damage per level. To make it +2 per level, change it here only.
        public static float WeaponDamageBonus(WeaponId group) => WeaponLevel(group);

        // Copies the town's bonuses onto a hero. Call once, as the hero is made.
        // (Combat can't see ProfileService, so the numbers are handed over here.)
        public static void ApplyTo(CombatUnit hero)
        {
            foreach (WeaponId group in Enum.GetValues(typeof(WeaponId)))
                hero.Stats.SetTownWeaponBonus(group, WeaponDamageBonus(group));
        }
    }
}
