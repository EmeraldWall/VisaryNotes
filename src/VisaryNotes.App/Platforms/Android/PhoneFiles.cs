using Android.App;
using Android.Content;
using Android.Provider;
using VisaryNotes.App.Services;
using Uri = Android.Net.Uri;

namespace VisaryNotes.App.Platforms.Android;

/// <summary>
/// Android's own pages for choosing a file and for saving one. The user picks, so the app needs no storage permission.
/// MAUI's picker is not used: it puts two empty screens in between and copies every file once more.
/// </summary>
public static class PhoneFiles
{
    private const int Request = 0x5653;
    private static TaskCompletionSource<Intent?>? _waiting;

    /// <summary>Lets the user choose where to save. Null when they went back.</summary>
    public static async Task<Stream?> CreateAsync(string name, string mimeType)
    {
        var chosen = await AskAsync(new Intent(Intent.ActionCreateDocument).AddCategory(Intent.CategoryOpenable)!.SetType(mimeType)!.PutExtra(Intent.ExtraTitle, name)!);
        return chosen?.Data is { } uri ? Platform.AppContext.ContentResolver!.OpenOutputStream(uri, "wt") : null;
    }

    /// <summary>Lets the user choose files of the given types. Empty when they went back.</summary>
    public static async Task<IReadOnlyList<IncomingFile>> OpenAsync(string[] mimeTypes, bool several)
    {
        var chosen = await AskAsync(new Intent(Intent.ActionOpenDocument).AddCategory(Intent.CategoryOpenable)!.SetType("*/*")!
            .PutExtra(Intent.ExtraMimeTypes, mimeTypes)!.PutExtra(Intent.ExtraAllowMultiple, several)!);
        var uris = InClip(chosen);
        if (uris.Count == 0 && chosen?.Data is { } single)
            uris.Add(single);
        return uris.Select(u => Describe(u, null, null)).ToList();
    }

    /// <summary>
    /// Offers a file to other apps under the given name. VisaryNotes accepts shared files too, so it leaves itself out
    /// of the list.
    /// </summary>
    public static void Send(string path, string name)
    {
        var context = Platform.AppContext;
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, context.PackageName + ".fileProvider", new Java.IO.File(path))!;
        var type = global::Android.Webkit.MimeTypeMap.Singleton!.GetMimeTypeFromExtension(Path.GetExtension(path).TrimStart('.').ToLowerInvariant());
        var send = new Intent(Intent.ActionSend).SetType(type ?? MainActivity.Unknown)!.PutExtra(Intent.ExtraStream, uri)!.PutExtra(Intent.ExtraTitle, name)!;
        send.ClipData = ClipData.NewRawUri(name, uri);
        send.AddFlags(ActivityFlags.GrantReadUriPermission);
        var choose = Intent.CreateChooser(send, name)!;
        choose.PutExtra(Intent.ExtraExcludeComponents, new global::Android.OS.IParcelable[] { new ComponentName(context, Java.Lang.Class.FromType(typeof(MainActivity))) });
        choose.AddFlags(ActivityFlags.GrantReadUriPermission);
        if (Platform.CurrentActivity is { } activity)
            activity.StartActivity(choose);
    }

    /// <summary>
    /// Takes a photo with the phone's own camera app, so this app needs no permission for the camera. False when the
    /// user went back or the phone has no camera app.
    /// </summary>
    public static async Task<bool> PhotographAsync(string path)
    {
        var context = Platform.AppContext;
        File.Create(path).Dispose();
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, context.PackageName + ".fileProvider", new Java.IO.File(path))!;
        var take = new Intent(MediaStore.ActionImageCapture).PutExtra(MediaStore.ExtraOutput, uri)!;
        take.ClipData = ClipData.NewRawUri("", uri);
        take.AddFlags(ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantReadUriPermission);
        try
        {
            var done = await AskAsync(take) is not null && new FileInfo(path).Length > 0;
            if (!done)
                File.Delete(path);
            return done;
        }
        catch (ActivityNotFoundException)
        {
            File.Delete(path);
            return false;
        }
    }

    public static List<Uri> InClip(Intent? intent)
    {
        var list = new List<Uri>();
        for (var i = 0; i < (intent?.ClipData?.ItemCount ?? 0); i++)
            if (intent!.ClipData!.GetItemAt(i)?.Uri is { } uri)
                list.Add(uri);
        return list;
    }

    /// <summary>A file in another app: its name, its type and how to open it.</summary>
    /// <param name="type">The type the sender gave, used when the file's own app does not know better.</param>
    public static IncomingFile Describe(Uri uri, string? type, string? source)
    {
        var resolver = Platform.AppContext.ContentResolver!;
        string? name = null, own = null;
        try
        {
            own = resolver.GetType(uri);
            var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (cursor is not null && cursor.MoveToFirst())
                name = cursor.GetString(0);
            cursor?.Close();
        }
        catch (Java.Lang.Throwable)
        {
            // Some providers answer neither question. The file itself still says what it is.
        }
        return new IncomingFile(name ?? Path.GetFileName(uri.LastPathSegment) ?? "", own is null or MainActivity.Unknown ? type ?? own : own, source,
            () => Task.FromResult<Stream>(resolver.OpenInputStream(uri) ?? throw new IOException()));
    }

    private static async Task<Intent?> AskAsync(Intent intent)
    {
        if (Platform.CurrentActivity is not { } activity)
            return null;
        _waiting?.TrySetResult(null);
        var waiting = _waiting = new TaskCompletionSource<Intent?>();
        activity.StartActivityForResult(intent, Request);
        return await waiting.Task;
    }

    internal static void OnResult(int request, Result result, Intent? data)
    {
        if (request == Request)
            _waiting?.TrySetResult(result == Result.Ok ? data ?? new Intent() : null);
    }
}
