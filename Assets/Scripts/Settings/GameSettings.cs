using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Everything the player sets up in the window "Параметры". It belongs to the computer, not to a save slot.
/// Systems read the values they need, the screen resolution is remembered by Unity itself.
/// </summary>
public static class GameSettings
{
    public const float MinInterfaceSize = 0.1f, MaxInterfaceSize = 0.8f;

    [Serializable]
    public class Data
    {
        public Loc.Language Language;
        /// <summary>Part of the screen the main windows cover together. 0 chooses it by the resolution.</summary>
        public float InterfaceSize;
        public bool Snapping = true;
        /// <summary>The role whose cards stand first in the squad window.</summary>
        public CharacterRoleType SquadFirst = CharacterRoleType.Warrior;
        public bool VSync = true;
        /// <summary>Extra exposure in stops.</summary>
        public float Brightness;
        public float Volume = 1f;
        // Shares of the values of CameraManager
        public float CameraSpeed = 1f;
        public float CameraSmoothness = 1f;
        public float ZoomStep = 1f;
        public List<StoredPlace> Places = new List<StoredPlace>();
    }

    [Serializable]
    public struct StoredPlace
    {
        public string Name;
        public ScreenPlace Place;
    }

    private const string Key = "RoomHorror.Settings";

    private static Data s_current;
    private static bool s_isTemporary;

    public static Data Current => s_current ??= Load();

    /// <summary>The player has changed a value.</summary>
    public static event Action Changed;

    /// <summary>Automatic checks work with the first settings and leave the ones of the player alone.</summary>
    public static void UseTemporary()
    {
        s_isTemporary = true;
        s_current = new Data();
        Save();
    }

    /// <summary>Call it after every change of Current.</summary>
    public static void Save()
    {
        Store();
        Apply();
        Changed?.Invoke();
    }

    public static bool TryGetPlace(string name, out ScreenPlace place)
    {
        int index = Current.Places.FindIndex(stored => stored.Name == name);
        place = index < 0 ? default : Current.Places[index].Place;
        return index >= 0;
    }

    public static void StorePlace(string name, ScreenPlace place)
    {
        Current.Places.RemoveAll(stored => stored.Name == name);
        Current.Places.Add(new StoredPlace { Name = name, Place = place });
        Store();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Apply()
    {
        Loc.Set(Current.Language);
        AudioListener.volume = Current.Volume;
        QualitySettings.vSyncCount = Current.VSync ? 1 : 0;
    }

    private static void Store()
    {
        if (!s_isTemporary) PlayerPrefs.SetString(Key, JsonUtility.ToJson(Current));
    }

    private static Data Load()
    {
        // Values that are missing in an old file keep their defaults.
        var data = new Data();
        try
        {
            JsonUtility.FromJsonOverwrite(PlayerPrefs.GetString(Key, "{}"), data);
        }
        catch (ArgumentException exception)
        {
            Debug.LogWarning($"[GameSettings] The settings are damaged, the first ones are used: {exception.Message}");
        }

        // The first width of one window had room for three resources only, the first height of the other for five switches. A size the player has chosen stays.
        Resize(data.Places, "Resources Window", 0, 356f, 471f);
        Resize(data.Places, "Automation Window", 1, 272f, 184f);
        return data;
    }

    private static void Resize(List<StoredPlace> places, string window, int side, float first, float now)
    {
        int index = places.FindIndex(stored => stored.Name == window && Mathf.Abs(stored.Place.Size[side] - first) < 0.5f);
        if (index < 0) return;
        StoredPlace found = places[index];
        found.Place.Size[side] = now;
        places[index] = found;
    }
}
