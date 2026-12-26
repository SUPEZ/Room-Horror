using System.Collections.Generic;
using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>
/// The fuse is the delay before use of the engine: nothing interrupts it but the death of the owner, which takes the weapon away.
/// The blast hits both sides and kills the owner.
/// </summary>
[AddComponentMenu("Room Horror/Enemies/Enemy Bomb")]
public sealed class EnemyBomb : Weapon
{
    private const float BlinkPeriod = 0.18f;
    private const float FlashTime = 0.15f;
    private const int BothSides = 1 << SquadOrderRunner.TribeLayer | 1 << SquadOrderRunner.HostileLayer;

    [SerializeField, Min(0.1f)] private float _blastRadius = 2.5f;
    [SerializeField, Min(1f), Tooltip("How many times brighter the light of the owner blinks")] private float _blink = 6f;
    [SerializeField, Tooltip("A child, switched off")] private Light _flash;

    private SquadOrderRunner _runner;
    private Light _light;
    private float _glow;

    public override void SetOwner(Character newOwner, CharacterHandleWeapon handleWeapon)
    {
        base.SetOwner(newOwner, handleWeapon);
        _runner = newOwner.GetComponent<SquadOrderRunner>();
        _light = newOwner.GetComponentInChildren<Light>();
        _glow = _light.intensity;
    }

    public override void CaseWeaponStart()
    {
        Sound.Play(SoundId.BombFuse, transform.position);
        base.CaseWeaponStart();
    }

    public override void CaseWeaponDelayBeforeUse()
    {
        _light.intensity = Mathf.Repeat(_delayBeforeUseCounter, BlinkPeriod) > BlinkPeriod * 0.5f ? _glow * _blink : 0f;
        base.CaseWeaponDelayBeforeUse();
    }

    public override void WeaponUse()
    {
        base.WeaponUse();
        Vector3 place = Owner.transform.position;
        Sound.Play(SoundId.BombBlast, place);
        _flash.transform.SetParent(Owner.transform.parent, true); // the weapon dies with the owner
        _flash.gameObject.SetActive(true);
        Destroy(_flash.gameObject, FlashTime);

        // One body has several colliders, and the boss may call others here while it is being hit.
        var hurt = new HashSet<Health>();
        foreach (Collider body in Physics.OverlapSphere(place, _blastRadius, BothSides, QueryTriggerInteraction.Ignore))
            if (body.GetComponentInParent<Health>() is Health health && health) hurt.Add(health);
        hurt.Remove(Owner.CharacterHealth);

        foreach (Health health in hurt)
        {
            Vector3 victim = health.transform.position;
            if (!Physics.Linecast(place, victim, SquadOrderRunner.WallMask))
                health.Damage(_runner.Damage, Owner.gameObject, 0f, 0f, (victim - place).normalized);
        }
        Owner.CharacterHealth.Kill();
    }
}
