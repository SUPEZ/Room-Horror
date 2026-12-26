using System;
using System.Collections;
using System.Collections.Generic;
using FIMSpace.Generating;
using MoreMountains.Tools;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.Events;

[DisallowMultipleComponent]
[AddComponentMenu("Room Horror/Level Generation/Staged Dungeon Generation Manager")]
public class StagedDungeonGenerationManager : MonoBehaviour
{
    // One section of the corridor for a frame: all of a long one at once is seen as a hitch.
    private const int CorridorSection = 40;
    private const int GroundLayer = 3;
    private const float CellSize = 3f;

    public enum CorridorSide
    {
        North,
        East,
        South,
        West
    }

    public enum GenerationState
    {
        Idle,
        Planning,
        MainRoomReady,
        BuildingExpansion,
        Completed,
        Failed
    }

    [Header("Generator")]
    [SerializeField] private BuildPlannerExecutor _executor;
    [SerializeField] private bool _generateMainRoomOnStart = true;

    [Header("Planner Names")]
    [SerializeField] private string _mainRoomPlannerName = "DungeonMasterRoom";

    [Header("Round: Corridor to the Boss")]
    [SerializeField, Tooltip("Direction is relative to the BuildPlannerExecutor transform: North = +Z, East = +X.")]
    private CorridorSide _selectedCorridorSide = CorridorSide.North;
    [SerializeField, Range(RoundLayout.MinLength, RoundLayout.MaxLength), Tooltip("Exact corridor length from the base door to the boss door, in cells.")]
    private int _distanceToBoss = 30;
    [SerializeField, Min(0)] private int _doorInstructionId = 1;
    [SerializeField, Min(0)] private int _corridorClearInstructionId;

    [Header("Exits")]
    [SerializeField, Tooltip("Stands in every exit of the base, the forward axis points out")] private BaseDoor _doorPrefab;

    [Header("Pits")]
    [SerializeField, Tooltip("One cell without a floor. Its children are the sides in the order of RoundLayout.Directions, parts of a side: the wall, the dark below it, the edge of a floor, the edge at a wall")] private GameObject _pitPrefab;

    [Header("Lamps")]
    [SerializeField] private Lamp _lampPrefab;
    [SerializeField, Tooltip("From the base door to the depth of the boss")] private Gradient _lampColours;
    [SerializeField, Tooltip("In the lair of the boss")] private Color _bossLampColour = new Color(1f, 0.34f, 0.26f);

    [Header("Runtime NavMesh")]
    [SerializeField] private bool _rebuildNavMeshAfterEachStage = true;
    [SerializeField, Min(0f)] private float _navMeshRebuildDelay = 0.15f;
    [SerializeField] private NavMeshSurface[] _navMeshSurfaces;

    [Header("Events")]
    [SerializeField] private UnityEvent _mainRoomGenerated;
    [SerializeField] private UnityEvent _expansionGenerated;
    [SerializeField] private UnityEvent _generationFailed;

    [Header("Runtime State")]
    [SerializeField] private GenerationState _state = GenerationState.Idle;
    [SerializeField] private bool _verboseLogs;

    [Header("Play Mode Controls")]
    [MMInspectorButton(nameof(GenerateMainRoomFromScratch))]
    public bool GenerateMainRoomButton;
    [MMInspectorButton(nameof(BuildRound))]
    public bool BuildRoundButton;
    [MMInspectorButton(nameof(ClearGeneratedDungeon))]
    public bool ClearGeneratedButton;

    private Coroutine _generationRoutine;
    private bool _buildRoundWhenReady;
    private Transform _fittings; // doors and lamps of the base
    private readonly Dictionary<CorridorSide, BaseDoor> _doors = new Dictionary<CorridorSide, BaseDoor>();

    public GenerationState State => _state;
    public bool MainRoomIsReady => _state == GenerationState.MainRoomReady || _state == GenerationState.Completed;
    /// <summary>Plan of the current round, null until a round is built.</summary>
    public RoundLayout Layout { get; private set; }
    /// <summary>Parent of everything that belongs to the current round. It is destroyed when the next round is built.</summary>
    public Transform RoundRoot { get; private set; }
    /// <summary>With the distance, the exit and Perks it gives the same round again.</summary>
    public int Seed { get; private set; }
    /// <summary>Fixed when the player starts the round: what is learnt later works from the next one.</summary>
    public RoundPerks Perks { get; private set; }
    public int DistanceToBoss
    {
        get => _distanceToBoss;
        set => _distanceToBoss = Mathf.Clamp(value, RoundLayout.MinLength, RoundLayout.MaxLength);
    }
    public CorridorSide SelectedCorridorSide
    {
        get => _selectedCorridorSide;
        set => _selectedCorridorSide = value;
    }

    private void Reset()
    {
        _executor = GetComponent<BuildPlannerExecutor>();
    }

    private void Awake()
    {
        if (_executor == null) _executor = GetComponent<BuildPlannerExecutor>();

        // This manager owns the executor lifecycle. Letting both components generate on
        // Start would run two layouts and clear objects behind each other's back.
        if (_executor != null) _executor.GenerateOnStart = false;
    }

    private void Start()
    {
        if (_generateMainRoomOnStart)
            StartInitialGeneration();
    }

    public void GenerateMainRoomFromScratch()
    {
        if (!EnsurePlayMode()) return;
        StartInitialGeneration();
    }

    /// <summary>
    /// Builds a new corridor of the selected length from the selected base exit to the boss room.
    /// The previous round is removed, the base stays as it is.
    /// </summary>
    public void BuildRound()
    {
        if (!EnsurePlayMode()) return;

        if (_state == GenerationState.Planning)
        {
            _buildRoundWhenReady = true;
            Log("The round was queued until the main room is ready.");
            return;
        }

        if (_state == GenerationState.Idle || _state == GenerationState.BuildingExpansion)
        {
            Debug.LogWarning($"[StagedDungeonGenerationManager] A round cannot be built while state is {_state}.", this);
            return;
        }

        RebuildRound(UnityEngine.Random.Range(int.MinValue, int.MaxValue), NextPerks);
    }

    /// <summary>Perks of a round that would be started now.</summary>
    public static RoundPerks NextPerks
    {
        get
        {
            var perks = RoundPerks.None;
            void Add(RoundPerks perk, bool isGiven) => perks |= isGiven ? perk : RoundPerks.None;

            // A blueprint in every round until all machines are known.
            Add(RoundPerks.Blueprint, DungeonMaster.Current && DungeonMaster.Current.NextUnknown != null);
            Add(RoundPerks.IronVein, Upgrades.Has(UpgradeType.IronVein));
            Add(RoundPerks.ExtraStorage, Upgrades.Has(UpgradeType.ExtraStorage));
            Add(RoundPerks.Captive, Upgrades.Has(UpgradeType.Captives));
            Add(RoundPerks.QuietHalls, Upgrades.Has(UpgradeType.QuietHalls));
            Add(RoundPerks.RichBoss, Upgrades.Has(UpgradeType.RichBoss));
            Add(RoundPerks.RichVeins, Upgrades.Has(UpgradeType.RichVeins));
            Add(RoundPerks.OldMap, Upgrades.Has(UpgradeType.OldMap));
            Add(RoundPerks.Camp, Upgrades.Has(UpgradeType.Camp));
            Add(RoundPerks.Buildings | RoundPerks.RealAmbushes, true);
            return perks;
        }
    }

    /// <summary>The number of an upgrade in this round, 0 when the round was started without it.</summary>
    public float PerkValue(RoundPerks perk, UpgradeType upgrade) => (Perks & perk) != 0 ? Upgrades.Of(upgrade) : 0f;

    /// <summary>Builds the round of a save slot: the same distance, exit, seed and perks give the same plan. The base must be ready.</summary>
    public void RebuildRound(int seed, RoundPerks perks)
    {
        Seed = seed;
        Perks = perks;
        SetState(GenerationState.BuildingExpansion);
        _generationRoutine = StartCoroutine(BuildRoundRoutine());
    }

    /// <summary>Removes the round, a failed one too, and closes the exits. The base stays as it is.</summary>
    public void RemoveRound()
    {
        if (_state != GenerationState.Completed && _state != GenerationState.Failed) return;

        SetState(GenerationState.BuildingExpansion);
        _generationRoutine = StartCoroutine(RemoveRoundRoutine());
    }

    public RectInt BaseCells =>
        _executor.TryGetStagedExit(_mainRoomPlannerName, Vector3Int.forward, out RectInt cells, out _) ? cells : default;

    public Bounds BaseBounds => CellsToWorld(BaseCells);

    public IReadOnlyCollection<BaseDoor> ClosedDoors => _doors.Values;

    /// <summary>Opens the door of the current round with all its effects.</summary>
    /// <param name="atOnce">Without effects: the door was open when the game was saved.</param>
    public BaseDoor OpenExit(bool atOnce = false)
    {
        BaseDoor door = _doors[_selectedCorridorSide];
        _doors.Remove(_selectedCorridorSide);
        if (atOnce) Destroy(door.gameObject);
        else door.Open();
        return door;
    }

    /// <summary>Area of the corridor and the rooms of the current round.</summary>
    public Bounds RoundBounds
    {
        get
        {
            Bounds bounds = CellsToWorld(new RectInt(Layout.Path[0], Vector2Int.one));
            foreach (Vector2Int cell in Layout.Corridor) bounds.Encapsulate(CellsToWorld(new RectInt(cell, Vector2Int.one)));
            foreach (RoundLayout.Room room in Layout.Rooms) bounds.Encapsulate(CellsToWorld(room.Cells));
            return bounds;
        }
    }

    private Bounds CellsToWorld(RectInt cells)
    {
        Vector3 cell = CellToWorld(Vector2Int.one) - CellToWorld(Vector2Int.zero);
        var bounds = new Bounds(CellToWorld(cells.min), Vector3.zero);
        bounds.Encapsulate(CellToWorld(cells.max - Vector2Int.one));
        bounds.Expand(new Vector3(cell.x, 0f, cell.z));
        return bounds;
    }

    /// <summary>World position of a layout cell center at floor level.</summary>
    public Vector3 CellToWorld(Vector2Int cell) => _executor.StagedCellToWorld(_mainRoomPlannerName, cell);

    public void ClearGeneratedDungeon()
    {
        if (!EnsurePlayMode()) return;

        StopActiveGenerationRoutine();
        _buildRoundWhenReady = false;

        ClearRound();
        ClearBase();
        if (_executor != null) _executor.ClearStagedGeneration();
        SetState(GenerationState.Idle);
        Log("Generated dungeon was cleared.");
    }

    private void StartInitialGeneration()
    {
        if (!ValidateConfiguration()) return;

        StopActiveGenerationRoutine();
        _buildRoundWhenReady = false;
        ClearRound();
        ClearBase();
        SetState(GenerationState.Planning);
        _generationRoutine = StartCoroutine(GenerateMainRoomRoutine());
    }

    private IEnumerator GenerateMainRoomRoutine()
    {
        // The base looks the same during the whole save slot.
        _executor.RandomSeed = false;
        _executor.Seed = SaveSlot.Current.BaseSeed;

        // Let StartCoroutine return first so _generationRoutine always references the
        // currently running operation, including when an early validation error occurs.
        yield return null;

        if (!_executor.BeginStagedGenerationPreview())
        {
            FailGeneration("Could not start the staged layout preview.");
            yield break;
        }

        yield return null;
        while (_executor.IsGenerating)
            yield return null;

        if (!_executor.IsStagedPlanReady)
        {
            FailGeneration("The staged layout did not finish correctly.");
            yield break;
        }

        if (!_executor.EnsureFourCenteredEdgeInstructions(_mainRoomPlannerName, _doorInstructionId))
        {
            FailGeneration("Could not create the four centered dungeon master room passages.");
            yield break;
        }

        if (!_executor.TryGenerateStagedPlanner(_mainRoomPlannerName))
        {
            FailGeneration($"Could not generate planner '{_mainRoomPlannerName}'.");
            yield break;
        }

        _fittings = new GameObject("Base fittings").transform;
        _fittings.SetParent(_executor.transform, false);
        CloseExits();
        HangBaseLamps();
        yield return RebuildRuntimeNavMesh();

        SetState(GenerationState.MainRoomReady);
        _mainRoomGenerated?.Invoke();
        Log("Dungeon master room generated.");

        _generationRoutine = null;

        if (_buildRoundWhenReady)
        {
            _buildRoundWhenReady = false;
            BuildRound();
        }
    }

    private IEnumerator BuildRoundRoutine()
    {
        ClearRound();
        // Destroyed objects leave the scene at the end of the frame, the new sections may stand in their place.
        yield return null;

        Vector3Int exit = GetDirection(_selectedCorridorSide);
        if (!_executor.TryGetStagedExit(_mainRoomPlannerName, exit, out RectInt baseCells, out Vector2Int door))
        {
            FailGeneration($"The dungeon master room has no exit on the {_selectedCorridorSide} side.");
            yield break;
        }

        Vector2Int direction = new Vector2Int(exit.x, exit.z);
        RoundLayout layout = RoundLayout.Generate(Seed, baseCells, door, direction, _distanceToBoss, Perks);
        if (layout == null)
        {
            FailGeneration($"No round layout was found: seed {Seed}, side {_selectedCorridorSide}, distance {_distanceToBoss}.");
            yield break;
        }

        RoundRoot = new GameObject("Round").transform;
        RoundRoot.SetParent(_executor.transform, false);

        // Joint rule of Warehouse.asset: the room cell holds the doorway, the corridor cell drops its wall towards it.
        var joints = new List<(Vector2Int cell, Vector2Int side)> { (layout.Path[0], -direction) };
        foreach (RoundLayout.Room room in layout.Rooms)
        {
            // The wall in front of a hidden room stays: FragileWall takes it away.
            if (room.Kind != RoundLayout.RoomKind.Hidden) joints.Add((room.Door + room.Outward, -room.Outward));
            if (room.Kind == RoundLayout.RoomKind.Hangar) joints.Add((room.Exit + room.ExitOutward, -room.ExitOutward));
        }

        var corridor = new HashSet<Vector2Int>(layout.Corridor);
        for (int start = 0; start < layout.Corridor.Count; start += CorridorSection)
        {
            if (start > 0) yield return null;

            List<Vector2Int> cells = layout.Corridor.GetRange(start, Mathf.Min(CorridorSection, layout.Corridor.Count - start));
            var section = new HashSet<Vector2Int>(cells);
            var instructions = new List<SpawnInstructionGuide>();
            foreach ((Vector2Int cell, Vector2Int side) in joints)
                if (section.Contains(cell)) instructions.Add(CreateInstruction(cell, side, _corridorClearInstructionId));
            // The corridor goes on in another section: no wall between them.
            foreach (Vector2Int cell in cells)
                foreach (Vector2Int side in RoundLayout.Directions)
                    if (corridor.Contains(cell + side) && !section.Contains(cell + side)) instructions.Add(CreateInstruction(cell, side, _corridorClearInstructionId));
            _executor.PaintStagedSection(_mainRoomPlannerName, $"Corridor {start}", cells, instructions, Seed, RoundRoot);
        }

        for (int i = 0; i < layout.Rooms.Count; i++)
        {
            // One section per frame keeps the game responsive while a long round is built.
            yield return null;

            RoundLayout.Room room = layout.Rooms[i];
            // A hidden room has no wall of its own at the corridor, there would be two of them in one place.
            var instructions = new List<SpawnInstructionGuide> { CreateInstruction(room.Door, room.Outward, room.Kind == RoundLayout.RoomKind.Hidden ? _corridorClearInstructionId : _doorInstructionId) };
            if (room.Kind == RoundLayout.RoomKind.Hangar) instructions.Add(CreateInstruction(room.Exit, room.ExitOutward, _doorInstructionId));
            Transform section = _executor.PaintStagedSection(_mainRoomPlannerName, $"{room.Kind} room {i}", room.AllCells, instructions, Seed + i + 1, RoundRoot);
            foreach (Vector2Int cell in layout.Pits)
                if (room.Cells.Contains(cell)) DigPit(cell, section, layout);
        }

        foreach (RoundLayout.Lamp lamp in layout.Lamps)
            HangLamp(lamp.Cell, lamp.Wall, lamp.IsAtBoss ? _bossLampColour : _lampColours.Evaluate((float)lamp.Depth / _distanceToBoss), lamp.IsFaulty, RoundRoot);

        yield return RebuildRuntimeNavMesh();

        Layout = layout;
        SetState(GenerationState.Completed);
        _expansionGenerated?.Invoke();
        Log($"Round generated: {_selectedCorridorSide} exit, {_distanceToBoss} cells to the boss, seed {Seed}.");
        _generationRoutine = null;
    }

    /// <summary>The NavMesh is made of the floor tiles, so nobody walks where there is none.</summary>
    private void DigPit(Vector2Int cell, Transform section, RoundLayout layout)
    {
        Vector3 place = CellToWorld(cell);
        foreach (Collider tile in section.GetComponentsInChildren<Collider>())
            if (tile.gameObject.layer == GroundLayer && Vector3.ProjectOnPlane(tile.transform.position - place, Vector3.up).sqrMagnitude < 1f) tile.gameObject.SetActive(false);

        Transform pit = Instantiate(_pitPrefab, place, Quaternion.identity, section).transform;
        for (int i = 0; i < RoundLayout.Directions.Length; i++)
        {
            Vector2Int step = RoundLayout.Directions[i];
            Transform side = pit.GetChild(i);
            side.gameObject.SetActive(!layout.Pits.Contains(cell + step));

            // As deep as the pit is long: then the camera, 45 degrees down, sees neither its end nor a piece of it outside of the room.
            float dark = 0f;
            for (Vector2Int next = cell - step; layout.Pits.Contains(next); next -= step) dark += CellSize;
            Transform below = side.GetChild(1);
            below.localScale = new Vector3(CellSize, dark, 1f);
            below.localPosition += Vector3.down * (dark * 0.5f);
            below.gameObject.SetActive(dark > 0f);

            bool isFloor = layout.AreLinked(cell, cell + step);
            side.GetChild(2).gameObject.SetActive(isFloor);
            side.GetChild(3).gameObject.SetActive(!isFloor);
        }
    }

    private IEnumerator RemoveRoundRoutine()
    {
        ClearRound();
        CloseExits();
        yield return null;
        yield return RebuildRuntimeNavMesh();

        SetState(GenerationState.MainRoomReady);
        _generationRoutine = null;
    }

    private void ClearBase()
    {
        if (_fittings != null) Destroy(_fittings.gameObject);
        _fittings = null;
        _doors.Clear();
    }

    private void ClearRound()
    {
        Layout = null;
        if (RoundRoot != null) Destroy(RoundRoot.gameObject);
        RoundRoot = null;
    }

    /// <summary>A door for every exit that has none: outside is the void or a round that is not open yet.</summary>
    private void CloseExits()
    {
        foreach (CorridorSide side in Enum.GetValues(typeof(CorridorSide)))
        {
            Vector3Int direction = GetDirection(side);
            if (_doors.ContainsKey(side) || !_executor.TryGetStagedExit(_mainRoomPlannerName, direction, out _, out Vector2Int cell)) continue;

            Vector3 place = (CellToWorld(cell) + CellToWorld(cell + new Vector2Int(direction.x, direction.z))) * 0.5f;
            _doors.Add(side, Instantiate(_doorPrefab, place, Quaternion.LookRotation(direction), _fittings));
        }
    }

    // Two lamps on every wall of the base, halfway between the door and the corner.
    private void HangBaseLamps()
    {
        foreach (CorridorSide side in Enum.GetValues(typeof(CorridorSide)))
        {
            Vector3Int direction = GetDirection(side);
            if (!_executor.TryGetStagedExit(_mainRoomPlannerName, direction, out RectInt cells, out Vector2Int door)) continue;

            var wall = new Vector2Int(direction.x, direction.z);
            var along = new Vector2Int(direction.z, direction.x);
            int step = (direction.x == 0 ? cells.width : cells.height) / 4;
            HangLamp(door + along * step, wall, _lampColours.Evaluate(0f), false, _fittings);
            HangLamp(door - along * step, wall, _lampColours.Evaluate(0f), false, _fittings);
        }
    }

    private void HangLamp(Vector2Int cell, Vector2Int wall, Color colour, bool faulty, Transform parent)
    {
        Vector3 place = (CellToWorld(cell) + CellToWorld(cell + wall)) * 0.5f;
        Lamp lamp = Instantiate(_lampPrefab, place, Quaternion.LookRotation(new Vector3(wall.x, 0f, wall.y)), parent);
        lamp.Setup(colour, faulty);
    }

    private static SpawnInstructionGuide CreateInstruction(Vector2Int cell, Vector2Int direction, int id)
    {
        return new SpawnInstructionGuide
        {
            pos = new Vector3Int(cell.x, 0, cell.y),
            rot = Quaternion.LookRotation(new Vector3(direction.x, 0f, direction.y)),
            Id = id,
            UseDirection = true
        };
    }

    private static Vector3Int GetDirection(CorridorSide side)
    {
        switch (side)
        {
            case CorridorSide.East: return Vector3Int.right;
            case CorridorSide.South: return Vector3Int.back;
            case CorridorSide.West: return Vector3Int.left;
            default: return Vector3Int.forward;
        }
    }

    private IEnumerator RebuildRuntimeNavMesh()
    {
        if (!_rebuildNavMeshAfterEachStage) yield break;

        if (_navMeshRebuildDelay > 0f)
            yield return new WaitForSecondsRealtime(_navMeshRebuildDelay);
        else
            yield return null;

        NavMeshSurface[] surfaces = ResolveNavMeshSurfaces();
        if (surfaces == null || surfaces.Length == 0)
        {
            Debug.LogWarning("[StagedDungeonGenerationManager] No NavMeshSurface was found for runtime rebuild.", this);
            yield break;
        }

        for (int i = 0; i < surfaces.Length; i++)
        {
            NavMeshSurface surface = surfaces[i];
            if (surface == null || !surface.isActiveAndEnabled) continue;

            if (surface.navMeshData == null)
            {
                surface.BuildNavMesh();
                continue;
            }

            AsyncOperation update = surface.UpdateNavMesh(surface.navMeshData);
            while (update != null && !update.isDone)
                yield return null;
        }
    }

    private NavMeshSurface[] ResolveNavMeshSurfaces()
    {
        if (_navMeshSurfaces != null && _navMeshSurfaces.Length > 0)
            return _navMeshSurfaces;

        return FindObjectsByType<NavMeshSurface>(FindObjectsSortMode.None);
    }

    private bool ValidateConfiguration()
    {
        if (_executor == null) _executor = GetComponent<BuildPlannerExecutor>();

        if (_executor == null)
        {
            FailGeneration("BuildPlannerExecutor reference is missing.");
            return false;
        }

        if (_executor.BuildPlannerPreset == null)
        {
            FailGeneration("BuildPlannerPreset is missing on the executor.");
            return false;
        }

        if (_executor.FlexibleGen)
        {
            FailGeneration("Disable FlexibleGen on BuildPlannerExecutor before using staged generation.");
            return false;
        }

        if (_executor.FindStagedPlannerIndex(_mainRoomPlannerName) < 0)
        {
            FailGeneration($"Planner '{_mainRoomPlannerName}' was not found in DungeonBuildPlanner.");
            return false;
        }

        return true;
    }

    private void FailGeneration(string message)
    {
        SetState(GenerationState.Failed);
        _generationRoutine = null;
        Debug.LogError($"[StagedDungeonGenerationManager] {message}", this);
        _generationFailed?.Invoke();
    }

    private void StopActiveGenerationRoutine()
    {
        if (_generationRoutine == null) return;
        StopCoroutine(_generationRoutine);
        _generationRoutine = null;
    }

    private bool EnsurePlayMode()
    {
        if (Application.isPlaying) return true;

        Debug.LogWarning("[StagedDungeonGenerationManager] Inspector generation controls work in Play Mode.", this);
        return false;
    }

    private void SetState(GenerationState state)
    {
        _state = state;
    }

    private void Log(string message)
    {
        if (_verboseLogs)
            Debug.Log($"[StagedDungeonGenerationManager] {message}", this);
    }
}
