using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using VisaryNotes.Core.Data;

namespace VisaryNotes.Core.Rendering;

/// <summary>Markdown to HTML with Markdig.</summary>
public static partial class MarkdownRenderer
{
    // Raw HTML is disabled: Markdown files are untrusted and the viewer must never run their scripts.
    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseYamlFrontMatter()
        .DisableHtml()
        .Build();

    /// <param name="loadImage">Returns bytes and a MIME type for a relative image path, or null when it cannot be found.</param>
    /// <param name="sayTime">Words for a task's reminder time and whether it has an hour. Left out, the time stays as it is written.</param>
    public static string ToHtml(string markdown, Func<string, (byte[] Data, string Mime)?>? loadImage = null, Func<DateTime, bool, string>? sayTime = null)
    {
        var doc = Markdown.Parse(markdown, Pipeline);

        if (sayTime is not null)
            foreach (var text in doc.Descendants<TaskList>().SelectMany(t => t.Parent!.OfType<LiteralInline>()).ToList())
                if (NoteTasks.FindDue(text.Content.ToString()) is { } due)
                {
                    var all = text.Content.ToString();
                    text.InsertBefore(new LiteralInline(all[..due.Start]));
                    text.InsertBefore(new HtmlInline($" <span class=\"due\">{System.Net.WebUtility.HtmlEncode(sayTime(due.Due, due.HasTime))}</span>"));
                    text.ReplaceBy(new LiteralInline(all[(due.Start + due.Length)..]));
                }

        foreach (var link in doc.Descendants<LinkInline>().ToList())
        {
            if (!link.IsImage || string.IsNullOrEmpty(link.Url))
                continue;
            var url = link.Url;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // The app never goes online. A picture on the web becomes a link the reader can choose to open.
                link.IsImage = false;
                if (link.FirstChild is null)
                    link.AppendChild(new LiteralInline(url));
                continue;
            }
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;
            var image = loadImage?.Invoke(Uri.UnescapeDataString(url));
            link.Url = image is { } i ? $"data:{i.Mime};base64,{Convert.ToBase64String(i.Data)}" : "";
        }

        var writer = new StringWriter();
        var renderer = new Markdig.Renderers.HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        var front = doc.Descendants<YamlFrontMatterBlock>().FirstOrDefault();
        if (front is not null)
        {
            writer.Write("<aside class=\"front-matter\"><pre>");
            writer.Write(System.Net.WebUtility.HtmlEncode(front.Lines.ToString()));
            writer.Write("</pre></aside>");
            doc.Remove(front);
        }
        renderer.Render(doc);
        writer.Flush();
        return "<main class=\"reading\">" + writer + "</main>";
    }

    [GeneratedRegex(@"^(?:(?:#{1,6}|>|[-*+])\s+|\[[ xX]\]\s*)+")]
    private static partial Regex LineMarks();

    [GeneratedRegex(@"(\*\*|__|~~|`)(.+?)\1")]
    private static partial Regex WordMarks();

    /// <summary>The first line with words in it, without its Markdown marks and reminder time, used as a note title.</summary>
    public static string TitleOf(string markdown)
    {
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "---")
                continue;
            line = WordMarks().Replace(LineMarks().Replace(NoteTasks.WithoutDue(line) + " ", ""), "$2").TrimStart('#', ' ').Trim();
            if (line.Length > 0)
                return line;
        }
        return "Untitled";
    }

    /// <summary>The note without the heading it starts with, for a place that shows its title already.</summary>
    public static string WithoutTitle(string markdown)
    {
        var text = markdown.TrimStart('\n', '\r', ' ');
        var end = text.IndexOf('\n');
        return !text.StartsWith("# ", StringComparison.Ordinal) ? markdown : end < 0 ? "" : text[(end + 1)..];
    }

    /// <summary>Markdown stripped to plain text for .txt export and search snippets.</summary>
    public static string ToPlainText(string markdown) => Markdown.ToPlainText(markdown, Pipeline).Trim();
}
