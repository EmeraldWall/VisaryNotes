using System.Text.Json;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Rendering;
using VisaryNotes.Core.Theming;

// PageExport <output folder> <file>...
// For each file: name.reading.html and name.original.html, and for a PDF name.pages.json with every page's words and
// reflowed text, which check.py hands to the page the way the app does.
var output = args[0];
Directory.CreateDirectory(output);
var theme = Environment.GetEnvironmentVariable("VN_THEME") ?? "Daylight";
var settings = new ReaderSettings(ThemeCatalog.Get(theme), TopInsetPx: 48, BottomInsetPx: 132);
foreach (var path in args.Skip(1))
{
    var name = Path.GetFileName(path);
    using var stream = File.OpenRead(path);
    using var doc = DocumentLoader.Load(stream, name);
    File.WriteAllText(Path.Combine(output, name + ".reading.html"), doc.Html(ViewMode.Reading, settings));
    File.WriteAllText(Path.Combine(output, name + ".original.html"), doc.Html(ViewMode.Original, settings));
    if (doc.Pdf is not { } pdf)
        continue;
    var pages = Enumerable.Range(1, pdf.Pages.Count).Select(n => new
    {
        words = JsonDocument.Parse(HtmlRenderer.WordsJson(pdf.Words(n))).RootElement,
        html = HtmlRenderer.Fragment(pdf.Blocks(n)),
        text = pdf.PageText(n)
    });
    File.WriteAllText(Path.Combine(output, name + ".pages.json"), JsonSerializer.Serialize(pages));
}
