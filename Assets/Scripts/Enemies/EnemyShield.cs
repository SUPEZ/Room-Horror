using System.Collections.Generic;
using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>Takes the first blows whole, however strong they are, then breaks. Health of the owner has to refer to it.</summary>
[AddComponentMenu("Room Horror/Enemies/Enemy Shield")]
public sealed class EnemyShield : DamageResistanceProcessor
{
    [SerializeField, Min(1), Tooltip("Blows it takes")] private int _strength = 3;
    [SerializeField, Tooltip("Disappears when the shield is broken")] private GameObject _picture;

    /// <summary>Blows it still takes.</summary>
    public int Strength => _strength;

    /// <param name="damageApplied">False when the engine only asks how much it would be.</param>
    public override float ProcessDamage(float damage, List<TypedDamage> typedDamages, bool damageApplied)
    {
        if (_strength == 0) return base.ProcessDamage(damage, typedDamages, damageApplied);
        if (!damageApplied) return 0f;

        _strength--;
        Sound.Play(_strength > 0 ? SoundId.ShieldHit : SoundId.ShieldBroken, transform.position);
        if (_strength == 0) _picture.SetActive(false);
        return 0f;
    }
}
