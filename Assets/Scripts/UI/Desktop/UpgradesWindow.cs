using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

/// <summary>
/// The tree of upgrades (docs-roomhorror/specs/upgrades.md). The window only shows Upgrades and asks it to learn.
/// It looks at Escape before the message box, the menu and the placing of a machine do: they take the key for themselves.
/// </summary>
[DefaultExecutionOrder(-1)]
[AddComponentMenu("Room Horror/UI/Upgrades Window")]
public sealed class UpgradesWindow : MonoBehaviour
{
    private const float Step = 56f; // units between nodes
    private const float GlowSize = 60f;
    private const float CentreGlowSize = 120f;
    private const float BarStep = 8f; // one block of the progress bar

    private static readonly Color Enough = Color.black;
    private static readonly Color Lacking = new Color32(192, 0, 0, 255);

    [Header("Scholarship")]
    [SerializeField] private TMP_Text _level;
    [SerializeField] private RectTransform _bar;
    [SerializeField] private TMP_Text _points;

    [Header("Canvas")]
    [SerializeField, Tooltip("In the order of TribeRace")] private TabStrip _tribes;
    [SerializeField] private UpgradeCanvas _canvas;
    [SerializeField] private UpgradeLinks _links;
    [SerializeField, Tooltip("Content of the canvas for the tribe of the player")] private GameObject _tree;
    [SerializeField, Tooltip("Shown for the other tribes")] private GameObject _asleep;
    [SerializeField, Tooltip("Copied for every node")] private UpgradeNodeView _nodeTemplate;

    [Header("Chosen node")]
    [SerializeField] private ShopRow _row;
    [SerializeField] private GameObject _pointsLine;
    [SerializeField] private TMP_Text _pointsPrice;
    [SerializeField] private TMP_Text _status;

    private readonly Dictionary<UpgradeType, UpgradeNodeView> _views = new Dictionary<UpgradeType, UpgradeNodeView>();
    private UpgradeTree.Node _selected;
    private PopupMenu _menu;
    private float _nextRefresh;

    private void Awake()
    {
        _nodeTemplate.gameObject.SetActive(false);
        _menu = GetComponentInParent<Desktop>().GetComponentInChildren<PopupMenu>(true);
        _tribes.Opened += _ => _nextRefresh = 0f;
        _row.Buy.onClick.AddListener(() =>
        {
            if (Upgrades.Current.TryLearn(_selected)) Refresh();
        });
    }

    private void OnEnable() => _nextRefresh = 0f;

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) TryLeave();

        // The upgrades appear together with the generated base.
        if (Time.unscaledTime < _nextRefresh || Upgrades.Current == null) return;
        _nextRefresh = Time.unscaledTime + 0.25f;
        if (_views.Count == 0) Build();
        Refresh();
    }

    /// <summary>What Escape does: closes the window when nothing else is waiting for the key.</summary>
    public void TryLeave()
    {
        bool placing = CameraManager.Instance.GetComponent<GameModes.BuilderMode>().enabled;
        if (!MessageBox.IsAnyOpen && !_menu.IsOpen && !placing) GetComponent<DesktopWindow>().CloseButton.onClick.Invoke();
    }

    // ===== The tree =====

    private void Build()
    {
        foreach (UpgradeTree.Node node in Upgrades.Current.Tree.Nodes)
        {
            UpgradeNodeView view = Instantiate(_nodeTemplate, _nodeTemplate.transform.parent);
            view.gameObject.SetActive(true);
            view.Show(node, new Vector2(Mathf.Round(node.Place.x * Step), Mathf.Round(node.Place.y * Step)), () => Select(node));
            _views.Add(node.Type, view);
        }

        _canvas.Show(_views.Values.Select(view => view.Place).Append(Vector2.zero).ToArray());
        Select(Upgrades.Current.Tree.Nodes[0]);
        DrawLinks();
    }

    private void Select(UpgradeTree.Node node)
    {
        if (_selected != null) _views[_selected.Type].IsSelected = false;
        _selected = node;
        _views[node.Type].IsSelected = true;
        Refresh();
    }

    private static UpgradeState StateOf(UpgradeTree.Node node) =>
        Upgrades.Has(node.Type) ? UpgradeState.Learnt
        : Upgrades.Current.Missing(node).Any() ? UpgradeState.Closed
        : Upgrades.Current.Points < node.Points || !node.Price.IsAffordable ? UpgradeState.Available : UpgradeState.Affordable;

    private void DrawLinks()
    {
        _links.Clear();
        _links.AddGlow(Vector2.zero, CentreGlowSize, false);
        foreach (UpgradeTree.Node node in Upgrades.Current.Tree.Nodes)
        {
            UpgradeNodeView view = _views[node.Type];
            foreach (Vector2 from in node.After.Length == 0 ? new[] { Vector2.zero } : node.After.Select(before => _views[before].Place))
                _links.AddThread(from, view.Place, view.State);
            if (view.State == UpgradeState.Available || view.State == UpgradeState.Affordable) _links.AddGlow(view.Place, GlowSize, view.State == UpgradeState.Affordable);
        }
    }

    // ===== Texts =====

    private void Refresh()
    {
        Upgrades upgrades = Upgrades.Current;
        bool changed = false;
        foreach (UpgradeTree.Node node in upgrades.Tree.Nodes)
        {
            UpgradeState state = StateOf(node);
            if (state == _views[node.Type].State) continue;
            _views[node.Type].SetState(state);
            changed = true;
        }
        if (changed) DrawLinks();

        var (level, gained, needed) = upgrades.Progress;
        int working = Upgrades.AtTables + Upgrades.Explorers;
        _level.text = Loc.F("Учёность: уровень {0}", level);
        float width = ((RectTransform)_bar.parent).rect.width - 4f;
        _bar.sizeDelta = new Vector2(Mathf.Floor(width / BarStep * gained / needed) * BarStep, _bar.sizeDelta.y);
        _points.text = working > 0 ? Loc.F("Очков: {0}, учёных за работой: {1}", upgrades.Points, working)
            : Loc.F(CharacterTaskManager.Instance.GetCharactersByRole(CharacterRoleType.Scientist).Count > 0 ? "Очков: {0}. Учёные без дела: «Поведение»" : "Очков: {0}. Без учёных учёность не растёт", upgrades.Points);

        bool awake = _tribes.Current == (int)upgrades.Tree.Race;
        _tree.SetActive(awake);
        _asleep.SetActive(!awake);
        _row.gameObject.SetActive(awake);
        _status.text = "";
        if (awake) ShowSelected();
    }

    private void ShowSelected()
    {
        UpgradeState state = _views[_selected.Type].State;
        _row.Icon.sprite = _selected.Icon;
        _row.Icon.enabled = _selected.Icon;
        _row.Title.text = Loc.T(_selected.Title);
        _row.Details.text = Loc.F(_selected.Effect, _selected.Value);
        _pointsLine.SetActive(state != UpgradeState.Learnt);
        if (state == UpgradeState.Learnt) _row.SetNote(Loc.T("изучено"));
        else
        {
            bool enoughPoints = Upgrades.Current.Points >= _selected.Points;
            _pointsPrice.text = _selected.Points.ToString();
            _pointsPrice.color = enoughPoints ? Enough : Lacking;
            _row.SetPrice(_selected.Price);
            _row.Buy.interactable = state == UpgradeState.Affordable;
        }

        _status.text = state == UpgradeState.Closed
            ? Loc.F("Сначала изучите: {0}", string.Join(", ", Upgrades.Current.Missing(_selected).Select(node => Loc.T(node.Title))))
            : state == UpgradeState.Available && Upgrades.Current.Points < _selected.Points ? Loc.T("Не хватает очков: их дают учёные, занятые работой")
            : state == UpgradeState.Available ? Loc.T("Не хватает ресурсов")
            : Loc.T("Левая кнопка двигает полотно, колесо меняет масштаб");
    }
}
