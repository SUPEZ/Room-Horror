using MoreMountains.TopDownEngine;
using UnityEngine;

/// <summary>Flies straight until a wall, a tribesman or the end of its range. It flies through other enemies.</summary>
[AddComponentMenu("Room Horror/Enemies/Paper Ball")]
public sealed class PaperBall : MonoBehaviour
{
    private const int TribeMask = 1 << SquadOrderRunner.TribeLayer;

    private static readonly Collider[] Hit = new Collider[1];

    [SerializeField, Min(0.1f), Tooltip("Metres per second")] private float _speed = 9f;
    [SerializeField, Min(0.01f)] private float _radius = 0.15f;

    private Vector3 _direction;
    private float _left;
    private float _damage;
    private GameObject _shooter;

    public void Launch(Vector3 direction, float range, float damage, GameObject shooter)
    {
        _direction = direction.normalized;
        _left = range;
        _damage = damage;
        _shooter = shooter;
    }

    private void Update()
    {
        Vector3 from = transform.position;
        float step = Mathf.Min(_speed * Time.deltaTime, _left);
        // A line for the walls, as in SquadOrderRunner: a thick ball would touch the corner its shooter looks past.
        bool ends = Physics.Raycast(from, _direction, out RaycastHit wall, step, SquadOrderRunner.WallMask);
        if (ends) step = wall.distance;
        _left -= step;
        transform.position = from + _direction * step;

        if (Physics.OverlapCapsuleNonAlloc(from, transform.position, _radius, Hit, TribeMask, QueryTriggerInteraction.Ignore) > 0)
        {
            ends = true;
            var health = Hit[0].GetComponentInParent<Health>();
            if (health) health.Damage(_damage, _shooter, 0f, 0f, _direction); // no invincibility, as after a blow
        }
        if (ends || _left <= 0f) Destroy(gameObject);
    }
}
