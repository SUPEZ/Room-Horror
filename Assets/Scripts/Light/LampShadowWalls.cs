using System.Collections.Generic;
using UnityEngine;

/// <summary>Walls of the base and of the round as lines on the floor, for <see cref="LampShadows"/>.</summary>
public static class LampShadowWalls
{
    public struct Wall
    {
        public Vector2 From, To;
    }

    private const float Thickness = 0.3f;
    /// <summary>The edges of shadows are soft: walls that only touch let a thin ray through.</summary>
    private const float Overlap = Thickness + 0.05f;

    public static Wall[] Build(StagedDungeonGenerationManager generator)
    {
        var walls = new List<Wall>();
        RoundLayout layout = generator.Layout;
        var cells = new HashSet<Vector2Int>();
        var baseCells = new HashSet<Vector2Int>();
        foreach (Vector2Int cell in generator.BaseCells.allPositionsWithin) baseCells.Add(cell);
        cells.UnionWith(baseCells);
        if (layout != null)
        {
            cells.UnionWith(layout.Corridor);
            // The shadow of a wall between two rooms begins closer than that of an outer one: it would tell where a hidden room is.
            foreach (RoundLayout.Room room in layout.Rooms)
                if (room.Kind != RoundLayout.RoomKind.Hidden || layout.AreLinked(room.Door, room.Door + room.Outward)) cells.UnionWith(room.AllCells);
        }

        // Every border once: a cell looks up and to the right, and to the other two sides only when nobody lives there.
        foreach (Vector2Int direction in RoundLayout.Directions)
        {
            bool first = direction == Vector2Int.up || direction == Vector2Int.right;
            var along = new Vector2Int(Mathf.Abs(direction.y), Mathf.Abs(direction.x));
            var closed = new HashSet<Vector2Int>();
            foreach (Vector2Int cell in cells)
            {
                Vector2Int next = cell + direction;
                bool shared = cells.Contains(next);
                if (shared && !first) continue;
                bool linked = layout != null ? layout.AreLinked(cell, next) : shared;
                if (!linked) closed.Add(cell);
                else if (IsDoorway(cell, next))
                {
                    Vector2 middle = (Centre(cell) + Centre(next)) * 0.5f;
                    Add(middle + (Vector2)along * (1f + Overlap * 0.5f), 1f + Overlap);
                    Add(middle - (Vector2)along * (1f + Overlap * 0.5f), 1f + Overlap);
                }
            }

            foreach (Vector2Int cell in closed)
            {
                bool outside = !cells.Contains(cell + direction);
                if (Continues(cell - along)) continue;
                Vector2Int last = cell;
                while (Continues(last + along)) last += along;

                // The strip of an outer wall lies outside of the cell and belongs to the lit side.
                // It is longer only at an outer corner: elsewhere its end would stick out into the next cell. The other walls have to reach it.
                float before = !outside ? Overlap : cells.Contains(cell - along) ? 0f : Thickness, after = !outside ? Overlap : cells.Contains(last + along) ? 0f : Thickness;
                Vector2 middle = (Centre(cell) + Centre(last)) * 0.5f + (Vector2)direction * (1.5f + (outside ? Thickness : 0f)) + (Vector2)along * ((after - before) * 0.5f);
                Add(middle, 3f * ((last - cell).x + (last - cell).y + 1) + before + after);

                bool Continues(Vector2Int other) => closed.Contains(other) && cells.Contains(other + direction) != outside;
            }

            void Add(Vector2 middle, float length) => walls.Add(new Wall { From = middle - (Vector2)along * (length * 0.5f), To = middle + (Vector2)along * (length * 0.5f) });
        }
        return walls.ToArray();

        Vector2 Centre(Vector2Int cell)
        {
            Vector3 place = generator.CellToWorld(cell);
            return new Vector2(place.x, place.z);
        }

        bool IsDoorway(Vector2Int cell, Vector2Int next)
        {
            if (baseCells.Contains(cell) != baseCells.Contains(next)) return true;
            if (layout == null) return false;
            foreach (RoundLayout.Room room in layout.Rooms)
                if (room.Cells.Contains(cell) != room.Cells.Contains(next)) return true;
            return false;
        }
    }
}
