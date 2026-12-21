using System;

namespace DungeonTower.Core
{
    /// <summary>
    /// A flat bonus to one or more derived (secondary) stats — HP, MP,
    /// Physical/Magic Attack and Defense, Move Range, Status
    /// Resist, Crit, Support Power, Potency, Healing Received, MP Regen.
    /// This is what armor and weapons grant. Unlike StatGrowth (which
    /// feeds Body/Mind/Spirit), this never touches the primary stats —
    /// those only ever grow from leveling.
    ///
    /// Plain public fields, not get-only auto-properties, and not a
    /// readonly struct — Unity's Inspector serializer only picks up
    /// mutable public fields (or [SerializeField] private ones); a
    /// get-only-property / readonly-struct version shows as an empty,
    /// un-editable foldout in ArmorSO's Inspector, with nothing to type
    /// numbers into.
    /// </summary>
    [Serializable]
    public struct DerivedStatBonus
    {
        public int Hp;
        public int Mp;
        public float PhysicalAttack;
        public float PhysicalDefense;
        public float MagicAttack;
        public float MagicDefense;
        public int MoveRange;
        public float StatusResist;
        public float CritChance;
        public float SupportPower;
        public float Potency;        // percent
        public float HealingReceived; // percent
        public float MpRegen;        // MP per turn

        public DerivedStatBonus(
            int hp = 0, int mp = 0,
            float physicalAttack = 0, float physicalDefense = 0,
            float magicAttack = 0, float magicDefense = 0,
            int moveRange = 0,
            float statusResist = 0, float critChance = 0,
            float supportPower = 0, float potency = 0,
            float healingReceived = 0, float mpRegen = 0)
        {
            Hp = hp;
            Mp = mp;
            PhysicalAttack = physicalAttack;
            PhysicalDefense = physicalDefense;
            MagicAttack = magicAttack;
            MagicDefense = magicDefense;
            MoveRange = moveRange;
            StatusResist = statusResist;
            CritChance = critChance;
            SupportPower = supportPower;
            Potency = potency;
            HealingReceived = healingReceived;
            MpRegen = mpRegen;
        }

        public static DerivedStatBonus operator -(DerivedStatBonus a, DerivedStatBonus b) => new DerivedStatBonus(
            hp: a.Hp - b.Hp, mp: a.Mp - b.Mp,
            physicalAttack: a.PhysicalAttack - b.PhysicalAttack, physicalDefense: a.PhysicalDefense - b.PhysicalDefense,
            magicAttack: a.MagicAttack - b.MagicAttack, magicDefense: a.MagicDefense - b.MagicDefense,
            moveRange: a.MoveRange - b.MoveRange,
            statusResist: a.StatusResist - b.StatusResist, critChance: a.CritChance - b.CritChance,
            supportPower: a.SupportPower - b.SupportPower, potency: a.Potency - b.Potency,
            healingReceived: a.HealingReceived - b.HealingReceived, mpRegen: a.MpRegen - b.MpRegen);

        public static DerivedStatBonus operator +(DerivedStatBonus a, DerivedStatBonus b) => new DerivedStatBonus(
            hp: a.Hp + b.Hp, mp: a.Mp + b.Mp,
            physicalAttack: a.PhysicalAttack + b.PhysicalAttack, physicalDefense: a.PhysicalDefense + b.PhysicalDefense,
            magicAttack: a.MagicAttack + b.MagicAttack, magicDefense: a.MagicDefense + b.MagicDefense,
            moveRange: a.MoveRange + b.MoveRange,
            statusResist: a.StatusResist + b.StatusResist, critChance: a.CritChance + b.CritChance,
            supportPower: a.SupportPower + b.SupportPower, potency: a.Potency + b.Potency,
            healingReceived: a.HealingReceived + b.HealingReceived, mpRegen: a.MpRegen + b.MpRegen);
    }
}
