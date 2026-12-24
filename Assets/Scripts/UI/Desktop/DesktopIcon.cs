using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>Icon of the desktop: a click opens its window (Desktop does it), with the mouse it is carried to any place.</summary>
[AddComponentMenu("Room Horror/UI/Desktop Icon")]
public sealed class DesktopIcon : DesktopItem
{
    protected override bool CanDrag(PointerEventData eventData) => true;
}
