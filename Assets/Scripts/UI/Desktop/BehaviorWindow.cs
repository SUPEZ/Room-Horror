using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

/// <summary>Groups of every role and what they do by themselves (docs-roomhorror/specs/behavior.md).</summary>
[AddComponentMenu("Room Horror/UI/Behavior Window")]
public sealed class BehaviorWindow : MonoBehaviour
{
    [SerializeField, Tooltip("Copied for every group")] private GroupRow _groupTemplate;
    [SerializeField, Tooltip("The list of works of a group")] private PopupMenu _menu;
    [SerializeField] private TMP_Text _status;
    [SerializeField, Tooltip("A tribesman in the list")] private Sprite _tribesman;

    private readonly List<(GameObject row, Action refresh)> _rows = new List<(GameObject, Action)>();
    private List<TribeGroup> _groups = new List<TribeGroup>();
    private float _nextRefresh;

    private void Awake() => _groupTemplate.gameObject.SetActive(false);

    private void OnEnable()
    {
        Upgrades.Changed += RefreshNow;
        RefreshNow();
    }

    private void OnDisable() => Upgrades.Changed -= RefreshNow;

    private void RefreshNow() => _nextRefresh = 0f;

    private void Update()
    {
        // The dungeon master appears together with the generated base.
        if (Time.unscaledTime < _nextRefresh || DungeonMaster.Current == null) return;
        _nextRefresh = Time.unscaledTime + 0.25f;
        // The open menu belongs to a row, the rows stay under it.
        if (!_menu.IsOpen && (_rows.Count == 0 || IsOutdated)) Fill();
        Refresh();
    }

    private bool IsOutdated => !_groups.SequenceEqual(LivingGroups());

    /// <summary>Groups of the roles that have living tribesmen.</summary>
    private static List<TribeGroup> LivingGroups() => CharacterTaskManager.Instance.RegisteredCharacters
        .Where(unit => unit.Character.CharacterHealth.CurrentHealth > 0f).Select(unit => unit.Role).Distinct().OrderBy(role => role)
        .SelectMany(TribeBehavior.GroupsOf).ToList();

    private void Fill()
    {
        foreach (var line in _rows) Destroy(line.row);
        _rows.Clear();
        _groups = LivingGroups();
        foreach (TribeGroup group in _groups) AddGroup(group);
    }

    private void AddGroup(TribeGroup group)
    {
        GroupRow row = Instantiate(_groupTemplate, _groupTemplate.transform.parent);
        row.gameObject.SetActive(true);
        row.Icon.sprite = _tribesman;
        row.Icon.color = CharacterSpawner.Instance.GetRole(group.Role).LightColor;
        row.Choice.onClick.AddListener(() => ShowChoices(group));
        row.Flees.onValueChanged.AddListener(flees => Do(() => TribeBehavior.SetFlees(group, flees)));
        row.NewGroup.onClick.AddListener(() => Do(() => TribeBehavior.Add(group.Role)));
        row.Remove.onClick.AddListener(() => Do(() => TribeBehavior.Remove(group)));
        row.Take.onClick.AddListener(() => Do(() => TribeBehavior.TryTake(group)));
        row.GiveBack.onClick.AddListener(() => Do(() => TribeBehavior.TryGiveBack(group)));
        _rows.Add((row.gameObject, () => Show(row, group)));
    }

    private static void Show(GroupRow row, TribeGroup group)
    {
        List<CharacterRoleProfile> units = TribeBehavior.UnitsOf(group);
        string role = Loc.T(CharacterSpawner.Instance.GetRole(group.Role).Title);
        bool isFirst = TribeBehavior.IsFirst(group);
        row.Title.text = isFirst ? Loc.F("{0}: {1}", role, units.Count)
            : Loc.F("{0}, группа {1}: {2}", role, TribeBehavior.GroupsOf(group.Role).IndexOf(group) + 1, units.Count);

        TribeWork work = WorkOf(group);
        row.Activity.text = AutomationWindow.Describe(units, work == TribeWork.AtTable ? "без места у стола: {0}" : null);
        row.Choice.GetComponentInChildren<TMP_Text>().text = Loc.T(NameOf(work));
        row.Flees.SetIsOnWithoutNotify(group.Flees);
        row.Flees.GetComponentInChildren<TMP_Text>().text = Loc.T("Убегать из боя");
        SetCaption(row.NewGroup, Loc.T("Новая группа"));
        SetCaption(row.Remove, Loc.T("Убрать группу"));
        row.Take.interactable = !isFirst && TribeBehavior.UnitsOf(TribeBehavior.GroupsOf(group.Role)[0]).Count > 0;
        row.GiveBack.interactable = units.Count > 0;
        row.Arrange(isFirst, work != TribeWork.OfRole, HintFor(group.Role, work));
    }

    /// <summary>A work the role does not know acts as its first one.</summary>
    private static TribeWork WorkOf(TribeGroup group)
    {
        TribeWork[] choices = TribeBehavior.ChoicesOf(group.Role);
        return choices.Contains(group.Work) ? group.Work : choices[0];
    }

    private static string HintFor(CharacterRoleType role, TribeWork work)
    {
        if (Automation.SwitchOf(role) is UpgradeType type && !Automation.IsOn(type))
            return Upgrades.Has(type) ? Loc.F("включите «{0}» в окне «Автоматизация»", Loc.T(AutomationWindow.NameOf(type)))
                : Loc.F("изучите «{0}» в дереве улучшений", NodeTitle(type));
        if (work != TribeWork.AtTable || ScholarTables.Current.Standing.Count > 0) return null;
        return DungeonMaster.IsKnown(MachineType.ScholarTable) ? Loc.T("стол ставится в окне данж-мастера, вкладка «Станки»") : Loc.T("чертёж стола лежит в подземелье");
    }

    private static string NodeTitle(UpgradeType type) => Loc.T(Upgrades.Current.Tree.Nodes.First(node => node.Type == type).Title);

    private static string NameOf(TribeWork work) => work switch
    {
        TribeWork.AnyResource => "Любой ресурс",
        TribeWork.Cardboard => "Картон",
        TribeWork.Iron => "Железо",
        TribeWork.Circuits => "Электросхемы",
        TribeWork.ExceptBoss => "Всех, кроме босса",
        TribeWork.WithBoss => "Всех и босса",
        TribeWork.Wait => "Ждать",
        TribeWork.AtTable => "Работать у стола",
        TribeWork.Explore => "Изучать подземелье",
        _ => ""
    };

    private void ShowChoices(TribeGroup group) => _menu.Show(Loc.T("Поведение"), TribeBehavior.ChoicesOf(group.Role).Select(work =>
        TribeBehavior.IsKnown(work) ? new PopupMenu.Item(Loc.T(NameOf(work)), () => Do(() => TribeBehavior.SetWork(group, work)))
            : new PopupMenu.Item(Loc.F("{0} — изучите «{1}»", Loc.T(NameOf(work)), NodeTitle(UpgradeType.AutoBoss)), null)).ToArray());

    private void Do(Action change)
    {
        change();
        // A removed group must not be shown until the next update.
        if (IsOutdated) Fill();
        else Refresh();
    }

    private void Refresh()
    {
        foreach (var line in _rows) line.refresh();
        _status.text = Loc.T("Новые соплеменники попадают в первую группу");
    }

    private static void SetCaption(Component button, string caption) => button.GetComponentInChildren<TMP_Text>().text = caption;
}
