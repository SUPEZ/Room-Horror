using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>Menu of the right button: a caption and commands, opens at the pointer.</summary>
[AddComponentMenu("Room Horror/UI/Popup Menu")]
public sealed class PopupMenu : MonoBehaviour
{
    public readonly struct Item
    {
        public readonly string Caption;
        public readonly Action Chosen;

        /// <param name="chosen">Null makes the command grey.</param>
        public Item(string caption, Action chosen)
        {
            Caption = caption;
            Chosen = chosen;
        }

        /// <summary>A line between groups of commands.</summary>
        public static readonly Item Line = default;
    }

    private const float SidePadding = 30f;

    [SerializeField] private RectTransform _menu;
    [SerializeField] private TMP_Text _title;
    [SerializeField, Tooltip("Commands and lines are put here one under another")] private RectTransform _list;
    [SerializeField] private Button _itemTemplate;
    [SerializeField] private RectTransform _lineTemplate;

    private int _shownAt; // frame

    public bool IsOpen => _menu.gameObject.activeSelf;

    private void Awake()
    {
        _itemTemplate.gameObject.SetActive(false);
        _lineTemplate.gameObject.SetActive(false);
        Close();
    }

    private void Update()
    {
        if (!IsOpen || Time.frameCount == _shownAt) return; // the click that has opened the menu does not close it
        bool pressed = Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2);
        if (Input.GetKeyDown(KeyCode.Escape) || (pressed && !RectTransformUtility.RectangleContainsScreenPoint(_menu, Input.mousePosition, GetComponentInParent<Canvas>().worldCamera))) Close();
    }

    public void Show(string title, params Item[] items)
    {
        Close();
        _shownAt = Time.frameCount;
        _menu.gameObject.SetActive(true);
        _menu.SetAsLastSibling();
        _title.text = title;
        float width = _title.GetPreferredValues(title).x, height = 0f;
        foreach (Item item in items)
        {
            RectTransform row = item.Caption == null ? AddLine() : AddCommand(item, ref width);
            row.gameObject.SetActive(true);
            row.anchoredPosition = new Vector2(0f, -height);
            height += row.rect.height;
        }

        Vector2 border = _menu.rect.size - _list.rect.size; // the frame and the caption
        Place(new Vector2(Mathf.Ceil(width) + SidePadding, height) + border);
    }

    public void Close()
    {
        _menu.gameObject.SetActive(false);
        for (int i = _list.childCount - 1; i >= 0; i--)
        {
            GameObject row = _list.GetChild(i).gameObject;
            if (row != _itemTemplate.gameObject && row != _lineTemplate.gameObject) Destroy(row);
        }
    }

    private RectTransform AddLine() => Instantiate(_lineTemplate, _list);

    private RectTransform AddCommand(Item item, ref float width)
    {
        Button row = Instantiate(_itemTemplate, _list);
        var label = row.GetComponentInChildren<TMP_Text>();
        row.name = label.text = item.Caption;
        width = Mathf.Max(width, label.GetPreferredValues(item.Caption).x);
        row.interactable = item.Chosen != null;
        row.onClick.AddListener(() =>
        {
            Close();
            item.Chosen();
        });
        return (RectTransform)row.transform;
    }

    /// <summary>Under the pointer, to the other side of it where the screen ends.</summary>
    private void Place(Vector2 size)
    {
        var area = (RectTransform)_menu.parent;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(area, Input.mousePosition, GetComponentInParent<Canvas>().worldCamera, out Vector2 point);
        Rect screen = area.rect;
        float left = point.x + size.x > screen.xMax ? point.x - size.x : point.x;
        float bottom = point.y - size.y < screen.yMin ? point.y : point.y - size.y;
        Rect rect = ScreenPlace.Clamp(new Rect(Mathf.Round(left), Mathf.Round(bottom), size.x, size.y), screen);
        _menu.sizeDelta = size;
        _menu.anchoredPosition = rect.position - screen.position;
    }
}
