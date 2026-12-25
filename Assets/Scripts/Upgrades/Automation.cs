using System;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using MoreMountains.TopDownEngine;
using UnityEngine;
using Order = SquadOrderRunner.Order;

/// <summary>
/// The tribe works by itself (docs-roomhorror/specs/automation.md). Owns the switches and once a second gives free tribesmen the same
/// orders the menu of a unit gives, there is no walking or fighting of its own here.
/// </summary>
[RequireComponent(typeof(Upgrades))]
[AddComponentMenu("Room Horror/Automation")]
public sealed class Automation : MonoBehaviour
{
    private const float ThinkInterval = 1f; // it searches the scene
    private const float SightMargin = 2f; // a worker stands beside the resource, not in it, and sees a body, not its centre

    /// <summary>Every switch is called after the node that gives it. In the order of the window.</summary>
    public static readonly UpgradeType[] Switches = { UpgradeType.AutomationPanel, UpgradeType.AutoGather, UpgradeType.AutoFight, UpgradeType.AutoBoss };

    [SerializeField, Min(0f), Tooltip("Workers are not sent to a resource with a living enemy so close to it, an enemy sees as far")] private float _guardedRadius = 8f;

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;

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
            foreach (SquadOrderRunner runner in RunnersOf(type))
                if (type != UpgradeType.AutoBoss) runner.CancelAutomatic();
                else if (IsRunning && IsOn(UpgradeType.AutoFight) && FightsAtBossUnasked(runner)) GoHome(runner); // without an order it would start the fight again in the next frame
        }
        RoundManager.Instance.SaveProgress();
    }

    /// <summary>Workers the automation leads go home when they see an enemy. Without it they fight and the fighters come to help.</summary>
    public static bool WorkersRetreat
    {
        get => Upgrades.Has(UpgradeType.AutoGather) && SaveSlot.Current.WorkersRetreat;
        set
        {
            if (!Upgrades.Has(UpgradeType.AutoGather) || WorkersRetreat == value) return;
            SaveSlot.Current.WorkersRetreat = value;
            foreach (SquadOrderRunner worker in RunnersOf(UpgradeType.AutoGather))
                if (worker.Current == Order.Attack) TryRetreat(worker);
            RoundManager.Instance.SaveProgress();
        }
    }

    /// <summary>Called while a node is being learnt, before the slot is saved. The fight with the boss can cost the whole tribe, only the player turns it on.</summary>
    public static void SwitchOnLearnt(UpgradeType type)
    {
        if (type != UpgradeType.AutoBoss && Switches.Contains(type) && !IsOn(type)) SaveSlot.Current.Automation.Add(type.ToString());
    }

    /// <summary>Living tribesmen a switch is about.</summary>
    public static IEnumerable<CharacterRoleProfile> UnitsOf(UpgradeType type) => Tribe.Where(unit => IsAlive(unit.Character.CharacterHealth) && SwitchOf(unit.Role) == (type == UpgradeType.AutoBoss ? UpgradeType.AutoFight : type));

    private static IEnumerable<SquadOrderRunner> RunnersOf(UpgradeType type) => UnitsOf(type).Select(unit => unit.GetComponent<SquadOrderRunner>());

    private static UpgradeType? SwitchOf(CharacterRoleType role)
    {
        switch (role)
        {
            case CharacterRoleType.Scout: return UpgradeType.AutomationPanel;
            case CharacterRoleType.Worker: return UpgradeType.AutoGather;
            case CharacterRoleType.Warrior:
            case CharacterRoleType.Guard: return UpgradeType.AutoFight;
            default: return null;
        }
    }

    private static bool IsAlive(Health unit) => unit.CurrentHealth > 0f;

    // ===== Orders =====

    /// <summary>On the way home the round gives the orders itself.</summary>
    private static bool IsRunning => RoundManager.HasInstance && RoundManager.Instance.State == RoundManager.RoundState.Running;

    /// <summary>Called by a unit that has no fog to open any more. Not left to the next thought: until then an idle scout starts a fight with the last enemy it has found.</summary>
    public static void SendHome(SquadOrderRunner scout)
    {
        var unit = scout.GetComponent<CharacterRoleProfile>();
        if (IsRunning && SwitchOf(unit.Role) == UpgradeType.AutomationPanel && IsOn(UpgradeType.AutomationPanel) && !RoundManager.Instance.IsAtBase(unit)) GoHome(scout);
    }

    /// <summary>Called by a unit that has seen an enemy. False when it has to fight: it is no worker of the automation, or it is at home already.</summary>
    public static bool TryRetreat(SquadOrderRunner worker)
    {
        if (!IsRunning || !WorkersRetreat || !IsOn(UpgradeType.AutoGather) || !(worker.IsAutomatic || worker.Current == Order.None)) return false;
        return worker.TryGetComponent(out CharacterRoleProfile unit) && unit.Role == CharacterRoleType.Worker && !RoundManager.Instance.IsAtBase(unit) && GoHome(worker);
    }

    /// <summary>Fighters the automation leads do not start a fight at the boss themselves until the player allows it.</summary>
    public static bool Avoids(SquadOrderRunner fighter, Health enemy) => fighter.Current != Order.Attack && LeadsToFight(fighter) && IsAtForbiddenBoss(enemy);

    /// <summary>Called by a unit before it hits those who close its way. False when it may: it is no fighter of the automation, they are far from the boss, or the player has sent it.</summary>
    public static bool TryTurnBack(SquadOrderRunner fighter) => LeadsToFight(fighter) && FightsAtBossUnasked(fighter) && GoHome(fighter);

    private static bool LeadsToFight(SquadOrderRunner runner) =>
        IsRunning && IsOn(UpgradeType.AutoFight) && runner.TryGetComponent(out CharacterRoleProfile unit) && SwitchOf(unit.Role) == UpgradeType.AutoFight;

    /// <summary>Its enemy, or the one it hits on the way there, stands at the boss, and it was not the player who has sent it.</summary>
    private static bool FightsAtBossUnasked(SquadOrderRunner fighter) =>
        (IsAtForbiddenBoss(fighter.Target) || IsAtForbiddenBoss(fighter.Victim)) && (fighter.IsAutomatic || !fighter.IsSentTo(fighter.Target));

    private static bool GoHome(SquadOrderRunner runner) => runner.IsAutomatic = runner.TryReturn();

    private void Think()
    {
        if (!IsRunning || !Switches.Any(IsOn)) return;

        // What sleeps in the fog is not active and is not found. An enemy can also walk back into it.
        List<Health> enemies = FindObjectsByType<SquadOrderRunner>(FindObjectsSortMode.None).Where(unit => unit.gameObject.layer == SquadOrderRunner.HostileLayer)
            .Select(unit => unit.GetComponent<Health>()).Where(enemy => IsAlive(enemy) && FogOfWar.Current.IsOpen(enemy.transform.position)).ToList();
        List<ResourceNode> nodes = FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Where(node => node.CanBeGathered && FogOfWar.Current.IsOpen(node.transform.position)
            && !enemies.Any(enemy => Vector3.Distance(enemy.transform.position, node.transform.position) < _guardedRadius)).ToList();
        List<Health> seen = enemies.ToList();
        enemies.RemoveAll(IsAtForbiddenBoss);
        List<Health> attackers = WorkersRetreat && IsOn(UpgradeType.AutoGather) ? new List<Health>() : enemies.Where(AttacksWorker).ToList();
        bool isBaseWatched = false;

        foreach (CharacterRoleProfile unit in Tribe)
        {
            var runner = unit.GetComponent<SquadOrderRunner>();
            if (!unit.IsAiControlled || !IsAlive(unit.Character.CharacterHealth) || !runner.isActiveAndEnabled || !(SwitchOf(unit.Role) is UpgradeType type) || !IsOn(type)) continue;

            // The boss may have come out of the fog, or the enemy has led the unit to it.
            if (type == UpgradeType.AutoFight && FightsAtBossUnasked(runner))
            {
                GoHome(runner);
                continue;
            }

            bool isFree = runner.Current == Order.None;
            if (type == UpgradeType.AutoFight && (isFree || runner.IsAutomatic) && !attackers.Contains(runner.Target) && Nearest(runner, attackers) is Health attacker && runner.TryAttack(attacker))
            {
                runner.IsAutomatic = true;
                continue;
            }

            if (!isFree && !(runner.IsAutomatic && runner.Current == Order.Return)) continue;
            bool isAtBase = RoundManager.Instance.IsAtBase(unit), isIdleWorker = isAtBase && type == UpgradeType.AutoGather;
            if (!(isIdleWorker && isBaseWatched) && TryWork(runner, type, nodes, enemies, seen))
            {
                runner.IsAutomatic = true;
                continue;
            }

            // All ways from the base go through one door. It could walk to a resource and was not sent: enemies see the way, so the others at the base need not search as long for the same answer.
            isBaseWatched |= isIdleWorker && nodes.Any(place => place.HasWorkerCapacity && runner.CanReach(place.transform.position));
            if (isFree && (!isAtBase || (unit.Gatherer && unit.Gatherer.Cargo > 0))) GoHome(runner);
        }
    }

    /// <summary>The boss without its switch, and everybody so near that it would notice or chase those who fight there. Near along the way: it does neither through a wall.
    /// A boss asleep in the fog counts too, a fight at its door wakes it.</summary>
    private static bool IsAtForbiddenBoss(Health enemy)
    {
        Health boss = RoundManager.Instance.Boss;
        if (!enemy || !boss || !IsAlive(boss) || IsOn(UpgradeType.AutoBoss)) return false;
        Vector3 lair = boss.transform.position;
        float radius = boss.GetComponent<SquadOrderRunner>().ChaseRadius;
        return enemy == boss || Vector3.Distance(enemy.transform.position, lair) < radius && enemy.TryGetComponent(out SquadOrderRunner runner) && runner.WayTo(lair) < radius;
    }

    private static bool AttacksWorker(Health enemy) =>
        enemy.GetComponent<SquadOrderRunner>().Target is Health victim && victim && victim.TryGetComponent(out CharacterRoleProfile unit) && unit.Role == CharacterRoleType.Worker;

    /// <param name="seen">With the boss, it is dangerous even when it is not a target.</param>
    private bool TryWork(SquadOrderRunner runner, UpgradeType type, List<ResourceNode> nodes, List<Health> enemies, List<Health> seen)
    {
        switch (type)
        {
            case UpgradeType.AutomationPanel:
                return runner.CanExplore() && runner.TryExplore();
            case UpgradeType.AutoGather: // the workers sent before have taken their places
                ResourceNode node = Nearest(runner, nodes.Where(place => place.HasWorkerCapacity), WorkersRetreat ? seen : null); // it would turn back at the same enemy again and again
                return node && runner.TryGather(node);
            default:
                Health enemy = Nearest(runner, enemies);
                return enemy && runner.TryAttack(enemy);
        }
    }

    private T Nearest<T>(SquadOrderRunner runner, IEnumerable<T> targets, List<Health> watchers = null) where T : Component
    {
        // Not FirstOrDefault(CanReach): after OrderBy it asks for a way to every target, that was 9 ms for each fighter in a round of 150 cells.
        foreach (T target in targets.OrderBy(target => (target.transform.position - runner.transform.position).sqrMagnitude))
            if (runner.CanReach(target.transform.position, watchers, _guardedRadius + SightMargin)) return target;
        return null;
    }
}
