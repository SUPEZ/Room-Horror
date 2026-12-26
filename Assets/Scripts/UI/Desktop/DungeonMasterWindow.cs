using System;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using GameResources;
using TMPro;
using UnityEngine;

/// <summary>For the resources it was fed with, the dungeon master makes tribesmen, builds machines and sells decor. One list for four tabs.</summary>
[AddComponentMenu("Room Horror/UI/Dungeon Master Window")]
public sealed class DungeonMasterWindow : MonoBehaviour
{
    private enum Tab { Units, Machines, Decor, Souls }

    // In the order of SoulUpgradeType
    private static readonly (string title, string effect)[] SoulTexts =
    {
        ("Злость", "+{0:0.#} % к урону"),
        ("Живучесть", "+{0:0.#} % к здоровью"),
        ("Сноровка", "+{0:0.#} % к добыче"),
        ("Прыть", "+{0:0.#} % к ходьбе")
    };

    [SerializeField, Tooltip("In the order of Tab")] private TabStrip _tabs;
    [SerializeField, Tooltip("Copied for every line of the open tab")] private ShopRow _rowTemplate;
    [SerializeField, Tooltip("Says why the list is empty")] private TMP_Text _hint;
    [SerializeField] private TMP_Text _status;
    [SerializeField, Tooltip("A tribesman in the list")] private Sprite _tribesman;
    [SerializeField, Tooltip("In the order of SoulUpgradeType")] private Sprite[] _soulIcons;

    private readonly List<(GameObject row, Action refresh)> _rows = new List<(GameObject, Action)>();
    private int _listed = -1; // roles and machines known when the list was filled
    private float _nextRefresh;

    private static BuilderMode Builder => CameraManager.Instance.GetComponent<BuilderMode>();

    private void Awake()
    {
        _rowTemplate.gameObject.SetActive(false);
        _tabs.Opened += _ => Fill();
    }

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
        if (_rows.Count == 0 || IsOutdated) Fill();
        Refresh();
    }

    private static List<MachineType> KnownMachines =>
        Enumerable.Range(0, DungeonMaster.Current.Machines.Length).Select(index => (MachineType)index).Where(DungeonMaster.IsKnown).ToList();

    private static int Known => KnownMachines.Count + CharacterSpawner.Instance.KnownRoles.Count();

    private bool IsOutdated => _listed != Known;

    private void Fill()
    {
        if (DungeonMaster.Current == null) return;
        foreach (var line in _rows) Destroy(line.row);
        _rows.Clear();
        _listed = Known;
        switch ((Tab)_tabs.Current)
        {
            case Tab.Units:
                foreach (CharacterRoleType role in CharacterSpawner.Instance.KnownRoles) AddTribesman(role);
                break;
            case Tab.Machines:
                foreach (MachineType machine in KnownMachines) AddMachine(machine);
                break;
            case Tab.Decor:
                foreach (Decor.Item item in Decor.Current.Items) AddDecor(item);
                break;
            case Tab.Souls:
                foreach (SoulUpgradeType type in SoulUpgrades.All) AddSoulUpgrade(type);
                break;
        }

        Refresh();
    }

    private void AddTribesman(CharacterRoleType role)
    {
        CharacterSpawner.RoleSpawnDefinition definition = CharacterSpawner.Instance.GetRole(role);
        ShopRow added = AddRow(_tribesman, row =>
        {
            row.Title.text = Loc.F("{0}, здоровье {1}", Loc.T(definition.Title), CharacterSpawner.HealthOf(definition));
            row.Details.text = Loc.T(definition.Perk) + "\n" + Loc.F("урон {0}, скорость {1:0.#}, обзор {2}", CharacterSpawner.DamageOf(definition), CharacterSpawner.SpeedOf(definition), FogOfWar.SightOf(role));
            SetCaption(row.Buy, Loc.T("Создать"));
            row.SetPrice(new Price(DungeonMaster.Current.TribesmanPrice(role)));
        });
        added.Icon.color = definition.LightColor;
        added.Buy.onClick.AddListener(() => Do(() => DungeonMaster.Current.TryMakeTribesman(role)));
    }

    private void AddMachine(MachineType type)
    {
        DungeonMaster master = DungeonMaster.Current;
        DungeonMaster.Machine machine = master.Machines[(int)type];
        ShopRow added = AddRow(machine.Sprite, row =>
        {
            if (type == MachineType.ScholarTable)
            {
                ShowTables(row);
                return;
            }

            int level = DungeonMaster.MachineLevel(type);
            row.Title.text = Loc.T(machine.Title);
            int neighbours = level > 0 ? DungeonMaster.NeighbourBonus(type) : 0;
            row.Details.text = master.EffectOf(type) + "\n" + (neighbours > 0 ? Loc.F("уровень {0}/{1}, соседи +{2} %", level, master.MaxMachineLevel, neighbours)
                : level > 0 ? Loc.F("уровень {0} из {1}", level, master.MaxMachineLevel)
                : DungeonMaster.HasBlueprint(type) ? Loc.T("чертёж найден, место 2×2") : Loc.T("изучен, место 2×2"));
            SetCaption(row.Buy, level == 0 ? Loc.T("Построить") : Loc.T("Улучшить"));
            SetCaption(row.More, Loc.T("Переставить"));
            row.More.gameObject.SetActive(level > 0);
            if (level < master.MaxMachineLevel) row.SetPrice(master.MachinePrice(type));
            else row.SetNote(Loc.T("предел"));
        });
        added.More.onClick.AddListener(() => Builder.Move(master.GetMachine(type)));
        added.Buy.onClick.AddListener(() => Do(() =>
        {
            if (DungeonMaster.MachineLevel(type) == 0) Builder.Begin(master.PlanOf(type));
            else master.TryUpgradeMachine(type);
        }));
    }

    /// <summary>Tables have no levels: any number can be bought, they are moved by their own menu.</summary>
    private static void ShowTables(ShopRow row)
    {
        int big = ScholarTables.Current.Standing.Count(ScholarTables.Current.IsBig);
        row.Title.text = Loc.T(ScholarTables.TitleOf(false));
        row.Details.text = Loc.F("стоит: {0}, больших: {1}", ScholarTables.Current.Standing.Count - big, big) + "\n" + Loc.T("4 квадратом — большой");
        SetCaption(row.Buy, Loc.T("Построить"));
        row.More.gameObject.SetActive(false);
        row.SetPrice(DungeonMaster.Current.MachinePrice(MachineType.ScholarTable));
    }

    private void AddDecor(Decor.Item item)
    {
        ShopRow added = AddRow(item.Picture, row =>
        {
            row.Title.text = Loc.T(item.Title);
            row.Details.text = Loc.T(item.Note) + "\n" + Loc.F("место {0}×{0}", item.Prefab.Size);
            SetCaption(row.Buy, Loc.T("Поставить"));
            row.SetPrice(item.Price);
        });
        added.Buy.onClick.AddListener(() => Builder.Begin(Decor.Current.PlanOf(item)));
    }

    private void AddSoulUpgrade(SoulUpgradeType type)
    {
        ShopRow added = AddRow(_soulIcons[(int)type], row =>
        {
            int level = SoulUpgrades.LevelOf(type);
            (string title, string effect) = SoulTexts[(int)type];
            row.Title.text = Loc.F("{0}, уровень {1}", Loc.T(title), level);
            row.Details.text = Loc.F("сейчас {0}", Loc.F(effect, SoulUpgrades.BonusAt(type, level))) + "\n"
                + Loc.F("дальше {0}", Loc.F(effect, SoulUpgrades.BonusAt(type, level + 1)));
            SetCaption(row.Buy, Loc.T("Усилить"));
            row.SetSoulPrice(SoulUpgrades.PriceOf(type));
        });
        // The pictures are 24×24, a whole size keeps their pixels.
        added.Icon.rectTransform.sizeDelta = new Vector2(24f, 24f);
        added.Icon.rectTransform.anchoredPosition += new Vector2(5f, -6f);
        added.Buy.onClick.AddListener(() => Do(() => SoulUpgrades.TryBuy(type)));
    }

    private ShopRow AddRow(Sprite icon, Action<ShopRow> refresh)
    {
        ShopRow row = Instantiate(_rowTemplate, _rowTemplate.transform.parent);
        row.gameObject.SetActive(true);
        row.Icon.sprite = icon;
        row.More.gameObject.SetActive(false);
        row.Details.textWrappingMode = TextWrappingModes.NoWrap; // a third line would lie on the next row
        _rows.Add((row.gameObject, () => refresh(row)));
        return row;
    }

    private void Do(Action purchase)
    {
        purchase();
        if (IsOutdated) Fill();
        else Refresh();
    }

    private void Refresh()
    {
        foreach (var line in _rows) line.refresh();

        var tab = (Tab)_tabs.Current;
        _hint.text = tab == Tab.Machines && _rows.Count == 0 ? Loc.T("Данж-мастер не помнит ни одного станка. Чертежи лежат в подземелье: начните кон и найдите комнату с рисунком на полу.") : "";
        _status.text = tab == Tab.Units ? Loc.F("В племени: {0}", CharacterTaskManager.Instance.RegisteredCharacters.Count)
            : tab == Tab.Machines ? Loc.F("Найдено чертежей: {0} из {1}", KnownMachines.Count(DungeonMaster.HasBlueprint), DungeonMaster.BlueprintCount)
            : tab == Tab.Decor ? Loc.T("Правая кнопка по вещи на базе — переставить или убрать")
            : Loc.F("Душ: {0}", CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls));
    }

    private static void SetCaption(Component button, string caption) => button.GetComponentInChildren<TMP_Text>().text = caption;
}
