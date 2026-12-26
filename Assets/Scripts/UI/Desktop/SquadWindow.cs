using System.Linq;
using GameModes;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Selected tribesmen (their cards are made by HeroSelectionListView), what they do and the most frequent orders.</summary>
[AddComponentMenu("Room Horror/UI/Squad Window")]
public sealed class SquadWindow : MonoBehaviour
{
    [SerializeField, Tooltip("Shown while nobody is selected")] private GameObject _hint;
    [SerializeField] private TMP_Text _status;
    [SerializeField] private Button _all;
    [SerializeField] private Button _home;
    [SerializeField, Tooltip("Direct control of the main selected unit and back")] private Button _control;

    private ManipulatorMode _selection;
    private float _nextRefresh;

    private void Start()
    {
        _selection = CameraManager.Instance.GetComponent<ManipulatorMode>();
        _all.onClick.AddListener(_selection.SelectTribe);
        _home.onClick.AddListener(_selection.OrderReturn);
        _control.onClick.AddListener(CameraManager.Instance.ToggleMode);
    }

    private void Update()
    {
        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + 0.1f;

        bool strategy = CameraManager.Instance.IsFreeCameraActive;
        int count = _selection.SelectedUnits.Count;
        _hint.SetActive(count == 0);
        _all.interactable = strategy;
        _home.interactable = strategy && count > 0;
        _control.GetComponentInChildren<TMP_Text>().text = strategy ? Loc.T("Управлять") : Loc.T("Отпустить");
        _status.text = _selection.Feedback ?? (strategy ? DescribeOrders(count) : Loc.T("Прямое управление, F4 — вернуться к племени"));
    }

    private string DescribeOrders(int count)
    {
        if (count == 0) return Loc.T("Никто не выбран");
        var orders = _selection.SelectedUnits.Where(unit => unit).Select(unit => unit.GetComponent<SquadOrderRunner>().Current).GroupBy(order => order);
        return Loc.F("Выбрано {0}: ", count) + string.Join(", ", orders.Select(order => $"{Loc.T(NameOf(order.Key))} {order.Count()}"));
    }

    private static string NameOf(SquadOrderRunner.Order order)
    {
        switch (order)
        {
            case SquadOrderRunner.Order.Move: return "идут";
            case SquadOrderRunner.Order.Gather: return "собирают";
            case SquadOrderRunner.Order.Attack: return "дерутся";
            case SquadOrderRunner.Order.Return: return "идут домой";
            case SquadOrderRunner.Order.Explore: return "разведывают";
            case SquadOrderRunner.Order.Work: return "работают у стола";
            case SquadOrderRunner.Order.Inspect: return "осматривают стены";
            case SquadOrderRunner.Order.Heal: return "лечат";
            default: return "ждут";
        }
    }
}
