using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// The screen looks like a desktop of the year 2000: the level is the wallpaper, the rest is icons, windows, a taskbar and the start menu.
/// </summary>
[AddComponentMenu("Room Horror/UI/Desktop")]
[RequireComponent(typeof(CanvasScaler))]
public sealed class Desktop : MonoBehaviour
{
    /// <summary>Desktop icon or start menu item that opens a window.</summary>
    [Serializable]
    private struct Launcher
    {
        public Button Button;
        public DesktopWindow Window;
    }

    // Without a choice of the player the desktop is drawn for this height and magnified by whole numbers, its pixels stay sharp.
    private const float DesignHeight = 540f;
    // The squad, the dungeon master and the round windows in square units, they cover the screen.
    private const float MainWindowsArea = 258000f;
    // Every window can be made this small, so all of them fit a screen of this many units.
    private static readonly Vector2 SmallestScreen = new Vector2(480f, 330f);

    private const string Controls =
        "ЛКМ — выбрать юнита, рамкой — нескольких, Shift — добавить к выбранным.\n" +
        "ПКМ по полу, ресурсу, врагу или данж-мастеру — приказ выбранным.\n" +
        "Никто не выбран: ПКМ по ресурсу — послать рабочего, по врагу — меню.\n" +
        "ПКМ по юниту, станку или декору — меню.\n" +
        "ЛКМ по данж-мастеру — станки, племя и декор.\n" +
        "WASD или средняя кнопка — двигать камеру, колесо — масштаб, Q и E — повернуть вид.\n" +
        "F4 — управлять одним юнитом самому: WASD — ходить, ЛКМ — бить.\n" +
        "Окна и значки можно таскать, окна — тянуть за края.";

    [SerializeField] private Launcher[] _launchers;
    [SerializeField, Tooltip("Opens when the player clicks the dungeon master")] private DesktopWindow _dungeonMasterWindow;
    [SerializeField, Tooltip("Opens when the player clicks an altar or a shop")] private PlaceWindow _placeWindow;
    [SerializeField, Tooltip("Caption of the icon, it counts the free points")] private TMP_Text _upgradesLabel;
    [SerializeField, Tooltip("Appears with its upgrade")] private GameObject _automationIcon;
    [SerializeField] private MessageBox _messages;
    [SerializeField] private Sprite _activeTitle;
    [SerializeField] private Sprite _inactiveTitle;

    [Header("Taskbar")]
    [SerializeField] private RectTransform _taskbar;
    [SerializeField] private Button _startButton;
    [SerializeField, Tooltip("Copied for every window")] private Button _taskTemplate;
    [SerializeField] private Sprite _raised;
    [SerializeField] private Sprite _pressed;
    [SerializeField] private TMP_Text _clock;

    [Header("Start menu")]
    [SerializeField] private RectTransform _startMenu;
    [SerializeField, Tooltip("One per save slot")] private Button[] _slots;
    [SerializeField] private Button _help;
    [SerializeField] private Button _exit;

    private readonly Dictionary<DesktopWindow, Button> _tasks = new Dictionary<DesktopWindow, Button>();
    private readonly Dictionary<TMP_Text, string> _captions = new Dictionary<TMP_Text, string>();
    private readonly List<RaycastResult> _hits = new List<RaycastResult>();
    private Canvas _canvas;
    private CanvasScaler _scaler;
    private DesktopItem[] _items;
    private Rect _fittedTo;
    private DesktopWindow _active;
    private float _nextRefresh;
    private bool _started;

    private void Start()
    {
        _canvas = GetComponent<Canvas>();
        _scaler = GetComponent<CanvasScaler>();
        _items = GetComponentsInChildren<DesktopItem>(true);
        // Keys belong to the camera and units, they must not press the last clicked button as well.
        EventSystem.current.sendNavigationEvents = false;

        foreach (DesktopWindow window in GetComponentsInChildren<DesktopWindow>(true))
        {
            if (!window.MinimiseButton) continue; // a message box does not get to the taskbar
            Button task = Instantiate(_taskTemplate, _taskTemplate.transform.parent);
            task.name = window.Title;
            task.GetComponentInChildren<TMP_Text>().text = window.Title;
            task.transform.GetChild(0).GetComponent<Image>().sprite = window.Icon;
            task.onClick.AddListener(() => ToggleFromTaskbar(window));
            window.MinimiseButton.onClick.AddListener(() => Hide(window));
            window.CloseButton.onClick.AddListener(() => Close(window));
            _tasks.Add(window, task);
        }

        _taskTemplate.gameObject.SetActive(false);
        // Scripts write their texts in the language of the player, the texts of the prefab are translated here.
        foreach (TMP_Text text in GetComponentsInChildren<TMP_Text>(true))
            if (Loc.HasEnglish(text.text)) _captions.Add(text, text.text);
        TranslateCaptions();

        RestorePlaces();
        foreach (DesktopWindow window in new List<DesktopWindow>(_tasks.Keys))
        {
            if (window.OpenAtStart) Open(window);
            else Close(window);
        }

        foreach (Launcher launcher in _launchers) launcher.Button.onClick.AddListener(() => Open(launcher.Window));
        for (int i = 0; i < _slots.Length; i++)
        {
            int slot = i;
            _slots[i].onClick.AddListener(() => AskForSlot(slot));
        }

        _startButton.onClick.AddListener(() => ShowStartMenu(!_startMenu.gameObject.activeSelf));
        _help.onClick.AddListener(() => Tell(MessageBox.Kind.Information, Loc.T("Управление"), Loc.T(Controls)));
        _exit.onClick.AddListener(() => Tell(MessageBox.Kind.Question, Loc.T("Завершение работы"), Loc.T("Сохранить игру и выйти?"), Application.Quit));
        ShowStartMenu(false);

        DungeonMaster.Clicked += OpenDungeonMaster;
        RoundPlace.Clicked += OpenPlace;
        Loc.Changed += TranslateCaptions;
        _started = true;
        Sound.Play(SoundId.UiStartup);
    }

    private void OnDestroy()
    {
        DungeonMaster.Clicked -= OpenDungeonMaster;
        RoundPlace.Clicked -= OpenPlace;
        Loc.Changed -= TranslateCaptions;
    }

    private void Update()
    {
        FitScreen();
        if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)) HandlePress();

        if (Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + 0.25f;
        _clock.text = DateTime.Now.ToString("HH:mm");
        int points = Upgrades.Current ? Upgrades.Current.Points : 0;
        _upgradesLabel.text = points > 0 ? Loc.F("Улучшения ({0})", points) : Loc.T("Улучшения");
        _automationIcon.SetActive(Upgrades.Has(UpgradeType.AutomationPanel));
        RefreshPlaceWindow();
    }

    // ===== Size =====

    /// <summary>Magnification of the desktop.</summary>
    /// <param name="size">Part of the screen covered by the main windows, 0 chooses a whole number by the height.</param>
    public static float ScaleFor(Vector2 screen, float size)
    {
        if (size <= 0f) return Mathf.Max(1f, Mathf.Floor(screen.y / DesignHeight));

        float scale = Mathf.Sqrt(size * screen.x * screen.y / MainWindowsArea);
        float whole = Mathf.Round(scale);
        if (whole >= 1f && Mathf.Abs(scale - whole) < 0.05f) scale = whole; // the letters are sharp again
        return Mathf.Min(scale, screen.x / SmallestScreen.x, screen.y / SmallestScreen.y);
    }

    private void FitScreen()
    {
        float scale = ScaleFor(_canvas.pixelRect.size, GameSettings.Current.InterfaceSize);
        if (!Mathf.Approximately(scale, _scaler.scaleFactor)) _scaler.scaleFactor = _canvas.scaleFactor = scale;

        Rect desktop = ((RectTransform)transform).rect;
        if (desktop == _fittedTo) return;
        _fittedTo = desktop;
        foreach (DesktopItem item in _items) item.Fit();
    }

    /// <summary>Puts windows and icons where the settings say, or to their first places.</summary>
    public void RestorePlaces()
    {
        FitScreen();
        foreach (DesktopItem item in _items) item.Restore();
    }

    private void TranslateCaptions()
    {
        foreach (var caption in _captions) caption.Key.text = Loc.T(caption.Value);
    }

    // ===== Windows =====

    public void Open(DesktopWindow window)
    {
        if (_started && !window.gameObject.activeSelf) Sound.Play(SoundId.UiWindowOpen);
        window.gameObject.SetActive(true);
        GameObject task = _tasks[window].gameObject;
        if (!task.activeSelf) task.transform.SetAsLastSibling();
        task.SetActive(true);
        Focus(window);
        ShowStartMenu(false);
    }

    private void OpenDungeonMaster() => Open(_dungeonMasterWindow);

    private void OpenPlace(RoundPlace place)
    {
        _placeWindow.Show(place);
        Open(_placeWindow.GetComponent<DesktopWindow>());
        RefreshPlaceWindow();
    }

    // The title says which of the two places is open, the window goes away together with its place.
    private void RefreshPlaceWindow()
    {
        var window = _placeWindow.GetComponent<DesktopWindow>();
        GameObject task = _tasks[window].gameObject;
        if (_placeWindow.Place)
        {
            string title = Loc.T(_placeWindow.Title);
            window.TitleBar.GetComponentInChildren<TMP_Text>().text = title;
            task.GetComponentInChildren<TMP_Text>().text = title;
        }
        else if (task.activeSelf) Close(window);
    }

    private void Hide(DesktopWindow window)
    {
        if (_started && window.gameObject.activeSelf) Sound.Play(SoundId.UiWindowClose);
        window.gameObject.SetActive(false);
        if (_active == window) Focus(null);
    }

    public void Close(DesktopWindow window)
    {
        Hide(window);
        _tasks[window].gameObject.SetActive(false);
    }

    private void ToggleFromTaskbar(DesktopWindow window)
    {
        if (window == _active) Hide(window);
        else Open(window);
    }

    /// <summary>Brings a window to the front, null means that the player works with the level.</summary>
    private void Focus(DesktopWindow window)
    {
        _active = window;
        if (window) window.transform.SetAsLastSibling();
        foreach (var task in _tasks)
        {
            task.Key.TitleBar.sprite = task.Key == window ? _activeTitle : _inactiveTitle;
            task.Value.image.sprite = task.Key == window ? _pressed : _raised;
        }
    }

    private void HandlePress()
    {
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = Input.mousePosition }, _hits);
        Transform pressed = _hits.Count > 0 ? _hits[0].gameObject.transform : null;
        GameObject clicked = pressed && Input.GetMouseButtonDown(0) ? ExecuteEvents.GetEventHandler<IPointerClickHandler>(pressed.gameObject) : null;
        if (clicked && (!clicked.TryGetComponent(out Selectable control) || control.IsInteractable())) Sound.Play(SoundId.UiClick);
        bool inTaskbar = pressed && pressed.IsChildOf(_taskbar);
        if (!pressed || !(pressed.IsChildOf(_startMenu) || pressed.IsChildOf(_startButton.transform))) ShowStartMenu(false);
        if (!inTaskbar) Focus(pressed ? pressed.GetComponentInParent<DesktopWindow>() : null);
    }

    // ===== Start menu =====

    private void ShowStartMenu(bool show)
    {
        _startMenu.gameObject.SetActive(show);
        _startButton.image.sprite = show ? _pressed : _raised;
        if (!show) return;

        // The open slot lags behind the game until it is written.
        if (RoundManager.Instance) RoundManager.Instance.SaveProgress();
        for (int i = 0; i < _slots.Length; i++)
            _slots[i].GetComponentInChildren<TMP_Text>().text = SlotSummary.Row(SaveSlot.Peek(i), i, i == SaveSlot.CurrentIndex);
        FitStartMenu();
    }

    // The prefab is as wide as its usual items, a line about a slot can be longer.
    private void FitStartMenu()
    {
        float extra = 0f;
        foreach (Button slot in _slots)
        {
            var label = slot.GetComponentInChildren<TMP_Text>();
            extra = Mathf.Max(extra, Mathf.Ceil(label.GetPreferredValues(label.text).x - label.rectTransform.rect.width));
        }

        if (extra <= 0f) return;
        float half = _startMenu.rect.width / 2f;
        foreach (RectTransform child in _startMenu)
            if (child.rect.width > half) child.sizeDelta += new Vector2(extra, 0f); // items and separators, not the side stripe
        _startMenu.sizeDelta += new Vector2(extra, 0f);
    }

    private void AskForSlot(int index)
    {
        bool open = index == SaveSlot.CurrentIndex;
        RoundManager.Instance.SaveProgress();
        SaveSlot slot = SaveSlot.Peek(index);
        string question = open
            ? Loc.F("Начать слот {0} заново? Племя, станки, чертежи, улучшения и запасы этого слота пропадут, база будет другой.", index + 1)
            : SaveSlot.Current.Round.Distance > 0 ? Loc.F("Открыть слот {0}? Эта игра сохранится вместе с начатым коном.", index + 1)
            : Loc.F("Открыть слот {0}? Эта игра сохранится.", index + 1);
        string summary = slot == null ? SlotSummary.Row(null, index, false) : SlotSummary.Text(slot, SaveSlot.Exists(index) ? SaveSlot.SavedAt(index) : (DateTime?)null);
        Action accepted = open ? RoundManager.Instance.RestartSlot : () =>
        {
            if (!RoundManager.Instance.SwitchSlot(index))
                Tell(MessageBox.Kind.Error, Loc.F("Слот {0}", index + 1), Loc.T("Слот не открыт: эта игра не записалась на диск. Она продолжается, запись повторяется сама."));
        };

        ShowStartMenu(false);
        Focus(null);
        _messages.Show(new MessageBox.Message
        {
            Kind = MessageBox.Kind.Question, Title = Loc.F("Слот {0}", index + 1), Text = summary + "\n" + question,
            Accept = Loc.T(open ? "Начать заново" : "Открыть"), Decline = Loc.T("Отмена"), Accepted = accepted
        });
    }

    private void Tell(MessageBox.Kind kind, string title, string text, Action accepted = null)
    {
        ShowStartMenu(false);
        Focus(null);
        _messages.Show(new MessageBox.Message { Kind = kind, Title = title, Text = text, Accepted = accepted });
    }
}
