using System;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using GameResources;
using MoreMountains.TopDownEngine;
using UnityEngine;
using Item = PopupMenu.Item;

/// <summary>Right click on a tribesman, an enemy or a thing at the base: what can be done with it, its name and its properties.</summary>
[RequireComponent(typeof(PopupMenu))]
[AddComponentMenu("Room Horror/UI/Unit Menu")]
public sealed class UnitMenu : MonoBehaviour
{
    private const int NameLimit = 16;

    [SerializeField] private MessageBox _messages;

    private PopupMenu _menu;
    private ManipulatorMode _selection;

    private void Awake() => _menu = GetComponent<PopupMenu>();

    private void Start()
    {
        _selection = CameraManager.Instance.GetComponent<ManipulatorMode>();
        _selection.UnitMenuRequested += Open;
        _selection.BuildingMenuRequested += Open;
        _selection.EnemyMenuRequested += Open;
    }

    private void OnDestroy()
    {
        if (!_selection) return;
        _selection.UnitMenuRequested -= Open;
        _selection.BuildingMenuRequested -= Open;
        _selection.EnemyMenuRequested -= Open;
    }

    // ===== Tribesmen =====

    public void Open(CharacterRoleProfile unit)
    {
        // Like icons: the right button selects what it hits.
        if (!_selection.SelectedUnits.Contains(unit.gameObject)) _selection.Select(unit.gameObject);
        string more = _selection.SelectedUnits.Count > 1 ? Loc.F(" и ещё {0}", _selection.SelectedUnits.Count - 1) : "";
        _menu.Show(unit.DisplayName + more,
            SpecialOrder(unit),
            new Item(Loc.T("Идти домой"), () => _selection.OrderReturn()),
            new Item(Loc.T("Управлять самому"), () => Control(unit)),
            Item.Line,
            new Item(Loc.T("Переименовать..."), () => AskForName(unit)),
            new Item(Loc.T("Утилизировать..."), DungeonMaster.CanRecycle(unit) ? () => AskToRecycle(unit) : (Action)null),
            Item.Line,
            new Item(Loc.T("Свойства"), () => ShowProperties(unit)));
    }

    /// <summary>What this role does best. Selected units of the same role do it too.</summary>
    private Item SpecialOrder(CharacterRoleProfile unit)
    {
        switch (unit.Role)
        {
            case CharacterRoleType.Warrior:
            case CharacterRoleType.Guard:
                return Order(Loc.T("Атаковать ближайшего врага"), unit, runner => runner.TryAttackNearest(), Loc.T("Врагов не видно"));
            case CharacterRoleType.Scout:
                return Order(Loc.T("Разведать ближайший туман"), unit, runner => runner.TryExplore(), Loc.T("Тумана, до которого можно дойти, нет"));
            case CharacterRoleType.Scientist:
                return Order(Loc.T("Идти к ближайшей находке"), unit, runner => runner.TryGoToFind(), Loc.T("Находок не видно"));
            case CharacterRoleType.Medic:
                return Order(Loc.T("Идти к раненому"), unit, runner => runner.GetComponent<TribeMedic>().TryGoToWounded(), Loc.T("Раненых нет"));
            default:
                return Order(Loc.T("Найти и добывать ресурс"), unit, runner => runner.TryProspect(), Loc.T("Ресурсов не видно, искать негде"));
        }
    }

    private Item Order(string caption, CharacterRoleProfile unit, Func<SquadOrderRunner, bool> order, string refused) => new Item(caption, () =>
    {
        List<CharacterRoleProfile> units = _selection.UnitsLike(unit);
        int accepted = units.Count(other => order(other.GetComponent<SquadOrderRunner>()));
        _selection.ReportOrder(accepted, units.Count, refused);
    });

    private void Control(CharacterRoleProfile unit)
    {
        if (!unit) return; // died while the menu was open
        _selection.SetPrimarySelection(unit.gameObject);
        unit.GetComponent<CharacterProvider>().TakeControl();
    }

    private void AskForName(CharacterRoleProfile unit) => _messages.Show(new MessageBox.Message
    {
        Kind = MessageBox.Kind.Question, Title = Loc.T("Переименовать"), Text = Loc.T("Новое имя. Пустая строка вернёт название роли."), Picture = unit.Portrait,
        Accept = "OK", Decline = Loc.T("Отмена"), Input = unit.DisplayName, InputLimit = NameLimit, Entered = name =>
        {
            if (!unit) return; // died while the player was typing
            name = name.Trim();
            unit.CustomName = name == Loc.T(RoleOf(unit).Title) ? "" : name;
            RoundManager.Instance.SaveProgress();
        }
    });

    private void AskToRecycle(CharacterRoleProfile unit) => _messages.Show(new MessageBox.Message
    {
        Kind = MessageBox.Kind.Question, Title = Loc.T("Утилизировать"), Picture = unit.Portrait,
        Text = Loc.F("{0} отправится под пресс. Данж-мастер вернёт за него {1}.", unit.DisplayName, new Price(DungeonMaster.RecyclePrice(unit.Role))),
        Accept = Loc.T("Утилизировать"), Decline = Loc.T("Отмена"), Accepted = () =>
        {
            // The game goes on behind the question.
            if (DungeonMaster.Current.TryRecycle(unit)) return;
            _selection.Tell(Loc.T("Поздно: погиб или остался последним"));
            Sound.Play(SoundId.UiError);
        }
    });

    private void ShowProperties(CharacterRoleProfile unit)
    {
        CharacterSpawner.RoleSpawnDefinition role = RoleOf(unit);
        var health = unit.Character.CharacterHealth;
        string text = $"{Loc.T(role.Title)}: {Loc.T(AboutRole(unit.Role))}\n" +
                      Loc.F("Здоровье: {0:0} из {1:0}", health.CurrentHealth, health.MaximumHealth) + "\n" +
                      Loc.F("Урон: {0}", CharacterSpawner.DamageOf(role)) + "\n" +
                      Loc.F("Скорость: {0:0.#} м/с", CharacterSpawner.SpeedOf(role)) + "\n" +
                      Loc.F("Обзор в тумане: {0} клеток", FogOfWar.SightOf(unit.Role));
        if (unit.Role == CharacterRoleType.Worker && unit.Gatherer) text += "\n" + Loc.F("Груз: {0} из {1}", unit.Gatherer.Cargo, unit.Gatherer.Capacity);

        _messages.Show(new MessageBox.Message { Title = Loc.F("Свойства: {0}", unit.DisplayName), Text = text, Picture = unit.Portrait });
    }

    private static string AboutRole(CharacterRoleType role)
    {
        switch (role)
        {
            case CharacterRoleType.Warrior: return "бьёт больнее всех, первым лезет в драку и стережёт остальных.";
            case CharacterRoleType.Scout: return "бегает быстрее всех, видит дальше всех и разгоняет туман.";
            case CharacterRoleType.Scientist: return "растит учёность у стола или в подземелье, работу ему даёт окно «Поведение». Пока он жив, станки дешевле.";
            case CharacterRoleType.Guard: return "вдвое крепче других, но медленный: идёт вперёд и держит удар.";
            case CharacterRoleType.Medic: return "заклеивает раны всех соплеменников рядом, прямо в коне.";
            default: return "ищет в подземелье ресурсы, добывает их и носит данж-мастеру.";
        }
    }

    private static CharacterSpawner.RoleSpawnDefinition RoleOf(CharacterRoleProfile unit) => CharacterSpawner.Instance.GetRole(unit.Role);

    // ===== Enemies =====

    public void Open(Health enemy)
    {
        List<CharacterRoleProfile> tribe = CharacterTaskManager.Instance.RegisteredCharacters.ToList();
        List<CharacterRoleProfile> fighters = tribe.Where(unit => TribeBehavior.IsFighter(unit.Role)).ToList();
        List<CharacterRoleProfile> free = fighters.Where(unit => unit.GetComponent<SquadOrderRunner>().ActsItself).ToList();
        var kind = enemy.GetComponent<EnemyKind>();
        _menu.Show(Loc.T(kind.Title),
            new Item(Loc.T("Атаковать свободным воином"), free.Count == 0 ? (Action)null : () =>
            {
                if (!IsGone(enemy) && !_selection.SendNearest(free, enemy.transform.position, runner => runner.TryAttack(enemy))) _selection.Refuse(Loc.T("Послать некого: дойти сюда никто не может"));
            }),
            Attack(Loc.T("Атаковать всеми воинами"), fighters, enemy),
            Attack(Loc.T("Атаковать всем племенем"), tribe, enemy),
            Item.Line,
            new Item(Loc.T("Свойства"), () => ShowProperties(kind, enemy)));
    }

    private Item Attack(string caption, List<CharacterRoleProfile> units, Health enemy) => new Item(caption, units.Count == 0 ? (Action)null : () =>
    {
        if (IsGone(enemy)) return;
        int accepted = units.Count(unit => unit && unit.IsAiControlled && unit.GetComponent<SquadOrderRunner>().TryAttack(enemy));
        _selection.ReportOrder(accepted, units.Count);
    });

    // The game goes on while the menu is open.
    private bool IsGone(Health enemy)
    {
        if (enemy && enemy.CurrentHealth > 0f) return false;
        _selection.Refuse(Loc.T("Враг уже погиб"));
        return true;
    }

    private void ShowProperties(EnemyKind kind, Health enemy)
    {
        if (IsGone(enemy)) return;
        _messages.Show(new MessageBox.Message
        {
            Title = Loc.F("Свойства: {0}", Loc.T(kind.Title)),
            Text = Loc.F("{0}: {1}", Loc.T(kind.Title), Loc.T(kind.Habit)) + "\n" +
                   Loc.F("Здоровье: {0:0} из {1:0}", enemy.CurrentHealth, enemy.MaximumHealth) + "\n" +
                   Loc.F("Урон: {0}", enemy.GetComponent<SquadOrderRunner>().Damage)
        });
    }

    // ===== Things on the grid =====

    public void Open(BaseBuilding building)
    {
        var builder = CameraManager.Instance.GetComponent<BuilderMode>();
        var move = new Item(Loc.T("Переставить"), () => builder.Move(building));
        if (building.Machine == MachineType.ScholarTable) _menu.Show(Loc.T(building.Title), move);
        else if (building.Machine is MachineType machine) _menu.Show(Loc.T(building.Title), move, Item.Line, Upgrade(machine));
        else _menu.Show(Loc.T(building.Title), move, Item.Line, new Item(Loc.F("Убрать, вернётся {0}", Decor.Current.RefundOf(building)), () => Decor.Current.Remove(building)));
    }

    private static Item Upgrade(MachineType machine)
    {
        DungeonMaster master = DungeonMaster.Current;
        if (DungeonMaster.MachineLevel(machine) >= master.MaxMachineLevel) return new Item(Loc.T("Лучше уже некуда"), null);
        Price price = master.MachinePrice(machine);
        return new Item(Loc.F("Улучшить за {0}", price), price.IsAffordable ? () => master.TryUpgradeMachine(machine) : (Action)null);
    }
}
