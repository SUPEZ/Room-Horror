using UnityEngine;

/// <summary>The floor of the base in cells of one metre: machines and decor stand on it. Cells are counted from the south-west corner.</summary>
public static class BaseGrid
{
    public enum Place { Free, Outside, AtDoor, AtMaster, Taken }

    // Free floor kept in front of every exit and around the dungeon master, units walk there.
    private const float DoorWidth = 3f;
    private const float DoorDepth = 3f;
    private const float MasterMargin = 2f;

    public static Bounds Area => RoundManager.Instance.Base;
    public static Vector2Int Size => new Vector2Int(Mathf.RoundToInt(Area.size.x), Mathf.RoundToInt(Area.size.z));

    /// <summary>Centre of a square block on the floor, the cell is its south-west corner.</summary>
    public static Vector3 ToWorld(Vector2Int cell, int size) =>
        new Vector3(Area.min.x + cell.x + size * 0.5f, 0f, Area.min.z + cell.y + size * 0.5f);

    /// <summary>South-west cell of a block with its centre nearest to the point.</summary>
    public static Vector2Int FromWorld(Vector3 point, int size) =>
        new Vector2Int(Mathf.RoundToInt(point.x - Area.min.x - size * 0.5f), Mathf.RoundToInt(point.z - Area.min.z - size * 0.5f));

    /// <summary>Can a block stand here?</summary>
    /// <param name="moved">The thing that is being moved does not stand in its own way.</param>
    public static Place Check(Vector2Int cell, int size, BaseBuilding moved = null)
    {
        Vector2Int grid = Size;
        if (cell.x < 0 || cell.y < 0 || cell.x + size > grid.x || cell.y + size > grid.y) return Place.Outside;

        Vector3 center = ToWorld(cell, size) - Area.center;
        float half = size * 0.5f;
        float acrossX = Mathf.Abs(center.x) - half, acrossZ = Mathf.Abs(center.z) - half;
        const float touch = 0.01f; // a neighbour that only touches is not in the way
        if (acrossX < DoorWidth * 0.5f - touch && Mathf.Abs(center.z) + half > Area.extents.z - DoorDepth + touch) return Place.AtDoor;
        if (acrossZ < DoorWidth * 0.5f - touch && Mathf.Abs(center.x) + half > Area.extents.x - DoorDepth + touch) return Place.AtDoor;

        if (DungeonMaster.Current != null)
        {
            Bounds master = DungeonMaster.Current.Footprint;
            Vector3 toMaster = ToWorld(cell, size) - master.center;
            if (Mathf.Abs(toMaster.x) < master.extents.x + MasterMargin + half - touch && Mathf.Abs(toMaster.z) < master.extents.z + MasterMargin + half - touch) return Place.AtMaster;
        }

        var block = new RectInt(cell, Vector2Int.one * size);
        foreach (BaseBuilding other in BaseBuilding.All)
            if (other != moved && other.Cells.Overlaps(block)) return Place.Taken;
        return Place.Free;
    }

    public static string Describe(Place place)
    {
        switch (place)
        {
            case Place.Outside: return Loc.T("Здесь пола базы нет.");
            case Place.AtDoor: return Loc.T("Здесь проход к двери.");
            case Place.AtMaster: return Loc.T("Здесь племя кормит данж-мастера.");
            case Place.Taken: return Loc.T("Место занято.");
            default: return Loc.T("Место свободно.");
        }
    }
}
