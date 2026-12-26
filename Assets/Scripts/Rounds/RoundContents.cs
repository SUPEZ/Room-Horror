using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Fills a round: resources, blueprints, maps, captives and the camp in the rooms, caches, altars and shops in the dead ends.
/// Everything sleeps in the fog with the lamps. Knows the kinds of enemies too.
/// </summary>
[RequireComponent(typeof(StagedDungeonGenerationManager), typeof(FogOfWar))]
[AddComponentMenu("Room Horror/Rounds/Round Contents")]
public class RoundContents : MonoBehaviour
{
    private const int DeadEndSeed = 5000; // far from the seeds of the rooms and of the enemies

    [SerializeField, Tooltip("One prefab for every resource that lies in rounds")] private ResourceNode[] _nodes;
    [SerializeField] private RoundFind _blueprint;
    [SerializeField] private RoundFind _map;
    [SerializeField] private RoundFind _captive;
    [SerializeField, Tooltip("Stands in the room of the upgrade «Привал»")] private RoundCamp _camp;

    [Header("Dead ends")]
    [SerializeField] private RoundFind _cache;
    [SerializeField] private RoundPlace _altar;
    [SerializeField] private RoundPlace _shop;

    [Header("Enemies")]
    [SerializeField, Tooltip("All kinds, the plain crate first")] private EnemyKind[] _enemies = Array.Empty<EnemyKind>();

    private StagedDungeonGenerationManager _generator;
    private FogOfWar _fog;
    private readonly List<ResourceNode> _placed = new List<ResourceNode>();
    private readonly Dictionary<int, RoundFind> _finds = new Dictionary<int, RoundFind>(); // by the index of the room or of the dead end, null when it was taken before loading
    private readonly Dictionary<int, RoundPlace> _places = new Dictionary<int, RoundPlace>(); // altars and shops, the dead ends are counted after the rooms

    /// <summary>Rooms and dead ends whose find the tribe has got, and used altars.</summary>
    public List<int> Taken => _finds.Where(find => !find.Value || find.Value.IsTaken).Select(find => find.Key)
        .Concat(_places.Where(place => place.Value.IsUsed).Select(place => place.Key)).ToList();
    /// <summary>Every use of a deal, see SaveSlot.StoredRound.Deals.</summary>
    public List<int> Deals => _places.SelectMany(place => Enumerable.Range(0, RoundPlace.Offers)
        .SelectMany(deal => Enumerable.Repeat(place.Key * RoundPlace.Offers + deal, place.Value.MadeOf(deal)))).ToList();
    /// <summary>What is left in every node, in the order of placing.</summary>
    public List<int> Left => _placed.Select(node => node.CurrentAmount).ToList();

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
        _places.Clear();
        foreach (Lamp lamp in _generator.RoundRoot.GetComponentsInChildren<Lamp>())
            _fog.Hide(lamp.gameObject, _fog.CellOf(lamp.transform.position - lamp.transform.forward)); // the forward axis points into the wall

        List<RoundLayout.Room> rooms = _generator.Layout.Rooms;
        for (int i = 0; i < rooms.Count; i++)
        {
            RoundLayout.Room room = rooms[i];
            int index = i;
            Random.InitState(_generator.Seed + i); // every room on its own: something taken must not change the others
            if (stored.Taken.Contains(i))
            {
                _finds.Add(i, null);
                continue;
            }

            switch (room.Kind)
            {
                case RoundLayout.RoomKind.Resources:
                    PutNode(room.Resource, room.Center, stored.Left);
                    break;
                case RoundLayout.RoomKind.Storage:
                    foreach (Vector2Int cell in room.AllCells.Where(cell => (cell - room.Door).sqrMagnitude > 1).OrderBy(_ => Random.value).Take(Random.Range(3, 5)))
                        PutNode(room.Resource, cell, stored.Left);
                    break;
                case RoundLayout.RoomKind.Blueprint:
                    if (DungeonMaster.Current.NextUnknown is MachineType machine) Put(_blueprint, i, room.Center).Machine = machine;
                    break;
                case RoundLayout.RoomKind.Map:
                    Put(_map, i, room.Center);
                    break;
                case RoundLayout.RoomKind.Captive:
                    RoundFind captive = Put(_captive, i, room.Center);
                    captive.Role = (CharacterRoleType)Random.Range((int)CharacterRoleType.Warrior, (int)CharacterRoleType.Scientist + 1);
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
    }

    /// <summary>One kind of resource: the longer the round and the farther the dead end, the more of it.</summary>
    private void PutCache(int index, Vector2Int cell, int seed, SaveSlot.StoredRound stored)
    {
        if (stored.Taken.Contains(index))
        {
            _finds.Add(index, null);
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
        Put(_cache, index, cell).Loot = loot * ((1f + distance / 100f) * Mathf.Lerp(0.75f, 1.25f, layout.DepthOf(cell) / distance));
    }

    /// <summary>A used altar stands there too.</summary>
    private void PutPlace(RoundPlace prefab, int index, Vector2Int cell, SaveSlot.StoredRound stored)
    {
        RoundPlace place = Instantiate(prefab, _generator.CellToWorld(cell), Quaternion.identity, _generator.RoundRoot);
        place.Setup(_generator.DistanceToBoss, stored.Taken.Contains(index), deal => stored.Deals.Count(made => made == index * RoundPlace.Offers + deal));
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
        _fog.Hide(find.gameObject, cell);
        return find;
    }
}
