using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>Tapes up the wounds of every living tribesman nearby: at the base, in a round and under direct control.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterRoleProfile))]
[AddComponentMenu("Room Horror/Characters/Tribe Medic")]
public sealed class TribeMedic : MonoBehaviour
{
    private const float Reach = 5f;
    private const float Interval = 0.5f;

    private Health _health;

    private void Awake() => _health = GetComponent<Health>();

    private void Start() => InvokeRepeating(nameof(Heal), Interval, Interval);

    private void Heal()
    {
        if (_health.CurrentHealth <= 0f) return;
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters)
            if (IsWounded(unit) && DistanceTo(unit) < Reach) unit.Character.CharacterHealth.ReceiveHealth(Upgrades.Of(UpgradeType.Medic) * Interval, gameObject);
    }

    /// <summary>Walks to the nearest wounded tribesman, healing begins by itself.</summary>
    public bool TryGoToWounded()
    {
        CharacterRoleProfile nearest = null;
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters)
            if (unit.gameObject != gameObject && IsWounded(unit) && (!nearest || DistanceTo(unit) < DistanceTo(nearest))) nearest = unit;
        return nearest && GetComponent<SquadOrderRunner>().TryMove(nearest.transform.position);
    }

    private static bool IsWounded(CharacterRoleProfile unit)
    {
        Health health = unit.Character.CharacterHealth;
        return health.CurrentHealth > 0f && health.CurrentHealth < health.MaximumHealth;
    }

    private float DistanceTo(CharacterRoleProfile unit) => Vector3.Distance(unit.transform.position, transform.position);
}
