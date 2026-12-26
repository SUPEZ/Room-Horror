using GameModes;
using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>Once in a fight the boss gets faster and brighter and calls runners for help: at half of its health, with the condition «Злой босс» after the first blow.</summary>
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
        if (_isAngry || _health.CurrentHealth <= 0f) return;
        RoundManager round = RoundManager.Instance;
        bool isTouchy = (round.Conditions & RoundConditions.AngryBoss) != 0;
        if (!isTouchy && (round.Distance < _fromDistance || _health.CurrentHealth > _health.MaximumHealth * 0.5f)) return;

        _isAngry = true;
        var movement = GetComponent<CharacterMovement>();
        movement.WalkSpeed *= _faster;
        movement.ResetSpeed();
        GetComponent<SquadOrderRunner>().Pace *= _faster;
        GetComponentInChildren<Light>().intensity *= _brighter;
        Sound.Play(SoundId.BossRage, transform.position);
        CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.T("Босс в ярости!"), 5f);
        round.CallHelpers(_helper, RoundManager.EnemiesPerRoom(round.Distance) + 1);
    }
}
