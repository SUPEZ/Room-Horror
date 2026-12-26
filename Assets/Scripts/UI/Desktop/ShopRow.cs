using System;
using GameResources;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>One line of the dungeon master's price list.</summary>
[AddComponentMenu("Room Horror/UI/Shop Row")]
public sealed class ShopRow : MonoBehaviour
{
    [Serializable]
    private struct PriceLine
    {
        public GameObject Line;
        public TMP_Text Amount;
    }

    private static readonly Color Enough = Color.black;
    private static readonly Color Missing = new Color32(192, 0, 0, 255);

    [SerializeField] private Image _icon;
    [SerializeField] private TMP_Text _title;
    [SerializeField] private TMP_Text _details;
    [SerializeField, Tooltip("In the order of Price.Types")] private PriceLine[] _price;
    [SerializeField] private PriceLine _souls;
    [SerializeField, Tooltip("Shown instead of the price")] private TMP_Text _note;
    [SerializeField] private Button _buy;
    [SerializeField, Tooltip("Second action, for example moving a machine")] private Button _more;

    public Image Icon => _icon;
    public TMP_Text Title => _title;
    public TMP_Text Details => _details;
    public Button Buy => _buy;
    public Button More => _more;

    /// <summary>Resources that are not enough are red, then the button is off.</summary>
    public void SetPrice(Price price)
    {
        HideSouls();
        bool affordable = true;
        int shown = 0;
        for (int i = 0; i < _price.Length; i++)
        {
            bool used = price[i] > 0, enough = CollectedResourcesManager.Instance.GetAmount(Price.Types[i]) >= price[i];
            affordable &= enough;
            _price[i].Line.SetActive(used);
            if (!used) continue;
            shown++;
            _price[i].Amount.text = price[i].ToString();
            _price[i].Amount.color = enough ? Enough : Missing;
        }

        _note.text = shown == 0 ? price.ToString() : "";
        _buy.interactable = affordable;
    }

    // Only the rows that sell for souls have the line.
    private void HideSouls()
    {
        if (_souls.Line) _souls.Line.SetActive(false);
    }

    /// <summary>Souls are a price of their own, Price does not know them.</summary>
    public void SetSoulPrice(int souls)
    {
        SetNote("");
        bool enough = CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls) >= souls;
        _souls.Line.SetActive(true);
        _souls.Amount.text = souls.ToString();
        _souls.Amount.color = enough ? Enough : Missing;
        _buy.interactable = enough;
    }

    /// <summary>There is nothing to buy any more.</summary>
    public void SetNote(string note)
    {
        HideSouls();
        foreach (PriceLine line in _price) line.Line.SetActive(false);
        _note.text = note;
        _buy.interactable = false;
    }
}
