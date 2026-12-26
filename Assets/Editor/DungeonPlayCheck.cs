using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameModes;
using GameResources;
using MoreMountains.TopDownEngine;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.UI;
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using Order = SquadOrderRunner.Order;
using Room = RoundLayout.Room;
using RoomKind = RoundLayout.RoomKind;
using static PlayCheck;

/// <summary>
/// The built dungeon in Play Mode: halls and pits (docs-roomhorror/specs/rounds-and-generation.md, RND-16…RND-18), fragile walls (fragile-walls.md, WAL-1…WAL-9)
/// and the journal of the round (round-journal.md, JRN-1…JRN-8). The plans themselves are counted by RoundPlayCheck.
/// Run it from the menu or with -batchmode -executeMethod DungeonPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class DungeonPlayCheck
{
    private const int CheckSlot = 95;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    private const int Distance = 110; // the shortest round with three hidden rooms, it has two halls
    private const float SearchRadius = 5f; // of a scientist, WAL-2

    static DungeonPlayCheck() => PlayCheck.Resume(nameof(DungeonPlayCheck), CheckSlot, Check(), 4f);

    /// <summary>Nobody can fight in the beginning, and there is nothing to pay in a shop with.</summary>
    [MenuItem("Tools/Room Horror/Check Halls, Walls and Journal (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(DungeonPlayCheck), CheckSlot, slot =>
    {
        slot.BaseSeed = 12345;
        slot.Upgrades = new[] { UpgradeType.AutomationPanel, UpgradeType.AutoFight, UpgradeType.Camp }.Select(type => type.ToString()).ToList();
        slot.Squad = new List<CharacterRoleType> { CharacterRoleType.Scientist, CharacterRoleType.Worker, CharacterRoleType.Scout, CharacterRoleType.Medic };
    });

    private static readonly List<SoundId> Heard = new List<SoundId>();

    private static IEnumerator Check()
    {
        Sound.Played += Heard.Add; // the domain is reloaded after Play Mode
        yield return AtBase();
        yield return CheckEmptyJournal();
        yield return BeginRound();
        CheckHidden();
        yield return CheckJournal();
        CheckHalls();
        yield return CheckPit();
        foreach (Health enemy in RoundManager.Instance.Enemies.ToList()) if (enemy != Reserved) Kill(enemy); // the walls come one by one, nobody else must mix in
        CloseMessages();
        Require(RoundManager.Instance.EnemiesLeft == 1, $"One enemy is left for the automation, not {Enemies()}");
        yield return CheckFinding();
        yield return CheckOrders();
        yield return CheckReload();
        yield return CheckControl();
        yield return CheckAutomation();
        yield return CheckEnd();
    }

    // ===== Short names =====

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();
    private static RoundLayout Layout => FogOfWar.Current.GetComponent<StagedDungeonGenerationManager>().Layout;
    private static RoundContents Contents => FogOfWar.Current.GetComponent<RoundContents>();
    private static ManipulatorMode Selection => CameraManager.Instance.GetComponent<ManipulatorMode>();
    private static SquadOrderRunner RunnerOf(Component unit) => unit.GetComponent<SquadOrderRunner>();
    private static SquadOrderRunner[] Units(params CharacterRoleType[] roles) => Tribe.Where(unit => roles.Contains(unit.Role)).Select(RunnerOf).ToArray();
    private static SquadOrderRunner Unit(CharacterRoleType role) => Units(role)[0];
    private static SquadOrderRunner[] Fighters => Units(CharacterRoleType.Warrior, CharacterRoleType.Guard);
    private static float Flat(Vector3 offset) => Vector3.ProjectOnPlane(offset, Vector3.up).magnitude;
    private static Vector3 At(Vector2Int cell) => FogOfWar.Current.GetComponent<StagedDungeonGenerationManager>().CellToWorld(cell);
    private static Vector2Int CellOf(Component thing) => FogOfWar.Current.CellOf(thing.transform.position);
    private static int Times(SoundId id) => Heard.Count(heard => heard == id);
    private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);

    private static IEnumerable<Room> Rooms(RoomKind kind) => Layout.Rooms.Where(room => room.Kind == kind);
    private static FragileWall[] Walls => Object.FindObjectsByType<FragileWall>(FindObjectsInactive.Include, FindObjectsSortMode.None);
    private static FragileWall WallOf(int room) => Walls.Single(wall => wall.Room == room);
    /// <summary>The corridor cell in front of a hidden room.</summary>
    private static Vector2Int FrontOf(int room) => Layout.Rooms[room].Door + Layout.Rooms[room].Outward;

    private static bool IsFloor(Vector3 place) => NavMesh.SamplePosition(place, out _, 1f, NavMesh.AllAreas);

    /// <summary>Metres to walk, infinity when there is no way.</summary>
    private static float Way(Vector3 from, Vector3 to, float near)
    {
        var path = new NavMeshPath();
        if (!NavMesh.SamplePosition(from, out NavMeshHit start, near, NavMesh.AllAreas) || !NavMesh.SamplePosition(to, out NavMeshHit end, near, NavMesh.AllAreas)
            || !NavMesh.CalculatePath(start.position, end.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete) return float.PositiveInfinity;
        return path.corners.Skip(1).Select((corner, i) => Vector3.Distance(corner, path.corners[i])).Sum();
    }

    private static string Enemies() => string.Join(", ", RoundManager.Instance.Enemies.Select(enemy => $"{enemy.name} at {CellOf(enemy)}"));

    private static void Kill(Health enemy)
    {
        enemy.gameObject.SetActive(true); // one asleep in the fog is not active
        enemy.Kill();
        Object.Destroy(enemy.gameObject); // the fog would wake the dead one with full health, in the game nobody dies asleep
    }

    /// <summary>Enemies are targets here, nobody of them hits back.</summary>
    private static void StopEnemies()
    {
        foreach (Health enemy in RoundManager.Instance.Enemies) RunnerOf(enemy).enabled = false;
    }

    private static void CloseMessages()
    {
        for (var messages = Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include); messages.IsOpen;) messages.Answer(false);
    }

    /// <summary>The unit stands there without an order, that place is its post now.</summary>
    private static void Station(SquadOrderRunner unit, Vector3 place)
    {
        Put(unit, place);
        unit.CancelOrder();
    }

    // ===== The round =====

    private enum Inside { Hoard, Altar, Storage }

    /// <summary>What lies behind a wall is decided by the seed of the round, the number of the room and nothing else (RoundContents.FillHidden).</summary>
    private static Inside InsideOf(int seed, int room)
    {
        int dice = Dice(seed + 9000 + room);
        return dice < 45 ? Inside.Hoard : dice < 70 ? Inside.Altar : Inside.Storage;
    }

    private static int Dice(int seed)
    {
        UnityEngine.Random.InitState(seed);
        return UnityEngine.Random.Range(0, 100);
    }

    private static int s_first; // the hidden room whose wall is seen from two cells away, too far for a scientist
    private static Vector2Int s_along; // that way
    private static Vector2Int s_pit, s_across; // a pit of one cell in the first hall with floor on both sides of it

    /// <summary>All three kinds of hidden rooms and everything the journal can name are in one round.</summary>
    private static bool Fits(RoundLayout layout, int seed)
    {
        if (layout == null) return false;
        List<Room> rooms = layout.Rooms;
        int[] hidden = Enumerable.Range(0, rooms.Count).Where(i => rooms[i].Kind == RoomKind.Hidden).ToArray();
        if (hidden.Length != 3 || hidden.Select(i => InsideOf(seed, i)).Distinct().Count() < 3 || rooms.Count(room => room.Kind == RoomKind.Hangar) != 2) return false;
        if (new[] { RoomKind.Tape, RoomKind.Captive, RoomKind.Camp, RoomKind.Blueprint, RoomKind.Resources }.Any(kind => rooms.All(room => room.Kind != kind))) return false;
        int[] ends = layout.DeadEnds.Select((_, i) => Dice(seed + 5000 + i)).ToArray();
        if (!ends.Any(dice => dice >= 35 && dice < 50) || !ends.Any(dice => dice >= 50 && dice < 65)) return false; // an altar and a shop

        s_first = -1;
        foreach (int i in hidden)
            foreach (Vector2Int step in RoundLayout.Directions)
            {
                Vector2Int front = rooms[i].Door + rooms[i].Outward;
                if (step == rooms[i].Outward || !layout.Corridor.Contains(front) || !layout.Corridor.Contains(front + step) || !layout.Corridor.Contains(front + step * 2) || layout.DeadEnds.Contains(front + step * 2)) continue; // a shop may stand there
                s_first = i;
                s_along = step;
            }
        Room hall = rooms.First(room => room.Kind == RoomKind.Hangar);
        s_across = default;
        foreach (Vector2Int pit in layout.Pits.Where(hall.Contains))
            foreach (Vector2Int step in new[] { Vector2Int.up, Vector2Int.right })
                if (RoundLayout.Directions.All(side => !layout.Pits.Contains(pit + side)) && hall.Contains(pit + step) && hall.Contains(pit - step)) (s_pit, s_across) = (pit, step);
        return s_first >= 0 && s_across != default;
    }

    private static IEnumerator BeginRound()
    {
        RectInt cells = Generator.BaseCells;
        Vector2Int door = cells.min + cells.size / 2 + Vector2Int.right * (cells.width / 2);
        // The game takes the seed of the next round from the same chance.
        int chance = Enumerable.Range(0, 5000).First(i =>
        {
            UnityEngine.Random.InitState(i);
            int seed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
            return Fits(RoundLayout.Generate(seed, cells, door, Vector2Int.right, Distance, StagedDungeonGenerationManager.NextPerks), seed);
        });
        UnityEngine.Random.InitState(chance);
        float start = Time.realtimeSinceStartup;
        Require(RoundManager.Instance.StartRound(Distance, CorridorSide.East), "The round was not started");
        yield return Built(RoundManager.RoundState.Running, "the round was not built");
        StopEnemies();
        yield return null;
        Debug.Log($"[DungeonPlayCheck] round {chance} is built in {Time.realtimeSinceStartup - start:0.0} s");
    }

    // ===== Halls and pits =====

    private static void CheckHalls()
    {
        Room[] halls = Rooms(RoomKind.Hangar).ToArray();
        Require(halls.Length == 2, $"A round of {Distance} cells must have two halls, it has {halls.Length}");
        foreach (Room hall in halls)
        {
            string where = $"in the hall at {hall.Cells}";
            Require(Layout.Path.Contains(hall.Door) && Layout.Path.Contains(hall.Exit), $"The main way does not go through both doors {where}");
            Vector3 before = At(hall.Door + hall.Outward), behind = At(hall.Exit + hall.ExitOutward);
            float way = Way(before, behind, 1f), limit = 3f * (hall.Cells.width + hall.Cells.height + 4);
            Require(way < limit, $"The way {where} is {way:0} m long, it must be shorter than {limit:0} m");

            Require(hall.Missing.Count > 0, $"There are no columns {where}");
            foreach (Vector2Int column in hall.Missing)
            {
                Require(!IsFloor(At(column)), $"One can stand in the column {column} {where}");
                foreach (Vector2Int side in RoundLayout.Directions.Where(side => hall.Contains(column + side)))
                    Require(Physics.Linecast(At(column + side) + Vector3.up, At(column) + Vector3.up, SquadOrderRunner.WallMask), $"The column {column} has no wall to {column + side} {where}");
            }

            Vector2Int[] pits = Layout.Pits.Where(hall.Contains).ToArray();
            Require(pits.Length > 0, $"There are no pits {where}");
            foreach (Vector2Int pit in pits)
            {
                Require(!IsFloor(At(pit)), $"The pit {pit} is not cut out of the NavMesh {where}");
                foreach (Vector2Int side in RoundLayout.Directions.Where(side => hall.Contains(pit + side)))
                    Require(!Physics.Linecast(At(pit + side) + Vector3.up, At(pit) + Vector3.up, SquadOrderRunner.WallMask), $"Nobody sees or shoots over the pit {pit} {where}");
            }

            Health[] guards = RoundManager.Instance.Enemies.Where(enemy => hall.Contains(CellOf(enemy))).ToArray();
            int perPost = RoundManager.EnemiesPerRoom(Distance);
            // Some of them were killed for the journal in the other hall.
            if (hall.Cells.Equals(halls[0].Cells)) Require(hall.Posts.Count >= 2 && guards.Length == hall.Posts.Count * perPost && hall.Posts.All(post => guards.Count(guard => IsBeside(CellOf(guard), post)) >= perPost),
                $"{hall.Posts.Count} posts of {perPost} enemies have {guards.Length} of them {where}: " + string.Join(", ", guards.Select(guard => CellOf(guard))));
            foreach (Health guard in guards) Require(Way(before, guard.transform.position, 1f) < float.PositiveInfinity, $"Nobody gets to the enemy at {CellOf(guard)} {where}");

            foreach (Vector2Int place in hall.Stock.Take(hall.Stock.Count - 1))
                Require(Contents.Nodes.Count(node => node && CellOf(node) == place) == 1 && Way(before, At(place), 2.5f) < float.PositiveInfinity, $"There must be one resource at {place} {where}, and a way to it");
            Vector2Int last = hall.Stock.Last();
            Require(Contents.Finds.Keys.Any(number => Contents.SpotOf(number) == (RoundFind.Kind.Cache, last)) && Way(before, At(last), 1f) < float.PositiveInfinity, $"There must be a cache at {last} {where}, and a way to it");
        }
        Debug.Log("[DungeonPlayCheck] halls are built: " + string.Join(", ", halls.Select(hall => $"{hall.Cells.width}x{hall.Cells.height}")));
    }

    private static bool IsBeside(Vector2Int a, Vector2Int b) => Mathf.Abs(a.x - b.x) <= 1 && Mathf.Abs(a.y - b.y) <= 1;

    /// <summary>One looks over a pit of the first hall, goes around it with an order and stops at its edge under direct control.</summary>
    private static IEnumerator CheckPit()
    {
        foreach (Health enemy in RoundManager.Instance.Enemies.Where(enemy => Rooms(RoomKind.Hangar).First().Contains(CellOf(enemy))).ToList()) Kill(enemy);
        SquadOrderRunner unit = Unit(CharacterRoleType.Worker);
        Vector3 pit = At(s_pit), near = At(s_pit - s_across), far = At(s_pit + s_across), across = (far - near).normalized;
        float Away() => Mathf.Max(Mathf.Abs(unit.transform.position.x - pit.x), Mathf.Abs(unit.transform.position.z - pit.z));

        // Around the pit it is four steps, a worker sees three.
        Require(!FogOfWar.Current.IsOpen(s_pit + s_across), "The far side of the pit is open already, there is nothing to check");
        Station(unit, near);
        yield return null;
        yield return null;
        Require(FogOfWar.Current.IsOpen(s_pit + s_across), "The fog does not open over the pit");

        Require(unit.TryMove(far), "A unit has refused to go to the other side of the pit");
        yield return Until(() =>
        {
            Require(Away() > 1.5f, $"The unit walks over the pit at {pit}: {unit.transform.position}");
            return unit.Current != Order.Move;
        }, 20f, () => $"the unit does not come around the pit at {pit}: {unit.transform.position}");
        Require(Flat(unit.transform.position - far) < 1.5f, $"The unit has stopped at {unit.transform.position} instead of {far}");

        unit.GetComponent<CharacterProvider>().TakeControl();
        Put(unit, near);
        // The keys of the old input cannot be pressed from code, this is what they do.
        var movement = unit.GetComponent<Character>().FindAbility<CharacterMovement>();
        movement.ScriptDrivenInput = true;
        movement.SetMovement(new Vector2(across.x, across.z));
        for (float end = Time.time + 3f; Time.time < end;)
        {
            Require(Away() > 1.5f, $"The unit of the player walks into the pit at {pit}: {unit.transform.position}");
            yield return null;
        }
        Require(Away() < 2.3f && Flat(unit.transform.position - pit) < 2.5f, $"The unit of the player must stop at the edge of the pit at {pit}, not at {unit.transform.position}");
        movement.SetMovement(Vector2.zero);
        GiveBack();
        Debug.Log("[DungeonPlayCheck] pits work");
    }

    /// <summary>The player goes back to the strategy.</summary>
    private static void GiveBack()
    {
        if (CameraManager.Instance.IsCharacterModeActive) CameraManager.Instance.ToggleMode();
        Require(Tribe.All(unit => unit.IsAiControlled), "Somebody is still controlled by the player");
    }

    // ===== Journal =====

    private static JournalWindow Journal => Object.FindFirstObjectByType<JournalWindow>(FindObjectsInactive.Include);

    /// <summary>What the player reads, from the top.</summary>
    private static List<(string title, string state, bool isGrey, Button button)> Rows
    {
        get
        {
            var template = (Button)Field(Journal, "_rowTemplate");
            return template.transform.parent.GetComponentsInChildren<Button>().Where(row => row.transform.parent == template.transform.parent && row != template).OrderBy(row => row.transform.GetSiblingIndex()).Select(row =>
            {
                var title = row.transform.GetChild(1).GetComponent<TMP_Text>();
                return (title.text, row.transform.GetChild(2).GetComponent<TMP_Text>().text, title.color != Color.black, row);
            }).ToList();
        }
    }

    private static string Listed() => string.Join("; ", Rows.Select(row => $"{row.title}: {row.state}{(row.isGrey ? " (grey)" : "")}"));

    /// <summary>The number at the icon.</summary>
    private static int Count
    {
        get
        {
            string caption = ((TMP_Text)Field(Journal, "_iconLabel")).text;
            if (caption == Loc.T("Журнал")) return 0;
            int count = int.Parse(new string(caption.Where(char.IsDigit).ToArray()));
            Require(count > 0 && caption == Loc.F("Журнал ({0})", count), $"The icon of the journal says '{caption}'");
            return count;
        }
    }

    private static void OpenJournal() => GameObject.Find("Icons/Журнал Icon").GetComponent<Button>().onClick.Invoke();

    private static IEnumerator CheckEmptyJournal()
    {
        Require(!Journal.isActiveAndEnabled, "The journal is open from the start");
        OpenJournal();
        yield return Until(() => Journal.isActiveAndEnabled && Rows.Count == 0 && ((TMP_Text)Field(Journal, "_hint")).text == Loc.T("Записывать пока нечего"), 6f,
            () => $"the journal before the first round says '{((TMP_Text)Field(Journal, "_hint")).text}': {Listed()}");
        Require(Count == 0, $"Before the first round the icon counts {Count}");
    }

    /// <summary>The row about this appears or changes, the number at the icon changes with it. The journal reads the round twice a second.</summary>
    private static IEnumerator Shows(string title, string state, bool isGrey, int count, bool isFirst = false) =>
        Until(() => Rows.Any(row => row.title == Loc.T(title) && row.state == state && row.isGrey == isGrey) && Count == count && (!isFirst || Rows[0].title == Loc.T(title)), 8f,
            () => $"the journal does not say '{Loc.T(title)}: {state}'{(isGrey ? " in grey" : "")}{(isFirst ? " in the first row" : "")} with {count} at the icon, but {Count}: {Listed()}");

    private static IEnumerator CheckJournal()
    {
        FogOfWar fog = FogOfWar.Current;
        yield return Wait(3f);
        Require(Rows.Count == 0 && Count == 0, "A round that has just begun has nothing for the journal: " + Listed());

        // One cell loses its fog, one row comes to the top.
        var opened = new List<string>();
        IEnumerator Opens(string title, string state, Vector2Int cell, bool isCounted)
        {
            Require(!fog.IsOpen(cell) && Rows.All(row => row.title != Loc.T(title)), $"The journal knows about '{title}' under the fog: {Listed()}");
            int count = Count + (isCounted ? 1 : 0);
            fog.Look(cell, 0);
            yield return Shows(title, state, false, count, true);
            opened.Insert(0, Loc.T(title));
        }

        RoundPlace[] places = Contents.Places.Values.Where(place => !Rooms(RoomKind.Hidden).Any(room => room.Contains(CellOf(place)))).ToArray();
        RoundPlace altar = places.First(place => place.Type == RoundPlace.Kind.Altar), shop = places.First(place => place.Type == RoundPlace.Kind.Shop);
        Room captive = Rooms(RoomKind.Captive).First(), resources = Rooms(RoomKind.Resources).First(), hall = Rooms(RoomKind.Hangar).Last();
        ResourceNode node = Contents.Nodes.First(each => CellOf(each) == resources.Center);
        Vector2Int cache = hall.Stock.Last();
        yield return Opens("Чертёж станка", Loc.T("лежит"), Rooms(RoomKind.Blueprint).First().Center, true);
        yield return Opens("Моток скотча", Loc.T("лежит"), Rooms(RoomKind.Tape).First().Center, true);
        yield return Opens("Пленник", Loc.T("стерегут враги"), captive.Center, true);
        yield return Opens("Алтарь", Loc.T("дар не взят"), CellOf(altar), true);
        yield return Opens("Лавка", Loc.T("обмены остались"), CellOf(shop), false); // there is nothing to pay with
        yield return Opens(NameOf(resources.Resource), Loc.F("осталось {0}", node.CurrentAmount), resources.Center, false);
        yield return Opens("Привал", Loc.T("здесь лечатся"), Rooms(RoomKind.Camp).First().Center, false);
        yield return Opens("Логово босса", Loc.T("босс жив"), Rooms(RoomKind.Boss).First().Center, false);
        Health guard = RoundManager.Instance.Enemies.First(enemy => hall.Contains(CellOf(enemy)) && !hall.Stock.Contains(CellOf(enemy)));
        yield return Opens("Ангар", Loc.T("стерегут враги"), CellOf(guard), false);
        fog.Look(cache, 0); // the hall gets a second row
        yield return Shows("Тайник", Loc.T("лежит"), false, 5, true);
        opened.Insert(0, Loc.T("Тайник"));
        Require(Rows.Select(row => row.title).SequenceEqual(opened), $"The new ones must come first, '{string.Join(", ", opened)}': {Listed()}");
        Require(Rows.All(row => row.button.transform.GetChild(0).GetComponent<Image>().sprite), "Every row must have a picture: " + Listed());

        // The round window names them in one line, cut to its width.
        string[] words = { "чертёж", "скотч", "пленник", "алтарь", "тайник" };
        string left = Loc.F("Не взято: {0}", string.Join(", ", words.Select(Loc.T)));
        Require(RoundJournal.Current.Left() == left, $"The round window gets '{RoundJournal.Current.Left()}' instead of '{left}'");
        var facts = (TMP_Text)Field(Object.FindFirstObjectByType<RoundWindow>(), "_facts");
        yield return Until(() => facts.text.Split('\n').Last() == RoundWindow.OneLine(facts, left), 4f, () => $"the round window does not name what is left: '{facts.text}'");
        Require(facts.text.Split('\n').Last().StartsWith(Loc.F("Не взято: {0}", Loc.T(words[0]))), $"The line of the round window is too short: '{facts.text}'");

        // A click shows the place: the lair is the farthest, the blueprint is beside the base.
        foreach (var (title, cell) in new[] { ("Логово босса", Rooms(RoomKind.Boss).First().Center), ("Чертёж станка", Rooms(RoomKind.Blueprint).First().Center) })
        {
            Rows.Single(row => row.title == Loc.T(title)).button.onClick.Invoke();
            yield return Until(() => Flat(CameraManager.Instance.Target.position - At(cell)) < 0.5f, 40f, () => $"a click on '{title}' shows {CameraManager.Instance.Target.position} instead of {At(cell)}");
        }

        // Everything changes its state. What is taken goes to the bottom.
        CollectedResourcesManager stock = CollectedResourcesManager.Instance;
        foreach (ResourceType type in Price.Types.Append(ResourceType.Souls)) stock.AddResource(type, 5000);
        yield return Shows("Лавка", Loc.T("обмены остались"), false, 6);
        for (int deal = 0; deal < RoundPlace.Offers; deal++)
            for (int i = 0; i < RoundPlace.DealLimit; i++) Require(shop.TryTrade(deal), "The shop has refused");
        yield return Shows("Лавка", Loc.T("обменов нет"), true, 5);
        Require(altar.TryTakeGift(altar.Gifts[0]), "The altar has refused");
        yield return Shows("Алтарь", Loc.T("взято"), true, 4);
        Contents.Finds.Values.Single(find => find && find.Type == RoundFind.Kind.Blueprint).Click();
        CloseMessages();
        yield return Shows("Чертёж станка", Loc.T("взято"), true, 3);
        foreach (Health enemy in RoundManager.Instance.Enemies.Where(enemy => captive.Contains(CellOf(enemy))).ToList()) Kill(enemy);
        yield return Shows("Пленник", Loc.T("лежит"), false, 3);
        node.TryGather(node.CurrentAmount - 1, out _);
        yield return Shows(NameOf(resources.Resource), Loc.F("осталось {0}", 1), false, 3);
        node.TryGather(1, out _);
        yield return Shows(NameOf(resources.Resource), Loc.T("пусто"), true, 3);
        foreach (Health enemy in RoundManager.Instance.Enemies.Where(enemy => hall.Contains(CellOf(enemy)) && fog.IsOpen(CellOf(enemy))).ToList()) Kill(enemy); // another one may stand at the cache
        yield return Shows("Ангар", Loc.T("не осмотрен"), false, 3);
        Kill(RoundManager.Instance.Boss);
        CloseMessages();
        yield return Shows("Логово босса", Loc.T("повержен"), true, 3);
        Require(Rows.SkipWhile(row => !row.isGrey).All(row => row.isGrey) && Rows.Count == opened.Count, "What is taken must lie below the rest: " + Listed());
        Debug.Log("[DungeonPlayCheck] the journal: " + Listed());
    }

    private static string NameOf(ResourceType type) => type == ResourceType.Metal ? "Железо" : type == ResourceType.Circuits ? "Электросхемы" : "Картон";

    // ===== Fragile walls =====

    /// <summary>The mark of the wall on the map.</summary>
    private static object MarkerOf(FragileWall wall)
    {
        var map = Object.FindFirstObjectByType<RealtimeMinimapController>(FindObjectsInactive.Include);
        return ((IDictionary)Field(map, "_markers"))[wall.transform];
    }

    /// <summary>Floor and walls of a room that are drawn.</summary>
    private static int DrawnIn(int room) => FogOfWar.Current.GetComponent<StagedDungeonGenerationManager>().RoundRoot.Find($"{RoomKind.Hidden} room {room}").GetComponentsInChildren<Renderer>(true).Count(part => part.enabled);

    /// <summary>Nothing tells about a wall nobody has found, not even from the cell in front of it.</summary>
    private static void RequireHidden(FragileWall wall)
    {
        Room room = Layout.Rooms[wall.Room];
        Require(!FragileWall.Found.Contains(wall) && !wall.IsBroken, $"The wall of the room {wall.Room} is found");
        Require(DrawnIn(wall.Room) == 0, $"{DrawnIn(wall.Room)} parts of the hidden room {wall.Room} are drawn, they show through the edge of the fog");
        Require(wall.GetComponentsInChildren<Renderer>().All(shown => shown is ParticleSystemRenderer) && wall.GetComponentsInChildren<Collider>().Length == 0, $"The hidden wall {wall.Room} has something to see or to click");
        Require(MarkerOf(wall) == null, $"The hidden wall {wall.Room} is on the map");
        Require(Rows.All(row => row.title != Loc.T("Хрупкая стена") || FragileWall.Found.Count > 0) && Rows.All(row => row.title != Loc.T("Скрытая комната") || FragileWall.Found.Exists(found => found.IsBroken)), "The journal knows about a hidden wall: " + Listed());
        Require(room.AllCells.All(cell => !FogOfWar.Current.IsOpen(cell)), $"There is no fog over the hidden room {wall.Room}");
        Require(float.IsInfinity(Way(At(FrontOf(wall.Room)), At(room.Center), 1f)), $"There is a way into the hidden room {wall.Room}");
        Require(Physics.Linecast(At(FrontOf(wall.Room)) + Vector3.up, At(room.Door) + Vector3.up, SquadOrderRunner.WallMask), $"There is no wall in front of the hidden room {wall.Room}");
    }

    private static void CheckHidden()
    {
        Require(Rooms(RoomKind.Hidden).Count() == 3 && Walls.Length == 3 && FragileWall.Found.Count == 0, $"There must be three hidden rooms and nobody knows about them: {Walls.Length} walls, {FragileWall.Found.Count} are found");
        foreach (FragileWall wall in Walls) RequireHidden(wall);
    }

    /// <summary>Only a scientist finds a wall, and only when it looks at one not farther than 5 m.</summary>
    private static IEnumerator CheckFinding()
    {
        FragileWall wall = WallOf(s_first);
        Vector2Int front = FrontOf(s_first);
        SquadOrderRunner[] others = { Unit(CharacterRoleType.Worker), Unit(CharacterRoleType.Scout), Unit(CharacterRoleType.Medic) };
        for (int i = 0; i < others.Length; i++) Station(others[i], At(front) + new Vector3(s_along.x, 0f, s_along.y) * (i - 1));
        SquadOrderRunner scientist = Unit(CharacterRoleType.Scientist);
        Station(scientist, At(front + s_along));
        yield return Wait(4f);
        Require(others.All(unit => !unit.TryInspect(At(front))), "Only scientists look at walls");
        RequireHidden(wall);
        Click(At(front) + new Vector3(-Layout.Rooms[s_first].Outward.x, 0f, -Layout.Rooms[s_first].Outward.y), "PerformClickSelection");
        Require(Selection.Feedback == null, $"A click beside a hidden wall says '{Selection.Feedback}'");
        foreach (SquadOrderRunner unit in others) Station(unit, At(Layout.Path[1]));

        Vector3 far = At(front + s_along * 2);
        Require(Flat(far - wall.transform.position) > SearchRadius && !Physics.Linecast(far + Vector3.up, wall.transform.position + Vector3.up, SquadOrderRunner.WallMask), $"{far} is not a place to see the wall from afar");
        Require(scientist.TryInspect(far), "The scientist has refused to look at a wall");
        yield return Until(() => scientist.HasLooked, 20f, () => "the scientist does not look at the wall: " + Describe(scientist));
        Require(Flat(scientist.transform.position - wall.transform.position) > SearchRadius && FragileWall.Found.Count == 0, $"From {Flat(scientist.transform.position - wall.transform.position):0.0} m a scientist finds a wall it is not sent to: {FragileWall.Found.Count} walls, " + Describe(scientist));
        RequireHidden(wall);
        scientist.CancelOrder(); // the automation does not take back what others have ordered

        // The way of the player: the group explores, nobody says where.
        float away = float.PositiveInfinity;
        void Measure(SoundId id)
        {
            if (id == SoundId.WallFound) away = Flat(scientist.transform.position - wall.transform.position);
        }
        Sound.Played += Measure;
        int count = Count, sounds = Times(SoundId.WallFound);
        float start = Time.unscaledTime;
        TribeBehavior.SetWork(TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0], TribeWork.Explore);
        yield return Until(() => FragileWall.Found.Count > 0, 120f, () => "the scientist does not find the wall: " + Describe(scientist));
        Sound.Played -= Measure;
        Require(FragileWall.Found.Single() == wall && away <= SearchRadius && scientist.Current == Order.Inspect, $"The wall was found from {away:0.0} m: " + Describe(scientist));
        TribeBehavior.SetWork(TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0], TribeWork.Wait);
        Require(Times(SoundId.WallFound) == sounds + 1 && Selection.Feedback == Loc.T("Учёный нашёл хрупкую стену: её сломает воин или броневой"), $"The found wall is heard {Times(SoundId.WallFound) - sounds} times, the squad window says '{Selection.Feedback}'");
        CameraManager.Instance.Show(wall.transform.position);
        yield return Shows("Хрупкая стена", Loc.T("не разбита"), false, count + 1, true);
        Require(DrawnIn(s_first) == 0, "The room behind a wall that still stands is drawn");
        yield return CheckLooks(wall);
        Debug.Log($"[DungeonPlayCheck] a scientist has found the wall from {away:0.0} m in {(Time.unscaledTime - start) * 4f:0} s of the game");
    }

    /// <summary>A found wall is seen and clicked from all four sides and is on the map.</summary>
    private static IEnumerator CheckLooks(FragileWall wall)
    {
        foreach (SquadOrderRunner unit in Tribe.Select(RunnerOf)) Station(unit, At(Layout.Path[1])); // a unit in front of the stones would get the click
        var rubble = (GameObject)Field(wall, "_rubble");
        var cracks = (SpriteRenderer)Field(wall, "_cracks");
        bool wereSeen = false;
        for (int side = 0; side < 4; side++)
        {
            CameraManager.Instance.TurnView(1);
            yield return Wait(3f); // the turn takes real time
            Require(rubble.activeInHierarchy && rubble.GetComponentInChildren<SpriteRenderer>().enabled, $"The stones are not seen from the side {CameraManager.Instance.ViewSide}");
            Click(rubble.transform.position, "PerformClickSelection", wall);
            Require(Selection.Feedback == Loc.T("Хрупкая стена: её сломает воин или броневой, щёлкните правой"), $"A click on the stones from the side {CameraManager.Instance.ViewSide} says '{Selection.Feedback}'");
            if (!cracks.gameObject.activeInHierarchy) continue;
            wereSeen = true;
            Selection.Tell("");
            Click(cracks.transform.position, "PerformClickSelection", wall);
            Require(Selection.Feedback == Loc.T("Хрупкая стена: её сломает воин или броневой, щёлкните правой"), $"A click on the cracks says '{Selection.Feedback}'");
        }
        Require(wereSeen, "The cracks are not seen from any side");
        yield return Until(() => MarkerOf(wall) != null, 8f, "the found wall is not on the map");
    }

    /// <summary>The pointer of a batch run cannot be moved, so the camera is: the place gets under the pointer until the end of the frame.</summary>
    private static object Click(Vector3 place, string handler, FragileWall expected = null)
    {
        Camera camera = CameraManager.Instance.mainCamera;
        Ray ray = camera.ScreenPointToRay(Input.mousePosition);
        new Plane(Vector3.up, place).Raycast(ray, out float distance);
        camera.transform.position += place - ray.GetPoint(distance);
        CameraManager.Instance.PointerRaycast(out RaycastHit hit);
        Require(!expected || hit.collider && hit.collider.GetComponentInParent<FragileWall>() == expected, $"The pointer is over {(hit.collider ? hit.collider.name : "nothing")} instead of the wall, the side is {CameraManager.Instance.ViewSide}");
        return typeof(ManipulatorMode).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Selection, null);
    }

    /// <summary>The right button over the stones.</summary>
    private static void Send(FragileWall wall) =>
        Require((bool)Click(((GameObject)Field(wall, "_rubble")).transform.position, "SendFightersToPointer", wall), "The right button does not know the wall");

    private static void Select(params SquadOrderRunner[] units)
    {
        Selection.ClearSelection();
        foreach (SquadOrderRunner unit in units) typeof(ManipulatorMode).GetMethod("AddToSelection", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Selection, new object[] { unit.gameObject });
    }

    private static int Blows(FragileWall wall) => (int)Field(wall, "_blows");

    private static IEnumerator CheckOrders()
    {
        FragileWall wall = WallOf(s_first);
        Vector2Int front = FrontOf(s_first);
        SquadOrderRunner worker = Unit(CharacterRoleType.Worker);
        Require(Fighters.Length == 0, "Nobody can fight yet");
        int errors = Times(SoundId.UiError);
        Send(wall);
        Require(Selection.Feedback == Loc.T("Стену сломает только воин или броневой, а их нет") && Times(SoundId.UiError) == errors + 1, $"Without fighters the wall says '{Selection.Feedback}'");
        Require(Units(CharacterRoleType.Scientist, CharacterRoleType.Worker, CharacterRoleType.Scout, CharacterRoleType.Medic).All(unit => !unit.TryBreak(wall)), "Only fighters break walls");

        foreach (CharacterRoleType role in new[] { CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Guard, CharacterRoleType.Guard }) CharacterSpawner.Instance.SpawnCharacter(role);
        yield return Wait(0.5f);
        SquadOrderRunner[] fighters = Fighters;
        SquadOrderRunner first = fighters[0];
        foreach (SquadOrderRunner unit in fighters) Station(unit, At(Layout.Path[1]));
        Station(first, At(front + s_along));
        yield return null;

        var cracks = (SpriteRenderer)Field(wall, "_cracks");
        var looks = new List<Sprite>();
        void Look(SoundId id)
        {
            if (id == SoundId.WallHit) looks.Add(cracks.sprite);
        }
        Sound.Played += Look;

        // The nearest one goes when nobody who can do it is selected.
        Select(worker);
        Send(wall);
        string name = first.GetComponent<CharacterRoleProfile>().DisplayName;
        Require(first.Current == Order.Break && fighters.Skip(1).All(unit => unit.Current == Order.None) && worker.Current == Order.None, "Only the nearest fighter must go to the wall: " + Describe(fighters));
        Require(Selection.Feedback == Loc.F("{0}. Стены ломают только воины и броневые", Loc.F("Послан: {0}", name)), $"The answer with a worker selected is '{Selection.Feedback}'");
        first.CancelOrder();
        Select();
        Send(wall);
        Require(first.Current == Order.Break && Selection.Feedback == Loc.F("Послан: {0}", name), $"With nobody selected '{Selection.Feedback}': " + Describe(fighters));

        // One blow in two seconds, new orders do not make it faster.
        yield return Until(() => Blows(wall) == 1, 10f, () => "the warrior does not strike the wall: " + Describe(first));
        Require(Times(SoundId.WallHit) == 1, "A blow at the wall is silent");
        float start = Time.time;
        yield return Until(() => Blows(wall) == 3, 6f, () => $"the warrior has struck {Blows(wall)} times: " + Describe(first));
        Require(Time.time - start > 3f, $"Two more blows took {Time.time - start:0.0} s instead of 4");
        start = Time.time;
        while (Time.time - start < 3.5f)
        {
            Require(first.TryBreak(wall), "The warrior has refused to go on");
            yield return null;
        }
        Require(Blows(wall) <= 5, $"With an order in every frame the warrior has struck {Blows(wall) - 3} times in 3.5 s");

        // An enemy takes it away from the wall for a while.
        GameObject group = AddEnemies(At(front + s_along * 2));
        var enemy = group.GetComponentInChildren<Health>();
        RunnerOf(enemy).enabled = false;
        yield return Until(() => first.Target == enemy, 5f, () => "the warrior does not see the enemy: " + Describe(first));
        int before = Blows(wall);
        yield return Wait(2f);
        Require(Blows(wall) == before && first.Target == enemy, "The warrior goes on with the wall beside an enemy: " + Describe(first));
        enemy.SetHealth(1f);
        yield return Until(() => enemy.CurrentHealth <= 0f, 10f, () => "the warrior does not kill the enemy: " + Describe(first));
        yield return Until(() => first.Current == Order.Break && Blows(wall) > before, 10f, () => "the warrior does not come back to the wall: " + Describe(first));
        Object.Destroy(group);

        // Everybody together, the worker of the selection is not asked.
        before = Blows(wall);
        Require(before < FragileWall.Blows - 2, $"The wall has {before} blows already, there is nothing left for the others");
        foreach (SquadOrderRunner unit in fighters.Skip(1)) Put(unit, At(front + s_along));
        Select(fighters.Append(worker).ToArray());
        Send(wall);
        Require(Selection.Feedback == Loc.F("Приказ принят: {0} из {1}", 5, 5) && fighters.All(unit => unit.Current == Order.Break) && worker.Current == Order.None, $"Five selected fighters: '{Selection.Feedback}', " + Describe(fighters));
        Vector3[] places = fighters.Select(unit => (Vector3)Field(unit, "_wallPlace")).ToArray();
        Require(places.All(place => places.Count(other => Flat(other - place) < 0.5f) == 1), "Everybody needs an own place at the wall: " + string.Join(", ", places));
        Select();
        yield return Until(() => wall.IsBroken, 15f, () => $"five fighters have not broken the wall, {Blows(wall)} blows: " + Describe(fighters));
        Sound.Played -= Look;
        Require(looks.Distinct().Count() == 3 && looks[0] != looks.Last(), "The cracks must grow twice: " + string.Join(", ", looks.Select(look => look.name)));
        yield return CheckOpened(wall, fighters[0]);
        Require(Times(SoundId.WallHit) == FragileWall.Blows - 1 && Times(SoundId.WallBroken) == 1, $"The wall was broken by {Times(SoundId.WallHit)} blows and {Times(SoundId.WallBroken)} last ones");
        yield return Until(() => fighters.All(unit => unit.Current == Order.None), 5f, () => "the fighters go on without a wall: " + Describe(fighters));
        Debug.Log("[DungeonPlayCheck] fighters break the wall");
    }

    /// <summary>The room behind a broken wall is open for the fog, the tribe and the map, and holds what it has to.</summary>
    private static IEnumerator CheckOpened(FragileWall wall, SquadOrderRunner unit)
    {
        Room room = Layout.Rooms[wall.Room];
        string where = $"in the hidden room {wall.Room}";
        yield return null;
        yield return null;
        Require(FogOfWar.Current.IsOpen(room.Door) && FogOfWar.Current.IsOpen(room.Door - room.Outward), $"The fog has not gone {where}");
        Require(DrawnIn(wall.Room) > 0, $"Nothing is drawn {where}");
        Require(!Physics.Linecast(At(FrontOf(wall.Room)) + Vector3.up, At(room.Door) + Vector3.up, SquadOrderRunner.WallMask), $"The wall still stands {where}");
        yield return Until(() => !float.IsInfinity(Way(At(FrontOf(wall.Room)), At(room.Door - room.Outward), 1f)), 1f, $"there is no way {where}");
        yield return Until(() => MarkerOf(wall) == null, 8f, "the broken wall is still on the map");

        Inside inside = InsideOf(FogOfWar.Current.GetComponent<StagedDungeonGenerationManager>().Seed, wall.Room);
        (int number, RoundFind find)[] finds = Contents.Finds.Where(pair => room.Contains(Contents.SpotOf(pair.Key).cell)).Select(pair => (pair.Key, pair.Value)).ToArray();
        RoundPlace[] places = Contents.Places.Values.Where(place => room.Contains(CellOf(place))).ToArray();
        ResourceNode[] nodes = Contents.Nodes.Where(node => node && room.Contains(CellOf(node))).ToArray();
        string held = $"{inside} {where}: {finds.Length} finds, {places.Length} places, {nodes.Length} resources";
        switch (inside)
        {
            case Inside.Hoard:
                Require(finds.Length >= 2 && finds.Length <= 3 && places.Length + nodes.Length == 0 && finds.All(each => Contents.SpotOf(each.number).kind == RoundFind.Kind.Cache), held);
                foreach (RoundFind cache in finds.Select(each => each.find).Where(find => find && !find.IsTaken))
                {
                    // Twice as much as in a dead end so deep, PLC-7.
                    int usual = cache.Loot.Cardboard > 0 ? 40 : cache.Loot.Iron > 0 ? 16 : 7, loot = cache.Loot.Cardboard + cache.Loot.Iron + cache.Loot.Circuits;
                    float rich = usual * 2f * (1f + Distance / 100f) * Mathf.Lerp(0.75f, 1.25f, (float)room.Depth / Distance);
                    Require(Mathf.Abs(loot - rich) <= 1f, $"A cache of the hoard has {loot} instead of {rich:0}");
                }
                break;
            case Inside.Altar:
                Require(places.Length == 1 && places[0].Type == RoundPlace.Kind.Altar && finds.Length + nodes.Length == 0, held);
                AltarGifts gift = places[0].Gifts.First(each => (RoundManager.Instance.Gifts & each) == 0);
                int souls = CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls);
                Require(places[0].GiftPrice == 0 && places[0].TryTakeGift(gift) && CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls) == souls && (RoundManager.Instance.Gifts & gift) != 0, $"The altar costs {places[0].GiftPrice} {where}");
                break;
            default:
                Require(finds.Length == 1 && nodes.Length >= 2 && nodes.Length <= 3 && places.Length == 0 && Contents.SpotOf(finds[0].number).kind is RoundFind.Kind.Tape or RoundFind.Kind.Captive
                    && (!finds[0].find || finds[0].find.IsGuarded == null), held);
                break;
        }

        // Somebody walks in: to the find, or to the first cell behind the entrance.
        Vector2Int goal = finds.Length > 0 ? Contents.SpotOf(finds[0].number).cell : room.Door - room.Outward;
        unit.CancelOrder();
        Require(unit.TryMove(At(goal)), $"There is no way to {goal} {where}");
        yield return Until(() => unit.Current != Order.Move, 15f, () => $"the unit does not come to {goal} {where}: " + Describe(unit));
        Require(Flat(unit.transform.position - At(goal)) < 1.5f, $"The unit has not come to {goal} {where}: " + Describe(unit));
        yield return null;
        Require(finds.Length == 0 || Contents.Taken.Contains(finds[0].number), $"The find was not taken {where}");
        Require(room.AllCells.All(FogOfWar.Current.IsOpen), $"There is still fog {where}");
        Require(Object.FindObjectsByType<Lamp>(FindObjectsSortMode.None).Any(lamp => room.Contains(FogOfWar.Current.CellOf(lamp.transform.position - lamp.transform.forward))), $"There is no light {where}");
        yield return Until(() => Rows.Count(row => row.title == Loc.T("Хрупкая стена") && row.state == Loc.T("разбита") && row.isGrey) == FragileWall.Found.Count(found => found.IsBroken), 8f, () => "the journal does not know that the wall is broken: " + Listed());
        if (nodes.Length > 0) Require(Rows.Any(row => row.title == Loc.T("Скрытая комната")), "The journal has no row of the hidden storage: " + Listed());
        CloseMessages();
        Debug.Log("[DungeonPlayCheck] " + held);
    }

    // ===== Save slot =====

    private static string Sorted() => string.Join("; ", Rows.Select(row => $"{row.title}: {row.state}{(row.isGrey ? " (grey)" : "")}").OrderBy(row => row, StringComparer.Ordinal));

    /// <summary>One wall is broken, one is found, nobody knows about the third: after loading it is the same, and the journal too.</summary>
    private static IEnumerator CheckReload()
    {
        yield return Find(WallOf(Enumerable.Range(0, Layout.Rooms.Count).First(i => Layout.Rooms[i].Kind == RoomKind.Hidden && i != s_first)));
        int broken = s_first, found = FragileWall.Found.Single(wall => !wall.IsBroken).Room, unknown = Walls.Single(wall => !FragileWall.Found.Contains(wall)).Room;
        foreach (SquadOrderRunner unit in Tribe.Select(RunnerOf)) Station(unit, At(Layout.Path[1]));
        yield return Wait(3f);
        string journal = Sorted(), taken = string.Join(" ", Contents.Taken.OrderBy(number => number));
        int count = Count;

        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        Require(RoundManager.Instance.SwitchSlot(CheckSlot), "The slot was not written");
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        yield return null;
        yield return null;
        yield return Built(RoundManager.RoundState.Running, "the stored round was not built");
        StopEnemies();
        yield return null;
        Require(FragileWall.Found.Select(wall => wall.Room).OrderBy(room => room).SequenceEqual(new[] { broken, found }.OrderBy(room => room)) && WallOf(broken).IsBroken && !WallOf(found).IsBroken,
            $"The wall {broken} was broken, {found} was found, after loading: " + string.Join(", ", FragileWall.Found.Select(wall => $"{wall.Room} broken {wall.IsBroken}")));
        Require(((GameObject)Field(WallOf(found), "_rubble")).activeInHierarchy, "The found wall has lost its stones");
        Require(DrawnIn(broken) > 0 && DrawnIn(found) == 0, $"After loading {DrawnIn(broken)} parts of the open hidden room are drawn and {DrawnIn(found)} of the closed one");
        Require(!Physics.Linecast(At(FrontOf(broken)) + Vector3.up, At(Layout.Rooms[broken].Door) + Vector3.up, SquadOrderRunner.WallMask) && FogOfWar.Current.IsOpen(Layout.Rooms[broken].Center), "The broken wall stands again or its room is dark");
        yield return Until(() => !float.IsInfinity(Way(At(FrontOf(broken)), At(Layout.Rooms[broken].Door - Layout.Rooms[broken].Outward), 1f)), 1f, "the broken wall closes the way after loading");
        Require(string.Join(" ", Contents.Taken.OrderBy(number => number)) == taken, $"'{taken}' was taken, after loading '{string.Join(" ", Contents.Taken.OrderBy(number => number))}'");
        Require(RoundManager.Instance.EnemiesLeft == 1, $"One enemy was left, after loading {Enemies()}");
        // The icon counts before anybody has opened the window.
        yield return Until(() => Count == count, 8f, () => $"the icon has counted {count}, after loading {Count}");
        OpenJournal();
        yield return Until(() => Sorted() == journal, 8f, () => $"the journal was '{journal}', after loading '{Sorted()}'");
        RequireHidden(WallOf(unknown));
        Debug.Log("[DungeonPlayCheck] the slot is restored");
    }

    /// <summary>A scientist is sent to look at the wall.</summary>
    private static IEnumerator Find(FragileWall wall)
    {
        SquadOrderRunner scientist = Unit(CharacterRoleType.Scientist);
        Station(scientist, At(FrontOf(wall.Room)));
        Require(scientist.TryInspect(wall.transform.position), "The scientist has refused to look at a wall");
        yield return Until(() => FragileWall.Found.Contains(wall), 20f, () => "the scientist does not find the wall: " + Describe(scientist));
        Station(scientist, At(Layout.Path[1]));
    }

    // ===== Direct control =====

    private static IEnumerator CheckControl()
    {
        FragileWall found = FragileWall.Found.Single(wall => !wall.IsBroken), unknown = Walls.Single(wall => !FragileWall.Found.Contains(wall));
        SquadOrderRunner warrior = Unit(CharacterRoleType.Warrior), worker = Unit(CharacterRoleType.Worker);

        // The attack button only: nobody turns the unit to the wall or counts a blow for it.
        IEnumerator Strike(SquadOrderRunner unit, Vector3 place, float seconds, Func<bool> isDone)
        {
            unit.GetComponent<CharacterProvider>().TakeControl();
            Put(unit, place);
            var weapon = unit.GetComponent<Character>().FindAbility<CharacterHandleWeapon>();
            for (float end = Time.time + seconds; Time.time < end && !isDone();)
            {
                weapon.ShootStart();
                yield return null;
            }
            weapon.ShootStop();
        }

        int before = Times(SoundId.WallHit);
        yield return Strike(warrior, unknown.transform.position, 5f, () => false);
        Require(FragileWall.Found.Count == 2 && Times(SoundId.WallHit) == before && Blows(unknown) == 0, "A warrior of the player finds or breaks a wall nobody knows about");
        yield return Strike(worker, found.transform.position, 5f, () => false);
        Require(Blows(found) == 0, "A worker of the player breaks the wall");
        Vector3 aside = found.transform.position - found.transform.forward * 1.2f; // 2.2 m from the wall
        yield return Strike(warrior, aside, 5f, () => false);
        Require(Blows(found) == 0, "A warrior of the player breaks the wall from afar");
        yield return Strike(warrior, found.transform.position, 30f, () => found.IsBroken);
        Require(found.IsBroken, $"A warrior of the player has not broken the wall, {Blows(found)} blows");
        GiveBack();
        yield return CheckOpened(found, warrior);
        Debug.Log("[DungeonPlayCheck] a warrior of the player breaks the wall");
    }

    // ===== Automation =====

    /// <summary>An enemy of the round for the step of the automation, it sleeps until then. Not in a hall and not with the captive: those are needed before.</summary>
    private static Health Reserved => RoundManager.Instance.Enemies.LastOrDefault(enemy => Rooms(RoomKind.Enemies).Any(room => room.Contains(CellOf(enemy))));

    private static IEnumerator CheckAutomation()
    {
        FragileWall wall = Walls.Single(each => !FragileWall.Found.Contains(each));
        yield return Find(wall);
        SquadOrderRunner[] fighters = Fighters;
        Vector3 post = At(FrontOf(wall.Room));
        foreach (SquadOrderRunner unit in fighters) Station(unit, post);
        yield return Wait(3f);
        Require(fighters.All(unit => unit.Current == Order.None) && Blows(wall) == 0, "Without «Воины бьют сами» nobody goes to the wall: " + Describe(fighters));

        // First the enemy, then the wall, then home.
        Health enemy = RoundManager.Instance.Enemies.Single();
        enemy.gameObject.SetActive(true);
        Vector2Int place = Layout.Corridor.First(cell => FogOfWar.Current.IsOpen(cell) && cell != FrontOf(wall.Room) && Vector3.Distance(At(cell), post) > 5f && !Physics.Linecast(At(cell) + Vector3.up, post + Vector3.up, SquadOrderRunner.WallMask));
        Put(enemy, At(place));
        enemy.SetHealth(1f);
        Automation.Set(UpgradeType.AutoFight, true);
        yield return Until(() =>
        {
            Require(fighters.All(unit => unit.Current != Order.Break) && Blows(wall) == 0, "The wall must wait until the enemies are dead: " + Describe(fighters));
            return enemy.CurrentHealth <= 0f;
        }, 15f, () => "nobody fights the enemy: " + Describe(fighters));
        yield return Until(() => fighters.All(unit => unit.Current == Order.Break && unit.IsAutomatic), 6f, () => "without enemies the fighters must go to the wall: " + Describe(fighters));
        yield return Until(() => wall.IsBroken, 20f, () => $"the fighters do not break the wall themselves, {Blows(wall)} blows: " + Describe(fighters));
        yield return Until(() => fighters.All(unit => unit.Current == Order.Return && unit.IsAutomatic), 6f, () => "with nothing to do the fighters must go home: " + Describe(fighters));
        Automation.Set(UpgradeType.AutoFight, false);
        yield return CheckOpened(wall, Unit(CharacterRoleType.Warrior));
        Require(Times(SoundId.WallBroken) == 3 && Times(SoundId.WallFound) == 3, $"Three walls were found with {Times(SoundId.WallFound)} sounds and broken with {Times(SoundId.WallBroken)}");
        Debug.Log("[DungeonPlayCheck] the automation breaks the wall");
    }

    // ===== The end of the round =====

    /// <summary>The journal of a closed round can only be read, the next round takes it away.</summary>
    private static IEnumerator CheckEnd()
    {
        RoundManager rounds = RoundManager.Instance;
        yield return Wait(3f);
        string journal = Listed();
        Require(Count > 0 && Rows.All(row => row.button.interactable), "Something must be left, and every place can be shown: " + journal);
        foreach (SquadOrderRunner unit in Tribe.Select(RunnerOf)) Put(unit, At(new Vector2Int(2, 0)));
        rounds.ReturnToBase();
        yield return Built(RoundManager.RoundState.AtBase, "the round was not closed");
        yield return Wait(3f);
        Require(Listed() == journal && Count == 0, $"The journal of the round was '{journal}', after its end '{Listed()}', the icon counts {Count}");
        Require(Rows.All(row => !row.button.interactable), "Places of a closed round cannot be shown");

        Require(rounds.StartRound(RoundLayout.MinLength, CorridorSide.North), "The next round was not started");
        yield return Built(RoundManager.RoundState.Running, "the next round was not built");
        yield return Until(() => Rows.Count == 0, 8f, () => "the next round begins with an old journal: " + Listed());
        Debug.Log("[DungeonPlayCheck] the journal of a closed round works");
    }

    private static string Describe(params SquadOrderRunner[] units) => string.Join("; ", units.Select(unit =>
        $"{unit.GetComponent<CharacterRoleProfile>().Role} {unit.transform.position:F1} {(unit.IsAutomatic ? "automatic " : "")}{unit.Current}{(unit.IsInPlace ? " in place" : "")}, health {unit.GetComponent<Health>().CurrentHealth}, target {(unit.Target ? unit.Target.name : "none")}"));
}
