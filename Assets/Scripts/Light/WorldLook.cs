using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The light of the whole world in one place: unlit places, the light of 2D sprites, post processing. It sets the scene up when
/// the game starts, so the scene needs no values of its own.
/// </summary>
[AddComponentMenu("Room Horror/Light/World Look")]
public class WorldLook : MonoBehaviour
{
    /// <summary>Rendering layer of the 2D sprites. One light shines only on them: units stay readable on a dark floor.</summary>
    public const uint SpriteLayer = 1u << 1;

    [Header("Places without lamps")]
    [SerializeField, Tooltip("Colour of floors")] private Color _fromAbove = new Color(0.17f, 0.15f, 0.24f);
    [SerializeField, Tooltip("Colour of walls")] private Color _fromSides = new Color(0.21f, 0.16f, 0.22f);
    [SerializeField] private Color _fromBelow = new Color(0.12f, 0.08f, 0.10f);
    [SerializeField, Tooltip("Behind the edge of the world")] private Color _void = new Color(0.03f, 0.025f, 0.05f);

    [Header("Light of sprites, turns with the camera")]
    [SerializeField] private Color _spriteColour = new Color(1f, 0.95f, 0.88f);
    [SerializeField, Min(0f)] private float _spriteIntensity = 0.8f;
    [SerializeField, Tooltip("Down and to the side, in degrees from the direction of the view")] private Vector2 _spriteAngle = new Vector2(42f, 28f);

    [Header("Post processing")]
    [SerializeField] private VolumeProfile _profile;

    private ColorAdjustments _adjustments;
    private float _exposure;

    private void Awake()
    {
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = _fromAbove;
        RenderSettings.ambientEquatorColor = _fromSides;
        RenderSettings.ambientGroundColor = _fromBelow;

        var volume = gameObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.sharedProfile = _profile;
        volume.profile.TryGet(out _adjustments); // the property makes a copy, the asset stays as it is
        _exposure = _adjustments.postExposure.value;
        ApplyBrightness();
        GameSettings.Changed += ApplyBrightness;
    }

    private void ApplyBrightness() => _adjustments.postExposure.Override(_exposure + GameSettings.Current.Brightness);

    private void Start()
    {
        CameraManager cameras = CameraManager.Instance;
        cameras.mainCamera.backgroundColor = _void;
        cameras.mainCamera.GetUniversalAdditionalCameraData().renderPostProcessing = true;

        var sprites = new GameObject("Sprite light").AddComponent<Light>();
        // The view light turns with the camera, its child does too.
        sprites.transform.SetParent(cameras.viewLight.transform, false);
        sprites.transform.rotation = Quaternion.Euler(_spriteAngle.x, cameras.viewLight.transform.eulerAngles.y + _spriteAngle.y, 0f);
        sprites.type = LightType.Directional;
        sprites.shadows = LightShadows.None;
        sprites.color = _spriteColour;
        sprites.intensity = _spriteIntensity;
        sprites.GetUniversalAdditionalLightData().renderingLayers = SpriteLayer;

        Instantiate(Resources.Load<LampShadows>("Lamp Shadows")).LightOfSprites = sprites;
    }

    private void OnDestroy() => GameSettings.Changed -= ApplyBrightness;
}
