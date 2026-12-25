using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameModes;
using GameResources;
using MoreMountains.TopDownEngine;
using MoreMountains.Tools;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using CorridorSide = StagedDungeonGenerationManager.CorridorSide;
using Object = UnityEngine.Object;
using static PlayCheck;

/// <summary>
/// Plays the orders of the tribe in Play Mode: selection, orders, the menu of a unit, closed doors, recycling.
/// Run it from the menu or with -batchmode -executeMethod SquadOrderPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class SquadOrderPlayCheck
{
    private const string Pending = "RoomHorror.SquadCheck";
    private const int CheckSlot = 98;
    private const float Speed = 4f;

    static SquadOrderPlayCheck() => PlayCheck.Resume(nameof(SquadOrderPlayCheck), CheckSlot, Check(), Speed);

    // A ready tribe: a new game gives one worker only.
    [MenuItem("Tools/Room Horror/Check Squad Orders in Play Mode")]
    public static void Run() => PlayCheck.Start(nameof(SquadOrderPlayCheck), CheckSlot, slot => slot.Squad = new List<CharacterRoleType>
        { CharacterRoleType.Worker, CharacterRoleType.Worker, CharacterRoleType.Warrior, CharacterRoleType.Scout, CharacterRoleType.Scientist });

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;
    private static ManipulatorMode Selection => CameraManager.Instance.GetComponent<ManipulatorMode>();
    private static int Cardboard => CollectedResourcesManager.Instance.GetAmount(DungeonMaster.Currency);
    private static int Stock => Price.Types.Sum(type => CollectedResourcesManager.Instance.GetAmount(type));
    private static StagedDungeonGenerationManager Generator => Object.FindFirstObjectByType<StagedDungeonGenerationManager>();
    private static MessageBox Messages => Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);

    private static SquadOrderRunner Runner(CharacterRoleProfile unit) => unit.GetComponent<SquadOrderRunner>();
    private static CharacterRoleProfile Of(CharacterRoleType role) => Tribe.First(unit => unit.Role == role);

    private static IEnumerator Check()
    {
        CheckSelectionGeometry();
        yield return AtBase();
        yield return Wait(1f);
        Require(Tribe.Count == 5, $"The slot has 5 tribesmen, {Tribe.Count} came");
        Require(CameraManager.Instance.CurrentMode == CameraManager.CameraMode.FreeCamera
            && CameraManager.Instance.stateMachine.CurrentState == FreeCameraStateMachine.FreeCameraState.Manipulator, "The scene must start in free camera, manipulator mode");

        CheckSelection();
        var workers = Tribe.Where(unit => unit.Role == CharacterRoleType.Worker).ToList();
        yield return CheckHeroSelectionList(Selection, workers[0].gameObject, workers[1].gameObject);
        CheckClosedDoors();
        CheckMoveAtBase(workers[0]);

        // Nothing to attack, explore or find at the closed base: the orders are honestly refused.
        yield return Refused(Of(CharacterRoleType.Warrior), "Атаковать ближайшего врага", "Врагов не видно");
        yield return Refused(Of(CharacterRoleType.Scout), "Разведать ближайший туман", "Тумана, до которого можно дойти, нет");
        yield return Refused(Of(CharacterRoleType.Scientist), "Идти к ближайшей находке", "Находок не видно");
        yield return Refused(workers[0], "Найти и добывать ресурс", "Ресурсов не видно, искать негде");

        Require(RoundManager.Instance.StartRound(20, CorridorSide.East), "The round was not started");
        yield return Built(RoundManager.RoundState.Running, "the round was not built");
        yield return Wait(1f);
        // Only the orders of the tribe are checked, enemies stand still.
        foreach (var enemy in Object.FindObjectsByType<SquadOrderRunner>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (enemy.gameObject.layer == SquadOrderRunner.HostileLayer) enemy.enabled = false;

        yield return CheckExplore();
        yield return CheckProspect(workers);
        yield return CheckFindAndGather(workers);
        yield return CheckClickedFinds(workers[0]);
        yield return CheckControl(workers);
        yield return CheckAttack();
        yield return CheckReturn();
        yield return CheckNameAndProperties(workers[0]);
        yield return CheckRecycle();
    }

    // ===== Selection =====

    private static void CheckSelection()
    {
        var selector = Selection;
        selector.Select(Tribe[0].gameObject);
        Require(selector.SelectedUnits.Count == 1 && selector.SelectedUnits[0] == Tribe[0].gameObject, "One unit is not selected");
        selector.SelectTribe();
        Require(selector.SelectedUnits.Count == Tribe.Count, $"The whole tribe is {Tribe.Count}, selected {selector.SelectedUnits.Count}");

        // The frame goes from a given corner to the pointer, the pointer of a batch run cannot be moved.
        selector.ClearSelection();
        var camera = Camera.main;
        Vector2 pointer = Input.mousePosition;
        var corner = new Vector2(pointer.x > Screen.width / 2f ? -Screen.width : Screen.width * 2f, pointer.y > Screen.height / 2f ? -Screen.height : Screen.height * 2f);
        Rect frame = ManipulatorMode.BuildScreenSelectionRect(corner, pointer);
        int inside = Tribe.Count(unit => ManipulatorMode.ScreenSelectionContains(frame, camera.WorldToScreenPoint(unit.transform.position)));
        typeof(ManipulatorMode).GetField("_boxSelectStart", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(selector, (Vector3)corner);
        typeof(ManipulatorMode).GetMethod("PerformBoxSelection", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(selector, null);
        Require(inside > 0 && selector.SelectedUnits.Count == inside, $"The frame holds {inside} units, selected {selector.SelectedUnits.Count}");
        selector.ClearSelection();
    }

    // ===== Orders at the closed base =====

    private static void CheckClosedDoors()
    {
        var doors = Object.FindObjectsByType<BaseDoor>(FindObjectsSortMode.None);
        Require(doors.Length == 4 && doors.All(door => !door.IsOpening), "All 4 doors of the base must be closed");
        var unit = Tribe[0];
        foreach (var door in doors)
        {
            Vector3 outward = door.transform.position - RoundManager.Instance.Base.center;
            outward = Mathf.Abs(outward.x) > Mathf.Abs(outward.z) ? Vector3.right * Mathf.Sign(outward.x) : Vector3.forward * Mathf.Sign(outward.z);
            Vector3 beyond = door.transform.position + outward * 6f;
            beyond.y = unit.transform.position.y;
            Require(!Runner(unit).TryMove(beyond), $"A unit has accepted to go through the closed door at {door.transform.position}");
        }
    }

    private static void CheckMoveAtBase(CharacterRoleProfile worker)
    {
        var runner = Runner(worker);
        Require(!runner.TryMove(new Vector3(99999, 0, 99999)), "Unreachable destination accepted");
        NavMesh.SamplePosition(worker.transform.position, out var hit, 4f, NavMesh.AllAreas);
        Require(NavMesh.FindClosestEdge(hit.position, out var edge, NavMesh.AllAreas),
            "Could not find a NavMesh edge for the movement projection check");
        var path = worker.Character.FindAbility<CharacterPathfinder3D>();
        float projection = Mathf.Max(1.75f, path.ClosestPointThreshold * 0.75f);
        Require(runner.TryMove(edge.position + edge.normal * projection), "Move order near a NavMesh edge must project to a reachable destination");
        runner.CancelOrder();
    }

    // ===== Orders in the round =====

    private static IEnumerator CheckExplore()
    {
        var scout = Of(CharacterRoleType.Scout);
        int open = FogOfWar.Current.OpenCells;
        yield return Accepted(scout, "Разведать ближайший туман");
        Require(Runner(scout).Current == SquadOrderRunner.Order.Explore, "The scout does not explore");
        yield return Until(() => FogOfWar.Current.OpenCells > open + 3, 40f, () => "the scout opens no fog: " + Describe(scout));
        Runner(scout).CancelOrder();
    }

    private static IEnumerator CheckProspect(List<CharacterRoleProfile> workers)
    {
        int stock = Stock;
        Selection.ClearSelection();
        foreach (var worker in workers) Add(worker);
        yield return Accepted(workers[0], "Найти и добывать ресурс"); // the other selected worker gets it too
        Require(Selection.Feedback == Loc.F("Приказ принят: {0} из {1}", 2, 2), $"Both selected workers must get the order of the menu: {Selection.Feedback}");
        yield return Until(() => Stock > stock, 120f, () => "the workers bring nothing: " + string.Join("; ", workers.Select(Describe)));
    }

    private static IEnumerator CheckFindAndGather(List<CharacterRoleProfile> workers)
    {
        foreach (var unit in Tribe) Runner(unit).CancelOrder();
        FogOfWar.Current.Look(Generator.Layout.Path[0], 10000);
        yield return Wait(0.5f);

        // The nearest find of a random round can be a map or a guarded cage, this step is about the blueprint.
        foreach (var find in Object.FindObjectsByType<RoundFind>(FindObjectsSortMode.None))
            if (find.Type != RoundFind.Kind.Blueprint) Object.Destroy(find.gameObject);
        yield return null;

        var scientist = Of(CharacterRoleType.Scientist);
        yield return Accepted(scientist, "Идти к ближайшей находке");
        yield return Until(() => DungeonMaster.IsKnown(MachineType.ScholarTable), 60f, () => "the scientist does not reach the blueprint: " + Describe(scientist));
        CloseMessages();

        // The right click on a resource: the same method the click calls.
        var node = Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Where(n => n.CanBeGathered)
            .OrderBy(n => Vector3.Distance(n.transform.position, workers[0].transform.position)).First();
        Selection.ClearSelection();
        foreach (var worker in workers) Add(worker);
        Dispatch(node, null);
        Require(Selection.LastAcceptedOrderCount == 2, $"Both workers must take a resource, {Selection.LastAcceptedOrderCount} did");
        Require(!Runner(Of(CharacterRoleType.Warrior)).TryGather(node), "A warrior must not gather");

        // Control of one worker from its menu cancels only its own order.
        yield return Choose(workers[0], "Управлять самому");
        Require(!CameraManager.Instance.IsFreeCameraActive && CharactersCoordinator.Instance.CurrentPlayer.gameObject == workers[0].gameObject, "The menu does not give control of the unit");
        yield return null;
        Require(!workers[0].HasActiveTask && Runner(workers[1]).Current == SquadOrderRunner.Order.Gather, $"Direct control must cancel the order of this unit only: it has a task {workers[0].HasActiveTask}, the other is {Describe(workers[1])}");
        CameraManager.Instance.ToggleMode();
        yield return null;
        Require(Selection.SelectedUnits.Contains(workers[0].gameObject) && Selection.SelectedUnits.Contains(workers[1].gameObject), "The selection is lost after direct control");

        // A move order of the whole tribe.
        Selection.SelectTribe();
        var start = workers[0].transform.position;
        // Its work may have ended at the very place it is sent to.
        Selection.OrderMoveTo(Generator.Layout.Path.Skip(2).Select(cell => Generator.CellToWorld(cell)).First(place => Vector3.Distance(place, start) > 2.5f));
        Require(Selection.LastAcceptedOrderCount == Tribe.Count, $"{Selection.LastAcceptedOrderCount} of {Tribe.Count} accept to walk");
        yield return Until(() => Vector3.Distance(workers[0].transform.position, start) > 1f, 10f, () => "the order is accepted but nobody walks: " + Describe(workers[0]));
    }

    // A map and a captive are taken by someone who has come, a click from afar only tells what to do.
    private static IEnumerator CheckClickedFinds(CharacterRoleProfile unit)
    {
        foreach (var other in Tribe) Runner(other).CancelOrder();
        var layout = Generator.Layout;
        Vector3 place = layout.Path.Select(cell => Generator.CellToWorld(cell))
            .Where(cell => Tribe.All(other => Vector3.Distance(other.transform.position, cell) > 4f))
            .OrderBy(cell => Vector3.Distance(unit.transform.position, cell)).First();

        RoundFind captive = Put("Captive", place);
        captive.IsGuarded = () => true;
        yield return null;
        Click(captive.transform.position + Vector3.up, "PerformClickSelection");
        Require(!captive.IsTaken && Selection.Feedback == Loc.T("Клетку стерегут враги"), $"The click on a guarded cage says '{Selection.Feedback}'");
        captive.IsGuarded = () => false;
        int count = Tribe.Count;
        Click(captive.transform.position + Vector3.up, "PerformClickSelection");
        Require(!captive.IsTaken && Tribe.Count == count && Selection.Feedback == Loc.T(SendSomebody), $"The click on a cage from afar: taken {captive.IsTaken}, says '{Selection.Feedback}'");
        Selection.Select(unit.gameObject);
        Click(captive.transform.position + Vector3.up, "OrderAtPointer");
        Require(Selection.LastAcceptedOrderCount == 1 && Runner(unit).Current == SquadOrderRunner.Order.Move, $"The right click on the cage: accepted {Selection.LastAcceptedOrderCount}, order {Runner(unit).Current}");
        Runner(unit).CancelOrder();
        Object.Destroy(captive.gameObject);

        RoundFind map = Put("Map", place);
        yield return null;
        Click(map.transform.position, "PerformClickSelection");
        Require(!map.IsTaken && Selection.Feedback == Loc.T(SendSomebody), $"The click on a map from afar: taken {map.IsTaken}, says '{Selection.Feedback}'");
        Selection.Select(unit.gameObject);
        Click(map.transform.position, "OrderAtPointer");
        yield return Until(() => map.IsTaken, 20f, () => "the unit does not take the map it was sent to: " + Describe(unit));
        yield return null;
        CloseMessages();
    }

    private const string SendSomebody = "Выберите юнита и щёлкните сюда правой кнопкой";

    private static RoundFind Put(string find, Vector3 place) =>
        Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundFind>($"Assets/Prefabs/Finds/{find}.prefab"), place, Quaternion.identity, Generator.RoundRoot);

    /// <summary>The pointer of a batch run cannot be moved, so the camera is: the place gets under the pointer until the end of the frame.</summary>
    private static void Click(Vector3 place, string handler)
    {
        Transform camera = CameraManager.Instance.mainCamera.transform;
        Ray ray = CameraManager.Instance.mainCamera.ScreenPointToRay(Input.mousePosition);
        new Plane(Vector3.up, place).Raycast(ray, out float distance);
        camera.position += place - ray.GetPoint(distance);
        CameraManager.Instance.PointerRaycast(out RaycastHit hit);
        Require(hit.collider && hit.collider.GetComponentInParent<RoundFind>(), $"The pointer is over {(hit.collider ? hit.collider.name : "nothing")} instead of a find");
        typeof(ManipulatorMode).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Selection, null);
    }

    // ===== Control of one unit =====

    private static IEnumerator CheckControl(List<CharacterRoleProfile> workers)
    {
        CameraManager cameras = CameraManager.Instance;
        CharactersCoordinator coordinator = CharactersCoordinator.Instance;
        InputManager input = InputManager.Instance;
        var first = workers[0].GetComponent<CharacterProvider>();
        var second = workers[1].GetComponent<CharacterProvider>();
        if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>(); // a batch run has no devices
        if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
        EventSystem.current.SendMessage("OnApplicationFocus", true); // without the focus the windows do not look at the pointer
        EventSystem.current.currentInputModule.inputOverride = EventSystem.current.gameObject.AddComponent<Pointer>();

        // The menu gives control of its own unit, also when another one is controlled.
        yield return Choose(workers[0], "Управлять самому");
        Require(cameras.IsCharacterModeActive && coordinator.CurrentPlayer == first, "The menu does not give control of the first unit");
        yield return Choose(workers[1], "Управлять самому");
        Require(cameras.IsCharacterModeActive && coordinator.CurrentPlayer == second, $"The menu of the second unit: mode {cameras.CurrentMode}, controlled {coordinator.CurrentPlayer}");
        yield return Choose(workers[0], "Управлять самому");

        // F4 takes the selected unit in every mode of the strategy, not the last controlled one.
        foreach (var state in new[] { FreeCameraStateMachine.FreeCameraState.None, FreeCameraStateMachine.FreeCameraState.Builder, FreeCameraStateMachine.FreeCameraState.Manipulator })
        {
            yield return Press(Key.F4);
            Require(cameras.IsFreeCameraActive, "F4 does not go back to the strategy");
            coordinator.SetPlayer(first);
            coordinator.SetAllToAI();
            Selection.Select(second.gameObject);
            cameras.stateMachine.SetState(state);
            yield return Press(Key.F4);
            Require(cameras.IsCharacterModeActive && coordinator.CurrentPlayer == second, $"F4 in the mode {state}: mode {cameras.CurrentMode}, controlled {coordinator.CurrentPlayer}");
        }

        // A door shown to somebody who walks by himself must not pull the camera later.
        cameras.Show(second.transform.position + new Vector3(40f, 0f, 40f));
        yield return Wait(0.5f);
        yield return Press(Key.F4);
        yield return Wait(1f);
        Require(Vector3.ProjectOnPlane(cameras.GetTargetPosition() - second.transform.position, Vector3.up).magnitude < 3f, $"The camera has left the unit at {second.transform.position} for {cameras.GetTargetPosition()}");
        yield return Press(Key.F4);

        // Escape is the pause button of TopDown Engine, the game has no such pause.
        input.PauseButtonDown();
        coordinator.CurrentPlayer.SendMessage("Update"); // before the button goes from "down" to "pressed" at the end of the frame
        Require(!GameManager.Instance.Paused, "Escape has paused the game");

        // Text and windows: nothing gets to the unit, nothing stays pressed.
        Require(input.InputDetectionActive, "The controlled unit gets no input");
        Messages.Show(new MessageBox.Message { Title = "Check", Text = "Check", Input = "wasd" });
        HoldAll(input);
        yield return null;
        yield return null;
        Require(IsSilent(input), "The unit gets the keys while a message is open: " + State(input));
        Messages.Answer(true);
        yield return null;
        Require(input.InputDetectionActive, "The unit gets no input after the message");

        GameObject window = Cover();
        yield return null;
        yield return null;
        Require(EventSystem.current.IsPointerOverGameObject(), "The pointer is not over the window of the check");
        Require(input.InputDetectionActive, "The pointer over a window must not stop the unit without a press");
        HoldAll(input);
        yield return Hold(MouseButton.Left, 100f);
        Object.Destroy(window);
        yield return null;
        yield return null;
        Require(IsSilent(input), "The press on a window gets to the unit: " + State(input));
        yield return Hold(null, 100f);
        Require(input.InputDetectionActive, "The unit gets no input after the press on a window");

        // The same for the drag of the camera by the middle button.
        yield return Press(Key.F4);
        var desktop = Object.FindFirstObjectByType<Desktop>().GetComponent<GraphicRaycaster>();
        desktop.enabled = false; // its windows can be anywhere
        window = Cover();
        yield return null;
        yield return null;
        yield return Drag(window, false);
        yield return Drag(null, true);
        desktop.enabled = true;
        Object.Destroy(EventSystem.current.GetComponent<Pointer>());
    }

    private static IEnumerator Drag(GameObject window, bool moves)
    {
        Vector3 before = CameraManager.Instance.GetTargetPosition();
        yield return Hold(MouseButton.Middle, 100f);
        if (window) Object.Destroy(window);
        yield return null;
        yield return null;
        yield return Hold(MouseButton.Middle, 110f);
        yield return Hold(null, 110f);
        bool moved = CameraManager.Instance.GetTargetPosition() != before;
        Require(moved == moves, moves ? "The middle button does not drag the camera" : "A press on a window drags the camera");
    }

    // Keys and buttons in the new input system. The old one, which the units and windows read, cannot be driven from code.
    private static IEnumerator Press(Key key)
    {
        yield return Feed(Keyboard.current, new KeyboardState(key));
        Require(Keyboard.current[key].isPressed, $"{key} is not pressed");
        yield return Feed(Keyboard.current, new KeyboardState());
    }

    private static IEnumerator Hold(MouseButton? button, float place)
    {
        var state = new MouseState { position = new Vector2(place, place) };
        if (button.HasValue) state = state.WithButton(button.Value);
        yield return Feed(Mouse.current, state);
        Require(Mouse.current.position.ReadValue() == state.position && Mouse.current.leftButton.isPressed == (button == MouseButton.Left), "The mouse does not move");
    }

    /// <summary>A batch run drops queued events, so the state is written right where the game would get them: before Update of the next frame.</summary>
    private static IEnumerator Feed<TState>(InputDevice device, TState state) where TState : struct
    {
        void Write()
        {
            if (InputState.currentUpdateType != InputUpdateType.Dynamic) return;
            InputSystem.onAfterUpdate -= Write;
            InputState.Change(device, state);
        }

        InputSystem.onAfterUpdate += Write;
        yield return null;
    }

    /// <summary>The windows follow the mouse of the new input system, like the camera.</summary>
    private sealed class Pointer : BaseInput
    {
        public override bool mousePresent => true;
        public override Vector2 mousePosition => Mouse.current.position.ReadValue();
    }

    private static GameObject Cover()
    {
        var cover = new GameObject("Window of the check", typeof(Canvas), typeof(GraphicRaycaster), typeof(Image));
        cover.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        return cover;
    }

    private static readonly FieldInfo Movement = typeof(InputManager).GetField("_primaryMovement", BindingFlags.Instance | BindingFlags.NonPublic);

    private static void HoldAll(InputManager input)
    {
        Movement.SetValue(input, Vector2.up);
        input.ShootButtonPressed();
    }

    private static bool IsSilent(InputManager input) =>
        !input.InputDetectionActive && input.PrimaryMovement == Vector2.zero && input.ShootButton.State.CurrentState == MMInput.ButtonStates.Off;

    private static string State(InputManager input) => $"detection {input.InputDetectionActive}, movement {input.PrimaryMovement}, attack {input.ShootButton.State.CurrentState}";

    private static IEnumerator CheckAttack()
    {
        foreach (var unit in Tribe) Runner(unit).CancelOrder();
        var warrior = Of(CharacterRoleType.Warrior);
        var enemies = Object.FindObjectsByType<SquadOrderRunner>(FindObjectsSortMode.None)
            .Where(unit => unit.gameObject.layer == SquadOrderRunner.HostileLayer).Select(unit => unit.GetComponent<Health>()).Where(health => health.CurrentHealth > 0).ToList();
        Require(enemies.Count > 0, "There are no enemies in the open round");
        Health nearest = enemies.OrderBy(enemy => (enemy.transform.position - warrior.transform.position).sqrMagnitude).First();
        float health = nearest.CurrentHealth;

        yield return Accepted(warrior, "Атаковать ближайшего врага");
        var target = (Health)typeof(SquadOrderRunner).GetField("_enemy", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Runner(warrior));
        // The warrior may have started a fight by itself before the click, the menu replaces it with the nearest one.
        Require(target == nearest, $"The warrior attacks {(target ? target.name : "nobody")} instead of the nearest {nearest.name}");
        yield return Until(() => nearest.CurrentHealth < health, 60f, () => "the warrior does not hurt the enemy: " + Describe(warrior));

        // The right click on an enemy.
        Runner(warrior).CancelOrder();
        Selection.Select(warrior.gameObject);
        Dispatch(null, enemies.First(enemy => enemy.CurrentHealth > 0));
        Require(Selection.LastAcceptedOrderCount == 1, "The attack order of the right click is refused");

        // Three others stand shoulder to shoulder and close the corridor before the enemy. Nobody helps the warrior.
        foreach (var unit in Tribe) Runner(unit).enabled = unit == warrior;
        List<Vector2Int> path = Generator.Layout.Path;
        int straight = Enumerable.Range(1, path.Count - 2).First(i => path[i + 1] - path[i] == path[i] - path[i - 1]);
        Vector3 middle = Generator.CellToWorld(path[straight]), ahead = Generator.CellToWorld(path[straight + 1]) - middle, side = Vector3.Cross(Vector3.up, ahead.normalized);
        foreach (Health enemy in enemies.Where(enemy => enemy)) enemy.gameObject.SetActive(false);
        PlayCheck.Put(warrior, middle - ahead);
        yield return Wait(1f); // it stands firm
        GameObject ambush = AddEnemies(middle + ahead, middle - ahead * 1.4f, middle - side, middle, middle + side);
        foreach (var each in ambush.GetComponentsInChildren<SquadOrderRunner>()) each.enabled = false;
        Health behind = ambush.GetComponentsInChildren<Health>()[0], neighbour = ambush.GetComponentsInChildren<Health>()[1];
        yield return null;
        // The new order comes right after a blow, while the weapon still holds the warrior: the neighbour is in reach, but not in the way.
        Require(Runner(warrior).TryAttack(neighbour), "The warrior has refused to attack its neighbour");
        yield return Until(() => neighbour.CurrentHealth < neighbour.MaximumHealth, 10f, () => "the warrior does not hit its neighbour: " + Describe(warrior));
        yield return Wait(0.5f); // the blow has thrown it back
        PlayCheck.Put(neighbour, warrior.transform.position - ahead * 0.4f);
        health = neighbour.CurrentHealth;
        Require(Runner(warrior).TryAttack(behind), "The warrior has refused to attack");
        yield return Until(() => behind.CurrentHealth < behind.MaximumHealth, 20f, () => "the warrior does not cut its way to the enemy: " + Describe(warrior));
        Require(Runner(warrior).IsSentTo(behind), "The warrior has lost its order: " + Describe(warrior));
        Require(neighbour.CurrentHealth == health, $"The warrior has hit an enemy that was not in its way, {neighbour.CurrentHealth} of {health} are left: " + Describe(warrior));
        Object.Destroy(ambush);
        foreach (var unit in Tribe) Runner(unit).enabled = true;
    }

    private static IEnumerator CheckReturn()
    {
        Selection.SelectTribe();
        Selection.OrderReturn();
        Require(Selection.LastAcceptedOrderCount == Tribe.Count, $"{Selection.LastAcceptedOrderCount} of {Tribe.Count} accept to go home");
        yield return Until(() => RoundManager.Instance.TribeAtBase == Tribe.Count, 90f, () => "not everyone came home: " + string.Join("; ", Tribe.Select(Describe)));
        Selection.ClearSelection();
    }

    // ===== Name, properties, recycling =====

    private static IEnumerator CheckNameAndProperties(CharacterRoleProfile unit)
    {
        CloseMessages();
        yield return Choose(unit, "Переименовать...");
        Require(Messages.IsOpen && Messages.Current.InputLimit == 16, "No line of 16 letters for the name");
        ((TMP_InputField)typeof(MessageBox).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Messages)).text = "Коробок";
        Messages.Answer(true);
        Require(unit.DisplayName == "Коробок" && SaveSlot.Current.Names.Contains("Коробок"), $"The name is not kept in the slot: {unit.DisplayName}");

        yield return Choose(unit, "Свойства");
        Require(Messages.IsOpen && Messages.Current.Title == Loc.F("Свойства: {0}", "Коробок"), "No properties window");
        string text = Messages.Current.Text;
        Require(text.Contains(Loc.T("Рабочий")) && text.Contains(Loc.F("Урон: {0}", Runner(unit).Damage))
            && text.Contains(Loc.F("Здоровье: {0:0} из {1:0}", unit.Character.CharacterHealth.CurrentHealth, unit.Character.CharacterHealth.MaximumHealth)),
            "The properties differ from the unit: " + text);
        CloseMessages();
    }

    private static IEnumerator CheckRecycle()
    {
        var unit = Tribe.Last();
        int count = Tribe.Count, cardboard = Cardboard, price = DungeonMaster.RecyclePrice(unit.Role);
        yield return Choose(unit, "Утилизировать...");
        Require(Messages.IsOpen && Messages.Current.Kind == MessageBox.Kind.Question, "Recycling must ask first");
        Messages.Answer(false);
        Require(Tribe.Count == count && Cardboard == cardboard, "A refused recycling has changed something");

        yield return Choose(unit, "Утилизировать...");
        Messages.Answer(true);
        yield return null;
        Require(Tribe.Count == count - 1 && !unit && Cardboard == cardboard + price, $"The unit must go and give back {price} cardboard, got {Cardboard - cardboard}");

        // Warriors are left, but the last worker stays: the next one would be free.
        // He becomes the last one while the question is open.
        var worker = Of(CharacterRoleType.Worker);
        yield return Choose(worker, "Утилизировать...");
        foreach (var extra in Tribe.Where(other => other != worker && other.Role == CharacterRoleType.Worker).ToList()) Require(DungeonMaster.Current.TryRecycle(extra), "A worker was not recycled");
        Messages.Answer(true);
        Require(Tribe.Count > 1 && Tribe.Contains(worker) && Selection.Feedback == Loc.T("Поздно: погиб или остался последним"), $"The last worker must stay with a word why, got '{Selection.Feedback}'");
        foreach (var other in Tribe.Where(other => other != worker).ToList()) Require(DungeonMaster.Current.TryRecycle(other), "A tribesman was not recycled");
        yield return null;
        Selection.ClearSelection();
        Menu.Open(worker);
        yield return null;
        Require(!Row("Утилизировать...").interactable && !DungeonMaster.Current.TryRecycle(worker) && Tribe.Count == 1, "The last tribesman must stay");
        Menu.GetComponent<PopupMenu>().Close();
    }

    // ===== Menu of a unit =====

    private static UnitMenu Menu => Object.FindFirstObjectByType<UnitMenu>(FindObjectsInactive.Include);

    private static Button Row(string caption)
    {
        Button row = Menu.GetComponentsInChildren<Button>(true).FirstOrDefault(button => button.name == Loc.T(caption));
        Require(row, $"The menu of the unit has no command '{caption}'");
        return row;
    }

    private static IEnumerator Choose(CharacterRoleProfile unit, string caption)
    {
        Menu.Open(unit);
        yield return null; // the rows of the last menu are gone
        Button row = Row(caption);
        Require(row.interactable, $"The command '{caption}' is grey");
        row.onClick.Invoke();
    }

    private static IEnumerator Accepted(CharacterRoleProfile unit, string caption)
    {
        yield return Choose(unit, caption);
        string start = Loc.T("Приказ принят: {0} из {1}").Split('{')[0];
        Require(Selection.Feedback != null && Selection.Feedback.StartsWith(start), $"'{caption}' is refused: {Selection.Feedback}");
    }

    private static IEnumerator Refused(CharacterRoleProfile unit, string caption, string answer)
    {
        Selection.Select(unit.gameObject);
        yield return Choose(unit, caption);
        Require(Selection.Feedback == Loc.T(answer) && Runner(unit).Current == SquadOrderRunner.Order.None,
            $"'{caption}' must be refused with '{answer}', got '{Selection.Feedback}', order {Runner(unit).Current}");
    }

    private static void CloseMessages()
    {
        while (Messages.IsOpen) Messages.Answer(false);
    }

    private static void Add(CharacterRoleProfile unit) =>
        typeof(ManipulatorMode).GetMethod("AddToSelection", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Selection, new object[] { unit.gameObject });

    private static void Dispatch(ResourceNode node, Health enemy) =>
        typeof(ManipulatorMode).GetMethod("Dispatch", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(Selection, new object[] { node ? node.transform.position : enemy.transform.position, node, enemy, false });

    private static IEnumerator CheckHeroSelectionList(ManipulatorMode selector, GameObject worker, GameObject partner)
    {
        var list = GameObject.Find("HeroSelectionList");
        Require(list, "HeroSelectionList is missing from the scene");

        var viewType = Type.GetType("HeroSelectionListView, Assembly-CSharp");
        Require(viewType != null, "HeroSelectionListView type is missing");
        Require(list.GetComponent(viewType), "HeroSelectionListView is not attached to HeroSelectionList");
        Require(ActiveChildCount(list.transform) == 0, "HeroSelectionList displays a template while selection is empty");

        var templateAvatar = list.GetComponentsInChildren<Image>(true).First(image => image.name == "AvatarFront");
        var fallbackPortrait = templateAvatar.sprite;
        var portraitTexture = new Texture2D(1, 1);
        var workerPortrait = Sprite.Create(portraitTexture, new Rect(0, 0, 1, 1), Vector2.one * 0.5f);
        typeof(CharacterRoleProfile).GetField("_portrait", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.SetValue(worker.GetComponent<CharacterRoleProfile>(), workerPortrait);

        selector.SendMessage("AddToSelection", worker);
        yield return null;
        Require(ActiveChildCount(list.transform) == 1, "Selecting one hero must display one card");
        var workerCard = FindCard(list.transform, worker);
        Require(workerCard, "Hero card must be bound to the selected hero");
        Require(FindAvatar(workerCard).sprite == workerPortrait, "Hero card must display the bound hero portrait");

        var workerHealth = worker.GetComponent<Character>().CharacterHealth;
        workerHealth.SetHealth(workerHealth.MaximumHealth * 0.5f);
        var healthBar = workerCard.GetComponentInChildren<MMProgressBar>(true);
        float healthDeadline = Time.realtimeSinceStartup + 2f;
        // Not a half all the time: the base heals the wounded.
        bool Follows() => Mathf.Abs(healthBar.BarProgress - workerHealth.CurrentHealth / workerHealth.MaximumHealth) < 0.01f;
        while (!Follows() && Time.realtimeSinceStartup < healthDeadline)
            yield return null;
        Require(Follows() && healthBar.BarProgress < 0.7f,
            $"Hero card must react to general health changes: the bar shows {healthBar.BarProgress:0.00}, the health is {workerHealth.CurrentHealth} of {workerHealth.MaximumHealth}");

        selector.SendMessage("AddToSelection", partner);
        yield return null;
        Require(ActiveChildCount(list.transform) == 2, "Selecting two heroes must display two cards");
        Require(FindCard(list.transform, worker) && FindCard(list.transform, partner), "Each selected hero must have exactly one bound card");

        selector.SetPrimarySelection(partner);
        yield return null;
        Require(FindCard(list.transform, partner).IsPrimary, "Primary hero card must be highlighted");
        Require(!FindCard(list.transform, worker).IsPrimary, "Only the primary hero card may be highlighted");

        var remove = typeof(ManipulatorMode).GetMethod("RemoveFromSelection", BindingFlags.Instance | BindingFlags.Public);
        Require(remove != null, "ManipulatorMode.RemoveFromSelection is missing");
        remove.Invoke(selector, new object[] { worker });
        yield return null;
        Require(ActiveChildCount(list.transform) == 1, "Removing one hero must remove only its card");
        Require(FindCard(list.transform, partner), "Removing one hero must preserve the other hero card");

        selector.ClearSelection();
        yield return null;
        Require(ActiveChildCount(list.transform) == 0, "Clearing selection must clear HeroSelectionList");

        selector.SendMessage("AddToSelection", worker);
        yield return null;
        Require(FindAvatar(FindCard(list.transform, worker)).sprite == workerPortrait, "Pooled card must display the current hero portrait");
        selector.ClearSelection();
        selector.SendMessage("AddToSelection", partner);
        yield return null;
        Require(FindAvatar(FindCard(list.transform, partner)).sprite == fallbackPortrait,
            "Pooled card must reset the previous hero portrait when the next hero has no portrait");
        selector.ClearSelection();
        Object.Destroy(workerPortrait);
        Object.Destroy(portraitTexture);
    }

    private static void CheckSelectionGeometry()
    {
        var buildRect = typeof(ManipulatorMode).GetMethod("BuildScreenSelectionRect", BindingFlags.Public | BindingFlags.Static);
        var contains = typeof(ManipulatorMode).GetMethod("ScreenSelectionContains", BindingFlags.Public | BindingFlags.Static);
        Require(buildRect != null, "ManipulatorMode.BuildScreenSelectionRect is missing");
        Require(contains != null, "ManipulatorMode.ScreenSelectionContains is missing");

        var forward = (Rect)buildRect.Invoke(null, new object[] { new Vector2(10f, 20f), new Vector2(110f, 220f) });
        var reverse = (Rect)buildRect.Invoke(null, new object[] { new Vector2(110f, 220f), new Vector2(10f, 20f) });
        Require(forward == reverse && forward == new Rect(10f, 20f, 100f, 200f),
            "Screen selection rectangle must support dragging in every direction");
        Require((bool)contains.Invoke(null, new object[] { forward, new Vector2(110f, 220f) }),
            "Screen selection rectangle must include its upper-right border");
        Require(!(bool)contains.Invoke(null, new object[] { forward, new Vector2(111f, 220f) }),
            "Screen selection rectangle must reject points outside its bounds");
    }

    private static int ActiveChildCount(Transform parent)
    {
        int count = 0;
        for (int i = 0; i < parent.childCount; i++)
            if (parent.GetChild(i).gameObject.activeSelf) count++;
        return count;
    }

    private static HeroSelectionItemView FindCard(Transform parent, GameObject unit)
    {
        for (int i = 0; i < parent.childCount; i++)
        {
            var card = parent.GetChild(i).GetComponent<HeroSelectionItemView>();
            if (card != null && card.gameObject.activeSelf && card.Unit == unit) return card;
        }
        return null;
    }

    private static Image FindAvatar(HeroSelectionItemView card) =>
        card.GetComponentsInChildren<Image>(true).First(image => image.name == "AvatarFront");

    // ===== Helpers =====

    private static string Describe(CharacterRoleProfile unit) =>
        $"{unit.Role} {unit.transform.position} {Runner(unit).Current}, cargo {(unit.Gatherer ? unit.Gatherer.Cargo : 0)}";
}
