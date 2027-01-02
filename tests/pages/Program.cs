using System.Diagnostics;
using System.Text.Json;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;

// PageExport <output folder> <file>...     writes the reader's pages, for check.py to open in a browser
// PageExport --corpus <folder>             reads every file made by tests/corpus/make.py and checks what is in it
// PageExport --cells <in> <out> <sheet>!<cell>=<text>...   changes cells, for tests/corpus/calc.py to check
// PageExport --marks <in> <out>             puts marks at known places on every page, for tests/corpus/marks.py to look for
// PageExport --stamps <in> <marks.json> <out>   puts on what was marked in the page, for paper.py
// PageExport --print <out> <file>          writes the page that goes to the printer, for paper.py
// PageExport --pages <out> <pick>... -- <in>...   makes a PDF of pages: file:page:turn, counted from 0, 1 and in degrees
// PageExport --damage <folder> <seconds>   reads randomly damaged copies; only a DocumentReadException is allowed
switch (args[0])
{
    case "--corpus": return Corpus(args[1]);
    case "--cells": return Cells(args[1], args[2], args[3..]);
    case "--texts": return Texts(args[1], args[2]);
    case "--marks": return Marks(args[1], args[2]);
    case "--stamps": File.WriteAllBytes(args[3], PdfMarker.Apply(File.ReadAllBytes(args[1]), PageStamps.Read(File.ReadAllText(args[2])))); return 0;
    case "--print":
        using (var doc = DocumentLoader.Load(File.OpenRead(args[2]), args[2]))
            File.WriteAllText(args[1], HtmlRenderer.ForPrint(doc, ThemeCatalog.Get("Daylight")).Html);
        return 0;
    case "--pages": return Pages(args[1], args[2..Array.IndexOf(args, "--")], args[(Array.IndexOf(args, "--") + 1)..]);
    case "--damage": return Damage(args[1], int.Parse(args[2]));
    default: Export(args[0], args[1..]); return 0;
}

static void Export(string output, string[] files)
{
    Directory.CreateDirectory(output);
    var settings = new ReaderSettings(ThemeCatalog.Get(Environment.GetEnvironmentVariable("VN_THEME") ?? "Daylight"), TopInsetPx: 48, BottomInsetPx: 132);
    foreach (var path in files)
    {
        var name = Path.GetFileName(path);
        using var stream = File.OpenRead(path);
        using var doc = DocumentLoader.Load(stream, name);
        File.WriteAllText(Path.Combine(output, name + ".reading.html"), doc.Html(ViewMode.Reading, settings));
        File.WriteAllText(Path.Combine(output, name + ".original.html"), doc.Html(ViewMode.Original, settings));
        // What the app would send when the page asks for it.
        object? parts = null;
        if (doc.Pdf is { } pdf)
            parts = Enumerable.Range(1, pdf.Pages.Count).Select(n => new { words = JsonDocument.Parse(HtmlRenderer.WordsJson(pdf.Words(n))).RootElement, html = doc.PageHtml(n, ViewMode.Reading) });
        else if (doc.IsSlides)
            parts = Enumerable.Range(1, doc.PageCount).Select(n => new { drawn = doc.PageHtml(n, ViewMode.Original), html = doc.PageHtml(n, ViewMode.Reading) });
        else if (doc.IsSheet)
            parts = doc.Model!.Sheets.Select(s => new
            {
                name = s.Name,
                grid = Enumerable.Range(0, s.Rows.Count).Select(r => SheetRenderer.Rows(s, r, r + 1, ViewMode.Original)),
                cards = Enumerable.Range(0, s.Rows.Count).Select(r => SheetRenderer.Rows(s, r, r + 1, ViewMode.Reading))
            });
        if (parts is not null)
            File.WriteAllText(Path.Combine(output, name + ".parts.json"), JsonSerializer.Serialize(parts));
    }
}

static int Marks(string file, string output)
{
    var bytes = File.ReadAllBytes(file);
    using var pdf = PdfSession.Open(bytes, "a.pdf");
    var marks = Enumerable.Range(1, pdf.Pages.Count).SelectMany(n => new PdfMark[]
    {
        new PdfInk(n, "FF0000", [[0.1, 0.1, 0.2, 0.1, 0.2, 0.2, 0.1, 0.2, 0.1, 0.1]], 0.004),
        new PdfText(n, "0000FF", "Seen \u20B9".Replace("\u20B9", "\u20AC") + "\nbelow", 0.5, 0.5, 0.04),
        new PdfShape(n, "00C000", [('M', [0.7, 0.1]), ('L', [0.8, 0.1]), ('C', [0.85, 0.15, 0.85, 0.2, 0.8, 0.2]), ('L', [0.7, 0.2]), ('Z', [])])
    }).ToList();
    File.WriteAllBytes(output, PdfMarker.Apply(bytes, marks));
    return 0;
}

static int Pages(string output, string[] picks, string[] files)
{
    File.WriteAllBytes(output, PdfOrganizer.Build(files.Select(File.ReadAllBytes).ToList(),
        picks.Select(p => p.Split(':').Select(int.Parse).ToArray()).Select(p => new PdfPagePick(p[0], p[1], p[2])).ToList()));
    return 0;
}

static int Cells(string file, string output, string[] changes)
{
    var edits = changes.Select(c =>
    {
        var (sheet, rest) = (c[..c.IndexOf('!')], c[(c.IndexOf('!') + 1)..]);
        var (cell, text) = (rest[..rest.IndexOf('=')], rest[(rest.IndexOf('=') + 1)..]);
        return new CellEdit(int.Parse(sheet), int.Parse(cell[1..]), cell[0] - 'A', text);
    }).ToList();
    var watch = Stopwatch.StartNew();
    var done = XlsxEditor.Apply(File.ReadAllBytes(file), edits);
    Console.WriteLine($"{watch.ElapsedMilliseconds} ms, {done.Unknown} left to Excel");
    File.WriteAllBytes(output, done.File);
    return 0;
}

// Every text that can be tapped in a Word or PowerPoint file must be the one the editor changes. Writes a copy in which
// each has a mark in front and every second one is bold, for another program to open.
static int Texts(string file, string output)
{
    var bytes = File.ReadAllBytes(file);
    LoadedDocument Open(byte[] b) => DocumentLoader.Load(new MemoryStream(b), Path.GetFileName(file));
    using var doc = Open(bytes);
    HashSet<int> Places(LoadedDocument d) => System.Text.RegularExpressions.Regex.Matches(
        string.Concat(new[] { ViewMode.Original, ViewMode.Reading }.Select(m => d.Html(m, new ReaderSettings(ThemeCatalog.Get("Daylight"))) + string.Concat(Enumerable.Range(1, d.PageCount).Select(p => d.PageHtml(p, m))))),
        " data-p=\"(\\d+)\"").Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
    var (problems, n) = (0, 0);
    var edits = new List<TextEdit>();
    foreach (var place in Places(doc).Order())
    {
        var text = TextEditor.TextOf(doc.Kind, bytes, place);
        if (TextEditor.LooksOf(doc.Model!, place, text.Length) is null)
            Console.WriteLine($"note: looks of {place} are not known: {text}");
        edits.Add(new TextEdit(TextChange.Replace, place, "\u00bb" + text, n++ % 2 == 0 ? [new LookChange(0, text.Length + 1, LetterLook.Bold, true)] : null));
    }
    var made = TextEditor.Apply(doc.Kind, bytes, edits);
    File.WriteAllBytes(output, made);
    using var after = Open(made);
    foreach (var e in edits)
        if (TextEditor.TextOf(doc.Kind, made, e.Paragraph) != e.Text || TextEditor.LooksOf(after.Model!, e.Paragraph, e.Text.Length) is { } looks && e.Looks is not null && looks.Any(l => (l & LetterLook.Bold) == 0))
            Console.WriteLine($"PROBLEM {e.Paragraph}: {e.Text}", problems++);
    Console.WriteLine($"{Path.GetFileName(file)}: {edits.Count} texts, {problems} problem(s)");
    return problems == 0 ? 0 : 1;
}

static int Corpus(string folder)
{
    var expect = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "expect.json"))).RootElement;
    var failures = 0;
    foreach (var file in expect.EnumerateObject())
    {
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
        long open = 0;
        try
        {
            using var doc = DocumentLoader.Load(new MemoryStream(File.ReadAllBytes(Path.Combine(folder, file.Name))), file.Name);
            open = watch.ElapsedMilliseconds;
            if (file.Value.ValueKind == JsonValueKind.String)
                problems.Add("should have been refused");
            var text = Flat(doc.PlainText());
            foreach (var word in file.Value.ValueKind == JsonValueKind.Array ? file.Value.EnumerateArray().Select(w => w.GetString()!) : [])
                if (text.Contains(Flat(word.TrimStart('!')), StringComparison.Ordinal) == word.StartsWith('!'))
                    problems.Add((word.StartsWith('!') ? "shows " : "lacks ") + word);
            foreach (var mode in new[] { ViewMode.Reading, ViewMode.Original })
            {
                doc.Html(mode, new ReaderSettings(ThemeCatalog.Get("Daylight")));
                for (var p = 1; p <= doc.PageCount; p++)
                    doc.PageHtml(p, mode);
            }
        }
        catch (DocumentReadException ex)
        {
            if (file.Value.ValueKind != JsonValueKind.String)
                problems.Add("refused: " + ex.Message);
        }
        catch (Exception ex)
        {
            problems.Add($"{ex.GetType().Name}: {ex.Message}");
        }
        failures += problems.Count > 0 ? 1 : 0;
        Console.WriteLine($"{(problems.Count == 0 ? "ok  " : "FAIL")} {file.Name,-28} open {open,5} ms  {string.Join("; ", problems)}");
    }
    Console.WriteLine($"{failures} failure(s)");
    return failures == 0 ? 0 : 1;
}

static int Damage(string folder, int seconds)
{
    var files = Directory.GetFiles(folder).Where(f => new FileInfo(f).Length is > 100 and < 400_000 && !f.EndsWith(".json") && !Path.GetFileName(f).StartsWith("cut-off")).Order().ToArray();
    var stop = DateTime.UtcNow.AddSeconds(seconds);
    var bad = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
    var runs = 0;
    Parallel.For(0, Environment.ProcessorCount, worker =>
    {
        var random = new Random(worker + 1);
        while (DateTime.UtcNow < stop)
        {
            var file = files[random.Next(files.Length)];
            var seed = random.Next();
            var bytes = Harm(File.ReadAllBytes(file), new Random(seed));
            var watch = Stopwatch.StartNew();
            string? problem = null;
            try
            {
                using var doc = DocumentLoader.Load(new MemoryStream(bytes), Path.GetFileName(file));
                foreach (var mode in new[] { ViewMode.Reading, ViewMode.Original })
                {
                    doc.Html(mode, new ReaderSettings(ThemeCatalog.Get("Daylight")));
                    for (var p = 1; p <= Math.Min(3, doc.PageCount); p++)
                        doc.PageHtml(p, mode);
                    foreach (var s in doc.Model?.Sheets ?? [])
                        SheetRenderer.Rows(s, 0, 50, mode);
                }
            }
            catch (DocumentReadException) { }
            catch (Exception ex)
            {
                var place = ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("VisaryNotes.Core"))?.Trim() ?? "";
                problem = $"{ex.GetType().Name} {place}";
            }
            if (watch.ElapsedMilliseconds > 8000)
                problem = "took " + watch.ElapsedMilliseconds + " ms";
            if (problem is not null)
                bad.TryAdd(problem, $"{Path.GetFileName(file)} seed {seed}");
            Interlocked.Increment(ref runs);
        }
    });
    foreach (var (problem, where) in bad)
        Console.WriteLine($"FAIL {problem}  ({where})");
    Console.WriteLine($"{runs} damaged files, {bad.Count} kind(s) of failure");
    return bad.IsEmpty ? 0 : 1;
}

// Inside a zip the parts are damaged one by one, or nothing would get past the zip's own checks.
static byte[] Harm(byte[] data, Random random)
{
    if (data[0] != 'P' || data[1] != 'K' || random.Next(6) == 0)
    {
        for (var i = random.Next(1, 12); i > 0; i--)
            data[random.Next(data.Length)] = (byte)random.Next(256);
        return random.Next(5) == 0 ? data[..random.Next(data.Length)] : data;
    }
    using var source = new System.IO.Compression.ZipArchive(new MemoryStream(data));
    using var made = new MemoryStream();
    using (var target = new System.IO.Compression.ZipArchive(made, System.IO.Compression.ZipArchiveMode.Create, true))
    {
        var victim = random.Next(source.Entries.Count);
        for (var i = 0; i < source.Entries.Count; i++)
        {
            if (i == victim && random.Next(4) == 0)
                continue;
            using var input = source.Entries[i].Open();
            using var part = new MemoryStream();
            input.CopyTo(part);
            var bytes = part.ToArray();
            if (i == victim && bytes.Length > 0)
            {
                var text = System.Text.Encoding.UTF8.GetString(bytes);
                // Numbers and attributes changed to odd values keep the XML valid and go deepest.
                text = System.Text.RegularExpressions.Regex.Replace(text, "\"(-?[0-9]+)\"", m => random.Next(8) == 0 ? "\"" + new[] { "-1", "0", "99999999999", "x", "", "2147483647" }[random.Next(6)] + "\"" : m.Value);
                bytes = System.Text.Encoding.UTF8.GetBytes(text);
            }
            using var output = target.CreateEntry(source.Entries[i].FullName, System.IO.Compression.CompressionLevel.Fastest).Open();
            output.Write(bytes);
        }
    }
    return made.ToArray();
}

static string Flat(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
