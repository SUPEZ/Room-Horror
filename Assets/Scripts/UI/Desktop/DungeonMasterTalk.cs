using System.Collections.Generic;
using GameResources;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The dungeon master talks: after events of the game, which it hears from Sound, and by itself while it is on the screen.
/// It stands on the balloon, the balloon lies under the windows.
/// </summary>
[DefaultExecutionOrder(100)] // after the camera has moved
[AddComponentMenu("Room Horror/UI/Dungeon Master Talk")]
public sealed class DungeonMasterTalk : MonoBehaviour
{
    private const float Between = 12f, Memory = 60f, Warmup = 5f, MaxWidth = 170f;

    private static readonly Dictionary<SoundId, (bool isImportant, string[] lines)> Events = new Dictionary<SoundId, (bool, string[])>
    {
        { SoundId.CargoDelivered, (false, new[]
        {
            "Ням.",
            "Мало. Несите ещё.",
            "Хрустит. Хорошо.",
            "Это всё? А где остальное?",
            "Вот теперь похоже на обед.",
            "Принято. Съедено. Спасибо."
        }) },
        { SoundId.TribesmanMade, (false, new[]
        {
            "Свеженький. С пылу с жару.",
            "Ещё один рот. Хотя рта у него нет.",
            "Углы ровные. Горжусь.",
            "Иди работай. Потом познакомимся.",
            "Осторожно, клей ещё не высох."
        }) },
        { SoundId.Recycled, (false, new[]
        {
            "Круговорот картона в природе.",
            "Ничего личного. Вторсырьё.",
            "Спи, коробка. Завтра будешь другой."
        }) },
        { SoundId.BuildPlaced, (false, new[]
        {
            "Красиво стоит. Не двигайте.",
            "Было просторно. Стало уютно.",
            "О, соседи.",
            "Вилку в розетку не забудьте."
        }) },
        { SoundId.MachineUpgraded, (false, new[]
        {
            "Гудит громче. Значит, лучше.",
            "Раньше было хуже. Я молчал.",
            "Новая версия. Без перезагрузки."
        }) },
        { SoundId.TablesMerged, (false, new[]
        {
            "Два стола, одна куча бумаг.",
            "Теперь это целый отдел.",
            "Стало умнее. И теснее."
        }) },
        { SoundId.UpgradeLearnt, (false, new[]
        {
            "Я стал умнее. Вы тоже, но меньше.",
            "Обновление установлено.",
            "Так вот зачем эта кнопка."
        }) },
        { SoundId.UpgradePoint, (false, new[]
        {
            "Учёные что-то придумали. Пусть и дальше думают.",
            "Голова растёт. Коробка та же.",
            "Ещё очко. В рамочку его."
        }) },
        { SoundId.BaseDoorOpen, (true, new[]
        {
            "Дверь открыта. Сквозняк.",
            "Вернитесь с картоном. Или хотя бы вернитесь.",
            "Идите. Я посторожу. Я всё равно не хожу.",
            "Там темно. Там всегда темно.",
            "Не намокните."
        }) },
        { SoundId.RoundCallHome, (false, new[]
        {
            "Домой! Ужин стынет. Мой ужин.",
            "Считаю коробки. Раз, два…",
            "Все домой. Дверь я подержу."
        }) },
        { SoundId.RoundClosed, (true, new[]
        {
            "Все дома. Закрываю дверь.",
            "Целы? Показывайте карманы.",
            "С возвращением. Вытирайте ноги.",
            "Тихо, тепло, картонно."
        }) },
        { SoundId.RoundBossDead, (true, new[]
        {
            "Босс? Какой босс? Был босс.",
            "Большой был. Надолго хватит.",
            "Начальство уволено.",
            "Горжусь. Всё, хватит. Работать."
        }) },
        { SoundId.RoundLost, (true, new[]
        {
            "Ничего. Сделаю новых.",
            "Тихо стало…",
            "Программа выполнила недопустимую операцию.",
            "Коробки кончились. Терпение — нет."
        }) },
        { SoundId.TribeDeath, (true, new[]
        {
            "Он был хороший. Плоский, но хороший.",
            "Минута молчания. Всё, хватит.",
            "Слышу, как кто-то помялся.",
            "Минус коробка. Запишу."
        }) },
        { SoundId.FindTaken, (false, new[]
        {
            "Что нашли? Сами не ешьте.",
            "Несите сюда. Всё, что блестит.",
            "Полезная вещь. Пока не знаю какая."
        }) },
        { SoundId.TapeSaved, (false, new[]
        {
            "Заклеили. Как новый. Почти.",
            "Скотч держит всё. Проверено.",
            "Повезло ему."
        }) },
    };

    private static readonly string[] AtBase =
    {
        "Скучно. Начните кон.",
        "Я здесь с 1999 года.",
        "Обновление отложено.",
        "Кто съел мой скотч?",
        "Чего ходим? Работать кто будет?",
        "Пых. Пых. Это я дышу.",
        "Под прессом не стойте.",
        "Мне снилась большая коробка. Пустая.",
        "Диск фрагментирован. Душа тоже.",
        "Протрите мне стекло кто-нибудь."
    };

    private static readonly string[] InRound =
    {
        "Без вас тихо. Слишком.",
        "Надеюсь, они не размокли.",
        "Считаю до ста. Дальше не умею.",
        "Сижу. Жду. Гужу.",
        "Где-то там ходят мои коробки."
    };

    private static readonly string[] Starving =
    {
        "В животе пусто. Слышите? Это эхо.",
        "На складе ноль. Я проверил дважды.",
        "Картона бы. Хоть уголок.",
        "Диета затянулась."
    };

    [SerializeField] private CanvasGroup _group;
    [SerializeField] private TMP_Text _text;
    [SerializeField, Tooltip("Of the text, the balloon is as wide as it is")] private LayoutElement _width;
    [SerializeField] private RectTransform _tail;
    [SerializeField, Tooltip("The balloon stays above it")] private RectTransform _taskbar;

    private readonly System.Random _chance = new System.Random(); // UnityEngine.Random belongs to the plan of a round
    private SoundId? _important, _passing;
    private float _forgetAt, _nextAllowed, _nextIdle, _hideAt;
    private string _line;
    private DungeonMaster _master;
    private SpriteRenderer _picture;

    // Also while a slot is being loaded: what happens then is not news.
    private static bool IsSilent => Time.timeScale == 0f || Time.timeSinceLevelLoad < Warmup
        || !RoundManager.HasInstance || RoundManager.Instance.State == RoundManager.RoundState.Loading;

    private void Awake()
    {
        _group.alpha = 0f;
        _nextIdle = Time.time + IdleWait();
        Sound.Played += Hear;
        Loc.Changed += Write;
    }

    private void OnDestroy()
    {
        Sound.Played -= Hear;
        Loc.Changed -= Write;
    }

    private void Hear(SoundId id)
    {
        if (IsSilent || !Events.TryGetValue(id, out var on)) return;
        if (!on.isImportant)
        {
            _passing = id;
            return;
        }

        _important = id;
        _forgetAt = Time.time + Memory;
    }

    // Lines start here, not in Hear: several events of one frame give one line, and the mumble does not get before their sounds.
    private void LateUpdate()
    {
        SoundId? passing = _passing;
        _passing = null;
        if (IsSilent)
        {
            _group.alpha = 0f;
            return;
        }

        if (Time.time >= _forgetAt) _important = null;
        bool inView = TryFindHead(out Vector2 head);
        if (inView && Time.time >= _nextAllowed)
        {
            if (_important.HasValue)
            {
                Say(Events[_important.Value].lines);
                _important = null;
            }
            else if (passing.HasValue) Say(Events[passing.Value].lines);
            else if (Time.time >= _nextIdle) Say(IdleLines());
        }
        else if (!inView && Time.time >= _nextIdle) _nextIdle = Time.time + IdleWait(); // no line at the very moment the camera comes back

        _group.alpha = inView && Time.time < _hideAt ? 1f : 0f;
        if (_group.alpha > 0f) Place(head);
    }

    private bool TryFindHead(out Vector2 screen)
    {
        screen = default;
        DungeonMaster master = DungeonMaster.Current;
        if (!master || !CameraManager.HasInstance) return false;
        if (master != _master)
        {
            _master = master;
            _picture = master.GetComponentInChildren<SpriteRenderer>();
        }

        Camera view = CameraManager.Instance.mainCamera;
        Vector3 point = view.WorldToScreenPoint(HeadOf(_picture));
        screen = point;
        return point.z > 0f && view.pixelRect.Contains(screen);
    }

    /// <summary>Middle of the upper edge of the picture.</summary>
    public static Vector3 HeadOf(SpriteRenderer picture)
    {
        Bounds bounds = picture.sprite.bounds;
        return picture.transform.TransformPoint(bounds.center.x, bounds.max.y, 0f);
    }

    private float IdleWait() => 40f + 50f * (float)_chance.NextDouble();

    private string[] IdleLines() =>
        CollectedResourcesManager.Instance.GetAmount(DungeonMaster.Currency) == 0 ? Starving
        : RoundManager.Instance.State == RoundManager.RoundState.AtBase ? AtBase : InRound;

    private void Say(string[] lines)
    {
        int index = _chance.Next(lines.Length);
        if (lines[index] == _line) index = (index + 1) % lines.Length;
        Show(lines[index]);
        _hideAt = Time.time + Mathf.Clamp(2f + _text.text.Length * 0.07f, 3f, 6f);
        _nextAllowed = Time.time + Between;
        _nextIdle = Time.time + IdleWait();
        Sound.Play(SoundId.MasterTalk, _master.transform.position);
    }

    /// <param name="line">The Russian text, it is translated here.</param>
    public void Show(string line)
    {
        _line = line;
        Write();
    }

    private void Write()
    {
        if (_line == null) return;
        _text.text = Loc.T(_line);
        float padding = ((RectTransform)transform).GetComponent<VerticalLayoutGroup>().padding.horizontal;
        float width = Mathf.Min(Mathf.Ceil(_text.GetPreferredValues(_text.text).x), MaxWidth - padding);
        _width.preferredWidth = Mathf.Ceil(width / 2f) * 2f; // an odd width would put the letters between pixels
        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)transform);
    }

    /// <summary>Above the head, but the whole balloon stays on the screen. The tail goes on pointing at the head.</summary>
    public void Place(Vector2 head)
    {
        var balloon = (RectTransform)transform;
        var area = (RectTransform)balloon.parent;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(area, head, GetComponentInParent<Canvas>().rootCanvas.worldCamera, out Vector2 local);
        Vector2 size = balloon.rect.size;
        float tail = _tail.rect.height, half = size.x / 2f;
        float x = Mathf.Round(Mathf.Clamp(local.x, area.rect.xMin + half, area.rect.xMax - half));
        float y = Mathf.Round(Mathf.Clamp(local.y + tail, area.rect.yMin + _taskbar.rect.height + tail, area.rect.yMax - size.y));
        balloon.localPosition = new Vector2(x, y);
        float reach = half - _tail.rect.width;
        _tail.anchoredPosition = new Vector2(Mathf.Round(Mathf.Clamp(local.x - x, -reach, reach)), _tail.anchoredPosition.y);
    }
}
