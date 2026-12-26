using System;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using UnityEngine;

/// <summary>
/// Everything the tribe has come across in the round (docs-roomhorror/specs/round-journal.md). Nothing is kept in the slot:
/// the rows are read from the state of the round, only their order and the last picture of a closed round live here.
/// </summary>
public sealed class RoundJournal
{
    public sealed class Entry
    {
        // Asked when the row is drawn: the language can change after the round has gone.
        public Func<string> Title, State;
        /// <summary>One word for the line of the round window, a key for Loc. Null: never counted.</summary>
        public string Word;
        public Sprite Picture;
        public Vector3 Place;
        /// <summary>Found and not taken yet.</summary>
        public bool IsWaiting;
        /// <summary>Taken or empty: grey, below the others.</summary>
        public bool IsEmpty;
        internal int Depth, Order;
    }

    private readonly Dictionary<(char kind, int number), Entry> _entries = new Dictionary<(char, int), Entry>();
    private readonly ResourceUiDefinitionSet _resources;
    private readonly Sprite _plain;
    private RoundLayout _layout;

    /// <summary>The journal of the open scene, null before its window has woken up.</summary>
    public static RoundJournal Current { get; private set; }

    /// <param name="plain">Picture of the things that have none of their own.</param>
    public RoundJournal(ResourceUiDefinitionSet resources, Sprite plain)
    {
        _resources = resources;
        _plain = plain;
        Current = this;
    }

    /// <summary>The round goes on, its places can be shown.</summary>
    public bool IsLive { get; private set; }
    public int Waiting => IsLive ? _entries.Values.Count(entry => entry.IsWaiting) : 0;
    /// <summary>The new ones first, taken and empty below.</summary>
    public IEnumerable<Entry> Rows => _entries.Values.OrderBy(entry => entry.IsEmpty).ThenByDescending(entry => entry.Order);

    /// <summary>A line for the facts of the round window, empty when there is nothing to name.</summary>
    public string Left()
    {
        if (Waiting == 0) return "";
        string names = string.Join(", ", _entries.Values.Where(entry => entry.IsWaiting).OrderBy(entry => entry.Order).GroupBy(entry => entry.Word)
            .Select(same => Loc.T(same.Key) + (same.Count() > 1 ? " ×" + same.Count() : "")));
        return Loc.F("Не взято: {0}", names);
    }

    /// <summary>Reads the round. After its end the rows stay as they were until the next one is built.</summary>
    public void Collect()
    {
        RoundManager rounds = RoundManager.Instance;
        IsLive = rounds && (rounds.State == RoundManager.RoundState.Running || rounds.State == RoundManager.RoundState.Returning);
        if (rounds && rounds.State == RoundManager.RoundState.Building) _entries.Clear();
        if (!IsLive) return;

        FogOfWar fog = FogOfWar.Current;
        RoundLayout layout = fog.GetComponent<StagedDungeonGenerationManager>().Layout;
        if (layout != _layout) _entries.Clear();
        _layout = layout;

        var contents = fog.GetComponent<RoundContents>();
        var seen = new List<((char, int) key, Entry entry)>();
        CollectFinds(fog, contents, seen);
        CollectPlaces(fog, contents, seen);
        CollectRooms(fog, contents, rounds, seen);
        for (int i = 0; i < FragileWall.Found.Count; i++)
        {
            FragileWall wall = FragileWall.Found[i];
            if (!wall) continue;
            bool isBroken = wall.IsBroken;
            Add(seen, ('w', i), "Хрупкая стена", () => isBroken ? Loc.T("разбита") : Loc.T("не разбита"), _plain, wall.transform.position,
                layout.DepthOf(fog.CellOf(wall.transform.position)), "хрупкая стена", !isBroken, isBroken);
        }

        // Rows of one pass come in the order of their depth: after loading the whole list is by the way from the door.
        int next = _entries.Count == 0 ? 0 : _entries.Values.Max(entry => entry.Order) + 1;
        foreach (var (key, entry) in seen.OrderBy(found => found.entry.Depth))
        {
            entry.Order = _entries.TryGetValue(key, out Entry old) ? old.Order : next++;
            _entries[key] = entry;
        }
    }

    private static void Add(List<((char, int), Entry)> seen, (char, int) key, string title, Func<string> state, Sprite picture, Vector3 place, int depth,
        string word = null, bool isWaiting = false, bool isEmpty = false) =>
        seen.Add((key, new Entry { Title = () => Loc.T(title), State = state, Picture = picture, Place = place, Depth = depth, Word = word, IsWaiting = isWaiting, IsEmpty = isEmpty }));

    private void CollectFinds(FogOfWar fog, RoundContents contents, List<((char, int), Entry)> seen)
    {
        foreach (var pair in contents.Finds)
        {
            int number = pair.Key;
            RoundFind find = pair.Value;
            bool isTaken = !find || find.IsTaken;
            // Learnt once, a taken find keeps its name and place.
            if (isTaken && _entries.TryGetValue(('f', number), out Entry known))
            {
                Func<string> title = known.Title;
                seen.Add((('f', number), new Entry { Title = title, State = () => Loc.T("взято"), Picture = known.Picture, Place = known.Place, IsEmpty = true }));
                continue;
            }

            (RoundFind.Kind kind, Vector2Int cell) = contents.SpotOf(number);
            if (!fog.IsOpen(cell)) continue;

            (string name, string word) = kind switch
            {
                RoundFind.Kind.Blueprint => ("Чертёж станка", "чертёж"),
                RoundFind.Kind.Tape => ("Моток скотча", "скотч"),
                RoundFind.Kind.Captive => ("Пленник", "пленник"),
                _ => ("Тайник", "тайник")
            };
            bool isGuarded = !isTaken && find.IsGuarded != null && find.IsGuarded();
            Add(seen, ('f', number), name, () => Loc.T(isTaken ? "взято" : isGuarded ? "стерегут враги" : "лежит"), contents.PictureOf(kind),
                fog.GetComponent<StagedDungeonGenerationManager>().CellToWorld(cell), _layout.DepthOf(cell), word, !isTaken, isTaken);
        }
    }

    private void CollectPlaces(FogOfWar fog, RoundContents contents, List<((char, int), Entry)> seen)
    {
        foreach (var pair in contents.Places)
        {
            RoundPlace place = pair.Value;
            if (!place) continue;
            Vector2Int cell = fog.CellOf(place.transform.position);
            if (!fog.IsOpen(cell)) continue;

            Sprite picture = place.GetComponentInChildren<SpriteRenderer>(true).sprite;
            if (place.Type == RoundPlace.Kind.Altar)
            {
                bool isUsed = place.IsUsed;
                Add(seen, ('p', pair.Key), "Алтарь", () => Loc.T(isUsed ? "взято" : "дар не взят"), picture, place.transform.position, _layout.DepthOf(cell), "алтарь", !isUsed, isUsed);
                continue;
            }

            bool hasDeals = false, canPay = false;
            for (int i = 0; i < place.Deals.Count; i++)
            {
                if (place.MadeOf(i) >= RoundPlace.DealLimit) continue;
                hasDeals = true;
                canPay |= CollectedResourcesManager.Instance.GetAmount(place.Deals[i].Give) >= place.Deals[i].GiveAmount;
            }
            Add(seen, ('p', pair.Key), "Лавка", () => Loc.T(hasDeals ? "обмены остались" : "обменов нет"), picture, place.transform.position, _layout.DepthOf(cell),
                "лавка", canPay, !hasDeals);
        }
    }

    /// <summary>Rooms with resources, halls, the camp and the lair of the boss.</summary>
    private void CollectRooms(FogOfWar fog, RoundContents contents, RoundManager rounds, List<((char, int), Entry)> seen)
    {
        var generator = fog.GetComponent<StagedDungeonGenerationManager>();
        var guards = Automation.SeenEnemies.Select(enemy => fog.CellOf(enemy.transform.position)).ToList();
        for (int i = 0; i < _layout.Rooms.Count; i++)
        {
            RoundLayout.Room room = _layout.Rooms[i];
            bool isHall = room.Kind == RoundLayout.RoomKind.Hangar, isMixed = isHall || room.Kind == RoundLayout.RoomKind.Hidden;
            bool isLair = room.Kind == RoundLayout.RoomKind.Boss, isCamp = room.Kind == RoundLayout.RoomKind.Camp;
            if ((isHall || isLair || isCamp) && !room.AllCells.Any(fog.IsOpen)) continue;

            Vector3 middle = generator.CellToWorld(room.Center);
            if (isLair)
            {
                bool isDead = rounds.BossIsDead;
                Add(seen, ('r', i), "Логово босса", () => Loc.T(isDead ? "повержен" : "босс жив"), _plain, middle, room.Depth, isEmpty: isDead);
                continue;
            }
            if (isCamp)
            {
                Sprite fire = RoundCamp.Current ? RoundCamp.Current.GetComponentInChildren<SpriteRenderer>(true)?.sprite : null;
                Add(seen, ('r', i), "Привал", () => Loc.T("здесь лечатся"), fire ? fire : _plain, middle, room.Depth);
                continue;
            }

            var left = new int[Price.Types.Length];
            bool hasNodes = false, hasHidden = false;
            foreach (ResourceNode node in contents.Nodes)
            {
                if (!node) continue;
                Vector2Int cell = fog.CellOf(node.transform.position);
                if (!room.Cells.Contains(cell)) continue;
                if (!fog.IsOpen(cell))
                {
                    hasHidden = true;
                    continue;
                }
                hasNodes = true;
                left[Mathf.Max(0, Array.IndexOf(Price.Types, node.Type))] += node.CurrentAmount;
            }
            if (!hasNodes && !isHall) continue;

            var amount = new Price(left[0], left[1], left[2]);
            bool isEmpty = left.Sum() == 0;
            bool isGuarded = (room.IsGuarded || isHall) && guards.Any(room.Cells.Contains);
            // A room holds one resource and is named after it, a hall and a hidden room hold several: their amounts are told with their names.
            string title = isHall ? "Ангар" : isMixed ? "Скрытая комната" : room.Resource == ResourceType.Metal ? "Железо" : room.Resource == ResourceType.Circuits ? "Электросхемы" : "Картон";
            Add(seen, ('r', i), title,
                () => isGuarded ? Loc.T("стерегут враги") : !isEmpty ? Loc.F("осталось {0}", isMixed ? amount.ToString() : left.Sum().ToString()) : Loc.T(hasHidden ? "не осмотрен" : "пусто"),
                isMixed ? _plain : _resources.GetSprite(room.Resource), middle, room.Depth, isEmpty: isEmpty && !isGuarded && !hasHidden);
        }
    }
}
