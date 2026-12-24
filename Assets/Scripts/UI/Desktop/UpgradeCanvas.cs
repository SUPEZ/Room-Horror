using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Canvas of the upgrade tree: carried with the left button like a map, the wheel magnifies it around the pointer.
/// Its shaders live on their own time, so the space moves in a pause as well.
/// </summary>
[AddComponentMenu("Room Horror/UI/Upgrade Canvas")]
public sealed class UpgradeCanvas : UIBehaviour, IBeginDragHandler, IDragHandler, IScrollHandler
{
    public const float MinScale = 0.5f, MaxScale = 2f;
    private const float WheelStep = 1.15f;
    private const float FitMargin = 42f; // the glow and air around the whole tree

    private static readonly int ViewId = Shader.PropertyToID("_UpgradeView");
    private static readonly int BlockId = Shader.PropertyToID("_UpgradeBlock");

    [SerializeField, Tooltip("Moved and scaled, grows from the centre of the canvas")] private RectTransform _content;
    [SerializeField] private RawImage _space;

    private Vector2 _middle, _reach = Vector2.one; // of the tree and from it to its farthest nodes
    private Vector2 _position;
    private Vector2 _grab;
    private bool _carried;
    private bool _touched;

    /// <summary>The player sees the tree this many times bigger.</summary>
    public float Scale { get; private set; } = 1f;

    private RectTransform View => (RectTransform)transform;

    /// <param name="places">Centres of everything on the canvas, in units of the content.</param>
    public void Show(Vector2[] places)
    {
        Vector2 min = places.Aggregate(Vector2.Min), max = places.Aggregate(Vector2.Max);
        _middle = (min + max) / 2f;
        _reach = (max - min) / 2f;
        FitView();
    }

    protected override void OnRectTransformDimensionsChange() => FitView();

    private void LateUpdate()
    {
        float pixels = _space.canvas.scaleFactor;
        Shader.SetGlobalVector(ViewId, new Vector4(_position.x, _position.y, Scale, Time.unscaledTime));
        Shader.SetGlobalVector(BlockId, new Vector4(BlockOf(pixels), BlockOf(pixels * Scale)));
    }

    /// <summary>Size of one drawn pixel in units: a whole number of screen pixels, otherwise some of them would be wider than others.</summary>
    private static float BlockOf(float screenPixels) => Mathf.Max(1f, Mathf.Round(screenPixels)) / screenPixels;

    // ===== The mouse =====

    public void OnBeginDrag(PointerEventData eventData)
    {
        _carried = eventData.button == PointerEventData.InputButton.Left && _content.gameObject.activeInHierarchy;
        if (_carried) _grab = _position - PointerAt(eventData.pressPosition, eventData.pressEventCamera);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!_carried) return;
        _touched = true;
        Place(PointerAt(eventData.position, eventData.pressEventCamera) + _grab, Scale);
    }

    public void OnScroll(PointerEventData eventData)
    {
        if (eventData.scrollDelta.y == 0f || !_content.gameObject.activeInHierarchy) return;
        _touched = true;
        float scale = Mathf.Clamp(Scale * Mathf.Pow(WheelStep, Mathf.Sign(eventData.scrollDelta.y)), MinScale, MaxScale);
        Vector2 pointer = PointerAt(eventData.position, eventData.enterEventCamera);
        Vector2 position = pointer - (pointer - _position) * scale / Scale;
        // The wheel in the middle of a drag must not throw the tree back.
        if (_carried) _grab += position - _position;
        Place(position, scale);
    }

    private Vector2 PointerAt(Vector2 screen, Camera camera)
    {
        RectTransformUtility.ScreenPointToLocalPointInRectangle(View, screen, camera, out Vector2 point);
        return point;
    }

    // ===== The view =====

    // The whole tree is seen until the player chooses another view.
    private void FitView()
    {
        if (!_space) return; // the prefab is being built
        Vector2 size = View.rect.size;
        _space.uvRect = new Rect(-size / 2f, size); // the shader counts in units from the centre
        if (_touched)
        {
            Place(_position, Scale);
            return;
        }

        Vector2 fit = size / 2f / (_reach + Vector2.one * FitMargin);
        float scale = Mathf.Clamp(Mathf.Min(fit.x, fit.y), MinScale, 1f);
        // A little smaller is better when every drawn pixel then takes a whole number of screen pixels.
        float pixels = _space.canvas ? _space.canvas.scaleFactor : 1f, whole = Mathf.Floor(scale * pixels) / pixels;
        if (whole > scale * 0.8f) scale = whole;
        Place(-_middle * scale, scale);
    }

    /// <summary>The middle of the view never leaves the ellipse around the tree, so the tree cannot be lost.</summary>
    private void Place(Vector2 position, float scale)
    {
        Vector2 size = View.rect.size;
        Scale = scale;
        _position = -(_middle + Vector2.ClampMagnitude((-position / scale - _middle) / _reach, 1f) * _reach) * scale;
        _content.localScale = new Vector3(scale, scale, 1f);
        // Pictures are sharp only when they start at a whole pixel of the screen.
        float pixels = _space.canvas ? _space.canvas.scaleFactor : 1f;
        Vector2 corner = (_position + size / 2f) * pixels;
        _content.anchoredPosition = new Vector2(Mathf.Round(corner.x), Mathf.Round(corner.y)) / pixels - size / 2f;
    }
}
