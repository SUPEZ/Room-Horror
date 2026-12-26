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
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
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
        yield return CheckStroll(workers[0], workers[1]);

        // Nothing to attack, explore or find at the closed base: the orders are honestly refused.
        yield return Refused(Of(CharacterRoleType.Warrior), "Атаковать ближайшего врага", "Врагов не видно");
        yield return Refused(Of(CharacterRoleType.Scout), "Разведать ближайший туман", "Тумана, до которого можно дойти, нет");
        yield return Refused(Of(CharacterRoleType.Scientist), "Идти к ближайшей находке", "Находок не видно");
        yield return Refused(workers[0], "Найти и добывать ресурс", "Ресурсов не видно, искать негде");

        UnityEngine.Random.InitState(1); // the same round every time: its first deep room is behind two bends and a doorway, see CheckCrowd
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
        yield return CheckAttack(); // the enemies of the round are away after it
        yield return CheckWorkerByClick(workers);
        yield return CheckEnemyMenu();
        yield return CheckCrowd();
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

    // Without an order a tribesman walks around the place it was left at. For everybody else it waits, any order ends the walk at once.
    private static IEnumerator CheckStroll(CharacterRoleProfile ordered, CharacterRoleProfile controlled)
    {
        var tribe = Tribe.ToList();
        var posts = new List<Vector3>();
        foreach (var unit in tribe)
        {
            Require(Runner(unit).TryMove(unit.transform.position), "A unit does not go where it stands");
            Runner(unit).CancelOrder(); // it is left here
            posts.Add(unit.transform.position);
        }

        float[] walked = new float[tribe.Count], stood = new float[tribe.Count], still = new float[tribe.Count];
        float farthest = 0f, fastest = 0f;
        string wrong = null;
        GameObject eyes = Watch(() =>
        {
            for (int i = 0; i < tribe.Count; i++)
            {
                float speed = SpeedOf(tribe[i]);
                fastest = Mathf.Max(fastest, speed);
                farthest = Mathf.Max(farthest, Flat(tribe[i].transform.position - posts[i]).magnitude);
                if (speed > 0.5f) walked[i] += Time.deltaTime;
                else stood[i] += Time.deltaTime;
                if (speed > 0.5f && Mathf.Abs(tribe[i].Character.CharacterAnimator.speed - PaceOfLegs(speed)) > 0.1f) wrong ??= $"must move its legs x{PaceOfLegs(speed):0.00}: {Legs(tribe[i])}";
                still[i] = speed > 0.5f ? 0f : still[i] + Time.deltaTime;
                if (Runner(tribe[i]).Current != SquadOrderRunner.Order.None || !Runner(tribe[i]).ActsItself) wrong ??= "is busy for the others: " + Describe(tribe[i]);
                if (still[i] > 0.3f && !IsAtRest(tribe[i])) wrong ??= "stands turned away: " + Legs(tribe[i]);
            }
        });
        yield return Wait(25f);
        Object.Destroy(eyes);
        string all = $"walked {string.Join(", ", walked.Select(time => time.ToString("0.0")))} s, stood {string.Join(", ", stood.Select(time => time.ToString("0.0")))} s, {farthest:0.0} m from the place, {fastest:0.0} m/s";
        Debug.Log($"[{nameof(SquadOrderPlayCheck)}] at the base: {all}");
        Require(wrong == null, "A waiting tribesman " + wrong);
        Require(walked.Min() > 1f && stood.Min() > 3f, "Everybody walks at the base and stops: " + all);
        Require(farthest < 5.5f && fastest < 3f && RoundManager.Instance.TribeAtBase == tribe.Count, "They walk slowly near the place they were left at: " + all);

        yield return Until(() => SpeedOf(ordered) > 1f, 15f, "nobody walks before the order");
        Vector3 place = ordered.transform.position;
        Bounds floor = RoundManager.Instance.Base;
        place.x = place.x > floor.center.x ? floor.min.x + 3f : floor.max.x - 3f;
        Require(Runner(ordered).TryMove(place), "A walking unit refuses an order");
        yield return Wait(0.7f);
        float usual = CharacterSpawner.SpeedOf(CharacterSpawner.Instance.GetRole(ordered.Role));
        Require(Runner(ordered).Current == SquadOrderRunner.Order.Move && SpeedOf(ordered) > usual * 0.9f, $"The order must be carried out at the usual {usual} m/s, not at the pace of a walk: {SpeedOf(ordered)} m/s, {Describe(ordered)}");
        Runner(ordered).CancelOrder();

        yield return Until(() => SpeedOf(controlled) > 1f, 15f, "nobody walks before the direct control");
        yield return Choose(controlled, "Управлять самому");
        yield return Wait(0.7f);
        place = controlled.transform.position;
        yield return Wait(6f); // longer than the pause between two walks
        Require(Flat(controlled.transform.position - place).magnitude < 0.05f && controlled.Character.FindAbility<CharacterMovement>().ContextSpeedMultiplier == 1f,
            $"A unit under direct control must stand and have its usual pace: it has moved by {Flat(controlled.transform.position - place).magnitude} m, the pace is {controlled.Character.FindAbility<CharacterMovement>().ContextSpeedMultiplier}");
        CameraManager.Instance.ToggleMode();
        Selection.ClearSelection();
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

        // The nearest find of a random round can be a tape or a guarded cage, this step is about the blueprint.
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

    // A tape and a captive are taken by someone who has come, a click from afar only tells what to do.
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
        Click<RoundFind>(captive.transform.position + Vector3.up, "PerformClickSelection");
        Require(!captive.IsTaken && Selection.Feedback == Loc.T("Клетку стерегут враги"), $"The click on a guarded cage says '{Selection.Feedback}'");
        captive.IsGuarded = () => false;
        int count = Tribe.Count;
        Click<RoundFind>(captive.transform.position + Vector3.up, "PerformClickSelection");
        Require(!captive.IsTaken && Tribe.Count == count && Selection.Feedback == Loc.T(SendSomebody), $"The click on a cage from afar: taken {captive.IsTaken}, says '{Selection.Feedback}'");
        Selection.Select(unit.gameObject);
        Click<RoundFind>(captive.transform.position + Vector3.up, "OrderAtPointer");
        Require(Selection.LastAcceptedOrderCount == 1 && Runner(unit).Current == SquadOrderRunner.Order.Move, $"The right click on the cage: accepted {Selection.LastAcceptedOrderCount}, order {Runner(unit).Current}");
        Runner(unit).CancelOrder();
        Object.Destroy(captive.gameObject);

        // What the tape does is a matter of PlacesPlayCheck.
        RoundFind tape = Put("Tape", place);
        yield return null;
        Selection.ClearSelection();
        Click<RoundFind>(tape.transform.position, "PerformClickSelection");
        Require(!tape.IsTaken && Selection.Feedback == Loc.T("Скотч спасает от смерти: пошлите сюда юнита") && Tribe.All(other => Runner(other).Current == SquadOrderRunner.Order.None),
            $"The click on a tape from afar only tells what to do: taken {tape.IsTaken}, says '{Selection.Feedback}'");
        Selection.Select(unit.gameObject);
        Click<RoundFind>(tape.transform.position, "OrderAtPointer");
        yield return Until(() => tape.IsTaken, 20f, () => "the unit does not take the tape it was sent to: " + Describe(unit));
        yield return null;
        CloseMessages();
    }

    private const string SendSomebody = "Выберите юнита и щёлкните сюда правой кнопкой";

    private static RoundFind Put(string find, Vector3 place) =>
        Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundFind>($"Assets/Prefabs/Finds/{find}.prefab"), place, Quaternion.identity, Generator.RoundRoot);

    /// <summary>The pointer of a batch run cannot be moved, so the camera is: the place gets under the pointer until the end of the frame.</summary>
    private static object Click<T>(Vector3 place, string handler) where T : Component
    {
        Transform camera = CameraManager.Instance.mainCamera.transform;
        Ray ray = CameraManager.Instance.mainCamera.ScreenPointToRay(Input.mousePosition);
        new Plane(Vector3.up, place).Raycast(ray, out float distance);
        camera.position += place - ray.GetPoint(distance);
        Physics.SyncTransforms();
        CameraManager.Instance.PointerRaycast(out RaycastHit hit);
        Require(hit.collider && hit.collider.GetComponentInParent<T>(), $"The pointer is over {(hit.collider ? hit.collider.name : "nothing")} instead of {typeof(T).Name}");
        return typeof(ManipulatorMode).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Selection, null);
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
        yield return CheckCanvas();
        yield return CheckLegs(Of(CharacterRoleType.Scout)); // the fastest one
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

    // The world is a canvas of drawn pixels: 32 for a metre in every direction, each of them a whole number of pixels of the screen.
    private static IEnumerator CheckCanvas()
    {
        CameraManager cameras = CameraManager.Instance;
        Camera view = cameras.mainCamera;
        var screen = new RenderTexture(1920, 1080, 24);
        view.targetTexture = screen; // the window of a batch run is small and has one zoom only
        cameras.TeleportTargetTo(Vector3.ProjectOnPlane(RoundManager.Instance.Base.center, Vector3.up) + Vector3.back * 6f);
        yield return null;

        void IsSquare()
        {
            Vector3 place = cameras.GetTargetPosition(), forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up).normalized;
            Vector2 zero = OnCanvas(place), right = OnCanvas(place + view.transform.right) - zero, deep = OnCanvas(place + forward) - zero, high = OnCanvas(place + Vector3.up) - zero;
            const float Metre = CameraManager.PixelsPerMetre;
            Require((right - Vector2.right * Metre).magnitude < 0.01f && (deep - Vector2.up * Metre).magnitude < 0.01f && (high - Vector2.up * Metre).magnitude < 0.01f,
                $"At the zoom {cameras.Scale}, side {cameras.ViewSide}, a metre to the right takes {right} points of the canvas, a metre of depth {deep}, a metre of height {high}");
        }
        IEnumerator Wheel(float turn, int expected)
        {
            yield return Feed(Mouse.current, new MouseState { position = new Vector2(110f, 110f), scroll = new Vector2(0f, turn) });
            yield return null; // the camera has taken the new size
            Require(cameras.Scale == expected, $"The wheel turned by {turn} must make the zoom {expected}, not {cameras.Scale}");
            IsSquare();
        }

        for (int i = 0; i < 6; i++) yield return Wheel(1f, Mathf.Min(cameras.Scale + 1, 6));
        Require(cameras.Scale == 6 && Mathf.Abs(cameras.Seen - 5.6f) < 0.1f, $"The nearest view of 1920x1080 is 6 with 5.6 m, not {cameras.Scale} with {cameras.Seen}");
        for (int scale = 5; scale >= 1; scale--) yield return Wheel(-1f, scale);
        yield return Wheel(-1f, 1);
        Require(Mathf.Abs(cameras.Seen - 33.75f) < 0.01f, $"The farthest view is 33.75 m, not {cameras.Seen}");
        yield return Wheel(0.5f, 1); // halves are kept, not shown
        yield return Wheel(0.5f, 2);
        yield return Wheel(1f, 3);
        GameObject window = Cover();
        yield return null;
        yield return null;
        yield return Wheel(1f, 3); // it belongs to the window
        Object.Destroy(window);
        yield return null;
        yield return null;

        // Between two whole points rows of pixels would double: what lies on the floor keeps its place inside a point while the camera glides.
        float whole = UniversalRenderPipeline.asset.renderScale;
        Require(whole == 1f, $"Between the frames the pipeline must have its own Render Scale, not {whole}");
        var map = new GameObject("Another camera of the check").AddComponent<Camera>();
        map.enabled = false;
        map.targetTexture = new RenderTexture(64, 64, 16);
        var seen = new List<string>();
        void Begin(ScriptableRenderContext context, Camera which)
        {
            if (which == view || which == map) seen.Add($"{(which == view ? "world" : "map")} 1/{Mathf.RoundToInt(1f / UniversalRenderPipeline.asset.renderScale)}");
        }
        for (int side = 0; side < 4; side++)
        {
            yield return Wait(1.5f); // it has turned
            Vector3 mark = cameras.GetTargetPosition();
            Vector2 first = OnCanvas(mark);
            float off = 0f, passed = 0f;
            for (int i = 0; i < 20; i++)
            {
                cameras.TeleportTargetTo(cameras.GetTargetPosition() + new Vector3(0.013f, 0f, 0.0071f));
                yield return null;
                yield return null;
                Vector2 moved = OnCanvas(mark) - first;
                passed = Mathf.Max(passed, moved.magnitude);
                off = Mathf.Max(off, Mathf.Abs(moved.x - Mathf.Round(moved.x)), Mathf.Abs(moved.y - Mathf.Round(moved.y)));
            }
            Require(passed > 4f && off < 0.02f, $"Side {side}: the canvas has moved by {passed} points and got off the whole ones by {off}");

            seen.Clear();
            RenderPipelineManager.beginCameraRendering += Begin; // after the camera manager
            view.Render();
            map.Render();
            RenderPipelineManager.beginCameraRendering -= Begin;
            Require(seen.SequenceEqual(new[] { "world 1/3", "map 1/1" }) && UniversalRenderPipeline.asset.renderScale == whole,
                $"Only the world is rendered small: {string.Join(", ", seen)}, after it {UniversalRenderPipeline.asset.renderScale}");
            Require(MixedPoints(screen, cameras.Scale, out int colours) == 0 && colours > 20, $"Side {side}: {MixedPoints(screen, cameras.Scale, out _)} points of the canvas have more than one colour, the picture has {colours}");
            cameras.TurnView(1);
        }
        Object.Destroy(map.gameObject);
        view.targetTexture = null;
        yield return Wait(1.5f);
    }

    private static Vector2 OnCanvas(Vector3 place)
    {
        CameraManager cameras = CameraManager.Instance;
        Vector3 point = cameras.mainCamera.WorldToViewportPoint(place);
        return new Vector2(point.x * (cameras.mainCamera.pixelWidth / cameras.Scale), point.y * (cameras.mainCamera.pixelHeight / cameras.Scale)); // the small picture has whole sizes
    }

    private static int MixedPoints(RenderTexture screen, int scale, out int colours)
    {
        var picture = new Texture2D(screen.width, screen.height, TextureFormat.RGB24, false);
        RenderTexture.active = screen;
        picture.ReadPixels(new Rect(0f, 0f, screen.width, screen.height), 0, 0);
        RenderTexture.active = null;
        Color32[] pixels = picture.GetPixels32();
        Object.Destroy(picture);
        var known = new HashSet<Color32>();
        int mixed = 0;
        for (int y = 0; y + scale <= screen.height; y += scale)
            for (int x = 0; x + scale <= screen.width; x += scale)
            {
                Color32 first = pixels[y * screen.width + x];
                known.Add(first);
                bool isOne = true;
                for (int i = 1; i < scale * scale; i++)
                {
                    Color32 other = pixels[(y + i / scale) * screen.width + x + i % scale];
                    isOne &= other.r == first.r && other.g == first.g && other.b == first.b;
                }
                if (!isOne) mixed++;
            }
        colours = known.Count;
        return mixed;
    }

    // A unit under direct control goes to every side of the screen, the view looks to another side each time.
    private static IEnumerator CheckLegs(CharacterRoleProfile unit)
    {
        CameraManager cameras = CameraManager.Instance;
        InputManager input = InputManager.Instance;
        PropertyInfo stick = typeof(InputManager).GetProperty(nameof(InputManager.IsMobile));
        Animator animator = unit.Character.CharacterAnimator;
        SpriteRenderer picture = PictureOf(unit);
        Time.captureDeltaTime = 1f / 60f / Speed; // as the player sees it
        yield return Choose(unit, "Управлять самому");
        stick.SetValue(input, true); // the stick of a phone can be moved from code, the keys of the old input system cannot
        var log = new List<string>();
        bool isMirrored = false;
        foreach ((Vector2 way, string clip) in new[] { (Vector2.right, "CrateMoveRight"), (Vector2.left, "CrateMoveLeft"), (Vector2.up, "CrateBackWalk"), (Vector2.down, "CrateFrontWalk") })
        {
            Vector3 along = Quaternion.Euler(0f, cameras.ViewSide * 90f, 0f) * new Vector3(way.x, 0f, way.y);
            PlayCheck.Put(unit, RoundManager.Instance.Base.center - along * 9f + Vector3.Cross(Vector3.up, along) * 7f); // past the dungeon master
            yield return Wait(1.5f); // the camera has turned and is here

            float started = Time.time + 0.6f, measured = -1f; // it gathers speed first
            Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity, last = Vector2.zero, step = Vector2.zero;
            Vector3 from = default, to = default;
            int back = 0;
            var clips = new HashSet<string>();
            GameObject eyes = Watch(() =>
            {
                input.SetMovement(way);
                Vector2 place = OnCanvas(picture.transform.position), moved = place - last;
                if (last != Vector2.zero && moved.magnitude > 0.5f)
                {
                    if (Vector2.Dot(moved, step) < 0f) back++; // to and fro is what the eye takes for trembling
                    step = moved;
                }
                last = place;
                if (Time.time < started) return;
                if (measured < 0f) (from, started) = (unit.transform.position, Time.time);
                to = unit.transform.position;
                measured = Time.time - started;
                min = Vector2.Min(min, place);
                max = Vector2.Max(max, place);
                clips.Add(ClipOf(unit));
                isMirrored |= picture.flipX;
            });
            yield return Wait(1.05f);
            float speed = Flat(to - from).magnitude / measured, legs = animator.speed;
            Object.Destroy(eyes);
            input.SetMovement(Vector2.zero);
            Vector2 shake = max - min;
            string all = $"{clip}, side {cameras.ViewSide}: {speed:0.00} m/s, legs x{legs:0.00}, on the canvas {shake.x:0.00} x {shake.y:0.00} points, {back} steps back, clips {string.Join(", ", clips)}";
            log.Add(all);
            Require(speed > 4f && clips.SetEquals(new[] { clip }), "The unit does not go where it is led: " + all);
            Require(Mathf.Abs(legs - PaceOfLegs(speed)) < 0.1f, $"The legs must go x{PaceOfLegs(speed):0.00} at this speed: " + all);
            // It may slip by one point once when it has gathered speed.
            Require(shake.x < 1.5f && shake.y < 1.5f && back == 0, "The unit trembles on the screen: " + all);
            yield return Wait(0.7f);
            Require(IsAtRest(unit), $"After the {clip} the unit must stand as it is drawn: {Legs(unit)}");
            cameras.TurnView(1);
        }
        Debug.Log($"[{nameof(SquadOrderPlayCheck)}] under control: {string.Join("; ", log)}");
        Require(isMirrored, "No walk was mirrored: the idle after it proves nothing");
        stick.SetValue(input, false);
        Time.captureDeltaTime = 0f;
        cameras.ToggleMode();
        yield return Wait(1.5f);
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

    // The right click on a resource finds a worker by itself: the nearest one who can walk there, the free ones first.
    private static IEnumerator CheckWorkerByClick(List<CharacterRoleProfile> workers)
    {
        foreach (var unit in Tribe) Runner(unit).CancelOrder();
        CharacterRoleProfile near = workers[0], far = workers[1], warrior = Of(CharacterRoleType.Warrior);
        Vector3 start = Generator.CellToWorld(Generator.Layout.Path[0]);
        var node = Object.FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Where(each => each.CanBeGathered && each.MaxWorkers == 2 && Flat(each.transform.position - start).magnitude > 6f)
            .OrderBy(each => Vector3.Distance(each.transform.position, start)).First();
        Vector3 pile = node.GetComponentInChildren<SpriteRenderer>().bounds.center;
        // Behind the pile, otherwise the worker would be under the pointer.
        PlayCheck.Put(near, node.ApproachSlots.Select(slot => slot.GetWorldPosition(node.transform)).OrderBy(place => Vector3.Dot(place, CameraManager.Instance.mainCamera.transform.forward)).Last());
        PlayCheck.Put(far, start);
        PlayCheck.Put(warrior, start);
        yield return null;

        bool Goes(CharacterRoleProfile worker) => Runner(worker).Node == node;
        void Order(string answer, bool nearGoes, bool farGoes, string message)
        {
            var before = Selection.SelectedUnits.ToList();
            Require((bool)Click<ResourceNode>(pile, "SendWorkerToPointer"), message + ": the click is left without an answer");
            Require(Goes(near) == nearGoes && Goes(far) == farGoes && Selection.Feedback == answer, $"{message}: '{Selection.Feedback}', the near {Describe(near)}, the far {Describe(far)}");
            Require(Selection.SelectedUnits.SequenceEqual(before) && Runner(warrior).Current == SquadOrderRunner.Order.None, message + ": the selection must stay and the others too");
        }

        Selection.Select(warrior.gameObject);
        Order(Loc.F("Послан: {0}", near.DisplayName), true, false, "The nearest worker goes to the resource");
        Order(Loc.F("Послан: {0}", far.DisplayName), true, true, "The next click sends the next one");
        Order(Loc.F("Места заняты, рабочих здесь: {0}", 2), true, true, "Both places are taken");

        Selection.ClearSelection();
        Runner(far).CancelOrder();
        Require(Runner(near).TryMove(start), "The worker has refused to walk");
        Order(Loc.F("Послан: {0}", far.DisplayName), false, true, "The free one goes, not the nearest one who has an order");
        Order(Loc.F("Послан: {0}", near.DisplayName), true, true, "Without free ones a busy one goes");

        // Legs of no use instead of a wall around the worker.
        foreach (var worker in workers) Runner(worker).CancelOrder();
        near.Character.FindAbility<CharacterPathfinder3D>().enabled = false;
        Order(Loc.F("Послан: {0}", far.DisplayName), false, true, "The one who can walk there goes");
        Runner(far).CancelOrder();
        far.Character.FindAbility<CharacterPathfinder3D>().enabled = false;
        Order(Loc.T("Послать некого: дойти сюда никто не может"), false, false, "Nobody can walk there");
        foreach (var worker in workers) worker.Character.FindAbility<CharacterPathfinder3D>().enabled = true;

        Selection.Select(far.gameObject);
        Require(!(bool)Click<ResourceNode>(pile, "SendWorkerToPointer") && !Goes(near) && !Goes(far), "A selected worker gets the usual order, nobody else is looked for");
        Click<ResourceNode>(pile, "OrderAtPointer");
        Require(!Goes(near) && Goes(far), "The selected worker does not take the resource: " + Describe(far));
        foreach (var worker in workers) Runner(worker).CancelOrder();
        Selection.ClearSelection();
    }

    private static IEnumerator CheckEnemyMenu()
    {
        const string Free = "Атаковать свободным воином";
        List<Vector2Int> path = Generator.Layout.Path;
        foreach (var unit in Tribe) PlayCheck.Put(unit, Generator.CellToWorld(path[0]));
        GameObject group = AddEnemies(Generator.CellToWorld(path[6]));
        var enemy = group.GetComponentInChildren<Health>();
        var kind = enemy.GetComponent<EnemyKind>();
        enemy.GetComponent<SquadOrderRunner>().enabled = false;
        yield return null;
        var warrior = Of(CharacterRoleType.Warrior);
        var popup = Menu.GetComponent<PopupMenu>();
        var title = (TMP_Text)typeof(PopupMenu).GetField("_title", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(popup);

        bool Opens()
        {
            popup.Close();
            return (bool)Click<EnemyKind>(enemy.transform.position, "OpenMenuAtPointer") && popup.IsOpen;
        }
        void CancelAll() { foreach (var unit in Tribe) Runner(unit).CancelOrder(); }

        CancelAll();
        Selection.ClearSelection();
        string who = Loc.F("{0}: {1}", Loc.T(kind.Title), Loc.T(kind.Habit));
        Click<EnemyKind>(enemy.transform.position, "PerformClickSelection");
        Require(Selection.Feedback == who, $"The click on an enemy must tell who it is, got '{Selection.Feedback}'");
        Require(Opens() && title.text == Loc.T(kind.Title), $"No menu of the enemy, the caption is '{title.text}'");
        yield return null;
        Row(Free).onClick.Invoke();
        Require(Runner(warrior).IsSentTo(enemy) && Selection.Feedback == Loc.F("Послан: {0}", warrior.DisplayName) && Selection.SelectedUnits.Count == 0
            && Tribe.All(unit => unit == warrior || !Runner(unit).IsSentTo(enemy)), $"The free warrior must be sent alone: '{Selection.Feedback}', {Describe(warrior)}");
        Require(Opens(), "The menu does not open again");
        yield return null;
        Require(!Row(Free).interactable, "The warrior is busy, the command must be grey");
        CancelAll();
        Row("Атаковать всеми воинами").onClick.Invoke();
        Require(Runner(warrior).IsSentTo(enemy) && Tribe.Count(unit => Runner(unit).IsSentTo(enemy)) == 1 && Selection.Feedback == Loc.F("Приказ принят: {0} из {1}", 1, 1), $"All warriors must attack: '{Selection.Feedback}'");
        Require(Opens(), "The menu does not open again");
        yield return null;
        CancelAll();
        Row("Атаковать всем племенем").onClick.Invoke();
        Require(Tribe.All(unit => Runner(unit).IsSentTo(enemy)) && Selection.Feedback == Loc.F("Приказ принят: {0} из {1}", Tribe.Count, Tribe.Count), $"The whole tribe must attack: '{Selection.Feedback}'");
        CancelAll();

        Require(Opens(), "The menu does not open again");
        yield return null;
        Row("Свойства").onClick.Invoke();
        Require(Messages.IsOpen && Messages.Current.Title == Loc.F("Свойства: {0}", Loc.T(kind.Title)) && Messages.Current.Text.Contains(who)
            && Messages.Current.Text.Contains(Loc.F("Здоровье: {0:0} из {1:0}", enemy.CurrentHealth, enemy.MaximumHealth)) && Messages.Current.Text.Contains(Loc.F("Урон: {0}", enemy.GetComponent<SquadOrderRunner>().Damage)),
            "The properties differ from the enemy: " + (Messages.IsOpen ? Messages.Current.Title + ", " + Messages.Current.Text : "no window"));
        CloseMessages();

        Selection.Select(warrior.gameObject);
        Require(!Opens() && !popup.IsOpen, "The selected ones attack at once, a menu would be in their way");
        Selection.ClearSelection();

        // Outside of the level nothing is open: an enemy there is in the fog.
        Vector3 place = enemy.transform.position, away = RoundManager.Instance.Base.center + Vector3.left * 60f;
        Require(!FogOfWar.Current.IsOpen(away), "The place of the hidden enemy is open");
        PlayCheck.Put(enemy, away);
        Selection.Tell("");
        Require(!Opens() && !popup.IsOpen, "The menu shows an enemy in the fog");
        Click<EnemyKind>(enemy.transform.position, "PerformClickSelection");
        Require(Selection.Feedback != who, "The click tells about an enemy in the fog");
        Selection.Select(warrior.gameObject);
        Click<EnemyKind>(enemy.transform.position, "OrderAtPointer");
        Require(!Runner(warrior).IsSentTo(enemy), "The right click sends the selected warrior at an enemy in the fog");
        Selection.ClearSelection();
        PlayCheck.Put(enemy, place);

        Require(Opens(), "The menu does not open again");
        yield return null;
        CancelAll();
        enemy.Kill();
        Row("Атаковать всеми воинами").onClick.Invoke();
        Require(Selection.Feedback == Loc.T("Враг уже погиб") && Runner(warrior).Current == SquadOrderRunner.Order.None, $"The enemy has died behind the menu, the answer is '{Selection.Feedback}', {Describe(warrior)}");
        popup.Close();
        Object.Destroy(group);
    }

    // Many go to one place through a doorway, then two halves go through it towards each other: they keep a distance, nobody gets stuck, nobody who stands is moved.
    private static IEnumerator CheckCrowd()
    {
        foreach (var role in new[] { CharacterRoleType.Warrior, CharacterRoleType.Warrior, CharacterRoleType.Scout, CharacterRoleType.Scout, CharacterRoleType.Scientist }) CharacterSpawner.Instance.SpawnCharacter(role);
        yield return null;
        yield return null;
        RoundLayout layout = Generator.Layout;
        RoundLayout.Room room = layout.Rooms.Where(each => each.Kind != RoundLayout.RoomKind.Hidden && each.Kind != RoundLayout.RoomKind.Hangar && each.Depth > 10).OrderBy(each => each.Depth).First();
        Vector3 inside = Generator.CellToWorld(room.Center), outside = Generator.CellToWorld(layout.Path[2]); // far enough from the base: there they would walk about
        var student = Of(CharacterRoleType.Scientist);
        var crowd = Tribe.Where(unit => unit != student).ToList();
        for (int i = 0; i < crowd.Count; i++) PlayCheck.Put(crowd[i], outside + new Vector3(i % 3 - 1, 0f, i / 3 - 1) * 1.2f);

        Vector3 way = Generator.CellToWorld(layout.Path[4]);
        PlayCheck.Put(student, way);
        yield return null;
        Require(Runner(student).TryInspect(way), "The scientist has refused to stand in the way");
        yield return Until(() => Runner(student).IsInPlace, 5f, "the scientist does not stand");
        Vector3 stands = student.transform.position;
        float pushed = 0f, walking = 0f, merged = 0f, longest = 0f;
        var together = new Dictionary<(CharacterRoleProfile, CharacterRoleProfile), float>(); // how long two walk in one place
        var goals = new Dictionary<CharacterRoleProfile, Vector3>();
        bool AreMerged(CharacterRoleProfile unit, CharacterRoleProfile other) => Flat(unit.transform.position - other.transform.position).magnitude < 0.5f; // a sprite is 1.2 m wide
        GameObject eyes = Watch(() =>
        {
            pushed = Mathf.Max(pushed, Flat(student.transform.position - stands).magnitude);
            // On the way only: at the start and at the end they are together by order.
            var walkers = crowd.Where(unit => SpeedOf(unit) > 1f && goals.ContainsKey(unit) && Flat(unit.transform.position - goals[unit]).magnitude > 4f && Flat(unit.transform.position - outside).magnitude > 4f).ToList();
            walking += walkers.Count * Time.deltaTime;
            merged += walkers.Count(unit => walkers.Any(other => other != unit && AreMerged(unit, other))) * Time.deltaTime;
            for (int i = 0; i < crowd.Count; i++)
                for (int j = i + 1; j < crowd.Count; j++)
                {
                    var pair = (crowd[i], crowd[j]);
                    together[pair] = walkers.Contains(crowd[i]) && walkers.Contains(crowd[j]) && AreMerged(crowd[i], crowd[j]) ? together.GetValueOrDefault(pair) + Time.deltaTime : 0f;
                    longest = Mathf.Max(longest, together[pair]);
                }
        });

        void Send(List<CharacterRoleProfile> units, Vector3 place)
        {
            Selection.ClearSelection();
            foreach (var unit in units) { Add(unit); goals[unit] = place; }
            Selection.OrderMoveTo(place);
            Require(Selection.LastAcceptedOrderCount == units.Count, $"{Selection.LastAcceptedOrderCount} of {units.Count} go to {place}");
        }
        // The last ones stand around those who have come first.
        bool Came(CharacterRoleProfile unit) => Runner(unit).Current == SquadOrderRunner.Order.None && Flat(unit.transform.position - goals[unit]).magnitude < 5f;
        string Late() => string.Join("; ", crowd.Where(unit => !Came(unit)).Select(Describe));

        Send(crowd, inside);
        yield return Until(() => crowd.All(Came), 20f, () => $"the crowd is not in the {room.Kind} room at {inside}: {Late()}");
        Send(crowd.Take(crowd.Count / 2).ToList(), outside);
        yield return Until(() => crowd.All(Came), 20f, () => "the first half is not back: " + Late());
        Send(crowd.Take(crowd.Count / 2).ToList(), inside);
        Send(crowd.Skip(crowd.Count / 2).ToList(), outside);
        yield return Until(() => crowd.All(Came), 20f, () => "two crowds do not pass each other: " + Late());
        Object.Destroy(eyes);
        string all = $"{walking:0} s of walking, {merged / walking:P1} of them nearer than 0.5 m to another, two were so near for {longest:0.00} s at most, the one who stands was moved by {pushed:0.00} m";
        Debug.Log($"[{nameof(SquadOrderPlayCheck)}] a crowd of {crowd.Count}: {all}");
        // They come together at a bend and where two crowds meet, and part at once. Without the distance it is 40 % and 3.4 s.
        Require(walking > 50f && merged < walking * 0.2f && longest < 1f, "Those who walk together must not merge: " + all);
        Require(pushed < 0.1f, "The one who stands at its place was moved: " + all);

        // In the dungeon they wait where they are, facing the player.
        Runner(student).CancelOrder();
        yield return Wait(1f);
        var places = Tribe.Select(unit => unit.transform.position).ToList();
        SpriteRenderer picture = PictureOf(student);
        Sprite shown = picture.sprite;
        int frames = 0;
        string wrong = null;
        eyes = Watch(() =>
        {
            if (picture.sprite != shown) frames++;
            shown = picture.sprite;
            wrong ??= Tribe.Where(unit => !IsAtRest(unit)).Select(Legs).FirstOrDefault();
        });
        yield return Wait(9f); // the pause between two walks at the base is 5 s
        Object.Destroy(eyes);
        Require(wrong == null, "One who waits in the dungeon must stand as it is drawn: " + wrong);
        for (int i = 0; i < places.Count; i++) Require(Flat(Tribe[i].transform.position - places[i]).magnitude < 0.05f, "In the dungeon they wait standing: " + Describe(Tribe[i]));
        Require(frames >= 28 && frames <= 32, $"A frame of the idle takes 0.3 s, that makes 30 frames in 9 s and not {frames}");
        Selection.ClearSelection();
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

    /// <summary>Looks at every frame when the units have walked and the camera has its place.</summary>
    private sealed class Eyes : MonoBehaviour
    {
        public Action Look;

        private void LateUpdate() => Look();
    }

    private static GameObject Watch(Action look)
    {
        var eyes = new GameObject("Eyes of the check").AddComponent<Eyes>();
        eyes.Look = look;
        return eyes.gameObject;
    }

    private static Vector3 Flat(Vector3 way) => Vector3.ProjectOnPlane(way, Vector3.up);

    private static float SpeedOf(CharacterRoleProfile unit) => Flat(unit.GetComponent<TopDownController>().CurrentMovement).magnitude;

    /// <summary>The drawn step fits the floor at 0.47 m/s, above it both the length of a step and the pace grow.</summary>
    private static float PaceOfLegs(float speed) => Mathf.Sqrt(speed / 0.47f);

    private static SpriteRenderer PictureOf(CharacterRoleProfile unit) => unit.Character.CharacterAnimator.GetComponent<SpriteRenderer>();

    private static string ClipOf(CharacterRoleProfile unit) => unit.Character.CharacterAnimator.GetCurrentAnimatorClipInfo(0).Select(info => info.clip.name).FirstOrDefault();

    /// <summary>In the idle, as the artist has drawn it.</summary>
    private static bool IsAtRest(CharacterRoleProfile unit) => ClipOf(unit) == "Crate_Idle" && !PictureOf(unit).flipX && unit.Character.CharacterAnimator.speed == 1f;

    private static string Legs(CharacterRoleProfile unit) => $"{Describe(unit)}, clip {ClipOf(unit)}, mirrored {PictureOf(unit).flipX}, legs x{unit.Character.CharacterAnimator.speed}, {SpeedOf(unit):0.00} m/s";

    private static string Describe(CharacterRoleProfile unit) =>
        $"{unit.Role} {unit.transform.position} {Runner(unit).Current}, cargo {(unit.Gatherer ? unit.Gatherer.Cargo : 0)}";
}
