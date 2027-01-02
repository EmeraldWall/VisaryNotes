using System.Globalization;
using System.Text;
using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Reads PowerPoint presentations (.pptx, Office Open XML PresentationML, ECMA-376). Each visible slide becomes shapes
/// with their place, colours and text, so it can be drawn as it looks. What a slide leaves out comes from its layout,
/// then its master, then the theme, as PowerPoint does. Charts and diagrams are named, not drawn.
/// </summary>
public sealed class PptxReader
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = OfficePackage.A;
    private static readonly XNamespace R = OfficePackage.R;
    private const double EmuPerPoint = 12700;

    private readonly OfficePackage _package;
    private readonly Dictionary<string, Part> _parts = new();
    private readonly Dictionary<string, byte[]?> _images = new();
    private double _width = 9144000, _height = 6858000;

    /// <summary>A slide, layout or master with what it refers to.</summary>
    private sealed record Part(string Path, XElement Root, Dictionary<string, OfficePackage.Relationship> Rels, Part? Parent, ThemeColours Theme);

    /// <summary>Where a group puts its children: the child's own units, scaled and moved into the slide's.</summary>
    private readonly record struct Frame(double Sx, double Sy, double Dx, double Dy)
    {
        public static Frame Whole { get; } = new(1, 1, 0, 0);
    }

    private PptxReader(OfficePackage package) => _package = package;

    public static Document Read(Stream stream, string fileName)
    {
        using var package = new OfficePackage(ReadLimits.ReadAll(stream), "PowerPoint .pptx");
        return new PptxReader(package).Build(fileName);
    }

    /// <summary>The place of each paragraph of the slide being read, where it can be changed.</summary>
    private readonly Dictionary<XElement, int> _places = [];

    private Document Build(string fileName)
    {
        var main = _package.MainPart("ppt/presentation.xml");
        var root = _package.Xml(main);
        if (root?.Name != P + "presentation")
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var rels = _package.Relationships(main);
        if (root.Element(P + "sldSz") is { } size)
            (_width, _height) = (Math.Max(1, Emu(size, "cx")), Math.Max(1, Emu(size, "cy")));

        var doc = new Document { Format = DocumentFormat.Slides };
        doc.Page = new PageSetup(_width / 36000, _height / 36000, 0, 0, 0, 0);
        (doc.Title, doc.Author) = _package.Properties();
        var (number, place) = (0, -1);
        foreach (var id in root.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? [])
        {
            place++;
            if (!rels.TryGetValue((string?)id.Attribute(R + "id") ?? "", out var rel) || Load(rel.Target) is not { } part)
                continue;
            if ((string?)part.Root.Attribute("show") is "0" or "false")
                continue;
            doc.Slides.Add(ReadSlide(part, ++number, place));
        }
        if (string.IsNullOrWhiteSpace(doc.Title) || doc.Title.Equals("PowerPoint Presentation", StringComparison.OrdinalIgnoreCase))
            doc.Title = doc.Slides.FirstOrDefault()?.Title is { Length: > 0 } first ? first : Path.GetFileNameWithoutExtension(fileName);
        return doc;
    }

    private Part? Load(string path)
    {
        if (_parts.TryGetValue(path, out var known))
            return known;
        if (_parts.Count > ReadLimits.MaxZipEntries || _package.Xml(path) is not { } root)
            return null;
        var rels = _package.Relationships(path);
        var above = root.Name == P + "sld" ? "/slideLayout" : root.Name == P + "sldLayout" ? "/slideMaster" : null;
        var parent = above is null ? null : rels.Values.FirstOrDefault(r => r.Type.EndsWith(above, StringComparison.Ordinal)) is { } up && up.Target != path ? Load(up.Target) : null;
        var theme = parent?.Theme ?? new ThemeColours(_package.Xml(rels.Values.FirstOrDefault(r => r.Type.EndsWith("/theme", StringComparison.Ordinal))?.Target));
        return _parts[path] = new Part(path, root, rels, parent, theme);
    }

    private Slide ReadSlide(Part part, int number, int place)
    {
        var slide = new Slide { Number = number, Place = place };
        _places.Clear();
        // The simpler shape for older programs is a copy. Changing it would leave the one PowerPoint shows as it was.
        foreach (var (p, i) in part.Root.Descendants(A + "p").Select((p, i) => (p, i)))
            if (!p.Ancestors().Any(x => x.Name.LocalName == "Fallback"))
                _places[p] = PptxEditor.Place(place, i);
        for (var p = part; p is not null; p = p.Parent)
            if (p.Root.Element(P + "cSld")?.Element(P + "bg") is { } bg)
            {
                Background(bg, p, part, slide);
                break;
            }
        // The design comes first, so it lies behind: the master's shapes, then the layout's, then the slide's own.
        var chain = new List<Part>();
        for (var p = part; p is not null; p = p.Parent)
        {
            chain.Insert(0, p);
            if ((string?)p.Root.Attribute("showMasterSp") is "0" or "false")
                break;
        }
        foreach (var p in chain)
            Shapes(p.Root.Element(P + "cSld")?.Element(P + "spTree"), p, part, Frame.Whole, slide, own: p == part, 0);
        slide.Title = slide.Shapes.FirstOrDefault(s => s.IsTitle)?.Text.Select(t => t.Text.ReplaceLineEndings(" ").Trim()).FirstOrDefault(t => t.Length > 0) ?? "";
        if (part.Rels.Values.FirstOrDefault(r => r.Type.EndsWith("/notesSlide", StringComparison.Ordinal)) is { } notes)
        {
            var body = _package.Xml(notes.Target)?.Descendants(P + "sp").FirstOrDefault(s => (string?)Placeholder(s)?.Attribute("type") == "body");
            slide.Notes = string.Join('\n', body?.Descendants(A + "p").Select(t => string.Concat(t.Descendants(A + "t").Select(x => x.Value))) ?? []).Trim();
        }
        return slide;
    }

    private void Background(XElement bg, Part from, Part slidePart, Slide slide)
    {
        if (bg.Element(P + "bgPr") is { } own)
        {
            if (own.Element(A + "blipFill") is { } blip && Picture(blip, from) is { } image)
            {
                slide.BackgroundImage = image;
                slide.BackgroundMime = OdtReader.DetectImageMime(image);
            }
            else if (Fill(own, from, slidePart) is { } fill and not "none")
            {
                slide.Background = fill;
            }
        }
        else if (bg.Element(P + "bgRef") is { } reference && Colour(reference.Elements().FirstOrDefault(), slidePart) is { } colour)
        {
            slide.Background = colour;
        }
    }

    private static XElement? Placeholder(XElement shape) => shape.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(P + "nvPr")?.Element(P + "ph");

    private void Shapes(XElement? tree, Part part, Part slidePart, Frame frame, Slide slide, bool own, int depth)
    {
        if (tree is null || depth > 32)
            return;
        foreach (var e in tree.Elements())
        {
            var item = e;
            // Newer content comes with a picture or simpler shape for programs that do not know it.
            if (e.Name.LocalName == "AlternateContent")
            {
                Shapes(e.Elements().FirstOrDefault(x => x.Name.LocalName == "Fallback"), part, slidePart, frame, slide, own, depth + 1);
                continue;
            }
            if ((string?)item.Elements().FirstOrDefault(x => x.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(P + "cNvPr")?.Attribute("hidden") is "1" or "true")
                continue;
            switch (item.Name.LocalName)
            {
                case "grpSp":
                    var x = item.Element(P + "grpSpPr")?.Element(A + "xfrm");
                    var inner = frame;
                    if (x?.Element(A + "off") is { } off && x.Element(A + "ext") is { } ext && x.Element(A + "chOff") is { } cOff && x.Element(A + "chExt") is { } cExt)
                    {
                        var sx = Emu(cExt, "cx") > 0 ? Emu(ext, "cx") / Emu(cExt, "cx") : 1;
                        var sy = Emu(cExt, "cy") > 0 ? Emu(ext, "cy") / Emu(cExt, "cy") : 1;
                        inner = new Frame(frame.Sx * sx, frame.Sy * sy, frame.Dx + frame.Sx * (Emu(off, "x") - Emu(cOff, "x") * sx), frame.Dy + frame.Sy * (Emu(off, "y") - Emu(cOff, "y") * sy));
                    }
                    Shapes(item, part, slidePart, inner, slide, own, depth + 1);
                    break;
                case "sp" or "cxnSp":
                    if (ReadShape(item, part, slidePart, frame, own, slide.Number) is { } shape)
                        slide.Shapes.Add(shape);
                    break;
                case "pic":
                    if (ReadPicture(item, part, slidePart, frame, own) is { } picture)
                        slide.Shapes.Add(picture);
                    break;
                case "graphicFrame":
                    if (ReadFrame(item, part, slidePart, frame, own) is { } graphic)
                        slide.Shapes.Add(graphic);
                    break;
            }
        }
    }

    /// <summary>The same placeholder on the layout and the master, nearest first.</summary>
    private static List<XElement> Inherited(XElement? ph, Part part)
    {
        var found = new List<XElement>();
        if (ph is null)
            return found;
        var type = (string?)ph.Attribute("type") ?? "body";
        var idx = (string?)ph.Attribute("idx");
        for (var p = part.Parent; p is not null; p = p.Parent)
        {
            var candidates = p.Root.Descendants(P + "sp").Select(s => (Shape: s, Ph: Placeholder(s))).Where(c => c.Ph is not null).ToList();
            var match = candidates.FirstOrDefault(c => idx is not null && (string?)c.Ph!.Attribute("idx") == idx).Shape
                ?? candidates.FirstOrDefault(c => Same((string?)c.Ph!.Attribute("type") ?? "body", type)).Shape;
            if (match is null)
                continue;
            found.Add(match);
            // The layout may call it by another type, which is the one the master knows.
            type = (string?)Placeholder(match)!.Attribute("type") ?? type;
        }
        return found;
    }

    private static bool Same(string a, string b) => Family(a) == Family(b);

    private static string Family(string type) => type switch { "ctrTitle" => "title", "subTitle" or "obj" => "body", _ => type };

    private SlideShape? ReadShape(XElement e, Part part, Part slidePart, Frame frame, bool own, int number)
    {
        var ph = Placeholder(e);
        // Placeholders on a layout or master are only patterns for the slide to fill in.
        if (ph is not null && !own)
            return null;
        var type = ph is null ? null : (string?)ph.Attribute("type") ?? "body";
        var above = Inherited(ph, part);
        var props = e.Element(P + "spPr");
        var transform = props?.Element(A + "xfrm") ?? above.Select(s => s.Element(P + "spPr")?.Element(A + "xfrm")).FirstOrDefault(x => x is not null);
        var shape = new SlideShape { IsContent = own && type is not ("sldNum" or "dt" or "ftr"), IsTitle = type is "title" or "ctrTitle", Alt = AltText(e) };
        if (!Place(shape, transform, frame))
            return null;

        var preset = (string?)(props?.Element(A + "prstGeom") ?? above.Select(s => s.Element(P + "spPr")?.Element(A + "prstGeom")).FirstOrDefault(g => g is not null))?.Attribute("prst") ?? "rect";
        shape.Kind = preset switch
        {
            "ellipse" => ShapeKind.Ellipse,
            "roundRect" or "round2SameRect" or "flowChartAlternateProcess" => ShapeKind.Rounded,
            "line" or "straightConnector1" => ShapeKind.Line,
            _ => ShapeKind.Rectangle
        };
        shape.Path = props?.Element(A + "custGeom") is { } free ? FreePath(free) : PresetPath(preset);
        if (shape.Path is not null)
            shape.Kind = ShapeKind.Path;
        else if (e.Name.LocalName == "cxnSp")
            shape.Kind = ShapeKind.Line;

        var style = e.Element(P + "style");
        shape.Fill = props is null ? null : Fill(props, part, slidePart);
        if (shape.Fill is null)
            foreach (var s in above)
                if (s.Element(P + "spPr") is { } sp && (shape.Fill = Fill(sp, part, slidePart)) is not null)
                    break;
        if (shape.Fill is null && style?.Element(A + "fillRef") is { } fillRef && (string?)fillRef.Attribute("idx") is not (null or "0"))
            shape.Fill = Colour(fillRef.Elements().FirstOrDefault(), slidePart);
        if (shape.Fill == "none")
            shape.Fill = null;
        if (props?.Element(A + "blipFill") is { } blip && Picture(blip, part) is { } image && OdtReader.DetectImageMime(image) is { } mime)
            (shape.Image, shape.ImageMime) = (image, mime);
        Line(shape, props?.Element(A + "ln"), style?.Element(A + "lnRef"), slidePart);

        if (e.Element(P + "txBody") is { } text)
        {
            ReadBody(shape, text, above, type, style?.Element(A + "fontRef"), part, slidePart, number);
            if (own && ph is not null && shape.Text.All(t => t.Text.Trim().Length == 0) && shape.Fill is null && shape.LineColor is null)
                return null;
        }
        return shape.Fill is null && shape.LineColor is null && shape.Image is null && shape.Text.Count == 0 ? null : shape;
    }

    private static string? AltText(XElement e) =>
        (string?)e.Elements().FirstOrDefault(x => x.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))?.Element(P + "cNvPr")?.Attribute("descr");

    private bool Place(SlideShape shape, XElement? transform, Frame f)
    {
        if (transform?.Element(A + "off") is not { } off || transform.Element(A + "ext") is not { } ext)
            return false;
        shape.X = (f.Dx + Emu(off, "x") * f.Sx) / _width * 100;
        shape.Y = (f.Dy + Emu(off, "y") * f.Sy) / _height * 100;
        shape.Width = Emu(ext, "cx") * f.Sx / _width * 100;
        shape.Height = Emu(ext, "cy") * f.Sy / _height * 100;
        shape.Rotation = Emu(transform, "rot") / 60000;
        shape.FlipX = (string?)transform.Attribute("flipH") is "1" or "true";
        shape.FlipY = (string?)transform.Attribute("flipV") is "1" or "true";
        return double.IsFinite(shape.X + shape.Y + shape.Width + shape.Height);
    }

    private SlideShape? ReadPicture(XElement e, Part part, Part slidePart, Frame frame, bool own)
    {
        var props = e.Element(P + "spPr");
        var transform = props?.Element(A + "xfrm") ?? Inherited(Placeholder(e), part).Select(s => s.Element(P + "spPr")?.Element(A + "xfrm")).FirstOrDefault(x => x is not null);
        var shape = new SlideShape { IsContent = own, Alt = AltText(e) };
        if (!Place(shape, transform, frame) || e.Element(P + "blipFill") is not { } fill)
            return null;
        var data = Picture(fill, part);
        if (OdtReader.DetectImageMime(data) is { } mime)
            (shape.Image, shape.ImageMime) = (data, mime);
        else
            shape.Missing = T("Picture in a format that cannot be shown");
        if (fill.Element(A + "srcRect") is { } crop)
            shape.Crop = (Emu(crop, "l") / 100000, Emu(crop, "t") / 100000, Emu(crop, "r") / 100000, Emu(crop, "b") / 100000);
        if ((string?)props?.Element(A + "prstGeom")?.Attribute("prst") is "ellipse")
            shape.Kind = ShapeKind.Ellipse;
        Line(shape, props?.Element(A + "ln"), null, slidePart);
        return shape;
    }

    private byte[]? Picture(XElement fill, Part part)
    {
        if (!part.Rels.TryGetValue((string?)fill.Element(A + "blip")?.Attribute(R + "embed") ?? "", out var rel) || rel.External)
            return null;
        if (!_images.TryGetValue(rel.Target, out var data))
            _images[rel.Target] = data = _package.Bytes(rel.Target);
        return data;
    }

    private SlideShape? ReadFrame(XElement e, Part part, Part slidePart, Frame frame, bool own)
    {
        var shape = new SlideShape { IsContent = own, Alt = AltText(e) };
        var x = e.Element(P + "xfrm");
        if (!Place(shape, x, frame))
            return null;
        var data = e.Element(A + "graphic")?.Element(A + "graphicData");
        if (data?.Element(A + "tbl") is not { } table)
        {
            var uri = (string?)data?.Attribute("uri") ?? "";
            if (data?.Elements().FirstOrDefault(c => c.Name.LocalName == "chart") is { } reference && part.Rels.TryGetValue((string?)reference.Attribute(R + "id") ?? "", out var rel)
                && (shape.Chart = Chart.Read(_package.Xml(rel.Target), slidePart.Theme, c => Colour(c, slidePart))) is not null)
                return shape;
            shape.Missing = uri.EndsWith("/chart", StringComparison.Ordinal) || uri.Contains("chartex", StringComparison.Ordinal) ? "Chart" : uri.EndsWith("/diagram", StringComparison.Ordinal) ? "Diagram" : "Object";
            if (shape.Missing == "Diagram")
                shape.Missing = DiagramText(data!, part) is { Length: > 0 } words ? T("Diagram: {0}", words) : shape.Missing;
            return shape;
        }
        var widths = table.Element(A + "tblGrid")?.Elements(A + "gridCol").Select(c => Emu(c, "w")).ToList() ?? [];
        var total = Math.Max(1, widths.Sum());
        shape.ColumnShares.AddRange(widths.Select(w => w / total * 100));
        shape.Table = new TableBlock();
        var look = table.Element(A + "tblPr");
        var firstRow = (string?)look?.Attribute("firstRow") is "1" or "true";
        var banded = (string?)look?.Attribute("bandRow") is "1" or "true";
        var accent = TableAccent((string?)look?.Element(A + "tableStyleId"), slidePart);
        foreach (var tr in table.Elements(A + "tr"))
        {
            var row = new List<TableCell>();
            foreach (var tc in tr.Elements(A + "tc"))
            {
                if ((string?)tc.Attribute("hMerge") is "1" or "true" || (string?)tc.Attribute("vMerge") is "1" or "true")
                    continue;
                var holder = new SlideShape();
                if (tc.Element(A + "txBody") is { } body)
                    ReadBody(holder, body, [], "table", null, part, slidePart, 0);
                var cell = new TableCell { IsHeader = firstRow && shape.Table.Rows.Count == 0, ColumnSpan = Math.Max(1, (int)Emu(tc, "gridSpan")), RowSpan = Math.Max(1, (int)Emu(tc, "rowSpan")) };
                foreach (var p in holder.Text)
                {
                    var para = new Paragraph { Style = new ParagraphStyle { Align = p.Align }, Source = p.Source };
                    para.Runs.AddRange(p.Runs);
                    cell.Blocks.Add(para);
                }
                cell.Fill = tc.Element(A + "tcPr") is { } pr && Fill(pr, part, slidePart) is { } fill and not "none" ? fill : null;
                if (cell.Fill is null && accent is not null && tc.Element(A + "tcPr")?.Element(A + "noFill") is null)
                {
                    cell.Fill = cell.IsHeader ? "#" + accent : "#" + Mix(accent, 255, banded && (shape.Table.Rows.Count - (firstRow ? 1 : 0)) % 2 == 0 ? 0.6 : 0.8);
                    if (cell.IsHeader)
                        foreach (var p in cell.Blocks.OfType<Paragraph>())
                            for (var i = 0; i < p.Runs.Count; i++)
                                p.Runs[i] = p.Runs[i] with { Style = p.Runs[i].Style with { Bold = true, Color = ThemeColours.IsLight(accent) ? "#000000" : "#FFFFFF" } };
                }
                row.Add(cell);
            }
            shape.Table.Rows.Add(row);
        }
        return shape;
    }

    /// <summary>
    /// The colour of PowerPoint's own table look, "Medium Style 2", which nearly every table on a slide has. Files name
    /// it by number and do not describe it.
    /// </summary>
    private static string? TableAccent(string? id, Part slidePart) => id switch
    {
        "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}" => slidePart.Theme["accent1"],
        "{21E4AEA4-8DFA-4A89-87EB-49C32662AFE0}" => slidePart.Theme["accent2"],
        "{F5AB1C69-6EDB-4FF4-983F-18BD219EF322}" => slidePart.Theme["accent3"],
        "{00A15C55-8517-42AA-B614-E9B94910E393}" => slidePart.Theme["accent4"],
        "{7DF18680-E054-41AD-8BC1-D1AEF772440D}" => slidePart.Theme["accent5"],
        "{93296810-A885-4BE3-A3E7-6D5BEEA58F35}" => slidePart.Theme["accent6"],
        "{073A0DAA-6AF3-43AB-8588-CEC1D06C72B9}" => slidePart.Theme["dk1"],
        _ => null
    };

    /// <summary>The words of a diagram, which are kept apart from its drawing.</summary>
    private string DiagramText(XElement data, Part part)
    {
        var id = (string?)data.Elements().FirstOrDefault(x => x.Name.LocalName == "relIds")?.Attribute(R + "dm");
        if (id is null || !part.Rels.TryGetValue(id, out var rel))
            return "";
        var texts = _package.Xml(rel.Target)?.Descendants(A + "p").Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value)).Trim()).Where(t => t.Length > 0) ?? [];
        return string.Join(", ", texts.Take(40));
    }

    // Text

    private void ReadBody(SlideShape shape, XElement body, List<XElement> above, string? type, XElement? fontRef, Part part, Part slidePart, int number)
    {
        var bodies = new List<XElement> { body };
        bodies.AddRange(above.Select(s => s.Element(P + "txBody")).OfType<XElement>());
        string? Prop(string name) => bodies.Select(b => (string?)b.Element(A + "bodyPr")?.Attribute(name)).FirstOrDefault(v => v is not null);
        double Inset(string name, double usual) => double.TryParse(Prop(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v / EmuPerPoint : usual;
        shape.Anchor = Prop("anchor") switch { "ctr" => Anchor.Middle, "b" => Anchor.Bottom, _ => Anchor.Top };
        shape.Inset = (Inset("lIns", 7.2), Inset("tIns", 3.6), Inset("rIns", 7.2), Inset("bIns", 3.6));
        var fit = body.Element(A + "bodyPr")?.Element(A + "normAutofit");
        var scale = fit?.Attribute("fontScale") is null ? 1 : Emu(fit, "fontScale") / 100000;
        var tighter = fit?.Attribute("lnSpcReduction") is null ? 0 : Emu(fit, "lnSpcReduction") / 100000;

        // Styles from near to far: the box itself, the same box on the layout and master, then the master's own text styles.
        var master = slidePart;
        while (master.Parent is not null) master = master.Parent;
        var family = type is null or "table" ? "otherStyle" : Family(type) switch { "title" => "titleStyle", "body" => "bodyStyle", _ => "otherStyle" };
        var styles = bodies.Select(b => b.Element(A + "lstStyle")).OfType<XElement>().ToList();
        if (master.Root.Element(P + "txStyles")?.Element(P + family) is { } general)
            styles.Add(general);
        var refColour = fontRef is null ? null : Colour(fontRef.Elements().FirstOrDefault(), slidePart);

        var counters = new int[10];
        foreach (var p in body.Elements(A + "p"))
        {
            var own = p.Element(A + "pPr");
            var level = Math.Clamp((int)Emu(own, "lvl"), 0, 8);
            var levels = styles.Select(s => s.Element(A + $"lvl{level + 1}pPr")).OfType<XElement>().ToList();
            if (own is not null) levels.Insert(0, own);
            string? Attr(string name) => levels.Select(l => (string?)l.Attribute(name)).FirstOrDefault(v => v is not null);
            XElement? Child(params string[] names) => levels.Select(l => names.Select(n => l.Element(A + n)).FirstOrDefault(c => c is not null)).FirstOrDefault(c => c is not null);

            var para = new SlideParagraph
            {
                Source = _places.TryGetValue(p, out var place) ? place : null,
                Level = level,
                Align = Attr("algn") switch { "ctr" => TextAlign.Center, "r" => TextAlign.End, "just" or "dist" => TextAlign.Justify, _ => TextAlign.Start },
                IndentPt = Num(Attr("marL")) / EmuPerPoint,
                HangPt = Num(Attr("indent")) / EmuPerPoint
            };
            var runDefaults = levels.Select(l => l.Element(A + "defRPr")).OfType<XElement>().ToList();
            foreach (var r in p.Elements())
            {
                switch (r.Name.LocalName)
                {
                    case "r" or "fld":
                        var text = r.Element(A + "t")?.Value ?? "";
                        if (r.Name.LocalName == "fld" && (string?)r.Attribute("type") == "slidenum" && number > 0)
                            text = number.ToString(CultureInfo.InvariantCulture);
                        if (text.Length > 0)
                            para.Runs.Add(Style(r.Element(A + "rPr"), text));
                        break;
                    case "br":
                        para.Runs.Add(Style(r.Element(A + "rPr"), "\n"));
                        break;
                }
            }
            var size = para.Runs.Count > 0 ? para.Runs.Max(r => r.Style.FontSizePt ?? 18) : Style(p.Element(A + "endParaRPr"), "x").Style.FontSizePt ?? 18;
            if (para.Runs.Count == 0)
                para.Runs.Add(new Run("", new TextStyle { FontSizePt = size }));

            double Spacing(string name, double usual, double full)
            {
                var s = Child(name);
                return s?.Element(A + "spcPct") is { } pct ? Emu(pct, "val") / 100000 * full : s?.Element(A + "spcPts") is { } pts ? Emu(pts, "val") / 100 : usual;
            }
            para.SpaceBeforePt = Spacing("spcBef", 0, size * 1.2);
            para.SpaceAfterPt = Spacing("spcAft", 0, size * 1.2);
            para.LineHeight = Child("lnSpc")?.Element(A + "spcPts") is { } fixedLine ? Emu(fixedLine, "val") / 100 / (size * 1.2) : Math.Max(0.6, Spacing("lnSpc", 1, 1) - tighter);

            if (Child("buNone", "buChar", "buAutoNum", "buBlip") is { } bullet && bullet.Name.LocalName != "buNone" && para.Text.Trim().Length > 0)
            {
                para.Numbered = bullet.Name.LocalName == "buAutoNum";
                para.Bullet = para.Numbered
                    ? Counter((string?)bullet.Attribute("type") ?? "arabicPeriod", counters[level]++ + Math.Max(1, (int)Emu(bullet, "startAt")))
                    : Symbol((string?)bullet.Attribute("char"));
                para.BulletColor = Child("buClr") is { } bc ? Colour(bc.Elements().FirstOrDefault(), slidePart) : null;
                for (var i = level + 1; i < counters.Length; i++) counters[i] = 0;
            }
            else if (para.Text.Trim().Length > 0)
            {
                Array.Clear(counters);
            }
            shape.Text.Add(para);

            Run Style(XElement? rPr, string text)
            {
                var from = runDefaults;
                string? Get(string name) => (string?)rPr?.Attribute(name) ?? from.Select(d => (string?)d.Attribute(name)).FirstOrDefault(v => v is not null);
                var fillOwner = new[] { rPr }.Concat(from).FirstOrDefault(d => d?.Element(A + "solidFill") is not null || d?.Element(A + "gradFill") is not null);
                var ownColour = rPr?.Element(A + "solidFill") is not null || rPr?.Element(A + "gradFill") is not null;
                var colour = !ownColour && refColour is not null && type is null ? refColour
                    : Colour((fillOwner?.Element(A + "solidFill") ?? fillOwner?.Element(A + "gradFill")?.Descendants(A + "gs").FirstOrDefault())?.Elements().FirstOrDefault(), slidePart) ?? refColour;
                var face = (string?)rPr?.Element(A + "latin")?.Attribute("typeface") ?? from.Select(d => (string?)d.Element(A + "latin")?.Attribute("typeface")).FirstOrDefault(v => v is not null);
                face = face switch { null => slidePart.Theme.MinorFont, ['+', 'm', 'j', ..] => slidePart.Theme.MajorFont, ['+', ..] => slidePart.Theme.MinorFont, _ => face };
                var baseline = Num(Get("baseline"));
                var link = rPr?.Element(A + "hlinkClick") is { } click && part.Rels.TryGetValue((string?)click.Attribute(R + "id") ?? "", out var rel) && rel.External ? rel.Target : null;
                return new Run(Get("cap") == "all" ? text.ToUpperInvariant() : text, new TextStyle
                {
                    Bold = Get("b") is "1" or "true",
                    Italic = Get("i") is "1" or "true",
                    Underline = Get("u") is not (null or "none") || link is not null,
                    Strike = Get("strike") is "sngStrike" or "dblStrike",
                    Superscript = baseline > 0,
                    Subscript = baseline < 0,
                    FontSizePt = Math.Round((Get("sz") is { } sz ? Num(sz) / 100 : 18) * scale, 2),
                    FontFamily = face,
                    Color = colour
                }, link);
            }
        }
    }

    /// <summary>Bullets from symbol fonts are private letters that no other font has.</summary>
    private static string Symbol(string? c) => c switch
    {
        null or "" => "\u2022",
        "\u00A7" or "\uF0A7" or "n" or "\uF06E" => "\u25AA",
        "\u00D8" or "\uF0D8" => "\u25B8",
        "\u00FC" or "\uF0FC" => "\u2713",
        "v" or "\uF076" => "\u2756",
        "\u00A8" or "\uF0A8" or "q" or "\uF071" => "\u25A1",
        "o" => "\u25CB",
        _ when c[0] is >= '\uE000' and <= '\uF8FF' => "\u2022",
        _ => c
    };

    private static string Counter(string type, int n)
    {
        string Letters() { var s = ""; for (var v = n; v > 0; v = (v - 1) / 26) s = (char)('a' + (v - 1) % 26) + s; return s; }
        string Roman()
        {
            var sb = new StringBuilder();
            var v = Math.Min(n, 3999);
            foreach (var (value, mark) in new[] { (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i") })
                for (; v >= value; v -= value) sb.Append(mark);
            return sb.ToString();
        }
        var core = type.StartsWith("alpha", StringComparison.Ordinal) ? Letters() : type.StartsWith("roman", StringComparison.Ordinal) ? Roman() : n.ToString(CultureInfo.InvariantCulture);
        if (type.Contains("Uc", StringComparison.Ordinal)) core = core.ToUpperInvariant();
        return type.EndsWith("ParenBoth", StringComparison.Ordinal) ? $"({core})" : type.EndsWith("ParenR", StringComparison.Ordinal) ? core + ")" : type.EndsWith("Plain", StringComparison.Ordinal) ? core : core + ".";
    }

    // Colours, fills and lines

    /// <summary>A CSS background, "none" when the file says there is no fill, null when it says nothing.</summary>
    private static string? Fill(XElement owner, Part part, Part slidePart)
    {
        if (owner.Element(A + "noFill") is not null)
            return "none";
        if (owner.Element(A + "solidFill") is { } solid)
            return Colour(solid.Elements().FirstOrDefault(), slidePart);
        if (owner.Element(A + "gradFill") is { } gradient)
        {
            var stops = gradient.Element(A + "gsLst")?.Elements(A + "gs").Select(g => (At: Emu(g, "pos") / 1000, Colour: Colour(g.Elements().FirstOrDefault(), slidePart))).Where(g => g.Colour is not null).OrderBy(g => g.At).ToList() ?? [];
            if (stops.Count == 0) return null;
            if (stops.Count == 1) return stops[0].Colour;
            var list = string.Join(',', stops.Select(s => FormattableString.Invariant($"{s.Colour} {s.At:0.#}%")));
            return gradient.Element(A + "path") is not null
                ? $"radial-gradient(circle,{list})"
                : FormattableString.Invariant($"linear-gradient({Emu(gradient.Element(A + "lin"), "ang") / 60000 + 90:0.#}deg,{list})");
        }
        if (owner.Element(A + "pattFill")?.Element(A + "bgClr") is { } pattern)
            return Colour(pattern.Elements().FirstOrDefault(), slidePart);
        return null;
    }

    private static void Line(SlideShape shape, XElement? line, XElement? reference, Part slidePart)
    {
        if (line?.Element(A + "noFill") is not null)
            return;
        var colour = Colour((line?.Element(A + "solidFill") ?? line?.Element(A + "gradFill")?.Descendants(A + "gs").FirstOrDefault())?.Elements().FirstOrDefault(), slidePart);
        if (colour is null && (string?)reference?.Attribute("idx") is not (null or "0"))
            colour = Colour(reference!.Elements().FirstOrDefault(), slidePart);
        if (colour is null)
            return;
        shape.LineColor = colour;
        shape.LinePt = line?.Attribute("w") is null ? 0.75 : Emu(line, "w") / EmuPerPoint;
    }

    /// <summary>A colour as CSS, with the changes the file asks for applied.</summary>
    private static string? Colour(XElement? e, Part slidePart)
    {
        if (e is null)
            return null;
        var rgb = e.Name.LocalName switch
        {
            "srgbClr" => (string?)e.Attribute("val"),
            "sysClr" => (string?)e.Attribute("lastClr") ?? "000000",
            "schemeClr" => slidePart.Theme[Mapped((string?)e.Attribute("val") ?? "", slidePart)],
            "prstClr" => (string?)e.Attribute("val") switch
            {
                "black" => "000000", "white" => "FFFFFF", "red" => "FF0000", "green" => "008000", "blue" => "0000FF", "yellow" => "FFFF00",
                "gray" or "grey" => "808080", "orange" => "FFA500", "purple" => "800080", _ => "000000"
            },
            _ => null
        };
        if (rgb is not { Length: 6 } || !rgb.All(Uri.IsHexDigit))
            return null;
        double alpha = 1;
        foreach (var change in e.Elements())
        {
            var v = Emu(change, "val") / 100000;
            if (change.Name.LocalName == "alpha") { alpha = v; continue; }
            var (h, s, l) = ThemeColours.ToHsl(rgb);
            rgb = change.Name.LocalName switch
            {
                "lumMod" => ThemeColours.FromHsl(h, s, l * v),
                "lumOff" => ThemeColours.FromHsl(h, s, l + v),
                "satMod" => ThemeColours.FromHsl(h, s * v, l),
                "tint" => Mix(rgb, 255, 1 - v),
                "shade" => Mix(rgb, 0, 1 - v),
                _ => rgb
            };
        }
        return alpha >= 0.999 ? "#" + rgb
            : FormattableString.Invariant($"rgba({ThemeColours.Channel(rgb, 0)},{ThemeColours.Channel(rgb, 2)},{ThemeColours.Channel(rgb, 4)},{alpha:0.###})");
    }

    private static string Mix(string rgb, int to, double share)
    {
        string C(int at) => ((int)Math.Round(ThemeColours.Channel(rgb, at) * (1 - share) + to * share)).ToString("X2", CultureInfo.InvariantCulture);
        return C(0) + C(2) + C(4);
    }

    /// <summary>"tx1" and "bg1" are names for theme colours that the master, or the slide itself, assigns.</summary>
    private static string Mapped(string name, Part slidePart)
    {
        for (var p = slidePart; p is not null; p = p.Parent)
        {
            var map = p.Root.Element(P + "clrMapOvr")?.Element(A + "overrideClrMapping") ?? p.Root.Element(P + "clrMap");
            if ((string?)map?.Attribute(name) is { } to)
                return to;
        }
        return name switch { "tx1" => "dk1", "bg1" => "lt1", "tx2" => "dk2", "bg2" => "lt2", _ => name };
    }

    // Outlines

    private static string? PresetPath(string preset) => preset switch
    {
        "triangle" or "flowChartExtract" => "M50 0L100 100L0 100Z",
        "rtTriangle" => "M0 0L100 100L0 100Z",
        "diamond" or "flowChartDecision" => "M50 0L100 50L50 100L0 50Z",
        "parallelogram" => "M25 0L100 0L75 100L0 100Z",
        "trapezoid" => "M25 0L75 0L100 100L0 100Z",
        "pentagon" => "M50 0L100 38L81 100L19 100L0 38Z",
        "hexagon" => "M25 0L75 0L100 50L75 100L25 100L0 50Z",
        "homePlate" => "M0 0L75 0L100 50L75 100L0 100Z",
        "chevron" => "M0 0L75 0L100 50L75 100L0 100L25 50Z",
        "rightArrow" => "M0 25L60 25L60 0L100 50L60 100L60 75L0 75Z",
        "leftArrow" => "M100 25L40 25L40 0L0 50L40 100L40 75L100 75Z",
        "upArrow" => "M25 100L25 40L0 40L50 0L100 40L75 40L75 100Z",
        "downArrow" => "M25 0L25 60L0 60L50 100L100 60L75 60L75 0Z",
        "leftRightArrow" => "M0 50L25 0L25 25L75 25L75 0L100 50L75 100L75 75L25 75L25 100Z",
        "star5" => "M50 0L62 38L100 38L69 62L81 100L50 76L19 100L31 62L0 38L38 38Z",
        "plus" or "mathPlus" => "M35 0L65 0L65 35L100 35L100 65L65 65L65 100L35 100L35 65L0 65L0 35L35 35Z",
        _ => null
    };

    private static string? FreePath(XElement geometry)
    {
        var sb = new StringBuilder();
        foreach (var path in geometry.Element(A + "pathLst")?.Elements(A + "path") ?? [])
        {
            var (w, h) = (Emu(path, "w"), Emu(path, "h"));
            if (w <= 0 || h <= 0)
                continue;
            double x = 0, y = 0;
            string Point(XElement pt)
            {
                (x, y) = (Emu(pt, "x"), Emu(pt, "y"));
                return FormattableString.Invariant($"{x / w * 100:0.##} {y / h * 100:0.##}");
            }
            foreach (var step in path.Elements())
            {
                var points = step.Elements(A + "pt").Select(Point).ToList();
                switch (step.Name.LocalName)
                {
                    case "moveTo" when points.Count > 0: sb.Append('M').Append(points[0]); break;
                    case "lnTo" when points.Count > 0: sb.Append('L').Append(points[0]); break;
                    case "cubicBezTo" when points.Count > 2: sb.Append('C').AppendJoin(' ', points); break;
                    case "quadBezTo" when points.Count > 1: sb.Append('Q').AppendJoin(' ', points); break;
                    case "arcTo":
                        var (rx, ry) = (Emu(step, "wR"), Emu(step, "hR"));
                        var (start, sweep) = (Emu(step, "stAng") / 60000 * Math.PI / 180, Emu(step, "swAng") / 60000 * Math.PI / 180);
                        x += rx * (Math.Cos(start + sweep) - Math.Cos(start));
                        y += ry * (Math.Sin(start + sweep) - Math.Sin(start));
                        sb.Append(CultureInfo.InvariantCulture, $"A{rx / w * 100:0.##} {ry / h * 100:0.##} 0 {(Math.Abs(sweep) > Math.PI ? 1 : 0)} {(sweep > 0 ? 1 : 0)} {x / w * 100:0.##} {y / h * 100:0.##}");
                        break;
                    case "close": sb.Append('Z'); break;
                }
            }
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    private static double Num(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double Emu(XElement? e, string name) => Num((string?)e?.Attribute(name));
}
