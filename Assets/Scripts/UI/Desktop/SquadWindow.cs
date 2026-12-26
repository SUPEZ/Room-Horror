using System.Linq;
using GameModes;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Selected tribesmen (their cards are made by HeroSelectionListView), what they do and the most frequent orders.</summary>
[AddComponentMenu("Room Horror/UI/Squad Window")]
public sealed class SquadWindow : MonoBehaviour
{
    private static readonly (CharacterRoleType role, string name)[] Roles =
    {
        (CharacterRoleType.Worker, "рабочие"), (CharacterRoleType.Scout, "разведчики"), (CharacterRoleType.Scientist, "учёные"),
        (CharacterRoleType.Warrior, "воины"), (CharacterRoleType.Guard, "броневые"), (CharacterRoleType.Medic, "клейщики")
    };

    [SerializeField, Tooltip("Shown while nobody is selected")] private GameObject _hint;
    [SerializeField] private TMP_Text _status;
    [SerializeField] private Button _all;
    [SerializeField] private Button _home;
    [SerializeField, Tooltip("Direct control of the main selected unit and back")] private Button _control;
    [SerializeField, Tooltip("Which role stands first, shown with several cards")] private Button _first;
    [SerializeField] private PopupMenu _menu;
    [SerializeField, Tooltip("The cards, lower under the button")] private RectTransform _list;

    private ManipulatorMode _selection;
    private float _nextRefresh;

    private void Start()
    {
        _selection = CameraManager.Instance.GetComponent<ManipulatorMode>();
        _all.onClick.AddListener(_selection.SelectTribe);
        _home.onClick.AddListener(_selection.OrderReturn);
        _control.onClick.AddListener(CameraManager.Instance.ToggleMode);
        _first.onClick.AddListener(() => _menu.Show(Loc.T("Сначала"), Roles.Select(one => new PopupMenu.Item(Loc.T(one.name), () =>
        {
            GameSettings.Current.SquadFirst = one.role;
            GameSettings.Save();
        })).ToArray()));
    }

    private void Update()
    {
        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + 0.1f;

        bool strategy = CameraManager.Instance.IsFreeCameraActive;
        int count = _selection.SelectedUnits.Count;
        _hint.SetActive(count == 0);
        ShowFirst(count > 1);
        _all.interactable = strategy;
        _home.interactable = strategy && count > 0;
        _control.GetComponentInChildren<TMP_Text>().text = strategy ? Loc.T("Управлять") : Loc.T("Отпустить");
        _status.text = _selection.Feedback ?? (strategy ? DescribeOrders(count) : Loc.T("Прямое управление, F4 — вернуться к племени"));
    }

    public void ShowFirst(bool isShown)
    {
        _first.gameObject.SetActive(isShown);
        _list.offsetMax = new Vector2(_list.offsetMax.x, isShown ? -46f : -27f);
        if (isShown) _first.GetComponentInChildren<TMP_Text>().text = Loc.F("Сначала: {0}", Loc.T(Roles.First(one => one.role == GameSettings.Current.SquadFirst).name));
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
            case SquadOrderRunner.Order.Break: return "ломают стену";
            default: return "ждут";
        }
    }
}
