using UnityEngine;
using DungeonTower.Combat;
using DungeonTower.Core;
using DungeonTower.Items;

namespace DungeonTower.UI
{
    /// <summary>
    /// How a run ties into the town: gems earned in the dungeon, and what
    /// happens when the party is wiped. Heroes now come from the hero types
    /// picked at the tavern (see TownFlow), so a run that starts from the
    /// town needs nothing set up here beyond the fields below.
    /// </summary>
    public sealed partial class BattleController
    {
        [Header("Town")]
        [Tooltip("Every hero type in the game. Lets a loaded save find the heroes' starting gear again.")]
        [SerializeField] private HeroTypeRegistrySO _heroTypes;
        [Tooltip("Shown when the whole party falls. Starts inactive.")]
        [SerializeField] private RunEndView _runEnd;

        [Header("Gems (placeholder numbers, tune freely)")]
        [Tooltip("Gems earned each time the party descends to the next floor.")]
        [SerializeField, Min(0)] private int _gemsPerFloorCleared = 5;
        [Tooltip("Gems earned for each boss killed.")]
        [SerializeField, Min(0)] private int _gemsPerBossKill = 10;

        [Header("Chest gems (placeholder numbers, tune freely)")]
        [Tooltip("Chance that a chest's gem roll pays out on floor 1.")]
        [SerializeField, Range(0f, 1f)] private float _chestGemChance = 0.4f;
        [Tooltip("Added to that chance for every floor deeper (it stops at 95%).")]
        [SerializeField, Range(0f, 0.5f)] private float _chestGemChancePerFloor = 0.1f;
        [SerializeField, Min(1)] private int _minGemsPerRoll = 1;
        [SerializeField, Min(1)] private int _maxGemsPerRoll = 3;
        [Tooltip("Every this many floors, chests get one more gem roll.")]
        [SerializeField, Min(1)] private int _floorsPerExtraGemRoll = 3;

        // Gems go straight into the town profile, so they're kept whether the
        // run is won, lost or abandoned.
        private void AwardFloorGems() => ProfileService.AddGems(_gemsPerFloorCleared);

        private void AwardBossGems() => ProfileService.AddGems(_gemsPerBossKill);

        // How many gems a chest on this floor holds. Each roll is a chance to
        // win some gems; deeper floors have both a better chance and more rolls.
        private int RollChestGems(int floor)
        {
            int depth = Mathf.Max(0, floor - 1);
            int rolls = 1 + depth / _floorsPerExtraGemRoll;
            float chance = Mathf.Min(0.95f, _chestGemChance + _chestGemChancePerFloor * depth);

            int gems = 0;
            for (int i = 0; i < rolls; i++)
                if (_rng.NextDouble() < chance)
                    gems += _rng.Next(_minGemsPerRoll, _maxGemsPerRoll + 1);
            return gems;
        }

        // The whole party has fallen: the run is over for good, so its save goes
        // too. The town (gems, unlocks, upgrades) is untouched.
        private void OnRunLost()
        {
            RunState.Clear();
            SaveService.Delete();
            if (_runEnd != null)
                _runEnd.Show("Your party has fallen", "The run is over. Your gems and upgrades are safe in town.");
            else
                Debug.LogWarning("BattleController: Run End isn't assigned, so there's no way back to town after a defeat.");
        }
    }
}
