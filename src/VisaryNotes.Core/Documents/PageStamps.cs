using System.Text.Json;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// The marks as the page holds them while a PDF is being signed (reader.js), turned into marks for the file. Each has
/// p the page, t the kind, c the colour and x, y, w, h its box in fractions of the page. Inside the box, l are drawn
/// lines with k their thickness, d is a filled path, and for text v is what it says and s its height.
/// </summary>
public static class PageStamps
{
    public static IReadOnlyList<PdfMark> Read(string json)
    {
        var marks = new List<PdfMark>();
        using var all = JsonDocument.Parse(json);
        foreach (var s in all.RootElement.EnumerateArray())
        {
            double Number(string name) => s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            var (page, colour) = ((int)Number("p"), s.GetProperty("c").GetString()!);
            var (x, y, w, h) = (Number("x"), Number("y"), Number("w"), Number("h"));
            double[] Places(IEnumerable<JsonElement> values) => values.Select((v, i) => i % 2 == 0 ? x + v.GetDouble() * w : y + v.GetDouble() * h).ToArray();
            marks.Add(s.GetProperty("t").GetString() switch
            {
                "text" => new PdfText(page, colour, s.GetProperty("v").GetString()!, x, y, Number("s")),
                "ink" => new PdfInk(page, colour, s.GetProperty("l").EnumerateArray().Select(l => Places(l.EnumerateArray())).ToList(), Number("k")),
                _ => new PdfShape(page, colour, s.GetProperty("d").EnumerateArray().Select(m => (m[0].GetString()![0], Places(m.EnumerateArray().Skip(1)))).ToList())
            });
        }
        return marks;
    }

    /// <summary>A tick, as a new mark for the page. a is its width for a height of 1.</summary>
    public const string Tick = """{"t":"ink","a":1.2,"w":0.05,"k":0.005,"l":[[0.06,0.55,0.36,0.92],[0.36,0.92,0.94,0.08]]}""";

    /// <summary>Typed words as a new mark, in PDF's own letters.</summary>
    public static string Words(string text) => JsonSerializer.Serialize(new { t = "text", v = text, s = 0.026 });

    /// <summary>A signature as a new mark: the strokes as they were drawn on a pad, cut down to what was drawn.</summary>
    /// <param name="strokes">Each stroke as x, y, x, y in any unit.</param>
    /// <returns>Null when nothing was drawn.</returns>
    public static string? Signature(IReadOnlyList<IReadOnlyList<double>> strokes)
    {
        var drawn = strokes.Where(s => s.Count >= 2).ToList();
        if (drawn.Count == 0)
            return null;
        var (xs, ys) = (drawn.SelectMany(s => s.Where((_, i) => i % 2 == 0)).ToList(), drawn.SelectMany(s => s.Where((_, i) => i % 2 == 1)).ToList());
        var size = Math.Max(Math.Max(xs.Max() - xs.Min(), ys.Max() - ys.Min()), 1);
        var edge = size * 0.03;
        var (left, top) = (xs.Min() - edge, ys.Min() - edge);
        var (w, h) = (xs.Max() + edge - left, ys.Max() + edge - top);
        // As wide as people sign on paper, and not taller than a few lines.
        var width = Math.Min(0.3, 0.14 * w / h);
        return JsonSerializer.Serialize(new
        {
            t = "ink", a = Math.Round(w / h, 4), w = width, k = 0.0032,
            l = drawn.Select(s => s.Select((v, i) => Math.Round(i % 2 == 0 ? (v - left) / w : (v - top) / h, 4)))
        });
    }

    /// <summary>A filled path as a new mark, for words in a script PDF's own letters do not cover.</summary>
    /// <param name="path">In any unit, y going down.</param>
    /// <param name="line">The height of a line of text in that unit.</param>
    public static string? Shape(IReadOnlyList<(char Move, double[] Points)> path, double line)
    {
        var (xs, ys) = (path.SelectMany(p => p.Points.Where((_, i) => i % 2 == 0)).ToList(), path.SelectMany(p => p.Points.Where((_, i) => i % 2 == 1)).ToList());
        if (xs.Count == 0 || xs.Max() - xs.Min() < 1e-6 || ys.Max() - ys.Min() < 1e-6)
            return null;
        var (left, top, w, h) = (xs.Min(), ys.Min(), xs.Max() - xs.Min(), ys.Max() - ys.Min());
        return JsonSerializer.Serialize(new
        {
            t = "shape", a = Math.Round(w / h, 4), w = Math.Min(0.9, 0.026 * w / line),
            d = path.Select(p => new object[] { p.Move.ToString() }.Concat(p.Points.Select((v, i) => (object)Math.Round(i % 2 == 0 ? (v - left) / w : (v - top) / h, 4))))
        });
    }
}
