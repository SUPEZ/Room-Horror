using System;
using System.Collections.Generic;
using GameResources;
using UnityEngine;

/// <summary>What the round got from the tribe when it was started. Slots keep the numbers.</summary>
[Flags]
public enum RoundPerks
{
    None = 0,
    /// <summary>A room with a blueprint near the base, in front of all enemies.</summary>
    Blueprint = 1,
    IronVein = 2,
    ExtraStorage = 4,
    Captive = 8,
    QuietHalls = 16,
    RichBoss = 32,
    RichVeins = 64,
    OldMap = 128,
    /// <summary>A camp near the middle of a long round.</summary>
    Camp = 256,
    /// <summary>Halls with columns, pits and hidden rooms. Every new round has them, a round of an older slot has none.</summary>
    Buildings = 512,
    /// <summary>Quiet halls count only ambushes that exist. Every new round has it, a round started before it keeps its plan.</summary>
    RealAmbushes = 1024
}

/// <summary>
/// Cell plan of one round: a bending corridor of an exact length from the base door to the boss room. Side corridors grow
/// from any part of it and from each other, they end with rooms and dead ends. Cells are (x, z) on the base grid.
/// </summary>
public sealed class RoundLayout
{
    public const int MinLength = 20;
    public const int MaxLength = 150;

    private const int MinSegment = 3;
    // Until this depth a single worker meets nobody.
    private const int SafeDepth = 8;

    public enum RoomKind
    {
        Boss,
        Enemies,
        /// <summary>One resource node without guards.</summary>
        Resources,
        /// <summary>Several nodes, guarded.</summary>
        Storage,
        /// <summary>A blueprint of an unknown machine lies on the floor.</summary>
        Blueprint,
        /// <summary>A roll of tape saves one tribesman.</summary>
        Tape,
        /// <summary>A caged tribesman who joins the tribe, guarded.</summary>
        Captive,
        /// <summary>Heals like the base and takes cargo.</summary>
        Camp,
        /// <summary>A huge hall on the main way, the corridor goes in on one side and out on another.</summary>
        Hangar,
        /// <summary>Behind a fragile wall, nobody knows about it until a scientist finds the wall.</summary>
        Hidden
    }

    public readonly struct Room
    {
        public readonly RoomKind Kind;
        /// <summary>What lies in rooms with resources.</summary>
        public readonly ResourceType Resource;
        public readonly RectInt Cells;
        /// <summary>Room cell that holds the doorway.</summary>
        public readonly Vector2Int Door;
        /// <summary>Step from the door cell into the corridor.</summary>
        public readonly Vector2Int Outward;
        /// <summary>Cells to walk from the base door to the door of the room.</summary>
        public readonly int Depth;
        /// <summary>Only in a hangar: the second doorway, the main corridor goes on there.</summary>
        public readonly Vector2Int Exit, ExitOutward;
        /// <summary>Cells of the rectangle that are not in the room: columns of a hangar, the corners beside the entrance of a hidden room.</summary>
        public readonly IReadOnlyList<Vector2Int> Missing;
        /// <summary>Only in a hangar: where groups of enemies stand.</summary>
        public readonly IReadOnlyList<Vector2Int> Posts;
        /// <summary>Only in a hangar: places of resources, the last one is for a cache.</summary>
        public readonly IReadOnlyList<Vector2Int> Stock;

        public Room(RoomKind kind, ResourceType resource, RectInt cells, Vector2Int door, Vector2Int outward, int depth,
            Vector2Int exit = default, Vector2Int exitOutward = default, IReadOnlyList<Vector2Int> missing = null, IReadOnlyList<Vector2Int> posts = null, IReadOnlyList<Vector2Int> stock = null)
        {
            Kind = kind;
            Resource = resource;
            Cells = cells;
            Door = door;
            Outward = outward;
            Depth = depth;
            Exit = exit;
            ExitOutward = exitOutward;
            Missing = missing ?? Array.Empty<Vector2Int>();
            Posts = posts ?? Array.Empty<Vector2Int>();
            Stock = stock ?? Array.Empty<Vector2Int>();
        }

        public bool IsGuarded => Kind == RoomKind.Enemies || Kind == RoomKind.Storage || Kind == RoomKind.Captive;
        /// <summary>Always a cell with a floor.</summary>
        public Vector2Int Center => Cells.min + Cells.size / 2;

        public bool Contains(Vector2Int cell)
        {
            if (!Cells.Contains(cell)) return false;
            for (int i = 0; i < Missing.Count; i++) if (Missing[i] == cell) return false;
            return true;
        }

        public IEnumerable<Vector2Int> AllCells
        {
            get { foreach (var cell in Cells.allPositionsWithin) if (Contains(cell)) yield return cell; }
        }
    }

    /// <summary>A lamp on a wall.</summary>
    public readonly struct Lamp
    {
        /// <summary>The cell it lights.</summary>
        public readonly Vector2Int Cell;
        /// <summary>Step from the cell into the wall.</summary>
        public readonly Vector2Int Wall;
        /// <summary>Cells to walk from the base door.</summary>
        public readonly int Depth;
        /// <summary>Hangs in the lair of the boss or right in front of it.</summary>
        public readonly bool IsAtBoss;
        /// <summary>Goes out now and then.</summary>
        public readonly bool IsFaulty;

        public Lamp(Vector2Int cell, Vector2Int wall, int depth, bool isAtBoss, bool isFaulty)
        {
            Cell = cell;
            Wall = wall;
            Depth = depth;
            IsAtBoss = isAtBoss;
            IsFaulty = isFaulty;
        }
    }

    /// <summary>Main way, from the cell behind the base door to the cell in front of the boss door. In a hangar its cells belong to the room, not to the corridor.</summary>
    public readonly List<Vector2Int> Path = new List<Vector2Int>();
    /// <summary>Every corridor cell: the main path, passages to side rooms and dead ends.</summary>
    public readonly List<Vector2Int> Corridor = new List<Vector2Int>();
    /// <summary>Last cell of every dead end.</summary>
    public readonly List<Vector2Int> DeadEnds = new List<Vector2Int>();
    /// <summary>Cells of the main corridor where enemies stand in the way to a distant boss.</summary>
    public readonly List<Vector2Int> Ambushes = new List<Vector2Int>();
    public readonly List<Room> Rooms = new List<Room>();
    public readonly List<Lamp> Lamps = new List<Lamp>();
    /// <summary>Cells of rooms with a hole instead of the floor. One sees over them, but nobody walks or stands there.</summary>
    public readonly List<Vector2Int> Pits = new List<Vector2Int>();

    private readonly HashSet<int> _openWalls = new HashSet<int>();
    private readonly RectInt _base;
    private readonly Vector2Int _baseDoor;
    private readonly HashSet<Vector2Int> _occupied = new HashSet<Vector2Int>();
    private readonly Dictionary<Vector2Int, int> _depth = new Dictionary<Vector2Int, int>();
    private readonly Dictionary<Vector2Int, int> _roomOf = new Dictionary<Vector2Int, int>();

    private RoundLayout(RectInt baseCells, Vector2Int baseDoor)
    {
        _base = baseCells;
        _baseDoor = baseDoor;
        foreach (var cell in baseCells.allPositionsWithin) _occupied.Add(cell);
    }

    /// <summary>Plans a round. The same arguments always give the same plan; null means no plan was found.</summary>
    public static RoundLayout Generate(int seed, RectInt baseCells, Vector2Int baseDoor, Vector2Int exit, int length, RoundPerks perks)
    {
        var random = new System.Random(seed);
        for (int attempt = 0; attempt < 200; attempt++)
        {
            var layout = new RoundLayout(baseCells, baseDoor);
            if (layout.TryBuild(random, exit, length, perks)) return layout;
        }
        return null;
    }

    /// <summary>True when one can step from a cell to the cell beside it: inside one area or through a doorway.</summary>
    public bool AreLinked(Vector2Int from, Vector2Int to)
    {
        int first = AreaOf(from), second = AreaOf(to);
        if (first == NoArea || second == NoArea) return false;
        if (first == second) return true;
        return IsDoorway(first, from, to) || IsDoorway(second, to, from);
    }

    /// <summary>The fragile wall of a hidden room is broken: one can go in from now on.</summary>
    public void OpenHidden(int room) => _openWalls.Add(room);

    /// <summary>How many hidden rooms are open, for those who keep something worked out from AreLinked.</summary>
    public int OpenedHidden => _openWalls.Count;

    /// <summary>Cells to walk from the base door, 0 outside of the round.</summary>
    public int DepthOf(Vector2Int cell) => _roomOf.TryGetValue(cell, out int room) ? Rooms[room].Depth : _depth.TryGetValue(cell, out int depth) ? depth : 0;

    /// <summary>A resource that can lie so deep in the round. Without a seeded random it may be another one the next time.</summary>
    public ResourceType ResourceAt(Vector2Int cell, System.Random random = null) => ResourceAt(random ?? new System.Random(), DepthOf(cell));

    private const int NoArea = -3, BaseArea = -2, CorridorArea = -1;

    // Area of a cell: the base, the corridor or the index of a room.
    private int AreaOf(Vector2Int cell)
    {
        if (_base.Contains(cell)) return BaseArea;
        if (_depth.ContainsKey(cell)) return CorridorArea;
        return _roomOf.TryGetValue(cell, out int room) ? room : NoArea;
    }

    private bool IsDoorway(int area, Vector2Int inside, Vector2Int outside) =>
        area == BaseArea ? inside == _baseDoor && outside == Path[0]
        : area >= 0 && (inside == Rooms[area].Door && outside == inside + Rooms[area].Outward && (Rooms[area].Kind != RoomKind.Hidden || _openWalls.Contains(area))
            || inside == Rooms[area].Exit && outside == inside + Rooms[area].ExitOutward);

    // ===== Planning =====

    private bool TryBuild(System.Random random, Vector2Int exit, int length, RoundPerks perks)
    {
        bool Has(RoundPerks perk) => (perks & perk) != 0;

        // Without Buildings nothing below asks random for one number more or less: rounds of older slots must stay as they were.
        bool hasBuildings = Has(RoundPerks.Buildings);
        if (!TryBuildPath(random, exit, length, hasBuildings ? HangarsAt(length) : 0)) return false;
        // Groups of a hangar come instead of some rooms with enemies, otherwise the round would be half as hard again.
        int spared = 0;
        foreach (var room in Rooms) spared += room.Posts.Count;
        spared = (spared + 1) / 2;

        // What every round has. The first finds lie near the base, in front of the enemies.
        if (Has(RoundPerks.Blueprint) && !TryAddBranch(random, RoomKind.Blueprint, ResourceType.None, 2, SafeDepth)) return false;
        if (!TryAddBranch(random, RoomKind.Resources, ResourceType.Wood, 2, SafeDepth + 2)) return false;
        if (!TryAddBranch(random, RoomKind.Enemies, ResourceType.None, SafeDepth, length)) return false;
        if (!TryAddDeadEnd(random, 2, length)) return false;
        // Better materials are worth a long way.
        if (length >= 30 && !TryAddBranch(random, RoomKind.Resources, ResourceType.Metal, 20, length)) return false;
        if (length < 30 && Has(RoundPerks.IronVein) && !TryAddBranch(random, RoomKind.Resources, ResourceType.Metal, length / 2, length)) return false;
        if (length >= 60 && !TryAddBranch(random, RoomKind.Resources, ResourceType.Circuits, 45, length)) return false;

        for (int i = length / 3; i > 0; i--)
        {
            int dice = random.Next(100);
            if (dice < 27 && spared > 0) spared--;
            else if (dice < 27) TryAddBranch(random, RoomKind.Enemies, ResourceType.None, SafeDepth, int.MaxValue);
            else if (dice < 52) TryAddBranch(random, RoomKind.Resources, ResourceType.None, 2, int.MaxValue);
            else if (dice < 62) TryAddBranch(random, RoomKind.Storage, ResourceType.None, SafeDepth, int.MaxValue);
            else if (dice < 69) TryAddBranch(random, RoomKind.Tape, ResourceType.None, SafeDepth, int.MaxValue);
            else if (dice < 75) TryAddBranch(random, RoomKind.Captive, ResourceType.None, SafeDepth, int.MaxValue);
            else TryAddDeadEnd(random, 2, int.MaxValue);
        }

        // A quiet corridor keeps every second ambush. Without RealAmbushes the places taken by hangars count too: started rounds of the slots must stay as they were.
        for (int i = random.Next(24, 30), number = 0; i < Path.Count - 8; i += random.Next(16, 26))
        {
            bool isAtHangar = IsAtHangar(i);
            if (isAtHangar && Has(RoundPerks.RealAmbushes)) continue;
            if ((number++ % 2 == 1 || !Has(RoundPerks.QuietHalls)) && !isAtHangar) Ambushes.Add(Path[i]);
        }

        // The last ones: the rest of the plan is the same as without them.
        if (Has(RoundPerks.ExtraStorage) && !TryAddBranch(random, RoomKind.Storage, ResourceType.None, SafeDepth, int.MaxValue)) return false;
        if (Has(RoundPerks.Captive) && !Rooms.Exists(room => room.Kind == RoomKind.Captive)
            && !TryAddBranch(random, RoomKind.Captive, ResourceType.None, SafeDepth, int.MaxValue)) return false;
        if (Has(RoundPerks.Camp) && length >= 60 && !TryAddBranch(random, RoomKind.Camp, ResourceType.None, length * 2 / 5, length * 3 / 5)) return false;
        if (hasBuildings)
        {
            DigPits(random);
            HideRooms(random, length);
        }
        HangLamps(random);
        return true;
    }

    // ===== Hangars, pits and hidden rooms =====

    private static int HangarsAt(int length) => length < 30 ? 0 : length < 75 ? 1 : length < 120 ? 2 : 3;

    /// <summary>The main way goes on through a hall: in on one side and out on the opposite one. Its cells count for the distance to the boss like those of a corridor.</summary>
    /// <returns>Cells of the way in the hall, 0 when it does not fit.</returns>
    private int TryAddHangar(System.Random random, Vector2Int direction, int left)
    {
        var parent = Path[Path.Count - 1];
        var side = new Vector2Int(direction.y, direction.x);
        // The farther from the base, the bigger.
        int Grown(int most) => random.Next((most + 1) / 2, most + 1);
        int across = 7 + Grown(Mathf.Min(4, Path.Count / 20)), along = 6 + Grown(Mathf.Min(3, Path.Count / 25));
        if (random.Next(2) == 0) (across, along) = (along, across);
        int entrance = random.Next(1, across - 1), shift = random.Next(1, across - 1) - entrance, turn = random.Next(1, along - 1);
        if (along + Mathf.Abs(shift) > left) return 0;

        var door = parent + direction;
        var area = Span(door - side * entrance, door + side * (across - 1 - entrance) + direction * (along - 1));
        var cells = new List<Vector2Int>();
        foreach (var cell in area.allPositionsWithin) cells.Add(cell);
        if (!Fits(cells, parent)) return 0;

        var way = Line(parent, direction, turn + 1);
        way.AddRange(Line(way[way.Count - 1], side * Math.Sign(shift), Mathf.Abs(shift)));
        way.AddRange(Line(way[way.Count - 1], direction, along - 1 - turn));
        var exit = way[way.Count - 1];

        // Columns stand away from the walls and nothing touches anything else, not even at a corner: one can always walk around.
        var free = new List<Vector2Int>(cells);
        free.RemoveAll(cell => way.Contains(cell) || cell == area.min + area.size / 2);
        List<Vector2Int> Block(int count, bool atWalls, out int left)
        {
            var blocked = new List<Vector2Int>();
            for (int tries = 60; count > 0 && tries > 0 && free.Count > 0; tries--)
            {
                var block = new List<Vector2Int> { free[random.Next(free.Count)] };
                if (random.Next(2) == 0) block.Add(block[0] + Directions[random.Next(4)]);
                if (!block.TrueForAll(cell => free.Contains(cell) && (atWalls || cell.x > area.xMin && cell.x < area.xMax - 1 && cell.y > area.yMin && cell.y < area.yMax - 1))) continue;
                blocked.AddRange(block);
                free.RemoveAll(cell => block.Exists(other => IsBeside(cell, other)));
                count--;
            }
            left = count;
            return blocked;
        }
        var columns = Block(random.Next(1, 5), false, out _);
        int holes = random.Next(2, 5);
        var pits = Block(holes, true, out int notDug);

        // Nobody waits at the entrance: an enemy sees less far than three cells.
        cells.RemoveAll(cell => columns.Contains(cell) || pits.Contains(cell));
        var posts = Scatter(random, cells.FindAll(cell => Distance(cell, door) > 2 && Distance(cell, exit) > 1), cells.Count < 60 ? 2 : 3, 4);
        cells.RemoveAll(cell => way.Contains(cell) || Distance(cell, door) < 2 || Distance(cell, exit) < 2);
        var stock = new List<Vector2Int>();
        int nodes = random.Next(3, 6), corner = random.Next(4);
        for (; nodes >= 0 && cells.Count > 0; nodes--, corner++)
        {
            // The cache is the last one: at a wall, as far from both doors as it can be.
            // A node cuts a hole in the NavMesh: between a pit and a wall it would close the corner behind it, so rather not beside them.
            var target = new Vector2Int((corner & 1) == 0 ? area.xMin : area.xMax - 1, (corner & 2) == 0 ? area.yMin : area.yMax - 1);
            int Rank(Vector2Int cell) => nodes > 0 ? Distance(cell, target) * 4 + random.Next(6) + (columns.Exists(other => IsBeside(cell, other)) || pits.Exists(other => IsBeside(cell, other)) ? 100 : 0)
                : -Mathf.Min(Distance(cell, door), Distance(cell, exit)) * 4 + (cell.x == area.xMin || cell.x == area.xMax - 1 || cell.y == area.yMin || cell.y == area.yMax - 1 ? 0 : 100);
            var ranks = cells.ConvertAll(Rank);
            var place = cells[ranks.IndexOf(Min(ranks))];
            stock.Add(place);
            cells.RemoveAll(cell => IsBeside(cell, place));
        }
        if (columns.Count == 0 || holes - notDug < 2 || posts.Count < 2 || stock.Count < 4) return 0;

        foreach (var cell in area.allPositionsWithin)
        {
            _occupied.Add(cell);
            if (!columns.Contains(cell)) _roomOf[cell] = Rooms.Count;
        }
        Rooms.Add(new Room(RoomKind.Hangar, ResourceType.None, area, door, -direction, Path.Count + 1, exit, direction, columns, posts, stock));
        Pits.AddRange(pits);
        Path.AddRange(way);
        return way.Count;
    }

    private static int Min(List<int> numbers)
    {
        int min = int.MaxValue;
        foreach (int number in numbers) min = Mathf.Min(min, number);
        return min;
    }

    /// <summary>Some of these cells, no two of them nearer than this.</summary>
    private static List<Vector2Int> Scatter(System.Random random, List<Vector2Int> cells, int count, int distance)
    {
        var chosen = new List<Vector2Int>();
        while (chosen.Count < count && cells.Count > 0)
        {
            var place = cells[random.Next(cells.Count)];
            chosen.Add(place);
            cells.RemoveAll(cell => Distance(cell, place) < distance);
        }
        return chosen;
    }

    private static int Distance(Vector2Int a, Vector2Int b) => Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y);

    private static bool IsBeside(Vector2Int a, Vector2Int b) => Mathf.Abs(a.x - b.x) <= 1 && Mathf.Abs(a.y - b.y) <= 1;

    private static RectInt Span(Vector2Int corner, Vector2Int opposite)
    {
        var min = Vector2Int.Min(corner, opposite);
        return new RectInt(min, Vector2Int.Max(corner, opposite) - min + Vector2Int.one);
    }

    private bool IsAtHangar(int step)
    {
        const int near = 6;
        foreach (var room in Rooms)
            if (room.Kind == RoomKind.Hangar && step >= Path.IndexOf(room.Door) - near && step <= Path.IndexOf(room.Exit) + near) return true;
        return false;
    }

    /// <summary>Now and then a big room has a pit too.</summary>
    private void DigPits(System.Random random)
    {
        foreach (var room in Rooms)
        {
            if (room.Kind != RoomKind.Enemies && room.Kind != RoomKind.Storage || room.Cells.width < 4 || room.Cells.height < 4 || random.Next(3) > 0) continue;
            var cells = new List<Vector2Int>();
            foreach (var cell in room.AllCells) if (cell != room.Center && Distance(cell, room.Door) > 1) cells.Add(cell);
            Pits.Add(cells[random.Next(cells.Count)]);
        }
    }

    /// <summary>Rooms without a door, spread along the round. A round stays without one when there is no place for it.</summary>
    private void HideRooms(System.Random random, int length)
    {
        int count = length < 60 ? 1 : length < 110 ? 2 : 3;
        for (int i = 0; i < count; i++)
            if (!TryHideRoom(random, Mathf.Max(SafeDepth, length * i / count), length * (i + 1) / count)) TryHideRoom(random, SafeDepth, int.MaxValue);
    }

    private bool TryHideRoom(System.Random random, int minDepth, int maxDepth)
    {
        foreach (var parent in Junctions(random, minDepth, maxDepth))
        {
            var direction = Sideways(random, random.Next(2) == 0 ? Vector2Int.up : Vector2Int.right);
            for (int turn = 0; turn < 4; turn++, direction = new Vector2Int(direction.y, -direction.x))
            {
                // The entrance is a cell of its own: the room itself keeps away from the corridor, as all the others do.
                int width = random.Next(2, 4), depth = random.Next(2, 4);
                var side = new Vector2Int(direction.y, direction.x);
                var entrance = parent + direction;
                var corner = entrance - side * (width / 2);
                var area = Span(corner, corner + side * (width - 1) + direction * depth);
                var missing = Line(corner - side, side, width);
                missing.Remove(entrance);
                var cells = new List<Vector2Int>();
                foreach (var cell in area.allPositionsWithin) if (!missing.Contains(cell)) cells.Add(cell);
                if (!Fits(cells, parent)) continue;

                _occupied.UnionWith(cells);
                foreach (var cell in cells) _roomOf[cell] = Rooms.Count;
                Rooms.Add(new Room(RoomKind.Hidden, ResourceType.None, area, entrance, -direction, _depth[parent] + 1, missing: missing));
                return true;
            }
        }
        return false;
    }

    private bool IsHiddenEntrance(Vector2Int from, Vector2Int to) =>
        _roomOf.TryGetValue(to, out int room) && Rooms[room].Kind == RoomKind.Hidden && to == Rooms[room].Door && from == to + Rooms[room].Outward;

    /// <summary>On the walls and on the columns, no two of them close together.</summary>
    private void LightHangar(System.Random random, Room hangar)
    {
        var cells = new List<Vector2Int>(hangar.AllCells);
        cells.RemoveAll(cell => cell == hangar.Door || cell == hangar.Exit);
        while (cells.Count > 0)
        {
            var cell = cells[random.Next(cells.Count)];
            cells.Remove(cell);
            if (TryHangLamp(random, cell, hangar.Depth, false)) cells.RemoveAll(other => Distance(other, cell) < 4);
        }
    }

    /// <summary>A lamp for every few corridor cells and one or two for a room.</summary>
    private void HangLamps(System.Random random)
    {
        int dark = 1;
        foreach (var cell in Corridor)
        {
            if (cell == Path[0] || ++dark < 4 || !TryHangLamp(random, cell, _depth[cell], Path.IndexOf(cell) >= Path.Count - 5)) continue;
            dark = random.Next(2);
        }

        foreach (var room in Rooms)
        {
            if (room.Kind == RoomKind.Hangar)
            {
                LightHangar(random, room);
                continue;
            }

            var center = room.Center;
            var walls = new List<Vector2Int>
            {
                new Vector2Int(center.x, room.Cells.yMax - 1), new Vector2Int(room.Cells.xMin, center.y),
                new Vector2Int(room.Cells.xMax - 1, center.y), new Vector2Int(center.x, room.Cells.yMin)
            };
            for (int left = room.Cells.width * room.Cells.height > 12 ? 2 : 1; left > 0 && walls.Count > 0;)
            {
                int pick = walls.Count == 4 ? 0 : random.Next(walls.Count); // the far wall of the usual view first
                if (walls[pick] != room.Door && room.Contains(walls[pick]) && TryHangLamp(random, walls[pick], room.Depth, room.Kind == RoomKind.Boss)) left--;
                walls.RemoveAt(pick);
            }
        }
    }

    private bool TryHangLamp(System.Random random, Vector2Int cell, int depth, bool isAtBoss)
    {
        // The wall that faces the usual view is the best place.
        var wall = Vector2Int.up;
        for (int turn = random.Next(4) == 0 ? random.Next(1, 4) : 0, tries = 4; tries > 0; turn++, tries--)
        {
            wall = Directions[turn % 4];
            if (AreLinked(cell, cell + wall) || IsHiddenEntrance(cell, cell + wall)) continue;
            Lamps.Add(new Lamp(cell, wall, depth, isAtBoss, random.Next(5) == 0));
            return true;
        }
        return false;
    }

    public static readonly Vector2Int[] Directions = { Vector2Int.up, Vector2Int.left, Vector2Int.right, Vector2Int.down };

    private bool TryBuildPath(System.Random random, Vector2Int exit, int length, int hangars)
    {
        // Every second segment leads away from the base. Only the last one may turn back, so the boss door can face any side.
        var cell = _baseDoor;
        var direction = exit;
        bool isAfterHangar = false;
        for (int left = length, built = 0; left > 0;)
        {
            // The corridor runs more sideways than away from the base: the level gets wide, not only long.
            int segment = random.Next(MinSegment, direction == exit ? 7 : 11);
            if (left - segment < MinSegment) segment = left;
            left -= segment;
            if (left == 0 && direction == exit && Path.Count > 0 && !isAfterHangar && random.Next(2) == 0) direction = -exit;

            var cells = Line(cell, direction, segment);
            if (!Fits(cells, cell)) return false;
            foreach (var next in cells)
            {
                Path.Add(next);
                AddCorridor(next, Path.Count);
            }
            cell = Path[Path.Count - 1];
            isAfterHangar = built < hangars && Path.Count >= length * (built + 1) / (hangars + 1) - MinSegment;
            if (isAfterHangar)
            {
                // Straight in and straight out again. The lair is not right behind it.
                int used = TryAddHangar(random, direction, left - SafeDepth);
                if (used == 0) return false;
                left -= used;
                built++;
                cell = Path[Path.Count - 1];
            }
            else if (left > 0) direction = direction == exit ? Sideways(random, exit) : exit;
        }

        return TryAddRoom(RoomKind.Boss, ResourceType.None, cell, new List<Vector2Int>(), direction, 5, 5);
    }

    /// <summary>A side corridor with a room at its end.</summary>
    private bool TryAddBranch(System.Random random, RoomKind kind, ResourceType resource, int minDepth, int maxDepth)
    {
        bool isCamp = kind == RoomKind.Camp;
        foreach (var parent in Junctions(random, minDepth, maxDepth))
        {
            if (isCamp && !Path.Contains(parent)) continue; // it shortens the way for everyone, so it lies beside the main corridor

            var direction = Sideways(random, random.Next(2) == 0 ? Vector2Int.up : Vector2Int.right);
            for (int turn = 0; turn < 4; turn++, direction = new Vector2Int(direction.y, -direction.x))
            {
                if (_occupied.Contains(parent + direction)) continue;

                // The way to the first finds and to the camp is short, the others may lie around a corner.
                bool near = isCamp || maxDepth <= SafeDepth + 2;
                var passage = Line(parent, direction, random.Next(1, near ? 3 : 7));
                var last = direction;
                if (!near && passage.Count > 2 && random.Next(2) == 0)
                {
                    last = Sideways(random, direction);
                    passage.AddRange(Line(passage[passage.Count - 1], last, random.Next(2, 6)));
                }

                bool small = kind != RoomKind.Enemies && kind != RoomKind.Storage;
                int width = small ? 3 : random.Next(3, 6), depth = small ? 3 : random.Next(3, 6);
                int cells = _depth[parent] + passage.Count;
                var found = resource != ResourceType.None || kind != RoomKind.Resources && kind != RoomKind.Storage ? resource : ResourceAt(random, cells);
                if (TryAddRoom(kind, found, parent, passage, last, width, depth)) return true;
            }
        }
        return false;
    }

    private bool TryAddDeadEnd(System.Random random, int minDepth, int maxDepth)
    {
        foreach (var parent in Junctions(random, minDepth, maxDepth))
        {
            var direction = Sideways(random, random.Next(2) == 0 ? Vector2Int.up : Vector2Int.right);
            for (int turn = 0; turn < 4; turn++, direction = new Vector2Int(direction.y, -direction.x))
            {
                if (_occupied.Contains(parent + direction)) continue;

                // It turns once, so it cannot be told from a room passage at the junction.
                var cells = Line(parent, direction, random.Next(2, 6));
                cells.AddRange(Line(cells[cells.Count - 1], Sideways(random, direction), random.Next(2, 6)));
                if (!Fits(cells, parent)) continue;
                AddPassage(parent, cells);
                DeadEnds.Add(cells[cells.Count - 1]);
                return true;
            }
        }
        return false;
    }

    /// <summary>Corridor cells of the wanted depth in a random order. The ways to the base and to the boss stay free.</summary>
    private List<Vector2Int> Junctions(System.Random random, int minDepth, int maxDepth)
    {
        var cells = Corridor.FindAll(cell => _depth[cell] >= minDepth && _depth[cell] <= maxDepth && !DeadEnds.Contains(cell));
        cells.Remove(Path[Path.Count - 1]);
        cells.Remove(Path[Path.Count - 2]);
        for (int i = cells.Count - 1; i > 0; i--)
        {
            int other = random.Next(i + 1);
            (cells[i], cells[other]) = (cells[other], cells[i]);
        }
        return cells;
    }

    private static ResourceType ResourceAt(System.Random random, int depth)
    {
        int dice = random.Next(100);
        if (depth >= 45 && dice < 30) return ResourceType.Circuits;
        if (depth >= 20 && dice < 60) return ResourceType.Metal;
        return ResourceType.Wood;
    }

    private bool TryAddRoom(RoomKind kind, ResourceType resource, Vector2Int parent, List<Vector2Int> passage, Vector2Int direction, int width, int depth)
    {
        var across = new Vector2Int(direction.y, direction.x);
        var door = (passage.Count > 0 ? passage[passage.Count - 1] : parent) + direction;
        var corner = door - across * (width / 2);
        var opposite = corner + across * (width - 1) + direction * (depth - 1);
        var min = Vector2Int.Min(corner, opposite);
        var area = new RectInt(min, Vector2Int.Max(corner, opposite) - min + Vector2Int.one);

        var cells = new List<Vector2Int>(passage);
        foreach (var cell in area.allPositionsWithin) cells.Add(cell);
        if (!Fits(cells, parent)) return false;

        AddPassage(parent, passage);
        _occupied.UnionWith(cells);
        foreach (var cell in area.allPositionsWithin) _roomOf[cell] = Rooms.Count;
        Rooms.Add(new Room(kind, resource, area, door, -direction, _depth[door - direction] + 1));
        return true;
    }

    private void AddPassage(Vector2Int parent, List<Vector2Int> cells)
    {
        for (int i = 0; i < cells.Count; i++) AddCorridor(cells[i], _depth[parent] + i + 1);
    }

    private void AddCorridor(Vector2Int cell, int depth)
    {
        Corridor.Add(cell);
        _occupied.Add(cell);
        _depth[cell] = depth;
    }

    // New cells keep one empty cell around everything already planned, except beside the corridor cell they grow from.
    private bool Fits(List<Vector2Int> cells, Vector2Int parent)
    {
        foreach (var cell in cells)
        {
            if (_occupied.Contains(cell)) return false;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                {
                    var near = cell + new Vector2Int(x, y);
                    if (_occupied.Contains(near) && (near - parent).sqrMagnitude > 1) return false;
                }
        }
        return true;
    }

    private static List<Vector2Int> Line(Vector2Int from, Vector2Int direction, int count)
    {
        var cells = new List<Vector2Int>();
        for (int i = 1; i <= count; i++) cells.Add(from + direction * i);
        return cells;
    }

    private static Vector2Int Sideways(System.Random random, Vector2Int direction) =>
        new Vector2Int(direction.y, direction.x) * (random.Next(2) == 0 ? 1 : -1);
}
