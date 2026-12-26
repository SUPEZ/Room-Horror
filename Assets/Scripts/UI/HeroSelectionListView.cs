using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameModes;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
[RequireComponent(typeof(GridLayoutGroup))]
[AddComponentMenu("Room Horror/UI/Hero Selection List View")]
public sealed class HeroSelectionListView : MonoBehaviour
{
    [Tooltip("Optional template. When empty, the first existing child is used.")]
    [SerializeField] private GameObject _itemTemplate;

    private readonly Dictionary<GameObject, HeroSelectionItemView> _cards = new();
    private readonly List<HeroSelectionItemView> _pool = new();
    private ManipulatorMode _selection;
    private Coroutine _bindingRoutine;

    public int ActiveCardCount => _cards.Count;

    private void Awake()
    {
        if (_itemTemplate == null && transform.childCount > 0)
            _itemTemplate = transform.GetChild(0).gameObject;
        if (_itemTemplate != null) _itemTemplate.SetActive(false);
    }

    private void OnEnable()
    {
        _bindingRoutine = StartCoroutine(BindWhenReady());
    }

    private IEnumerator BindWhenReady()
    {
        while (_selection == null)
        {
            var cameraManager = FindFirstObjectByType<CameraManager>();
            if (cameraManager != null) _selection = cameraManager.GetComponent<ManipulatorMode>();
            if (_selection == null) yield return null;
        }

        _bindingRoutine = null;
        _selection.SelectionChanged += Refresh;
        GameSettings.Changed += Refresh; // the first role
        Refresh();
    }

    private void Refresh()
    {
        if (_selection == null) return;

        // Only the cards are sorted: the order of the selection and of the orders stays.
        var selected = _selection.SelectedUnits.OrderBy(unit => unit ? RankOf(unit.GetComponent<CharacterRoleProfile>()) : 0f).ToList();
        var selectedSet = new HashSet<GameObject>(selected);
        var removed = new List<GameObject>();
        foreach (var pair in _cards)
            if (pair.Key == null || !selectedSet.Contains(pair.Key)) removed.Add(pair.Key);

        foreach (var unit in removed)
        {
            var card = _cards[unit];
            _cards.Remove(unit);
            card.gameObject.SetActive(false);
            _pool.Add(card);
        }

        var primary = _selection.PreferredCharacter;
        for (int i = 0; i < selected.Count; i++)
        {
            var unit = selected[i];
            if (unit == null) continue;
            if (!_cards.TryGetValue(unit, out var card))
            {
                card = AcquireCard();
                _cards.Add(unit, card);
            }

            card.transform.SetSiblingIndex(i);
            card.Bind(unit, _selection, primary != null && primary.gameObject == unit);
        }
    }

    private static float RankOf(CharacterRoleProfile unit)
    {
        if (!unit) return float.MaxValue;
        if (unit.Role == GameSettings.Current.SquadFirst) return -1f;
        return unit.Role == CharacterRoleType.Guard ? (float)CharacterRoleType.Warrior + 0.5f : (float)unit.Role;
    }

    private HeroSelectionItemView AcquireCard()
    {
        HeroSelectionItemView card;
        if (_pool.Count > 0)
        {
            int index = _pool.Count - 1;
            card = _pool[index];
            _pool.RemoveAt(index);
        }
        else
        {
            var instance = Instantiate(_itemTemplate, transform);
            instance.name = "HeroSelectionItem";
            card = instance.GetComponent<HeroSelectionItemView>();
            if (card == null) card = instance.AddComponent<HeroSelectionItemView>();
        }

        card.gameObject.SetActive(true);
        return card;
    }

    private void OnDisable()
    {
        if (_bindingRoutine != null) StopCoroutine(_bindingRoutine);
        _bindingRoutine = null;
        if (_selection != null) _selection.SelectionChanged -= Refresh;
        GameSettings.Changed -= Refresh;
        foreach (var card in _cards.Values)
        {
            if (card == null) continue;
            card.gameObject.SetActive(false);
            _pool.Add(card);
        }
        _cards.Clear();
    }
}
