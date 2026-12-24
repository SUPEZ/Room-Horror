using System;
using System.Globalization;

/// <summary>
/// Text for the player. The Russian text in the code is the key, English comes from the table in Loc.English.cs.
/// Check Project Rules finds texts without a translation.
/// </summary>
public static partial class Loc
{
    public enum Language { Russian, English }

    public static Language Current { get; private set; } = Language.Russian;

    /// <summary>The player has chosen another language.</summary>
    public static event Action Changed;

    public static void Set(Language language)
    {
        if (language == Current) return;
        Current = language;
        Changed?.Invoke();
    }

    public static string T(string russian) =>
        Current != Language.Russian && !string.IsNullOrEmpty(russian) && English.TryGetValue(russian, out string text) ? text : russian;

    /// <summary>A text with values in {0}, {1}.</summary>
    public static string F(string russian, params object[] values) =>
        // The decimal mark follows the language of the game, not the one of the computer.
        string.Format(Current == Language.Russian ? CultureInfo.GetCultureInfo("ru-RU") : CultureInfo.InvariantCulture, T(russian), values);

    public static bool HasEnglish(string russian) => English.ContainsKey(russian);
}
