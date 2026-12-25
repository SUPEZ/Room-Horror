using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using MoreMountains.Tools;
using MoreMountains.TopDownEngine;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using Random = UnityEngine.Random;

/// <summary>
/// The loop of the game: restores the base and the unfinished round of the save slot, builds a round of the chosen distance,
/// closes it when the tribe has returned or died, and keeps the progress.
/// </summary>
[AddComponentMenu("Room Horror/Managers/Round Manager")]
public class RoundManager : MMSingleton<RoundManager>
{
    private const float SaveInterval = 20f;
    private const float SoonDelay = 1f;
    private const float ReturnCallInterval = 1f;
    private const float FillingTime = 0.01f; // of one frame

    public enum RoundState
    {
        /// <summary>The base is being built or the last round is being removed.</summary>
        Loading,
        AtBase,
        Building,
        Running,
        /// <summary>The tribe goes home, the round is closed when everyone is at the base.</summary>
        Returning,
        /// <summary>The whole tribe is dead, waits for CloseLostRound.</summary>
        Lost
    }

    [SerializeField] private StagedDungeonGenerationManager _generator;
    [SerializeField] private CharacterSpawner _spawner;
    [SerializeField] private GameObject _enemyPrefab;
    [SerializeField] private GameObject _bossPrefab;
    [SerializeField, Min(0f), Tooltip("A wounded tribesman at the base gets so much every second, a medic heals on top of it")] private float _healingAtBase = 1f;

    // The slot this scene was restored from. Null until the saved tribe has appeared: an empty scene must not replace it.
    private SaveSlot _slot;
    private readonly List<Health> _enemies = new List<Health>(); // in the order of spawning, null when it was dead before loading
    private readonly HashSet<CharacterRoleProfile> _watched = new HashSet<CharacterRoleProfile>();
    private int _openRooms;
    private float _nextSave;
    private float _soonSave = float.PositiveInfinity;
    private float _nextReturnCall;
    private IEnumerator _beginning; // a built round gets its enemies and things in several frames

    /// <summary>State, boss or progress has changed.</summary>
    public event Action Changed;

    public RoundState State { get; private set; } = RoundState.Loading;
    /// <summary>Floor of the base.</summary>
    public Bounds Base { get; private set; }
    /// <summary>Distance of the current round in cells.</summary>
    public int Distance { get; private set; }
    /// <summary>Null without a round and in a loaded round whose boss is already dead.</summary>
    public Health Boss { get; private set; }
    public bool BossIsDead { get; private set; }
    /// <summary>Living enemies of the round, the boss too. Those asleep in the fog are not active.</summary>
    public IEnumerable<Health> Enemies => _enemies.Where(enemy => enemy && enemy.CurrentHealth > 0);
    public int EnemiesLeft => Enemies.Count();
    public int TribeAtBase => Tribe.Count(IsAtBase);

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;

    private void Start() => InvokeRepeating(nameof(HealAtBase), 1f, 1f);

    private void HealAtBase()
    {
        foreach (CharacterRoleProfile unit in Tribe)
            if (TribeMedic.IsWounded(unit) && IsAtBase(unit)) unit.Character.CharacterHealth.ReceiveHealth(_healingAtBase, gameObject);
    }

    // ===== Difficulty: the distance decides everything =====

    /// <summary>In Russian, the key for Loc.</summary>
    public static string DifficultyName(int distance) =>
        distance < 40 ? "лёгкая" : distance < 75 ? "средняя" : distance < 115 ? "сложная" : "кошмар";

    public static int EnemiesPerRoom(int distance) => 1 + distance / 45;

    /// <summary>Multiplier of health and damage of all enemies.</summary>
    public static float EnemyStrength(int distance) => 1f + 0.012f * (distance - RoundLayout.MinLength);

    /// <summary>For the dead boss. Better materials come from far away only.</summary>
    public static Price BossReward(int distance, RoundPerks perks) =>
        new Price(distance * 4, distance >= 30 ? distance / 2 : 0, distance >= 60 ? distance / 5 : 0) * ((perks & RoundPerks.RichBoss) != 0 ? 2f : 1f);

    /// <summary>For the boss of the current round.</summary>
    public Price Reward => BossReward(Distance, _generator.Perks);

    // ===== Player's decisions =====

    public bool StartRound(int distance, StagedDungeonGenerationManager.CorridorSide exit)
    {
        if (State != RoundState.AtBase || Tribe.Count == 0) return false;

        Prepare(distance, exit);
        _generator.BuildRound();
        SetState(RoundState.Building);
        return true;
    }

    private void Prepare(int distance, StagedDungeonGenerationManager.CorridorSide exit)
    {
        _generator.DistanceToBoss = distance;
        _generator.SelectedCorridorSide = exit;
        Distance = _generator.DistanceToBoss;
        Boss = null;
        BossIsDead = false;
        _enemies.Clear();
    }

    /// <summary>Orders everyone to go home, with the boss dead or without.</summary>
    public void ReturnToBase(bool isCalled = true)
    {
        if (State != RoundState.Running && State != RoundState.Returning) return;
        if (isCalled && State == RoundState.Running) Sound.Play(SoundId.RoundCallHome);

        foreach (CharacterRoleProfile unit in Tribe)
        {
            var runner = unit.GetComponent<SquadOrderRunner>();
            // The tables stand at the base. One who is still on its way to a table goes home with the others: it would stop for every enemy.
            if (runner.Current != SquadOrderRunner.Order.Work || !IsAtBase(unit)) runner.TryReturn();
        }
        SetState(RoundState.Returning);
    }

    /// <summary>The player has changed the mind, the round goes on.</summary>
    public void ContinueRound()
    {
        if (State == RoundState.Returning) SetState(RoundState.Running);
    }

    public void CloseLostRound()
    {
        if (State == RoundState.Lost) CloseRound();
    }

    /// <summary>False when this game could not be written: leaving it would lose the progress.</summary>
    public bool SwitchSlot(int index)
    {
        SaveProgress();
        if (!SaveSlot.Flush()) return false;

        LoadSlot(index);
        return true;
    }

    /// <summary>A new game in the current slot, its progress is lost.</summary>
    public void RestartSlot()
    {
        int index = SaveSlot.CurrentIndex;
        SaveSlot.Delete(index);
        LoadSlot(index);
    }

    private void LoadSlot(int index)
    {
        _slot = null; // this scene must not save into the opened slot
        enabled = false; // it lives one more frame and must not take the opened slot for the one it is loading
        if (Upgrades.Current) Upgrades.Current.CancelInvoke(); // nor give it the scholarship of these scientists
        SaveSlot.Open(index);
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    public void SaveProgress()
    {
        if (_slot == null) return;

        _nextSave = Time.unscaledTime + SaveInterval;
        _soonSave = float.PositiveInfinity;
        List<CharacterRoleProfile> living = Tribe.Where(unit => unit.Character.CharacterHealth.CurrentHealth > 0).ToList();
        bool inRound = State == RoundState.Running || State == RoundState.Returning;
        _slot.Round = inRound && living.Count > 0 ? DescribeRound(living) : new SaveSlot.StoredRound();
        _slot.Squad = living.Select(unit => unit.Role).ToList();
        _slot.Names = living.Select(unit => unit.CustomName ?? "").ToList();
        _slot.SquadGroups = living.Select(TribeBehavior.NumberOf).ToList();
        _slot.Resources = CollectedResourcesManager.Instance.GetSnapshot().Where(stored => stored.Value > 0)
            .Select(stored => new SaveSlot.StoredResource { Type = stored.Key, Amount = stored.Value }).ToList();
        _slot.Save();
    }

    /// <summary>For frequent events: a save costs a frame hitch, several requests in a row give one.</summary>
    public void SaveSoon() => _soonSave = Mathf.Min(_soonSave, Time.unscaledTime + SoonDelay);

    private SaveSlot.StoredRound DescribeRound(List<CharacterRoleProfile> living)
    {
        CountRooms(); // together with the open cells, otherwise a room could be lost or counted twice after loading
        var contents = _generator.GetComponent<RoundContents>();
        return new SaveSlot.StoredRound
        {
            Distance = Distance,
            Exit = _generator.SelectedCorridorSide,
            Seed = _generator.Seed,
            Perks = _generator.Perks,
            Plan = PrintOf(_generator.Layout),
            IsReturning = State == RoundState.Returning,
            Open = FogOfWar.Current.Seen.ToList(),
            Killed = Enumerable.Range(0, _enemies.Count).Where(i => !_enemies[i] || _enemies[i].CurrentHealth <= 0).ToList(),
            Taken = contents.Taken,
            Left = contents.Left,
            Places = living.Select(unit => unit.transform.position).ToList(),
            Healths = living.Select(unit => Mathf.CeilToInt(unit.Character.CharacterHealth.CurrentHealth)).ToList(),
            Cargo = living.Select(unit => unit.Gatherer ? new SaveSlot.StoredResource { Type = unit.Gatherer.CargoType, Amount = unit.Gatherer.Cargo } : default).ToList()
        };
    }

    /// <summary>A number that changes with everything the stored round refers to by index: rooms, cells, the count of enemies.</summary>
    private int PrintOf(RoundLayout layout)
    {
        int print = EnemiesPerRoom(Distance);
        void Add(Vector2Int pair) => print = (print * 31 + pair.x) * 31 + pair.y;

        foreach (Vector2Int cell in layout.Corridor) Add(cell);
        foreach (Vector2Int cell in layout.Ambushes) Add(cell);
        foreach (RoundLayout.Room room in layout.Rooms)
        {
            Add(new Vector2Int((int)room.Kind, (int)room.Resource));
            Add(room.Cells.min);
            Add(room.Cells.size);
            Add(room.Door);
        }
        return print;
    }

    // Stopping Play Mode in the editor comes here too.
    private void OnApplicationQuit()
    {
        SaveProgress();
        SaveSlot.Flush();
    }

    // ===== Round =====

    private void Update()
    {
        // The first frame after the application was in the background is as long as the whole pause.
        if (_slot != null) _slot.PlayTime += Mathf.Min(Time.unscaledDeltaTime, Time.maximumDeltaTime);
        foreach (CharacterRoleProfile unit in Tribe)
            if (_watched.Add(unit)) unit.Character.CharacterHealth.OnDeath += CountLoss;

        if (Time.unscaledTime >= _soonSave) SaveProgress();
        if (!SaveSlot.Flush(false)) SaveSoon(); // a failed write is repeated, not left until the next save

        switch (State)
        {
            case RoundState.Loading:
                if (!_generator.MainRoomIsReady) break;
                Base = _generator.BaseBounds;
                FogOfWar.Current.ShowBase();
                if (_slot == null)
                {
                    RestoreBase();
                    SaveSlot.StoredRound round = SaveSlot.Current.Round;
                    if (round.Distance > 0)
                    {
                        Prepare(round.Distance, round.Exit);
                        _generator.RebuildRound(round.Seed, round.Perks);
                        SetState(RoundState.Building);
                        break;
                    }
                    RestoreTribe();
                }
                SetState(RoundState.AtBase);
                break;

            case RoundState.AtBase:
                if (Time.unscaledTime >= _nextSave) SaveProgress(); // tables give scholarship without a round too
                break;

            case RoundState.Building:
                if (_generator.State == StagedDungeonGenerationManager.GenerationState.Completed)
                {
                    _beginning ??= BeginRound();
                    if (!_beginning.MoveNext()) _beginning = null;
                }
                else if (_generator.State == StagedDungeonGenerationManager.GenerationState.Failed)
                {
                    if (_slot == null) DropStoredRound();
                    else SetState(RoundState.AtBase);
                }
                break;

            case RoundState.Running:
            case RoundState.Returning:
                if (_slot == null) break; // another slot is being opened
                CountRooms();
                if (Time.unscaledTime >= _nextSave) SaveProgress();
                if (State == RoundState.Returning) CallHome();
                if (Tribe.Count == 0) SetState(RoundState.Lost);
                else if (State == RoundState.Returning && Tribe.All(IsAtBase)) CloseRound();
                break;
        }
    }

    /// <summary>One order is not enough: a unit can be released from direct control, freed from a cage or stuck on the way.</summary>
    private void CallHome()
    {
        if (Time.time < _nextReturnCall) return;
        _nextReturnCall = Time.time + ReturnCallInterval;
        foreach (CharacterRoleProfile unit in Tribe)
        {
            var runner = unit.GetComponent<SquadOrderRunner>();
            if (runner.Current == SquadOrderRunner.Order.None && unit.IsAiControlled && !IsAtBase(unit)) runner.TryReturn();
        }
    }

    private static bool IsRole(CharacterRoleType role) => role != CharacterRoleType.None && Enum.IsDefined(typeof(CharacterRoleType), role);

    /// <summary>A slot of a newer version may hold kinds this one has no idea of.</summary>
    private static void WarnAboutUnknown(SaveSlot slot)
    {
        int machines = DungeonMaster.Current.Machines.Length;
        List<string> unknown = slot.Squad.Where(role => !IsRole(role)).Select(role => $"role {(int)role}")
            .Concat(Enumerable.Range(0, slot.Machines.Count).Where(i => i >= machines && slot.Machines[i] > 0).Select(i => $"machine {i}"))
            .Concat(slot.Blueprints.Where(type => (int)type < 0 || (int)type >= machines).Select(type => $"blueprint {(int)type}"))
            .ToList();
        if (unknown.Count > 0) Debug.LogWarning($"[RoundManager] Unknown records of slot {SaveSlot.CurrentIndex + 1} are skipped: {string.Join(", ", unknown)}.");
    }

    private static void RestoreBase()
    {
        WarnAboutUnknown(SaveSlot.Current);
        foreach (SaveSlot.StoredResource stored in SaveSlot.Current.Resources) CollectedResourcesManager.Instance.AddResource(stored.Type, stored.Amount);
        DungeonMaster.Current.RestoreMachines();
        ScholarTables.Current.Restore();
        Decor.Current.Restore();
    }

    /// <summary>The tribe appears at the base, or where it was in the stored round. From now on the progress is saved.</summary>
    private void RestoreTribe()
    {
        SaveSlot slot = SaveSlot.Current;
        for (int i = 0; i < slot.Squad.Count; i++)
        {
            if (!IsRole(slot.Squad[i])) continue; // the index stays: names, places and cargo of the others are by it
            GameObject unit = i < slot.Round.Places.Count ? _spawner.SpawnCharacter(slot.Squad[i], slot.Round.Places[i]) : _spawner.SpawnCharacter(slot.Squad[i]);
            var profile = unit.GetComponent<CharacterRoleProfile>();
            profile.CustomName = i < slot.Names.Count ? slot.Names[i] : "";
            if (i < slot.SquadGroups.Count) TribeBehavior.Join(profile, slot.SquadGroups[i]);
            if (i < slot.Round.Healths.Count) profile.Character.CharacterHealth.SetHealth(slot.Round.Healths[i]);
            if (i < slot.Round.Cargo.Count && slot.Round.Cargo[i].Amount > 0) profile.Gatherer.SetCargo(slot.Round.Cargo[i].Type, slot.Round.Cargo[i].Amount);
        }
        _slot = slot;
        _nextSave = Time.unscaledTime + SaveInterval;

        // The engine ends the level when a directly controlled unit dies. Here one death is only a loss, the round decides about the end.
        if (LevelManager.HasInstance) LevelManager.Instance.enabled = false;
    }

    /// <summary>The stored round cannot be built as it was. The tribe is at the base, only the round is lost.</summary>
    private void DropStoredRound()
    {
        Debug.LogWarning($"[RoundManager] The unfinished round of slot {SaveSlot.CurrentIndex + 1} cannot be built again, it is closed. The tribe is at the base.", this);
        SaveSlot.Current.Round = new SaveSlot.StoredRound();
        RestoreTribe();
        _generator.RemoveRound();
        SetState(RoundState.Loading);
        SaveProgress();
    }

    /// <summary>One step is made in every frame by Update, not by a coroutine: it must stop together with this component when a slot is opened.</summary>
    private IEnumerator BeginRound()
    {
        RoundLayout layout = _generator.Layout;
        bool isLoaded = _slot == null;
        SaveSlot.StoredRound stored = isLoaded ? SaveSlot.Current.Round : new SaveSlot.StoredRound();
        if (isLoaded && stored.Plan != PrintOf(layout))
        {
            DropStoredRound();
            yield break;
        }

        FogOfWar.Current.CoverRound(layout, stored.Open);
        int mapped = Mathf.RoundToInt(_generator.PerkValue(RoundPerks.OldMap, UpgradeType.OldMap));
        if (!isLoaded && mapped > 0) FogOfWar.Current.Look(layout.Path[0], mapped - 1); // the first cell is one step from the door
        _openRooms = OpenRooms; // rooms of a loaded round are already counted, rooms of the old map were not opened by the tribe

        var guards = new Dictionary<int, List<Health>>();
        float strength = EnemyStrength(Distance);
        IEnumerator FillRooms()
        {
            for (int i = 0; i < layout.Rooms.Count; i++)
            {
                RoundLayout.Room room = layout.Rooms[i];
                if (room.Kind == RoundLayout.RoomKind.Boss) Boss = SpawnEnemy(_bossPrefab, _generator.CellToWorld(room.Center), strength, stored.Killed,
                    1f + _generator.PerkValue(RoundPerks.RichBoss, UpgradeType.RichBoss) / 100f);
                if (!room.IsGuarded) continue;

                guards[i] = new List<Health>();
                for (int n = 0; n < EnemiesPerRoom(Distance); n++)
                {
                    Random.InitState(_generator.Seed + _enemies.Count); // every enemy on its own: a dead one must not move the others
                    guards[i].Add(SpawnEnemy(_enemyPrefab, RandomPlace(room), strength, stored.Killed));
                    yield return null;
                }
            }

            foreach (Vector2Int cell in layout.Ambushes)
                for (int n = 0; n < Mathf.Max(1, EnemiesPerRoom(Distance) - 1); n++)
                {
                    Random.InitState(_generator.Seed + _enemies.Count);
                    SpawnEnemy(_enemyPrefab, _generator.CellToWorld(cell) + new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f)), strength, stored.Killed);
                    yield return null;
                }

            IEnumerator contents = _generator.GetComponent<RoundContents>().Fill(stored, room => guards.TryGetValue(room, out List<Health> alive) && alive.Any(enemy => enemy && enemy.CurrentHealth > 0));
            while (contents.MoveNext()) yield return null;
        }

        for (IEnumerator filling = FillRooms();;)
        {
            // Everything stands in the same places when the round is built again, the rest of the game keeps its own chance.
            Random.State chance = Random.state;
            float end = Time.realtimeSinceStartup + FillingTime;
            bool isFull;
            do isFull = !filling.MoveNext(); while (!isFull && Time.realtimeSinceStartup < end);
            Random.state = chance;
            yield return null;
            if (isFull) break;
        }

        BossIsDead = !Boss; // killed before loading, the reward was given then

        BaseDoor door = _generator.OpenExit(isLoaded);
        if (isLoaded)
        {
            RestoreTribe();
            // Those outside are more interesting than those at the base.
            if (Tribe.Count > 0) CameraManager.Instance.TeleportTargetTo(Vector3.ProjectOnPlane(Tribe.OrderBy(IsAtBase).First().transform.position, Vector3.up));
        }
        else
        {
            _slot.RoundsStarted++;
            CameraManager.Instance.Show(door.transform.position);
        }

        SetState(RoundState.Running);
        if (stored.IsReturning) ReturnToBase(false);
        SaveProgress();
    }

    private int OpenRooms => _generator.Layout.Rooms.Count(room => FogOfWar.Current.IsOpen(room.Center));

    private void CountRooms()
    {
        int opened = OpenRooms - _openRooms;
        if (opened == 0) return;
        _openRooms += opened;
        _slot.RoomsExplored += opened;
        Upgrades.Current.StudyRooms(opened);
        Sound.Play(SoundId.RoomOpened); // after the scholarship: yields to a new point
    }

    private void CountLoss()
    {
        if (_slot == null) return;
        // The last death is voiced by the lost round.
        if (Tribe.Any(unit => unit.Character.CharacterHealth.CurrentHealth > 0)) Sound.Play(SoundId.TribeDeath);
        _slot.UnitsLost++;
        SaveProgress();
    }

    private void CountKill(Health enemy)
    {
        if (_slot == null) return;
        _slot.EnemiesKilled++;
        CollectedResourcesManager.Instance.AddResource(ResourceType.Souls, 1);
        // In one save with the death: a dead boss gives nothing after loading.
        if (enemy == Boss)
        {
            Sound.Play(SoundId.RoundBossDead); // before the reward: its point and message must yield
            RewardForBoss();
        }
        else
        {
            Sound.Play(SoundId.EnemyDeath, enemy.transform.position);
            SaveSoon();
        }
    }

    private void CloseRound()
    {
        if (State == RoundState.Returning) Sound.Play(SoundId.RoundClosed);
        _generator.RemoveRound();
        // The wounded recover at home. Cargo is kept only in a round, so it goes to the stock with its end.
        foreach (CharacterRoleProfile unit in Tribe)
        {
            unit.Character.CharacterHealth.ResetHealthToMaxHealth();
            if (unit.Gatherer) unit.Gatherer.GiveCargo();
        }
        SetState(RoundState.Loading);
        SaveProgress();
    }

    private void RewardForBoss()
    {
        BossIsDead = true;
        Reward.Give();
        Upgrades.Current.StudyBoss(Distance);
        _slot.RoundsWon++;
        _slot.LongestWin = Mathf.Max(_slot.LongestWin, Distance);
        SaveProgress();
        Changed?.Invoke();
    }

    public bool IsAtBase(CharacterRoleProfile unit)
    {
        Vector3 position = unit.transform.position;
        return position.x > Base.min.x && position.x < Base.max.x && position.z > Base.min.z && position.z < Base.max.z;
    }

    /// <summary>Null when this enemy was already dead in the stored round, its number stays taken.</summary>
    /// <param name="toughness">Multiplies health only.</param>
    private Health SpawnEnemy(GameObject prefab, Vector3 place, float strength, List<int> killed, float toughness = 1f)
    {
        if (killed.Contains(_enemies.Count))
        {
            _enemies.Add(null);
            return null;
        }

        if (NavMesh.SamplePosition(place, out NavMeshHit hit, 4f, NavMesh.AllAreas)) place = hit.position;
        var body = prefab.GetComponent<CharacterController>();
        place.y += (body.height * 0.5f - body.center.y) * prefab.transform.localScale.y; // feet on the floor

        GameObject enemy = Instantiate(prefab, place, Quaternion.identity, _generator.RoundRoot);
        var health = enemy.GetComponent<Health>();
        health.InitialHealth = health.MaximumHealth = Mathf.Round(health.MaximumHealth * strength * toughness);
        health.ResetHealthToMaxHealth();
        var runner = enemy.GetComponent<SquadOrderRunner>();
        runner.Damage = Mathf.RoundToInt(runner.Damage * strength);
        _enemies.Add(health);
        health.OnDeath += () => CountKill(health);
        FogOfWar.Current.Hide(enemy, FogOfWar.Current.CellOf(place));
        return health;
    }

    /// <summary>A place in the room away from its door: enemies must not meet the tribe in the doorway.</summary>
    private Vector3 RandomPlace(RoundLayout.Room room)
    {
        var cells = room.Cells;
        Vector2Int cell = room.Center;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var candidate = new Vector2Int(Random.Range(cells.xMin, cells.xMax), Random.Range(cells.yMin, cells.yMax));
            if ((candidate - room.Door).sqrMagnitude < 4) continue;
            cell = candidate;
            break;
        }

        return _generator.CellToWorld(cell) + new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f));
    }

    private void SetState(RoundState state)
    {
        State = state;
        Debug.Log($"[RoundManager] {state}, distance {Distance}, tribe {Tribe.Count}.", this);
        switch (state)
        {
            case RoundState.AtBase:
                Sound.Background(SoundId.AmbientBase);
                break;
            case RoundState.Building:
                if (_slot != null) Sound.Background(SoundId.RoundBuilding);
                break;
            case RoundState.Running:
            case RoundState.Returning:
                Sound.Background(SoundId.AmbientDungeon);
                break;
            case RoundState.Lost:
                Sound.Play(SoundId.RoundLost); // before Changed: its error message must yield
                Sound.Background(null);
                break;
        }
        Changed?.Invoke();
    }
}
