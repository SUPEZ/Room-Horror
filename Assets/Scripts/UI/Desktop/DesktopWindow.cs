using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// A window of the desktop. It is dragged by its title bar and resized by its frame, sticks to the sides of the screen.
/// Desktop opens, focuses and closes it.
/// </summary>
[AddComponentMenu("Room Horror/UI/Desktop Window")]
public sealed class DesktopWindow : DesktopItem, IPointerMoveHandler, IPointerExitHandler
{
    private const float SnapDistance = 14f;
    private const float EdgeWidth = 5f;
    private const float CornerSize = 14f;

    [SerializeField, Tooltip("Caption of the taskbar button")] private string _title;
    [SerializeField] private Sprite _icon;
    [SerializeField] private bool _openAtStart;
    [SerializeField] private Image _titleBar;
    [SerializeField, Tooltip("Message boxes have none")] private Button _minimise;
    [SerializeField, Tooltip("Takes the whole desktop and back. Windows without it keep their size")] private Button _maximise;
    [SerializeField] private Button _close;
    [SerializeField, Tooltip("Horizontal, vertical, falling and rising diagonal")] private Texture2D[] _resizeCursors;

    private static Texture2D s_cursor; // the cursor is one for all windows

    private Vector2Int _edges; // -1 left or bottom, 1 right or top

    public string Title => _title;
    public Sprite Icon => _icon;
    public bool OpenAtStart => _openAtStart;
    public Image TitleBar => _titleBar;
    public Button MinimiseButton => _minimise;
    public Button CloseButton => _close;
    public bool IsMaximised { get; private set; }

    private void Awake()
    {
        if (_maximise) _maximise.onClick.AddListener(ToggleMaximised);
    }

    private void OnDisable() => ShowCursor(Vector2Int.zero);

    public void ToggleMaximised()
    {
        IsMaximised = !IsMaximised;
        Fit();
    }

    // A message box always appears in the middle, only windows of the taskbar have a place of their own.
    protected override bool Remembers => _minimise;

    public override void Restore()
    {
        IsMaximised = false;
        base.Restore();
    }

    public override void Fit()
    {
        if (IsMaximised) Rect = Area;
        else base.Fit();
    }

    // ===== Moving and resizing =====

    protected override bool CanDrag(PointerEventData eventData)
    {
        if (IsMaximised) return false;
        GameObject pressed = eventData.pointerPressRaycast.gameObject;
        _edges = pressed == gameObject ? EdgesAt(PointerPosition(eventData.pressPosition, eventData)) : Vector2Int.zero;
        return _edges != Vector2Int.zero || pressed == _titleBar.gameObject;
    }

    protected override Rect Drag(Vector2 distance) => _edges == Vector2Int.zero ? Snap(Move(distance)) : Stretch(distance);

    private Rect Snap(Rect rect)
    {
        if (!GameSettings.Current.Snapping) return rect;
        Rect area = Area;
        if (rect.xMin - area.xMin < SnapDistance) rect.x = area.xMin;
        else if (area.xMax - rect.xMax < SnapDistance) rect.x = area.xMax - rect.width;
        if (rect.yMin - area.yMin < SnapDistance) rect.y = area.yMin;
        else if (area.yMax - rect.yMax < SnapDistance) rect.y = area.yMax - rect.height;
        return rect;
    }

    private Rect Stretch(Vector2 distance)
    {
        Rect rect = DragStart, area = Area;
        if (_edges.x < 0) rect.xMin = StretchEdge(rect.xMin + distance.x, area.xMin, area.xMin, rect.xMax - MinimumSize.x);
        if (_edges.x > 0) rect.xMax = StretchEdge(rect.xMax + distance.x, area.xMax, rect.xMin + MinimumSize.x, area.xMax);
        if (_edges.y < 0) rect.yMin = StretchEdge(rect.yMin + distance.y, area.yMin, area.yMin, rect.yMax - MinimumSize.y);
        if (_edges.y > 0) rect.yMax = StretchEdge(rect.yMax + distance.y, area.yMax, rect.yMin + MinimumSize.y, area.yMax);
        return rect;
    }

    /// <param name="side">Side of the screen the edge sticks to.</param>
    private static float StretchEdge(float edge, float side, float from, float to)
    {
        if (GameSettings.Current.Snapping && Mathf.Abs(edge - side) < SnapDistance) edge = side;
        return Mathf.Clamp(side + Mathf.Round(edge - side), from, to);
    }

    private Vector2Int EdgesAt(Vector2 point)
    {
        if (!_maximise) return Vector2Int.zero;
        Rect rect = Rect;
        float left = point.x - rect.xMin, right = rect.xMax - point.x, bottom = point.y - rect.yMin, top = rect.yMax - point.y;
        // Near a corner both directions are caught, a corner as thin as the frame would be hard to hit.
        bool corner = Mathf.Min(left, right) < CornerSize && Mathf.Min(bottom, top) < CornerSize;
        float reach = corner ? CornerSize : EdgeWidth;
        return new Vector2Int(left < reach ? -1 : right < reach ? 1 : 0, bottom < reach ? -1 : top < reach ? 1 : 0);
    }

    // ===== Cursor =====

    public void OnPointerMove(PointerEventData eventData)
    {
        if (IsDragging || eventData.dragging) return;
        bool onFrame = !IsMaximised && eventData.pointerCurrentRaycast.gameObject == gameObject;
        ShowCursor(onFrame ? EdgesAt(PointerPosition(eventData.position, eventData)) : Vector2Int.zero);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (!IsDragging) ShowCursor(Vector2Int.zero);
    }

    private void ShowCursor(Vector2Int edges)
    {
        if (_resizeCursors == null || _resizeCursors.Length == 0) return;
        Texture2D cursor = edges == Vector2Int.zero ? null : edges.y == 0 ? _resizeCursors[0] : edges.x == 0 ? _resizeCursors[1] : edges.x != edges.y ? _resizeCursors[2] : _resizeCursors[3];
        if (cursor == s_cursor) return;
        s_cursor = cursor;
        Cursor.SetCursor(cursor, cursor ? new Vector2(cursor.width, cursor.height) * 0.5f : Vector2.zero, CursorMode.Auto);
    }
}
