using System.Collections.Generic;
using DungeonTower.Core;

namespace DungeonTower.Generation
{
    /// <summary>Which side of a room's box a doorway opens onto. Auto works it out from the doorway's position.</summary>
    public enum DoorFacing { Auto, Left, Right, Up, Down }

    /// <summary>A doorway into a room: the floor tile just inside the room's edge, and which way it faces.</summary>
    public readonly struct RoomDoor
    {
        public GridPosition Position { get; }
        public DoorFacing Facing { get; }

        public RoomDoor(GridPosition position, DoorFacing facing)
        {
            Position = position;
            Facing = facing;
        }
    }

    /// <summary>What a marked spot inside a preset room is for.</summary>
    public enum RoomSpotKind { Chest, Enemy, Start, Stairs }

    /// <summary>
    /// A marked spot in a preset room. Source is whatever the game attached to
    /// the marker (the generator never looks at it; it just carries it along so
    /// chest and enemy settings can be found again once the room is placed).
    /// </summary>
    public readonly struct RoomSpot
    {
        public GridPosition Position { get; }
        public RoomSpotKind Kind { get; }
        public object Source { get; }

        public RoomSpot(GridPosition position, RoomSpotKind kind, object source)
        {
            Position = position;
            Kind = kind;
            Source = source;
        }
    }

    /// <summary>
    /// A hand-made room, as the generator sees it: a box, which tiles in it
    /// are floor, where its doorways are, and its marked spots. Positions are
    /// local to the box (0,0 is its lower-left corner). Source is the game's
    /// own object for it (the prefab), carried through to PlacedRoom.
    /// </summary>
    public sealed class RoomTemplate
    {
        public string Name;
        public object Source;
        public int Width;
        public int Height;
        public bool[,] Floor;
        public List<RoomDoor> Doors = new List<RoomDoor>();
        public List<RoomSpot> Spots = new List<RoomSpot>();

        public bool IsFloor(int x, int y)
            => x >= 0 && y >= 0 && x < Width && y < Height && Floor[x, y];

        public bool HasSpot(RoomSpotKind kind)
        {
            foreach (var spot in Spots) if (spot.Kind == kind) return true;
            return false;
        }
    }

    /// <summary>A room the generator has been asked to place.</summary>
    public sealed class PresetRequest
    {
        public RoomTemplate Template;
        // Keep trying after the normal room count is reached (boss rooms, fixed rooms).
        public bool Required;
    }

    /// <summary>A preset room as placed: its room, its template, and where its box landed.</summary>
    public sealed class PlacedRoom
    {
        public Room Room;
        public RoomTemplate Template;
        public GridPosition Origin;   // dungeon position of the template's (0,0)

        public GridPosition ToDungeon(GridPosition local) => new GridPosition(Origin.X + local.X, Origin.Y + local.Y);

        public IEnumerable<RoomSpot> Spots(RoomSpotKind kind)
        {
            foreach (var spot in Template.Spots)
                if (spot.Kind == kind)
                    yield return new RoomSpot(ToDungeon(spot.Position), kind, spot.Source);
        }
    }
}
