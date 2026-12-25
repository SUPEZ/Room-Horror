using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// <summary>A machine or a piece of decor on the grid of the base. Its owner keeps the cell in the save slot.</summary>
[AddComponentMenu("Room Horror/Building/Base Building")]
public class BaseBuilding : MonoBehaviour
{
    /// <summary>Everything that stands on the grid.</summary>
    public static readonly List<BaseBuilding> All = new List<BaseBuilding>();

    [SerializeField, Min(1), Tooltip("Side of the square place in cells of one metre")] private int _size = 1;

    private Action<Vector2Int> _placed;

    public int Size => _size;
    public Vector2Int Cell { get; private set; }
    public RectInt Cells => new RectInt(Cell, Vector2Int.one * _size);
    /// <summary>Name in Russian, the key for Loc.</summary>
    public string Title { get; private set; }
    /// <summary>Null for decor.</summary>
    public MachineType? Machine { get; private set; }

    private void OnEnable() => All.Add(this);

    private void OnDisable() => All.Remove(this);

    /// <param name="placed">Called after every move with the new cell.</param>
    public void Setup(string title, MachineType? machine, Vector2Int cell, Action<Vector2Int> placed)
    {
        name = Title = title;
        Machine = machine;
        MoveTo(cell);
        _placed = placed;
    }

    public void MoveTo(Vector2Int cell)
    {
        Cell = cell;
        transform.position = BaseGrid.ToWorld(cell, _size);
        StartCoroutine(PushUnitsOut());
        _placed?.Invoke(cell); // the last: four tables become one, the moved one is switched off then
    }

    /// <summary>A unit under a new building would be stuck in its collider.</summary>
    private IEnumerator PushUnitsOut()
    {
        yield return null;
        yield return null; // the obstacle needs a moment to cut its place out of the NavMesh

        float half = _size * 0.5f + 0.5f;
        foreach (CharacterRoleProfile unit in CharacterTaskManager.Instance.RegisteredCharacters)
        {
            Vector3 offset = unit.transform.position - transform.position;
            if (Mathf.Abs(offset.x) > half || Mathf.Abs(offset.z) > half) continue;
            if (!NavMesh.SamplePosition(unit.transform.position, out NavMeshHit free, 6f, NavMesh.AllAreas)) continue;

            var body = unit.GetComponent<CharacterController>();
            body.enabled = false;
            unit.transform.position = new Vector3(free.position.x, unit.transform.position.y, free.position.z);
            body.enabled = true;
        }
    }
}
