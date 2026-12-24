using System;
using UnityEngine;
using UnityEngine.UI;

public enum UpgradeState
{
    /// <summary>Something has to be learnt before.</summary>
    Closed,
    /// <summary>Can be learnt, but points or resources are not enough.</summary>
    Available,
    /// <summary>Can be learnt right now.</summary>
    Affordable,
    Learnt
}

/// <summary>One node of the upgrade tree. Its glow is drawn by UpgradeLinks.</summary>
[AddComponentMenu("Room Horror/UI/Upgrade Node")]
public sealed class UpgradeNodeView : MonoBehaviour
{
    private static readonly Color ClosedFrame = new Color32(118, 108, 146, 255);
    private static readonly Color ClosedIcon = new Color32(104, 96, 128, 255);
    private static readonly Color LearntFrame = new Color32(214, 176, 255, 255);

    [SerializeField] private Button _button;
    [SerializeField] private Image _frame;
    [SerializeField] private Image _icon;
    [SerializeField, Tooltip("Shown on the chosen node")] private GameObject _selection;
    [SerializeField, Tooltip("Shown on a learnt node")] private GameObject _check;
    [SerializeField, Tooltip("Frame of a new tribesman or machine")] private Sprite _frameNew;

    public UpgradeState State { get; private set; }
    public bool IsSelected { set => _selection.SetActive(value); }
    public Vector2 Place => ((RectTransform)transform).anchoredPosition;

    public void Show(UpgradeTree.Node node, Vector2 place, Action chosen)
    {
        name = node.Type.ToString();
        ((RectTransform)transform).anchoredPosition = place;
        if (node.IsNew)
        {
            _frame.sprite = _frameNew;
            _frame.SetNativeSize();
        }
        _icon.sprite = node.Icon;
        _icon.enabled = node.Icon;
        _button.onClick.AddListener(() => chosen());
        SetState(UpgradeState.Closed);
    }

    public void SetState(UpgradeState state)
    {
        State = state;
        _frame.color = state == UpgradeState.Closed ? ClosedFrame : state == UpgradeState.Learnt ? LearntFrame : Color.white;
        _icon.color = state == UpgradeState.Closed ? ClosedIcon : Color.white;
        _check.SetActive(state == UpgradeState.Learnt);
    }
}
