using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>One group in the window «Поведение»: who they are, what they do by themselves.</summary>
[AddComponentMenu("Room Horror/UI/Group Row")]
public sealed class GroupRow : MonoBehaviour
{
    [SerializeField] private Image _icon;
    [SerializeField] private TMP_Text _title;
    [SerializeField] private TMP_Text _activity;
    [SerializeField, Tooltip("Opens the list of works")] private Button _choice;
    [SerializeField] private Toggle _flees;
    [SerializeField, Tooltip("What has to be learnt, turned on or built")] private TMP_Text _hint;
    [SerializeField, Tooltip("The first group only")] private Button _newGroup;
    [SerializeField, Tooltip("This and the next two: every group but the first")] private Button _take;
    [SerializeField] private Button _giveBack;
    [SerializeField] private Button _remove;

    public Image Icon => _icon;
    public TMP_Text Title => _title;
    public TMP_Text Activity => _activity;
    public Button Choice => _choice;
    public Toggle Flees => _flees;
    public Button NewGroup => _newGroup;
    public Button Take => _take;
    public Button GiveBack => _giveBack;
    public Button Remove => _remove;

    /// <summary>The row is as high as what it shows.</summary>
    public void Arrange(bool isFirst, bool hasChoice, string hint)
    {
        _newGroup.gameObject.SetActive(isFirst);
        _take.gameObject.SetActive(!isFirst);
        _giveBack.gameObject.SetActive(!isFirst);
        _remove.gameObject.SetActive(!isFirst);
        _choice.gameObject.SetActive(hasChoice);
        _hint.gameObject.SetActive(hint != null);
        _hint.text = hint;

        // The first group has one button, its second line of them is free.
        float line = isFirst ? 33f : 49f;
        var choice = (RectTransform)_choice.transform;
        var flees = (RectTransform)_flees.transform;
        choice.anchoredPosition = new Vector2(choice.anchoredPosition.x, -line);
        flees.anchoredPosition = new Vector2(hasChoice ? choice.anchoredPosition.x + choice.sizeDelta.x + 8f : choice.anchoredPosition.x, -line - 3f);
        _hint.rectTransform.anchoredPosition = new Vector2(_hint.rectTransform.anchoredPosition.x, -line - 21f);

        var row = (RectTransform)transform;
        float height = line + 23f + (hint != null ? _hint.GetPreferredValues(hint, _hint.rectTransform.rect.width, 0f).y : 0f);
        if (Mathf.Approximately(row.sizeDelta.y, height)) return;
        row.sizeDelta = new Vector2(row.sizeDelta.x, height);
        LayoutRebuilder.MarkLayoutForRebuild((RectTransform)row.parent); // a layout group does not see its children grow
    }
}
