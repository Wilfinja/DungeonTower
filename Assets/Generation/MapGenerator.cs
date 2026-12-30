using System;
using System.Collections.Generic;
using System.Linq;
using DungeonTower.Core;

namespace DungeonTower.Generation
{
    /// <summary>
    /// Map generation, driven entirely by MapGenSettings.
    ///
    /// GenerateProcedural places non-overlapping rectangular rooms, joins
    /// each new room to the previous one (so everything is reachable),
    /// optionally adds extra loop corridors, then puts doors in the
    /// openings and an exit in the room farthest from the start.
    ///
    /// Corridors leave a room straight out of one wall, run through the
    /// gap between the rooms (with one sideways jog if the doorways don't
    /// line up) and enter the other room straight through its facing wall.
    /// Because every corridor starts and ends at a wall opening, a room
    /// is only ever open to the outside at its doorways — that's what
    /// lets doors really separate rooms. A corridor that would pass next
    /// to a third room is rejected and retried, and a room that can't be
    /// connected is simply not placed.
    ///
    /// GenerateSingleRoom is kept as a fallback and a simple baseline for
    /// isolating combat-feel issues from generation issues.
    /// </summary>
    public static class MapGenerator
    {
        private const int ConnectAttempts = 12;
        // Two openings must be at least this many tiles apart (Chebyshev)
        // so doors never merge into one giant doorway.
        private const int DoorClearance = 2;

        // ---------------- Public entry points ----------------

        public static GeneratedDungeon GenerateSingleRoom(int width, int height)
            => GenerateSingleRoom(new MapGenSettings { MapWidth = width, MapHeight = height });

        public static GeneratedDungeon GenerateSingleRoom(MapGenSettings settings)
        {
            var s = settings.Sanitized();
            var map = new DungeonMap(s.MapWidth, s.MapHeight);

            for (int x = 0; x < s.MapWidth; x++)
            {
                for (int y = 0; y < s.MapHeight; y++)
                {
                    bool isBorder = x == 0 || y == 0 || x == s.MapWidth - 1 || y == s.MapHeight - 1;
                    map.SetTile(new GridPosition(x, y), isBorder ? TileType.Wall : TileType.Floor);
                }
            }

            var interior = new Room(1, 1, s.MapWidth - 2, s.MapHeight - 2);
            var exit = PlaceExit(map, interior, s.ExitSize, new List<GridPosition>());
            return new GeneratedDungeon(map, new List<Room> { interior }, exit);
        }

        // Legacy signature, kept so existing callers/tests still compile.
        public static GeneratedDungeon GenerateProcedural(int width, int height, int? seed = null)
            => GenerateProcedural(new MapGenSettings
            {
                MapWidth = width,
                MapHeight = height,
                UseFixedSeed = seed.HasValue,
                Seed = seed ?? 0
            });

        // Hand-made rooms (presets) are placed in the same pass as generated ones, so
        // they join the same chain of corridors. The preset that marks the party's start
        // goes first; the others slot in at random points along the chain. Pass null (or
        // nothing) for a floor of generated rooms only.
        public static GeneratedDungeon GenerateProcedural(MapGenSettings settings, IReadOnlyList<PresetRequest> presets = null)
        {
            var s = settings.Sanitized();
            var rng = s.UseFixedSeed ? new Random(s.Seed) : new Random();
            var map = new DungeonMap(s.MapWidth, s.MapHeight);
            var rooms = new List<Room>();
            var openings = new List<GridPosition[]>(); // one entry per doorway (corridor-width tiles)
            var placed = new List<PlacedRoom>();
            var pending = PlanPresets(presets, s, rng);

            for (int attempt = 0;
                 attempt < s.MaxPlacementAttempts && (rooms.Count < s.MaxRooms || pending.Exists(p => p.Request.Required));
                 attempt++)
            {
                bool tryPreset = pending.Count > 0 && (rooms.Count >= pending[0].Slot || rooms.Count >= s.MaxRooms);
                Room candidate;
                PlacedRoom presetPlacement = null;

                if (tryPreset)
                {
                    // A start room that won't fit anywhere is dropped rather than leaving the map empty.
                    if (rooms.Count == 0 && attempt >= s.MaxPlacementAttempts / 2)
                    {
                        pending.RemoveAt(0);
                        continue;
                    }
                    if (!TryMakePreset(pending[0].Request.Template, s, rng, out candidate, out presetPlacement)) continue;
                }
                else
                {
                    if (rooms.Count >= s.MaxRooms) continue;   // only waiting on required presets

                    int roomWidth = rng.Next(s.MinRoomSize, s.MaxRoomSize + 1);
                    int roomHeight = rng.Next(s.MinRoomSize, s.MaxRoomSize + 1);
                    int maxX = s.MapWidth - roomWidth - 1;
                    int maxY = s.MapHeight - roomHeight - 1;
                    if (maxX < 1 || maxY < 1) continue; // room doesn't fit this map size at all

                    candidate = new Room(rng.Next(1, maxX + 1), rng.Next(1, maxY + 1), roomWidth, roomHeight);
                }

                if (rooms.Exists(r => r.Overlaps(candidate, s.RoomSpacing))) continue;

                // Every room after the first must connect to the one before
                // it, or it isn't placed at all (so nothing is ever cut off).
                if (rooms.Count > 0
                    && !TryConnect(map, rooms, rooms[rooms.Count - 1], candidate, s, rng, openings))
                    continue;

                CarveRoom(map, candidate);
                rooms.Add(candidate);
                if (presetPlacement != null)
                {
                    placed.Add(presetPlacement);
                    pending.RemoveAt(0);
                }
            }

            // Fail-safe: if placement somehow never succeeded (shouldn't
            // happen at reasonable map sizes), fall back rather than hand
            // back an all-wall map with nowhere to spawn anyone.
            if (rooms.Count == 0)
                return GenerateSingleRoom(s);

            // Loops: connect a few rooms that aren't chain neighbours.
            // Failures are fine — it's a bonus, not a requirement.
            if (rooms.Count > 2)
            {
                for (int i = 0; i < s.ExtraConnections; i++)
                {
                    int ia = rng.Next(rooms.Count);
                    int ib = rng.Next(rooms.Count);
                    if (Math.Abs(ia - ib) < 2) continue;
                    TryConnect(map, rooms, rooms[ia], rooms[ib], s, rng, openings);
                }
            }

            // Doors go in after all carving so nothing can overwrite them.
            foreach (var opening in openings)
            {
                bool makeDoor = s.DoorsEnabled && rng.NextDouble() < s.DoorChance;
                if (!makeDoor) continue; // stays an open archway

                foreach (var tile in opening)
                {
                    map.SetTile(tile, TileType.Door);
                    if (s.DoorsStartOpen) map.TryOpenDoor(tile);
                }
            }

            var allOpeningTiles = new List<GridPosition>();
            foreach (var opening in openings) allOpeningTiles.AddRange(opening);

            // A preset room that marks stairs is the exit; otherwise the farthest
            // generated room is (a hand-made room is never picked by accident).
            var exitTiles = new List<GridPosition>();
            var stairsRoom = placed.FirstOrDefault(p => p.Template.HasSpot(RoomSpotKind.Stairs));
            if (stairsRoom != null)
            {
                foreach (var spot in stairsRoom.Spots(RoomSpotKind.Stairs))
                {
                    map.SetTile(spot.Position, TileType.Exit);
                    exitTiles.Add(spot.Position);
                }
            }
            else
            {
                var skip = new HashSet<int>();
                for (int i = 0; i < rooms.Count; i++)
                    if (placed.Exists(p => p.Room.Equals(rooms[i]))) skip.Add(i);

                var exitRoom = FindExitRoom(map, rooms, skip);
                exitTiles = PlaceExit(map, exitRoom, s.ExitSize, allOpeningTiles);
            }

            // The party starts where a preset first room says, if it does.
            var startSpots = new List<GridPosition>();
            var startRoom = placed.FirstOrDefault(p => p.Room.Equals(rooms[0]));
            if (startRoom != null)
                foreach (var spot in startRoom.Spots(RoomSpotKind.Start))
                    startSpots.Add(spot.Position);

            return new GeneratedDungeon(map, rooms, exitTiles, placed, startSpots);
        }

        // ---------------- Preset rooms ----------------

        // Who goes where in the room chain: the room marking the party's start is
        // slot 0, the others get a random slot (how many rooms come before them).
        private static List<(PresetRequest Request, int Slot)> PlanPresets(
            IReadOnlyList<PresetRequest> presets, MapGenSettings s, Random rng)
        {
            var pending = new List<(PresetRequest Request, int Slot)>();
            if (presets == null) return pending;

            bool startTaken = false;
            int slotMax = Math.Max(1, s.MaxRooms - 1);
            foreach (var request in presets)
            {
                var t = request?.Template;
                if (t == null || t.Width <= 0 || t.Height <= 0 || t.Floor == null) continue;

                if (!startTaken && t.HasSpot(RoomSpotKind.Start))
                {
                    startTaken = true;
                    pending.Add((request, 0));
                }
                else
                {
                    pending.Add((request, rng.Next(1, slotMax + 1)));
                }
            }

            return pending.OrderBy(p => p.Slot).ToList();
        }

        // Picks a spot for a preset room's box and builds its Room (absolute tiles and doorways).
        private static bool TryMakePreset(
            RoomTemplate template, MapGenSettings s, Random rng, out Room room, out PlacedRoom placement)
        {
            room = default;
            placement = null;

            int maxX = s.MapWidth - template.Width - 1;
            int maxY = s.MapHeight - template.Height - 1;
            if (maxX < 1 || maxY < 1) return false;

            int ox = rng.Next(1, maxX + 1);
            int oy = rng.Next(1, maxY + 1);

            var floor = new HashSet<GridPosition>();
            for (int x = 0; x < template.Width; x++)
                for (int y = 0; y < template.Height; y++)
                    if (template.Floor[x, y]) floor.Add(new GridPosition(ox + x, oy + y));
            if (floor.Count == 0) return false;

            var doors = new List<RoomDoor>();
            foreach (var door in template.Doors)
            {
                var facing = ResolveFacing(door, template);
                if (facing == DoorFacing.Auto) continue;   // not on the room's edge, so it can't open outward
                doors.Add(new RoomDoor(new GridPosition(ox + door.Position.X, oy + door.Position.Y), facing));
            }

            room = new Room(ox, oy, template.Width, template.Height, floor, doors);
            placement = new PlacedRoom { Room = room, Template = template, Origin = new GridPosition(ox, oy) };
            return true;
        }

        // Auto = whichever edge of the box the doorway sits on (a corner needs an explicit facing).
        private static DoorFacing ResolveFacing(RoomDoor door, RoomTemplate t)
        {
            if (door.Facing != DoorFacing.Auto) return door.Facing;
            var p = door.Position;
            if (p.X == 0) return DoorFacing.Left;
            if (p.X == t.Width - 1) return DoorFacing.Right;
            if (p.Y == 0) return DoorFacing.Down;
            if (p.Y == t.Height - 1) return DoorFacing.Up;
            return DoorFacing.Auto;
        }

        // ---------------- Rooms / exit ----------------

        private static void CarveRoom(DungeonMap map, Room room)
        {
            foreach (var pos in room.Tiles())
                map.SetTile(pos, TileType.Floor);
        }

        // The room with the longest walking distance from the first room's
        // centre. Uses real path distance (not straight-line) so loops and
        // winding chains are handled properly.
        private static Room FindExitRoom(DungeonMap map, List<Room> rooms, HashSet<int> skip)
        {
            if (rooms.Count == 1) return rooms[0];

            var distance = new Dictionary<GridPosition, int>();
            var frontier = new Queue<GridPosition>();
            var start = rooms[0].Center;
            distance[start] = 0;
            frontier.Enqueue(start);

            while (frontier.Count > 0)
            {
                var current = frontier.Dequeue();
                foreach (var neighbor in current.Neighbors())
                {
                    if (distance.ContainsKey(neighbor) || !map.IsWalkable(neighbor)) continue;
                    distance[neighbor] = distance[current] + 1;
                    frontier.Enqueue(neighbor);
                }
            }

            var best = rooms[rooms.Count - 1];
            for (int i = rooms.Count - 1; i >= 1; i--)
                if (!skip.Contains(i)) { best = rooms[i]; break; }

            int bestDistance = -1;
            for (int i = 1; i < rooms.Count; i++)
            {
                if (skip.Contains(i)) continue;
                if (distance.TryGetValue(rooms[i].Center, out int d) && d > bestDistance)
                {
                    best = rooms[i];
                    bestDistance = d;
                }
            }
            return best;
        }

        // Puts a size x size block of Exit tiles in whichever corner of the
        // room is farthest from any doorway, so you don't step on the exit
        // the moment you walk in.
        private static List<GridPosition> PlaceExit(
            DungeonMap map, Room room, int size, IReadOnlyList<GridPosition> openingTiles)
        {
            size = Math.Max(1, Math.Min(size, Math.Min(room.Width, room.Height)));

            var corners = ExitBlockStarts(room, size);
            if (corners.Count == 0 && size > 1)
            {
                size = 1;
                corners = ExitBlockStarts(room, size);
            }
            if (corners.Count == 0) corners.Add(room.Center);

            var best = corners[0];
            int bestScore = int.MinValue;
            foreach (var corner in corners)
            {
                var middle = new GridPosition(corner.X + size / 2, corner.Y + size / 2);
                int score = int.MaxValue;
                foreach (var opening in openingTiles)
                    score = Math.Min(score, middle.ManhattanDistance(opening));

                if (score > bestScore)
                {
                    bestScore = score;
                    best = corner;
                }
            }

            var tiles = new List<GridPosition>();
            for (int dx = 0; dx < size; dx++)
            {
                for (int dy = 0; dy < size; dy++)
                {
                    var pos = new GridPosition(best.X + dx, best.Y + dy);
                    map.SetTile(pos, TileType.Exit);
                    tiles.Add(pos);
                }
            }
            return tiles;
        }

        // Where a size x size block of stairs could start: a rectangular room's four
        // corners, or (for an irregular room) any spot where the whole block is floor.
        private static List<GridPosition> ExitBlockStarts(Room room, int size)
        {
            var starts = new List<GridPosition>();
            if (room.IsRectangle)
            {
                starts.Add(new GridPosition(room.X, room.Y));
                starts.Add(new GridPosition(room.X + room.Width - size, room.Y));
                starts.Add(new GridPosition(room.X, room.Y + room.Height - size));
                starts.Add(new GridPosition(room.X + room.Width - size, room.Y + room.Height - size));
                return starts;
            }

            foreach (var tile in room.Tiles())
            {
                bool fits = true;
                for (int dx = 0; dx < size && fits; dx++)
                    for (int dy = 0; dy < size && fits; dy++)
                        fits = room.Contains(new GridPosition(tile.X + dx, tile.Y + dy));
                if (fits) starts.Add(tile);
            }
            return starts;
        }

        // ---------------- Corridors ----------------

        private readonly struct TileRect
        {
            public readonly int MinX, MinY, MaxX, MaxY;
            public TileRect(int minX, int minY, int maxX, int maxY)
            {
                MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
            }
        }

        private static bool TryConnect(
            DungeonMap map, List<Room> rooms, Room a, Room b,
            MapGenSettings s, Random rng, List<GridPosition[]> openings)
        {
            for (int attempt = 0; attempt < ConnectAttempts; attempt++)
            {
                if (!TryPlanCorridor(map, rooms, a, b, s, rng, openings,
                        out var rects, out var doorA, out var doorB))
                    continue;

                foreach (var rect in rects) CarveRect(map, rect);
                openings.Add(doorA);
                openings.Add(doorB);
                return true;
            }
            return false;
        }

        // Plans (but doesn't carve) one corridor between two rooms.
        //
        // Everything is worked out in "forward" (the axis the rooms are
        // separated along) and "lateral" (the other axis) coordinates, so
        // the horizontal and vertical cases share one code path. Layout,
        // with the rooms in forward order A then B:
        //
        //   [ A ] D==========+            +==========D [ B ]
        //                    |  (jog)     |
        //                    +============+
        //
        // D is the doorway, sitting in the room's wall line. If A and B
        // overlap sideways enough, both doorways line up and the corridor
        // is dead straight.
        private static bool TryPlanCorridor(
            DungeonMap map, List<Room> rooms, Room a, Room b,
            MapGenSettings s, Random rng, List<GridPosition[]> openings,
            out List<TileRect> rects, out GridPosition[] doorA, out GridPosition[] doorB)
        {
            rects = null;
            doorA = null;
            doorB = null;

            bool horizontal = a.X + a.Width + s.RoomSpacing <= b.X
                           || b.X + b.Width + s.RoomSpacing <= a.X;

            int aF0 = horizontal ? a.X : a.Y;
            int aF1 = horizontal ? a.X + a.Width : a.Y + a.Height;
            int aL0 = horizontal ? a.Y : a.X;
            int aL1 = horizontal ? a.Y + a.Height : a.X + a.Width;
            int bF0 = horizontal ? b.X : b.Y;
            int bF1 = horizontal ? b.X + b.Width : b.Y + b.Height;
            int bL0 = horizontal ? b.Y : b.X;
            int bL1 = horizontal ? b.Y + b.Height : b.X + b.Width;

            // Make "A" the room that comes first along the forward axis.
            bool swapped = bF1 <= aF0;
            var first = swapped ? b : a;
            var second = swapped ? a : b;
            if (swapped)
            {
                (aF0, bF0) = (bF0, aF0);
                (aF1, bF1) = (bF1, aF1);
                (aL0, bL0) = (bL0, aL0);
                (aL1, bL1) = (bL1, aL1);
            }

            int width = rng.Next(s.MinCorridorWidth, s.MaxCorridorWidth + 1);
            if (a.HasFixedDoors || b.HasFixedDoors) width = 1;   // marked doorways are one tile wide
            int aWall = aF1;      // wall column/row of A facing B (doorway goes here)
            int bWall = bF0 - 1;  // wall column/row of B facing A

            // The sideways jog must sit strictly between the two doorway
            // lines, so it never runs along either room's wall.
            int jogMin = aWall + 1;
            int jogMax = bWall - width;
            if (jogMax < jogMin) return false;
            if (aL1 - aL0 < width || bL1 - bL0 < width) return false;

            // Where a doorway can sit on each room's facing edge: anywhere along it for a
            // plain room, only the marked doorways for a preset that has them, and only
            // where there is floor for an irregular one.
            var startsA = DoorwayStarts(first, horizontal, true, width, aL0, aL1 - width);
            var startsB = DoorwayStarts(second, horizontal, false, width, bL0, bL1 - width);
            if (startsA.Count == 0 || startsB.Count == 0) return false;

            var shared = startsA.Intersect(startsB).ToList();
            int latA, latB;
            if (shared.Count > 0)
            {
                latA = latB = shared[rng.Next(shared.Count)]; // straight shot
            }
            else
            {
                latA = startsA[rng.Next(startsA.Count)];
                latB = startsB[rng.Next(startsB.Count)];
            }
            int jog = rng.Next(jogMin, jogMax + 1);

            var plan = new List<TileRect>
            {
                MakeRect(horizontal, aWall, jog + width - 1, latA, latA + width - 1),
                MakeRect(horizontal, jog, jog + width - 1,
                    Math.Min(latA, latB), Math.Max(latA, latB) + width - 1),
                MakeRect(horizontal, jog, bWall, latB, latB + width - 1)
            };

            var newDoorA = new GridPosition[width];
            var newDoorB = new GridPosition[width];
            for (int k = 0; k < width; k++)
            {
                newDoorA[k] = ToPosition(horizontal, aWall, latA + k);
                newDoorB[k] = ToPosition(horizontal, bWall, latB + k);
            }

            // Doorways must not crowd existing ones. A marked doorway can be used by
            // more than one corridor, so landing exactly on one is fine.
            foreach (var existing in openings)
                foreach (var tile in existing)
                    foreach (var candidate in newDoorA)
                    {
                        if (first.HasFixedDoors && tile.Equals(candidate)) continue;
                        if (Chebyshev(tile, candidate) <= DoorClearance) return false;
                    }
            foreach (var existing in openings)
                foreach (var tile in existing)
                    foreach (var candidate in newDoorB)
                    {
                        if (second.HasFixedDoors && tile.Equals(candidate)) continue;
                        if (Chebyshev(tile, candidate) <= DoorClearance) return false;
                    }

            // Stay on the map, and keep a wall tile between the corridor
            // and every room other than the two being joined.
            foreach (var rect in plan)
            {
                if (rect.MinX < 0 || rect.MinY < 0
                    || rect.MaxX >= map.Width || rect.MaxY >= map.Height) return false;

                foreach (var room in rooms)
                {
                    if (room.Equals(a) || room.Equals(b)) continue;
                    bool touches = rect.MinX <= room.X + room.Width
                                && rect.MaxX >= room.X - 1
                                && rect.MinY <= room.Y + room.Height
                                && rect.MaxY >= room.Y - 1;
                    if (touches) return false;
                }
            }

            rects = plan;
            doorA = newDoorA;
            doorB = newDoorB;
            return true;
        }

        // The sideways positions (start of a width-tile doorway) where a corridor can
        // meet this room's edge facing the other room. lo..hi is the whole edge.
        private static List<int> DoorwayStarts(Room room, bool horizontal, bool farEdge, int width, int lo, int hi)
        {
            var starts = new List<int>();

            if (room.HasFixedDoors)
            {
                var wanted = horizontal
                    ? (farEdge ? DoorFacing.Right : DoorFacing.Left)
                    : (farEdge ? DoorFacing.Up : DoorFacing.Down);
                foreach (var door in room.Doors)
                    if (door.Facing == wanted) starts.Add(horizontal ? door.Position.Y : door.Position.X);
                return starts;
            }

            int edge = horizontal
                ? (farEdge ? room.X + room.Width - 1 : room.X)
                : (farEdge ? room.Y + room.Height - 1 : room.Y);
            for (int lat = lo; lat <= hi; lat++)
            {
                bool fits = true;
                for (int k = 0; k < width && fits; k++)
                    fits = room.Contains(horizontal ? new GridPosition(edge, lat + k) : new GridPosition(lat + k, edge));
                if (fits) starts.Add(lat);
            }
            return starts;
        }

        private static TileRect MakeRect(bool horizontal, int f0, int f1, int l0, int l1)
            => horizontal ? new TileRect(f0, l0, f1, l1) : new TileRect(l0, f0, l1, f1);

        private static GridPosition ToPosition(bool horizontal, int forward, int lateral)
            => horizontal ? new GridPosition(forward, lateral) : new GridPosition(lateral, forward);

        private static int Chebyshev(GridPosition p, GridPosition q)
            => Math.Max(Math.Abs(p.X - q.X), Math.Abs(p.Y - q.Y));

        // Only turns walls into floor, so carving never damages existing
        // floor, doors or exits.
        private static void CarveRect(DungeonMap map, TileRect rect)
        {
            for (int x = rect.MinX; x <= rect.MaxX; x++)
            {
                for (int y = rect.MinY; y <= rect.MaxY; y++)
                {
                    var pos = new GridPosition(x, y);
                    if (map.GetTile(pos) == TileType.Wall)
                        map.SetTile(pos, TileType.Floor);
                }
            }
        }
    }
}
