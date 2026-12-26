using GameResources;
using TMPro;
using UnityEngine;

/// <summary>The window of an altar or a shop (docs-roomhorror/specs/dungeon-places.md). One for all, it shows the clicked place.</summary>
[AddComponentMenu("Room Horror/UI/Place Window")]
public sealed class PlaceWindow : MonoBehaviour
{
    [SerializeField, Tooltip("One per offer")] private ShopRow[] _rows;
    [SerializeField] private TMP_Text _status;
    [SerializeField, Tooltip("In the order of AltarGifts")] private Sprite[] _giftIcons;
    [SerializeField, Tooltip("Cardboard, iron, circuits, souls")] private Sprite[] _resourceIcons;

    private float _nextRefresh;

    /// <summary>Null when the round that had it is over.</summary>
    public RoundPlace Place { get; private set; }
    /// <summary>In Russian, the key for Loc.</summary>
    public string Title => Place.Type == RoundPlace.Kind.Altar ? "Алтарь" : "Лавка";

    private void Awake()
    {
        for (int i = 0; i < _rows.Length; i++)
        {
            int offer = i;
            _rows[i].Buy.onClick.AddListener(() => Choose(offer));
        }
    }

    public void Show(RoundPlace place)
    {
        Place = place;
        Refresh();
    }

    private void Update()
    {
        if (Place && Time.unscaledTime >= _nextRefresh) Refresh();
    }

    private void Choose(int offer)
    {
        if (!Place) return;
        if (Place.Type == RoundPlace.Kind.Altar) Place.TryTakeGift(Place.Gifts[offer]);
        else Place.TryTrade(offer);
        Refresh();
    }

    private void Refresh()
    {
        _nextRefresh = Time.unscaledTime + 0.25f;
        for (int i = 0; i < _rows.Length; i++)
        {
            if (Place.Type == RoundPlace.Kind.Altar) ShowGift(_rows[i], Place.Gifts[i]);
            else ShowDeal(_rows[i], i);
        }

        int souls = CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls);
        _status.text = Place.Type == RoundPlace.Kind.Shop ? Loc.F("Каждый обмен — до {0} раз. Душ: {1}", RoundPlace.DealLimit, souls)
            : Place.IsUsed ? Loc.F("Алтарь уже отдал свой дар. Душ: {0}", souls)
            : Place.GiftPrice == 0 ? Loc.T("Этот алтарь отдаёт один дар бесплатно")
            : Loc.F("Можно взять только один дар. Душ: {0}", souls);
    }

    private void ShowGift(ShopRow row, AltarGifts gift)
    {
        (string title, string effect) = gift switch
        {
            AltarGifts.Fury => ("Ярость", "+{0} % к урону\nдо конца кона"),
            AltarGifts.ThickCardboard => ("Толстый картон", "+{0} % к здоровью\nдо конца кона"),
            AltarGifts.QuickFeet => ("Быстрые ноги", "+{0} % к скорости\nходьбы и добычи"),
            _ => ("Щедрость", "+{0} % ко всему,\nчто несут из кона")
        };
        row.Icon.sprite = _giftIcons[gift == AltarGifts.Fury ? 0 : gift == AltarGifts.ThickCardboard ? 1 : gift == AltarGifts.QuickFeet ? 2 : 3];
        row.Title.text = Loc.T(title);
        row.Details.text = Loc.F(effect, RoundManager.BonusOf(gift));
        row.Buy.GetComponentInChildren<TMP_Text>().text = Loc.T("Взять");
        if ((RoundManager.Instance.Gifts & gift) != 0) row.SetNote(Loc.T("взят"));
        else if (Place.IsUsed) row.SetNote(Loc.T("пусто"));
        else row.SetSoulPrice(Place.GiftPrice);
    }

    private void ShowDeal(ShopRow row, int offer)
    {
        RoundPlace.Deal deal = Place.Deals[offer];
        int left = RoundPlace.DealLimit - Place.MadeOf(offer);
        row.Icon.sprite = _resourceIcons[IconOf(deal.Get)];
        // The font has no arrow.
        row.Title.text = Loc.F("{0} на {1}", AmountOf(deal.Give, deal.GiveAmount), AmountOf(deal.Get, deal.GetAmount));
        row.Details.text = Loc.F("осталось раз: {0}", left);
        row.Buy.GetComponentInChildren<TMP_Text>().text = Loc.T("Обменять");
        if (left <= 0) row.SetNote(Loc.T("всё"));
        else row.SetPrice(PriceOf(deal.Give, deal.GiveAmount));
    }

    private static int IconOf(ResourceType type) => type == ResourceType.Wood ? 0 : type == ResourceType.Metal ? 1 : type == ResourceType.Circuits ? 2 : 3;

    private static Price PriceOf(ResourceType type, int amount) =>
        new Price(type == ResourceType.Wood ? amount : 0, type == ResourceType.Metal ? amount : 0, type == ResourceType.Circuits ? amount : 0);

    private static string AmountOf(ResourceType type, int amount) =>
        type == ResourceType.Souls ? Loc.F("{0} душ", amount) : PriceOf(type, amount).ToString();
}
