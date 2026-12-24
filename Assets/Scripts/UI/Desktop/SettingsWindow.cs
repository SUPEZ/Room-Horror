using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>All parameters of the game. A change works at once, only the resolution waits for its button.</summary>
[AddComponentMenu("Room Horror/UI/Settings Window")]
public sealed class SettingsWindow : MonoBehaviour
{
    [Serializable]
    private struct ValueSlider
    {
        public Slider Slider;
        public TMP_Text Value;
    }

    [SerializeField] private Desktop _desktop;

    [Header("Interface")]
    [SerializeField, Tooltip("In the order of Loc.Language")] private Toggle[] _languages;
    [SerializeField, Tooltip("Percents of the screen")] private ValueSlider _interfaceSize;
    [SerializeField] private Toggle _automaticSize;
    [SerializeField] private Toggle _snapping;
    [SerializeField] private Button _resetPlaces;

    [Header("Screen")]
    [SerializeField] private Button _smallerResolution;
    [SerializeField] private Button _biggerResolution;
    [SerializeField] private TMP_Text _resolution;
    [SerializeField] private Toggle _fullScreen;
    [SerializeField] private Button _applyScreen;
    [SerializeField] private Toggle _vSync;
    [SerializeField, Tooltip("Tenths of a stop")] private ValueSlider _brightness;

    [Header("Sound and camera, percents")]
    [SerializeField] private ValueSlider _volume;
    [SerializeField] private ValueSlider _cameraSpeed;
    [SerializeField] private ValueSlider _cameraSmoothness;
    [SerializeField] private ValueSlider _zoomStep;

    private List<Vector2Int> _resolutions;
    private int _chosenResolution;
    private bool _sizeWaits;

    private static GameSettings.Data Data => GameSettings.Current;

    private void Awake()
    {
        for (int i = 0; i < _languages.Length; i++)
        {
            var language = (Loc.Language)i;
            Bind(_languages[i], Data.Language == language, isOn => { if (isOn) Data.Language = language; });
        }

        // The size changes when the mouse is released: a slider that grows under the pointer could not be set.
        Slider size = _interfaceSize.Slider;
        size.minValue = GameSettings.MinInterfaceSize * 100f;
        size.maxValue = GameSettings.MaxInterfaceSize * 100f;
        size.onValueChanged.AddListener(_ =>
        {
            _sizeWaits = true;
            _automaticSize.SetIsOnWithoutNotify(false);
        });
        Bind(_automaticSize, Data.InterfaceSize <= 0f, isOn => Data.InterfaceSize = isOn ? 0f : size.value / 100f);
        Bind(_snapping, Data.Snapping, isOn => Data.Snapping = isOn);
        _resetPlaces.onClick.AddListener(() =>
        {
            Data.Places.Clear();
            GameSettings.Save();
            _desktop.RestorePlaces();
        });

        _smallerResolution.onClick.AddListener(() => ChooseResolution(_chosenResolution - 1));
        _biggerResolution.onClick.AddListener(() => ChooseResolution(_chosenResolution + 1));
        _applyScreen.onClick.AddListener(() =>
        {
            Vector2Int resolution = _resolutions[_chosenResolution];
            Screen.SetResolution(resolution.x, resolution.y, _fullScreen.isOn ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
        });
        Bind(_vSync, Data.VSync, isOn => Data.VSync = isOn);
        Bind(_brightness, Data.Brightness * 10f, value => Data.Brightness = value / 10f, value => Mathf.Pow(2f, value / 10f));

        BindPercents(_volume, Data.Volume, value => Data.Volume = value);
        BindPercents(_cameraSpeed, Data.CameraSpeed, value => Data.CameraSpeed = value);
        BindPercents(_cameraSmoothness, Data.CameraSmoothness, value => Data.CameraSmoothness = value);
        BindPercents(_zoomStep, Data.ZoomStep, value => Data.ZoomStep = value);
    }

    private void OnEnable()
    {
        var current = new Vector2Int(Screen.width, Screen.height);
        _resolutions = Screen.resolutions.Select(mode => new Vector2Int(mode.width, mode.height)).Append(current)
            .Distinct().OrderBy(size => size.x * size.y).ToList();
        _fullScreen.SetIsOnWithoutNotify(Screen.fullScreen);
        ChooseResolution(_resolutions.IndexOf(current));
    }

    private void Update()
    {
        _languages[(int)Data.Language].SetIsOnWithoutNotify(true); // the language can be changed elsewhere
        if (_sizeWaits && !Input.GetMouseButton(0))
        {
            _sizeWaits = false;
            Data.InterfaceSize = _interfaceSize.Slider.value / 100f;
            GameSettings.Save();
        }

        if (!_sizeWaits && Data.InterfaceSize > 0f) _interfaceSize.Slider.SetValueWithoutNotify(Data.InterfaceSize * 100f);
        _interfaceSize.Value.text = _automaticSize.isOn ? Loc.T("авто") : $"{_interfaceSize.Slider.value:0} %";
    }

    private void ChooseResolution(int index)
    {
        _chosenResolution = Mathf.Clamp(index, 0, _resolutions.Count - 1);
        _resolution.text = $"{_resolutions[_chosenResolution].x} × {_resolutions[_chosenResolution].y}";
        _smallerResolution.interactable = _chosenResolution > 0;
        _biggerResolution.interactable = _chosenResolution < _resolutions.Count - 1;
    }

    private static void Bind(Toggle toggle, bool isOn, Action<bool> set)
    {
        toggle.SetIsOnWithoutNotify(isOn);
        toggle.onValueChanged.AddListener(value =>
        {
            set(value);
            GameSettings.Save();
        });
    }

    private static void BindPercents(ValueSlider slider, float share, Action<float> set) =>
        Bind(slider, share * 100f, value => set(value / 100f), value => value / 100f);

    /// <param name="shown">Share of the usual value that is written beside the slider.</param>
    private static void Bind(ValueSlider slider, float start, Action<float> set, Func<float, float> shown)
    {
        void Write(float value) => slider.Value.text = $"{shown(value) * 100f:0} %";
        slider.Slider.SetValueWithoutNotify(start);
        Write(start);
        slider.Slider.onValueChanged.AddListener(value =>
        {
            Write(value);
            set(value);
            GameSettings.Save();
        });
    }
}
