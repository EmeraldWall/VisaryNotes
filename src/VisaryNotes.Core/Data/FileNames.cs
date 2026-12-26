using System.Text.RegularExpressions;

namespace VisaryNotes.Core.Data;

/// <summary>
/// Files sent in a chat often arrive under a code instead of a name. These rules spot such names and take a better
/// one from the document itself, so the file can be recognised in a list weeks later.
/// </summary>
public static partial class FileNames
{
    private const int MaxLength = 80;

    // DOC-20261226-WA0003, IMG_2041, Scan 12, document(3), file_12345
    [GeneratedRegex(@"^(doc|docs|document|documents|file|files|img|image|scan|scanned|untitled|download|attachment|pdf|new)?[\s_\-.]*(\d[\d\s_\-.]*)?(wa\d+)?[\s_\-.]*(\(\d+\)|copy)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Generic();

    // Long runs of hexadecimal or random letters and digits, as in 9f8a7c1e-... or AgADBQADq6cxG
    [GeneratedRegex(@"^[0-9a-f]{12,}$|^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$", RegexOptions.IgnoreCase)]
    private static partial Regex Hex();

    // Titles that programs write by themselves: the name of the program or of its template
    [GeneratedRegex(@"^(microsoft\s+(word|excel|powerpoint)\b.*|untitled.*|document\d*|presentation\d*|book\d*|sheet\d*|slide\s*\d*|(powerpoint|word|excel)\s+(presentation|document|workbook)|\d+|.*\.(docx?|xlsx?|pptx?|pdf|odt|rtf|indd|tmp))$", RegexOptions.IgnoreCase)]
    private static partial Regex Boilerplate();

    /// <summary>True when a file name tells the reader nothing about the file.</summary>
    public static bool IsCode(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName).Trim();
        return name.Length == 0 || Generic().IsMatch(name) || Hex().IsMatch(name) || LooksRandom(name);
    }

    /// <summary>A better name with the same extension, or null when the name is fine or nothing better is known.</summary>
    public static string? Suggest(string fileName, string? title, string text)
    {
        if (!IsCode(fileName))
            return null;
        var best = new[] { title }.Concat(text.Split('\n').Take(12)).Select(Clean).FirstOrDefault(IsTitle);
        return best is null ? null : best + Path.GetExtension(fileName);
    }

    private static string Clean(string? line)
    {
        var s = string.Join(' ', (line ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '#', '*', '-', '_', '=', '.', ':', '|', '/');
        if (s.Length <= MaxLength)
            return s;
        var cut = s.LastIndexOf(' ', MaxLength);
        return s[..(cut > 30 ? cut : MaxLength)].TrimEnd(' ', ',', ';', ':', '-');
    }

    private static bool IsTitle(string s) =>
        s.Count(char.IsLetter) >= 4 && s.Count(char.IsLetter) * 2 > s.Length && !Boilerplate().IsMatch(s) && !IsCode(s);

    /// <summary>One long word that keeps switching between letters and digits, as message ids do.</summary>
    private static bool LooksRandom(string name)
    {
        if (name.Length < 16 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            return false;
        var switches = 0;
        for (var i = 1; i < name.Length; i++)
            if (char.IsDigit(name[i]) != char.IsDigit(name[i - 1]) || char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
                switches++;
        return switches * 3 >= name.Length && name.Any(char.IsDigit);
    }
}

/// <summary>Names the app a file came from, by the package that sent it or the provider that holds it.</summary>
public static class SourceApps
{
    private static readonly (string Package, string Name)[] Known =
    [
        ("com.whatsapp.w4b", "WhatsApp Business"),
        ("com.whatsapp", "WhatsApp"),
        ("org.telegram", "Telegram"),
        ("org.thunderdog.challegram", "Telegram"),
        ("org.thoughtcrime.securesms", "Signal"),
        ("com.microsoft.teams", "Teams"),
        ("com.slack", "Slack"),
        ("com.google.android.apps.messaging", "Messages"),
        ("com.google.android.apps.dynamite", "Google Chat"),
        ("com.google.android.gm", "Gmail"),
        ("com.google.android.apps.docs", "Google Drive"),
        ("com.google.android.apps.classroom", "Google Classroom"),
        ("com.microsoft.office.outlook", "Outlook"),
        ("com.microsoft.skydrive", "OneDrive"),
        ("com.facebook.orca", "Messenger"),
        ("com.facebook.mlite", "Messenger"),
        ("com.instagram.android", "Instagram"),
        ("com.discord", "Discord"),
        ("com.viber.voip", "Viber"),
        ("jp.naver.line.android", "LINE"),
        ("com.tencent.mm", "WeChat"),
        ("com.yahoo.mobile.client.android.mail", "Yahoo Mail"),
        ("com.samsung.android.email", "Samsung Email"),
        ("us.zoom", "Zoom"),
        ("com.zoho", "Zoho")
    ];

    /// <param name="clues">Package names or content authorities, the most reliable first.</param>
    public static string? NameFor(params string?[] clues)
    {
        foreach (var clue in clues)
            foreach (var (package, name) in Known)
                if (clue is not null && (clue.Equals(package, StringComparison.OrdinalIgnoreCase) || clue.StartsWith(package + ".", StringComparison.OrdinalIgnoreCase)))
                    return name;
        return null;
    }
}
