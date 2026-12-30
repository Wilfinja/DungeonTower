using System.Collections.Generic;
using DungeonTower.Core;
using DungeonTower.Generation;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace DungeonTower.UI
{
    /// <summary>
    /// The root of a hand-made room prefab. Paint the room on two Tilemaps:
    ///   Floor - every tile the party can walk on. This IS the room's shape.
    ///   Walls - wall art around and inside the room (solid, blocks sight).
    /// then drop RoomMarker objects for doorways, chests, enemies, the party's
    /// start and the stairs. The game reads the tilemaps to build the room,
    /// draws your art over the dungeon's plain tiles, and places the markers.
    ///
    /// Rules: the Grid's cell size must be 1 x 1. Every marker must sit on a
    /// Floor tile. Leave the tile just outside a doorway empty on the Walls
    /// tilemap (that's where the door goes).
    /// </summary>
    public sealed class PresetRoom : MonoBehaviour
    {
        [Tooltip("Tilemap holding the walkable floor.")]
        [SerializeField] private Tilemap _floor;
        [Tooltip("Tilemap holding wall art. Anything not on Floor is a wall in the dungeon.")]
        [SerializeField] private Tilemap _walls;

        private RoomTemplate _template;
        private Vector3Int _min;
        private readonly List<GridPosition> _artTiles = new List<GridPosition>();

        /// <summary>The room as the generator sees it. Built on first use.</summary>
        public RoomTemplate Template
        {
            get
            {
                if (_template == null) _template = BuildTemplate();
                return _template;
            }
        }

        private RoomTemplate BuildTemplate()
        {
            if (_floor == null)
            {
                Debug.LogError($"PresetRoom '{name}': assign the Floor tilemap.");
                return null;
            }

            bool any = false;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (var cell in _floor.cellBounds.allPositionsWithin)
            {
                if (!_floor.HasTile(cell)) continue;
                any = true;
                minX = Mathf.Min(minX, cell.x); maxX = Mathf.Max(maxX, cell.x);
                minY = Mathf.Min(minY, cell.y); maxY = Mathf.Max(maxY, cell.y);
            }

            if (!any)
            {
                Debug.LogError($"PresetRoom '{name}': the Floor tilemap has no tiles.");
                return null;
            }

            _min = new Vector3Int(minX, minY, 0);
            int width = maxX - minX + 1;
            int height = maxY - minY + 1;
            var floor = new bool[width, height];
            foreach (var cell in _floor.cellBounds.allPositionsWithin)
                if (_floor.HasTile(cell)) floor[cell.x - minX, cell.y - minY] = true;

            var template = new RoomTemplate { Name = name, Source = this, Width = width, Height = height, Floor = floor };

            // Which cells carry art (floor or walls), relative to the room's box, so the
            // dungeon's plain tiles under them can be covered.
            var seen = new HashSet<GridPosition>();
            AddArt(_floor, seen);
            AddArt(_walls, seen);

            foreach (var marker in GetComponentsInChildren<RoomMarker>(true))
            {
                var cell = _floor.WorldToCell(marker.transform.position);
                var local = new GridPosition(cell.x - minX, cell.y - minY);
                if (!template.IsFloor(local.X, local.Y))
                {
                    Debug.LogWarning($"PresetRoom '{name}': the {marker.Kind} marker '{marker.name}' isn't on a Floor tile, so it was ignored.");
                    continue;
                }

                switch (marker.Kind)
                {
                    case MarkerKind.Door: template.Doors.Add(new RoomDoor(local, marker.Facing)); break;
                    case MarkerKind.Chest: template.Spots.Add(new RoomSpot(local, RoomSpotKind.Chest, marker)); break;
                    case MarkerKind.Enemy: template.Spots.Add(new RoomSpot(local, RoomSpotKind.Enemy, marker)); break;
                    case MarkerKind.Start: template.Spots.Add(new RoomSpot(local, RoomSpotKind.Start, marker)); break;
                    case MarkerKind.Stairs: template.Spots.Add(new RoomSpot(local, RoomSpotKind.Stairs, marker)); break;
                }
            }

            return template;
        }

        private void AddArt(Tilemap map, HashSet<GridPosition> seen)
        {
            if (map == null) return;
            foreach (var cell in map.cellBounds.allPositionsWithin)
            {
                if (!map.HasTile(cell)) continue;
                var local = new GridPosition(cell.x - _min.x, cell.y - _min.y);
                if (seen.Add(local)) _artTiles.Add(local);
            }
        }

        /// <summary>The dungeon tiles this room's art covers, once the room's box sits at origin.</summary>
        public IEnumerable<GridPosition> ArtTiles(GridPosition origin)
        {
            var template = Template;   // makes sure the art list is built
            if (template == null) yield break;
            foreach (var local in _artTiles)
                yield return new GridPosition(origin.X + local.X, origin.Y + local.Y);
        }

        /// <summary>
        /// Puts a copy of this room's art into the dungeon so its box starts at origin.
        /// Call on the prefab asset. The art is drawn under the highlight/fog layer
        /// (tileSortingOrder is the dungeon tiles' own sorting order).
        /// </summary>
        public PresetRoom Spawn(GridPosition origin, Transform parent, int tileSortingOrder)
        {
            if (Template == null) return null;

            var copy = Instantiate(this, parent);
            copy.transform.position = Vector3.zero;
            var cellCenter = copy._floor.GetCellCenterWorld(_min);
            copy.transform.position = GridToWorld.ToWorldPosition(origin) - cellCenter;

            foreach (var marker in copy.GetComponentsInChildren<RoomMarker>(true))
                marker.gameObject.SetActive(false);

            SetOrder(copy._floor, tileSortingOrder - 2);
            SetOrder(copy._walls, tileSortingOrder - 1);
            return copy;
        }

        private static void SetOrder(Tilemap map, int order)
        {
            if (map == null) return;
            var renderer = map.GetComponent<TilemapRenderer>();
            if (renderer != null) renderer.sortingOrder = order;
        }
    }
}
