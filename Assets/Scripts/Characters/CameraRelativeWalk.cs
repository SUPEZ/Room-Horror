using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>
/// Picks the front, back or side walk sprites by the direction of movement on the screen.
/// Character sends world speeds, they fit only one of the four view sides and only one walking speed.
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

    private Character _character;
    private TopDownController _controller;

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

        Vector3 move = Quaternion.Euler(0f, -mainCamera.transform.eulerAngles.y, 0f) * _controller.CurrentMovement;
        bool moving = move.x * move.x + move.z * move.z > 0.25f;
        bool sideways = Mathf.Abs(move.x) > Mathf.Abs(move.z) * 0.8f; // a diagonal is always a side view, not a flicker of two
        animator.SetFloat(SpeedX, moving && sideways ? Mathf.Sign(move.x) * AnimatorSpeed : 0f);
        animator.SetFloat(SpeedZ, moving && !sideways ? Mathf.Sign(move.z) * AnimatorSpeed : 0f);
    }
}
