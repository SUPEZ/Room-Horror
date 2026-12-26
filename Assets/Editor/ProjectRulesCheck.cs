using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>Quick checks of the project rules that are easy to forget. They read the assets only and take a few seconds.</summary>
public static class ProjectRulesCheck
{
    private const string LitShader = "Shader Graphs/Character Lit Shader";
    private const string NormalMap = "_NormalMap";
    private const string Table = "Assets/Scripts/Settings/Loc.English.cs";
    private const string DesktopPrefab = "Assets/Prefabs/UI/Desktop.prefab";
    private const string SpriteSet = "Assets/ScriptableObjects/ResourceInitialSpriteSet.asset";
    private const string Sounds = "Assets/ScriptableObjects/Resources/SoundTable.asset";

    [MenuItem("Tools/Room Horror/Check Project Rules")]
    public static void Run()
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        CheckTranslation(problems, warnings);
        CheckWindows(problems);
        CheckWorldSprites(problems, warnings);
        CheckPixelDensity(problems);
        CheckClips(problems);
        CheckSpriteShader(problems);
        CheckGloss(problems);
        CheckUpgrades(problems);
        CheckSounds(problems);

        foreach (string warning in warnings) Debug.LogWarning($"[ProjectRulesCheck] {warning}");
        foreach (string problem in problems.Distinct()) Debug.LogError($"[ProjectRulesCheck] {problem}");
        if (problems.Count == 0) Debug.Log("[ProjectRulesCheck] passed");
        if (Application.isBatchMode) EditorApplication.Exit(problems.Count == 0 ? 0 : 1);
    }

    // ===== Translation =====

    private static void CheckTranslation(List<string> problems, List<string> warnings)
    {
        var used = new HashSet<string>();
        var needed = new Dictionary<string, string>(); // Russian text -> the first place it was seen at

        foreach (string path in Files("Assets/Scripts", "*.cs").Where(path => path != Table))
            foreach (CodeText literal in Literals(File.ReadAllText(path)))
            {
                used.Add(literal.Text);
                if (literal.ForDeveloper || !IsRussian(literal.Text)) continue;
                if (literal.Interpolated) problems.Add($"{path}:{literal.Line}: \"{literal.Text}\" is inside $\"…\", it cannot be translated: use Loc.F with {{0}}");
                else if (!needed.ContainsKey(literal.Text)) needed.Add(literal.Text, $"{path}:{literal.Line}");
            }

        // Texts of prefabs, assets and the scene. They are read as YAML, the scene is not opened.
        var assets = Files("Assets/Prefabs", "*.prefab").Concat(Files("Assets/ScriptableObjects", "*.asset")).Append("Assets/Scenes/MainHideoutScene3D.unity");
        foreach (string path in assets)
            foreach ((string field, string text) in YamlTexts(File.ReadAllText(path)))
            {
                used.Add(text);
                // Names of objects are for the developer.
                if (field != "m_Name" && IsRussian(text) && !needed.ContainsKey(text)) needed.Add(text, $"{path}, field {field}");
            }

        var english = (Dictionary<string, string>)typeof(Loc).GetField("English", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        foreach (var text in needed)
            if (!Loc.HasEnglish(text.Key)) problems.Add($"{text.Value}: no English for \"{Short(text.Key)}\", add the pair to {Table}");

        foreach (var pair in english)
        {
            if (Placeholders(pair.Key) != Placeholders(pair.Value)) problems.Add($"{Table}: \"{Short(pair.Key)}\" and its English have different {{0}} places");
            if (!used.Contains(pair.Key)) warnings.Add($"{Table}: nothing uses the pair \"{Short(pair.Key)}\"");
        }
    }

    private static IEnumerable<string> Files(string folder, string pattern) =>
        Directory.GetFiles(folder, pattern, SearchOption.AllDirectories).Select(path => path.Replace('\\', '/'));

    private static bool IsRussian(string text) => Regex.IsMatch(text, "[А-Яа-яЁё]");

    private static string Placeholders(string text) =>
        string.Join(" ", Regex.Matches(text, @"(?<!\{)\{(\d+)").Cast<Match>().Select(match => match.Groups[1].Value).Distinct().OrderBy(number => number));

    private static string Short(string text) => (text.Length > 60 ? text.Substring(0, 60) + "…" : text).Replace("\n", "\\n");

    private static IEnumerable<(string field, string text)> YamlTexts(string yaml)
    {
        string property = null;
        foreach (Match match in Regex.Matches(yaml, @"^[ \t]*(?:- )?(?:(propertyPath): (\S+)|(?:([\w ]+):[ \t]+)?""((?:\\[\s\S]|[^""\\])*)"")", RegexOptions.Multiline))
        {
            if (match.Groups[1].Success)
            {
                property = match.Groups[2].Value;
                continue;
            }

            string field = match.Groups[3].Value;
            if (field == "value") field = property ?? field; // an override of a prefab instance
            // Unity breaks long strings: a backslash at the end joins the lines, without it the break is a space.
            string text = Regex.Replace(match.Groups[4].Value, @"\\\r?\n[ \t]*", "");
            text = Regex.Replace(text, @"\r?\n[ \t]*", " ");
            yield return (field, Regex.Unescape(text));
        }
    }

    private struct CodeText
    {
        public string Text;
        public int Line;
        public bool Interpolated;
        /// <summary>A tooltip, a menu path or a log: the player does not see it.</summary>
        public bool ForDeveloper;
    }

    /// <summary>String literals of C# code, the ones joined with + are one text.</summary>
    private static List<CodeText> Literals(string code)
    {
        var found = new List<CodeText>();
        int at = 0;
        ScanCode(code, ref at, false, false, found);
        return found;
    }

    /// <param name="hole">The code is inside {…} of an interpolated string and ends at its brace.</param>
    private static void ScanCode(string code, ref int at, bool hole, bool forDeveloper, List<CodeText> found)
    {
        var calls = new Stack<bool>();
        int braces = 0, last = -1;
        bool joins = false; // only spaces, comments and one + since the last literal
        while (at < code.Length)
        {
            char c = code[at];
            char next = at + 1 < code.Length ? code[at + 1] : '\0';
            if (c == '/' && next == '/')
            {
                while (at < code.Length && code[at] != '\n') at++;
            }
            else if (c == '/' && next == '*')
            {
                int end = code.IndexOf("*/", at + 2, StringComparison.Ordinal);
                at = end < 0 ? code.Length : end + 2;
            }
            else if (c == '"' || ((c == '$' || c == '@') && (next == '"' || next == '$' || next == '@')))
            {
                int line = code.Take(at).Count(symbol => symbol == '\n') + 1;
                bool quiet = forDeveloper || calls.Contains(true);
                string text = ReadString(code, ref at, quiet, found, out bool interpolated);
                if (joins && last >= 0)
                {
                    CodeText first = found[last];
                    first.Text += text;
                    first.Interpolated |= interpolated;
                    found[last] = first;
                }
                else
                {
                    last = found.Count;
                    found.Add(new CodeText { Text = text, Line = line, Interpolated = interpolated, ForDeveloper = quiet });
                }
                joins = false;
            }
            else if (c == '\'')
            {
                at++;
                while (at < code.Length && code[at] != '\'') at += code[at] == '\\' ? 2 : 1;
                at++;
                last = -1;
            }
            else
            {
                if (c == '(')
                {
                    string before = code.Substring(Math.Max(0, at - 60), Math.Min(at, 60));
                    calls.Push(Regex.IsMatch(before, @"(\bDebug\.Log\w*|\b(Tooltip|Header|MenuItem|AddComponentMenu|CreateAssetMenu|ContextMenu))\s*$"));
                }
                else if (c == ')' && calls.Count > 0) calls.Pop();
                else if (c == '{') braces++;
                else if (c == '}')
                {
                    if (hole && braces == 0) return;
                    braces--;
                }

                if (c == '+' && last >= 0 && !joins) joins = true;
                else if (!char.IsWhiteSpace(c)) { last = -1; joins = false; }
                at++;
            }
        }
    }

    private static string ReadString(string code, ref int at, bool forDeveloper, List<CodeText> found, out bool interpolated)
    {
        bool verbatim = false;
        interpolated = false;
        for (; code[at] != '"'; at++)
        {
            if (code[at] == '@') verbatim = true;
            else interpolated = true;
        }

        var text = new StringBuilder();
        for (at++; at < code.Length; at++)
        {
            char c = code[at];
            char next = at + 1 < code.Length ? code[at + 1] : '\0';
            if (c == '"')
            {
                if (!verbatim || next != '"') break;
                text.Append('"');
                at++;
            }
            else if (c == '\\' && !verbatim)
            {
                text.Append(next == 'n' ? '\n' : next == 't' ? '\t' : next == 'r' ? '\r' : next);
                at++;
            }
            else if (interpolated && (c == '{' || c == '}') && next == c)
            {
                text.Append(c);
                at++;
            }
            else if (interpolated && c == '{')
            {
                at++;
                ScanCode(code, ref at, true, forDeveloper, found);
                text.Append("{}");
            }
            else text.Append(c);
        }

        at++;
        return text.ToString();
    }

    // ===== Windows =====

    /// <summary>Every window and icon fits every screen at every interface size and cannot be left outside of it.</summary>
    private static void CheckWindows(List<string> problems)
    {
        var desktop = AssetDatabase.LoadAssetAtPath<GameObject>(DesktopPrefab);
        var screens = new[] { new Vector2(1280, 720), new Vector2(1600, 900), new Vector2(1920, 1080), new Vector2(2560, 1080), new Vector2(3840, 2160) };
        var sizes = new[] { 0f, 0.1f, 0.33f, 0.5f, 0.8f };
        var wild = new[] { -100000f, -1f, 0f, 250f, 100000f };

        foreach (DesktopItem item in desktop.GetComponentsInChildren<DesktopItem>(true))
        {
            var data = new SerializedObject(item);
            Vector2 minimum = data.FindProperty("_minimumSize").vector2Value;
            var home = (ScreenPlace)data.FindProperty("_home").boxedValue;
            Vector2 smallest = minimum == Vector2.zero ? home.Size : minimum; // icons have no minimum, their size never changes
            var failed = new List<string>();

            foreach (Vector2 screen in screens)
                foreach (float size in sizes)
                {
                    Vector2 area = SizeOn((RectTransform)item.transform.parent, desktop.transform, screen / Desktop.ScaleFor(screen, size));
                    string place = $"{screen.x}x{screen.y} at {size:P0}";
                    if (smallest.x <= 0f || smallest.y <= 0f || smallest.x > area.x || smallest.y > area.y)
                    {
                        failed.Add($"{place} (needs {smallest.x}x{smallest.y}, has {area.x:0}x{area.y:0})");
                        continue;
                    }

                    var bounds = new Rect(-area / 2f, area);
                    bool inside = Inside(home.Fit(bounds, minimum), bounds);
                    foreach (float x in wild)
                        foreach (float y in wild)
                        {
                            var stored = new ScreenPlace { Right = x > 0f, Top = y > 0f, Gap = new Vector2(x, y), Size = new Vector2(Mathf.Abs(y), Mathf.Abs(x)) };
                            Rect fitted = stored.Fit(bounds, minimum);
                            inside &= Inside(fitted, bounds) && Inside(ScreenPlace.Clamp(new Rect(new Vector2(x, y), fitted.size), bounds), bounds);
                        }
                    if (!inside) failed.Add($"{place} (ScreenPlace leaves it outside)");
                }

            if (failed.Count > 0)
                problems.Add($"{DesktopPrefab}, {item.name}: does not fit the screen, lower its minimum size. {failed.Count} cases, the first: {failed[0]}");
        }
    }

    private static Vector2 SizeOn(RectTransform item, Transform desktop, Vector2 canvas) => item == desktop
        ? canvas
        : Vector2.Scale(SizeOn((RectTransform)item.parent, desktop, canvas), item.anchorMax - item.anchorMin) + item.sizeDelta;

    private static bool Inside(Rect rect, Rect area) =>
        rect.xMin >= area.xMin - 0.01f && rect.yMin >= area.yMin - 0.01f && rect.xMax <= area.xMax + 0.01f && rect.yMax <= area.yMax + 0.01f;

    // ===== Sprites =====

    /// <summary>Everything drawn in the world answers the light: a lit material and a normal map. Shining parts and shadows are the exception.</summary>
    private static void CheckWorldSprites(List<string> problems, List<string> warnings)
    {
        foreach ((string path, GameObject prefab) in WorldPrefabs())
        {
            foreach (SpriteRenderer sprite in prefab.GetComponentsInChildren<SpriteRenderer>(true))
            {
                string place = $"{path}, {sprite.name}";
                for (Transform part = sprite.transform; part; part = part.parent)
                    if (part.localScale.x < 0f || part.localScale.y < 0f || part.localScale.z < 0f)
                        problems.Add($"{path}, {part.name}: negative scale turns the light upside down, use SpriteRenderer.flipX");

                if (sprite.sharedMaterial != null && sprite.sharedMaterial.name == "GlowMat") continue;
                if (sprite.shadowCastingMode == ShadowCastingMode.ShadowsOnly || sprite.name.Contains("Shadow")) continue;
                string shader = sprite.sharedMaterial != null ? sprite.sharedMaterial.shader.name : "none";
                if (shader != LitShader) problems.Add($"{place}: the material does not answer the light (shader {shader}), set CharacterLitMat");
                if (sprite.sprite == null) continue;
                // A white square of a Unity package cannot get a normal map, it waits for a real picture.
                if (AssetDatabase.GetAssetPath(sprite.sprite).StartsWith("Packages/")) warnings.Add($"{place}: still has the placeholder picture {sprite.sprite.name}");
                else RequireNormalMap(sprite.sprite, place, problems);
            }

            // Scripts take the first renderer of a prefab for its picture, so the shadow has to come after it.
            Transform shadow = prefab.transform.Find("Ground Shadow");
            bool isDrawn = prefab.GetComponentsInChildren<SpriteRenderer>(true).Any(part => part.sprite && !AssetDatabase.GetAssetPath(part.sprite).StartsWith("Packages/"));
            bool stands = isDrawn && (prefab.GetComponent<BaseBuilding>() || prefab.GetComponent<GameResources.ResourceNode>() || prefab.GetComponent<DungeonMaster>() || prefab.GetComponent<CharacterRoleProfile>());
            if (stands && !shadow) problems.Add($"{path}: stands on the floor without a shadow, copy Ground Shadow from Assets/Prefabs/DungeonMasters/Machine.prefab");
            if (shadow && prefab.GetComponentInChildren<SpriteRenderer>(true).transform.IsChildOf(shadow)) problems.Add($"{path}: Ground Shadow has to be the last child");
            // Both are transparent and nearly equally far from the camera: without the order the shadow covers the feet from some sides.
            if (shadow && shadow.GetComponentsInChildren<SpriteRenderer>(true).Any(part => part.sortingOrder >= 0)) problems.Add($"{path}: Ground Shadow needs Order in Layer -1");

            // Pictures that scripts put on a renderer later: blueprints, machines, decor. Portraits and icons are for the windows.
            foreach (MonoBehaviour script in prefab.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!(script is RoundFind || script is DungeonMaster || script is Decor)) continue;
                var property = new SerializedObject(script).GetIterator();
                while (property.Next(true))
                    if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue is Sprite picture)
                        RequireNormalMap(picture, $"{path}, {script.GetType().Name}.{property.propertyPath}", problems);
            }
        }

        var sets = AssetDatabase.LoadAssetAtPath<GameResources.ResourceInitialSpriteSet>(SpriteSet);
        foreach (Sprite sprite in sets.SpritesByType.Values.SelectMany(sprites => sprites).Where(sprite => sprite))
            RequireNormalMap(sprite, SpriteSet, problems);
    }

    // ===== Density of the drawing =====

    private const float PixelsPerMetre = 32f;
    private static readonly Dictionary<Sprite, int> s_blocks = new Dictionary<Sprite, int>();
    private static readonly Dictionary<string, Texture2D> s_files = new Dictionary<string, Texture2D>();

    /// <summary>docs-roomhorror/specs/art-and-light.md, ART-24: one drawn pixel of every picture of the world is 1/32 of a metre, of the boss twice that.</summary>
    private static void CheckPixelDensity(List<string> problems)
    {
        s_blocks.Clear();
        foreach ((string path, GameObject prefab) in WorldPrefabs())
        {
            float wanted = path.EndsWith("/HostileBoss.prefab") ? PixelsPerMetre / 2f : PixelsPerMetre;
            foreach (SpriteRenderer part in prefab.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (part.shadowCastingMode == ShadowCastingMode.ShadowsOnly || part.name.Contains("Shadow")) continue;
                RequireDensity(part, part.sprite, wanted, path, problems);
            }

            // Pictures that come to a renderer later: clips, stages of a resource, drawings of blueprints, cracks, machines.
            foreach (Animator animator in prefab.GetComponentsInChildren<Animator>(true).Where(animator => animator.runtimeAnimatorController))
                foreach (AnimationClip clip in animator.runtimeAnimatorController.animationClips.Distinct())
                    foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    {
                        Transform target = animator.transform.Find(binding.path);
                        if (!target || !target.TryGetComponent(out SpriteRenderer part)) continue;
                        foreach (Sprite sprite in AnimationUtility.GetObjectReferenceCurve(clip, binding).Select(key => key.value).OfType<Sprite>())
                            RequireDensity(part, sprite, wanted, $"{path}, clip {clip.name}", problems);
                    }

            foreach (MonoBehaviour script in prefab.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (script is GameResources.ResourceNode node)
                {
                    var sets = AssetDatabase.LoadAssetAtPath<GameResources.ResourceInitialSpriteSet>(SpriteSet);
                    var data = new SerializedObject(node);
                    if (sets.SpritesByType.TryGetValue(node.Type, out Sprite[] stages))
                        foreach (Sprite sprite in stages)
                            RequireDensity((SpriteRenderer)data.FindProperty("_spriteRenderer").objectReferenceValue, sprite, wanted, $"{path}, {SpriteSet}", problems);
                }
                else if (script is RoundFind || script is FragileWall)
                {
                    var data = new SerializedObject(script);
                    var target = (SpriteRenderer)data.FindProperty(script is RoundFind ? "_picture" : "_cracks").objectReferenceValue;
                    SerializedProperty pictures = data.FindProperty(script is RoundFind ? "_blueprints" : "_looks");
                    for (int i = 0; target && i < pictures.arraySize; i++)
                        RequireDensity(target, (Sprite)pictures.GetArrayElementAtIndex(i).objectReferenceValue, wanted, $"{path}, {pictures.propertyPath}", problems);
                }
                else if (script is DungeonMaster master)
                {
                    var building = (BaseBuilding)new SerializedObject(master).FindProperty("_machinePrefab").objectReferenceValue;
                    for (int i = 0; i < master.Machines.Length; i++)
                        if (i != (int)MachineType.ScholarTable) // tables are prefabs of their own
                            RequireDensity(building.GetComponentInChildren<SpriteRenderer>(true), master.Machines[i].Sprite, wanted, $"{path}, machine {(MachineType)i}", problems);
                }
            }
        }

        foreach (Texture2D file in s_files.Values) UnityEngine.Object.DestroyImmediate(file);
        s_files.Clear();
    }

    private static void RequireDensity(SpriteRenderer part, Sprite sprite, float wanted, string place, List<string> problems)
    {
        if (!part || !sprite) return;
        string file = AssetDatabase.GetAssetPath(sprite);
        if (file.StartsWith("Packages/")) return; // placeholders have their own warning
        int block = BlockOf(sprite, file);
        Vector3 scale = part.transform.lossyScale;
        // The picture of the world is stretched upwards: what leans to the camera and is not made lower by the game is made lower in the prefab.
        bool byHand = Mathf.Abs(Mathf.DeltaAngle(part.transform.eulerAngles.x, CameraManager.Pitch)) < 1f
            && !part.GetComponentsInParent<RotateTowardsCamera>(true).Any(Squashes);
        foreach (float axis in new[] { Mathf.Abs(scale.x), Mathf.Abs(scale.y) / (byHand ? CameraManager.Squash : 1f) })
        {
            float density = sprite.pixelsPerUnit / block / axis;
            if (Mathf.Abs(density - wanted) < 0.05f) continue;
            problems.Add($"{place}, {part.name}: sprite {sprite.name} has {density:0.##} drawn pixels in a metre instead of {wanted}, set the scale to {sprite.pixelsPerUnit / block / wanted:0.#####} (a drawn pixel is {block}x{block} of the file)");
        }
    }

    /// <summary>The same question RotateTowardsCamera asks when it wakes: does it lean as much as the camera looks down?</summary>
    private static bool Squashes(RotateTowardsCamera turn)
    {
        if (turn.LimitX) return false;
        float offset = Mathf.DeltaAngle(turn.transform.eulerAngles.x, CameraManager.Pitch);
        return !turn.ClampX || Mathf.Abs(Mathf.Clamp(offset, turn.MinAngleX, turn.MaxAngleX) - offset) < 1f;
    }

    /// <summary>The artist often saves every drawn pixel as a square. The biggest square the whole picture is made of, read from the file: the imported texture is not readable.</summary>
    private static int BlockOf(Sprite sprite, string path)
    {
        if (s_blocks.TryGetValue(sprite, out int known)) return known;

        if (!s_files.TryGetValue(path, out Texture2D file))
        {
            file = new Texture2D(2, 2);
            // An .aseprite file cannot be decoded here, its importer keeps one drawn pixel as one.
            if (!path.EndsWith(".png") || !file.LoadImage(File.ReadAllBytes(path))) file = null;
            s_files.Add(path, file);
        }

        int block = 1;
        if (file)
        {
            Color32[] pixels = file.GetPixels32();
            Rect rect = sprite.rect;
            int left = (int)rect.x, bottom = (int)rect.y, width = (int)rect.width, height = (int)rect.height;
            bool Same(Color32 a, Color32 b) => a.a == b.a && (a.a == 0 || a.r == b.r && a.g == b.g && a.b == b.b);
            bool MadeOf(int side) => Enumerable.Range(0, width * height).All(i =>
                Same(pixels[(bottom + i / width) * file.width + left + i % width], pixels[(bottom + i / width / side * side) * file.width + left + i % width / side * side]));
            for (block = 8; block > 1 && !MadeOf(block); block /= 2) { }
        }

        s_blocks.Add(sprite, block);
        return block;
    }

    /// <summary>Clips that play in the world. A negative scale turns the light upside down, sprites are mirrored with flipX.</summary>
    private static void CheckClips(List<string> problems)
    {
        var clips = WorldPrefabs().SelectMany(prefab => prefab.prefab.GetComponentsInChildren<Animator>(true))
            .Where(animator => animator.runtimeAnimatorController != null)
            .SelectMany(animator => animator.runtimeAnimatorController.animationClips).Distinct();
        foreach (AnimationClip clip in clips)
        {
            string place = $"clip {clip.name} ({AssetDatabase.GetAssetPath(clip)})";
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.propertyName.StartsWith("m_LocalScale") && AnimationUtility.GetEditorCurve(clip, binding).keys.Any(key => key.value < 0f))
                    problems.Add($"{place} mirrors the sprite with a negative scale, use flipX");
                // Unity shows such a curve in the window but does not play it.
                if (binding.propertyName.StartsWith("m_Flip") && binding.isDiscreteCurve)
                    problems.Add($"{place}: {binding.propertyName} is never set, its curve must have flags: 0, add it in the Animation window");
            }

            foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                foreach (Sprite sprite in AnimationUtility.GetObjectReferenceCurve(clip, binding).Select(key => key.value).OfType<Sprite>().Where(sprite => sprite).Distinct())
                    RequireNormalMap(sprite, place, problems);
        }
    }

    /// <summary>The colour and flipX of a SpriteRenderer are seen. The SRP Batcher gives them to the shader apart from the vertices, a graph has to read them itself.</summary>
    private static void CheckSpriteShader(List<string> problems)
    {
        const string sheet = "Assets/Art/Animations/Crate/SideWalk/MH_Side_move.png";
        const int size = 160; // 4 pixels for a pixel of the sheet
        bool async = ShaderUtil.allowAsyncCompilation;
        ShaderUtil.allowAsyncCompilation = false; // otherwise the first picture is a cyan placeholder
        var preview = new PreviewRenderUtility();
        try
        {
            var sprite = new GameObject("Sprite").AddComponent<SpriteRenderer>();
            preview.AddSingleGO(sprite.gameObject);
            sprite.sprite = AssetDatabase.LoadAllAssetsAtPath(sheet).OfType<Sprite>().First();
            sprite.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Materials/CharacterLitMat.mat");
            preview.camera.clearFlags = CameraClearFlags.SolidColor;
            preview.camera.backgroundColor = Color.clear;
            preview.camera.orthographic = true;
            preview.camera.orthographicSize = 0.2f;
            preview.camera.transform.position = new Vector3(0f, 0.16f, -5f);
            preview.lights[1].enabled = false;

            Color32[] Draw(bool flip, Color color, float lightAngle)
            {
                sprite.flipX = flip;
                sprite.color = color;
                preview.lights[0].intensity = 1f;
                preview.lights[0].transform.rotation = Quaternion.Euler(30f, lightAngle, 0f);
                preview.BeginStaticPreview(new Rect(0f, 0f, size, size));
                preview.Render(true);
                Texture2D picture = preview.EndStaticPreview();
                Color32[] pixels = picture.GetPixels32();
                UnityEngine.Object.DestroyImmediate(picture);
                return pixels;
            }

            Color32[] plain = Draw(false, Color.white, -60f), red = Draw(false, Color.red, -60f), flipped = Draw(true, Color.white, 60f);
            // The mirrored sprite with the mirrored light is the mirrored picture: wrong normals fail here too.
            float difference = 0f;
            for (int i = 0; i < plain.Length; i++) difference += Mathf.Abs(flipped[i].g - plain[i / size * size + size - 1 - i % size].g);
            float green = plain.Sum(pixel => (float)pixel.g), greenOfRed = red.Sum(pixel => (float)pixel.g);
            if (!(difference < green * 0.02f)) problems.Add($"{LitShader} loses SpriteRenderer.flipX, a mirrored sprite differs from the mirror by {difference / green:P0}: multiply the vertices and the normal by unity_SpriteProps.xy");
            if (!(greenOfRed < green * 0.7f)) problems.Add($"{LitShader} loses SpriteRenderer.color, a red sprite keeps {greenOfRed / green:P0} of its green: multiply the colour by unity_SpriteColor");

            // A see-through sprite one pixel further is the same picture one pixel further.
            var hidden = new Color(1f, 1f, 1f, 0.48f);
            Color32[] here = Draw(false, hidden, -60f);
            foreach (var (step, shift) in new[] { (Vector3.right, 1), (Vector3.up, size) })
            {
                sprite.transform.position = step * (2f * preview.camera.orthographicSize / size);
                Color32[] further = Draw(false, hidden, -60f);
                float changed = 0f;
                for (int i = shift; i < here.Length; i++) changed += Mathf.Abs(further[i].g - here[i - shift].g);
                if (!(changed < green * 0.1f)) problems.Add($"{LitShader} keeps the grid of a see-through sprite on the screen, the picture of a moved one differs by {changed / green:P0}: a walking hidden scout blinks. Start the grid at the pivot of the sprite");
            }
        }
        finally
        {
            preview.Cleanup();
            ShaderUtil.allowAsyncCompilation = async;
        }
    }

    /// <summary>Concrete does not shine. URP gives every new material a smoothness of 0.5, which does.</summary>
    private static void CheckGloss(List<string> problems)
    {
        foreach (string path in AssetDatabase.FindAssets("t:Material", new[] { "Assets/Art/Locations" }).Select(AssetDatabase.GUIDToAssetPath))
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (new[] { ("_Smoothness", 0.1f), ("_Metallic", 0f) }.Any(limit => material.HasFloat(limit.Item1) && material.GetFloat(limit.Item1) > limit.Item2))
                problems.Add($"{path}: shines, set the smoothness to 0.1 and the metallic to 0");
        }
    }

    /// <summary>Every upgrade is in the tree once, has its picture and texts and can be reached from the centre.</summary>
    private static void CheckUpgrades(List<string> problems)
    {
        const string path = "Assets/ScriptableObjects/CardboardUpgrades.asset";
        UpgradeTree.Node[] nodes = AssetDatabase.LoadAssetAtPath<UpgradeTree>(path).Nodes;
        foreach (UpgradeType type in Enum.GetValues(typeof(UpgradeType)))
            if (nodes.Count(node => node.Type == type) != 1) problems.Add($"{path}: {type} must be there once, found {nodes.Count(node => node.Type == type)}");

        foreach (UpgradeTree.Node node in nodes)
        {
            if (!node.Icon) problems.Add($"{path}, {node.Type}: no icon");
            foreach (string text in new[] { node.Title, node.Effect })
                if (!Loc.HasEnglish(text)) problems.Add($"{path}, {node.Type}: no English for \"{text}\", add the pair to {Table}");
        }

        // Learns everything it can. What is left stands in a circle or behind one.
        var learnt = new HashSet<UpgradeType>();
        while (nodes.Count(node => node.After.All(learnt.Contains) && learnt.Add(node.Type)) > 0) { }
        foreach (UpgradeTree.Node node in nodes.Where(node => !learnt.Contains(node.Type))) problems.Add($"{path}, {node.Type}: cannot be reached from the centre");
    }

    /// <summary>docs-roomhorror/specs/audio.md (SND-1, SND-5, «Импорт»): every event sounds, every file is heard and stays as it was made.</summary>
    private static void CheckSounds(List<string> problems)
    {
        SoundTable.Row[] rows = AssetDatabase.LoadAssetAtPath<SoundTable>(Sounds).Rows;
        foreach (SoundId id in Enum.GetValues(typeof(SoundId)))
            if (rows.Count(row => row.Id == id) != 1) problems.Add($"{Sounds}: {id} must have one row, found {rows.Count(row => row.Id == id)}");

        var used = new HashSet<string>();
        foreach (SoundTable.Row row in rows)
        {
            if (row.Clips.Length == 0 || row.Clips.Any(clip => !clip)) problems.Add($"{Sounds}, {row.Id}: has no clips or an empty one");
            // A sound with a place in the world is panned, a stereo file would fight that.
            int channels = row.Range > 0f ? 1 : 2;
            foreach (AudioClip clip in row.Clips.Where(clip => clip))
            {
                used.Add(AssetDatabase.GetAssetPath(clip));
                if (clip.channels != channels) problems.Add($"{Sounds}, {row.Id}: {clip.name} has {clip.channels} channels, a row with Range {row.Range} needs {channels}");
            }
        }

        foreach (string path in Files("Assets/Audio", "*.wav"))
        {
            if (!used.Contains(path)) problems.Add($"{path}: no row of {Sounds} plays it");

            byte[] file = File.ReadAllBytes(path);
            int at = 12; // the chunks after RIFF and WAVE
            while (at + 8 <= file.Length && Encoding.ASCII.GetString(file, at, 4) != "fmt ") at += 8 + BitConverter.ToInt32(file, at + 4) + (file[at + 4] & 1);
            if (at + 24 > file.Length) problems.Add($"{path}: is not a WAV file");
            else if (BitConverter.ToInt32(file, at + 12) != 22050 || BitConverter.ToInt16(file, at + 22) != 8)
                problems.Add($"{path}: is {BitConverter.ToInt32(file, at + 12)} Hz and {BitConverter.ToInt16(file, at + 22)} bit instead of 22050 and 8");

            var importer = (AudioImporter)AssetImporter.GetAtPath(path);
            AudioImporterSampleSettings settings = importer.ContainsSampleSettingsOverride("Standalone") ? importer.GetOverrideSampleSettings("Standalone") : importer.defaultSampleSettings;
            if (settings.compressionFormat != AudioCompressionFormat.PCM || settings.loadType != AudioClipLoadType.DecompressOnLoad
                || !settings.preloadAudioData || settings.sampleRateSetting != AudioSampleRateSetting.PreserveSampleRate)
                problems.Add($"{path}: imported as {settings.compressionFormat}, {settings.loadType}, preload {settings.preloadAudioData}, {settings.sampleRateSetting}: reimport it, Assets/Editor/SoundImport.cs sets the right ones");
        }
    }

    private static void RequireNormalMap(Sprite sprite, string place, List<string> problems)
    {
        var maps = new SecondarySpriteTexture[sprite.GetSecondaryTextureCount()];
        sprite.GetSecondaryTextures(maps);
        if (!maps.Any(map => map.name == NormalMap && map.texture != null))
            problems.Add($"{place}: sprite {sprite.name} has no normal map, add {NormalMap} to the Secondary Textures of {AssetDatabase.GetAssetPath(sprite)}");
    }

    private static IEnumerable<(string path, GameObject prefab)> WorldPrefabs() =>
        AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath)
            .Where(path => !path.StartsWith("Assets/Prefabs/UI")).Select(path => (path, AssetDatabase.LoadAssetAtPath<GameObject>(path)));
}
