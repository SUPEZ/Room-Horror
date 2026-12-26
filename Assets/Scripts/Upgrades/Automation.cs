using System;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using MoreMountains.TopDownEngine;
using UnityEngine;
using Order = SquadOrderRunner.Order;
using Random = UnityEngine.Random;

/// <summary>
/// The tribe works by itself (docs-roomhorror/specs/automation.md, behavior.md). Owns the switches and once a second gives free tribesmen
/// the orders their groups choose, there is no walking or fighting of its own here.
/// </summary>
[RequireComponent(typeof(Upgrades))]
[AddComponentMenu("Room Horror/Automation")]
public sealed class Automation : MonoBehaviour
{
    private const float ThinkInterval = 1f; // it searches the scene
    private const float SightMargin = 2f; // a worker stands beside the resource, not in it, and sees a body, not its centre
    private const float SameWall = 1.6f; // nearer than this a scientist already stands at it: the walls of one corridor cell are less than a metre apart, and it stops up to 0.7 m away from its own
    private const int WallTries = 5; // each asks for a way through the dungeon
    private const float Hunch = 0.1f; // walls that hide a room seem so much nearer to a scientist: by pure chance one of them alone misses a third of them in half an hour at 60 cells and two thirds at 150
    private const int FindTries = 3; // a scout that cannot come close enough would go to the same find for ever, and the round would never end by itself

    /// <summary>Every switch is called after the node that gives it. In the order of the window.</summary>
    public static readonly UpgradeType[] Switches = { UpgradeType.AutomationPanel, UpgradeType.AutoGather, UpgradeType.AutoFight, UpgradeType.AutoHeal, UpgradeType.AutoRound };

    [SerializeField, Min(0f), Tooltip("Nobody is sent to a resource or to a wall with a living enemy so close to it, an enemy sees as far")] private float _guardedRadius = 8f;

    private static Automation _current;

    private readonly Dictionary<RoundFind, int> _tries = new Dictionary<RoundFind, int>();

    // What the tribe sees during one thought. All but the first are null until somebody needs them.
    private List<Health> _enemies;
    private List<Health> _awayFromBoss;
    private List<ResourceNode> _nodes;
    private List<Vector3> _walls;
    private List<RoundFind> _finds;

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;

    private void Awake() => _current = this;

    private void Start() => InvokeRepeating(nameof(Think), ThinkInterval, ThinkInterval);

    // ===== Switches =====

    public static bool IsOn(UpgradeType type) => Upgrades.Has(type) && SaveSlot.Current.Automation.Contains(type.ToString());

    /// <summary>The choice of the player. A switch whose node is not learnt stays off. Turning off takes back the orders given here, the units wait where they are.</summary>
    public static void Set(UpgradeType type, bool isOn)
    {
        if (!Upgrades.Has(type) || IsOn(type) == isOn) return;
        if (isOn) SaveSlot.Current.Automation.Add(type.ToString());
        else
        {
            SaveSlot.Current.Automation.Remove(type.ToString());
            foreach (CharacterRoleProfile unit in UnitsOf(type)) unit.GetComponent<SquadOrderRunner>().CancelAutomatic();
        }
        if (type == UpgradeType.AutoRound) AutoRounds.OnSwitched(isOn);
        RoundManager.Instance.SaveProgress();
    }

    /// <summary>The settings of these units have changed: what they do by themselves ends, an order of the player stays.</summary>
    public static void Restart(IEnumerable<CharacterRoleProfile> units)
    {
        foreach (CharacterRoleProfile unit in units)
        {
            var runner = unit.GetComponent<SquadOrderRunner>();
            // Without an order it would start the fight again in the next frame.
            if (!TryTurnBack(runner) && !(runner.Current == Order.Attack && runner.ActsItself && TryRetreat(runner))) runner.CancelAutomatic();
        }
        _current.Think(); // the new work at once
    }

    /// <summary>Called while a node is being learnt, before the slot is saved.</summary>
    public static void SwitchOnLearnt(UpgradeType type)
    {
        // Rounds do not start by themselves until the player has asked for it.
        if (Switches.Contains(type) && type != UpgradeType.AutoRound && !IsOn(type)) SaveSlot.Current.Automation.Add(type.ToString());
    }

    /// <summary>Living tribesmen a switch is about.</summary>
    public static IEnumerable<CharacterRoleProfile> UnitsOf(UpgradeType type) => Tribe.Where(unit => IsAlive(unit.Character.CharacterHealth) && SwitchOf(unit.Role) == type);

    /// <summary>The switch that lets a role work by itself, null when it needs none.</summary>
    public static UpgradeType? SwitchOf(CharacterRoleType role)
    {
        switch (role)
        {
            case CharacterRoleType.Scout: return UpgradeType.AutomationPanel;
            case CharacterRoleType.Worker: return UpgradeType.AutoGather;
            case CharacterRoleType.Warrior:
            case CharacterRoleType.Guard: return UpgradeType.AutoFight;
            case CharacterRoleType.Medic: return UpgradeType.AutoHeal;
            default: return null;
        }
    }

    private static bool IsAlive(Health unit) => unit.CurrentHealth > 0f;

    // ===== Orders =====

    /// <summary>On the way home the round gives the orders itself.</summary>
    public static bool IsRunning => RoundManager.HasInstance && RoundManager.Instance.State == RoundManager.RoundState.Running;

    /// <summary>Called by a scout that has no fog to open any more or has got its find, and by a medic that has nobody to heal. Not left to the next thought: until then an idle unit starts a fight with an enemy it sees.</summary>
    public static void SendHome(SquadOrderRunner runner)
    {
        var unit = runner.GetComponent<CharacterRoleProfile>();
        if (unit.Role is CharacterRoleType.Scout or CharacterRoleType.Medic && Leads(unit) && !RoundManager.Instance.IsAtBase(unit)) GoHome(runner);
    }

    /// <summary>Called by a unit that would start a fight with an enemy it has seen. False when it has to fight: its group does not run away, it is a fighter, or it is at home already.</summary>
    public static bool TryRetreat(SquadOrderRunner runner) => RunsAway(runner, out CharacterRoleProfile unit) && !RoundManager.Instance.IsAtBase(unit) && GoHome(runner);

    /// <summary>A place a unit chooses itself: it can walk there. One that runs away from fights does not go where an open enemy sees the way, it would turn back at the same enemy again and again.</summary>
    public static bool CanChoose(SquadOrderRunner runner, Vector3 place) =>
        runner.CanReach(place, RunsAway(runner, out _) && !runner.CanHide ? SeenEnemies.ToList() : null, _current._guardedRadius + SightMargin);

    /// <summary>Fighters do not: they fight and leave wounded.</summary>
    private static bool RunsAway(SquadOrderRunner runner, out CharacterRoleProfile unit) =>
        runner.TryGetComponent(out unit) && !TribeBehavior.IsFighter(unit.Role) && TribeBehavior.GroupOf(unit).Flees;

    /// <summary>Fighters the automation leads do not start a fight at the boss themselves until the player allows it to their group.</summary>
    public static bool Avoids(SquadOrderRunner fighter, Health enemy) => fighter.Current != Order.Attack && MustAvoidBoss(fighter) && IsAtBoss(enemy);

    /// <summary>Called by a unit before it hits those who close its way. False when it may: it may fight the boss, they are far from it, or the player has sent it.</summary>
    public static bool TryTurnBack(SquadOrderRunner fighter) =>
        MustAvoidBoss(fighter) && fighter.ActsItself && (IsAtBoss(fighter.Target) || IsAtBoss(fighter.Victim)) && GoHome(fighter);

    private static bool MustAvoidBoss(SquadOrderRunner runner) =>
        runner.TryGetComponent(out CharacterRoleProfile unit) && TribeBehavior.IsFighter(unit.Role) && Leads(unit) && !MayFightBoss(TribeBehavior.GroupOf(unit));

    private static bool MayFightBoss(TribeGroup group) => group.Work == TribeWork.WithBoss && TribeBehavior.IsKnown(TribeWork.WithBoss);

    /// <summary>Scientists need no node, and a table waits for them without a round too.</summary>
    private static bool Leads(CharacterRoleProfile unit) => unit.Role == CharacterRoleType.Scientist
        ? TribeBehavior.GroupOf(unit).Work is TribeWork.AtTable or TribeWork.Explore
        : IsRunning && SwitchOf(unit.Role) is UpgradeType type && IsOn(type);

    /// <summary>It stands, goes home for the automation, goes back to its post after a fight, or has looked at its wall. A scout on its way to a find is busy.</summary>
    private static bool IsFree(SquadOrderRunner runner) =>
        runner.ActsItself && (runner.Current == Order.None || runner.Current == Order.Return || runner.Current == Order.Move && !runner.Find || runner.HasLooked);

    private static bool GoHome(SquadOrderRunner runner) => runner.IsAutomatic = runner.TryReturn();

    private void Think()
    {
        _enemies = SeenEnemies.ToList();
        _awayFromBoss = null;
        _nodes = null;
        _walls = null;
        _finds = null;
        // All ways from the base go through one door: what one of a group has not found from there the others need not search for.
        var hopeless = new HashSet<TribeGroup>();

        foreach (CharacterRoleProfile unit in Tribe)
        {
            var runner = unit.GetComponent<SquadOrderRunner>();
            if (!unit.IsAiControlled || !IsAlive(unit.Character.CharacterHealth) || !runner.isActiveAndEnabled) continue;

            TribeGroup group = TribeBehavior.GroupOf(unit);
            bool isLed = Leads(unit), isFree = IsFree(runner), isAtBase = RoundManager.Instance.IsAtBase(unit);

            if (TribeBehavior.IsFighter(unit.Role))
            {
                // The boss may have come out of the fog, or the enemy has led the unit to it.
                if (TryTurnBack(runner)) continue;

                // A wounded one waits at home or at the camp until it is whole. An order of the player is carried out to the end.
                if (group.Flees && runner.MustHeal && runner.ActsItself)
                {
                    bool isAtCamp = IsRunning && RoundCamp.IsAt(unit.transform.position);
                    if (runner.Current != Order.Return && !isAtBase && !isAtCamp) runner.LeaveWounded(IsRunning && !isLed);
                    continue;
                }

                if (!isLed && isFree) runner.ComeBack();
                if (isLed && (isFree || runner.IsAutomatic) && !AttacksWorker(runner.Target)
                    && Nearest(runner, TargetsOf(group).Where(AttacksWorker)) is Health attacker && runner.TryAttack(attacker))
                {
                    runner.IsAutomatic = true;
                    continue;
                }
            }

            if (!isLed || !isFree) continue;
            bool isHopeless = isAtBase && hopeless.Contains(group);
            if (!isHopeless && TryWork(runner, group))
            {
                runner.IsAutomatic = true;
                continue;
            }

            // One that is stuck finds nothing either, that says nothing about the others.
            if (isAtBase && !isHopeless && runner.CanReach(DungeonMaster.Current.FeedingPoint(unit.transform.position))) hopeless.Add(group);
            // A scientist waits for a place at a table where it stands: it would leave every spot the player sends it to.
            if (group.Work != TribeWork.AtTable && runner.Current != Order.Return && (!isAtBase || (unit.Gatherer && unit.Gatherer.Cargo > 0))) GoHome(runner);
        }
    }

    /// <summary>Nobody has anything to do in this round: «Нечего делать» in docs-roomhorror/specs/auto-rounds.md. Asks for ways through the dungeon, not for every frame.</summary>
    public static bool IsTribeIdle()
    {
        _current._enemies = SeenEnemies.ToList();
        _current._awayFromBoss = null;
        return Tribe.All(unit => !IsAlive(unit.Character.CharacterHealth) || _current.IsIdle(unit));
    }

    private bool IsIdle(CharacterRoleProfile unit)
    {
        var runner = unit.GetComponent<SquadOrderRunner>();
        if (!unit.IsAiControlled || !runner.ActsItself || runner.Find) return false;
        // The work of scientists never ends, it does not count.
        if (runner.Current is Order.Gather or Order.Explore or Order.Attack or Order.Heal or Order.Break) return false;

        // A wounded one comes back when it is whole.
        TribeGroup group = TribeBehavior.GroupOf(unit);
        return !(TribeBehavior.IsFighter(unit.Role) && group.Flees && runner.MustHeal && Nearest(runner, Leads(unit) ? TargetsOf(group) : _enemies));
    }

    /// <summary>Living enemies without fog over them, the boss too. What sleeps in the fog is not active, but an enemy can also walk back into it.</summary>
    public static IEnumerable<Health> SeenEnemies =>
        RoundManager.Instance.Enemies.Where(enemy => enemy.gameObject.activeInHierarchy && FogOfWar.Current.IsOpen(enemy.transform.position));

    /// <summary>A boss and everybody so near that it would notice or chase those who fight there. Near along the way: it does neither through a wall.
    /// A boss asleep in the fog counts too, a fight at its door wakes it.</summary>
    private static bool IsAtBoss(Health enemy) => enemy && RoundManager.Instance.Bosses.Any(boss =>
    {
        Vector3 lair = boss.transform.position;
        float radius = boss.GetComponent<SquadOrderRunner>().ChaseRadius;
        return enemy == boss || Vector3.Distance(enemy.transform.position, lair) < radius && enemy.TryGetComponent(out SquadOrderRunner runner) && runner.WayTo(lair) < radius;
    });

    /// <summary>Workers who run away need no help.</summary>
    private static bool AttacksWorker(Health enemy) => enemy && enemy.GetComponent<SquadOrderRunner>().Target is Health victim && victim
        && victim.TryGetComponent(out CharacterRoleProfile unit) && unit.Role == CharacterRoleType.Worker && !TribeBehavior.GroupOf(unit).Flees;

    private List<Health> TargetsOf(TribeGroup group) => MayFightBoss(group) ? _enemies : _awayFromBoss ??= _enemies.Where(enemy => !IsAtBoss(enemy)).ToList();

    private bool IsGuarded(Vector3 place) => _enemies.Any(enemy => Vector3.Distance(enemy.transform.position, place) < _guardedRadius);

    private bool TryWork(SquadOrderRunner runner, TribeGroup group)
    {
        switch (group.Role)
        {
            case CharacterRoleType.Scout:
                return runner.CanExplore() ? runner.TryExplore() : TryCollect(runner);
            case CharacterRoleType.Worker:
                _nodes ??= FindObjectsByType<ResourceNode>(FindObjectsSortMode.None)
                    .Where(node => node.CanBeGathered && FogOfWar.Current.IsOpen(node.transform.position) && !IsGuarded(node.transform.position)).ToList();
                // The workers sent before have taken their places.
                ResourceNode nearest = Nearest(runner, _nodes.Where(node => node.HasWorkerCapacity && Wants(group.Work, node.Type)));
                return nearest && runner.TryGather(nearest);
            case CharacterRoleType.Scientist:
                return group.Work == TribeWork.AtTable ? TryStudy(runner) : IsRunning && TryInspect(runner);
            case CharacterRoleType.Medic:
                List<CharacterRoleProfile> wounded = Tribe.Where(unit => unit.gameObject != runner.gameObject && TribeMedic.IsWounded(unit) && !RoundManager.Instance.IsAtBase(unit)).ToList();
                // Two medics at one patient only when there is nobody else.
                CharacterRoleProfile patient = Nearest(runner, wounded.Where(unit => !HasMedic(unit))) ?? Nearest(runner, wounded);
                return patient && runner.TryHeal(patient);
            default:
                Health enemy = Nearest(runner, TargetsOf(group));
                if (enemy) return runner.TryAttack(enemy);
                FragileWall wall = Nearest(runner, FragileWall.Found.Where(found => !found.IsBroken && !IsGuarded(found.transform.position)));
                return wall && runner.TryBreak(wall);
        }
    }

    private static bool HasMedic(CharacterRoleProfile wounded) => Tribe.Any(unit => unit.GetComponent<SquadOrderRunner>().Patient == wounded);

    /// <summary>The nearest find or cache nobody guards and no other scout goes to. Those in the fog are not active.</summary>
    private bool TryCollect(SquadOrderRunner scout)
    {
        _finds ??= FindObjectsByType<RoundFind>(FindObjectsSortMode.None).Where(find => !find.IsTaken && (find.IsGuarded == null || !find.IsGuarded())
            && !IsGuarded(find.transform.position) && (!_tries.TryGetValue(find, out int tries) || tries < FindTries)).ToList();
        RoundFind nearest = Nearest(scout, _finds.Where(find => Tribe.All(unit => unit.GetComponent<SquadOrderRunner>().Find != find)));
        if (!nearest || !scout.TryCollect(nearest)) return false;
        _tries[nearest] = _tries.TryGetValue(nearest, out int before) ? before + 1 : 1;
        return true;
    }

    private static bool Wants(TribeWork work, ResourceType type) => work switch
    {
        TribeWork.Cardboard => type == ResourceType.Wood,
        TribeWork.Iron => type == ResourceType.Metal,
        TribeWork.Circuits => type == ResourceType.Circuits,
        _ => true
    };

    private static bool TryStudy(SquadOrderRunner scientist)
    {
        foreach ((BaseBuilding table, int side) in ScholarTables.Current.FreePlaces().OrderBy(free => (ScholarTables.PlaceAt(free.table, free.side) - scientist.transform.position).sqrMagnitude))
            if (CanChoose(scientist, ScholarTables.PlaceAt(table, side))) return scientist.TryStudy(table, side);
        return false;
    }

    /// <summary>Any wall without enemies beside it, a near one more often.</summary>
    private bool TryInspect(SquadOrderRunner scientist)
    {
        _walls ??= FogOfWar.Current.OpenWalls().ToList();
        Vector3 from = scientist.transform.position;
        // Enemies come last: every wall against every enemy is a hundred thousand distances in a long round.
        foreach (Vector3 wall in _walls.Where(wall => Vector3.Distance(wall, from) > SameWall).OrderBy(wall => Vector3.Distance(wall, from) * Random.value * (FragileWall.CanFindFrom(wall) ? Hunch : 1f))
            .Where(wall => !IsGuarded(wall)).Take(WallTries))
            if (CanChoose(scientist, wall)) return scientist.TryInspect(wall);
        return false;
    }

    private static T Nearest<T>(SquadOrderRunner runner, IEnumerable<T> targets) where T : Component
    {
        // Not FirstOrDefault(CanChoose): after OrderBy it asks for a way to every target, that was 9 ms for each fighter in a round of 150 cells.
        foreach (T target in targets.OrderBy(target => (target.transform.position - runner.transform.position).sqrMagnitude))
            if (CanChoose(runner, target.transform.position)) return target;
        return null;
    }
}
