using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>
/// Shows a fight on the 2D sprite until there are animations for it: the unit hops and slams when it strikes, turns red when it is hit.
/// </summary>
[RequireComponent(typeof(Character))]
[AddComponentMenu("Room Horror/Characters/Combat Feedback")]
public class CombatFeedback : MonoBehaviour
{
    private const float Duration = 0.25f;
    private const float HopHeight = 0.35f;
    private static readonly Color HitColor = new Color(1f, 0.15f, 0.1f);

    [SerializeField] private SpriteRenderer _sprite;

    private Health _health;
    private CharacterHandleWeapon _weapon;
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

    private void ShowHit() => _hitTime = Time.time;

    private void LateUpdate()
    {
        if (_weapon == null) _weapon = GetComponent<CharacterHandleWeapon>(); // tribesmen get it after they are spawned
        Weapon weapon = _weapon != null ? _weapon.CurrentWeapon : null;
        bool striking = weapon != null && weapon.WeaponState != null
            && (weapon.WeaponState.CurrentState == Weapon.WeaponStates.WeaponUse || weapon.WeaponState.CurrentState == Weapon.WeaponStates.WeaponDelayBetweenUses);
        if (striking && !_striking) _strikeTime = Time.time;
        _striking = striking;

        float hop = Mathf.Sin(Mathf.Clamp01((Time.time - _strikeTime) / Duration) * Mathf.PI) * HopHeight;
        _sprite.transform.localPosition = _rest + Vector3.up * hop;
        _sprite.color = Color.Lerp(HitColor, _color, (Time.time - _hitTime) / Duration);
    }
}
