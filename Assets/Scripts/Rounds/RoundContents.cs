using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>Fills the rooms of a round: resources, blueprints, maps, captives. Everything sleeps in the fog with the lamps.</summary>
[RequireComponent(typeof(StagedDungeonGenerationManager), typeof(FogOfWar))]
[AddComponentMenu("Room Horror/Rounds/Round Contents")]
public class RoundContents : MonoBehaviour
{
    [SerializeField, Tooltip("One prefab for every resource that lies in rounds")] private ResourceNode[] _nodes;
    [SerializeField] private RoundFind _blueprint;
    [SerializeField] private RoundFind _map;
    [SerializeField] private RoundFind _captive;

    private StagedDungeonGenerationManager _generator;
    private FogOfWar _fog;
    private readonly List<ResourceNode> _placed = new List<ResourceNode>();
    private readonly Dictionary<int, RoundFind> _finds = new Dictionary<int, RoundFind>(); // by the index of the room, null when it was taken before loading

    /// <summary>Rooms whose find the tribe has got.</summary>
    public List<int> Taken => _finds.Where(find => !find.Value || find.Value.IsTaken).Select(find => find.Key).ToList();
    /// <summary>What is left in every node, in the order of placing.</summary>
    public List<int> Left => _placed.Select(node => node.CurrentAmount).ToList();

    private void Awake()
    {
        _generator = GetComponent<StagedDungeonGenerationManager>();
        _fog = GetComponent<FogOfWar>();
    }

    /// <summary>Stops after every room, so the caller can go on in the next frame. Random is seeded for every room here.</summary>
    /// <param name="stored">What the tribe has already taken, empty for a new round.</param>
    /// <param name="isGuarded">Does the room with this index still have living guards?</param>
    public IEnumerator Fill(SaveSlot.StoredRound stored, Func<int, bool> isGuarded)
    {
        _placed.Clear();
        _finds.Clear();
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
            }
            yield return null;
        }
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

    private RoundFind Put(RoundFind prefab, int room, Vector2Int cell)
    {
        RoundFind find = Instantiate(prefab, _generator.CellToWorld(cell), Quaternion.identity, _generator.RoundRoot);
        _finds.Add(room, find);
        _fog.Hide(find.gameObject, cell);
        return find;
    }
}
