using GameModes;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>The yellow tip beside the pointer while it rests on the dungeon master: everything that is in stock.</summary>
[DefaultExecutionOrder(100)] // after the camera has moved
[AddComponentMenu("Room Horror/UI/Resource Tip")]
public sealed class ResourceTip : MonoBehaviour
{
    private const float Delay = 0.3f;

    // The object stays active, its cells go on listening to the stock.
    [SerializeField] private CanvasGroup _group;

    private float? _since;

    private void Awake() => _group.alpha = 0f;

    private void LateUpdate()
    {
        _since = IsPointed() ? _since ?? Time.unscaledTime : (float?)null;
        _group.alpha = Time.unscaledTime - _since >= Delay ? 1f : 0f;
        if (_group.alpha > 0f) Place(Input.mousePosition);
    }

    private static bool IsPointed()
    {
        if (!CameraManager.HasInstance || CameraManager.Instance.IsCharacterModeActive) return false;
        if (EventSystem.current && EventSystem.current.IsPointerOverGameObject()) return false;
        var selection = CameraManager.Instance.GetComponent<ManipulatorMode>();
        if (selection.isActiveAndEnabled && selection.IsBoxSelecting) return false;
        return new Rect(0f, 0f, Screen.width, Screen.height).Contains(Input.mousePosition)
            && CameraManager.Instance.PointerRaycast(out RaycastHit hit) && hit.collider.GetComponentInParent<DungeonMaster>();
    }

    /// <summary>Below and to the right of the pointer, to the other side where there is no room.</summary>
    public void Place(Vector2 pointer)
    {
        var tip = (RectTransform)transform;
        var area = (RectTransform)tip.parent;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(area, pointer, GetComponentInParent<Canvas>().rootCanvas.worldCamera, out Vector2 local);
        Vector2 size = tip.rect.size; // the pivot is the upper left corner
        float x = local.x + 12f + size.x > area.rect.xMax ? local.x - 4f - size.x : local.x + 12f;
        float y = local.y - 16f - size.y < area.rect.yMin ? local.y + 4f + size.y : local.y - 16f;
        tip.localPosition = new Vector2(Mathf.Round(Mathf.Clamp(x, area.rect.xMin, area.rect.xMax - size.x)), Mathf.Round(Mathf.Clamp(y, area.rect.yMin + size.y, area.rect.yMax)));
    }
}
