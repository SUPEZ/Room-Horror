using System;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using UnityEngine;

/// <summary>
/// What the tribe has learnt (docs-roomhorror/specs/upgrades.md). Scientists turn discoveries into scholarship, its levels give points,
/// points and resources buy the nodes of the tree. Every system asks here for the upgrades it depends on.
/// </summary>
[RequireComponent(typeof(DungeonMaster))]
[AddComponentMenu("Room Horror/Upgrades")]
public sealed class Upgrades : MonoBehaviour
{
    [SerializeField] private UpgradeTree _tree;

    [Header("Scholarship, for one scientist")]
    [SerializeField, Min(0)] private int _perRoom = 5;
    [SerializeField, Min(0), Tooltip("A blueprint, a map or a captive")] private int _perFind = 10;
    [SerializeField, Min(0f), Tooltip("A dead boss, for every cell of the way to it")] private float _perBossCell = 0.5f;
    [SerializeField, Min(1), Tooltip("More scientists change nothing")] private int _usefulScientists = 5;

    [Header("Levels")]
    [SerializeField, Min(1)] private int _firstLevel = 40;
    [SerializeField, Min(0), Tooltip("Every next level costs more by it")] private int _levelStep = 10;

    private readonly UpgradeTree.Node[] _learnt = new UpgradeTree.Node[Enum.GetValues(typeof(UpgradeType)).Length];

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

    private void OnDestroy()
    {
        if (Current == this) Current = null;
    }

    // ===== Effects =====

    public static bool Has(UpgradeType type) => Current && Current._learnt[(int)type] != null;

    /// <summary>The number of a learnt upgrade, 0 until it is learnt.</summary>
    public static float Of(UpgradeType type) => Has(type) ? Current._learnt[(int)type].Value : 0f;

    // ===== Scholarship =====

    /// <summary>Living scientists, only so many of them are useful at once.</summary>
    public int Scientists => Mathf.Min(_usefulScientists,
        CharacterTaskManager.Instance.GetCharactersByRole(CharacterRoleType.Scientist).Count(unit => unit.Character.CharacterHealth.CurrentHealth > 0));

    /// <summary>The level of scholarship and what is gathered for the next one.</summary>
    public (int level, int gained, int needed) Progress => ProgressOf(SaveSlot.Current.Scholarship);

    public (int level, int gained, int needed) ProgressOf(int scholarship)
    {
        int level = 0, gained = scholarship, needed = _firstLevel;
        for (; gained >= needed; needed += _levelStep, level++) gained -= needed;
        return (level, gained, needed);
    }

    /// <summary>Points that are not spent yet.</summary>
    public int Points => Mathf.Max(0, Progress.level - _learnt.Sum(node => node != null ? node.Points : 0));

    public void StudyRooms(int count) => Study(_perRoom * count);
    public void StudyFind() => Study(_perFind);
    public void StudyBoss(int distance) => Study(_perBossCell * distance);

    private void Study(float forOne)
    {
        int gained = Mathf.RoundToInt(forOne * Scientists * (1f + (Of(UpgradeType.Degree) + DungeonMaster.BonusOf(MachineType.Microscope)) / 100f));
        if (gained <= 0) return;

        int level = Progress.level;
        SaveSlot.Current.Scholarship += gained;
        if (Progress.level > level) CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.T("Учёность выросла: есть очко улучшений"));
        Changed?.Invoke();
    }

    // ===== Learning =====

    /// <summary>What has to be learnt before this node.</summary>
    public IEnumerable<UpgradeTree.Node> Missing(UpgradeTree.Node node) => _tree.Nodes.Where(other => node.After.Contains(other.Type) && !Has(other.Type));

    /// <summary>Takes the points and the price. False when something is not enough or not learnt before.</summary>
    public bool TryLearn(UpgradeTree.Node node)
    {
        if (Has(node.Type) || Missing(node).Any() || Points < node.Points || !node.Price.TryPay()) return false;

        _learnt[(int)node.Type] = node;
        SaveSlot.Current.Upgrades.Add(node.Type.ToString());
        Automation.SwitchOnLearnt(node.Type);
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters) CharacterSpawner.Instance.ApplyStats(unit);
        RoundManager.Instance.SaveProgress();
        Changed?.Invoke();
        return true;
    }
}
