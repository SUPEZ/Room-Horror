using System;
using System.Collections.Generic;
using MoreMountains.TopDownEngine;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Shadows of 2D things and of walls from the lamps that light the frame, there are no other lights. One draw call makes two maps of the
/// floor under the view: the light of all lamps, and what of it gets past walls and things. A second one darkens the finished opaque
/// picture by the ratio of the maps at the floor point under every pixel. Without the component the light is as it was.
/// </summary>
[AddComponentMenu("Room Horror/Light/Lamp Shadows")]
public class LampShadows : MonoBehaviour
{
    /// <summary>The art of the floor has 16 pixels per metre, the maps have the same ones.</summary>
    private const float TexelsPerMetre = 16f;
    private const int SizeStep = 128; // texels: zooming must not make new textures in every frame
    private const float WallHeight = 3f;
    private const float HalfOfWall = 0.03f;
    private const float LowestLamp = 0.3f;
    private const float LongestReach = 12f; // metres from a thing to the edge of the picture at which its shadow can still be seen
    private const float LengthPerHeight = 0.8f, LongestShadow = 1.6f; // metres for every metre to the lamp
    private const float Thickness = 0.3f, ThickestHalf = 0.2f; // of the width; metres. More would fill the gaps of the silhouette
    private const float BehindFeet = 0.25f; // the place that lights the thing itself: its own shadow is kept off it
    private const float LeastFront = 0.6f; // from that place to the one in front: past the own shadow, at its edge the thing would blink
    private const float DarknessAtFeet = 0.95f;
    private const int SilhouetteSize = 128, MostSilhouettes = 256;
    private const int MostWallShadows = 8192; // a lamp that moves leaves old rows behind
    private const int SilhouettePass = 0, FloorPass = 1, PicturePass = 2;

    private static readonly ProfilerMarker Marker = new ProfilerMarker("Lamp shadows");
    private static readonly int Corner = Shader.PropertyToID("_MapCorner"), Size = Shader.PropertyToID("_MapSize"), Behind = Shader.PropertyToID("_BehindFeet"), Depth = Shader.PropertyToID("_Depth"),
        PictureCount = Shader.PropertyToID("_PictureCount"), ClosedDoors = Shader.PropertyToID("_ClosedDoors"), Silhouettes = Shader.PropertyToID("_Silhouettes"), PlainMap = Shader.PropertyToID("_PlainMap"), ShadowedMap = Shader.PropertyToID("_ShadowedMap"),
        Above = Shader.PropertyToID("_Above"), Sides = Shader.PropertyToID("_Sides"), Below = Shader.PropertyToID("_Below"), ViewLight = Shader.PropertyToID("_ViewLight"),
        ViewLightFrom = Shader.PropertyToID("_ViewLightFrom"), SpriteLight = Shader.PropertyToID("_SpriteLight"), SpriteLightFrom = Shader.PropertyToID("_SpriteLightFrom");

    [SerializeField, Range(1f, 5f), Tooltip("1 is what the lamps really give. Never darker than a place without lamps")] private float _shadowDepth = 3f;
    [SerializeField, Range(0.3f, 2f), Tooltip("How far shadows reach. 1 for a unit is about its height")] private float _shadowLength = 1f;
    [SerializeField, Tooltip("Room Horror/Lamp Shadows")] private Shader _shader;

    // The same rows in LampShadows.shader
    private struct Lamp
    {
        public Vector3 Place;
        public float Reach;
        public Vector4 Colour, Falloff, Aim;
        public int FirstWall, EndWall, FirstCast, EndCast;
    }

    private struct WallShadow
    {
        public Vector2 Left, Right, Normal;
        public float Distance, Unused;
    }

    private struct Cast
    {
        public Vector2 Away;
        public float ToLamp, Far, Wide, Side, Darkness;
        public int Thing;
    }

    private struct Thing
    {
        public Vector2 Spot;
        public float Width, Tall, Thick, Middle, Slice, Unused;
    }

    private struct Picture
    {
        public Vector4 Rect;
        public Vector2 Spot;
        public float Depth, Front;
    }

    private readonly Table<Lamp> _lamps = new Table<Lamp>("_Lamps");
    private readonly Table<WallShadow> _wallShadows = new Table<WallShadow>("_Walls");
    private readonly Table<Cast> _casts = new Table<Cast>("_Casts");
    private readonly Table<Thing> _things = new Table<Thing>("_Things");
    private readonly Table<Picture> _pictures = new Table<Picture>("_Pictures");

    private readonly Dictionary<Sprite, (Rect Shape, int Slice)> _silhouettes = new Dictionary<Sprite, (Rect, int)>(MostSilhouettes);
    private readonly Sprite[] _slices = new Sprite[MostSilhouettes];
    private int _nextSlice;
    private RenderTexture _silhouetteSheet;

    private StagedDungeonGenerationManager _generator;
    private RoundLayout _layout;
    private int _openedHidden;
    private LampShadowWalls.Wall[] _walls;
    private readonly Dictionary<Vector3, (int First, int End)> _wallsOfLamps = new Dictionary<Vector3, (int, int)>();
    private readonly Dictionary<Light, bool> _carried = new Dictionary<Light, bool>();
    private int _closedDoors;
    private Camera _view;
    private Material _material;
    private Pass _pass;
    private Vector3 _right, _up, _forward;
    private RectInt _area; // of the maps, in texels of the world

    /// <summary>The light that shines only on 2D sprites.</summary>
    public Light LightOfSprites { get; set; }

    private void Awake()
    {
        _material = new Material(_shader);
        _pass = new Pass(this);
        _silhouetteSheet = new RenderTexture(SilhouetteSize, SilhouetteSize, GraphicsFormat.R8_UNorm, GraphicsFormat.None) { name = "Silhouettes", dimension = TextureDimension.Tex2DArray, volumeDepth = MostSilhouettes };
        _material.SetTexture(Silhouettes, _silhouetteSheet);
        _wallShadows.Send(_material); // the others go in every frame, and a draw call without one of its tables is skipped
    }

    private void Start()
    {
        _view = CameraManager.Instance.mainCamera;
        _generator = FindFirstObjectByType<StagedDungeonGenerationManager>();
    }

    private void OnEnable() => RenderPipelineManager.beginCameraRendering += BeforeCamera;
    private void OnDisable() => RenderPipelineManager.beginCameraRendering -= BeforeCamera;

    private void OnDestroy()
    {
        _lamps.Dispose();
        _wallShadows.Dispose();
        _casts.Dispose();
        _things.Dispose();
        _pictures.Dispose();
        _silhouetteSheet.Release();
        Destroy(_silhouetteSheet);
        Destroy(_material);
    }

    private void BeforeCamera(ScriptableRenderContext context, Camera camera)
    {
        if (camera == _view) camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(_pass);
    }

    /// <summary>Everything the shader needs for this frame.</summary>
    private void Prepare(NativeArray<VisibleLight> lights)
    {
        using ProfilerMarker.AutoScope scope = Marker.Auto();
        bool newWalls = _generator.MainRoomIsReady && (_walls == null || _layout != _generator.Layout || _layout != null && _openedHidden != _layout.OpenedHidden);
        if (newWalls)
        {
            _layout = _generator.Layout;
            _openedHidden = _layout?.OpenedHidden ?? 0;
            _walls = LampShadowWalls.Build(_generator);
            _carried.Clear();
        }
        if (newWalls || _closedDoors != _generator.ClosedDoors.Count) FindClosedDoors(); // one opens later than its round is built
        if (newWalls || _wallShadows.Count > MostWallShadows)
        {
            _wallShadows.Count = 0;
            _wallsOfLamps.Clear();
        }
        int knownWalls = _wallShadows.Count;

        _lamps.Count = _casts.Count = _things.Count = _pictures.Count = 0;
        Transform view = _view.transform;
        _right = view.right;
        _up = view.up;
        _forward = view.forward;
        PlaceMaps(view.position);
        AddThings();
        AddLamps(lights);
        if (_wallShadows.Count != knownWalls) _wallShadows.Send(_material);
        Send();
    }

    /// <summary>The floor outside of them, the faces of their doorways are lit from there.</summary>
    private void FindClosedDoors()
    {
        var fronts = new Vector4[4]; // the base has four exits
        int count = 0;
        foreach (BaseDoor door in _generator.ClosedDoors)
        {
            Vector3 middle = door.transform.position + door.transform.forward * 0.85f;
            Vector3 half = door.transform.right * 1.5f + door.transform.forward * 0.5f;
            half = new Vector3(Mathf.Abs(half.x), 0f, Mathf.Abs(half.z));
            fronts[count++] = new Vector4(middle.x - half.x, middle.z - half.z, middle.x + half.x, middle.z + half.z);
        }
        _closedDoors = count;
        _material.SetVectorArray(ClosedDoors, fronts);
    }

    /// <summary>The maps cover the floor and the walls on the screen. Their texels stay on the same places of the world.</summary>
    private void PlaceMaps(Vector3 centre)
    {
        Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
        Vector3 high = _up * _view.orthographicSize, wide = _right * (_view.orthographicSize * _view.aspect);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = centre + ((i & 1) == 0 ? high : -high) + ((i & 2) == 0 ? wide : -wide);
            corner += _forward * ((((i & 4) == 0 ? 0f : WallHeight) - corner.y) / _forward.y);
            min = Vector2.Min(min, new Vector2(corner.x, corner.z));
            max = Vector2.Max(max, new Vector2(corner.x, corner.z));
        }
        Vector2 size = (max - min) * TexelsPerMetre + Vector2.one;
        _area = new RectInt(Vector2Int.FloorToInt(min * TexelsPerMetre), Vector2Int.CeilToInt(size / SizeStep) * SizeStep);
    }

    // ===== Things =====

    private void AddThings()
    {
        Vector2 min = (Vector2)_area.min / TexelsPerMetre - Vector2.one * LongestReach, max = (Vector2)_area.max / TexelsPerMetre + Vector2.one * LongestReach;
        for (int i = LampShadowCaster.All.Count - 1; i >= 0; i--) // backwards: a thing that lies leaves the list
        {
            LampShadowCaster caster = LampShadowCaster.All[i];
            Vector3 place = caster.Place.position;
            if (place.x < min.x || place.z < min.y || place.x > max.x || place.z > max.y) continue;
            SpriteRenderer main = caster.Main;
            Sprite sprite = main != null && main.enabled && caster.enabled ? main.sprite : null;
            if (sprite == null) continue;

            (Rect shape, int slice) = SilhouetteOf(sprite);
            Matrix4x4 pose = main.transform.localToWorldMatrix;
            float wide = pose.GetColumn(0).magnitude, width = shape.width * wide;
            bool facesView = Vector3.Dot(((Vector3)pose.GetColumn(2)).normalized, _forward) > 0.99f;
            float high = pose.GetColumn(1).magnitude / (facesView ? CameraManager.Squash : 1f);
            bool mirrored = main.flipX != Vector3.Dot(pose.GetColumn(0), _right) < 0f;
            _things.Add(new Thing
            {
                Spot = new Vector2(place.x, place.z),
                Width = mirrored ? -width : width,
                Tall = Mathf.Min(shape.height * high * LengthPerHeight * _shadowLength, LongestShadow),
                Thick = Mathf.Min(width * 0.5f * Thickness, ThickestHalf),
                Middle = shape.center.x * (mirrored ? -wide : wide),
                Slice = slice
            });
            // Sprites that do not face the camera are lit as a part of the floor.
            if (facesView) AddPicture(caster.Pictures, place, pose.GetColumn(3));
        }
    }

    /// <summary>The rectangle of a thing in the space of the camera and the floor point that lights all of it.</summary>
    private void AddPicture(SpriteRenderer[] pictures, Vector3 place, Vector3 main)
    {
        Matrix4x4 toView = _view.worldToCameraMatrix;
        Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
        foreach (SpriteRenderer picture in pictures)
        {
            Sprite sprite = picture != null && picture.enabled && picture.gameObject.activeInHierarchy ? picture.sprite : null;
            if (sprite == null) continue;
            Bounds bounds = sprite.bounds;
            Matrix4x4 pose = picture.transform.localToWorldMatrix;
            Vector2 centre = toView.MultiplyPoint3x4(pose.MultiplyPoint3x4(bounds.center)), half = new Vector2(bounds.extents.x * pose.GetColumn(0).magnitude, bounds.extents.y * pose.GetColumn(1).magnitude);
            min = Vector2.Min(min, centre - half);
            max = Vector2.Max(max, centre + half);
        }
        float high = _view.orthographicSize, wide = high * _view.aspect;
        if (min.x > wide || max.x < -wide || min.y > high || max.y < -high) return;
        _pictures.Add(new Picture
        {
            Rect = new Vector4(min.x, min.y, max.x, max.y),
            Spot = new Vector2(place.x, place.z) + BehindThings,
            Depth = toView.MultiplyPoint3x4(main).z,
            Front = Mathf.Max((max.x - min.x) * 0.35f, LeastFront)
        });
    }

    private Vector2 BehindThings => new Vector2(-_right.z, _right.x) * BehindFeet;

    /// <summary>Sprites lie in different sheets. The shape of each is copied into one texture when it turns up, so later frames cost nothing.</summary>
    private (Rect Shape, int Slice) SilhouetteOf(Sprite sprite)
    {
        if (!_silhouetteSheet.IsCreated()) // the first time, or the graphics card has lost it
        {
            _silhouetteSheet.Create();
            _silhouettes.Clear();
        }
        if (_silhouettes.TryGetValue(sprite, out (Rect, int) known)) return known;

        int slice = _nextSlice;
        _nextSlice = (_nextSlice + 1) % MostSilhouettes;
        if (!ReferenceEquals(_slices[slice], null)) _silhouettes.Remove(_slices[slice]);
        _slices[slice] = sprite;

        Rect shape = LampShadowCaster.DrawnPart(sprite, out Rect sheet);
        CommandBuffer commands = CommandBufferPool.Get("Silhouette");
        CoreUtils.SetRenderTarget(commands, _silhouetteSheet, ClearFlag.None, 0, CubemapFace.Unknown, slice);
        Blitter.BlitTexture(commands, sprite.texture, new Vector4(sheet.width, sheet.height, sheet.x, sheet.y), _material, SilhouettePass);
        Graphics.ExecuteCommandBuffer(commands);
        CommandBufferPool.Release(commands);
        return _silhouettes[sprite] = (shape, slice);
    }

    // ===== Lamps =====

    private void AddLamps(NativeArray<VisibleLight> lights)
    {
        Vector2 min = (Vector2)_area.min / TexelsPerMetre, max = (Vector2)_area.max / TexelsPerMetre;
        foreach (VisibleLight light in lights)
        {
            if (light.lightType != LightType.Point && light.lightType != LightType.Spot || light.finalColor.maxColorComponent <= 0f) continue;
            Vector3 place = light.localToWorldMatrix.GetColumn(3);
            place.y = Mathf.Max(place.y, LowestLamp);
            float reach = Mathf.Sqrt(Mathf.Max(light.range * light.range - place.y * place.y, 0f));
            float? inner = null;
            if (light.lightType == LightType.Spot)
            {
                inner = light.light.innerSpotAngle;
                float widest = Vector3.Angle(light.localToWorldMatrix.GetColumn(2), Vector3.down) + light.spotAngle * 0.5f;
                if (widest < 89f) reach = Mathf.Min(reach, place.y * Mathf.Tan(widest * Mathf.Deg2Rad));
            }
            if (place.x + reach < min.x || place.z + reach < min.y || place.x - reach > max.x || place.z - reach > max.y) continue;

            UniversalRenderPipeline.GetLightAttenuationAndSpotDirection(light.lightType, light.range, light.localToWorldMatrix, light.spotAngle, inner, out Vector4 falloff, out Vector4 aim);
            var lamp = new Lamp { Place = place, Reach = reach, Colour = light.finalColor, Falloff = falloff, Aim = aim, FirstCast = _casts.Count };
            if (!IsCarried(light.light))
            {
                (lamp.FirstWall, lamp.EndWall) = WallsOf(new Vector2(place.x, place.z), reach);
                AddCasts(new Vector2(place.x, place.z), reach);
            }
            lamp.EndCast = _casts.Count;
            _lamps.Add(lamp);
        }
    }

    /// <summary>The glow a character carries gives no shadows: they would run around it.</summary>
    private bool IsCarried(Light lamp)
    {
        if (!_carried.TryGetValue(lamp, out bool carried)) _carried[lamp] = carried = lamp.GetComponentInParent<Character>() != null;
        return carried;
    }

    /// <summary>Lamps and walls stand still, so the walls of a lamp are looked for once.</summary>
    private (int First, int End) WallsOf(Vector2 lamp, float reach)
    {
        var key = new Vector3(lamp.x, reach, lamp.y);
        if (_wallsOfLamps.TryGetValue(key, out (int, int) known)) return known;
        int first = _wallShadows.Count;
        if (_walls != null) AddWalls(lamp, reach);
        return _wallsOfLamps[key] = (first, _wallShadows.Count);
    }

    /// <summary>The shadow of a wall is the wedge between two rays from the lamp, beyond the line of the wall.</summary>
    private void AddWalls(Vector2 lamp, float reach)
    {
        foreach (LampShadowWalls.Wall wall in _walls)
        {
            Vector2 a = wall.From - lamp, b = wall.To - lamp;
            var nearest = new Vector2(Mathf.Clamp(0f, a.x, b.x), Mathf.Clamp(0f, a.y, b.y));
            if (nearest.sqrMagnitude >= reach * reach) continue;
            Vector2 normal = a.x == b.x ? new Vector2(a.x < 0f ? -1f : 1f, 0f) : new Vector2(0f, a.y < 0f ? -1f : 1f);
            float distance = Vector2.Dot(normal, a) - HalfOfWall, turn = Mathf.Sign(a.x * b.y - a.y * b.x);
            if (distance < 0.01f) continue; // the lamp hangs in the wall itself
            _wallShadows.Add(new WallShadow
            {
                Left = new Vector2(-a.y, a.x) * (turn / a.magnitude),
                Right = new Vector2(b.y, -b.x) * (turn / b.magnitude),
                Normal = normal,
                Distance = distance
            });
        }
    }

    private void AddCasts(Vector2 lamp, float reach)
    {
        for (int i = 0; i < _things.Count; i++)
        {
            ref Thing thing = ref _things.Rows[i];
            Vector2 away = thing.Spot - lamp;
            float toLamp = away.magnitude, width = Mathf.Abs(thing.Width), beside = Mathf.Max(0.9f, width * 0.6f);
            if (toLamp >= reach || toLamp <= beside - 0.5f) continue; // a lamp over the thing itself gives no shadow
            away /= toLamp;
            // Left and right as on the screen, for a lamp at the side the head of the shadow is to the lamp's far side anyway.
            float side = -away.y * (_right.x - _right.z * 0.1f) + away.x * (_right.z + _right.x * 0.1f);
            _casts.Add(new Cast
            {
                Away = away,
                ToLamp = toLamp,
                Far = thing.Tall * toLamp + thing.Thick,
                Wide = width * 0.5f + Mathf.Abs(thing.Middle) + 0.05f,
                Side = side < 0f ? -1f : 1f,
                Darkness = DarknessAtFeet * Mathf.SmoothStep(1f, 0f, (beside - toLamp) * 2f),
                Thing = i
            });
        }
    }

    private void Send()
    {
        _lamps.Send(_material);
        _casts.Send(_material);
        _things.Send(_material);
        _pictures.Send(_material);
        _material.SetVector(Corner, (Vector2)_area.min);
        _material.SetVector(Size, (Vector2)_area.size);
        _material.SetVector(Behind, BehindThings);
        _material.SetFloat(Depth, _shadowDepth);
        _material.SetInteger(PictureCount, _pictures.Count);

        _material.SetVector(Above, RenderSettings.ambientSkyColor.linear);
        _material.SetVector(Sides, RenderSettings.ambientEquatorColor.linear);
        _material.SetVector(Below, RenderSettings.ambientGroundColor.linear);
        Light view = CameraManager.Instance.viewLight;
        _material.SetVector(ViewLight, view.color.linear * view.intensity);
        _material.SetVector(ViewLightFrom, -view.transform.forward);
        _material.SetVector(SpriteLight, LightOfSprites.color.linear * LightOfSprites.intensity);
        _material.SetVector(SpriteLightFrom, -LightOfSprites.transform.forward);
    }

    /// <summary>Rows for the shader.</summary>
    private sealed class Table<T> where T : struct
    {
        public T[] Rows = new T[64];
        public int Count;

        private readonly int _name;
        private GraphicsBuffer _buffer;

        public Table(string name) => _name = Shader.PropertyToID(name);

        public void Add(in T row)
        {
            if (Count == Rows.Length) Array.Resize(ref Rows, Count * 2);
            Rows[Count++] = row;
        }

        public void Send(Material material)
        {
            if (_buffer == null || _buffer.count < Rows.Length)
            {
                Dispose();
                _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Rows.Length, UnsafeUtility.SizeOf<T>());
                material.SetBuffer(_name, _buffer);
            }
            _buffer.SetData(Rows, 0, 0, Count);
        }

        public void Dispose() => _buffer?.Dispose();
    }

    private sealed class Pass : ScriptableRenderPass
    {
        private sealed class Data
        {
            public Material Material;
            public int Lamps;
        }

        private readonly LampShadows _owner;

        public Pass(LampShadows owner)
        {
            _owner = owner;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents; // the fog, the glow and the spots under things come after it
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            _owner.Prepare(frame.Get<UniversalLightData>().visibleLights);
            if (_owner._lamps.Count == 0) return;

            var map = new TextureDesc(_owner._area.width, _owner._area.height) { name = "Light on the floor", format = GraphicsFormat.B10G11R11_UFloatPack32, clearBuffer = true, clearColor = Color.clear };
            TextureHandle plain = graph.CreateTexture(map), shadowed = graph.CreateTexture(map);
            using (var builder = graph.AddRasterRenderPass("Lamp shadows: floor", out Data data))
            {
                data.Material = _owner._material;
                data.Lamps = _owner._lamps.Count;
                builder.SetRenderAttachment(plain, 0);
                builder.SetRenderAttachment(shadowed, 1);
                builder.SetGlobalTextureAfterPass(plain, PlainMap);
                builder.SetGlobalTextureAfterPass(shadowed, ShadowedMap);
                builder.SetRenderFunc(static (Data pass, RasterGraphContext context) => context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, FloorPass, MeshTopology.Quads, 4, pass.Lamps));
            }

            var resources = frame.Get<UniversalResourceData>();
            using (var builder = graph.AddRasterRenderPass("Lamp shadows: picture", out Data data))
            {
                data.Material = _owner._material;
                builder.UseTexture(plain);
                builder.UseTexture(shadowed);
                builder.UseTexture(resources.cameraDepthTexture);
                builder.UseTexture(resources.cameraNormalsTexture);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderFunc(static (Data pass, RasterGraphContext context) => Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), pass.Material, PicturePass));
            }
        }
    }
}
