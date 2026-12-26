using GameModes;
using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>Once in a fight the boss gets faster and brighter and calls runners for help: at half of its health, with the condition «Злой босс» after the first blow, with «Два босса» when the other one falls.</summary>
[RequireComponent(typeof(Health), typeof(SquadOrderRunner))]
[AddComponentMenu("Room Horror/Enemies/Boss Rage")]
public sealed class BossRage : MonoBehaviour
{
    [SerializeField, Min(0), Tooltip("Shorter rounds have a calm boss, unless the player has chosen the condition")] private int _fromDistance = 40;
    [SerializeField, Min(1f), Tooltip("Speed and blows become so many times faster")] private float _faster = 1.4f;
    [SerializeField, Min(1f)] private float _brighter = 2.5f;
    [SerializeField] private EnemyKind _helper;

    private Health _health;
    private bool _isAngry;

    private void Awake() => _health = GetComponent<Health>();
    private void OnEnable() => _health.OnHit += React;
    private void OnDisable() => _health.OnHit -= React;

    private void React()
    {
        if (RoundManager.Has(RoundConditions.AngryBoss)
            || RoundManager.Instance.Distance >= _fromDistance && _health.CurrentHealth <= _health.MaximumHealth * 0.5f) Enrage();
    }

    /// <summary>At any health and any distance of the round. Once.</summary>
    /// <param name="isSilent">It was angry before the slot was loaded: that is no news.</param>
    public void Enrage(bool isSilent = false)
    {
        if (_isAngry || _health.CurrentHealth <= 0f) return;

        _isAngry = true;
        RoundManager round = RoundManager.Instance;
        var movement = GetComponent<CharacterMovement>();
        movement.WalkSpeed *= _faster;
        movement.ResetSpeed();
        GetComponent<SquadOrderRunner>().Pace *= _faster;
        GetComponentInChildren<Light>(true).intensity *= _brighter;
        if (!isSilent)
        {
            Sound.Play(SoundId.BossRage, transform.position);
            CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.T("Босс в ярости!"), 5f);
        }
        round.CallHelpers(_helper, RoundManager.EnemiesPerRoom(round.Distance) + 1);
    }
}
