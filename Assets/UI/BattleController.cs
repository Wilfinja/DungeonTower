using DungeonTower.Combat;
using DungeonTower.Core;
using DungeonTower.Generation;
using DungeonTower.Items;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using static UnityEngine.UI.CanvasScaler;

namespace DungeonTower.UI
{
    /// <summary>
    /// First-playable battle orchestrator: builds a map and roster, runs
    /// Battle's turn loop, and handles player clicks.
    ///
    /// A player's turn is always in exactly one mode: Move, Ability (a
    /// weapon ability, 0 or 1), or Scroll (an aimed offensive scroll).
    /// Selecting Move or an ability via the ability bar switches mode
    /// immediately — no separate toggle needed. Right-click or Escape
    /// cancels Ability/Scroll mode back to Move. While aiming an area
    /// ability (Blast/Line/Cone), hovering the grid live-previews the
    /// footprint; a click on a valid tile resolves the attack (single
    /// target or AoE) and ends the turn. Attacks (player or enemy) also
    /// require line of sight, not just range. A "find a firing position
    /// with range + LOS, else close the real-path distance" rule controls
    /// enemy movement until real AI gets built as its own piece. Dead
    /// units drop their gear as loot, picked up automatically by walking
    /// onto the tile; a tinted overlay shows every un-alerted enemy's
    /// detection radius (LOS-clipped) so the player can see where it's
    /// safe to approach.
    /// </summary>
    public sealed partial class BattleController : MonoBehaviour
    {
        [SerializeField] private GridView _gridView;
        [SerializeField] private UnitView _unitViewPrefab;
        [SerializeField] private AbilityBarView _abilityBar;
        [SerializeField] private BeltHudView _beltHud;
        [SerializeField] private InventoryPanelView _inventoryPanel;
        [SerializeField] private GameObject _inventoryToggleButton;
        [SerializeField] private CharacterSheetView _characterSheet;
        // Optional. A "!" (or similar) shown on the sheet's open button
        // while any living hero has unspent stat points.
        [SerializeField] private GameObject _levelUpBadge;
        [SerializeField] private ThemeRegistry _themeRegistry;
        [SerializeField] private GameObject _lootMarkerPrefab;
        [SerializeField] private GameObject _dangerZoneMarkerPrefab;
        // Optional. One marker instance per occupied tile of a visible
        // (non-hidden) BattlefieldObject — a totem, wall, or cloud.
        // Nothing is spawned until you assign this; see
        // RefreshBattlefieldViews. Swap for a proper BattlefieldObjectView
        // component later if you want per-object sprites/tinting.
        [SerializeField] private GameObject _battlefieldObjectMarkerPrefab;
        [SerializeField] private LootWindowView _lootWindow;
        [SerializeField] private TurnTrackerView _turnTracker;
        [SerializeField] private GameObject _lootToggleButton;
        [SerializeField] private HealthBarView _healthBarPrefab;
        [Tooltip("Optional. The always-on HP/MP panel for the party.")]
        [SerializeField] private PartyHudView _partyHud;
        // Optional. Plays hit stop, shake, numbers, and sound for each ability.
        [SerializeField] private HitFeedback _hitFeedback;
        [SerializeField] private RectTransform _healthBarContainer;
        [SerializeField] private List<Chest> _chests = new List<Chest>();
        [Tooltip("Prefab for the chests the game places each floor from the theme's chest loot (a Chest component plus a SpriteRenderer). Leave empty for no generated chests.")]
        [SerializeField] private Chest _chestPrefab;
        [Tooltip("The hand-made rooms that can appear (boss rooms, special rooms). Leave empty for a floor of generated rooms only.")]
        [SerializeField] private PresetRoomPoolSO _presetRooms;

        [Header("Phase UI (optional)")]
        [Tooltip("Shows e.g. 'Round 3 - Hero phase' / 'Enemy phase'.")]
        [SerializeField] private TMPro.TextMeshProUGUI _phaseLabel;
        [Tooltip("Shows the acting hero's actions left, e.g. 'Warrior: 2.5 actions (+1 banked)'.")]
        [SerializeField] private TMPro.TextMeshProUGUI _actionsLabel;

        [Header("Exploration")]
        [Tooltip("How many actions' worth of walking (1 per straight step, 1.5 per diagonal) counts as one turn while exploring. Each time it's reached, cooldowns, statuses (Poison, Burn, buffs, Doom...) and timed summons tick once for everyone. 3 matches a hero's actions per combat turn.")]
        [SerializeField, Min(0.5f)] private float _explorationActionsPerTurn = 3f;
        [Tooltip("Also regenerate MP from Spirit on each exploration turn. Off = Spirit MP regen only happens in combat (armor passive regen still ticks either way).")]
        [SerializeField] private bool _regenMpWhileExploring = false;

        // One hero's starting setup: name, where their creation points
        // go, gear, and belt. Direct asset references, same reasoning as
        // EnemySO — no ID to keep in sync, just drag the asset in.
        [Serializable]
        public sealed class StartingHero
        {
            public string Name = "Hero";
            [Tooltip("Creation points, spent on top of the 3/3/3 start. Total beyond LevelUpRules.StartingPoints is ignored.")]
            [Min(0)] public int Body;
            [Min(0)] public int Mind;
            [Min(0)] public int Spirit;
            public WeaponSO Weapon;
            [Tooltip("Optional: shield, focus, or a second one-handed weapon.")]
            public WeaponSO OffHand;
            public ArmorSO Armor;
            [Tooltip("Fills belt slots in order, one item per slot (belts hold no stacks). Anything past the last slot goes to the inventory (see LoadBeltFromLists).")]
            public List<PotionSO> BeltPotions = new List<PotionSO>();
            public List<ScrollSO> BeltScrolls = new List<ScrollSO>();

            // The same data the creation screen produces, so the game builds
            // heroes one way whether they came from creation or from here.
            public HeroSetup ToSetup()
            {
                var setup = new HeroSetup { Name = Name, Body = Body, Mind = Mind, Spirit = Spirit, Weapon = Weapon, OffHand = OffHand, Armor = Armor };
                foreach (var potion in BeltPotions) if (potion != null) setup.BeltPotions.Add(potion);
                foreach (var scroll in BeltScrolls) if (scroll != null) setup.BeltScrolls.Add(scroll);
                return setup;
            }
        }

        // The party is always this many heroes.
        private const int PartySize = 3;

        // Who the three heroes are when the game scene is played on its own
        // (no party came through the title scene's creation screen —
        // see PartySetup). Element 0 is the first hero, and so on.
        [SerializeField] private List<StartingHero> _defaultParty = new List<StartingHero>
        {
            new StartingHero { Name = "Warrior", Body = 3 },
            new StartingHero { Name = "Adept", Mind = 3 },
            new StartingHero { Name = "Scout", Spirit = 3 }
        };

        // Spare starting inventory (unequipped) — lists rather than
        // fixed fields since this is naturally variable-length; to
        // start with 2 Health Potions, just drag that asset into the
        // list twice.
        [SerializeField] private List<WeaponSO> _startingSpareWeapons = new List<WeaponSO>();
        [SerializeField] private List<ArmorSO> _startingSpareArmor = new List<ArmorSO>();
        [SerializeField] private List<PotionSO> _startingPotions = new List<PotionSO>();
        [SerializeField] private List<ScrollSO> _startingScrolls = new List<ScrollSO>();

        // Every map-generation knob (size, rooms, corridors, doors, exit)
        // lives in this one foldout — see MapGenSettings.
        [SerializeField] private MapGenSettings _mapGen = new MapGenSettings();

        // Exit / descending. The Descend button is shown on a player's turn
        // once the party meets the exit rule below.
        [SerializeField] private GameObject _descendButton;
        [SerializeField] private bool _requireAllHeroesOnExit = true;
        [SerializeField] private bool _requireClearedFloor = false;

        // How far a player unit can currently see, for fog of war.
        // Reuses the same DetectionRadius concept enemies already have —
        // see FogOfWar's doc comment.
        [SerializeField] private int _playerVisionRadius = 8;

        // Hook for future floor progression — always 1 until a
        // "descend to the next floor" flow exists to increment it.
        // Both the theme lookup and the room/corridor size formula
        // already key off this, so wiring that flow in later is just a
        // matter of setting this field and rebuilding the roster.
        [SerializeField] private int _currentFloor = 1;
        private int _bossesSpawnedThisFloor;

        private enum ActionMode { Move, Ability, Scroll }

        private readonly System.Random _rng = new System.Random();

        // The hand-made rooms placed on this floor (their art, and what a save needs to bring them back).
        private readonly List<PresetRoom> _presetArt = new List<PresetRoom>();
        private readonly List<SavePreset> _presetPlacements = new List<SavePreset>();
        private DungeonMap _map;
        private BattlefieldObjectRegistry _battlefieldObjects;
        private IWalkableMap _movementMap;
        private IWalkableMap _doorPassMap;   // movement as if every closed door were open (enemy route planning)
        private IWalkableMap _sightMap;
        private int _lastTickedRound = -1;
        private int _heroPhaseRound = -1;   // the round whose hero phase has been set up

        // In combat, swapping gear, using a potion and looting each cost an action.
        private const int EquipCostActions = 1;
        private const int LootCostActions = 1;
        private readonly Dictionary<BattlefieldObject, List<GameObject>> _battlefieldViews = new Dictionary<BattlefieldObject, List<GameObject>>();
        private readonly FogOfWar _fog = new FogOfWar();
        private Battle _battle;
        // Hits landed by the ability currently resolving. Only filled between
        // PerformAbility's ExecuteAbilityAt call and its feedback playback, so
        // damage from other sources never leaks into the next ability's batch.
        private readonly List<HitRecord> _hits = new List<HitRecord>();
        private bool _recordingHits;
        private readonly Dictionary<CombatUnit, UnitView> _unitViews = new Dictionary<CombatUnit, UnitView>();
        private readonly Dictionary<CombatUnit, HealthBarView> _healthBars = new Dictionary<CombatUnit, HealthBarView>();
        private HashSet<GridPosition> _reachableTiles = new HashSet<GridPosition>();
        private ActionMode _mode = ActionMode.Move;
        private int _selectedAbilityIndex;
        private IScroll _pendingScroll;
        private PartyInventory _inventory = new PartyInventory();
        private readonly List<LootDrop> _lootOnGround = new List<LootDrop>();
        [SerializeField] private GameObject _pathDotPrefab;

        private readonly List<GameObject> _pathDots = new List<GameObject>();
        private GridPosition? _pendingMoveTile;

        // Which EnemySO each living enemy was spawned from — read once at
        // death for its XP reward and drop table, then removed.
        private readonly Dictionary<CombatUnit, EnemySO> _enemyKits = new Dictionary<CombatUnit, EnemySO>();
        private readonly Dictionary<GridPosition, GameObject> _lootMarkers = new Dictionary<GridPosition, GameObject>();
        private readonly Dictionary<GridPosition, GameObject> _dangerZoneMarkers = new Dictionary<GridPosition, GameObject>();
        private List<CombatUnit> _partyMembers;
        public IReadOnlyList<CombatUnit> PartyMembers => _partyMembers;
        private bool _endTurnPending;
        private bool AnyUnitMoving() => _unitViews.Values.Any(v => v != null && v.IsMoving);
        private readonly List<SwarmMove> _swarmMoves = new List<SwarmMove>();
        // Walks played AFTER the attacks (ranged enemies backing away with leftover actions).
        private readonly List<SwarmMove> _swarmAfterMoves = new List<SwarmMove>();
        private readonly List<(CombatUnit unit, IEnumerator run)> _swarmAttacks = new List<(CombatUnit, IEnumerator)>();
        private readonly Dictionary<BattlefieldObject, GameObject> _hazardPrefabs = new Dictionary<BattlefieldObject, GameObject>();
        private readonly List<CombatUnit> _swarmEnded = new List<CombatUnit>();
        private readonly Dictionary<CombatUnit, GridPosition> _swarmReserved = new Dictionary<CombatUnit, GridPosition>();
        private int _swarmRound;

        private readonly List<GridPosition> _chainPicks = new List<GridPosition>();
        private float _chainScale = 1f;

        // A chain the player aims hop by hop. Self-cast and Summon abilities keep their normal aiming.
        private static bool IsChain(IAbility a) => a != null && a.AreaShape == AttackShape.Chain
            && a.EffectKind != EffectKind.Summon && !AbilityTargeting.IsSelfCast(a);
        private static int ChainLimit(IAbility a) => 1 + a.AreaRadius;

        private void Awake()
        {
            _abilityBar.AbilitySelected += OnAbilitySelected;
            _abilityBar.MoveSelected += OnMoveSelected;
            _abilityBar.WaitSelected += OnWaitSelected;
            if (_beltHud != null)
            {
                _beltHud.PotionClicked += OnPotionUseRequested;
                _beltHud.ScrollClicked += OnScrollUseRequested;
            }
            _inventoryPanel.WeaponEquipRequested += OnWeaponEquipRequested;
            _inventoryPanel.ArmorEquipRequested += OnArmorEquipRequested;
            _inventoryPanel.PotionUseRequested += OnPotionUseRequested;
            _inventoryPanel.ScrollUseRequested += OnScrollUseRequested;
            _lootWindow.WeaponTakeRequested += OnLootWeaponTakeRequested;
            _lootWindow.ArmorTakeRequested += OnLootArmorTakeRequested;
            _lootWindow.PotionTakeRequested += OnLootPotionTakeRequested;
            _lootWindow.ScrollTakeRequested += OnLootScrollTakeRequested;
            _lootWindow.TakeAllRequested += OnTakeAllLootRequested;
            _lootWindow.CloseRequested += OnLootWindowCloseRequested;
            _inventoryPanel.MoveRequested += OnInventoryMoveRequested;
            if (_characterSheet != null) _characterSheet.SpendPointRequested += OnSpendPointRequested;
        }

        private void OnDestroy()
        {
            if (_abilityBar != null)
            {
                _abilityBar.AbilitySelected -= OnAbilitySelected;
                _abilityBar.MoveSelected -= OnMoveSelected;
                _abilityBar.WaitSelected -= OnWaitSelected;
            }
            if (_inventoryPanel != null)
            {
                _inventoryPanel.WeaponEquipRequested -= OnWeaponEquipRequested;
                _inventoryPanel.ArmorEquipRequested -= OnArmorEquipRequested;
                _inventoryPanel.PotionUseRequested -= OnPotionUseRequested;
                _inventoryPanel.ScrollUseRequested -= OnScrollUseRequested;
                _inventoryPanel.MoveRequested -= OnInventoryMoveRequested;
            }
            if (_characterSheet != null) _characterSheet.SpendPointRequested -= OnSpendPointRequested;
            if (_lootWindow != null)
            {
                _lootWindow.WeaponTakeRequested -= OnLootWeaponTakeRequested;
                _lootWindow.ArmorTakeRequested -= OnLootArmorTakeRequested;
                _lootWindow.PotionTakeRequested -= OnLootPotionTakeRequested;
                _lootWindow.ScrollTakeRequested -= OnLootScrollTakeRequested;
                _lootWindow.TakeAllRequested -= OnTakeAllLootRequested;
                _lootWindow.CloseRequested -= OnLootWindowCloseRequested;
            }
            if (_beltHud != null)
            {
                _beltHud.PotionClicked -= OnPotionUseRequested;
                _beltHud.ScrollClicked -= OnScrollUseRequested;
            }
        }

        // Forwards to the panel's own Toggle() — lets the Inventory
        // button's OnClick target BattleController directly. Opening the
        // panel backs out of any in-progress aim, so a stray click on a
        // grid tile behind the panel can't be misread as a target.
        public void ToggleInventoryPanel()
        {
            if (_inventoryPanel == null) return;
            if (!_inventoryPanel.gameObject.activeSelf)
            {
                if (_mode != ActionMode.Move) SetMode(ActionMode.Move);
                if (_lootWindow != null) _lootWindow.Hide();
                if (_characterSheet != null) _characterSheet.Hide();
            }
            _inventoryPanel.Toggle();
        }

        // Same shape as ToggleInventoryPanel, for the character sheet's
        // open button. Opens on whoever's turn it is (or the first hero
        // during an enemy turn). Spending points is free at any time.
        public void ToggleCharacterSheet()
        {
            if (_characterSheet == null || _partyMembers == null) return;

            if (_characterSheet.IsOpen)
            {
                _characterSheet.Hide();
                return;
            }

            if (_mode != ActionMode.Move) SetMode(ActionMode.Move);
            if (_lootWindow != null) _lootWindow.Hide();
            _inventoryPanel.Hide();

            int index = _battle != null ? _partyMembers.IndexOf(_battle.CurrentUnit) : -1;
            _characterSheet.Show(Mathf.Max(0, index));
        }

        // Same shape as ToggleInventoryPanel — lets a Loot button appear
        // whenever the current unit is standing on/adjacent to something
        // lootable (see RefreshLootAvailability) and open a window
        // listing every in-range container's contents as click-to-take
        // rows.
        public void ToggleLootWindow()
        {
            if (_lootWindow == null || _battle == null) return;

            if (_lootWindow.gameObject.activeSelf)
            {
                _lootWindow.Hide();
                return;
            }

            if (_mode != ActionMode.Move) SetMode(ActionMode.Move);
            _inventoryPanel.Hide();
            if (_characterSheet != null) _characterSheet.Hide();
            CollectChestGems();
            _lootWindow.Show(GetLootableContainersInRange(_battle.CurrentUnit), _battle.CurrentUnit.Stats);
        }

        private void CollectChestGems()
        {
            int total = 0;
            foreach (var container in GetLootableContainersInRange(_battle.CurrentUnit))
                if (container is Chest chest) total += chest.TakeGems();

            if (total <= 0) return;
            ProfileService.AddGems(total);
            Debug.Log($"Found {total} gem(s) in a chest.");
        }

        private void Start()
        {
            // Saving is only offered once the pause menu knows how (see BattleController.Save.cs).
            if (_pauseMenu != null) _pauseMenu.ConfigureSaving(CanSaveNow, SaveGame);

            // Continuing a saved game rebuilds the floor from the save instead of generating one.
            var pendingSave = SaveService.PendingLoad;
            SaveService.PendingLoad = null;
            if (pendingSave != null && TryStartFromSave(pendingSave)) return;

            bool continuing = RunState.IsActive;
            if (continuing) _currentFloor = RunState.Floor;

            var dungeon = MapGenerator.GenerateProcedural(_mapGen, BuildPresetRequests());
            _map = dungeon.Map;
            _battlefieldObjects = new BattlefieldObjectRegistry();
            _movementMap = new MovementMapView(_map, _battlefieldObjects);
            _doorPassMap = new MovementMapView(_map, _battlefieldObjects, false);
            _sightMap = new SightMapView(_map, _battlefieldObjects);
            Debug.Log($"Floor {_currentFloor}: generated {dungeon.Rooms.Count} room(s)");
            _gridView.BuildFrom(_map);
            SpawnPresetArt(dungeon);

            if (continuing) _inventory = RunState.Inventory;
            else SeedStartingInventory();
            _inventoryPanel.Initialize(_inventory);
            _inventoryPanel.Hide();

            var units = continuing ? BuildNextFloorRoster(dungeon) : BuildStartingRoster(dungeon);
            BindPartyPanels(units.Where(u => u.Faction == Faction.Player).ToList());

            foreach (var unit in units)
                SpawnUnitView(unit);

            PlaceThemeChests(dungeon, units);
            PlacePresetChests(dungeon);

            _heroPhaseRound = -1;
            _lastTickedRound = -1;
            _battle = new Battle(units) { EndOnEnemiesDefeated = false };
            _battle.Start();
            RefreshFogOfWar();
            BeginTurn();
        }

        // Hands the party to every panel that shows it (inventory, character
        // sheet, level-up badge, HUD). Shared by a new floor and a loaded save.
        private void BindPartyPanels(List<CombatUnit> party)
        {
            _partyMembers = party;
            _inventoryPanel.SetPartyMembers(_partyMembers);
            if (_characterSheet != null)
            {
                _characterSheet.SetPartyMembers(_partyMembers);
                _characterSheet.Hide();
            }
            RefreshLevelUpBadge();

            if (_partyHud != null)
            {
                _partyHud.Bind(_partyMembers, () => _battle != null && _battle.Phase == TurnPhase.Hero ? _battle.CurrentUnit : null, IsInCombat);
                _partyHud.HeroClicked -= SelectHero;
                _partyHud.HeroClicked += SelectHero;
            }
        }

        // ---- Hand-made rooms ----------------------------------------------
        // The generator places the rooms; this draws their art over the dungeon's
        // plain tiles, puts their chests and enemies on their markers, and
        // remembers them for saving. Hand-made rooms get no random chests or
        // generated enemies: only what the room's markers say.
        private List<PresetRequest> BuildPresetRequests()
        {
            var requests = new List<PresetRequest>();
            if (_presetRooms == null) return requests;

            var theme = _themeRegistry != null ? _themeRegistry.GetThemeForFloor(_currentFloor) : null;
            foreach (var pick in _presetRooms.PickFor(theme, _currentFloor, _rng))
            {
                var template = pick.Room.Template;
                if (template == null) continue;   // PresetRoom already said why
                requests.Add(new PresetRequest { Template = template, Required = pick.Required });
            }
            return requests;
        }

        private void SpawnPresetArt(GeneratedDungeon dungeon)
        {
            foreach (var placed in dungeon.PlacedRooms)
            {
                if (placed.Template.Source is PresetRoom prefab)
                    AddPresetArt(prefab, placed.Origin);
            }
            Debug.Log($"Floor {_currentFloor}: placed {dungeon.PlacedRooms.Count} hand-made room(s).");
        }

        private void AddPresetArt(PresetRoom prefab, GridPosition origin)
        {
            var art = prefab.Spawn(origin, transform, _gridView.TileSortingOrder);
            if (art == null) return;

            _presetArt.Add(art);
            _presetPlacements.Add(new SavePreset { name = prefab.name, x = origin.X, y = origin.Y });
            _gridView.OverlayWithArt(prefab.ArtTiles(origin), _map);
        }

        private void PlacePresetChests(GeneratedDungeon dungeon)
        {
            var theme = _themeRegistry != null ? _themeRegistry.GetThemeForFloor(_currentFloor) : null;
            foreach (var placed in dungeon.PlacedRooms)
            {
                foreach (var spot in placed.Spots(RoomSpotKind.Chest))
                {
                    var marker = spot.Source as RoomMarker;
                    var prefab = marker != null && marker.ChestPrefab != null ? marker.ChestPrefab : _chestPrefab;
                    if (prefab == null) continue;

                    var chest = Instantiate(prefab, GridToWorld.ToWorldPosition(spot.Position), Quaternion.identity, transform);
                    chest.Place(spot.Position);
                    if (marker == null || marker.RollThemeLoot)
                    {
                        if (theme != null) ChestLootRoller.Fill(chest, theme, _currentFloor, _rng);
                        chest.AddGems(RollChestGems(_currentFloor));
                    }
                    if (marker != null) chest.AddGems(marker.ExtraGems);
                    _chests.Add(chest);
                }
            }
        }

        // ---- Themed chests ------------------------------------------------
        // Each floor gets a random number of chests (set on the theme), put in
        // different rooms where they won't block a doorway: away from the
        // party's start, the stairs, enemies and other chests, and preferably
        // against a wall. What's inside comes from the theme's chest loot,
        // scaled to the floor (see ChestLootRoller).
        private void PlaceThemeChests(GeneratedDungeon dungeon, List<CombatUnit> units)
        {
            var theme = _themeRegistry != null ? _themeRegistry.GetThemeForFloor(_currentFloor) : null;
            if (theme == null || _chestPrefab == null) return;

            int count = _rng.Next(theme.MinChestsPerFloor, theme.MaxChestsPerFloor + 1);
            if (count <= 0) return;

            var corridor = new HashSet<GridPosition>(dungeon.GetCorridorTiles());
            var avoid = new List<GridPosition>(dungeon.ExitTiles);
            avoid.AddRange(units.Select(u => u.Position));

            var rooms = dungeon.Rooms.Where(r => !dungeon.IsPreset(r)).OrderBy(_ => _rng.Next()).ToList();
            var placed = new List<GridPosition>();

            for (int i = 0; i < count && rooms.Count > 0; i++)
            {
                var room = rooms[i % rooms.Count];

                // Never within 2 tiles of a doorway/corridor, 6 of the party or stairs, or 2 of another chest.
                var candidates = room.Tiles().Where(t =>
                    !placed.Contains(t)
                    && !corridor.Any(c => c.ManhattanDistance(t) <= 2)
                    && !avoid.Any(a => a.ManhattanDistance(t) <= 6)
                    && !placed.Any(c => c.ManhattanDistance(t) <= 2)).ToList();
                if (candidates.Count == 0) continue;

                var againstWall = candidates.Where(t =>
                    !_map.IsWalkable(new GridPosition(t.X + 1, t.Y)) || !_map.IsWalkable(new GridPosition(t.X - 1, t.Y))
                    || !_map.IsWalkable(new GridPosition(t.X, t.Y + 1)) || !_map.IsWalkable(new GridPosition(t.X, t.Y - 1))).ToList();
                var pool = againstWall.Count > 0 ? againstWall : candidates;
                var tile = pool[_rng.Next(pool.Count)];

                var chest = Instantiate(_chestPrefab, GridToWorld.ToWorldPosition(tile), Quaternion.identity, transform);
                chest.Place(tile);
                ChestLootRoller.Fill(chest, theme, _currentFloor, _rng);
                chest.AddGems(RollChestGems(_currentFloor));
                _chests.Add(chest);
                placed.Add(tile);
            }

            Debug.Log($"Floor {_currentFloor}: placed {placed.Count} chest(s).");
        }

        // Placeholder stash so there's something to test the equip/use
        // flow with, before real loot drops exist. Deliberately leaves
        // out Sword/Plate since those are already equipped at the start.
        private void SeedStartingInventory()
        {
            foreach (var weapon in _startingSpareWeapons) _inventory.AddWeapon(weapon);
            foreach (var armor in _startingSpareArmor) _inventory.AddArmor(armor);
            foreach (var potion in _startingPotions) _inventory.AddPotion(potion);
            foreach (var scroll in _startingScrolls) _inventory.AddScroll(scroll);
        }

        // PLACEHOLDER for a real belt-loading screen: packs each list
        // into consecutive belt slots, grouping repeated entries into
        // one slot's stack count (so listing "Health Potion" twice
        // fills one slot with a count of 2, rather than using two
        // slots). Potions fill slots first, then scrolls; anything past
        // the belt's slot count is silently dropped.
        // One item per belt slot, potions first, then scrolls. A belt never holds a
        // stack, so a kit that lists a potion twice uses two slots, and anything that
        // doesn't fit goes to the party inventory instead of being lost.
        private void LoadBeltFromLists(Belt belt, IEnumerable<IPotion> potions, IEnumerable<IScroll> scrolls)
        {
            int slot = 0;
            foreach (var potion in potions)
            {
                if (slot < belt.SlotCount) belt.SetSlot(slot++, potion, 1);
                else
                {
                    _inventory.AddPotion(potion);
                    Debug.Log($"No belt room for {potion.Name}; it went to the inventory.");
                }
            }
            foreach (var scroll in scrolls)
            {
                if (slot < belt.SlotCount) belt.SetSlot(slot++, scroll, 1);
                else
                {
                    _inventory.AddScroll(scroll);
                    Debug.Log($"No belt room for {scroll.Name}; it went to the inventory.");
                }
            }
        }

        private const int CorridorRoamRadius = 6;

        // Slot-count tuning: how many tiles of room/corridor area "buy"
        // one enemy slot, clamped to a sane range, plus a small bump per
        // few floors. All placeholders, same as everything else that's
        // still in first-pass tuning.
        private const int TilesPerEnemyRoom = 6;
        private const int MinPerRoom = 1;
        private const int MaxPerRoom = 5;
        private const int TilesPerEnemyCorridor = 8;
        private const int MinPerCorridor = 0;
        private const int MaxPerCorridor = 4;
        private const int FloorsPerSizeBonus = 3;
        private const int MaxRolePickAttempts = 5;

        // Interim until the hero creation screen exists: every hero starts
        // identical (LevelUpRules.StartingStats) and spends their creation
        // points here. Runs before TryEquip, so the spent points count
        // toward weapon/armor requirements.
        private static UnitStats NewHeroStats(int body, int mind, int spirit)
        {
            var stats = new UnitStats(LevelUpRules.StartingStats,
                startingPoints: LevelUpRules.StartingPoints);

            for (int i = 0; i < body; i++) stats.TrySpendPoint(PrimaryStat.Body);
            for (int i = 0; i < mind; i++) stats.TrySpendPoint(PrimaryStat.Mind);
            for (int i = 0; i < spirit; i++) stats.TrySpendPoint(PrimaryStat.Spirit);

            return stats;
        }

        // Floor 2 and beyond: the same hero objects (HP, XP, gear, belts,
        // statuses all intact) moved to the new start room, plus a fresh
        // set of enemies. Heroes who died on the last floor stay behind.
        private List<CombatUnit> BuildNextFloorRoster(GeneratedDungeon dungeon)
        {
            var party = RunState.Party;
            var spawns = SpawnZones.PlayerSpawns(dungeon, party.Count);
            if (spawns.Count < party.Count)
                Debug.LogError($"BattleController: only found {spawns.Count} start tile(s) for {party.Count} heroes — the first room is too small.");
            for (int i = 0; i < party.Count && i < spawns.Count; i++)
                party[i].Position = spawns[i];

            var units = new List<CombatUnit>(party);
            units.AddRange(BuildEnemyRoster(dungeon, spawns));
            return units;
        }

        private List<CombatUnit> BuildStartingRoster(GeneratedDungeon dungeon)
        {
            var playerSpawns = SpawnZones.PlayerSpawns(dungeon, PartySize);
            if (playerSpawns.Count < PartySize)
                Debug.LogError($"BattleController: only found {playerSpawns.Count} start tile(s) for a party of {PartySize} — the first room is too small.");

            // The party from the creation screen if we came through the title
            // scene; otherwise the Default Party authored on this component.
            IReadOnlyList<HeroSetup> party = PartySetup.HasParty
                ? PartySetup.Heroes
                : _defaultParty.Select(h => h != null ? h.ToSetup() : null).ToList();

            var units = new List<CombatUnit>();
            for (int i = 0; i < PartySize && i < playerSpawns.Count; i++)
            {
                var setup = i < party.Count ? party[i] : null;
                if (setup == null)
                {
                    Debug.LogWarning($"BattleController: no hero setup for party slot {i + 1} — using a blank hero.");
                    setup = new HeroSetup { Name = $"Hero {i + 1}", Body = 1, Mind = 1, Spirit = 1 };
                }
                units.Add(BuildHero(setup, playerSpawns[i]));
            }

            units.AddRange(BuildEnemyRoster(dungeon, playerSpawns));
            return units;
        }

        // Points are spent BEFORE equipping (they count toward requirements),
        // and HP/MP are filled AFTER (armor may add to the max).
        private CombatUnit BuildHero(HeroSetup setup, GridPosition position)
        {
            // Hero types start at fixed stats; the old creation-point heroes (and the
            // Default Party used when this scene is played alone) spend points on 3/3/3.
            var startStats = setup.BaseStats.HasValue
                ? new UnitStats(setup.BaseStats.Value)
                : NewHeroStats(setup.Body, setup.Mind, setup.Spirit);
            var hero = new CombatUnit(setup.Name, Faction.Player, startStats, position, _playerVisionRadius);

            if (setup.Weapon != null && !hero.TryEquip(setup.Weapon, HandSlot.Main, out _))
                Debug.LogWarning($"{setup.Name} can't equip {setup.Weapon.Name} in the main hand.");
            if (setup.OffHand != null && !hero.TryEquip(setup.OffHand, HandSlot.Off, out _))
                Debug.LogWarning($"{setup.Name} can't equip {setup.OffHand.Name} in the off hand.");
            if (setup.Armor != null && !hero.Stats.TryEquipArmor(setup.Armor))
                Debug.LogWarning($"{setup.Name} can't equip {setup.Armor.Name} — stat requirement not met.");

            hero.RestoreToFull();
            LoadBeltFromLists(hero.Belt, setup.BeltPotions, setup.BeltScrolls);
            TownUpgrades.ApplyTo(hero);   // Blacksmith bonuses; see TownUpgrades
            return hero;
        }

        // Every room except the player's starting room (dungeon.Rooms
        // First()) gets its own encounter, sized by that room's area
        // (plus a small floor bonus) and filled slot-by-slot via
        // weighted role, then weighted-enemy, picks from the floor's
        // active theme. One corridor-patrol group follows the same
        // mechanism at a central anchor point, sized by its roam
        // patch's tile count instead of a room's area. The boss cap is
        // enforced across this whole call, not per room/corridor.
        private List<CombatUnit> BuildEnemyRoster(GeneratedDungeon dungeon, List<GridPosition> playerSpawns)
        {
            var units = new List<CombatUnit>();

            var theme = _themeRegistry != null ? _themeRegistry.GetThemeForFloor(_currentFloor) : null;
            if (theme == null || theme.Enemies.Count == 0)
            {
                Debug.LogError($"BattleController: no usable DungeonThemeSO for floor {_currentFloor} — no enemies will spawn.");
                return units;
            }

            _bossesSpawnedThisFloor = 0;
            var exclude = new List<GridPosition>(playerSpawns);
            exclude.AddRange(dungeon.ExitTiles);   // keep enemies off the stairs

            // Hand-made rooms first, so their bosses count toward the floor's boss cap.
            foreach (var placed in dungeon.PlacedRooms)
            {
                var roam = placed.Room.Tiles().ToList();
                foreach (var spot in placed.Spots(RoomSpotKind.Enemy))
                {
                    var marker = spot.Source as RoomMarker;
                    var kit = marker != null && marker.Enemy != null ? marker.Enemy : PickEnemy(theme);
                    if (kit == null) continue;

                    if (kit.Role == EnemyRole.Boss) _bossesSpawnedThisFloor++;
                    var unit = CreateEnemyUnit(kit, spot.Position);
                    unit.SetRoamZone(roam);
                    units.Add(unit);
                    exclude.Add(spot.Position);
                }
            }

            foreach (var room in dungeon.Rooms.Skip(1))
            {
                if (dungeon.IsPreset(room)) continue;   // hand-made rooms only have the enemies they mark
                var group = BuildRoomEncounter(dungeon, theme, room, exclude);
                units.AddRange(group);
                exclude.AddRange(group.Select(u => u.Position));
            }

            var anchor = SpawnZones.PickCorridorAnchor(dungeon);
            if (anchor != null)
                units.AddRange(BuildCorridorEncounter(dungeon, theme, anchor.Value, exclude));

            return units;
        }

        private List<CombatUnit> BuildRoomEncounter(
            GeneratedDungeon dungeon, DungeonThemeSO theme, Room room, List<GridPosition> exclude)
        {
            int slotCount = ComputeSlotCount(room.Area, TilesPerEnemyRoom, MinPerRoom, MaxPerRoom);
            var spawns = SpawnZones.SpawnsNearPosition(dungeon, room.Center, slotCount, exclude);
            var roamZone = room.Tiles().ToList();
            return SpawnGroup(theme, spawns, roamZone);
        }

        private List<CombatUnit> BuildCorridorEncounter(
            GeneratedDungeon dungeon, DungeonThemeSO theme, GridPosition anchor, List<GridPosition> exclude)
        {
            var roamZone = dungeon.CorridorTilesNear(anchor, CorridorRoamRadius);
            int slotCount = ComputeSlotCount(roamZone.Count, TilesPerEnemyCorridor, MinPerCorridor, MaxPerCorridor);
            if (slotCount <= 0) return new List<CombatUnit>();

            var spawns = SpawnZones.SpawnsNearPosition(dungeon, anchor, slotCount, exclude);
            return SpawnGroup(theme, spawns, roamZone);
        }

        private List<CombatUnit> SpawnGroup(
            DungeonThemeSO theme, List<GridPosition> spawns, IEnumerable<GridPosition> roamZone)
        {
            var group = new List<CombatUnit>();
            foreach (var position in spawns)
            {
                var unit = SpawnEnemyFromTheme(theme, position);
                if (unit == null) continue;
                unit.SetRoamZone(roamZone);
                group.Add(unit);
            }
            return group;
        }

        private int ComputeSlotCount(int areaTiles, int tilesPerEnemy, int min, int max)
        {
            int baseCount = Mathf.Max(1, areaTiles / tilesPerEnemy);
            int floorBonus = (_currentFloor - 1) / FloorsPerSizeBonus;
            return Mathf.Clamp(baseCount + floorBonus, min, max);
        }

        private CombatUnit SpawnEnemyFromTheme(DungeonThemeSO theme, GridPosition position)
        {
            var enemySO = PickEnemy(theme);
            if (enemySO == null) return null;

            if (enemySO.Role == EnemyRole.Boss) _bossesSpawnedThisFloor++;

            return CreateEnemyUnit(enemySO, position);
        }

        // One enemy built from its EnemySO, registered with its kit. Shared by
        // normal spawning and by loading a save.
        private CombatUnit CreateEnemyUnit(EnemySO enemySO, GridPosition position)
        {
            var unit = new CombatUnit(enemySO.DisplayName, Faction.Enemy,
    new UnitStats(enemySO.Stats), position,
    enemySO.DetectionRadius, enemySO.AlertRadius,
    enemySO.TargetingStrategy, enemySO.TargetingRange,
    enemySO.SupportTargetingStrategy, enemySO.SupportHealThreshold,
    enemySO.ActionsPerTurn);
            unit.TryEquip(enemySO.Weapon, HandSlot.Main, out _);
            if (enemySO.OffHand != null) unit.TryEquip(enemySO.OffHand, HandSlot.Off, out _);
            unit.Stats.TryEquipArmor(enemySO.Armor);
            unit.RestoreToFull();   // armor may add HP/MP — start at the real max
            _enemyKits[unit] = enemySO;
            return unit;
        }

        // Two-layer weighted pick: first which ROLE fills this slot
        // (theme.RoleWeights — the "minion way more likely than boss"
        // table), then which specific EnemySO within that role
        // (each entry's own Weight). Rerolls the role if it picks Boss
        // past the theme's cap, or if the theme has no enemy of that
        // role at all. Falls back to any non-Boss enemy if every
        // reroll comes up empty, so a slot never just goes unfilled.
        private EnemySO PickEnemy(DungeonThemeSO theme)
        {
            for (int attempt = 0; attempt < MaxRolePickAttempts; attempt++)
            {
                var role = PickRole(theme);
                if (role == EnemyRole.Boss && _bossesSpawnedThisFloor >= theme.MaxBossesPerFloor)
                    continue;

                var candidates = theme.Enemies
                    .Where(e => e.Enemy != null && e.Enemy.Role == role)
                    .Select(e => (e.Enemy, e.Weight))
                    .ToList();
                if (candidates.Count == 0) continue;

                return WeightedRandom.Pick(candidates, _rng);
            }

            var fallback = theme.Enemies
                .Where(e => e.Enemy != null && e.Enemy.Role != EnemyRole.Boss)
                .Select(e => (e.Enemy, e.Weight))
                .ToList();
            if (fallback.Count > 0) return WeightedRandom.Pick(fallback, _rng);

            return theme.Enemies.Count > 0 ? theme.Enemies[0].Enemy : null; // truly nothing else to offer
        }

        private EnemyRole PickRole(DungeonThemeSO theme)
        {
            if (theme.RoleWeights.Count > 0)
                return WeightedRandom.Pick(
                    theme.RoleWeights.Select(r => (r.Role, r.Weight)).ToList(), _rng);

            // No role weights authored on this theme — fall back to a
            // uniform pick across whichever roles its enemy pool
            // actually has, rather than defaulting to one fixed role.
            var rolesPresent = theme.Enemies
                .Where(e => e.Enemy != null)
                .Select(e => e.Enemy.Role)
                .Distinct()
                .ToList();
            return rolesPresent.Count > 0 ? rolesPresent[_rng.Next(rolesPresent.Count)] : EnemyRole.Minion;
        }

        private void SpawnUnitView(CombatUnit unit)
        {
            var view = Instantiate(_unitViewPrefab, transform);
            char symbol = unit.DisplayName[0];
            view.Bind(unit, symbol);
            _unitViews[unit] = view;
            var bar = Instantiate(_healthBarPrefab, _healthBarContainer);
            bar.Bind(unit, view.transform);
            _healthBars[unit] = bar;
        }

        private void BeginTurn()
        {
            if (_swarmEnded.Count > 0)
            {
                var next = _battle.CurrentUnit;
                if (next == null || next.Faction != Faction.Enemy || _battle.RoundNumber != _swarmRound)
                {
                    StartCoroutine(FlushSwarm());
                    return;
                }
            }
            if (_battle.Outcome != BattleOutcome.InProgress)
            {
                Debug.Log($"Battle over: {_battle.Outcome}");
                if (_battle.Outcome == BattleOutcome.PlayerDefeat) OnRunLost();
                if (_descendButton != null) _descendButton.SetActive(false);
                _abilityBar.Hide();
                if (_beltHud != null) _beltHud.Hide();
                _inventoryPanel.Hide();
                _inventoryToggleButton.SetActive(false);
                if (_lootWindow != null) _lootWindow.Hide();
                if (_lootToggleButton != null) _lootToggleButton.SetActive(false);
                if (_turnTracker != null) _turnTracker.Hide();
                UpdatePhaseLabels();
                return;
            }

            if (_battle.RoundNumber != _lastTickedRound)
            {
                _lastTickedRound = _battle.RoundNumber;
                TickBattlefieldObjects();
            }

            // Heroes: one set-up for the whole phase, then the player picks who acts.
            if (_battle.Phase == TurnPhase.Hero)
            {
                if (_heroPhaseRound != _battle.RoundNumber)
                {
                    _heroPhaseRound = _battle.RoundNumber;
                    if (!StartHeroPhase()) return;
                }
                PresentHero(_battle.CurrentUnit);
                return;
            }

            // Enemies: one at a time (their moves and attacks are then played out together).
            var unit = _battle.CurrentUnit;
            Debug.Log($"Round {_battle.RoundNumber} — {unit.DisplayName}'s turn ({unit.Faction})");
            unit.TickCooldowns();
            if (IsInCombat())
            {
                int regenMp = unit.RegenMp();
                if (regenMp > 0) Debug.Log($"{unit.DisplayName} recovers {regenMp} MP.");
            }
            var startTick = unit.Status.OnTurnStart();
            foreach (var line in startTick.Log) Debug.Log(line);
            unit.BeginActionPhase();   // enemy action pool for this phase
            _unitViews[unit].Refresh();
            if (startTick.OwnerDied)
            {
                HandleDeath(unit);
                EndTurn();
                return;
            }
            if (startTick.SkipTurn)
            {
                Debug.Log($"{unit.DisplayName} is stunned and skips their turn.");
                EndTurn();
                return;
            }
            RefreshTurnHighlight();
            RefreshTurnTracker();
            RefreshDangerZoneMarkers();
            _gridView.ClearHighlights();
            _pendingScroll = null;
            _inventoryPanel.Hide();
            if (_lootWindow != null) _lootWindow.Hide();

            _inventoryToggleButton.SetActive(false);
            if (_lootToggleButton != null) _lootToggleButton.SetActive(false);
            if (_descendButton != null) _descendButton.SetActive(false);
            _abilityBar.Hide();
            if (_beltHud != null) _beltHud.Hide();
            UpdatePhaseLabels();
            RunEnemyTurn(unit);
        }

        private void RefreshTurnTracker()
        {
            if (_turnTracker != null)
                _turnTracker.Refresh(_battle.GetProjectedTurnOrder(IsTrackable, TurnTrackerMinEntries),
                    _battle.CurrentUnit, IsInCombat());
        }

        // ---- Hero phase ---------------------------------------------------
        // Heroes act in any order, as many actions as they can afford. Each
        // action (a move, an ability, a gear swap...) spends from the hero's
        // pool; when the selected hero runs dry the next hero with actions is
        // picked, and when nobody can act the phase ends and the enemies go.

        // Start-of-phase upkeep for every living hero (cooldowns, MP regen,
        // start-of-turn status effects), then a fresh pool of actions each.
        // Returns false if the fight ended or the phase passed on its own.
        private bool StartHeroPhase()
        {
            Debug.Log($"Round {_battle.RoundNumber} — Hero phase");

            foreach (var hero in _partyMembers.Where(h => h.IsAlive).ToList())
            {
                hero.TickCooldowns();
                TickPotionEffect(hero);
                if (IsInCombat())
                {
                    int regenMp = hero.RegenMp();
                    if (regenMp > 0) Debug.Log($"{hero.DisplayName} recovers {regenMp} MP.");
                }

                var startTick = hero.Status.OnTurnStart();
                foreach (var line in startTick.Log) Debug.Log(line);
                _unitViews[hero].Refresh();
                if (startTick.OwnerDied)
                {
                    HandleDeath(hero);
                    continue;
                }

                hero.BeginActionPhase();
                if (startTick.SkipTurn)
                {
                    Debug.Log($"{hero.DisplayName} is stunned and skips their turn.");
                    hero.Actions.Spend(hero.Actions.Remaining);   // a skipped turn banks nothing
                    hero.Actions.MarkDone();
                }
            }

            _battle.ReevaluateOutcome();
            if (_battle.Outcome != BattleOutcome.InProgress)
            {
                BeginTurn();   // shows the outcome
                return false;
            }

            var first = _partyMembers.FirstOrDefault(h => h.IsAlive && h.Actions.CanAct);
            if (first == null)
            {
                EndHeroPhaseNow();   // everyone is stunned or down
                return false;
            }

            _battle.TrySelectHero(first);
            return true;
        }

        // Sets up the UI for the acting hero. Safe to call repeatedly
        // (after each action, or when the player switches heroes).
        private void PresentHero(CombatUnit unit)
        {
            RefreshTurnHighlight();
            RefreshTurnTracker();
            RefreshDangerZoneMarkers();
            _gridView.ClearHighlights();
            _pendingScroll = null;
            _inventoryPanel.Hide();
            if (_lootWindow != null) _lootWindow.Hide();

            _inventoryToggleButton.SetActive(true);
            _inventoryPanel.SetTargetMode(IsInCombat(), _partyMembers.IndexOf(unit), unit.Belt);
            RefreshLootAvailability(unit);
            RefreshDescendAvailability();

            ShowAbilityBar(unit);
            SetMode(ActionMode.Move);
            UpdatePhaseLabels();
        }

        private void ShowAbilityBar(CombatUnit unit)
        {
            if (unit.WeaponAbilities.Count > 0)
                _abilityBar.Show(unit.WeaponAbilities, unit.GetRemainingCooldown, a => AbilityBlocked(unit, a),
                    a => ItemDescriber.Describe(a, unit.Stats));
            else _abilityBar.ShowMoveOnly();

            RefreshBeltHud();
        }

        private void RefreshBeltHud()
        {
            if (_beltHud == null) return;

            // Same rule the party HUD uses: only show during the hero phase.
            var unit = _battle != null && _battle.Phase == TurnPhase.Hero ? _battle.CurrentUnit : null;
            if (unit == null || unit.Faction != Faction.Player)
            {
                _beltHud.Hide();
                return;
            }
            _beltHud.Show(unit, true);
        }

        // Greyed out on the ability bar: silenced, not enough MP, or not enough actions left.
        private static bool AbilityBlocked(CombatUnit unit, IAbility ability)
            => SilenceRules.IsBlocked(unit, ability, AbilitySource.Weapon)
               || !unit.CanAfford(ability)
               || !unit.Actions.CanSpendActions(ability.ActionCost);

        // Switch which hero is acting (clicking a hero, Tab). Heroes with no
        // actions left can't be picked.
        private void SelectHero(CombatUnit hero)
        {
            if (_endTurnPending || AnyUnitMoving() || _movesInProgress > 0) return;
            if (_battle == null || _battle.Phase != TurnPhase.Hero || _battle.Outcome != BattleOutcome.InProgress) return;
            if (hero == null || hero == _battle.CurrentUnit || !hero.IsAlive || !hero.Actions.CanAct) return;
            if (!_battle.TrySelectHero(hero)) return;

            ClearPathPreview();
            PresentHero(hero);
        }

        private void SelectNextHero()
        {
            var current = _battle.CurrentUnit;
            int start = _partyMembers.IndexOf(current);
            for (int i = 1; i <= _partyMembers.Count; i++)
            {
                var candidate = _partyMembers[(start + i) % _partyMembers.Count];
                if (candidate != current && candidate.IsAlive && candidate.Actions.CanAct)
                {
                    SelectHero(candidate);
                    return;
                }
            }
        }

        // Called after a hero's action has been started (a walk, an attack,
        // a gear swap). Waits for any movement/animation to finish, then
        // works out what happens next.
        private void AfterHeroAction()
        {
            ClearPathPreview();
            if (_endTurnPending) return;
            if (_movesInProgress > 0) { StartCoroutine(AfterHeroActionWhenIdle()); return; }
            ResolveHeroAction();
        }

        private IEnumerator AfterHeroActionWhenIdle()
        {
            _endTurnPending = true;
            while (_movesInProgress > 0) yield return null;
            _endTurnPending = false;
            ResolveHeroAction();
        }

        private bool _wasInCombat;

        // Combat starting or ending refills every hero's actions, so a fight
        // always opens with the heroes at full and exploring never leaves
        // anyone stranded with an empty pool.
        private void SyncCombatState()
        {
            bool inCombat = IsInCombat();
            if (inCombat == _wasInCombat) return;
            _wasInCombat = inCombat;
            _explorationHalfSteps = 0;   // the exploration clock starts fresh each time we leave (or enter) a fight
            foreach (var hero in _partyMembers.Where(h => h.IsAlive)) hero.BeginActionPhase();
            Debug.Log(inCombat ? "Combat begins!" : "Combat is over.");
        }

        private void ResolveHeroAction()
        {
            _battle.ReevaluateOutcome();
            if (_battle.Outcome != BattleOutcome.InProgress)
            {
                BeginTurn();   // shows the outcome
                return;
            }

            SyncCombatState();

            var hero = _battle.CurrentUnit;
            if (hero == null || !hero.IsAlive || !hero.Actions.CanAct)
            {
                AdvanceHero();
                return;
            }

            PresentHero(hero);   // same hero, fewer actions
        }

        // The selected hero is finished: next hero with actions left, else the phase ends.
        private void AdvanceHero()
        {
            var current = _battle.CurrentUnit;
            int start = current != null ? _partyMembers.IndexOf(current) : -1;
            for (int i = 1; i <= _partyMembers.Count; i++)
            {
                var candidate = _partyMembers[(start + i + _partyMembers.Count) % _partyMembers.Count];
                if (candidate.IsAlive && candidate.Actions.CanAct && _battle.TrySelectHero(candidate))
                {
                    PresentHero(candidate);
                    return;
                }
            }

            EndHeroPhaseNow();
        }

        // Hooked to an optional "End Phase" button's OnClick: every hero is
        // done, whatever they have left (up to 1 action is banked).
        public void OnEndPhasePressed()
        {
            if (_endTurnPending || AnyUnitMoving() || _movesInProgress > 0) return;
            if (_battle == null || _battle.Phase != TurnPhase.Hero || _battle.Outcome != BattleOutcome.InProgress) return;

            Debug.Log("Heroes end their phase.");
            _pendingScroll = null;
            ClearPathPreview();
            EndHeroPhaseNow();
        }

        // Hero phase over: bank leftover actions, run the heroes' end-of-phase
        // status countdowns, and hand the round to the enemies.
        private void EndHeroPhaseNow()
        {
            _gridView.ClearHighlights();
            _gridView.ClearPreviewOverlay();
            _inventoryPanel.Hide();
            if (_lootWindow != null) _lootWindow.Hide();

            foreach (var hero in _partyMembers.ToList())
            {
                if (!hero.IsAlive) continue;
                hero.Actions.EndPhase();
                FinishTurnTick(hero);
            }

            _battle.EndHeroPhase();
            BeginTurn();
        }

        private void UpdatePhaseLabels()
        {
            if (_battle == null) return;

            if (_phaseLabel != null)
            {
                _phaseLabel.text = _battle.Outcome != BattleOutcome.InProgress ? _battle.Outcome.ToString()
                    : _battle.Phase == TurnPhase.Hero ? $"Round {_battle.RoundNumber} - Hero phase"
                    : $"Round {_battle.RoundNumber} - Enemy phase";
            }

            if (_actionsLabel != null)
            {
                var hero = _battle.Outcome == BattleOutcome.InProgress && _battle.Phase == TurnPhase.Hero ? _battle.CurrentUnit : null;
                _actionsLabel.text = hero == null ? ""
                    : $"{hero.DisplayName}: {ActionPoints.Format(hero.Actions.Remaining)} actions"
                      + (hero.Actions.Banked > 0 ? $" (+{ActionPoints.Format(hero.Actions.Banked)} banked)" : "");
            }
        }

        // In combat, a gear swap / potion / loot costs actions; out of combat it's free.
        private bool CanPayInCombat(int actions)
        {
            if (!IsInCombat()) return true;
            var hero = _battle != null ? _battle.CurrentUnit : null;
            if (hero == null || !hero.Actions.CanSpendActions(actions))
            {
                Debug.Log("Not enough actions left for that.");
                return false;
            }
            return true;
        }

        private void PayInCombat(int actions)
        {
            if (IsInCombat() && _battle.CurrentUnit != null) _battle.CurrentUnit.Actions.SpendActions(actions);
        }

        // Single entry point for switching what the current player's
        // click means. Recomputes highlighting for the new mode and
        // clears any stale AoE preview.
        private void SetMode(ActionMode mode, int abilityIndex = 0)
        {
            ClearPathPreview();
            _chainPicks.Clear();   // switching ability or mode drops a half-made chain
            _mode = mode;
            _gridView.ClearPreviewOverlay();
            var unit = _battle.CurrentUnit;

            switch (mode)
            {
                case ActionMode.Move when !IsInCombat():
                    // Exploring: the leader can walk to any discovered tile, no actions spent,
                    // so there's no range overlay — the path dots show the way.
                    _selectedAbilityIndex = 0;
                    _reachableTiles = ExplorationReachable(unit);
                    _gridView.SetHighlights(Enumerable.Empty<GridPosition>(), Enumerable.Empty<GridPosition>());
                    _abilityBar.SetSelected(-1);
                    break;

                case ActionMode.Move:
                    _selectedAbilityIndex = 0;
                    _reachableTiles = unit.Status.CanMove
                        ? MovementRangeCalculator.GetReachableTilesWithBudget(
                         unit.Position, unit.Actions.Remaining, _movementMap, OccupiedTilesExcluding(unit))
                        : new HashSet<GridPosition> { unit.Position };
                    _gridView.SetHighlights(_reachableTiles, Enumerable.Empty<GridPosition>());
                    _abilityBar.SetSelected(-1);
                    break;

                case ActionMode.Ability:
                    _selectedAbilityIndex = abilityIndex;
                    _reachableTiles = new HashSet<GridPosition>();
                    RefreshAimHighlights(unit, GetSelectedWeaponAbility(unit));
                    _abilityBar.SetSelected(abilityIndex);
                    break;

                case ActionMode.Scroll:
                    _reachableTiles = new HashSet<GridPosition>();
                    RefreshAimHighlights(unit, _pendingScroll?.Ability);
                    break;
            }
        }

        // The red "you can click here" tiles for the ability being aimed.
        private void RefreshAimHighlights(CombatUnit unit, IAbility ability)
            => _gridView.SetHighlights(Enumerable.Empty<GridPosition>(), GetValidAbilityTargetTiles(unit, ability));

        private IAbility GetAimedAbility()
            => _mode == ActionMode.Scroll ? _pendingScroll?.Ability : GetSelectedWeaponAbility(_battle.CurrentUnit);

        private void OnMoveSelected()
        {
            if (_endTurnPending) return;
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            if (_battle.CurrentUnit.Faction != Faction.Player) return;
            SetMode(ActionMode.Move);
        }

        private sealed class SwarmMove
        {
            public CombatUnit Unit;
            public List<GridPosition> Path;
            public bool Stopped;
        }

        // This hero is done for the phase without moving or acting (leftover
        // actions bank, up to 1). Not a move, so it never arms Momentum and
        // never triggers Bleed.
        private void OnWaitSelected()
        {
            if (_endTurnPending) return;
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            var unit = _battle.CurrentUnit;
            if (unit.Faction != Faction.Player) return;

            Debug.Log($"{unit.DisplayName} is done for this phase.");
            _pendingScroll = null;
            unit.Actions.MarkDone();   // whatever is left (up to 1 action) is banked
            AfterHeroAction();
        }

        private int _movesInProgress;

        private void MoveUnit(CombatUnit unit, GridPosition destination)
        {
            var path = PathFinder.FindPath(unit.Position, destination, _movementMap, OccupiedTilesExcluding(unit));
            if (unit.Faction == Faction.Enemy)
            {
                if (path.Count == 0) return;
                _swarmMoves.Add(new SwarmMove { Unit = unit, Path = path });
                _swarmReserved[unit] = path[path.Count - 1];
                return;
            }
            StartCoroutine(WalkPath(unit, path));
        }

        // ---- Exploration (no enemy alerted) -------------------------------
        // The selected hero leads and the rest of the party trails behind,
        // each heading for the tile the hero ahead of them just left. It
        // costs no actions. Every step the leader takes, each idle enemy
        // takes one too, and the walk stops the moment a fight starts or a
        // new enemy comes into view.

        // Only enemies get in the party's way; heroes swap places freely.
        private List<GridPosition> ExplorationBlockers()
            => _unitViews.Keys.Where(u => u.IsAlive && u.Faction != Faction.Player).Select(u => u.Position).ToList();

        // Every discovered tile the leader can walk to.
        private HashSet<GridPosition> ExplorationReachable(CombatUnit leader)
        {
            var result = new HashSet<GridPosition> { leader.Position };
            if (!leader.Status.CanMove) return result;

            var blocked = new HashSet<GridPosition>(ExplorationBlockers());
            var costs = GridSteps.CostMap(leader.Position, _movementMap, blocked, 100000);
            foreach (var tile in costs.Keys)
                if (_fog.IsExplored(tile)) result.Add(tile);
            foreach (var hero in _partyMembers)
                if (hero != leader && hero.IsAlive) result.Remove(hero.Position);
            return result;
        }

        private IEnumerator ExplorationWalk(CombatUnit leader, GridPosition destination)
        {
            _movesInProgress++;
            try
            {
                _gridView.SetHighlights(Enumerable.Empty<GridPosition>(), Enumerable.Empty<GridPosition>());

                var path = PathFinder.FindPath(leader.Position, destination, _movementMap, ExplorationBlockers());
                if (path.Count == 0) yield break;

                // Leader first, then the others in party order.
                var party = new List<CombatUnit> { leader };
                party.AddRange(_partyMembers.Where(h => h != leader && h.IsAlive));

                // Once-per-move effects (Bleed, Momentum), as for any move.
                foreach (var hero in party.ToList())
                {
                    var moveTick = hero.Status.OnMoved();
                    foreach (var line in moveTick.Log) Debug.Log(line);
                    if (moveTick.OwnerDied)
                    {
                        _unitViews[hero].Refresh();
                        HandleDeath(hero);
                        party.Remove(hero);
                        continue;
                    }
                    foreach (var ended in _battlefieldObjects.RemoveOwnedByMovement(hero))
                        Debug.Log($"{hero.DisplayName}'s {ended.Name} fades as they move.");
                }
                if (!party.Contains(leader)) yield break;

                var seen = new HashSet<CombatUnit>(
                    _unitViews.Keys.Where(u => u.IsAlive && u.Faction == Faction.Enemy && _fog.IsCurrentlyVisible(u.Position)));

                foreach (var tile in path)
                {
                    if (!leader.Status.CanMove) break;
                    var blocker = FindLivingUnitAt(tile);
                    if (blocker != null && blocker.Faction != Faction.Player) break;   // a roamer wandered into the way

                    var leaderFrom = leader.Position;   // for this step's cost on the exploration clock

                    // 1) Plan one step for everybody...
                    var planned = new Dictionary<CombatUnit, GridPosition> { [leader] = tile };
                    var aheadOld = leader.Position;
                    for (int i = 1; i < party.Count; i++)
                    {
                        var follower = party[i];
                        var followerOld = follower.Position;
                        if (follower.Status.CanMove)
                        {
                            var occupied = PositionsExcept(follower, planned);
                            if (!occupied.Contains(aheadOld))
                            {
                                var route = PathFinder.FindPath(follower.Position, aheadOld, _movementMap, occupied);
                                if (route.Count > 0 && !occupied.Contains(route[0])) planned[follower] = route[0];
                            }
                        }
                        aheadOld = followerOld;
                    }

                    foreach (var enemy in _unitViews.Keys.Where(u => u.IsAlive && u.Faction == Faction.Enemy && !u.IsAlerted).ToList())
                    {
                        if (!enemy.Status.CanMove) continue;
                        var step = RoamAI.ChooseStep(enemy, _movementMap, PositionsExcept(enemy, planned), _rng, 1);
                        if (step.HasValue) planned[enemy] = step.Value;
                    }

                    // 2) ...slide everyone at once...
                    foreach (var pair in planned) _unitViews[pair.Key].StepTo(pair.Value);
                    while (planned.Keys.Any(u => _unitViews[u].IsMoving)) yield return null;

                    // 3) ...then the game state catches up (doors, traps, fog).
                    foreach (var pair in planned)
                    {
                        var unit = pair.Key;
                        if (!unit.IsAlive) continue;
                        unit.Position = pair.Value;
                        _unitViews[unit].Refresh();
                        ResolveBattlefieldEntry(unit, pair.Value);
                    }

                    party.RemoveAll(h => !h.IsAlive);
                    if (!leader.IsAlive) yield break;

                    // 4) Does anybody notice us? (If so, combat opens on a fresh
                    // hero phase — this step doesn't also count as an exploration turn.)
                    if (AlertNoticingEnemies()) break;

                    // 5) Time passes: cooldowns and statuses tick once per
                    // exploration turn's worth of walking.
                    if (AdvanceExplorationClock(GridSteps.StepCost(leaderFrom, tile)))
                    {
                        party.RemoveAll(h => !h.IsAlive);
                        if (!leader.IsAlive) yield break;
                        if (AlertNoticingEnemies()) break;   // a tick can change who sees whom (a summon fading, a buff ending)
                    }

                    // 6) Stop when something new shows up.
                    bool newSighting = false;
                    foreach (var enemy in _unitViews.Keys.Where(u => u.IsAlive && u.Faction == Faction.Enemy && _fog.IsCurrentlyVisible(u.Position)))
                        if (seen.Add(enemy)) { Debug.Log($"You spot {enemy.DisplayName}."); newSighting = true; }
                    if (newSighting) break;
                }
            }
            finally { _movesInProgress--; }
        }

        // ---- Exploration clock ----------------------------------------------
        // Out of combat there are no phases, so nothing would ever tick:
        // cooldowns stayed frozen, Poison never hurt, buffs never ran out.
        // Instead, the leader's steps count as time passing. Steps cost the
        // same half-steps they do in combat (straight 2, diagonal 3), and
        // every _explorationActionsPerTurn actions' worth is one "turn" for
        // EVERY living unit, heroes and idle enemies alike.

        private int _explorationHalfSteps;   // walked since the last exploration turn

        // Adds one step's cost to the clock. True if at least one turn passed.
        private bool AdvanceExplorationClock(int halfSteps)
        {
            _explorationHalfSteps += halfSteps;
            int perTurn = Mathf.Max(1, Mathf.RoundToInt(_explorationActionsPerTurn * ActionPoints.HalfPerAction));

            bool ticked = false;
            while (_explorationHalfSteps >= perTurn)
            {
                _explorationHalfSteps -= perTurn;
                TickExplorationTurn();
                ticked = true;
            }
            return ticked;
        }

        // One full turn for everyone, start and end together: cooldowns,
        // start-of-turn statuses (DoT/HoT, stack decay, Doom), end-of-turn
        // durations, armor passive regen, and timed/round-tick summons.
        //
        // Deliberately NOT included: the end-of-turn damage aura passive
        // (it would hurt idle enemies without waking them up) and, unless
        // the toggle is on, Spirit MP regen.
        // Counts a unit's potion effect down by a round, and says so when it wears off.
        private void TickPotionEffect(CombatUnit unit)
        {
            if (unit.ActivePotion == null) return;
            string name = unit.ActivePotion.Name;
            if (unit.TickPotionEffect()) Debug.Log($"{unit.DisplayName}'s {name} wears off.");
        }

        private void TickExplorationTurn()
        {
            Debug.Log("Exploring — a turn passes.");

            foreach (var unit in _unitViews.Keys.Where(u => u.IsAlive).ToList())
            {
                if (!unit.IsAlive) continue;   // an earlier unit's tick may have killed it

                // Heroes are mid-phase while exploring (IsOwnersTurn = true), which is
                // what makes a buff they cast skip its first countdown. Running a full
                // start+end turn here would clear that, so put it back afterwards.
                bool wasOwnersTurn = unit.Status.IsOwnersTurn;

                unit.TickCooldowns();
                TickPotionEffect(unit);
                if (_regenMpWhileExploring)
                {
                    int regenMp = unit.RegenMp();
                    if (regenMp > 0) Debug.Log($"{unit.DisplayName} recovers {regenMp} MP.");
                }

                var startTick = unit.Status.OnTurnStart();
                foreach (var line in startTick.Log) Debug.Log(line);

                if (unit.IsAlive)
                {
                    var endTick = unit.Status.OnTurnEnd();
                    foreach (var line in endTick.Log) Debug.Log(line);
                }

                unit.Status.RestoreOwnersTurn(wasOwnersTurn);

                if (unit.IsAlive)
                {
                    unit.ReceiveHeal(unit.Stats.PassiveHPRegen);
                    unit.RestoreMp(unit.Stats.PassiveMpRegen);
                    ApplyEndOfTurnAuraHeal(unit);
                }

                _unitViews[unit].Refresh();
                if (!unit.IsAlive) HandleDeath(unit);
            }

            TickBattlefieldObjects();   // summon durations and round-tick totems/auras
        }

        // Idle enemies that can see a hero notice them (and the pack wakes up).
        // True once a fight is on.
        private bool AlertNoticingEnemies()
        {
            foreach (var enemy in _unitViews.Keys.Where(u => u.IsAlive && u.Faction == Faction.Enemy && !u.IsAlerted).ToList())
            {
                var nearest = FindNearestPlayer(enemy);
                if (nearest == null || !enemy.CanSense(nearest.Position, _sightMap)) continue;
                AlertUnit(enemy);
                Debug.Log($"{enemy.DisplayName} spots {nearest.DisplayName}!");
                RecordSighting(enemy, nearest);
            }
            return IsInCombat();
        }

        // Where everyone alive stands (or is about to stand), except `exclude`.
        private List<GridPosition> PositionsExcept(CombatUnit exclude, Dictionary<CombatUnit, GridPosition> planned)
            => _unitViews.Keys
                .Where(u => u.IsAlive && u != exclude)
                .Select(u => planned.TryGetValue(u, out var next) ? next : u.Position)
                .ToList();

        private IEnumerator WalkPath(CombatUnit unit, List<GridPosition> path)
        {
            _movesInProgress++;
            try
            {
                // Clear the blue move-range overlay as soon as the walk starts.
                _gridView.SetHighlights(Enumerable.Empty<GridPosition>(), Enumerable.Empty<GridPosition>());

                // Once per move action (not per tile): Bleed damage, Momentum arming.
                var moveTick = unit.Status.OnMoved();
                foreach (var line in moveTick.Log) Debug.Log(line);
                if (moveTick.OwnerDied)
                {
                    _unitViews[unit].Refresh();
                    HandleDeath(unit);
                    yield break;
                }

                foreach (var ended in _battlefieldObjects.RemoveOwnedByMovement(unit))
                    Debug.Log($"{unit.DisplayName}'s {ended.Name} fades as they move.");

                var view = _unitViews[unit];
                var destination = path.Count > 0 ? path[path.Count - 1] : unit.Position;
                foreach (var tile in path)
                {
                    view.StepTo(tile);
                    while (view.IsMoving) yield return null;   // glyph arrives first...

                    var stepFrom = unit.Position;
                    unit.Position = tile;                      // ...then the game state catches up
                    if (unit.Faction == Faction.Player)        // heroes pay for each step actually taken
                        unit.Actions.Spend(GridSteps.StepCost(stepFrom, tile));
                    view.Refresh();
                    ResolveBattlefieldEntry(unit, tile);       // traps on THIS tile + fog refresh

                    if (!unit.IsAlive) yield break;
                    if (!unit.Status.CanMove)                  // a trap rooted/stunned them
                    {
                        if (!tile.Equals(destination))
                            Debug.Log($"{unit.DisplayName} is stopped in their tracks.");
                        break;
                    }
                }
            }
            finally { _movesInProgress--; }
        }

        // Fires any Trap/hazard sitting on the tile just entered. Called
        // from every path that changes a unit's position: MoveUnit, and
        // the push/pull/swap resolution below.
        private void ResolveBattlefieldEntry(CombatUnit unit, GridPosition position)
        {
            // A following aura goes wherever its owner goes.
            _battlefieldObjects.MoveFollowers(unit);

            // Stepping onto a closed door opens it for good. The fog refresh
            // at the bottom of this method then reveals the far side.
            if (_map.TryOpenDoor(position))
            {
                _gridView.SetDoorOpen(position, true);
                Debug.Log("A door swings open.");
            }

            foreach (var obj in _battlefieldObjects.TriggerOnEntry(unit, position))
            {
                Debug.Log($"{unit.DisplayName} triggers {obj.Name}!");
                foreach (var app in obj.Statuses)
                {
                    var result = unit.Status.Apply(app, obj.OwnerUnit, _rng);
                    if (result.Succeeded)
                        Debug.Log($"{unit.DisplayName} is affected by {obj.Name} ({app.Id}).");
                }
                _unitViews[unit].Refresh();
                if (!unit.IsAlive) { HandleDeath(unit); break; }
            }
            RefreshFogOfWar();
        }

        // ---------------- Exit / descending ----------------

        private bool CanDescend()
        {
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return false;
            if (_partyMembers == null) return false;

            var living = _partyMembers.Where(u => u.IsAlive).ToList();
            if (living.Count == 0) return false;

            bool OnExit(CombatUnit u) => _map.GetTile(u.Position) == TileType.Exit;
            bool reached = _requireAllHeroesOnExit ? living.All(OnExit) : living.Any(OnExit);
            if (!reached) return false;

            if (_requireClearedFloor
                && _unitViews.Keys.Any(u => u.Faction == Faction.Enemy && u.IsAlive))
                return false;

            return true;
        }

        // Called at the start of every player turn. Moving ends a turn, so
        // that's the only moment the answer can change for the player.
        private void RefreshDescendAvailability()
        {
            if (_descendButton == null) return;
            bool playerTurn = _battle != null && _battle.CurrentUnit != null
                && _battle.CurrentUnit.Faction == Faction.Player;
            _descendButton.SetActive(playerTurn && CanDescend());
        }

        // Hooked to the Descend button's OnClick. Reloads the scene (wiping
        // every tile/unit view/fog layer in one go) with the party and
        // inventory parked in RunState.
        public void Descend()
        {
            if (_endTurnPending || AnyUnitMoving()) return;
            if (!CanDescend()) return;

            AwardFloorGems();
            RunState.CarryToNextFloor(_currentFloor + 1, _partyMembers.Where(u => u.IsAlive), _inventory);
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        private void OnAbilitySelected(int index)
        {
            if (_endTurnPending) return;

            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            var unit = _battle.CurrentUnit;
            if (unit.Faction != Faction.Player) return;
            if (index < 0 || index >= unit.WeaponAbilities.Count) return;

            var ability = unit.WeaponAbilities[index];
            if (unit.IsOnCooldown(ability))
            {
                Debug.Log($"{ability.Name} is on cooldown ({unit.GetRemainingCooldown(ability)} turn(s) left).");
                return;
            }

            if (SilenceRules.IsBlocked(unit, ability, AbilitySource.Weapon))
            {
                Debug.Log($"{unit.DisplayName} is silenced and can't use {ability.Name}.");
                return;
            }

            if (!unit.CanAfford(ability))
            {
                Debug.Log($"{unit.DisplayName} doesn't have enough MP for {ability.Name} ({ability.MpCost} needed, {unit.CurrentMp} left).");
                return;
            }

            if (!unit.Actions.CanSpendActions(ability.ActionCost))
            {
                Debug.Log($"{unit.DisplayName} needs {ability.ActionCost} action(s) for {ability.Name} but has {ActionPoints.Format(unit.Actions.Remaining)}.");
                return;
            }

            SetMode(ActionMode.Ability, index);
        }

        // Equipping/using costs the current unit's turn action, same as
        // moving or attacking — so these only act during a player's own
        // turn, and only a successful change ends it. A failed attempt
        // (stat requirement not met) costs nothing and leaves the panel
        // open.
        private void OnWeaponEquipRequested(IWeapon weapon, int targetIndex)
        {
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            var unit = ResolveEquipTarget(targetIndex);
            if (unit == null) return;
            if (!CanPayInCombat(EquipCostActions)) return;

            // Where it goes: off-hand gear to the off hand, two-handers to the
            // main hand (clearing the off hand), one-handers fill an empty hand
            // first and otherwise replace the main hand.
            HandSlot slot;
            if (weapon.Hands == HandUse.OffHand) slot = HandSlot.Off;
            else if (weapon.Hands == HandUse.TwoHanded || unit.MainHand == null) slot = HandSlot.Main;
            else if (unit.OffHand == null && unit.MainHand.Hands != HandUse.TwoHanded) slot = HandSlot.Off;
            else slot = HandSlot.Main;

            bool clearOff = weapon.Hands == HandUse.TwoHanded;
            if (!unit.CanEquipTo(weapon, slot, out var why, clearOff))
            {
                Debug.Log($"{unit.DisplayName} cannot equip {weapon.Name} — {why}");
                return;
            }

            var displaced = new List<IWeapon>();
            if (clearOff)
            {
                var off = unit.Unequip(HandSlot.Off);
                if (off != null) displaced.Add(off);
            }
            unit.TryEquip(weapon, slot, out var previous);
            if (previous != null) displaced.Add(previous);

            _inventory.RemoveWeapon(weapon);
            foreach (var item in displaced) _inventory.AddWeapon(item);
            Debug.Log($"{unit.DisplayName} equips {weapon.Name}" +
                (displaced.Count > 0 ? $" (stowed {string.Join(", ", displaced.Select(w => w.Name))})" : ""));

            ResolveEquipCost();
        }

        private void OnArmorEquipRequested(IArmor armor, int targetIndex)
        {
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            var unit = ResolveEquipTarget(targetIndex);
            if (unit == null) return;
            if (!CanPayInCombat(EquipCostActions)) return;

            if (!unit.Stats.TryEquipArmor(armor, out var previous))
            {
                Debug.Log($"{unit.DisplayName} cannot equip {armor.Name} — stat requirement not met");
                return;
            }

            _inventory.RemoveArmor(armor);
            unit.ClampVitals();
            if (previous != null) _inventory.AddArmor(previous);
            Debug.Log($"{unit.DisplayName} equips {armor.Name}" + (previous != null ? $" (was {previous.Name})" : ""));

            ResolveEquipCost();
        }

        // True while a walk, attack or the enemy turn is still playing out.
        private bool IsHeroBusy() => _endTurnPending || _movesInProgress > 0 || AnyUnitMoving();

        // Potions resolve immediately (self/ally heal, no grid target
        // needed) — same turn-cost rule as equipping.
        // Potions always act on whoever's turn it currently is — there's
        // no target switcher involved, and the item comes out of their
        // own belt, not the shared party stash. Same turn-cost rule as
        // equipping: free out of combat, costs the turn once alerted.
        private void OnPotionUseRequested(IPotion potion)
        {
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            if (IsHeroBusy()) return;   // the belt HUD stays on screen during a walk or attack
            var unit = _battle.CurrentUnit;
            if (unit.Faction != Faction.Player) return;

            if (!potion.CanUse(unit.Stats.Current))
            {
                Debug.Log($"{unit.DisplayName} cannot use {potion.Name} — stat requirement not met");
                return;
            }
            if (potion.Ability != null && unit.IsOnCooldown(potion.Ability))
            {
                Debug.Log($"{potion.Name} cannot be used yet — {potion.Ability.Name} is on cooldown ({unit.GetRemainingCooldown(potion.Ability)} turn(s) left).");
                return;
            }
            int potionCost = potion.Ability != null ? potion.Ability.ActionCost : EquipCostActions;
            if (!CanPayInCombat(potionCost)) return;
            if (!unit.Belt.TryConsume(potion))
            {
                Debug.Log($"{unit.DisplayName}'s belt doesn't have {potion.Name}.");
                return;
            }

            ApplyPotionEffect(unit, potion);
            ResolveEquipCost(potionCost);
        }

        // Heal/Buff are the meaningful cases for a self-used potion;
        // Damage is accepted (nothing stops authoring it) but doesn't
        // make sense here, so it's just logged and skipped.
        private void ApplyPotionEffect(CombatUnit unit, IPotion potion)
        {
            var ability = potion.Ability;
            if (ability == null) return;

            // Only one lasting potion effect at a time: a new one replaces the old one.
            // Instant potions (heal/cleanse only) skip all of this and never replace anything.
            bool lasting = CombatUnit.HasLastingEffect(potion);
            if (lasting && unit.ActivePotion != null)
            {
                Debug.Log($"{potion.Name} replaces {unit.ActivePotion.Name} on {unit.DisplayName}.");
                unit.EndPotionEffect();
            }

            unit.TriggerCooldown(ability);

            switch (ability.EffectKind)
            {
                case EffectKind.Heal:
                    unit.ReceiveHeal(HealAmount(unit, ability));
                    unit.RestoreMp(ability.HealMp);
                    break;
                case EffectKind.Buff:
                    unit.Stats.AddBonus(ability.Bonus);
                    break;
                case EffectKind.Status:
                    break;
                case EffectKind.Cleanse:
                    int removed = unit.Status.Cleanse(ability.Cleanses);
                    _unitViews[unit].Refresh();
                    Debug.Log($"{unit.DisplayName} uses {ability.Name} on {unit.DisplayName}, removing {removed} status effect(s).");
                    break;
                default:
                    Debug.LogWarning($"{potion.Name}'s ability is {ability.EffectKind}-kind, which isn't meaningful for a self-used potion — nothing happened.");
                    break;
            }
            ApplyAbilityStatuses(unit, unit, ability);
            if (lasting) unit.StartPotionEffect(potion);
            _unitViews[unit].Refresh();
            Debug.Log($"{unit.DisplayName} uses {potion.Name}.");
        }

        // Scrolls are different: reading one aims its ability at the
        // grid just like a weapon ability, rather than resolving right
        // away. The scroll is only actually consumed once a valid
        // target tile is clicked (see HandleAbilityClick) — cancelling
        // via Move/right-click/Escape leaves it in the inventory.
        private void OnScrollUseRequested(IScroll scroll)
        {
            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            if (IsHeroBusy()) return;
            var unit = _battle.CurrentUnit;
            if (unit.Faction != Faction.Player) return;
            if (scroll.Ability == null) return;
            if (!scroll.CanUse(unit.Stats.Current))
            {
                Debug.Log($"{unit.DisplayName} cannot read {scroll.Name} — stat requirement not met");
                return;
            }
            if (unit.IsOnCooldown(scroll.Ability))
            {
                Debug.Log($"{scroll.Name} cannot be read yet — {scroll.Ability.Name} is on cooldown ({unit.GetRemainingCooldown(scroll.Ability)} turn(s) left).");
                return;
            }
            if (SilenceRules.IsBlocked(unit, scroll.Ability, AbilitySource.Scroll))
            {
                Debug.Log($"{unit.DisplayName} is silenced and can't read {scroll.Name}.");
                return;
            }
            if (!unit.CanAfford(scroll.Ability))
            {
                Debug.Log($"{unit.DisplayName} doesn't have enough MP to read {scroll.Name} ({scroll.Ability.MpCost} needed, {unit.CurrentMp} left).");
                return;
            }

            if (!unit.Actions.CanSpendActions(scroll.Ability.ActionCost))
            {
                Debug.Log($"{unit.DisplayName} needs {scroll.Ability.ActionCost} action(s) to read {scroll.Name} but has {ActionPoints.Format(unit.Actions.Remaining)}.");
                return;
            }

            _pendingScroll = scroll;
            _inventoryPanel.Hide();
            SetMode(ActionMode.Scroll);
        }

        // The switcher only ever offers an index within the party list,
        // and locks to the current unit's index once in combat — so a
        // mis-wired scene (e.g. wrong party size) fails safe instead of
        // throwing. Also refuses a fallen member — nothing should be
        // equippable/usable on (or by) someone who's already dead.
        private CombatUnit ResolveEquipTarget(int partyIndex)
        {
            if (_partyMembers == null || partyIndex < 0 || partyIndex >= _partyMembers.Count) return null;
            var unit = _partyMembers[partyIndex];
            return unit.IsAlive ? unit : null;
        }

        // Out of combat, equipping/using is free — the panel stays open
        // so gear can be mixed and matched without reopening it each
        // time. Once any enemy is alerted, it costs the current hero an
        // action like any other, and the panel closes.
        private void ResolveEquipCost(int actions = EquipCostActions)
        {
            if (IsInCombat())
            {
                _inventoryPanel.Hide();
                PayInCombat(actions);
                AfterHeroAction();
            }
            else
            {
                _inventoryPanel.Refresh();
                RefreshActionBar(_battle.CurrentUnit);
            }
        }

        private void RefreshActionBar(CombatUnit unit)
        {
            if (unit == null || unit.Faction != Faction.Player) return;

            ShowAbilityBar(unit);
            SetMode(ActionMode.Move);
            UpdatePhaseLabels();
        }

        private bool IsInCombat() => _unitViews.Keys.Any(u => u.Faction == Faction.Enemy && u.IsAlive && u.IsAlerted);

        private const int TurnTrackerMinEntries = 5;
        private static bool IsTrackable(CombatUnit u) =>
            u.IsAlive && (u.Faction == Faction.Player || u.IsAlerted);

        // Valid target tiles for the given ability: a single-target
        // ability can only be clicked on a living, LINE-OF-SIGHT-visible
        // enemy within Range; an AoE ability (Blast/Line/Cone) can be
        // aimed at ANY in-bounds tile within Range, occupied or not,
        // since the impact point — not an occupant — is what matters.
        // (AoE targeting doesn't LOS-gate the impact tile itself yet —
        // worth revisiting if you want walls to block area spells too.)
        private List<GridPosition> GetValidAbilityTargetTiles(CombatUnit unit, IAbility ability)
        {
            if (ability == null) return new List<GridPosition>();

            if (ability.EffectKind == EffectKind.Summon)
                return GetSummonTargetTiles(unit, ability);

            // Range 0 = Self: the caster's own tile is the only thing to aim at.
            if (AbilityTargeting.IsSelfCast(ability))
                return new List<GridPosition> { unit.Position };

            if (IsChain(ability)) return GetChainTargetTiles(unit, ability);
            if (ability.AreaShape == AttackShape.Single) return GetSingleTargetTiles(unit, ability);

            return GridRange.Within(unit.Position, RangeOf(unit,ability))
                .Where(InBounds)
                .ToList();
        }

        private static int RangeOf(CombatUnit unit, IAbility ability)
        {
            if (ability == null) return 1;
            int r = ability.Range;
            if (r >= 2) r += unit.Stats.PassiveRange;   // melee untouched
            return r;
        }

        // A Summon lands on an empty, walkable tile within Range
        // (LOS-gated, same as everything else) — the ANCHOR tile only;
        // the footprint then extends from there via the normal
        // AreaOfEffect geometry (Single for a totem/trap, Line for a
        // wall, Blast/Ring/Cross for a cloud), exactly like a Damage
        // ability's footprint already works.
        private List<GridPosition> GetSummonTargetTiles(CombatUnit unit, IAbility ability)
            => ability.SummonFollowsOwner
                ? new List<GridPosition> { unit.Position }   // a following aura always goes on the caster
                : SummonCandidateTiles(unit, unit.Position, ability);

        // Every tile a non-following summon could be placed on from `from`:
        // empty, walkable, in range, in line of sight, and not a tile some
        // enemy is already about to walk onto.
        private List<GridPosition> SummonCandidateTiles(CombatUnit caster, GridPosition from, IAbility ability)
            => GridRange.Within(from, RangeOf(caster, ability))
                .Where(pos => InBounds(pos) && _movementMap.IsWalkable(pos) && FindLivingUnitAt(pos) == null
                    && !_swarmReserved.ContainsValue(pos)
                    && LineOfSight.HasClearPath(from, pos, _sightMap))
                .ToList();

        // Damage targets enemies; Heal/Buff target allies (the caster's
        // own tile included, so a single-target heal can be cast on
        // yourself).
        private List<GridPosition> GetSingleTargetTiles(CombatUnit unit, IAbility ability)
        {
            bool targetAllies = AbilityTargeting.TargetsAllies(ability);
            var tiles = _unitViews.Keys
                .Where(u => u.IsAlive
                    && (targetAllies ? u.Faction == unit.Faction : u.Faction != unit.Faction)
                    && AbilityTargeting.Affects(ability, u.Faction == unit.Faction)
                    && u.Position.IsWithinRange(unit.Position, RangeOf(unit, ability))
                    && LineOfSight.HasClearPath(unit.Position, u.Position, _sightMap))
                .Select(u => u.Position)
                .ToList();

            // A destructible BattlefieldObject (a totem) is also a legal
            // Damage-ability target — checked here so it shows up as a
            // clickable/highlighted tile alongside living units.
            if (ability.EffectKind == EffectKind.Damage)
                tiles.AddRange(_battlefieldObjects.Active
                    .Where(o => o.MaxHp.HasValue
                        && o.Tiles.Any(t => unit.Position.IsWithinRange(t, RangeOf(unit, ability))
                            && LineOfSight.HasClearPath(unit.Position, t, _sightMap)))
                    .SelectMany(o => o.Tiles));

            // Taunted: if the taunter is a legal target right now, they're the ONLY one.
            // (Out of range/LOS -> no restriction. Area abilities are never restricted.)
            if (!targetAllies)
            {
                var forced = TauntRules.GetForcedTarget(unit);
                if (forced != null && tiles.Contains(forced.Position))
                    return new List<GridPosition> { forced.Position };
            }

            return tiles;
        }

        private bool InBounds(GridPosition pos) => pos.X >= 0 && pos.X < _map.Width && pos.Y >= 0 && pos.Y < _map.Height;

        private void RefreshTurnHighlight()
        {
            foreach (var pair in _unitViews)
                pair.Value.SetHighlighted(pair.Key == _battle.CurrentUnit);
        }

        private List<GridPosition> OccupiedTilesExcluding(CombatUnit exclude)
        {
            return _unitViews.Keys
                .Where(u => u.IsAlive && u != exclude)
                .Select(u => _swarmReserved.TryGetValue(u, out var dest) ? dest : u.Position)
                .ToList();
        }

        // A drag-and-drop from the inventory panel. amount is how many to move
        // (int.MaxValue means "the whole stack" — TryMove clamps it). Shuffling
        // the stash (or one belt's order) is always free. Anything that changes
        // what a unit wears or carries follows the normal equip rule: free out
        // of combat, costs the turn once an enemy is alerted — and in combat
        // only the acting unit's own gear/belt can be touched.
        private void OnInventoryMoveRequested(SlotRef from, SlotRef to, int amount)
        {
            if (_endTurnPending) return;

            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            var current = _battle.CurrentUnit;
            if (current.Faction != Faction.Player) return;

            if (IsInCombat())
            {
                // The belt is what you carry into a fight; it can't be reloaded mid-combat.
                if (from.Zone == SlotZone.Belt || to.Zone == SlotZone.Belt)
                {
                    Debug.Log("Belts can't be changed during combat.");
                    _inventoryPanel.Refresh();
                    return;
                }

                int currentIndex = _partyMembers.IndexOf(current);
                if ((from.BelongsToUnit && from.Owner != currentIndex)
                    || (to.BelongsToUnit && to.Owner != currentIndex))
                {
                    Debug.Log("Only the acting unit's gear can be changed during combat.");
                    _inventoryPanel.Refresh();
                    return;
                }
            }

            var outcome = InventoryTransfer.TryMove(_inventory, _partyMembers, from, to, amount, out var reason);
            if (outcome == MoveOutcome.Rejected)
            {
                if (reason != null) Debug.Log(reason);
                _inventoryPanel.Refresh();
                return;
            }

            if (outcome == MoveOutcome.LoadoutChanged) ResolveEquipCost();
            else _inventoryPanel.Refresh();
        }

        private void Update()
        {
            if (GamePause.IsPaused) return;   // pause menu is open: no clicks or hotkeys reach the grid
            if (_endTurnPending) return;

            if (_battle == null || _battle.Outcome != BattleOutcome.InProgress) return;
            if (_battle.CurrentUnit.Faction != Faction.Player) return;

            if (!HandleInspectInput()) HandleCancelInput();
            HandleChainConfirmInput();
            HandleHeroCycleInput();
            HandleHoverPreview();

            if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame) return;

            if (UnityEngine.EventSystems.EventSystem.current != null &&
                UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject())
                return; // click was on a UI element (e.g. an ability button), not the grid

            var clicked = ScreenPointToGridPosition(Mouse.current.position.ReadValue());
            if (clicked != null)
                HandlePlayerClick(clicked.Value);
        }

        // ---- Right-click inspect ----------------------------------------
        // Right-click an enemy you can currently see to pin a tooltip with
        // its name, role, health and gear. Any click or Escape dismisses it.
        private bool _inspecting;

        // True when this frame's right-click was used to inspect an enemy
        // (so it shouldn't also cancel the current aiming mode).
        private bool HandleInspectInput()
        {
            if (Mouse.current == null) return false;
            bool right = Mouse.current.rightButton.wasPressedThisFrame;
            bool dismiss = Mouse.current.leftButton.wasPressedThisFrame
                || (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame);

            if (right)
            {
                var overUi = UnityEngine.EventSystems.EventSystem.current != null
                    && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();

                // A status icon under the cursor wins over the unit behind it.
                if (!overUi && TryInspectStatusAt(Mouse.current.position.ReadValue()))
                {
                    _inspecting = true;
                    return true;
                }

                var tile = overUi ? null : ScreenPointToGridPosition(Mouse.current.position.ReadValue());
                var enemy = tile.HasValue ? FindLivingUnitAt(tile.Value) : null;
                if (enemy != null && enemy.Faction == Faction.Enemy && _fog.IsCurrentlyVisible(enemy.Position)
                    && TooltipView.Instance != null)
                {
                    TooltipView.Instance.Show(DescribeEnemy(enemy), true);
                    _inspecting = true;
                    return true;
                }
            }

            if ((right || dismiss) && _inspecting)
            {
                _inspecting = false;
                if (TooltipView.Instance != null) TooltipView.Instance.Hide();
                if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                    PauseMenuView.MarkEscapeHandled();   // Escape just closed the tooltip, so don't also open the pause menu
            }
            return false;
        }

        // Pins a tooltip for the status icon under the cursor, on any
        // unit whose icons are currently showing. False if there isn't one.
        private bool TryInspectStatusAt(Vector2 screenPoint)
        {
            if (TooltipView.Instance == null) return false;
            foreach (var bar in _healthBars.Values)
            {
                if (bar == null || !bar.TryGetStatusAt(screenPoint, out var unit, out var id)) continue;
                var status = unit.Status.Get(id);
                if (status == null) continue;
                TooltipView.Instance.Show(StatusDescriber.Describe(unit, status), true);
                return true;
            }
            return false;
        }

        private string DescribeEnemy(CombatUnit enemy)
        {
            var sb = new System.Text.StringBuilder();
            _enemyKits.TryGetValue(enemy, out var kit);
            sb.Append("<b>").Append(enemy.DisplayName).Append("</b>");
            if (kit != null) sb.Append(" (").Append(kit.Role).Append(')');
            sb.Append("\nHP ").Append(enemy.CurrentHp).Append('/').Append(enemy.Stats.MaxHp);
            if (enemy.Stats.MaxMp > 0) sb.Append("   MP ").Append(enemy.CurrentMp).Append('/').Append(enemy.Stats.MaxMp);

            sb.Append("\nActions per turn: ").Append(enemy.Actions.BaseActionsPerPhase);

            sb.Append("\n\nMain hand: ").Append(enemy.MainHand != null ? enemy.MainHand.Name : "none");
            sb.Append("\nOff hand: ").Append(enemy.OffHand != null ? enemy.OffHand.Name : "none");
            sb.Append("\nArmor: ").Append(enemy.Stats.EquippedArmor != null ? enemy.Stats.EquippedArmor.Name : "none");

            if (enemy.WeaponAbilities.Count > 0)
            {
                sb.Append("\n\nAbilities:");
                foreach (var ability in enemy.WeaponAbilities)
                {
                    sb.Append("\n- ").Append(ability.Name).Append(" (")
                      .Append(ability.ActionCost).Append(ability.ActionCost == 1 ? " action" : " actions")
                      .Append(AbilityTargeting.IsSelfCast(ability) ? ", self)" : ", range " + ability.Range + ")");
                }
            }
            return sb.ToString();
        }

        // Tab switches to the next hero who still has actions.
        private void HandleHeroCycleInput()
        {
            if (Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame)
                SelectNextHero();
        }

        // Right-click or Escape backs out of Ability/Scroll aim to Move,
        // without ending the turn or consuming anything. No-op in Move
        // mode already.
        private void HandleCancelInput()
        {
            bool rightClick = Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
            bool escape = Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
            if (!rightClick && !escape) return;

            // Mid-chain, this undoes the last pick instead of leaving aim mode.
            if (_chainPicks.Count > 0)
            {
                if (escape) PauseMenuView.MarkEscapeHandled();
                _chainPicks.RemoveAt(_chainPicks.Count - 1);
                RefreshAimHighlights(_battle.CurrentUnit, GetAimedAbility());
                return;
            }

            // Escape that backs out of something is used up; Escape with nothing to back out of opens the pause menu.
            if (_mode == ActionMode.Move)
            {
                if (escape && _pendingMoveTile.HasValue) PauseMenuView.MarkEscapeHandled();
                ClearPathPreview();
                return;
            }
            if (escape) PauseMenuView.MarkEscapeHandled();
            _pendingScroll = null;
            SetMode(ActionMode.Move);
        }

        // Live AoE footprint preview: only relevant while aiming an
        // area-shaped ability at a currently-valid tile.
        private void HandleHoverPreview()
        {
            IAbility ability = _mode switch
            {
                ActionMode.Ability => GetSelectedWeaponAbility(_battle.CurrentUnit),
                ActionMode.Scroll => _pendingScroll?.Ability,
                _ => null
            };

            // Chain: show the picks so far, plus the hovered tile if it could be next.
            if (IsChain(ability) && Mouse.current != null)
            {
                var path = new List<GridPosition>(_chainPicks);
                var under = ScreenPointToGridPosition(Mouse.current.position.ReadValue());
                if (under != null && GetChainTargetTiles(_battle.CurrentUnit, ability).Contains(under.Value))
                    path.Add(under.Value);
                _gridView.SetPreviewOverlay(path);
                return;
            }

            if (ability == null || ability.AreaShape == AttackShape.Single || Mouse.current == null)
            {
                _gridView.ClearPreviewOverlay();
                return;
            }

            var hovered = ScreenPointToGridPosition(Mouse.current.position.ReadValue());
            if (hovered == null || !GetValidAbilityTargetTiles(_battle.CurrentUnit, ability).Contains(hovered.Value))
            {
                _gridView.ClearPreviewOverlay();
                return;
            }

            var affected = AreaOfEffect.GetAffectedTiles(
                _battle.CurrentUnit.Position, hovered.Value, ability.AreaShape, ability.AreaRadius);
            _gridView.SetPreviewOverlay(affected);
        }

        private GridPosition? ScreenPointToGridPosition(Vector2 screenPoint)
        {
            var worldPoint = Camera.main.ScreenToWorldPoint(screenPoint);
            foreach (var hit in Physics2D.OverlapPointAll(worldPoint))
            {
                var tile = hit.GetComponent<TileView>();
                if (tile != null) return tile.Position;
            }
            return null;
        }

        private void HandlePlayerClick(GridPosition target)
        {
            var acting = _battle.CurrentUnit;

            switch (_mode)
            {
                case ActionMode.Move:
                    HandleMoveClick(acting, target);
                    break;
                case ActionMode.Ability:
                    HandleAbilityClick(acting, GetSelectedWeaponAbility(acting), target, isScroll: false);
                    break;
                case ActionMode.Scroll:
                    HandleAbilityClick(acting, _pendingScroll?.Ability, target, isScroll: true);
                    break;
            }
        }

        private void HandleMoveClick(CombatUnit acting, GridPosition target)
        {
            if (!acting.Status.CanMove)
            {
                if (target.Equals(acting.Position))
                {
                    Debug.Log($"{acting.DisplayName} is rooted and holds position.");
                    acting.Actions.MarkDone();
                    AfterHeroAction();
                }
                return;
            }

            // Doors: click a closed one beside you to open it (Shift+click an open one to close it).
            // Clicking a closed door from afar walks you to the tile in front of it.
            if (_map.IsDoor(target))
            {
                bool open = _map.IsDoorOpen(target);
                bool shift = Keyboard.current != null && Keyboard.current.shiftKey.isPressed;
                bool beside = IsOrthogonallyAdjacent(acting.Position, target);
                if (!open && beside) { ToggleDoor(acting, target, true); return; }
                if (open && shift && beside) { ToggleDoor(acting, target, false); return; }
                if (!open)
                {
                    var stand = NearestReachableNeighbor(acting, target);
                    if (!stand.HasValue) { ClearPathPreview(); return; }
                    target = stand.Value;   // carry on as an ordinary move click
                }
            }

            var occupant = FindLivingUnitAt(target);
            if (occupant != null && occupant != acting && occupant.Faction == Faction.Player)
            {
                SelectHero(occupant);   // clicking another hero makes them the acting hero
                return;
            }
            if (occupant != null || !_reachableTiles.Contains(target))
            {
                ClearPathPreview();   // clicked somewhere invalid: drop the preview
                return;
            }

            if (_pendingMoveTile.HasValue && _pendingMoveTile.Value.Equals(target))
            {
                ClearPathPreview();   // second click on the same tile: go
                if (IsInCombat()) MoveUnit(acting, target);
                else StartCoroutine(ExplorationWalk(acting, target));   // the party follows, roamers step along
                AfterHeroAction();
                return;
            }

            ShowPathPreview(acting, target);   // first click (or a new tile): preview
        }

        private static bool IsOrthogonallyAdjacent(GridPosition a, GridPosition b)
            => System.Math.Abs(a.X - b.X) + System.Math.Abs(a.Y - b.Y) == 1;

        // The reachable tile directly in front of a door that is closest to `unit`.
        private GridPosition? NearestReachableNeighbor(CombatUnit unit, GridPosition door)
        {
            var offsets = new[] { new GridPosition(1, 0), new GridPosition(-1, 0), new GridPosition(0, 1), new GridPosition(0, -1) };
            return offsets
                .Select(o => new GridPosition(door.X + o.X, door.Y + o.Y))
                .Where(t => _reachableTiles.Contains(t) && FindLivingUnitAt(t) == null)
                .OrderBy(t => t.ManhattanDistance(unit.Position))
                .Select(t => (GridPosition?)t)
                .FirstOrDefault();
        }

        // A hero opens or closes the door beside them. Free while exploring,
        // 1 action in combat. A door can only be closed with nobody in the doorway.
        private void ToggleDoor(CombatUnit hero, GridPosition door, bool open)
        {
            if (!open && FindLivingUnitAt(door) != null)
            {
                Debug.Log("Something is standing in the doorway.");
                return;
            }
            if (!CanPayInCombat(1)) return;

            if (open ? !_map.TryOpenDoor(door) : !_map.TryCloseDoor(door)) return;
            PayInCombat(1);
            _gridView.SetDoorOpen(door, open);
            Debug.Log($"{hero.DisplayName} {(open ? "opens" : "closes")} the door.");

            ClearPathPreview();
            RefreshFogOfWar();                       // the far side lights up (or goes dark)
            if (!IsInCombat()) AlertNoticingEnemies();   // someone on the other side may have seen us
            AfterHeroAction();
        }

        // An enemy's queued "open the door in front of me", played out after the moves.
        private IEnumerator EnemyOpenDoor(CombatUnit enemy, GridPosition door)
        {
            if (!enemy.IsAlive || !IsOrthogonallyAdjacent(enemy.Position, door)) yield break;
            if (!_map.TryOpenDoor(door)) yield break;
            _gridView.SetDoorOpen(door, true);
            Debug.Log($"{enemy.DisplayName} opens a door.");
            RefreshFogOfWar();
            yield return new WaitForSeconds(GameSettings.CombatSeconds(0.2f));
        }

        private void ShowPathPreview(CombatUnit unit, GridPosition target)
        {
            ClearPathPreview();
            _pendingMoveTile = target;
            if (_pathDotPrefab == null) return;

            var path = PathFinder.FindPath(unit.Position, target, _movementMap,
                IsInCombat() ? OccupiedTilesExcluding(unit) : ExplorationBlockers());
            foreach (var tile in path)
            {
                var dot = Instantiate(_pathDotPrefab, transform);
                dot.transform.position = GridToWorld.ToWorldPosition(tile);
                _pathDots.Add(dot);
            }
        }

        private void ClearPathPreview()
        {
            foreach (var dot in _pathDots) Destroy(dot);
            _pathDots.Clear();
            _pendingMoveTile = null;
        }

        private void HandleAbilityClick(CombatUnit acting, IAbility ability, GridPosition target, bool isScroll)
        {
            if (ability == null) return;
            if (IsChain(ability)) { HandleChainClick(acting, ability, target, isScroll); return; }
            if (!GetValidAbilityTargetTiles(acting, ability).Contains(target)) return;

            // Lock the aiming UI, spend the scroll and the actions, then play the
            // attack out; what happens next waits for the sequence the same way it waits for a walk.
            _gridView.ClearHighlights();
            _gridView.ClearPreviewOverlay();
            if (isScroll) acting.Belt.TryConsume(_pendingScroll);
            _pendingScroll = null;

            if (IsInCombat()) acting.Actions.SpendActions(ability.ActionCost);   // free while exploring
            StartCoroutine(TrackedAction(PerformAbility(acting, ability, target)));
            AfterHeroAction();
        }

        // ---- Chain aiming -------------------------------------------------
        // One click per jump. Fires on its own at the limit or when there's
        // nowhere left to jump; clicking the last pick again (or Enter/Space)
        // fires early.
        private void HandleChainClick(CombatUnit acting, IAbility ability, GridPosition target, bool isScroll)
        {
            if (_chainPicks.Count > 0 && _chainPicks[_chainPicks.Count - 1].Equals(target))
            {
                FireChain(acting, ability, isScroll);
                return;
            }

            if (!GetChainTargetTiles(acting, ability).Contains(target)) return;
            _chainPicks.Add(target);

            // Otherwise Enter/Space would also "press" the ability button still selected in the UI.
            if (UnityEngine.EventSystems.EventSystem.current != null)
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);

            if (_chainPicks.Count >= ChainLimit(ability) || GetChainTargetTiles(acting, ability).Count == 0)
            {
                FireChain(acting, ability, isScroll);
                return;
            }

            RefreshAimHighlights(acting, ability);   // only the tiles the NEXT jump can reach
        }

        private void HandleChainConfirmInput()
        {
            if (_chainPicks.Count == 0 || Keyboard.current == null || IsHeroBusy()) return;
            if (!Keyboard.current.enterKey.wasPressedThisFrame
                && !Keyboard.current.numpadEnterKey.wasPressedThisFrame
                && !Keyboard.current.spaceKey.wasPressedThisFrame) return;

            var ability = GetAimedAbility();
            if (IsChain(ability)) FireChain(_battle.CurrentUnit, ability, _mode == ActionMode.Scroll);
        }

        // Same spend-then-play steps as HandleAbilityClick, with the picked path attached.
        private void FireChain(CombatUnit acting, IAbility ability, bool isScroll)
        {
            var path = new List<GridPosition>(_chainPicks);
            _chainPicks.Clear();
            _gridView.ClearHighlights();
            _gridView.ClearPreviewOverlay();
            if (isScroll) acting.Belt.TryConsume(_pendingScroll);
            _pendingScroll = null;

            if (IsInCombat()) acting.Actions.SpendActions(ability.ActionCost);   // free while exploring
            StartCoroutine(TrackedAction(PerformAbility(acting, ability, path[0], path)));
            AfterHeroAction();
        }

        // How many rounds a pack keeps chasing a stale sighting before
        // giving up on it — see PickKnownTarget.
        private const int MemoryMaxAgeRounds = 5;

        // How much OLDER than MemoryMaxAgeRounds a sighting is still
        // allowed to be before it's too cold even to search near — see
        // PickSearchAnchor. Must be greater than MemoryMaxAgeRounds:
        // this is the extra grace period after active chasing ends,
        // not a replacement for it.
        private const int SearchGiveUpRounds = 15;

        // How far from a search anchor an enemy is willing to wander
        // while sniffing around for its lost target — see SearchAI.
        private const int SearchRadius = 5;

        private void RunEnemyTurn(CombatUnit enemy)
        {
            // Waking up is still keyed off the nearest player regardless of this
            // enemy's preferred-target strategy — noticing someone and deciding
            // who to act on are different questions.
            var nearest = FindNearestPlayer(enemy);
            if (nearest == null)
            {
                EndTurn();
                return;
            }

            if (!enemy.IsAlerted)
            {
                if (enemy.CanSense(nearest.Position, _sightMap))
                {
                    AlertUnit(enemy);
                    Debug.Log($"{enemy.DisplayName} spots {nearest.DisplayName}!");
                    RecordSighting(enemy, nearest);
                }
                else
                {
                    if (enemy.Status.CanMove)
                    {
                        var step = RoamAI.ChooseStep(enemy, _movementMap, OccupiedTilesExcluding(enemy), _rng);
                        if (step.HasValue) MoveUnit(enemy, step.Value);
                    }
                    EndTurn();
                    return;
                }
            }

            // Refresh memory for every hostile this enemy can currently
            // see, independent of who it ends up acting on this turn —
            // and share each sighting with the rest of its alerted pack
            // (see RecordSighting). This is what lets an ally who never
            // personally spotted anyone still know where to converge.
            foreach (var hostile in _unitViews.Keys.Where(u => u.IsAlive && u.Faction != enemy.Faction))
                if (enemy.CanSense(hostile.Position, _sightMap))
                    RecordSighting(enemy, hostile);

            // One action budget for the whole turn, spent in order: support
            // first (a heal or buff on a needy ally), then offense with
            // whatever is left. See PlanSupport / PlanOffense.
            var plan = NewEnemyPlan(enemy);

            // 1. Support: the first weapon ability (in slot order) that targets
            // allies AND has a genuinely needy target within TargetingRange wins
            // - used even if that means moving instead of attacking first.
            // Allies aren't subject to fog-of-memory - an enemy always
            // knows exactly how hurt its own side is.
            bool supported = false;
            if (TryPickSupportAction(enemy, out var supportAbility, out var supportTarget))
            {
                PlanSupport(enemy, plan, supportAbility, supportTarget);
                supported = true;
            }

            // 2. Offense. Taunt always uses the live position - being
            // taunted means the target is right in the attacker's face,
            // not something to look up in memory. Otherwise, chase
            // whatever this enemy's pack has actually SEEN: live if
            // currently visible, else the freshest remembered sighting
            // within MemoryMaxAgeRounds. Nothing chase-worthy falls
            // through to searching near the last thing anyone in the
            // pack saw (PickSearchAnchor, a longer/looser window than
            // chasing), and finally to plain idle roaming once even
            // that's gone cold - the trail is genuinely lost.
            // 1b. Summons: a totem, trap, cloud or aura, if one is worth an action
            // right now. Plays out with the rest of the swarm.
            PlanSummon(enemy, plan);

            var forced = TauntRules.GetForcedTarget(enemy);
            if (forced != null)
            {
                PlanOffense(enemy, plan, forced.Position, forced);
                FinishEnemyPlan(enemy, plan);
                return;
            }

            var (target, believedPosition) = PickKnownTarget(enemy);
            if (target != null)
            {
                PlanOffense(enemy, plan, believedPosition, target);
                FinishEnemyPlan(enemy, plan);
                return;
            }

            if (supported)
            {
                FinishEnemyPlan(enemy, plan);
                return;
            }

            var searchAnchor = PickSearchAnchor(enemy);
            if (searchAnchor != null)
            {
                Debug.Log($"{enemy.DisplayName} searches near where it last saw something.");
                if (enemy.Status.CanMove)
                {
                    var step = SearchAI.ChooseStep(
                        enemy, searchAnchor.Value, SearchRadius, _movementMap, OccupiedTilesExcluding(enemy), _rng);
                    if (step.HasValue) MoveUnit(enemy, step.Value);
                }
                EndTurn();
                return;
            }

            // Fully cold — no sighting even within the search window.
            // Settle back into ordinary idle roaming, the same behavior
            // this unit had before it was ever alerted. It stays
            // IsAlerted (no de-aggro, by design — see CombatUnit), so a
            // fresh sighting instantly snaps it back into chasing; it's
            // only the MOVEMENT that reverts to idle in the meantime.
            Debug.Log($"{enemy.DisplayName} gives up the search.");
            if (enemy.Status.CanMove)
            {
                var roamStep = RoamAI.ChooseStep(enemy, _movementMap, OccupiedTilesExcluding(enemy), _rng);
                if (roamStep.HasValue) MoveUnit(enemy, roamStep.Value);
            }
            EndTurn();
        }

        // The nearest remembered sighting of ANY hostile that's still
        // within SearchGiveUpRounds — a longer, looser window than
        // PickKnownTarget's chase threshold. Where an enemy wanders
        // while it no longer has anything worth beelining toward but
        // hasn't fully given up either. Null once every sighting a pack
        // holds has aged past even this.
        private GridPosition? PickSearchAnchor(CombatUnit enemy)
        {
            var anchors = _unitViews.Keys
                .Where(u => u.Faction != enemy.Faction)
                .Select(u => enemy.Memory.Get(u, _battle.RoundNumber, SearchGiveUpRounds))
                .Where(p => p.HasValue)
                .Select(p => p.Value)
                .ToList();

            return anchors.Count > 0
                ? anchors.OrderBy(p => enemy.Position.ManhattanDistance(p)).First()
                : (GridPosition?)null;
        }

        // Records that `observer` currently sees `target` at its live
        // position, and shares that sighting with every other alerted
        // member of observer's faction — a spotted intruder's position
        // travels through the pack the same way AlertUnit's wake-up
        // already does. Only call this when observer genuinely has
        // current LOS to target (callers already check via CanSense).
        private void RecordSighting(CombatUnit observer, CombatUnit target)
        {
            int round = _battle.RoundNumber;
            foreach (var ally in _unitViews.Keys.Where(u => u.Faction == observer.Faction && u.IsAlive && u.IsAlerted))
                ally.Memory.Record(target, target.Position, round);
        }

        // What this enemy's pack actually knows about who to chase.
        // Prefers a currently-visible hostile (still respecting the
        // configured TargetingStrategy when the strategy's own pick is
        // among what's visible); otherwise falls back to whichever
        // hostile has the nearest FRESH remembered sighting. Returns
        // (null, default) when nothing is known at all — a real "lost
        // the trail" state, not just "nobody's close enough yet."
        private (CombatUnit Target, GridPosition Position) PickKnownTarget(CombatUnit enemy)
        {
            var visibleHostiles = _unitViews.Keys
                .Where(u => u.IsAlive && u.Faction != enemy.Faction && enemy.CanSense(u.Position, _sightMap))
                .ToList();

            if (visibleHostiles.Count > 0)
            {
                var strategyPick = PickOffenseTarget(enemy);
                var chosen = strategyPick != null && visibleHostiles.Contains(strategyPick)
                    ? strategyPick
                    : visibleHostiles.OrderBy(u => u.Position.ManhattanDistance(enemy.Position)).First();
                return (chosen, chosen.Position);
            }

            var remembered = _unitViews.Keys
                .Where(u => u.IsAlive && u.Faction != enemy.Faction)
                .Select(u => (unit: u, pos: enemy.Memory.Get(u, _battle.RoundNumber, MemoryMaxAgeRounds)))
                .Where(p => p.pos.HasValue)
                .ToList();
            if (remembered.Count == 0) return (null, default);

            var best = remembered.OrderBy(p => enemy.Position.ManhattanDistance(p.pos.Value)).First();
            return (best.unit, best.pos.Value);
        }

        // ---- Enemy action planning ----------------------------------------
        // An enemy's turn is planned in one go against its action budget (half-steps,
        // 1 action = 2): move at most once, then spend the rest on attacks, then
        // - if actions are left over and it has a ranged attack - back away.
        // Movement is deferred to the swarm (everyone moves first, then attacks
        // play out one by one), so the plan tracks where the enemy WILL stand.

        private sealed class EnemyPlan
        {
            public int Budget;                 // half-steps left
            public GridPosition From;          // where the enemy will be standing
            public int Mp;
            public bool MovePlanned;           // an approach/reposition walk is already queued
            public readonly HashSet<IAbility> UsedCooldowns = new HashSet<IAbility>();
        }

        private EnemyPlan NewEnemyPlan(CombatUnit enemy)
            => new EnemyPlan { Budget = enemy.Actions.Remaining, From = enemy.Position, Mp = enemy.CurrentMp };

        private void FinishEnemyPlan(CombatUnit enemy, EnemyPlan plan)
        {
            enemy.Actions.Spend(enemy.Actions.Remaining - plan.Budget);
            EndTurn();
        }

        private bool InRangeFrom(CombatUnit unit, GridPosition from, GridPosition target, IAbility ability)
            => from.IsWithinRange(target, RangeOf(unit, ability))
               && LineOfSight.HasClearPath(from, target, _sightMap);

        // A heal or buff on an ally: walk into range if needed (that uses the
        // turn's one walk), then repeat it while it still makes sense.
        private void PlanSupport(CombatUnit enemy, EnemyPlan plan, IAbility ability, CombatUnit target)
        {
            const int Half = ActionPoints.HalfPerAction;
            var believed = target.Position;

            if (!InRangeFrom(enemy, plan.From, believed, ability) && enemy.Status.CanMove && !plan.MovePlanned)
            {
                int spent = PlanEnemyMove(enemy, believed, RangeOf(enemy, ability), plan.Budget, ability.ActionCost * Half);
                if (spent > 0)
                {
                    plan.Budget -= spent;
                    plan.From = _swarmReserved[enemy];
                    plan.MovePlanned = true;
                }
            }

            while (ability != null && InRangeFrom(enemy, plan.From, believed, ability) && plan.Budget >= ability.ActionCost * Half)
            {
                _swarmAttacks.Add((enemy, EnemyAttack(enemy, ability, believed, target)));
                plan.Budget -= ability.ActionCost * Half;
                plan.Mp -= ability.MpCost;
                if (ability.CooldownTurns > 0) plan.UsedCooldowns.Add(ability);

                // The same heal/buff again only if it can be repeated (no cooldown, MP left).
                bool again = ability.CooldownTurns <= 0 && (ability.MpCost <= 0 || plan.Mp >= ability.MpCost);
                if (!again) ability = null;
            }
        }

        // ---- Enemy summons ------------------------------------------------
        // At most one summon per enemy per turn, chosen by EnemySummonPlanner
        // (where it would do the most good, and whether that's worth an
        // action). The same summon isn't recast while one is still standing
        // (one per side per ability, or one per caster for a following aura).
        // A placed summon (not a self-anchored aura) pins the enemy in place
        // for the turn, since its range was checked from where it stands.
        private void PlanSummon(CombatUnit enemy, EnemyPlan plan)
        {
            const int Half = ActionPoints.HalfPerAction;

            bool anySummon = false;
            foreach (var a in enemy.WeaponAbilities)
                if (a.EffectKind == EffectKind.Summon) { anySummon = true; break; }
            if (!anySummon) return;

            var hostiles = KnownHostilePositions(enemy);
            if (hostiles.Count == 0) return;

            var allies = _unitViews.Keys
                .Where(u => u.IsAlive && u.Faction == enemy.Faction)
                .Select(u => u == enemy ? plan.From : (_swarmReserved.TryGetValue(u, out var dest) ? dest : u.Position))
                .ToList();

            IAbility bestAbility = null;
            var bestTile = plan.From;
            float bestScore = 0f;

            foreach (var a in enemy.WeaponAbilities)
            {
                if (a.EffectKind != EffectKind.Summon) continue;
                if (enemy.IsOnCooldown(a) || plan.UsedCooldowns.Contains(a)) continue;
                if (SilenceRules.IsBlocked(enemy, a, AbilitySource.Weapon)) continue;
                if (a.MpCost > plan.Mp || a.ActionCost * Half > plan.Budget) continue;
                if (SummonAlreadyActive(enemy, a)) continue;

                var candidates = a.SummonFollowsOwner
                    ? new List<GridPosition> { plan.From }
                    : SummonCandidateTiles(enemy, plan.From, a);
                if (!EnemySummonPlanner.TryChooseAnchor(a, plan.From, candidates, hostiles, allies, out var tile, out var score))
                    continue;

                score += 1000f * a.AiPriority;
                if (score > bestScore)
                {
                    bestAbility = a;
                    bestTile = tile;
                    bestScore = score;
                }
            }

            if (bestAbility == null) return;

            _swarmAttacks.Add((enemy, EnemySummon(enemy, bestAbility, bestTile)));
            plan.Budget -= bestAbility.ActionCost * Half;
            plan.Mp -= bestAbility.MpCost;
            if (bestAbility.CooldownTurns > 0) plan.UsedCooldowns.Add(bestAbility);
            if (!bestAbility.SummonFollowsOwner) plan.MovePlanned = true;
        }

        private bool SummonAlreadyActive(CombatUnit enemy, IAbility ability)
            => _battlefieldObjects.Active.Any(o => o.Name == ability.Name
                && (ability.SummonFollowsOwner ? o.OwnerUnit == enemy : o.OwnerFaction == enemy.Faction));

        // Where this enemy's side believes the opposing units are: live if
        // currently sensed, otherwise the freshest remembered sighting.
        private List<GridPosition> KnownHostilePositions(CombatUnit enemy)
        {
            var result = new List<GridPosition>();
            foreach (var u in _unitViews.Keys.Where(u => u.IsAlive && u.Faction != enemy.Faction))
            {
                if (enemy.CanSense(u.Position, _sightMap)) { result.Add(u.Position); continue; }
                var remembered = enemy.Memory.Get(u, _battle.RoundNumber, MemoryMaxAgeRounds);
                if (remembered.HasValue) result.Add(remembered.Value);
            }
            return result;
        }

        // One queued enemy summon, re-checked when its turn in the swarm
        // comes: the enemy may be dead, silenced, out of MP, or the tile
        // may have been taken since it was planned. Skipped casts don't happen.
        private IEnumerator EnemySummon(CombatUnit enemy, IAbility ability, GridPosition tile)
        {
            if (!enemy.IsAlive) yield break;
            if (enemy.IsOnCooldown(ability) || !enemy.CanAfford(ability)) yield break;
            if (SilenceRules.IsBlocked(enemy, ability, AbilitySource.Weapon)) yield break;

            if (ability.SummonFollowsOwner)
                tile = enemy.Position;
            else if (FindLivingUnitAt(tile) != null || !_movementMap.IsWalkable(tile)
                || !enemy.Position.IsWithinRange(tile, RangeOf(enemy, ability))
                || !LineOfSight.HasClearPath(enemy.Position, tile, _sightMap))
                yield break;

            yield return StartCoroutine(PerformAbility(enemy, ability, tile));
        }

        // The score an enemy gives each usable attack: expected power (its
        // scaling total), a little extra for area shapes, plus a big bonus per
        // point of AI Priority so a prioritized ability always wins.
        private List<EnemyAbilityPlanner.Option> BuildOffenseOptions(CombatUnit enemy, EnemyPlan plan)
        {
            const int Half = ActionPoints.HalfPerAction;

            float PowerOf(IAbility a) => AbilityScaling.HasScaling(a) ? AbilityScaling.Total(enemy.Stats, a) : 1f;

            float topDamage = 0f;
            foreach (var a in enemy.WeaponAbilities)
                if (a.EffectKind == EffectKind.Damage) topDamage = Mathf.Max(topDamage, PowerOf(a));
            float statusValue = topDamage > 0f ? topDamage * 0.8f : 5f;   // harmful statuses rate just under the best attack

            var options = new List<EnemyAbilityPlanner.Option>();
            foreach (var a in enemy.WeaponAbilities)
            {
                if (AbilityTargeting.TargetsAllies(a)) continue;
                if (AbilityTargeting.IsSelfCast(a)) continue;   // enemies don't use self-cast abilities yet
                if (enemy.IsOnCooldown(a) || plan.UsedCooldowns.Contains(a)) continue;
                if (SilenceRules.IsBlocked(enemy, a, AbilitySource.Weapon)) continue;
                if (a.MpCost > plan.Mp) continue;

                float value = a.EffectKind == EffectKind.Damage ? Mathf.Max(0.5f, PowerOf(a)) : statusValue;
                if (a.AreaShape != AttackShape.Single) value *= 1.25f;
                float score = value + 1000f * a.AiPriority;

                options.Add(new EnemyAbilityPlanner.Option(a, a.ActionCost * Half, score, a.MpCost, a.CooldownTurns > 0));
            }
            return options;
        }

        // Offense: find the tile (staying put counts) from which the best
        // combination of attacks fits the budget, walk there, attack, and use
        // any leftover actions to back away if the enemy fights at range. If
        // nothing can reach, walk as close as the budget allows (opening a door
        // on the way if it can) so the points are never just thrown away.
        private void PlanOffense(CombatUnit enemy, EnemyPlan plan, GridPosition believed, CombatUnit target)
        {
            var options = BuildOffenseOptions(enemy, plan);
            bool canWalk = enemy.Status.CanMove && !plan.MovePlanned;

            var blocked = new HashSet<GridPosition>(OccupiedTilesExcluding(enemy));
            var stands = new Dictionary<GridPosition, int> { [plan.From] = 0 };
            if (canWalk)
                foreach (var kv in GridSteps.CostMap(enemy.Position, _movementMap, blocked, plan.Budget))
                    if (kv.Value > 0) stands[kv.Key] = kv.Value;

            // Best (tile, attacks): highest total score; ties go to the shorter walk.
            var memo = new Dictionary<(int, int), List<EnemyAbilityPlanner.Option>>();
            List<EnemyAbilityPlanner.Option> bestSeq = null;
            GridPosition bestTile = plan.From;
            int bestCost = 0;
            float bestScore = 0f;

            foreach (var stand in stands)
            {
                var usable = new List<EnemyAbilityPlanner.Option>();
                int mask = 0;
                for (int i = 0; i < options.Count; i++)
                {
                    if (!InRangeFrom(enemy, stand.Key, believed, options[i].Ability)) continue;
                    usable.Add(options[i]);
                    mask |= 1 << i;
                }
                if (usable.Count == 0) continue;

                int left = plan.Budget - stand.Value;
                if (!memo.TryGetValue((mask, left), out var seq))
                {
                    seq = EnemyAbilityPlanner.BestSequence(usable, left, plan.Mp);
                    memo[(mask, left)] = seq;
                }
                if (seq.Count == 0) continue;

                float score = seq.Sum(o => o.Score);
                if (bestSeq == null || score > bestScore + 0.001f
                    || (Mathf.Abs(score - bestScore) <= 0.001f && stand.Value < bestCost))
                {
                    bestSeq = seq;
                    bestTile = stand.Key;
                    bestCost = stand.Value;
                    bestScore = score;
                }
            }

            if (bestSeq != null)
            {
                if (bestTile != plan.From)
                {
                    var path = PathFinder.FindPath(enemy.Position, bestTile, _movementMap, blocked);
                    if (path.Count > 0)
                    {
                        _swarmMoves.Add(new SwarmMove { Unit = enemy, Path = path });
                        _swarmReserved[enemy] = bestTile;
                        plan.From = bestTile;
                        plan.MovePlanned = true;
                        plan.Budget -= bestCost;
                    }
                }

                int longestRange = 0;
                foreach (var o in bestSeq)
                {
                    // Only count the attacks that still stand a chance from where the enemy ends up.
                    if (!InRangeFrom(enemy, plan.From, believed, o.Ability)) continue;
                    _swarmAttacks.Add((enemy, EnemyAttack(enemy, o.Ability, believed, target)));
                    plan.Budget -= o.CostHalf;
                    plan.Mp -= o.MpCost;
                    if (o.OncePerPhase) plan.UsedCooldowns.Add(o.Ability);
                    longestRange = Mathf.Max(longestRange, RangeOf(enemy, o.Ability));
                }

                PlanBackAway(enemy, plan, longestRange);
                return;
            }

            // Nothing can be attacked this turn: close the distance.
            if (canWalk)
            {
                var lead = options.OrderByDescending(o => o.Score).Select(o => (EnemyAbilityPlanner.Option?)o).FirstOrDefault();
                int range = lead.HasValue ? RangeOf(enemy, lead.Value.Ability): 1;
                int reserve = lead.HasValue ? lead.Value.CostHalf : 0;
                int spent = PlanEnemyMove(enemy, believed, range, plan.Budget, reserve);
                if (spent > 0)
                {
                    plan.Budget -= spent;
                    plan.From = _swarmReserved[enemy];
                    plan.MovePlanned = true;
                }
            }
        }

        // Ranged enemies with actions left after attacking step away from the
        // nearest hero (played out after the attacks).
        private void PlanBackAway(CombatUnit enemy, EnemyPlan plan, int attackRange)
        {
            if (attackRange < 2 || plan.Budget < GridSteps.StraightCost || !enemy.Status.CanMove) return;

            var heroes = _unitViews.Keys.Where(u => u.IsAlive && u.Faction == Faction.Player).ToList();
            if (heroes.Count == 0) return;

            int Nearest(GridPosition tile) => heroes.Min(h => h.Position.ManhattanDistance(tile));

            var blocked = new HashSet<GridPosition>(OccupiedTilesExcluding(enemy));
            var costs = GridSteps.CostMap(plan.From, _movementMap, blocked, plan.Budget);
            int here = Nearest(plan.From);

            var spot = costs
                .Where(kv => kv.Value > 0 && Nearest(kv.Key) > here)
                .OrderByDescending(kv => Nearest(kv.Key)).ThenBy(kv => kv.Value)
                .Select(kv => (KeyValuePair<GridPosition, int>?)kv)
                .FirstOrDefault();
            if (!spot.HasValue) return;

            var path = PathFinder.FindPath(plan.From, spot.Value.Key, _movementMap, blocked);
            if (path.Count == 0) return;

            _swarmAfterMoves.Add(new SwarmMove { Unit = enemy, Path = path });
            _swarmReserved[enemy] = spot.Value.Key;
            plan.Budget -= spot.Value.Value;
            plan.From = spot.Value.Key;
        }

        // Plans one walk for `enemy` (queued in the swarm, played out with
        // everyone else's) of at most `budget` half-steps and returns what it
        // costs. Prefers the cheapest tile the target is in range from, ideally
        // leaving `reserve` half-steps for the attack; otherwise walks as
        // close as the budget allows (by real path distance, so dead-end
        // corners still rank correctly). 0 means it stays put.
        private int PlanEnemyMove(CombatUnit enemy, GridPosition target, int range, int budget, int reserve)
        {
            if (budget < GridSteps.StraightCost) return 0;

            var blocked = new HashSet<GridPosition>(OccupiedTilesExcluding(enemy));
            var costs = GridSteps.CostMap(enemy.Position, _doorPassMap, blocked, budget);
            costs.Remove(enemy.Position);
            if (costs.Count == 0) return 0;

            var field = PathDistanceField.BuildFrom(target, _doorPassMap);

            bool Fires(GridPosition pos) => pos.IsWithinRange(target, range)
                && LineOfSight.HasClearPath(pos, target, _sightMap);

            GridPosition? dest = costs
                .Where(kv => Fires(kv.Key) && kv.Value <= budget - reserve)
                .OrderBy(kv => kv.Value).ThenBy(kv => PathDistanceOrMax(field, kv.Key))
                .Select(kv => (GridPosition?)kv.Key).FirstOrDefault();

            if (dest == null)
                dest = costs
                    .Where(kv => Fires(kv.Key))
                    .OrderBy(kv => kv.Value)
                    .Select(kv => (GridPosition?)kv.Key).FirstOrDefault();

            if (dest == null)
                dest = costs
                    .OrderBy(kv => PathDistanceOrMax(field, kv.Key)).ThenBy(kv => kv.Value)
                    .Select(kv => (GridPosition?)kv.Key).FirstOrDefault();

            if (dest == null) return 0;

            var path = PathFinder.FindPath(enemy.Position, dest.Value, _doorPassMap, blocked);
            int cost = 0;
            var prev = enemy.Position;
            int keep = 0;
            GridPosition? closedDoor = null;
            foreach (var tile in path)
            {
                // Routes are planned as if doors were open; the walk stops in
                // front of the first closed one.
                if (_map.IsDoor(tile) && !_map.IsDoorOpen(tile)) { closedDoor = tile; break; }

                int step = GridSteps.StepCost(prev, tile);
                if (cost + step > budget) break;
                cost += step;
                prev = tile;
                keep++;
            }

            // Standing at the door with an action to spare: open it (1 action).
            bool opensDoor = closedDoor.HasValue
                && budget - cost >= ActionPoints.HalfPerAction
                && IsOrthogonallyAdjacent(prev, closedDoor.Value);

            if (keep == 0 && !opensDoor) return 0;
            if (keep < path.Count) path.RemoveRange(keep, path.Count - keep);

            if (keep > 0) _swarmMoves.Add(new SwarmMove { Unit = enemy, Path = path });
            _swarmReserved[enemy] = keep > 0 ? path[path.Count - 1] : enemy.Position;

            if (opensDoor)
            {
                _swarmAttacks.Add((enemy, EnemyOpenDoor(enemy, closedDoor.Value)));
                cost += ActionPoints.HalfPerAction;
            }
            return cost;
        }

        // One queued enemy attack, re-checked when its turn in the swarm
        // comes: the enemy may have been stopped short, the target may
        // already be dead, or a heal may no longer be needed. Skipped
        // attacks simply don't happen.
        private IEnumerator EnemyAttack(CombatUnit enemy, IAbility ability, GridPosition tile, CombatUnit target)
        {
            if (!enemy.IsAlive) yield break;
            if (enemy.IsOnCooldown(ability) || !enemy.CanAfford(ability)) yield break;

            if (AbilityTargeting.TargetsAllies(ability))
            {
                if (target != null)
                {
                    if (!target.IsAlive || !SupportNeed.Needs(target, ability, enemy.SupportHealThreshold)) yield break;
                    tile = target.Position;   // allies move during the swarm; aim at where they are now
                }
            }
            else if (target != null && !target.IsAlive) yield break;

            if (!enemy.Position.IsWithinRange(tile, RangeOf(enemy, ability))
                || !LineOfSight.HasClearPath(enemy.Position, tile, _sightMap))
                yield break;

            yield return StartCoroutine(PerformAbility(enemy, ability, tile));
        }

        // The first weapon ability (in order) that's usable, targets allies,
        // and has at least one ally within TargetingRange who actually needs
        // it right now. False (both out params null) is the normal case for
        // most turns — most of the time nobody needs anything.
        private bool TryPickSupportAction(CombatUnit enemy, out IAbility ability, out CombatUnit target)
        {
            ability = null;
            target = null;
            if (enemy.WeaponAbilities.Count == 0) return false;

            var allies = AlliesWithinRange(enemy, enemy.TargetingRange);
            if (allies.Count == 0) return false;

            foreach (var candidate in enemy.WeaponAbilities)
            {
                if (enemy.IsOnCooldown(candidate)) continue;
                if (SilenceRules.IsBlocked(enemy, candidate, AbilitySource.Weapon)) continue;
                if (!enemy.CanAfford(candidate)) continue;
                if (!AbilityTargeting.TargetsAllies(candidate)) continue;
                if (AbilityTargeting.IsSelfCast(candidate)) continue;   // enemies don't use self-cast abilities yet

                var needy = allies.Where(a => SupportNeed.Needs(a, candidate, enemy.SupportHealThreshold)).ToList();
                if (needy.Count == 0) continue;

                var picked = EnemyTargeting.PickSupportTarget(enemy, needy, enemy.SupportTargetingStrategy);
                if (picked != null)
                {
                    ability = candidate;
                    target = picked;
                    return true;
                }
            }

            return false;
        }

        // The offense counterpart of the ally scan above: living enemies within
        // this unit's TargetingRange, picked by its own TargetingStrategy. Null
        // (not empty) when nobody qualifies. NOTE: unlike PickKnownTarget, this
        // does not itself check current visibility — PickKnownTarget guards
        // that by only accepting this pick when it's also in visibleHostiles.
        private CombatUnit PickOffenseTarget(CombatUnit enemy)
        {
            var hostiles = _unitViews.Keys
                .Where(u => u.IsAlive && u.Faction != enemy.Faction
                    && u.Position.IsWithinRange(enemy.Position, enemy.TargetingRange))
                .ToList();

            return hostiles.Count > 0
                ? EnemyTargeting.PickHostileTarget(enemy, hostiles, enemy.TargetingStrategy)
                : null;
        }

        private List<CombatUnit> AlliesWithinRange(CombatUnit enemy, int range)
    => _unitViews.Keys
        .Where(u => u.IsAlive && u != enemy && u.Faction == enemy.Faction
            && u.Position.IsWithinRange(enemy.Position, range))
        .ToList();

        // Prefers a reachable tile that already has range AND line of
        // sight to believedPosition — "find a firing position" — breaking
        // ties by real path distance. Falls back to the reachable tile
        // with the smallest real path distance if no such tile exists
        // this turn. Either way, "real path distance" (via
        // PathDistanceField) is what actually fixes walking into
        // dead-end corners — a straight-line-close tile behind a wall
        // now correctly ranks farther than one along an actual route
        // around it.
        private GridPosition? ChooseEnemyStep(
            CombatUnit enemy, GridPosition believedPosition, int range, HashSet<GridPosition> reachable)
        {
            var distanceField = PathDistanceField.BuildFrom(believedPosition, _movementMap);

            var firingPosition = reachable
                .Where(pos => pos.IsWithinRange(believedPosition, range)
                    && LineOfSight.HasClearPath(pos, believedPosition, _sightMap))
                .OrderBy(pos => PathDistanceOrMax(distanceField, pos))
                .Select(pos => (GridPosition?)pos)
                .FirstOrDefault();

            if (firingPosition != null) return firingPosition;

            return reachable
                .OrderBy(pos => PathDistanceOrMax(distanceField, pos))
                .Select(pos => (GridPosition?)pos)
                .FirstOrDefault();
        }

        private static int PathDistanceOrMax(Dictionary<GridPosition, int> field, GridPosition pos)
            => field.TryGetValue(pos, out var distance) ? distance : int.MaxValue;

        private CombatUnit FindNearestPlayer(CombatUnit from)
        {
            return _unitViews.Keys
                .Where(u => u.Faction == Faction.Player && u.IsAlive)
                .OrderBy(u => u.Position.ManhattanDistance(from.Position))
                .FirstOrDefault();
        }

        private CombatUnit FindLivingUnitAt(GridPosition position)
        {
            return _unitViews.Keys.FirstOrDefault(u => u.IsAlive && u.Position.Equals(position));
        }

        // Dispatches to every target within the ability's footprint —
        // the one place both HandleAbilityClick and RunEnemyTurn go
        // through, so an enemy wielding an AoE weapon "just works" the
        // same way a player's does. What happens to each target is
        // decided per-target by ApplyAbilityEffect (Damage/Heal/Buff),
        // since that decision doesn't depend on Single vs AoE.
        private GridPosition _currentImpactTile;   // where the ability being resolved was aimed (for hit-effect direction)
        private Vector3? _hopOrigin;               // during a chain hop: the point this hop came from

        private void ExecuteAbilityAt(CombatUnit attacker, IAbility ability, GridPosition impactTile)
        {
            _currentImpactTile = impactTile;
            attacker.TriggerCooldown(ability);
            attacker.SpendMp(ability.MpCost);   // weapon + scroll abilities only; potions resolve elsewhere

            if (ability.EffectKind == EffectKind.Summon)
            {
                PlayAreaEffect(attacker, ability, impactTile);
                SpawnBattlefieldObject(attacker, ability, impactTile);
                return;
            }

            if (ability.AreaShape == AttackShape.Single)
            {
                var target = FindLivingUnitAt(impactTile);
                if (target != null)
                {
                    if (AbilityTargeting.Affects(ability, target.Faction == attacker.Faction))
                        ApplyAbilityEffect(attacker, target, ability);
                    return;
                }

                if (ability.EffectKind == EffectKind.Damage)
                {
                    var obj = _battlefieldObjects.At(impactTile).FirstOrDefault(o => o.MaxHp.HasValue);
                    if (obj != null)
                    {
                        PlayImpactEffect(attacker, ability, impactTile);
                        DamageBattlefieldObject(attacker, obj, ability);
                    }
                }
                return;
            }

            var affectedTiles = new HashSet<GridPosition>(
                AreaOfEffect.GetAffectedTiles(attacker.Position, impactTile, ability.AreaShape, ability.AreaRadius));

            PlayAreaEffect(attacker, ability, impactTile);



            // Damage AoE excludes the caster (allies can still be caught
            // in it, same as most tactics games); Heal/Buff AoE includes
            // them, since standing in your own heal nova should heal
            // you too.
            bool excludeCaster = !AbilityTargeting.TargetsAllies(ability);

            foreach (var target in _unitViews.Keys.ToList())
            {
                if (!target.IsAlive) continue;
                if (excludeCaster && target == attacker) continue;
                if (!AbilityTargeting.Affects(ability, target.Faction == attacker.Faction)) continue;
                if (!affectedTiles.Contains(target.Position)) continue;
                ApplyAbilityEffect(attacker, target, ability);
            }
        }

        // Damage goes through the existing crit/defense resolution (and
        // can kill/drop loot, via ResolveAttack); Heal/Buff are simple
        // enough — no RNG, no defense — that they're applied directly
        // here instead of needing their own resolver class.
        private void ApplyAbilityEffect(CombatUnit attacker, CombatUnit target, IAbility ability)
        {
            PlayImpactEffect(attacker, ability, target.Position);

            switch (ability.EffectKind)
            {
                case EffectKind.Damage:
                    ResolveAttack(attacker, target, ability);
                    break;

                case EffectKind.Heal:
                    int hpBeforeHeal = target.CurrentHp;
                    int healAmount = Mathf.RoundToInt(HealAmount(attacker, ability) * _chainScale);
                    target.ReceiveHeal(healAmount);
                    target.RestoreMp(ability.HealMp);
                    _unitViews[target].Refresh();
                    if (_recordingHits)
                        _hits.Add(HitRecord.Heal(_unitViews[target], target.Position, target.CurrentHp - hpBeforeHeal));
                    Debug.Log($"{attacker.DisplayName} uses {ability.Name} on {target.DisplayName}, restoring {target.CurrentHp - hpBeforeHeal} HP / {ability.HealMp} MP.");
                    break;

                case EffectKind.Buff:
                    target.Stats.AddBonus(ability.Bonus);
                    Debug.Log($"{attacker.DisplayName} uses {ability.Name} on {target.DisplayName}, granting a bonus.");
                    break;

                case EffectKind.Status:
                    // No primary effect — the ability's Statuses are the whole payload.
                    break;

                case EffectKind.Cleanse:
                    int removed = target.Status.Cleanse(ability.Cleanses);
                    _unitViews[target].Refresh();
                    Debug.Log($"{attacker.DisplayName} uses {ability.Name} on {target.DisplayName}, removing {removed} status effect(s).");
                    break;
            }

            ApplyAbilityStatuses(attacker, target, ability);   // <-- new, after the switch's closing brace
            ApplyPositionalEffects(attacker, target, ability);
        }

        // Authored flat HP plus the ability's stat-weighted power (a potion has
        // no weights, so it stays flat; a mana-only ability has neither, so it
        // restores no HP). The TARGET's healing-received bonus is applied
        // afterwards, in ReceiveHeal.
        private static int HealAmount(CombatUnit caster, IAbility ability)
            => Mathf.Max(0, ability.HealHp + Mathf.RoundToInt(AbilityScaling.Total(caster.Stats, ability)));

        private void ApplyPositionalEffects(CombatUnit attacker, CombatUnit target, IAbility ability)
        {
            if (target == attacker || !target.IsAlive) return;

            if (ability.SwapWithCaster)
            {
                var casterPos = attacker.Position;
                attacker.Position = target.Position;
                target.Position = casterPos;
                _unitViews[attacker].Refresh();
                _unitViews[target].Refresh();
                Debug.Log($"{attacker.DisplayName} swaps places with {target.DisplayName}.");
                ResolveBattlefieldEntry(attacker, attacker.Position);
                ResolveBattlefieldEntry(target, target.Position);
                return;
            }

            if (ability.PushDistance != 0)
                _pendingPushes.Add((attacker, target, ability));   // played out by PerformAbility, tile by tile
        }

        private readonly List<(CombatUnit attacker, CombatUnit target, IAbility ability)> _pendingPushes
            = new List<(CombatUnit, CombatUnit, IAbility)>();

        // Plays out every push/pull the ability just queued. A push sends the
        // farthest targets first and a pull the nearest first, so a crowd
        // doesn't block itself.
        private IEnumerator PlayPendingPushes(CombatUnit attacker, IAbility ability)
        {
            if (_pendingPushes.Count == 0) yield break;

            var pushes = _pendingPushes.ToList();
            _pendingPushes.Clear();
            bool pulling = ability.PushDistance < 0;
            pushes = (pulling
                ? pushes.OrderBy(p => p.target.Position.ManhattanDistance(attacker.Position))
                : pushes.OrderByDescending(p => p.target.Position.ManhattanDistance(attacker.Position))).ToList();

            foreach (var push in pushes)
                yield return StartCoroutine(PushRoutine(push.attacker, push.target, push.ability));
        }

        // Moves `target` along the attacker->target line (away if the
        // distance is positive, toward the attacker if negative), one tile
        // at a time so traps fire along the way. It stops at the first wall,
        // closed door, object or unit (PushMode.Collide), and every unused
        // tile turns into flat slam damage for it and for whatever it hit.
        private IEnumerator PushRoutine(CombatUnit attacker, CombatUnit target, IAbility ability)
        {
            if (!target.IsAlive) yield break;

            bool pulling = ability.PushDistance < 0;
            int total = Math.Abs(ability.PushDistance);
            total += pulling ? attacker.Stats.PassivePullBonus : attacker.Stats.PassivePushBonus;
            total -= pulling ? target.Stats.PassivePullResist : target.Stats.PassivePushResist;
            total = Math.Max(0, total);
            var (dx, dy) = CardinalDirectionFrom(attacker.Position, target.Position);
            if (pulling) { dx = -dx; dy = -dy; }

            var view = _unitViews[target];
            bool show = attacker.Faction == Faction.Player || _fog.IsCurrentlyVisible(target.Position);

            int moved = 0;
            bool collided = false;
            CombatUnit hitUnit = null;
            BattlefieldObject hitObject = null;
            GridPosition collisionTile = target.Position;

            for (int i = 0; i < total; i++)
            {
                var next = new GridPosition(target.Position.X + dx, target.Position.Y + dy);

                if (!_movementMap.IsWalkable(next))
                {
                    collided = true;
                    collisionTile = next;
                    hitObject = _battlefieldObjects.At(next).FirstOrDefault(o => o.MaxHp.HasValue);
                    break;
                }

                var occupant = FindLivingUnitAt(next);
                if (occupant != null)
                {
                    collisionTile = next;
                    if (occupant == attacker && pulling) break;   // pulled right up to the caster: just stop
                    collided = true;
                    hitUnit = occupant;
                    break;
                }

                if (show)
                {
                    view.StepTo(next);
                    while (view.IsMoving) yield return null;
                }
                target.Position = next;
                view.Refresh();
                moved++;
                ResolveBattlefieldEntry(target, next);   // traps + fog, per tile
                if (!target.IsAlive) yield break;
            }

            if (moved > 0)
                Debug.Log($"{target.DisplayName} is {(pulling ? "pulled" : "pushed")} {moved} tile{(moved == 1 ? "" : "s")}.");

            int slam = collided ? (total - moved) * ability.SlamDamagePerTile : 0;
            if (slam <= 0) yield break;

            var records = new List<HitRecord>();
            Debug.Log($"{target.DisplayName} slams into {(hitUnit != null ? hitUnit.DisplayName : hitObject != null ? hitObject.Name : "the wall")} for {slam}.");
            ApplySlamDamage(attacker, target, slam, records);
            if (hitUnit != null) ApplySlamDamage(attacker, hitUnit, slam, records);
            if (hitObject != null) DamageBattlefieldObjectFlat(hitObject, slam);

            var visuals = (ability as AbilitySO)?.Visuals;
            records.RemoveAll(h => !_fog.IsCurrentlyVisible(h.Tile));
            if (visuals != null && _hitFeedback != null && records.Count > 0)
                yield return _hitFeedback.Play(visuals, records.ToArray(),
                    GridToWorld.ToWorldPosition(target.Position), GridToWorld.ToWorldPosition(collisionTile));
        }

        // Flat slam damage: no armor, defense, crit or reflect.
        private void ApplySlamDamage(CombatUnit source, CombatUnit victim, int amount, List<HitRecord> records)
        {
            if (!victim.IsAlive) return;

            int hpBefore = victim.CurrentHp;
            victim.ApplyDamage(amount);
            _unitViews[victim].Refresh();
            if (victim.Faction != source.Faction) AlertUnit(victim);

            bool died = !victim.IsAlive;
            records.Add(HitRecord.Damage(_unitViews[victim], victim.Position, hpBefore - victim.CurrentHp, 0, false, died));
            if (died) HandleDeath(victim, victim == source ? null : source);
        }

        private void DamageBattlefieldObjectFlat(BattlefieldObject obj, int amount)
        {
            obj.CurrentHp -= amount;
            Debug.Log($"{obj.Name} takes {amount} slam damage.");
            if (obj.CurrentHp <= 0)
            {
                _battlefieldObjects.Remove(obj);
                Debug.Log($"{obj.Name} is destroyed!");
            }
            RefreshFogOfWar();
        }

        // Same cardinal-snap rule AreaOfEffect uses for Line/Cone,
        // duplicated here (it's private there) rather than exposed.
        private static (int dx, int dy) CardinalDirectionFrom(GridPosition from, GridPosition to)
        {
            int dx = to.X - from.X, dy = to.Y - from.Y;
            return Math.Abs(dx) >= Math.Abs(dy)
                ? (Math.Sign(dx) == 0 ? 1 : Math.Sign(dx), 0)
                : (0, Math.Sign(dy));
        }

        // Applies the ability's Statuses to one target: the whole payload for
        // EffectKind.Status, on-hit procs for every other kind. Skipped if the
        // target is already dead (a Damage hit may have just killed it).
        private void ApplyAbilityStatuses(CombatUnit source, CombatUnit target, IAbility ability)
        {
            var statuses = ability.Statuses;
            if (statuses == null || statuses.Count == 0 || !target.IsAlive) return;

            foreach (var app in statuses)
            {
                var rule = StatusRules.Get(app.Id);
                var result = target.Status.Apply(app, source, _rng);

                // A hostile status counts as an attack even if it fails to land.
                if (rule.Polarity == StatusPolarity.Harmful && target.Faction != source.Faction)
                    AlertUnit(target);

                switch (result.Outcome)
                {
                    case StatusApplyOutcome.Applied:
                    case StatusApplyOutcome.Stacked:
                    case StatusApplyOutcome.Refreshed:
                        Debug.Log($"{target.DisplayName} is affected by {app.Id} ({result.Outcome}).");
                        break;
                    case StatusApplyOutcome.Resisted:
                        Debug.Log($"{target.DisplayName} resists {app.Id}.");
                        break;
                    case StatusApplyOutcome.Immune:
                        Debug.Log($"{target.DisplayName} is immune to {app.Id}.");
                        break;
                        // ProcFailed: silent — an on-hit proc that didn't trigger isn't news.
                }
            }

            _unitViews[target].Refresh();
        }

        private void SpawnBattlefieldObject(CombatUnit caster, IAbility ability, GridPosition anchorTile)
        {
            bool follows = ability.SummonFollowsOwner;
            if (follows)
            {
                anchorTile = caster.Position;
                _battlefieldObjects.RemoveFollowing(caster, ability.Name);   // recast replaces, never stacks
            }

            var tiles = AreaOfEffect.GetAffectedTiles(caster.Position, anchorTile, ability.AreaShape, ability.AreaRadius);
            var obj = new BattlefieldObject
            {
                Name = ability.Name,
                SourceAbilityName = ability.Name,
                OwnerFaction = caster.Faction,
                OwnerUnit = (ability.EndsIfOwnerMoves || follows) ? caster : null,
                FollowsOwner = follows,
                FollowOffsets = follows
                    ? tiles.Select(t => new GridPosition(t.X - caster.Position.X, t.Y - caster.Position.Y)).ToList()
                    : null,
                Tiles = tiles,
                RemainingDuration = ability.SummonDuration > 0 ? ability.SummonDuration : int.MaxValue,
                MaxHp = ability.SummonMaxHp > 0 ? ability.SummonMaxHp : (int?)null,
                CurrentHp = ability.SummonMaxHp,
                BlocksMovement = ability.SummonBlocksMovement,
                BlocksLineOfSight = ability.SummonBlocksLineOfSight,
                IsHidden = ability.SummonIsHidden,
                TriggerMode = ability.SummonTriggerMode,
                ConsumedAfterTrigger = ability.SummonConsumedAfterTrigger,
                IgnoreOwnerFaction = ability.SummonIgnoreOwnerFaction,
                AuraRadius = ability.AuraRadius,
                AffectsAllies = ability.SummonAffectsAllies,
                Statuses = ability.Statuses
            };
            _battlefieldObjects.Add(obj);
            _hazardPrefabs[obj] = (ability as AbilitySO)?.Visuals?.HazardEffectPrefab;
            Debug.Log($"{caster.DisplayName} places {ability.Name}.");
            RefreshFogOfWar();
        }

        // SIMPLIFICATION, flagged deliberately: this does NOT go through
        // AttackResolver — an inanimate object has no defense stat or
        // crit chance to resolve against. Damage is just the ability's
        // stat-weighted power (AbilityScaling), rounded, minimum 1.
        private void DamageBattlefieldObject(CombatUnit attacker, BattlefieldObject obj, IAbility ability)
        {
            int damage = Math.Max(1, (int)Math.Round(AbilityScaling.Total(attacker.Stats, ability)));

            obj.CurrentHp -= damage;
            Debug.Log($"{attacker.DisplayName} hits {obj.Name} for {damage}.");

            if (obj.CurrentHp <= 0)
            {
                _battlefieldObjects.Remove(obj);
                Debug.Log($"{obj.Name} is destroyed!");
            }
            RefreshFogOfWar();
        }

        private void TickBattlefieldObjects()
        {
            foreach (var expired in _battlefieldObjects.TickDuration())
                Debug.Log($"{expired.Name} fades away.");

            foreach (var obj in _battlefieldObjects.Active.ToList())
            {
                if (obj.TriggerMode != SummonTriggerMode.OnRoundTick) continue;

                foreach (var unit in _battlefieldObjects.UnitsInAuraRange(obj, _unitViews.Keys))
                {
                    foreach (var app in obj.Statuses)
                    {
                        var result = unit.Status.Apply(app, obj.OwnerUnit, _rng);
                        if (result.Succeeded)
                            Debug.Log($"{unit.DisplayName} is affected by {obj.Name} ({app.Id}).");
                    }
                    _unitViews[unit].Refresh();
                }
            }

            RefreshFogOfWar();
        }

        // Optional visual layer: spawns/destroys one plain marker per
        // occupied tile of every currently-visible (non-hidden)
        // BattlefieldObject. No-ops entirely until you assign
        // _battlefieldObjectMarkerPrefab in the Inspector. Swap the
        // Instantiate call for a real BattlefieldObjectView component
        // when you want per-object sprites/tinting/duration display.
        private void RefreshBattlefieldViews()
        {
            var stale = _battlefieldViews.Keys.Where(o => !_battlefieldObjects.Active.Contains(o)).ToList();
            foreach (var obj in stale)
            {
                foreach (var view in _battlefieldViews[obj]) Destroy(view);
                _battlefieldViews.Remove(obj);
                _hazardPrefabs.Remove(obj);
            }

            foreach (var obj in _battlefieldObjects.Visible)
            {
                if (_battlefieldViews.TryGetValue(obj, out var existing))
                {
                    // A following aura keeps its markers but slides them to the owner's new tiles.
                    if (obj.FollowsOwner && existing.Count == obj.Tiles.Count)
                        for (int i = 0; i < existing.Count; i++)
                            if (existing[i] != null)
                                existing[i].transform.position = GridToWorld.ToWorldPosition(obj.Tiles[i]);
                    continue;
                }

                // A per-ability hazard effect wins over the generic marker.
                var prefab = _hazardPrefabs.TryGetValue(obj, out var hazard) && hazard != null
                    ? hazard : _battlefieldObjectMarkerPrefab;
                if (prefab == null) continue;

                var views = new List<GameObject>();
                foreach (var tile in obj.Tiles)
                {
                    var marker = Instantiate(prefab, transform);
                    marker.transform.position = GridToWorld.ToWorldPosition(tile);
                    views.Add(marker);
                }
                _battlefieldViews[obj] = views;
            }
        }

        // The single place fog gets recomputed and every dependent view
        // gets updated: tile shading, which enemies/health bars are
        // shown, danger-zone markers, loot markers, and battlefield
        // object markers. Call after anything that could change what's
        // visible — a unit moves or dies, or a Wall/Cloud appears,
        // vanishes, or is destroyed. Cheap enough to call liberally;
        // see FogOfWar.Recompute.
        private void RefreshFogOfWar()
        {
            var players = _unitViews.Keys.Where(u => u.Faction == Faction.Player);
            _fog.Recompute(players, _sightMap, _map);

            _gridView.ApplyFog(_fog);

            foreach (var unit in _unitViews.Keys)
            {
                // The player's own party is always shown; only the
                // opposing side is gated by current vision — you always
                // know where your own people are.
                bool visible = unit.Faction == Faction.Player || _fog.IsCurrentlyVisible(unit.Position);
                _unitViews[unit].SetFogVisible(visible);
                if (_healthBars.TryGetValue(unit, out var bar)) bar.SetFogVisible(visible);
            }

            RefreshDangerZoneMarkers();
            RefreshLootMarkerVisibility();
            RefreshBattlefieldViews();
            RefreshBattlefieldMarkerVisibility();
        }

        // A loot pile/chest only shows while its tile is currently lit —
        // same rule as an enemy unit. It reappears (not re-triggers
        // anything) the moment it's back in view; nothing is destroyed
        // here, only shown/hidden.
        private void RefreshLootMarkerVisibility()
        {
            foreach (var pair in _lootMarkers)
                pair.Value.SetActive(_fog.IsCurrentlyVisible(pair.Key));

            foreach (var chest in _chests)
                if (chest != null)
                {
                    var renderer = chest.GetComponent<SpriteRenderer>();
                    if (renderer != null) renderer.enabled = _fog.IsCurrentlyVisible(chest.Position);
                }
        }

        // Same idea for totem/wall/cloud markers — each marker's tile is
        // obj.Tiles[i] in the same order RefreshBattlefieldViews created
        // them, so they're zipped by index rather than needing the tile
        // stored on the marker itself.
        private void RefreshBattlefieldMarkerVisibility()
        {
            foreach (var pair in _battlefieldViews)
            {
                var tiles = pair.Key.Tiles;
                var views = pair.Value;
                for (int i = 0; i < views.Count && i < tiles.Count; i++)
                    views[i].SetActive(_fog.IsCurrentlyVisible(tiles[i]));
            }
        }

        private void ResolveAttack(CombatUnit attacker, CombatUnit defender, IAbility ability)
        {
            var result = AttackResolver.Resolve(attacker, defender, ability, _rng);
            bool defenderWasAlive = defender.IsAlive;
            bool attackerWasAlive = attacker.IsAlive;

            // Chain falloff (1 for everything else). A hit that did damage still does at least the minimum.
            int damage = result.Damage;
            if (_chainScale < 1f && damage > 0)
                damage = Mathf.Max(AttackResolver.MinimumDamage, Mathf.RoundToInt(damage * _chainScale));

            var outcome = DamagePipeline.Apply(attacker, defender, damage);

            AlertUnit(defender);
            _unitViews[defender].Refresh();
            _unitViews[attacker].Refresh();

            if (_recordingHits)
            {
                _hits.Add(HitRecord.Damage(_unitViews[defender], defender.Position, outcome.HpLost,
                    outcome.Absorbed, result.IsCrit, defenderWasAlive && !defender.IsAlive));
                if (outcome.Reflected > 0)
                    _hits.Add(HitRecord.Damage(_unitViews[attacker], attacker.Position, outcome.Reflected,
                        0, false, attackerWasAlive && !attacker.IsAlive));
            }

            Debug.Log($"{attacker.DisplayName} uses {ability.Name} on {defender.DisplayName} for {outcome.HpLost} {ability.Kind}{(result.IsCrit ? " (CRIT)" : "")}");
            foreach (var line in outcome.Log) Debug.Log(line);

            if (defenderWasAlive && !defender.IsAlive) HandleDeath(defender, attacker);
            if (attackerWasAlive && !attacker.IsAlive) HandleDeath(attacker);   // died to thorns
        }

        // No revive exists — a dead unit is gone for the rest of the run.
        // Whatever it had equipped drops onto its tile as loot, for either
        // side to reclaim.
        // `killer` is whoever landed the killing blow, or null when nobody
        // did (a poison tick, a trap, ...) — it only matters for XP.
        private void HandleDeath(CombatUnit unit, CombatUnit killer = null)
        {
            Debug.Log($"{unit.DisplayName} has fallen.");

            if (killer != null && killer != unit && killer.IsAlive && killer.Faction != unit.Faction)
                ApplyOnKillPassives(killer);

            foreach (var ended in _battlefieldObjects.RemoveAllOwnedBy(unit))
                Debug.Log($"{unit.DisplayName}'s {ended.Name} fades as they fall.");

            // A natural weapon/armor (claws, thick hide, etc.) never
            // shows up as loot — only real gear does.
            var droppedWeapon = unit.MainHand != null && unit.MainHand.DropsOnDeath
                ? unit.MainHand : null;
            var droppedOffHand = unit.OffHand != null && unit.OffHand.DropsOnDeath
                ? unit.OffHand : null;
            var droppedArmor = unit.Stats.EquippedArmor != null && unit.Stats.EquippedArmor.DropsOnDeath
                ? unit.Stats.EquippedArmor : null;

            LootDrop pile = null;
            if (droppedWeapon != null || droppedOffHand != null || droppedArmor != null)
            {
                pile = new LootDrop(unit.Position, droppedWeapon, droppedArmor);
                pile.AddWeapon(droppedOffHand);
            }

            // Enemies only: roll their extra consumable drop and pay out
            // their XP. (A dead hero has no entry in _enemyKits.)
            if (_enemyKits.TryGetValue(unit, out var kit))
            {
                _enemyKits.Remove(unit);

                if (DropTable.TryRoll(kit.Drops, kit.DropChance, _rng, out var rolled))
                {
                    pile = pile ?? new LootDrop(unit.Position, null, null);
                    if (rolled.Potion != null) pile.AddPotion(rolled.Potion, rolled.Count);
                    else pile.AddScroll(rolled.Scroll, rolled.Count);
                }

                AwardExperience(unit, kit.XpReward, killer);
                if (kit.Role == EnemyRole.Boss) AwardBossGems();
            }

            if (pile != null && !pile.IsEmpty)
            {
                _lootOnGround.Add(pile);
                SpawnLootMarker(unit.Position);
            }

            RefreshFogOfWar();
        }

        private void ApplyOnKillPassives(CombatUnit killer)
        {
            var stats = killer.Stats;
            if (stats.PassiveOnKillHeal > 0) killer.ReceiveHeal(stats.PassiveOnKillHeal);
            if (stats.PassiveOnKillMp > 0) killer.RestoreMp(stats.PassiveOnKillMp);
            foreach (var app in stats.PassiveOnKillStatuses)
                killer.Status.Apply(app, killer, _rng);
            _unitViews[killer].Refresh();
        }

        // The killer earns the full reward; every other LIVING hero earns
        // the party share (numbers live in LevelUpRules). No killer (a
        // status or trap kill), or a killer who isn't a hero, means
        // everyone alive just gets the share. Levels gained bank stat
        // points — spending them is a UI job, so for now this just logs.
        private void AwardExperience(CombatUnit dead, int xpReward, CombatUnit killer)
        {
            if (xpReward <= 0 || _partyMembers == null) return;

            foreach (var hero in _partyMembers)
            {
                if (!hero.IsAlive) continue;

                float multiplier = hero == killer
                    ? LevelUpRules.KillerXpMultiplier
                    : LevelUpRules.PartyShareXpMultiplier;
                int amount = Mathf.Max(1, Mathf.RoundToInt(xpReward * multiplier));

                int levelsGained = hero.Stats.AddExperience(amount);
                Debug.Log($"{hero.DisplayName} gains {amount} XP for {dead.DisplayName} " +
                          $"({hero.Stats.Experience}/{hero.Stats.ExperienceToNextLevel}).");
                if (levelsGained > 0)
                    Debug.Log($"{hero.DisplayName} reached level {hero.Stats.Level}! " +
                              $"{hero.Stats.UnspentPoints} stat point(s) to spend.");
            }

            RefreshLevelUpBadge();
        }

        // The character sheet's "+" button. Free at any time, in or out of
        // combat. Raising max HP/MP also fills the new headroom, so a
        // point spent never leaves a hero looking more wounded than before.
        private void OnSpendPointRequested(int partyIndex, PrimaryStat stat)
        {
            if (_partyMembers == null || partyIndex < 0 || partyIndex >= _partyMembers.Count) return;

            var unit = _partyMembers[partyIndex];
            if (!unit.IsAlive) return;

            int maxHpBefore = unit.Stats.MaxHp;
            int maxMpBefore = unit.Stats.MaxMp;
            if (!unit.Stats.TrySpendPoint(stat)) return;

            unit.Heal(unit.Stats.MaxHp - maxHpBefore);
            unit.RestoreMp(unit.Stats.MaxMp - maxMpBefore);

            if (_unitViews.TryGetValue(unit, out var view)) view.Refresh();
            _inventoryPanel.Refresh();   // equip requirements may now be met
            if (_characterSheet != null) _characterSheet.Refresh();
            RefreshLevelUpBadge();
        }

        private void RefreshLevelUpBadge()
        {
            if (_levelUpBadge == null || _partyMembers == null) return;
            _levelUpBadge.SetActive(_partyMembers.Any(u => u.IsAlive && u.Stats.UnspentPoints > 0));
        }

        // Every living, un-alerted enemy's detection radius, shown as a
        // tinted overlay — a separate object per tile, not a change to
        // TileView's own color, so it visually blends with whatever
        // move/attack highlight is already on that tile rather than
        // fighting it for the same slot. Matches CanSense exactly,
        // line-of-sight included — a tile behind a wall won't show as
        // dangerous even if it's within raw radius, since it genuinely
        // isn't anymore. Only shows on walkable tiles, since those are
        // the only ones a player could ever actually stand on.
        private void RefreshDangerZoneMarkers()
        {
            var dangerTiles = new HashSet<GridPosition>();
            foreach (var enemy in _unitViews.Keys)
            {
                if (enemy.Faction != Faction.Enemy || !enemy.IsAlive || enemy.IsAlerted) continue;
                if (!_fog.IsCurrentlyVisible(enemy.Position)) continue; // can't see it, can't see its danger zone
                foreach (var tile in TilesWithinRadius(enemy.Position, enemy.DetectionRadius))
                    // Only tiles the party has already seen: otherwise the overlay
                    // would reveal unexplored floor (and the room's shape) early.
                    if (_fog.IsExplored(tile) && _map.IsWalkable(tile) && LineOfSight.HasClearPath(enemy.Position, tile, _sightMap))
                        dangerTiles.Add(tile);
            }

            var stale = _dangerZoneMarkers.Keys.Where(pos => !dangerTiles.Contains(pos)).ToList();
            foreach (var pos in stale)
            {
                Destroy(_dangerZoneMarkers[pos]);
                _dangerZoneMarkers.Remove(pos);
            }

            if (_dangerZoneMarkerPrefab == null) return;
            foreach (var pos in dangerTiles)
            {
                if (_dangerZoneMarkers.ContainsKey(pos)) continue;
                var marker = Instantiate(_dangerZoneMarkerPrefab, transform);
                marker.transform.position = GridToWorld.ToWorldPosition(pos);
                _dangerZoneMarkers[pos] = marker;
            }
        }

        private static IEnumerable<GridPosition> TilesWithinRadius(GridPosition center, int radius)
        {
            for (int dx = -radius; dx <= radius; dx++)
                for (int dy = -radius; dy <= radius; dy++)
                    if (System.Math.Abs(dx) + System.Math.Abs(dy) <= radius)
                        yield return new GridPosition(center.X + dx, center.Y + dy);
        }

        private void SpawnLootMarker(GridPosition position)
        {
            if (_lootMarkerPrefab == null) return;
            var marker = Instantiate(_lootMarkerPrefab, transform);
            marker.transform.position = GridToWorld.ToWorldPosition(position);
            _lootMarkers[position] = marker;
        }

        private void RemoveLootMarker(GridPosition position)
        {
            if (_lootMarkers.TryGetValue(position, out var marker))
            {
                Destroy(marker);
                _lootMarkers.Remove(position);
            }
        }

        // Every corpse pile and chest the current unit is close enough
        // to loot right now, filtered to ones that actually still have
        // something in them. A pile needs the unit standing exactly on
        // it (InteractionRadius 0); a chest can be looted from an
        // adjacent tile too (InteractionRadius 1).
        private List<ILootContainer> GetLootableContainersInRange(CombatUnit unit)
        {
            var result = new List<ILootContainer>();

            foreach (var drop in _lootOnGround)
                if (!drop.IsEmpty && unit.Position.ManhattanDistance(drop.Position) <= drop.InteractionRadius)
                    result.Add(drop);

            foreach (var chest in _chests)
                if (chest != null && !chest.IsEmpty
                    && unit.Position.ManhattanDistance(chest.Position) <= chest.InteractionRadius)
                    result.Add(chest);

            return result;
        }

        // Shows/hides the Loot button for whoever's turn it currently
        // is — called once at the start of a player's turn. Doesn't need
        // rechecking mid-turn: moving ends the turn immediately (one
        // action per turn), so the next chance to loot is always at the
        // start of a turn, after BeginTurn has already run this.
        private void RefreshLootAvailability(CombatUnit unit)
        {
            if (_lootToggleButton != null)
                _lootToggleButton.SetActive(GetLootableContainersInRange(unit).Count > 0);
        }

        private void OnLootWeaponTakeRequested(ILootContainer container, IWeapon weapon)
        {
            if (!CanPayInCombat(LootCostActions)) return;
            container.TakeWeapon(weapon);
            _inventory.AddWeapon(weapon);
            Debug.Log($"Looted {weapon.Name}.");
            CleanUpIfEmpty(container);
            ResolveLootCost();
        }

        private void OnLootArmorTakeRequested(ILootContainer container, IArmor armor)
        {
            if (!CanPayInCombat(LootCostActions)) return;
            container.TakeArmor(armor);
            _inventory.AddArmor(armor);
            Debug.Log($"Looted {armor.Name}.");
            CleanUpIfEmpty(container);
            ResolveLootCost();
        }

        private void OnLootPotionTakeRequested(ILootContainer container, IPotion potion)
        {
            if (!CanPayInCombat(LootCostActions)) return;
            container.TakePotion(potion);
            _inventory.AddPotion(potion);
            Debug.Log($"Looted {potion.Name}.");
            CleanUpIfEmpty(container);
            ResolveLootCost();
        }

        private void OnLootScrollTakeRequested(ILootContainer container, IScroll scroll)
        {
            if (!CanPayInCombat(LootCostActions)) return;
            container.TakeScroll(scroll);
            _inventory.AddScroll(scroll);
            Debug.Log($"Looted {scroll.Name}.");
            CleanUpIfEmpty(container);
            ResolveLootCost();
        }

        // Grabs everything from every in-range container in one go.
        // Snapshots each collection with ToList() first since taking
        // mutates the very list/dictionary being iterated.
        private void OnTakeAllLootRequested()
        {
            if (!CanPayInCombat(LootCostActions)) return;
            foreach (var container in GetLootableContainersInRange(_battle.CurrentUnit))
            {
                foreach (var weapon in container.Weapons.ToList())
                {
                    container.TakeWeapon(weapon);
                    _inventory.AddWeapon(weapon);
                }
                foreach (var armor in container.Armors.ToList())
                {
                    container.TakeArmor(armor);
                    _inventory.AddArmor(armor);
                }
                foreach (var pair in container.Potions.ToList())
                    for (int i = 0; i < pair.Value; i++)
                    {
                        container.TakePotion(pair.Key);
                        _inventory.AddPotion(pair.Key);
                    }
                foreach (var pair in container.Scrolls.ToList())
                    for (int i = 0; i < pair.Value; i++)
                    {
                        container.TakeScroll(pair.Key);
                        _inventory.AddScroll(pair.Key);
                    }
                CleanUpIfEmpty(container);
            }

            Debug.Log("Looted everything in range.");
            ResolveLootCost();
        }

        private void OnLootWindowCloseRequested()
        {
            if (_lootWindow != null) _lootWindow.Hide();
        }

        // An emptied corpse pile disappears from the ground entirely
        // (and its marker with it) — an emptied chest just stays put
        // with nothing left to offer, since it's a piece of the scene,
        // not something that was ever going to be removed.
        private void CleanUpIfEmpty(ILootContainer container)
        {
            if (!container.IsEmpty) return;
            if (container is LootDrop drop)
            {
                _lootOnGround.Remove(drop);
                RemoveLootMarker(drop.Position);
            }
        }

        // Matches equip/potion/scroll precedent exactly: free to loot
        // out of combat, but once any enemy is alerted, taking something
        // (including via Take All) costs the current hero an action like
        // any other, and the window closes. That means each
        // individual take can end the turn mid-combat, same as equip
        // today — if you'd rather the whole visit be one action (grab
        // several things, pay once on close), this is the spot to change.
        private void ResolveLootCost()
        {
            if (IsInCombat())
            {
                if (_lootWindow != null) _lootWindow.Hide();
                PayInCombat(LootCostActions);
                AfterHeroAction();
            }
            else
            {
                var unit = _battle.CurrentUnit;
                RefreshLootAvailability(unit);
                if (_lootWindow != null) _lootWindow.Refresh(GetLootableContainersInRange(unit), unit.Stats);
            }
        }

        // Single entry point for alerting a unit — marks it alerted, then
        // wakes any nearby allies within its alert radius (transitively).
        // A no-op if the unit is already alerted, so this is safe to call
        // repeatedly without re-triggering propagation every turn.
        private void AlertUnit(CombatUnit unit)
        {
            if (unit.IsAlerted) return;
            unit.Alert();
            AlertPropagation.PropagateFrom(unit, _unitViews.Keys);
        }

        // Players choose between a weapon's abilities via the ability
        // bar; enemies always use the first ability (see
        // GetEnemyActiveAbility), since they have no UI and don't need
        // one yet.
        private IAbility GetSelectedWeaponAbility(CombatUnit unit)
        {
            var abilities = unit.WeaponAbilities;
            if (abilities.Count == 0) return null;
            int index = Mathf.Clamp(_selectedAbilityIndex, 0, abilities.Count - 1);
            return abilities[index];
        }

        // Counts as "an action in progress" so EndTurn waits for it, same
        // as a walk (see EndTurn / _movesInProgress).
        private IEnumerator TrackedAction(IEnumerator inner)
        {
            _movesInProgress++;
            try { yield return StartCoroutine(inner); }
            finally { _movesInProgress--; }
        }

        // One attack, start to finish: pull back -> snap -> projectile ->
        // the ability's actual effect (damage/heal/summon) lands, with
        // impact effects, at that moment. Unseen attacks (fogged attacker
        // AND fogged target) skip the visuals and just resolve.
        // chainPath is the player's picks for a Chain ability; null means jump
        // automatically (enemies).
        private IEnumerator PerformAbility(CombatUnit attacker, IAbility ability, GridPosition impactTile,
                                           IReadOnlyList<GridPosition> chainPath = null)
        {
            // Includes self-cast chains (not aimed hop by hop, so they auto-jump).
            if (ability.AreaShape == AttackShape.Chain && ability.EffectKind != EffectKind.Summon)
            {
                yield return StartCoroutine(PerformChain(attacker, ability, impactTile, chainPath));
                yield break;
            }

            var visuals = (ability as AbilitySO)?.Visuals;
            bool show = visuals != null && (attacker.Faction == Faction.Player
                || _fog.IsCurrentlyVisible(attacker.Position) || _fog.IsCurrentlyVisible(impactTile));

            if (show)
            {
                var from = GridToWorld.ToWorldPosition(attacker.Position);
                var to = GridToWorld.ToWorldPosition(impactTile);

                // The slash/pierce appears as the glyph snaps forward (or
                // right away if this ability doesn't lunge).
                Action slash = visuals.MeleeEffectPrefab != null
                    ? () => PlayMeleeEffect(visuals, from, to)
                    : (Action)null;

                if (visuals.Gathers)
                    yield return PlayGather(visuals, from, to);

                if (visuals.Lunges)
                {
                    // After a gather the caster is already "charged", so the pull-back is just a short coil.
                    float pullBack = visuals.Gathers ? Mathf.Min(visuals.WindUpSeconds, 0.12f) : visuals.WindUpSeconds;
                    yield return _unitViews[attacker].PlayAttack(to - from, pullBack, slash);
                }
                else
                    slash?.Invoke();

                if (visuals.ProjectilePrefab != null && !attacker.Position.Equals(impactTile))
                    yield return FlyProjectile(visuals, from, to);
            }

            _hits.Clear();
            _recordingHits = true;
            ExecuteAbilityAt(attacker, ability, impactTile);   // damage / heal / summon lands here
            _recordingHits = false;

            // Hit stop, shake, numbers, sound: once per ability, however many targets it hit.
            if (show && _hitFeedback != null && _hits.Count > 0)
            {
                _hits.RemoveAll(h => !_fog.IsCurrentlyVisible(h.Tile));
                var landed = _hits.ToArray();
                _hits.Clear();
                if (landed.Length > 0)
                    yield return _hitFeedback.Play(visuals, landed, GridToWorld.ToWorldPosition(attacker.Position), HitOrigin(attacker, ability, impactTile));
            }

            if (show && (visuals.ImpactEffectPrefab != null || visuals.AreaEffectPrefab != null))
                yield return new WaitForSeconds(GameSettings.CombatSeconds(visuals.ImpactHoldSeconds));

            yield return StartCoroutine(PlayPendingPushes(attacker, ability));
        }

        private static Vector3 HitOrigin(CombatUnit attacker, IAbility ability, GridPosition impactTile)
        {
            bool fromImpact = ability.AreaShape == AttackShape.Blast
                           || ability.AreaShape == AttackShape.Ring
                           || ability.AreaShape == AttackShape.Cross;
            return GridToWorld.ToWorldPosition(fromImpact ? impactTile : attacker.Position);
        }

        // Plays the gather prefab on the caster for as long as its particle
        // systems run, then stops emission so the leftovers fade while the
        // ability fires.
        private IEnumerator PlayGather(AbilityVisuals v, Vector3 from, Vector3 to)
        {
            if (GameSettings.FastCombat) yield break;   // Fast Combat skips the charge-up entirely
            float seconds = v.GatherSeconds;
            if (v.GatherEffectPrefab == null)
            {
                if (seconds > 0f) yield return new WaitForSeconds(seconds);
                yield break;
            }

            var direction = to - from;
            var position = from;
            var rotation = Quaternion.identity;
            if (direction.sqrMagnitude > 0.0001f)
            {
                position += direction.normalized * (v.GatherOffsetTiles * UnitView.TileWorldSize());
                rotation = FacingRotation(direction);
            }

            var fx = Instantiate(v.GatherEffectPrefab, position, rotation * v.GatherEffectPrefab.transform.rotation, transform);
            yield return new WaitForSeconds(seconds);

            if (fx == null) yield break;
            foreach (var ps in fx.GetComponentsInChildren<ParticleSystem>()) ps.Stop();
            Destroy(fx, v.GatherTailSeconds + 0.5f);
        }

        private IEnumerator FlyProjectile(AbilityVisuals visuals, Vector3 from, Vector3 to)
        {
            var authored = visuals.ProjectilePrefab.transform.rotation;
            var projectile = Instantiate(visuals.ProjectilePrefab, from, authored, transform);
            var direction = to - from;
            if (direction.sqrMagnitude > 0.0001f) projectile.transform.rotation = FacingRotation(direction) * authored;

            float speed = visuals.ProjectileTilesPerSecond * UnitView.TileWorldSize() * GameSettings.CombatSpeed;
            while (projectile != null && projectile.transform.position != to)
            {
                projectile.transform.position = Vector3.MoveTowards(
                    projectile.transform.position, to, speed * Time.deltaTime);
                yield return null;
            }
            if (projectile == null) yield break;

            // Hide the projectile's body at once; only particle/trail effects get to fade out.
            foreach (var r in projectile.GetComponentsInChildren<Renderer>())
                if (!(r is ParticleSystemRenderer) && !(r is TrailRenderer)) r.enabled = false;

            var stopMode = visuals.ProjectileFadeSeconds <= 0f
                ? ParticleSystemStopBehavior.StopEmittingAndClear   // gone instantly
                : ParticleSystemStopBehavior.StopEmitting;          // let existing particles finish
            foreach (var ps in projectile.GetComponentsInChildren<ParticleSystem>())
                ps.Stop(true, stopMode);

            Destroy(projectile, visuals.ProjectileFadeSeconds);
        }

        // Rotates an effect authored facing RIGHT (+X) to point along `direction`.
        private static Quaternion FacingRotation(Vector3 direction)
            => Quaternion.Euler(0f, 0f, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg);

        private void SpawnEffect(GameObject prefab, GridPosition tile, float lifetime, Quaternion? rotation = null)
        {
            if (prefab == null || !_fog.IsCurrentlyVisible(tile)) return;   // unseen tiles stay unseen
            SpawnEffectAt(prefab, GridToWorld.ToWorldPosition(tile), rotation ?? Quaternion.identity, lifetime);
        }

        private void SpawnEffectAt(GameObject prefab, Vector3 worldPosition, Quaternion rotation, float lifetime)
        {
            // Compose with the prefab's own rotation so however it was
            // authored (root, child, or Shape module) is preserved.
            var fx = Instantiate(prefab, worldPosition, rotation * prefab.transform.rotation, transform);
            Destroy(fx, lifetime);
        }

        // Slash / pierce: placed along the attacker -> target line and
        // rotated to point down it, so it always looks like it comes
        // from the attacker. Capped at the target's distance.
        private void PlayMeleeEffect(AbilityVisuals v, Vector3 from, Vector3 to)
        {
            var direction = to - from;
            if (v.MeleeEffectPrefab == null || direction.sqrMagnitude < 0.0001f) return;

            float offset = Mathf.Min(v.MeleeEffectOffsetTiles * UnitView.TileWorldSize(), direction.magnitude);
            SpawnEffectAt(v.MeleeEffectPrefab, from + direction.normalized * offset,
                FacingRotation(direction), v.EffectLifetime);
        }

        private void PlayImpactEffect(CombatUnit attacker, IAbility ability, GridPosition tile)
        {
            var v = (ability as AbilitySO)?.Visuals;
            if (v == null) return;

            Quaternion? rotation = null;
            if (v.ImpactMatchesRecoil)
            {
                // Same direction HitFeedback knocks the unit back: away from
                // the hit's origin, or away from the caster if dead center.
                var pos = GridToWorld.ToWorldPosition(tile);
                var away = pos - (_hopOrigin ?? HitOrigin(attacker, ability, _currentImpactTile));
                if (away.sqrMagnitude < 0.0001f) away = pos - GridToWorld.ToWorldPosition(attacker.Position);
                if (away.sqrMagnitude > 0.0001f) rotation = FacingRotation(away);
            }
            else if (v.OrientImpactToAttack)
            {
                var direction = GridToWorld.ToWorldPosition(tile) - (_hopOrigin ?? GridToWorld.ToWorldPosition(attacker.Position));
                if (direction.sqrMagnitude > 0.0001f) rotation = FacingRotation(direction);
            }
            SpawnEffect(v.ImpactEffectPrefab, tile, v.EffectLifetime, rotation);

            // Let the sparks leave the target's collider before it can block them.
            var hitUnit = FindLivingUnitAt(tile);
            if (hitUnit != null && _unitViews.TryGetValue(hitUnit, out var hitView))
                StartCoroutine(PauseColliders(hitView, 0.15f));
        }

        // Scaled time on purpose: particles freeze during hit stop (timeScale 0),
        // so the collider must stay off for the same frozen time.
        private IEnumerator PauseColliders(UnitView view, float seconds)
        {
            var colliders = view.GetComponentsInChildren<Collider2D>();
            foreach (var c in colliders) c.enabled = false;
            yield return new WaitForSeconds(seconds);
            foreach (var c in colliders) if (c != null) c.enabled = true;
        }

        private void PlayAreaEffect(CombatUnit attacker, IAbility ability, GridPosition impactTile)
        {
            var v = (ability as AbilitySO)?.Visuals;
            if (v == null || v.AreaEffectPrefab == null) return;

            if (v.AreaEffectOnEveryTile)
                foreach (var tile in AreaOfEffect.GetAffectedTiles(
                    attacker.Position, impactTile, ability.AreaShape, ability.AreaRadius))
                    SpawnEffect(v.AreaEffectPrefab, tile, v.EffectLifetime);
            else
                SpawnEffect(v.AreaEffectPrefab, impactTile, v.EffectLifetime);
        }

        private IEnumerator FlushSwarm()
        {
            _endTurnPending = true;   // locks input while the group plays out
            _swarmReserved.Clear();
            foreach (var v in _unitViews.Values) v.SetHighlighted(false);

            yield return StartCoroutine(WalkSwarm(_swarmMoves));       // 1) all moves together

            foreach (var (unit, run) in _swarmAttacks.ToList())        // 2) attacks, one by one
                if (unit.IsAlive) yield return StartCoroutine(run);

            if (_swarmAfterMoves.Count > 0)                            // 2b) ranged enemies back away
                yield return StartCoroutine(WalkSwarm(_swarmAfterMoves));

            foreach (var unit in _swarmEnded) FinishTurnTick(unit);    // 3) end-of-turn ticks

            _swarmMoves.Clear();
            _swarmAfterMoves.Clear();
            _swarmAttacks.Clear();
            _swarmEnded.Clear();
            _endTurnPending = false;

            _battle.ReevaluateOutcome();
            while (_battle.Outcome == BattleOutcome.InProgress && !_battle.CurrentUnit.IsAlive)
                _battle.EndCurrentTurn();
            BeginTurn();
        }

        private IEnumerator WalkSwarm(List<SwarmMove> moves)
        {
            // Once-per-move effects, nearest-to-the-party first.
            foreach (var m in moves)
            {
                var moveTick = m.Unit.Status.OnMoved();
                foreach (var line in moveTick.Log) Debug.Log(line);
                if (moveTick.OwnerDied)
                {
                    _unitViews[m.Unit].Refresh();
                    HandleDeath(m.Unit);
                    m.Stopped = true;
                    continue;
                }
                foreach (var ended in _battlefieldObjects.RemoveOwnedByMovement(m.Unit))
                    Debug.Log($"{m.Unit.DisplayName}'s {ended.Name} fades as they move.");
            }

            int maxSteps = moves.Count == 0 ? 0 : moves.Max(m => m.Path.Count);
            for (int i = 0; i < maxSteps; i++)
            {
                // Everyone slides one tile at the same time...
                foreach (var m in moves)
                    if (!m.Stopped && i < m.Path.Count && m.Unit.IsAlive)
                        _unitViews[m.Unit].StepTo(m.Path[i]);

                while (moves.Any(m => _unitViews[m.Unit].IsMoving)) yield return null;

                // ...then the game state catches up, nearest-to-the-party first.
                foreach (var m in moves)
                {
                    if (m.Stopped || i >= m.Path.Count || !m.Unit.IsAlive) continue;

                    var tile = m.Path[i];
                    var view = _unitViews[m.Unit];
                    var blocker = FindLivingUnitAt(tile);
                    if (blocker != null && blocker != m.Unit)   // someone's in the way: stop here
                    {
                        m.Stopped = true;
                        view.Refresh();                         // snaps the glyph back
                        continue;
                    }

                    m.Unit.Position = tile;
                    view.Refresh();
                    ResolveBattlefieldEntry(m.Unit, tile);      // traps + fog, per tile
                    if (!m.Unit.IsAlive || !m.Unit.Status.CanMove) m.Stopped = true;
                }
            }
        }

        // ---- Chain execution ----------------------------------------------
        // The units a chain will hit, in order. A player's path is just their
        // picks; an enemy starts at impactTile and takes the nearest jump each time.
        private List<CombatUnit> BuildChainTargets(CombatUnit attacker, IAbility ability,
            GridPosition firstTile, IReadOnlyList<GridPosition> path)
        {
            var result = new List<CombatUnit>();

            if (path != null)
            {
                foreach (var tile in path)
                {
                    var unit = FindLivingUnitAt(tile);
                    if (unit != null) result.Add(unit);
                }
                return result;
            }

            var current = FindLivingUnitAt(firstTile);
            if (current == null || !AbilityTargeting.Affects(ability, current.Faction == attacker.Faction)) return result;
            result.Add(current);

            var taken = new List<GridPosition> { current.Position };
            for (int jump = 0; jump < ability.AreaRadius; jump++)
            {
                var from = current.Position;
                var next = ChainCandidates(attacker, ability, from, taken)
                    .OrderBy(u => u.Position.StepDistance(from))
                    .FirstOrDefault();
                if (next == null) break;
                result.Add(next);
                taken.Add(next.Position);
                current = next;
            }
            return result;
        }

        // PerformAbility, one hop at a time: wind up once, then for each target
        // fly from the previous point and land the hit. Cost, cooldown and any
        // pushes happen once per cast, not once per hop.
        private IEnumerator PerformChain(CombatUnit attacker, IAbility ability,
            GridPosition firstTile, IReadOnlyList<GridPosition> path)
        {
            var visuals = (ability as AbilitySO)?.Visuals;
            var targets = BuildChainTargets(attacker, ability, firstTile, path);
            bool show = visuals != null && (attacker.Faction == Faction.Player
                || _fog.IsCurrentlyVisible(attacker.Position) || _fog.IsCurrentlyVisible(firstTile));

            attacker.TriggerCooldown(ability);
            attacker.SpendMp(ability.MpCost);
            if (targets.Count == 0) yield break;

            var from = GridToWorld.ToWorldPosition(attacker.Position);
            if (show)
            {
                var to = GridToWorld.ToWorldPosition(targets[0].Position);
                Action slash = visuals.MeleeEffectPrefab != null
                    ? () => PlayMeleeEffect(visuals, from, to)
                    : (Action)null;

                if (visuals.Gathers)
                    yield return PlayGather(visuals, from, to);

                if (visuals.Lunges)
                {
                    float pullBack = visuals.Gathers ? Mathf.Min(visuals.WindUpSeconds, 0.12f) : visuals.WindUpSeconds;
                    yield return _unitViews[attacker].PlayAttack(to - from, pullBack, slash);
                }
                else
                    slash?.Invoke();
            }

            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                if (!target.IsAlive) continue;
                var tile = target.Position;
                var to = GridToWorld.ToWorldPosition(tile);
                bool showHop = show && (attacker.Faction == Faction.Player || _fog.IsCurrentlyVisible(tile));

                if (showHop && from != to)
                {
                    PlayChainArc(visuals, from, to);
                    if (visuals.ProjectilePrefab != null)
                        yield return FlyProjectile(visuals, from, to);
                }

                _currentImpactTile = tile;
                _hopOrigin = from;                                  // sparks fly away from the previous point
                _chainScale = Mathf.Pow(ability.ChainFalloff, i);   // first hit is full power
                _hits.Clear();
                _recordingHits = true;
                ApplyAbilityEffect(attacker, target, ability);
                _recordingHits = false;
                _chainScale = 1f;
                _hopOrigin = null;

                if (showHop && _hitFeedback != null && _hits.Count > 0)
                {
                    _hits.RemoveAll(h => !_fog.IsCurrentlyVisible(h.Tile));
                    var landed = _hits.ToArray();
                    _hits.Clear();
                    if (landed.Length > 0)
                        yield return _hitFeedback.Play(visuals, landed, GridToWorld.ToWorldPosition(attacker.Position), from);
                }

                from = to;
            }

            if (show && (visuals.ImpactEffectPrefab != null || visuals.AreaEffectPrefab != null))
                yield return new WaitForSeconds(GameSettings.CombatSeconds(visuals.ImpactHoldSeconds));

            yield return StartCoroutine(PlayPendingPushes(attacker, ability));
        }

        // Optional line between two hop points (see ChainArc).
        private void PlayChainArc(AbilityVisuals v, Vector3 from, Vector3 to)
        {
            if (v.ChainArcPrefab == null) return;
            var go = Instantiate(v.ChainArcPrefab, transform);
            var arc = go.GetComponent<ChainArc>();
            if (arc != null) arc.Show(from, to);
            Destroy(go, v.EffectLifetime);
        }

        private IEnumerable<CombatUnit> ChainCandidates(
    CombatUnit caster, IAbility ability, GridPosition from, ICollection<GridPosition> alreadyHit)
        {
            bool targetsAllies = AbilityTargeting.TargetsAllies(ability);
            return _unitViews.Keys.Where(u => u.IsAlive
                && !alreadyHit.Contains(u.Position)
                && (targetsAllies ? u.Faction == caster.Faction : u.Faction != caster.Faction)
                && AbilityTargeting.Affects(ability, u.Faction == caster.Faction)
                && u.Position.IsWithinRange(from, RangeOf(caster, ability))
                && LineOfSight.HasClearPath(from, u.Position, _sightMap));
        }

        private List<GridPosition> GetChainTargetTiles(CombatUnit caster, IAbility ability)
        {
            if (_chainPicks.Count == 0)   // first pick: range + LOS from the caster, living units only
                return GetSingleTargetTiles(caster, ability)
                    .Where(t => FindLivingUnitAt(t) != null).ToList();

            var last = _chainPicks[_chainPicks.Count - 1];
            return ChainCandidates(caster, ability, last, _chainPicks)
                .Select(u => u.Position).ToList();
        }

        private void EndTurnNow()
        {
            var ending = _battle.CurrentUnit;
            if (ending != null && ending.Faction == Faction.Enemy)
            {
                _swarmEnded.Add(ending);
                _swarmRound = _battle.RoundNumber;
            }
            else if (ending != null)
            {
                FinishTurnTick(ending);
            }

            _battle.EndCurrentTurn();
            BeginTurn();
        }

        private void FinishTurnTick(CombatUnit ending)
        {
            bool wasAlive = ending.IsAlive;
            var endTick = ending.Status.OnTurnEnd();
            ending.ReceiveHeal(ending.Stats.PassiveHPRegen);
            ending.RestoreMp(ending.Stats.PassiveMpRegen);
            ApplyEndOfTurnAura(ending);
            ApplyEndOfTurnAuraHeal(ending);
            foreach (var line in endTick.Log) Debug.Log(line);
            if (wasAlive && !ending.IsAlive)
            {
                _unitViews[ending].Refresh();
                HandleDeath(ending);
            }
        }

        private void ApplyEndOfTurnAura(CombatUnit unit)
        {
            int damage = unit.Stats.PassiveAuraDamage;
            int range = unit.Stats.PassiveAuraRange;
            if (!unit.IsAlive || damage <= 0 || range <= 0) return;

            foreach (var other in _unitViews.Keys.ToList())
            {
                if (!other.IsAlive || other.Faction == unit.Faction) continue;
                if (!unit.Position.IsWithinRange(other.Position, range)) continue;

                other.ApplyDamage(damage, out _);
                Debug.Log($"{unit.DisplayName}'s aura hurts {other.DisplayName} for {damage}.");
                _unitViews[other].Refresh();
                if (!other.IsAlive) HandleDeath(other, unit);
            }
        }

        private void ApplyEndOfTurnAuraHeal(CombatUnit unit)
        {
            int amount = unit.Stats.PassiveAuraHeal;
            int range = unit.Stats.PassiveAuraHealRange;
            if (!unit.IsAlive || amount <= 0 || range <= 0) return;

            foreach (var ally in _unitViews.Keys.ToList())
            {
                if (ally == unit || !ally.IsAlive || ally.Faction != unit.Faction) continue;
                if (!unit.Position.IsWithinRange(ally.Position, range)) continue;

                ally.ReceiveHeal(amount);
                Debug.Log($"{unit.DisplayName}'s aura heals {ally.DisplayName} for {amount}.");
                _unitViews[ally].Refresh();
            }
        }

        // Enemy flow: the current enemy is finished. (Heroes go through
        // AfterHeroAction instead; a stray call during the hero phase is
        // routed there so it can never skip the enemy bookkeeping.)
        private void EndTurn()
        {
            ClearPathPreview();
            if (_battle != null && _battle.Phase == TurnPhase.Hero) { AfterHeroAction(); return; }
            if (_endTurnPending) return;
            if (_movesInProgress > 0) { StartCoroutine(EndTurnAfterMovement()); return; }
            EndTurnNow();
        }

        private IEnumerator EndTurnAfterMovement()
        {
            _endTurnPending = true;
            while (_movesInProgress > 0) yield return null;
            _endTurnPending = false;
            EndTurnNow();
        }
    }
}
