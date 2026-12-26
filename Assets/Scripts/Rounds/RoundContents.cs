using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using UnityEngine;
using UnityEngine.Serialization;
using Random = UnityEngine.Random;

/// <summary>
/// Fills a round: resources, blueprints, tape, captives and the camp in the rooms, caches, altars and shops in the dead ends.
/// Everything sleeps in the fog with the lamps. Knows the kinds of enemies too.
/// </summary>
[RequireComponent(typeof(StagedDungeonGenerationManager), typeof(FogOfWar))]
[AddComponentMenu("Room Horror/Rounds/Round Contents")]
public class RoundContents : MonoBehaviour
{
    private const int DeadEndSeed = 5000; // far from the seeds of the rooms and of the enemies
    private const int HiddenSeed = 9000;
    private const int MostHiddenFinds = 4; // numbers one hidden room takes in SaveSlot.StoredRound.Taken

    [SerializeField, Tooltip("One prefab for every resource that lies in rounds")] private ResourceNode[] _nodes;
    [SerializeField] private RoundFind _blueprint;
    [SerializeField, FormerlySerializedAs("_map")] private RoundFind _tape;
    [SerializeField] private RoundFind _captive;
    [SerializeField, Tooltip("Stands in the room of the upgrade «Привал»")] private RoundCamp _camp;

    [Header("Dead ends")]
    [SerializeField] private RoundFind _cache;
    [SerializeField] private RoundPlace _altar;
    [SerializeField] private RoundPlace _shop;

    [Header("Hidden rooms")]
    [SerializeField] private FragileWall _fragileWall;

    [Header("Enemies")]
    [SerializeField, Tooltip("All kinds, the plain crate first")] private EnemyKind[] _enemies = Array.Empty<EnemyKind>();

    private StagedDungeonGenerationManager _generator;
    private FogOfWar _fog;
    private readonly List<ResourceNode> _placed = new List<ResourceNode>();
    private readonly Dictionary<int, RoundFind> _finds = new Dictionary<int, RoundFind>(); // by the index of the room or of the dead end, null when it was taken before loading
    private readonly Dictionary<int, (RoundFind.Kind kind, Vector2Int cell)> _spots = new Dictionary<int, (RoundFind.Kind, Vector2Int)>(); // of all finds, the taken ones too
    private readonly Dictionary<int, RoundPlace> _places = new Dictionary<int, RoundPlace>(); // altars and shops, the dead ends are counted after the rooms

    /// <summary>Rooms and dead ends whose find the tribe has got, and used altars.</summary>
    public List<int> Taken => _finds.Where(find => !find.Value || find.Value.IsTaken).Select(find => find.Key)
        .Concat(_places.Where(place => place.Value.IsUsed).Select(place => place.Key)).ToList();
    /// <summary>Every use of a deal, see SaveSlot.StoredRound.Deals.</summary>
    public List<int> Deals => _places.SelectMany(place => Enumerable.Range(0, RoundPlace.Offers)
        .SelectMany(deal => Enumerable.Repeat(place.Key * RoundPlace.Offers + deal, place.Value.MadeOf(deal)))).ToList();
    /// <summary>What is left in every node, in the order of placing.</summary>
    public List<int> Left => _placed.Select(node => node.CurrentAmount).ToList();

    // For the journal of the round, read only.
    public IReadOnlyDictionary<int, RoundFind> Finds => _finds;
    public (RoundFind.Kind kind, Vector2Int cell) SpotOf(int number) => _spots[number];
    public IReadOnlyDictionary<int, RoundPlace> Places => _places;
    public IReadOnlyList<ResourceNode> Nodes => _placed;

    public Sprite PictureOf(RoundFind.Kind kind) => (kind == RoundFind.Kind.Blueprint ? _blueprint : kind == RoundFind.Kind.Tape ? _tape
        : kind == RoundFind.Kind.Captive ? _captive : _cache).GetComponentInChildren<SpriteRenderer>(true).sprite;

    /// <summary>Kinds of enemies a round of this distance can have.</summary>
    public IEnumerable<EnemyKind> KindsAt(int distance) => _enemies.Where(kind => kind.FromDistance <= distance);

    /// <summary>One of the kinds by their weights, the caller has seeded Random. Null when there are none.</summary>
    public EnemyKind ChooseKind(int distance)
    {
        List<EnemyKind> kinds = KindsAt(distance).ToList();
        int dice = Random.Range(0, kinds.Sum(kind => kind.Weight));
        return kinds.Find(kind => (dice -= kind.Weight) < 0);
    }

    private void Awake()
    {
        _generator = GetComponent<StagedDungeonGenerationManager>();
        _fog = GetComponent<FogOfWar>();
    }

    /// <summary>Stops after every room and dead end, so the caller can go on in the next frame. Random is seeded for each of them here.</summary>
    /// <param name="stored">What the tribe has already taken, empty for a new round.</param>
    /// <param name="isGuarded">Does the room with this index still have living guards?</param>
    public IEnumerator Fill(SaveSlot.StoredRound stored, Func<int, bool> isGuarded)
    {
        _placed.Clear();
        _finds.Clear();
        _spots.Clear();
        _places.Clear();
        foreach (Lamp lamp in _generator.RoundRoot.GetComponentsInChildren<Lamp>())
            _fog.Hide(lamp.gameObject, _fog.CellOf(lamp.transform.position - lamp.transform.forward)); // the forward axis points into the wall

        List<RoundLayout.Room> rooms = _generator.Layout.Rooms;
        for (int i = 0; i < rooms.Count; i++)
        {
            RoundLayout.Room room = rooms[i];
            int index = i;
            Random.InitState(_generator.Seed + i); // every room on its own: something taken must not change the others
            if (room.Kind == RoundLayout.RoomKind.Hangar)
            {
                for (int n = 0; n < room.Stock.Count - 1; n++) PutNode(_generator.Layout.ResourceAt(room.Stock[n], new System.Random(_generator.Seed + i * 10 + n)), room.Stock[n], stored.Left);
                PutCache(i, room.Stock[room.Stock.Count - 1], _generator.Seed + i, stored);
                yield return null;
                continue;
            }
            if (stored.Taken.Contains(i))
            {
                Skip(i, room.Kind == RoundLayout.RoomKind.Blueprint ? RoundFind.Kind.Blueprint : room.Kind == RoundLayout.RoomKind.Tape ? RoundFind.Kind.Tape : RoundFind.Kind.Captive, room.Center);
                continue;
            }

            switch (room.Kind)
            {
                case RoundLayout.RoomKind.Resources:
                    PutNode(room.Resource, room.Center, stored.Left);
                    break;
                case RoundLayout.RoomKind.Storage:
                    foreach (Vector2Int cell in room.AllCells.Where(cell => (cell - room.Door).sqrMagnitude > 1 && !_generator.Layout.Pits.Contains(cell)).OrderBy(_ => Random.value).Take(Random.Range(3, 5)))
                        PutNode(room.Resource, cell, stored.Left);
                    break;
                case RoundLayout.RoomKind.Blueprint:
                    if (DungeonMaster.Current.NextUnknown is MachineType machine) Put(_blueprint, i, room.Center).Machine = machine;
                    break;
                case RoundLayout.RoomKind.Tape:
                    Put(_tape, i, room.Center);
                    break;
                case RoundLayout.RoomKind.Captive:
                    RoundFind captive = Put(_captive, i, room.Center);
                    captive.Role = RandomRole();
                    captive.IsGuarded = () => isGuarded(index);
                    break;
                case RoundLayout.RoomKind.Camp:
                    _fog.Hide(Instantiate(_camp, _generator.CellToWorld(room.Center), Quaternion.identity, _generator.RoundRoot).gameObject, room.Center);
                    break;
            }
            yield return null;
        }

        List<Vector2Int> deadEnds = _generator.Layout.DeadEnds;
        for (int i = 0; i < deadEnds.Count; i++)
        {
            int seed = _generator.Seed + DeadEndSeed + i;
            Random.InitState(seed);
            int dice = Random.Range(0, 100);
            if (dice < 35) PutCache(rooms.Count + i, deadEnds[i], seed, stored);
            else if (dice < 50) PutPlace(_altar, rooms.Count + i, deadEnds[i], stored);
            else if (dice < 65) PutPlace(_shop, rooms.Count + i, deadEnds[i], stored);
            yield return null;
        }

        // After everything else: the numbers of the others do not depend on the hidden rooms.
        int hidden = 0;
        for (int i = 0; i < rooms.Count; i++)
        {
            if (rooms[i].Kind != RoundLayout.RoomKind.Hidden) continue;
            FillHidden(rooms[i], i, rooms.Count + deadEnds.Count + hidden++ * MostHiddenFinds, stored);
            yield return null;
        }
    }

    private static CharacterRoleType RandomRole() => (CharacterRoleType)Random.Range((int)CharacterRoleType.Warrior, (int)CharacterRoleType.Scientist + 1);

    /// <summary>A hoard, an altar that takes nothing, or a storage nobody guards, and the fragile wall in front of it.</summary>
    /// <param name="number">The first of its numbers in the list of taken finds.</param>
    private void FillHidden(RoundLayout.Room room, int index, int number, SaveSlot.StoredRound stored)
    {
        var outward = new Vector3(room.Outward.x, 0f, room.Outward.y);
        Vector3 edge = (_generator.CellToWorld(room.Door) + _generator.CellToWorld(room.Door + room.Outward)) * 0.5f;
        Instantiate(_fragileWall, edge + outward * FragileWall.StandOff, Quaternion.LookRotation(-outward), _generator.RoundRoot)
            .Setup(_generator.Layout, index, stored.FoundWalls.Contains(index), stored.BrokenWalls.Contains(index));

        int seed = _generator.Seed + HiddenSeed + index;
        Random.InitState(seed);
        int dice = Random.Range(0, 100);
        // The cell behind the entrance comes first: only a find lies there, the obstacle of a node or of an altar would close the room.
        List<Vector2Int> cells = room.AllCells.Where(cell => cell != room.Door).OrderBy(cell => cell == room.Door - room.Outward ? -1f : Random.value).ToList();
        if (dice < 45)
        {
            int caches = Random.Range(2, 4);
            for (int i = 0; i < caches; i++) PutCache(number + i, cells[i], seed + i, stored, 2f);
        }
        else if (dice < 70) PutPlace(_altar, number, cells[cells.Count - 1], stored, true);
        else
        {
            int nodes = Random.Range(2, 4);
            for (int i = 1; i <= nodes; i++) PutNode(_generator.Layout.ResourceAt(cells[i], new System.Random(seed + i)), cells[i], stored.Left);
            bool isCaptive = Random.value < 0.5f;
            CharacterRoleType role = RandomRole();
            if (stored.Taken.Contains(number)) Skip(number, isCaptive ? RoundFind.Kind.Captive : RoundFind.Kind.Tape, cells[0]);
            else if (isCaptive) Put(_captive, number, cells[0]).Role = role;
            else Put(_tape, number, cells[0]);
        }
    }

    /// <summary>One kind of resource: the longer the round and the farther the dead end, the more of it.</summary>
    private void PutCache(int index, Vector2Int cell, int seed, SaveSlot.StoredRound stored, float richness = 1f)
    {
        if (stored.Taken.Contains(index))
        {
            Skip(index, RoundFind.Kind.Cache, cell);
            return;
        }

        RoundLayout layout = _generator.Layout;
        float distance = _generator.DistanceToBoss;
        Price loot = layout.ResourceAt(cell, new System.Random(seed)) switch
        {
            ResourceType.Metal => new Price(0, 16),
            ResourceType.Circuits => new Price(0, 0, 7),
            _ => new Price(40)
        };
        Put(_cache, index, cell).Loot = loot * (richness * (1f + distance / 100f) * Mathf.Lerp(0.75f, 1.25f, layout.DepthOf(cell) / distance));
    }

    /// <summary>A used altar stands there too.</summary>
    private void PutPlace(RoundPlace prefab, int index, Vector2Int cell, SaveSlot.StoredRound stored, bool isFree = false)
    {
        RoundPlace place = Instantiate(prefab, _generator.CellToWorld(cell), Quaternion.identity, _generator.RoundRoot);
        place.Setup(_generator.DistanceToBoss, stored.Taken.Contains(index), deal => stored.Deals.Count(made => made == index * RoundPlace.Offers + deal), isFree);
        _places.Add(index, place);
        _fog.Hide(place.gameObject, cell);
    }

    private void PutNode(ResourceType type, Vector2Int cell, List<int> left)
    {
        ResourceNode prefab = Array.Find(_nodes, node => node.Type == type);
        Vector3 place = _generator.CellToWorld(cell) + Vector3.up * prefab.transform.position.y;
        ResourceNode node = Instantiate(prefab, place, Quaternion.identity, _generator.RoundRoot);
        node.Restore(_placed.Count < left.Count ? left[_placed.Count]
            : Mathf.RoundToInt(node.StartingAmount * (1f + _generator.PerkValue(RoundPerks.RichVeins, UpgradeType.RichVeins) / 100f)));
        _placed.Add(node);
        if (!node.IsDepleted) _fog.Hide(node.gameObject, cell); // the fog would wake an empty one
    }

    private RoundFind Put(RoundFind prefab, int index, Vector2Int cell)
    {
        RoundFind find = Instantiate(prefab, _generator.CellToWorld(cell), Quaternion.identity, _generator.RoundRoot);
        _finds.Add(index, find);
        _spots.Add(index, (prefab.Type, cell));
        _fog.Hide(find.gameObject, cell);
        return find;
    }

    /// <summary>The tribe has got it before loading.</summary>
    private void Skip(int index, RoundFind.Kind kind, Vector2Int cell)
    {
        _finds.Add(index, null);
        _spots.Add(index, (kind, cell));
    }
}
