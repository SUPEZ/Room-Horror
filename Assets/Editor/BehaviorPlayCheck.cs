using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameModes;
using GameResources;
using MoreMountains.TopDownEngine;
using UnityEditor;
using UnityEngine;
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using Order = SquadOrderRunner.Order;
using static PlayCheck;

/// <summary>
/// What the tribe does by itself in Play Mode: scientists at tables, groups of «Поведение», healing, running away, the boss, and the sounds of all that.
/// Run it from the menu or with -batchmode -executeMethod BehaviorPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class BehaviorPlayCheck
{
    private const int CheckSlot = 94;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    private const float Thinks = 2.5f; // the automation gives orders once a second
    private const float AtPlace = 0.85f; // the floor may begin 0.4 m from the place, a unit stops 0.45 m from its goal
    private const float Crowded = 1.5f; // when another unit is in the way, so near is near enough

    static BehaviorPlayCheck() => PlayCheck.Resume(nameof(BehaviorPlayCheck), CheckSlot, Check(), 4f);

    /// <summary>A new game whose first blueprint is found and whose first scientists are made. The nodes are learnt, their switches are off.</summary>
    [MenuItem("Tools/Room Horror/Check Behaviour, Tables and Sound (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(BehaviorPlayCheck), CheckSlot, slot =>
    {
        slot.BaseSeed = 12345;
        slot.Blueprints.Add(MachineType.ScholarTable);
        slot.Resources = Price.Types.Select(type => new SaveSlot.StoredResource { Type = type, Amount = 5000 }).ToList();
        slot.Upgrades = new[] { UpgradeType.AutomationPanel, UpgradeType.AutoGather, UpgradeType.AutoFight, UpgradeType.Magnifier }.Select(type => type.ToString()).ToList();
        slot.Squad = Enumerable.Repeat(CharacterRoleType.Scientist, 5).ToList();
    });

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static int Cardboard => CollectedResourcesManager.Instance.GetAmount(DungeonMaster.Currency);
    private static int Scholarship => SaveSlot.Current.Scholarship;
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();
    private static SquadOrderRunner RunnerOf(Component unit) => unit.GetComponent<SquadOrderRunner>();
    private static SquadOrderRunner[] Units(CharacterRoleType role) => Tribe.Where(unit => unit.Role == role).Select(RunnerOf).ToArray();
    private static SquadOrderRunner[] Units(TribeGroup group) => TribeBehavior.UnitsOf(group).Select(RunnerOf).ToArray();
    private static float Flat(Vector3 offset) => Vector3.ProjectOnPlane(offset, Vector3.up).magnitude;
    private static bool IsAtBase(SquadOrderRunner unit) => RoundManager.Instance.IsAtBase(unit.GetComponent<CharacterRoleProfile>());

    private static IEnumerator Check()
    {
        yield return AtBase();
        yield return Wait(1f);
        RequireSilentStart(SoundId.AmbientBase);
        yield return CheckTables();
        yield return CheckGroups();
        yield return CheckHealing();
        yield return BeginRound();
        yield return CheckDiscoveries();
        yield return CheckExplorers();
        yield return CheckSentAway();
        yield return CheckReload();
        yield return CheckIronGroup();
        yield return CheckRunningAway();
        yield return CheckWounded();
        yield return CheckFightSounds();
        yield return CheckBoss();
        yield return CheckReturn();
        CheckOldSlots();
    }

    // ===== Tables =====

    /// <summary>Not one action of the player besides the purchases: the scientists come by themselves.</summary>
    private static IEnumerator CheckTables()
    {
        ScholarTables tables = ScholarTables.Current;
        SquadOrderRunner[] scientists = Units(CharacterRoleType.Scientist);
        yield return Wait(Thinks);
        Require(scientists.Length == 5 && scientists.All(unit => unit.Current == Order.None) && Scholarship == 0, "Without a table five scientists wait and give nothing: " + Describe(scientists));

        var corner = new Vector2Int(3, 3);
        yield return Buy(corner, "BuildPlaced");
        yield return AtTables(1, "at the first table");

        // Scientists who only stand at the table give nothing, not even at its free sides.
        SquadOrderRunner worker = scientists.Single(unit => unit.Current == Order.Work);

        // It comes back to its place and stays there. Twelve frames a second: sliding on, it took itself for pushed away and walked to and fro for ever.
        Vector3 place = ScholarTables.PlaceAt(worker.Table, worker.Side);
        Time.captureDeltaTime = 0.08f / Time.timeScale;
        for (int i = 0; i < 4; i++)
        {
            Put(worker, Vector3.MoveTowards(place, Home, 3f + i * 0.1f));
            yield return Until(() => !worker.IsInPlace, 1f, () => "a scientist does not notice that it is far from its table: " + Describe(scientists));
            yield return Until(() => worker.IsInPlace, 5f, () => "a scientist does not come back to its table: " + Describe(scientists));
            for (float end = Time.time + 1f; Time.time < end;)
            {
                Require(worker.IsInPlace, "A scientist does not stand still at its table: " + Describe(scientists));
                yield return null;
            }
        }
        Time.captureDeltaTime = 0f;

        SquadOrderRunner[] idle = scientists.Where(unit => unit != worker).ToArray();
        for (int i = 0; i < 2; i++) Put(idle[i], ScholarTables.PlaceAt(worker.Table, worker.Side + 1 + i));
        SaveSlot.Current.Scholarship = 39; // the first level costs 40
        float start = Time.unscaledTime;
        yield return RequireRate(1);
        Require(Started(SoundId.UpgradePoint) > start, "A new point of the upgrades is silent");

        // Nothing is bought or closed here: only the clock of the base writes the slot. It is 20 real seconds, too long for a check.
        SaveSlot.Flush();
        Require(Stored().Scholarship < Scholarship, "The slot has the scholarship already, there is nothing to check");
        typeof(RoundManager).GetField("_nextSave", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(RoundManager.Instance, Time.unscaledTime);
        int gained = Scholarship;
        yield return null;
        yield return null;
        Require(RoundManager.Instance.State == RoundManager.RoundState.AtBase && Stored().Scholarship >= gained, $"{gained} scholarship is not in the slot file without a round, it has {Stored().Scholarship}");

        // Nobody pays for a taken place.
        var builder = CameraManager.Instance.GetComponent<BuilderMode>();
        int before = Cardboard;
        builder.Begin(tables.Plan);
        yield return null;
        builder.Cell = corner + Vector2Int.one;
        bool isPlaced = true;
        string sounds = SoundsOf(() => isPlaced = builder.TryPlace());
        builder.Cancel();
        Require(!isPlaced && Cardboard == before && tables.Standing.Count == 1 && sounds == "UiError", $"A table on another one: placed {isPlaced}, {before - Cardboard} cardboard paid, {tables.Standing.Count} tables, heard '{sounds}'");

        yield return Buy(corner + Vector2Int.right * 2, "BuildPlaced");
        yield return AtTables(2, "at two tables");
        yield return Buy(corner + Vector2Int.up * 2, "BuildPlaced");
        yield return Buy(corner + Vector2Int.one * 2, "BuildPlaced TablesMerged");
        Require(tables.Standing.Count == 1 && tables.IsBig(tables.Standing[0]) && tables.Standing[0].Cell == corner && tables.Standing[0].Size == 4, $"Four tables in a square have become {tables.Standing.Count} tables");
        BaseBuilding big = tables.Standing[0];
        yield return AtTables(4, "at the big table");
        yield return RequireRate(4);

        // It is moved as the player does it, those who work follow.
        SquadOrderRunner[] four = scientists.Where(unit => unit.Current == Order.Work).ToArray();
        yield return MoveTable(big, new Vector2Int(20, 3));
        yield return AtTables(4, "at the moved table");
        Require(four.All(unit => unit.Table == big), "Others work at the moved table: " + Describe(scientists));
        yield return MoveTable(big, new Vector2Int(23, 3));
        yield return AtTables(3, "at the table beside the wall");
        Require(scientists.All(unit => !unit.Table || unit.Side != 1) && tables.FreePlaces().Count == 0, "The side at the eastern wall has no place: " + Describe(scientists));
        Debug.Log("[BehaviorPlayCheck] tables work, scholarship " + Scholarship);
    }

    /// <summary>One table for 80 cardboard, half of it is off with five scientists.</summary>
    private static IEnumerator Buy(Vector2Int cell, string expected)
    {
        var builder = CameraManager.Instance.GetComponent<BuilderMode>();
        int before = Cardboard;
        builder.Begin(ScholarTables.Current.Plan);
        yield return null;
        builder.Cell = cell;
        bool isPlaced = false;
        string sounds = SoundsOf(() => isPlaced = builder.TryPlace());
        Require(isPlaced && Cardboard == before - 40, $"A table at {cell}: placed {isPlaced}, {before - Cardboard} cardboard instead of 40");
        Require(sounds == expected, $"A table at {cell} sounds like '{sounds}' instead of '{expected}'");
    }

    private static IEnumerator MoveTable(BaseBuilding table, Vector2Int cell)
    {
        var builder = CameraManager.Instance.GetComponent<BuilderMode>();
        builder.Move(table);
        yield return null;
        builder.Cell = cell;
        BaseGrid.Place place = BaseGrid.Check(cell, table.Size, table);
        Require(builder.TryPlace() && table.Cell == cell, $"The table was not moved to {cell}, the place is {place}");
        yield return Wait(1f); // those who work look after their place twice a second
    }

    /// <summary>So many scientists work, everyone at a place of its own, the others wait.</summary>
    private static IEnumerator AtTables(int count, string where)
    {
        // Explorers have a work of their own.
        SquadOrderRunner[] Idle() => Units(CharacterRoleType.Scientist).Where(unit => unit.Current != Order.Work && TribeBehavior.GroupOf(unit.GetComponent<CharacterRoleProfile>()).Work != TribeWork.Explore).ToArray();
        yield return Until(() => Upgrades.AtTables == count && Idle().All(unit => unit.Current == Order.None), 15f, () => $"{Upgrades.AtTables} scientists instead of {count} work {where}: " + Describe(Units(CharacterRoleType.Scientist)));
        SquadOrderRunner[] scientists = Units(CharacterRoleType.Scientist);
        SquadOrderRunner[] busy = scientists.Where(unit => unit.Current == Order.Work).ToArray();
        Require(busy.Length == count && busy.All(unit => unit.IsInPlace && Flat(unit.transform.position - ScholarTables.PlaceAt(unit.Table, unit.Side)) < AtPlace)
            && busy.Select(unit => (unit.Table, ScholarTables.Current.IsBig(unit.Table) ? unit.Side : 0)).Distinct().Count() == count, $"Everybody {where} must stand at an own side of it: " + Describe(scientists));
    }

    /// <summary>One scholarship in 6 seconds for everybody who works. The tables count once a second, so it begins and ends between two counts.</summary>
    private static IEnumerator RequireRate(int working)
    {
        int last = Scholarship;
        yield return Until(() => Scholarship > last, 7.5f, () => "the tables give nothing: " + Describe(Units(CharacterRoleType.Scientist)));
        last = Scholarship;
        float start = Time.time;
        yield return Wait(6.5f);
        float counts = Mathf.Floor(Time.time - start); // 6, more after a slow frame
        Require(Mathf.Abs(Scholarship - last - working * counts / 6f) < 1f, $"{working} scientists at tables have given {Scholarship - last} scholarship in {counts} seconds: " + Describe(Units(CharacterRoleType.Scientist)));
    }

    // ===== Groups =====

    private static IEnumerator CheckGroups()
    {
        foreach (var (role, work, flees) in new[]
        {
            (CharacterRoleType.Worker, TribeWork.AnyResource, false), (CharacterRoleType.Warrior, TribeWork.ExceptBoss, true), (CharacterRoleType.Guard, TribeWork.ExceptBoss, true),
            (CharacterRoleType.Scientist, TribeWork.AtTable, false), (CharacterRoleType.Scout, TribeWork.OfRole, false), (CharacterRoleType.Medic, TribeWork.OfRole, false)
        })
        {
            TribeGroup only = TribeBehavior.GroupsOf(role).Single();
            Require(only.Work == work && only.Flees == flees, $"{role} begins with {only.Work}, runs away: {only.Flees}");
        }

        TribeGroup first = TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0];
        TribeBehavior.Add(CharacterRoleType.Scientist);
        TribeGroup second = TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[1];
        void RequireSizes(int inFirst, int inSecond) => Require(TribeBehavior.UnitsOf(first).Count == inFirst && TribeBehavior.UnitsOf(second).Count == inSecond,
            $"The groups have {TribeBehavior.UnitsOf(first).Count} and {TribeBehavior.UnitsOf(second).Count} scientists instead of {inFirst} and {inSecond}");
        Require(second.Work == TribeWork.AtTable && !second.Flees, $"A new group begins with {second.Work}, runs away: {second.Flees}");
        RequireSizes(5, 0);
        Require(!TribeBehavior.TryGiveBack(second) && TribeBehavior.TryTake(second) && TribeBehavior.TryTake(second), "Two scientists of five must go to the new group, an empty one gives nobody back");
        RequireSizes(3, 2);

        // Those who wait leave the table at once and give nothing, their places are taken by the others.
        yield return AtTables(3, "after the exchange");
        SquadOrderRunner[] waiting = Units(second);
        TribeBehavior.SetWork(second, TribeWork.Wait);
        Require(waiting.All(unit => unit.Current == Order.None), "«Wait» must end the work at once: " + Describe(waiting));
        yield return AtTables(3, "without those who wait");
        yield return RequireRate(3);
        Require(waiting.All(unit => unit.Current == Order.None), "Those who wait have got some work: " + Describe(waiting));

        // The order of the player is stronger than any choice.
        Put(waiting[0], Generator.CellToWorld(new Vector2Int(3, 0)));
        Require(waiting[0].TryMove(Generator.CellToWorld(new Vector2Int(3, 3))), "A scientist has refused to go");
        TribeBehavior.SetWork(second, TribeWork.Explore);
        Require(waiting[0].Current == Order.Move && !waiting[0].IsAutomatic, "The choice has cancelled the order of the player: " + Describe(waiting));
        yield return Until(() => waiting[0].Current != Order.Move, 10f, () => "the scientist does not arrive: " + Describe(waiting));
        Require(Flat(waiting[0].transform.position - Generator.CellToWorld(new Vector2Int(3, 3))) < 1.5f, "The order of the player was broken: " + Describe(waiting));
        yield return Wait(Thinks);
        Require(waiting.All(unit => unit.Current == Order.None && IsAtBase(unit)), "There is nothing to explore without a round: " + Describe(waiting));

        Require(TribeBehavior.TryGiveBack(second), "Nobody goes back to the first group");
        RequireSizes(4, 1);
        TribeBehavior.Remove(first);
        TribeBehavior.Remove(second);
        Require(TribeBehavior.GroupsOf(CharacterRoleType.Scientist).Single() == first && TribeBehavior.UnitsOf(first).Count == 5, "The second group gives its scientists to the first one, the first one stays");
        CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scientist);
        Require(TribeBehavior.UnitsOf(first).Count == 6, "A new scientist must come to the first group");
        Debug.Log("[BehaviorPlayCheck] groups work");
    }

    // ===== Healing =====

    private static IEnumerator CheckHealing()
    {
        Health wounded = CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Worker).GetComponent<Health>();
        yield return Wait(0.5f);
        wounded.SetHealth(50f);
        float start = Time.time;
        yield return Wait(6f);
        float healed = wounded.CurrentHealth - 50f, lasted = Time.time - start;
        Require(Mathf.Abs(healed - lasted) <= 1f, $"A wounded tribesman at the base has got {healed} health in {lasted:0.0} seconds");
        Debug.Log("[BehaviorPlayCheck] the base heals");
    }

    // ===== Round =====

    private static Vector3 OnPath(int cell) => Generator.CellToWorld(Generator.Layout.Path[cell]);

    /// <summary>A free place at the base, the dungeon master sits in the middle.</summary>
    private static Vector3 Home => Generator.CellToWorld(new Vector2Int(2, 0));

    /// <summary>Living enemies except the boss, those asleep in the fog too.</summary>
    private static List<Health> Guards => RoundManager.Instance.Enemies.Where(enemy => enemy != RoundManager.Instance.Boss).ToList();

    private static TribeGroup Second(CharacterRoleType role) => TribeBehavior.GroupsOf(role)[1];

    private static IEnumerator BeginRound()
    {
        TribeBehavior.Add(CharacterRoleType.Scientist);
        TribeBehavior.SetWork(Second(CharacterRoleType.Scientist), TribeWork.Explore);

        // The next round of 20 cells gets the first plan that fits: the game takes its seed from the same chance. A straight beginning, two guards or more, a room that nobody opens on the way, a boss far away.
        RectInt cells = Generator.BaseCells;
        int chance = Enumerable.Range(0, 5000).First(i =>
        {
            UnityEngine.Random.InitState(i);
            var layout = RoundLayout.Generate(UnityEngine.Random.Range(int.MinValue, int.MaxValue), cells, cells.min + cells.size / 2 + Vector2Int.right * (cells.width / 2), Vector2Int.right, RoundLayout.MinLength, RoundPerks.Blueprint);
            RoundLayout.Room lair = layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Boss);
            return layout.Path.Take(6).All(cell => cell.y == layout.Path[0].y) && layout.Path.Take(8).All(cell => (cell - lair.Center).sqrMagnitude > 49) && lair.Depth >= 20
                && layout.Rooms.Count(room => room.IsGuarded) >= 2 && layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Resources && room.Depth >= 9);
        });
        UnityEngine.Random.InitState(chance);

        float start = Time.unscaledTime;
        Require(RoundManager.Instance.StartRound(RoundLayout.MinLength, CorridorSide.East), "The round was not started");
        Require(Equals(Field(Player, "_background"), SoundId.RoundBuilding), $"The round is being built with {Field(Player, "_background")} behind it");
        yield return Built(RoundManager.RoundState.Running, "the round was not built");
        Require(Started(SoundId.BaseDoorOpen) > start && Equals(Field(Player, "_background"), SoundId.AmbientDungeon), $"The door of the base is silent or {Field(Player, "_background")} is behind the round");
        Require(Started(SoundId.EnemyWake) < start && RoundManager.Instance.Enemies.All(enemy => !enemy.gameObject.activeSelf), "Enemies asleep in the fog must be silent");
        StopEnemies();
    }

    /// <summary>Enemies are targets here, only one of them hits back in one step.</summary>
    private static void StopEnemies()
    {
        foreach (Health enemy in RoundManager.Instance.Enemies) RunnerOf(enemy).enabled = false;
    }

    /// <summary>Puts a tribesman to a place that is its post from now on. It does not fight by itself farther than 16 m from its post, and the old one stays where its last order has ended.</summary>
    private static void Station(SquadOrderRunner unit, Vector3 place)
    {
        Put(unit, place);
        Require(unit.TryMove(place), $"{unit.name} has refused to go to {place}");
        unit.CancelOrder();
    }

    /// <summary>Puts an enemy to a place and wakes it up.</summary>
    private static void Post(Health enemy, Vector3 place)
    {
        enemy.gameObject.SetActive(true);
        Put(enemy, place);
        enemy.ResetHealthToMaxHealth();
    }

    /// <summary>So much scholarship is left to the next level.</summary>
    private static void LeaveToLevel(int left)
    {
        var (_, gained, needed) = Upgrades.Current.Progress;
        SaveSlot.Current.Scholarship += needed - gained - left;
    }

    private static int Studied(Action action)
    {
        int before = Scholarship;
        action();
        return Scholarship - before;
    }

    private static void CloseMessages()
    {
        for (var messages = Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include); messages.IsOpen;) messages.Answer(false);
    }

    /// <summary>Only those who explore study what the tribe opens and finds: six of ten, there is no limit of five any more.</summary>
    private static IEnumerator CheckDiscoveries()
    {
        FogOfWar fog = FogOfWar.Current;
        TribeGroup explorers = Second(CharacterRoleType.Scientist);
        for (int i = 0; i < 4; i++) CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scientist);
        for (int i = 0; i < 6; i++) Require(TribeBehavior.TryTake(explorers), "A scientist has not come to the explorers");
        yield return Until(() => Upgrades.Explorers == 6 && Upgrades.AtTables == 3, 10f, () => $"{Upgrades.Explorers} scientists explore, {Upgrades.AtTables} work at the table: " + Describe(Units(CharacterRoleType.Scientist)));

        // Right after the tables have counted: they give nothing for the next second.
        int last = Scholarship;
        yield return Until(() =>
        {
            bool haveCounted = Scholarship > last;
            last = Scholarship;
            return haveCounted && Upgrades.Explorers == 6; // one of them may be stuck for a moment
        }, 20f, () => "the tables give nothing in a round, or not all six explore: " + Describe(Units(explorers)));
        LeaveToLevel(0);
        last = Scholarship;
        int rooms = SaveSlot.Current.RoomsExplored;
        float start = Time.unscaledTime;
        fog.Look(Generator.Layout.Rooms.Last(room => room.Kind == RoundLayout.RoomKind.Resources && !fog.IsOpen(room.Center)).Center, 0);
        yield return null;
        yield return null;
        rooms = SaveSlot.Current.RoomsExplored - rooms;
        Require(rooms > 0 && Scholarship == last + rooms * 5 * 6, $"{rooms} rooms have given {Scholarship - last} scholarship to six explorers");
        Require(Started(SoundId.RoomOpened) >= start, "An opened room is silent");

        // The find gives a new level and a message: both are silent, the find itself is heard.
        LeaveToLevel(10);
        RoundFind find = Object.FindObjectsByType<RoundFind>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single(each => each.Type == RoundFind.Kind.Blueprint);
        int studied = 0, level = Upgrades.Current.Progress.level;
        string sounds = SoundsOf(() => studied = Studied(() => find.TryTake()));
        Require(studied == 60 && Upgrades.Current.Progress.level > level && sounds == "FindTaken", $"The find has given {studied} scholarship to six explorers and sounds like '{sounds}'");
        CloseMessages();

        CheckMagnifier();
        for (int i = 0; i < 4; i++)
        {
            SquadOrderRunner returned = Units(explorers)[0];
            TribeBehavior.TryGiveBack(explorers);
            Put(returned, Home + Vector3.forward * (i - 2)); // without a free table it would wait in the corridor
        }
        TribeBehavior.SetWork(explorers, TribeWork.Wait);
        yield return AtTables(3, "after the discoveries");
        Require(Studied(() => Upgrades.Current.StudyRooms(1)) == 0, "Nobody explores, but the room gives scholarship: " + Describe(Units(CharacterRoleType.Scientist)));
        Debug.Log("[BehaviorPlayCheck] discoveries work");
    }

    /// <summary>One look of ten finds something, only what lies so deep in the round.</summary>
    private static void CheckMagnifier()
    {
        int[] InStock() => Price.Types.Select(CollectedResourcesManager.Instance.GetAmount).ToArray();
        UnityEngine.Random.State chance = UnityEngine.Random.state;
        UnityEngine.Random.InitState(1);
        foreach (var (place, isDeep) in new[] { (OnPath(0), false), (Generator.CellToWorld(Generator.Layout.Rooms.First(room => room.Kind == RoundLayout.RoomKind.Boss).Center), true) })
        {
            int cardboard = 0, iron = 0;
            for (int i = 0; i < 1000; i++)
            {
                int[] before = InStock();
                Upgrades.Current.Search(place);
                string found = string.Join(" ", InStock().Select((amount, type) => amount - before[type]));
                Require(found == "0 0 0" || found == "10 0 0" || (isDeep && found == "0 5 0"), $"The magnifier has found '{found}', deep in the round: {isDeep}");
                if (found == "10 0 0") cardboard++;
                if (found == "0 5 0") iron++;
            }
            Require(cardboard + iron >= 70 && cardboard + iron <= 130 && cardboard > 0 && iron > 0 == isDeep, $"1000 looks have found cardboard {cardboard} times and iron {iron} times, deep in the round: {isDeep}");
        }
        UnityEngine.Random.state = chance;
    }

    /// <summary>From wall to wall in the open part of the round, away from an enemy. A wounded worker stays in the corridor: only the base heals.</summary>
    private static IEnumerator CheckExplorers()
    {
        FogOfWar fog = FogOfWar.Current;
        TribeGroup group = Second(CharacterRoleType.Scientist);
        SquadOrderRunner[] explorers = Units(group);
        fog.Look(Generator.Layout.Path[0], 8);
        Post(Guards[0], OnPath(7));
        Health wounded = Units(CharacterRoleType.Worker)[0].GetComponent<Health>();
        Put(wounded, OnPath(0) + Vector3.back * 0.5f);
        wounded.SetHealth(50f);
        for (int i = 0; i < explorers.Length; i++) Put(explorers[i], OnPath(1 + i));
        TribeBehavior.SetWork(group, TribeWork.Explore);

        var walls = explorers.ToDictionary(unit => unit, _ => new List<Vector3>());
        var goals = new Dictionary<SquadOrderRunner, Vector3>();
        var since = new Dictionary<SquadOrderRunner, float>();
        var looked = new HashSet<SquadOrderRunner>();
        var close = new HashSet<SquadOrderRunner>();
        for (float end = Time.time + 25f; Time.time < end;)
        {
            foreach (SquadOrderRunner unit in explorers)
            {
                Vector3 place = unit.transform.position, goal = (Vector3)Field(unit, "_destination"); // the unit slides past it, its own place is not exact
                Require(!unit.Target, "An explorer goes to an enemy: " + Describe(explorers));
                if (unit.Current == Order.Inspect && (!goals.TryGetValue(unit, out Vector3 before) || before != goal))
                {
                    goals[unit] = goal;
                    Require(fog.IsOpen(goal), $"An explorer goes into the fog, to {goal:F1}: " + Describe(explorers)); // at once: it opens the fog on its way
                }
                if (unit.Current != Order.Inspect || !unit.IsInPlace) since.Remove(unit); // on its way, or pushed away by the other one: then it comes back and begins again
                else if (!since.ContainsKey(unit)) since.Add(unit, Time.time);
                if (!unit.HasLooked)
                {
                    looked.Remove(unit);
                    continue;
                }
                if (!looked.Add(unit)) continue; // it waits for the next wall

                float lasted = Time.time - since[unit], wall = fog.OpenWalls().Min(each => Flat(each - place));
                float enemy = RoundManager.Instance.Enemies.Where(each => each.gameObject.activeInHierarchy).Min(each => Flat(each.transform.position - place));
                Require(lasted > 2.9f && lasted < 4f, $"An explorer has looked at a wall for {lasted:0.0} s instead of 3: " + Describe(explorers));
                Require(wall < Crowded && enemy > 8f - Crowded, $"An explorer looks {wall:0.0} m away from a wall and {enemy:0.0} m away from an enemy: " + Describe(explorers));
                // Nothing is asked of one that was stopped on its way: it may stand nearer to the opposite wall than to its own.
                Require(!close.Contains(unit) || Flat(walls[unit].Last() - goal) > 0.9f, $"An explorer goes from the wall {walls[unit].LastOrDefault():F1} to {goal:F1}, it is the same place: " + Describe(explorers));
                walls[unit].Add(goal);
                if (Flat(place - goal) < 0.7f) close.Add(unit);
                else close.Remove(unit);
            }
            yield return null;
        }
        Require(walls.Values.All(places => places.Count >= 3), $"The explorers have seen {string.Join(" and ", walls.Values.Select(places => places.Count))} walls in 25 s: " + Describe(explorers));
        Require(wounded.CurrentHealth == 50f, $"A wounded worker in the dungeon has {wounded.CurrentHealth} health instead of 50");
        Debug.Log($"[BehaviorPlayCheck] explorers have seen {walls.Values.Sum(places => places.Count)} walls");
    }

    /// <summary>A scientist without a free table belongs to the player: it stays where it was sent, until there is a place for it.</summary>
    private static IEnumerator CheckSentAway()
    {
        SquadOrderRunner sent = Units(TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0]).First(unit => unit.Current == Order.None);
        SquadOrderRunner[] only = { sent };
        Vector3 place = OnPath(2);
        Require(ScholarTables.Current.FreePlaces().Count == 0 && sent.TryMove(place), "All tables must be taken and the scientist must go: " + Describe(only));
        yield return Until(() => sent.Current != Order.Move, 15f, () => "the scientist does not arrive: " + Describe(only));
        for (float end = Time.time + 3f; Time.time < end;)
        {
            Require(sent.Current == Order.None && Flat(sent.transform.position - place) < 1.5f && !IsAtBase(sent), $"The scientist has left {place}, where the player has sent it: " + Describe(only));
            yield return null;
        }

        yield return Buy(new Vector2Int(1, 22), "BuildPlaced"); // a small one, the big one stays
        yield return Until(() => sent.Current == Order.Work && sent.IsInPlace, 15f, () => "the scientist does not come to the new table: " + Describe(only));
        Debug.Log("[BehaviorPlayCheck] a scientist without a table stays where it was sent");
    }

    // ===== Save slot =====

    private static string Groups() => string.Join(", ", SaveSlot.Current.Groups.Select(group => $"{group.Role} {group.Work} {group.Flees}")) + "; "
        + string.Join(" ", Tribe.Select(unit => $"{unit.Role} {TribeBehavior.NumberOf(unit)}"));

    private static string Tables() => string.Join(", ", ScholarTables.Current.Standing.Select(table => $"{table.Cell} big {ScholarTables.Current.IsBig(table)}"));

    /// <summary>The game is closed in the middle of the round, the tables and the groups come back without a sound.</summary>
    private static IEnumerator CheckReload()
    {
        CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Worker);
        foreach (CharacterRoleType role in new[] { CharacterRoleType.Warrior, CharacterRoleType.Warrior }) CharacterSpawner.Instance.SpawnCharacter(role);
        TribeBehavior.Add(CharacterRoleType.Worker);
        TribeBehavior.SetWork(Second(CharacterRoleType.Worker), TribeWork.Iron);
        TribeBehavior.SetFlees(Second(CharacterRoleType.Worker), true);
        Require(TribeBehavior.TryTake(Second(CharacterRoleType.Worker)), "A worker has not come to its new group");
        yield return AtTables(4, "at both tables");

        string groups = Groups(), tables = Tables();
        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        Require(RoundManager.Instance.SwitchSlot(CheckSlot), "The slot was not written");
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        yield return null;
        yield return null;
        yield return Built(RoundManager.RoundState.Running, "the stored round was not built");
        RequireSilentStart(SoundId.AmbientDungeon);
        StopEnemies();
        Require(Groups() == groups, $"The groups were '{groups}', after loading '{Groups()}'");
        Require(Tables() == tables && tables.Contains("True") && tables.Contains("False"), $"The tables were '{tables}', after loading '{Tables()}'");
        yield return AtTables(4, "after loading");
        Debug.Log("[BehaviorPlayCheck] the slot is restored: " + groups);
    }

    /// <summary>Files of older versions. The last step: the opened slot is not the one of the scene any more.</summary>
    private static void CheckOldSlots()
    {
        TribeGroup FirstOf(CharacterRoleType role) => TribeBehavior.GroupsOf(role).Single();
        void Open(string file)
        {
            SaveSlot.Flush();
            File.WriteAllText(SlotFile, file);
            SaveSlot.Open(CheckSlot, false);
        }

        // On the first day of the groups 7 was given to all scientists. 10 is the choice of the player.
        Open("{\"Groups\":[{\"Role\":4,\"Work\":7,\"Flees\":false}]}");
        Require(FirstOf(CharacterRoleType.Scientist).Work == TribeWork.AtTable, $"7 of an old slot is {FirstOf(CharacterRoleType.Scientist).Work}");
        Open("{\"Groups\":[{\"Role\":4,\"Work\":99},{\"Role\":3,\"Work\":99,\"Flees\":true}]}");
        Require(FirstOf(CharacterRoleType.Scientist).Work == TribeWork.AtTable && FirstOf(CharacterRoleType.Worker).Work == TribeWork.AnyResource && FirstOf(CharacterRoleType.Worker).Flees, "A work of a newer version must become the first choice of its role");
        Open("{\"Groups\":[{\"Role\":4,\"Work\":10,\"Flees\":false}]}");
        Require(FirstOf(CharacterRoleType.Scientist).Work == TribeWork.Wait, $"The choice of the player is read as {FirstOf(CharacterRoleType.Scientist).Work}");

        Open("{\"WorkersRetreat\":true,\"Automation\":[\"AutoGather\",\"AutoFight\",\"AutoBoss\"]}");
        Require(FirstOf(CharacterRoleType.Worker).Flees && FirstOf(CharacterRoleType.Warrior).Work == TribeWork.WithBoss && FirstOf(CharacterRoleType.Guard).Work == TribeWork.WithBoss
            && FirstOf(CharacterRoleType.Scientist).Work == TribeWork.AtTable && SaveSlot.Current.Tables.Count == 0, "The switches of a slot without groups have not come to the groups");
        Open("{\"Automation\":[\"AutoGather\",\"AutoFight\"]}");
        Require(!FirstOf(CharacterRoleType.Worker).Flees && FirstOf(CharacterRoleType.Warrior).Work == TribeWork.ExceptBoss, "A slot without groups has switches that were off");
    }

    // ===== Workers =====

    private static ResourceNode PutNode(string prefab, Vector3 place)
    {
        var node = AssetDatabase.LoadAssetAtPath<ResourceNode>($"Assets/Prefabs/Resources/{prefab}.prefab");
        return Object.Instantiate(node, place + Vector3.up * node.transform.position.y, Quaternion.identity);
    }

    /// <summary>One worker of two takes only iron, though cardboard is nearer.</summary>
    private static IEnumerator CheckIronGroup()
    {
        TribeBehavior.SetFlees(Second(CharacterRoleType.Worker), false);
        SquadOrderRunner any = Units(TribeBehavior.GroupsOf(CharacterRoleType.Worker)[0]).Single(), iron = Units(Second(CharacterRoleType.Worker)).Single();
        CharacterGatherer anyCargo = any.GetComponent<CharacterGatherer>(), ironCargo = iron.GetComponent<CharacterGatherer>();
        Put(any, Home);
        Put(iron, Home + Vector3.back * 2f);
        ResourceNode wood = PutNode("ResourceWood", Generator.CellToWorld(new Vector2Int(3, 3))), metal = PutNode("ResourceMetal", Generator.CellToWorld(new Vector2Int(-3, -3)));
        metal.TryGather(metal.CurrentAmount - 10, out _);
        yield return null;
        int stock = CollectedResourcesManager.Instance.GetAmount(ResourceType.Metal);
        float start = Time.unscaledTime;
        Automation.Set(UpgradeType.AutoGather, true);
        yield return Until(() => anyCargo.HasTaskFor(wood) && ironCargo.HasTaskFor(metal), Thinks, () => "one worker must go to cardboard, the other to iron: " + Describe(Units(CharacterRoleType.Worker)));
        yield return Until(() =>
        {
            Require(!ironCargo.HasTaskFor(wood), "The worker of the iron group goes to cardboard");
            return CollectedResourcesManager.Instance.GetAmount(ResourceType.Metal) == stock + 10;
        }, 30f, () => "the iron has not come home: " + Describe(Units(CharacterRoleType.Worker)));
        Require(Started(SoundId.GatherCycle) > start && Started(SoundId.CargoDelivered) > start, "Gathering or the delivered cargo is silent");

        // No iron is left: home, though there is cardboard.
        Put(iron, OnPath(1));
        yield return Until(() => iron.Current == Order.None && IsAtBase(iron), 15f, () => "without iron the worker is not at home: " + Describe(new[] { iron }));
        yield return Wait(Thinks);
        Require(iron.Current == Order.None && wood.CanBeGathered, "The worker of the iron group has found some work: " + Describe(new[] { iron }));
        Automation.Set(UpgradeType.AutoGather, false);
        Object.Destroy(wood.gameObject);
        Debug.Log("[BehaviorPlayCheck] the iron group gathers iron only");
    }

    // ===== Running away =====

    /// <summary>All switches of the automation are off. A free worker, one with the order of the player to gather and a scientist meet an enemy.</summary>
    private static IEnumerator CheckRunningAway()
    {
        TribeGroup waiting = Second(CharacterRoleType.Scientist);
        TribeBehavior.SetWork(waiting, TribeWork.Wait);
        TribeGroup[] groups = TribeBehavior.GroupsOf(CharacterRoleType.Worker).Append(waiting).ToArray();
        SquadOrderRunner[] units = Units(CharacterRoleType.Worker).Append(Units(waiting)[0]).ToArray();
        Health enemy = Guards[0];
        ResourceNode wood = PutNode("ResourceWood", OnPath(5));
        void Meet()
        {
            for (int i = 0; i < units.Length; i++)
            {
                Station(units[i], OnPath(2) + new Vector3(i - 1.5f, 0f, i % 2 - 0.5f));
                units[i].GetComponent<Health>().ResetHealthToMaxHealth();
            }
            Require(units[1].TryGather(wood), "A worker has refused to gather");
            Post(enemy, OnPath(4));
        }
        IEnumerator Fight(string why) => Until(() => units.All(unit => unit.Target == enemy), 3f, () => $"{why}, but somebody does not fight: " + Describe(units));

        foreach (TribeGroup group in groups) TribeBehavior.SetFlees(group, true);
        Meet();
        yield return Until(() =>
        {
            Require(units.All(unit => !unit.Target), "Somebody fights instead of running away: " + Describe(units));
            return units.All(unit => unit.Current == Order.Return);
        }, 2f, () => "somebody does not run away: " + Describe(units));
        yield return Until(() => units.All(unit => unit.Current == Order.None && IsAtBase(unit)), 20f, () => "those who have run away are not at home: " + Describe(units));
        yield return Wait(Thinks);
        Require(units.All(unit => unit.Current == Order.None && IsAtBase(unit)), "They have left the base again: " + Describe(units));

        // At home there is nowhere to run. A real blow is heard.
        Vector3 south = Generator.CellToWorld(new Vector2Int(0, -3)); // out of sight of those at the tables
        for (int i = 0; i < units.Length; i++) Station(units[i], south + Vector3.right * (i - 1));
        float start = Time.unscaledTime;
        Post(enemy, south + Vector3.back * 3f);
        yield return Fight("The enemy is at the base");
        yield return Until(() => enemy.CurrentHealth < enemy.MaximumHealth, 5f, () => "nobody hits the enemy at the base: " + Describe(units));
        Require(Started(SoundId.EnemyHurt) > start, "A blow of the tribe is silent");

        foreach (TribeGroup group in groups) TribeBehavior.SetFlees(group, false);
        Meet();
        yield return Fight("Nobody is told to run away");
        start = Time.unscaledTime;
        RunnerOf(enemy).enabled = true;
        yield return Until(() =>
        {
            enemy.ResetHealthToMaxHealth();
            return units.Any(unit => unit.GetComponent<Health>().CurrentHealth < 100f);
        }, 8f, () => "the enemy does not hit back: " + Describe(units));
        Require(Started(SoundId.TribeHurt) > start, "A blow of the enemy is silent");
        RunnerOf(enemy).enabled = false;
        Object.Destroy(wood.gameObject);
        for (int i = 0; i < units.Length; i++)
        {
            units[i].CancelOrder();
            Put(units[i], Home + Vector3.forward * (i - 1));
            units[i].GetComponent<Health>().ResetHealthToMaxHealth();
        }
        yield return Wait(2f); // a blow cut off by switching the enemy off would go on when it is switched on again
        enemy.gameObject.SetActive(false);
        Debug.Log("[BehaviorPlayCheck] they run away or fight, as they are told");
    }

    /// <summary>A warrior without the automation leaves with less than a third of its health and comes back whole.</summary>
    private static IEnumerator CheckWounded()
    {
        SquadOrderRunner warrior = Units(CharacterRoleType.Warrior)[0];
        var health = warrior.GetComponent<Health>();
        Health enemy = Guards[0];
        SquadOrderRunner[] only = { warrior };
        IEnumerator Leave() => Until(() => warrior.Current == Order.Return, Thinks, () => "the wounded warrior does not leave: " + Describe(only));
        IEnumerator ComeHome() => Until(() => warrior.Current == Order.None && IsAtBase(warrior), 20f, () => "the wounded warrior is not at home: " + Describe(only));

        Vector3 post = OnPath(3);
        Put(warrior, OnPath(1));
        Require(warrior.TryMove(post), "A warrior has refused to go");
        yield return Until(() => warrior.Current == Order.None, 10f, () => "the warrior does not come to its post: " + Describe(only));
        health.SetHealth(34f);
        yield return Wait(Thinks);
        Require(warrior.Current == Order.None && Flat(warrior.transform.position - post) < 1.5f, "A third of the health is enough to stay: " + Describe(only));
        health.SetHealth(33f);
        yield return Leave();
        yield return ComeHome();
        yield return Until(() => health.CurrentHealth > 34f, 3f, () => "the base does not heal the warrior: " + Describe(only));
        health.SetHealth(97f);
        yield return Until(() =>
        {
            Require(health.CurrentHealth >= 100f || IsAtBase(warrior), "The warrior leaves the base before it is whole: " + Describe(only));
            return health.CurrentHealth >= 100f && warrior.Current == Order.None && Flat(warrior.transform.position - post) < 1.5f;
        }, 20f, () => $"the warrior does not come back to its post {post}: " + Describe(only));

        // An order of the player is carried out to the end.
        Post(enemy, OnPath(5));
        Require(warrior.TryAttack(enemy), "A warrior has refused to attack");
        health.SetHealth(20f);
        for (float end = Time.time + Thinks; Time.time < end;)
        {
            enemy.ResetHealthToMaxHealth();
            Require(warrior.IsSentTo(enemy), "The wounded warrior has left the enemy of the player: " + Describe(only));
            yield return null;
        }

        // It leaves a fight it has started itself. A new order makes it forget the post.
        IEnumerator StartFight() => Until(() =>
        {
            enemy.ResetHealthToMaxHealth();
            return warrior.Target == enemy && !warrior.IsSentTo(enemy);
        }, 3f, () => "the warrior does not start a fight: " + Describe(only));
        health.ResetHealthToMaxHealth();
        yield return null; // it is whole for the runner too
        warrior.CancelOrder();
        yield return StartFight();
        health.SetHealth(20f);
        yield return Leave();
        enemy.gameObject.SetActive(false); // it would follow the warrior to the base, and the tribe there would kill it
        yield return ComeHome();
        Require(warrior.TryMove(Home), "A warrior has refused to go");
        yield return Until(() => warrior.Current == Order.None, 10f, () => "the warrior does not arrive: " + Describe(only));
        health.ResetHealthToMaxHealth();
        yield return Wait(Thinks);
        Require(warrior.Current == Order.None && IsAtBase(warrior), "After a new order the warrior goes back to the old post: " + Describe(only));

        // Without the checkbox it fights to the end.
        TribeGroup group = TribeBehavior.GroupsOf(CharacterRoleType.Warrior)[0];
        TribeBehavior.SetFlees(group, false);
        Station(warrior, OnPath(3));
        Post(enemy, OnPath(5));
        yield return StartFight();
        health.SetHealth(5f);
        for (float end = Time.time + Thinks; Time.time < end;)
        {
            enemy.ResetHealthToMaxHealth();
            Require(warrior.Target == enemy && health.CurrentHealth == 5f, "The warrior must fight to the end: " + Describe(only));
            yield return null;
        }
        TribeBehavior.SetFlees(group, true);
        enemy.gameObject.SetActive(false);
        warrior.CancelOrder();
        Put(warrior, Home);
        health.ResetHealthToMaxHealth();
        Debug.Log("[BehaviorPlayCheck] the wounded leave and come back");
    }

    // ===== Fights that are heard, the boss, the end of the round =====

    private static void Hit(Health unit, float damage) => unit.Damage(damage, null, 0f, 0f, Vector3.zero);

    /// <summary>The volume of the last blow.</summary>
    private static float LastVolume(SoundId id)
    {
        object track = TrackOf(id);
        var voices = (AudioSource[])Field(track, "Voices");
        return voices[((int)Field(track, "Oldest") + voices.Length - 1) % voices.Length].volume;
    }

    private static IEnumerator CheckFightSounds()
    {
        Health enemy = Guards[0];
        Post(enemy, OnPath(4));
        Vector3 place = enemy.transform.position, focus = CameraManager.Instance.Target.position;
        float full = ((SoundTable.Row)Field(TrackOf(SoundId.EnemyHurt), "Row")).Volume;
        foreach (var (distance, share) in new[] { (5f, 1f), (26.5f, 0.5f), (46f, 0f) }) // full up to 8 m, silent from 45 m
        {
            yield return Wait(1f); // two blows at once are heard as one
            Put(enemy, focus + Vector3.right * distance);
            string sounds = SoundsOf(() => Hit(enemy, 1f));
            Put(enemy, place); // before it falls: there is no floor
            Require(sounds == (share > 0f ? "EnemyHurt" : "") && (share == 0f || Mathf.Abs(LastVolume(SoundId.EnemyHurt) - full * share) < 0.01f), $"A blow {distance} m away sounds like '{sounds}', volume {LastVolume(SoundId.EnemyHurt)} of {full}");
        }

        // The deadly blow is heard as the death.
        foreach (Health dying in Guards)
        {
            yield return Wait(1f);
            dying.gameObject.SetActive(true);
            place = dying.transform.position;
            Put(dying, focus);
            string sounds = SoundsOf(() => Hit(dying, 1000f));
            Require(dying.CurrentHealth <= 0f && sounds == "EnemyDeath", $"The death of an enemy sounds like '{sounds}'");
            Put(dying, place);
        }
        string death = SoundsOf(() => Hit(Units(CharacterRoleType.Worker)[0].GetComponent<Health>(), 1000f));
        Require(death == "TribeDeath", $"The death of a worker sounds like '{death}'");
        Debug.Log("[BehaviorPlayCheck] fights are heard");
    }

    private static IEnumerator CheckBoss()
    {
        var rounds = RoundManager.Instance;
        Health boss = rounds.Boss;
        TribeBehavior.Add(CharacterRoleType.Warrior);
        TribeGroup hunters = Second(CharacterRoleType.Warrior);
        Require(TribeBehavior.TryTake(hunters), "A warrior has not come to its new group");
        SquadOrderRunner hunter = Units(hunters).Single(), careful = Units(TribeBehavior.GroupsOf(CharacterRoleType.Warrior)[0]).Single();
        TribeBehavior.SetWork(hunters, TribeWork.WithBoss);
        Require(hunters.Work == TribeWork.ExceptBoss, "The fight with the boss was chosen before it is learnt");
        SaveSlot.Current.Scholarship = 5000;
        bool isLearnt = false;
        string sounds = SoundsOf(() => isLearnt = Upgrades.Current.TryLearn(Upgrades.Current.Tree.Nodes.First(node => node.Type == UpgradeType.AutoBoss)));
        Require(isLearnt && sounds == "UpgradeLearnt", $"The fight with the boss is learnt: {isLearnt}, it sounds like '{sounds}'");
        TribeBehavior.SetWork(hunters, TribeWork.WithBoss);

        Put(hunter, Home);
        Put(careful, Home + Vector3.forward);
        Require(!boss.gameObject.activeSelf, "The boss must sleep in the fog");
        sounds = SoundsOf(() => FogOfWar.Current.Look(FogOfWar.Current.CellOf(boss.transform.position), 0));
        Require(boss.gameObject.activeSelf && sounds == "EnemyWake", $"The boss wakes up like '{sounds}'");
        Automation.Set(UpgradeType.AutoFight, true);
        SquadOrderRunner[] both = { hunter, careful };
        yield return Until(() => hunter.Target == boss, Thinks, () => "nobody goes to the boss: " + Describe(both));
        for (float end = Time.time + 4f; Time.time < end;)
        {
            Require(hunter.Target == boss && hunter.IsAutomatic && !careful.Target && IsAtBase(careful), "Only one group goes to the boss: " + Describe(both));
            yield return null;
        }

        // Two explorers study the boss. Its new level and its message are silent.
        TribeGroup explorers = Second(CharacterRoleType.Scientist);
        TribeBehavior.SetWork(explorers, TribeWork.Explore);
        yield return Until(() => Upgrades.Explorers == 2, Thinks, () => "nobody explores: " + Describe(Units(explorers)));
        LeaveToLevel(5);
        int studied = 0, level = Upgrades.Current.Progress.level;
        sounds = SoundsOf(() => studied = Studied(() => Hit(boss, 10000f)));
        Require(rounds.BossIsDead && studied == 20 && Upgrades.Current.Progress.level > level, $"The boss 20 cells away has given {studied} scholarship to two explorers");
        Require(Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include).IsOpen && sounds == "RoundBossDead", $"The end of the boss sounds like '{sounds}'");
        CloseMessages();
        Debug.Log("[BehaviorPlayCheck] one group fights the boss");
    }

    private static IEnumerator CheckReturn()
    {
        var rounds = RoundManager.Instance;
        SquadOrderRunner[] atTables = Units(CharacterRoleType.Scientist).Where(unit => unit.Current == Order.Work).ToArray();
        // Of the scientists in the dungeon one has no table, the other one is on its way to its own. Both are called home, those who work are not.
        SquadOrderRunner waiting = Units(TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0]).First(unit => unit.Current == Order.None), walking = atTables[0];
        SquadOrderRunner[] working = atTables.Skip(1).ToArray();
        Put(waiting, OnPath(1));
        Put(walking, OnPath(2));
        yield return Until(() => !walking.IsInPlace, 1f, () => "the scientist does not go back to its table: " + Describe(atTables));
        Require(atTables.Length == 4 && walking.Current == Order.Work && !IsAtBase(walking) && waiting.Current == Order.None, "One must walk to its table, one must wait in the dungeon: " + Describe(new[] { walking, waiting }));
        string sounds = SoundsOf(() => rounds.ReturnToBase());
        Require(sounds == "RoundCallHome", $"The call home sounds like '{sounds}'");
        Require(waiting.Current == Order.Return && walking.Current == Order.Return, "The call home must reach every scientist in the dungeon: " + Describe(new[] { walking, waiting }));
        Require(working.All(unit => unit.Current == Order.Work && unit.IsInPlace), "The call home must not take scientists away from the tables: " + Describe(working));
        float start = Time.unscaledTime;
        yield return Until(() => rounds.State == RoundManager.RoundState.AtBase, 40f, () => $"the round is {rounds.State}: " + Describe(Tribe.Select(RunnerOf)));
        Require(Started(SoundId.RoundClosed) > start && Equals(Field(Player, "_background"), SoundId.AmbientBase), $"The closed round is silent or {Field(Player, "_background")} is behind the base");
        yield return Wait(Thinks);
        SquadOrderRunner[] explorers = Units(Second(CharacterRoleType.Scientist));
        Require(explorers.Length == 2 && explorers.All(unit => unit.Current == Order.None && IsAtBase(unit)), "Explorers without a round must be at home: " + Describe(explorers));
        yield return AtTables(4, "after the round");
        Debug.Log("[BehaviorPlayCheck] the round is closed");
    }

    // ===== Sound: the game keeps when every event was heard last, only reflection can see it =====

    private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);

    private static object Player => typeof(Sound).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

    private static object TrackOf(SoundId id) => ((IDictionary)Field(Player, "_tracks"))[id];

    /// <summary>In unscaled time, minus infinity for never.</summary>
    private static float Started(SoundId id) => (float)Field(TrackOf(id), "Started");

    private static readonly SoundId[] AllSounds = (SoundId[])Enum.GetValues(typeof(SoundId));

    /// <summary>Everything an action has made audible at once.</summary>
    private static string SoundsOf(Action action)
    {
        float[] before = AllSounds.Select(Started).ToArray();
        action();
        return string.Join(" ", AllSounds.Where((id, i) => Started(id) != before[i]));
    }

    /// <summary>The scene puts the base, the tribe and the round to their places without a sound.</summary>
    private static void RequireSilentStart(SoundId background)
    {
        string heard = string.Join(" ", AllSounds.Where(id => Started(id) > float.NegativeInfinity));
        Require(heard == "UiStartup" && Equals(Field(Player, "_background"), background), $"An opened slot sounds like '{heard}' with {Field(Player, "_background")} behind it");
    }

    // ===== Helpers =====

    /// <summary>What is on the disk, not in memory.</summary>
    private static SaveSlot Stored()
    {
        SaveSlot.Flush();
        return JsonUtility.FromJson<SaveSlot>(File.ReadAllText(SlotFile));
    }

    private static string SlotFile => Path.Combine(Application.persistentDataPath, $"slot{CheckSlot + 1}.json");

    private static string Describe(IEnumerable<SquadOrderRunner> units) => string.Join("; ", units.Select(unit =>
    {
        var profile = unit.GetComponent<CharacterRoleProfile>();
        TribeGroup group = TribeBehavior.GroupOf(profile);
        return $"{profile.Role} told {group.Work}{(group.Flees ? " and run" : "")} {unit.transform.position:F1} {(unit.IsAutomatic ? "automatic " : "")}{unit.Current}{(unit.IsInPlace ? " in place" : "")}"
            + $"{(unit.Table ? $" table {unit.Table.Cell} side {unit.Side}" : "")}, health {profile.Character.CharacterHealth.CurrentHealth}, target {(unit.Target ? unit.Target.name : "none")}";
    }));
}
