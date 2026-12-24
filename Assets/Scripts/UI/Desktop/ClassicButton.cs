using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Button of the desktop: its content moves together with the pressed face, the label of a disabled button is grey.
/// With the ColorTint transition it is an item of a menu: not pressed, but selected with a white label.
/// </summary>
[AddComponentMenu("Room Horror/UI/Classic Button")]
public sealed class ClassicButton : Button
{
    private static readonly Color DisabledColor = new Color32(128, 128, 128, 255);

    private bool _pressed;

    protected override void DoStateTransition(SelectionState state, bool instant)
    {
        base.DoStateTransition(state, instant);
        if (!Application.isPlaying) return;

        bool menuItem = transition == Transition.ColorTint;
        bool pressed = !menuItem && state == SelectionState.Pressed;
        bool selected = menuItem && (state == SelectionState.Highlighted || state == SelectionState.Pressed);
        foreach (RectTransform child in transform)
        {
            if (pressed != _pressed) child.anchoredPosition += pressed ? new Vector2(1f, -1f) : new Vector2(-1f, 1f);
            if (child.TryGetComponent(out TMP_Text label)) label.color = state == SelectionState.Disabled ? DisabledColor : selected ? Color.white : Color.black;
        }

        _pressed = pressed;
    }
}
