using System;
using System.Collections.Generic;
using System.Linq;
using GameResources;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// An altar or a shop in a dead end (docs-roomhorror/specs/dungeon-places.md). It sleeps in the fog like a find. A click opens its window,
/// nobody has to come: the choice matters here, not the way.
/// </summary>
[AddComponentMenu("Room Horror/Rounds/Round Place")]
public sealed class RoundPlace : MonoBehaviour
{
    public enum Kind { Altar, Shop }

    [Serializable]
    public struct Deal
    {
        public ResourceType Give;
        [Min(1)] public int GiveAmount;
        public ResourceType Get;
        [Min(1)] public int GetAmount;
        [Min(0), Tooltip("Shorter rounds do not have it")] public int FromDistance;
    }

    /// <summary>Gifts on an altar, deals in a shop.</summary>
    public const int Offers = 3;
    /// <summary>One deal can be made so many times.</summary>
    public const int DealLimit = 3;

    [SerializeField] private Kind _kind;
    [SerializeField, Tooltip("All that shops exchange, every shop has three of them")] private Deal[] _deals =
    {
        new Deal { Give = ResourceType.Wood, GiveAmount = 150, Get = ResourceType.Souls, GetAmount = 6 },
        new Deal { Give = ResourceType.Metal, GiveAmount = 60, Get = ResourceType.Souls, GetAmount = 8 },
        new Deal { Give = ResourceType.Circuits, GiveAmount = 20, Get = ResourceType.Souls, GetAmount = 12, FromDistance = 60 },
        new Deal { Give = ResourceType.Wood, GiveAmount = 120, Get = ResourceType.Metal, GetAmount = 40 },
        new Deal { Give = ResourceType.Metal, GiveAmount = 50, Get = ResourceType.Wood, GetAmount = 140 },
        new Deal { Give = ResourceType.Metal, GiveAmount = 90, Get = ResourceType.Circuits, GetAmount = 25, FromDistance = 60 }
    };

    private readonly int[] _made = new int[Offers];
    private bool _isFree;

    /// <summary>The player has clicked an altar or a shop.</summary>
    public static event Action<RoundPlace> Clicked;

    public Kind Type => _kind;
    /// <summary>Three of the four gifts, empty in a shop.</summary>
    public IReadOnlyList<AltarGifts> Gifts { get; private set; } = Array.Empty<AltarGifts>();
    /// <summary>Souls for one gift, 0 on an altar of a hidden room.</summary>
    public int GiftPrice => _isFree ? 0 : 4 + RoundManager.Instance.Distance / 10;
    /// <summary>The altar has given its gift.</summary>
    public bool IsUsed { get; private set; }
    /// <summary>Three deals, one of them at least gives souls. Empty on an altar.</summary>
    public IReadOnlyList<Deal> Deals { get; private set; } = Array.Empty<Deal>();

    /// <summary>Chooses what is offered here, the caller has seeded Random.</summary>
    /// <param name="made">How many times every deal was made before loading.</param>
    public void Setup(int distance, bool isUsed, Func<int, int> made, bool isFree = false)
    {
        IsUsed = isUsed;
        _isFree = isFree;
        if (_kind == Kind.Altar)
        {
            Gifts = new[] { AltarGifts.Fury, AltarGifts.ThickCardboard, AltarGifts.QuickFeet, AltarGifts.Bounty }.OrderBy(_ => Random.value).Take(Offers).ToList();
            return;
        }

        List<Deal> known = _deals.Where(deal => deal.FromDistance <= distance).OrderBy(_ => Random.value).ToList();
        Deal forSouls = known.First(deal => deal.Get == ResourceType.Souls);
        known.Remove(forSouls);
        Deals = known.Take(Offers - 1).Prepend(forSouls).ToList();
        for (int i = 0; i < Offers; i++) _made[i] = made(i);
    }

    public void Click() => Clicked?.Invoke(this);

    /// <summary>False when the altar is empty, the gift works already or there are not enough souls.</summary>
    public bool TryTakeGift(AltarGifts gift)
    {
        if (IsUsed || !Gifts.Contains(gift) || (RoundManager.Instance.Gifts & gift) != 0
            || !_isFree && !CollectedResourcesManager.Instance.TrySpendResource(ResourceType.Souls, GiftPrice)) return false;
        IsUsed = true; // before the gift: it saves the round
        Sound.Play(SoundId.AltarGift, transform.position);
        RoundManager.Instance.AddGift(gift);
        return true;
    }

    /// <summary>How many times this deal was made.</summary>
    public int MadeOf(int deal) => _made[deal];

    /// <summary>False when the deal is used up or there is not enough to give.</summary>
    public bool TryTrade(int deal)
    {
        Deal offered = Deals[deal];
        if (_made[deal] >= DealLimit || !CollectedResourcesManager.Instance.TrySpendResource(offered.Give, offered.GiveAmount)) return false;
        _made[deal]++;
        CollectedResourcesManager.Instance.AddResource(offered.Get, offered.GetAmount);
        Sound.Play(SoundId.ShopDeal, transform.position);
        RoundManager.Instance.SaveProgress();
        return true;
    }
}
