using System.Collections.Generic;
using System.Linq;
using GameModes;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Tables of the scientists (docs-roomhorror/specs/economy-and-building.md, ECO-15…ECO-17). Any number of them can be bought,
/// four that stand in a square become one big table. A table has a place for one scientist, a big one has a place at every side.
/// </summary>
[RequireComponent(typeof(DungeonMaster))]
[AddComponentMenu("Room Horror/Building/Scholar Tables")]
public class ScholarTables : MonoBehaviour
{
    private const float Step = 0.5f; // from the edge of a table to a scientist
    private const float Aside = 1f; // at a big table, from the middle of a side: the globe hides the one who stands behind it
    private const float Slack = 0.4f; // a place further than this from the walkable floor is blocked

    [SerializeField] private BaseBuilding _small;
    [SerializeField, Tooltip("Twice as wide: it takes the cells of four tables")] private BaseBuilding _big;

    private readonly List<BaseBuilding> _standing = new List<BaseBuilding>();

    public static ScholarTables Current { get; private set; }

    /// <summary>Tables and big tables at the base.</summary>
    public IReadOnlyList<BaseBuilding> Standing => _standing;

    /// <summary>Lets the player choose the place, the click pays.</summary>
    public BuilderMode.Plan Plan => new BuilderMode.Plan { Title = TitleOf(false), Machine = MachineType.ScholarTable, Prefab = _small, Build = TryBuild };

    private void Awake() => Current = this;

    private void OnDestroy()
    {
        if (Current == this) Current = null;
    }

    /// <summary>In Russian, the key for Loc.</summary>
    public static string TitleOf(bool isBig) => isBig ? "Большой стол" : "Стол учёного";

    public bool IsBig(BaseBuilding table) => table.Size == _big.Size;

    // ===== Building =====

    /// <summary>Puts the tables of the save slot where they stood.</summary>
    public void Restore()
    {
        foreach (SaveSlot.StoredTable stored in SaveSlot.Current.Tables) Put(stored.IsBig, stored.Cell);
    }

    /// <summary>Pays and places. False when the place is taken or something is not enough.</summary>
    public bool TryBuild(Vector2Int cell)
    {
        if (!DungeonMaster.IsKnown(MachineType.ScholarTable) || BaseGrid.Check(cell, _small.Size) != BaseGrid.Place.Free
            || !DungeonMaster.Current.MachinePrice(MachineType.ScholarTable).TryPay()) return false;
        Put(false, cell);
        Settle();
        return true;
    }

    private void Put(bool isBig, Vector2Int cell)
    {
        BaseBuilding table = Instantiate(isBig ? _big : _small, transform.parent);
        table.Setup(TitleOf(isBig), MachineType.ScholarTable, cell, _ => Settle());
        _standing.Add(table);
    }

    /// <summary>After every change: joins four tables that stand in a square and keeps the cells.</summary>
    private void Settle()
    {
        foreach (BaseBuilding corner in _standing)
        {
            List<BaseBuilding> four = _standing.Where(table => !IsBig(table) && IsInSquare(table.Cell - corner.Cell)).ToList();
            if (four.Count < 4) continue;
            foreach (BaseBuilding table in four)
            {
                _standing.Remove(table);
                table.gameObject.SetActive(false); // the place is free at once
                Destroy(table.gameObject);
            }
            Put(true, corner.Cell);
            Sound.Play(SoundId.TablesMerged);
            break; // one table completes one square: the others have lost it
        }

        SaveSlot.Current.Tables = _standing.Select(table => new SaveSlot.StoredTable { Cell = table.Cell, IsBig = IsBig(table) }).ToList();
        DungeonMaster.Current.ApplyMachines(); // a table is a neighbour of machines; it saves too
    }

    /// <param name="step">From the south-west table of the square.</param>
    private bool IsInSquare(Vector2Int step) => (step.x == 0 || step.x == _small.Size) && (step.y == 0 || step.y == _small.Size);

    // ===== Places for scientists =====

    /// <summary>Where a scientist stands at one of the four sides.</summary>
    public static Vector3 PlaceAt(BaseBuilding table, int side) =>
        table.transform.position + Quaternion.Euler(0f, side * 90f, 0f) * new Vector3(Current.IsBig(table) ? Aside : 0f, 0f, table.Size * 0.5f + Step);

    /// <summary>A side with a wall or with another thing in front of it gives no place.</summary>
    private static IEnumerable<int> OpenSides(BaseBuilding table) =>
        Enumerable.Range(0, 4).Where(side => NavMesh.SamplePosition(PlaceAt(table, side), out _, Slack, NavMesh.AllAreas));

    /// <summary>How many scientists can work at once, whoever works now. A small table offers all its sides, but only to one.</summary>
    public int Places => _standing.Sum(table => Mathf.Min(OpenSides(table).Count(), IsBig(table) ? 4 : 1));

    /// <summary>Places a scientist can take now.</summary>
    public List<(BaseBuilding table, int side)> FreePlaces()
    {
        List<SquadOrderRunner> workers = CharacterTaskManager.Instance.GetCharactersByRole(CharacterRoleType.Scientist)
            .Select(unit => unit.GetComponent<SquadOrderRunner>()).Where(runner => runner.Table).ToList();
        var free = new List<(BaseBuilding table, int side)>();
        foreach (BaseBuilding table in _standing)
            foreach (int side in OpenSides(table))
                if (!workers.Any(runner => runner.Table == table && (!IsBig(table) || runner.Side == side))) free.Add((table, side));
        return free;
    }
}
