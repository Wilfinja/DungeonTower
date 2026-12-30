using System;
using System.Collections.Generic;
using DungeonTower.Items;
using UnityEngine;

namespace DungeonTower.UI
{
    /// <summary>
    /// Which hand-made rooms can show up, and where. Two kinds of entry:
    ///   Fixed   (Only On Floor above 0): always placed on exactly that floor.
    ///           Use it for boss rooms and unique rooms.
    ///   Random  (Only On Floor = 0): a weighted pool. Each floor rolls how many
    ///           random rooms to add (Min/Max Random Rooms) and picks from the
    ///           entries that fit the floor and theme.
    /// The Arcanist will later raise or lower the chances of rooms by type.
    /// </summary>
    [CreateAssetMenu(menuName = "Dungeon Tower/Preset Room Pool", fileName = "PresetRoomPool")]
    public sealed class PresetRoomPoolSO : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public PresetRoom Room;
            [Tooltip("Only on floors using this theme. Empty = any theme.")]
            public DungeonThemeSO Theme;
            [Tooltip("Above 0: always placed on exactly this floor (boss or unique room). 0: part of the random pool.")]
            [Min(0)] public int OnlyOnFloor;
            [Tooltip("Random pool: how likely this room is next to the others.")]
            [Min(0.01f)] public float Weight = 1f;
            [Tooltip("Random pool: earliest floor (0 = any).")]
            [Min(0)] public int MinFloor;
            [Tooltip("Random pool: last floor (0 = any).")]
            [Min(0)] public int MaxFloor;
            [Tooltip("Random pool: how many copies can appear on one floor.")]
            [Min(1)] public int MaxPerFloor = 1;
        }

        public readonly struct Pick
        {
            public readonly PresetRoom Room;
            public readonly bool Required;
            public Pick(PresetRoom room, bool required) { Room = room; Required = required; }
        }

        [SerializeField] private List<Entry> _entries = new List<Entry>();
        [Tooltip("How many random rooms each floor adds, from the weighted pool.")]
        [SerializeField, Min(0)] private int _minRandomRooms = 0;
        [SerializeField, Min(0)] private int _maxRandomRooms = 1;

        public IReadOnlyList<Entry> Entries => _entries;

        /// <summary>The prefab with this name (saved games remember rooms by name).</summary>
        public PresetRoom Find(string roomName)
        {
            foreach (var entry in _entries)
                if (entry != null && entry.Room != null && entry.Room.name == roomName) return entry.Room;
            return null;
        }

        /// <summary>
        /// The rooms to place on this floor. weightScale (optional) multiplies an entry's
        /// weight; 0 removes it. That's the hook the Arcanist uses.
        /// </summary>
        public List<Pick> PickFor(DungeonThemeSO theme, int floor, System.Random rng, Func<Entry, float> weightScale = null)
        {
            var picks = new List<Pick>();

            foreach (var entry in _entries)
                if (Usable(entry, theme) && entry.OnlyOnFloor == floor)
                    picks.Add(new Pick(entry.Room, true));

            int count = rng.Next(_minRandomRooms, Math.Max(_minRandomRooms, _maxRandomRooms) + 1);
            var used = new Dictionary<Entry, int>();
            for (int i = 0; i < count; i++)
            {
                var candidates = new List<(Entry entry, float weight)>();
                float total = 0f;
                foreach (var entry in _entries)
                {
                    if (!Usable(entry, theme) || entry.OnlyOnFloor > 0) continue;
                    if (entry.MinFloor > 0 && floor < entry.MinFloor) continue;
                    if (entry.MaxFloor > 0 && floor > entry.MaxFloor) continue;
                    used.TryGetValue(entry, out int already);
                    if (already >= entry.MaxPerFloor) continue;

                    float weight = entry.Weight * (weightScale != null ? weightScale(entry) : 1f);
                    if (weight <= 0f) continue;
                    candidates.Add((entry, weight));
                    total += weight;
                }
                if (candidates.Count == 0) break;

                double roll = rng.NextDouble() * total;
                var chosen = candidates[candidates.Count - 1].entry;
                foreach (var candidate in candidates)
                {
                    roll -= candidate.weight;
                    if (roll <= 0) { chosen = candidate.entry; break; }
                }

                used.TryGetValue(chosen, out int times);
                used[chosen] = times + 1;
                picks.Add(new Pick(chosen.Room, false));
            }

            return picks;
        }

        private static bool Usable(Entry entry, DungeonThemeSO theme)
            => entry != null && entry.Room != null && (entry.Theme == null || entry.Theme == theme);
    }
}
