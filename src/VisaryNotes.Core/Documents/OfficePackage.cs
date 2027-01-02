using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// An Office Open XML file (.docx, .xlsx, .pptx, ECMA-376): a zip of XML parts tied together by relationships.
/// Checked for size and unsafe paths before anything is read.
/// </summary>
internal sealed class OfficePackage : IDisposable
{
    public static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    internal sealed record Relationship(string Id, string Type, string Target, bool External);

    private readonly ZipArchive _zip;
    // Some programs write part names with other capitals than the relationships that point to them.
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public OfficePackage(byte[] bytes, string kind)
    {
        if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K')
            throw new DocumentReadException(T("This file is not a {0} file. It may be another format with a new name.", kind));
        try
        {
            _zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."), ex);
        }
        if (_zip.Entries.Count > ReadLimits.MaxZipEntries)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        long total = 0;
        foreach (var e in _zip.Entries)
        {
            if (e.FullName.Contains("..") || e.FullName.StartsWith('/'))
                throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
            total += e.Length;
            if (total > ReadLimits.MaxUncompressedBytes)
                throw new DocumentReadException(T("This file is too large to open on a phone."));
            _entries.TryAdd(e.FullName.Replace('\\', '/'), e);
        }
    }

    public void Dispose() => _zip.Dispose();

    public bool Has(string path) => _entries.ContainsKey(path);

    /// <summary>How large some parts are once unpacked.</summary>
    public long Size(Func<string, bool> which) => _entries.Where(e => which(e.Key)).Sum(e => e.Value.Length);

    /// <summary>
    /// A copy of the package with some parts replaced, or taken out where the new one is null. The other parts are
    /// copied as they are, so nothing this app does not know is lost.
    /// </summary>
    public static byte[] Replace(byte[] file, IReadOnlyDictionary<string, XElement?> parts)
    {
        var copy = new MemoryStream(file.Length + 65536);
        copy.Write(file);
        using (var zip = new ZipArchive(copy, ZipArchiveMode.Update, leaveOpen: true))
            foreach (var entry in zip.Entries.ToList())
            {
                if (!parts.TryGetValue(entry.FullName.Replace('\\', '/'), out var root))
                    continue;
                if (root is null)
                {
                    entry.Delete();
                    continue;
                }
                using var stream = entry.Open();
                stream.SetLength(0);
                using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });
                new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root).Save(writer);
            }
        return copy.ToArray();
    }

    public Stream? Open(string path)
    {
        try
        {
            return _entries.TryGetValue(path, out var e) ? e.Open() : null;
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            return null;
        }
    }

    /// <summary>A part as XML, or null when it is missing or damaged. The rest of the file can often still be shown.</summary>
    public XElement? Xml(string? path)
    {
        if (path is null || !_entries.TryGetValue(path, out var e))
            return null;
        try
        {
            using var s = e.Open();
            using var reader = XmlReader.Create(s, OdtReader.SafeXml());
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            return null;
        }
    }

    /// <summary>What reading a damaged zip or XML part throws.</summary>
    public static bool IsDamage(Exception ex) => ex is XmlException or InvalidDataException or NotSupportedException or IOException;

    public byte[]? Bytes(string? path)
    {
        if (path is null || !_entries.TryGetValue(path, out var e) || e.Length > ReadLimits.MaxFileBytes)
            return null;
        try
        {
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex) when (IsDamage(ex))
        {
            return null;
        }
    }

    /// <summary>The main part, named in the package's own relationships.</summary>
    public string MainPart(string usual) =>
        Relationships("").Values.FirstOrDefault(r => r.Type.EndsWith("/officeDocument", StringComparison.Ordinal))?.Target ?? usual;

    /// <summary>The relationships of a part by id, with targets as full paths. An empty path means the package itself.</summary>
    public Dictionary<string, Relationship> Relationships(string part)
    {
        var dir = Folder(part);
        var found = new Dictionary<string, Relationship>();
        foreach (var r in Xml($"{dir}_rels/{part[dir.Length..]}.rels")?.Elements(Rel + "Relationship") ?? [])
        {
            var id = (string?)r.Attribute("Id");
            var target = (string?)r.Attribute("Target");
            if (id is null || target is null)
                continue;
            var external = (string?)r.Attribute("TargetMode") == "External";
            found[id] = new Relationship(id, (string?)r.Attribute("Type") ?? "", external ? target : Resolve(dir, target), external);
        }
        return found;
    }

    public (string Title, string? Author) Properties()
    {
        var core = Xml("docProps/core.xml");
        var author = core?.Element(Dc + "creator")?.Value.Trim();
        return (core?.Element(Dc + "title")?.Value.Trim() ?? "", string.IsNullOrEmpty(author) ? null : author);
    }

    public static string Folder(string part) => part.Contains('/') ? part[..(part.LastIndexOf('/') + 1)] : "";

    public static string Resolve(string dir, string target)
    {
        if (target.StartsWith('/'))
            return target.TrimStart('/');
        var parts = new List<string>(dir.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var p in target.Split('/'))
        {
            if (p == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
            }
            else if (p != "." && p.Length > 0)
            {
                parts.Add(p);
            }
        }
        return string.Join('/', parts);
    }
}

/// <summary>The colours of an Office theme and the changes files make to them (lighter, darker, tinted).</summary>
internal sealed class ThemeColours
{
    private static readonly string[] Names = ["dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
    private readonly Dictionary<string, string> _colours = new()
    {
        ["dk1"] = "000000", ["lt1"] = "FFFFFF", ["dk2"] = "44546A", ["lt2"] = "E7E6E6", ["accent1"] = "4472C4", ["accent2"] = "ED7D31",
        ["accent3"] = "A5A5A5", ["accent4"] = "FFC000", ["accent5"] = "5B9BD5", ["accent6"] = "70AD47", ["hlink"] = "0563C1", ["folHlink"] = "954F72"
    };

    public ThemeColours(XElement? theme)
    {
        var a = OfficePackage.A;
        foreach (var e in theme?.Element(a + "themeElements")?.Element(a + "clrScheme")?.Elements() ?? [])
            if ((string?)e.Element(a + "srgbClr")?.Attribute("val") is { Length: 6 } rgb)
                _colours[e.Name.LocalName] = rgb;
            else if ((string?)e.Element(a + "sysClr")?.Attribute("lastClr") is { Length: 6 } sys)
                _colours[e.Name.LocalName] = sys;
        var fonts = theme?.Element(a + "themeElements")?.Element(a + "fontScheme");
        MajorFont = (string?)fonts?.Element(a + "majorFont")?.Element(a + "latin")?.Attribute("typeface");
        MinorFont = (string?)fonts?.Element(a + "minorFont")?.Element(a + "latin")?.Attribute("typeface");
    }

    public string? MajorFont { get; }
    public string? MinorFont { get; }

    public string? this[string name] => _colours.GetValueOrDefault(name);

    /// <summary>A theme colour as spreadsheets number them, where the first two pairs are swapped.</summary>
    public string? ByIndex(int index) => index is >= 0 and < 12 ? this[Names[index switch { 0 => 1, 1 => 0, 2 => 3, 3 => 2, _ => index }]] : null;

    /// <summary>Lightens (above 0) or darkens (below 0) a colour, as a spreadsheet's tint does.</summary>
    public static string Tint(string rgb, double tint)
    {
        if (tint == 0)
            return rgb;
        var (h, s, l) = ToHsl(rgb);
        return FromHsl(h, s, tint < 0 ? l * (1 + tint) : l + (1 - l) * tint);
    }

    public static (double H, double S, double L) ToHsl(string rgb)
    {
        var (r, g, b) = (Channel(rgb, 0) / 255.0, Channel(rgb, 2) / 255.0, Channel(rgb, 4) / 255.0);
        var (max, min) = (Math.Max(r, Math.Max(g, b)), Math.Min(r, Math.Min(g, b)));
        var l = (max + min) / 2;
        if (max == min)
            return (0, 0, l);
        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, s, l);
    }

    public static string FromHsl(double h, double s, double l)
    {
        l = Math.Clamp(l, 0, 1);
        s = Math.Clamp(s, 0, 1);
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        double Part(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
        static string Hex(double v) => ((int)Math.Round(Math.Clamp(v, 0, 1) * 255)).ToString("X2", CultureInfo.InvariantCulture);
        return Hex(Part(h + 1.0 / 3)) + Hex(Part(h)) + Hex(Part(h - 1.0 / 3));
    }

    public static int Channel(string rgb, int at) => int.TryParse(rgb.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>True when dark text is the readable choice on this colour.</summary>
    public static bool IsLight(string rgb) => 0.299 * Channel(rgb, 0) + 0.587 * Channel(rgb, 2) + 0.114 * Channel(rgb, 4) > 150;
}
