using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>
/// Picks the front, back or side walk sprites by the direction of movement on the screen and keeps the legs in step with the speed.
/// Character sends world speeds, they fit only one of the four view sides and only one walking speed.
/// One that fights marks time facing its opponent.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Character))]
[DefaultExecutionOrder(100)] // after Character has sent the world speeds of this frame
[AddComponentMenu("Room Horror/Characters/Camera Relative Walk")]
public class CameraRelativeWalk : MonoBehaviour
{
    private static readonly int SpeedX = Animator.StringToHash("xSpeed");
    private static readonly int SpeedZ = Animator.StringToHash("zSpeed");
    // Above every threshold in CrateAnimatorController.
    private const float AnimatorSpeed = 6f;

    [SerializeField, Min(0.1f), Tooltip("Speed in metres a second at which the drawn step fits the floor: the feet are 6 pixels apart, a step takes 0.4 s. " +
             "A picture twice as big needs twice as much. The lower it is, the faster the legs go")]
    private float _drawnSpeed = 0.47f;

    private Character _character;
    private TopDownController _controller;
    private SquadOrderRunner _runner;

    private void Awake()
    {
        _character = GetComponent<Character>();
        _controller = GetComponent<TopDownController>();
    }

    private void Update()
    {
        Camera mainCamera = Camera.main;
        Animator animator = _character.CharacterAnimator;
        if (mainCamera == null || animator == null) return;

        if (_runner == null) _runner = GetComponent<SquadOrderRunner>(); // tribesmen get it after they are spawned
        Vector3 move = _controller.CurrentMovement;
        float speed = new Vector2(move.x, move.z).magnitude;
        bool moving = speed > 0.5f;
        // A faster unit takes both quicker and longer steps, as a runner does: with steps as short as drawn the legs would only flicker.
        animator.speed = moving ? Mathf.Sqrt(speed / _drawnSpeed) : 1f;
        if (!moving && _runner != null)
        {
            move = _runner.Facing;
            moving = move != Vector3.zero;
        }
        move = Quaternion.Euler(0f, -mainCamera.transform.eulerAngles.y, 0f) * move;
        bool sideways = Mathf.Abs(move.x) > Mathf.Abs(move.z) * 0.8f; // a diagonal is always a side view, not a flicker of two
        animator.SetFloat(SpeedX, moving && sideways ? Mathf.Sign(move.x) * AnimatorSpeed : 0f);
        animator.SetFloat(SpeedZ, moving && !sideways ? Mathf.Sign(move.z) * AnimatorSpeed : 0f);
    }
}
