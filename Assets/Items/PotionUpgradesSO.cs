using System;
using System.Collections.Generic;
using UnityEngine;

namespace DungeonTower.Items
{
    /// <summary>
    /// The potion upgrades sold at the Potion Maker. Each entry swaps one potion
    /// for a better one: buy "Minor Health Potion -> Health Potion" and every
    /// hero who would start with a Minor Health Potion starts with a Health
    /// Potion instead. Chain them for more steps (Minor -> Health -> Greater).
    /// Assign this asset on both the Potion Maker panel and TownFlow.
    /// </summary>
    [CreateAssetMenu(menuName = "Dungeon Tower/Potion Upgrades", fileName = "PotionUpgrades")]
    public sealed class PotionUpgradesSO : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            [Tooltip("The potion heroes start with now.")]
            public PotionSO From;
            [Tooltip("The potion they start with once this is bought.")]
            public PotionSO To;
            [Min(0)] public int GemCost = 20;
        }

        [SerializeField] private List<Entry> _entries = new List<Entry>();

        public IReadOnlyList<Entry> Entries => _entries;

        /// <summary>
        /// Follows the bought upgrades from a starting potion to the best one it
        /// has become. isOwned says whether an entry's To potion has been bought.
        /// </summary>
        public PotionSO Resolve(PotionSO start, Func<PotionSO, bool> isOwned)
        {
            var current = start;
            for (int step = 0; step < _entries.Count && current != null; step++)
            {
                Entry next = null;
                foreach (var entry in _entries)
                    if (entry.From == current && entry.To != null && isOwned(entry.To)) { next = entry; break; }
                if (next == null) break;
                current = next.To;
            }
            return current;
        }

        /// <summary>The entry that makes this potion (the step before it), or null.</summary>
        public Entry Before(Entry entry)
        {
            foreach (var other in _entries)
                if (other != entry && other.To != null && other.To == entry.From) return other;
            return null;
        }
    }
}
