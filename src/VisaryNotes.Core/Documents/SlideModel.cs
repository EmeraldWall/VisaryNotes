using System.Text;

namespace VisaryNotes.Core.Documents;

public enum ShapeKind { Rectangle, Rounded, Ellipse, Line, Path }

public enum Anchor { Top, Middle, Bottom }

/// <summary>One paragraph on a slide. Sizes are in points of the slide.</summary>
public sealed class SlideParagraph
{
    public List<Run> Runs { get; } = [];
    public TextAlign Align { get; set; } = TextAlign.Start;
    public int Level { get; set; }
    /// <summary>The bullet or number in front, or null.</summary>
    public string? Bullet { get; set; }
    public string? BulletColor { get; set; }
    public bool Numbered { get; set; }
    public double IndentPt { get; set; }
    public double HangPt { get; set; }
    public double SpaceBeforePt { get; set; }
    public double SpaceAfterPt { get; set; }
    /// <summary>Line height as a share of the normal one.</summary>
    public double LineHeight { get; set; } = 1;
    /// <summary>The place of this paragraph in the file, where it can be changed. See <see cref="PptxEditor.Place"/>.</summary>
    public int? Source { get; init; }

    public string Text => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>Something on a slide. The box is in percent of the slide.</summary>
public sealed class SlideShape
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double Rotation { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public ShapeKind Kind { get; set; }
    /// <summary>An SVG path in a box of 100 by 100, for shapes drawn freely.</summary>
    public string? Path { get; set; }
    /// <summary>A CSS colour or gradient.</summary>
    public string? Fill { get; set; }
    public string? LineColor { get; set; }
    public double LinePt { get; set; }
    public byte[]? Image { get; set; }
    public string? ImageMime { get; set; }
    /// <summary>The part of the picture that is cut off: left, top, right, bottom, in shares of the picture.</summary>
    public (double L, double T, double R, double B) Crop { get; set; }
    public string? Alt { get; set; }
    public List<SlideParagraph> Text { get; } = [];
    public Anchor Anchor { get; set; }
    /// <summary>Space inside the box in points: left, top, right, bottom.</summary>
    public (double L, double T, double R, double B) Inset { get; set; } = (7.2, 3.6, 7.2, 3.6);
    public TableBlock? Table { get; set; }
    public List<double> ColumnShares { get; } = [];
    public Chart? Chart { get; set; }
    /// <summary>Set for something that cannot be drawn, such as a diagram, with what it is.</summary>
    public string? Missing { get; set; }
    public bool IsTitle { get; set; }
    /// <summary>From the slide's own content, not its background design.</summary>
    public bool IsContent { get; set; }
}

public sealed class Slide
{
    public required int Number { get; init; }
    /// <summary>The place in the file's own list of slides, which counts hidden ones too.</summary>
    public int Place { get; init; }
    public string Title { get; set; } = "";
    /// <summary>A CSS background.</summary>
    public string Background { get; set; } = "#FFFFFF";
    public byte[]? BackgroundImage { get; set; }
    public string? BackgroundMime { get; set; }
    public List<SlideShape> Shapes { get; } = [];
    public string Notes { get; set; } = "";

    internal void AppendPlainText(StringBuilder sb)
    {
        foreach (var b in ToBlocks())
            b.AppendPlainText(sb);
    }

    /// <summary>The slide as running text: its title, then the rest from top to bottom, then the speaker's notes.</summary>
    public IReadOnlyList<Block> ToBlocks()
    {
        var blocks = new List<Block>();
        var title = Shapes.FirstOrDefault(s => s.IsTitle && s.Text.Any(p => p.Text.Trim().Length > 0));
        var lines = title?.Text.Where(p => p.Text.Trim().Length > 0).ToList();
        // A title of several paragraphs is shown as one here, so it is changed on the slide.
        var heading = new Heading(2) { Source = lines is [var only] ? only.Source : null };
        if (title is not null)
            heading.Runs.Add(new Run(string.Join(' ', lines!.Select(p => p.Text.ReplaceLineEndings(" ").Trim())), TextStyle.Plain));
        else if (Title.Length > 0)
            heading.Runs.Add(new Run(Title, TextStyle.Plain));
        if (heading.Runs.Count > 0)
            blocks.Add(heading);

        // Boxes side by side read left to right: those that overlap in height by half count as one row.
        var rest = Shapes.Where(s => s.IsContent && s != title).OrderBy(s => s.Y).ToList();
        while (rest.Count > 0)
        {
            var first = rest[0];
            var row = rest.Where(s => Math.Min(s.Y + s.Height, first.Y + first.Height) - Math.Max(s.Y, first.Y) >= Math.Min(s.Height, first.Height) * 0.5).DefaultIfEmpty(first).OrderBy(s => s.X).ToList();
            foreach (var s in row)
                Add(blocks, s);
            rest.RemoveAll(row.Contains);
        }
        if (Notes.Trim().Length > 0)
        {
            var quote = new Quote();
            foreach (var line in Notes.Split('\n').Where(l => l.Trim().Length > 0))
                quote.Blocks.Add(Plain(line.Trim()));
            blocks.Add(quote);
        }
        return blocks;
    }

    private static Paragraph Plain(string text) => new() { Runs = { new Run(text, TextStyle.Plain) } };

    private static void Add(List<Block> blocks, SlideShape s)
    {
        if (s.Table is not null)
            blocks.Add(s.Table);
        // Small pictures are logos and icons.
        if (s.Image is not null && s.Width * s.Height > 300)
            blocks.Add(new ImageBlock(s.Image, s.ImageMime!, s.Alt));
        if (s.Chart is { } chart)
        {
            if (chart.Title.Length > 0)
                blocks.Add(new Paragraph { Runs = { new Run(chart.Title, new TextStyle { Bold = true }) } });
            blocks.Add(chart.ToTable());
        }
        if (s.Missing is not null)
            blocks.Add(new Paragraph { Runs = { new Run($"[{s.Missing}]", new TextStyle { Italic = true }) } });
        ListBlock? list = null;
        foreach (var p in s.Text)
        {
            if (p.Text.Trim().Length == 0)
                continue;
            var para = new Paragraph { Source = p.Source };
            // Colours and sizes belong to the slide's design. Bold, italics and links belong to the text.
            para.Runs.AddRange(p.Runs.Select(r => r with { Style = new TextStyle { Bold = r.Style.Bold, Italic = r.Style.Italic, Underline = r.Style.Underline, Strike = r.Style.Strike, Superscript = r.Style.Superscript, Subscript = r.Style.Subscript } }));
            if (p.Bullet is null)
            {
                list = null;
                blocks.Add(para);
                continue;
            }
            if (list is null || p.Level == 0 && list.Ordered != p.Numbered)
                blocks.Add(list = new ListBlock { Ordered = p.Numbered });
            var target = list;
            for (var i = 0; i < p.Level && target.Items.Count > 0; i++)
            {
                if (target.Items[^1].LastOrDefault() is not ListBlock inner)
                    target.Items[^1].Add(inner = new ListBlock { Ordered = p.Numbered });
                target = inner;
            }
            target.Items.Add([para]);
        }
    }
}
