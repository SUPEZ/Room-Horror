using System;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Dark clouds over everything the tribe has not seen yet. Sight goes from cell to cell through passages and doorways, so walls
/// hide what is behind them. Enemies, lamps and finds sleep until the fog leaves their cell. What is open stays open.
/// </summary>
[RequireComponent(typeof(StagedDungeonGenerationManager))]
[AddComponentMenu("Room Horror/Fog/Fog Of War")]
public class FogOfWar : MonoBehaviour
{
    private const float OpeningTime = 0.7f;
    private const float CellSize = 3f;
    private const float ToWall = 0.5f; // from the middle of a cell, the NavMesh ends there

    private static readonly int OpenMap = Shader.PropertyToID("_OpenMap");
    private static readonly int OpenArea = Shader.PropertyToID("_OpenArea");

    [SerializeField, Tooltip("Room Horror/Fog of War")] private Material _material;

    private readonly HashSet<Vector2Int> _open = new HashSet<Vector2Int>();
    private readonly HashSet<Vector2Int> _columns = new HashSet<Vector2Int>(); // of the halls, one side of them is open
    private readonly Dictionary<Vector2Int, List<GameObject>> _sleeping = new Dictionary<Vector2Int, List<GameObject>>();
    private readonly Dictionary<Component, (Vector2Int cell, int sight)> _lookedFrom = new Dictionary<Component, (Vector2Int cell, int sight)>();
    private readonly Dictionary<Component, Vector2Int> _goals = new Dictionary<Component, Vector2Int>();
    private readonly Dictionary<Vector2Int, int> _steps = new Dictionary<Vector2Int, int>();
    private readonly Queue<Vector2Int> _queue = new Queue<Vector2Int>();

    private StagedDungeonGenerationManager _generator;
    private RoundLayout _layout;
    private Renderer _cloud;
    private Texture2D _map;
    private RectInt _area;
    private float[] _shown;
    private byte[] _pixels;
    private bool _changing;
    private Bounds _openBounds;
    private Vector3 _zero; // the planner works the place of a cell out anew every time, the journal asks for thousands of them

    /// <summary>The fog of the scene, null while there is none.</summary>
    public static FogOfWar Current { get; private set; }

    public int OpenCells => _open.Count;
    /// <summary>Cells without fog, the base too.</summary>
    public IEnumerable<Vector2Int> Seen => _open;

    /// <summary>How far a role sees, in cells.</summary>
    public static int SightOf(CharacterRoleType role) => role == CharacterRoleType.Scout ? 5 + Mathf.RoundToInt(Upgrades.Of(UpgradeType.ScoutSight)) : 3;

    private void Awake()
    {
        Current = this;
        _generator = GetComponent<StagedDungeonGenerationManager>();
        _cloud = CreateCloud();
    }

    private void OnDestroy()
    {
        if (Current == this) Current = null;
        if (_map != null) Destroy(_map);
    }

    private void Start()
    {
        // The cloud finds out from the depth what stands in every pixel.
        CameraManager.Instance.mainCamera.GetUniversalAdditionalCameraData().requiresDepthTexture = true;
    }

    /// <summary>Only the base is visible.</summary>
    public void ShowBase() => Restart(null);

    /// <summary>Covers a round, the first cell behind the door is open.</summary>
    /// <param name="seen">Cells that were open when the game was saved, they do not fade in again.</param>
    public void CoverRound(RoundLayout layout, List<Vector2Int> seen)
    {
        Restart(layout);
        Open(layout.Path[0]);
        foreach (Vector2Int cell in seen)
        {
            if (!_area.Contains(cell)) continue;
            Open(cell);
            _shown[IndexOf(cell)] = 1f;
        }
    }

    private void Restart(RoundLayout layout)
    {
        _layout = layout;
        _open.Clear();
        _columns.Clear();
        _sleeping.Clear();
        _lookedFrom.Clear();
        _goals.Clear();

        _zero = _generator.CellToWorld(Vector2Int.zero);
        RectInt cells = _generator.BaseCells;
        if (layout != null)
        {
            foreach (Vector2Int cell in layout.Corridor) cells = Include(cells, new RectInt(cell, Vector2Int.one));
            foreach (RoundLayout.Room room in layout.Rooms) cells = Include(cells, room.Cells);
        }

        // One dark cell on every side: outside of the map its last pixels go on forever.
        _area = new RectInt(cells.min - Vector2Int.one, cells.size + Vector2Int.one * 2);
        _shown = new float[_area.width * _area.height];
        _pixels = new byte[_shown.Length];
        if (_map != null) Destroy(_map);
        _map = new Texture2D(_area.width, _area.height, TextureFormat.R8, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };

        Vector3 corner = _generator.CellToWorld(_area.min) - new Vector3(CellSize, 0f, CellSize) * 0.5f;
        _cloud.material.SetTexture(OpenMap, _map);
        _cloud.material.SetVector(OpenArea, new Vector4(corner.x, corner.z, 1f / (_area.width * CellSize), 1f / (_area.height * CellSize)));

        _openBounds = _generator.BaseBounds;
        foreach (Vector2Int cell in _generator.BaseCells.allPositionsWithin)
        {
            _open.Add(cell);
            _shown[IndexOf(cell)] = 1f; // the base does not fade in again after every round
        }

        _changing = true;
        CameraManager.Instance.SetBounds(_openBounds);
    }

    private static RectInt Include(RectInt area, RectInt other)
    {
        Vector2Int min = Vector2Int.Min(area.min, other.min);
        return new RectInt(min, Vector2Int.Max(area.max, other.max) - min);
    }

    // ===== Sight =====

    private void Update()
    {
        if (_layout != null)
        {
            foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters)
            {
                (Vector2Int cell, int sight) view = (CellOf(unit.transform.position), SightOf(unit.Role));
                if (_lookedFrom.TryGetValue(unit, out (Vector2Int cell, int sight) last) && last == view) continue;
                _lookedFrom[unit] = view;
                Look(view.cell, view.sight);
            }
        }

        if (_changing) Fade();
    }

    /// <summary>A wall is gone: everyone looks around once more from where it stands.</summary>
    public void LookAgain() => _lookedFrom.Clear();

    /// <summary>Opens everything one can walk to in so many steps.</summary>
    public void Look(Vector2Int from, int distance)
    {
        if (_layout == null) return;

        _steps.Clear();
        _steps[from] = 0;
        _queue.Enqueue(from);
        while (_queue.Count > 0)
        {
            Vector2Int cell = _queue.Dequeue();
            Open(cell);
            if (_steps[cell] == distance) continue;
            foreach (Vector2Int step in RoundLayout.Directions) Visit(cell, cell + step);
        }
    }

    private void Visit(Vector2Int from, Vector2Int to)
    {
        if (_steps.ContainsKey(to) || !_layout.AreLinked(from, to)) return;
        _steps[to] = _steps[from] + 1;
        _queue.Enqueue(to);
    }

    private void Open(Vector2Int cell)
    {
        if (!_area.Contains(cell) || !_open.Add(cell)) return;

        _changing = true;
        BareColumns(cell);
        if (_sleeping.TryGetValue(cell, out List<GameObject> things))
        {
            foreach (GameObject thing in things)
            {
                if (thing == null) continue;
                thing.SetActive(true);
                if (thing.layer == SquadOrderRunner.HostileLayer) Sound.Play(SoundId.EnemyWake);
            }
            _sleeping.Remove(cell);
        }

        var place = new Bounds(_generator.CellToWorld(cell), new Vector3(CellSize, 0f, CellSize));
        if (_openBounds.Contains(place.min) && _openBounds.Contains(place.max)) return;
        _openBounds.Encapsulate(place);
        CameraManager.Instance.SetBounds(_openBounds);
    }

    /// <summary>In a column between open cells the cloud would have no room and look like a gate. Its top is black without it.</summary>
    private void BareColumns(Vector2Int cell)
    {
        if (_layout == null) return;
        foreach (RoundLayout.Room room in _layout.Rooms)
        {
            if (room.Kind != RoundLayout.RoomKind.Hangar || !room.Cells.Contains(cell)) continue;
            foreach (Vector2Int step in RoundLayout.Directions)
                if (room.Missing.Contains(cell + step)) _columns.Add(cell + step);
        }
    }

    public Vector2Int CellOf(Vector3 position)
    {
        Vector3 offset = (position - _zero) / CellSize;
        return new Vector2Int(Mathf.RoundToInt(offset.x), Mathf.RoundToInt(offset.z));
    }

    public bool IsOpen(Vector2Int cell) => _open.Contains(cell);

    public bool IsOpen(Vector3 position) => IsOpen(CellOf(position));

    /// <summary>Places in front of the walls of the open part of a round, as near as one can come. The base has none.</summary>
    public IEnumerable<Vector3> OpenWalls()
    {
        RectInt baseCells = _generator.BaseCells;
        foreach (Vector2Int cell in _open)
        {
            if (baseCells.Contains(cell) || _layout.Pits.Contains(cell)) continue;
            foreach (Vector2Int step in RoundLayout.Directions)
                if (!_layout.AreLinked(cell, cell + step)) yield return _zero + new Vector3(cell.x * CellSize + step.x * ToWall, 0f, cell.y * CellSize + step.y * ToWall);
        }
    }

    /// <summary>A resource that can lie as deep in the round as this place.</summary>
    public ResourceType ResourceAt(Vector3 position) => _layout.ResourceAt(CellOf(position));

    /// <summary>The thing sleeps until its cell is open.</summary>
    public void Hide(GameObject thing, Vector2Int cell)
    {
        if (IsOpen(cell)) return;
        thing.SetActive(false);
        if (!_sleeping.TryGetValue(cell, out List<GameObject> things)) _sleeping.Add(cell, things = new List<GameObject>());
        things.Add(thing);
    }

    // ===== Scouting =====

    /// <summary>The nearest covered cell the scout can go to. Scouts go to different cells while there is a choice.</summary>
    public bool TryGetFrontier(Component scout, Func<Vector3, bool> canGo, out Vector3 place)
    {
        place = default;
        if (_layout == null) return false;

        Vector2Int? shared = null;
        _goals.Remove(scout);
        _steps.Clear();
        _queue.Clear();
        Vector2Int start = CellOf(scout.transform.position);
        _steps[start] = 0;
        _queue.Enqueue(start);
        while (_queue.Count > 0)
        {
            Vector2Int cell = _queue.Dequeue();
            if (!IsOpen(cell))
            {
                if (!canGo(_generator.CellToWorld(cell))) continue;
                if (_goals.ContainsValue(cell))
                {
                    shared ??= cell;
                    continue;
                }

                shared = cell;
                break;
            }

            foreach (Vector2Int step in RoundLayout.Directions) Visit(cell, cell + step);
        }

        _queue.Clear();
        if (shared == null) return false;
        _goals[scout] = shared.Value;
        place = _generator.CellToWorld(shared.Value);
        return true;
    }

    /// <summary>The scout does something else now, its goal is free for the others.</summary>
    public void ForgetGoal(Component scout) => _goals.Remove(scout);

    // ===== Picture =====

    private int IndexOf(Vector2Int cell) => (cell.y - _area.yMin) * _area.width + cell.x - _area.xMin;

    private void Fade()
    {
        _changing = false;
        float step = Time.deltaTime / OpeningTime;
        foreach (Vector2Int cell in _open.Concat(_columns))
        {
            int index = IndexOf(cell);
            if (_shown[index] < 1f)
            {
                _shown[index] = Mathf.Min(1f, _shown[index] + step);
                _changing |= _shown[index] < 1f;
            }
            _pixels[index] = (byte)(_shown[index] * 255f);
        }

        _map.SetPixelData(_pixels, 0);
        _map.Apply(false);
    }

    /// <summary>One triangle that covers the screen of every camera, the shader puts it there.</summary>
    private Renderer CreateCloud()
    {
        var cloud = new GameObject("Fog of war", typeof(MeshFilter), typeof(MeshRenderer));
        cloud.transform.SetParent(transform, false);
        cloud.GetComponent<MeshFilter>().mesh = new Mesh
        {
            vertices = new Vector3[3], triangles = new[] { 0, 1, 2 }, bounds = new Bounds(Vector3.zero, Vector3.one * 100000f)
        };
        var cloudRenderer = cloud.GetComponent<MeshRenderer>();
        cloudRenderer.sharedMaterial = _material;
        cloudRenderer.shadowCastingMode = ShadowCastingMode.Off;
        cloudRenderer.receiveShadows = false;
        return cloudRenderer;
    }
}
