using System;

/// <summary>What the player makes harder in a round for a better reward (docs-roomhorror/specs/round-conditions.md). Slots keep the numbers.</summary>
[Flags]
public enum RoundConditions
{
    None = 0,
    /// <summary>The lamps of the round do not shine, the tribe sees one cell less.</summary>
    Dark = 1,
    /// <summary>Twice as many enemies in the rooms and in the ambushes.</summary>
    Crowd = 2,
    /// <summary>The boss has more health and is enraged from the first blow.</summary>
    AngryBoss = 4
}

/// <summary>What an altar gives the whole tribe until the end of the round (docs-roomhorror/specs/dungeon-places.md). Slots keep the numbers.</summary>
[Flags]
public enum AltarGifts
{
    None = 0,
    /// <summary>Damage.</summary>
    Fury = 1,
    /// <summary>Health.</summary>
    ThickCardboard = 2,
    /// <summary>Walking and gathering.</summary>
    QuickFeet = 4,
    /// <summary>More of everything the tribe brings from the round.</summary>
    Bounty = 8
}
