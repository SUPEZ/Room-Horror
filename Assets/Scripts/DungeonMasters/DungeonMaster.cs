using System;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using GameResources;
using MoreMountains.TopDownEngine;
using UnityEngine;
using UnityEngine.AI;

/// <summary>Machines the dungeon master builds. The order is the order of DungeonMaster machines and of the save file.</summary>
public enum MachineType
{
    /// <summary>Presses cardboard: every worker carries more.</summary>
    Press = 0,
    /// <summary>Sharpens weapons: every tribesman hits harder.</summary>
    Grinder = 1,
    /// <summary>Laminates cardboard: every tribesman has more health.</summary>
    Laminator = 2,
    /// <summary>Brings resources closer: workers gather faster. Taught by the upgrade tree.</summary>
    Conveyor = 3,
    /// <summary>Scientists give more scholarship. Taught by the upgrade tree.</summary>
    Microscope = 4,
    /// <summary>A scientist works at it. There can be many of them and they have no levels: only the blueprint and the price are here, the rest is in ScholarTables.</summary>
    ScholarTable = 5
}

/// <summary>
/// The dungeon master in the middle of the base. Workers feed it with resources, for them it builds machines
/// and makes new tribesmen.
/// </summary>
[AddComponentMenu("Room Horror/Dungeon Master")]
public class DungeonMaster : MonoBehaviour
{
    [Serializable]
    public class Machine
    {
        public string Title;
        [Tooltip("{0} is the number it gives")] public string Effect;
        [Min(0f), Tooltip("What one level gives, percents as they are shown: 20, not 0.2")] public float PerLevel;
        public Sprite Sprite;
        [Tooltip("Offset from the dungeon master where the machine stands in slots of the first version")] public Vector3 Place;
    }

    /// <summary>Tribesmen are made of it.</summary>
    public const ResourceType Currency = ResourceType.Wood;

    /// <summary>Machines whose blueprints lie in rounds, in the order they are found. The others are taught by the upgrade tree.</summary>
    private static readonly MachineType[] Blueprints = { MachineType.ScholarTable, MachineType.Press, MachineType.Grinder, MachineType.Laminator };

    [Header("Picture")]
    [SerializeField, Tooltip("The 2D sprite, it stays at the edge of the footprint that is nearest to the camera")] private Transform _picture;
    [SerializeField, Tooltip("It lies under the picture and moves with it")] private Transform _shadow;
    [SerializeField, Tooltip("Place on the floor taken by the dungeon master")] private BoxCollider _footprint;

    [Header("Feeding")]
    [SerializeField, Min(0.5f), Tooltip("Distance from the footprint at which a unit gives its cargo away")] private float _feedingDistance = 2f;

    [Header("Machines")]
    [SerializeField, Tooltip("Indexed by MachineType")] private Machine[] _machines;
    [SerializeField] private BaseBuilding _machinePrefab;
    [SerializeField, Tooltip("Price of every level, there are as many levels as prices. The last one has to be learnt in the upgrade tree")] private Price[] _levelPrices = { new Price(80), new Price(160, 40), new Price(240, 80, 30), new Price(320, 120, 60) };
    [SerializeField, Range(0f, 0.5f), Tooltip("Discount on machines for every living scientist")] private float _scientistDiscount = 0.1f;

    private BaseBuilding[] _builtMachines;
    private Vector3 _pictureOffset;
    private Vector3 _pictureScale;
    private float _chewTime = 1f;

    /// <summary>The dungeon master of the current base, null until the base is generated.</summary>
    public static DungeonMaster Current { get; private set; }

    /// <summary>The player has clicked the dungeon master.</summary>
    public static event Action Clicked;

    public Machine[] Machines => _machines;
    public int MaxMachineLevel => Upgrades.Has(UpgradeType.FourthLevel) ? _levelPrices.Length : _levelPrices.Length - 1;
    public Bounds Footprint => _footprint.bounds;

    private void Awake()
    {
        Current = this;
        _builtMachines = new BaseBuilding[_machines.Length];
        // The prefab is composed for the default view: the camera looks to the north.
        _pictureOffset = _picture.position - NearEdge(Vector3.forward);
    }

    private void Start() => _pictureScale = _picture.localScale; // RotateTowardsCamera changes it in its Awake

    /// <summary>Puts the machines of the save slot where they stood.</summary>
    public void RestoreMachines()
    {
        SaveSlot slot = SaveSlot.Current;
        for (int i = 0; i < _machines.Length; i++)
        {
            if (MachineLevel((MachineType)i) == 0) continue;
            bool hasCell = i < slot.MachineCells.Count;
            PutMachine((MachineType)i, hasCell ? slot.MachineCells[i] : BaseGrid.FromWorld(transform.position + _machines[i].Place, _machinePrefab.Size));
        }
    }

    private void OnDestroy()
    {
        if (Current == this) Current = null;
    }

    private void LateUpdate()
    {
        if (Camera.main != null)
        {
            Vector3 forward = Vector3.ProjectOnPlane(Camera.main.transform.forward, Vector3.up).normalized;
            _picture.position = NearEdge(forward) + Quaternion.LookRotation(forward) * _pictureOffset;
            _shadow.position = new Vector3(_picture.position.x, _shadow.position.y, _picture.position.z);
        }

        _chewTime = Mathf.Min(1f, _chewTime + Time.deltaTime * 2.5f);
        float squash = Mathf.Sin(_chewTime * Mathf.PI * 2f) * 0.05f * (1f - _chewTime);
        _picture.localScale = Vector3.Scale(_pictureScale, new Vector3(1f + squash, 1f - squash, 1f));
    }

    /// <summary>Middle of the footprint edge that is nearest to a camera looking along the direction.</summary>
    private Vector3 NearEdge(Vector3 direction)
    {
        Vector3 half = _footprint.bounds.extents;
        float depth = Mathf.Abs(direction.x) * half.x + Mathf.Abs(direction.z) * half.z;
        Vector3 center = _footprint.bounds.center;
        return new Vector3(center.x, transform.position.y, center.z) - direction * depth;
    }

    public void Click() => Clicked?.Invoke();

    // ===== Feeding =====

    public bool IsNear(Vector3 position)
    {
        Vector3 edge = _footprint.ClosestPoint(new Vector3(position.x, _footprint.bounds.center.y, position.z));
        return Vector3.ProjectOnPlane(edge - position, Vector3.up).magnitude <= _feedingDistance;
    }

    /// <summary>Reachable floor beside the dungeon master, on the side the unit comes from.</summary>
    public Vector3 FeedingPoint(Vector3 from)
    {
        Vector3 edge = _footprint.ClosestPoint(new Vector3(from.x, _footprint.bounds.center.y, from.z));
        edge.y = 0f;
        return NavMesh.SamplePosition(edge, out NavMeshHit hit, 4f, NavMesh.AllAreas) ? hit.position : edge;
    }

    /// <param name="isAtCamp">The cargo was left at the camp of the round, the dungeon master gets it from there.</param>
    public void Feed(ResourceType type, int amount, bool isAtCamp = false)
    {
        CollectedResourcesManager.Instance.AddResource(type, Mathf.RoundToInt(amount * RoundManager.FactorOf(AltarGifts.Bounty)));
        if (!isAtCamp) _chewTime = 0f;
        Sound.Play(SoundId.CargoDelivered, isAtCamp ? RoundCamp.Current.transform.position : transform.position);
        RoundManager.Instance.SaveSoon();
    }

    // ===== Purchases =====

    public static int MachineLevel(MachineType machine)
    {
        var levels = SaveSlot.Current.Machines;
        return (int)machine < levels.Count ? levels[(int)machine] : 0;
    }

    /// <summary>What the machine gives now, 0 until it is built.</summary>
    public static float BonusOf(MachineType machine) => Current ? Current.Grown(machine, MachineLevel(machine)) : 0f;

    /// <summary>The bonus of so many levels, with what the neighbours add.</summary>
    private float Grown(MachineType machine, int level)
    {
        float bonus = level * PerLevel(machine) * (100 + NeighbourBonus(machine)) / 100f;
        return machine == MachineType.Press ? Mathf.Ceil(bonus) : bonus; // pieces of cargo: the share of a neighbour must not be rounded away
    }

    private float PerLevel(MachineType machine) => _machines[(int)machine].PerLevel + machine switch
    {
        MachineType.Press => Upgrades.Of(UpgradeType.BetterPress),
        MachineType.Grinder => Upgrades.Of(UpgradeType.BetterGrinder),
        MachineType.Laminator => Upgrades.Of(UpgradeType.BetterLaminator),
        _ => 0f
    };

    /// <summary>Percent the neighbours of a standing machine add to it, 0 without neighbours.</summary>
    public static int NeighbourBonus(MachineType machine)
    {
        BaseBuilding building = Current ? Current._builtMachines[(int)machine] : null;
        return building ? BaseBuilding.PerNeighbour * BaseBuilding.Neighbours(building.Cells, machine, building).Count() : 0;
    }

    /// <summary>For the player: what the machine gives now, or what its first level will give.</summary>
    public string EffectOf(MachineType machine) => Loc.F(_machines[(int)machine].Effect, Grown(machine, Mathf.Max(1, MachineLevel(machine))));

    /// <summary>The upgrade that teaches the machine, null when its blueprint lies in rounds.</summary>
    private static UpgradeType? TaughtBy(MachineType machine) => machine switch
    {
        MachineType.Conveyor => UpgradeType.Conveyor,
        MachineType.Microscope => UpgradeType.Microscope,
        _ => null
    };

    public static bool HasBlueprint(MachineType machine) => Blueprints.Contains(machine);

    public static int BlueprintCount => Blueprints.Length;

    /// <summary>Its blueprint was found or its upgrade is learnt. Unknown machines are not shown to the player.</summary>
    public static bool IsKnown(MachineType machine) => MachineLevel(machine) > 0
        || (TaughtBy(machine) is UpgradeType upgrade ? Upgrades.Has(upgrade) : SaveSlot.Current.Blueprints.Contains(machine));

    /// <summary>The machine whose blueprint is found next.</summary>
    public MachineType? NextUnknown
    {
        get
        {
            foreach (MachineType machine in Blueprints)
                if (!IsKnown(machine)) return machine;
            return null;
        }
    }

    public void Learn(MachineType machine)
    {
        if (IsKnown(machine)) return;
        SaveSlot.Current.Blueprints.Add(machine);
        RoundManager.Instance.SaveProgress();
    }

    /// <summary>Price of the next level, scientists and thrift make it lower.</summary>
    public Price MachinePrice(MachineType machine)
    {
        int scientists = CharacterTaskManager.Instance.GetCharactersByRole(CharacterRoleType.Scientist).Count;
        float discount = Mathf.Min(0.5f, scientists * _scientistDiscount) + Upgrades.Of(UpgradeType.Thrift) / 100f;
        return _levelPrices[Mathf.Min(MachineLevel(machine), MaxMachineLevel - 1)] * (1f - discount);
    }

    /// <summary>Workers are the only income: without one and without cardboard for one the player could not go on.</summary>
    public int TribesmanPrice(CharacterRoleType role)
    {
        int price = CharacterSpawner.Instance.GetRole(role).Price;
        // While a slot is being loaded the tribe is not here yet, that does not make it dead.
        RoundManager.RoundState state = RoundManager.Instance.State;
        if (role != CharacterRoleType.Worker || (state != RoundManager.RoundState.AtBase && state != RoundManager.RoundState.Lost)) return price;

        List<CharacterRoleProfile> living = Living();
        bool isFree = living.Count == 0 || (living.All(unit => unit.Role != CharacterRoleType.Worker)
            && CollectedResourcesManager.Instance.GetAmount(Currency) < price);
        return isFree ? 0 : price;
    }

    /// <summary>Builds the first level of a known machine on a free place.</summary>
    public bool TryBuildMachine(MachineType machine, Vector2Int cell)
    {
        if (!IsKnown(machine) || MachineLevel(machine) > 0) return false;
        if (BaseGrid.Check(cell, _machinePrefab.Size) != BaseGrid.Place.Free || !MachinePrice(machine).TryPay()) return false;

        SetLevel(machine, 1);
        PutMachine(machine, cell);
        StoreCell(machine, cell);
        ApplyMachines();
        return true;
    }

    /// <summary>Lets the player choose the place, the click pays.</summary>
    public BuilderMode.Plan PlanOf(MachineType type) => type == MachineType.ScholarTable ? ScholarTables.Current.Plan : new BuilderMode.Plan
    {
        Title = _machines[(int)type].Title, Machine = type, Prefab = _machinePrefab, Sprite = _machines[(int)type].Sprite, Build = cell => TryBuildMachine(type, cell)
    };

    public bool TryUpgradeMachine(MachineType machine)
    {
        int level = MachineLevel(machine);
        if (level == 0 || level >= MaxMachineLevel || !MachinePrice(machine).TryPay()) return false;

        SetLevel(machine, level + 1);
        Sound.Play(SoundId.MachineUpgraded);
        ApplyMachines();
        return true;
    }

    public BaseBuilding GetMachine(MachineType machine) => _builtMachines[(int)machine];

    private static void SetLevel(MachineType machine, int level)
    {
        var levels = SaveSlot.Current.Machines;
        while (levels.Count <= (int)machine) levels.Add(0);
        levels[(int)machine] = level;
    }

    /// <summary>After every change of the machines and of their places: levels and neighbours change the tribe.</summary>
    public void ApplyMachines()
    {
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters) CharacterSpawner.Instance.ApplyStats(unit);
        RoundManager.Instance.SaveProgress();
    }

    public bool TryMakeTribesman(CharacterRoleType role)
    {
        int price = TribesmanPrice(role);
        if (price > 0 && !CollectedResourcesManager.Instance.TrySpendResource(Currency, price)) return false;

        CharacterSpawner.Instance.SpawnCharacter(role);
        Sound.Play(SoundId.TribesmanMade);
        RoundManager.Instance.SaveProgress();
        return true;
    }

    // The engine does not destroy the dead: it switches them off, some time after the death.
    private static List<CharacterRoleProfile> Living() => CharacterTaskManager.Instance.RegisteredCharacters
        .Where(unit => unit.isActiveAndEnabled && unit.Character.CharacterHealth.CurrentHealth > 0).ToList();

    /// <summary>Cardboard that comes back for a tribesman.</summary>
    public static int RecyclePrice(CharacterRoleType role) => CharacterSpawner.Instance.GetRole(role).Price / 2;

    /// <summary>The last tribesman stays. So does the last worker: the next one can be free, and cardboard would come out of nothing.</summary>
    public static bool CanRecycle(CharacterRoleProfile unit)
    {
        List<CharacterRoleProfile> living = Living();
        return living.Count > 1 && living.Contains(unit)
            && (unit.Role != CharacterRoleType.Worker || living.Count(other => other.Role == CharacterRoleType.Worker) > 1);
    }

    public bool TryRecycle(CharacterRoleProfile unit)
    {
        if (!CanRecycle(unit)) return false;

        Sound.Play(SoundId.Recycled);

        CollectedResourcesManager.Instance.AddResource(Currency, RecyclePrice(unit.Role));
        if (unit.Gatherer) unit.Gatherer.GiveCargo();
        unit.gameObject.SetActive(false); // leaves the tribe at once
        Destroy(unit.gameObject);
        RoundManager.Instance.SaveProgress();
        return true;
    }

    private void PutMachine(MachineType type, Vector2Int cell)
    {
        Machine machine = _machines[(int)type];
        BaseBuilding building = Instantiate(_machinePrefab, transform.parent);
        building.GetComponentInChildren<SpriteRenderer>().sprite = machine.Sprite;
        building.Setup(machine.Title, type, cell, moved =>
        {
            StoreCell(type, moved);
            ApplyMachines();
        });
        _builtMachines[(int)type] = building;
    }

    // A slot of the first version gets the cells of all its machines at once: the list has no holes.
    private void StoreCell(MachineType machine, Vector2Int cell)
    {
        var cells = SaveSlot.Current.MachineCells;
        for (int i = cells.Count; i <= (int)machine; i++) cells.Add(_builtMachines[i] ? _builtMachines[i].Cell : Vector2Int.zero);
        cells[(int)machine] = cell;
    }
}
