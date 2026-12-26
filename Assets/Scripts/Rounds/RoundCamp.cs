using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// A fire in the middle of a long round (docs-roomhorror/specs/dungeon-places.md): the wounded recover beside it and workers leave their cargo there.
/// It is not the base: the tribe still has to go home to close the round.
/// </summary>
[AddComponentMenu("Room Horror/Rounds/Round Camp")]
public sealed class RoundCamp : MonoBehaviour
{
    private const float HalfRoom = 4.5f; // three cells
    private const float Beside = 1.8f; // from the middle of the fire

    [SerializeField] private Light _fire;

    private float _intensity;

    /// <summary>Null while the round has no camp or the fog still hides it.</summary>
    public static RoundCamp Current { get; private set; }

    private void Awake() => _intensity = _fire.intensity;

    private void OnEnable() => Current = this; // it sleeps in the fog like a find

    private void OnDisable()
    {
        if (Current == this) Current = null;
    }

    private void Update() => _fire.intensity = _intensity * (0.8f + 0.4f * Mathf.PerlinNoise(0f, Time.time * 4f));

    /// <summary>In the room of an open camp.</summary>
    public static bool IsAt(Vector3 place)
    {
        if (!Current) return false;
        Vector3 offset = place - Current.transform.position;
        return Mathf.Abs(offset.x) < HalfRoom && Mathf.Abs(offset.z) < HalfRoom;
    }

    /// <summary>So close to the fire that cargo can be left there.</summary>
    public static bool IsNear(Vector3 place) => Current && Vector3.ProjectOnPlane(place - Current.transform.position, Vector3.up).magnitude < Beside + 1f;

    /// <summary>Floor beside the fire, on the side the unit comes from.</summary>
    public Vector3 FeedingPoint(Vector3 from)
    {
        Vector3 side = Vector3.ProjectOnPlane(from - transform.position, Vector3.up);
        Vector3 place = transform.position + (side.sqrMagnitude > 0.01f ? side.normalized : Vector3.back) * Beside;
        return NavMesh.SamplePosition(place, out NavMeshHit hit, 4f, NavMesh.AllAreas) ? hit.position : place;
    }
}
