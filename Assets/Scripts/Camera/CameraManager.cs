using System;
using UnityEngine;
using MoreMountains.TopDownEngine;
using MoreMountains.Tools;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using GameModes;

/// <summary>
/// Camera Manager - one camera rig for both modes, so distance, zoom and view side stay the same when they switch:
/// 1. Free Camera - camera follows invisible target object controlled by WASD/Mouse + State Machine for game modes
/// 2. Character Mode - the same target follows the character controlled by TopDown Engine
/// Switch modes with F4, turn the view between its four sides with Q and E
///
/// The world is a canvas of drawn pixels: it is rendered small, one pixel of the picture for one pixel of a drawing, and the render pipeline
/// enlarges it by a whole number without smoothing. Zooming changes that number. The interface stays sharp, it is drawn over the finished picture.
/// </summary>
[DefaultExecutionOrder(-150)] // before InputManager: it must not read a press that belongs to a window
public class CameraManager : MMSingleton<CameraManager>
{
    /// <summary>All drawings have so many pixels per metre: floor, walls and sprites.</summary>
    public const int PixelsPerMetre = 32;
    /// <summary>Angle between the camera direction and the ground, the only one that shortens the floor as much as the walls.</summary>
    public const float Pitch = 45f;
    /// <summary>How much it shortens both. The picture is stretched back by it, so what faces the camera has to be so much lower.</summary>
    public const float Squash = 0.70710678f;

    private const int WallLayer = 7;
    private const float PointerRayDistance = 1000f;
    private const int MostScale = 10; // the render pipeline makes a picture smaller by no more than that
    private const float ZoomStepTime = 0.08f; // while the camera shows a place

    [Header("Camera Mode Settings")] [Tooltip("Camera mode to start with")]
    public CameraMode startMode = CameraMode.FreeCamera;

    [Header("View")]
    [Tooltip("Distance to the ground in the middle of the screen. The projection is orthographic, so it does not change the scale, " +
             "but it must exceed half of the farthest view: otherwise the bottom of the screen gets behind the camera")]
    public float distance = 30f;

    [Tooltip("Degrees per second while the view turns to another side")]
    public float turnSpeed = 360f;

    [Tooltip("Ground point in the middle of the screen when the game starts")]
    public Vector3 startFocus = new Vector3(0f, 0f, -4.5f);

    [Tooltip("Light without shadows that turns with the camera: 2D sprites are lit the same from all four sides")]
    public Light viewLight;

    [Header("Free Camera Settings")] [Tooltip("Movement speed for invisible target (units per second) at the first zoom, it grows with the visible area")]
    public float targetMoveSpeed = 10f;

    [Tooltip("Mouse button for dragging (0=Left, 1=Right, 2=Middle)")]
    public int dragMouseButton = 2;

    [Header("Free Camera Smoothing")]
    [Tooltip("Smooth camera movement while following the invisible free-camera target")]
    public bool smoothFreeCameraMovement = true;

    [Tooltip("Lower values follow faster, higher values feel smoother")]
    [Range(0.01f, 1f)]
    public float freeCameraSmoothTime = 0.12f;

    [Header("Zoom Settings")] [Tooltip("Enable zoom with mouse wheel")]
    public bool enableMouseWheelZoom = true;

    [SerializeField, Min(1f), Tooltip("Metres of the floor from the bottom of the screen to its top. A drawn pixel takes a whole number of pixels " +
             "of the screen, so the view gets as near to it as it can")]
    private float _nearest = 5.6f, _first = 11.25f, _farthest = 33.75f;

    [Header("References")] [Tooltip("Main camera (auto-detected if null)")]
    public Camera mainCamera;

    [Header("State Machine")] [Tooltip("Free Camera State Machine (auto-created if null)")]
    public FreeCameraStateMachine stateMachine;

    // Current state
    public CameraMode CurrentMode { get; private set; }
    public bool IsFreeCameraActive => CurrentMode == CameraMode.FreeCamera;
    public bool IsCharacterModeActive => CurrentMode == CameraMode.CharacterFollow;

    /// <summary>Side the camera looks to: 0 north (+Z), 1 east (+X), 2 south, 3 west.</summary>
    public int ViewSide { get; private set; }

    /// <summary>Pixels of the screen in the side of a drawn pixel. A bigger window shows the same place larger.</summary>
    public int Scale => ScaleOf(_seen);

    /// <summary>Metres of the floor from the bottom of the screen to its top.</summary>
    public float Seen => (float)mainCamera.pixelHeight / (Scale * PixelsPerMetre);

    /// <summary>Ground point in the middle of the screen, the minimap follows it too.</summary>
    public Transform Target => _invisibleTarget != null ? _invisibleTarget.transform : null;

    // Internal components
    private GameObject _invisibleTarget;
    private Bounds _bounds;
    private bool _hasBounds;
    private Vector3 _lastMousePosition;
    private bool _isDragging;
    private bool _pressedOverUi; // a mouse button went down over a window and is still held
    private Vector3 _focus;
    private Vector3 _focusVelocity;
    private Vector3 _pixels; // whole ones from the place they are counted from to the middle of the screen
    private float _yaw;
    private Transform _followedCharacter;
    private Vector3? _shown; // the camera glides there until the player takes it
    private float _seen;
    private int _shownScale; // the same for the zoom, 0 for none
    private float _nextZoomTime;
    private float _wheel; // the part of a step it has turned
    private float _wholeScale;

    // Game mode components
    private ManipulatorMode _manipulatorMode;
    private BuilderMode _builderMode;
    private BulldozerMode _bulldozerMode;

    // Enums
    public enum CameraMode
    {
        FreeCamera,
        CharacterFollow
    }

    protected override void Awake()
    {
        base.Awake();
        _seen = _first;
        InitializeCamera();
        CreateInvisibleTarget();
        InitializeStateMachine();
        InitializeGameModes();
    }

    private void OnEnable()
    {
        _wholeScale = UniversalRenderPipeline.asset.renderScale;
        RenderPipelineManager.beginCameraRendering += MakeSmall;
        RenderPipelineManager.endCameraRendering += MakeWhole;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= MakeSmall;
        RenderPipelineManager.endCameraRendering -= MakeWhole;
        UniversalRenderPipeline.asset.renderScale = _wholeScale; // it is an asset, the editor would keep the change
    }

    /// <summary>Only the picture of the world, the minimap has its own size.</summary>
    private void MakeSmall(ScriptableRenderContext context, Camera view)
    {
        if (view == mainCamera) UniversalRenderPipeline.asset.renderScale = 1f / Scale;
    }

    private void MakeWhole(ScriptableRenderContext context, Camera view)
    {
        if (view == mainCamera) UniversalRenderPipeline.asset.renderScale = _wholeScale;
    }

    private void Start()
    {
        // Movement keys follow the screen from every view side.
        if (InputManager.HasInstance)
        {
            InputManager.Instance.SetCamera(mainCamera, true);
            InputManager.Instance.RotateInputBasedOnCameraDirection = true;
        }

        // Free camera must become active immediately. Waiting for a player here
        // leaves the state machine disabled and lets the TDE camera keep following
        // its previous/default target during the first frames (or forever in a
        // scene without a spawned player).
        if (startMode == CameraMode.FreeCamera)
        {
            SetMode(CameraMode.FreeCamera);
        }

        // Reapply the selected mode after the player is spawned. In free-camera
        // mode this also turns the newly spawned character into AI and cancels
        // any follow event raised by the spawning pipeline.
        StartCoroutine(InitializeAfterPlayerSpawn());
    }

    /// <summary>
    /// Wait for player to spawn before setting camera mode
    /// </summary>
    private System.Collections.IEnumerator InitializeAfterPlayerSpawn()
    {
        // Wait for LevelManager to be ready and player to spawn
        while (!LevelManager.HasInstance ||
               LevelManager.Instance.Players == null ||
               LevelManager.Instance.Players.Count == 0)
        {
            yield return null; // Wait one frame
        }

        // Wait one more frame to ensure player is fully initialized
        yield return null;

        // Now set the camera mode
        SetMode(startMode);

        Debug.Log("[CameraManager] Initialized after player spawn. Mode: " + startMode);
    }

    private void Update()
    {
        TrackPress();
        SetUnitInput(!IsTyping && !MessageBox.IsAnyOpen && !_pressedOverUi);
        if (!IsTyping)
        {
            HandleModeSwitch();
            HandleViewInput();
        }
        HandleZoomInput();
        if (_shownScale > 0) GlideToShownScale();

        if (CurrentMode == CameraMode.FreeCamera)
        {
            HandleFreeCameraInput();
        }
    }

    /// <summary>
    /// Initialize camera reference
    /// </summary>
    private void InitializeCamera()
    {
        if (mainCamera == null)
        {
            mainCamera = Camera.main;
            if (mainCamera == null)
            {
                Debug.LogError("[CameraManager] Main camera not found!");
            }
        }
    }

    /// <summary>
    /// Create invisible target object for free camera mode
    /// </summary>
    private void CreateInvisibleTarget()
    {
        _invisibleTarget = new GameObject("CameraTarget_Invisible");
        _invisibleTarget.transform.position = _focus = startFocus;

        // Make it invisible but keep in hierarchy for debugging
        var meshRenderer = _invisibleTarget.AddComponent<MeshRenderer>();
        meshRenderer.enabled = false;

        Debug.Log("[CameraManager] Invisible camera target created at: " + _invisibleTarget.transform.position);
    }

    /// <summary>The player types in a window, keys belong to the text.</summary>
    public static bool IsTyping =>
        EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null
        && EventSystem.current.currentSelectedGameObject.TryGetComponent(out TMPro.TMP_InputField field) && field.isFocused;

    /// <summary>A press belongs to the place where it began: to a window or to the level.</summary>
    private void TrackPress()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame || mouse.middleButton.wasPressedThisFrame)
            _pressedOverUi |= IsPointerOverUi();
        else if (!mouse.leftButton.isPressed && !mouse.rightButton.isPressed && !mouse.middleButton.isPressed)
            _pressedOverUi = false;
    }

    /// <summary>TopDown Engine knows nothing about the windows: without this the controlled unit walks and hits while the player types and clicks.</summary>
    private static void SetUnitInput(bool active)
    {
        if (!InputManager.HasInstance || InputManager.Instance.InputDetectionActive == active) return;

        InputManager input = InputManager.Instance;
        input.InputDetectionActive = active;
        if (active) return;
        // It keeps the last values: the unit would go on walking and hitting.
        input.SetMovement(Vector2.zero);
        input.SetSecondaryMovement(Vector2.zero);
        input.ForceAllButtonStatesTo(MMInput.ButtonStates.ButtonUp);
    }

    /// <summary>
    /// Limits the ground point the free camera can look at
    /// </summary>
    public void SetBounds(Bounds bounds)
    {
        _bounds = bounds;
        _hasBounds = true;
    }

    /// <summary>
    /// Initialize State Machine for Free Camera mode
    /// </summary>
    private void InitializeStateMachine()
    {
        if (stateMachine == null)
        {
            stateMachine = gameObject.AddComponent<FreeCameraStateMachine>();
        }

        // Subscribe to state changes
        stateMachine.OnStateChanged += OnFreeCameraStateChanged;

        // Disable initially
        stateMachine.Disable();

        Debug.Log("[CameraManager] State Machine initialized");
    }

    /// <summary>
    /// Initialize Game Mode components
    /// </summary>
    private void InitializeGameModes()
    {
        // Add game mode components
        _manipulatorMode = gameObject.GetComponent<ManipulatorMode>();
        if (_manipulatorMode == null)
        {
            _manipulatorMode = gameObject.AddComponent<ManipulatorMode>();
        }

        _manipulatorMode.enabled = false;

        _builderMode = gameObject.GetComponent<BuilderMode>();
        if (_builderMode == null)
        {
            _builderMode = gameObject.AddComponent<BuilderMode>();
        }

        _builderMode.enabled = false;

        _bulldozerMode = gameObject.GetComponent<BulldozerMode>();
        if (_bulldozerMode == null)
        {
            _bulldozerMode = gameObject.AddComponent<BulldozerMode>();
        }

        _bulldozerMode.enabled = false;

        Debug.Log("[CameraManager] Game Modes initialized");
    }

    /// <summary>
    /// Handle free camera state changes
    /// </summary>
    private void OnFreeCameraStateChanged(FreeCameraStateMachine.FreeCameraState previousState,
        FreeCameraStateMachine.FreeCameraState newState)
    {
        // Disable all game modes first
        if (_manipulatorMode != null) _manipulatorMode.enabled = false;
        if (_builderMode != null) _builderMode.enabled = false;
        if (_bulldozerMode != null) _bulldozerMode.enabled = false;

        // Enable the appropriate game mode
        switch (newState)
        {
            case FreeCameraStateMachine.FreeCameraState.Manipulator:
                if (_manipulatorMode != null) _manipulatorMode.enabled = true;
                break;
            case FreeCameraStateMachine.FreeCameraState.Builder:
                if (_builderMode != null) _builderMode.enabled = true;
                break;
            case FreeCameraStateMachine.FreeCameraState.Bulldozer:
                if (_bulldozerMode != null) _bulldozerMode.enabled = true;
                break;
            case FreeCameraStateMachine.FreeCameraState.None:
                // All modes disabled
                break;
        }

        Debug.Log($"[CameraManager] Game Mode changed to: {newState}");
    }

    /// <summary>
    /// Handle F4 mode switching
    /// </summary>
    private void HandleModeSwitch()
    {
        if (Keyboard.current == null) return;

        if (Keyboard.current.f4Key.wasPressedThisFrame)
        {
            ToggleMode();
        }
    }

    /// <summary>
    /// Handle turning the view: E looks to the right, Q to the left
    /// </summary>
    private void HandleViewInput()
    {
        if (Keyboard.current == null) return;

        if (Keyboard.current.eKey.wasPressedThisFrame) TurnView(1);
        if (Keyboard.current.qKey.wasPressedThisFrame) TurnView(-1);
    }

    /// <summary>
    /// Handle input for free camera mode (WASD and mouse drag)
    /// </summary>
    private void HandleFreeCameraInput()
    {
        if (_invisibleTarget == null) return;

        // WASD movement
        Vector2 input = Vector2.zero;

        if (Keyboard.current != null && !IsTyping)
        {
            if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed)
                input.y += 1f;
            if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed)
                input.y -= 1f;
            if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed)
                input.x -= 1f;
            if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed)
                input.x += 1f;
        }

        if (input.sqrMagnitude > 0f)
        {
            _shown = null;
            input.Normalize();
            float speed = targetMoveSpeed * GameSettings.Current.CameraSpeed * Seen / _first;
            MoveTarget(new Vector3(input.x, 0f, input.y) * (speed * Time.unscaledDeltaTime));
        }

        // Mouse drag
        HandleMouseDrag();
        if (_isDragging) _shown = null;
        if (_shown.HasValue) GlideToShown(_shown.Value);

        // Apply bounds
        if (_hasBounds)
        {
            Vector3 pos = _invisibleTarget.transform.position;
            pos.x = Mathf.Clamp(pos.x, _bounds.min.x, _bounds.max.x);
            pos.z = Mathf.Clamp(pos.z, _bounds.min.z, _bounds.max.z);
            _invisibleTarget.transform.position = pos;
        }
    }

    private void GlideToShown(Vector3 place)
    {
        Vector3 position = _invisibleTarget.transform.position;
        float speed = Mathf.Max(12f, Vector3.Distance(position, place) * 2.5f);
        _invisibleTarget.transform.position = Vector3.MoveTowards(position, place, speed * Time.unscaledDeltaTime);
        if (_invisibleTarget.transform.position == place) _shown = null;
    }

    private void GlideToShownScale()
    {
        if (Time.unscaledTime < _nextZoomTime) return;
        _nextZoomTime = Time.unscaledTime + ZoomStepTime;
        SetScale(Scale + Math.Sign(_shownScale - Scale));
        if (Scale == _shownScale) _shownScale = 0;
    }

    /// <summary>
    /// Handle mouse drag for invisible target
    /// </summary>
    private void HandleMouseDrag()
    {
        if (Mouse.current == null) return;

        bool dragButtonPressed = false;

        if (dragMouseButton == 0)
            dragButtonPressed = Mouse.current.leftButton.isPressed;
        else if (dragMouseButton == 1)
            dragButtonPressed = Mouse.current.rightButton.isPressed;
        else if (dragMouseButton == 2)
            dragButtonPressed = Mouse.current.middleButton.isPressed;

        if (dragButtonPressed)
        {
            Vector3 currentMousePosition = Mouse.current.position.ReadValue();

            if (!_isDragging)
            {
                if (_pressedOverUi) return;
                _isDragging = true;
                _lastMousePosition = currentMousePosition;
            }
            else
            {
                Vector3 delta = currentMousePosition - _lastMousePosition;
                // The grabbed ground point stays under the cursor.
                MoveTarget(new Vector3(-delta.x, 0f, -delta.y) / (Scale * PixelsPerMetre));
                _lastMousePosition = currentMousePosition;
            }
        }
        else
        {
            _isDragging = false;
        }
    }

    /// <summary>
    /// Moves the invisible target along the ground, the offset is given in screen directions
    /// </summary>
    private void MoveTarget(Vector3 screenOffset)
    {
        _invisibleTarget.transform.position += Quaternion.Euler(0f, _yaw, 0f) * screenOffset;
    }

    private static bool IsPointerOverUi() => EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

    /// <summary>
    /// Handle mouse wheel zoom: a turn makes a drawn pixel larger or smaller by one pixel of the screen
    /// </summary>
    private void HandleZoomInput()
    {
        if (!enableMouseWheelZoom || mainCamera == null || Mouse.current == null)
        {
            return;
        }

        float scrollDelta = Mouse.current.scroll.ReadValue().y;
        if (Mathf.Abs(scrollDelta) < 0.01f || IsPointerOverUi())
        {
            return;
        }

        _shownScale = 0;
        float turn = Mathf.Clamp(scrollDelta, -1f, 1f) * GameSettings.Current.ZoomStep;
        _wheel = turn * _wheel < 0f ? turn : _wheel + turn;
        int steps = (int)_wheel;
        _wheel -= steps;
        SetScale(Scale + steps);
    }

    private void SetScale(int scale) => _seen = (float)mainCamera.pixelHeight / (Allowed(scale) * PixelsPerMetre);

    private int Allowed(int scale) => Mathf.Clamp(scale, ScaleOf(_farthest), ScaleOf(_nearest));

    private int ScaleOf(float metres) => Mathf.Clamp(Mathf.RoundToInt(mainCamera.pixelHeight / (metres * PixelsPerMetre)), 1, MostScale);

    // ========== PUBLIC API ==========

    /// <summary>
    /// Turns the view by quarter turns: positive to the right, negative to the left
    /// </summary>
    public void TurnView(int quarterTurns)
    {
        ViewSide = (int)Mathf.Repeat(ViewSide + quarterTurns, 4);
    }

    /// <summary>
    /// Glides to a place on the ground, the player can take the camera back at any moment
    /// </summary>
    /// <param name="metres">So much of the floor has to fit from the bottom of the screen to its top, 0 leaves the zoom as it is</param>
    public void Show(Vector3 place, float metres = 0f)
    {
        _shown = new Vector3(place.x, 0f, place.z);
        if (metres > 0f && mainCamera) _shownScale = Allowed((int)(mainCamera.pixelHeight / (metres * PixelsPerMetre) + 0.01f));
    }

    /// <summary>
    /// Finds what is under the pointer. A wall that does not face the camera is drawn as a thin strip on the floor,
    /// so the pointer goes through it to the unit or the floor behind.
    /// </summary>
    public bool PointerRaycast(out RaycastHit hit, int layerMask = Physics.DefaultRaycastLayers)
    {
        Ray ray = mainCamera.ScreenPointToRay(Input.mousePosition);
        while (Physics.Raycast(ray, out hit, PointerRayDistance, layerMask, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.gameObject.layer != WallLayer || Vector3.Dot(hit.collider.transform.forward, ray.direction) > 0.1f) return true;
            ray.origin = hit.point + ray.direction * 0.01f; // a ray does not hit the collider it starts in
        }

        return false;
    }

    /// <summary>
    /// Toggle between camera modes, the selected unit is controlled first
    /// </summary>
    public void ToggleMode()
    {
        if (CurrentMode == CameraMode.FreeCamera)
        {
            CharacterProvider selected = _manipulatorMode.PreferredCharacter;
            if (selected != null) selected.TakeControl();
            else SetMode(CameraMode.CharacterFollow);
        }
        else
        {
            SetMode(CameraMode.FreeCamera);
            if (stateMachine) stateMachine.SetState(FreeCameraStateMachine.FreeCameraState.Manipulator);
        }
    }

    /// <summary>
    /// Set camera mode
    /// </summary>
    public void SetMode(CameraMode mode)
    {
        CurrentMode = mode;

        switch (mode)
        {
            case CameraMode.FreeCamera:
                EnableFreeCameraMode();
                break;
            case CameraMode.CharacterFollow:
                EnableCharacterMode();
                break;
        }

        Debug.Log($"[CameraManager] Mode changed to: {mode}");
    }

    /// <summary>
    /// Enable free camera mode - camera follows invisible target
    /// </summary>
    private void EnableFreeCameraMode()
    {
        if (_invisibleTarget == null)
        {
            CreateInvisibleTarget();
        }

        _followedCharacter = null;

        // Enable State Machine
        if (stateMachine != null)
        {
            stateMachine.Enable();
        }

        // Turn all CharacterProviders to AI
        if (CharactersCoordinator.HasInstance)
        {
            CharactersCoordinator.Instance.SetAllToAI();
        }

        // Disable character input
        if (LevelManager.HasInstance && LevelManager.Instance.Players != null)
        {
            foreach (var player in LevelManager.Instance.Players)
            {
                if (player != null && player.GetComponent<CharacterProvider>() == null)
                {
                    // Disable character movement abilities
                    var movementAbility = player.FindAbility<CharacterMovement>();
                    if (movementAbility != null)
                    {
                        movementAbility.enabled = false;
                    }

                    // Disable all input-related abilities
                    var characterAbilities = player.GetComponents<CharacterAbility>();
                    foreach (var ability in characterAbilities)
                    {
                        if (ability is CharacterMovement ||
                            ability is CharacterOrientation3D ||
                            ability is CharacterOrientation2D)
                        {
                            ability.enabled = false;
                        }
                    }
                }
            }
        }

        Debug.Log(
            "[CameraManager] Free Camera Mode ACTIVE - WASD to move, Middle Mouse to drag, Q/E to turn, F4 to switch to Character Mode");
    }

    /// <summary>
    /// Enable character mode - camera follows player
    /// </summary>
    private void EnableCharacterMode()
    {
        // Disable State Machine
        if (stateMachine != null)
        {
            stateMachine.Disable();
        }

        // Prefer the character switching system used by spawned/AI characters.
        if (TryEnableCoordinatorCharacterMode())
        {
            return;
        }

        // Enable character input
        if (LevelManager.HasInstance && LevelManager.Instance.Players != null &&
            LevelManager.Instance.Players.Count > 0)
        {
            var player = LevelManager.Instance.Players[0];

            if (player != null)
            {
                EnableCharacterAbilities(player);

                _followedCharacter = player.transform;

                Debug.Log(
                    "[CameraManager] Character Mode ACTIVE - Control character with TopDown Engine, F4 to switch to Free Camera");
                return;
            }
        }
        SetMode(CameraMode.FreeCamera);
    }

    private bool TryEnableCoordinatorCharacterMode()
    {
        if (!CharactersCoordinator.HasInstance)
        {
            return false;
        }

        CharactersCoordinator coordinator = CharactersCoordinator.Instance;
        CharacterProvider provider = coordinator.CurrentPlayer != null ? coordinator.CurrentPlayer : coordinator.LastControlledPlayer;

        if (provider == null || !provider.CanBeControlled)
        {
            provider = null;
            foreach (CharacterProvider candidate in coordinator.AllCharacters)
            {
                if (candidate != null && candidate.CanBeControlled)
                {
                    provider = candidate;
                    break;
                }
            }
        }

        if (provider == null || provider.ControlledCharacter == null)
        {
            return false;
        }

        if (coordinator.CurrentPlayer != provider) coordinator.SetPlayer(provider);

        Character character = provider.ControlledCharacter;
        EnableCharacterAbilities(character);
        _followedCharacter = character.transform;

        Debug.Log($"[CameraManager] Character Mode ACTIVE - Control character: {character.name}");
        return true;
    }

    private void EnableCharacterAbilities(Character character)
    {
        if (character == null)
        {
            return;
        }

        var characterAbilities = character.GetComponents<CharacterAbility>();
        foreach (var ability in characterAbilities)
        {
            // Only what the free camera turns off. Pause and time control are off in the prefab: the game has neither.
            if (ability is CharacterMovement || ability is CharacterOrientation3D || ability is CharacterOrientation2D)
            {
                ability.enabled = true;
            }
        }

        var movementAbility = character.FindAbility<CharacterMovement>();
        if (movementAbility != null)
        {
            movementAbility.InputAuthorized = true;
            movementAbility.ScriptDrivenInput = false;
        }
    }

    // Units walk in the steps of physics. The camera of the controlled one glides in the same steps: in any other it would shake the unit.
    private void FixedUpdate()
    {
        if (_invisibleTarget == null || CurrentMode != CameraMode.CharacterFollow) return;

        FollowCharacter();
        Glide(Time.fixedDeltaTime);
    }

    private void Glide(float seconds)
    {
        Vector3 target = _invisibleTarget.transform.position;
        float smoothTime = smoothFreeCameraMovement ? freeCameraSmoothTime * GameSettings.Current.CameraSmoothness : 0f;
        _focus = smoothTime > 0.001f ? Vector3.SmoothDamp(_focus, target, ref _focusVelocity, smoothTime, Mathf.Infinity, seconds) : target;
    }

    /// <summary>
    /// LateUpdate places the camera behind the invisible target on the current view side
    /// </summary>
    private void LateUpdate()
    {
        if (_invisibleTarget == null || mainCamera == null) return;

        if (CurrentMode == CameraMode.CharacterFollow) FollowCharacter(); // the unit has made its step, pixels are counted from it
        Glide(IsFreeCameraActive ? Time.unscaledDeltaTime : 0f); // zero: it has glided with the unit, but one without smoothing has to catch up
        _yaw = Mathf.MoveTowardsAngle(_yaw, ViewSide * 90f, turnSpeed * Time.unscaledDeltaTime);

        Quaternion rotation = Quaternion.Euler(Pitch, _yaw, 0f);
        mainCamera.transform.SetPositionAndRotation(OnPixels(_focus) - rotation * Vector3.forward * distance, rotation);
        // The pipeline cuts the size of the small picture to whole pixels in the same way.
        int wide = mainCamera.pixelWidth / Scale, high = mainCamera.pixelHeight / Scale;
        mainCamera.orthographicSize = high * 0.5f / PixelsPerMetre * Squash;
        mainCamera.aspect = wide / (high * Squash);
        if (viewLight != null)
        {
            viewLight.transform.rotation = Quaternion.Euler(viewLight.transform.eulerAngles.x, _yaw, 0f);
        }
    }

    /// <summary>
    /// The camera moves by whole drawn pixels: between two of them rows of pixels double and vanish. They are counted from the controlled
    /// unit, which stands still on the screen while the floor goes by.
    /// </summary>
    private Vector3 OnPixels(Vector3 focus)
    {
        Vector3 from = CurrentMode == CameraMode.CharacterFollow ? _invisibleTarget.transform.position : Vector3.zero;
        from += new Vector3(0.25f, 0f, 0.25f) / PixelsPerMetre; // keeps the middle of a pixel off the border between two drawn ones
        Vector3 pixels = (focus - from) * PixelsPerMetre;
        // More than half a pixel: at the half itself the picture would tremble.
        if (Mathf.Abs(pixels.x - _pixels.x) > 0.75f) _pixels.x = Mathf.Round(pixels.x);
        if (Mathf.Abs(pixels.z - _pixels.z) > 0.75f) _pixels.z = Mathf.Round(pixels.z);
        return from + _pixels / PixelsPerMetre;
    }

    private void FollowCharacter()
    {
        _shown = null; // the camera stays with the unit now and after the return to the strategy

        // The controlled character can be switched by a click without leaving this mode.
        if (CharactersCoordinator.HasInstance && CharactersCoordinator.Instance.CurrentPlayer != null)
        {
            _followedCharacter = CharactersCoordinator.Instance.CurrentPlayer.transform;
        }

        if (_followedCharacter == null || !_followedCharacter.gameObject.activeInHierarchy)
        {
            SetMode(CameraMode.FreeCamera); // the character has died or has left the scene
            return;
        }

        Vector3 position = _followedCharacter.position;
        _invisibleTarget.transform.position = new Vector3(position.x, 0f, position.z);
    }

    /// <summary>
    /// Get invisible target position
    /// </summary>
    public Vector3 GetTargetPosition()
    {
        return _invisibleTarget != null ? _invisibleTarget.transform.position : Vector3.zero;
    }

    /// <summary>
    /// Teleport invisible target to position
    /// </summary>
    public void TeleportTargetTo(Vector3 position)
    {
        if (_invisibleTarget != null)
        {
            _invisibleTarget.transform.position = _focus = position;
            _focusVelocity = Vector3.zero;
            _shown = null;
        }
    }

    /// <summary>
    /// Set movement speed
    /// </summary>
    public void SetMoveSpeed(float speed)
    {
        targetMoveSpeed = speed;
    }

    private void OnDestroy()
    {
        if (_invisibleTarget != null)
        {
            Destroy(_invisibleTarget);
        }
    }
}

