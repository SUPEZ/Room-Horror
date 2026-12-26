using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using GameResources;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static PlayCheck;

/// <summary>
/// Drags, resizes and reads the windows of the desktop in Play Mode (docs-roomhorror/specs/desktop-ui.md, UI-1…UI-12, UI-18, UI-19 and UI-21),
/// walks over the tree of upgrades (upgrades.md, UPG-1…UPG-8, UPG-13 and UPG-15), over the windows of the automation (automation.md, AUT-1…AUT-3),
/// of the behaviour (behavior.md, BHV-1…BHV-5, BHV-9, BHV-13 and BHV-14) and of the round (CND-1, CND-5, ENM-8), over the tab of the souls (SOU-1, SOU-3),
/// the empty journal (JRN-8) and the altar and the shop (PLC-8, PLC-9).
/// Run it from the menu or with -batchmode -executeMethod WindowPlayCheck.Run. It uses its own save slot.
/// </summary>
[InitializeOnLoad]
public static class WindowPlayCheck
{
    private const int CheckSlot = 96;
    private const float Epsilon = 0.01f;

    private static readonly Vector2Int[] Screens =
        { new Vector2Int(1920, 1080), new Vector2Int(1280, 720), new Vector2Int(2560, 1080), new Vector2Int(3840, 2160) };

    private static Desktop s_desktop;
    private static Canvas s_canvas;
    private static Camera s_camera;
    // It stays at the base for the whole check: the window of the places closes together with its place.
    private static RoundPlace s_altar;

    static WindowPlayCheck() => PlayCheck.Resume(nameof(WindowPlayCheck), CheckSlot, Check());

    // A big tribe and all blueprints: the lists of the windows must be long. A built machine has a second button to translate.
    [MenuItem("Tools/Room Horror/Check the Desktop Windows (Play Mode)")]
    public static void Run() => PlayCheck.Start(nameof(WindowPlayCheck), CheckSlot, slot =>
    {
        slot.Squad = Enumerable.Repeat(CharacterRoleType.Worker, 12).Concat(Enumerable.Repeat(CharacterRoleType.Scientist, 6))
            .Append(CharacterRoleType.Warrior).ToList();
        slot.Blueprints = Enum.GetValues(typeof(MachineType)).Cast<MachineType>().ToList();
        slot.Machines = new List<int> { 1 };
        slot.MachineCells = new List<Vector2Int> { new Vector2Int(4, 5) };
    });

    private static IEnumerator Check()
    {
        yield return AtBase();
        UnityEngine.Random.InitState(96);
        s_desktop = Object.FindFirstObjectByType<Desktop>();
        s_canvas = s_desktop.GetComponent<Canvas>();
        // The size of a batch run cannot be chosen, a camera with a texture stands for the screen.
        s_camera = new GameObject("Window Check Camera").AddComponent<Camera>();
        s_camera.enabled = false;
        s_camera.cullingMask = 1 << 5;
        s_camera.orthographic = true;
        s_canvas.renderMode = RenderMode.ScreenSpaceCamera;
        s_canvas.worldCamera = s_camera;
        yield return SetScreen(Screens[0], 0f);
        Home();
        Require(!Window("Resources").gameObject.activeSelf, "UI-12: the window of the resources is open at the start");
        Selection.SelectTribe();
        s_altar = Place("Altar");
        foreach (DesktopWindow window in Windows) s_desktop.Open(window);
        s_altar.Click();
        yield return new WaitForSecondsRealtime(0.4f);

        yield return CheckEmptyJournal();
        CheckResources();
        yield return CheckStock();
        yield return CheckResourceTip();
        yield return CheckLanguage();
        yield return CheckContents();
        yield return CheckRandomDrags();
        yield return CheckSnapping();
        yield return CheckScreenChanges();
        yield return CheckShare();
        yield return CheckIcons();
        yield return CheckStartMenu();
        CheckStoredPlaces();
        CheckOldSizes();
        yield return CheckReset();
        yield return CheckSettingsTabs();
        yield return CheckSquadOrder();
        yield return CheckRoundChoice(); // before the upgrades: they make the boss richer
        yield return CheckSouls();
        yield return CheckUpgrades();
        yield return CheckBehavior(); // before the automation: the hints name its nodes
        yield return CheckAutomation(); // after the upgrades: they need a tree with nothing learnt
        yield return CheckBehaviorWithAutomation();
        yield return CheckPlaces(); // it takes the places away
        CheckMessageBox();
    }

    // ===== Parts of the desktop =====

    private static DesktopWindow[] Windows => s_desktop.transform.Find("Windows").GetComponentsInChildren<DesktopWindow>(true);
    private static DesktopIcon[] Icons => s_desktop.transform.Find("Icons").GetComponentsInChildren<DesktopIcon>(true);
    private static DesktopWindow Window(string name) => s_desktop.transform.Find("Windows/" + name + " Window").GetComponent<DesktopWindow>();

    private static T Field<T>(object target, string name)
    {
        for (Type type = target.GetType(); type != null; type = type.BaseType)
        {
            FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field != null) return (T)field.GetValue(target);
        }
        throw new InvalidOperationException($"{target} has no field {name}");
    }

    private static GameModes.ManipulatorMode Selection => CameraManager.Instance.GetComponent<GameModes.ManipulatorMode>();

    private static RoundPlace Place(string name)
    {
        var place = Object.Instantiate(AssetDatabase.LoadAssetAtPath<RoundPlace>($"Assets/Prefabs/Finds/{name}.prefab"));
        place.Setup(RoundLayout.MaxLength, false, _ => 0);
        return place;
    }

    /// <summary>What an icon or an item of the start menu opens.</summary>
    private static List<(Button button, DesktopWindow window)> Launchers => Field<Array>(s_desktop, "_launchers").Cast<object>()
        .Select(launcher => ((Button)Public(launcher, "Button"), (DesktopWindow)Public(launcher, "Window"))).ToList();

    private static object Public(object target, string name) => target.GetType().GetField(name).GetValue(target);

    private static IEnumerator SetLanguage(Loc.Language language)
    {
        GameSettings.Current.Language = language;
        GameSettings.Save();
        yield return new WaitForSecondsRealtime(0.6f); // the journal reads its round twice a second
    }

    /// <summary>Every text has the room it needs and nothing leaves the frame.</summary>
    private static void FindMisfits(Component frame, string where, List<string> problems)
    {
        Render();
        foreach (TMP_Text text in frame.GetComponentsInChildren<TMP_Text>())
        {
            if (string.IsNullOrEmpty(text.text)) continue;
            Vector2 size = text.rectTransform.rect.size, needs = text.GetPreferredValues(text.text, size.x, 0f);
            bool cut = text.overflowMode == TextOverflowModes.Ellipsis;
            if ((!cut && needs.x > size.x + 1f) || needs.y > size.y + 1f) problems.Add($"{where}: {text.name} \"{text.text}\" needs {needs}, has {size}");
        }
        FindOutside(frame, where, problems);
    }

    private static void RequireFits(List<string> problems, string what) =>
        Require(problems.Count == 0, what + " do not fit:\n" + string.Join("\n", problems.Distinct().Take(30)));

    private static Vector2 Minimum(DesktopItem item) => Field<Vector2>(item, "_minimumSize");

    private static void Render()
    {
        Canvas.ForceUpdateCanvases();
        s_camera.Render();
    }

    private static IEnumerator SetScreen(Vector2Int screen, float size)
    {
        RenderTexture old = s_camera.targetTexture;
        if (!old || old.width != screen.x || old.height != screen.y)
        {
            s_camera.targetTexture = new RenderTexture(screen.x, screen.y, 24);
            if (old) old.Release();
        }
        GameSettings.Current.InterfaceSize = size;
        GameSettings.Save();
        yield return null;
        yield return null;
        Render();
        Require(Vector2.Distance(s_canvas.pixelRect.size, screen) < 1f, $"the canvas is {s_canvas.pixelRect.size} instead of {screen}");
    }

    private static void Home()
    {
        GameSettings.Current.Places.Clear();
        s_desktop.RestorePlaces();
    }

    private static void RequireInside(DesktopItem item, string after)
    {
        Rect rect = item.Rect, area = item.Area;
        Require(rect.xMin >= area.xMin - Epsilon && rect.xMax <= area.xMax + Epsilon && rect.yMin >= area.yMin - Epsilon && rect.yMax <= area.yMax + Epsilon,
            $"{item.name} is outside the desktop after {after}: {rect} in {area}");
        Vector2 minimum = Minimum(item);
        Require(rect.width >= minimum.x - Epsilon && rect.height >= minimum.y - Epsilon, $"{item.name} is smaller than {minimum} after {after}: {rect.size}");

        var taskbar = (RectTransform)s_desktop.transform.Find("Taskbar");
        float top = RectTransformUtility.WorldToScreenPoint(s_camera, taskbar.TransformPoint(new Vector2(0f, taskbar.rect.yMax))).y;
        Require(ToScreen(item, rect.min).y >= top - 0.5f, $"{item.name} covers the taskbar after {after}");
    }

    // ===== The mouse =====

    private static Vector2 ToScreen(DesktopItem item, Vector2 point) => RectTransformUtility.WorldToScreenPoint(s_camera, item.transform.parent.TransformPoint(point));

    /// <summary>Press, move and release of the left button, with the events in the order of the input module.</summary>
    private static void Mouse(Vector2 from, Vector2 to, Action whileHeld = null)
    {
        Render();
        var pointer = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left, position = from, pressPosition = from, eligibleForClick = true };
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(pointer, hits);
        Require(hits.Count > 0, $"nothing under the pointer at {from}");
        GameObject hit = hits[0].gameObject;
        pointer.pointerCurrentRaycast = pointer.pointerPressRaycast = hits[0];
        pointer.pointerPress = ExecuteEvents.ExecuteHierarchy(hit, pointer, ExecuteEvents.pointerDownHandler) ?? ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit);
        GameObject drag = ExecuteEvents.GetEventHandler<IDragHandler>(hit);
        bool dragging = drag && from != to;
        if (dragging)
        {
            ExecuteEvents.Execute(drag, pointer, ExecuteEvents.beginDragHandler);
            pointer.dragging = true;
            if (pointer.pointerPress != drag) pointer.eligibleForClick = false;
            pointer.position = to;
            ExecuteEvents.Execute(drag, pointer, ExecuteEvents.dragHandler);
            whileHeld?.Invoke();
        }

        if (pointer.pointerPress) ExecuteEvents.Execute(pointer.pointerPress, pointer, ExecuteEvents.pointerUpHandler);
        GameObject click = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit);
        if (pointer.eligibleForClick && click) ExecuteEvents.Execute(click, pointer, ExecuteEvents.pointerClickHandler);
        if (dragging) ExecuteEvents.Execute(drag, pointer, ExecuteEvents.endDragHandler);
    }

    /// <summary>Drags the title bar (0, 0) or a side of the frame (-1 left or bottom, 1 right or top) by a distance in units.</summary>
    private static void Pull(DesktopWindow window, int x, int y, Vector2 distance, Action whileHeld = null)
    {
        window.transform.SetAsLastSibling();
        Rect rect = window.Rect;
        Vector2 point = x == 0 && y == 0
            ? new Vector2(rect.xMin + 12f, rect.yMax - 12f)
            : new Vector2(x < 0 ? rect.xMin + 1.5f : x > 0 ? rect.xMax - 1.5f : rect.center.x, y < 0 ? rect.yMin + 1.5f : y > 0 ? rect.yMax - 1.5f : rect.center.y);
        Vector2 from = ToScreen(window, point);
        Mouse(from, from + distance * s_canvas.scaleFactor, whileHeld);
    }

    // ===== UI-1, UI-4 =====

    private static IEnumerator CheckRandomDrags()
    {
        var random = new System.Random(2000);
        int moved = 0, resized = 0;
        foreach (var (screen, size) in new[] { (Screens[0], 0f), (Screens[1], 0.8f) })
        {
            yield return SetScreen(screen, size);
            Home();
            for (int i = 0; i < 250; i++)
            {
                DesktopWindow window = Windows[i % Windows.Length];
                GameSettings.Current.Snapping = random.Next(2) == 0;
                int x = 0, y = 0;
                if (random.Next(2) == 0)
                    while (x == 0 && y == 0) { x = random.Next(-1, 2); y = random.Next(-1, 2); }

                // Mostly near the screen, sometimes far beyond it.
                float reach = random.Next(4) == 0 ? 3f : 0.6f;
                Vector2 area = window.Area.size;
                var distance = new Vector2((float)(random.NextDouble() * 2 - 1) * area.x * reach, (float)(random.NextDouble() * 2 - 1) * area.y * reach);
                Rect before = window.Rect;
                string what = $"drag {i} ({x}, {y}) by {distance} on {screen.x}x{screen.y}";
                Pull(window, x, y, distance, () => RequireInside(window, what + " (button held)"));
                RequireInside(window, what);
                if (window.Rect.size != before.size) resized++;
                else if (window.Rect.position != before.position) moved++;
                Require(x != 0 || y != 0 || Vector2.Distance(window.Rect.size, before.size) < Epsilon, $"{window.name}: the title bar has resized it, {what}");
                if (i % 25 == 24) yield return null;
            }
        }

        GameSettings.Current.Snapping = true;
        Require(moved > 100 && resized > 100, $"the pointer does not reach the windows: {moved} moved, {resized} resized of 500");
        Debug.Log($"[WindowPlayCheck] 500 random drags: {moved} moved, {resized} resized");
    }

    // ===== UI-2 =====

    private static IEnumerator CheckSnapping()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        var sides = new List<Vector2Int>();
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                if (x != 0 || y != 0) sides.Add(new Vector2Int(x, y));

        Dictionary<DesktopWindow, Vector2> sizes = Windows.ToDictionary(window => window, window => window.Rect.size);
        foreach (DesktopWindow window in Windows)
        foreach (Vector2Int side in sides)
        foreach (float gap in new[] { 13f, 15f })
        foreach (bool snapping in new[] { true, false })
        foreach (bool stretch in new[] { false, true })
        {
            GameSettings.Current.Snapping = snapping;
            Rect area = window.Area, rect = new Rect(Vector2.zero, sizes[window]) { center = area.center };
            rect.position = new Vector2(Mathf.Round(rect.x), Mathf.Round(rect.y));
            window.Put(rect);
            rect = window.Rect;
            var distance = new Vector2(
                side.x < 0 ? area.xMin + gap - rect.xMin : side.x > 0 ? area.xMax - gap - rect.xMax : 0f,
                side.y < 0 ? area.yMin + gap - rect.yMin : side.y > 0 ? area.yMax - gap - rect.yMax : 0f);
            Pull(window, stretch ? side.x : 0, stretch ? side.y : 0, distance);

            Rect result = window.Rect;
            float expected = snapping && gap < 14f ? 0f : gap;
            string what = $"{window.name}, side {side}, {gap} units, snapping {snapping}, {(stretch ? "resize" : "move")}: {result} in {area}";
            if (side.x != 0) Require(Mathf.Abs((side.x < 0 ? result.xMin - area.xMin : area.xMax - result.xMax) - expected) < 0.51f, what);
            if (side.y != 0) Require(Mathf.Abs((side.y < 0 ? result.yMin - area.yMin : area.yMax - result.yMax) - expected) < 0.51f, what);
        }

        GameSettings.Current.Snapping = true;
    }

    // ===== UI-3 =====

    private static IEnumerator CheckScreenChanges()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        // Window and the sides it is glued to.
        var glued = new[] { ("Round", 1, 1), ("Squad", -1, -1), ("Map", 1, -1), ("Resources", 0, 1), ("Settings", -1, 0), ("Dungeon Master", 0, -1) };
        foreach (var (name, x, y) in glued)
        {
            DesktopWindow window = Window(name);
            Rect area = window.Area, rect = window.Rect;
            rect.x = x < 0 ? area.xMin : x > 0 ? area.xMax - rect.width : area.xMin + 130f;
            rect.y = y < 0 ? area.yMin : y > 0 ? area.yMax - rect.height : area.yMin + 90f;
            window.Put(rect);
        }
        List<Rect> start = Windows.Select(window => window.Rect).ToList();

        foreach (Vector2Int screen in Screens)
        foreach (float size in new[] { 0.1f, 0.33f, 0.8f, 0f })
        {
            yield return SetScreen(screen, size);
            string what = $"{screen.x}x{screen.y}, size {size}";
            foreach (DesktopItem item in Windows.Cast<DesktopItem>().Concat(Icons)) RequireInside(item, what);
            foreach (var (name, x, y) in glued)
            {
                DesktopWindow window = Window(name);
                Rect area = window.Area, rect = window.Rect;
                if (x != 0) Require(Mathf.Abs(x < 0 ? rect.xMin - area.xMin : area.xMax - rect.xMax) < Epsilon, $"{name} has left its side at {what}: {rect} in {area}");
                if (y != 0) Require(Mathf.Abs(y < 0 ? rect.yMin - area.yMin : area.yMax - rect.yMax) < Epsilon, $"{name} has left its side at {what}: {rect} in {area}");
            }
        }

        yield return SetScreen(Screens[0], 0f);
        for (int i = 0; i < start.Count; i++)
            Require(Vector2.Distance(Windows[i].Rect.position, start[i].position) < 0.51f && Vector2.Distance(Windows[i].Rect.size, start[i].size) < Epsilon,
                $"{Windows[i].name} did not come back: {Windows[i].Rect} instead of {start[i]}");
    }

    // ===== UI-9 =====

    private static IEnumerator CheckShare()
    {
        foreach (Vector2Int screen in Screens)
        foreach (float size in new[] { 0.1f, 0.33f, 0.8f })
        {
            yield return SetScreen(screen, size);
            Home();
            for (int i = 0; i < Icons.Length; i++)
                for (int k = 0; k < i; k++) Require(!Icons[i].Rect.Overlaps(Icons[k].Rect), $"{Icons[i].name} covers {Icons[k].name} on {screen.x}x{screen.y} at {size:P0}");
            float scale = s_canvas.scaleFactor;
            float share = new[] { "Squad", "Dungeon Master", "Round" }.Sum(name => Window(name).Rect.width * Window(name).Rect.height) * scale * scale / (screen.x * screen.y);
            // A scale closer than 0.05 to a whole number is rounded to it for sharp letters, the area changes by the square.
            // One percent more covers the home sizes, which do not add up to exactly the area the game counts with.
            float tolerance = Mathf.Approximately(scale, Mathf.Round(scale)) ? Mathf.Pow(1f + 0.05f / (scale - 0.05f), 2f) - 1f + 0.01f : 0.01f;
            bool limited = scale >= Mathf.Min(screen.x / 480f, screen.y / 330f) - 0.001f;
            Debug.Log($"[WindowPlayCheck] {screen.x}x{screen.y}, asked {size:P0}: {share:P1} at scale {scale:0.00}{(limited ? " (limit of the screen)" : "")}");
            Require(limited ? share <= size * (1f + tolerance) : Mathf.Abs(share / size - 1f) <= tolerance,
                $"the main windows cover {share:P1} of {screen.x}x{screen.y} instead of {size:P0}");
        }
    }

    // ===== UI-5 =====

    private static IEnumerator CheckContents()
    {
        var problems = new List<string>();
        var scrolled = new HashSet<string>();
        foreach (var language in new[] { Loc.Language.Russian, Loc.Language.English })
        {
            yield return SetLanguage(language);
            foreach (string state in new[] { "smallest", "home", "maximised" })
            {
                Home();
                foreach (DesktopWindow window in Windows)
                {
                    if (state == "smallest") window.Put(new Rect(window.Rect.position, Minimum(window)));
                    if (state == "maximised") window.ToggleMaximised();
                }
                yield return null;

                foreach (DesktopWindow window in Windows)
                {
                    window.transform.SetAsLastSibling();
                    var tabs = window.GetComponentInChildren<TabStrip>(true);
                    int pages = tabs ? Field<Button[]>(tabs, "_tabs").Length : 1;
                    for (int page = 0; page < pages; page++)
                    {
                        if (tabs) tabs.Open(page);
                        yield return null;
                        Render();
                        string where = $"{language}, {state}, {window.name}, tab {page}";
                        FindOutside(window, where, problems);
                        foreach (ScrollRect list in window.GetComponentsInChildren<ScrollRect>())
                        {
                            if (list.content.rect.height <= list.viewport.rect.height + 0.5f) continue;
                            list.verticalNormalizedPosition = 1f;
                            float before = list.content.anchoredPosition.y;
                            ExecuteEvents.Execute(list.gameObject, new PointerEventData(EventSystem.current) { scrollDelta = new Vector2(0f, -1f) }, ExecuteEvents.scrollHandler);
                            Require(list.content.anchoredPosition.y > before, $"the list does not scroll: {where}");
                            list.verticalNormalizedPosition = 1f;
                            scrolled.Add(window.name);
                        }
                    }
                    if (tabs) tabs.Open(0);
                }

                if (state == "maximised")
                    foreach (DesktopWindow window in Windows) window.ToggleMaximised();
            }
        }

        GameSettings.Current.Language = Loc.Language.Russian;
        GameSettings.Save();
        Require(problems.Count == 0, "content leaves its window:\n" + string.Join("\n", problems.Distinct().Take(40)));
        Require(scrolled.Contains("Squad Window") && scrolled.Contains("Dungeon Master Window"), "the long lists were not checked: " + string.Join(", ", scrolled));
    }

    /// <summary>Everything drawn in a window, cut by its masks, stays inside the frame.</summary>
    private static void FindOutside(Component window, string where, List<string> problems)
    {
        Transform root = window.transform;
        Rect frame = ((RectTransform)root).rect;
        foreach (Graphic graphic in window.GetComponentsInChildren<Graphic>())
        {
            if (!graphic.enabled || graphic.color.a == 0f || graphic.transform == root) continue;
            Rect own = graphic.rectTransform.rect;
            if (graphic is TMP_Text text)
            {
                text.ForceMeshUpdate();
                if (text.textInfo.characterCount == 0 || string.IsNullOrWhiteSpace(text.text)) continue;
                Bounds bounds = text.textBounds;
                own = new Rect(bounds.min, bounds.size);
            }

            Rect drawn = In(root, graphic.transform, own);
            for (Transform parent = graphic.transform.parent; parent != root; parent = parent.parent)
            {
                if (!parent.TryGetComponent(out RectMask2D _)) continue;
                Rect mask = In(root, parent, ((RectTransform)parent).rect);
                drawn = Rect.MinMaxRect(Mathf.Max(drawn.xMin, mask.xMin), Mathf.Max(drawn.yMin, mask.yMin), Mathf.Min(drawn.xMax, mask.xMax), Mathf.Min(drawn.yMax, mask.yMax));
            }

            if (drawn.width <= 0f || drawn.height <= 0f) continue;
            if (drawn.xMin < frame.xMin - 1f || drawn.xMax > frame.xMax + 1f || drawn.yMin < frame.yMin - 1f || drawn.yMax > frame.yMax + 1f)
                problems.Add($"{where}: {graphic.transform.parent.name}/{graphic.name} {(graphic as TMP_Text)?.text} {drawn} in {frame}");
        }
    }

    private static Rect In(Transform root, Transform of, Rect rect)
    {
        Vector2 a = root.InverseTransformPoint(of.TransformPoint(rect.min)), b = root.InverseTransformPoint(of.TransformPoint(rect.max));
        return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
    }

    // ===== UI-10 =====

    private static IEnumerator CheckLanguage()
    {
        Window("Dungeon Master").GetComponentInChildren<TabStrip>(true).Open(1); // a built machine has a second button
        Toggle[] languages = Field<Toggle[]>(Window("Settings").GetComponent<SettingsWindow>(), "_languages");
        foreach (var language in new[] { Loc.Language.English, Loc.Language.Russian })
        {
            yield return SetLanguage(language); // not through the window of the settings
            Require(languages[(int)language].isOn && !languages[1 - (int)language].isOn, $"the settings window does not show {language}");

            List<string> texts = s_desktop.GetComponentsInChildren<TMP_Text>().Select(text => text.text).ToList();
            if (language == Loc.Language.English)
            {
                string[] russian = texts.Where(text => Regex.IsMatch(text, "[А-Яа-яЁё]") && text != "Русский" && text != "Язык / Language").ToArray();
                Require(russian.Length == 0, "Russian texts in the English interface: " + string.Join(" | ", russian));
            }
            else Require(texts.Contains("Параметры") && texts.Contains("Отряд"), "the captions did not return to Russian");

            string mark = language == Loc.Language.English ? "." : ",";
            Require(texts.Any(text => Regex.IsMatch(text, "×\\d+\\" + mark + "\\d")), $"no multiplier with the decimal mark '{mark}' in {language}");
        }
        Window("Dungeon Master").GetComponentInChildren<TabStrip>(true).Open(0);
    }

    // ===== UI-12 =====

    private static void CheckResources()
    {
        ResourceUiView[] cells = Window("Resources").GetComponentsInChildren<ResourceUiView>();
        Require(cells.Select(cell => cell.ResourceType).OrderBy(type => type).SequenceEqual(Price.Types.Append(ResourceType.Souls).OrderBy(type => type)),
            "the resource window has other cells: " + string.Join(", ", cells.Select(cell => cell.ResourceType)));
        foreach (ResourceUiView cell in cells)
        {
            Require(Field<Image>(cell, "_iconImage").sprite && Field<Image>(cell, "_iconImage").enabled, $"{cell.ResourceType} has no picture");
            Require(Field<TMP_Text>(cell, "_displayNameText").text != "", $"{cell.ResourceType} has no name");
            Require(Field<TMP_Text>(cell, "_amountText").text == CollectedResourcesManager.Instance.GetAmount(cell.ResourceType).ToString(), $"{cell.ResourceType} shows a wrong amount");
            var mask = (RectTransform)cell.GetComponentInParent<RectMask2D>().transform;
            Rect drawn = In(mask, cell.transform, ((RectTransform)cell.transform).rect);
            Require(drawn.xMin >= mask.rect.xMin - 1f && drawn.xMax <= mask.rect.xMax + 1f && drawn.yMin >= mask.rect.yMin - 1f && drawn.yMax <= mask.rect.yMax + 1f, $"{cell.ResourceType} is cut off: {drawn} in {mask.rect}");
        }
    }

    // ===== UI-6 =====

    private static IEnumerator CheckIcons()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        foreach (DesktopWindow window in Windows) s_desktop.Close(window);
        int number = 0;
        foreach (DesktopIcon icon in Icons.Where(icon => icon.gameObject.activeSelf)) // some appear with an upgrade
        {
            DesktopWindow window = Launchers.Single(launcher => launcher.button.transform == icon.transform).window;

            Vector2 from = ToScreen(icon, icon.Rect.center);
            Rect before = icon.Rect;
            var distance = new Vector2(200f + 90f * (number % 3), -40f * number); // every icon gets a free place
            Mouse(from, from + distance * s_canvas.scaleFactor);
            Require(Vector2.Distance(icon.Rect.position, before.position + distance) < 1.5f || icon.Rect.position != before.position, $"{icon.name} was not carried: {icon.Rect}");
            Require(!window.gameObject.activeSelf, $"carrying {icon.name} has opened its window");
            RequireInside(icon, "carrying");

            from = ToScreen(icon, icon.Rect.center);
            Mouse(from, from);
            Require(window.gameObject.activeSelf, $"a click on {icon.name} does not open its window");
            s_desktop.Close(window);

            // Far beyond the screen and back to a free place.
            Rect carried = icon.Rect;
            Mouse(from, from + new Vector2(99999f, 99999f));
            RequireInside(icon, "a drag beyond the screen");
            icon.Put(carried);
            number++;
        }

        foreach (DesktopWindow window in Windows) s_desktop.Open(window);
    }

    private static IEnumerator CheckStartMenu()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        foreach (DesktopWindow window in Windows) s_desktop.Close(window);
        var menu = (RectTransform)s_desktop.transform.Find("Start Menu");
        Button start = Field<Button>(s_desktop, "_startButton");
        foreach (string name in new[] { "Dungeon Master", "Upgrades", "Behavior", "Journal", "Squad", "Round", "Map", "Resources", "Settings" })
        {
            DesktopWindow window = Window(name);
            List<Button> buttons = Launchers.Where(launcher => launcher.window == window).Select(launcher => launcher.button).ToList();
            Require(buttons.Any(button => button.GetComponent<DesktopIcon>()), $"the desktop has no icon for {window.name}");
            Button item = buttons.FirstOrDefault(button => button.transform.IsChildOf(menu));
            Require(item, $"the start menu has no item for {window.name}");
            Click(start);
            Require(menu.gameObject.activeSelf, "the start button does not open its menu");
            Click(item);
            Require(window.gameObject.activeSelf && !menu.gameObject.activeSelf, $"«{item.name}» of the start menu does not open {window.name}");
            s_desktop.Close(window);
        }

        foreach (DesktopWindow window in Windows) s_desktop.Open(window);
    }

    // ===== UI-7 =====

    private static void CheckStoredPlaces()
    {
        foreach (DesktopWindow window in Windows)
            window.Put(new Rect(window.Area.min + new Vector2(23f, 17f), Minimum(window) + new Vector2(11f, 7f)));
        DesktopItem[] items = Windows.Cast<DesktopItem>().Concat(Icons).ToArray();
        List<Rect> stored = items.Select(item => item.Rect).ToList();
        GameSettings.Current.SquadFirst = CharacterRoleType.Scientist; // UI-21: kept between starts too

        // Through the real storage and back, the settings of the player are returned in the same frame.
        const string key = "RoomHorror.Settings";
        bool had = PlayerPrefs.HasKey(key);
        string players = PlayerPrefs.GetString(key);
        FieldInfo temporary = typeof(GameSettings).GetField("s_isTemporary", BindingFlags.Static | BindingFlags.NonPublic);
        FieldInfo current = typeof(GameSettings).GetField("s_current", BindingFlags.Static | BindingFlags.NonPublic);
        try
        {
            temporary.SetValue(null, false);
            GameSettings.Save();
            temporary.SetValue(null, true);
            current.SetValue(null, null); // the game has forgotten everything
            s_desktop.RestorePlaces();
        }
        finally
        {
            temporary.SetValue(null, true);
            if (had) PlayerPrefs.SetString(key, players);
            else PlayerPrefs.DeleteKey(key);
        }

        for (int i = 0; i < items.Length; i++)
            Require(Vector2.Distance(items[i].Rect.position, stored[i].position) < 0.51f && Vector2.Distance(items[i].Rect.size, stored[i].size) < Epsilon,
                $"{items[i].name} is not where it was left: {items[i].Rect} instead of {stored[i]}");
        Require(GameSettings.Current.SquadFirst == CharacterRoleType.Scientist, $"UI-21: the first role of the squad is forgotten: {GameSettings.Current.SquadFirst}");
        GameSettings.Current.SquadFirst = CharacterRoleType.Warrior;
        GameSettings.Save();
    }

    /// <summary>The window of the resources was made for three of them. A player who has only moved it sees today's width, a chosen size stays.
    /// The window of the automation cannot be lower than it is now: an older height is raised by its minimum.</summary>
    private static void CheckOldSizes()
    {
        const string key = "RoomHorror.Settings";
        bool had = PlayerPrefs.HasKey(key);
        string players = PlayerPrefs.GetString(key);
        MethodInfo load = typeof(GameSettings).GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic);
        try
        {
            foreach ((string name, Vector2 before, Vector2 after) in new[]
            {
                ("Resources Window", new Vector2(356f, 74f), new Vector2(471f, 74f)), ("Resources Window", new Vector2(300f, 74f), new Vector2(300f, 74f)),
                ("Map Window", new Vector2(356f, 272f), new Vector2(356f, 272f))
            })
            {
                var old = new GameSettings.Data();
                old.Places.Add(new GameSettings.StoredPlace { Name = name, Place = new ScreenPlace { Gap = new Vector2(40f, 50f), Size = before } });
                PlayerPrefs.SetString(key, JsonUtility.ToJson(old));
                ScreenPlace place = ((GameSettings.Data)load.Invoke(null, null)).Places.Single().Place;
                Require(place.Size == after && place.Gap == new Vector2(40f, 50f), $"{name} of the size {before} is read as {place.Size} at {place.Gap}");
            }
        }
        finally
        {
            if (had) PlayerPrefs.SetString(key, players);
            else PlayerPrefs.DeleteKey(key);
        }
        var home = Field<ScreenPlace>(Window("Resources"), "_home");
        Require(home.Size.x == 471f, $"the window of the resources is {home.Size.x} wide at first, GameSettings gives 471 to old places");

        DesktopWindow automation = Window("Automation");
        foreach (float height in new[] { 184f, 250f, 272f })
        {
            automation.Put(new Rect(automation.Area.min + new Vector2(40f, 50f), new Vector2(340f, height)));
            Require(Mathf.Approximately(automation.Rect.height, Minimum(automation).y), $"the window of the automation of the old height {height} is {automation.Rect.height} high");
        }
    }

    // ===== UI-11 =====

    private static IEnumerator CheckReset()
    {
        Home();
        yield return null;
        DesktopItem[] items = Windows.Cast<DesktopItem>().Concat(Icons).ToArray();
        List<Rect> home = items.Select(item => item.Rect).ToList();
        foreach (DesktopItem item in items) item.Put(new Rect(item.Area.center, item.Rect.size));
        Window("Map").ToggleMaximised();

        Field<Button>(Window("Settings").GetComponent<SettingsWindow>(), "_resetPlaces").onClick.Invoke();
        for (int i = 0; i < items.Length; i++)
            Require(Vector2.Distance(items[i].Rect.position, home[i].position) < Epsilon && Vector2.Distance(items[i].Rect.size, home[i].size) < Epsilon,
                $"{items[i].name} did not return: {items[i].Rect} instead of {home[i]}");
    }

    // ===== JRN-8 =====

    private static IEnumerator CheckEmptyJournal()
    {
        DesktopWindow window = Window("Journal");
        var view = window.GetComponent<JournalWindow>();
        foreach (var language in new[] { Loc.Language.English, Loc.Language.Russian })
        {
            yield return SetLanguage(language);
            string hint = Field<TMP_Text>(view, "_hint").text;
            Require(hint == Loc.T("Записывать пока нечего"), $"the journal before the first round says «{hint}»");
            Transform list = Field<Button>(view, "_rowTemplate").transform.parent;
            Require(list.GetComponentsInChildren<Button>().Length == 0, "the journal has rows before the first round");
            Require(Field<TMP_Text>(view, "_iconLabel").text == Loc.T("Журнал"), $"the icon of the empty journal is «{Field<TMP_Text>(view, "_iconLabel").text}»");
        }
    }

    // ===== UI-18, UI-19 =====

    private static readonly ResourceType[] Stocked = Price.Types.Append(ResourceType.Souls).ToArray();

    private static void RequireStock(Component place, string where)
    {
        ResourceUiView[] cells = place.GetComponentsInChildren<ResourceUiView>();
        Require(cells.Select(cell => cell.ResourceType).OrderBy(type => type).SequenceEqual(Stocked.OrderBy(type => type)),
            $"{where} has other cells: " + string.Join(", ", cells.Select(cell => cell.ResourceType)));
        foreach (ResourceUiView cell in cells)
        {
            int amount = CollectedResourcesManager.Instance.GetAmount(cell.ResourceType);
            string shown = Field<TMP_Text>(cell, "_amountText").text;
            Require(shown == amount.ToString() || Field<bool>(cell, "_shortAmount") && amount > 99999 && shown == Loc.F("{0}к", amount / 1000),
                $"{where} shows {shown} of {cell.ResourceType}, the stock has {amount}");
            Require(Field<Image>(cell, "_iconImage").sprite && Field<Image>(cell, "_iconImage").enabled, $"{where}: {cell.ResourceType} has no picture");
        }
    }

    private static IEnumerator CheckStock()
    {
        var taskbar = (RectTransform)s_desktop.transform.Find("Taskbar");
        var tray = (RectTransform)taskbar.Find("Tray");
        RequireStock(tray, "the taskbar");
        foreach (ResourceType type in Stocked) CollectedResourcesManager.Instance.AddResource(type, 7);
        RequireStock(tray, "the taskbar after the stock has grown");

        // The widest numbers, so the stock takes the most room.
        foreach (ResourceType type in Stocked) CollectedResourcesManager.Instance.AddResource(type, 123000);
        var problems = new List<string>();
        foreach (var language in new[] { Loc.Language.Russian, Loc.Language.English })
        {
            yield return SetLanguage(language);
            foreach (Vector2Int screen in Screens)
            foreach (float size in new[] { 0.1f, 0.8f, 0f })
            {
                yield return SetScreen(screen, size);
                string where = $"{language}, {screen.x}x{screen.y}, size {size}";
                FindMisfits(taskbar, where, problems);
                Rect stock = In(taskbar, tray, tray.rect);
                foreach (ResourceUiView cell in tray.GetComponentsInChildren<ResourceUiView>())
                    if (!Contains(stock, In(taskbar, cell.transform, ((RectTransform)cell.transform).rect))) problems.Add($"{where}: {cell.ResourceType} leaves the tray");
                foreach (Button task in taskbar.Find("Tasks").GetComponentsInChildren<Button>())
                {
                    // Buttons that the mask of their row hides do not count.
                    var row = (RectTransform)task.transform.parent;
                    Rect button = In(taskbar, task.transform, ((RectTransform)task.transform).rect);
                    float right = row.GetComponent<RectMask2D>() ? Mathf.Min(button.xMax, In(taskbar, row, row.rect).xMax) : button.xMax;
                    if (right > stock.xMin + 1f) problems.Add($"{where}: the button of {task.name} lies under the stock, {right} > {stock.xMin}");
                }
            }
        }

        foreach (ResourceType type in Stocked) CollectedResourcesManager.Instance.TrySpendResource(type, 123007);
        yield return SetLanguage(Loc.Language.Russian);
        yield return SetScreen(Screens[0], 0f);
        Home();
        RequireFits(problems, "the stock and the buttons of the taskbar");
    }

    private static IEnumerator CheckResourceTip()
    {
        var tip = s_desktop.GetComponentInChildren<ResourceTip>(true);
        var group = Field<CanvasGroup>(tip, "_group");
        var frame = (RectTransform)tip.transform;
        Require(group.alpha == 0f, "the tip of the resources is seen while nothing is pointed at");

        // The pointer of a batch run cannot be moved, so the dungeon master is: close to the camera, nothing gets between.
        Transform master = DungeonMaster.Current.transform;
        Vector3 home = master.position;
        var body = master.GetComponentInChildren<BoxCollider>();
        master.position += CameraManager.Instance.mainCamera.ScreenPointToRay(Input.mousePosition).GetPoint(3f) - body.bounds.center;
        Physics.SyncTransforms();
        float end = Time.realtimeSinceStartup + 3f;
        while (group.alpha < 1f)
        {
            Require(Time.realtimeSinceStartup < end, "the pointer rests on the dungeon master and there is no tip");
            yield return null;
        }
        RequireStock(tip, "the tip");
        master.position = home;
        Physics.SyncTransforms();
        yield return null;
        yield return null;
        Require(group.alpha == 0f, "the tip stays after the pointer has left the dungeon master");

        var problems = new List<string>();
        foreach (var language in new[] { Loc.Language.Russian, Loc.Language.English })
        {
            yield return SetLanguage(language);
            foreach (Vector2Int screen in Screens)
            foreach (float size in new[] { 0.1f, 0.8f, 0f })
            {
                yield return SetScreen(screen, size);
                string where = $"{language}, {screen.x}x{screen.y}, size {size}";
                foreach (Vector2 pointer in new[] { Vector2.zero, new Vector2(screen.x, 0f), new Vector2(0f, screen.y), screen, (Vector2)screen / 2f })
                {
                    tip.Place(pointer);
                    var area = (RectTransform)frame.parent;
                    Require(Contains(area.rect, In(area, frame, frame.rect)), $"the tip leaves the screen at {pointer}, {where}");
                }
                FindMisfits(tip, where, problems);
            }
        }

        yield return SetLanguage(Loc.Language.Russian);
        yield return SetScreen(Screens[0], 0f);
        Home();
        RequireFits(problems, "the texts of the tip");
    }

    // ===== UI-8 =====

    private static IEnumerator CheckSettingsTabs()
    {
        yield return Alone("Settings");
        DesktopWindow window = Window("Settings");
        var view = window.GetComponent<SettingsWindow>();
        Component One(string name) => Field<object>(view, name) is Component control ? control : (Slider)Public(Field<object>(view, name), "Slider");
        Toggle[] languages = Field<Toggle[]>(view, "_languages");
        var pages = new (string caption, Component[] controls)[]
        {
            ("Интерфейс", new[] { languages[0], languages[1], One("_interfaceSize"), One("_automaticSize"), One("_snapping"), One("_resetPlaces") }),
            ("Экран", new[] { One("_smallerResolution"), One("_biggerResolution"), One("_resolution"), One("_fullScreen"), One("_applyScreen"), One("_vSync"), One("_brightness") }),
            ("Звук", new[] { One("_volume") }),
            ("Камера", new[] { One("_cameraSpeed"), One("_cameraSmoothness"), One("_zoomStep") })
        };
        var tabs = window.GetComponentInChildren<TabStrip>(true);
        Button[] buttons = Field<Button[]>(tabs, "_tabs");
        Require(buttons.Length == pages.Length, $"the parameters have {buttons.Length} tabs");
        for (int i = 0; i < pages.Length; i++)
        {
            Click(buttons[i]);
            yield return null;
            Require(buttons[i].GetComponentInChildren<TMP_Text>().text == Loc.T(pages[i].caption), $"tab {i} of the parameters is not «{pages[i].caption}»");
            for (int j = 0; j < pages.Length; j++)
                foreach (Component control in pages[j].controls)
                    Require(control.gameObject.activeInHierarchy == (i == j), $"{control.name} is {(i == j ? "missing on" : "seen on the wrong")} tab «{pages[i].caption}»");
        }
        tabs.Open(0);
    }

    private static IEnumerator Alone(string name)
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        foreach (DesktopWindow other in Windows) s_desktop.Close(other);
        s_desktop.Open(Window(name));
        yield return new WaitForSecondsRealtime(0.4f);
    }

    // ===== UI-21 =====

    private static IEnumerator CheckSquadOrder()
    {
        yield return Alone("Squad");
        DesktopWindow window = Window("Squad");
        var view = window.GetComponent<SquadWindow>();
        Button first = Field<Button>(view, "_first");
        PopupMenu menu = Field<PopupMenu>(view, "_menu");
        var roles = new (CharacterRoleType role, string name)[]
        {
            (CharacterRoleType.Worker, "рабочие"), (CharacterRoleType.Scout, "разведчики"), (CharacterRoleType.Scientist, "учёные"),
            (CharacterRoleType.Warrior, "воины"), (CharacterRoleType.Guard, "броневые"), (CharacterRoleType.Medic, "клейщики")
        };
        Selection.SelectTribe();
        yield return new WaitForSecondsRealtime(0.3f);

        void RequireOrder(int chosen)
        {
            List<GameObject> expected = Selection.SelectedUnits.OrderBy(unit =>
            {
                // The others keep the order of the roles as the game counts them, the armoured ones stand with the fighters.
                CharacterRoleType role = unit.GetComponent<CharacterRoleProfile>().Role;
                return role == roles[chosen].role ? -1f : role == CharacterRoleType.Guard ? (float)CharacterRoleType.Warrior + 0.5f : (float)role;
            }).ToList();
            List<GameObject> shown = window.GetComponentsInChildren<HeroSelectionItemView>().Select(card => card.Unit).ToList();
            string Told(List<GameObject> units) => string.Join(" ", units.Select(unit => unit.GetComponent<CharacterRoleProfile>().Role));
            Require(shown.SequenceEqual(expected), $"with «{roles[chosen].name}» first the cards are {Told(shown)} instead of {Told(expected)}");
            Require(first.gameObject.activeInHierarchy && first.GetComponentInChildren<TMP_Text>().text == Loc.F("Сначала: {0}", Loc.T(roles[chosen].name)),
                $"the button of the first role says «{first.GetComponentInChildren<TMP_Text>().text}»");
        }

        RequireOrder(3); // fighters until the player has chosen
        foreach (int chosen in new[] { 0, 2, 3 })
        {
            Click(first);
            yield return null;
            Require(menu.IsOpen, "the button of the first role does not open its menu");
            Button[] commands = Field<RectTransform>(menu, "_list").GetComponentsInChildren<Button>();
            Require(roles.All(one => commands.Any(command => command.name == Loc.T(one.name))), "the menu of the first role: " + string.Join(", ", commands.Select(command => command.name)));
            Click(commands.First(command => command.name == Loc.T(roles[chosen].name)));
            if (menu.IsOpen) menu.Close();
            yield return new WaitForSecondsRealtime(0.3f);
            Require(GameSettings.Current.SquadFirst == roles[chosen].role, $"«{roles[chosen].name}» is not chosen: {GameSettings.Current.SquadFirst}");
            RequireOrder(chosen);
        }

        Selection.Select(Selection.SelectedUnits[0]);
        yield return new WaitForSecondsRealtime(0.3f);
        Require(!first.gameObject.activeSelf, "one card has the button of the first role");
        Selection.SelectTribe();
    }

    // ===== CND-1, CND-5, ENM-8 =====

    private static IEnumerator CheckRoundChoice()
    {
        yield return Alone("Round");
        DesktopWindow window = Window("Round");
        var view = window.GetComponent<RoundWindow>();
        var distance = Field<Slider>(view, "_distance");
        var conditions = Field<Toggle[]>(view, "_conditions");
        var names = Field<TMP_Text[]>(view, "_conditionNames");
        var caption = Field<TMP_Text>(view, "_conditionsCaption");
        var threat = Field<TMP_Text>(view, "_threat");

        Require(SaveSlot.Current.RoundsWon == 0 && caption.text == Loc.T("Условия откроются после первого босса"), $"before the first boss the window says «{caption.text}»");
        foreach (Toggle toggle in conditions)
        {
            Click(toggle.targetGraphic);
            Require(!toggle.interactable && !toggle.isOn, $"{toggle.name} can be chosen before the first boss");
        }

        SaveSlot.Current.RoundsWon = 1;
        yield return new WaitForSecondsRealtime(0.4f);
        Require(caption.text == Loc.T("Условия") && conditions.Length == 3 && conditions.All(toggle => toggle.interactable), $"after the first boss: «{caption.text}»");
        foreach (var (i, title, percent) in new[] { (0, "Толпа", 60), (1, "Злой босс", 40), (2, "Два босса", 100) })
            Require(names[i].text == Loc.F("{0}: +{1} %", Loc.T(title), percent), $"condition {i} is called «{names[i].text}»");

        float before = distance.value;
        foreach (var (length, kinds) in new[]
        {
            (29, "коробка"), (30, "коробка, шустрый"), (49, "коробка, шустрый"), (50, "коробка, шустрый, стрелок"),
            (75, "коробка, шустрый, стрелок, взрывной"), (100, "коробка, шустрый, стрелок, взрывной, щитоносец")
        })
        {
            distance.value = length;
            Require(threat.text.StartsWith(Loc.F("Враги: {0}", kinds) + "\n"), $"the enemies of {length} cells: {threat.text}");
        }

        // The numbers of the specification for 100 cells, checked in the frame of the click.
        foreach (var (click, enemies, cardboard, iron, circuits, souls) in new[]
        {
            (-1, 3, 400, 50, 20, 1), (0, 6, 640, 80, 32, 11), (1, 6, 800, 100, 40, 21), (2, 6, 1200, 150, 60, 31)
        })
        {
            if (click >= 0) Click(conditions[click].targetGraphic);
            string[] lines = threat.text.Split('\n');
            Require(lines[1].StartsWith(Loc.F("В комнате: {0}, здоровье и урон: ×{1:0.0#}", enemies, 1.96f)) && lines[2] == Loc.F("За босса: {0}, душ: {1}", new Price(cardboard, iron, circuits), souls),
                $"after {click + 1} conditions: {threat.text}");
        }

        var problems = new List<string>();
        window.Put(new Rect(window.Rect.position, Minimum(window)));
        foreach (var language in new[] { Loc.Language.English, Loc.Language.Russian })
        {
            yield return SetLanguage(language);
            FindMisfits(window, $"{language}, all conditions", problems);
        }
        RequireFits(problems, "texts of the round");

        foreach (Toggle toggle in conditions) toggle.isOn = false;
        distance.value = before;
        SaveSlot.Current.RoundsWon = 0;
    }

    // ===== SOU-1, SOU-3 =====

    private static IEnumerator CheckSouls()
    {
        yield return Alone("Dungeon Master");
        DesktopWindow window = Window("Dungeon Master");
        var tabs = window.GetComponentInChildren<TabStrip>(true);
        Button[] buttons = Field<Button[]>(tabs, "_tabs");
        Require(buttons.Length == 4, $"the dungeon master has {buttons.Length} tabs");
        Click(buttons[3]);
        yield return new WaitForSecondsRealtime(0.4f);
        Require(buttons[3].GetComponentInChildren<TMP_Text>().text == Loc.T("Души"), "the fourth tab is not «Души»");

        int Souls() => CollectedResourcesManager.Instance.GetAmount(ResourceType.Souls);
        CollectedResourcesManager.Instance.TrySpendResource(ResourceType.Souls, Souls());
        var names = new[] { ("Злость", "+{0:0.#} % к урону"), ("Живучесть", "+{0:0.#} % к здоровью"), ("Сноровка", "+{0:0.#} % к добыче"), ("Прыть", "+{0:0.#} % к ходьбе") };

        IEnumerator RequireRows(int[] levels, float[] now, float[] next, int[] prices, bool enough)
        {
            yield return new WaitForSecondsRealtime(0.4f);
            ShopRow[] rows = window.GetComponentsInChildren<ShopRow>();
            Require(rows.Length == 4, $"the tab of the souls has {rows.Length} rows");
            for (int i = 0; i < 4; i++)
            {
                (string title, string effect) = names[i];
                Require(rows[i].Title.text == Loc.F("{0}, уровень {1}", Loc.T(title), levels[i]), $"row {i}: {rows[i].Title.text}");
                string details = Loc.F("сейчас {0}", Loc.F(effect, now[i])) + "\n" + Loc.F("дальше {0}", Loc.F(effect, next[i]));
                Require(rows[i].Details.text == details, $"row {i}: {rows[i].Details.text} instead of {details}");
                var price = (TMP_Text)Public(Field<object>(rows[i], "_souls"), "Amount");
                Require(price.gameObject.activeInHierarchy && price.text == prices[i].ToString(), $"row {i} costs {price.text} instead of {prices[i]}");
                bool red = price.color.r > 0.5f && price.color.g < 0.1f;
                Require(rows[i].Buy.interactable == enough && red != enough, $"row {i} with {Souls()} souls: button {rows[i].Buy.interactable}, price {price.color}");
            }
            Require(window.GetComponentsInChildren<TMP_Text>().Any(text => text.text == Loc.F("Душ: {0}", Souls())), "the tab does not say how many souls there are");
        }

        var zero = new float[4];
        var one = new[] { 5f, 5f, 5f, 3.5f };
        yield return RequireRows(new int[4], zero, one, new[] { 4, 4, 4, 4 }, false);
        CollectedResourcesManager.Instance.AddResource(ResourceType.Souls, 4);
        yield return RequireRows(new int[4], zero, one, new[] { 4, 4, 4, 4 }, true);

        SaveSlot.Current.SoulLevels = new List<int> { 20, 30, 1, 10 };
        yield return RequireRows(new[] { 20, 30, 1, 10 }, new[] { 100f, 150f, 5f, 25.8f }, new[] { 105f, 155f, 10f, 27.5f }, new[] { 78, 343, 5, 18 }, false);

        var problems = new List<string>();
        window.Put(new Rect(window.Rect.position, Minimum(window)));
        foreach (var language in new[] { Loc.Language.English, Loc.Language.Russian })
        {
            yield return SetLanguage(language);
            FindMisfits(window, $"{language}, souls", problems);
        }
        RequireFits(problems, "texts of the souls");
        SaveSlot.Current.SoulLevels = new List<int>();
        tabs.Open(0);
    }

    // ===== PLC-8, PLC-9 =====

    private static IEnumerator CheckPlaces()
    {
        yield return Alone("Settings"); // closes the rest
        s_desktop.Close(Window("Settings"));
        yield return SetScreen(Screens[1], 0.8f);
        Home();
        DesktopWindow window = Window("Place");
        RoundPlace shop = Place("Shop");
        var rows = window.GetComponentsInChildren<ShopRow>(true);
        var problems = new List<string>();
        var shown = new HashSet<string>();
        foreach (var language in new[] { Loc.Language.English, Loc.Language.Russian })
        {
            yield return SetLanguage(language);
            foreach (RoundPlace place in new[] { s_altar, shop })
                for (int seed = 0; seed < 12; seed++)
                {
                    // Three of four gifts and of six deals, fresh, used up and for free.
                    UnityEngine.Random.InitState(seed);
                    place.Setup(RoundLayout.MaxLength, seed % 3 == 1, _ => seed % 3 == 1 ? RoundPlace.DealLimit : 0, seed % 3 == 2);
                    place.Click();
                    window.Put(new Rect(window.Rect.position, Minimum(window)));
                    yield return null;
                    foreach (ShopRow row in rows) shown.Add($"{language} {row.Title.text}");
                    Require(window.gameObject.activeSelf && window.TitleBar.GetComponentInChildren<TMP_Text>().text == Loc.T(place == shop ? "Лавка" : "Алтарь"),
                        $"the window of {place.Type} is titled «{window.TitleBar.GetComponentInChildren<TMP_Text>().text}»");
                    RequireInside(window, "a click on a place");
                    FindMisfits(window, $"{language}, {place.Type}, seed {seed}", problems);
                }
        }
        Require(shown.Count >= 2 * (4 + 6), $"not every gift and deal was shown: {string.Join(" | ", shown)}");
        RequireFits(problems, "texts of the altar and the shop");

        Object.Destroy(shop.gameObject);
        yield return new WaitForSecondsRealtime(0.4f);
        Require(!window.gameObject.activeSelf, "the window stays after its place is gone");
        Object.Destroy(s_altar.gameObject);
        yield return SetScreen(Screens[0], 0f);
    }

    // ===== Upgrades =====

    private static IEnumerator CheckUpgrades()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        DesktopWindow window = Window("Upgrades");
        s_desktop.Open(window);
        yield return new WaitForSecondsRealtime(0.4f);

        var view = window.GetComponent<UpgradesWindow>();
        var canvas = window.GetComponentInChildren<UpgradeCanvas>();
        var links = window.GetComponentInChildren<UpgradeLinks>();
        var content = Field<RectTransform>(canvas, "_content");
        var row = Field<ShopRow>(view, "_row");
        var status = Field<TMP_Text>(view, "_status");
        UpgradeNodeView[] nodes = window.GetComponentsInChildren<UpgradeNodeView>();
        UpgradeNodeView Node(UpgradeType type) => nodes.First(node => node.name == type.ToString());
        string TitleOf(UpgradeType type) => Upgrades.Current.Tree.Nodes.First(node => node.Type == type).Title;
        Vector2 At(Component thing) => RectTransformUtility.WorldToScreenPoint(s_camera, thing.transform.position);
        Rect seen = In(s_desktop.transform, canvas.transform, ((RectTransform)canvas.transform).rect);
        bool IsSeen(UpgradeNodeView node) => Contains(seen, In(s_desktop.transform, node.transform, ((RectTransform)node.transform).rect));
        int LearntThreads() => Field<List<(Vector2 from, Vector2 to, float kind)>>(links, "_threads").Count(thread => thread.kind == 2f);

        // The whole tree at first
        Require(nodes.Length == Upgrades.Current.Tree.Nodes.Length && nodes.All(IsSeen), "the whole tree is not seen in the opened window");
        Require(nodes.All(node => node.State != UpgradeState.Learnt), "something is learnt in a new slot");
        float time = Shader.GetGlobalVector("_UpgradeView").w, scale = Time.timeScale;
        Time.timeScale = 0f;
        yield return new WaitForSecondsRealtime(0.1f);
        Require(Shader.GetGlobalVector("_UpgradeView").w > time, "the threads stand still in a pause");
        Time.timeScale = scale;

        // UPG-2, a drag that starts on a node belongs to the canvas
        Mouse(At(Node(UpgradeType.Thrift)), At(Node(UpgradeType.Thrift)));
        Require(row.Title.text == TitleOf(UpgradeType.Thrift), "a click does not choose a node");
        Vector2 before = content.anchoredPosition, from = At(Node(UpgradeType.OldMap));
        Mouse(from, from + new Vector2(60f, -44f) * s_canvas.scaleFactor);
        Require(Vector2.Distance(content.anchoredPosition, before + new Vector2(60f, -44f)) < 1.1f, $"the canvas was not carried: {before} to {content.anchoredPosition}");
        Require(row.Title.text == TitleOf(UpgradeType.Thrift), "a drag has chosen the node it started on");
        foreach (float notch in new[] { 1f, -1f }) // at the biggest and at the smallest scale
        {
            for (int i = 0; i < 12; i++) Wheel(ToScreen(window, window.Rect.center), notch);
            foreach (Vector2 away in new[] { new Vector2(9999f, 0f), new Vector2(-9999f, 0f), new Vector2(0f, 9999f), new Vector2(0f, -9999f), new Vector2(9999f, 9999f), new Vector2(-9999f, -9999f), new Vector2(9999f, -9999f), new Vector2(-9999f, 9999f) })
            {
                from = ToScreen(window, window.Rect.center);
                Mouse(from, from + away);
                Require(nodes.Any(node => seen.Overlaps(In(s_desktop.transform, node.transform, ((RectTransform)node.transform).rect))), $"the tree was carried away by {away} at {canvas.Scale}");
            }
        }

        // UPG-3
        var pointer = new Vector2(-70f, 40f);
        Vector2 Under() => content.InverseTransformPoint(canvas.transform.TransformPoint(pointer));
        s_desktop.Close(window);
        s_desktop.Open(window);
        while (Vector2.Distance(content.anchoredPosition, Vector2.zero) > 1f)
        {
            from = ToScreen(window, window.Rect.center);
            Vector2 left = content.anchoredPosition;
            Mouse(from, from - Vector2.ClampMagnitude(left, 100f) * s_canvas.scaleFactor);
            Require(content.anchoredPosition != left, "the canvas cannot be carried back");
        }
        for (int i = 0; i < 24; i++)
        {
            Vector2 point = Under();
            Wheel(RectTransformUtility.WorldToScreenPoint(s_camera, canvas.transform.TransformPoint(pointer)), i < 12 ? 1f : -1f);
            Require(canvas.Scale >= UpgradeCanvas.MinScale - Epsilon && canvas.Scale <= UpgradeCanvas.MaxScale + Epsilon, $"the wheel has left the limits: {canvas.Scale}");
            Require(Vector2.Distance(Under(), point) * canvas.Scale < 1.1f, $"the wheel does not hold the point under the pointer: {point} to {Under()} at {canvas.Scale}");
            if (i == 11) Require(Mathf.Approximately(canvas.Scale, UpgradeCanvas.MaxScale), $"the wheel does not reach the biggest scale: {canvas.Scale}");
        }
        Require(Mathf.Approximately(canvas.Scale, UpgradeCanvas.MinScale), $"the wheel does not reach the smallest scale: {canvas.Scale}");
        Vector2 kept = content.anchoredPosition;
        s_desktop.Close(window);
        s_desktop.Open(window);
        yield return null;
        Require(content.anchoredPosition == kept && Mathf.Approximately(canvas.Scale, UpgradeCanvas.MinScale), "the closed window has forgotten the view");

        // UPG-6, UPG-7, UPG-8
        Mouse(At(Node(UpgradeType.StrongHands)), At(Node(UpgradeType.StrongHands)));
        Require(!row.Buy.interactable && status.text.Contains(TitleOf(UpgradeType.DenseCardboard)), $"a closed node does not name the one before it: {status.text}");
        Mouse(At(Node(UpgradeType.DenseCardboard)), At(Node(UpgradeType.DenseCardboard)));
        Require(Node(UpgradeType.DenseCardboard).State == UpgradeState.Available && !row.Buy.interactable, "a node can be learnt without points");
        Require(Field<TMP_Text>(view, "_pointsPrice").color != Color.black, "the missing points are not red");
        SaveSlot.Current.Scholarship = 1000;
        foreach (ResourceType type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 1000);
        yield return new WaitForSecondsRealtime(0.4f);
        Require(Node(UpgradeType.DenseCardboard).State == UpgradeState.Affordable && row.Buy.interactable, "a node cannot be learnt when everything is enough");
        string caption = Field<TMP_Text>(s_desktop, "_upgradesLabel").text;
        Require(caption.Contains("(" + Upgrades.Current.Points + ")"), $"the icon does not count the points: {caption}");
        int points = Upgrades.Current.Points;
        Mouse(At(row.Buy), At(row.Buy));
        Require(Upgrades.Has(UpgradeType.DenseCardboard) && Upgrades.Current.Points == points - 1, "the button does not learn");
        Require(Node(UpgradeType.DenseCardboard).State == UpgradeState.Learnt && Node(UpgradeType.StrongHands).State == UpgradeState.Affordable && LearntThreads() == 1,
            $"the tree does not show what was learnt: {Node(UpgradeType.DenseCardboard).State}, {Node(UpgradeType.StrongHands).State}, {LearntThreads()} threads");
        Require(!row.Buy.interactable, "a learnt node can be learnt again");

        // UPG-13
        var tribes = window.GetComponentInChildren<TabStrip>();
        foreach (int tribe in new[] { 1, 2, 0 })
        {
            tribes.Open(tribe);
            yield return null;
            Require(Field<GameObject>(view, "_tree").activeSelf == (tribe == 0) && Field<GameObject>(view, "_asleep").activeSelf == (tribe != 0) && row.gameObject.activeSelf == (tribe == 0), $"tab {tribe} shows a wrong tribe");
        }

        yield return CheckUpgradeTexts(window, view, row, status, nodes);

        // UPG-15
        var messages = Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);
        messages.Show(new MessageBox.Message { Title = "1", Text = "2" });
        view.TryLeave();
        Require(window.gameObject.activeSelf, "Escape closes the window under a message");
        messages.Answer(true);
        var building = CameraManager.Instance.GetComponent<GameModes.BuilderMode>();
        building.Begin(DungeonMaster.Current.PlanOf(MachineType.Grinder));
        view.TryLeave();
        Require(building.enabled && window.gameObject.activeSelf, "Escape closes the window while a machine is being placed");
        building.Cancel();
        view.TryLeave();
        Require(!window.gameObject.activeSelf, "Escape does not close the window");
        s_desktop.Open(window);
        Mouse(At(window.CloseButton), At(window.CloseButton));
        Require(!window.gameObject.activeSelf, "the cross does not close the window");
    }

    /// <summary>Every text about every node has enough room in the smallest window.</summary>
    private static IEnumerator CheckUpgradeTexts(DesktopWindow window, UpgradesWindow view, ShopRow row, TMP_Text status, UpgradeNodeView[] nodes)
    {
        window.Put(new Rect(window.Rect.position, Minimum(window)));
        var level = Field<TMP_Text>(view, "_level");
        var helpers = Field<TMP_Text>(view, "_points");
        var track = (RectTransform)Field<RectTransform>(view, "_bar").parent;
        var problems = new List<string>();
        void Fits(TMP_Text text, float width, float height, string where)
        {
            Vector2 needs = text.GetPreferredValues(text.text, text.rectTransform.rect.width, 0f);
            if (needs.x > width + 1f || needs.y > height + 1f) problems.Add($"{where}: \"{text.text}\" needs {needs}, has {width}x{height}");
        }

        foreach (var language in new[] { Loc.Language.Russian, Loc.Language.English })
        {
            GameSettings.Current.Language = language;
            GameSettings.Save();
            yield return new WaitForSecondsRealtime(0.3f);
            Rect frame = ((RectTransform)window.transform).rect;
            Rect bar = In(window.transform, track, track.rect);
            Fits(level, bar.xMin - frame.xMin - 11f, 13f, language + ", level");
            Fits(helpers, frame.xMax - bar.xMax - 11f, 13f, language + ", points");
            foreach (UpgradeNodeView node in nodes)
            {
                node.GetComponent<Button>().onClick.Invoke();
                foreach (TMP_Text text in new[] { row.Title, row.Details, status }) Fits(text, text.rectTransform.rect.width, text.rectTransform.rect.height, $"{language}, {node.name}");
            }
        }

        GameSettings.Current.Language = Loc.Language.Russian;
        GameSettings.Save();
        Require(problems.Count == 0, "texts of the upgrades do not fit:\n" + string.Join("\n", problems));
    }

    private static bool Contains(Rect area, Rect rect) => rect.xMin >= area.xMin - 1f && rect.xMax <= area.xMax + 1f && rect.yMin >= area.yMin - 1f && rect.yMax <= area.yMax + 1f;

    /// <summary>One notch of the wheel over a point of the screen, the thing on the top gets it.</summary>
    private static void Wheel(Vector2 at, float notch)
    {
        Render();
        var pointer = new PointerEventData(EventSystem.current) { position = at, scrollDelta = new Vector2(0f, notch) };
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(pointer, hits);
        Require(hits.Count > 0, $"nothing under the pointer at {at}");
        pointer.pointerCurrentRaycast = hits[0];
        ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, ExecuteEvents.scrollHandler);
    }

    // ===== The window «Поведение» =====

    private static DesktopWindow Behavior => Window("Behavior");
    private static GroupRow[] GroupRows => Behavior.GetComponentsInChildren<GroupRow>();
    private static string RoleName(CharacterRoleType role) => Loc.T(CharacterSpawner.Instance.GetRole(role).Title);
    private static string NodeName(UpgradeType type) => Loc.T(Upgrades.Current.Tree.Nodes.First(node => node.Type == type).Title);
    private static string Hint(GroupRow row) => Field<TMP_Text>(row, "_hint") is var hint && hint.gameObject.activeSelf ? hint.text : null;
    private static string Activity(GroupRow row) => Field<TMP_Text>(row, "_activity").text;
    private static string Choice(GroupRow row) => row.Choice.GetComponentInChildren<TMP_Text>().text;

    /// <summary>The row of a group: the first one of a role is «Роль: N», the others are «Роль, группа 2: N».</summary>
    private static GroupRow Row(CharacterRoleType role, int group = 1) =>
        GroupRows.FirstOrDefault(row => row.Title.text.StartsWith(group == 1 ? RoleName(role) + ":" : Loc.F("{0}, группа {1}: {2}", RoleName(role), group, "")));

    private static SaveSlot Stored()
    {
        SaveSlot.Flush();
        return JsonUtility.FromJson<SaveSlot>(File.ReadAllText(Path.Combine(Application.persistentDataPath, $"slot{CheckSlot + 1}.json"))); // the disk, not the memory
    }

    private static TribeGroup StoredGroup(CharacterRoleType role, int group = 1) => Stored().Groups.Where(stored => stored.Role == role).ElementAt(group - 1);

    private static void Click(Component thing)
    {
        var rect = (RectTransform)thing.transform;
        Vector2 at = RectTransformUtility.WorldToScreenPoint(s_camera, rect.TransformPoint(rect.rect.center));
        Mouse(at, at);
    }

    /// <summary>Opens the list of works of a row with the mouse and gives its commands.</summary>
    private static IEnumerator Choose(GroupRow row, string caption, bool isKnown = true)
    {
        Click(row.Choice);
        yield return null;
        var menu = Field<PopupMenu>(Behavior.GetComponent<BehaviorWindow>(), "_menu");
        Button command = Field<RectTransform>(menu, "_list").GetComponentsInChildren<Button>().FirstOrDefault(button => button.name == caption);
        Require(menu.IsOpen && command, $"the list of works has no «{caption}»");
        Require(command.interactable == isKnown, $"«{caption}» is {(command.interactable ? "not grey" : "grey")}");
        Click(command);
        if (menu.IsOpen) menu.Close();
        yield return new WaitForSecondsRealtime(0.4f);
    }

    /// <summary>Every text of the window has room when it is smallest, on both languages.</summary>
    private static IEnumerator CheckGroupTexts(string state)
    {
        var view = Behavior.GetComponent<BehaviorWindow>();
        if (Behavior.IsMaximised) Behavior.ToggleMaximised();
        Behavior.Put(new Rect(Behavior.Rect.position, Minimum(Behavior)));
        var problems = new List<string>();
        foreach (var language in new[] { Loc.Language.Russian, Loc.Language.English })
        {
            yield return SetLanguage(language);
            view.enabled = false;
            // A long but ordinary mix of what the units of a group do.
            foreach (GroupRow row in GroupRows)
                Field<TMP_Text>(row, "_activity").text = string.Join(", ", Loc.F("осматривают стены: {0}", 12), Loc.F("под управлением: {0}", 1), Loc.F("без места у стола: {0}", 12));
            yield return null;
            FindMisfits(Behavior, $"{language}, {state}", problems);
            view.enabled = true;
        }

        yield return SetLanguage(Loc.Language.Russian);
        RequireFits(problems, "texts of the behaviour");
        Behavior.ToggleMaximised(); // all rows are seen again
        yield return new WaitForSecondsRealtime(0.4f);
    }

    private static IEnumerator OpenBehavior()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        foreach (DesktopWindow other in Windows) s_desktop.Close(other);
        Click(Launchers.First(launcher => launcher.window == Behavior && launcher.button.GetComponent<DesktopIcon>()).button);
        Require(Behavior.gameObject.activeSelf, "the icon does not open the window of the behaviour");
        Behavior.ToggleMaximised();
        yield return new WaitForSecondsRealtime(0.4f);
    }

    // BHV-1…BHV-5, UI-17. Runs while no node of the automation is learnt.
    private static IEnumerator CheckBehavior()
    {
        const CharacterRoleType worker = CharacterRoleType.Worker, warrior = CharacterRoleType.Warrior, scientist = CharacterRoleType.Scientist;
        yield return OpenBehavior();
        Require(!Upgrades.Has(UpgradeType.AutomationPanel) && !Upgrades.Has(UpgradeType.AutoGather), "the step needs a tree without the automation");

        // One group for every role that is alive, in the order of the roles, with its defaults.
        string Titles() => string.Join(" | ", GroupRows.Select(row => row.Title.text));
        string expected = string.Join(" | ", Loc.F("{0}: {1}", RoleName(warrior), 1), Loc.F("{0}: {1}", RoleName(worker), 12), Loc.F("{0}: {1}", RoleName(scientist), 6));
        Require(Titles() == expected, $"the rows are {Titles()} instead of {expected}");
        foreach (var (role, work, flees) in new[] { (warrior, "Всех, кроме босса", true), (worker, "Любой ресурс", false), (scientist, "Работать у стола", true) })
        {
            GroupRow row = Row(role);
            Require(Choice(row) == Loc.T(work) && row.Flees.isOn == flees && Activity(row) != "", $"the new group of {role}: {Choice(row)}, flees {row.Flees.isOn}, {Activity(row)}");
            Require(row.NewGroup.gameObject.activeSelf && !row.Take.gameObject.activeSelf && !row.GiveBack.gameObject.activeSelf && !row.Remove.gameObject.activeSelf, $"the first group of {role} has other buttons");
        }

        // BHV-2, what is missing
        string notLearnt = Loc.F("изучите «{0}» в дереве улучшений", NodeName(UpgradeType.AutoGather));
        Require(Hint(Row(worker)) == notLearnt, $"the workers without their node: {Hint(Row(worker))}");
        List<MachineType> blueprints = SaveSlot.Current.Blueprints.ToList();
        SaveSlot.Current.Blueprints.Remove(MachineType.ScholarTable);
        yield return new WaitForSecondsRealtime(0.4f);
        Require(Hint(Row(scientist)) == Loc.T("чертёж стола лежит в подземелье"), $"no blueprint of the table: {Hint(Row(scientist))}");
        yield return CheckGroupTexts("no blueprint");
        SaveSlot.Current.Blueprints = blueprints;
        yield return new WaitForSecondsRealtime(0.4f);
        Require(Hint(Row(scientist)) == Loc.T("стол ставится в окне данж-мастера, вкладка «Станки»"), $"no table: {Hint(Row(scientist))}");
        Require(Activity(Row(scientist)).Contains(Loc.F("без места у стола: {0}", 6)), $"6 scientists and no table: {Activity(Row(scientist))}");

        // A small table seats one (ECO-16).
        foreach (ResourceType type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 1000);
        Vector2Int cell = (from y in Enumerable.Range(0, BaseGrid.Size.y)
                           from x in Enumerable.Range(0, BaseGrid.Size.x)
                           select new Vector2Int(x, y)).First(free => BaseGrid.Check(free, 2) == BaseGrid.Place.Free);
        Require(ScholarTables.Current.TryBuild(cell), $"no table at {cell}");
        yield return Until(() => Activity(Row(scientist)).Contains(Loc.F("без места у стола: {0}", 5)), 5f, () => $"one table for 6 scientists: {Activity(Row(scientist))}");
        Require(Hint(Row(scientist)) == null, $"a hint with a table standing: {Hint(Row(scientist))}");

        // BHV-4, BHV-5: groups with the mouse
        Click(Row(worker).NewGroup);
        yield return new WaitForSecondsRealtime(0.4f);
        GroupRow second = Row(worker, 2);
        Require(second && GroupRows.Length == 4 && GroupRows[2] == second, $"the new group: {Titles()}");
        TribeGroup added = StoredGroup(worker, 2);
        Require(second.Title.text == Loc.F("{0}, группа {1}: {2}", RoleName(worker), 2, 0) && added.Work == TribeWork.AnyResource && !added.Flees, $"the new group is not empty or not default: {second.Title.text}, {added.Work}, {added.Flees}");
        Require(!second.NewGroup.gameObject.activeSelf && second.Take.interactable && !second.GiveBack.interactable && second.Remove.gameObject.activeSelf, "the buttons of an empty group");

        int InSecond() => Stored() is var slot ? slot.SquadGroups.Count(number => slot.Groups[number].Role == worker && slot.Groups.Take(number).Any(group => group.Role == worker)) : 0;
        foreach (var (plus, count) in new[] { (true, 1), (true, 2), (false, 1) })
        {
            Click(plus ? Row(worker, 2).Take : Row(worker, 2).GiveBack);
            yield return new WaitForSecondsRealtime(0.4f);
            Require(Row(worker, 2).Title.text == Loc.F("{0}, группа {1}: {2}", RoleName(worker), 2, count) && Row(worker).Title.text == Loc.F("{0}: {1}", RoleName(worker), 12 - count) && InSecond() == count,
                $"after {(plus ? "+" : "−")}: {Titles()}, {InSecond()} in the slot");
        }

        yield return Choose(Row(worker, 2), Loc.T("Железо"));
        Require(Choice(Row(worker, 2)) == Loc.T("Железо") && StoredGroup(worker, 2).Work == TribeWork.Iron && StoredGroup(worker).Work == TribeWork.AnyResource,
            $"the chosen iron: {Choice(Row(worker, 2))}, {StoredGroup(worker, 2).Work}");
        foreach (bool flees in new[] { true, false })
        {
            Click(Row(worker, 2).Flees.targetGraphic);
            yield return new WaitForSecondsRealtime(0.4f);
            Require(Row(worker, 2).Flees.isOn == flees && StoredGroup(worker, 2).Flees == flees && !StoredGroup(worker).Flees, $"a click has not switched «Убегать из боя» to {flees}");
        }
        yield return CheckGroupTexts("two groups");

        Click(Row(worker, 2).Remove);
        yield return new WaitForSecondsRealtime(0.4f);
        Require(Titles() == expected && InSecond() == 0 && Stored().Groups.Count(group => group.Role == worker) == 1, $"the removed group: {Titles()}, {InSecond()} in the slot");

        // BHV-9: the fight with the boss has to be learnt.
        string withBoss = Loc.F("{0} — изучите «{1}»", Loc.T("Всех и босса"), NodeName(UpgradeType.AutoBoss));
        yield return Choose(Row(warrior), withBoss, false);
        Require(Choice(Row(warrior)) == Loc.T("Всех, кроме босса") && StoredGroup(warrior).Work == TribeWork.ExceptBoss, $"a grey work was chosen: {StoredGroup(warrior).Work}");
        Behavior.ToggleMaximised();
    }

    // BHV-2, BHV-9 with the automation learnt.
    private static IEnumerator CheckBehaviorWithAutomation()
    {
        yield return OpenBehavior();
        foreach (var (role, type) in new[] { (CharacterRoleType.Worker, UpgradeType.AutoGather), (CharacterRoleType.Warrior, UpgradeType.AutoFight) })
        {
            Automation.Set(type, false);
            yield return new WaitForSecondsRealtime(0.4f);
            string off = Loc.F("включите «{0}» в окне «Автоматизация»", Loc.T(AutomationWindow.NameOf(type)));
            Require(Hint(Row(role)) == off, $"{type} is off: {Hint(Row(role))}");
            yield return CheckGroupTexts(type + " is off");
            Automation.Set(type, true);
            yield return new WaitForSecondsRealtime(0.4f);
            Require(Hint(Row(role)) == null, $"{type} is on: {Hint(Row(role))}");
        }

        Learn(UpgradeType.AutoBoss);
        yield return Choose(Row(CharacterRoleType.Warrior), Loc.T("Всех и босса"));
        Require(StoredGroup(CharacterRoleType.Warrior).Work == TribeWork.WithBoss, $"the boss was not chosen: {StoredGroup(CharacterRoleType.Warrior).Work}");
        Behavior.ToggleMaximised();
    }

    private static void Learn(UpgradeType type)
    {
        UpgradeTree.Node node = Upgrades.Current.Tree.Nodes.First(candidate => candidate.Type == type);
        foreach (UpgradeTree.Node before in Upgrades.Current.Missing(node).ToArray()) Learn(before.Type);
        Require(Upgrades.Has(type) || Upgrades.Current.TryLearn(node), $"{type} cannot be learnt");
    }

    // ===== Automation =====

    private static IEnumerator CheckAutomation()
    {
        yield return SetScreen(Screens[0], 0f);
        Home();
        foreach (DesktopWindow other in Windows) s_desktop.Close(other);
        DesktopWindow window = Window("Automation");
        var view = window.GetComponent<AutomationWindow>();
        GameObject icon = s_desktop.transform.Find("Icons/Автоматизация Icon").gameObject;
        Toggle Switch(UpgradeType type) => window.transform.Find("Page/Rows/" + type).GetComponent<Toggle>();
        TMP_Text Status(UpgradeType type) => window.transform.Find("Page/Rows/" + type + " Status").GetComponent<TMP_Text>();
        bool Saved(UpgradeType type) => Stored().Automation.Contains(type.ToString());
        void RequireClosed(UpgradeType type) => Require(!Switch(type).interactable && !Switch(type).isOn && Status(type).text == Loc.T("изучите в дереве улучшений"),
            $"the row {type} of a node that is not learnt is not grey: {Switch(type).interactable}, {Switch(type).isOn}, {Status(type).text}");

        // AUT-1, AUT-2: nothing before the node
        string rows = string.Join(", ", window.GetComponentsInChildren<Toggle>(true).Select(toggle => toggle.name));
        Require(window.GetComponentsInChildren<Toggle>(true).Length == 5 && Switch(UpgradeType.AutoRound), $"BHV-13, ACR-1: the window has five rows: {rows}");
        Require(!icon.activeSelf, "the icon of the automation is there before its node");
        s_desktop.Open(window);
        yield return new WaitForSecondsRealtime(0.4f);
        foreach (UpgradeType type in Automation.Switches)
        {
            RequireClosed(type);
            Click(Switch(type).targetGraphic);
            Require(!Switch(type).isOn && !Saved(type), $"a grey switch can be pressed: {type}");
        }
        s_desktop.Close(window);

        SaveSlot.Current.Scholarship = 100000;
        foreach (ResourceType type in Price.Types) CollectedResourcesManager.Instance.AddResource(type, 100000);
        Learn(UpgradeType.AutomationPanel);
        yield return new WaitForSecondsRealtime(0.4f);
        Require(icon.activeSelf, "the learnt panel does not show its icon");
        Click(icon.transform);
        Require(window.gameObject.activeSelf, "a click on the icon does not open the automation");
        yield return new WaitForSecondsRealtime(0.4f);
        UpgradeType scouts = UpgradeType.AutomationPanel;
        Require(Switch(scouts).interactable && Switch(scouts).isOn, "the scouts are not switched on by their node");
        foreach (UpgradeType type in Automation.Switches.Skip(1)) RequireClosed(type);
        Require(Status(scouts).text == Loc.T("таких юнитов нет"), $"a tribe without scouts: {Status(scouts).text}");

        // AUT-3: the mouse switches, the slot remembers
        foreach (bool isOn in new[] { false, true })
        {
            Click(Switch(scouts).targetGraphic);
            Require(Switch(scouts).isOn == isOn && Automation.IsOn(scouts) == isOn && Saved(scouts) == isOn, $"a click has not switched the scouts to {isOn}");
        }

        foreach (UpgradeType type in Automation.Switches) Learn(type);
        yield return new WaitForSecondsRealtime(0.4f);
        foreach (UpgradeType type in Automation.Switches)
            Require(Switch(type).interactable && Switch(type).isOn == (type != UpgradeType.AutoRound), $"{type} after the whole branch: {Switch(type).interactable}, {Switch(type).isOn}");
        Require(!Saved(UpgradeType.AutoRound) && Status(UpgradeType.AutoRound).text == Loc.T("кон начинаете вы"), $"ACR-1: the rounds by themselves: {Status(UpgradeType.AutoRound).text}");
        int workers = Automation.UnitsOf(UpgradeType.AutoGather).Count();
        Require(workers > 0 && Status(UpgradeType.AutoGather).text == Loc.F("ждут: {0}", workers), $"{workers} waiting workers are told as: {Status(UpgradeType.AutoGather).text}");
        Automation.UnitsOf(UpgradeType.AutoGather).First().GetComponent<CharacterProvider>().TakeControl();
        yield return new WaitForSecondsRealtime(0.4f);
        Require(Status(UpgradeType.AutoGather).text.StartsWith(Loc.F("под управлением: {0}", 1)), $"a worker under direct control is told as: {Status(UpgradeType.AutoGather).text}");
        CameraManager.Instance.ToggleMode();

        // The window shows a switch turned elsewhere.
        foreach (bool isOn in new[] { false, true })
        {
            Automation.Set(UpgradeType.AutoFight, isOn);
            yield return new WaitForSecondsRealtime(0.4f);
            Require(Switch(UpgradeType.AutoFight).isOn == isOn, $"the window does not show a switch turned {(isOn ? "on" : "off")} elsewhere");
        }

        // Texts in the smallest window, with a long but ordinary mix of what the units do.
        window.Put(new Rect(window.Rect.position, Minimum(window)));
        var problems = new List<string>();
        foreach (var language in new[] { Loc.Language.Russian, Loc.Language.English })
        {
            yield return SetLanguage(language);
            view.enabled = false;
            foreach (UpgradeType type in Automation.Switches)
                Status(type).text = string.Join(", ", Loc.F("разведывают: {0}", 12), Loc.F("возвращаются: {0}", 12), Loc.F("под управлением: {0}", 1), Loc.F("ждут: {0}", 12));
            FindMisfits(window, $"{language}, automation", problems);
            view.enabled = true;
        }
        yield return SetLanguage(Loc.Language.Russian);
        RequireFits(problems, "texts of the automation");

        yield return CheckIcons(); // with the new icon
    }

    // ===== Message box =====

    private static void CheckMessageBox()
    {
        var messages = Object.FindFirstObjectByType<MessageBox>(FindObjectsInactive.Include);
        var box = Field<DesktopWindow>(messages, "_window");
        for (int i = 0; i < 2; i++)
        {
            messages.Show(new MessageBox.Message { Title = "1", Text = "2" });
            Require(Vector2.Distance(box.Rect.center, box.Area.center) <= 1f, $"the message box is not in the middle: {box.Rect} in {box.Area}");
            Render();
            Pull(box, 0, 0, new Vector2(120f, 60f));
            Require(Vector2.Distance(box.Rect.center, box.Area.center) > 50f, "the message box cannot be moved");
            messages.Answer(true);
        }
        Require(!GameSettings.TryGetPlace(box.name, out _), "the place of the message box is remembered");
    }
}
