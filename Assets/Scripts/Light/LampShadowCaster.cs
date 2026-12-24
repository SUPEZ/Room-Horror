using System.Collections.Generic;
using UnityEngine;

/// <summary>A standing 2D thing for <see cref="LampShadows"/>. <see cref="RotateTowardsCamera"/> adds it to everything that turns to the camera.</summary>
[AddComponentMenu("Room Horror/Light/Lamp Shadow Caster")]
public class LampShadowCaster : MonoBehaviour
{
    private const float FootHeight = 0.6f; // what hangs higher does not stand on the floor

    /// <summary>Everything that stands in the world now.</summary>
    public static readonly List<LampShadowCaster> All = new List<LampShadowCaster>();

    private SpriteRenderer _main;

    public SpriteRenderer[] Pictures { get; private set; }
    public Transform Place { get; private set; }

    /// <summary>The largest picture, the shadow repeats it. Null while nothing is shown.</summary>
    public SpriteRenderer Main
    {
        get
        {
            if (_main == null) FindMain();
            return _main;
        }
    }

    private void Awake() => Place = transform.parent != null ? transform.parent : transform;
    private void OnEnable() => All.Add(this);
    private void OnDisable() => All.Remove(this);

    // Not in Awake: the owner sets the pictures, the size and the turn later.
    private void FindMain()
    {
        Pictures ??= GetComponentsInChildren<SpriteRenderer>(true);
        float largest = 0f;
        foreach (SpriteRenderer picture in Pictures)
        {
            if (picture == null || picture.sprite == null) continue;
            Vector3 size = picture.bounds.size;
            if (size.x + size.y + size.z <= largest) continue;
            largest = size.x + size.y + size.z;
            _main = picture;
        }
        if (_main == null) return;

        Transform main = _main.transform;
        bool stands = Mathf.Abs(main.up.y) > 0.3f && main.TransformPoint(new Vector3(0f, DrawnPart(_main.sprite, out _).yMin, 0f)).y < FootHeight;
        if (!stands) enabled = false; // lies on the floor or hangs on a wall
    }

    /// <summary>The drawn part of a sprite without empty margins: in its own metres and in its sheet.</summary>
    public static Rect DrawnPart(Sprite sprite, out Rect sheet)
    {
        // Not GetVertexAttribute, which needs no memory: now and then its data is already freed, and that breaks the whole frame.
        sheet = Around(sprite.uv);
        return Around(sprite.vertices);
    }

    private static Rect Around(Vector2[] points)
    {
        Vector2 min = points[0], max = points[0];
        foreach (Vector2 point in points)
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }
}
