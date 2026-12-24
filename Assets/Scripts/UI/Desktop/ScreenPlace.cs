using System;
using UnityEngine;

/// <summary>
/// Place of a window or an icon: gaps to the nearest corner of the desktop. A thing at an edge stays at this edge on a screen of any size.
/// </summary>
[Serializable]
public struct ScreenPlace
{
    [Tooltip("Gaps are counted from the right, not from the left")] public bool Right;
    [Tooltip("Gaps are counted from the top, not from the bottom")] public bool Top;
    public Vector2 Gap;
    public Vector2 Size;

    public static ScreenPlace Of(Rect rect, Rect area)
    {
        float left = rect.xMin - area.xMin, right = area.xMax - rect.xMax;
        float bottom = rect.yMin - area.yMin, top = area.yMax - rect.yMax;
        return new ScreenPlace { Right = right < left, Top = top < bottom, Gap = new Vector2(Mathf.Min(left, right), Mathf.Min(bottom, top)), Size = rect.size };
    }

    /// <summary>The same place on another area, always completely inside it.</summary>
    public Rect Fit(Rect area, Vector2 minimum)
    {
        Vector2 size = Vector2.Min(area.size, Vector2.Max(minimum, Size));
        var corner = new Vector2(
            Right ? area.xMax - Gap.x - size.x : area.xMin + Gap.x,
            Top ? area.yMax - Gap.y - size.y : area.yMin + Gap.y);
        return Clamp(new Rect(corner, size), area);
    }

    public static Rect Clamp(Rect rect, Rect area)
    {
        rect.x = Mathf.Clamp(rect.x, area.xMin, area.xMax - rect.width);
        rect.y = Mathf.Clamp(rect.y, area.yMin, area.yMax - rect.height);
        return rect;
    }
}
