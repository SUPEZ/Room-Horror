using System;
using GameResources;
using UnityEngine;

/// <summary>Upgrades of the tribe. Slots keep the names, but the file of the tree keeps the numbers: new ones go to the end.</summary>
public enum UpgradeType
{
    // The tribe
    DenseCardboard, StrongHands, QuickHands, WarriorTraining, Guard, ScoutSight, LightSoles, Degree, Medic,
    // Machines
    Thrift, BetterPress, Conveyor, BetterGrinder, BetterLaminator, Microscope, FourthLevel,
    // The dungeon, from the next round
    RichVeins, IronVein, ExtraStorage, OldMap, QuietHalls, Captives, RichBoss,
    // Automation
    AutomationPanel, Stealth, AutoGather, AutoFight, AutoBoss,
    // The tribe again
    Magnifier,
    // Automation again
    AutoRound, AutoHeal,
    // The dungeon again
    Camp
}

/// <summary>What a tribe is made of. Only the cardboard one can be played now.</summary>
public enum TribeRace { Cardboard, Iron, Circuits }

/// <summary>The tree of upgrades of one race: the nodes, their places on the canvas and all numbers.</summary>
[CreateAssetMenu(menuName = "Room Horror/Upgrade Tree")]
public sealed class UpgradeTree : ScriptableObject
{
    [Serializable]
    public sealed class Node
    {
        public UpgradeType Type;
        public string Title;
        [Tooltip("{0} is the value")] public string Effect;
        public Sprite Icon;
        [Tooltip("Gives a new tribesman or a new machine, such nodes have a frame of their own")] public bool IsNew;
        [Tooltip("From the centre of the canvas, in steps between nodes")] public Vector2 Place;
        [Tooltip("All of them have to be learnt before. Empty: the node grows from the centre")] public UpgradeType[] After;
        [Min(1)] public int Points = 1;
        public Price Price;
        [Tooltip("The number of the effect, percents as they are shown: 30, not 0.3")] public float Value;
    }

    public TribeRace Race;
    public Node[] Nodes;
}
