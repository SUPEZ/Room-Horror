using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameResources;
using MoreMountains.Tools;
using MoreMountains.TopDownEngine;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using static PlayCheck;

/// <summary>
/// Plays the whole loop in Play Mode: base, round, gathering, feeding, purchases, fights, boss, return, defeat, save slot.
/// Run it from the menu or with -batchmode -executeMethod RoundPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class RoundPlayCheck
{
    private const string Pending = "RoundPlayCheck.Pending";
    private const int CheckSlot = 99;
    private const float Speed = 4f;
    private const string LastSlotKey = "RoomHorror.LastSlot";

    static RoundPlayCheck() => PlayCheck.Resume(nameof(RoundPlayCheck), CheckSlot, Check(), Speed); // fast, the check takes about two minutes then

    [MenuItem("Tools/Room Horror/Check the Round Loop (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(RoundPlayCheck), CheckSlot);

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static int Cardboard => CollectedResourcesManager.Instance.GetAmount(DungeonMaster.Currency);
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();

    private static IEnumerator Check()
    {
        CheckLayouts();

        yield return AtBase();
        Require(Tribe.Count == 1 && Tribe[0].Role == CharacterRoleType.Worker, $"A new slot must give one worker, got {Tribe.Count}");
        Require(DungeonMaster.Current.NextUnknown == MachineType.ScholarTable, "A new slot must not know any machine");
        Require(ClosedDoors == 4, $"All 4 doors of the base must be closed, {ClosedDoors} are");
        yield return Wait(1f);

        string decals = Decals();
        Require(decals.Length > 0, "The base has no decals");
        CameraManager.Instance.TurnView(1);
        yield return Wait(1f);
        Require(Decals() == decals, "The decals of the base have changed with the view: " + string.Join(" | ", decals.Split('\n').Except(Decals().Split('\n')).Concat(Decals().Split('\n').Except(decals.Split('\n'))).Take(6)));
        CameraManager.Instance.TurnView(-1);

        yield return CheckFeedingSaved("at the base");
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, Cardboard);

        yield return CheckFirstRound();
        yield return CheckFeedingSaved("in a round");
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, Cardboard);
        yield return CheckGatheringAndFeeding();
        yield return CheckPurchases();
        yield return CheckBuilding();
        yield return CheckRoundSave();
        yield return CheckFightAndWin();
        yield return CheckSave();
        yield return CheckFailedWrite();
        Require(Decals() == decals, "The decals of the base have changed in the same slot");
        yield return CheckDefeat();
        yield return CheckDungeonUpgrades();
        yield return CheckOldRound();
        yield return CheckOldSlot();
        yield return CheckTribeUpgrades();
        yield return CheckUnknownRecords();
        CheckFreeWorker();
        yield return CheckAutomation();

        // The player's button, not a plain reload: the old scene lives one frame more.
        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        RoundManager old = RoundManager.Instance;
        old.RestartSlot();
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        yield return null;
        yield return null;
        Require(RoundManager.Instance != old && RoundManager.Instance.enabled, "The new scene has no working round manager");
        yield return Built(RoundManager.RoundState.AtBase, "the new game has not started");
        yield return Wait(1f);
        Require(Tribe.Count == 1 && Cardboard == 0 && BaseBuilding.All.Count == 0, "A new game must start from the beginning");
        Require(Decals() != decals, "A new game must get its own base");
    }

    /// <summary>All decals with their places, the walls that are hidden from the current side too.</summary>
    private static string Decals() => string.Join("\n", Object.FindObjectsByType<DecalProjector>(FindObjectsInactive.Include, FindObjectsSortMode.None)
        .Select(decal => $"{decal.material.name} {decal.transform.position:F2}").OrderBy(line => line, StringComparer.Ordinal));

    // ===== Generator =====

    /// <summary>Perks nobody has to learn.</summary>
    private const RoundPerks EveryRound = RoundPerks.Buildings | RoundPerks.RealAmbushes;

    private static void CheckLayouts()
    {
        var baseCells = new RectInt(-4, -4, 9, 9);
        var bossDoors = new Dictionary<Vector2Int, int>();
        int wanted = 0, hidden = 0, pits = 0;
        for (int seed = 0; seed < 600; seed++)
        {
            int length = RoundLayout.MinLength + seed % (RoundLayout.MaxLength - RoundLayout.MinLength + 1);
            var layout = RoundLayout.Generate(seed, baseCells, new Vector2Int(4, 0), Vector2Int.right, length, EveryRound | (seed % 2 == 0 ? RoundPerks.Blueprint : RoundPerks.None));
            Require(layout == null || layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Blueprint) == (seed % 2 == 0), $"Seed {seed}: a blueprint room is needed only while there is something to find");
            Require(layout != null, $"No layout for seed {seed}, length {length}");
            Require(layout.Path.Count == length, $"Seed {seed}: the way to the boss is {layout.Path.Count} cells instead of {length}");
            Require(layout.Rooms.Count(room => room.Kind == RoundLayout.RoomKind.Boss) == 1, $"Seed {seed}: there must be one boss room");
            Require(layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Enemies) && layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Resources),
                $"Seed {seed}: enemy and resource rooms are required");
            Require(layout.DeadEnds.Count > 0, $"Seed {seed}: no dead ends");
            CheckAmbushes(layout, $"Seed {seed}, length {length}");
            var bossDoor = layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Boss).Outward;
            bossDoors[bossDoor] = bossDoors.TryGetValue(bossDoor, out int times) ? times + 1 : 1;

            var taken = new HashSet<Vector2Int>(layout.Corridor);
            Require(taken.Count == layout.Corridor.Count, $"Seed {seed}: the corridor crosses itself");
            foreach (var cell in layout.Rooms.SelectMany(room => room.AllCells)) Require(taken.Add(cell), $"Seed {seed}: two parts of the round share the cell {cell}");
            foreach (var cell in layout.Rooms.Where(room => room.Kind == RoundLayout.RoomKind.Hangar).SelectMany(room => room.Missing)) Require(taken.Add(cell), $"Seed {seed}: the column {cell} stands in another part of the round");
            Require(!taken.Any(baseCells.Contains), $"Seed {seed}: the round goes through the base");

            wanted += length < 60 ? 1 : length < 110 ? 2 : 3;
            hidden += CheckBuildings(layout, $"Seed {seed}, length {length}");
            pits += layout.Pits.Count(pit => !layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Hangar && room.Contains(pit)));
        }
        Debug.Log($"[RoundPlayCheck] {hidden} hidden rooms of {wanted}, {pits} pits outside of hangars, sides of the boss door: " + string.Join(", ", bossDoors.Select(side => $"{side.Key} {side.Value}")));
        Require(bossDoors.Count == 4, "The boss door must be possible on any side");
        Require(hidden <= wanted && hidden > wanted * 0.95f, $"Only now and then there is no place for a hidden room, {hidden} of {wanted} have one");
        Require(pits > 0, "Rooms without a hangar must have pits too");
    }

    /// <summary>The first one is 24–29 cells away, the next ones after 16–25, none in the last 8. Nobody waits within 6 cells of a hangar, only there the corridor is quiet for longer.</summary>
    private static void CheckAmbushes(RoundLayout layout, string where)
    {
        List<int> places = layout.Ambushes.Select(cell => layout.Path.IndexOf(cell)).ToList();
        var hangars = layout.Rooms.Where(room => room.Kind == RoundLayout.RoomKind.Hangar).Select(room => (from: layout.Path.IndexOf(room.Door) - 6, to: layout.Path.IndexOf(room.Exit) + 6)).ToList();
        string found = $"{where}: ambushes on the cells {string.Join(", ", places)}, hangars on {string.Join(", ", hangars)}";
        bool IsAtHangar(int step) => hangars.Any(hangar => step >= hangar.from && step <= hangar.to);
        // An ambush that fell on a hangar is not built, but the next one is counted from its place.
        bool Reaches(int from, Func<int, bool> isStop) => Enumerable.Range(from + 16, 10).Any(step => isStop(step) || IsAtHangar(step) && Reaches(step, isStop));
        int end = layout.Path.Count - 8, last = 4;
        foreach (int place in places)
        {
            Require(place >= 24 && place < end && !IsAtHangar(place) && Reaches(last, step => step == place), found);
            last = place;
        }
        Require(Reaches(last, step => step >= end), found);
    }

    /// <summary>Hangars, pits and hidden rooms of a new round.</summary>
    /// <returns>How many hidden rooms it has.</returns>
    private static int CheckBuildings(RoundLayout layout, string where)
    {
        int length = layout.Path.Count;
        Dictionary<Vector2Int, int> steps = Steps(layout, layout.Path[0]);
        Require(steps.TryGetValue(layout.Path[length - 1], out int way) && way == length - 1, $"{where}: the shortest way to the boss is {way + 1} cells");
        Require(layout.Corridor.All(steps.ContainsKey) && !layout.Path.Any(layout.Pits.Contains), $"{where}: a pit lies on the way");

        int hangars = 0, hidden = 0;
        for (int i = 0; i < layout.Rooms.Count; i++)
        {
            RoundLayout.Room room = layout.Rooms[i];
            string what = $"{where}: the {room.Kind} room {room.Cells}";
            List<Vector2Int> cells = room.AllCells.ToList(), pits = cells.Where(layout.Pits.Contains).ToList();
            if (room.Kind == RoundLayout.RoomKind.Hidden)
            {
                hidden++;
                Require(!cells.Any(steps.ContainsKey) && pits.Count == 0, $"{what} is open before its wall is broken");
                Require(cells.Count - 1 >= 4 && cells.Count - 1 <= 9 && layout.Corridor.Contains(room.Door + room.Outward), $"{what} must have 2×2 to 3×3 cells behind the corridor");
                Require(!layout.Lamps.Any(lamp => lamp.Cell == room.Door + room.Outward && lamp.Wall == -room.Outward), $"{what} has a lamp on its fragile wall");
                layout.OpenHidden(i);
                continue;
            }

            Require(cells.All(cell => steps.ContainsKey(cell) != layout.Pits.Contains(cell)), $"{what} has a place nobody can walk to");
            Require(pits.All(pit => pits.Count(other => (other - pit).sqrMagnitude <= 2) <= 2), $"{what} has a pit of more than two cells");
            if (room.Kind != RoundLayout.RoomKind.Hangar)
            {
                Require(pits.Count == 0 || room.IsGuarded && Mathf.Min(room.Cells.width, room.Cells.height) >= 4, $"{what} must have no pits");
                continue;
            }

            hangars++;
            int narrow = Mathf.Min(room.Cells.width, room.Cells.height), wide = Mathf.Max(room.Cells.width, room.Cells.height), enter = layout.Path.IndexOf(room.Door);
            Require(narrow >= 6 && wide >= 7 && wide <= 11 && narrow * wide <= 99, $"{what} has a wrong size");
            Require(room.ExitOutward == -room.Outward && enter > 0 && layout.Path.IndexOf(room.Exit) > enter, $"{what} must lie on the main way, in on one side and out on the opposite one");
            Require(room.Missing.Count >= 1 && room.Missing.Count <= 8 && pits.Count >= 2 && pits.Count <= 8, $"{what} has {room.Missing.Count} cells of columns and {pits.Count} of pits");
            Require(room.Posts.Count >= 2 && room.Posts.Count <= 3 && room.Posts.All(steps.ContainsKey), $"{what} has enemies at {string.Join(", ", room.Posts)}");
            Require(room.Stock.Count >= 4 && room.Stock.Count <= 6 && room.Stock.Distinct().Count() == room.Stock.Count && room.Stock.All(steps.ContainsKey) && !room.Stock.Any(layout.Path.Contains),
                $"{what} must have 3 to 5 resources and a cache beside the main way: {string.Join(", ", room.Stock)}");
        }
        Require(hangars == (length < 30 ? 0 : length < 75 ? 1 : length < 120 ? 2 : 3), $"{where}: {hangars} hangars");
        Require(hidden <= (length < 60 ? 1 : length < 110 ? 2 : 3), $"{where}: {hidden} hidden rooms");
        steps = Steps(layout, layout.Path[0]);
        Require(layout.Rooms.Where(room => room.Kind == RoundLayout.RoomKind.Hidden).SelectMany(room => room.AllCells).All(steps.ContainsKey), $"{where}: a hidden room stays closed without its wall");
        return hidden;
    }

    /// <summary>All cells one can walk to and how far they are.</summary>
    private static Dictionary<Vector2Int, int> Steps(RoundLayout layout, Vector2Int from)
    {
        var pits = new HashSet<Vector2Int>(layout.Pits);
        var steps = new Dictionary<Vector2Int, int> { [from] = 0 };
        var queue = new Queue<Vector2Int>(steps.Keys);
        while (queue.Count > 0)
        {
            Vector2Int cell = queue.Dequeue();
            foreach (Vector2Int next in RoundLayout.Directions.Select(step => cell + step))
                if (!pits.Contains(next) && !steps.ContainsKey(next) && layout.AreLinked(cell, next))
                {
                    steps.Add(next, steps[cell] + 1);
                    queue.Enqueue(next);
                }
        }
        return steps;
    }

    private static RoundLayout PlanOf(int seed, Vector2Int exit, int length, RoundPerks perks)
    {
        RectInt cells = Generator.BaseCells;
        return RoundLayout.Generate(seed, cells, cells.min + cells.size / 2 + exit * (cells.width / 2), exit, length, perks);
    }

    /// <summary>The next round of 20 cells gets the first plan that fits: the game takes its seed from the same chance.</summary>
    private static void ChooseShortRound(Vector2Int exit, Func<RoundLayout, bool> fits)
    {
        int chance = Enumerable.Range(0, 5000).First(i =>
        {
            UnityEngine.Random.InitState(i);
            return fits(PlanOf(UnityEngine.Random.Range(int.MinValue, int.MaxValue), exit, RoundLayout.MinLength, StagedDungeonGenerationManager.NextPerks));
        });
        UnityEngine.Random.InitState(chance);
    }

    private static IEnumerator BuildRound(int distance, CorridorSide side)
    {
        var rounds = RoundManager.Instance;
        yield return Built(RoundManager.RoundState.AtBase, "the last round was not closed");
        yield return ReadyForRound();

        // The player's way: the slider, the exit and the button of the round window.
        var window = Object.FindFirstObjectByType<RoundWindow>();
        window.GetComponentInChildren<Slider>().value = distance;
        window.GetComponentsInChildren<Toggle>()[(int)side].isOn = true;
        window.GetComponentsInChildren<Button>().First(button => button.name == "Start").onClick.Invoke();
        Require(rounds.State == RoundManager.RoundState.Building && rounds.Distance == distance && Generator.SelectedCorridorSide == side, $"Round {distance} {side} was not started");
        yield return Built(RoundManager.RoundState.Running, $"round {distance} {side} was not built");
        yield return Wait(1f);

        // Every room must be reachable, doorways included. Hidden ones wait for a scientist and a warrior.
        var path = new NavMeshPath();
        foreach (var room in Generator.Layout.Rooms.Where(room => room.Kind != RoundLayout.RoomKind.Hidden))
        {
            Vector3 center = Generator.CellToWorld(room.Center);
            Require(NavMesh.SamplePosition(center, out var end, 4f, NavMesh.AllAreas) && NavMesh.SamplePosition(Tribe[0].transform.position, out var start, 3f, NavMesh.AllAreas)
                && NavMesh.CalculatePath(start.position, end.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete, $"{room.Kind} room has no way to the base");
        }

        int expected = EnemiesOf(Generator.Layout, distance);
        Require(rounds.Boss != null && rounds.EnemiesLeft == expected, $"{rounds.EnemiesLeft} enemies instead of {expected}");
        Require(!rounds.Boss.gameObject.activeSelf, "The boss must sleep in the fog");
        Posts.Clear();
        foreach (Health enemy in AllEnemies) Posts.Add(enemy, enemy.transform.position);
    }

    /// <summary>In guarded rooms, at the posts of the hangars, in ambushes, and the boss.</summary>
    private static int EnemiesOf(RoundLayout layout, int distance) => (layout.Rooms.Count(room => room.IsGuarded) + layout.Rooms.Sum(room => room.Posts.Count)) * RoundManager.EnemiesPerRoom(distance)
        + layout.Ambushes.Count * Mathf.Max(1, RoundManager.EnemiesPerRoom(distance) - 1) + 1;

    /// <summary>Where the enemies of the last round stood in the beginning.</summary>
    private static readonly Dictionary<Health, Vector3> Posts = new Dictionary<Health, Vector3>();

    private static IEnumerable<Health> AllEnemies => Object.FindObjectsByType<SquadOrderRunner>(FindObjectsInactive.Include, FindObjectsSortMode.None)
        .Where(unit => unit.gameObject.layer == SquadOrderRunner.HostileLayer).Select(unit => unit.GetComponent<Health>()).Where(health => health.CurrentHealth > 0);

    private static int ClosedDoors => Object.FindObjectsByType<BaseDoor>(FindObjectsSortMode.None).Count(door => !door.IsOpening);

    /// <summary>The whole round is visible, everybody wakes up.</summary>
    private static void OpenFog() => FogOfWar.Current.Look(Generator.Layout.Path[0], 10000);

    private static List<Health> Enemies() => Object.FindObjectsByType<SquadOrderRunner>(FindObjectsSortMode.None)
        .Where(unit => unit.gameObject.layer == SquadOrderRunner.HostileLayer).Select(unit => unit.GetComponent<Health>()).Where(health => health.CurrentHealth > 0).ToList();

    // ===== Economy =====

    // ===== Fog, doors, the blueprint =====

    private static IEnumerator CheckFirstRound()
    {
        FogOfWar fog = FogOfWar.Current;
        int baseCells = fog.OpenCells;
        yield return BuildRound(RoundLayout.MinLength, CorridorSide.East);
        Require(ClosedDoors == 3, "Only the chosen door opens");
        Require(fog.OpenCells < baseCells + 12, $"{fog.OpenCells - baseCells} cells of the round are visible from the start");

        // A scout goes into the fog by itself and opens it.
        RoundLayout.Room room = Generator.Layout.Rooms.First(r => r.Kind == RoundLayout.RoomKind.Blueprint);
        Require(Object.FindFirstObjectByType<RoundFind>() == null, "The blueprint must sleep in the fog");
        int open = fog.OpenCells;
        var worker = Tribe[0].GetComponent<SquadOrderRunner>();
        Require(worker.TryExplore() && worker.Current == SquadOrderRunner.Order.Explore, "The worker has refused to explore");
        yield return Until(() => fog.OpenCells > open + 6, 60f, () => "nobody explores: " + Describe(Tribe));
        // The first finds are near, the boss stays in the fog: the round is saved half open.
        fog.Look(Generator.Layout.Path[0], RoundLayout.MinLength - 2);
        foreach (var enemy in Enemies()) enemy.GetComponent<SquadOrderRunner>().enabled = false;
        yield return Wait(1f);
        foreach (var node in Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None))
            Require(node.GetComponentInChildren<SpriteRenderer>().isVisible || node.CanBeGathered, "A resource has no picture");

        // The blueprint is taken by coming close, the message offers the machine.
        var find = Object.FindObjectsByType<RoundFind>(FindObjectsSortMode.None).First(f => f.Type == RoundFind.Kind.Blueprint);
        Require(fog.CellOf(find.transform.position) == room.Center, "The blueprint is not in its room");
        Require(worker.TryGoToFind(), "Nobody goes to the find");
        find = Object.FindObjectsByType<RoundFind>(FindObjectsSortMode.None).First(f => f.Type == RoundFind.Kind.Blueprint);
        Require(worker.TryMove(find.transform.position), "The blueprint cannot be reached");
        yield return Until(() => DungeonMaster.IsKnown(MachineType.ScholarTable), 90f, () => "the blueprint was not taken: " + Describe(Tribe));
        var messages = Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);
        Require(messages.IsOpen && messages.Current.Text.Contains(Loc.T("Стол учёного")), "There is no message about the blueprint");
        while (messages.IsOpen) messages.Answer(false);
        Require(DungeonMaster.Current.NextUnknown == MachineType.Press, "One blueprint teaches one machine");
        Debug.Log($"[RoundPlayCheck] doors, fog and the blueprint work, {fog.OpenCells} cells are open");
    }

    private static IEnumerator CheckGatheringAndFeeding()
    {
        foreach (var role in new[] { CharacterRoleType.Worker, CharacterRoleType.Warrior }) CharacterSpawner.Instance.SpawnCharacter(role);
        yield return Wait(0.5f);
        foreach (var enemy in Enemies()) enemy.GetComponent<SquadOrderRunner>().enabled = false; // only the work is checked here

        Vector3 room = Generator.CellToWorld(Generator.Layout.Rooms.First(r => r.Kind == RoundLayout.RoomKind.Resources).Center);
        var node = Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).OrderBy(n => Vector3.Distance(n.transform.position, room)).First();
        var workers = Tribe.Where(unit => unit.Role == CharacterRoleType.Worker).ToList();
        Require(!Tribe.First(unit => unit.Role == CharacterRoleType.Warrior).GetComponent<SquadOrderRunner>().TryGather(node), "A warrior must not gather");

        // Five frames a second: a worker runs past the points of its path and must not circle around them. In the open nothing stops it behind the resource.
        ResourceNode open = PutWood(Generator.CellToWorld(new Vector2Int(-2, 2)));
        SquadOrderRunner slow = RunnerOf(workers[0]);
        yield return Wait(0.5f);
        Time.captureDeltaTime = 0.2f / Time.timeScale;
        for (int i = 0; i < 6; i++)
        {
            slow.CancelOrder();
            Put(slow, Generator.CellToWorld(new Vector2Int(-2, -1)) + Vector3.forward * i * 0.1f);
            Require(slow.TryGather(open), "A worker has refused to gather");
            yield return Until(() => workers[0].Gatherer.IsGathering, 10f, () => "on slow frames a worker does not reach the resource: " + Describe(workers));
        }
        Time.captureDeltaTime = 0f;
        Object.Destroy(open.gameObject);
        yield return null;

        foreach (var worker in workers) Require(worker.GetComponent<SquadOrderRunner>().TryGather(node), "A worker has refused to gather");

        yield return Until(() => workers.All(worker => worker.Gatherer.Cargo > 0), 60f, () => "nobody gathers: " + Describe(workers));
        yield return Until(() => Cardboard >= 40, 90f, () => $"the dungeon master got only {Cardboard}: " + Describe(workers));
        yield return Until(() => workers.All(worker => worker.Gatherer.HasActiveTask), 60f, () => "workers must go back to work after unloading: " + Describe(workers));
        Require(node.TryGatherCycle(1, out int taken) && taken == 1, $"{taken} units for a worker with one free place");
        Debug.Log($"[RoundPlayCheck] gathering works, cardboard {Cardboard}");
    }

    private static IEnumerator CheckPurchases()
    {
        var master = DungeonMaster.Current;
        foreach (var type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 1000);
        Require(!master.TryBuildMachine(MachineType.Grinder, FreeCell(2)), "An unknown machine must not be built");
        master.Learn(MachineType.Press);
        Require(master.NextUnknown == MachineType.Grinder, "The grinder is found after the press");
        master.Learn(MachineType.Grinder);
        Price price = master.MachinePrice(MachineType.Grinder);
        int before = Cardboard;
        var warrior = Tribe.First(unit => unit.Role == CharacterRoleType.Warrior).GetComponent<SquadOrderRunner>();
        float damage = warrior.Damage;
        Require(!master.TryBuildMachine(MachineType.Grinder, BaseGrid.Size / 2) && Cardboard == before, "A machine must not stand on the dungeon master");
        Require(master.TryBuildMachine(MachineType.Grinder, FreeCell(2)) && Cardboard == before - price.Cardboard, "The grinder was not built for its price");
        Require(warrior.Damage > damage, "The grinder must raise the damage of the living tribe");
        Require(master.MachinePrice(MachineType.Grinder).Cardboard > price.Cardboard && master.MachinePrice(MachineType.Grinder).Iron > 0, "The next level must cost more");
        for (int level = 1; level < master.MaxMachineLevel; level++) Require(master.TryUpgradeMachine(MachineType.Grinder), $"Level {level + 1} was not bought");
        Require(!master.TryUpgradeMachine(MachineType.Grinder), "A machine must not grow above the last level");

        int count = Tribe.Count;
        foreach (var role in new[] { CharacterRoleType.Scout, CharacterRoleType.Scientist, CharacterRoleType.Warrior, CharacterRoleType.Warrior })
        {
            before = Cardboard;
            int cardboard = master.TribesmanPrice(role);
            Require(cardboard > 0 && master.TryMakeTribesman(role) && Cardboard == before - cardboard, $"{role} was not made for its price");
        }
        Require(Tribe.Count == count + 4, "New tribesmen are not registered");

        // The cargo of a recycled worker is not lost.
        Require(master.TryMakeTribesman(CharacterRoleType.Worker), "The worker to recycle was not made");
        yield return Wait(0.2f);
        CharacterRoleProfile loaded = Tribe.Last();
        int circuits = CollectedResourcesManager.Instance.GetAmount(ResourceType.Circuits);
        loaded.Gatherer.SetCargo(ResourceType.Circuits, 2);
        Require(master.TryRecycle(loaded) && CollectedResourcesManager.Instance.GetAmount(ResourceType.Circuits) == circuits + 2, "The cargo of a recycled worker is lost");
        Require(Tribe.Select(unit => unit.GetComponent<SquadOrderRunner>().Damage).Distinct().Count() >= 4, "Damage must depend on the role");
        CharacterRoleProfile old = Tribe.Last();
        before = Cardboard;
        old.CustomName = "Коробок";
        Require(old.DisplayName == "Коробок" && master.TryRecycle(old) && !Tribe.Contains(old) && Cardboard == before + DungeonMaster.RecyclePrice(old.Role), "A tribesman was not recycled for half of the price");
        yield return Wait(1f);
    }

    /// <summary>Places things as the player does: the window, the ghost, the click.</summary>
    private static IEnumerator CheckBuilding()
    {
        var master = DungeonMaster.Current;
        var builder = CameraManager.Instance.GetComponent<GameModes.BuilderMode>();
        int before = Cardboard;
        builder.Begin(master.PlanOf(MachineType.Press));
        yield return null;
        Require(builder.IsPlacing && CameraManager.Instance.IsFreeCameraActive, "The placing mode has not started");
        builder.Cell = new Vector2Int(-1, 0);
        Require(!builder.TryPlace() && builder.IsPlacing, "A machine must not stand outside of the base");
        builder.Cancel();
        yield return null;
        Require(!builder.enabled && Cardboard == before && master.GetMachine(MachineType.Press) == null, "A cancelled purchase must cost nothing");

        builder.Begin(master.PlanOf(MachineType.Press));
        Vector2Int cell = FreeCell(2);
        yield return null;
        builder.Cell = cell;
        Require(builder.TryPlace() && master.GetMachine(MachineType.Press).Cell == cell && Cardboard < before, "The press was not placed");
        Require(BaseGrid.Check(cell, 1) == BaseGrid.Place.Taken, "The place under the machine is still free");
        Vector2Int moved = FreeCell(2);
        master.GetMachine(MachineType.Press).MoveTo(moved);
        Require(BaseGrid.Check(cell, 2) == BaseGrid.Place.Free && SaveSlot.Current.MachineCells[(int)MachineType.Press] == moved, "The press was not moved");

        foreach (Decor.Item item in Decor.Current.Items) Require(Decor.Current.TryBuild(item, FreeCell(item.Prefab.Size)), $"{item.Title} was not placed");
        BaseBuilding thing = BaseBuilding.All.Last();
        before = Cardboard;
        Price refund = Decor.Current.RefundOf(thing);
        Decor.Current.Remove(thing);
        Require(Cardboard == before + refund.Cardboard && SaveSlot.Current.Decor.Count == Decor.Current.Items.Length - 1, "The decor was not removed for half of the price");
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, Cardboard);
        Require(!master.TryMakeTribesman(CharacterRoleType.Worker), "A tribesman must not be made without cardboard");
        yield return Wait(1f);
        Debug.Log($"[RoundPlayCheck] placing works, {BaseBuilding.All.Count} things at the base");
    }

    /// <summary>It touches nothing: a machine is stronger beside another one.</summary>
    private static Vector2Int FreeCell(int size)
    {
        for (int y = 0; y < BaseGrid.Size.y; y++)
            for (int x = 0; x < BaseGrid.Size.x; x++)
                if (BaseGrid.Check(new Vector2Int(x, y), size) == BaseGrid.Place.Free && !BaseBuilding.All.Any(other => BaseBuilding.Touch(other.Cells, new RectInt(x, y, size, size)))) return new Vector2Int(x, y);
        throw new InvalidOperationException("No free place at the base");
    }

    /// <summary>What stands at the base and where.</summary>
    private static string Things() => string.Join(", ", BaseBuilding.All.Select(thing => $"{thing.Title} {thing.Cell}").OrderBy(line => line, StringComparer.Ordinal));

    // ===== Fights =====

    private static IEnumerator CheckFightAndWin()
    {
        var rounds = RoundManager.Instance;
        foreach (var unit in Object.FindObjectsByType<SquadOrderRunner>(FindObjectsSortMode.None)) unit.enabled = true;

        OpenFog();
        TribeBehavior.SetFlees(GroupOf(CharacterRoleType.Warrior), false); // the wounded would leave, how long the fight takes must not depend on that
        // Enemies attack by themselves, tribesmen answer by themselves.
        var warriors = Tribe.Where(unit => unit.Role != CharacterRoleType.Worker).Select(unit => unit.GetComponent<SquadOrderRunner>()).ToList();
        var guard = Enemies().FirstOrDefault(enemy => enemy != rounds.Boss);
        if (guard != null) // a short round may have only one, it was killed before saving
        {
            float full = guard.MaximumHealth;
            foreach (var warrior in warriors) Require(warrior.TryMove(guard.transform.position), "A warrior cannot go to the enemy room");
            yield return Until(() => guard.CurrentHealth < full, 60f, () => "nobody fights: " + Describe(Tribe));
            yield return Until(() => guard.CurrentHealth <= 0, 40f, () => $"the enemy still has {guard.CurrentHealth} health: " + Describe(Tribe));
        }

        var boss = rounds.Boss;
        boss.SetHealth(boss.MaximumHealth);
        int reward = Cardboard + rounds.Reward.Cardboard;
        int won = SaveSlot.Current.RoundsWon;
        foreach (var warrior in warriors.Where(unit => unit.isActiveAndEnabled)) Require(warrior.TryAttack(boss), "A warrior has refused to attack the boss");
        float bossDamage = 0f;
        yield return Until(() =>
        {
            bossDamage = Mathf.Max(bossDamage, Tribe.Max(unit => unit.Character.CharacterHealth.MaximumHealth - unit.Character.CharacterHealth.CurrentHealth));
            return rounds.BossIsDead;
        }, 120f, () => $"the boss has {boss.CurrentHealth} of {boss.MaximumHealth}: " + Describe(Tribe));
        Require(bossDamage > 0f, "The boss has not hurt anyone");
        Require(Cardboard >= reward && SaveSlot.Current.RoundsWon == won + 1, "No reward for the boss");

        // The boss stays dead after loading, the reward comes only once.
        rounds.SaveProgress();
        int cardboard = Cardboard;
        string counters = Counters(SaveSlot.Current);
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene(RoundManager.RoundState.Running);
        yield return Wait(1f);
        rounds = RoundManager.Instance;
        Require(rounds.BossIsDead && !rounds.Boss && Cardboard == cardboard && Counters(SaveSlot.Current) == counters, $"The dead boss after loading: {cardboard} cardboard and '{counters}' became {Cardboard} and '{Counters(SaveSlot.Current)}'");

        rounds.ReturnToBase();
        Require(rounds.State == RoundManager.RoundState.Returning, "The tribe does not return");

        // A worker without an order, the last to come home and with cargo: the round must call it again and keep the cargo.
        CharacterRoleProfile late = Tribe.First(unit => unit.Role == CharacterRoleType.Worker);
        var lateRunner = late.GetComponent<SquadOrderRunner>();
        lateRunner.enabled = false;
        Put(late, Generator.CellToWorld(Generator.Layout.Path[2]));
        yield return Until(() => rounds.TribeAtBase == Tribe.Count - 1, 90f, () => "the others have not come home: " + Describe(Tribe));
        int circuits = InStock(Stored(), ResourceType.Circuits) + 3;
        late.Gatherer.SetCargo(ResourceType.Circuits, 3);
        lateRunner.enabled = true;

        yield return Until(() => rounds.State == RoundManager.RoundState.AtBase, 30f, () => "the tribe has not come home: " + Describe(Tribe));
        Require(late.Gatherer.Cargo == 0 && InStock(Stored(), ResourceType.Circuits) == circuits, $"The cargo of the last worker is not in the slot: {InStock(Stored(), ResourceType.Circuits)} circuits instead of {circuits}");
        Require(Generator.RoundRoot == null && Enemies().Count == 0, "The closed round is still there");
        Require(Tribe.All(unit => unit.Character.CharacterHealth.CurrentHealth >= unit.Character.CharacterHealth.MaximumHealth), "The wounded have not recovered at home: " + Describe(Tribe));
        TribeBehavior.SetFlees(GroupOf(CharacterRoleType.Warrior), true);
        Debug.Log($"[RoundPlayCheck] the boss is dead, {Tribe.Count} tribesmen are home");
    }

    // ===== Save =====

    private static SaveSlot.StoredRound _lastRound;

    /// <summary>What is left in the nodes and where they lie.</summary>
    private static string Nodes() => string.Join(", ", Object.FindObjectsByType<ResourceNode>(FindObjectsInactive.Include, FindObjectsSortMode.None)
        .Select(node => $"{node.Type} {node.CurrentAmount} {node.transform.position:F1}").OrderBy(line => line, StringComparer.Ordinal));

    private static string Counters(SaveSlot slot) =>
        $"{slot.RoundsStarted} rounds, {slot.RoundsWon} won, {slot.RoomsExplored} rooms, {slot.EnemiesKilled} enemies, {slot.UnitsLost} lost";

    /// <summary>The game is closed in the middle of the round and goes on from the same place.</summary>
    private static IEnumerator CheckRoundSave()
    {
        var rounds = RoundManager.Instance;
        FogOfWar fog = FogOfWar.Current;
        List<Vector2Int> path = Generator.Layout.Path;
        for (int i = 0; i < Tribe.Count; i++) Tribe[i].GetComponent<SquadOrderRunner>().TryMove(Generator.CellToWorld(path[2 + i % 5 * 2]));
        yield return Wait(4f);

        int killed = SaveSlot.Current.EnemiesKilled;
        Health victim = AllEnemies.OrderByDescending(enemy => enemy.gameObject.activeSelf).First(enemy => enemy != rounds.Boss);
        victim.gameObject.SetActive(true); // all others may still sleep in the fog
        victim.Kill();
        Require(SaveSlot.Current.EnemiesKilled == killed + 1, "The death of an enemy is not counted");
        yield return InFile(slot => slot.EnemiesKilled == killed + 1 && slot.Round.Killed.Count == Posts.Count - rounds.EnemiesLeft, "The death of an enemy was not saved");
        Tribe[1].Character.CharacterHealth.SetHealth(37f);
        int carrier = Tribe.FindIndex(unit => unit.Role == CharacterRoleType.Worker);
        Tribe[carrier].Gatherer.SetCargo(ResourceType.Metal, 3);
        // The plan depends on it: without the stored flag a round with everything known has no room for the blueprint.
        SaveSlot.Current.Blueprints.Add(MachineType.Laminator);
        rounds.ReturnToBase();
        rounds.SaveProgress();

        SaveSlot saved = SaveSlot.Current;
        _lastRound = saved.Round;
        string counters = Counters(saved), nodes = Nodes();
        Require(saved.RoundsStarted == 1 && saved.RoomsExplored == Generator.Layout.Rooms.Count(room => fog.IsOpen(room.Center)) && saved.PlayTime > 1f, $"Wrong counters: {counters}, {saved.PlayTime} s");
        Require(saved.Round.Taken.Count > 0 && saved.Round.Open.Count == fog.OpenCells && !rounds.Boss.gameObject.activeSelf, "The round must be half open, with the blueprint taken");
        Require(Object.FindObjectsByType<ResourceNode>(FindObjectsInactive.Include, FindObjectsSortMode.None).Any(node => node.CurrentAmount < node.StartingAmount), "Nothing was gathered before saving");
        var cells = path.ToList();
        var posts = Posts.Where(post => post.Key && post.Key.CurrentHealth > 0).Select(post => post.Value).ToList();
        var places = Tribe.Select(unit => unit.transform.position).ToList();
        var healths = Tribe.Select(unit => unit.Character.CharacterHealth.CurrentHealth).ToList();
        var roles = Tribe.Select(unit => unit.Role).ToList();
        int cardboard = Cardboard;

        SaveSlot.Open(CheckSlot, false); // read back from the file
        yield return ReloadScene(RoundManager.RoundState.Returning);
        rounds = RoundManager.Instance;
        fog = FogOfWar.Current;
        Require(Tribe.Select(unit => unit.Role).SequenceEqual(roles), "The tribe of the round differs from the saved one: " + Describe(Tribe));
        for (int i = 0; i < Tribe.Count; i++)
        {
            float away = Flat(Tribe[i].transform.position - places[i]);
            Require(away < 1.5f, $"{roles[i]} appeared {away:0.0} m away from its place {places[i]}: " + Describe(Tribe));
            Require(Mathf.Approximately(Tribe[i].Character.CharacterHealth.CurrentHealth, healths[i]), $"{roles[i]} had {healths[i]} health: " + Describe(Tribe));
        }
        Require(Tribe[carrier].Gatherer.Cargo == 3 && Tribe[carrier].Gatherer.CargoType == ResourceType.Metal, $"The worker carried 3 iron, now {Tribe[carrier].Gatherer.Cargo} {Tribe[carrier].Gatherer.CargoType}");
        Require(Generator.Layout.Path.SequenceEqual(cells), "The plan of the loaded round is different");
        // A step of a unit in the frame of loading may open a few cells more.
        Require(_lastRound.Open.All(fog.IsOpen) && fog.OpenCells <= _lastRound.Open.Count + 10, $"{_lastRound.Open.Count} cells were open, now {fog.OpenCells}");
        Require(!rounds.Boss.gameObject.activeSelf && !rounds.BossIsDead, "The boss must still sleep in the fog");
        var enemies = AllEnemies.Select(enemy => enemy.transform.position).ToList();
        Require(enemies.Count == posts.Count && rounds.EnemiesLeft == posts.Count, $"{enemies.Count} enemies instead of {posts.Count}");
        foreach (Vector3 post in posts) Require(enemies.Any(enemy => Flat(enemy - post) < 1f), $"Nobody stands at {post} after loading");
        Require(!Object.FindObjectsByType<RoundFind>(FindObjectsInactive.Include, FindObjectsSortMode.None).Any(find => find.Type == RoundFind.Kind.Blueprint), "The blueprint lies there again");
        Require(Nodes() == nodes, $"The resources were '{nodes}', now '{Nodes()}'");
        yield return Wait(1f);
        Require(Cardboard == cardboard && ClosedDoors == 3, $"{Cardboard} cardboard instead of {cardboard}, {ClosedDoors} doors are closed");
        Require(Counters(SaveSlot.Current) == counters, $"The counters were '{counters}', after loading '{Counters(SaveSlot.Current)}'");
        Require(Tribe.Any(unit => unit.GetComponent<SquadOrderRunner>().Current == SquadOrderRunner.Order.Return), "The tribe does not go home after loading: " + Describe(Tribe));
        // The order came before the engine has started on the new units, that must not cut their way.
        foreach (var way in Tribe.Select(unit => unit.Character.FindAbility<CharacterPathfinder3D>()))
            Require(!way.TargetPositionSet || way.Waypoints.Length >= way.AgentPath.corners.Length, $"The way home of {way.name} has {way.AgentPath.corners.Length} corners, the list holds {way.Waypoints.Length}");

        SaveSlot.Current.Blueprints.Remove(MachineType.Laminator);
        rounds.ContinueRound();
        Debug.Log($"[RoundPlayCheck] the round goes on after loading: {counters}, {enemies.Count} enemies, {fog.OpenCells} open cells");
    }

    private static float Flat(Vector3 offset) => Vector3.ProjectOnPlane(offset, Vector3.up).magnitude;

    private static IEnumerator CheckSave()
    {
        var roles = Tribe.Select(unit => unit.Role).OrderBy(role => role).ToList();
        int cardboard = Cardboard, level = DungeonMaster.MachineLevel(MachineType.Grinder);
        string things = Things();
        Tribe[0].CustomName = "Коробок";
        RoundManager.Instance.SaveProgress();
        Require(SaveSlot.Current.Round.Distance == 0, "A closed round is still in the slot");
        // A round of another version of the generator: only the round is lost.
        _lastRound.Plan++;
        SaveSlot.Current.Round = _lastRound;
        SaveSlot.Current.Save();
        SaveSlot.Open(CheckSlot, false); // read back from the file
        yield return ReloadScene();
        Require(SaveSlot.Current.Round.Distance == 0 && Generator.RoundRoot == null && ClosedDoors == 4 && !AllEnemies.Any(), "A round that cannot be built again was not closed");
        Require(RoundManager.Instance.TribeAtBase == Tribe.Count, "The tribe of a closed round must be at the base: " + Describe(Tribe));
        Require(Tribe.Select(unit => unit.Role).OrderBy(role => role).SequenceEqual(roles), "The saved tribe differs from the loaded one");
        Require(Cardboard == cardboard && DungeonMaster.MachineLevel(MachineType.Grinder) == level, "Resources or machines were not saved");
        Require(Things() == things && things.Length > 0, $"The base was '{things}', after loading it is '{Things()}'");
        Require(Tribe.Any(unit => unit.CustomName == "Коробок") && DungeonMaster.Current.NextUnknown == MachineType.Laminator, "Names or blueprints were not saved");
        Debug.Log($"[RoundPlayCheck] the slot is restored: {Tribe.Count} tribesmen, {Cardboard} cardboard");
    }

    /// <summary>Another program holds the file: the player stays in this game, and it is written as soon as the file is free.</summary>
    private static IEnumerator CheckFailedWrite()
    {
        var rounds = RoundManager.Instance;
        int amount = Cardboard + 7;
        CollectedResourcesManager.Instance.AddResource(DungeonMaster.Currency, 7);
        using (File.Open(SlotFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            Require(!rounds.SwitchSlot(CheckSlot - 1) && SaveSlot.CurrentIndex == CheckSlot && rounds.enabled, "The slot was left though its game is not on the disk");
        ExpectError();
        Require(InStock(Stored(), DungeonMaster.Currency) != amount, "The locked file was written");
        yield return InFile(slot => InStock(slot, DungeonMaster.Currency) == amount, "A failed write was not repeated");
        Require(SaveSlot.Flush(), "The slot still counts as not written");

        // Held for a moment only, as Windows does with a file that has just been written: the write waits for it, nothing is reported.
        using (File.Open(SlotFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            rounds.SaveProgress();
            System.Threading.Thread.Sleep(80);
        }
        Require(SaveSlot.Flush(), "A file held for a moment was not written");
    }

    /// <summary>A file of the first version: no blueprints, cells, names, counters or rounds.</summary>
    private static IEnumerator CheckOldSlot()
    {
        SaveSlot.Flush(); // a save on its way must not replace the file written here
        File.WriteAllText(SlotFile,
            "{\"BaseSeed\":12345,\"RoundsWon\":2,\"LongestWin\":40,\"Resources\":[{\"Type\":" + (int)DungeonMaster.Currency + ",\"Amount\":70}],\"Machines\":[1,2],\"Squad\":["
            + (int)CharacterRoleType.Worker + "," + (int)CharacterRoleType.Warrior + "]}");
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene();
        Require(Tribe.Select(unit => unit.Role).SequenceEqual(new[] { CharacterRoleType.Worker, CharacterRoleType.Warrior }) && Cardboard == 70, "The tribe or the resources of an old slot were not read");
        Require(DungeonMaster.Current.GetMachine(MachineType.Press) && DungeonMaster.MachineLevel(MachineType.Grinder) == 2 && DungeonMaster.Current.NextUnknown == MachineType.ScholarTable, "The machines of an old slot were not read");
        Require(SaveSlot.Current.RoundsWon == 2 && SaveSlot.Current.LongestWin == 40 && SaveSlot.Current.RoundsStarted == 0 && SaveSlot.Current.Round.Distance == 0, "The counters of an old slot were not read");
        Require(SaveSlot.Current.Automation.Count == 0 && SwitchedOn == "" && Groups == DefaultGroups, $"Something works by itself in an old slot: '{SwitchedOn}', {Groups}");
    }

    // ===== Upgrades of the dungeon =====

    /// <summary>Plans of 30 seeds before the perks: 20, 30, 60, 100 and 150 cells, each without and with a blueprint. Unfinished rounds of old slots depend on them.</summary>
    private static readonly uint[] OldPlans = { 19149204, 955413457, 269957629, 4060402285, 3420744218, 2461291305, 2544359346, 4191886205, 3259817089, 3610360613 };

    /// <summary>A number that changes with every detail of the plan.</summary>
    private static uint PrintOf(RoundLayout layout)
    {
        uint print = 2166136261;
        void Add(params int[] values) { foreach (int value in values) print = (print ^ (uint)value) * 16777619; }
        void AddCells(int part, List<Vector2Int> cells)
        {
            if (part > 0) Add(part);
            foreach (Vector2Int cell in cells) Add(cell.x, cell.y);
        }

        AddCells(0, layout.Path);
        AddCells(1001, layout.Corridor);
        AddCells(1002, layout.DeadEnds);
        AddCells(1003, layout.Ambushes);
        Add(1004);
        foreach (var room in layout.Rooms)
            Add((int)room.Kind, (int)room.Resource, room.Cells.xMin, room.Cells.yMin, room.Cells.width, room.Cells.height, room.Door.x, room.Door.y, room.Outward.x, room.Outward.y, room.Depth);
        Add(1005);
        foreach (var lamp in layout.Lamps) Add(lamp.Cell.x, lamp.Cell.y, lamp.Wall.x, lamp.Wall.y, lamp.Depth, lamp.IsAtBoss ? 1 : 0, lamp.IsFaulty ? 1 : 0);
        return print;
    }

    private static int Count(RoundLayout layout, RoundLayout.RoomKind kind) => layout.Rooms.Count(room => room.Kind == kind);

    private static bool HasIron(RoundLayout layout) => layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Resources && room.Resource == ResourceType.Metal);

    private static void CheckPerksOfPlan()
    {
        const RoundPerks All = RoundPerks.Blueprint | RoundPerks.IronVein | RoundPerks.ExtraStorage | RoundPerks.Captive | RoundPerks.QuietHalls;
        int[] lengths = { 20, 30, 60, 100, 150 };
        // Rounds of older slots first, then those of today.
        foreach (RoundPerks always in new[] { RoundPerks.None, EveryRound })
        for (int i = 0; i < lengths.Length; i++)
        {
            uint plainPrint = 0, blueprintPrint = 0;
            for (int seed = 0; seed < 30; seed++)
            {
                string where = $"Seed {seed}, length {lengths[i]}, {always}";
                RoundLayout Plan(RoundPerks perks)
                {
                    var plan = RoundLayout.Generate(seed, new RectInt(-4, -4, 9, 9), new Vector2Int(4, 0), Vector2Int.right, lengths[i], perks | always);
                    Require(plan != null, $"{where}: no plan with {perks}");
                    return plan;
                }

                RoundLayout plain = Plan(RoundPerks.None), storage = Plan(RoundPerks.ExtraStorage), captive = Plan(RoundPerks.Captive), iron = Plan(RoundPerks.IronVein), all = Plan(All);
                CheckAmbushes(plain, where);
                plainPrint = plainPrint * 31 + PrintOf(plain);
                blueprintPrint = blueprintPrint * 31 + PrintOf(Plan(RoundPerks.Blueprint));

                Require(Plan(RoundPerks.QuietHalls).Ambushes.SequenceEqual(plain.Ambushes.Where((_, number) => number % 2 == 1)), $"{where}: quiet halls keep every second ambush");
                Require(HasIron(iron) && (lengths[i] < 30 || PrintOf(iron) == PrintOf(plain)), $"{where}: one iron room is required, a long round has it already");
                // Another path: the additional room had no place in the plan without it.
                int storages = Count(plain, RoundLayout.RoomKind.Storage), captives = Count(plain, RoundLayout.RoomKind.Captive);
                Require(Count(storage, RoundLayout.RoomKind.Storage) > 0 && (!storage.Path.SequenceEqual(plain.Path) || Count(storage, RoundLayout.RoomKind.Storage) == storages + 1), $"{where}: no additional storage");
                Require(Count(captive, RoundLayout.RoomKind.Captive) > 0 && (!captive.Path.SequenceEqual(plain.Path) || Count(captive, RoundLayout.RoomKind.Captive) == Mathf.Max(1, captives)), $"{where}: a captive is added only when there is none");
                Require(HasIron(all) && Count(all, RoundLayout.RoomKind.Storage) > 0 && Count(all, RoundLayout.RoomKind.Captive) > 0 && Count(all, RoundLayout.RoomKind.Blueprint) == 1 && all.Path.Count == lengths[i], $"{where}: all perks at once do not give everything");
            }
            if (always == RoundPerks.None) Require(plainPrint == OldPlans[i * 2] && blueprintPrint == OldPlans[i * 2 + 1], $"Plans of {lengths[i]} cells have changed ({plainPrint}, {blueprintPrint}), unfinished rounds of the slots cannot be built again");
        }
    }

    /// <summary>A round of a slot from before the halls and the perks: 60 cells to the east, the third enemy is dead, three units are left in the first resource.</summary>
    private const string OldRound = "\"Distance\":60,\"Exit\":1,\"Seed\":7,\"WithBlueprint\":true,\"Plan\":-1654418607,\"Killed\":[2],\"Left\":[3]";

    /// <summary>A round the game has started with quiet halls and hangars before it had RealAmbushes. The game itself closes it when its plan has changed.</summary>
    private const string QuietRound = "\"Distance\":150,\"Exit\":2,\"Seed\":1479929430,\"Perks\":766,\"Conditions\":2,\"Plan\":1849591841";

    private static IEnumerator OpenRound(string round)
    {
        SaveSlot.Flush();
        File.WriteAllText(SlotFile, "{\"BaseSeed\":12345,\"Squad\":[" + (int)CharacterRoleType.Worker + "],\"Round\":{" + round + "}}");
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene(RoundManager.RoundState.Running);
    }

    /// <summary>Both are built as they were, the older one without hangars, pits and fragile walls.</summary>
    private static IEnumerator CheckOldRound()
    {
        yield return OpenRound(QuietRound);
        Require((int)Generator.Perks == 766 && Count(Generator.Layout, RoundLayout.RoomKind.Hangar) == 3, $"The started round has {Generator.Perks} and another plan");

        yield return OpenRound(OldRound);
        RoundLayout layout = Generator.Layout;
        Require(Generator.Perks == RoundPerks.Blueprint && PrintOf(layout) == PrintOf(PlanOf(7, Vector2Int.right, 60, RoundPerks.Blueprint)), $"The round of an old slot has another plan, its perks: {Generator.Perks}");
        Require(Count(layout, RoundLayout.RoomKind.Hangar) + Count(layout, RoundLayout.RoomKind.Hidden) + layout.Pits.Count == 0 && !Object.FindFirstObjectByType<FragileWall>(FindObjectsInactive.Include), "The round of an old slot has hangars, pits or fragile walls");
        Require(RoundManager.Instance.EnemiesLeft == EnemiesOf(layout, 60) - 1 && AllEnemies.Count() == RoundManager.Instance.EnemiesLeft, $"{RoundManager.Instance.EnemiesLeft} enemies instead of {EnemiesOf(layout, 60) - 1}");
        Require(Object.FindFirstObjectByType<RoundContents>().Left[0] == 3, "The resources of an old round have come back: " + Nodes());
    }

    /// <summary>What the last action has added to the scholarship.</summary>
    private static int Studied(Action action)
    {
        int before = SaveSlot.Current.Scholarship;
        action();
        return SaveSlot.Current.Scholarship - before;
    }

    /// <summary>52 levels, a point each: as much as the whole tree costs.</summary>
    private const int WholeTree = 56420;

    /// <summary>A round with the nodes of the dungeon this check learns, and nothing left to find.</summary>
    private const RoundPerks AllLearnt = RoundPerks.IronVein | RoundPerks.ExtraStorage | RoundPerks.Captive | RoundPerks.QuietHalls | RoundPerks.RichBoss | RoundPerks.RichVeins | RoundPerks.OldMap | EveryRound;

    /// <summary>What the tribe finds gives scholarship only for those who walk along the walls of a running round.</summary>
    private static IEnumerator LetExplore(int scientists)
    {
        TribeBehavior.SetWork(GroupOf(CharacterRoleType.Scientist), TribeWork.Explore);
        yield return Until(() => Upgrades.Explorers == scientists, Thinks, () => $"{Upgrades.Explorers} scientists explore instead of {scientists}: " + Describe(Tribe));
    }

    /// <summary>Back to the tables. There are none, so the scientists stand still and open nothing by chance.</summary>
    private static void StopExploring() => TribeBehavior.SetWork(GroupOf(CharacterRoleType.Scientist), TribeWork.AtTable);

    private static void RequireStudies(int scientists, int useful)
    {
        Require(Tribe.Count(unit => unit.Role == CharacterRoleType.Scientist) == scientists, $"There must be {scientists} scientists: " + Describe(Tribe));
        int room = Studied(() => Upgrades.Current.StudyRooms(1)), find = Studied(Upgrades.Current.StudyFind), boss = Studied(() => Upgrades.Current.StudyBoss(60));
        Require(room == 5 * useful && find == 10 * useful && boss == 30 * useful, $"{scientists} scientists, {useful} of them explore: {room} for a room, {find} for a find, {boss} for a boss 60 cells away");
    }

    private static void KillBoss(int cardboard, int scholarship)
    {
        var rounds = RoundManager.Instance;
        int before = Cardboard;
        rounds.Boss.gameObject.SetActive(true); // it sleeps in the fog
        int studied = Studied(rounds.Boss.Kill);
        Require(Cardboard == before + cardboard && studied == scholarship, $"The boss gave {Cardboard - before} cardboard instead of {cardboard} and {studied} scholarship instead of {scholarship}");
        CloseMessages(new Price(cardboard).ToString());
    }

    private static void CloseMessages(string text)
    {
        var messages = Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);
        string seen = "";
        for (; messages.IsOpen; messages.Answer(false)) seen += messages.Current.Text + "\n"; // older ones may wait before it
        Require(seen.Contains(text), $"There is no message with '{text}': {seen}");
    }

    /// <summary>Not behind a fragile wall: nobody guards a captive there.</summary>
    private static RoundFind FindOf(RoundFind.Kind kind) => Object.FindObjectsByType<RoundFind>(FindObjectsInactive.Include, FindObjectsSortMode.None)
        .First(find => find.Type == kind && !Generator.Layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Hidden && room.Contains(FogOfWar.Current.CellOf(find.transform.position))));

    /// <summary>Scholarship for what has really happened, a round that does not see upgrades learnt in the middle, and the next one with all of them.</summary>
    private static IEnumerator CheckDungeonUpgrades()
    {
        CheckPerksOfPlan();
        RequireStudies(0, 0);
        for (int i = 0; i < 2; i++) CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scientist);

        yield return BuildRound(RoundLayout.MinLength, CorridorSide.East);
        Require(Generator.Perks == (RoundPerks.Blueprint | EveryRound), $"Nothing is learnt, but the round has {Generator.Perks}");
        RequireStudies(2, 0);
        yield return LetExplore(2);
        RequireStudies(2, 2);
        FogOfWar fog = FogOfWar.Current;
        List<Vector2Int> path = Generator.Layout.Path;
        int scholarship = SaveSlot.Current.Scholarship;
        fog.Look(Generator.Layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Resources).Center, 0);
        yield return Wait(0.2f);
        Require(SaveSlot.Current.Scholarship == scholarship + 10, $"{SaveSlot.Current.Scholarship - scholarship} scholarship for one room and two scientists");
        RoundFind blueprint = FindOf(RoundFind.Kind.Blueprint);
        Require(Studied(() => blueprint.Click()) == 20 && Studied(() => blueprint.TryTake()) == 0, "A find gives scholarship once");
        CloseMessages(Loc.T("Ламинатор"));
        StopExploring();

        // Learnt in the middle of a round: the scout sees more at once, the dungeon waits for the next round.
        CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scout, Generator.CellToWorld(path[0]));
        yield return Wait(0.2f);
        Require(fog.IsOpen(path[5]) && !fog.IsOpen(path[7]), "A scout must see 5 cells");
        foreach (var type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 5000);
        SaveSlot.Current.Scholarship = WholeTree;
        foreach (var type in new[] { UpgradeType.DenseCardboard, UpgradeType.ScoutSight, UpgradeType.RichVeins, UpgradeType.IronVein, UpgradeType.ExtraStorage, UpgradeType.OldMap, UpgradeType.QuietHalls, UpgradeType.Captives, UpgradeType.RichBoss }) Learn(type);
        yield return Wait(0.2f);
        Require(fog.IsOpen(path[7]) && FogOfWar.SightOf(CharacterRoleType.Scout) == 7 && FogOfWar.SightOf(CharacterRoleType.Worker) == 3, "The scout must see 7 cells without a step");

        // The round that has begun stays as it was.
        RoundManager.Instance.SaveProgress();
        Require(Stored().Round.Perks == Generator.Perks, "The perks of the round are not in the slot");
        float bossHealth = RoundManager.Instance.Boss.MaximumHealth;
        uint print = PrintOf(Generator.Layout);
        string nodes = Nodes(), counters = Counters(SaveSlot.Current);
        scholarship = SaveSlot.Current.Scholarship;
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene(RoundManager.RoundState.Running);
        yield return Wait(0.5f);
        Require(Generator.Perks == (RoundPerks.Blueprint | EveryRound) && PrintOf(Generator.Layout) == print && Nodes() == nodes && RoundManager.Instance.Boss.MaximumHealth == bossHealth, $"The round has changed after learning and loading: {Generator.Perks}, '{nodes}', now '{Nodes()}'");
        Require(SaveSlot.Current.Scholarship == scholarship && Counters(SaveSlot.Current) == counters, $"Loading has given {SaveSlot.Current.Scholarship - scholarship} scholarship, '{counters}' became '{Counters(SaveSlot.Current)}'");
        yield return LetExplore(2);
        KillBoss(80, 20);
        StopExploring();
        RoundManager.Instance.ReturnToBase();
        yield return Until(() => RoundManager.Instance.State == RoundManager.RoundState.AtBase, 40f, () => "the tribe has not come home: " + Describe(Tribe));

        for (int i = 0; i < 5; i++) CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scientist);
        RequireStudies(7, 0);
        yield return ReadyForRound();
        var window = Object.FindFirstObjectByType<RoundWindow>();
        window.GetComponentInChildren<Slider>().value = RoundLayout.MinLength;
        string reward = Loc.F("За босса: {0}, душ: {1}", new Price(160), 1);
        yield return Until(() => window.GetComponentsInChildren<TMPro.TMP_Text>().Any(text => text.text.Contains(reward)), 5f, "the window does not promise the doubled reward");

        scholarship = SaveSlot.Current.Scholarship;
        counters = Counters(SaveSlot.Current).Substring(1); // without the number of rounds
        // A room so near that the old map shows it.
        ChooseShortRound(Vector2Int.left, layout => layout.Rooms.Any(room => room.Depth < 8));
        yield return BuildRound(RoundLayout.MinLength, CorridorSide.West);
        fog = FogOfWar.Current;
        path = Generator.Layout.Path;
        Require(Generator.Perks == AllLearnt, $"The next round has only {Generator.Perks}");
        Require(HasIron(Generator.Layout) && Count(Generator.Layout, RoundLayout.RoomKind.Storage) > 0 && Count(Generator.Layout, RoundLayout.RoomKind.Captive) > 0, "The round has no iron, storage or captive");
        Require(RoundManager.Instance.Boss.MaximumHealth == Mathf.Round(bossHealth * 1.3f), $"The boss has {RoundManager.Instance.Boss.MaximumHealth} health, before the upgrade {bossHealth}");
        ResourceNode[] places = Object.FindObjectsByType<ResourceNode>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Require(places.Length > 0 && places.All(node => node.CurrentAmount == Mathf.RoundToInt(node.StartingAmount * 1.25f)), "Every place must have 25 % more: " + Nodes());
        Require(path.Take(8).All(fog.IsOpen) && !fog.IsOpen(path[8]), "The old map must open 8 cells from the door");
        int mapped = Generator.Layout.Rooms.Count(room => fog.IsOpen(room.Center));
        Require(mapped > 0 && SaveSlot.Current.Scholarship == scholarship && Counters(SaveSlot.Current).Substring(1) == counters, $"{mapped} rooms of the old map have given {SaveSlot.Current.Scholarship - scholarship} scholarship");

        // What is left after some work is the same after loading, not a quarter more.
        places[0].TryGather(5, out _);
        RoundManager.Instance.SaveProgress();
        nodes = Nodes();
        print = PrintOf(Generator.Layout);
        bossHealth = RoundManager.Instance.Boss.MaximumHealth;
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene(RoundManager.RoundState.Running);
        yield return Wait(0.5f);
        Require(Generator.Perks == AllLearnt && PrintOf(Generator.Layout) == print && Nodes() == nodes && RoundManager.Instance.Boss.MaximumHealth == bossHealth, $"The round with perks has changed after loading: '{nodes}', now '{Nodes()}'");
        Require(SaveSlot.Current.Scholarship == scholarship, "Loading has given scholarship");

        RoundFind captive = FindOf(RoundFind.Kind.Captive);
        Require(Studied(() => captive.TryTake()) == 0 && !captive.IsTaken, "Guards of the captive are alive");
        captive.IsGuarded = null;
        yield return LetExplore(7);
        Require(Studied(() => captive.TryTake()) == 70, "All seven scientists must study the captive");
        CloseMessages(Loc.T("Из клетки вышел {0}: теперь он в вашем племени.").Split('{')[0]);
        KillBoss(160, 70);
        StopExploring();
        RoundManager.Instance.SaveProgress();
        Debug.Log($"[RoundPlayCheck] upgrades of the dungeon work, the old map has shown {mapped} rooms");
    }

    // ===== Upgrades of the tribe and of the machines =====

    /// <summary>What the game uses for this unit now.</summary>
    private static string Stats(CharacterRoleProfile unit) => FormattableString.Invariant($"{unit.Role} {unit.Character.CharacterHealth.MaximumHealth:0.##} health, ")
        + FormattableString.Invariant($"{unit.Character.FindAbility<CharacterMovement>().MovementSpeed:0.##}/{unit.Character.FindAbility<CharacterRun>().RunSpeed:0.##} m/s, {unit.GetComponent<SquadOrderRunner>().Damage} damage")
        + (unit.Gatherer ? FormattableString.Invariant($", {unit.Gatherer.Capacity} cargo, x{unit.Gatherer.WorkSpeed:0.##}") : "");

    private static void RequireStats(CharacterRoleProfile unit, string expected) => Require(Stats(unit) == expected, $"The stats are '{Stats(unit)}' instead of '{expected}'");

    private static UpgradeTree.Node NodeOf(UpgradeType type) => Upgrades.Current.Tree.Nodes.First(node => node.Type == type);

    /// <summary>Everything learning can take.</summary>
    private static string Purse() => $"{string.Join("/", Price.Types.Select(CollectedResourcesManager.Instance.GetAmount))}, {Upgrades.Current.Points} points, learnt {string.Join(" ", SaveSlot.Current.Upgrades)}";

    private static void Learn(UpgradeType type)
    {
        int cardboard = Cardboard, points = Upgrades.Current.Points;
        UpgradeTree.Node node = NodeOf(type);
        Require(Upgrades.Current.TryLearn(node) && Upgrades.Has(type), $"{type} was not learnt: {Purse()}");
        Require(Cardboard == cardboard - node.Price.Cardboard && Upgrades.Current.Points == points - node.Points, $"{type} was not paid for: {Purse()}");
    }

    private static void RequireRefused(UpgradeType type, string reason)
    {
        string before = Purse();
        Require(!Upgrades.Current.TryLearn(NodeOf(type)) && Purse() == before, $"{type} must be refused, {reason}: '{before}' became '{Purse()}'");
    }

    /// <summary>Five scientists explore, the tribe takes a find.</summary>
    private static IEnumerator RequireFind(int expected, string why)
    {
        yield return LetExplore(5);
        int gained = Studied(Upgrades.Current.StudyFind);
        Require(gained == expected, $"{why}: {gained} instead of {expected}");
        StopExploring();
    }

    /// <summary>Goes on with the base of the old slot: a worker, a warrior, the press of level 1 and the grinder of level 2.</summary>
    private static IEnumerator CheckTribeUpgrades()
    {
        var master = DungeonMaster.Current;
        CharacterRoleProfile worker = Tribe[0], warrior = Tribe[1];
        RequireStats(worker, "Worker 100 health, 6/16 m/s, 11.2 damage, 30 cargo, x1");
        RequireStats(warrior, "Warrior 100 health, 6/16 m/s, 28 damage");
        Require(Studied(Upgrades.Current.StudyFind) == 0 && Upgrades.Current.Points == 0, "Nobody studies without scientists");
        foreach (var type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 5000);
        Require(master.MaxMachineLevel == 3 && master.MachinePrice(MachineType.Press).Cardboard == 160, "Machines have changed without upgrades");
        Require(!DungeonMaster.IsKnown(MachineType.Conveyor) && !master.TryBuildMachine(MachineType.Conveyor, FreeCell(2)) && !DungeonMaster.IsKnown(MachineType.Microscope), "Machines of the tree must wait for it");

        var window = Object.FindFirstObjectByType<DungeonMasterWindow>(FindObjectsInactive.Include);
        Object.FindFirstObjectByType<Desktop>().Open(window.GetComponent<DesktopWindow>());
        var tabs = window.GetComponentInChildren<TabStrip>(true);
        IEnumerator Listed(int tab, int count, string text)
        {
            tabs.Open(tab);
            yield return null;
            yield return null;
            var rows = window.GetComponentsInChildren<ShopRow>();
            Require(rows.Length == count && rows.Any(row => (row.Title.text + row.Details.text).Contains(text)), $"Tab {tab} must have {count} lines and '{text}': {string.Join(" | ", rows.Select(row => row.Title.text + " " + row.Details.text))}");
        }
        yield return Listed(0, 4, Loc.T("бьёт сильнее всех"));
        yield return Listed(1, 2, Loc.F("+{0} % к урону племени", 40));

        // Nothing is taken for a refused upgrade.
        RequireRefused(UpgradeType.DenseCardboard, "there are no points");
        SaveSlot.Current.Scholarship = 40;
        RequireRefused(UpgradeType.StrongHands, "the one before is not learnt");
        foreach (var type in Price.Types) CollectedResourcesManager.Instance.TrySpendResource(type, 5000);
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, Cardboard);
        RequireRefused(UpgradeType.DenseCardboard, "there is no cardboard");
        foreach (var type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 5000);

        CharacterRoleProfile dying = CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Worker).GetComponent<CharacterRoleProfile>();
        dying.Character.CharacterHealth.Kill();
        worker.Character.CharacterHealth.SetHealth(50f);
        Learn(UpgradeType.DenseCardboard);
        // At once: the base heals the wounded.
        Require(worker.Character.CharacterHealth.CurrentHealth == 70f && dying.Character.CharacterHealth.CurrentHealth == 0f, "A wounded one gets the same health, a dying one gets nothing");
        yield return InFile(slot => slot.Upgrades.Contains(nameof(UpgradeType.DenseCardboard)), "The upgrade is not in the slot");
        RequireStats(worker, "Worker 120 health, 6/16 m/s, 11.2 damage, 30 cargo, x1");
        RequireRefused(UpgradeType.DenseCardboard, "it is already learnt");
        yield return Until(() => Tribe.Count == 2, 20f, "the dead worker stays in the tribe");

        Require(Upgrades.Current.ProgressOf(40) == (1, 0, 44) && Upgrades.Current.ProgressOf(WholeTree - 1).level == 51 && Upgrades.Current.Tree.Nodes.Sum(node => node.Points) == 52,
            $"Every level must cost 10 % more, the tree 52 points: {Upgrades.Current.ProgressOf(40)}, {Upgrades.Current.ProgressOf(WholeTree - 1)}, {Upgrades.Current.Tree.Nodes.Sum(node => node.Points)}");
        SaveSlot.Current.Scholarship = WholeTree;
        Require(Upgrades.Current.Points == 51, $"{Upgrades.Current.Points} points instead of 51");
        foreach (var type in new[] { UpgradeType.StrongHands, UpgradeType.QuickHands, UpgradeType.WarriorTraining, UpgradeType.ScoutSight, UpgradeType.LightSoles }) Learn(type);
        RequireStats(worker, "Worker 120 health, 6.6/17.6 m/s, 11.2 damage, 40 cargo, x1.3");
        RequireStats(warrior, "Warrior 120 health, 6.6/17.6 m/s, 34 damage");
        yield return CheckHealing(worker, warrior, Listed);
        yield return CheckMachineUpgrades(worker, warrior, Listed);

        // Everything is the same after loading.
        RoundManager.Instance.SaveProgress();
        string stats = string.Join("; ", Tribe.Select(Stats)), purse = Purse(), things = Things();
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene(RoundManager.RoundState.Running);
        yield return Wait(1f);
        Require(string.Join("; ", Tribe.Select(Stats)) == stats, $"The tribe was '{stats}', after loading '{string.Join("; ", Tribe.Select(Stats))}'");
        Require(Purse() == purse && Things() == things && DungeonMaster.Current.MaxMachineLevel == 4, $"The slot had {purse}, {things}, after loading {Purse()}, {Things()}");
        Require(!DungeonMaster.Current.TryUpgradeMachine(MachineType.Press), "The press has lost a level after loading");
        yield return RequireFind(85, "The bonuses of scholarship after loading");
        Debug.Log($"[RoundPlayCheck] upgrades work: {stats}");
    }

    private static IEnumerator CheckHealing(CharacterRoleProfile worker, CharacterRoleProfile warrior, Func<int, int, string, IEnumerator> listed)
    {
        var master = DungeonMaster.Current;
        Learn(UpgradeType.Guard);
        yield return listed(0, 5, Loc.F("{0}, здоровье {1}", Loc.T("Броневой"), 220));
        Learn(UpgradeType.Medic);
        yield return listed(0, 6, Loc.T("лечит тех, кто рядом"));
        int before = Cardboard;
        Require(master.TryMakeTribesman(CharacterRoleType.Guard) && master.TryMakeTribesman(CharacterRoleType.Medic) && Cardboard == before - 180, "A guard and a medic cost 90 each");
        CharacterRoleProfile guard = Tribe[2], medic = Tribe[3];
        RequireStats(guard, "Guard 220 health, 5.5/14.3 m/s, 16.8 damage");
        RequireStats(medic, "Medic 120 health, 6.6/17.6 m/s, 7 damage");

        // Nobody may move or fight while the healing is measured.
        foreach (var unit in Tribe) unit.GetComponent<SquadOrderRunner>().enabled = false;
        void Place(CharacterRoleProfile unit, float away) => Put(unit, medic.transform.position + Vector3.right * away);
        Health near = warrior.Character.CharacterHealth, far = worker.Character.CharacterHealth, dead = guard.Character.CharacterHealth;
        Place(warrior, 4f);
        Place(worker, 6f);
        var enemy = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Enemies/HostileCrate.prefab"), medic.transform.position + Vector3.right * 3f, Quaternion.identity).GetComponent<Health>();
        enemy.GetComponent<SquadOrderRunner>().enabled = false;
        yield return null;
        IEnumerator Healed(float byMedics, string who)
        {
            near.SetHealth(50f);
            far.SetHealth(50f);
            enemy.SetHealth(10f);
            yield return Wait(4f);
            // The base heals everybody by one a second, the one out of reach shows how much that was.
            float byBase = far.CurrentHealth - 50f, healed = near.CurrentHealth - 50f - byBase;
            Require(Mathf.Abs(healed - byMedics) <= byMedics / 4f, $"{who} has healed {healed} in 4 s instead of {byMedics}");
            Require(Mathf.Abs(byBase - 4f) <= 1f && enemy.CurrentHealth == 10f, $"The base has healed {byBase} 6 m away in 4 s instead of 4, the enemy has {enemy.CurrentHealth} of 10");
        }
        yield return Healed(8f, "One medic");
        dead.Kill();
        medic.GetComponent<CharacterProvider>().TakeControl();
        yield return Healed(8f, "A controlled medic");
        Require(dead.CurrentHealth == 0f, "The dead must not come back");
        CameraManager.Instance.ToggleMode();
        CharacterRoleProfile second = CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Medic).GetComponent<CharacterRoleProfile>();
        second.GetComponent<SquadOrderRunner>().enabled = false;
        Place(second, -0.9f);
        yield return Healed(16f, "Two medics");
        Object.Destroy(enemy.gameObject);
        Require(master.TryRecycle(second), "The second medic was not recycled");
        foreach (var unit in Tribe) unit.GetComponent<SquadOrderRunner>().enabled = true;

        // The orders of the menu.
        var menu = Object.FindFirstObjectByType<UnitMenu>(FindObjectsInactive.Include);
        var orders = menu.GetComponent<PopupMenu>();
        menu.Open(medic);
        Require(orders.GetComponentsInChildren<TMPro.TMP_Text>().Any(text => text.text == Loc.T("Идти к раненому")), "The menu of a medic has no order of its own");
        orders.Close();
        far.SetHealth(50f);
        near.ResetHealthToMaxHealth();
        Vector3 start = medic.transform.position;
        Require(medic.GetComponent<TribeMedic>().TryGoToWounded() && medic.GetComponent<SquadOrderRunner>().Current == SquadOrderRunner.Order.Move, "The medic does not go to the wounded");
        float sent = Time.time; // the base alone cannot give so much
        yield return Until(() => far.CurrentHealth > 51f + Time.time - sent, 10f, () => $"the medic from {start} does not come: " + Describe(Tribe));
        foreach (var unit in Tribe) unit.Character.CharacterHealth.ResetHealthToMaxHealth();
        Require(!medic.GetComponent<TribeMedic>().TryGoToWounded(), "Nobody is wounded, there is nowhere to go");
        yield return Until(() => Tribe.Count == 3, 20f, "the dead guard stays in the tribe");
        Debug.Log("[RoundPlayCheck] healing works");
    }

    private static IEnumerator CheckMachineUpgrades(CharacterRoleProfile worker, CharacterRoleProfile warrior, Func<int, int, string, IEnumerator> listed)
    {
        var master = DungeonMaster.Current;
        ChooseShortRound(Vector2Int.right, layout => layout != null);
        yield return BuildRound(RoundLayout.MinLength, CorridorSide.East); // scientists explore only in a round
        Learn(UpgradeType.Thrift);
        Price price = master.MachinePrice(MachineType.Press);
        Require(price.Cardboard == 144 && price.Iron == 36, $"The press costs {price} instead of 10 % less");
        for (int i = 0; i < 5; i++) CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scientist);
        Require(master.MachinePrice(MachineType.Press).Cardboard == 64, "The discount of scientists must stop at a half, thrift is added to it");
        yield return RequireFind(50, "Five scientists without upgrades");
        SaveSlot.Current.Scholarship = WholeTree;
        Learn(UpgradeType.Degree);
        yield return RequireFind(75, "The degree must give a half more");
        SaveSlot.Current.Scholarship = WholeTree;

        Learn(UpgradeType.BetterPress);
        Learn(UpgradeType.BetterGrinder);
        RequireStats(worker, "Worker 120 health, 6.6/17.6 m/s, 12.8 damage, 45 cargo, x1.3");
        RequireStats(warrior, "Warrior 120 health, 6.6/17.6 m/s, 38 damage");
        yield return listed(1, 2, Loc.F("+{0} к грузу рабочих", 15));
        Learn(UpgradeType.Conveyor);
        yield return listed(1, 3, Loc.F("+{0} % к скорости добычи", 15));
        Learn(UpgradeType.BetterLaminator);
        Learn(UpgradeType.Microscope);
        yield return listed(1, 4, Loc.T("изучен, место 2×2"));
        Require(master.NextUnknown == MachineType.ScholarTable, "The blueprint room must not offer machines of the tree");
        master.Learn(MachineType.ScholarTable);
        master.Learn(MachineType.Laminator);
        Require(master.NextUnknown == null, "All blueprints are found");
        foreach (var machine in new[] { MachineType.Laminator, MachineType.Conveyor, MachineType.Microscope }) Require(master.TryBuildMachine(machine, FreeCell(2)), $"{machine} was not built");
        RequireStats(worker, "Worker 150 health, 6.6/17.6 m/s, 12.8 damage, 45 cargo, x1.45");
        yield return RequireFind(85, "The microscope must give 20 % more");
        SaveSlot.Current.Scholarship = WholeTree;

        while (DungeonMaster.MachineLevel(MachineType.Press) < 3) Require(master.TryUpgradeMachine(MachineType.Press), "The press was not upgraded");
        Require(!master.TryUpgradeMachine(MachineType.Press), "The fourth level must be learnt before");
        Learn(UpgradeType.FourthLevel);
        price = master.MachinePrice(MachineType.Press);
        Require(price.Cardboard == 128 && price.Iron == 48 && price.Circuits == 24, $"The fourth level costs {price} with 60 % off");
        yield return listed(1, 6, Loc.F("уровень {0} из {1}", 3, 4));
        Require(master.TryUpgradeMachine(MachineType.Press) && !master.TryUpgradeMachine(MachineType.Press), "The press must grow to level 4 and no more");
        yield return listed(1, 6, Loc.F("+{0} к грузу рабочих", 60));
        RequireStats(worker, "Worker 150 health, 6.6/17.6 m/s, 12.8 damage, 90 cargo, x1.45");

        // The work itself is faster, not only the number: two cycles beside a real resource.
        Vector3 place = BaseGrid.ToWorld(FreeCell(2), 2);
        ResourceNode node = PutWood(place);
        yield return null;
        Require(worker.Gatherer.TryStartGatherTask(node), "The worker does not go to the resource");
        yield return Until(() => node.CurrentAmount < node.StartingAmount, 30f, () => "nobody gathers: " + Describe(Tribe));
        float started = Time.time;
        int left = node.CurrentAmount;
        yield return Until(() => node.CurrentAmount < left, 10f, "the second cycle is not over");
        Require(Mathf.Abs(Time.time - started - node.GatherDuration / 1.45f) < 0.25f, $"A cycle takes {Time.time - started:0.00} s instead of {node.GatherDuration / 1.45f:0.00}");
        worker.Gatherer.CancelCurrentTask();
        worker.Gatherer.GiveCargo();
        Object.Destroy(node.gameObject);
        yield return Wait(0.5f);
    }

    private static string SlotFile => Path.Combine(Application.persistentDataPath, $"slot{CheckSlot + 1}.json");

    /// <summary>What is on the disk, not in memory.</summary>
    private static SaveSlot Stored()
    {
        SaveSlot.Flush();
        return File.Exists(SlotFile) ? JsonUtility.FromJson<SaveSlot>(File.ReadAllText(SlotFile)) : new SaveSlot();
    }

    private static int InStock(SaveSlot slot, ResourceType type) => slot.Resources.Where(stored => stored.Type == type).Sum(stored => stored.Amount);

    private static IEnumerator InFile(Func<SaveSlot, bool> condition, string problem)
    {
        float end = Time.realtimeSinceStartup + 1.5f;
        while (!condition(Stored()))
        {
            Require(Time.realtimeSinceStartup < end, problem + " within 1.5 s");
            yield return null;
        }
    }

    private static IEnumerator CheckFeedingSaved(string where)
    {
        int amount = Cardboard + 5;
        DungeonMaster.Current.Feed(DungeonMaster.Currency, 5);
        yield return InFile(slot => InStock(slot, DungeonMaster.Currency) == amount, $"What was fed {where} is not in the slot file");
    }

    /// <summary>A slot of a newer version: a role, a machine and a blueprint this one does not know.</summary>
    private static IEnumerator CheckUnknownRecords()
    {
        SaveSlot.Flush();
        File.WriteAllText(SlotFile, "{\"BaseSeed\":12345,\"Machines\":[1,0,0,0,0,0,2],\"Blueprints\":[1,9],\"Upgrades\":[\"DenseCardboard\",\"Чужой\",\"AutomationPanel\",\"AutoGather\",\"AutoFight\",\"AutoBoss\",\"AutoHeal\",\"AutoRound\"],\"Names\":[\"Первый\",\"Чужой\",\"Третий\"],\"Squad\":["
            + (int)CharacterRoleType.Worker + ",99," + (int)CharacterRoleType.Warrior + "]}");
        var warnings = new List<string>();
        Application.LogCallback listen = (text, _, type) => { if (type == LogType.Warning && text.Contains("Unknown records")) warnings.Add(text); };
        Application.logMessageReceived += listen;
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene();
        Application.logMessageReceived -= listen;
        Require(Tribe.Select(unit => unit.Role + " " + unit.CustomName).SequenceEqual(new[] { "Worker Первый", "Warrior Третий" }), "Unknown records have moved the tribe: " + Describe(Tribe));
        Require(DungeonMaster.Current.GetMachine(MachineType.Press) && DungeonMaster.IsKnown(MachineType.Grinder), "Known records beside unknown ones were not read");
        Require(Upgrades.Has(UpgradeType.DenseCardboard) && Upgrades.Current.Points == 0 && SaveSlot.Current.Upgrades.Contains("Чужой"), "An unknown upgrade has spoiled the learnt ones or was lost");
        Require(warnings.Count == 1, $"{warnings.Count} warnings about unknown records instead of one");
        Require(Automation.Switches.All(Upgrades.Has) && SwitchedOn == "" && Groups == DefaultGroups, $"A slot without the list of switches must have all of them off: '{SwitchedOn}', {Groups}");
    }

    /// <summary>Without a worker and without cardboard for one a new worker is free.</summary>
    private static void CheckFreeWorker()
    {
        var master = DungeonMaster.Current;
        CharacterRoleProfile worker = Tribe.First(unit => unit.Role == CharacterRoleType.Worker);
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, Cardboard);
        Require(master.TribesmanPrice(CharacterRoleType.Worker) > 0, "A worker must cost while there is one");
        worker.gameObject.SetActive(false);
        Require(Tribe.Count == 1 && master.TribesmanPrice(CharacterRoleType.Worker) == 0, "A worker must be free for a tribe without workers and cardboard");
        Require(master.TribesmanPrice(CharacterRoleType.Warrior) > 0, "Only the worker is free");
        CollectedResourcesManager.Instance.AddResource(DungeonMaster.Currency, 1000);
        Require(master.TribesmanPrice(CharacterRoleType.Worker) > 0, "A worker must cost when there is cardboard for it");
    }

    private static IEnumerator ReloadScene(RoundManager.RoundState expected = RoundManager.RoundState.AtBase)
    {
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        yield return null;
        yield return null;
        yield return Built(expected, $"the game is not {expected} after loading");
        if (expected == RoundManager.RoundState.AtBase) yield return Wait(1f);
    }

    // ===== Automation =====

    private const float Thinks = 2.5f; // the automation gives orders once a second

    private static int Souls => CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls);

    private static string SwitchedOn => string.Join(" ", Automation.Switches.Where(Automation.IsOn));

    private static TribeGroup GroupOf(CharacterRoleType role) => TribeBehavior.GroupsOf(role)[0];

    /// <summary>What the first groups of the roles do.</summary>
    private static string Groups => string.Join(", ", new[] { CharacterRoleType.Worker, CharacterRoleType.Warrior, CharacterRoleType.Guard, CharacterRoleType.Scientist }
        .Select(GroupOf).Select(group => $"{group.Role} {group.Work}{(group.Flees ? " flees" : "")}"));

    private const string DefaultGroups = "Worker AnyResource, Warrior ExceptBoss flees, Guard ExceptBoss flees, Scientist AtTable flees";

    private static void AllowBoss(bool isAllowed)
    {
        foreach (var role in new[] { CharacterRoleType.Warrior, CharacterRoleType.Guard }) TribeBehavior.SetWork(GroupOf(role), isAllowed ? TribeWork.WithBoss : TribeWork.ExceptBoss);
    }

    private static SquadOrderRunner RunnerOf(Component unit) => unit.GetComponent<SquadOrderRunner>();

    private static SquadOrderRunner[] Units(params CharacterRoleType[] roles) => Tribe.Where(unit => roles.Contains(unit.Role)).Select(RunnerOf).ToArray();

    private static Vector3 OnPath(int cell) => Generator.CellToWorld(Generator.Layout.Path[cell]);

    /// <summary>A free place at the base, the dungeon master sits in the middle.</summary>
    private static Vector3 Home => Generator.CellToWorld(new Vector2Int(2, 0));

    private static bool IsIdleAtHome(SquadOrderRunner unit) => unit.Current == SquadOrderRunner.Order.None && RoundManager.Instance.IsAtBase(unit.GetComponent<CharacterRoleProfile>());

    /// <summary>Several thoughts of the automation leave these units without an order: in the dungeon they stand still, at the base they stroll but do not leave it.</summary>
    private static IEnumerator StayIdle(string why, params SquadOrderRunner[] units)
    {
        Vector3[] places = null;
        bool[] stroll = units.Select(IsIdleAtHome).ToArray();
        float start = Time.time;
        while (Time.time < start + Thinks)
        {
            Require(units.All(unit => unit.Current == SquadOrderRunner.Order.None), $"{why}, but somebody has got an order: " + Describe(Tribe));
            if (places == null && Time.time > start + 0.5f) places = units.Select(unit => unit.transform.position).ToArray(); // a runner needs some steps to stop
            float moved = places == null ? 0f : units.Select((unit, i) => stroll[i] && IsIdleAtHome(unit) ? 0f : Flat(unit.transform.position - places[i])).Max();
            Require(moved < 0.5f, $"{why}, but somebody has walked {moved:0.0} m without an order: " + Describe(Tribe));
            yield return null;
        }
    }

    private static IEnumerator ComeHome(string who, params SquadOrderRunner[] units) => Until(() => units.All(IsIdleAtHome), 40f, () => $"{who} are not at home: " + Describe(Tribe));

    private static IEnumerator SwitchesInFile() => InFile(slot => string.Join(" ", Automation.Switches.Where(type => slot.Automation.Contains(type.ToString()))) == SwitchedOn, $"The switches '{SwitchedOn}' are not in the slot file");

    private static IEnumerator ReloadSwitches(RoundManager.RoundState state)
    {
        string on = SwitchedOn, groups = Groups;
        int souls = Souls;
        RoundManager.Instance.SaveProgress();
        yield return SwitchesInFile();
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene(state);
        Require(SwitchedOn == on && Souls == souls && Groups == groups, $"There were '{on}', {groups} and {souls} souls, after loading '{SwitchedOn}', {Groups} and {Souls}");
        Require(SlotSummary.Text(SaveSlot.Current, null).Contains($"{Loc.T("Души")} {souls}"), "The summary of the slot does not tell about the souls: " + SlotSummary.Text(SaveSlot.Current, null));
    }

    /// <summary>A death gives one soul, in one save with the count of the dead.</summary>
    private static IEnumerator RequireSoul(int before)
    {
        Require(Souls == before + 1 && SaveSlot.Current.EnemiesKilled == Souls, $"{before} souls became {Souls} after one death, {SaveSlot.Current.EnemiesKilled} enemies are dead");
        yield return InFile(slot => InStock(slot, ResourceType.Souls) == before + 1 && slot.EnemiesKilled == before + 1, "The soul is not in the slot file");
    }

    /// <summary>A corner of the room for a second resource and a place in the corridor for its guard: 8 m away from it at most, but not near the first resource and those who work there.</summary>
    private static IEnumerable<(Vector2Int resource, Vector2Int guard)> NextTo(RoundLayout.Room room, RoundLayout layout) =>
        from corner in room.AllCells
        from post in layout.Path.Skip(2).Take(10)
        where (corner - room.Center).sqrMagnitude == 2 && (post - corner).sqrMagnitude <= 6 && (post - room.Center).sqrMagnitude >= 13
        select (corner, post);

    /// <summary>Cells within the reach of the boss in a straight line, but far from it along the way.</summary>
    private static IEnumerable<Vector2Int> BehindWall(RoundLayout layout)
    {
        Vector2Int lair = layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Boss).Center;
        return Steps(layout, lair).Where(pair => (pair.Key - lair).sqrMagnitude <= 25 && pair.Value >= 9).Select(pair => pair.Key);
    }

    /// <summary>One short round, the nodes of the branch are learnt on the way. Enemies wake up only where a step needs them.</summary>
    private static IEnumerator CheckAutomation()
    {
        SaveSlot.Flush();
        File.WriteAllText(SlotFile, "{\"BaseSeed\":12345,\"Scholarship\":" + WholeTree + ",\"Blueprints\":[0,1,2,5],\"Resources\":[" + string.Join(",", Price.Types.Select(type => $"{{\"Type\":{(int)type},\"Amount\":5000}}")) + "],\"Squad\":["
            + string.Join(",", new[] { CharacterRoleType.Scout, CharacterRoleType.Worker, CharacterRoleType.Worker, CharacterRoleType.Warrior, CharacterRoleType.Guard }.Select(role => (int)role)) + "]}");
        SaveSlot.Open(CheckSlot, false);
        yield return ReloadScene();

        // Three guards and the boss, nothing to pick up. The first resource is near, everything else is out of sight of those who go there.
        ChooseShortRound(Vector2Int.right, layout =>
        {
            RoundLayout.Room near = layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Resources);
            Vector2Int lair = layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Boss).Center;
            return layout.Rooms.Count(room => room.IsGuarded) == 3 && Count(layout, RoundLayout.RoomKind.Storage) > 0 && Count(layout, RoundLayout.RoomKind.Tape) + Count(layout, RoundLayout.RoomKind.Captive) == 0
                && layout.Rooms.All(room => room.Cells.Equals(near.Cells) || room.Depth >= near.Depth + 4)
                && layout.Path.Take(5).All(cell => cell.y == layout.Path[0].y) && layout.Path.Take(7).All(cell => (cell - lair).sqrMagnitude > 36) && NextTo(near, layout).Any() && BehindWall(layout).Any();
        });
        yield return BuildRound(RoundLayout.MinLength, CorridorSide.East);

        // Without the nodes the switches do nothing.
        SquadOrderRunner[] everyone = Tribe.Select(RunnerOf).ToArray();
        foreach (UpgradeType type in Automation.Switches) Automation.Set(type, true);
        AllowBoss(true);
        Require(SwitchedOn == "" && SaveSlot.Current.Automation.Count == 0 && Groups == DefaultGroups, $"Switches work without their nodes: '{SwitchedOn}', {Groups}");
        yield return StayIdle("Nothing is learnt", everyone);

        // Everything is in the fog: only a scout may go there, and its switch is off.
        Learn(UpgradeType.AutomationPanel);
        Learn(UpgradeType.AutoGather);
        Learn(UpgradeType.AutoFight);
        Require(SwitchedOn == "AutomationPanel AutoGather AutoFight", $"A learnt node turns its switch on, now it is '{SwitchedOn}'");
        yield return SwitchesInFile();
        Automation.Set(UpgradeType.AutomationPanel, false);
        Require(SwitchedOn == "AutoGather AutoFight", $"The scouts were switched off, now it is '{SwitchedOn}'");
        yield return SwitchesInFile();
        Require(Enemies().Count == 0 && Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Length == 0, "Something is out of the fog already");
        ResourceNode hidden = Object.FindObjectsByType<ResourceNode>(FindObjectsInactive.Include, FindObjectsSortMode.None).First();
        Health lurking = AllEnemies.Where(enemy => enemy != RoundManager.Instance.Boss).OrderByDescending(enemy => Flat(enemy.transform.position - hidden.transform.position)).First();
        RunnerOf(lurking).enabled = false;
        // Awake as an enemy that has walked into the fog: being asleep must not be the only thing that hides them.
        hidden.gameObject.SetActive(true);
        lurking.gameObject.SetActive(true);
        yield return StayIdle("Everything is in the fog", everyone);
        Require(hidden.isActiveAndEnabled && lurking.isActiveAndEnabled && Flat(lurking.transform.position - hidden.transform.position) > 8f
            && !FogOfWar.Current.IsOpen(hidden.transform.position) && !FogOfWar.Current.IsOpen(lurking.transform.position), "An unguarded resource and an enemy must have been awake in the fog");
        hidden.gameObject.SetActive(false); // the fog wakes them when it opens
        lurking.gameObject.SetActive(false);
        RunnerOf(lurking).enabled = true;

        yield return CheckAutoGathering();
        yield return CheckHiddenScout();
        yield return CheckAutoExploring();
        yield return CheckHiddenErrand();
        yield return CheckWorkersInDanger();
        yield return CheckForbiddenBoss();
        yield return CheckAutoFighting();
        yield return CheckSilentAutomation();
    }

    private static IEnumerator CheckAutoGathering()
    {
        Automation.Set(UpgradeType.AutoFight, false); // the guard of the resource must live
        SquadOrderRunner[] workers = Units(CharacterRoleType.Worker);
        RoundLayout.Room room = Generator.Layout.Rooms.First(candidate => candidate.Kind == RoundLayout.RoomKind.Resources);
        Vector2Int cell = room.Center;
        Health guard = AllEnemies.First(enemy => enemy != RoundManager.Instance.Boss);
        RunnerOf(guard).enabled = false;
        guard.transform.position = Generator.CellToWorld(cell) + new Vector3(1f, guard.transform.position.y, 1f);
        guard.gameObject.SetActive(true);
        FogOfWar.Current.Look(cell, 0);
        ResourceNode node = Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Single();
        node.TryGather(node.CurrentAmount - 20, out _);
        yield return StayIdle("The only resource is guarded", workers);

        int souls = Souls, stock = Cardboard;
        guard.Kill();
        yield return Until(() => workers.All(worker => worker.Current == SquadOrderRunner.Order.Gather), Thinks, () => "workers do not go to a free resource: " + Describe(Tribe));
        yield return RequireSoul(souls);

        // The player takes both of them away, the automation waits until they are free.
        Vector3 place = Generator.CellToWorld(new Vector2Int(0, -3));
        Require(workers[0].TryMove(place), "A worker has refused to go");
        Put(workers[1], Home);
        workers[1].GetComponent<CharacterProvider>().TakeControl();
        yield return Until(() => workers[0].Current != SquadOrderRunner.Order.Move, 20f, () => "the worker does not arrive: " + Describe(Tribe));
        Require(Flat(workers[0].transform.position - place) < 1f, "The order of the player was broken: " + Describe(Tribe));
        yield return StayIdle("The worker is under direct control", workers[1]);
        CameraManager.Instance.ToggleMode();
        yield return Until(() => workers.All(worker => worker.Current == SquadOrderRunner.Order.Gather), Thinks, () => "free workers do not go back to work: " + Describe(Tribe));

        // Turned off, the automation takes back its own order and not the same order of the player.
        for (int i = 0; i < workers.Length; i++) Put(workers[i], Generator.CellToWorld(cell) + new Vector3(i * 2f - 1f, 0f, -2.5f));
        Require(workers[1].TryGather(node), "A worker has refused to gather");
        Automation.Set(UpgradeType.AutoGather, false);
        Require(workers[0].Current == SquadOrderRunner.Order.None && workers[1].Current == SquadOrderRunner.Order.Gather, "Only the automatic order must be cancelled: " + Describe(Tribe));
        yield return StayIdle("The workers are switched off", workers[0]);
        Require(workers[1].Current == SquadOrderRunner.Order.Gather, "The order of the player must go on: " + Describe(Tribe));
        Automation.Set(UpgradeType.AutoGather, true);
        yield return Until(() => workers[0].Current == SquadOrderRunner.Order.Gather, Thinks, () => "the worker does not go back to work: " + Describe(Tribe));

        // The next resource is guarded: the player's worker goes on to it, the automatic one takes its cargo home.
        (Vector2Int nextCell, Vector2Int post) = NextTo(room, Generator.Layout).First();
        guard = AllEnemies.First(enemy => enemy != RoundManager.Instance.Boss);
        RunnerOf(guard).enabled = false;
        guard.transform.position = Generator.CellToWorld(post) + Vector3.up * guard.transform.position.y;
        guard.gameObject.SetActive(true);
        FogOfWar.Current.Look(nextCell, 0);
        FogOfWar.Current.Look(post, 0);
        ResourceNode next = PutWood(Generator.CellToWorld(nextCell));
        CharacterGatherer[] cargo = workers.Select(worker => worker.GetComponent<CharacterGatherer>()).ToArray();
        yield return Until(() => !node || node.IsDepleted, 60f, () => "nobody gathers: " + Describe(Tribe));
        Require(cargo[0].Cargo > 0, "The automatic worker has nothing to lose: " + Describe(Tribe));
        yield return Until(() => cargo[1].HasTaskFor(next), 10f, () => "the player's worker does not go on to the next resource: " + Describe(Tribe));
        Require(workers[1].TryReturn(), "A worker has refused to go home");
        yield return Until(() =>
        {
            Require(!cargo[0].HasTaskFor(next), "The automatic worker goes to a guarded resource: " + Describe(Tribe));
            return workers.All(IsIdleAtHome);
        }, 40f, () => "workers without resources are not at home: " + Describe(Tribe));
        Require(cargo.All(worker => worker.Cargo == 0) && Cardboard == stock + 20, $"{Cardboard - stock} of 20 cardboard have come home: " + Describe(Tribe));
        yield return InFile(slot => InStock(slot, DungeonMaster.Currency) == stock + 20, "The gathered cardboard is not in the slot file");
        yield return StayIdle("The only resource that is left is guarded", workers);
        Object.Destroy(next.gameObject);
        guard.gameObject.SetActive(false);
        RunnerOf(guard).enabled = true;
        yield return null;

        next = PutWood(Generator.CellToWorld(nextCell));
        yield return Until(() => cargo.All(worker => worker.HasTaskFor(next)), Thinks, () => "workers at home do not go to a new resource: " + Describe(Tribe));
        Automation.Set(UpgradeType.AutoGather, false);
        Object.Destroy(next.gameObject);
        foreach (SquadOrderRunner worker in workers) Require(worker.TryReturn(), "A worker has refused to go home");
        Debug.Log($"[RoundPlayCheck] automatic gathering works, {Souls} souls");
    }

    /// <summary>Is this enemy so near that it must notice a unit that is not hidden?</summary>
    private static bool Sees(Health enemy, SquadOrderRunner unit) => enemy.gameObject.activeInHierarchy && enemy.CurrentHealth > 0f
        && Vector3.Distance(enemy.transform.position, unit.transform.position) < 8f && !Physics.Linecast(enemy.transform.position, unit.transform.position, LayerMask.GetMask("Obstacle"));

    private static IEnumerator CheckHiddenScout()
    {
        SquadOrderRunner scout = Units(CharacterRoleType.Scout)[0];
        Health body = scout.GetComponent<Health>(), enemy = AllEnemies.First(candidate => candidate != RoundManager.Instance.Boss);
        SquadOrderRunner rival = RunnerOf(enemy);
        Automation.Set(UpgradeType.AutomationPanel, true);
        yield return Until(() => scout.Current == SquadOrderRunner.Order.Explore, Thinks, () => "the scout does not go by itself: " + Describe(Tribe));
        Automation.Set(UpgradeType.AutomationPanel, false);
        yield return StayIdle("The scouts are switched off", scout);
        Automation.Set(UpgradeType.AutomationPanel, true);
        Require(scout.TryExplore(), "The scout has refused to explore");
        Automation.Set(UpgradeType.AutomationPanel, false);
        Require(scout.Current == SquadOrderRunner.Order.Explore, "The order of the player was cancelled: " + Describe(Tribe));
        scout.CancelOrder();
        Automation.Set(UpgradeType.AutomationPanel, true);
        yield return Until(() => scout.Current == SquadOrderRunner.Order.Explore, Thinks, () => "the scout does not go by itself again: " + Describe(Tribe));

        void Meet() // 6 m from each other in a straight corridor
        {
            Put(enemy, OnPath(3));
            Put(scout, OnPath(1));
            enemy.ResetHealthToMaxHealth();
            body.ResetHealthToMaxHealth();
        }
        var picture = (SpriteRenderer)new SerializedObject(scout.GetComponent<CombatFeedback>()).FindProperty("_sprite").objectReferenceValue;
        IEnumerator RequireSeeThrough(bool expected)
        {
            yield return null; // the color is set in the end of the frame
            Require(scout.IsHidden == expected && picture.color.a < 1f == expected, $"The scout is {(scout.IsHidden ? "" : "not ")}hidden, the alpha of its sprite is {picture.color.a:0.00}");
        }
        string Both() => $"the enemy at {enemy.transform.position} {rival.Current}, " + Describe(Tribe);

        Meet();
        enemy.gameObject.SetActive(true);
        yield return Until(() => rival.Target == body && scout.Target == enemy, 2f, () => "a scout that can be seen must fight: " + Both());

        // It has started the fight itself: that goes on without the automation, the work does not.
        Automation.Set(UpgradeType.AutomationPanel, false);
        yield return Wait(0.5f);
        Require(scout.Target == enemy, "The scout has left its fight: " + Both());
        enemy.gameObject.SetActive(false);
        for (float end = Time.time + Thinks; Time.time < end;)
        {
            Require(scout.Current != SquadOrderRunner.Order.Explore, "The scout is switched off and works after the fight: " + Both());
            yield return null;
        }
        Automation.Set(UpgradeType.AutomationPanel, true);

        Learn(UpgradeType.Stealth);
        Meet();
        enemy.gameObject.SetActive(true);
        Require(scout.TryExplore() && scout.IsHidden, "The scout is not hidden");
        yield return Until(() => rival.Target == null, 1f, () => "the enemy still sees the scout: " + Both());
        yield return RequireSeeThrough(true);
        float seen = 0f;
        for (float end = Time.time + 3f; Time.time < end; seen += Sees(enemy, scout) ? Time.deltaTime : 0f)
        {
            Require(rival.Target == null && scout.Target == null && scout.Current == SquadOrderRunner.Order.Explore, "A hidden scout is in a fight: " + Both());
            yield return null;
        }
        Require(seen > 0.8f, $"The hidden scout was only {seen:0.0} s in front of the enemy"); // it looks around every 0.4 s

        // An ambush closes the corridor.
        enemy.gameObject.SetActive(false);
        GameObject ambush = AddEnemies(OnPath(3) + Vector3.back, OnPath(3), OnPath(3) + Vector3.forward);
        yield return null;
        Put(scout, OnPath(1));
        Require(scout.TryExplore(), "The scout has refused to explore");
        yield return Until(() => Flat(scout.transform.position - OnPath(1)) > 7f, 3f, () => "the hidden scout cannot pass an ambush: " + Both());
        Require(scout.IsHidden && ambush.GetComponentsInChildren<SquadOrderRunner>().All(each => each.Target == null), "The scout was seen in the ambush: " + Both());
        Object.Destroy(ambush);

        // Seen inside an enemy, it gets out.
        enemy.gameObject.SetActive(true);
        Put(enemy, OnPath(3));
        Put(scout, OnPath(3) + (OnPath(1) - OnPath(3)).normalized * 0.3f);
        Require(scout.TryReturn() && !scout.IsHidden, "The scout must go home in plain sight when the player calls it");
        yield return Until(() => Flat(scout.transform.position - OnPath(3)) > 3f, 3f, () => "the scout is stuck in an enemy: " + Both());

        Meet();
        Require(scout.TryMove(OnPath(5)) && !scout.IsHidden, "The scout has refused to go");
        yield return RequireSeeThrough(false);
        yield return Until(() => rival.Target == body, 2f, () => "the enemy does not see a scout with another order: " + Both());
        Require(scout.Current == SquadOrderRunner.Order.Move, "The scout was seen too late: " + Both());

        Meet();
        Require(scout.TryExplore(), "The scout has refused to explore");
        yield return Until(() => rival.Target == null, 1f, () => "the enemy still sees the scout: " + Both());
        yield return RequireSeeThrough(true);
        scout.GetComponent<CharacterProvider>().TakeControl();
        yield return RequireSeeThrough(false);
        yield return Until(() => rival.Target == body && !scout.IsHidden, 2f, () => "the enemy does not see a directly controlled scout: " + Both());
        CameraManager.Instance.ToggleMode();
        enemy.gameObject.SetActive(false);
        Put(scout, Home);
        body.ResetHealthToMaxHealth();
        Debug.Log($"[RoundPlayCheck] a hidden scout is not seen, {seen:0.0} s in front of an enemy");
    }

    /// <summary>After loading and without orders of the player the scout opens the rest of the round among living enemies.</summary>
    private static IEnumerator CheckAutoExploring()
    {
        int left = RoundManager.Instance.EnemiesLeft;
        Require(SwitchedOn == "AutomationPanel", $"Only the scouts must be switched on, now it is '{SwitchedOn}'");
        yield return ReloadSwitches(RoundManager.RoundState.Running);
        Require(RoundManager.Instance.EnemiesLeft == left && AllEnemies.Count() == left, $"{RoundManager.Instance.EnemiesLeft} enemies after loading instead of {left}");

        SquadOrderRunner scout = Units(CharacterRoleType.Scout)[0];
        Health body = scout.GetComponent<Health>();
        List<Health> enemies = AllEnemies.ToList();
        yield return Until(() => scout.Current == SquadOrderRunner.Order.Explore, Thinks, () => "the scout does not go by itself after loading: " + Describe(Tribe));
        float seen = 0f;
        yield return Until(() =>
        {
            if (IsIdleAtHome(scout)) return true;
            Require(scout.IsHidden && enemies.All(enemy => RunnerOf(enemy).Target == null), "A scout that has finished must go home at once and be hidden all the way, this one is seen: " + Describe(Tribe));
            if (enemies.Any(enemy => Sees(enemy, scout))) seen += Time.deltaTime;
            return false;
        }, 120f, () => $"{FogOfWar.Current.OpenCells} cells are open, the scout is not at home: " + Describe(Tribe));
        foreach (Health enemy in enemies) enemy.gameObject.SetActive(false);
        Require(Generator.Layout.Corridor.Concat(Generator.Layout.Rooms.Where(room => room.Kind != RoundLayout.RoomKind.Hidden).SelectMany(room => room.AllCells)).All(FogOfWar.Current.IsOpen), "The scout has left a part of the round in the fog: " + Describe(Tribe));
        Require(!Generator.Layout.Rooms.Where(room => room.Kind == RoundLayout.RoomKind.Hidden).SelectMany(room => room.AllCells).Any(FogOfWar.Current.IsOpen), "The scout has seen a hidden room through its wall");
        Require(body.CurrentHealth == body.MaximumHealth && seen > 0f, $"The scout has {body.CurrentHealth} health, it was {seen:0.0} s in front of enemies");
        yield return StayIdle("There is no fog, the others are switched off", Tribe.Select(RunnerOf).ToArray());
        Debug.Log($"[RoundPlayCheck] the scout has opened {FogOfWar.Current.OpenCells} cells by itself, {seen:0.0} s in front of enemies");
    }

    /// <summary>With nothing to open the scout goes to a cache, there and home it is as hidden as on its way into the fog. The player sends it to the same cache in plain sight.</summary>
    private static IEnumerator CheckHiddenErrand()
    {
        SquadOrderRunner scout = Units(CharacterRoleType.Scout)[0];
        RoundFind cache = Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundFind>("Assets/Prefabs/Finds/Cache.prefab"), OnPath(8), Quaternion.identity);
        IEnumerator GoToCache() => Until(() => scout.Find == cache && scout.IsAutomatic && scout.IsHidden, Thinks, () => $"the scout does not go to a cache hidden, it is {(scout.IsHidden ? "" : "not ")}hidden: " + Describe(Tribe));
        yield return GoToCache();
        yield return Until(() => !RoundManager.Instance.IsAtBase(scout.GetComponent<CharacterRoleProfile>()), 10f, () => "the scout does not leave the base: " + Describe(Tribe));
        Require(scout.TryMove(cache.transform.position) && !scout.IsHidden, "The order of the player must take the scout out of hiding: " + Describe(Tribe));
        scout.CancelOrder();
        yield return GoToCache();
        yield return Until(() =>
        {
            Require(scout.IsHidden || !cache && IsIdleAtHome(scout), "The scout must be hidden all the way: " + Describe(Tribe));
            return !cache && IsIdleAtHome(scout);
        }, 20f, () => (cache ? "the cache is not taken: " : "the scout does not go home with the cache: ") + Describe(Tribe));
        Debug.Log("[RoundPlayCheck] the scout is hidden on its way to a cache and home");
    }

    /// <summary>Puts an enemy to a place and makes it its post, it does not go back to the old one.</summary>
    private static void Post(Health enemy, Vector3 place, bool isAwake)
    {
        SquadOrderRunner runner = RunnerOf(enemy);
        enemy.gameObject.SetActive(true);
        Put(enemy, place);
        enemy.ResetHealthToMaxHealth();
        runner.enabled = true;
        runner.TryMove(enemy.transform.position);
        runner.CancelOrder();
        runner.enabled = isAwake;
    }

    /// <summary>Everything is open. The fighters leave a nearer enemy to help a worker, or the workers leave by themselves.</summary>
    private static IEnumerator CheckWorkersInDanger()
    {
        SquadOrderRunner[] workers = Units(CharacterRoleType.Worker), fighters = Units(CharacterRoleType.Warrior, CharacterRoleType.Guard);
        Health[] enemies = AllEnemies.Where(enemy => enemy != RoundManager.Instance.Boss).ToArray();
        Health nearer = enemies[0], attacker = enemies[1];
        SquadOrderRunner rival = RunnerOf(attacker);
        void Heal()
        {
            foreach (SquadOrderRunner unit in workers.Concat(fighters)) unit.GetComponent<Health>().ResetHealthToMaxHealth();
        }
        IEnumerator GoToWork() => Until(() => workers.All(worker => worker.IsAutomatic && worker.Current == SquadOrderRunner.Order.Gather), Thinks, () => "the workers do not go to work: " + Describe(Tribe));

        Require(!GroupOf(CharacterRoleType.Worker).Flees, "The workers must stay until the player lets them leave");
        for (int i = 0; i < fighters.Length; i++) Put(fighters[i], Generator.CellToWorld(new Vector2Int(-2, i)));
        for (int i = 0; i < workers.Length; i++) Put(workers[i], Home + Vector3.forward * i);
        Automation.Set(UpgradeType.AutoGather, true);
        yield return GoToWork();
        for (int i = 0; i < workers.Length; i++) Put(workers[i], OnPath(3) + Vector3.forward * (i - 0.5f));
        Post(nearer, OnPath(0), false);
        Automation.Set(UpgradeType.AutoFight, true);
        yield return Until(() => fighters.All(unit => unit.IsAutomatic && unit.Target == nearer), Thinks, () => "the fighters do not go to the only enemy: " + Describe(Tribe));
        for (int i = 0; i < workers.Length; i++) Put(workers[i], OnPath(3) + Vector3.forward * (i - 0.5f));
        Post(attacker, OnPath(4), true);
        yield return Until(() => workers.Any(worker => rival.Target == worker.GetComponent<Health>()) && workers.Any(worker => worker.Target == attacker), 2f, () => $"nobody fights with the worker, the enemy: {rival.Current}, " + Describe(Tribe));
        yield return Until(() =>
        {
            attacker.ResetHealthToMaxHealth(); // the workers must not kill it before the fighters think
            return fighters.All(unit => unit.IsAutomatic && unit.Target == attacker);
        }, Thinks, () => "the fighters do not come to help the worker: " + Describe(Tribe));

        // The player lets the workers leave in the middle of the fight.
        Automation.Set(UpgradeType.AutoFight, false);
        rival.enabled = false;
        foreach (SquadOrderRunner fighter in fighters) Put(fighter, Generator.CellToWorld(new Vector2Int(-2, 0)));
        attacker.ResetHealthToMaxHealth();
        Heal();
        SquadOrderRunner[] fighting = workers.Where(worker => worker.Current == SquadOrderRunner.Order.Attack && worker.IsAutomatic).ToArray();
        Require(fighting.Length > 0, "No worker fights any more: " + Describe(Tribe));
        TribeBehavior.SetFlees(GroupOf(CharacterRoleType.Worker), true);
        Require(GroupOf(CharacterRoleType.Worker).Flees && fighting.All(worker => worker.Current == SquadOrderRunner.Order.Return), "The workers do not leave the fight: " + Describe(Tribe));
        yield return InFile(slot => slot.Groups.Any(group => group.Role == CharacterRoleType.Worker && group.Flees), "The leaving workers are not in the slot file");
        nearer.gameObject.SetActive(false);
        yield return ComeHome("Workers who have left", workers);
        yield return StayIdle("The way to the resources goes past an enemy", workers);

        // They leave before the fight, the one the player has sent to gather too: its order is over.
        attacker.gameObject.SetActive(false);
        yield return GoToWork();
        for (int i = 0; i < workers.Length; i++) Put(workers[i], OnPath(2) + Vector3.forward * (i - 0.5f));
        ResourceNode node = Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).First(place => place.CanBeGathered && place.HasWorkerCapacity);
        Require(workers[1].TryGather(node), "A worker has refused to gather");
        Post(attacker, OnPath(4), false);
        yield return Until(() =>
        {
            Require(workers.All(worker => worker.Target == null), "A worker that has to leave fights: " + Describe(Tribe));
            return workers.All(worker => worker.Current == SquadOrderRunner.Order.Return && worker.IsAutomatic);
        }, 3f, () => "both workers must leave: " + Describe(Tribe));
        yield return ComeHome("Workers who have left", workers);

        // 9 m from the enemy: it is not in sight from the resource itself, it is from the place of a worker beside it.
        node = PutWood(OnPath(1));
        yield return StayIdle("A worker at this resource sees the enemy", workers);
        attacker.gameObject.SetActive(false);
        // Only one: in a corridor the resource itself closes the way to its second place.
        yield return Until(() => workers.Any(worker => worker.GetComponent<CharacterGatherer>().HasTaskFor(node)), Thinks, () => "nobody goes to a resource without enemies: " + Describe(Tribe));
        Object.Destroy(node.gameObject);
        Automation.Set(UpgradeType.AutoGather, false);
        foreach (SquadOrderRunner worker in workers) Require(worker.TryReturn(), "A worker has refused to go home");
        yield return ComeHome("Workers called back", workers);
        Heal();
        Debug.Log("[RoundPlayCheck] fighters help the workers, or the workers leave");
    }

    /// <summary>Until their groups may, nobody fights the boss or beside it. Those on the way home turn to a new enemy.</summary>
    private static IEnumerator CheckForbiddenBoss()
    {
        SquadOrderRunner[] fighters = Units(CharacterRoleType.Warrior, CharacterRoleType.Guard);
        Health boss = RoundManager.Instance.Boss;
        Health[] enemies = AllEnemies.Where(enemy => enemy != boss).ToArray();
        Vector3 lair = boss.transform.position;
        for (int i = 0; i < fighters.Length; i++) Put(fighters[i], Home + Vector3.forward * i);
        boss.gameObject.SetActive(false);
        RunnerOf(boss).enabled = false;
        Post(enemies[0], lair + Vector3.right * 2.5f, false);
        Automation.Set(UpgradeType.AutoFight, true);
        Learn(UpgradeType.AutoBoss);
        Require(TribeBehavior.IsKnown(TribeWork.WithBoss) && GroupOf(CharacterRoleType.Warrior).Work == TribeWork.ExceptBoss && GroupOf(CharacterRoleType.Guard).Work == TribeWork.ExceptBoss, "The fight with the boss must wait for the player: " + Groups);
        yield return StayIdle("The only enemy stands beside the boss asleep in the fog", fighters);
        boss.gameObject.SetActive(true);
        yield return StayIdle("The only enemy stands beside the boss", fighters);
        Post(enemies[0], Generator.CellToWorld(BehindWall(Generator.Layout).First()), false);
        Require(Vector3.Distance(enemies[0].transform.position, lair) < RunnerOf(boss).ChaseRadius, "The enemy behind the wall is too far from the boss");
        yield return Until(() => fighters.All(unit => unit.Target == enemies[0]), Thinks, () => "nobody goes to an enemy behind the wall of the boss: " + Describe(Tribe));

        // Shut in by the neighbours of the boss: a fighter on its way to another enemy turns back without a blow, one sent to the boss by the player hits them.
        Vector3 cage = lair + Vector3.left * 3f;
        for (int i = 0; i < 2; i++)
        {
            GameObject ring = AddEnemies(cage + Vector3.left, cage + Vector3.right, cage + Vector3.forward, cage + Vector3.back);
            foreach (SquadOrderRunner each in ring.GetComponentsInChildren<SquadOrderRunner>()) each.enabled = false;
            bool IsHurt() => ring.GetComponentsInChildren<Health>().Any(each => each.CurrentHealth < each.MaximumHealth);
            yield return null;
            Put(fighters[i], cage);
            if (i == 0)
            {
                yield return Until(() => fighters[0].Current == SquadOrderRunner.Order.Return, 4f, () => "a fighter of the automation stays with the neighbours of the boss: " + Describe(Tribe));
                Require(!IsHurt(), "A fighter of the automation has hit the neighbours of the boss: " + Describe(Tribe));
            }
            else
            {
                Require(fighters[1].TryAttack(boss), "A guard has refused to attack the boss");
                yield return Until(IsHurt, 4f, () => "a fighter of the player does not hit those who close its way to the boss: " + Describe(Tribe));
                fighters[1].CancelOrder();
            }
            Object.Destroy(ring);
            Put(fighters[i], Home + Vector3.forward * i);
        }

        Post(enemies[0], lair + Vector3.right * 2.5f, false);
        yield return Until(() => fighters.All(unit => unit.Current == SquadOrderRunner.Order.Return || IsIdleAtHome(unit)), Thinks, () => "the enemy has come to the boss, those who were sent do not turn back: " + Describe(Tribe));
        yield return ComeHome("Fighters called back", fighters);
        AllowBoss(true);
        yield return Until(() => fighters.All(unit => unit.Target == boss || unit.Target == enemies[0]), Thinks, () => "nobody goes to the boss and its neighbour: " + Describe(Tribe));

        // The player forbids the boss in the middle of the fight, the last time while the automation of the fighters is off too. One was sent by the automation or has started the fight itself,
        // the other has the order of the player.
        enemies[0].gameObject.SetActive(false);
        foreach (var (itself, isLate) in new[] { (false, false), (true, false), (true, true) })
        {
            AllowBoss(true);
            for (int i = 0; i < fighters.Length; i++) Put(fighters[i], lair + new Vector3(i * 3f - 1.5f, 0f, -1f));
            yield return Until(() => fighters.All(unit => unit.Target == boss), Thinks, () => "nobody fights with the boss: " + Describe(Tribe));
            Require(fighters[1].TryAttack(boss), "A guard has refused to attack the boss");
            if (itself)
                yield return Until(() =>
                {
                    boss.ResetHealthToMaxHealth();
                    if (fighters[0].IsSentTo(boss)) fighters[0].CancelOrder();
                    return fighters[0].Target == boss && !fighters[0].IsSentTo(boss);
                }, Thinks, () => "a free fighter does not start the fight with the allowed boss: " + Describe(Tribe));
            else Require(fighters[0].IsAutomatic && fighters[0].IsSentTo(boss), "The automation has not sent the fighter to the boss: " + Describe(Tribe));
            if (isLate) Automation.Set(UpgradeType.AutoFight, false);
            AllowBoss(false);
            if (isLate)
            {
                Require(fighters[0].Target == boss, "Without the automation a fighter ends its fight itself: " + Describe(Tribe));
                Automation.Set(UpgradeType.AutoFight, true);
                yield return Until(() =>
                {
                    boss.ResetHealthToMaxHealth();
                    return fighters[0].Current == SquadOrderRunner.Order.Return;
                }, Thinks, () => "a fight at the boss goes on under the automation: " + Describe(Tribe));
            }
            for (float end = Time.time + 2f; Time.time < end;)
            {
                boss.ResetHealthToMaxHealth();
                Require(fighters[0].Current == SquadOrderRunner.Order.Return && fighters[1].IsSentTo(boss), $"The fighter must go home (fight started by itself: {itself}), the one of the player must stay: " + Describe(Tribe));
                yield return null;
            }
        }

        // A free fighter beside the boss does not start the fight either.
        fighters[1].CancelOrder();
        yield return Until(() =>
        {
            Require(fighters.All(unit => unit.Target == null), "A fighter has started a fight with the boss itself: " + Describe(Tribe));
            return fighters.All(unit => unit.Current == SquadOrderRunner.Order.Return);
        }, Thinks, () => "a free fighter stays at the boss: " + Describe(Tribe));
        Put(fighters[0], OnPath(5));
        Post(enemies[1], OnPath(2), false);
        yield return Until(() => fighters.All(unit => unit.Target == enemies[1]), Thinks, () => "those on the way home do not turn to a new enemy: " + Describe(Tribe));
        Require(!RoundManager.Instance.IsAtBase(fighters[0].GetComponent<CharacterRoleProfile>()), "The fighter has been at home first: " + Describe(Tribe));

        Automation.Set(UpgradeType.AutoFight, false);
        for (int i = 0; i < fighters.Length; i++) Put(fighters[i], Home + Vector3.forward * i);
        foreach (Health enemy in enemies)
        {
            enemy.ResetHealthToMaxHealth();
            enemy.gameObject.SetActive(false);
        }
        boss.ResetHealthToMaxHealth();
        Debug.Log("[RoundPlayCheck] nobody fights at the boss until the groups may");
    }

    private static IEnumerator CheckAutoFighting()
    {
        SquadOrderRunner[] fighters = Units(CharacterRoleType.Warrior, CharacterRoleType.Guard);
        Require(Automation.UnitsOf(UpgradeType.AutoFight).Select(RunnerOf).SequenceEqual(fighters), "Warriors and guards fight by themselves");
        Health boss = RoundManager.Instance.Boss;
        List<Health> enemies = AllEnemies.Where(enemy => enemy != boss).ToList();
        for (int i = 0; i < enemies.Count; i++) enemies[i].transform.position = OnPath(2 + i * 3) + Vector3.up * enemies[i].transform.position.y;
        foreach (Health enemy in enemies.Append(boss))
        {
            RunnerOf(enemy).enabled = false; // how long the fight takes must not depend on their hits
            enemy.gameObject.SetActive(true);
        }

        int souls = Souls;
        Automation.Set(UpgradeType.AutoFight, true);
        IEnumerator GoToNearest() => Until(() => fighters.All(unit => unit.Target == enemies[0]), Thinks, () => "the fighters do not go to the nearest enemy: " + Describe(Tribe));
        yield return GoToNearest();
        AllowBoss(true);
        AllowBoss(false);
        Require(fighters.All(unit => unit.IsSentTo(enemies[0])), "The boss is allowed or not, the nearest enemy is the same: " + Describe(Tribe));
        Require(fighters[1].TryAttack(enemies[0]), "A guard has refused to attack");
        Automation.Set(UpgradeType.AutoFight, false);
        Require(fighters[1].IsSentTo(enemies[0]), "The order of the player was cancelled: " + Describe(Tribe));
        yield return StayIdle("The fighters are switched off", fighters[0]);
        Automation.Set(UpgradeType.AutoFight, true);
        yield return GoToNearest();
        yield return Until(() =>
        {
            Require(fighters.All(unit => unit.Target != boss), "Nobody has allowed to attack the boss: " + Describe(Tribe));
            return enemies.All(enemy => !enemy || enemy.CurrentHealth <= 0f);
        }, 60f, () => "the enemies are still alive: " + Describe(Tribe));
        Require(enemies.Count == 2 && Souls == souls + 2 && SaveSlot.Current.EnemiesKilled == Souls, $"{Souls - souls} souls for {enemies.Count} enemies, {SaveSlot.Current.EnemiesKilled} are dead");
        yield return ComeHome("Fighters without enemies", fighters);

        yield return StayIdle("Nobody has allowed to attack the boss", fighters);
        Require(FogOfWar.Current.IsOpen(boss.transform.position) && boss.CurrentHealth == boss.MaximumHealth, "The boss must be out of the fog and unhurt");
        AllowBoss(true);
        yield return InFile(slot => slot.Groups.Count(group => group.Work == TribeWork.WithBoss) == 2, "The allowed fight with the boss is not in the slot file");
        yield return Until(() => fighters.All(unit => unit.Target == boss), Thinks, () => "nobody goes to the boss: " + Describe(Tribe));
        AllowBoss(false);
        Require(fighters.All(unit => unit.Current == SquadOrderRunner.Order.Return), "Those who go to the boss must go home: " + Describe(Tribe));
        AllowBoss(true);
        Debug.Log($"[RoundPlayCheck] automatic fights work, {Souls} souls");
    }

    /// <summary>There is work for everybody, but the tribe goes home, the round is lost or there is none.</summary>
    private static IEnumerator CheckSilentAutomation()
    {
        var rounds = RoundManager.Instance;
        SquadOrderRunner[] fighters = Units(CharacterRoleType.Warrior, CharacterRoleType.Guard), workers = Units(CharacterRoleType.Worker);
        void RequireWork() => Require(Automation.IsOn(UpgradeType.AutoGather) && Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Any(node => node.CanBeGathered && FogOfWar.Current.IsOpen(node.transform.position)), "There is nothing to be silent about");

        Put(fighters[0], OnPath(15)); // the round is not closed until the last one is at home
        rounds.ReturnToBase();
        Automation.Set(UpgradeType.AutoGather, true);
        RequireWork();
        yield return ComeHome("Workers called home", workers);
        yield return StayIdle("The tribe goes home", workers);
        Require(rounds.State == RoundManager.RoundState.Returning && fighters[0].Current == SquadOrderRunner.Order.Return, $"{rounds.State}, the last one must be on its way home: " + Describe(Tribe));
        int souls = Souls;
        KillBoss(80, 0);
        yield return RequireSoul(souls);

        rounds.ContinueRound();
        foreach (var unit in Tribe.ToList()) unit.Character.CharacterHealth.Kill();
        yield return Until(() => rounds.State == RoundManager.RoundState.Lost, 20f, "the round goes on without the tribe");
        SquadOrderRunner worker = RunnerOf(CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Worker).transform);
        yield return null;
        RequireWork();
        yield return StayIdle("The round is lost", worker);

        rounds.CloseLostRound();
        yield return Built(RoundManager.RoundState.AtBase, "the lost round was not closed");
        ResourceNode node = PutWood(Generator.CellToWorld(new Vector2Int(2, 2)));
        yield return null;
        RequireWork();
        yield return StayIdle("There is no round", worker);
        Object.Destroy(node.gameObject);
        Require(SwitchedOn == "AutomationPanel AutoGather AutoFight" && Groups == "Worker AnyResource flees, Warrior WithBoss flees, Guard WithBoss flees, Scientist AtTable flees", $"All switches must be on, now it is '{SwitchedOn}', {Groups}");
        yield return ReloadSwitches(RoundManager.RoundState.AtBase);
        Debug.Log($"[RoundPlayCheck] the automation is silent without a round, {Souls} souls");
    }

    // ===== Defeat =====

    private static IEnumerator CheckDefeat()
    {
        var rounds = RoundManager.Instance;
        yield return BuildRound(RoundLayout.MaxLength, CorridorSide.North);

        OpenFog();
        yield return null;
        SaveSlot.Flush(); // the time of the main thread alone, without waiting for an earlier write
        var watch = System.Diagnostics.Stopwatch.StartNew();
        rounds.SaveProgress();
        Debug.Log($"[RoundPlayCheck] the longest round with {FogOfWar.Current.OpenCells} open cells is saved in {watch.Elapsed.TotalMilliseconds:0.0} ms");
        // The death of a directly controlled unit must not break the strategy mode.
        CameraManager.Instance.ToggleMode();
        Require(CharactersCoordinator.Instance.CurrentPlayer != null, "Nobody is under direct control");
        var dead = CharactersCoordinator.Instance.CurrentPlayer.GetComponent<CharacterRoleProfile>();
        dead.Character.CharacterHealth.Kill();
        int stock = Cardboard;
        Require(!DungeonMaster.Current.TryRecycle(dead), "A dying tribesman was recycled");
        yield return Until(() => CameraManager.Instance.IsFreeCameraActive, 20f, "the camera stays with the dead unit");
        yield return Until(() => !dead.isActiveAndEnabled, 20f, "the dead unit stays");
        Require(!DungeonMaster.Current.TryRecycle(dead) && Cardboard == stock, "A dead tribesman was recycled");

        int lost = SaveSlot.Current.UnitsLost + Tribe.Count;
        foreach (var unit in Tribe.ToList()) unit.Character.CharacterHealth.Kill();
        Require(SaveSlot.Current.UnitsLost == lost && SaveSlot.Current.Round.Distance == 0, $"{SaveSlot.Current.UnitsLost} losses instead of {lost}, or the lost round is still in the slot");
        yield return Until(() => rounds.State == RoundManager.RoundState.Lost, 20f, "the round goes on without the tribe");
        rounds.CloseLostRound();
        yield return Built(RoundManager.RoundState.AtBase, "the lost round was not closed");
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, Cardboard);
        Require(DungeonMaster.Current.TryMakeTribesman(CharacterRoleType.Worker) && Tribe.Count == 1, "The first tribesman after a defeat must be free");
        Require(DungeonMaster.Current.TribesmanPrice(CharacterRoleType.Worker) > 0, "Only the first tribesman is free");
    }

    // ===== Helpers =====

    private static ResourceNode PutWood(Vector3 place)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<ResourceNode>("Assets/Prefabs/Resources/ResourceWood.prefab");
        return Object.Instantiate(prefab, place + Vector3.up * prefab.transform.position.y, Quaternion.identity);
    }

    private static string Describe(IEnumerable<CharacterRoleProfile> units) => string.Join("; ", units.Select(unit =>
    {
        var path = unit.Character.FindAbility<CharacterPathfinder3D>();
        return $"{unit.Role} {unit.transform.position} {unit.GetComponent<SquadOrderRunner>().Current}, health {unit.Character.CharacterHealth.CurrentHealth}, " +
               $"cargo {(unit.Gatherer ? unit.Gatherer.Cargo : 0)}, task {(unit.Gatherer && unit.Gatherer.HasActiveTask ? unit.Gatherer.CurrentTask.State + " " + unit.Gatherer.CurrentTask.SlotWorldPosition : "none")}, waypoint {path.NextWaypointIndex}";
    }));
}
