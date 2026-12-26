using System.Globalization;
using System.Text.Json;

namespace VisaryNotes.Core.Localization;

/// <summary>
/// The words the app shows. The English text is written where it is used and is also the key to its translation, in
/// Localization/&lt;language&gt;.json, so code reads as the screen does and a missing translation shows English instead of a
/// code. A test checks that every text in the source has a translation.
/// </summary>
public static class L
{
    /// <summary>The languages the app speaks, by code, each named in itself.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages = [("en", "English"), ("hi", "\u0939\u093F\u0928\u094D\u0926\u0940")];

    private static IReadOnlyDictionary<string, string>? _table;

    /// <summary>The language in use, one of <see cref="Languages"/>.</summary>
    public static string Language { get; private set; } = "en";

    /// <summary>Dates and numbers in the app's language, with ordinary digits.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.CurrentCulture;

    /// <param name="code">A language code, or empty to follow the phone.</param>
    public static void Use(string? code, CultureInfo? phone = null)
    {
        phone ??= CultureInfo.CurrentUICulture;
        var wanted = string.IsNullOrEmpty(code) ? phone.TwoLetterISOLanguageName : code;
        Language = Languages.Any(l => l.Code == wanted) ? wanted : "en";
        _table = Language == "en" ? null : Load(Language);
        Culture = phone.TwoLetterISOLanguageName == Language ? phone : CultureInfo.GetCultureInfo(Language == "hi" ? "hi-IN" : "en-IN");
    }

    /// <summary>A text in the app's language.</summary>
    public static string T(string english) => _table is not null && _table.TryGetValue(english, out var text) && text.Length > 0 ? text : english;

    /// <summary>A text with values in the places marked {0}, {1}.</summary>
    public static string T(string english, params object?[] values) => string.Format(Culture, T(english), values);

    /// <summary>A text that depends on a count, which stands at {0}.</summary>
    public static string N(int count, string one, string many) => string.Format(Culture, T(count == 1 ? one : many), count);

    public static IReadOnlyDictionary<string, string> Load(string language)
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream($"VisaryNotes.text.{language}.json")
            ?? throw new InvalidOperationException($"The {language} texts are missing from the assembly.");
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "");
    }
}
