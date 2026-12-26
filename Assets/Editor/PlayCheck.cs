using System;
using System.Collections;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// What the Play Mode checks share. A check calls Start from its Run method and Resume from its static constructor:
/// entering Play Mode reloads the domain, so only SessionState knows that the check was asked for.
/// </summary>
public static class PlayCheck
{
    private const float BuildLimit = 60f;
    private const float LongestStep = 0.08f; // game seconds in one frame

    private static string s_name;
    private static int s_slot;
    private static int s_errors;

    private sealed class Runner : MonoBehaviour
    {
        public float Speed = 1f;

        private void LateUpdate()
        {
            if (Speed != 1f) Time.timeScale = Speed;
            // Units run past their places when a slow frame carries the game far ahead: on a busy computer a check takes longer instead. Unity limits the real time of a frame, before the speed.
            Time.maximumDeltaTime = LongestStep / Speed;
        }
    }

    /// <param name="prepare">Fills the save slot of the check, without it the check starts a new game.</param>
    public static void Start(string name, int slot, Action<SaveSlot> prepare = null)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        SaveSlot.Delete(slot);
        if (prepare != null)
        {
            SaveSlot.Open(slot, false);
            prepare(SaveSlot.Current);
            SaveSlot.Current.Save();
        }

        EditorSceneManager.OpenScene("Assets/Scenes/MainHideoutScene3D.unity");
        SessionState.SetBool(name, true);
        EditorApplication.EnterPlaymode();
    }

    public static void Resume(string name, int slot, IEnumerator check, float speed = 1f)
    {
        if (!SessionState.GetBool(name, false) || !EditorApplication.isPlayingOrWillChangePlaymode) return;

        s_name = name;
        s_slot = slot;
        // Before the scene awakes: the check must not touch the player's slots.
        SaveSlot.Open(slot, false);
        Application.logMessageReceived += (_, __, type) => { if (type == LogType.Error || type == LogType.Exception) s_errors++; };
        EditorApplication.playModeStateChanged += state =>
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            SessionState.SetBool(name, false);
            var runner = new GameObject(name).AddComponent<Runner>();
            runner.Speed = speed;
            Object.DontDestroyOnLoad(runner.gameObject);
            runner.StartCoroutine(Guard(check));
        };
    }

    /// <summary>The first step of every check: the base is ready, the player's settings are out of the way.</summary>
    public static IEnumerator AtBase()
    {
        yield return Built(RoundManager.RoundState.AtBase, "the base is not ready");
        GameSettings.UseTemporary();
    }

    /// <summary>The base and the round are built step by step, one a frame. On a busy computer the seconds of a fast game are over before the steps are.</summary>
    public static IEnumerator Built(RoundManager.RoundState expected, string problem)
    {
        int first = Time.frameCount;
        float end = Time.realtimeSinceStartup + BuildLimit;
        while (RoundManager.Instance.State != expected)
        {
            Require(Time.realtimeSinceStartup < end, $"After {BuildLimit} real seconds and {Time.frameCount - first} frames {problem}, "
                + $"the round is {RoundManager.Instance.State}, the generator is {Object.FindFirstObjectByType<StagedDungeonGenerationManager>().State}");
            yield return null;
        }
    }

    /// <summary>The round window looks at the state four times a second of real time: right after a round it still shows its other half.</summary>
    public static IEnumerator ReadyForRound() =>
        Until(() => Object.FindFirstObjectByType<RoundWindow>().GetComponentInChildren<UnityEngine.UI.Slider>(), 10f, "the round window does not offer the next round");

    public static IEnumerator Wait(float gameSeconds)
    {
        float end = Time.time + gameSeconds;
        while (Time.time < end) yield return null;
    }

    public static IEnumerator Until(Func<bool> condition, float gameSeconds, string problem) => Until(condition, gameSeconds, () => problem);

    public static IEnumerator Until(Func<bool> condition, float gameSeconds, Func<string> problem)
    {
        float end = Time.time + gameSeconds;
        while (!condition())
        {
            Require(Time.time < end, $"After {gameSeconds} s {problem()}");
            yield return null;
        }
    }

    /// <summary>Moves a unit at once, its height stays.</summary>
    public static void Put(Component unit, Vector3 place)
    {
        var body = unit.GetComponent<CharacterController>();
        body.enabled = false; // it would bring the unit back
        unit.transform.position = new Vector3(place.x, unit.transform.position.y, place.z);
        body.enabled = true;
    }

    /// <summary>More enemies for one step, they stand in one object. Three shoulder to shoulder close a corridor.</summary>
    public static GameObject AddEnemies(params Vector3[] places)
    {
        var group = new GameObject("Enemies of the check");
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Enemies/HostileCrate.prefab");
        var body = prefab.GetComponent<CharacterController>();
        Vector3 height = Vector3.up * (body.height * 0.5f - body.center.y) * prefab.transform.localScale.y; // feet on the floor
        foreach (Vector3 place in places) Object.Instantiate(prefab, place + height, Quaternion.identity, group.transform);
        return group;
    }

    /// <summary>The step before has caused one error in the log on purpose.</summary>
    public static void ExpectError()
    {
        Require(s_errors > 0, "The log has no error");
        s_errors--;
    }

    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"[{s_name}] {message}");
    }

    /// <summary>Runs nested coroutines by hand: an exception inside a coroutine of Unity would only stop it silently.</summary>
    private static IEnumerator Guard(IEnumerator check)
    {
        float started = Time.realtimeSinceStartup;
        var stack = new Stack<IEnumerator>();
        stack.Push(check);
        while (stack.Count > 0)
        {
            object current = null;
            bool more;
            try
            {
                more = stack.Peek().MoveNext();
                if (more) current = stack.Peek().Current;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                Finish(1);
                yield break;
            }

            if (!more) stack.Pop();
            else if (current is IEnumerator nested) stack.Push(nested);
            else yield return current;
        }

        if (s_errors == 0) Debug.Log($"[{s_name}] passed in {Time.realtimeSinceStartup - started:0} s");
        else Debug.LogError($"[{s_name}] everything was done, but the log has {s_errors} errors");
        Finish(s_errors == 0 ? 0 : 1);
    }

    private static void Finish(int result)
    {
        Time.captureDeltaTime = 0f; // a check may have failed on slow frames
        Object.DestroyImmediate(RoundManager.Instance); // it saves the slot on exit
        SaveSlot.Delete(s_slot);
        if (Application.isBatchMode) EditorApplication.Exit(result);
        else EditorApplication.ExitPlaymode();
    }
}
