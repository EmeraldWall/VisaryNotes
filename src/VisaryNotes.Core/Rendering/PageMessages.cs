using System.Globalization;
using System.Text.Json;

namespace VisaryNotes.Core.Rendering;

/// <summary>One thing a page tells the app, such as a tap or the pages it needs. The kinds are listed in reader.js.</summary>
public sealed class PageMessage(string kind, IReadOnlyDictionary<string, double> values)
{
    public string Kind { get; } = kind;
    public double Number(string name) => values.GetValueOrDefault(name);
    public int Int(string name) => (int)Math.Clamp(values.GetValueOrDefault(name), int.MinValue, int.MaxValue);
}

/// <summary>Messages from a page arrive as a navigation to visary://msg?n=1&amp;d=, a number and a JSON list.</summary>
public static class PageMessages
{
    private const string Prefix = "visary://msg?n=";

    /// <summary>The number of a navigation with messages, or null when it is not one. The page sends the same number again until it is told that it arrived.</summary>
    public static int? Number(string? url) =>
        url is not null && url.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && url.IndexOf("&d=", StringComparison.Ordinal) is var end and > 0
        && int.TryParse(url.AsSpan(Prefix.Length, end - Prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The messages in a navigation, or null when it is not one. Anything malformed is left out: documents are other people's files.</summary>
    public static IReadOnlyList<PageMessage>? Parse(string? url)
    {
        if (Number(url) is null)
            return null;
        var list = new List<PageMessage>();
        try
        {
            using var json = JsonDocument.Parse(Uri.UnescapeDataString(url![(url.IndexOf("&d=", StringComparison.Ordinal) + 3)..]));
            if (json.RootElement.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var m in json.RootElement.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("k", out var k) || k.ValueKind != JsonValueKind.String)
                    continue;
                var values = new Dictionary<string, double>();
                foreach (var p in m.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out var v) && double.IsFinite(v))
                        values[p.Name] = v;
                list.Add(new PageMessage(k.GetString()!, values));
            }
        }
        catch (Exception ex) when (ex is JsonException or UriFormatException)
        {
        }
        return list;
    }

    /// <summary>A call of one of the page's functions, with the values written so they cannot break out of it.</summary>
    public static string Call(string function, params object?[] values) =>
        $"window.{function} && window.{function}({string.Join(',', values.Select(Write))})";

    private static string Write(object? value) => value switch
    {
        null => "null",
        Json j => j.Text,
        string s => JsonSerializer.Serialize(s),
        bool b => b ? "true" : "false",
        IFormattable n => n.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new ArgumentException("Only text, numbers and JSON can be passed to a page.")
    };

    /// <summary>Text that is JSON already.</summary>
    public readonly record struct Json(string Text);
}
