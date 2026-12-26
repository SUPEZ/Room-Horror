using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GameResources;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>Progress of one save slot. The base seed is here too: the base and its decals look the same for the whole slot.</summary>
[Serializable]
public sealed class SaveSlot
{
    [Serializable]
    public struct StoredResource
    {
        public ResourceType Type;
        public int Amount;
    }

    [Serializable]
    public struct StoredDecor
    {
        /// <summary>Name of a DecorType: a kind this version does not know is skipped, not taken for another one.</summary>
        public string Type;
        public Vector2Int Cell;
    }

    [Serializable]
    public struct StoredTable
    {
        public Vector2Int Cell;
        public bool IsBig;
    }

    /// <summary>What the player has chosen in the round window.</summary>
    [Serializable]
    public struct RoundChoice
    {
        /// <summary>0 means that nothing has been chosen yet.</summary>
        public int Distance;
        public StagedDungeonGenerationManager.CorridorSide Exit;
        public RoundConditions Conditions;
    }

    /// <summary>A round the player has left in the middle: enough to build it again and to put everything where it was.</summary>
    [Serializable]
    public sealed class StoredRound
    {
        /// <summary>0 means that the tribe was at the base.</summary>
        public int Distance;
        public StagedDungeonGenerationManager.CorridorSide Exit;
        public int Seed;
        /// <summary>The plan depends on them as well as on the seed.</summary>
        public RoundPerks Perks;
        public RoundConditions Conditions;
        /// <summary>Gifts of the altars, they work until the end of the round.</summary>
        public AltarGifts Gifts;
        /// <summary>Rolls of tape that have not saved anybody yet.</summary>
        public int Tapes;
        /// <summary>Only in slots from the time before the perks, Read turns it into RoundPerks.Blueprint.</summary>
        public bool WithBlueprint;
        /// <summary>Print of the plan. Another one means that the generator has changed and the numbers below fit nothing.</summary>
        public int Plan;
        /// <summary>The tribe was on the way home.</summary>
        public bool IsReturning;
        /// <summary>Cells without fog.</summary>
        public List<Vector2Int> Open = new List<Vector2Int>();
        /// <summary>Dead enemies by the order of spawning.</summary>
        public List<int> Killed = new List<int>();
        /// <summary>Rooms whose blueprint, tape or captive was taken. The dead ends are counted after the rooms: a taken cache, a used altar.</summary>
        public List<int> Taken = new List<int>();
        /// <summary>Every use of a deal in the shops: the number of the dead end * RoundPlace.Offers + the number of the deal.</summary>
        public List<int> Deals = new List<int>();
        /// <summary>Hidden rooms whose fragile wall a scientist has found, and those whose wall is broken, by the index of the room.</summary>
        public List<int> FoundWalls = new List<int>();
        public List<int> BrokenWalls = new List<int>();
        /// <summary>What is left in every resource node, in the order of placing.</summary>
        public List<int> Left = new List<int>();
        /// <summary>Places, health and cargo of the tribe in the order of Squad.</summary>
        public List<Vector3> Places = new List<Vector3>();
        public List<int> Healths = new List<int>();
        public List<StoredResource> Cargo = new List<StoredResource>();
    }

    public const int Count = 3;
    private const string LastSlotKey = "RoomHorror.LastSlot";
    // Windows itself can hold a file that has just been written: about one replacement in a few thousand is refused, even without the game.
    private const int WriteAttempts = 4;
    private const int WriteRetryDelay = 50; // milliseconds

    public int BaseSeed;
    public int RoundsWon;
    public int LongestWin;

    [Header("What the tribe has been through")]
    public int RoundsStarted;
    public int RoomsExplored;
    public int EnemiesKilled;
    public int UnitsLost;
    /// <summary>Seconds in the game.</summary>
    public float PlayTime;

    public List<StoredResource> Resources = new List<StoredResource>();
    /// <summary>Levels indexed by MachineType.</summary>
    public List<int> Machines = new List<int>();
    /// <summary>Cells of BaseGrid indexed by MachineType. Slots of the first version have none, their machines stood at fixed places.</summary>
    public List<Vector2Int> MachineCells = new List<Vector2Int>();
    /// <summary>Machines whose blueprints were found. A machine that is already built is known without it.</summary>
    public List<MachineType> Blueprints = new List<MachineType>();
    public List<StoredDecor> Decor = new List<StoredDecor>();
    /// <summary>Tables of the scientists.</summary>
    public List<StoredTable> Tables = new List<StoredTable>();
    /// <summary>All that scientists have gathered, levels and points are counted from it.</summary>
    public int Scholarship;
    /// <summary>Names of learnt UpgradeType: a node this version does not know stays in the list and does nothing.</summary>
    public List<string> Upgrades = new List<string>();
    /// <summary>Names of the UpgradeType whose switch of Automation is on. Empty in older slots: nothing works by itself.</summary>
    public List<string> Automation = new List<string>();
    /// <summary>Only in slots from the time before the groups, TribeBehavior gives it to the workers.</summary>
    public bool WorkersRetreat;
    /// <summary>Groups of TribeBehavior, the first one of a role takes its new tribesmen. Empty in older slots.</summary>
    public List<TribeGroup> Groups = new List<TribeGroup>();
    /// <summary>False in slots from the time when scientists fought by default: Read lets them run away once, later the choice is the player's.</summary>
    public bool ScientistsFlee;
    /// <summary>Levels indexed by SoulUpgradeType.</summary>
    public List<int> SoulLevels = new List<int>();
    /// <summary>Distance, exit and conditions of the next round.</summary>
    public RoundChoice NextRound;
    /// <summary>What the rounds have brought since they follow each other by themselves. The switch begins it again.</summary>
    public AutoRounds.Tally RoundsInARow = new AutoRounds.Tally();
    public List<CharacterRoleType> Squad = new List<CharacterRoleType>();
    /// <summary>Names given by the player, in the order of Squad. Empty means the title of the role.</summary>
    public List<string> Names = new List<string>();
    /// <summary>Numbers of the groups in Groups, in the order of Squad.</summary>
    public List<int> SquadGroups = new List<int>();
    public StoredRound Round = new StoredRound();

    private static SaveSlot _current;
    /// <summary>The write on its way, its result is the error message or null.</summary>
    private static Task<string> _writing;
    private static bool _isStored = true;

    [NonSerialized] private int _index;

    /// <summary>How long the slot was not played before it was opened, zero for a new game.</summary>
    public TimeSpan ClosedFor { get; private set; }

    public static int CurrentIndex => Current._index;

    public static SaveSlot Current
    {
        get
        {
            if (_current == null) Open(PlayerPrefs.GetInt(LastSlotKey, 0));
            return _current;
        }
    }

    /// <summary>Opens a slot, a missing or damaged file gives a new game.</summary>
    /// <param name="remember">False for checks: the player's last slot stays selected.</param>
    public static void Open(int index, bool remember = true)
    {
        _current = Read(index) ?? CreateNew();
        _current._index = index;
        // In UTC: the change to summer time is not an hour of play. A clock that was set back gives nothing.
        TimeSpan away = Exists(index) ? DateTime.UtcNow - File.GetLastWriteTimeUtc(PathOf(index)) : TimeSpan.Zero;
        _current.ClosedFor = away > TimeSpan.Zero ? away : TimeSpan.Zero;
        if (!remember) return;

        PlayerPrefs.SetInt(LastSlotKey, index);
        PlayerPrefs.Save();
    }

    public static bool Exists(int index)
    {
        Flush();
        return File.Exists(PathOf(index));
    }

    /// <summary>What lies in a slot, without opening it. Null for a slot without a game.</summary>
    public static SaveSlot Peek(int index) => index == CurrentIndex ? Current : Read(index);

    public static DateTime SavedAt(int index)
    {
        Flush();
        return File.GetLastWriteTime(PathOf(index));
    }

    public static void Delete(int index)
    {
        Flush();
        File.Delete(PathOf(index));
        if (_current != null && _current._index == index) _current = null;
    }

    /// <summary>The file is written in the background: replacing it takes long enough to be seen as a hitch.</summary>
    public void Save()
    {
        Flush(); // one write at a time keeps their order
        string path = PathOf(_index);
        string json = JsonUtility.ToJson(this, true); // on the main thread: the game goes on changing the slot
        int number = _index + 1;
        _writing = Task.Run(() => Write(path, json, number));
    }

    /// <summary>Waits for the file and reports a failed write. Needed before the file is touched and before leaving.</summary>
    /// <param name="wait">False only takes the result of a write that is over.</param>
    /// <returns>False after a failed write, until the next good one: the file is older than the game.</returns>
    public static bool Flush(bool wait = true)
    {
        if (_writing == null || (!wait && !_writing.IsCompleted)) return _isStored;
        string error = _writing.Result;
        _writing = null;
        if (error != null && _isStored) Debug.LogError(error); // the retries stay silent
        return _isStored = error == null;
    }

    private static string Write(string path, string json, int number)
    {
        string temporary = path + ".tmp";
        for (int attempt = 1;; attempt++)
        {
            try
            {
                // A crash in the middle of writing must not damage the previous save.
                File.WriteAllText(temporary, json);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return null;
            }
            catch (Exception) when (attempt < WriteAttempts)
            {
                Thread.Sleep(WriteRetryDelay);
            }
            catch (Exception exception) // anything left in the task would be lost or break the next Flush
            {
                return $"[SaveSlot] Slot {number} was not saved to {path}: {exception.Message}";
            }
        }
    }

    private static SaveSlot CreateNew() => new SaveSlot
    {
        BaseSeed = Random.Range(1, int.MaxValue / 2), // the generator adds iteration numbers to the seed
        Squad = { CharacterRoleType.Worker },
        ScientistsFlee = true
    };

    private static SaveSlot Read(int index)
    {
        Flush();
        string path = PathOf(index);
        if (!File.Exists(path)) return null;

        try
        {
            SaveSlot slot = JsonUtility.FromJson<SaveSlot>(File.ReadAllText(path)) ?? throw new ArgumentException("the file is empty");
            if (slot.Round.WithBlueprint) slot.Round.Perks |= RoundPerks.Blueprint;
            const RoundConditions known = RoundConditions.Crowd | RoundConditions.AngryBoss | RoundConditions.TwoBosses;
            slot.Round.Conditions &= known; // an older slot can have the condition without lamps: the boss would still pay souls for it
            slot.NextRound.Conditions &= known;
            foreach (TribeGroup group in slot.Groups)
            {
                TribeWork[] choices = TribeBehavior.ChoicesOf(group.Role);
                if (Array.IndexOf(choices, group.Work) < 0) group.Work = choices[0]; // FirstWait, or a work of a newer version
                if (!slot.ScientistsFlee && group.Role == CharacterRoleType.Scientist) group.Flees = true;
            }
            slot.ScientistsFlee = true;
            return slot;
        }
        catch (Exception exception) when (exception is ArgumentException || exception is IOException)
        {
            string aside = path + ".broken";
            Debug.LogError($"[SaveSlot] Slot {index + 1} cannot be read ({exception.Message}). It is kept as {aside}, a new game starts.");
            File.Copy(path, aside, true);
            return null;
        }
    }

    private static string PathOf(int index) => Path.Combine(Application.persistentDataPath, $"slot{index + 1}.json");
}
