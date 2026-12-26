using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// A fluorescent lamp: the tube and the light flicker together. The picture of a wall lamp is hidden while its wall is seen
/// from behind, the light stays.
/// </summary>
[AddComponentMenu("Room Horror/Light/Lamp")]
public class Lamp : MonoBehaviour
{
    private const float BrokenLevel = 0.08f;
    private const float BrokenTube = 0.15f; // alpha

    [SerializeField] private Light _light;
    [SerializeField, Tooltip("Holds the sprites, turns to the camera")] private GameObject _picture;
    [SerializeField, Tooltip("The shining part of the picture")] private SpriteRenderer _tube;
    [SerializeField, Tooltip("The forward axis points into the wall")] private bool _onWall = true;
    [SerializeField, Tooltip("Goes out for a moment now and then")] private bool _faulty;

    private float _intensity;
    private float _phase;
    private float _nextBlink;
    private int _blinksLeft;
    private bool _dark;
    private bool _isDead;

    private void Awake()
    {
        _intensity = _light.intensity;
        _phase = Random.value * 100f;
    }

    // A lamp lights up when the fog leaves it, like any old tube: with a few blinks.
    private void OnEnable() => StartBlinking(Random.Range(2, 5));

    /// <param name="isDead">Hangs there and never shines.</param>
    public void Setup(Color colour, bool faulty, bool isDead = false)
    {
        _light.color = colour;
        Color tube = Color.Lerp(Color.white, colour, 0.6f);
        if (isDead) tube.a = BrokenTube;
        _tube.color = tube;
        _faulty = faulty;
        _isDead = isDead;
        _light.enabled = !isDead; // not a zero intensity: a dead lamp takes no place among the lights and the shadows
    }

    private void LateUpdate()
    {
        if (_onWall && Camera.main != null)
            _picture.SetActive(Vector3.Dot(Camera.main.transform.forward, transform.forward) > -0.35f);
        if (_isDead) return;

        if (Time.time >= _nextBlink)
        {
            _dark = !_dark && _blinksLeft > 0;
            if (_dark) _blinksLeft--;
            _nextBlink = Time.time + (_dark || _blinksLeft > 0 ? Random.Range(0.03f, 0.14f) : _faulty ? Random.Range(1.5f, 8f) : float.MaxValue);
            if (_faulty && !_dark && _blinksLeft == 0) _blinksLeft = Random.Range(1, 6);
        }

        // The hum of a tube: the light is never quite still.
        float level = _dark ? BrokenLevel : 0.92f + 0.16f * Mathf.PerlinNoise(_phase, Time.time * 2.5f);
        _light.intensity = _intensity * level;
        Color tube = _tube.color;
        tube.a = _dark ? BrokenTube : 1f;
        _tube.color = tube;
    }

    private void StartBlinking(int count)
    {
        _dark = true;
        _blinksLeft = count;
        _nextBlink = Time.time + Random.Range(0.05f, 0.25f);
    }
}
