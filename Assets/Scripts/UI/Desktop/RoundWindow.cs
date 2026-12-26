using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using RoundState = RoundManager.RoundState;

/// <summary>At the base the player chooses the distance and the exit here, in a round it shows the progress.</summary>
[AddComponentMenu("Room Horror/UI/Round Window")]
public sealed class RoundWindow : MonoBehaviour
{
    private const float BossBarStep = 8f; // one block of the progress bar
    private static readonly Color Disabled = new Color32(128, 128, 128, 255);
    private static readonly RoundConditions[] Conditions = { RoundConditions.Crowd, RoundConditions.AngryBoss, RoundConditions.TwoBosses };
    private static readonly string[] ConditionTitles = { "Толпа", "Злой босс", "Два босса" };
    private static readonly (AltarGifts gift, string title)[] GiftTitles =
        { (AltarGifts.Fury, "Ярость"), (AltarGifts.ThickCardboard, "Толстый картон"), (AltarGifts.QuickFeet, "Быстрые ноги"), (AltarGifts.Bounty, "Щедрость") };

    [Header("At the base")]
    [SerializeField] private GameObject _setup;
    [SerializeField] private Slider _distance;
    [SerializeField] private TMP_Text _distanceText;
    [SerializeField, Tooltip("In the order of CorridorSide")] private Toggle[] _exits;
    [SerializeField, Tooltip("Crowd, AngryBoss, TwoBosses")] private Toggle[] _conditions;
    [SerializeField, Tooltip("In the order of the conditions")] private TMP_Text[] _conditionNames;
    [SerializeField] private TMP_Text _conditionsCaption;
    [SerializeField] private TMP_Text _threat;
    [SerializeField] private Button _start;

    [Header("In a round")]
    [SerializeField] private GameObject _progress;
    [SerializeField] private TMP_Text _advice;
    [SerializeField] private TMP_Text _facts;
    [SerializeField] private RectTransform _bossBar;
    [SerializeField] private TMP_Text _bossHealth;
    [SerializeField, Tooltip("Return to the base, or go on when the tribe is returning")] private Button _return;

    private float _nextRefresh;
    private bool _isChoiceShown;

    private void Awake()
    {
        _distance.minValue = RoundLayout.MinLength;
        _distance.maxValue = RoundLayout.MaxLength;
        _distance.onValueChanged.AddListener(_ => Choose());
        foreach (Toggle toggle in _exits) toggle.onValueChanged.AddListener(isOn => { if (isOn) Choose(); });
        foreach (Toggle toggle in _conditions) toggle.onValueChanged.AddListener(_ => Choose());
        _start.onClick.AddListener(() =>
        {
            RoundManager.Instance.StartRound((int)_distance.value, Exit, ChosenConditions);
            Refresh();
        });
        _return.onClick.AddListener(() =>
        {
            if (RoundManager.Instance.State == RoundState.Returning) RoundManager.Instance.ContinueRound();
            else RoundManager.Instance.ReturnToBase();
            Refresh();
        });
    }

    private void OnEnable()
    {
        _nextRefresh = 0f;
        _isChoiceShown = false;
    }

    private StagedDungeonGenerationManager.CorridorSide Exit =>
        (StagedDungeonGenerationManager.CorridorSide)Mathf.Max(0, Array.FindIndex(_exits, exit => exit.isOn));

    private RoundConditions ChosenConditions =>
        Conditions.Where((_, i) => _conditions[i].isOn).Aggregate(RoundConditions.None, (all, one) => all | one);

    /// <summary>The player has changed something: the slot keeps it.</summary>
    private void Choose()
    {
        // Before the slot is shown the controls hold what the prefab has.
        if (_isChoiceShown) RoundManager.Instance.Choice = new SaveSlot.RoundChoice { Distance = (int)_distance.value, Exit = Exit, Conditions = ChosenConditions };
        Refresh();
    }

    private void ShowChoice()
    {
        _isChoiceShown = true;
        SaveSlot.RoundChoice choice = RoundManager.Instance.Choice;
        if (choice.Distance == 0) return;

        _distance.SetValueWithoutNotify(choice.Distance);
        // The chosen one first: a toggle group does not let its last toggle go out.
        _exits[(int)choice.Exit].SetIsOnWithoutNotify(true);
        for (int i = 0; i < _exits.Length; i++)
            if (i != (int)choice.Exit) _exits[i].SetIsOnWithoutNotify(false);
        for (int i = 0; i < Conditions.Length; i++) _conditions[i].SetIsOnWithoutNotify((choice.Conditions & Conditions[i]) != 0);
    }

    private void Update()
    {
        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + 0.25f;
        Refresh();
    }

    private void Refresh()
    {
        RoundState state = RoundManager.Instance.State;
        bool inRound = state == RoundState.Running || state == RoundState.Returning || state == RoundState.Lost;
        _setup.SetActive(!inRound);
        _progress.SetActive(inRound);
        if (!_isChoiceShown && state != RoundState.Loading) ShowChoice();
        if (inRound) RefreshProgress(RoundManager.Instance);
        else RefreshSetup(state);
    }

    private void RefreshSetup(RoundState state)
    {
        int distance = (int)_distance.value;
        bool nobody = state == RoundState.AtBase && CharacterTaskManager.Instance.RegisteredCharacters.Count == 0;
        bool knows = RoundManager.KnowsConditions;
        _conditionsCaption.text = Loc.T(knows ? "Условия" : "Условия откроются после первого босса");
        for (int i = 0; i < Conditions.Length; i++)
        {
            _conditions[i].interactable = knows;
            if (!knows) _conditions[i].SetIsOnWithoutNotify(false);
            _conditionNames[i].text = ConditionName(Conditions[i]);
            _conditionNames[i].color = knows ? Color.black : Disabled;
        }

        _distanceText.text = DistanceLine(distance);
        _threat.text = Threat(distance, ChosenConditions, StagedDungeonGenerationManager.NextPerks,
            RoundManager.Instance.KindsAt(distance).Select(kind => kind.Title));
        _start.interactable = state == RoundState.AtBase && !nobody;
        int? seconds = state == RoundState.AtBase && !nobody ? AutoRounds.SecondsLeft : null;
        _start.GetComponentInChildren<TMP_Text>().text = seconds.HasValue ? Loc.F("Начать кон ({0})", seconds.Value)
            : Loc.T(state == RoundState.Building ? "Строим..." : nobody ? "Племени нет" : "Начать кон");
    }

    public static string DistanceLine(int distance) => Loc.F("До босса: {0} клеток, сложность: {1}", distance, Loc.T(RoundManager.DifficultyName(distance)));

    public static string ConditionName(RoundConditions condition) =>
        Loc.F("{0}: +{1} %", Loc.T(ConditionTitles[Array.IndexOf(Conditions, condition)]), RoundManager.RewardOf(condition));

    /// <summary>What waits in such a round and what it gives.</summary>
    /// <param name="kinds">Titles of the enemies, keys for Loc.</param>
    public static string Threat(int distance, RoundConditions conditions, RoundPerks perks, IEnumerable<string> kinds)
    {
        string names = string.Join(", ", kinds.Select(title => Loc.T(title).ToLower()));
        return (names == "" ? "" : Loc.F("Враги: {0}", names) + "\n") +
               Loc.F("В комнате: {0}, здоровье и урон: ×{1:0.0#}", RoundManager.EnemiesPerRoom(distance, conditions), RoundManager.EnemyStrength(distance)) + "\n" +
               Loc.F("За босса: {0}, душ: {1}", RoundManager.BossReward(distance, perks, conditions), RoundManager.BossSouls(distance, conditions));
    }

    /// <summary>Conditions of the round, gifts of its altars and the tape, empty without them. Two lines: there is no place for the third.</summary>
    public static string Extras(RoundConditions conditions, AltarGifts gifts, int tapes)
    {
        string hard = string.Join(", ", Conditions.Where(one => (conditions & one) != 0).Select(one => Loc.T(ConditionTitles[Array.IndexOf(Conditions, one)]).ToLower()));
        string given = string.Join(", ", GiftTitles.Where(one => (gifts & one.gift) != 0).Select(one => Loc.T(one.title).ToLower()));
        string tape = tapes == 0 ? "" : Loc.F("Скотч: {0}", tapes);
        if (given != "") given = Loc.F("Дары: {0}", given) + (tape == "" ? "" : ". ");
        return (hard == "" ? "" : "\n" + Loc.F("Условия: {0}", hard)) + (given + tape == "" ? "" : "\n" + given + tape);
    }

    /// <summary>The line cut with "…" to the width of the text: the facts have room for one such line only.</summary>
    public static string OneLine(TMP_Text text, string line)
    {
        float width = text.rectTransform.rect.width;
        if (text.GetPreferredValues(line).x <= width) return line;
        do line = line.Substring(0, line.Length - 1);
        while (line.Length > 0 && text.GetPreferredValues(line + "…").x > width);
        return line + "…";
    }

    private void RefreshProgress(RoundManager rounds)
    {
        var tribe = CharacterTaskManager.Instance.RegisteredCharacters;
        bool returning = rounds.State == RoundState.Returning;
        int? seconds = rounds.State == RoundState.Running ? AutoRounds.SecondsLeft : null;
        _advice.text = returning ? Loc.F("Племя идёт домой, на базе {0} из {1}. Кон закроется, когда вернутся все.", rounds.TribeAtBase, tribe.Count)
            : seconds.HasValue ? Loc.F("Делать нечего. Племя пойдёт домой через {0} с", seconds.Value)
            : Loc.T(rounds.BossIsDead ? "Босс повержен. Соберите ресурсы и верните племя на базу."
                : "Дойдите до босса. Если сил не хватает, верните племя: ресурсы останутся у данж-мастера, раненые вылечатся.");
        _facts.text = Loc.F("Длина коридора: {0} клеток ({1})", rounds.Distance, Loc.T(RoundManager.DifficultyName(rounds.Distance))) + "\n" +
                      Loc.F("Врагов осталось: {0}", rounds.EnemiesLeft) + "\n" +
                      Loc.F("Племя: {0}, груз: {1}", tribe.Count, tribe.Sum(unit => unit.Gatherer ? unit.Gatherer.Cargo : 0)) +
                      Extras(rounds.Conditions, rounds.Gifts, rounds.Tapes);
        string left = RoundJournal.Current?.Left();
        if (!string.IsNullOrEmpty(left)) _facts.text += "\n" + OneLine(_facts, left);

        float health = rounds.Bosses.Sum(boss => boss.CurrentHealth);
        // Twins have the same health. One that fell before loading is not there to be asked.
        float maximum = rounds.Boss ? rounds.Boss.MaximumHealth * (RoundManager.Has(RoundConditions.TwoBosses) ? 2f : 1f) : 1f;
        float width = ((RectTransform)_bossBar.parent).rect.width - 4f;
        _bossBar.sizeDelta = new Vector2(Mathf.Ceil(width * health / maximum / BossBarStep) * BossBarStep, _bossBar.sizeDelta.y);
        bool hidden = health > 0f && rounds.Bosses.All(boss => !boss.gameObject.activeInHierarchy); // sleeps in the fog
        _bossHealth.text = hidden ? Loc.T("не найден") : health > 0f ? Loc.F("{0:0} из {1:0}", health, maximum) : Loc.T("повержен");

        _return.interactable = rounds.State != RoundState.Lost;
        _return.GetComponentInChildren<TMP_Text>().text = Loc.T(returning ? "Продолжить кон" : "Вернуться на базу");
    }
}
