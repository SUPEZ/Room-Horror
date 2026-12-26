using System;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using GameResources;
using UnityEngine;
using Order = SquadOrderRunner.Order;
using Random = UnityEngine.Random;

/// <summary>
/// What the tribe has learnt (docs-roomhorror/specs/upgrades.md). Scientists who work give scholarship, its levels give points,
/// points and resources buy the nodes of the tree. Every system asks here for the upgrades it depends on.
/// </summary>
[RequireComponent(typeof(DungeonMaster))]
[AddComponentMenu("Room Horror/Upgrades")]
public sealed class Upgrades : MonoBehaviour
{
    [SerializeField] private UpgradeTree _tree;

    [Header("Scholarship, for one scientist who explores the dungeon")]
    [SerializeField, Min(0)] private int _perRoom = 5;
    [SerializeField, Min(0), Tooltip("A blueprint, a map or a captive")] private int _perFind = 10;
    [SerializeField, Min(0f), Tooltip("A dead boss, for every cell of the way to it")] private float _perBossCell = 0.5f;

    [Header("Scientists at work")]
    [SerializeField, Min(0.1f), Tooltip("A scientist at a table gives one scholarship in so many seconds")] private float _secondsAtTable = 6f;
    [SerializeField, Tooltip("What the magnifier finds: one of these, a kind that lies so deep in the round")] private Price _magnifierFind = new Price(10, 5, 2);

    [Header("Levels")]
    [SerializeField, Min(1)] private int _firstLevel = 40;
    [SerializeField, Min(0), Tooltip("Every next level costs more by so many percent")] private int _levelStep = 10;

    // While the slot is closed: nothing for a short break, not more than a night, a quarter of the pace of a table.
    private const float ShortestAbsence = 5f * 60f;
    private const float LongestAbsence = 8f * 60f * 60f;
    private const float AbsentPace = 0.25f;

    private readonly UpgradeTree.Node[] _learnt = new UpgradeTree.Node[Enum.GetValues(typeof(UpgradeType)).Length];
    private float _unfinished; // less than one scholarship, a table gives it bit by bit

    /// <summary>Null until the base is generated, like the dungeon master.</summary>
    public static Upgrades Current { get; private set; }

    /// <summary>Something was learnt or scholarship has grown.</summary>
    public static event Action Changed;

    public UpgradeTree Tree => _tree;

    private void Awake()
    {
        Current = this;
        foreach (string stored in SaveSlot.Current.Upgrades)
        {
            UpgradeTree.Node node = Array.Find(_tree.Nodes, candidate => candidate.Type.ToString() == stored);
            if (node != null) _learnt[(int)node.Type] = node;
            else Debug.LogWarning($"[Upgrades] Unknown upgrade '{stored}' of the save slot is skipped.", this);
        }
    }

    private void Start() => InvokeRepeating(nameof(StudyAtTables), 1f, 1f);

    private void OnDestroy()
    {
        if (Current == this) Current = null;
    }

    // ===== Effects =====

    public static bool Has(UpgradeType type) => Current && Current._learnt[(int)type] != null;

    /// <summary>The number of a learnt upgrade, 0 until it is learnt.</summary>
    public static float Of(UpgradeType type) => Has(type) ? Current._learnt[(int)type].Value : 0f;

    // ===== Scholarship =====

    /// <summary>Scientists who sit at tables now.</summary>
    public static int AtTables => CountScientists(runner => runner.Current == Order.Work && runner.IsInPlace);

    /// <summary>Scientists who explore the dungeon now.</summary>
    public static int Explorers => CountScientists(runner => runner.Current == Order.Inspect);

    private static int CountScientists(Func<SquadOrderRunner, bool> isBusy) =>
        CharacterTaskManager.Instance.GetCharactersByRole(CharacterRoleType.Scientist).Count(unit => isBusy(unit.GetComponent<SquadOrderRunner>()));

    /// <summary>The level of scholarship and what is gathered for the next one.</summary>
    public (int level, int gained, int needed) Progress => ProgressOf(SaveSlot.Current.Scholarship);

    public (int level, int gained, int needed) ProgressOf(int scholarship)
    {
        int level = 0, gained = scholarship, needed = _firstLevel;
        while (gained >= needed)
        {
            gained -= needed;
            needed = Mathf.RoundToInt(_firstLevel * Mathf.Pow(1f + _levelStep / 100f, ++level));
        }
        return (level, gained, needed);
    }

    /// <summary>Points that are not spent yet.</summary>
    public int Points => Mathf.Max(0, Progress.level - _learnt.Sum(node => node != null ? node.Points : 0));

    public void StudyRooms(int count) => Study(_perRoom * count * Explorers);
    public void StudyFind() => Study(_perFind * Explorers);
    public void StudyBoss(int distance) => Study(_perBossCell * distance * Explorers);
    private void StudyAtTables() => Study(AtTables / _secondsAtTable);

    /// <summary>What the scientists have gathered at the tables while the slot was closed. Called once, when the tribe of the slot is back.</summary>
    public void StudyWhileClosed()
    {
        float away = (float)SaveSlot.Current.ClosedFor.TotalSeconds;
        if (away < ShortestAbsence) return;

        int places = ScholarTables.Current.Standing.Sum(table => ScholarTables.Current.IsBig(table) ? 4 : 1);
        int workers = CharacterTaskManager.Instance.GetCharactersByRole(CharacterRoleType.Scientist)
            .Count(unit => TribeBehavior.GroupOf(unit).Work == TribeWork.AtTable);
        int before = SaveSlot.Current.Scholarship;
        Study(Mathf.Min(places, workers) * Mathf.Min(away, LongestAbsence) * AbsentPace / _secondsAtTable, isSilent: true); // a slot opens with one sound

        int gained = SaveSlot.Current.Scholarship - before;
        if (gained > 0) CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.F("Пока игра была закрыта, учёные набрали учёности: {0}", gained), 8f);
    }

    private void Study(float scholarship, bool isSilent = false)
    {
        _unfinished += scholarship * (1f + (Of(UpgradeType.Degree) + DungeonMaster.BonusOf(MachineType.Microscope)) / 100f);
        int gained = Mathf.FloorToInt(_unfinished + 0.001f); // six sixths are a little less than one
        if (gained <= 0) return;

        _unfinished -= gained;
        int level = Progress.level;
        SaveSlot.Current.Scholarship += gained;
        if (Progress.level > level && !isSilent)
        {
            Sound.Play(SoundId.UpgradePoint);
            CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.T("Учёность выросла: есть очко улучшений"));
        }
        Changed?.Invoke();
    }

    /// <summary>A scientist has looked at a wall. With the magnifier it sometimes finds a little of what lies so deep in the round.</summary>
    public void Search(Vector3 place)
    {
        if (Random.value >= Of(UpgradeType.Magnifier) / 100f) return;

        Price find = FogOfWar.Current.ResourceAt(place) switch
        {
            ResourceType.Metal => new Price(0, _magnifierFind.Iron),
            ResourceType.Circuits => new Price(0, 0, _magnifierFind.Circuits),
            _ => new Price(_magnifierFind.Cardboard)
        };
        find *= RoundManager.FactorOf(AltarGifts.Bounty);
        find.Give();
        CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.F("Учёный нашёл у стены: {0}", find));
        RoundManager.Instance.SaveSoon();
    }

    // ===== Learning =====

    /// <summary>What has to be learnt before this node.</summary>
    public IEnumerable<UpgradeTree.Node> Missing(UpgradeTree.Node node) => _tree.Nodes.Where(other => node.After.Contains(other.Type) && !Has(other.Type));

    /// <summary>Takes the points and the price. False when something is not enough or not learnt before.</summary>
    public bool TryLearn(UpgradeTree.Node node)
    {
        if (Has(node.Type) || Missing(node).Any() || Points < node.Points || !node.Price.TryPay()) return false;

        _learnt[(int)node.Type] = node;
        Sound.Play(SoundId.UpgradeLearnt);
        SaveSlot.Current.Upgrades.Add(node.Type.ToString());
        Automation.SwitchOnLearnt(node.Type);
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters) CharacterSpawner.Instance.ApplyStats(unit);
        RoundManager.Instance.SaveProgress();
        Changed?.Invoke();
        return true;
    }
}
