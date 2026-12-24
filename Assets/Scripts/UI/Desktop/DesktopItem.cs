using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// A window or an icon of the desktop. It is moved with the mouse, never leaves its area (the rect of its parent)
/// and its place is kept in the settings.
/// </summary>
public abstract class DesktopItem : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    [SerializeField, Tooltip("Place at the first start of the game")] private ScreenPlace _home;
    [SerializeField, Tooltip("Cannot be made smaller")] private Vector2 _minimumSize;

    private ScreenPlace _place;
    private Vector2 _grab;
    private bool _dragging;

    protected Vector2 MinimumSize => _minimumSize;
    protected Rect DragStart { get; private set; }
    protected bool IsDragging => _dragging;

    /// <summary>All space the thing may take, in the units of its parent.</summary>
    public Rect Area => ((RectTransform)transform.parent).rect;

    /// <summary>In the units of Area.</summary>
    public Rect Rect
    {
        get
        {
            Rect own = ((RectTransform)transform).rect;
            own.position += (Vector2)transform.localPosition;
            return own;
        }
        protected set
        {
            var own = (RectTransform)transform;
            own.anchorMin = own.anchorMax = own.pivot = Vector2.zero;
            own.sizeDelta = value.size;
            own.anchoredPosition = value.position - Area.position;
        }
    }

    /// <summary>The place is kept in the settings between starts.</summary>
    protected virtual bool Remembers => true;

    /// <summary>The place from the settings, or the home place.</summary>
    public virtual void Restore()
    {
        _place = Remembers && GameSettings.TryGetPlace(name, out ScreenPlace stored) ? stored : _home;
        Fit();
    }

    /// <summary>The screen or the size of the interface has changed.</summary>
    public virtual void Fit() => Rect = _place.Fit(Area, _minimumSize);

    /// <summary>Moves the thing as the player would do and remembers the place.</summary>
    public void Put(Rect rect)
    {
        _place = ScreenPlace.Of(rect, Area);
        Fit();
        if (Remembers) GameSettings.StorePlace(name, _place);
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        _dragging = eventData.button == PointerEventData.InputButton.Left && CanDrag(eventData);
        if (!_dragging) return;
        eventData.eligibleForClick = false; // an icon that was carried must not open its window
        DragStart = Rect;
        _grab = PointerPosition(eventData.pressPosition, eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (_dragging) Rect = Drag(PointerPosition(eventData.position, eventData) - _grab);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (!_dragging) return;
        _dragging = false;
        Put(Rect);
    }

    protected abstract bool CanDrag(PointerEventData eventData);

    /// <summary>The new rect after the pointer has moved this far from the press.</summary>
    protected virtual Rect Drag(Vector2 distance) => Move(distance);

    // Whole units from the corner of the area keep the pixels sharp.
    protected Rect Move(Vector2 distance)
    {
        Rect rect = DragStart;
        Vector2 corner = rect.position + distance - Area.position;
        rect.position = Area.position + new Vector2(Mathf.Round(corner.x), Mathf.Round(corner.y));
        return ScreenPlace.Clamp(rect, Area);
    }

    protected Vector2 PointerPosition(Vector2 screen, PointerEventData eventData)
    {
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)transform.parent, screen, eventData.pressEventCamera, out Vector2 position);
        return position;
    }
}
