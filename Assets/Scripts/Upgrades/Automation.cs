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
            foreach (SquadOrderRunner runner in UnitsOf(type).Select(unit => unit.GetComponent<SquadOrderRunner>()))
                if (type != UpgradeType.AutoBoss || runner.IsSentTo(RoundManager.Instance.Boss)) runner.CancelAutomatic();
        }
        RoundManager.Instance.SaveProgress();
    }

    /// <summary>Called while a node is being learnt, before the slot is saved. The fight with the boss can cost the whole tribe, only the player turns it on.</summary>
    public static void SwitchOnLearnt(UpgradeType type)
    {
        if (type != UpgradeType.AutoBoss && Switches.Contains(type) && !IsOn(type)) SaveSlot.Current.Automation.Add(type.ToString());
    }

    /// <summary>Living tribesmen a switch is about.</summary>
    public static IEnumerable<CharacterRoleProfile> UnitsOf(UpgradeType type) => Tribe.Where(unit => IsAlive(unit.Character.CharacterHealth) && SwitchOf(unit.Role) == (type == UpgradeType.AutoBoss ? UpgradeType.AutoFight : type));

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
        if (IsRunning && SwitchOf(unit.Role) == UpgradeType.AutomationPanel && IsOn(UpgradeType.AutomationPanel) && !RoundManager.Instance.IsAtBase(unit)) scout.IsAutomatic = scout.TryReturn();
    }

    private void Think()
    {
        if (!IsRunning || !Switches.Any(IsOn)) return;

        // What sleeps in the fog is not active and is not found. An enemy can also walk back into it.
        List<Health> enemies = FindObjectsByType<SquadOrderRunner>(FindObjectsSortMode.None).Where(unit => unit.gameObject.layer == SquadOrderRunner.HostileLayer)
            .Select(unit => unit.GetComponent<Health>()).Where(enemy => IsAlive(enemy) && FogOfWar.Current.IsOpen(enemy.transform.position)).ToList();
        List<ResourceNode> nodes = FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Where(node => node.CanBeGathered && FogOfWar.Current.IsOpen(node.transform.position)
            && !enemies.Any(enemy => Vector3.Distance(enemy.transform.position, node.transform.position) < _guardedRadius)).ToList();
        if (!IsOn(UpgradeType.AutoBoss)) enemies.Remove(RoundManager.Instance.Boss);

        foreach (CharacterRoleProfile unit in Tribe)
        {
            var runner = unit.GetComponent<SquadOrderRunner>();
            bool isFree = unit.IsAiControlled && IsAlive(unit.Character.CharacterHealth) && runner.isActiveAndEnabled && runner.Current == Order.None;
            if (!isFree || !(SwitchOf(unit.Role) is UpgradeType type) || !IsOn(type)) continue;
            runner.IsAutomatic = TryWork(runner, type, nodes, enemies)
                || ((!RoundManager.Instance.IsAtBase(unit) || (unit.Gatherer && unit.Gatherer.Cargo > 0)) && runner.TryReturn());
        }
    }

    private static bool TryWork(SquadOrderRunner runner, UpgradeType type, List<ResourceNode> nodes, List<Health> enemies)
    {
        switch (type)
        {
            case UpgradeType.AutomationPanel:
                return runner.CanExplore() && runner.TryExplore();
            case UpgradeType.AutoGather: // the workers sent before have taken their places
                ResourceNode node = Nearest(runner, nodes.Where(place => place.HasWorkerCapacity));
                return node && runner.TryGather(node);
            default:
                Health enemy = Nearest(runner, enemies);
                return enemy && runner.TryAttack(enemy);
        }
    }

    private static T Nearest<T>(SquadOrderRunner runner, IEnumerable<T> targets) where T : Component =>
        targets.OrderBy(target => (target.transform.position - runner.transform.position).sqrMagnitude).FirstOrDefault(target => runner.CanReach(target.transform.position));
}
