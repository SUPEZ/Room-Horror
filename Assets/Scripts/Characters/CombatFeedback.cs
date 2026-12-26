using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>
/// Shows a fight on the 2D sprite until there are animations for it: the unit hops and slams when it strikes, turns red when it is hit.
/// A hidden scout is see-through.
/// </summary>
[RequireComponent(typeof(Character))]
[AddComponentMenu("Room Horror/Characters/Combat Feedback")]
public class CombatFeedback : MonoBehaviour
{
    private const float Duration = 0.25f;
    private const float HopHeight = 0.35f;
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

        float hop = Mathf.Sin(Mathf.Clamp01((Time.time - _strikeTime) / Duration) * Mathf.PI) * HopHeight;
        _sprite.transform.localPosition = _rest + Vector3.up * hop;
        Color color = Color.Lerp(HitColor, _color, (Time.time - _hitTime) / Duration);
        if (_runner != null && _runner.IsHidden) color.a = HiddenAlpha;
        _sprite.color = color;
    }
}
