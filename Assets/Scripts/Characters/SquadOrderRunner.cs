using System.Collections.Generic;
using GameResources;
using MoreMountains.Tools;
using MoreMountains.TopDownEngine;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Carries out the orders of one unit. Tribesmen get orders from the player, hostile crates have none:
/// they stand at their post and fight what they see. Everyone fights, damage differs.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Character))]
public class SquadOrderRunner : MonoBehaviour
{
    // Physics layers of the two sides and of the walls between them.
    public const int TribeLayer = 9;
    public const int HostileLayer = 13;
    private const int WallLayer = 7;
    public const int WallMask = 1 << WallLayer;

    private const float MeleeRange = 1.8f;
    // The unit pivot is 0.35 above the NavMesh and the engine measures in 3D: this is about 0.28 on the floor.
    private const float WaypointRadius = 0.45f;
    private const float PassedWaypointRadius = 1f;
    private const int MaxCorners = 64;
    private const float ThinkInterval = 0.4f;
    private const float StallTimeout = 6f;
    private const float CrowdedRadius = 1.5f; // somebody may already stand at the destination, so near is near enough
    private const float BlockedTime = 0.5f;
    private const float NextNodeRadius = 12f;
    private const float LookTime = 3f; // of a scientist at a wall
    // A medic heals within 5 m. Two borders: with one it would walk to and fro behind a patient who moves.
    private const float BesideRadius = 3f;
    private const float FollowRadius = 4f;
    private const float WoundedShare = 1f / 3f; // at 150 cells a warrior without upgrades survives two more blows, it needs about that long to break away

    public enum Order
    {
        None, Move, Gather, Attack, Return, Explore,
        /// <summary>A scientist at a table.</summary>
        Work,
        /// <summary>A scientist looks at the walls of the dungeon.</summary>
        Inspect,
        /// <summary>A medic stays beside a wounded tribesman until it is whole.</summary>
        Heal
    }

    [SerializeField, Min(1), Tooltip("Damage of one hit, tribesmen get it from their role")] private float _damage = 5f;
    [SerializeField, Min(0f), Tooltip("An idle or working unit attacks enemies it sees within this distance")] private float _sightRadius = 8f;
    [SerializeField, Min(0.5f), Tooltip("Metres to the enemy it can hit")] private float _attackRange = MeleeRange;
    [SerializeField, Min(0.1f), Tooltip("How many times more often it hits than its weapon does")] private float _pace = 1f;

    private static readonly Collider[] Seen = new Collider[32];

    private Character _character;
    private CharacterController _body;
    private CharacterRoleProfile _profile;
    private CharacterPathfinder3D _path;
    private CharacterHandleWeapon _weapon;
    private CharacterMovement _movement;
    private AIBrain _brain;
    private bool _restoreBrain;
    private Weapon _tunedWeapon;
    private float _weaponPeriod; // seconds between two blows without the pace
    private bool _shoots; // the weapon has no blow of its own: a ball and a blast are stopped by walls
    private Health _enemy;
    private Health _blocker; // the nearest enemy when the unit cannot get to its own one
    private bool _onItsOwn; // the fight was started by the unit itself, not by the player
    private Vector3 _post;
    private Vector3? _leftPost; // a wounded fighter has left it and comes back to it whole
    private ResourceNode _node;
    private Vector3 _nodePosition;
    private ResourceType _nodeType;
    private bool _unloading;
    private bool _exploring;  // an exploring unit goes on after a fight
    private bool _prospecting; // a worker looks for the next resource when the last one is empty
    private Vector3 _destination;
    private float _nextThink;
    private float _nextLook;
    private Vector3 _progressPosition;
    private float _progressTime;
    private float _nextRepath;
    private NavMeshPath _probe;

    /// <summary>What the unit is doing now.</summary>
    public Order Current { get; private set; }

    /// <summary>Whom it attacks now, null when it does not fight.</summary>
    public Health Target => _enemy;

    /// <summary>Whom it hits: its target, or the one beside it when it cannot get to the target. An ambush can close the corridor, the unit would only stand there and be beaten.</summary>
    public Health Victim => !IsInReach(_enemy) && IsInReach(_blocker) ? _blocker : _enemy;

    /// <summary>The table a scientist works at or walks to, null when it does something else.</summary>
    public BaseBuilding Table { get; private set; }

    /// <summary>The side of the table, see ScholarTables.PlaceAt.</summary>
    public int Side { get; private set; }

    /// <summary>Whom a medic heals or walks to, null when it does something else.</summary>
    public CharacterRoleProfile Patient { get; private set; }

    /// <summary>What a scout was sent to take. Null when it does something else, and as soon as the tribe has got it.</summary>
    public RoundFind Find { get; private set; }

    /// <summary>A scientist has come to its place at the table or at the wall, a medic to its patient.</summary>
    public bool IsInPlace { get; private set; }

    /// <summary>A scientist has looked at its wall long enough. It stays there until it gets the next one: without the order it would not explore for that moment.</summary>
    public bool HasLooked { get; private set; }

    /// <summary>The order came from Automation. Any other order takes the mark away.</summary>
    public bool IsAutomatic { get; set; }

    /// <summary>It carries out no order of the player: it is idle, the automation leads it, it has started the fight itself or goes back to its post after it.</summary>
    public bool ActsItself => Current == Order.None || IsAutomatic || _onItsOwn;

    /// <summary>It was sent to this enemy, it has not started the fight itself.</summary>
    public bool IsSentTo(Health enemy) => Current == Order.Attack && !_onItsOwn && _enemy == enemy;

    /// <summary>A warrior or a guard from a third of its health until it is whole again: with one border it would leave a medic at once and come back after the next blow.</summary>
    public bool MustHeal { get; private set; }

    /// <summary>A scout, when the tribe has learnt it.</summary>
    public bool CanHide => _profile && _profile.Role == CharacterRoleType.Scout && Upgrades.Has(UpgradeType.Stealth);

    /// <summary>On its way into the fog, or to a find and home with the automation: nobody chooses it as a target and it starts no fights.</summary>
    public bool IsHidden => (Current == Order.Explore || IsAutomatic && (Current == Order.Return || Find)) && CanHide;

    /// <summary>A unit that has started a fight itself follows its enemy so far from its post.</summary>
    public float ChaseRadius => _sightRadius * 2f;

    public float Damage
    {
        get => _damage;
        set
        {
            _damage = value;
            TuneWeapon();
        }
    }

    private int EnemyMask => 1 << (gameObject.layer == HostileLayer ? TribeLayer : HostileLayer);

    private bool Available => isActiveAndEnabled && _character.CharacterType == Character.CharacterTypes.AI
        && (!_character.CharacterHealth || _character.CharacterHealth.CurrentHealth > 0);

    private void Awake()
    {
        _probe = new NavMeshPath();
        _character = GetComponent<Character>();
        _body = GetComponent<CharacterController>();
        _profile = GetComponent<CharacterRoleProfile>();
        _path = _character.FindAbility<CharacterPathfinder3D>();
        _weapon = _character.FindAbility<CharacterHandleWeapon>();
        _movement = _character.FindAbility<CharacterMovement>();
        _brain = GetComponent<AIBrain>();
        if (_path) _path.DistanceToWaypointThreshold = WaypointRadius;
    }

    private void Start() => _post = transform.position;

    // ===== Orders =====

    /// <summary>A refused order writes to the log, these questions do not.</summary>
    /// <param name="watchers">The way must not pass one of these enemies so near that it can see the unit.</param>
    public bool CanReach(Vector3 point, List<Health> watchers = null, float sight = 0f) =>
        Reachable(point, out _, out _) && (watchers == null || !IsWatched(_probe.corners, watchers, sight));

    /// <summary>Metres to walk, infinity when there is no way.</summary>
    public float WayTo(Vector3 point)
    {
        if (!Reachable(point, out _, out _)) return float.PositiveInfinity;
        Vector3[] corners = _probe.corners;
        float way = 0f;
        for (int i = 1; i < corners.Length; i++) way += Vector3.Distance(corners[i - 1], corners[i]);
        return way;
    }

    private static bool IsWatched(Vector3[] corners, List<Health> watchers, float sight)
    {
        foreach (Health enemy in watchers)
        {
            Vector3 place = enemy.transform.position;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector3 from = corners[i - 1], to = corners[i];
                from.y = to.y = place.y;
                Vector3 leg = to - from, nearest = from + leg * Mathf.Clamp01(Vector3.Dot(place - from, leg) / Mathf.Max(leg.sqrMagnitude, 0.0001f));
                if ((nearest - place).sqrMagnitude >= sight * sight) continue;
                // Every metre: a wall may hide the nearest point of the leg and not the others.
                for (float passed = 0f; passed < leg.magnitude + 1f; passed++)
                {
                    Vector3 point = Vector3.MoveTowards(from, to, passed);
                    if ((point - place).sqrMagnitude < sight * sight && !Physics.Linecast(point, place, 1 << WallLayer)) return true;
                }
            }
        }
        return false;
    }

    public bool CanExplore()
    {
        if (FindFog(out _)) return true;
        if (FogOfWar.Current) FogOfWar.Current.ForgetGoal(this);
        return false;
    }

    /// <summary>Walks to the nearest resource it can see. Without one it searches in the fog, and it never stops working on its own.</summary>
    public bool TryProspect()
    {
        if (!_profile || !_profile.Gatherer) return Reject("Prospect", "the character role cannot gather resources");
        ResourceNode node = FindVisibleNode();
        if (!(node ? TryGather(node) : TryExplore())) return false;
        _prospecting = true;
        return true;
    }

    /// <summary>Opens the fog cell by cell until there is nowhere to go.</summary>
    public bool TryExplore()
    {
        if (!Available) return Reject("Explore", "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (!FindFog(out Vector3 destination)) return Reject("Explore", "there is no fog it can walk to");
        Begin(Order.Explore);
        _node = null;
        _exploring = true;
        FindFog(out destination); // Begin has released the goal
        WalkTo(destination);
        return true;
    }

    /// <summary>Attacks the nearest enemy that is not hidden by the fog.</summary>
    public bool TryAttackNearest()
    {
        Health nearest = null;
        float best = float.MaxValue;
        foreach (SquadOrderRunner enemy in FindObjectsByType<SquadOrderRunner>(FindObjectsSortMode.None))
        {
            if (enemy.gameObject.layer != HostileLayer) continue;
            var health = enemy.GetComponent<Health>();
            float distance = (enemy.transform.position - transform.position).sqrMagnitude;
            if (distance >= best || health.CurrentHealth <= 0) continue;
            nearest = health;
            best = distance;
        }
        return nearest ? TryAttack(nearest) : Reject("Attack", "no enemy is visible");
    }

    /// <summary>Walks to the nearest blueprint, map or captive it can see.</summary>
    public bool TryGoToFind()
    {
        RoundFind nearest = null;
        foreach (RoundFind find in FindObjectsByType<RoundFind>(FindObjectsSortMode.None))
            if (!nearest || (find.transform.position - transform.position).sqrMagnitude < (nearest.transform.position - transform.position).sqrMagnitude) nearest = find;
        return nearest ? TryMove(nearest.transform.position) : Reject("Move", "no find is visible");
    }

    /// <summary>Walks to this find for the automation.</summary>
    public bool TryCollect(RoundFind find)
    {
        if (!TryMove(find.transform.position)) return false;
        Find = find;
        return true;
    }

    public bool TryGather(ResourceNode node)
    {
        if (!Available) return Reject("Gather", "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (!_profile) return Reject("Gather", "CharacterRoleProfile is missing");
        if (!node || !node.CanBeGathered) return Reject("Gather", "resource node is missing or empty");
        if (!_profile.CanAcceptTask(CharacterTaskType.GatherResources) || !_profile.Gatherer)
            return Reject("Gather", "the character role cannot gather resources");
        if (!Reachable(node.transform.position, out _, out string reason)) return Reject("Gather", reason);
        Begin(Order.Gather);
        SetNode(node);
        UpdateGathering();
        return true;
    }

    public bool TryMove(Vector3 point)
    {
        if (!Available) return Reject("Move", "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (!Reachable(point, out var destination, out string reason)) return Reject("Move", reason);
        Begin(Order.Move);
        WalkTo(destination);
        Debug.Log($"[SquadOrderRunner] '{name}' accepted Move. Requested: {point}, NavMesh destination: {destination}, area mask: {_path.AreaMask}.", this);
        return true;
    }

    public bool TryAttack(Health enemy)
    {
        if (!Available) return Reject("Attack", "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (_profile && !_profile.CanAcceptTask(CharacterTaskType.Combat)) return Reject("Attack", "the character role cannot accept combat tasks");
        if (!_weapon || !_weapon.CurrentWeapon) return Reject("Attack", "CharacterHandleWeapon or its current weapon is missing");
        if (!enemy || enemy.CurrentHealth <= 0) return Reject("Attack", "enemy is missing or dead");
        if (!Reachable(enemy.transform.position, out var destination, out string reason)) return Reject("Attack", reason);
        Begin(Order.Attack);
        _node = null;
        _enemy = enemy;
        WalkTo(destination);
        return true;
    }

    /// <summary>A scientist walks to a side of a table and works there until something else is ordered.</summary>
    public bool TryStudy(BaseBuilding table, int side)
    {
        if (!TryStand(Order.Work, ScholarTables.PlaceAt(table, side))) return false;
        Table = table;
        Side = side;
        return true;
    }

    /// <summary>A scientist walks to a wall and looks at it.</summary>
    public bool TryInspect(Vector3 place) => TryStand(Order.Inspect, place);

    private bool TryStand(Order order, Vector3 place)
    {
        if (!Available) return Reject(order.ToString(), "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (!_profile || !_profile.CanAcceptTask(CharacterTaskType.Research)) return Reject(order.ToString(), "the character role cannot study");
        if (!Reachable(place, out var destination, out string reason)) return Reject(order.ToString(), reason);
        Begin(order);
        WalkTo(destination);
        return true;
    }

    /// <summary>A medic walks to a wounded tribesman and stays beside it until it is whole or at the base.</summary>
    public bool TryHeal(CharacterRoleProfile patient)
    {
        if (!Available) return Reject("Heal", "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (!TryGetComponent(out TribeMedic _)) return Reject("Heal", "only a medic can heal");
        if (!patient || patient == _profile || !TribeMedic.IsWounded(patient)) return Reject("Heal", "there is nobody to heal");
        if (!Reachable(patient.transform.position, out var destination, out string reason)) return Reject("Heal", reason);
        Begin(Order.Heal);
        Patient = patient;
        WalkTo(destination);
        return true;
    }

    /// <summary>Walks to the dungeon master, the cargo is unloaded there.</summary>
    public bool TryReturn()
    {
        if (!Available) return Reject("Return", "unit is unavailable (component disabled, character is not AI, or character is dead)");
        if (!TryGetFeedingPoint(out var destination, out string reason)) return Reject("Return", reason);
        Begin(Order.Return);
        WalkTo(destination);
        return true;
    }

    /// <summary>A wounded fighter goes home by itself, or to the camp of the round when it is nearer.</summary>
    /// <param name="comesBack">When it is whole, see ComeBack. The automation gives a target instead.</param>
    public void LeaveWounded(bool comesBack)
    {
        Vector3? post = comesBack ? _leftPost ?? _post : (Vector3?)null; // called home twice, it still remembers the first place
        if (TryGetCamp(out Vector3 camp))
        {
            Begin(Order.Return);
            WalkTo(camp);
            IsAutomatic = true;
        }
        else IsAutomatic = TryReturn();
        _leftPost = post;
    }

    /// <summary>Back to the post it has left wounded, if there is one. Any order since then has made it forget the place.</summary>
    public void ComeBack()
    {
        if (!(_leftPost is Vector3 post)) return;
        _leftPost = null;
        CancelOrder(); // it may be whole before it has come home
        _post = post;
        GoToPost();
    }

    public void CancelOrder()
    {
        if (Current == Order.None) return;
        Release();
        if (_brain) _brain.BrainActive = _restoreBrain;
        _node = null;
        _exploring = _prospecting = false;
        if (!_onItsOwn) _post = transform.position;
        _onItsOwn = false;
        IsAutomatic = false;
        Current = Order.None;
    }

    /// <summary>Takes back an order of the automation. A fight the unit has started itself goes on, but there is no work to return to.</summary>
    public void CancelAutomatic()
    {
        if (!IsAutomatic) return;
        if (!_onItsOwn)
        {
            CancelOrder();
            return;
        }
        IsAutomatic = false;
        _node = null;
        _exploring = false;
    }

    private bool Reject(string order, string reason)
    {
        Debug.LogWarning($"[SquadOrderRunner] '{name}' rejected {order}: {reason}.", this);
        return false;
    }

    private void Begin(Order next, bool onItsOwn = false)
    {
        Release();
        _onItsOwn = onItsOwn;
        if (!onItsOwn) // a new order replaces everything
        {
            _exploring = _prospecting = IsAutomatic = false;
            _leftPost = null;
        }
        _nextThink = 0f;
        if (_brain)
        {
            if (Current == Order.None) _restoreBrain = _brain.BrainActive;
            _brain.BrainActive = false;
        }
        Current = next;
    }

    /// <summary>Stops everything the current order was doing.</summary>
    private void Release()
    {
        if (_profile && _profile.Gatherer) _profile.Gatherer.CancelCurrentTask();
        if (_weapon && _weapon.CurrentWeapon) _weapon.ShootStop();
        StopPath();
        if (FogOfWar.Current) FogOfWar.Current.ForgetGoal(this);
        _enemy = _blocker = null;
        _unloading = IsInPlace = HasLooked = false;
        Table = null;
        Side = 0;
        Patient = null;
        Find = null;
    }

    private void OnDisable() => CancelOrder();

    // ===== Every frame =====

    private void Update()
    {
        // The weapon is equipped after Awake and serves a directly controlled unit too.
        if (_weapon && _weapon.CurrentWeapon != _tunedWeapon) TuneWeapon();
        SkipPassedWaypoint();
        // The enemies of an ambush stand shoulder to shoulder and close the corridor, those who beat a fighter close a ring: a hidden scout and a wounded one the automation leads home go through them.
        _body.excludeLayers = IsHidden || MustHeal && IsAutomatic && Current == Order.Return ? 1 << HostileLayer : 0;

        if (!Available)
        {
            CancelOrder();
            _post = transform.position;
            _leftPost = null;
            return;
        }
        MustHeal = _profile && TribeBehavior.IsFighter(_profile.Role)
            && _character.CharacterHealth.CurrentHealth < _character.CharacterHealth.MaximumHealth * (MustHeal ? 1f : WoundedShare);

        switch (Current)
        {
            case Order.None:
                LookForEnemy();
                break;
            case Order.Move:
            case Order.Return:
                // An order of the player is carried out without stopping for enemies, that is how the tribe retreats. A scout sent to a find sees them, as on its way into the fog.
                bool collects = Current == Order.Move && IsAutomatic; // the automation walks nobody anywhere else
                if ((!(_onItsOwn || Find) || IsHidden || !LookForEnemy()) && !(KeepWalking() && (!collects || Find)))
                {
                    CancelOrder();
                    if (collects) Automation.SendHome(this);
                }
                break;
            case Order.Gather:
                if (!LookForEnemy()) UpdateGathering();
                break;
            case Order.Explore:
                if (IsHidden || !LookForEnemy()) UpdateExploring();
                break;
            case Order.Work:
            case Order.Inspect:
                if (!LookForEnemy()) UpdateStanding();
                break;
            case Order.Heal:
                UpdateHealing();
                break;
            case Order.Attack:
                UpdateAttack();
                break;
        }
    }

    // ===== Exploring =====

    private bool FindFog(out Vector3 destination)
    {
        destination = default;
        return FogOfWar.Current && FogOfWar.Current.TryGetFrontier(this, cell => Automation.CanChoose(this, cell), out Vector3 place) && Reachable(place, out destination, out _);
    }

    private void UpdateExploring()
    {
        bool walking = KeepWalking();
        if (walking && Time.time < _nextThink) return;
        _nextThink = Time.time + ThinkInterval;

        if (_prospecting && FindVisibleNode() is ResourceNode node && node)
        {
            TryGather(node);
            _prospecting = true;
        }
        else if (!walking || FogOfWar.Current.IsOpen(_destination))
        {
            if (FindFog(out Vector3 destination)) WalkTo(destination);
            else
            {
                CancelOrder(); // everything is open, or the round is over
                Automation.SendHome(this);
            }
        }
    }

    // ===== Scientists: come to a place and stay there =====

    private void UpdateStanding()
    {
        if (Current == Order.Work && Time.time >= _nextThink)
        {
            _nextThink = Time.time + ThinkInterval;
            // The table is a part of a big one now, or something closes this side of it: the automation finds another place.
            if (!CanStandAtTable(out Vector3 place))
            {
                CancelOrder();
                return;
            }
            if (place != _destination) WalkTo(place); // the player has moved the table
        }

        if (IsInPlace)
        {
            if (HasMoved()) WalkTo(_destination); // it was pushed away
            else if (Current == Order.Inspect && !HasLooked && Time.time >= _nextThink)
            {
                HasLooked = true;
                Upgrades.Current.Search(transform.position);
            }
            return;
        }

        if (KeepWalking()) return;
        if (DistanceLeft > CrowdedRadius)
        {
            CancelOrder(); // stuck on the way
            return;
        }
        StopPath();
        _movement.StopMovementInstantly(); // sliding on, it would take itself for pushed away and walk to and fro beside its place
        IsInPlace = true;
        _progressPosition = transform.position;
        if (Current == Order.Inspect) _nextThink = Time.time + LookTime;
    }

    private bool CanStandAtTable(out Vector3 place)
    {
        place = default;
        if (!Table) return false;
        Vector3 side = ScholarTables.PlaceAt(Table, Side);
        return Reachable(side, out place, out _) && Vector3.Distance(side, place) <= WaypointRadius;
    }

    // ===== Medics: come to the wounded and follow them =====

    private void UpdateHealing()
    {
        if (!Patient || !TribeMedic.IsWounded(Patient) || RoundManager.Instance.IsAtBase(Patient))
        {
            EndHealing();
            return;
        }

        // It starts no fights here, but a group that runs away does it from here too.
        if (Time.time >= _nextLook)
        {
            _nextLook = Time.time + ThinkInterval;
            if (FindEnemy() && Automation.TryRetreat(this)) return;
        }

        float away = Vector3.ProjectOnPlane(Patient.transform.position - transform.position, Vector3.up).magnitude;
        if (away < (IsInPlace ? FollowRadius : BesideRadius))
        {
            if (IsInPlace) return;
            StopPath();
            _movement.StopMovementInstantly();
            IsInPlace = true;
            return;
        }

        bool isStuck = !IsInPlace && !KeepWalking() && DistanceLeft > CrowdedRadius;
        if (!isStuck && Time.time < _nextThink) return;
        _nextThink = Time.time + ThinkInterval;
        if (isStuck || !Reachable(Patient.transform.position, out Vector3 destination, out _))
        {
            EndHealing();
            return;
        }

        if (IsInPlace) WalkTo(destination);
        else
        {
            _destination = destination; // not WalkTo: the time without a step goes on
            SetPath();
        }
    }

    private void EndHealing()
    {
        CancelOrder();
        Automation.SendHome(this);
    }

    // ===== Walking =====

    private bool Reachable(Vector3 point, out Vector3 destination, out string reason)
    {
        destination = point;
        reason = null;
        if (!_path) { reason = "CharacterPathfinder3D is missing"; return false; }
        if (!_path.isActiveAndEnabled) { reason = "CharacterPathfinder3D is disabled"; return false; }
        float sampleDistance = Mathf.Max(0.1f, _path.ClosestPointThreshold);
        if (!NavMesh.SamplePosition(transform.position, out var start, sampleDistance, _path.AreaMask))
        {
            reason = $"unit position {transform.position} is not within {sampleDistance:0.00} of NavMesh (area mask {_path.AreaMask})";
            return false;
        }
        if (!NavMesh.SamplePosition(point, out var end, sampleDistance, _path.AreaMask))
        {
            reason = $"requested destination {point} is not within {sampleDistance:0.00} of NavMesh (area mask {_path.AreaMask})";
            return false;
        }
        destination = end.position;
        if (!NavMesh.CalculatePath(start.position, destination, _path.AreaMask, _probe))
        {
            reason = $"NavMesh.CalculatePath failed from {start.position} to {destination}";
            return false;
        }
        if (_probe.status != NavMeshPathStatus.PathComplete)
        {
            reason = $"NavMesh path is {_probe.status} from {start.position} to {destination}";
            return false;
        }
        if (_probe.corners.Length == 0)
        {
            reason = $"NavMesh returned a complete path without corners from {start.position} to {destination}";
            return false;
        }
        return true;
    }

    private bool TryGetFeedingPoint(out Vector3 destination, out string reason)
    {
        destination = transform.position;
        reason = "there is no dungeon master";
        DungeonMaster master = DungeonMaster.Current;
        if (!master) return false;

        // Units come to different places along the same edge.
        Vector3 toMaster = Vector3.ProjectOnPlane(master.transform.position - transform.position, Vector3.up).normalized;
        float shift = Mathf.Abs(GetInstanceID() / 2) % 9 - 4;
        return Reachable(master.FeedingPoint(transform.position + Vector3.Cross(Vector3.up, toMaster) * shift), out destination, out reason);
    }

    /// <summary>A place at the camp of the round, when it is open and nearer on foot than the dungeon master. Never on the way home: the camp does not close a round.</summary>
    private bool TryGetCamp(out Vector3 place)
    {
        place = default;
        if (!RoundCamp.Current || !Automation.IsRunning) return false;
        place = RoundCamp.Current.FeedingPoint(transform.position);
        float home = TryGetFeedingPoint(out Vector3 master, out _) ? WayTo(master) : float.PositiveInfinity;
        return WayTo(place) < home;
    }

    private void WalkTo(Vector3 destination)
    {
        _destination = destination;
        IsInPlace = false;
        _progressPosition = transform.position;
        _progressTime = Time.time;
        SetPath();
    }

    private void SetPath()
    {
        _nextRepath = Time.time + 1f;
        // The engine cuts a path that has more corners than this array.
        if (_path.Waypoints == null || _path.Waypoints.Length < MaxCorners) System.Array.Resize(ref _path.Waypoints, MaxCorners);
        _path.SetNewDestination(_destination);
    }

    private float DistanceLeft => Vector3.ProjectOnPlane(_destination - transform.position, Vector3.up).magnitude;

    /// <summary>False when the unit has arrived or cannot get any closer.</summary>
    private bool KeepWalking()
    {
        float left = DistanceLeft;
        if (left <= _path.DistanceToWaypointThreshold) return false;

        if (HasMoved())
        {
            _nextRepath = Time.time + 1f;
            return true;
        }

        // A crowd may block the doorway for a while.
        if (Time.time - _progressTime > (left < CrowdedRadius ? 0.5f : StallTimeout)) return false;
        if (Time.time >= _nextRepath) SetPath();
        return true;
    }

    private bool HasMoved()
    {
        // For two seconds after a blow the weapon holds the unit: it stands, but nobody closes its way.
        if (_movement.MovementForbidden) _progressTime = Time.time;
        if (Vector3.ProjectOnPlane(transform.position - _progressPosition, Vector3.up).sqrMagnitude <= 0.25f) return false;
        _progressPosition = transform.position;
        _progressTime = Time.time;
        return true;
    }

    /// <summary>On slow frames a fast unit runs past a waypoint and would circle around it.</summary>
    public static bool HasPassed(Vector3 previous, Vector3 waypoint, Vector3 place)
    {
        Vector3 beyond = Vector3.ProjectOnPlane(place - waypoint, Vector3.up);
        return Vector3.Dot(waypoint - previous, beyond) > 0f && beyond.magnitude <= PassedWaypointRadius;
    }

    private void SkipPassedWaypoint()
    {
        if (!_path || !_path.TargetPositionSet) return;
        // The engine makes the array short again when it starts: the order came in the same frame the unit has appeared.
        if (Current != Order.None && _path.Waypoints.Length < MaxCorners) SetPath();
        if (_path.NextWaypointIndex <= 0) return;

        int next = _path.NextWaypointIndex;
        if (!HasPassed(_path.Waypoints[next - 1], _path.Waypoints[next], transform.position)) return;

        _path.NextWaypointIndex = next + 1 < Mathf.Min(_path.AgentPath.corners.Length, _path.Waypoints.Length) ? next + 1 : -1;
    }

    private void StopPath()
    {
        if (!_path || !_path.TargetPositionSet) return;
        _path.StopPathfinding();
        _path.CleanTarget();
    }

    // ===== Gathering: fill the cargo, feed the dungeon master, go back =====

    private void SetNode(ResourceNode node)
    {
        _node = node;
        _nodePosition = node.transform.position;
        _nodeType = node.Type;
    }

    private ResourceNode FindVisibleNode()
    {
        ResourceNode best = null;
        float bestDistance = float.MaxValue;
        foreach (ResourceNode node in FindObjectsByType<ResourceNode>(FindObjectsSortMode.None))
        {
            float distance = (node.transform.position - transform.position).sqrMagnitude;
            if (distance >= bestDistance || !node.CanBeGathered || !node.HasWorkerCapacity || !Automation.CanChoose(this, node.transform.position)) continue;
            best = node;
            bestDistance = distance;
        }
        return best;
    }

    private void UpdateGathering()
    {
        CharacterGatherer gatherer = _profile.Gatherer;
        if (gatherer.HasActiveTask) return;

        if (_unloading)
        {
            // CharacterGatherer unloads by itself as soon as the dungeon master or the camp is near.
            if (gatherer.Cargo > 0)
            {
                if (!KeepWalking() && Time.time >= _nextThink) Unload();
                return;
            }
            _unloading = false;
            StopPath();
        }

        // One kind of cargo at a time: the old one goes home first, otherwise it would be lost.
        if (gatherer.IsFull || (gatherer.Cargo > 0 && gatherer.CargoType != _nodeType))
        {
            Unload();
            return;
        }

        if (Time.time < _nextThink) return;
        _nextThink = Time.time + 1f; // all places at the nodes may be taken, then the unit asks again
        if (IsAutomatic && !(_node && _node.isActiveAndEnabled && _node.CanBeGathered && _node.HasWorkerCapacity))
        {
            CancelOrder(); // the automation chooses the next resource, it looks at the guards
            return;
        }

        ResourceNode node = FindFreeNode(out bool anythingLeft);
        if (node)
        {
            SetNode(node);
            CharacterTaskManager.Instance.TryAssignGatherTask(_profile, node);
        }
        else if (!anythingLeft)
        {
            if (gatherer.Cargo > 0) Unload();
            else if (!_prospecting || !TryProspect()) CancelOrder();
        }
    }

    private void Unload()
    {
        _nextThink = Time.time + 1f;
        _unloading = TryGetCamp(out Vector3 point) || TryGetFeedingPoint(out point, out _);
        if (_unloading) WalkTo(point);
    }

    /// <summary>The ordered node, or the nearest one beside it when the ordered node is empty or has no free place.</summary>
    private ResourceNode FindFreeNode(out bool anythingLeft)
    {
        anythingLeft = _node && _node.isActiveAndEnabled && _node.CanBeGathered;
        if (anythingLeft && _node.HasWorkerCapacity) return _node;

        ResourceNode best = null;
        float bestDistance = NextNodeRadius;
        foreach (ResourceNode node in FindObjectsByType<ResourceNode>(FindObjectsSortMode.None))
        {
            float distance = Vector3.Distance(node.transform.position, _nodePosition);
            if (!node.CanBeGathered || distance > NextNodeRadius || node.Type != _nodeType || !Automation.CanChoose(this, node.transform.position)) continue;
            anythingLeft = true;
            if (!node.HasWorkerCapacity || distance > bestDistance) continue;
            best = node;
            bestDistance = distance;
        }
        return best;
    }

    // ===== Fighting =====

    /// <summary>Metres to the enemy it can hit.</summary>
    public float AttackRange => _attackRange;

    /// <summary>How many times more often it hits than its weapon does. The weapon holds the unit in place between blows, that time changes too.</summary>
    public float Pace
    {
        get => _pace;
        set
        {
            _pace = value;
            TuneWeapon();
        }
    }

    /// <summary>Damage and pace are set per unit, the weapon prefab is shared by everyone.</summary>
    private void TuneWeapon()
    {
        Weapon weapon = _weapon ? _weapon.CurrentWeapon : null;
        if (weapon && weapon != _tunedWeapon) _weaponPeriod = weapon.TimeBetweenUses;
        _tunedWeapon = weapon;
        if (!weapon) return;
        weapon.TimeBetweenUses = _weaponPeriod / _pace;
        var hit = weapon.GetComponentInChildren<DamageOnTouch>(true);
        _shoots = !hit;
        if (_shoots) return; // it asks for the damage itself
        hit.MinDamageCaused = hit.MaxDamageCaused = _damage;
        hit.TargetLayerMask = EnemyMask;
    }

    /// <summary>Starts a fight when an enemy is in sight, or runs away from it.</summary>
    private bool LookForEnemy()
    {
        if (Time.time < _nextLook) return false;
        _nextLook = Time.time + ThinkInterval;
        Health enemy = FindEnemy();
        if (!enemy) return false;
        if (Automation.TryRetreat(this)) return true;

        if (Current != Order.None && !_onItsOwn) _post = transform.position; // it was at work
        Begin(Order.Attack, true);
        _enemy = enemy;
        WalkTo(enemy.transform.position);
        return true;
    }

    private Health FindEnemy()
    {
        if (!_weapon || !_weapon.CurrentWeapon) return null;

        Health best = null;
        float bestDistance = float.MaxValue;
        int count = Physics.OverlapSphereNonAlloc(transform.position, _sightRadius, Seen, EnemyMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            var health = Seen[i].GetComponentInParent<Health>();
            if (IsGone(health) || Automation.Avoids(this, health)) continue;
            float distance = (health.transform.position - transform.position).sqrMagnitude;
            if (distance >= bestDistance || Physics.Linecast(transform.position, health.transform.position, 1 << WallLayer)) continue;
            if (!Reachable(health.transform.position, out _, out _)) continue;
            best = health;
            bestDistance = distance;
        }
        return best;
    }

    /// <summary>Nobody fights with the dead, with those asleep in the fog and with a hidden scout.</summary>
    private static bool IsGone(Health enemy) =>
        !enemy || !enemy.isActiveAndEnabled || enemy.CurrentHealth <= 0 || (enemy.TryGetComponent(out SquadOrderRunner runner) && runner.IsHidden);

    private bool IsInReach(Health enemy) =>
        !IsGone(enemy) && Vector3.ProjectOnPlane(enemy.transform.position - transform.position, Vector3.up).sqrMagnitude <= _attackRange * _attackRange
        && !(_shoots && Physics.Linecast(transform.position, enemy.transform.position, WallMask));

    private void UpdateAttack()
    {
        // A unit that has started the fight itself must not be lured away from its post.
        if (IsGone(_enemy) || !_weapon.CurrentWeapon || (_onItsOwn && Vector3.Distance(_enemy.transform.position, _post) > ChaseRadius))
        {
            EndFight();
            return;
        }

        Health victim = Victim;
        var direction = victim.transform.position - transform.position;
        direction.y = 0;
        if (IsInReach(victim))
        {
            if (victim == _enemy) _progressTime = Time.time;
            StopPath();
            if (_weapon.WeaponAimComponent) _weapon.WeaponAimComponent.SetCurrentAim(direction.normalized, true);
            _weapon.ShootStart();
        }
        else if (Time.time >= _nextThink)
        {
            _weapon.ShootStop();
            _nextThink = Time.time + ThinkInterval;
            HasMoved();
            _blocker = Time.time - _progressTime > BlockedTime ? FindEnemy() : null;
            if (_blocker && Automation.TryTurnBack(this)) return;
            // Every unit has its own place around the enemy, otherwise they all stand in one point. One that shoots goes straight:
            // it stops as soon as it sees the enemy, and a place near a wall may be on the other side of it.
            float angle = Mathf.Abs(GetInstanceID() / 2) * 2.4f;
            Vector3 place = _enemy.transform.position + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (MeleeRange * 0.6f);
            if (Reachable(direction.magnitude < 4f && !_shoots ? place : _enemy.transform.position, out _destination, out _)) SetPath();
            else EndFight();
        }
    }

    /// <summary>Back to the work the fight has interrupted.</summary>
    private void Resume(Order order)
    {
        bool exploring = _exploring, prospecting = _prospecting, automatic = IsAutomatic;
        Begin(order);
        _exploring = exploring;
        _prospecting = prospecting;
        IsAutomatic = automatic;
    }

    private void EndFight()
    {
        bool goBack = _onItsOwn;
        if (_node)
        {
            Resume(Order.Gather);
            UpdateGathering();
            return;
        }

        if (_exploring)
        {
            Resume(Order.Explore);
            WalkTo(transform.position); // it has arrived, so the next frame looks for the fog again
            return;
        }

        CancelOrder();
        if (goBack) GoToPost();
    }

    private void GoToPost()
    {
        if (Vector3.Distance(_post, transform.position) < 1.5f || !Reachable(_post, out var destination, out _)) return;
        Begin(Order.Move, true);
        WalkTo(destination);
    }
}
