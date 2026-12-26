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
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using Order = SquadOrderRunner.Order;
using static PlayCheck;

/// <summary>
/// What the tribe and the base do by themselves in Play Mode: scientists at tables, groups of «Поведение», healing, running away, the boss, the lines of the dungeon master,
/// machines that make each other stronger, and the sounds of all that.
/// Run it from the menu or with -batchmode -executeMethod BehaviorPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class BehaviorPlayCheck
{
    private const int CheckSlot = 94;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    private const float Thinks = 2.5f; // the automation gives orders once a second
    private const float AtPlace = 0.85f; // the floor may begin 0.4 m from the place, a unit stops 0.45 m from its goal
    private const float LongStep = 0.2f; // game seconds in a frame while only the dungeon master is watched
    private const float Crowded = 1.5f; // when another unit is in the way, so near is near enough

    static BehaviorPlayCheck() => PlayCheck.Resume(nameof(BehaviorPlayCheck), CheckSlot, Check(), 4f);

    /// <summary>A new game whose first blueprint is found and whose first scientists are made. The nodes are learnt, their switches are off.</summary>
    [MenuItem("Tools/Room Horror/Check Behaviour, Tables and Sound (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(BehaviorPlayCheck), CheckSlot, slot =>
    {
        slot.BaseSeed = 12345;
        slot.Blueprints.AddRange(new[] { MachineType.ScholarTable, MachineType.Press, MachineType.Grinder }); // the laminator is left for the round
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
        yield return CheckLines();
        yield return CheckTables();
        yield return CheckGroups();
        yield return CheckHealing();
        yield return BeginRound();
        yield return CheckLinesInRound();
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
        yield return CheckNeighbours();
        yield return CheckClosedBase();
        CheckOldSlots();
    }

    // ===== The dungeon master talks =====

    private static DungeonMasterTalk Talk => Object.FindFirstObjectByType<DungeonMasterTalk>();
    private static string Line => ((TMP_Text)Field(Talk, "_text")).text;
    private static bool IsTalking => ((CanvasGroup)Field(Talk, "_group")).alpha > 0f;
    private static Dictionary<SoundId, (bool isImportant, string[] lines)> Events => (Dictionary<SoundId, (bool, string[])>)typeof(DungeonMasterTalk).GetField("Events", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
    private static string[] Idle(string name) => (string[])typeof(DungeonMasterTalk).GetField(name, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
    private static bool IsRussian(string text) => text.Any(letter => letter >= 'А' && letter <= 'ё');
    private static Vector3 HeadPlace => DungeonMasterTalk.HeadOf(DungeonMaster.Current.GetComponentInChildren<SpriteRenderer>());
    private static Vector2 Head => CameraManager.Instance.mainCamera.WorldToScreenPoint(HeadPlace);
    private static void LookAt(Vector3 place) => CameraManager.Instance.TeleportTargetTo(place);

    /// <summary>The head a metre above the middle of the screen, the window of a batch run is small. The camera looks down at 45 degrees: a metre up is on the screen where a metre farther on the floor is.</summary>
    private static void LookAtMaster(float aside = 0f)
    {
        Vector3 head = HeadPlace;
        LookAt(new Vector3(head.x, 0f, head.z) + Quaternion.Euler(0f, CameraManager.Instance.ViewSide * 90f, 0f) * new Vector3(aside, 0f, head.y - 1f));
    }

    /// <summary>Everything that is said in so many seconds: the text, when it has appeared and when it has gone. The game goes in long steps, minutes of waiting are too long for a check.</summary>
    private static IEnumerator Listen(float seconds, List<(string text, float from, float to)> said, Action everyFrame = null)
    {
        Time.captureDeltaTime = LongStep / Time.timeScale;
        string shown = IsTalking ? Line : null;
        for (float end = Time.time + seconds; Time.time < end;)
        {
            everyFrame?.Invoke();
            yield return null;
            string now = IsTalking ? Line : null;
            if (now == shown) continue;
            if (shown != null && said.Count > 0) said[said.Count - 1] = (said[said.Count - 1].text, said[said.Count - 1].from, Time.time);
            if (now != null) said.Add((now, Time.time, float.PositiveInfinity));
            shown = now;
        }
        Time.captureDeltaTime = 0f;
    }

    private static string Described(List<(string text, float from, float to)> said) => said.Count == 0 ? "nothing" : string.Join(", ", said.Select(line => $"«{line.text}» from {line.from:0.0} to {line.to:0.0}"));

    /// <summary>Before the first table: nothing else happens at the base, so every line has one cause.</summary>
    private static IEnumerator CheckLines()
    {
        var important = new[] { SoundId.BaseDoorOpen, SoundId.RoundClosed, SoundId.RoundBossDead, SoundId.RoundLost, SoundId.TribeDeath };
        var passing = new[]
        {
            SoundId.CargoDelivered, SoundId.TribesmanMade, SoundId.Recycled, SoundId.BuildPlaced, SoundId.MachineUpgraded, SoundId.TablesMerged,
            SoundId.UpgradeLearnt, SoundId.UpgradePoint, SoundId.RoundCallHome, SoundId.FindTaken, SoundId.TapeSaved
        };
        Require(Events.Count == important.Length + passing.Length && important.All(id => Events[id].isImportant) && passing.All(id => !Events[id].isImportant), "The dungeon master must answer the events of its table, five of them are important");
        string[] untranslated = Events.Values.SelectMany(each => each.lines).Concat(Idle("AtBase")).Concat(Idle("InRound")).Concat(Idle("Starving")).Where(line => !Loc.HasEnglish(line)).ToArray();
        Require(untranslated.Length == 0, "Lines without English: " + string.Join(", ", untranslated));

        // Deliveries without a pause: one line in 12 seconds, each of them 3 to 6 seconds long.
        Vector3 far = BaseGrid.Area.min + new Vector3(1f, 0f, 1f);
        LookAtMaster();
        yield return Until(() => Time.timeSinceLevelLoad > 5.5f, 10f, "the scene does not get older");
        var said = new List<(string text, float from, float to)>();
        float heard = Started(SoundId.MasterTalk);
        yield return Listen(31f, said, () => { if (said.Count < 3) DungeonMaster.Current.Feed(DungeonMaster.Currency, 1); });
        Require(said.Count == 3 && said.All(line => Events[SoundId.CargoDelivered].lines.Contains(line.text) && line.to - line.from > 3f - LongStep * 2f && line.to - line.from < 6f + LongStep * 2f)
            && said.Zip(said.Skip(1), (one, next) => next.from - one.from).All(gap => gap > 12f - LongStep && gap < 12f + LongStep * 3f), "Cargo in every frame must give a line in 12 seconds, 3 to 6 seconds long: " + Described(said));
        Require(Started(SoundId.MasterTalk) > heard, "The dungeon master moves its lips without a sound");

        // Nothing happens: it says something itself. What was delivered in the pause is forgotten.
        float last = said[2].from;
        DungeonMaster.Current.Feed(DungeonMaster.Currency, 1);
        said.Clear();
        yield return Listen(last + 90f + LongStep * 3f - Time.time, said);
        Require(said.Count > 0 && Idle("AtBase").Contains(said[0].text) && said[0].from - last > 40f - LongStep, $"40 to 90 seconds after {last:0.0} it must say something about the base itself: " + Described(said));

        // Somebody dies behind its back, and a lot is delivered. It remembers the death for a minute, the rest is not worth it.
        IEnumerator Die(float seconds)
        {
            Health dying = CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Worker).GetComponent<Health>();
            yield return Wait(0.5f);
            LookAt(far);
            yield return null;
            yield return null;
            Require(!CameraManager.Instance.mainCamera.pixelRect.Contains(Head), "The dungeon master must be out of the picture");
            said.Clear();
            Hit(dying, 1000f);
            yield return Listen(seconds, said, () => DungeonMaster.Current.Feed(DungeonMaster.Currency, 1));
            Require(said.Count == 0 && !IsTalking, "It talks while nobody sees it: " + Described(said));
            LookAtMaster();
            yield return Listen(1f, said);
        }
        yield return Die(50f);
        Require(said.Count == 1 && Events[SoundId.TribeDeath].lines.Contains(said[0].text), "It must say about the death when it is seen again: " + Described(said));
        yield return Die(61f);
        Require(!said.Any(line => Events[SoundId.TribeDeath].lines.Contains(line.text)), "A minute later the death is forgotten: " + Described(said));

        // The next ones do not wait for their time: the clocks of the balloon are put forward.
        IEnumerator Speak(Action cause)
        {
            SetField(Talk, "_nextAllowed", 0f);
            cause();
            yield return null;
        }
        void GetBored() => SetField(Talk, "_nextIdle", 0f);
        string before = null;
        for (int i = 0; i < 30; i++)
        {
            yield return Speak(() => Sound.Play(SoundId.TapeSaved));
            Require(IsTalking && Events[SoundId.TapeSaved].lines.Contains(Line) && Line != before, $"A line about the tape other than «{before}» is expected, it says «{Line}»");
            before = Line;
        }

        Loc.Set(Loc.Language.English);
        Require(!IsRussian(Line), $"The balloon does not follow the language: «{Line}»");
        yield return Speak(() => Sound.Play(SoundId.Recycled));
        Require(IsTalking && !IsRussian(Line), $"In English it says «{Line}»");
        Loc.Set(Loc.Language.Russian);

        int stock = Cardboard;
        CollectedResourcesManager.Instance.TrySpendResource(DungeonMaster.Currency, stock);
        yield return Speak(GetBored);
        Require(IsTalking && Idle("Starving").Contains(Line), $"Without cardboard it says «{Line}»");
        CollectedResourcesManager.Instance.AddResource(DungeonMaster.Currency, stock);

        // The balloon points at the head wherever the camera is, lies under the windows and is no obstacle for the pointer.
        Transform windows = Object.FindFirstObjectByType<Desktop>().transform.Find("Windows");
        Require(Talk.transform.parent == windows.parent && Talk.transform.GetSiblingIndex() < windows.GetSiblingIndex(), "The balloon must lie under the windows");
        Require(!Talk.GetComponent<CanvasGroup>().blocksRaycasts, "The balloon must let clicks through");
        float scale = Talk.GetComponentInParent<Canvas>().rootCanvas.scaleFactor;
        for (int side = 0; side < 4; side++)
        {
            CameraManager.Instance.TurnView(1);
            yield return new WaitForSecondsRealtime(0.4f);
            LookAtMaster(side - 1.5f);
            SetField(Talk, "_hideAt", Time.time + 5f);
            yield return null;
            yield return null;
            var corners = new Vector3[4];
            ((RectTransform)Field(Talk, "_tail")).GetWorldCorners(corners); // of the overlay: pixels of the screen
            Vector2 tip = (corners[0] + corners[3]) / 2f;
            Require(IsTalking && Vector2.Distance(tip, Head) < 3f * scale, $"From side {CameraManager.Instance.ViewSide} the balloon points at {tip:F0}, the head is at {Head:F0}, scale {scale}");
        }
        SetField(Talk, "_hideAt", 0f);
        Debug.Log("[BehaviorPlayCheck] the dungeon master talks");
    }

    private static IEnumerator CheckLinesInRound()
    {
        LookAtMaster();
        yield return Until(() => IsTalking, 15f, "the dungeon master says nothing about the open door");
        Require(Events[SoundId.BaseDoorOpen].lines.Contains(Line), $"About the open door it says «{Line}»");
        SetField(Talk, "_nextAllowed", 0f);
        SetField(Talk, "_nextIdle", 0f);
        yield return null;
        Require(IsTalking && Idle("InRound").Contains(Line), $"Alone in a round it says «{Line}»");
        Debug.Log("[BehaviorPlayCheck] the dungeon master talks in a round");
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
        Require(Started(SoundId.UpgradePoint) >= start, $"A new point of the upgrades is silent: it was heard at {Started(SoundId.UpgradePoint)}, the wait began at {start}, scholarship {Scholarship}"); // the tables may count in this very frame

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
        builder.Begin(ScholarTables.Current.Plan);
        yield return null;
        builder.Cell = cell;
        int before = Cardboard; // not earlier: an explorer can find some in that frame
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
        // One that was told to wait may still stand at the place it has worked at, nobody pushes it away.
        bool IsBeside(SquadOrderRunner unit)
        {
            Vector3 place = ScholarTables.PlaceAt(unit.Table, unit.Side);
            return Flat(unit.transform.position - place) < (scientists.Any(other => other != unit && Flat(other.transform.position - place) < AtPlace) ? Crowded : AtPlace);
        }
        SquadOrderRunner[] busy = scientists.Where(unit => unit.Current == Order.Work).ToArray();
        Require(busy.Length == count && busy.All(unit => unit.IsInPlace && IsBeside(unit))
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
            (CharacterRoleType.Scientist, TribeWork.AtTable, true), (CharacterRoleType.Scout, TribeWork.OfRole, false), (CharacterRoleType.Medic, TribeWork.OfRole, false)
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
        Require(second.Work == TribeWork.AtTable && second.Flees, $"A new group begins with {second.Work}, runs away: {second.Flees}");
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
            var layout = RoundLayout.Generate(UnityEngine.Random.Range(int.MinValue, int.MaxValue), cells, cells.min + cells.size / 2 + Vector2Int.right * (cells.width / 2), Vector2Int.right, RoundLayout.MinLength, RoundPerks.Blueprint | RoundPerks.Buildings);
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

    /// <summary>Puts an enemy to a place and wakes it up. It is a sturdy target: whoever strolls by joins a fight, and together they could kill it in one frame.</summary>
    private static void Post(Health enemy, Vector3 place)
    {
        Require(enemy.CurrentHealth > 0f, $"{enemy.name} was killed in a step before, it cannot be a target any more");
        enemy.InitialHealth = enemy.MaximumHealth = 500f;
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
        TribeBehavior.SetFlees(Second(CharacterRoleType.Scientist), false); // it must stay off
        yield return AtTables(4, "at both tables");
        LeaveToLevel(5); // the closed game gives a new level

        string groups = Groups(), tables = Tables();
        yield return Reopen();
        yield return Built(RoundManager.RoundState.Running, "the stored round was not built");
        RequireSilentStart(SoundId.AmbientDungeon);
        StopEnemies();
        Require(Groups() == groups, $"The groups were '{groups}', after loading '{Groups()}'");
        Require(Tables() == tables && tables.Contains("True") && tables.Contains("False"), $"The tables were '{tables}', after loading '{Tables()}'");
        yield return RequireTold(4);
        CheckClosedGame();
        yield return AtTables(4, "after loading");
        Debug.Log("[BehaviorPlayCheck] the slot is restored: " + groups);
    }

    /// <summary>The slot is closed and opened two hours later.</summary>
    private static IEnumerator Reopen()
    {
        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        Require(RoundManager.Instance.SwitchSlot(CheckSlot), "The slot was not written");
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        // The scene reads the slot in the next frame. Until then the file gets two hours older and is opened once more.
        File.SetLastWriteTimeUtc(SlotFile, DateTime.UtcNow.AddHours(-2));
        SaveSlot.Open(CheckSlot, false);
        yield return null;
        yield return null;
    }

    /// <summary>A place gives one in 6 seconds, a quarter of it to a closed game: 300 in two hours. The seconds since then are not in the message.</summary>
    private static IEnumerator RequireTold(int places)
    {
        string told = Loc.F("Пока игра была закрыта, учёные набрали учёности: {0}", places * 300);
        yield return Until(() => ((TMP_Text)Field(Object.FindFirstObjectByType<SquadWindow>(FindObjectsInactive.Include), "_status")).text == told, 1f, () => $"the squad window must say '{told}', the last message is '{CameraManager.Instance.GetComponent<ManipulatorMode>().Feedback}'");
    }

    /// <summary>At the base the tables, the press before one of them and the tribe appear in one frame, the press has not cut its place out of the floor yet.</summary>
    private static IEnumerator CheckClosedBase()
    {
        int open = ScholarTables.Current.Places;
        yield return MoveTable(DungeonMaster.Current.GetMachine(MachineType.Press), new Vector2Int(7, 8));
        int places = ScholarTables.Current.Places;
        Require(places == open - 1, $"The press beside the big table must take one place of {open}, {places} are left");
        TribeGroup atTables = TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0];
        while (Units(atTables).Length < open) CharacterSpawner.Instance.SpawnCharacter(CharacterRoleType.Scientist);
        yield return Reopen();
        yield return AtBase();
        yield return RequireTold(places);
        Debug.Log($"[BehaviorPlayCheck] {places} places at the tables have worked while the game was closed at the base");
    }

    /// <summary>What other pauses give. The time is given to the open slot: every one of them would be a scene to load.</summary>
    private static void CheckClosedGame()
    {
        TribeGroup atTables = TribeBehavior.GroupsOf(CharacterRoleType.Scientist)[0], explorers = Second(CharacterRoleType.Scientist);
        void RequireGain(float seconds, int working, float counted)
        {
            typeof(SaveSlot).GetProperty(nameof(SaveSlot.ClosedFor)).SetValue(SaveSlot.Current, TimeSpan.FromSeconds(seconds));
            int gained = 0;
            string sounds = SoundsOf(() => gained = Studied(() => Upgrades.Current.StudyWhileClosed()));
            float expected = working * counted / 24f;
            Require(Mathf.Abs(gained - expected) <= (expected > 0f ? 1f : 0f) && sounds == "", $"{seconds} seconds of a closed game have given {gained} scholarship instead of {expected} and sound like '{sounds}'");
        }

        RequireGain(299f, 4, 0f);
        RequireGain(300f, 4, 300f);
        RequireGain(10f * 3600f, 4, 8f * 3600f);
        // Not SetWork: nobody has to walk for this.
        atTables.Work = TribeWork.Wait;
        RequireGain(7200f, 0, 0f);
        explorers.Work = TribeWork.AtTable;
        RequireGain(7200f, 2, 7200f);
        atTables.Work = TribeWork.AtTable;
        explorers.Work = TribeWork.Explore;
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

        // Scientists of an old slot run away once, what the player chooses later stays.
        Open("{\"Groups\":[{\"Role\":4,\"Work\":8,\"Flees\":false},{\"Role\":4,\"Work\":9,\"Flees\":false},{\"Role\":3,\"Work\":1,\"Flees\":false}]}");
        List<TribeGroup> scientists = TribeBehavior.GroupsOf(CharacterRoleType.Scientist);
        Require(scientists.Count == 2 && scientists.All(group => group.Flees) && !FirstOf(CharacterRoleType.Worker).Flees, "The first opening of an old slot must let its scientists run away, and nobody else");
        scientists[0].Flees = false;
        SaveSlot.Current.Save();
        SaveSlot.Flush();
        SaveSlot.Open(CheckSlot, false);
        scientists = TribeBehavior.GroupsOf(CharacterRoleType.Scientist);
        Require(!scientists[0].Flees && scientists[1].Flees, "The next opening of an old slot has put the checkbox back");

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
        // A blow of a scientist who strolls by is heard as one with the blow of the check, and the check would call its own silent.
        SquadOrderRunner[] tribe = Tribe.Select(unit => unit.GetComponent<SquadOrderRunner>()).ToArray();
        foreach (SquadOrderRunner unit in tribe) unit.enabled = false;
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
        foreach (SquadOrderRunner unit in tribe.Where(unit => unit.GetComponent<Health>().CurrentHealth > 0f)) unit.enabled = true;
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

    // ===== Machines side by side =====

    /// <summary>The caption of a thing that waits for its place: without a mouse the cell is given.</summary>
    private static string CaptionAt(Vector2Int cell)
    {
        var builder = CameraManager.Instance.GetComponent<BuilderMode>();
        builder.Cell = cell;
        typeof(BuilderMode).GetMethod("ShowPlace", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(builder, null);
        return builder.Caption;
    }

    /// <summary>The last step with units: the machines stay, they would change every fight.</summary>
    private static IEnumerator CheckNeighbours()
    {
        DungeonMaster master = DungeonMaster.Current;
        ScholarTables tables = ScholarTables.Current;
        var builder = CameraManager.Instance.GetComponent<BuilderMode>();
        SquadOrderRunner warrior = Units(CharacterRoleType.Warrior)[0];
        float blow = warrior.Damage, percent = master.Machines[(int)MachineType.Grinder].PerLevel, pieces = master.Machines[(int)MachineType.Press].PerLevel;
        string grinder = Loc.T(master.Machines[(int)MachineType.Grinder].Title), table = Loc.T(ScholarTables.TitleOf(false));

        // At once, in the frame of the change: the bonus of the grinder and the blows of the tribe.
        void RequireBonus(int added, string when)
        {
            float bonus = percent * (100 + added) / 100f;
            Require(DungeonMaster.NeighbourBonus(MachineType.Grinder) == added && Mathf.Abs(DungeonMaster.BonusOf(MachineType.Grinder) - bonus) < 0.01f && Mathf.Abs(warrior.Damage - blow * (1f + bonus / 100f)) < 0.06f,
                $"{when} the neighbours must add {added} % to the grinder, they add {DungeonMaster.NeighbourBonus(MachineType.Grinder)} %: it gives {DungeonMaster.BonusOf(MachineType.Grinder)}, a warrior hits with {warrior.Damage} instead of {blow}");
        }
        IEnumerator Place(BuilderMode.Plan plan, Vector2Int cell, string expected, Vector2Int? tried = null, string expectedThere = null)
        {
            builder.Begin(plan);
            yield return null;
            if (tried.HasValue) RequireCaption(tried.Value, expectedThere);
            RequireCaption(cell, expected);
            Require(builder.TryPlace(), $"{plan.Title} was not placed at {cell}: {BaseGrid.Check(cell, plan.Prefab.Size, plan.Moved)}");
        }
        void RequireCaption(Vector2Int cell, string expected)
        {
            string[] caption = CaptionAt(cell).Split('\n');
            Require((caption.Length > 1 ? caption[1] : null) == expected, $"At {cell} the caption must promise '{expected}', it is '{string.Join("|", caption)}'");
        }
        IEnumerator Move(BaseBuilding thing, Vector2Int cell)
        {
            builder.Move(thing);
            yield return null;
            builder.Cell = cell;
            Require(builder.TryPlace(), $"{thing.Title} was not moved to {cell}: {BaseGrid.Check(cell, thing.Size, thing)}");
        }

        yield return Place(master.PlanOf(MachineType.Grinder), new Vector2Int(3, 3), null);
        RequireBonus(0, "Alone");
        yield return Place(master.PlanOf(MachineType.Press), new Vector2Int(5, 3), Loc.F("Рядом: {0} (+{1} %)", grinder, 10), new Vector2Int(5, 5), null); // a corner first
        RequireBonus(10, "Beside the press");
        yield return Place(tables.Plan, new Vector2Int(3, 5), Loc.F("Рядом: {0} (каждому +{1} %)", grinder, 10));
        RequireBonus(20, "With a table too");
        yield return Place(tables.Plan, new Vector2Int(1, 3), null);
        RequireBonus(20, "With a second table");

        // The press touches the grinder and a table now.
        BaseBuilding press = master.GetMachine(MachineType.Press);
        builder.Move(press);
        yield return null;
        RequireCaption(new Vector2Int(5, 4), Loc.F("Рядом: {0} (+{1} %)", $"{grinder}, {table}", 20));
        Require(builder.TryPlace(), "The press was not moved");
        RequireBonus(20, "With the press moved along it");
        Require(DungeonMaster.NeighbourBonus(MachineType.Press) == 20 && DungeonMaster.BonusOf(MachineType.Press) == Mathf.Ceil(pieces * 1.2f), $"The press between the grinder and a table gives {DungeonMaster.BonusOf(MachineType.Press)}");
        yield return CheckTapes(new[] { (press.Cells, new RectInt(3, 3, 2, 2)), (press.Cells, new RectInt(3, 5, 2, 2)), (new RectInt(3, 3, 2, 2), new RectInt(3, 5, 2, 2)), (new RectInt(1, 3, 2, 2), new RectInt(3, 3, 2, 2)) });

        // The row of the grinder in the window of the dungeon master.
        var desktop = Object.FindFirstObjectByType<Desktop>();
        var window = (DesktopWindow)Field(desktop, "_dungeonMasterWindow");
        desktop.Open(window);
        window.GetComponentInChildren<TabStrip>(true).Open(1);
        yield return new WaitForSecondsRealtime(0.4f);
        string row = window.GetComponentsInChildren<ShopRow>().Single(each => each.Title.text == grinder).Details.text;
        string expectedRow = Loc.F(master.Machines[(int)MachineType.Grinder].Effect, percent * 1.2f) + "\n" + Loc.F("уровень {0}/{1}, соседи +{2} %", 1, master.MaxMachineLevel, 20);
        Require(row == expectedRow, $"The row of the grinder is '{row}' instead of '{expectedRow}'");
        desktop.Close(window);

        yield return Move(press, new Vector2Int(8, 3));
        RequireBonus(10, "Without the press");
        Require(DungeonMaster.BonusOf(MachineType.Press) == pieces, $"The press alone gives {DungeonMaster.BonusOf(MachineType.Press)} instead of {pieces}");

        // Three more tables: the four are removed, one big table takes their place.
        foreach (Vector2Int cell in new[] { new Vector2Int(5, 5), new Vector2Int(3, 7), new Vector2Int(5, 7) })
        {
            builder.Begin(tables.Plan);
            yield return null;
            builder.Cell = cell;
            Require(builder.TryPlace(), $"A table was not placed at {cell}");
        }
        BaseBuilding big = tables.Standing.Single(each => each.Cell == new Vector2Int(3, 5));
        Require(tables.IsBig(big), "Four tables beside the grinder have not become a big one");
        RequireBonus(10, "Beside the big table");
        yield return Move(tables.Standing.Single(each => each.Cell == new Vector2Int(1, 3)), new Vector2Int(1, 7));
        RequireBonus(10, "Beside only the big table");
        yield return Move(big, new Vector2Int(3, 8));
        RequireBonus(0, "Without neighbours");
        yield return CheckTapes(Array.Empty<(RectInt, RectInt)>());
        Debug.Log("[BehaviorPlayCheck] neighbours make machines stronger");
    }

    /// <summary>From every side of the camera: one strip before the feet of machines that stand side by side, two at the ends of the border when one stands behind the other.</summary>
    private static IEnumerator CheckTapes((RectInt a, RectInt b)[] pairs)
    {
        for (int i = 0; i < 4; i++)
        {
            CameraManager.Instance.TurnView(1);
            yield return null;
            yield return null;
            int side = CameraManager.Instance.ViewSide;
            var laid = ((List<GameObject>)Field(DungeonMaster.Current.GetComponent<NeighbourTapes>(), "_laid")).Select(tape => tape.transform.position - BaseGrid.ToWorld(Vector2Int.zero, 0)).ToList();
            int expected = 0;
            foreach (var (a, b) in pairs)
            {
                Vector2 from = Vector2.Max(a.min, b.min), to = Vector2.Min(a.max, b.max);
                bool isBeside = (from.x == to.x) == (side % 2 == 0); // the border goes away from the camera
                expected += isBeside ? 1 : 2;
                foreach (Vector2 place in isBeside ? new[] { (from + to) / 2f } : new[] { from, to })
                    Require(laid.Any(tape => Vector2.Distance(new Vector2(tape.x, tape.z), place) < 0.25f && tape.y < 0.1f), $"From side {side} there is no tape at {place} between {a} and {b}, only at {string.Join(" ", laid.Select(tape => tape.ToString("F1")))}");
            }
            Require(laid.Count == expected, $"From side {side} {laid.Count} strips lie on the floor instead of {expected}");
        }
    }

    // ===== Sound: the game keeps when every event was heard last, only reflection can see it =====

    private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);

    private static void SetField(object owner, string name, object value) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);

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
