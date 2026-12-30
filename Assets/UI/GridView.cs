using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using DungeonTower.Combat;
using DungeonTower.Core;
using DungeonTower.Generation;

namespace DungeonTower.UI
{
    /// <summary>
    /// Spawns one TileView per tile in a DungeonMap. Assign a prefab with
    /// a SpriteRenderer, a Collider2D, and TileView attached.
    /// </summary>
    public sealed class GridView : MonoBehaviour
    {
        [SerializeField] private TileView _tilePrefab;

        private readonly Dictionary<GridPosition, TileView> _tiles = new Dictionary<GridPosition, TileView>();

        // Remembered so SetPreviewOverlay/ClearPreviewOverlay can restore
        // the base Move/Attack highlight without the caller having to
        // resupply it every frame while hovering.
        private IEnumerable<GridPosition> _lastMovePositions = Enumerable.Empty<GridPosition>();
        private IEnumerable<GridPosition> _lastAttackPositions = Enumerable.Empty<GridPosition>();

        public void BuildFrom(DungeonMap map)
        {
            for (int x = 0; x < map.Width; x++)
            {
                for (int y = 0; y < map.Height; y++)
                {
                    var pos = new GridPosition(x, y);
                    var tile = Instantiate(_tilePrefab, transform);
                    tile.transform.position = GridToWorld.ToWorldPosition(pos);
                    tile.Initialize(pos, map.GetTile(pos), map.IsDoorOpen(pos));
                    if (map.GetTile(pos) == TileType.Wall) tile.gameObject.layer = LayerMask.NameToLayer("Walls");
                    _tiles[pos] = tile;
                }
            }
        }

        /// <summary>The sorting order of the dungeon's tiles, so room art can be drawn just under it.</summary>
        public int TileSortingOrder
        {
            get
            {
                var sprite = _tilePrefab != null ? _tilePrefab.GetComponent<SpriteRenderer>() : null;
                return sprite != null ? sprite.sortingOrder : 0;
            }
        }

        /// <summary>
        /// Makes these tiles see-through so hand-drawn room art shows underneath.
        /// Doors keep their own look, so the doorway is always visible.
        /// </summary>
        public void OverlayWithArt(IEnumerable<GridPosition> cells, DungeonMap map)
        {
            foreach (var cell in cells)
            {
                if (!_tiles.TryGetValue(cell, out var tile)) continue;
                if (map.GetTile(cell) == TileType.Door) continue;
                tile.SetArtOverlay(true);
            }
        }

        public void SetDoorOpen(GridPosition position, bool open)
        {
            if (_tiles.TryGetValue(position, out var tile))
                tile.SetDoorOpen(open);
        }

        // One TileView.SetFog call per tile, driven by the given
        // FogOfWar's current state. Call after FogOfWar.Recompute — this
        // only reads it, never recomputes anything itself.
        public void ApplyFog(FogOfWar fog)
        {
            foreach (var pair in _tiles)
            {
                var state = fog.IsCurrentlyVisible(pair.Key) ? TileView.FogState.Visible
                    : fog.IsExplored(pair.Key) ? TileView.FogState.Explored
                    : TileView.FogState.Hidden;
                pair.Value.SetFog(state);
            }
        }

        public void SetHighlights(IEnumerable<GridPosition> movePositions, IEnumerable<GridPosition> attackPositions)
        {
            _lastMovePositions = movePositions ?? Enumerable.Empty<GridPosition>();
            _lastAttackPositions = attackPositions ?? Enumerable.Empty<GridPosition>();
            ApplyBaseHighlights();
        }

        // Temporarily layers the AoE footprint preview on top of whatever
        // base highlight is currently showing — call again each frame
        // while hovering, and ClearPreviewOverlay (or SetHighlights)
        // once the hover ends.
        public void SetPreviewOverlay(IEnumerable<GridPosition> previewPositions)
        {
            ApplyBaseHighlights();
            foreach (var pos in previewPositions)
                if (_tiles.TryGetValue(pos, out var tile))
                    tile.SetHighlighted(TileView.HighlightState.Preview);
        }

        public void ClearPreviewOverlay() => ApplyBaseHighlights();

        public void ClearHighlights()
        {
            _lastMovePositions = Enumerable.Empty<GridPosition>();
            _lastAttackPositions = Enumerable.Empty<GridPosition>();
            foreach (var tile in _tiles.Values)
                tile.SetHighlighted(TileView.HighlightState.None);
        }

        private void ApplyBaseHighlights()
        {
            foreach (var tile in _tiles.Values)
                tile.SetHighlighted(TileView.HighlightState.None);
            foreach (var pos in _lastMovePositions)
                if (_tiles.TryGetValue(pos, out var tile))
                    tile.SetHighlighted(TileView.HighlightState.Move);
            foreach (var pos in _lastAttackPositions)
                if (_tiles.TryGetValue(pos, out var tile))
                    tile.SetHighlighted(TileView.HighlightState.Attack);
        }
    }
}
