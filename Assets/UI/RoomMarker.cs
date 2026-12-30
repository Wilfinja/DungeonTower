using DungeonTower.Generation;
using DungeonTower.Items;
using UnityEngine;

namespace DungeonTower.UI
{
    public enum MarkerKind { Door, Chest, Enemy, Start, Stairs }

    /// <summary>
    /// A small object you drop inside a preset room prefab to mark something:
    /// where a doorway is, where a chest goes, where an enemy stands, where
    /// the party starts, where the stairs are. The marker's position decides
    /// the tile (it must sit on a floor tile). It's hidden when the room is
    /// placed in the dungeon. Give it a sprite or just rely on the editor
    /// gizmo to see it.
    /// </summary>
    public sealed class RoomMarker : MonoBehaviour
    {
        [SerializeField] private MarkerKind _kind;

        [Header("Door")]
        [Tooltip("Put the marker on a floor tile along the room's outer edge. Auto picks the edge it's on; at a corner, choose the side.")]
        [SerializeField] private DoorFacing _facing = DoorFacing.Auto;

        [Header("Chest")]
        [Tooltip("Optional. Your own chest prefab (its own art and contents). Empty = the dungeon's normal chest.")]
        [SerializeField] private Chest _chestPrefab;
        [Tooltip("Also fill the chest from the floor's theme loot and give it the usual gems for the depth.")]
        [SerializeField] private bool _rollThemeLoot = true;
        [SerializeField, Min(0)] private int _extraGems;

        [Header("Enemy")]
        [Tooltip("Which enemy stands here. Empty = a random one from the floor's theme.")]
        [SerializeField] private EnemySO _enemy;

        public MarkerKind Kind => _kind;
        public DoorFacing Facing => _facing;
        public Chest ChestPrefab => _chestPrefab;
        public bool RollThemeLoot => _rollThemeLoot;
        public int ExtraGems => _extraGems;
        public EnemySO Enemy => _enemy;

        private void OnDrawGizmos()
        {
            switch (_kind)
            {
                case MarkerKind.Door: Gizmos.color = new Color(0.8f, 0.55f, 0.2f); break;
                case MarkerKind.Chest: Gizmos.color = Color.yellow; break;
                case MarkerKind.Enemy: Gizmos.color = Color.red; break;
                case MarkerKind.Start: Gizmos.color = Color.cyan; break;
                default: Gizmos.color = Color.green; break;
            }
            Gizmos.DrawWireCube(transform.position, Vector3.one * 0.8f);
        }
    }
}
