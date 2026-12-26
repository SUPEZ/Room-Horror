using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>What the units of a group do by themselves. Slots keep the numbers: new ones go to the end.</summary>
public enum TribeWork
{
    /// <summary>There is nothing to choose: a scout opens the fog, a medic heals.</summary>
    OfRole,
    // Workers
    AnyResource, Cardboard, Iron, Circuits,
    // Warriors and guards
    ExceptBoss, WithBoss,
    // Scientists
    /// <summary>Only in slots of the first day of the groups. It was given to everybody, nobody had chosen it. No choice any more: SaveSlot reads it as the first one.</summary>
    FirstWait,
    AtTable, Explore, Wait
}

/// <summary>A part of one role with a work of its own.</summary>
[Serializable]
public sealed class TribeGroup
{
    public CharacterRoleType Role;
    public TribeWork Work;
    /// <summary>The checkbox «Убегать из боя».</summary>
    public bool Flees;
}

/// <summary>
/// Groups inside the roles and what every group does (docs-roomhorror/specs/behavior.md). Owns the groups of the save slot,
/// Automation gives the orders.
/// </summary>
public static class TribeBehavior
{
    private static readonly TribeWork[] Nothing = { TribeWork.OfRole };
    private static readonly TribeWork[] OfWorkers = { TribeWork.AnyResource, TribeWork.Cardboard, TribeWork.Iron, TribeWork.Circuits };
    private static readonly TribeWork[] OfFighters = { TribeWork.ExceptBoss, TribeWork.WithBoss };
    private static readonly TribeWork[] OfScientists = { TribeWork.AtTable, TribeWork.Explore, TribeWork.Wait };

    public static bool IsFighter(CharacterRoleType role) => role == CharacterRoleType.Warrior || role == CharacterRoleType.Guard;

    /// <summary>What the player can choose for a role, the first one is what a new group does.</summary>
    public static TribeWork[] ChoicesOf(CharacterRoleType role) => IsFighter(role) ? OfFighters : role switch
    {
        CharacterRoleType.Worker => OfWorkers,
        CharacterRoleType.Scientist => OfScientists,
        _ => Nothing
    };

    /// <summary>The fight with the boss has to be learnt, the rest can be chosen from the first minute.</summary>
    public static bool IsKnown(TribeWork work) => work != TribeWork.WithBoss || Upgrades.Has(UpgradeType.AutoBoss);

    // ===== Groups =====

    /// <summary>There is always a first group, new tribesmen come to it.</summary>
    public static List<TribeGroup> GroupsOf(CharacterRoleType role)
    {
        FirstOf(role);
        return SaveSlot.Current.Groups.Where(group => group.Role == role).ToList();
    }

    public static bool IsFirst(TribeGroup group) => FirstOf(group.Role) == group;

    public static TribeGroup GroupOf(CharacterRoleProfile unit) => unit.Group ?? FirstOf(unit.Role);

    /// <summary>Living tribesmen of a group.</summary>
    public static List<CharacterRoleProfile> UnitsOf(TribeGroup group) => CharacterTaskManager.Instance.RegisteredCharacters
        .Where(unit => unit.Character.CharacterHealth.CurrentHealth > 0f && GroupOf(unit) == group).ToList();

    /// <summary>For the save slot: the number of its group.</summary>
    public static int NumberOf(CharacterRoleProfile unit) => SaveSlot.Current.Groups.IndexOf(GroupOf(unit));

    /// <summary>Back to the group from the save slot. A number that fits nothing leaves it in the first one.</summary>
    public static void Join(CharacterRoleProfile unit, int number)
    {
        TribeGroup group = SaveSlot.Current.Groups.ElementAtOrDefault(number);
        if (group != null && group.Role == unit.Role) unit.Group = group;
    }

    private static TribeGroup FirstOf(CharacterRoleType role)
    {
        SaveSlot slot = SaveSlot.Current;
        foreach (TribeGroup group in slot.Groups)
            if (group.Role == role) return group;

        TribeGroup first = NewGroup(role);
        // Slots from the time before the groups have two switches for everybody instead.
        if (role == CharacterRoleType.Worker) first.Flees = slot.WorkersRetreat;
        if (IsFighter(role) && slot.Automation.Contains(nameof(UpgradeType.AutoBoss))) first.Work = TribeWork.WithBoss;
        slot.Groups.Add(first);
        return first;
    }

    private static TribeGroup NewGroup(CharacterRoleType role) => new TribeGroup { Role = role, Work = ChoicesOf(role)[0], Flees = IsFighter(role) || role == CharacterRoleType.Scientist };

    // ===== Choices of the player =====

    public static void Add(CharacterRoleType role)
    {
        FirstOf(role);
        SaveSlot.Current.Groups.Add(NewGroup(role));
        RoundManager.Instance.SaveProgress();
    }

    /// <summary>Its units go to the first group. The first group stays.</summary>
    public static void Remove(TribeGroup group)
    {
        if (IsFirst(group)) return;
        List<CharacterRoleProfile> units = UnitsOf(group);
        SaveSlot.Current.Groups.Remove(group);
        Send(units, FirstOf(group.Role));
    }

    /// <summary>One unit comes from the first group. False when nobody is left there.</summary>
    public static bool TryTake(TribeGroup group) => TrySendOne(FirstOf(group.Role), group);

    /// <summary>One unit goes back to the first group. False when nobody is left here.</summary>
    public static bool TryGiveBack(TribeGroup group) => TrySendOne(group, FirstOf(group.Role));

    public static void SetWork(TribeGroup group, TribeWork work)
    {
        if (group.Work == work || !IsKnown(work)) return;
        group.Work = work;
        Restart(UnitsOf(group));
    }

    public static void SetFlees(TribeGroup group, bool flees)
    {
        if (group.Flees == flees) return;
        group.Flees = flees;
        Restart(UnitsOf(group));
    }

    private static bool TrySendOne(TribeGroup from, TribeGroup to)
    {
        List<CharacterRoleProfile> units = UnitsOf(from);
        if (from == to || units.Count == 0) return false;
        Send(units.GetRange(0, 1), to);
        return true;
    }

    private static void Send(List<CharacterRoleProfile> units, TribeGroup group)
    {
        foreach (CharacterRoleProfile unit in units) unit.Group = group;
        Restart(units);
    }

    private static void Restart(List<CharacterRoleProfile> units)
    {
        Automation.Restart(units);
        RoundManager.Instance.SaveProgress();
    }
}
