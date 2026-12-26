using System;
using UnityEngine;

/// <summary>What has happened. The table keeps the numbers: new ones go to the end.</summary>
public enum SoundId
{
    // The desktop
    UiStartup, UiClick, UiWindowOpen, UiWindowClose, UiMessage, UiError,
    // The round
    BaseDoorOpen, RoundBossDead, RoundLost, RoundBuilding, RoundClosed, RoundCallHome,
    // The tribe and its fights
    EnemyHurt, TribeHurt, EnemyDeath, TribeDeath, OrderAccepted, UnitSelect, EnemyWake,
    // The base
    GatherCycle, CargoDelivered, TribesmanMade, BuildPlaced, MachineUpgraded, TablesMerged, Recycled,
    // Finds and upgrades
    FindTaken, UpgradePoint, UpgradeLearnt, RoomOpened,
    // Loops of the background
    AmbientBase, AmbientDungeon,
    // Kinds of enemies
    EnemyShot, BombFuse, BombBlast, ShieldHit, ShieldBroken, BossRage,
    // Places of the dungeon
    AltarGift, ShopDeal,
    // The dungeon master talks, a tape saves a tribesman, fragile walls, blows of a fight that hurt nobody
    MasterTalk, TapeSaved, WallFound, WallHit, WallBroken, Scuffle
}

/// <summary>How every event sounds. The files have one peak, so only the volume makes one event louder than another.</summary>
[CreateAssetMenu(menuName = "Room Horror/Sound Table")]
public sealed class SoundTable : ScriptableObject
{
    [Serializable]
    public sealed class Row
    {
        public SoundId Id;
        [Tooltip("Variants, one is taken at random")] public AudioClip[] Clips;
        [Range(0f, 1f)] public float Volume;
        [Range(0f, 0.2f), Tooltip("0.05: up to 5 % higher or lower at random")] public float PitchSpread;
        [Min(0f), Tooltip("Metres from the place the camera looks at to silence, 0: without a direction")] public float Range;
        [Min(1), Tooltip("At the same time, one more takes the place of the oldest")] public int Voices;
        [Min(0f), Tooltip("Seconds between two starts, what comes earlier is skipped")] public float Interval;
        [Tooltip("Silent when another sound without a direction has started in the same frame")] public bool Yields;
    }

    [Min(0f), Tooltip("Metres from the place the camera looks at, nearer everything has its full volume")] public float Near;
    [Range(0f, 1f), Tooltip("How far to the side a sound from the edge of the screen goes")] public float Pan;
    [Min(0.1f), Tooltip("Seconds in which one background replaces another")] public float Fade;
    public Row[] Rows;
}
