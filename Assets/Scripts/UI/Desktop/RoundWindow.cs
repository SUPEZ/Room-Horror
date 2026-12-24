using System;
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

    [Header("At the base")]
    [SerializeField] private GameObject _setup;
    [SerializeField] private Slider _distance;
    [SerializeField] private TMP_Text _distanceText;
    [SerializeField, Tooltip("In the order of CorridorSide")] private Toggle[] _exits;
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

    private void Awake()
    {
        _distance.minValue = RoundLayout.MinLength;
        _distance.maxValue = RoundLayout.MaxLength;
        _distance.onValueChanged.AddListener(_ => Refresh());
        _start.onClick.AddListener(() =>
        {
            int side = Array.FindIndex(_exits, exit => exit.isOn);
            RoundManager.Instance.StartRound((int)_distance.value, (StagedDungeonGenerationManager.CorridorSide)side);
            Refresh();
        });
        _return.onClick.AddListener(() =>
        {
            if (RoundManager.Instance.State == RoundState.Returning) RoundManager.Instance.ContinueRound();
            else RoundManager.Instance.ReturnToBase();
            Refresh();
        });
    }

    private void OnEnable() => _nextRefresh = 0f;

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
        if (inRound) RefreshProgress(RoundManager.Instance);
        else RefreshSetup(state);
    }

    private void RefreshSetup(RoundState state)
    {
        int distance = (int)_distance.value;
        bool nobody = state == RoundState.AtBase && CharacterTaskManager.Instance.RegisteredCharacters.Count == 0;
        _distanceText.text = Loc.F("{0} клеток, сложность: {1}", distance, Loc.T(RoundManager.DifficultyName(distance)));
        _threat.text = Loc.F("Врагов в комнате: {0}", RoundManager.EnemiesPerRoom(distance)) + "\n" +
                       Loc.F("Здоровье и урон врагов: ×{0:0.0#}", RoundManager.EnemyStrength(distance)) + "\n" +
                       Loc.F("За босса: {0}", RoundManager.BossReward(distance, StagedDungeonGenerationManager.NextPerks));
        _start.interactable = state == RoundState.AtBase && !nobody;
        _start.GetComponentInChildren<TMP_Text>().text = Loc.T(state == RoundState.Building ? "Строим..." : nobody ? "Племени нет" : "Начать кон");
    }

    private void RefreshProgress(RoundManager rounds)
    {
        var tribe = CharacterTaskManager.Instance.RegisteredCharacters;
        bool returning = rounds.State == RoundState.Returning;
        _advice.text = returning ? Loc.F("Племя идёт домой, на базе {0} из {1}. Кон закроется, когда вернутся все.", rounds.TribeAtBase, tribe.Count)
            : Loc.T(rounds.BossIsDead ? "Босс повержен. Соберите ресурсы и верните племя на базу."
                : "Дойдите до босса. Если сил не хватает, верните племя: ресурсы останутся у данж-мастера, раненые вылечатся.");
        _facts.text = Loc.F("Длина коридора: {0} клеток ({1})", rounds.Distance, Loc.T(RoundManager.DifficultyName(rounds.Distance))) + "\n" +
                      Loc.F("Врагов осталось: {0}", rounds.EnemiesLeft) + "\n" +
                      Loc.F("Племя: {0}, груз: {1}", tribe.Count, tribe.Sum(unit => unit.Gatherer ? unit.Gatherer.Cargo : 0));

        float health = rounds.Boss ? Mathf.Max(0f, rounds.Boss.CurrentHealth) : 0f;
        float maximum = rounds.Boss ? rounds.Boss.MaximumHealth : 1f;
        float width = ((RectTransform)_bossBar.parent).rect.width - 4f;
        _bossBar.sizeDelta = new Vector2(Mathf.Ceil(width * health / maximum / BossBarStep) * BossBarStep, _bossBar.sizeDelta.y);
        bool hidden = rounds.Boss && !rounds.Boss.gameObject.activeInHierarchy && health > 0f; // sleeps in the fog
        _bossHealth.text = hidden ? Loc.T("не найден") : health > 0f ? Loc.F("{0:0} из {1:0}", health, maximum) : Loc.T("повержен");

        _return.interactable = rounds.State != RoundState.Lost;
        _return.GetComponentInChildren<TMP_Text>().text = Loc.T(returning ? "Продолжить кон" : "Вернуться на базу");
    }
}
