using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Tabs of a property sheet. The open one is a little bigger and covers the edge of the page under it.</summary>
[AddComponentMenu("Room Horror/UI/Tab Strip")]
public sealed class TabStrip : MonoBehaviour
{
    private const float Height = 18f;
    private const float Lift = 2f;
    private const float Padding = 16f; // free space beside the caption

    [SerializeField] private Button[] _tabs;
    [SerializeField, Tooltip("One per tab. Empty when the window fills one page itself")] private GameObject[] _pages;

    private string _arrangedFor;

    public int Current { get; private set; }

    public event Action<int> Opened;

    private void Awake()
    {
        for (int i = 0; i < _tabs.Length; i++)
        {
            int index = i;
            _tabs[i].onClick.AddListener(() => Open(index));
        }

        Open(0);
    }

    // Captions change with the language, tabs are as wide as their captions.
    private void LateUpdate()
    {
        string captions = "";
        foreach (Button tab in _tabs) captions += tab.GetComponentInChildren<TMP_Text>().text;
        if (captions != _arrangedFor) Arrange();
        _arrangedFor = captions;
    }

    public void Open(int index)
    {
        Current = index;
        for (int i = 0; i < _pages.Length; i++) _pages[i].SetActive(i == index);
        Arrange();
        Opened?.Invoke(index);
    }

    private void Arrange()
    {
        float left = Lift;
        for (int i = 0; i < _tabs.Length; i++)
        {
            var label = _tabs[i].GetComponentInChildren<TMP_Text>();
            float width = Mathf.Ceil(label.GetPreferredValues(label.text).x) + Padding;
            float grow = i == Current ? Lift : 0f;
            var tab = (RectTransform)_tabs[i].transform;
            tab.anchoredPosition = new Vector2(left - grow, grow - Lift);
            tab.sizeDelta = new Vector2(width + grow * 2f, Height + grow * 2f);
            left += width;
        }

        _tabs[Current].transform.SetAsLastSibling();
    }
}
