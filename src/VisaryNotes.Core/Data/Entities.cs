using SQLite;
using VisaryNotes.Core.Documents;

namespace VisaryNotes.Core.Data;

[Table("notes")]
public sealed class Note
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public bool Pinned { get; set; }
    public bool Archived { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Set when the note is in the recycle bin. Purged after 30 days.</summary>
    [Indexed]
    public DateTime? DeletedAt { get; set; }
}

/// <summary>A document the user has opened, with where they got to.</summary>
[Table("documents")]
public sealed class DocumentEntry
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Unique]
    public string Uri { get; set; } = "";

    public string DisplayName { get; set; } = "";
    public DocumentKind Kind { get; set; }
    public DateTime LastOpenedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Reading position from 0 to 1.</summary>
    public double Progress { get; set; }

    public int ViewMode { get; set; }

    /// <summary>Every opened file is kept in the Library until the user removes it.</summary>
    public bool InLibrary { get; set; }

    /// <summary>The app that sent the file, such as "Telegram", when Android tells.</summary>
    public string? Source { get; set; }

    /// <summary>True once the user has chosen the name, which is then never replaced.</summary>
    public bool Named { get; set; }

    /// <summary>True for a copy that was changed in the app. Further changes go into the same copy; files that were received stay as they came.</summary>
    public bool Edited { get; set; }

    /// <summary>True once the text is in the search index.</summary>
    public bool Indexed { get; set; }

    /// <summary>When it left the Library. The file is deleted some time later, highlights and quotes are kept.</summary>
    public DateTime? RemovedAt { get; set; }
}

[Table("highlights")]
public sealed class Highlight
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public int DocumentId { get; set; }

    public string Text { get; set; } = "";

    // Where the passage is: the words around it and, in a document with pages, the page.
    public string? Before { get; set; }
    public string? After { get; set; }
    public int Page { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A passage picked in a document, with what is needed to find it again.</summary>
public sealed record Passage(string Text, string Before = "", string After = "", int Page = 0);

/// <summary>
/// The link a quote keeps to its source, "visary-doc://12/34": document 12, highlight 34. Older quotes have no
/// highlight number and open the document.
/// </summary>
public static class DocumentLink
{
    public const string Scheme = "visary-doc://";

    public static string To(int documentId, int highlightId) => $"{Scheme}{documentId}/{highlightId}";

    public static bool TryParse(string? url, out int documentId, out int highlightId)
    {
        documentId = highlightId = 0;
        if (url is null || !url.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            return false;
        var parts = url[Scheme.Length..].Trim('/').Split('/');
        if (!int.TryParse(parts[0], out documentId))
            return false;
        if (parts.Length > 1)
            _ = int.TryParse(parts[1], out highlightId);
        return true;
    }
}

[Table("note_links")]
public sealed class NoteLink
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public int NoteId { get; set; }

    [Indexed]
    public int DocumentId { get; set; }

    public bool IsPrimary { get; set; }
}

public enum LibraryFilter
{
    All,
    Notes,
    Documents,
    Linked,
    /// <summary>Notes deleted in the last 30 days, which can be restored or deleted for good.</summary>
    Trash,
    /// <summary>Open tasks from every note, those with a time first.</summary>
    Tasks
}

public enum LibraryItemKind
{
    Note,
    Document,
    /// <summary>A task line in a note: Id is the note, TaskLine the line.</summary>
    Task
}

/// <summary>One row of the unified Library. Find is set when a search matched inside the document.</summary>
public sealed record LibraryItem(
    LibraryItemKind Kind,
    int Id,
    string Title,
    string Snippet,
    string Badge,
    DateTime UpdatedAt,
    bool Linked,
    bool Pinned,
    int TaskLine = -1,
    DateTime? Due = null,
    bool Done = false,
    string? Find = null)
{
    public bool IsDocument => Kind == LibraryItemKind.Document;
    public bool IsTask => Kind == LibraryItemKind.Task;
}

/// <summary>An open task with a reminder time, for the reminder scheduler.</summary>
public sealed record TaskReminder(int NoteId, string NoteTitle, int Line, string Text, DateTime At);
