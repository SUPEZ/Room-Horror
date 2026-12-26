using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>
/// Shows a fight on the 2D sprite until there are animations for it. Two who brawl jump at each other all the time, in ten jerks a second:
/// the stronger one advances, the weaker one backs away. Others hop when they strike. Whoever is hit turns red. Only the picture moves.
/// A hidden scout is see-through.
/// </summary>
[RequireComponent(typeof(Character))]
[AddComponentMenu("Room Horror/Characters/Combat Feedback")]
public class CombatFeedback : MonoBehaviour
{
    private const float Duration = 0.25f;
    private const float HopHeight = 0.35f;
    private const float StepsPerSecond = 10f;
    private const int BlowSteps = 3;
    private static readonly Vector3 Lunge = new Vector3(0.42f, 0.1f, 22f), Recoil = new Vector3(-0.2f, 0.06f, -20f);
    /// <summary>A round of the brawl, one row a step: metres to the opponent, metres up, degrees towards it. The other one is half a round behind.</summary>
    private static readonly Vector3[] Brawl =
    {
        new Vector3(0.06f, 0f, 4f), new Vector3(0.26f, 0.14f, 12f), new Vector3(0.32f, 0f, 18f), new Vector3(0.32f, 0f, 14f),
        new Vector3(0.02f, 0.1f, -4f), new Vector3(-0.12f, 0f, -14f), new Vector3(-0.16f, 0f, -10f), new Vector3(-0.04f, 0.06f, 0f)
    };
    // Share of the pixels the sprite shader draws. Between 8/17 and 9/17 its pattern is an even checkerboard.
    private const float HiddenAlpha = 0.48f;
    private static readonly Color HitColor = new Color(1f, 0.15f, 0.1f);

    [SerializeField] private SpriteRenderer _sprite;

    private Health _health;
    private CharacterHandleWeapon _weapon;
    private SquadOrderRunner _runner;
    private Color _color;
    private Vector3 _rest;
    private float _hitTime = float.NegativeInfinity;
    private float _strikeTime = float.NegativeInfinity;
    private bool _striking;

    private void Awake()
    {
        _health = GetComponent<Health>();
        _color = _sprite.color;
        _rest = _sprite.transform.localPosition;
    }

    private void OnEnable() => _health.OnHit += ShowHit;

    private void OnDisable() => _health.OnHit -= ShowHit;

    private void ShowHit()
    {
        if (_health.LastDamage <= 0f) return; // a shield has taken the blow and answers itself
        _hitTime = Time.time;
        if (_health.CurrentHealth > 0)
            Sound.Play(gameObject.layer == SquadOrderRunner.HostileLayer ? SoundId.EnemyHurt : SoundId.TribeHurt, transform.position);
    }

    private void LateUpdate()
    {
        if (_weapon == null) _weapon = GetComponent<CharacterHandleWeapon>(); // tribesmen get it after they are spawned
        if (_runner == null) _runner = GetComponent<SquadOrderRunner>();
        Weapon weapon = _weapon != null ? _weapon.CurrentWeapon : null;
        bool striking = weapon != null && weapon.WeaponState != null
            && (weapon.WeaponState.CurrentState == Weapon.WeaponStates.WeaponUse || weapon.WeaponState.CurrentState == Weapon.WeaponStates.WeaponDelayBetweenUses);
        if (striking && !_striking) _strikeTime = Time.time;
        _striking = striking;

        if (_runner != null && _runner.Opponent)
        {
            SquadOrderRunner rival = _runner.Rival;
            // Two who are busy with each other take turns, the others who beat the same one do not jump together.
            int shift = !rival || rival.Rival != _runner ? Mathf.Abs(GetInstanceID() / 2) : _runner.GetInstanceID() > rival.GetInstanceID() ? Brawl.Length / 2 : 0;
            ShowBrawl(_runner.Facing, _runner.Edge, shift, StepsSince(0f), StepsSince(_strikeTime) < BlowSteps, StepsSince(_hitTime) < BlowSteps - 1);
            // One who runs away or shoots is beaten without a brawl.
            if (rival && rival.Opponent) FightCloud.Show(_runner, rival);
        }
        else
        {
            float hop = Mathf.Sin(Mathf.Clamp01((Time.time - _strikeTime) / Duration) * Mathf.PI) * HopHeight;
            _sprite.transform.localPosition = _rest + Vector3.up * hop;
            _sprite.transform.localRotation = Quaternion.identity;
        }
        Color color = Color.Lerp(HitColor, _color, (Time.time - _hitTime) / Duration);
        if (_runner != null && _runner.IsHidden) color.a = HiddenAlpha;
        _sprite.color = color;
    }

    private static float StepsSince(float time) => Mathf.Floor((Time.time - time) * StepsPerSecond);

    private void ShowBrawl(Vector3 toOpponent, float edge, int shift, float step, bool strikes, bool isHit)
    {
        Vector3 pose = strikes ? Lunge : isHit ? Recoil : Brawl[((int)step + shift) % Brawl.Length];
        if (pose.x > 0f) pose.x *= 1f + edge * 0.4f;
        pose.x += edge * 0.15f;
        if (edge < 0f) pose.z += edge * 10f;

        // The parent has turned to the camera: a step in the world, a tilt on the screen.
        Vector3 forward = _sprite.transform.parent.InverseTransformDirection(toOpponent.normalized);
        forward.y /= CameraManager.Squash; // the parent is squashed: a step to the north would be shorter than one to the east
        float lean = Mathf.Abs(forward.x) > 0.3f ? Mathf.Sign(forward.x) : shift % Brawl.Length >= Brawl.Length / 2 ? 1f : -1f;
        float size = _sprite.transform.parent.lossyScale.x; // the boss would jump over its opponent
        _sprite.transform.localPosition = _rest + (forward * pose.x + Vector3.up * pose.y) / size;
        _sprite.transform.localRotation = Quaternion.Euler(0f, 0f, -lean * pose.z);
    }
}
