using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Modal message box, with a line for typing when a name is asked. Messages that come while one is open wait for their turn.</summary>
[AddComponentMenu("Room Horror/UI/Message Box")]
public sealed class MessageBox : MonoBehaviour
{
    public enum Kind { Information, Question, Warning, Error }

    public sealed class Message
    {
        public Kind Kind;
        public string Title, Text;
        /// <summary>Captions of the buttons, null for the usual ones.</summary>
        public string Accept, Decline;
        /// <summary>Shown instead of the icon of the kind.</summary>
        public Sprite Picture;
        /// <summary>A question calls it only after the first button, the other kinds when they are closed.</summary>
        public Action Accepted;
        /// <summary>Not null: the player can change this text, Entered gets the result.</summary>
        public string Input;
        public int InputLimit = 16;
        public Action<string> Entered;
    }

    private const float ButtonWidth = 75f;
    private const float FrameHeight = 82f; // the title and the buttons
    private const float InputHeight = 28f;

    [SerializeField, Tooltip("Covers the desktop while a message is open")] private GameObject _blocker;
    [SerializeField] private DesktopWindow _window;
    [SerializeField] private TMP_Text _title;
    [SerializeField] private TMP_Text _text;
    [SerializeField] private TMP_InputField _input;
    [SerializeField] private Image _icon;
    [SerializeField, Tooltip("In the order of Kind")] private Sprite[] _icons;
    [SerializeField, Tooltip("OK or Yes")] private Button _accept;
    [SerializeField, Tooltip("No, only for questions")] private Button _decline;

    private readonly Queue<Message> _messages = new Queue<Message>();

    /// <summary>The game waits for an answer, keys and clicks do not belong to units.</summary>
    public static bool IsAnyOpen { get; private set; }

    public bool IsOpen => _messages.Count > 0;
    /// <summary>The message on the screen, null when there is none.</summary>
    public Message Current => IsOpen ? _messages.Peek() : null;

    private void Awake()
    {
        _accept.onClick.AddListener(() => Answer(true));
        _decline.onClick.AddListener(() => Answer(false));
        _window.CloseButton.onClick.AddListener(() => Answer(false));
        _blocker.SetActive(false);
    }

    private void OnDestroy() => IsAnyOpen = false; // the scene is loaded again with every slot

    private void Update()
    {
        if (!IsOpen) return;
        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Answer(true);
        else if (Input.GetKeyDown(KeyCode.Escape)) Answer(false);
    }

    public void Show(Message message)
    {
        _messages.Enqueue(message);
        if (_messages.Count == 1) Display();
    }

    /// <summary>Presses a button of the open message.</summary>
    public void Answer(bool accept)
    {
        Message message = _messages.Dequeue();
        string entered = _input.text;
        Display();
        if (!accept && message.Kind == Kind.Question) return;
        message.Accepted?.Invoke();
        message.Entered?.Invoke(entered);
    }

    private void Display()
    {
        IsAnyOpen = IsOpen;
        _blocker.SetActive(IsOpen);
        if (!IsOpen) return;

        Message message = Current;
        Sound.Play(message.Kind == Kind.Error ? SoundId.UiError : SoundId.UiMessage);
        bool question = message.Kind == Kind.Question, typing = message.Input != null;
        _title.text = message.Title;
        _text.text = message.Text;
        _icon.sprite = message.Picture ? message.Picture : _icons[(int)message.Kind];
        _decline.gameObject.SetActive(question);
        SetCaption(_accept, message.Accept ?? (question ? Loc.T("Да") : "OK"));
        SetCaption(_decline, message.Decline ?? Loc.T("Нет"));

        // The window is as high as its text, everything else in it holds on to the edges.
        float textHeight = Mathf.Max(32f, Mathf.Ceil(_text.GetPreferredValues(message.Text, _text.rectTransform.rect.width, 0f).y));
        Rect area = _window.Area;
        var size = new Vector2(_window.Rect.width, textHeight + FrameHeight + (typing ? InputHeight : 0f));
        Vector2 corner = (area.size - size) / 2f;
        _window.Put(new Rect(area.position + new Vector2(Mathf.Round(corner.x), Mathf.Round(corner.y)), size));

        _input.gameObject.SetActive(typing);
        if (!typing) return;
        _input.characterLimit = message.InputLimit;
        _input.text = message.Input;
        _input.Select();
        _input.ActivateInputField();
    }

    private static void SetCaption(Button button, string caption)
    {
        var label = button.GetComponentInChildren<TMP_Text>();
        label.text = caption;
        float width = Mathf.Max(ButtonWidth, Mathf.Ceil(label.GetPreferredValues(caption).x) + 16f);
        ((RectTransform)button.transform).sizeDelta = new Vector2(width, ((RectTransform)button.transform).sizeDelta.y);
    }
}
