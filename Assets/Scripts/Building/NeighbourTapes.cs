using System.Collections.Generic;
using UnityEngine;

/// <summary>Strips of tape on the floor between machines that make each other stronger (docs-roomhorror/specs/machine-neighbours.md).</summary>
[RequireComponent(typeof(DungeonMaster))]
[AddComponentMenu("Room Horror/Building/Neighbour Tapes")]
public sealed class NeighbourTapes : MonoBehaviour
{
    // The picture of a machine hides the floor behind it.
    private const float BeforeFeet = 0.2f;
    private const float PastTheEnd = 0.1f;

    [SerializeField, Tooltip("Lies on the floor, its long side goes along X across the border between two neighbours")] private GameObject _tape;

    private readonly List<GameObject> _laid = new List<GameObject>();
    private int _seen = -1;
    private int _side;

    private void LateUpdate()
    {
        if (!_tape || !RoundManager.HasInstance || _seen == BaseBuilding.Changes && _side == CameraManager.Instance.ViewSide) return;
        _seen = BaseBuilding.Changes;
        _side = CameraManager.Instance.ViewSide;

        foreach (GameObject tape in _laid) Destroy(tape);
        _laid.Clear();
        List<BaseBuilding> all = BaseBuilding.All;
        for (int i = 0; i < all.Count; i++)
            for (int j = i + 1; j < all.Count; j++)
                if (all[i].Machine != null && all[j].Machine != null && all[i].Machine != all[j].Machine && BaseBuilding.Touch(all[i].Cells, all[j].Cells))
                    Lay(all[i].Cells, all[j].Cells);
    }

    /// <summary>Across the shared border. Machines side by side on the screen get one strip before their feet, one behind the other a strip on both sides of them.</summary>
    private void Lay(RectInt a, RectInt b)
    {
        // The ends of the border: one of its sides has no width.
        var from = new Vector2(Mathf.Max(a.xMin, b.xMin), Mathf.Max(a.yMin, b.yMin));
        var to = new Vector2(Mathf.Min(a.xMax, b.xMax), Mathf.Min(a.yMax, b.yMax));
        Vector2 along = (to - from).normalized;
        Vector3 forward = Quaternion.Euler(0f, _side * 90f, 0f) * Vector3.forward;
        var view = new Vector2(forward.x, forward.z);
        Vector2[] places = Mathf.Abs(Vector2.Dot(along, view)) > 0.5f ? new[] { (from + to) / 2f - view * BeforeFeet } : new[] { from - along * PastTheEnd, to + along * PastTheEnd };
        Quaternion turn = Quaternion.Euler(0f, along.x != 0f ? 90f : 0f, 0f) * _tape.transform.rotation;
        Vector3 corner = BaseGrid.ToWorld(Vector2Int.zero, 0);
        foreach (Vector2 place in places)
            _laid.Add(Instantiate(_tape, corner + new Vector3(place.x, _tape.transform.position.y, place.y), turn, transform.parent));
    }
}
