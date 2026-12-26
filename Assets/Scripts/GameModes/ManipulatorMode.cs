using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using GameResources;
using MoreMountains.TopDownEngine;

namespace GameModes
{
    /// <summary>
    /// Manipulator mode - allows selecting and commanding NPCs/troops
    /// Handles unit selection, decision registration, and work assignment
    /// </summary>
    public class ManipulatorMode : MonoBehaviour
    {
        [Header("Selection Settings")]
        [Tooltip("Layer mask for selectable units")]
        [SerializeField] private LayerMask _selectableLayerMask;
        
        [Tooltip("Selection box line renderer prefab")]
        [SerializeField] private LineRenderer _selectionBoxPrefab;
        
        [Tooltip("Selected unit highlight material")]
        [SerializeField] private Material _selectionHighlightMaterial;

        [Header("Selection Visuals")]
        [Tooltip("Color for selection box")]
        [SerializeField] private Color _selectionBoxColor = Color.cyan;

        [Min(1f)]
        [SerializeField] private float _dragThreshold = 8f;

        // Current selection
        private List<GameObject> _selectedUnits = new List<GameObject>();
        private bool _isBoxSelecting = false;
        private Vector3 _boxSelectStart;
        private LineRenderer _selectionBoxRenderer;

        // Camera reference
        private Camera _mainCamera;

        public IReadOnlyList<GameObject> SelectedUnits => _selectedUnits;
        public event Action SelectionChanged;
        /// <summary>Right click on a tribesman.</summary>
        public event Action<CharacterRoleProfile> UnitMenuRequested;
        /// <summary>Right click on a machine or decor.</summary>
        public event Action<BaseBuilding> BuildingMenuRequested;
        /// <summary>Right click on an enemy while nobody is selected: the selected ones attack it at once.</summary>
        public event Action<Health> EnemyMenuRequested;

        private CharacterProvider _lastClicked;
        private bool _tracking;
        private string _feedback;
        private float _feedbackUntil;
        public int LastAcceptedOrderCount { get; private set; }

        public bool IsBoxSelecting => _isBoxSelecting;
        /// <summary>Rubber band in screen pixels.</summary>
        public Rect SelectionBox => BuildScreenSelectionRect(_boxSelectStart, Input.mousePosition);
        /// <summary>Result of the last order while it is fresh, otherwise null.</summary>
        public string Feedback => Time.unscaledTime < _feedbackUntil ? _feedback : null;

        public CharacterProvider PreferredCharacter
        {
            get
            {
                if (_lastClicked != null && _lastClicked.CanBeControlled && _selectedUnits.Contains(_lastClicked.gameObject)) return _lastClicked;
                foreach (var unit in CharactersCoordinator.Instance.AllCharacters)
                    if (unit != null && unit.CanBeControlled && _selectedUnits.Contains(unit.gameObject)) return unit;
                return null;
            }
        }

        private void Awake()
        {
            _mainCamera = Camera.main;
            
            // Create selection box renderer
            if (_selectionBoxPrefab != null)
            {
                _selectionBoxRenderer = Instantiate(_selectionBoxPrefab, transform);
                _selectionBoxRenderer.gameObject.SetActive(false);
                _selectionBoxRenderer.startColor = _selectionBoxColor;
                _selectionBoxRenderer.endColor = _selectionBoxColor;
            }
        }

        private void OnEnable()
        {
            Debug.Log("[ManipulatorMode] Enabled - Click to select units, Drag to box select");
        }

        private void OnDisable()
        {
            _tracking = _isBoxSelecting = false;
            if (_selectionBoxRenderer != null)
            {
                _selectionBoxRenderer.gameObject.SetActive(false);
            }
        }

        private void Update()
        {
            if (_mainCamera == null) _mainCamera = Camera.main;
            if (_mainCamera == null) return;
            if (_selectedUnits.RemoveAll(unit => unit == null || !unit.activeInHierarchy) > 0)
            {
                if (_lastClicked == null || !_selectedUnits.Contains(_lastClicked.gameObject)) _lastClicked = null;
                NotifySelectionChanged();
            }
            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if (overUi && !_tracking)
            {
                if (Input.GetMouseButtonDown(1))
                    Debug.LogWarning($"[SquadOrder] Right click ignored because the pointer is over UI. Selected: {_selectedUnits.Count}.", this);
                return;
            }
            // A rubber band that was started in the level goes on over the windows.
            HandleSelectionInput();
            if (Input.GetMouseButtonDown(1) && !overUi)
            {
                Debug.Log($"[SquadOrder] Right click received at screen position {Input.mousePosition}. Selected: {_selectedUnits.Count}.", this);
                if (OpenMenuAtPointer() || SendWorkerToPointer() || SendFightersToPointer()) return;
                if (_selectedUnits.Count > 0) OrderAtPointer();
                else Debug.LogWarning("[SquadOrder] Command ignored because no units are selected.", this);
            }
        }

        /// <summary>
        /// Handle mouse input for unit selection
        /// </summary>
        private void HandleSelectionInput()
        {
            if (_mainCamera == null) return;

            // Left mouse button down - start selection
            if (Input.GetMouseButtonDown(0))
            {
                _tracking = true;
                _boxSelectStart = Input.mousePosition;
                _isBoxSelecting = false;
            }

            if (!_tracking) return;
            // Left mouse button held - check for box selection
            if (Input.GetMouseButton(0))
            {
                var dragDelta = (Vector2)Input.mousePosition - (Vector2)_boxSelectStart;
                if (dragDelta.sqrMagnitude >= _dragThreshold * _dragThreshold && !_isBoxSelecting)
                {
                    _isBoxSelecting = true;
                }
            }

            // Left mouse button up - complete selection
            if (Input.GetMouseButtonUp(0))
            {
                _tracking = false;
                if (_isBoxSelecting)
                {
                    PerformBoxSelection();
                    _isBoxSelecting = false;
                    if (_selectionBoxRenderer != null)
                    {
                        _selectionBoxRenderer.gameObject.SetActive(false);
                    }
                }
                else
                {
                    PerformClickSelection();
                }
            }
        }

        /// <summary>
        /// Perform box selection
        /// </summary>
        private void PerformBoxSelection()
        {
            if (!IsAdditiveSelection())
            {
                ClearSelection();
            }

            Rect selectionRect = BuildScreenSelectionRect(_boxSelectStart, Input.mousePosition);

            // Find all selectable objects
            foreach (var provider in CharactersCoordinator.Instance.AllCharacters)
            {
                if (provider == null || !provider.CanBeControlled) continue;
                var unit = provider.gameObject;
                Vector3 screenPos = _mainCamera.WorldToScreenPoint(unit.transform.position);
                if (screenPos.z > 0f && ScreenSelectionContains(selectionRect, screenPos))
                {
                    AddToSelection(unit);
                }
            }

            Debug.Log($"[ManipulatorMode] Box selected {_selectedUnits.Count} units");
        }

        /// <summary>
        /// Perform single click selection
        /// </summary>
        private void PerformClickSelection()
        {
            if (CameraManager.Instance.PointerRaycast(out RaycastHit hit, _selectableLayerMask.value == 0 ? Physics.DefaultRaycastLayers : _selectableLayerMask.value))
            {
                if (!IsAdditiveSelection())
                {
                    ClearSelection();
                }

                var provider = hit.collider.GetComponentInParent<CharacterProvider>();
                if (provider != null && provider.CanBeControlled)
                {
                    _lastClicked = provider;
                    AddToSelection(provider.gameObject);
                }

                var master = hit.collider.GetComponentInParent<DungeonMaster>();
                if (master != null) master.Click();

                var find = hit.collider.GetComponentInParent<RoundFind>();
                if (find != null)
                {
                    string advice = find.Click();
                    if (advice != null) Tell(advice);
                }

                var place = hit.collider.GetComponentInParent<RoundPlace>();
                if (place != null) place.Click();

                if (hit.collider.GetComponentInParent<FragileWall>()) Tell(Loc.T("Хрупкая стена: её сломает воин или броневой, щёлкните правой"), 5f);

                var enemy = hit.collider.GetComponentInParent<EnemyKind>();
                if (enemy != null && IsSeen(enemy)) Tell(Loc.F("{0}: {1}", Loc.T(enemy.Title), Loc.T(enemy.Habit)), 5f);
            }
            else
            {
                if (!IsAdditiveSelection())
                {
                    ClearSelection();
                }
            }
        }

        public void SelectTribe()
        {
            ClearSelection();
            foreach (var unit in CharactersCoordinator.Instance.AllCharacters)
                if (unit != null && unit.CanBeControlled) AddToSelection(unit.gameObject);
        }

        /// <summary>Selects one unit instead of everything selected before.</summary>
        public void Select(GameObject unit)
        {
            ClearSelection();
            AddToSelection(unit);
        }

        /// <summary>
        /// Add unit to selection
        /// </summary>
        private void AddToSelection(GameObject unit)
        {
            if (unit != null && !_selectedUnits.Contains(unit))
            {
                _selectedUnits.Add(unit);
                Sound.Play(SoundId.UnitSelect);
                NotifySelectionChanged();
            }
        }

        public void RemoveFromSelection(GameObject unit)
        {
            if (unit == null || !_selectedUnits.Remove(unit)) return;
            if (_lastClicked != null && _lastClicked.gameObject == unit) _lastClicked = null;
            NotifySelectionChanged();
        }

        public void SetPrimarySelection(GameObject unit)
        {
            if (unit == null || !_selectedUnits.Contains(unit)) return;
            var provider = unit.GetComponent<CharacterProvider>();
            if (provider == null || !provider.CanBeControlled || provider == _lastClicked) return;
            _lastClicked = provider;
            NotifySelectionChanged();
        }

        /// <summary>
        /// Clear all selected units
        /// </summary>
        public void ClearSelection()
        {
            if (_selectedUnits.Count == 0 && _lastClicked == null) return;
            _lastClicked = null;
            _selectedUnits.Clear();
            NotifySelectionChanged();
        }

        private void NotifySelectionChanged() => SelectionChanged?.Invoke();

        public static Rect BuildScreenSelectionRect(Vector2 start, Vector2 end) => new Rect(
            Mathf.Min(start.x, end.x),
            Mathf.Min(start.y, end.y),
            Mathf.Abs(start.x - end.x),
            Mathf.Abs(start.y - end.y));

        public static bool ScreenSelectionContains(Rect selectionRect, Vector2 screenPoint) =>
            screenPoint.x >= selectionRect.xMin && screenPoint.x <= selectionRect.xMax &&
            screenPoint.y >= selectionRect.yMin && screenPoint.y <= selectionRect.yMax;

        private static bool IsAdditiveSelection() =>
            Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        // One that has walked back into the fog is not: the click must not tell about it.
        private static bool IsSeen(Component enemy) => FogOfWar.Current.IsOpen(enemy.transform.position);

        private bool OpenMenuAtPointer()
        {
            if (!CameraManager.Instance.PointerRaycast(out RaycastHit hit)) return false;

            var building = hit.collider.GetComponentInParent<BaseBuilding>();
            if (building != null) BuildingMenuRequested?.Invoke(building);

            var provider = hit.collider.GetComponentInParent<CharacterProvider>();
            bool isUnit = provider != null && provider.CanBeControlled;
            if (isUnit) UnitMenuRequested?.Invoke(provider.GetComponent<CharacterRoleProfile>());

            var enemy = hit.collider.GetComponentInParent<EnemyKind>();
            bool isEnemy = enemy != null && _selectedUnits.Count == 0 && IsSeen(enemy);
            if (isEnemy) EnemyMenuRequested?.Invoke(enemy.GetComponent<Health>());
            return building != null || isUnit || isEnemy;
        }

        // The player clicks a resource without looking for a worker first. Selected workers get the usual order.
        private bool SendWorkerToPointer()
        {
            static bool Gathers(CharacterRoleProfile unit) => unit.CanAcceptTask(CharacterTaskType.GatherResources);

            if (!CameraManager.Instance.PointerRaycast(out RaycastHit hit)) return false;
            ResourceNode node = PileAtPointer(hit);
            if (!node || _selectedUnits.Any(unit => unit && unit.TryGetComponent(out CharacterRoleProfile profile) && Gathers(profile))) return false;

            List<CharacterRoleProfile> workers = CharacterTaskManager.Instance.RegisteredCharacters.Where(unit => Gathers(unit) && unit.IsAiControlled).ToList();
            int sent = workers.Count(unit => unit.GetComponent<SquadOrderRunner>().Node == node);
            if (sent >= node.MaxWorkers) Refuse(Loc.F("Места заняты, рабочих здесь: {0}", sent));
            else if (!SendNearest(workers.Where(unit => unit.GetComponent<SquadOrderRunner>().Node != node), node.transform.position, runner => runner.TryGather(node)))
                Refuse(Loc.T(workers.Count == 0 ? "Свободных рабочих нет" : sent == workers.Count ? "Все рабочие уже здесь" : "Послать некого: дойти сюда никто не может"));
            return true;
        }

        // A pile is drawn wider than the box units walk around.
        private ResourceNode PileAtPointer(RaycastHit hit)
        {
            var pile = hit.collider.GetComponentInParent<ResourceNode>();
            if (pile || hit.collider.GetComponentInParent<Health>()) return pile; // an enemy behind the edge of a pile matters more
            Ray ray = _mainCamera.ScreenPointToRay(Input.mousePosition);
            return FindObjectsByType<ResourceNode>(FindObjectsSortMode.None).Where(node => node.IsDrawnAt(ray, hit.point))
                .OrderBy(node => Vector3.Dot(node.transform.position, ray.direction)).FirstOrDefault();
        }

        // The selected fighters go to a fragile wall all together, without them the nearest one of the tribe goes.
        private bool SendFightersToPointer()
        {
            static bool Fights(CharacterRoleProfile unit) => TribeBehavior.IsFighter(unit.Role);

            if (!CameraManager.Instance.PointerRaycast(out RaycastHit hit)) return false;
            var wall = hit.collider.GetComponentInParent<FragileWall>();
            if (!wall) return false;

            List<CharacterRoleProfile> chosen = _selectedUnits.Where(unit => unit && unit.TryGetComponent(out CharacterRoleProfile profile) && Fights(profile)).Select(unit => unit.GetComponent<CharacterRoleProfile>()).ToList();
            if (chosen.Count > 0)
            {
                ReportOrder(chosen.Count(unit => unit.GetComponent<SquadOrderRunner>().TryBreak(wall)), chosen.Count);
                return true;
            }

            List<CharacterRoleProfile> fighters = CharacterTaskManager.Instance.RegisteredCharacters.Where(Fights).ToList();
            if (!SendNearest(fighters, wall.transform.position, runner => runner.TryBreak(wall)))
                Refuse(Loc.T(fighters.Count == 0 ? "Стену сломает только воин или броневой, а их нет" : "Послать некого: дойти сюда никто не может"));
            else if (_selectedUnits.Count > 0) Tell(Loc.F("{0}. Стены ломают только воины и броневые", Feedback), 5f);
            return true;
        }

        /// <summary>The nearest of these tribesmen gets the order, one without an order of the player first. The selection stays.</summary>
        public bool SendNearest(IEnumerable<CharacterRoleProfile> units, Vector3 place, Func<SquadOrderRunner, bool> order)
        {
            foreach (CharacterRoleProfile unit in units.Where(unit => unit.IsAiControlled && unit.Character.CharacterHealth.CurrentHealth > 0f)
                .OrderByDescending(unit => unit.GetComponent<SquadOrderRunner>().ActsItself).ThenBy(unit => (unit.transform.position - place).sqrMagnitude).ToList())
            {
                var runner = unit.GetComponent<SquadOrderRunner>();
                if (!runner.CanReach(place) || !order(runner)) continue;
                Tell(Loc.F("Послан: {0}", unit.DisplayName));
                Sound.Play(SoundId.OrderAccepted);
                return true;
            }
            return false;
        }

        /// <summary>Why an order is not carried out.</summary>
        public void Refuse(string reason)
        {
            Tell(reason);
            Sound.Play(SoundId.UiError);
        }

        /// <summary>The card of the unit in the squad window opens the same menu.</summary>
        public void RequestMenu(CharacterRoleProfile unit) => UnitMenuRequested?.Invoke(unit);

        /// <summary>Shows a short message in the squad window.</summary>
        public void Tell(string text, float seconds = 3f)
        {
            _feedback = text;
            _feedbackUntil = Time.unscaledTime + seconds;
        }

        /// <summary>Answer to an order of the player: a line in the squad window and a sound.</summary>
        public void ReportOrder(int accepted, int asked, string refused = null)
        {
            Tell(accepted > 0 || refused == null ? Loc.F("Приказ принят: {0} из {1}", accepted, asked) : refused);
            Sound.Play(accepted > 0 ? SoundId.OrderAccepted : SoundId.UiError);
        }

        /// <summary>The units that get an order from the menu of a unit: the selected ones of its role, or only the unit.</summary>
        public List<CharacterRoleProfile> UnitsLike(CharacterRoleProfile unit)
        {
            var units = new List<CharacterRoleProfile>();
            if (_selectedUnits.Contains(unit.gameObject))
                foreach (GameObject selected in _selectedUnits)
                    if (selected && selected.TryGetComponent(out CharacterRoleProfile profile) && profile.Role == unit.Role) units.Add(profile);
            if (units.Count == 0) units.Add(unit);
            return units;
        }

        private void OrderAtPointer()
        {
            if (!CameraManager.Instance.PointerRaycast(out var hit))
            {
                Debug.LogWarning($"[SquadOrder] Pointer ray hit nothing at screen position {Input.mousePosition}.", this);
                ReportOrder(0, _selectedUnits.Count); // the answer of a floor nobody can reach: a click must not tell where a hidden room is
                return;
            }

            Debug.Log($"[SquadOrder] Pointer hit '{hit.collider.name}' on layer {hit.collider.gameObject.layer} at {hit.point}, distance {hit.distance:0.00}, normal {hit.normal}.", hit.collider);
            var health = hit.collider.GetComponentInParent<Health>();
            ResourceNode resource = PileAtPointer(hit);
            if (health && health.gameObject.layer == SquadOrderRunner.HostileLayer)
            {
                Debug.Log($"[SquadOrder] Classified as attack command for '{health.name}'.", health);
                if (IsSeen(health)) Dispatch(hit.point, null, health);
                else OrderMoveTo(health.transform.position); // the player sees only dark floor there
            }
            else if (resource)
            {
                Debug.Log($"[SquadOrder] Classified as gather command for '{resource.name}'.", resource);
                Dispatch(hit.point, resource, null);
            }
            else if (hit.collider.GetComponentInParent<DungeonMaster>())
            {
                Debug.Log("[SquadOrder] Classified as return command.", hit.collider);
                Dispatch(hit.point, null, null, true);
            }
            else if (hit.collider.GetComponentInParent<RoundFind>())
            {
                // The side of a cage is not a floor, but the player means the cage.
                OrderMoveTo(hit.collider.GetComponentInParent<RoundFind>().transform.position);
            }
            else if (hit.collider.GetComponentInParent<RoundPlace>())
            {
                OrderMoveTo(hit.collider.GetComponentInParent<RoundPlace>().transform.position);
            }
            else if (!hit.collider.GetComponentInParent<CharacterProvider>() && hit.normal.y > 0.5f)
            {
                Debug.Log($"[SquadOrder] Classified as move command to {hit.point}.", hit.collider);
                OrderMoveTo(hit.point);
            }
            else
            {
                Debug.LogWarning($"[SquadOrder] Hit was not a valid command target. Character: {hit.collider.GetComponentInParent<CharacterProvider>() != null}, upward normal: {hit.normal.y:0.00}.", hit.collider);
            }
        }

        public void OrderMoveTo(Vector3 position) => Dispatch(position, null, null);

        /// <summary>Sends the selected units to the dungeon master.</summary>
        public void OrderReturn() => Dispatch(Vector3.zero, null, null, true);

        private void Dispatch(Vector3 point, ResourceNode resource, Health enemy, bool toDungeonMaster = false)
        {
            string orderName = enemy ? "Attack" : resource ? "Gather" : toDungeonMaster ? "Return" : "Move";
            Debug.Log($"[SquadOrder] Dispatching {orderName} to {_selectedUnits.Count} unit(s). Requested point: {point}.", this);
            int accepted = 0;
            for (int i = 0; i < _selectedUnits.Count; i++)
            {
                var unit = _selectedUnits[i];
                if (!unit)
                {
                    Debug.LogWarning($"[SquadOrder] Unit at selection index {i} is missing and cannot receive {orderName}.", this);
                    continue;
                }
                if (!unit.TryGetComponent<SquadOrderRunner>(out var runner))
                {
                    runner = unit.AddComponent<SquadOrderRunner>();
                    Debug.Log($"[SquadOrder] Added SquadOrderRunner to '{unit.name}'.", unit);
                }
                bool ok;
                if (enemy) ok = runner.TryAttack(enemy);
                else if (resource) ok = runner.TryGather(resource);
                else if (toDungeonMaster) ok = runner.TryReturn();
                else
                {
                    float angle = i * 2.4f;
                    var offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * Mathf.Sqrt(i) * 1.35f;
                    ok = runner.TryMove(point + offset);
                    if (!ok && offset.sqrMagnitude > 0f) ok = runner.TryMove(point);
                }
                if (ok)
                {
                    accepted++;
                    Debug.Log($"[SquadOrder] {orderName} accepted by '{unit.name}'.", unit);
                }
                else Debug.LogWarning($"[SquadOrder] {orderName} rejected by '{unit.name}'. See the preceding SquadOrderRunner warning for the reason.", unit);
            }
            LastAcceptedOrderCount = accepted;
            ReportOrder(accepted, _selectedUnits.Count);
            Debug.Log($"[SquadOrder] {orderName} result: accepted {accepted}/{_selectedUnits.Count}.", this);
        }
    }
}

