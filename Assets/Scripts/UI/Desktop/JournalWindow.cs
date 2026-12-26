using System.Collections.Generic;
using System.Linq;
using GameResources;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>The list of everything found in the round, a click shows the place. Counts what still lies there under its icon.</summary>
[AddComponentMenu("Room Horror/UI/Journal Window")]
public sealed class JournalWindow : MonoBehaviour
{
    private const float Interval = 0.5f;
    private static readonly Color Empty = new Color32(128, 128, 128, 255);

    [SerializeField, Tooltip("Copied for every line: picture, title, state")] private Button _rowTemplate;
    [SerializeField, Tooltip("Says that there is nothing to write")] private TMP_Text _hint;
    [SerializeField, Tooltip("Caption of the icon on the desktop")] private TMP_Text _iconLabel;
    [SerializeField] private ResourceUiDefinitionSet _resources;
    [SerializeField] private Sprite _plain;

    private readonly List<Button> _rows = new List<Button>();
    private List<RoundJournal.Entry> _shown = new List<RoundJournal.Entry>();
    private RoundJournal _journal;
    private float _nextRefresh;

    private void Awake()
    {
        _journal = new RoundJournal(_resources, _plain);
        _rowTemplate.gameObject.SetActive(false);
        // The number under the icon is needed while the window is closed, its Update does not run then.
        Canvas.preWillRenderCanvases += Tick;
    }

    private void OnDestroy() => Canvas.preWillRenderCanvases -= Tick;

    private void OnEnable() => _nextRefresh = 0f;

    private void Tick()
    {
        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + Interval;
        _journal.Collect();
        _iconLabel.text = _journal.Waiting > 0 ? Loc.F("Журнал ({0})", _journal.Waiting) : Loc.T("Журнал");
        if (isActiveAndEnabled) Show();
    }

    private void Show()
    {
        _shown = _journal.Rows.ToList();
        while (_rows.Count < _shown.Count)
        {
            int index = _rows.Count;
            Button added = Instantiate(_rowTemplate, _rowTemplate.transform.parent);
            added.onClick.AddListener(() => CameraManager.Instance.Show(_shown[index].Place));
            _rows.Add(added);
        }

        _hint.text = _shown.Count == 0 ? Loc.T("Записывать пока нечего") : "";
        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].gameObject.SetActive(i < _shown.Count);
            if (i < _shown.Count) Fill(_rows[i], _shown[i], _journal.IsLive);
        }
    }

    public static void Fill(Button row, RoundJournal.Entry entry, bool isLive)
    {
        row.interactable = isLive;
        var picture = row.transform.GetChild(0).GetComponent<Image>();
        var title = row.transform.GetChild(1).GetComponent<TMP_Text>();
        var state = row.transform.GetChild(2).GetComponent<TMP_Text>();
        picture.sprite = entry.Picture;
        picture.color = entry.IsEmpty ? new Color(1f, 1f, 1f, 0.5f) : Color.white;
        title.text = entry.Title();
        state.text = entry.State();
        title.color = state.color = entry.IsEmpty ? Empty : Color.black;
        // The name is read whole, a long state gives way to it with "…".
        float width = Mathf.Ceil(title.GetPreferredValues(title.text).x);
        title.rectTransform.sizeDelta = new Vector2(width, title.rectTransform.sizeDelta.y);
        state.rectTransform.offsetMin = new Vector2(title.rectTransform.offsetMin.x + width + 4f, state.rectTransform.offsetMin.y);
    }
}
