using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameModes;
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
    private const float TapedTime = 0.2f; // several enemies strike at once: the other blows of that moment must not take the next roll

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
    [SerializeField] private GameObject _bossPrefab;
    [SerializeField, Min(0f), Tooltip("A wounded tribesman at the base or at the camp gets so much every second, a medic heals on top of it")] private float _healingAtBase = 1f;

    // The slot this scene was restored from. Null until the saved tribe has appeared: an empty scene must not replace it.
    private SaveSlot _slot;
    private readonly List<Health> _enemies = new List<Health>(); // in the order of spawning, null when it was dead before loading
    private readonly List<Health> _bosses = new List<Health>(); // without those killed before loading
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
    /// <summary>The living one, with two of them the first. After the victory one of the dead. Null without a round and in a loaded round whose boss is already dead.</summary>
    public Health Boss => Bosses.FirstOrDefault() ?? _bosses.LastOrDefault();
    /// <summary>Living ones: two with the condition «Два босса».</summary>
    public IEnumerable<Health> Bosses => _bosses.Where(boss => boss && boss.CurrentHealth > 0f);
    /// <summary>All of them.</summary>
    public bool BossIsDead { get; private set; }
    /// <summary>What the player has made harder in the current round.</summary>
    public RoundConditions Conditions { get; private set; }
    /// <summary>What the altars of the current round have given.</summary>
    public AltarGifts Gifts { get; private set; }
    /// <summary>Rolls of tape the tribe has found in the current round, each saves one tribesman from a deadly blow.</summary>
    public int Tapes { get; private set; }
    /// <summary>Living enemies of the round, the boss too. Those asleep in the fog are not active.</summary>
    public IEnumerable<Health> Enemies => _enemies.Where(enemy => enemy && enemy.CurrentHealth > 0);
    public int EnemiesLeft => Enemies.Count();
    public int TribeAtBase => Tribe.Count(IsAtBase);

    private static List<CharacterRoleProfile> Tribe => CharacterTaskManager.Instance.RegisteredCharacters;

    private void Start() => InvokeRepeating(nameof(HealAtBase), 1f, 1f);

    private void HealAtBase()
    {
        foreach (CharacterRoleProfile unit in Tribe)
            if (TribeMedic.IsWounded(unit) && (IsAtBase(unit) || State == RoundState.Running && RoundCamp.IsAt(unit.transform.position))) unit.Character.CharacterHealth.ReceiveHealth(_healingAtBase, gameObject);
    }

    // ===== Difficulty: the distance decides everything =====

    /// <summary>In Russian, the key for Loc.</summary>
    public static string DifficultyName(int distance) =>
        distance < 40 ? "лёгкая" : distance < 75 ? "средняя" : distance < 115 ? "сложная" : "кошмар";

    public static int EnemiesPerRoom(int distance, RoundConditions conditions = RoundConditions.None) =>
        (1 + distance / 45) * ((conditions & RoundConditions.Crowd) != 0 ? 2 : 1);

    /// <summary>Multiplier of health and damage of all enemies.</summary>
    public static float EnemyStrength(int distance) => 1f + 0.012f * (distance - RoundLayout.MinLength);

    /// <summary>For the dead boss. Better materials come from far away only.</summary>
    public static Price BossReward(int distance, RoundPerks perks, RoundConditions conditions = RoundConditions.None) =>
        new Price(distance * 4, distance >= 30 ? distance / 2 : 0, distance >= 60 ? distance / 5 : 0)
        * (((perks & RoundPerks.RichBoss) != 0 ? 2f : 1f) * (1f + RewardOf(conditions) / 100f));

    /// <summary>For the boss of the current round.</summary>
    public Price Reward => BossReward(Distance, _generator.Perks, Conditions) * FactorOf(AltarGifts.Bounty);

    /// <summary>Percent these conditions add to the reward for the boss.</summary>
    public static int RewardOf(RoundConditions conditions) => ((conditions & RoundConditions.Crowd) != 0 ? 60 : 0)
        + ((conditions & RoundConditions.AngryBoss) != 0 ? 40 : 0) + ((conditions & RoundConditions.TwoBosses) != 0 ? 100 : 0);

    /// <summary>Souls of the boss: its own one and what the conditions add.</summary>
    public static int BossSouls(int distance, RoundConditions conditions)
    {
        int souls = 1;
        for (int left = (int)conditions; left != 0; left &= left - 1) souls += distance / 10;
        return souls;
    }

    /// <summary>Conditions can be chosen after the first dead boss.</summary>
    public static bool KnowsConditions => SaveSlot.Current.RoundsWon > 0;

    /// <summary>Is the current round harder in this way?</summary>
    public static bool Has(RoundConditions condition) => HasInstance && (Instance.Conditions & condition) != 0;

    /// <summary>Kinds of enemies a round of this distance can have, the plain crate first.</summary>
    public IEnumerable<EnemyKind> KindsAt(int distance) => _generator.GetComponent<RoundContents>().KindsAt(distance);

    // ===== Gifts of the altars =====

    /// <summary>Percent a gift adds.</summary>
    public static int BonusOf(AltarGifts gift) => gift == AltarGifts.QuickFeet ? 40 : 50;

    /// <summary>What to multiply by now, 1 without the gift.</summary>
    public static float FactorOf(AltarGifts gift) => HasInstance && (Instance.Gifts & gift) != 0 ? 1f + BonusOf(gift) / 100f : 1f;

    /// <summary>The altar has got its souls: the gift works at once, until the end of the round.</summary>
    public void AddGift(AltarGifts gift)
    {
        Gifts |= gift;
        foreach (CharacterRoleProfile unit in Tribe) _spawner.ApplyStats(unit);
        SaveProgress();
    }

    /// <summary>The find saves the round itself.</summary>
    public void AddTape() => Tapes++;

    /// <summary>The boss calls for help. A loaded round has no helpers: its boss is whole again and calls the next ones.</summary>
    public void CallHelpers(EnemyKind kind, int count)
    {
        if (State != RoundState.Running && State != RoundState.Returning) return;

        RoundLayout.Room lair = _generator.Layout.Rooms.Find(room => room.Kind == RoundLayout.RoomKind.Boss);
        // Nobody of them was killed before loading, their numbers in the slot belong to the helpers of that time.
        for (; count > 0; count--) SpawnEnemy(kind.gameObject, RandomPlace(lair), EnemyStrength(Distance), new List<int>());
    }

    // ===== Player's decisions =====

    /// <summary>Distance, exit and conditions the player has left in the round window. Distance 0: nothing has been chosen yet.</summary>
    public SaveSlot.RoundChoice Choice
    {
        get => SaveSlot.Current.NextRound;
        set
        {
            if (Choice.Equals(value)) return;
            SaveSlot.Current.NextRound = value;
            SaveSoon();
        }
    }

    public bool StartRound(int distance, StagedDungeonGenerationManager.CorridorSide exit, RoundConditions conditions = RoundConditions.None)
    {
        if (State != RoundState.AtBase || Tribe.Count == 0) return false;

        Prepare(distance, exit, KnowsConditions ? conditions : RoundConditions.None, AltarGifts.None, 0);
        Choice = new SaveSlot.RoundChoice { Distance = distance, Exit = exit, Conditions = conditions };
        _generator.BuildRound();
        SetState(RoundState.Building);
        return true;
    }

    private void Prepare(int distance, StagedDungeonGenerationManager.CorridorSide exit, RoundConditions conditions, AltarGifts gifts, int tapes)
    {
        Conditions = conditions;
        Gifts = gifts;
        Tapes = tapes;
        _generator.DistanceToBoss = distance;
        _generator.SelectedCorridorSide = exit;
        Distance = _generator.DistanceToBoss;
        _bosses.Clear();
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
            Conditions = Conditions,
            Gifts = Gifts,
            Tapes = Tapes,
            Plan = PrintOf(_generator.Layout),
            IsReturning = State == RoundState.Returning,
            Open = FogOfWar.Current.Seen.ToList(),
            Killed = Enumerable.Range(0, _enemies.Count).Where(i => !_enemies[i] || _enemies[i].CurrentHealth <= 0).ToList(),
            Taken = contents.Taken,
            Deals = contents.Deals,
            FoundWalls = FragileWall.Found.Select(wall => wall.Room).ToList(),
            BrokenWalls = FragileWall.Found.Where(wall => wall.IsBroken).Select(wall => wall.Room).ToList(),
            Left = contents.Left,
            Places = living.Select(unit => unit.transform.position).ToList(),
            Healths = living.Select(unit => Mathf.CeilToInt(unit.Character.CharacterHealth.CurrentHealth)).ToList(),
            Cargo = living.Select(unit => unit.Gatherer ? new SaveSlot.StoredResource { Type = unit.Gatherer.CargoType, Amount = unit.Gatherer.Cargo } : default).ToList()
        };
    }

    /// <summary>A number that changes with everything the stored round refers to by index: rooms, cells, the count of enemies.</summary>
    private int PrintOf(RoundLayout layout)
    {
        int print = EnemiesPerRoom(Distance, Conditions);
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
        foreach (Vector2Int cell in layout.Pits) Add(cell);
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
        {
            if (!_watched.Add(unit)) continue;
            unit.Character.CharacterHealth.OnHit += () => SaveWithTape(unit);
            unit.Character.CharacterHealth.OnDeath += CountLoss;
        }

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
                        Prepare(round.Distance, round.Exit, round.Conditions, round.Gifts, round.Tapes); // before the tribe appears: the gifts change it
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
                    else
                    {
                        EndConditions();
                        SetState(RoundState.AtBase);
                    }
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
        StartCoroutine(StudyWhileClosed());
    }

    /// <summary>Things placed in this frame cut their place out of the floor in the next one. Until then a side of a table with a machine in front of it looks open.</summary>
    private IEnumerator StudyWhileClosed()
    {
        yield return null;
        yield return null;
        if (_slot == null) yield break; // another slot is being opened
        Upgrades.Current.StudyWhileClosed();
        SaveSoon(); // a round has already saved its slot, the pause is over in the file
    }

    /// <summary>The stored round cannot be built as it was. The tribe is at the base, only the round is lost.</summary>
    private void DropStoredRound()
    {
        Debug.LogWarning($"[RoundManager] The unfinished round of slot {SaveSlot.CurrentIndex + 1} cannot be built again, it is closed. The tribe is at the base.", this);
        SaveSlot.Current.Round = new SaveSlot.StoredRound();
        EndConditions();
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

        var contents = _generator.GetComponent<RoundContents>();
        if (!contents.KindsAt(Distance).Any()) Debug.LogError("[RoundManager] The list of enemies in RoundContents is empty, only the boss is in this round.", contents);

        var guards = new Dictionary<int, List<Health>>();
        float strength = EnemyStrength(Distance);
        int perRoom = EnemiesPerRoom(Distance, Conditions);
        int perAmbush = Mathf.Max(1, EnemiesPerRoom(Distance) - 1) * (Has(RoundConditions.Crowd) ? 2 : 1);
        float toughness = (1f + _generator.PerkValue(RoundPerks.RichBoss, UpgradeType.RichBoss) / 100f) * (Has(RoundConditions.AngryBoss) ? 1.5f : 1f);

        // The kind is chosen after the place: enemies stand where they stood before there were kinds.
        Health SpawnGuard(Vector3 place)
        {
            EnemyKind kind = contents.ChooseKind(Distance);
            return SpawnEnemy(kind ? kind.gameObject : null, place, strength, stored.Killed);
        }

        void SpawnBosses(RoundLayout.Room lair)
        {
            // Side by side, both as far from the door.
            Vector2Int[] cells = { lair.Center };
            if (Has(RoundConditions.TwoBosses))
            {
                var across = new Vector2Int(lair.Outward.y, lair.Outward.x);
                cells = new[] { lair.Center - across, lair.Center + across };
            }
            foreach (Vector2Int cell in cells)
                if (SpawnEnemy(_bossPrefab, _generator.CellToWorld(cell), strength, stored.Killed, toughness) is Health boss) _bosses.Add(boss);
        }

        IEnumerator FillRooms()
        {
            for (int i = 0; i < layout.Rooms.Count; i++)
            {
                RoundLayout.Room room = layout.Rooms[i];
                if (room.Kind == RoundLayout.RoomKind.Boss) SpawnBosses(room);
                foreach (Vector2Int post in room.Posts)
                    for (int n = 0; n < perRoom; n++)
                    {
                        Random.InitState(_generator.Seed + _enemies.Count);
                        SpawnGuard(RandomPlace(room, post));
                        yield return null;
                    }
                if (!room.IsGuarded) continue;

                guards[i] = new List<Health>();
                for (int n = 0; n < perRoom; n++)
                {
                    Random.InitState(_generator.Seed + _enemies.Count); // every enemy on its own: a dead one must not move the others
                    guards[i].Add(SpawnGuard(RandomPlace(room)));
                    yield return null;
                }
            }

            foreach (Vector2Int cell in layout.Ambushes)
                for (int n = 0; n < perAmbush; n++)
                {
                    Random.InitState(_generator.Seed + _enemies.Count);
                    SpawnGuard(_generator.CellToWorld(cell) + new Vector3(Random.Range(-1f, 1f), 0f, Random.Range(-1f, 1f)));
                    yield return null;
                }

            IEnumerator things = contents.Fill(stored, room => guards.TryGetValue(room, out List<Health> alive) && alive.Any(enemy => enemy && enemy.CurrentHealth > 0));
            while (things.MoveNext()) yield return null;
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

        BossIsDead = _bosses.Count == 0; // killed before loading, the reward was given then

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
        if (Has(RoundConditions.TwoBosses) && _bosses.Count == 1) _bosses[0].GetComponent<BossRage>().Enrage(true); // the other one fell before loading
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

    /// <summary>The engine tells about a blow before it looks whether the victim is dead: with tape there is no death at all.</summary>
    private void SaveWithTape(CharacterRoleProfile unit)
    {
        Health health = unit.Character.CharacterHealth;
        if (health.CurrentHealth > 0f || Tapes == 0 || State != RoundState.Running && State != RoundState.Returning) return;

        Tapes--;
        unit.GetComponent<MMHealthBar>().Initialization(); // at zero it has hidden for good
        health.SetHealth(health.MaximumHealth * 0.5f);
        health.DamageDisabled();
        StartCoroutine(health.DamageEnabled(TapedTime));
        Sound.Play(SoundId.TapeSaved, unit.transform.position);
        CameraManager.Instance.GetComponent<ManipulatorMode>().Tell(Loc.F("Скотч спас: {0}", unit.DisplayName), 5f);
        SaveSoon();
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
        bool isBoss = _bosses.Contains(enemy), isVictory = isBoss && !Bosses.Any();
        _slot.EnemiesKilled++;
        CollectedResourcesManager.Instance.AddResource(ResourceType.Souls, isVictory ? BossSouls(Distance, Conditions) : 1);
        // In one save with the death: a dead boss gives nothing after loading.
        if (isVictory)
        {
            Sound.Play(SoundId.RoundBossDead); // before the reward: its point and message must yield
            RewardForBoss();
        }
        else
        {
            Sound.Play(SoundId.EnemyDeath, enemy.transform.position);
            if (isBoss)
            {
                SaveProgress();
                Boss.GetComponent<BossRage>().Enrage();
            }
            else SaveSoon();
        }
    }

    private void CloseRound()
    {
        if (State == RoundState.Returning) Sound.Play(SoundId.RoundClosed);
        _generator.RemoveRound();
        // Cargo is kept only in a round, so it goes to the stock with its end. The gifts still work for it.
        foreach (CharacterRoleProfile unit in Tribe)
            if (unit.Gatherer) unit.Gatherer.GiveCargo();
        EndConditions();
        // The wounded recover at home, to the health they have without the gifts.
        foreach (CharacterRoleProfile unit in Tribe)
        {
            _spawner.ApplyStats(unit);
            unit.Character.CharacterHealth.ResetHealthToMaxHealth();
        }
        SetState(RoundState.Loading);
        SaveProgress();
    }

    /// <summary>Neither the conditions nor the gifts nor the tape outlive their round.</summary>
    private void EndConditions()
    {
        Conditions = RoundConditions.None;
        Gifts = AltarGifts.None;
        Tapes = 0;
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

    /// <summary>Null when this enemy was already dead in the stored round or there is no prefab, its number stays taken.</summary>
    /// <param name="toughness">Multiplies health only.</param>
    private Health SpawnEnemy(GameObject prefab, Vector3 place, float strength, List<int> killed, float toughness = 1f)
    {
        if (!prefab || killed.Contains(_enemies.Count))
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
    /// <param name="post">A hangar is big, its enemies stand in groups around such a cell.</param>
    private Vector3 RandomPlace(RoundLayout.Room room, Vector2Int? post = null)
    {
        var cells = post.HasValue ? new RectInt(post.Value - Vector2Int.one, Vector2Int.one * 3) : room.Cells;
        Vector2Int cell = post ?? room.Center;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var candidate = new Vector2Int(Random.Range(cells.xMin, cells.xMax), Random.Range(cells.yMin, cells.yMax));
            if ((candidate - room.Door).sqrMagnitude < 4 || !room.Contains(candidate) || _generator.Layout.Pits.Contains(candidate)) continue;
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
