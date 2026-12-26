using System;
using System.Collections.Generic;
using GameResources;
using UnityEngine;

/// <summary>What souls make better, without a limit. Slots keep the levels by these numbers: new ones go to the end.</summary>
public enum SoulUpgradeType { Damage, Health, Gathering, Speed }

/// <summary>Owner of the upgrades the tribe buys for souls (docs-roomhorror/specs/souls.md). They multiply what machines and the tree give.</summary>
public static class SoulUpgrades
{
    private const float FirstPrice = 4f;
    private const float PriceGrowth = 1.16f;
    private const float PerLevel = 5f; // percent
    // Every level takes 7 % of the speed that is left to the limit: a unit that is too fast runs past the turns of a corridor on slow frames.
    private const float SpeedLimit = 50f;
    private const float SpeedLeft = 0.93f;

    /// <summary>In the order of the window.</summary>
    public static readonly SoulUpgradeType[] All = (SoulUpgradeType[])Enum.GetValues(typeof(SoulUpgradeType));

    public static int LevelOf(SoulUpgradeType type)
    {
        List<int> levels = SaveSlot.Current.SoulLevels;
        return (int)type < levels.Count ? levels[(int)type] : 0;
    }

    /// <summary>Souls for the next level.</summary>
    public static int PriceOf(SoulUpgradeType type) => Mathf.RoundToInt(FirstPrice * Mathf.Pow(PriceGrowth, LevelOf(type)));

    /// <summary>Percent that such a level adds.</summary>
    public static float BonusAt(SoulUpgradeType type, int level) =>
        type == SoulUpgradeType.Speed ? SpeedLimit * (1f - Mathf.Pow(SpeedLeft, level)) : PerLevel * level;

    /// <summary>What to multiply by now, 1 without levels.</summary>
    public static float FactorOf(SoulUpgradeType type) => 1f + BonusAt(type, LevelOf(type)) / 100f;

    /// <summary>Takes the souls and changes the whole tribe at once. False when there are not enough.</summary>
    public static bool TryBuy(SoulUpgradeType type)
    {
        if (!CollectedResourcesManager.Instance.TrySpendResource(ResourceType.Souls, PriceOf(type))) return false;

        List<int> levels = SaveSlot.Current.SoulLevels;
        while (levels.Count <= (int)type) levels.Add(0);
        levels[(int)type]++;
        Sound.Play(SoundId.UpgradeLearnt);
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters) CharacterSpawner.Instance.ApplyStats(unit);
        RoundManager.Instance.SaveProgress();
        return true;
    }
}
