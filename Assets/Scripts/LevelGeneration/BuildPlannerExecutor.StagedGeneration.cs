using System;
using System.Collections.Generic;
using FIMSpace.Generating.Planning;
using UnityEngine;

namespace FIMSpace.Generating
{
    /// <summary>
    /// Project-side staged spawning API for BuildPlannerExecutor.
    /// Planner objects can be spawned in stages, and extra sections can be painted onto the same grid.
    /// </summary>
    public partial class BuildPlannerExecutor
    {
        private readonly HashSet<int> _stagedGeneratedPlannerIndices = new HashSet<int>();

        public bool IsStagedPlanReady =>
            generatingInstance != null &&
            generatingInstance.IsGeneratingDone &&
            GeneratedPreview != null &&
            !IsGenerating;

        public int StagedPlannerCount => generatingInstance != null
            ? generatingInstance.BasePlanners.Count
            : 0;

        public bool BeginStagedGenerationPreview()
        {
            if (BuildPlannerPreset == null)
            {
                Debug.LogError("[BuildPlannerExecutor] A BuildPlannerPreset is required for staged generation.", this);
                return false;
            }

            EnsureFieldsInitialization();
            ClearGenerated();
            _stagedGeneratedPlannerIndices.Clear();
            GeneratePreview();
            return true;
        }

        public void ClearStagedGeneration()
        {
            ClearGenerated();
            _stagedGeneratedPlannerIndices.Clear();
        }

        public int FindStagedPlannerIndex(string plannerName)
        {
            if (string.IsNullOrWhiteSpace(plannerName)) return -1;

            BuildPlannerPreset plan = generatingInstance != null ? generatingInstance : BuildPlannerPreset;
            if (plan == null || plan.BasePlanners == null) return -1;

            for (int i = 0; i < plan.BasePlanners.Count; i++)
            {
                FieldPlanner planner = plan.BasePlanners[i];
                if (planner == null) continue;

                string candidateName = planner.name.Replace("(Clone)", string.Empty).Trim();
                if (string.Equals(candidateName, plannerName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        public bool EnsureFourCenteredEdgeInstructions(string plannerName, int instructionId)
        {
            if (!IsStagedPlanReady) return false;

            int plannerIndex = FindStagedPlannerIndex(plannerName);
            if (plannerIndex < 0 || plannerIndex >= generatingInstance.BasePlanners.Count) return false;

            FieldPlanner planner = generatingInstance.BasePlanners[plannerIndex];
            if (planner == null || planner.LatestResult == null || planner.LatestChecker == null) return false;
            if (planner.LatestChecker.ChildPositionsCount == 0) return false;

            Vector3Int[] directions =
            {
                Vector3Int.forward,
                Vector3Int.right,
                Vector3Int.back,
                Vector3Int.left
            };

            FieldCell[] centeredEdgeCells = new FieldCell[directions.Length];

            for (int i = 0; i < directions.Length; i++)
            {
                centeredEdgeCells[i] = FindCenteredEdgeCell(planner.LatestChecker, directions[i]);
                if (centeredEdgeCells[i] == null) return false;
            }

            // The corridor planner adds its own door instruction to the nearest main-room
            // cell while creating the preview. Keeping it and then adding four centered
            // doors produces a fifth, usually off-center passage. For the main room this
            // method owns the complete set of door instructions, so replace that set
            // atomically while preserving instructions with other IDs.
            RemoveInstructionsWithId(planner.LatestResult, instructionId);

            for (int i = 0; i < directions.Length; i++)
            {
                AddInstructionIfMissing(
                    planner.LatestResult,
                    centeredEdgeCells[i],
                    directions[i],
                    instructionId);
            }

            return true;
        }

        /// <summary>Cell footprint of a planned room and the cell behind its centered doorway on the given side.</summary>
        public bool TryGetStagedExit(string plannerName, Vector3Int direction, out RectInt cells, out Vector2Int door)
        {
            cells = default;
            door = default;
            if (!TryGetPlannedRoom(plannerName, out FieldPlanner planner)) return false;

            FieldCell exit = FindCenteredEdgeCell(planner.LatestChecker, direction);
            if (exit == null) return false;

            Vector2Int min = Vector2Int.one * int.MaxValue;
            Vector2Int max = Vector2Int.one * int.MinValue;
            foreach (FieldCell cell in planner.LatestChecker.AllCells)
            {
                Vector2Int position = new Vector2Int(cell.Pos.x, cell.Pos.z);
                min = Vector2Int.Min(min, position);
                max = Vector2Int.Max(max, position);
            }

            cells = new RectInt(min, max - min + Vector2Int.one);
            door = new Vector2Int(exit.Pos.x, exit.Pos.z);
            return true;
        }

        /// <summary>World position of a cell on the grid of a planned room, floor level.</summary>
        public Vector3 StagedCellToWorld(string plannerName, Vector2Int cell)
        {
            return TryGetPlannedRoom(plannerName, out FieldPlanner planner)
                ? transform.TransformPoint(planner.LatestChecker.LocalToWorld(new Vector3(cell.x, 0f, cell.y)))
                : transform.position;
        }

        /// <summary>Paints an extra section on the grid and with the field setup of an already planned room.</summary>
        /// <returns>The section with all its tiles, null when there is no such room.</returns>
        public Transform PaintStagedSection(
            string plannerName,
            string sectionName,
            IEnumerable<Vector2Int> cells,
            List<SpawnInstructionGuide> instructions,
            int seed,
            Transform parent)
        {
            if (!TryGetPlannedRoom(plannerName, out FieldPlanner planner)) return null;

            GameObject section = new GameObject(sectionName);
            section.transform.SetParent(parent, false);
            section.transform.SetPositionAndRotation(
                transform.TransformPoint(planner.LatestChecker.RootPosition),
                transform.rotation * planner.LatestChecker.RootRotation);

            GridPainter painter = section.AddComponent<GridPainter>();
            painter.GenerateOnStart = false;
            painter.RandomSeed = false;
            painter.Seed = seed;
            painter.FieldPreset = planner.DefaultFieldSetup;
            foreach (Vector2Int cell in cells) painter.grid.AddCell(cell.x, 0, cell.y);
            painter.CellsInstructions = instructions;
            painter.SaveCells();
            painter.GenerateObjects();
            return section.transform;
        }

        private bool TryGetPlannedRoom(string plannerName, out FieldPlanner planner)
        {
            planner = null;
            if (!IsStagedPlanReady) return false;

            int plannerIndex = FindStagedPlannerIndex(plannerName);
            if (plannerIndex < 0) return false;

            planner = generatingInstance.BasePlanners[plannerIndex];
            return planner != null && planner.LatestChecker != null && planner.LatestChecker.ChildPositionsCount > 0;
        }

        public bool IsStagedPlannerGenerated(int plannerIndex)
        {
            if (_stagedGeneratedPlannerIndices.Contains(plannerIndex)) return true;

            if (BuildPlannerReferences == null) return false;
            for (int i = 0; i < BuildPlannerReferences.Count; i++)
            {
                BuildPlannerReference plannerReference = BuildPlannerReferences[i];
                if (plannerReference == null) continue;
                if (plannerReference.BuildPlannerIndex != plannerIndex) continue;

                _stagedGeneratedPlannerIndices.Add(plannerIndex);
                return true;
            }

            return false;
        }

        public bool TryGenerateStagedPlanner(string plannerName)
        {
            int plannerIndex = FindStagedPlannerIndex(plannerName);
            if (plannerIndex < 0)
            {
                Debug.LogError($"[BuildPlannerExecutor] Planner '{plannerName}' was not found in the generated layout.", this);
                return false;
            }

            return TryGenerateStagedPlanner(plannerIndex);
        }

        public bool TryGenerateStagedPlanner(int plannerIndex)
        {
            if (!IsStagedPlanReady)
            {
                Debug.LogWarning("[BuildPlannerExecutor] The staged layout is not ready yet.", this);
                return false;
            }

            if (generatingInstance == null || plannerIndex < 0 || plannerIndex >= generatingInstance.BasePlanners.Count)
            {
                Debug.LogError($"[BuildPlannerExecutor] Invalid staged planner index: {plannerIndex}.", this);
                return false;
            }

            if (IsStagedPlannerGenerated(plannerIndex))
            {
                Debug.LogWarning($"[BuildPlannerExecutor] Planner stage {plannerIndex} is already generated.", this);
                return true;
            }

            if (FlexibleGen)
            {
                Debug.LogError("[BuildPlannerExecutor] Staged generation currently requires FlexibleGen to be disabled.", this);
                return false;
            }

            FieldPlanner planner = generatingInstance.BasePlanners[plannerIndex];
            if (planner == null || planner.DontGenerateIt)
            {
                Debug.LogError($"[BuildPlannerExecutor] Planner stage {plannerIndex} is unavailable or disabled.", this);
                return false;
            }

            seedIteration = CalculateStagedSeedOffset(plannerIndex);
            GenerateStagedPlannerObjects(planner);
            _stagedGeneratedPlannerIndices.Add(plannerIndex);
            return true;
        }

        private void GenerateStagedPlannerObjects(FieldPlanner planner)
        {
            GenerateSingleStagedPlannerObject(planner);

            List<FieldPlanner> duplicates = planner.GetDuplicatesPlannersList();
            if (duplicates != null)
            {
                for (int i = 0; i < duplicates.Count; i++)
                    GenerateSingleStagedPlannerObject(duplicates[i]);
            }

            for (int i = 0; i < planner.GetSubFieldsCount; i++)
            {
                FieldPlanner subField = planner.GetSubField(i);
                if (subField == null || subField.DontGenerateIt) continue;
                if (subField.DefaultFieldSetup == null) subField.DefaultFieldSetup = planner.DefaultFieldSetup;
                GenerateSingleStagedPlannerObject(subField);
            }
        }

        private void GenerateSingleStagedPlannerObject(FieldPlanner planner)
        {
            if (planner == null || planner.DontGenerateIt) return;

            if (planner.FieldType == FieldPlanner.EFieldType.Prefab)
                InstantiatePrefabField(planner);
            else
                GenerateGridPainterWithPlanner(planner);
        }

        private int CalculateStagedSeedOffset(int targetPlannerIndex)
        {
            int offset = 0;

            for (int plannerIndex = 0; plannerIndex < targetPlannerIndex; plannerIndex++)
            {
                FieldPlanner planner = generatingInstance.BasePlanners[plannerIndex];
                if (planner == null || planner.DontGenerateIt) continue;

                offset += CountGridPaintersForStagedPlanner(planner);
            }

            return offset;
        }

        private int CountGridPaintersForStagedPlanner(FieldPlanner planner)
        {
            int count = planner.FieldType == FieldPlanner.EFieldType.Prefab ? 0 : 1;

            List<FieldPlanner> duplicates = planner.GetDuplicatesPlannersList();
            if (duplicates != null)
            {
                for (int i = 0; i < duplicates.Count; i++)
                {
                    FieldPlanner duplicate = duplicates[i];
                    if (duplicate == null || duplicate.DontGenerateIt) continue;
                    if (duplicate.FieldType != FieldPlanner.EFieldType.Prefab) count++;
                }
            }

            for (int i = 0; i < planner.GetSubFieldsCount; i++)
            {
                FieldPlanner subField = planner.GetSubField(i);
                if (subField == null || subField.DontGenerateIt) continue;
                if (subField.FieldType != FieldPlanner.EFieldType.Prefab) count++;
            }

            return count;
        }

        private FieldCell FindCenteredEdgeCell(Checker.CheckerField3D checker, Vector3Int direction)
        {
            int minX = int.MaxValue;
            int maxX = int.MinValue;
            int minY = int.MaxValue;
            int maxY = int.MinValue;
            int minZ = int.MaxValue;
            int maxZ = int.MinValue;

            for (int i = 0; i < checker.AllCells.Count; i++)
            {
                Vector3Int position = checker.AllCells[i].Pos;
                minX = Mathf.Min(minX, position.x);
                maxX = Mathf.Max(maxX, position.x);
                minY = Mathf.Min(minY, position.y);
                maxY = Mathf.Max(maxY, position.y);
                minZ = Mathf.Min(minZ, position.z);
                maxZ = Mathf.Max(maxZ, position.z);
            }

            float middleX = (minX + maxX) * 0.5f;
            float middleY = (minY + maxY) * 0.5f;
            float middleZ = (minZ + maxZ) * 0.5f;
            FieldCell bestCell = null;
            float bestDistance = float.MaxValue;

            for (int i = 0; i < checker.AllCells.Count; i++)
            {
                FieldCell candidate = checker.AllCells[i];
                Vector3Int position = candidate.Pos;

                bool onEdge =
                    direction.x > 0 ? position.x == maxX :
                    direction.x < 0 ? position.x == minX :
                    direction.z > 0 ? position.z == maxZ :
                    position.z == minZ;

                if (!onEdge) continue;

                float perpendicularDistance = direction.x != 0
                    ? Mathf.Abs(position.z - middleZ)
                    : Mathf.Abs(position.x - middleX);
                float distance = perpendicularDistance + Mathf.Abs(position.y - middleY);

                if (distance >= bestDistance) continue;
                bestDistance = distance;
                bestCell = candidate;
            }

            return bestCell;
        }

        private void AddInstructionIfMissing(PlannerResult result, FieldCell cell, Vector3Int direction, int instructionId)
        {
            for (int i = 0; i < result.CellsInstructions.Count; i++)
            {
                SpawnInstructionGuide existing = result.CellsInstructions[i];
                if (existing == null) continue;
                if (existing.Id == instructionId && existing.pos == cell.Pos) return;
            }

            SpawnInstructionGuide instruction = new SpawnInstructionGuide
            {
                pos = cell.Pos,
                HelperCellRef = cell,
                rot = Quaternion.LookRotation((Vector3)direction),
                WorldRot = false,
                Id = instructionId,
                UseDirection = true
            };

            result.CellsInstructions.Add(instruction);
        }

        private void RemoveInstructionsWithId(PlannerResult result, int instructionId)
        {
            if (result == null || result.CellsInstructions == null) return;

            for (int i = result.CellsInstructions.Count - 1; i >= 0; i--)
            {
                SpawnInstructionGuide instruction = result.CellsInstructions[i];
                if (instruction != null && instruction.Id == instructionId)
                    result.CellsInstructions.RemoveAt(i);
            }
        }
    }
}
