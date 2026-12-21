using System;
using System.Collections.Generic;
using System.Linq;

namespace DungeonTower.Core
{
    /// <summary>
    /// Runtime stat state for one unit: its level, Body/Mind/Spirit,
    /// unspent stat points, equipped armor, and any Buff-kind ability
    /// bonuses picked up during the fight (potions, buff scrolls).
    /// There are no classes: every hero starts from the same stats and
    /// each level-up grants points (LevelUpRules.PointsPerLevel) that
    /// the player spends on Body, Mind, or Spirit. Unspent points bank.
    ///
    /// Primary stats (Body/Mind/Spirit, and Current below) only ever grow
    /// by spending points. Armor and buffs never touch them — they add a
    /// flat bonus directly onto the derived stats instead, applied on top
    /// of the formula result in each property below.
    /// </summary>
    public sealed class UnitStats
    {
        private int _body;
        private int _mind;
        private int _spirit;

        // Accumulated Buff-kind ability bonuses (potions, buff scrolls) —
        // permanent for the rest of this battle. There's no expiry/decay
        // yet, and nothing currently resets this between battles either,
        // since there's no "next battle" flow to reset it at — worth
        // revisiting once one exists.
        private DerivedStatBonus _weaponBonus;
        private DerivedStatBonus _consumableBonus;
        private DerivedStatBonus _temporaryBonus;

        public int Level { get; private set; }

        // XP earned toward the NEXT level (not lifetime total) — resets
        // down by the level's cost each time a level is gained, carrying
        // any overflow over.
        public int Experience { get; private set; }
        public int ExperienceToNextLevel => LevelUpRules.XpToNextLevel(Level);

        // Points earned but not yet spent. Banks indefinitely.
        public int UnspentPoints { get; private set; }

        public IArmor EquippedArmor { get; private set; }

        public int Body => _body;
        public int Mind => _mind;
        public int Spirit => _spirit;

        public StatBlock Current => new StatBlock(Body, Mind, Spirit);

        private DerivedStatBonus TotalBonus => (EquippedArmor?.PassiveBonus ?? default) + _weaponBonus + _consumableBonus + _temporaryBonus;

        public int MaxHp => Math.Max(1, DerivedStatFormulas.MaxHp(Current) + TotalBonus.Hp);
        public int MaxMp => Math.Max(0, DerivedStatFormulas.MaxMp(Current) + TotalBonus.Mp);
        public float PhysicalAttack => Math.Max(0f, DerivedStatFormulas.PhysicalAttack(Current) + TotalBonus.PhysicalAttack);
        public float PhysicalDefense => Math.Max(0f, DerivedStatFormulas.PhysicalDefense(Current) + TotalBonus.PhysicalDefense);
        public float MagicAttack => Math.Max(0f, DerivedStatFormulas.MagicAttack(Current) + TotalBonus.MagicAttack);
        public float MagicDefense => Math.Max(0f, DerivedStatFormulas.MagicDefense(Current) + TotalBonus.MagicDefense);
        public int MoveRange => Math.Max(0, DerivedStatFormulas.MoveRange(Current) + TotalBonus.MoveRange);
        public float StatusResist => Math.Max(0f, Math.Min(DerivedStatFormulas.StatusResistCapWithGear,
            DerivedStatFormulas.StatusResist(Current) + TotalBonus.StatusResist));
        // Crit has no stat source any more: it comes from gear/buffs here, and the
        // ability being used adds its own on top (see AttackResolver).
        public float CritChance => Math.Max(0f, Math.Min(DerivedStatFormulas.CritCapWithGear, TotalBonus.CritChance));
        public float SupportPower => Math.Max(0f, DerivedStatFormulas.SupportPower(Current) + TotalBonus.SupportPower);
        // Percent. Adds to the chance of statuses this unit applies and scales their strength.
        public float Potency => Math.Max(0f, DerivedStatFormulas.Potency(Current) + TotalBonus.Potency);
        // Percent more HP from every heal this unit receives.
        public float HealingReceived => Math.Max(0f, DerivedStatFormulas.HealingReceived(Current) + TotalBonus.HealingReceived);
        // MP regained at the start of this unit's own turn while in combat.
        public float MpRegen => Math.Max(0f, DerivedStatFormulas.MpRegen(Current) + TotalBonus.MpRegen);

        public int PassiveHPRegen
        {
            get
            {
                int total = 0;
                var list = EquippedArmor?.Passives;
                if (list != null) foreach (var p in list) total += p.passivehpRegen;
                return total;
            }


        }

        public int PassiveMpRegen
        {
            get
            {
                int total = 0;
                var list = EquippedArmor?.Passives;
                if (list != null) foreach (var p in list) total += p.passivempRegen;
                return total;
            }
        }

        private float SumPassives(Func<IPassive, float> pick)
        {
            float total = 0f;
            var list = EquippedArmor?.Passives;
            if (list != null) foreach (var p in list) total += pick(p);
            return total;
        }

        public float PassiveThorns => SumPassives(p => p.passiveThornsPercent);
        public int PassiveRange => (int)SumPassives(p => p.passiveRangeBonus);
        public int PassivePushBonus => (int)SumPassives(p => p.passivePushRange);
        public int PassivePullBonus => (int)SumPassives(p => p.passivePullRange);
        public int PassivePushResist => (int)SumPassives(p => p.passivePushResist);
        public int PassivePullResist => (int)SumPassives(p => p.passivePullResist);
        public int PassiveAuraDamage => (int)SumPassives(p => p.passiveAuraDamage);
        public int PassiveThornsReach => (int)SumPassives(p => p.passiveThornsReach);
        public int PassiveAuraHeal => (int)SumPassives(p => p.passiveAuraHeal);
        public int PassiveOnKillHeal => (int)SumPassives(p => p.passiveOnKillHeal);
        public int PassiveOnKillMp => (int)SumPassives(p => p.passiveOnKillMp);

        public int PassiveAuraRange
        {
            get
            {
                int best = 0;
                var list = EquippedArmor?.Passives;
                if (list != null) foreach (var p in list) best = Math.Max(best, p.passiveAuraRange);
                return best;
            }
        }

        public bool IsImmuneTo(StatusEffectId id)
        {
            var list = EquippedArmor?.Passives;
            if (list != null) foreach (var p in list) if (p.passiveImmunity.Contains(id)) return true;
            return false;
        }

        // Weapon-group damage earned in the town (the Blacksmith). Set once when the
        // hero is built, so combat code never has to know the town exists.
        private readonly Dictionary<WeaponId, float> _townWeaponBonus = new Dictionary<WeaponId, float>();

        public void SetTownWeaponBonus(WeaponId group, float bonus)
        {
            _townWeaponBonus[group] = bonus;
        }

        public float PassiveDamageWith(WeaponId group)
        {
            float total = 0f;
            if (_townWeaponBonus.TryGetValue(group, out var town)) total += town;
            var list = EquippedArmor?.Passives;
            if (list != null)
                foreach (var p in list)
                    foreach (var b in p.passiveWeaponDamage)
                        if (b.Weapon == group) total += b.Damage;
            return total;
        }

        public int PassiveAuraHealRange
        {
            get
            {
                int best = 0;
                var list = EquippedArmor?.Passives;
                if (list != null) foreach (var p in list) best = Math.Max(best, p.passiveAuraHealRange);
                return best;
            }
        }

        public IEnumerable<StatusApplication> PassiveOnKillStatuses
        {
            get
            {
                var list = EquippedArmor?.Passives;
                if (list != null)
                    foreach (var p in list)
                        foreach (var app in p.passiveOnKillStatuses) yield return app;
            }
        }

        private bool LastStandActive(IPassive p, int currentHp)
            => p.passiveLastStandThreshold > 0f && currentHp * 100f <= MaxHp * p.passiveLastStandThreshold;

        public float PassiveLastStandReduction(int currentHp)
            => SumPassives(p => LastStandActive(p, currentHp) ? p.passiveLastStandReduction : 0f);

        public float PassiveLastStandBonus(int currentHp)
            => SumPassives(p => LastStandActive(p, currentHp) ? p.passiveLastStandBonus : 0f);

        public UnitStats(StatBlock startingStats, int startingLevel = 1, int startingPoints = 0)
        {
            Level = startingLevel;
            _body = startingStats.Body;
            _mind = startingStats.Mind;
            _spirit = startingStats.Spirit;
            UnspentPoints = Math.Max(0, startingPoints);
        }

        // Adds XP and levels up as many times as it pays for (one big
        // reward can be several levels). Returns how many levels were
        // gained — 0 in the usual case. Each level banks
        // LevelUpRules.PointsPerLevel unspent points via LevelUp().
        public int AddExperience(int amount)
        {
            if (amount <= 0) return 0;

            Experience += amount;
            int levelsGained = 0;
            while (Experience >= ExperienceToNextLevel)
            {
                Experience -= ExperienceToNextLevel;
                LevelUp();
                levelsGained++;
            }
            return levelsGained;
        }

        // Leveling no longer changes stats directly — it grants points
        // the player spends with TrySpendPoint.
        public void LevelUp()
        {
            Level++;
            UnspentPoints += LevelUpRules.PointsPerLevel;
        }

        // Spends one banked point on the given stat. No respecs — a
        // spent point is permanent.
        public bool TrySpendPoint(PrimaryStat stat)
        {
            if (UnspentPoints <= 0) return false;

            switch (stat)
            {
                case PrimaryStat.Body: _body++; break;
                case PrimaryStat.Mind: _mind++; break;
                case PrimaryStat.Spirit: _spirit++; break;
                default: return false;
            }

            UnspentPoints--;
            return true;
        }

        public bool TryEquipArmor(IArmor armor) => TryEquipArmor(armor, out _);

        public bool TryEquipArmor(IArmor armor, out IArmor previouslyEquipped)
        {
            previouslyEquipped = null;
            if (armor == null || !armor.CanEquip(Current)) return false;
            previouslyEquipped = EquippedArmor;
            EquippedArmor = armor;
            return true;
        }

        // Takes the armor off (leaving the slot empty) and hands it back.
        public IArmor UnequipArmor()
        {
            var previous = EquippedArmor;
            EquippedArmor = null;
            return previous;
        }

        // Applied by a Buff-kind ability (a potion or buff scroll) —
        // stacks additively with whatever's already accumulated.
        // Sum of both hands' PassiveBonus; CombatUnit refreshes it whenever
        // a hand changes.
        public void SetWeaponBonus(DerivedStatBonus bonus) => _weaponBonus = bonus;

        public void AddBonus(DerivedStatBonus bonus) => _consumableBonus += bonus;

        // Takes a consumable bonus back off (a potion's effect running out).
        public void RemoveBonus(DerivedStatBonus bonus) => _consumableBonus -= bonus;

        public void SetTemporaryBonus(DerivedStatBonus bonus) => _temporaryBonus = bonus;

        // ---- Save/load only ------------------------------------------------
        // Put a hero back exactly as saved. Body/Mind/Spirit come from the
        // constructor; this restores the rest of the progress. Not for gameplay.
        public DerivedStatBonus ConsumableBonus => _consumableBonus;

        public void RestoreProgress(int level, int experience, int unspentPoints, DerivedStatBonus consumableBonus)
        {
            Level = Math.Max(1, level);
            Experience = Math.Max(0, experience);
            UnspentPoints = Math.Max(0, unspentPoints);
            _consumableBonus = consumableBonus;
        }

        // No requirement check: the unit was already wearing it when it was saved.
        public void RestoreArmor(IArmor armor) => EquippedArmor = armor;
    }
}
