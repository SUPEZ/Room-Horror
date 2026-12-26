using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MoreMountains.Tools;
using MoreMountains.TopDownEngine;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Serialization;

[DisallowMultipleComponent]
[AddComponentMenu("Room Horror/Spawners/Character Spawner")]
public class CharacterSpawner : MonoBehaviour
{
    [System.Serializable]
    public class RoleSpawnDefinition
    {
        public CharacterRoleType Role;
        public GameObject Prefab;
        public string Title;
        [Tooltip("What the role is good at, a few words for the price list")] public string Perk;
        [Min(0), Tooltip("Price of a new tribesman")] public int Price = 30;
        [Min(1)] public int Health = 100;
        [Min(1), Tooltip("Damage of one hit")] public int Damage = 5;
        [Min(1f)] public float WalkSpeed = 6f;
        [Min(1f), Tooltip("Under direct control, with the run key")] public float RunSpeed = 16f;
        public Color LightColor = Color.green;
    }

    [Header("Base Prefab")]
    [Tooltip("Default character prefab used when a role-specific prefab is not set. For example: AICrateCharacter.")]
    [SerializeField] private GameObject _defaultCharacterPrefab;

    [Header("Spawn Point")]
    [SerializeField] private Transform _spawnPoint;
    [SerializeField] private Transform _spawnParent;

    [Header("Role Overrides")]
    [SerializeField] private RoleSpawnDefinition[] _rolePrefabs;

    [FormerlySerializedAs("_warriorWeapon")]
    [SerializeField, Tooltip("Everyone fights with it, the damage comes from the role")] private Weapon _meleeWeapon;

    [Header("Worker Setup")]
    [SerializeField] private bool _ensureNavMeshPathfinder = true;
    [SerializeField] private bool _ensureWorkerGatherComponents = true;

    [Header("Runtime NavMesh")]
    [SerializeField] private bool _buildRuntimeNavMeshOnStart = true;
    [SerializeField] [Min(0f)] private float _runtimeNavMeshBuildDelay = 0.1f;
    [SerializeField] private LayerMask _runtimeNavMeshLayerMask = ~0;

    [Header("Spawn Placement")]
    [SerializeField] [Min(0.25f)] private float _spawnNavMeshSampleDistance = 4f;

    [Header("Debug")]
    [SerializeField] [Min(0f)] private float _debugSpawnSquareSide = 5f;
    [SerializeField] private bool _verboseLogs;
    [MMInspectorButton("DebugSpawnWorker")] public bool DebugSpawnWorkerButton;
    [MMInspectorButton("DebugSpawnWarrior")] public bool DebugSpawnWarriorButton;
    [MMInspectorButton("DebugSpawnScout")] public bool DebugSpawnScoutButton;
    [MMInspectorButton("DebugSpawnScientist")] public bool DebugSpawnScientistButton;
    [MMInspectorButton("DebugRebuildRuntimeNavMesh")] public bool DebugRebuildRuntimeNavMeshButton;

    private NavMeshSurface _fallbackRuntimeNavMeshSurface;
    private Coroutine _runtimeNavMeshBuildRoutine;

    public static CharacterSpawner Instance { get; private set; }

    public GameObject DefaultCharacterPrefab => _defaultCharacterPrefab;
    public Transform SpawnPoint => _spawnPoint != null ? _spawnPoint : transform;

    protected virtual void Awake()
    {
        Instance = this;
        if (_buildRuntimeNavMeshOnStart && FindObjectsByType<NavMeshSurface>(FindObjectsSortMode.None).Length == 0)
        {
            EnsureFallbackRuntimeNavMeshSurface();
        }
    }

    protected virtual void Start()
    {
        if (_buildRuntimeNavMeshOnStart && Application.isPlaying)
        {
            QueueRuntimeNavMeshBuild();
        }
    }

    public GameObject SpawnWorker()
    {
        return SpawnCharacter(CharacterRoleType.Worker);
    }

    public GameObject SpawnWarrior()
    {
        return SpawnCharacter(CharacterRoleType.Warrior);
    }

    public GameObject SpawnScout()
    {
        return SpawnCharacter(CharacterRoleType.Scout);
    }

    public GameObject SpawnScientist()
    {
        return SpawnCharacter(CharacterRoleType.Scientist);
    }

    public GameObject SpawnCharacter(CharacterRoleType role)
    {
        GameObject prefabToSpawn = ResolvePrefab(role);
        if (prefabToSpawn == null)
        {
            Debug.LogWarning($"[CharacterSpawner] No prefab configured for role {role} on {name}.", this);
            return null;
        }

        Transform point = SpawnPoint;
        // Everyone gets an own place, a tribe spawned in one frame would stand in one point.
        int index = CharacterTaskManager.Instance.RegisteredCharacters.Count % 12;
        Vector3 offset = Quaternion.Euler(0f, index * 137.5f, 0f) * Vector3.back * (Mathf.Sqrt(index) * 1.1f);
        return SpawnCharacter(role, point.position + offset);
    }

    /// <summary>A tribesman who appears in the round, not at the base.</summary>
    public GameObject SpawnCharacter(CharacterRoleType role, Vector3 place)
    {
        GameObject spawnedObject = Instantiate(ResolvePrefab(role), ResolveSpawnPosition(place), SpawnPoint.rotation, _spawnParent);
        ConfigureSpawnedCharacter(spawnedObject, role);
        return spawnedObject;
    }

    public GameObject SpawnCharacter(GameObject prefabOverride, CharacterRoleType role, Transform spawnOverride)
    {
        if (prefabOverride == null)
        {
            return SpawnCharacter(role);
        }

        Transform point = spawnOverride != null ? spawnOverride : SpawnPoint;
        Vector3 spawnPosition = ResolveSpawnPosition(point);
        GameObject spawnedObject = Instantiate(prefabOverride, spawnPosition, point.rotation, _spawnParent);
        ConfigureSpawnedCharacter(spawnedObject, role);
        return spawnedObject;
    }

    protected virtual void ConfigureSpawnedCharacter(GameObject spawnedObject, CharacterRoleType role)
    {
        if (spawnedObject == null)
        {
            return;
        }

        spawnedObject.name = role + "_" + spawnedObject.name;

        Character character = spawnedObject.GetComponent<Character>();
        CharacterRoleProfile roleProfile = GetOrAddComponent<CharacterRoleProfile>(spawnedObject);
        roleProfile.SetRole(role);

        if (_meleeWeapon && character)
        {
            var handler = GetOrAddComponent<CharacterHandleWeapon>(spawnedObject);
            if (!handler.InitialWeapon) handler.InitialWeapon = _meleeWeapon;
        }

        if (_ensureNavMeshPathfinder)
        {
            EnsureNavMeshPathfinder(spawnedObject, character);
        }

        if (_ensureWorkerGatherComponents && role == CharacterRoleType.Worker)
        {
            EnsureWorkerComponents(spawnedObject, character);
            roleProfile.RefreshCachedComponents();
        }

        if (role == CharacterRoleType.Medic) GetOrAddComponent<TribeMedic>(spawnedObject);

        if (character != null)
        {
            character.CacheAbilities();
            character.ForceAbilitiesInitialization();
        }

        CharacterProvider provider = spawnedObject.GetComponent<CharacterProvider>();
        if (provider != null)
        {
            provider.SetCharacterType(Character.CharacterTypes.AI);
        }

        if (character != null)
        {
            GetOrAddComponent<SquadOrderRunner>(spawnedObject);
            ApplyStats(roleProfile);
        }
    }

    public RoleSpawnDefinition GetRole(CharacterRoleType role)
    {
        RoleSpawnDefinition definition = System.Array.Find(_rolePrefabs, candidate => candidate.Role == role);
        return definition ?? new RoleSpawnDefinition { Role = role, Title = role.ToString() };
    }

    /// <summary>Roles the dungeon master can make now, in the order of the price list.</summary>
    public IEnumerable<CharacterRoleType> KnownRoles => _rolePrefabs.Select(definition => definition.Role).Where(IsKnown);

    private static bool IsKnown(CharacterRoleType role) =>
        role == CharacterRoleType.Guard ? Upgrades.Has(UpgradeType.Guard) : role != CharacterRoleType.Medic || Upgrades.Has(UpgradeType.Medic);

    // ===== Stats of a role with the bonuses of upgrades and machines =====

    public static int HealthOf(RoleSpawnDefinition role) =>
        Mathf.RoundToInt((role.Health + Upgrades.Of(UpgradeType.DenseCardboard) + DungeonMaster.BonusOf(MachineType.Laminator))
            * SoulUpgrades.FactorOf(SoulUpgradeType.Health) * RoundManager.FactorOf(AltarGifts.ThickCardboard));

    /// <summary>Damage of one hit, with one decimal: whole numbers would hide the first levels of a small bonus.</summary>
    public static float DamageOf(RoleSpawnDefinition role)
    {
        float training = role.Role == CharacterRoleType.Warrior ? Upgrades.Of(UpgradeType.WarriorTraining) : 0f;
        return Mathf.Round(role.Damage * (1f + (training + DungeonMaster.BonusOf(MachineType.Grinder)) / 100f)
            * SoulUpgrades.FactorOf(SoulUpgradeType.Damage) * RoundManager.FactorOf(AltarGifts.Fury) * 10f) / 10f;
    }

    // A unit that walks faster runs past the turns of a corridor.
    private const float MaxWalkSpeed = 16f;

    public static float SpeedOf(RoleSpawnDefinition role) => Mathf.Min(MaxWalkSpeed, role.WalkSpeed * Pace);

    private static float Pace => (1f + Upgrades.Of(UpgradeType.LightSoles) / 100f)
        * SoulUpgrades.FactorOf(SoulUpgradeType.Speed) * RoundManager.FactorOf(AltarGifts.QuickFeet);

    /// <summary>Called again after anything that changes the stats: machines, upgrades, souls, gifts.</summary>
    public void ApplyStats(CharacterRoleProfile unit)
    {
        RoleSpawnDefinition role = GetRole(unit.Role);
        unit.GetComponentInChildren<Light>().color = role.LightColor;

        CharacterMovement movement = unit.Character.FindAbility<CharacterMovement>();
        movement.WalkSpeed = SpeedOf(role);
        movement.ResetSpeed();
        unit.Character.FindAbility<CharacterRun>().RunSpeed = role.RunSpeed * Pace;

        unit.GetComponent<SquadOrderRunner>().Damage = DamageOf(role);
        if (unit.Gatherer != null)
        {
            unit.Gatherer.ExtraCapacity = Mathf.RoundToInt(Upgrades.Of(UpgradeType.StrongHands) + DungeonMaster.BonusOf(MachineType.Press));
            unit.Gatherer.WorkSpeed = (1f + (Upgrades.Of(UpgradeType.QuickHands) + DungeonMaster.BonusOf(MachineType.Conveyor)) / 100f)
                * SoulUpgrades.FactorOf(SoulUpgradeType.Gathering) * RoundManager.FactorOf(AltarGifts.QuickFeet);
        }

        Health health = unit.Character.CharacterHealth;
        float maximum = HealthOf(role);
        float current = health.CurrentHealth + maximum - health.MaximumHealth;
        health.InitialHealth = health.MaximumHealth = maximum;
        // The dying must not come back to life, and the living must not die when a gift or a bonus is gone.
        if (health.CurrentHealth > 0f) health.SetHealth(Mathf.Max(1f, current));
    }

    protected virtual void EnsureWorkerComponents(GameObject spawnedObject, Character character)
    {
        if (character == null)
        {
            Debug.LogWarning($"[CharacterSpawner] {spawnedObject.name} has no Character component. Worker setup skipped.", this);
            return;
        }

        EnsureNavMeshPathfinder(spawnedObject, character);

        CharacterGatherer gatherer = spawnedObject.GetComponent<CharacterGatherer>();
        if (gatherer == null)
        {
            gatherer = spawnedObject.AddComponent<CharacterGatherer>();
        }

        character.CacheAbilities();
        character.ForceAbilitiesInitialization();
        gatherer.RefreshCachedComponents();
    }

    protected virtual void EnsureNavMeshPathfinder(GameObject spawnedObject, Character character)
    {
        if (character == null)
        {
            return;
        }

        CharacterPathfinder3D pathfinder = character.FindAbility<CharacterPathfinder3D>();
        if (pathfinder == null)
        {
            spawnedObject.AddComponent<CharacterPathfinder3D>();
            character.CacheAbilities();
            character.ForceAbilitiesInitialization();
        }
    }

    protected virtual T GetOrAddComponent<T>(GameObject target) where T : Component
    {
        T component = target.GetComponent<T>();
        if (component == null)
        {
            component = target.AddComponent<T>();
        }

        return component;
    }

    protected virtual GameObject ResolvePrefab(CharacterRoleType role)
    {
        if (_rolePrefabs != null)
        {
            for (int i = 0; i < _rolePrefabs.Length; i++)
            {
                RoleSpawnDefinition definition = _rolePrefabs[i];
                if (definition != null && definition.Role == role && definition.Prefab != null)
                {
                    return definition.Prefab;
                }
            }
        }

        return _defaultCharacterPrefab;
    }

    protected virtual Vector3 ResolveSpawnPosition(Transform point)
    {
        Vector3 requestedPosition = point != null ? point.position : transform.position;
        return ResolveSpawnPosition(requestedPosition);
    }

    protected virtual Vector3 ResolveSpawnPosition(Vector3 requestedPosition)
    {
        if (!Application.isPlaying)
        {
            return requestedPosition;
        }

        if (NavMesh.SamplePosition(requestedPosition, out NavMeshHit navMeshHit, _spawnNavMeshSampleDistance, NavMesh.AllAreas))
        {
            return navMeshHit.position;
        }

        if (_buildRuntimeNavMeshOnStart)
        {
            BuildRuntimeNavMeshNow();
            if (NavMesh.SamplePosition(requestedPosition, out navMeshHit, _spawnNavMeshSampleDistance, NavMesh.AllAreas))
            {
                return navMeshHit.position;
            }
        }

        LogVerbose($"Spawn point for {name} was not on NavMesh. Using raw position {requestedPosition}.");
        return requestedPosition;
    }

    protected virtual Vector3 ResolveDebugSpawnPosition(Transform point)
    {
        Vector3 center = point != null ? point.position : transform.position;
        float halfSide = _debugSpawnSquareSide * 0.5f;
        Vector3 offset = new Vector3(
            Random.Range(-halfSide, halfSide),
            0f,
            Random.Range(-halfSide, halfSide));

        return ResolveSpawnPosition(center + offset);
    }

    protected virtual GameObject DebugSpawnCharacter(CharacterRoleType role)
    {
        GameObject prefabToSpawn = ResolvePrefab(role);
        if (prefabToSpawn == null)
        {
            Debug.LogWarning($"[CharacterSpawner] No prefab configured for role {role} on {name}.", this);
            return null;
        }

        Transform point = SpawnPoint;
        Vector3 spawnPosition = ResolveDebugSpawnPosition(point);
        GameObject spawnedObject = Instantiate(prefabToSpawn, spawnPosition, point.rotation, _spawnParent);
        ConfigureSpawnedCharacter(spawnedObject, role);
        return spawnedObject;
    }

    protected virtual void EnsureFallbackRuntimeNavMeshSurface()
    {
        _fallbackRuntimeNavMeshSurface = GetComponent<NavMeshSurface>();
        if (_fallbackRuntimeNavMeshSurface == null)
        {
            _fallbackRuntimeNavMeshSurface = gameObject.AddComponent<NavMeshSurface>();
        }

        _fallbackRuntimeNavMeshSurface.collectObjects = CollectObjects.All;
        _fallbackRuntimeNavMeshSurface.layerMask = _runtimeNavMeshLayerMask;
        _fallbackRuntimeNavMeshSurface.useGeometry = NavMeshCollectGeometry.RenderMeshes;
        _fallbackRuntimeNavMeshSurface.defaultArea = 0;
        _fallbackRuntimeNavMeshSurface.ignoreNavMeshAgent = true;
        _fallbackRuntimeNavMeshSurface.ignoreNavMeshObstacle = true;
    }

    protected virtual void QueueRuntimeNavMeshBuild()
    {
        if (_runtimeNavMeshBuildRoutine != null)
        {
            StopCoroutine(_runtimeNavMeshBuildRoutine);
        }

        _runtimeNavMeshBuildRoutine = StartCoroutine(BuildRuntimeNavMeshAfterDelay());
    }

    protected virtual IEnumerator BuildRuntimeNavMeshAfterDelay()
    {
        if (_runtimeNavMeshBuildDelay > 0f)
        {
            yield return new WaitForSeconds(_runtimeNavMeshBuildDelay);
        }
        else
        {
            yield return null;
        }

        BuildRuntimeNavMeshNow();
        _runtimeNavMeshBuildRoutine = null;
    }

    protected virtual void BuildRuntimeNavMeshNow()
    {
        NavMeshSurface[] surfaces = FindObjectsByType<NavMeshSurface>(FindObjectsSortMode.None);
        if (surfaces == null || surfaces.Length == 0)
        {
            EnsureFallbackRuntimeNavMeshSurface();
            surfaces = new[] { _fallbackRuntimeNavMeshSurface };
        }

        for (int i = 0; i < surfaces.Length; i++)
        {
            if (surfaces[i] != null && surfaces[i].isActiveAndEnabled)
            {
                surfaces[i].BuildNavMesh();
            }
        }

        LogVerbose($"Runtime NavMesh rebuilt by {name}. Surfaces: {surfaces.Length}.");
    }

    protected virtual void DebugSpawnWorker()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[CharacterSpawner] Debug spawn buttons work in Play Mode.", this);
            return;
        }

        DebugSpawnCharacter(CharacterRoleType.Worker);
    }

    [ContextMenu("Spawn hostile training target (Play Mode)")]
    private void SpawnTrainingTarget()
    {
        if (!Application.isPlaying) return;
        var target = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        target.name = "Hostile training target";
        target.layer = SquadOrderRunner.HostileLayer;
        target.transform.position = ResolveSpawnPosition(SpawnPoint.position + Vector3.right * 3f) + Vector3.up;
        target.AddComponent<Rigidbody>().isKinematic = true;
        target.AddComponent<Health>();
    }

    protected virtual void DebugSpawnWarrior()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[CharacterSpawner] Debug spawn buttons work in Play Mode.", this);
            return;
        }

        DebugSpawnCharacter(CharacterRoleType.Warrior);
    }

    protected virtual void DebugSpawnScout()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[CharacterSpawner] Debug spawn buttons work in Play Mode.", this);
            return;
        }

        DebugSpawnCharacter(CharacterRoleType.Scout);
    }

    protected virtual void DebugSpawnScientist()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[CharacterSpawner] Debug spawn buttons work in Play Mode.", this);
            return;
        }

        DebugSpawnCharacter(CharacterRoleType.Scientist);
    }

    protected virtual void DebugRebuildRuntimeNavMesh()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[CharacterSpawner] Runtime NavMesh rebuild works in Play Mode.", this);
            return;
        }

        BuildRuntimeNavMeshNow();
    }

    protected virtual void LogVerbose(string message)
    {
        if (_verboseLogs)
        {
            Debug.Log($"[CharacterSpawner] {message}", this);
        }
    }
}
