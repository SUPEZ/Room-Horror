using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;

namespace GameModes
{
    /// <summary>
    /// Placing machines and decor on the grid of the base. A purchase is paid by the click on its place, so leaving the mode costs nothing.
    /// Without a purchase a click on a standing thing picks it up.
    /// </summary>
    public class BuilderMode : MonoBehaviour
    {
        /// <summary>A thing that waits for its place.</summary>
        public sealed class Plan
        {
            /// <summary>Name in Russian, the key for Loc.</summary>
            public string Title;
            public BaseBuilding Prefab;
            /// <summary>Null means the sprite of the prefab.</summary>
            public Sprite Sprite;
            /// <summary>The thing that is being moved, null for a purchase.</summary>
            public BaseBuilding Moved;
            /// <summary>Null for decor, it has no neighbours.</summary>
            public MachineType? Machine;
            /// <summary>Pays and places, false when it was refused.</summary>
            public Func<Vector2Int, bool> Build;
        }

        private const int CellPixels = 16;
        private const float GridHeight = 0.04f; // above the strips that mark walls on the floor
        private const int HiddenOnMinimap = 10;
        private static readonly Color Line = new Color(1f, 1f, 1f, 0.2f);
        private static readonly Color Blocked = new Color(1f, 0.25f, 0.2f, 0.45f);
        private static readonly Color Good = new Color(0.35f, 1f, 0.45f, 0.5f);
        private static readonly Color Bad = new Color(1f, 0.25f, 0.2f, 0.5f);

        private Plan _plan;
        private SpriteRenderer _grid;
        private SpriteRenderer _footprint;
        private GameObject _ghost;
        private SpriteRenderer[] _ghostPictures;
        private float _zoomBefore;

        /// <summary>The thing is under the pointer and waits for a click.</summary>
        public bool IsPlacing => _plan != null;
        /// <summary>What to write beside the thing under the pointer, null when there is nothing to say.</summary>
        public string Caption { get; private set; }
        public Vector3 CaptionPoint { get; private set; }
        /// <summary>Cell under the pointer, checks set it instead of the mouse.</summary>
        public Vector2Int Cell { get; set; }

        public void Begin(Plan plan)
        {
            CameraManager cameras = CameraManager.Instance;
            if (!cameras.IsFreeCameraActive) cameras.SetMode(CameraManager.CameraMode.FreeCamera);
            if (_zoomBefore <= 0f) _zoomBefore = cameras.mainCamera.orthographicSize;
            cameras.stateMachine.SetState(FreeCameraStateMachine.FreeCameraState.Builder);
            cameras.Show(BaseGrid.Area.center, BaseGrid.Area.extents.z * 0.8f); // the whole floor of the base is on the screen
            SetPlan(plan);
        }

        /// <summary>Picks a standing thing up, it stays where it is until the new place is clicked.</summary>
        public void Move(BaseBuilding building) => Begin(new Plan
        {
            Title = building.Title, Prefab = building, Moved = building, Machine = building.Machine, Build = cell =>
            {
                if (BaseGrid.Check(cell, building.Size, building) != BaseGrid.Place.Free) return false;
                building.MoveTo(cell);
                return true;
            }
        });

        public void Cancel()
        {
            if (enabled) CameraManager.Instance.stateMachine.SetState(FreeCameraStateMachine.FreeCameraState.Manipulator);
        }

        /// <summary>Places the thing on the current cell.</summary>
        public bool TryPlace()
        {
            if (_plan == null) return false;
            Vector3 place = BaseGrid.ToWorld(Cell, _plan.Prefab.Size);
            if (!_plan.Build(Cell))
            {
                Sound.Play(SoundId.UiError);
                return false;
            }
            Sound.Play(SoundId.BuildPlaced, place);
            Cancel();
            return true;
        }

        private void OnEnable()
        {
            if (_grid == null) CreateGrid();
            _grid.gameObject.SetActive(true);
            DrawGrid();
        }

        private void OnDisable()
        {
            SetPlan(null);
            if (_grid != null) _grid.gameObject.SetActive(false);
            var cameras = GetComponent<CameraManager>();
            cameras.Show(cameras.GetTargetPosition(), _zoomBefore);
            _zoomBefore = 0f;
        }

        private void Update()
        {
            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if (Input.GetKeyDown(KeyCode.Escape) || (Input.GetMouseButtonDown(1) && !overUi))
            {
                Cancel();
                return;
            }

            if (_plan == null)
            {
                PickUp(overUi);
                return;
            }

            if (!overUi && TryGetPointer(out Vector3 point)) Cell = BaseGrid.FromWorld(point, _plan.Prefab.Size);
            ShowPlace();
            if (Input.GetMouseButtonDown(0) && !overUi) TryPlace();
        }

        private void PickUp(bool overUi)
        {
            Caption = null;
            if (overUi || !CameraManager.Instance.PointerRaycast(out RaycastHit hit)) return;
            var building = hit.collider.GetComponentInParent<BaseBuilding>();
            if (building == null) return;

            Caption = Loc.F("{0}: щёлкните, чтобы переставить", Loc.T(building.Title));
            CaptionPoint = building.transform.position;
            if (Input.GetMouseButtonDown(0)) Move(building);
        }

        private void ShowPlace()
        {
            BaseGrid.Place place = BaseGrid.Check(Cell, _plan.Prefab.Size, _plan.Moved);
            bool good = place == BaseGrid.Place.Free;
            Vector3 position = BaseGrid.ToWorld(Cell, _plan.Prefab.Size);
            _footprint.transform.position = position + Vector3.up * (GridHeight + 0.01f);
            _footprint.color = good ? Good : Bad;
            _ghost.transform.position = position;
            foreach (SpriteRenderer picture in _ghostPictures) picture.color = good ? new Color(1f, 1f, 1f, 0.75f) : new Color(1f, 0.5f, 0.45f, 0.6f);

            CaptionPoint = position;
            Caption = $"{Loc.T(_plan.Title)}: {(good ? Loc.T("щёлкните, чтобы поставить") : BaseGrid.Describe(place))}";
            if (good && _plan.Machine is MachineType kind) Caption += NeighbourNote(kind);
        }

        /// <summary>Who will stand beside the thing, on a line of its own.</summary>
        private string NeighbourNote(MachineType kind)
        {
            var place = new RectInt(Cell, Vector2Int.one * _plan.Prefab.Size);
            IEnumerable<BaseBuilding> near = BaseBuilding.Neighbours(place, kind, _plan.Moved);
            // All tables are one neighbour: a machine that has a table already gets nothing from the second one.
            if (kind == MachineType.ScholarTable) near = near.Where(other => BaseBuilding.Neighbours(other.Cells, other.Machine.Value, _plan.Moved).All(its => its.Machine != kind));
            List<string> names = near.Select(other => Loc.T(other.Title)).ToList();
            if (names.Count == 0) return "";

            string list = string.Join(", ", names);
            // A table has no bonus of its own, it only makes its neighbours stronger.
            return "\n" + (kind == MachineType.ScholarTable ? Loc.F("Рядом: {0} (каждому +{1} %)", list, BaseBuilding.PerNeighbour)
                : Loc.F("Рядом: {0} (+{1} %)", list, names.Count * BaseBuilding.PerNeighbour));
        }

        private void SetPlan(Plan plan)
        {
            _plan = plan;
            Caption = null;
            if (_ghost != null) Destroy(_ghost);
            if (_footprint != null) _footprint.gameObject.SetActive(plan != null);
            if (plan == null) return;

            // Only the pictures of the thing, without its colliders and lights.
            _ghost = new GameObject("Ghost of " + plan.Title);
            var source = plan.Prefab.GetComponentInChildren<RotateTowardsCamera>(true).gameObject;
            Transform picture = Instantiate(source, _ghost.transform).transform;
            picture.localPosition = source.transform.localPosition;
            foreach (Light light in picture.GetComponentsInChildren<Light>()) light.enabled = false;
            _ghostPictures = picture.GetComponentsInChildren<SpriteRenderer>();
            foreach (SpriteRenderer part in _ghostPictures)
            {
                part.sharedMaterial = _grid.sharedMaterial;
                part.gameObject.layer = HiddenOnMinimap;
            }

            if (plan.Sprite != null) _ghostPictures[0].sprite = plan.Sprite;
            _footprint.transform.localScale = Vector3.one * plan.Prefab.Size;
            DrawGrid();
        }

        private void CreateGrid()
        {
            _grid = CreateFlatPicture("Building grid");
            _footprint = CreateFlatPicture("Place under the pointer");
            _footprint.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), Vector2.one * 0.5f, 4f);
            _footprint.gameObject.SetActive(false);
        }

        private static SpriteRenderer CreateFlatPicture(string name)
        {
            var picture = new GameObject(name) { layer = HiddenOnMinimap }.AddComponent<SpriteRenderer>();
            picture.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            return picture;
        }

        /// <summary>One picture of the whole floor: lines between cells, red hatching where nothing can stand.</summary>
        private void DrawGrid()
        {
            Vector2Int size = BaseGrid.Size;
            if (size.x <= 0 || size.y <= 0) return; // the base is not built yet

            if (_grid.sprite == null)
            {
                var texture = new Texture2D(size.x * CellPixels + 1, size.y * CellPixels + 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                _grid.sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.zero, CellPixels);
            }

            Texture2D picture = _grid.sprite.texture;
            var pixels = new Color[picture.width * picture.height];
            for (int y = 0; y < picture.height; y++)
                for (int x = 0; x < picture.width; x++)
                {
                    var cell = new Vector2Int(x / CellPixels, y / CellPixels);
                    bool line = x % CellPixels == 0 || y % CellPixels == 0;
                    bool hatch = (x + y) % 8 < 2;
                    pixels[y * picture.width + x] = line ? Line : hatch && IsBlocked(cell) ? Blocked : Color.clear;
                }

            picture.SetPixels(pixels);
            picture.Apply();
            _grid.transform.position = new Vector3(BaseGrid.Area.min.x, GridHeight, BaseGrid.Area.min.z);
        }

        private bool IsBlocked(Vector2Int cell) => BaseGrid.Check(cell, 1, _plan?.Moved) != BaseGrid.Place.Free;

        private static bool TryGetPointer(out Vector3 point)
        {
            Ray ray = CameraManager.Instance.mainCamera.ScreenPointToRay(Input.mousePosition);
            bool hits = new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float distance);
            point = ray.GetPoint(distance);
            return hits;
        }
    }
}
