using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>Spits a paper ball at the enemy its owner fights with. The damage comes from SquadOrderRunner, like the one of a blow.</summary>
[AddComponentMenu("Room Horror/Enemies/Enemy Gun")]
public sealed class EnemyGun : Weapon
{
    [SerializeField] private PaperBall _ball;

    private SquadOrderRunner _shooter;

    public override void SetOwner(Character newOwner, CharacterHandleWeapon handleWeapon)
    {
        base.SetOwner(newOwner, handleWeapon);
        _shooter = newOwner.GetComponent<SquadOrderRunner>();
    }

    public override void WeaponUse()
    {
        base.WeaponUse();
        Health victim = _shooter.Victim;
        if (!victim) return; // it has died in the frame between the order and the shot

        Transform owner = Owner.transform; // the ball flies along the line SquadOrderRunner looks for walls on
        Instantiate(_ball, owner.position, Quaternion.identity, owner.parent)
            .Launch(victim.transform.position - owner.position, _shooter.AttackRange, _shooter.Damage, Owner.gameObject);
        Sound.Play(SoundId.EnemyShot, owner.position);
    }
}
