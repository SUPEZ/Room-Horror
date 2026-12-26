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
using UnityEngine.UI;
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using Order = SquadOrderRunner.Order;
using RoundState = RoundManager.RoundState;
using static PlayCheck;

/// <summary>
/// Rounds that follow each other without the player in Play Mode (docs-roomhorror/specs/auto-rounds.md): two whole rounds nobody touches,
/// what holds the next round, why the rounds stop, scouts who take the finds and medics who go to the wounded.
/// Run it from the menu or with -batchmode -executeMethod AutoRoundsPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class AutoRoundsPlayCheck
{
    private const int CheckSlot = 92;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    private const float Thinks = 2.5f; // the automation gives orders and the rounds are counted once a second

    // Seconds of the spec: another number in the game must fail here.
    private const float BeforeHome = 15f;
    private const float BeforeRound = 10f;
    private const int BeforeGivingUp = 300;

    static AutoRoundsPlayCheck() => PlayCheck.Resume(nameof(AutoRoundsPlayCheck), CheckSlot, Check(), 5f);

    /// <summary>A tribe that wins every round of 20 cells, the nodes before «Кон за коном» are learnt. No round has been started in this slot yet.</summary>
    [MenuItem("Tools/Room Horror/Check Rounds in a Row (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(AutoRoundsPlayCheck), CheckSlot, slot =>
    {
        slot.BaseSeed = 12345;
        slot.Scholarship = 100000;
        slot.Blueprints.Add(MachineType.ScholarTable); // the next ones lie in the rounds
        slot.Machines = new List<int> { 0, 3, 3 }; // the grinder and the laminator
        slot.Resources = Price.Types.Select(type => new SaveSlot.StoredResource { Type = type, Amount = 5000 }).ToList();
        slot.Upgrades = new[] { UpgradeType.AutomationPanel, UpgradeType.Stealth, UpgradeType.AutoGather, UpgradeType.AutoFight, UpgradeType.AutoBoss, UpgradeType.AutoHeal, UpgradeType.Medic, UpgradeType.Captives }
            .Select(type => type.ToString()).ToList();
        slot.Automation = new[] { UpgradeType.AutomationPanel, UpgradeType.AutoGather, UpgradeType.AutoFight, UpgradeType.AutoHeal }.Select(type => type.ToString()).ToList();
        foreach (CharacterRoleType role in new[] { CharacterRoleType.Warrior, CharacterRoleType.Guard }) slot.Groups.Add(new TribeGroup { Role = role, Work = TribeWork.WithBoss, Flees = true });
        slot.Squad = new List<CharacterRoleType> { CharacterRoleType.Scout, CharacterRoleType.Worker, CharacterRoleType.Worker, CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Guard, CharacterRoleType.Medic };
    });

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static List<CharacterRoleProfile> Living => Tribe.Where(unit => unit.Character.CharacterHealth.CurrentHealth > 0f).ToList();
    private static RoundManager Rounds => RoundManager.Instance;
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();
    private static SquadOrderRunner RunnerOf(Component unit) => unit.GetComponent<SquadOrderRunner>();
    private static CharacterRoleProfile[] Units(CharacterRoleType role) => Living.Where(unit => unit.Role == role).ToArray();
    private static Vector3 OnPath(int cell) => Generator.CellToWorld(Generator.Layout.Path[cell]);
    private static float Flat(Component one, Component other) => Vector3.ProjectOnPlane(one.transform.position - other.transform.position, Vector3.up).magnitude;
    private static int[] Stock => new[] { ResourceType.Wood, ResourceType.Metal, ResourceType.Circuits, ResourceType.Souls }.Select(CollectedResourcesManager.Instance.GetAmount).ToArray();

    private static IEnumerator Check()
    {
        yield return AtBase();
        OpenWindow();
        yield return CheckNode();
        yield return CheckTwoRounds();
        yield return CheckHeldStart();
        yield return CheckChoiceKept();
        yield return StageRound();
        yield return CheckCollecting();
        yield return CheckMedic();
        yield return CheckGivingUp();
        yield return CheckHalfLeft();
        yield return CheckEmptyRound();
        yield return CheckDeadTribe();
        yield return CheckOlderSlot();
    }

    // ===== The node, the switch, the first round =====

    /// <summary>ACR-1, and the part of ACR-3 about a player who has not started a round yet.</summary>
    private static IEnumerator CheckNode()
    {
        yield return Until(() => !Switch.interactable && Status == Loc.T("изучите в дереве улучшений"), 3f, () => $"the row of a node that is not learnt says '{Status}'");
        UpgradeTree.Node node = Upgrades.Current.Tree.Nodes.First(candidate => candidate.Type == UpgradeType.AutoRound);
        Require(Upgrades.Current.TryLearn(node), "«Кон за коном» was not learnt");
        yield return Until(() => Switch.interactable, 3f, "the learnt node does not open its row");
        Require(!Switch.isOn && !AutoRounds.IsOn && Status == Loc.T("кон начинаете вы"), $"The node must not turn the rounds on, the row says '{Status}'");

        // The choice alone is no round: the player has only looked at the window.
        RoundWindow window = Object.FindFirstObjectByType<RoundWindow>();
        window.GetComponentInChildren<Slider>().value = RoundLayout.MinLength + 5;
        window.GetComponentInChildren<Slider>().value = RoundLayout.MinLength;
        window.GetComponentsInChildren<Toggle>()[(int)CorridorSide.East].isOn = true;
        Switch.isOn = true;
        Require(AutoRounds.IsOn && SaveSlot.Current.RoundsStarted == 0, "The switch was not turned on before the first round");
        for (float end = Time.time + BeforeRound + 2f; Time.time < end;)
        {
            Require(Rounds.State == RoundState.AtBase && AutoRounds.SecondsLeft == null, $"The first round must wait for the player, {AutoRounds.SecondsLeft} seconds are left, the round is {Rounds.State}");
            yield return null;
        }
        yield return Until(() => Status == Loc.T("первый кон начните сами"), 2f, () => $"the row does not ask for the first round: '{Status}'");
        Report("the node opens its row, the first round waits for the player");
    }

    // ===== Two rounds nobody touches =====

    /// <summary>The player starts the first round and leaves. ACR-2, ACR-3, ACR-6, ACR-7, AUT-5 and the whole way from one round to the next.</summary>
    private static IEnumerator CheckTwoRounds()
    {
        // Short plans with a captive and a roll of tape, one for each round. The game takes its seed from the same chance.
        foreach (Lamp lamp in Object.FindObjectsByType<Lamp>(FindObjectsSortMode.None)) lamp.enabled = false; // a blink takes a number from the same chance
        int[] chances = ChancesOf(CorridorSide.East, 2);
        RoundWindow window = Object.FindFirstObjectByType<RoundWindow>();
        UnityEngine.Random.InitState(chances[0]);
        window.GetComponentsInChildren<Button>().First(button => button.name == "Start").onClick.Invoke();
        Require(Rounds.State == RoundState.Building, "The button has not started the round");
        yield return Built(RoundState.Running, "the first round was not built");

        int[] before = Stock;
        int tribe = Living.Count, captives = 0, finds = 0;
        var told = new HashSet<string>();
        void Count(RoundFind find)
        {
            finds++;
            if (find.Type == RoundFind.Kind.Captive) captives++;
        }
        RoundFind.Taken += Count;

        // From here on the check only looks: not one order, not one button.
        string way = "Running", problem = null;
        RoundState state = RoundState.Running;
        float busy = Time.time, home = 0f, change = Time.unscaledTime;
        bool isAdvised = false, isButtonCounting = false;
        ManipulatorMode squad = CameraManager.Instance.GetComponent<ManipulatorMode>();
        void Demand(bool condition, string message) => problem ??= condition ? null : message; // an exception here would be the game's

        // A tribe that is at home already closes the round in the next frame: looking once a frame the check would not see it return.
        void Follow()
        {
            if (Rounds.State == state) return;
            state = Rounds.State;
            way += " " + state;
            if (state == RoundState.Returning)
            {
                float idle = Time.time - busy;
                Demand(Mathf.Abs(idle - BeforeHome) < 2.5f && isAdvised, $"The tribe was called home after {idle:0.0} idle seconds, the window has counted them: {isAdvised}. {Describe()}");
                Demand(Started(SoundId.RoundCallHome) > change, "The call home is silent");
                Demand(Generator.Layout.Corridor.All(FogOfWar.Current.IsOpen), "The scout has left a part of the corridor in the fog: " + Describe());
                string left = string.Join(", ", Finds.Where(find => !find.IsTaken).Select(find => $"{find.Type} {find.transform.position:F0}"));
                Demand(left == "", $"The scout has left finds: {left}. {Describe()}");
                isAdvised = false;
            }
            else if (state == RoundState.AtBase) home = Time.time;
            else if (state == RoundState.Building)
            {
                float rest = Time.time - home;
                Demand(Mathf.Abs(rest - BeforeRound) < 2f && isButtonCounting, $"The next round has begun {rest:0.0} seconds after the last one, the button has counted them: {isButtonCounting}");
                Demand(Rounds.Distance == RoundLayout.MinLength && Generator.SelectedCorridorSide == CorridorSide.East, $"The next round is {Rounds.Distance} {Generator.SelectedCorridorSide}");
                Report($"the second round has begun by itself, seed {Generator.Seed}");
            }
            change = Time.unscaledTime;
        }
        Rounds.Changed += Follow;

        yield return Until(() =>
        {
            Require(problem == null, problem);
            Require(!MessageBox.IsAnyOpen, "A message has stopped the rounds: " + (MessageBox.IsAnyOpen ? Messages.Current.Text : ""));
            Require(AutoRounds.IsOn, $"The rounds have stopped by themselves: {AutoRounds.Obstacle}. {Describe()}");
            if (squad.Feedback != null) told.Add(squad.Feedback);
            string shown = Texts(window);
            isAdvised |= shown.Contains(Before(Loc.T("Делать нечего. Племя пойдёт домой через {0} с")));
            isButtonCounting |= shown.Contains(Before(Loc.T("Начать кон ({0})")));
            if (state == RoundState.Running && Living.Any(IsBusy)) busy = Time.time;
            // The chance of the next plan, nothing else in the game is touched.
            if (state == RoundState.AtBase) UnityEngine.Random.InitState(chances[1]);
            return AutoRounds.Since.Rounds == 2 && state == RoundState.AtBase;
        }, 600f, () => $"two rounds are not over: {way}, idle for {Time.time - busy:0} s. {Describe()}");
        RoundFind.Taken -= Count;
        Rounds.Changed -= Follow;

        Require(way == "Running Returning Loading AtBase Building Running Returning Loading AtBase", $"The way of two rounds is '{way}'");
        AutoRounds.Tally since = AutoRounds.Since;
        int[] brought = Stock.Select((amount, i) => amount - before[i]).ToArray();
        int lost = tribe + captives - Living.Count;
        Require(new[] { since.Resources.Cardboard, since.Resources.Iron, since.Resources.Circuits, since.Souls }.SequenceEqual(brought) && since.Finds == finds && since.Lost == lost,
            $"Two rounds have brought {string.Join("/", brought)}, {finds} finds and {lost} losses, the summary says {since.Resources}, {since.Souls} souls, {since.Finds} finds, {since.Lost} losses");
        Require(brought[0] > 0 && brought[3] > 0 && captives > 0, $"The rounds were too poor to judge the summary: {string.Join("/", brought)}, {captives} captives");
        yield return RequireSummary(2, finds, lost);
        s_finds = finds;
        s_lost = lost;
        foreach (string line in new[] { "Босс повержен: {0}", "Найден чертёж: {0}", "Пленник спасён: {0}", "Моток скотча: спасёт одного от смерти" })
            Require(told.Any(text => text.StartsWith(Before(Loc.T(line)))), $"The squad window has not said '{line}', only: {string.Join(" | ", told)}");
        Report($"two rounds have gone by themselves: {string.Join("/", brought)}, {finds} finds, {lost} losses");
    }

    /// <summary>Works, fights or goes for a find. Nobody controls units and gives orders here.</summary>
    private static bool IsBusy(CharacterRoleProfile unit)
    {
        SquadOrderRunner runner = RunnerOf(unit);
        return runner.Find || runner.Current is Order.Gather or Order.Explore or Order.Attack or Order.Heal or Order.Break;
    }

    /// <summary>Values for UnityEngine.Random that give the shortest plans with everything a scout can find.</summary>
    private static int[] ChancesOf(CorridorSide side, int count)
    {
        var exit = side == CorridorSide.East ? Vector2Int.right : Vector2Int.up;
        RectInt cells = Generator.BaseCells;
        RoundPerks perks = StagedDungeonGenerationManager.NextPerks;
        UnityEngine.Random.State chance = UnityEngine.Random.state;
        int LengthOf(int i)
        {
            UnityEngine.Random.InitState(i);
            var layout = RoundLayout.Generate(UnityEngine.Random.Range(int.MinValue, int.MaxValue), cells, cells.min + cells.size / 2 + exit * (cells.width / 2), exit, RoundLayout.MinLength, perks);
            bool isRich = layout != null && layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Tape) && layout.Rooms.Any(room => room.Kind == RoundLayout.RoomKind.Resources);
            return isRich ? layout.Corridor.Count : int.MaxValue;
        }
        int[] found = Enumerable.Range(0, 1000).Select(i => (i, length: LengthOf(i))).Where(plan => plan.length < int.MaxValue).OrderBy(plan => plan.length).Take(count).Select(plan => plan.i).ToArray();
        UnityEngine.Random.state = chance;
        Require(found.Length == count, $"Only {found.Length} plans fit");
        return found;
    }

    // ===== What holds the next round =====

    /// <summary>ACR-4: three rounds would have begun while the player is busy.</summary>
    private static IEnumerator CheckHeldStart()
    {
        IEnumerator Late() => Until(() => AutoRounds.SecondsLeft <= 8, 8f, () => $"nobody counts to the next round: {AutoRounds.SecondsLeft}");
        IEnumerator Again(string after) => Until(() => AutoRounds.SecondsLeft >= 9 && Rounds.State == RoundState.AtBase, 1.5f, () => $"the count does not begin again after {after}: {AutoRounds.SecondsLeft}, {Rounds.State}");
        IEnumerator Held(string by)
        {
            yield return Until(() => AutoRounds.SecondsLeft == null, 1.5f, () => $"{by} does not hold the count: {AutoRounds.SecondsLeft}");
            for (float end = Time.time + BeforeRound + 1f; Time.time < end;)
            {
                Require(AutoRounds.SecondsLeft == null && Rounds.State == RoundState.AtBase, $"{by} must hold the next round, it is {Rounds.State}, {AutoRounds.SecondsLeft} seconds are left");
                yield return null;
            }
        }

        yield return ReadyForRound();
        RoundWindow window = Object.FindFirstObjectByType<RoundWindow>();
        Toggle[] toggles = window.GetComponentsInChildren<Toggle>(); // four exits, then the conditions
        yield return Late();
        window.GetComponentInChildren<Slider>().value = RoundLayout.MinLength + 2;
        yield return Again("another distance");
        yield return Late();
        toggles[(int)CorridorSide.North].isOn = true;
        yield return Again("another door");
        yield return Late();
        Require(RoundManager.KnowsConditions && toggles[5].interactable, "Two rounds have not killed a boss, there are no conditions to choose");
        toggles[5].isOn = true;
        yield return Again("another condition");

        yield return Late();
        BuilderMode builder = CameraManager.Instance.GetComponent<BuilderMode>();
        builder.Begin(DungeonMaster.Current.PlanOf(MachineType.ScholarTable));
        yield return Held("Placing a thing");
        builder.Cancel();
        yield return Again("placing");

        yield return Late();
        Messages.Show(new MessageBox.Message { Title = "Check", Text = "Check" });
        yield return Held("A message");
        Messages.Answer(false);
        yield return Again("a message");
        Report("the player holds the next round");
    }

    private static readonly SaveSlot.RoundChoice Chosen = new SaveSlot.RoundChoice { Distance = RoundLayout.MinLength + 2, Exit = CorridorSide.North, Conditions = RoundConditions.AngryBoss };

    /// <summary>ACR-10, and the end of ACR-3: the opened slot goes on by itself with the same choice.</summary>
    private static IEnumerator CheckChoiceKept()
    {
        yield return Load(() => Require(Rounds.SwitchSlot(CheckSlot), "The slot was not written"));
        SaveSlot.RoundChoice stored = JsonUtility.FromJson<SaveSlot>(File.ReadAllText(SlotFile)).NextRound;
        Require(stored.Equals(Chosen), $"The slot keeps {stored.Distance} {stored.Exit} {stored.Conditions}");

        RoundWindow window = Object.FindFirstObjectByType<RoundWindow>();
        yield return Wait(1.5f);
        Toggle[] toggles = window.GetComponentsInChildren<Toggle>();
        string marked = string.Join(" ", Enumerable.Range(0, toggles.Length).Where(i => toggles[i].isOn));
        Require((int)window.GetComponentInChildren<Slider>().value == Chosen.Distance && marked == $"{(int)CorridorSide.North} 5", $"The window shows {window.GetComponentInChildren<Slider>().value} cells and the toggles '{marked}' after loading");

        yield return Until(() => Rounds.State == RoundState.Building, BeforeRound + 2f, () => $"the next round does not begin after loading: {AutoRounds.SecondsLeft}, {AutoRounds.Obstacle}");
        Require(Rounds.Distance == Chosen.Distance && Generator.SelectedCorridorSide == Chosen.Exit && Rounds.Conditions == Chosen.Conditions, $"The round is {Rounds.Distance} {Generator.SelectedCorridorSide} {Rounds.Conditions}");
        Report("the slot keeps the choice and the next round has it");
    }

    private static string SlotFile => Path.Combine(Application.persistentDataPath, $"slot{CheckSlot + 1}.json");

    /// <summary>The scene as after the start of the game. The last slot of the player stays selected.</summary>
    private static IEnumerator Load(Action open)
    {
        int lastSlot = PlayerPrefs.GetInt(LastSlotKey, 0);
        open();
        PlayerPrefs.SetInt(LastSlotKey, lastSlot);
        yield return null;
        yield return null;
        yield return Built(RoundState.AtBase, "the base was not loaded");
        OpenWindow();
    }

    // ===== A round with everything in its place =====

    private static Health[] s_enemies;
    private static int s_tribe; // at the start of the round
    private static int s_finds, s_lost; // in the two rounds before

    /// <summary>The whole round is open, nobody is awake in it and nobody of the tribe works by itself.</summary>
    private static IEnumerator StageRound()
    {
        yield return Built(RoundState.Running, "the third round was not built");
        s_tribe = Living.Count;
        foreach (UpgradeType type in Automation.Switches.Where(type => type != UpgradeType.AutoRound)) Automation.Set(type, false);
        FogOfWar.Current.Look(Generator.Layout.Path[0], 10000);
        s_enemies = Rounds.Enemies.Where(enemy => !Rounds.Bosses.Contains(enemy)).ToArray();
        Require(s_enemies.Length >= 2, $"{s_enemies.Length} enemies besides the boss, two are needed");
        foreach (Health enemy in Rounds.Enemies)
        {
            RunnerOf(enemy).enabled = false; // targets
            enemy.gameObject.SetActive(false);
        }
        foreach (RoundFind find in Finds) Object.Destroy(find.gameObject);
        yield return null;
    }

    /// <summary>ACR-8: the open finds nobody guards one after another, then home. Hidden all the way with «Невидимка», without it as on the way into the fog.</summary>
    private static IEnumerator CheckCollecting()
    {
        CharacterRoleProfile[] scouts = Units(CharacterRoleType.Scout);
        foreach (CharacterRoleProfile other in scouts.Skip(1)) RunnerOf(other).enabled = false; // a captive may have been one
        SquadOrderRunner scout = RunnerOf(scouts[0]);
        RoundFind cache = PutFind("_cache", 3), tape = PutFind("_tape", 6);
        cache.Loot = new Price(40);
        RoundFind guarded = PutFind("_cache", Enumerable.Range(7, Generator.Layout.Path.Count - 7).First(cell => (OnPath(cell) - OnPath(6)).magnitude > 11f && (OnPath(cell) - OnPath(3)).magnitude > 11f));
        guarded.Loot = new Price(40);
        Health guard = s_enemies[0];
        guard.gameObject.SetActive(true);
        Put(guard, guarded.transform.position + Vector3.right * 0.5f);
        int cardboard = Stock[0];
        yield return null;

        Automation.Set(UpgradeType.AutomationPanel, true);
        string order = "";
        yield return Until(() =>
        {
            if (scout.Find && !order.EndsWith(scout.Find.Type.ToString())) order += scout.Find.Type.ToString();
            Require(scout.Find != guarded, "A scout must not go to a guarded find: " + Describe());
            if (!scout.Find && scout.Current == Order.None) return !cache && !tape && Rounds.IsAtBase(scouts[0]);
            Require(scout.IsHidden, "With «Невидимка» a scout is hidden on its way to a find and home: " + Describe());
            return false;
        }, 60f, () => $"the scout has not taken two finds and gone home, {order}: " + Describe());
        Require(order == "CacheTape" && guarded && !guarded.IsTaken && Stock[0] == cardboard + 40 && Rounds.Tapes == 1, $"The scout went for '{order}', {Stock[0] - cardboard} cardboard, {Rounds.Tapes} rolls of tape");

        // Nobody can forget an upgrade in the game, so the check takes it away itself.
        var learnt = (UpgradeTree.Node[])Field(Upgrades.Current, "_learnt");
        UpgradeTree.Node stealth = learnt[(int)UpgradeType.Stealth];
        learnt[(int)UpgradeType.Stealth] = null;
        guard.gameObject.SetActive(false);
        yield return Until(() => scout.Find == guarded && Flat(scout, guarded) < 9f, 40f, () => "the scout does not go to the find whose guard is gone: " + Describe());
        Require(!scout.IsHidden, "Nobody hides without «Невидимка»");
        guard.gameObject.SetActive(true);
        Put(guard, scout.transform.position + (guarded.transform.position - scout.transform.position).normalized * 1.5f);
        yield return Until(() => scout.Target == guard, 2f, () => "without «Невидимка» a scout fights the enemy it sees, as on the way into the fog: " + Describe());
        guard.Kill();
        yield return Until(() => !guarded, 30f, () => "the scout does not go on to the find after the fight: " + Describe());
        yield return Until(() => Rounds.IsAtBase(scouts[0]) && scout.Current == Order.None, 40f, () => "the scout is not at home: " + Describe());
        learnt[(int)UpgradeType.Stealth] = stealth;
        Automation.Set(UpgradeType.AutomationPanel, false);
        Require(Rounds.State == RoundState.Running, $"The round must go on, it is {Rounds.State}");
        Report("the scout takes what nobody guards");
    }

    private static RoundFind PutFind(string prefab, int cell) =>
        Object.Instantiate((RoundFind)Field(Generator.GetComponent<RoundContents>(), prefab), OnPath(cell), Quaternion.identity, Generator.RoundRoot);

    /// <summary>ACR-9: to the nearest wounded, beside it until it is whole, to the next one, home. An enemy on the way starts no fight.</summary>
    private static IEnumerator CheckMedic()
    {
        CharacterRoleProfile[] medics = Units(CharacterRoleType.Medic), workers = Units(CharacterRoleType.Worker);
        SquadOrderRunner medic = RunnerOf(medics[0]);
        Require(workers.Length >= 2, "Two workers are needed: " + Describe());
        CharacterRoleProfile near = workers[0], far = workers[1];
        foreach (var (unit, cell) in new[] { (near, 4), (far, 10) })
        {
            RunnerOf(unit).enabled = false; // it would fight or go away
            Put(unit, OnPath(cell));
            Wound(unit, 16f);
        }
        Health enemy = s_enemies[1];
        enemy.gameObject.SetActive(true);
        Put(enemy, OnPath(2));
        float health = enemy.CurrentHealth;
        yield return null;

        Automation.Set(UpgradeType.AutoHeal, true);
        yield return Until(() => medic.Patient == near, Thinks, () => "the medic does not go to the nearest wounded: " + Describe());
        bool IsPeaceful()
        {
            Require(medic.Target == null, "A medic must not start a fight on its way: " + Describe());
            return true;
        }
        yield return Until(() => IsPeaceful() && medic.IsInPlace, 20f, () => "the medic does not come to the wounded: " + Describe());
        // The patient goes away, the medic follows it.
        Put(near, OnPath(7));
        yield return Until(() => IsPeaceful() && !medic.IsInPlace, 1f, () => "the medic does not notice that its patient is gone: " + Describe());
        yield return Until(() => IsPeaceful() && medic.IsInPlace && medic.Patient == near && Flat(medic, near) < 4f, 15f, () => "the medic does not follow its patient: " + Describe());
        yield return Until(() =>
        {
            Require(!TribeMedic.IsWounded(near) || medic.Patient == near && Flat(medic, near) < 5f, "The medic must stay until its patient is whole: " + Describe());
            return IsPeaceful() && !TribeMedic.IsWounded(near);
        }, 20f, () => "the medic does not heal: " + Describe());
        yield return Until(() => IsPeaceful() && medic.Patient == far, Thinks, () => "the medic does not go to the next wounded: " + Describe());
        yield return Until(() => IsPeaceful() && !TribeMedic.IsWounded(far), 30f, () => "the second wounded was not healed: " + Describe());
        yield return Until(() => IsPeaceful() && Rounds.IsAtBase(medics[0]) && medic.Current == Order.None, 40f, () => "the medic does not go home: " + Describe());
        Require(enemy.CurrentHealth == health, "Somebody has hit the enemy on the way of the medic");
        Automation.Set(UpgradeType.AutoHeal, false);
        foreach (CharacterRoleProfile unit in new[] { near, far })
        {
            RunnerOf(unit).enabled = true;
            Put(unit, Generator.CellToWorld(new Vector2Int(2, 0)));
        }
        Report("the medic goes to the wounded");
    }

    private static void Wound(CharacterRoleProfile unit, float wound)
    {
        Health health = unit.Character.CharacterHealth;
        health.SetHealth(health.MaximumHealth - wound);
    }

    // ===== Rounds that do not end or bring nothing =====

    /// <summary>ACR-11: a fighter that beats an enemy it cannot hurt would hold the round for ever.</summary>
    private static IEnumerator CheckGivingUp()
    {
        FieldInfo still = typeof(AutoRounds).GetField("_still", BindingFlags.Instance | BindingFlags.NonPublic);
        AutoRounds counter = Object.FindFirstObjectByType<AutoRounds>();
        int Still() => (int)still.GetValue(counter);

        CharacterRoleProfile[] fighters = Units(CharacterRoleType.Warrior).Concat(Units(CharacterRoleType.Guard)).ToArray(), workers = Units(CharacterRoleType.Worker);
        Health enemy = s_enemies[1];
        enemy.Invulnerable = true;
        Require(RunnerOf(fighters[0]).TryAttack(enemy), "The fighter has refused to attack");
        yield return Until(() => Still() >= 4, 30f, () => $"a round without any change is not noticed, {Still()} s: " + Describe());

        // Somebody recovers: these seconds do not count, but they do not begin the count again either.
        Wound(workers[0], 30f);
        yield return Wait(1.5f);
        int before = Still();
        yield return Wait(5f);
        Require(TribeMedic.IsWounded(workers[0]) && before >= 4 && Still() - before <= 1, $"While somebody recovers the count went from {before} to {Still()}");

        workers[1].GetComponent<CharacterProvider>().TakeControl();
        yield return Wait(Thinks);
        Require(!workers[1].IsAiControlled && Still() == 0, $"The player walks in the dungeon, but {Still()} still seconds are counted");
        CameraManager.Instance.ToggleMode();
        workers[0].Character.CharacterHealth.ResetHealthToMaxHealth();

        // Five minutes are too long for a check.
        yield return Until(() => Still() >= 2, 10f, () => $"the count does not go on after the direct control: {Still()}");
        still.SetValue(counter, BeforeGivingUp - 4);
        float start = Time.time;
        yield return Until(() => Rounds.State != RoundState.Running, 6f, () => $"after five still minutes the tribe is not called home, {Still()} s: " + Describe());
        Require(Rounds.State == RoundState.Returning && Time.time - start > 2.5f && AutoRounds.IsOn, $"The round is {Rounds.State} after {BeforeGivingUp - 4} still seconds and {Time.time - start:0.0} more");
        Require(RunnerOf(fighters[0]).Current == Order.Return, "The fighter must go home too: " + Describe());
        Report("a round that stands still is given up");
    }

    /// <summary>ACR-5, ACR-7: half of the tribe is dead at the beginning of the next round. The slot keeps the summary and how many there were.</summary>
    private static IEnumerator CheckHalfLeft()
    {
        int dead = Living.Count - s_tribe / 2;
        foreach (CharacterRoleProfile unit in Living.OrderBy(Rounds.IsAtBase).Take(dead)) unit.Character.CharacterHealth.Kill();
        yield return Until(() => Rounds.State == RoundState.AtBase, 40f, () => $"the round is {Rounds.State}: " + Describe());
        Require(AutoRounds.IsOn, $"The rounds must stop only before the next one: {AutoRounds.Obstacle}");
        yield return RequireSummary(3, s_finds + 3, s_lost + dead); // the slot was opened again after the second round
        Price brought = AutoRounds.Since.Resources;
        yield return Load(() => Require(Rounds.SwitchSlot(CheckSlot), "The slot was not written"));
        Require(AutoRounds.Since.Resources.Equals(brought), $"The summary of {brought} is {AutoRounds.Since.Resources} after loading");
        yield return RequireStop("остановились: осталась половина племени", BeforeRound + 2f);
        Require(Rounds.State == RoundState.AtBase, $"Half of the tribe has gone to the next round: {Rounds.State}");
        yield return RequireSummary(3, s_finds + 3, s_lost + dead);
        Report($"the rounds stop when {Living.Count} of {s_tribe} are left");
    }

    /// <summary>ACR-5 and the plainest case of ACR-2: nobody has anything to do from the first second, the round brings nothing.</summary>
    private static IEnumerator CheckEmptyRound()
    {
        Switch.isOn = true;
        Require(AutoRounds.IsOn && AutoRounds.Since.Rounds == 0 && AutoRounds.Since.Lost == 0, "The switch must begin the summary again");
        yield return Until(() => Rounds.State == RoundState.Building, BeforeRound + 2f, () => $"half of the tribe that is left does not go on after the player has asked for it: {AutoRounds.Obstacle}");
        yield return Built(RoundState.Running, "the empty round was not built");
        float start = Time.time;
        yield return Until(() => Rounds.State != RoundState.Running, BeforeHome + 3f, () => $"nobody has anything to do and nobody goes home: {AutoRounds.SecondsLeft}. {Describe()}");
        Require(Time.time - start > BeforeHome - 1.5f, $"The tribe was called home after {Time.time - start:0.0} s");
        yield return RequireStop("остановились: кон ничего не принёс", 10f);
        yield return Built(RoundState.AtBase, "the empty round was not closed");
        Report("a round that brings nothing is the last one");
    }

    /// <summary>ACR-5, ACR-6: the defeat is shown in a window even when nobody is there.</summary>
    private static IEnumerator CheckDeadTribe()
    {
        Switch.isOn = true;
        yield return Until(() => Rounds.State == RoundState.Building, BeforeRound + 2f, () => $"the last round does not begin: {AutoRounds.Obstacle}");
        yield return Built(RoundState.Running, "the last round was not built");
        foreach (CharacterRoleProfile unit in Living) unit.Character.CharacterHealth.Kill();
        yield return Until(() => Rounds.State == RoundState.Lost, 20f, () => $"the round goes on without the tribe: {Rounds.State}");
        yield return RequireStop("остановились: всё племя погибло", 1f);
        Require(Messages.IsOpen && Messages.Current.Kind == MessageBox.Kind.Error && AutoRounds.Since.Rounds == 1, "The defeat must open its window");
        Messages.Answer(true);
        yield return Built(RoundState.AtBase, "the lost round was not closed");

        // The first worker is free. It must not go to the dungeon alone.
        Require(DungeonMaster.Current.TryMakeTribesman(CharacterRoleType.Worker), "The first worker was not made");
        for (float end = Time.time + BeforeRound + 2f; Time.time < end;)
        {
            Require(Rounds.State == RoundState.AtBase && !AutoRounds.IsOn, $"The first worker after the defeat has gone away: {Rounds.State}");
            yield return null;
        }
        Require(Status == Loc.T("остановились: всё племя погибло"), $"The reason has gone: '{Status}'");
        Report("the defeat stops the rounds");
    }

    /// <summary>ACR-7: a new game begins the summary again. A slot from before the summary was kept counts its losses from the loading, not from its first day.</summary>
    private static IEnumerator CheckOlderSlot()
    {
        SaveSlot.Current.Automation.Add(nameof(UpgradeType.AutoRound));
        Rounds.SaveProgress();
        SaveSlot.Flush();
        string kept = File.ReadAllText(SlotFile), older = kept.Replace($"\"{nameof(SaveSlot.RoundsInARow)}\"", "\"Unknown\"");
        Require(older != kept && SaveSlot.Current.UnitsLost > 0 && AutoRounds.Since.Rounds == 1, "The slot has nothing to judge the summary by");
        yield return Load(() =>
        {
            Rounds.RestartSlot();
            Require(AutoRounds.Since.Rounds == 0 && AutoRounds.Since.Lost == 0, $"A new game begins with {AutoRounds.Since.Rounds} rounds and {AutoRounds.Since.Lost} losses");
            File.WriteAllText(SlotFile, older);
            SaveSlot.Open(CheckSlot, false);
        });
        yield return Until(() => AutoRounds.SecondsLeft != null, Thinks, () => $"the older slot does not go on: {AutoRounds.Obstacle}");
        Require(AutoRounds.IsOn && SaveSlot.Current.UnitsLost > 0, "The older slot was not opened");
        yield return RequireSummary(0, 0, 0);
        Report("a new game and an older slot begin the summary again");
    }

    // ===== Windows =====

    private static AutomationWindow s_window;

    private static MessageBox Messages => Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);

    private static void OpenWindow()
    {
        s_window = Object.FindFirstObjectByType<AutomationWindow>(FindObjectsInactive.Include);
        Object.FindFirstObjectByType<Desktop>().Open(s_window.GetComponent<DesktopWindow>());
    }

    private static Toggle Switch => s_window.transform.Find("Page/Rows/AutoRound").GetComponent<Toggle>();
    private static string Status => s_window.transform.Find("Page/Rows/AutoRound Status").GetComponent<TMP_Text>().text;
    private static string Texts(Component window) => string.Join("\n", window.GetComponentsInChildren<TMP_Text>().Select(text => text.text));
    /// <summary>The words before the number.</summary>
    private static string Before(string pattern) => pattern.Split('{')[0];

    /// <summary>The switch goes off with this reason in its row.</summary>
    private static IEnumerator RequireStop(string reason, float seconds)
    {
        yield return Until(() => !AutoRounds.IsOn, seconds, () => $"the rounds go on instead of '{reason}': {Rounds.State}, {AutoRounds.SecondsLeft}. {Describe()}");
        yield return Until(() => !Switch.isOn && Status == Loc.T(reason), 2f, () => $"the row says '{Status}' instead of '{reason}', the switch is on: {Switch.isOn}");
    }

    private static IEnumerator RequireSummary(int rounds, int finds, int lost)
    {
        AutoRounds.Tally since = AutoRounds.Since;
        string line = Loc.F("Конов: {0}, находок: {1}, погибло: {2}", rounds, finds, lost);
        yield return Until(() => Texts(s_window).Contains(line) && Texts(s_window).Contains(AutomationWindow.Summary(since)), 2f,
            () => $"the window does not say '{line}', {since.Resources}, {since.Souls} souls: {Texts(s_window)}");
    }

    // ===== Helpers =====

    private static void Report(string text) => Debug.Log($"[AutoRoundsPlayCheck] {Time.time:0} s: {text}");

    private static RoundFind[] Finds => Object.FindObjectsByType<RoundFind>(FindObjectsSortMode.None);

    private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);

    /// <summary>When a sound was heard last, in unscaled time. Only reflection can see it.</summary>
    private static float Started(SoundId id)
    {
        object player = typeof(Sound).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        return (float)Field(((IDictionary)Field(player, "_tracks"))[id], "Started");
    }

    private static string Describe() => $"Seed {Generator.Seed}, {Rounds.EnemiesLeft} enemies. " + string.Join("; ", Tribe.Select(unit =>
    {
        SquadOrderRunner runner = RunnerOf(unit);
        Health health = unit.Character.CharacterHealth;
        return $"{unit.Role} {unit.transform.position:F1} {(runner.IsAutomatic ? "automatic " : "")}{runner.Current}{(runner.IsInPlace ? " in place" : "")}, health {health.CurrentHealth}/{health.MaximumHealth}"
            + $"{(runner.Target ? ", target " + runner.Target.name : "")}{(runner.Find ? ", find " + runner.Find.Type : "")}{(runner.Patient ? ", patient " + runner.Patient.Role : "")}";
    }));
}
