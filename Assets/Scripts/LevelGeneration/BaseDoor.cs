using System.Collections;
using UnityEngine;

/// <summary>
/// Sealed door in an exit of the base. When it opens, it crumbles from the seal to the edges with a bright border, a flash and a sound.
/// </summary>
[AddComponentMenu("Room Horror/Level Generation/Base Door")]
public class BaseDoor : MonoBehaviour
{
    private const float CrumbleTime = 1.5f;
    private const float Border = 0.14f;

    [SerializeField, Tooltip("The door itself, its texture is readable")] private SpriteRenderer _door;
    [SerializeField, Tooltip("Shining lines of the seal over the door, the same size")] private SpriteRenderer _seal;
    [SerializeField, Tooltip("The seal on the floor, visible when the wall is seen from the side")] private SpriteRenderer _floorSeal;
    [SerializeField] private Light _light;
    [SerializeField] private AudioSource _sound;
    [SerializeField] private Collider _blocker;
    [SerializeField, Min(0f), Tooltip("Of the flash")] private float _flash = 14f;

    private float _sealLight;

    public bool IsOpening { get; private set; }

    private void Awake() => _sealLight = _light.intensity;

    private void Update()
    {
        if (IsOpening) return;
        float breath = 0.75f + 0.25f * Mathf.Sin(Time.time * 1.7f);
        _light.intensity = _sealLight * breath;
        _seal.color = _floorSeal.color = new Color(1f, 1f, 1f, breath);
    }

    public void Open()
    {
        if (!IsOpening) StartCoroutine(Crumble());
    }

    private IEnumerator Crumble()
    {
        IsOpening = true;
        _sound.Play();
        Texture2D door = CopyPicture(_door), seal = CopyPicture(_seal);
        Color32[] doorPixels = door.GetPixels32(), sealPixels = seal.GetPixels32();
        float[] order = CrumblingOrder(door.width, door.height);

        for (float time = 0f; time < CrumbleTime; time += Time.deltaTime)
        {
            float edge = Mathf.SmoothStep(-Border, 1f, time / CrumbleTime);
            for (int i = 0; i < order.Length; i++)
            {
                bool burning = order[i] < edge + Border && order[i] >= edge;
                if (order[i] < edge) doorPixels[i].a = sealPixels[i].a = 0;
                else if (burning && doorPixels[i].a > 0) sealPixels[i] = new Color32(190, 235, 255, 255);
            }
            door.SetPixels32(doorPixels);
            door.Apply();
            seal.SetPixels32(sealPixels);
            seal.Apply();

            _light.intensity = _sealLight + _flash * Mathf.Sin(Mathf.PI * Mathf.Sqrt(time / CrumbleTime));
            _floorSeal.color = new Color(1f, 1f, 1f, 1f - time / CrumbleTime);
            yield return null;
        }

        _door.enabled = _seal.enabled = _floorSeal.enabled = _light.enabled = _blocker.enabled = false;
        Destroy(_door.sprite);
        Destroy(_seal.sprite);
        Destroy(door);
        Destroy(seal);
        while (_sound.isPlaying) yield return null;
        Destroy(gameObject);
    }

    /// <summary>When every pixel falls out, 0 is the first: from the seal in the middle, a bit at random, by blocks of two pixels.</summary>
    private static float[] CrumblingOrder(int width, int height)
    {
        var order = new float[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int blockX = x / 2, blockY = y / 2;
                float far = new Vector2((x - width * 0.5f) / width, (y - height * 0.5f) / height).magnitude / 0.71f;
                float chance = Mathf.Repeat(Mathf.Sin(blockX * 12.9898f + blockY * 78.233f) * 43758.547f, 1f);
                order[y * width + x] = Mathf.Clamp01(far * 0.72f + chance * 0.28f);
            }
        return order;
    }

    /// <summary>The door falls apart in a copy, the asset stays whole.</summary>
    private static Texture2D CopyPicture(SpriteRenderer picture)
    {
        Sprite sprite = picture.sprite;
        var copy = new Texture2D(sprite.texture.width, sprite.texture.height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        copy.SetPixels32(sprite.texture.GetPixels32());
        copy.Apply();
        var pivot = new Vector2(sprite.pivot.x / sprite.rect.width, sprite.pivot.y / sprite.rect.height);
        var maps = new SecondarySpriteTexture[sprite.GetSecondaryTextureCount()];
        sprite.GetSecondaryTextures(maps);
        picture.sprite = Sprite.Create(copy, sprite.rect, pivot, sprite.pixelsPerUnit, 0, SpriteMeshType.FullRect, Vector4.zero, false, maps);
        return copy;
    }
}
