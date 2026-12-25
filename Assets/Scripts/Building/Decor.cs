using System;
using System.Collections.Generic;
using GameModes;
using GameResources;
using UnityEngine;

/// <summary>Kinds of decor. Slots keep the names, but the price list in the prefab keeps the numbers: new kinds go to the end.</summary>
public enum DecorType { NewYearTree, Snowman, Gifts, Lamp }

/// <summary>Decor of the base: the price list, the things that stand and their cells in the save slot.</summary>
[RequireComponent(typeof(DungeonMaster))]
[AddComponentMenu("Room Horror/Building/Decor")]
public class Decor : MonoBehaviour
{
    [Serializable]
    public class Item
    {
        public DecorType Type;
        public string Title;
        public string Note;
        public Sprite Picture;
        public BaseBuilding Prefab;
        [Min(0)] public int Cardboard;

        public Price Price => new Price(Cardboard);
    }

    private const float Refund = 0.5f;

    [SerializeField] private Item[] _items;

    private readonly Dictionary<BaseBuilding, Item> _standing = new Dictionary<BaseBuilding, Item>();

    public static Decor Current { get; private set; }

    public Item[] Items => _items;

    private void Awake() => Current = this;

    private void OnDestroy()
    {
        if (Current == this) Current = null;
    }

    /// <summary>Puts the decor of the save slot where it stood.</summary>
    public void Restore()
    {
        foreach (SaveSlot.StoredDecor stored in SaveSlot.Current.Decor)
        {
            Item item = Array.Find(_items, candidate => candidate.Type.ToString() == stored.Type);
            if (item != null) Put(item, stored.Cell);
            else Debug.LogWarning($"[Decor] Unknown decor '{stored.Type}' of the save slot is skipped.", this);
        }
    }

    /// <summary>Pays and places. False when the place is taken or the cardboard is not enough.</summary>
    public bool TryBuild(Item item, Vector2Int cell)
    {
        if (BaseGrid.Check(cell, item.Prefab.Size) != BaseGrid.Place.Free || !item.Price.TryPay()) return false;
        Put(item, cell);
        Store();
        return true;
    }

    /// <summary>Lets the player choose the place, the click pays.</summary>
    public BuilderMode.Plan PlanOf(Item item) => new BuilderMode.Plan { Title = item.Title, Prefab = item.Prefab, Build = cell => TryBuild(item, cell) };

    /// <summary>What comes back for a standing thing.</summary>
    public Price RefundOf(BaseBuilding building) => _standing[building].Price * Refund;

    public void Remove(BaseBuilding building)
    {
        if (!_standing.ContainsKey(building)) return;
        Sound.Play(SoundId.Recycled);
        RefundOf(building).Give();
        _standing.Remove(building);
        building.gameObject.SetActive(false); // the place is free at once
        Destroy(building.gameObject);
        Store();
    }

    private void Put(Item item, Vector2Int cell)
    {
        BaseBuilding building = Instantiate(item.Prefab, transform.parent);
        building.Setup(item.Title, null, cell, _ => Store());
        _standing.Add(building, item);
    }

    private void Store()
    {
        SaveSlot.Current.Decor.Clear();
        foreach (var pair in _standing) SaveSlot.Current.Decor.Add(new SaveSlot.StoredDecor { Type = pair.Value.Type.ToString(), Cell = pair.Key.Cell });
        RoundManager.Instance.SaveProgress();
    }
}
