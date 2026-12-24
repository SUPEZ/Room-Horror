using System.Collections.Generic;
using GameModes;
using TMPro;
using UnityEngine;

/// <summary>Selected units are marked like selected icons, with a blue caption. The rubber band of the selection is here too.</summary>
[DefaultExecutionOrder(100)] // after the camera has moved
[AddComponentMenu("Room Horror/UI/Selection Overlay")]
public sealed class SelectionOverlay : MonoBehaviour
{
    [SerializeField] private RectTransform _band;
    [SerializeField, Tooltip("Copied for every selected unit")] private RectTransform _captionTemplate;
    [SerializeField, Tooltip("Beside the thing that waits for its place")] private RectTransform _buildingCaption;

    private readonly List<RectTransform> _captions = new List<RectTransform>();
    private ManipulatorMode _selection;
    private BuilderMode _builder;

    private void Start()
    {
        _selection = CameraManager.Instance.GetComponent<ManipulatorMode>();
        _builder = _selection.GetComponent<BuilderMode>();
        _captionTemplate.gameObject.SetActive(false);
    }

    private void LateUpdate()
    {
        bool strategy = _selection.isActiveAndEnabled;
        _band.gameObject.SetActive(strategy && _selection.IsBoxSelecting);
        if (_band.gameObject.activeSelf)
        {
            Vector2 corner = ToOverlay(_selection.SelectionBox.min);
            _band.localPosition = corner;
            _band.sizeDelta = ToOverlay(_selection.SelectionBox.max) - corner;
        }

        int count = strategy ? _selection.SelectedUnits.Count : 0;
        while (_captions.Count < count) _captions.Add(Instantiate(_captionTemplate, transform));
        for (int i = 0; i < _captions.Count; i++)
        {
            GameObject unit = i < count ? _selection.SelectedUnits[i] : null;
            _captions[i].gameObject.SetActive(unit);
            if (!unit) continue;

            _captions[i].localPosition = ToOverlay(CameraManager.Instance.mainCamera.WorldToScreenPoint(unit.transform.position + Vector3.down * 0.5f));
            _captions[i].GetComponentInChildren<TMP_Text>().text = unit.GetComponent<CharacterRoleProfile>().DisplayName;
        }

        string note = _builder.isActiveAndEnabled ? _builder.Caption : null;
        _buildingCaption.gameObject.SetActive(note != null);
        if (note == null) return;
        _buildingCaption.localPosition = ToOverlay(CameraManager.Instance.mainCamera.WorldToScreenPoint(_builder.CaptionPoint)) + Vector2.down * 14f;
        _buildingCaption.GetComponentInChildren<TMP_Text>().text = note;
    }

    private Vector2 ToOverlay(Vector2 screen)
    {
        Canvas canvas = GetComponentInParent<Canvas>().rootCanvas;
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)transform, screen, canvas.worldCamera, out Vector2 local);
        return new Vector2(Mathf.Round(local.x), Mathf.Round(local.y));
    }
}
