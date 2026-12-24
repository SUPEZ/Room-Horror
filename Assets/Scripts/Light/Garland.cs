using UnityEngine;

/// <summary>Lights of the New Year tree: they switch in steps, the glow around them goes from colour to colour.</summary>
[AddComponentMenu("Room Horror/Light/Garland")]
public class Garland : MonoBehaviour
{
    [SerializeField] private SpriteRenderer _bulbs;
    [SerializeField] private Light _light;
    [SerializeField] private Color[] _colours = { Color.red, Color.yellow, Color.green, Color.blue };
    [SerializeField, Min(0.1f), Tooltip("Seconds between two colours")] private float _step = 0.8f;

    private void Update()
    {
        float time = Time.time / _step;
        int index = Mathf.FloorToInt(time);
        bool dimmed = time - index > 0.7f; // the bulbs go down for a moment before the next colour
        Color colour = _colours[index % _colours.Length];
        _light.color = Color.Lerp(_light.color, Color.Lerp(colour, Color.white, 0.25f), Time.deltaTime * 6f);
        _bulbs.color = Color.Lerp(Color.white, colour, 0.35f) * new Color(1f, 1f, 1f, dimmed ? 0.35f : 1f);
    }
}
