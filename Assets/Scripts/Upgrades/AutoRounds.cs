using System;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using GameResources;
using UnityEngine;
using RoundState = RoundManager.RoundState;

/// <summary>
/// Rounds that follow each other without the player (docs-roomhorror/specs/auto-rounds.md). Calls the tribe home when it has nothing to do
/// and starts the next round. The orders to the tribesmen are still given by Automation, the round itself belongs to RoundManager.
/// </summary>
[RequireComponent(typeof(Automation))]
[AddComponentMenu("Room Horror/Auto Rounds")]
public sealed class AutoRounds : MonoBehaviour
{
    // Seconds.
    private const int BeforeHome = 15;
    private const int BeforeRound = 10;
    private const int BeforeGivingUp = 300; // longer than the longest way to the boss and back. A fighter that cannot get to its target goes to and fro for ever
    private const int ShownAfter = 3; // the tribe is idle for a moment between two works too, the countdown would flicker

    // Shown to the player, in Russian, the keys for Loc.
    private const string NotStarted = "первый кон начните сами";
    private const string AllDead = "остановились: всё племя погибло";
    private const string HalfLeft = "остановились: осталась половина племени";
    private const string BroughtNothing = "остановились: кон ничего не принёс";

    /// <summary>What has come since the switch is on. Kept in the slot.</summary>
    [Serializable]
    public sealed class Tally
    {
        public int Rounds;
        public Price Resources;
        public int Souls;
        public int Finds;
        public int Lost;
        public int MostAlive; // at the start of a round
        public int LostBefore = -1; // SaveSlot.UnitsLost when the switch was turned on, negative in a slot that has never kept it
    }

    private static AutoRounds _current;

    private RoundManager _rounds;
    private CollectedResourcesManager _resources;
    private RoundState _state;
    private SaveSlot.RoundChoice _choice;
    private int _quiet; // seconds in a row without anything that holds the round or its start
    private int _still; // seconds since something has changed in the round, without those in which somebody recovers
    private float _progress;
    private float _health;
    private bool _hasBrought = true; // the current round, true when its beginning was not seen: a loaded one cannot be judged

    public static bool IsOn => Automation.IsOn(UpgradeType.AutoRound);

    /// <summary>Seconds until the tribe is called home, at the base until the next round. Null while nothing is counted.</summary>
    public static int? SecondsLeft { get; private set; }

    /// <summary>Why the rounds do not go on, in Russian, the key for Loc. Null while there is nothing to say.</summary>
    public static string Obstacle { get; private set; }

    /// <summary>Never null.</summary>
    public static Tally Since => SaveSlot.Current.RoundsInARow;

    // While another slot is being opened this scene lives one more frame. It must not start a round or count in that slot.
    private bool IsCounting => IsOn && _rounds.enabled;

    private static int Living => CharacterTaskManager.Instance.RegisteredCharacters.Count(unit => unit.Character.CharacterHealth.CurrentHealth > 0f);

    private void Awake()
    {
        _current = this;
        SecondsLeft = null; // the last scene has left them
        Obstacle = null;
        if (Since.LostBefore < 0) Since.LostBefore = SaveSlot.Current.UnitsLost;
    }

    private void Start()
    {
        _rounds = RoundManager.Instance;
        _resources = CollectedResourcesManager.Instance;
        _state = _rounds.State;
        _rounds.Changed += FollowRound;
        _resources.ResourceAmountChanged += CountIncome;
        RoundFind.Taken += CountFind;
        InvokeRepeating(nameof(Count), 1f, 1f);
    }

    private void OnDestroy()
    {
        RoundFind.Taken -= CountFind;
        if (_rounds) _rounds.Changed -= FollowRound;
        if (_resources) _resources.ResourceAmountChanged -= CountIncome;
    }

    /// <summary>Called by Automation when the switch is turned. The numbers stay to be read after it is off.</summary>
    public static void OnSwitched(bool isOn)
    {
        SecondsLeft = null;
        Obstacle = null;
        if (!isOn) return;
        _current._quiet = 0;
        SaveSlot.Current.RoundsInARow = new Tally { LostBefore = SaveSlot.Current.UnitsLost };
    }

    private static void Stop(string why)
    {
        Automation.Set(UpgradeType.AutoRound, false);
        Obstacle = why;
    }

    // ===== Every second =====

    private void Count()
    {
        if (!IsCounting) return;
        CountLost();
        Obstacle = null;
        if (_state == RoundState.Running) WaitForHome();
        else if (_state == RoundState.AtBase) WaitForRound();
    }

    private void WaitForHome()
    {
        _quiet = Automation.IsTribeIdle() ? _quiet + 1 : 0;
        SecondsLeft = _quiet >= ShownAfter ? BeforeHome - _quiet : (int?)null;

        List<CharacterRoleProfile> tribe = CharacterTaskManager.Instance.RegisteredCharacters;
        float progress = FogOfWar.Current.Seen.Count() + tribe.Count + tribe.Sum(unit => unit.Gatherer ? unit.Gatherer.Cargo : 0) + _rounds.Enemies.Sum(enemy => enemy.CurrentHealth);
        float health = tribe.Sum(unit => unit.Character.CharacterHealth.CurrentHealth);
        if (progress != _progress || !tribe.All(unit => unit.IsAiControlled)) _still = 0;
        else if (health <= _health) _still++; // recovering takes long, but one who only comes back with new wounds gets nowhere
        _progress = progress;
        _health = health;
        if (_quiet >= BeforeHome || _still >= BeforeGivingUp) _rounds.ReturnToBase();
    }

    private void WaitForRound()
    {
        SaveSlot.RoundChoice choice = _rounds.Choice;
        if (choice.Distance == 0 || SaveSlot.Current.RoundsStarted == 0) // the distance is kept as soon as the player touches the window
        {
            Obstacle = NotStarted;
            return;
        }

        int living = Living;
        if (living == 0)
        {
            Stop(AllDead);
            return;
        }

        bool isBusy = MessageBox.IsAnyOpen || CameraManager.Instance.GetComponent<BuilderMode>().enabled;
        _quiet = isBusy || !choice.Equals(_choice) ? 0 : _quiet + 1;
        _choice = choice;
        SecondsLeft = isBusy ? (int?)null : BeforeRound - _quiet;
        if (_quiet < BeforeRound) return;

        if (living * 2 <= Since.MostAlive) Stop(HalfLeft);
        else _rounds.StartRound(choice.Distance, choice.Exit, choice.Conditions);
    }

    // ===== What the rounds bring =====

    private void FollowRound()
    {
        RoundState before = _state;
        _state = _rounds.State;
        if (_state == before) return; // only the boss is dead
        _quiet = _still = 0;
        SecondsLeft = null;

        if (_state == RoundState.Building)
        {
            _hasBrought = before != RoundState.AtBase;
            Since.MostAlive = Mathf.Max(Since.MostAlive, Living);
        }

        if (!IsOn) return;
        CountLost();
        if (_state == RoundState.Lost)
        {
            Since.Rounds++;
            Stop(AllDead);
        }
        else if (_state == RoundState.Loading && before == RoundState.Returning)
        {
            Since.Rounds++;
            if (!_hasBrought) Stop(BroughtNothing);
        }
    }

    private void CountLost() => Since.Lost = SaveSlot.Current.UnitsLost - Since.LostBefore;

    private void CountFind(RoundFind find)
    {
        _hasBrought = true;
        if (IsCounting) Since.Finds++;
    }

    private void CountIncome(ResourceType type, int amount, int change)
    {
        // The stock of the slot comes back while the base is loading, the last cargo is given before the round is closed.
        if (change <= 0 || (_state != RoundState.Running && _state != RoundState.Returning)) return;
        _hasBrought = true;
        if (!IsCounting) return;
        switch (type)
        {
            case ResourceType.Wood: Since.Resources.Cardboard += change; break;
            case ResourceType.Metal: Since.Resources.Iron += change; break;
            case ResourceType.Circuits: Since.Resources.Circuits += change; break;
            case ResourceType.Souls: Since.Souls += change; break;
        }
    }
}
