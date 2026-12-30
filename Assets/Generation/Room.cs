using System;
using System.Collections.Generic;
using DungeonTower.Core;

namespace DungeonTower.Generation
{
    /// <summary>
    /// A placed room. It's always a bounding box (X, Y, Width, Height), and
    /// it is either a plain rectangle (every tile in the box is floor, the
    /// usual generated room) or an irregular shape: a box plus the exact set
    /// of floor tiles inside it (preset rooms drawn by hand).
    ///
    /// Everything that asks "is this tile in the room" or "what are the
    /// room's tiles" should use Contains / Tiles / Area, never the box, so
    /// both kinds behave. The box is still what's used for overlap checks
    /// and for working out where corridors can attach.
    /// Used during generation, and afterward for confining room-roaming
    /// enemies to their own room and telling room tiles from corridor tiles.
    /// </summary>
    public readonly struct Room
    {
        private readonly HashSet<GridPosition> _floor;   // null = a full rectangle

        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }

        /// <summary>
        /// Fixed doorways, in dungeon coordinates. Empty or null means corridors
        /// may attach anywhere along the room's edges.
        /// </summary>
        public IReadOnlyList<RoomDoor> Doors { get; }

        public Room(int x, int y, int width, int height)
            : this(x, y, width, height, null, null)
        {
        }

        public Room(int x, int y, int width, int height, HashSet<GridPosition> floor, IReadOnlyList<RoomDoor> doors)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
            _floor = floor;
            Doors = doors;
        }

        public bool IsRectangle => _floor == null;

        public bool HasFixedDoors => Doors != null && Doors.Count > 0;

        /// <summary>How many floor tiles the room has.</summary>
        public int Area => _floor != null ? _floor.Count : Width * Height;

        /// <summary>
        /// The middle of the room. For an irregular room the middle of the box
        /// may be a wall, so this is the floor tile closest to it.
        /// </summary>
        public GridPosition Center
        {
            get
            {
                var middle = new GridPosition(X + Width / 2, Y + Height / 2);
                if (_floor == null || _floor.Contains(middle) || _floor.Count == 0) return middle;

                var best = middle;
                int bestDistance = int.MaxValue;
                foreach (var tile in _floor)
                {
                    int distance = tile.ManhattanDistance(middle);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = tile;
                    }
                }
                return best;
            }
        }

        public bool Contains(GridPosition position)
        {
            bool inBox = position.X >= X && position.X < X + Width && position.Y >= Y && position.Y < Y + Height;
            return inBox && (_floor == null || _floor.Contains(position));
        }

        public IEnumerable<GridPosition> Tiles()
        {
            if (_floor != null)
            {
                foreach (var tile in _floor) yield return tile;
                yield break;
            }

            for (int x = X; x < X + Width; x++)
                for (int y = Y; y < Y + Height; y++)
                    yield return new GridPosition(x, y);
        }

        public bool Overlaps(Room other, int padding)
        {
            return X - padding < other.X + other.Width
                && X + Width + padding > other.X
                && Y - padding < other.Y + other.Height
                && Y + Height + padding > other.Y;
        }
    }
}
