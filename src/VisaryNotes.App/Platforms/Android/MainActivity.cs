using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using AndroidX.Core.Content;
using VisaryNotes.App.Platforms.Android;
using VisaryNotes.App.Platforms.Android.Widgets;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using Uri = Android.Net.Uri;

namespace VisaryNotes.App;

/// <summary>
/// The app's one window. It receives files from other apps through Open with and Share, and actions from the home screen
/// widgets. SingleTask keeps it one: a file opened from a chat comes to the app already running, not to a second copy.
/// </summary>
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTask, Exported = true, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Density | ConfigChanges.Locale | ConfigChanges.LayoutDirection)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["content"], DataMimeTypes =
    [Pdf, Doc, Docx, DocxMacro, Xls, Xlsx, XlsxMacro, Ppt, Pptx, PptxShow, PptxMacro, Odt, Rtf, RtfText, Csv, CsvLong, Tsv, Markdown, MarkdownOld, Plain, Unknown])]
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeTypes =
    [Pdf, Doc, Docx, DocxMacro, Xls, Xlsx, XlsxMacro, Ppt, Pptx, PptxShow, PptxMacro, Odt, Rtf, RtfText, Csv, CsvLong, Tsv, Markdown, MarkdownOld, Plain, Unknown])]
public class MainActivity : MauiAppCompatActivity
{
    private const string Pdf = "application/pdf", Doc = "application/msword", Xls = "application/vnd.ms-excel", Ppt = "application/vnd.ms-powerpoint",
        Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        DocxMacro = "application/vnd.ms-word.document.macroEnabled.12",
        Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        XlsxMacro = "application/vnd.ms-excel.sheet.macroEnabled.12",
        Pptx = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        PptxShow = "application/vnd.openxmlformats-officedocument.presentationml.slideshow",
        PptxMacro = "application/vnd.ms-powerpoint.presentation.macroEnabled.12",
        Odt = "application/vnd.oasis.opendocument.text", Rtf = "application/rtf", RtfText = "text/rtf",
        Csv = "text/csv", CsvLong = "text/comma-separated-values", Tsv = "text/tab-separated-values",
        Markdown = "text/markdown", MarkdownOld = "text/x-markdown", Plain = "text/plain";

    /// <summary>Chat apps send files they do not know the type of as this. The reader looks inside to find out.</summary>
    internal const string Unknown = "application/octet-stream";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        IPlatformApplication.Current?.Services.GetService<ThemeService>()?.ApplySystemBars();
        // A restored activity already handled its launch intent, and one reopened from Recent apps would import the file again.
        if (savedInstanceState is null && (Intent?.Flags & ActivityFlags.LaunchedFromHistory) == 0)
            HandleIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIntent(intent);
    }

    /// <summary>
    /// Back is handed to the page on screen here, for the button and the gesture alike. MAUI does this through a callback
    /// that is not in effect after another screen, such as the file picker, was in front, and Back then left the app.
    /// </summary>
#pragma warning disable CA1422, CS0672 // Still called, because the manifest keeps the app on this way of handling Back.
    public override void OnBackPressed()
    {
        if (Shell.Current?.SendBackButtonPressed() != true)
            base.OnBackPressed();
    }
#pragma warning restore CA1422, CS0672

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        PhoneFiles.OnResult(requestCode, resultCode, data);
    }

    public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        App.OnLanguageMayHaveChanged();
    }

    private void HandleIntent(Intent? intent)
    {
        if (intent is null)
            return;
        if (intent.GetStringExtra(WidgetActions.Extra) is { } action)
        {
            _ = App.RunActionAsync(action);
            return;
        }

        var uris = intent.Action switch
        {
            Intent.ActionView when intent.Data is { } one => [one],
            Intent.ActionSend or Intent.ActionSendMultiple => Sent(intent),
            _ => new List<Uri>()
        };
        if (uris.Count > 0)
            // The sharing app is named by the file's address; the app that started this one is the next best clue.
            _ = App.OpenIncomingAsync(uris.Select(u => PhoneFiles.Describe(u, uris.Count == 1 ? intent.Type : null, SourceApps.NameFor(u.Authority, Referrer?.Host))).ToList());
        // Shared words with no file become a new note.
        else if (intent.Action == Intent.ActionSend && intent.GetStringExtra(Intent.ExtraText) is { } text && !string.IsNullOrWhiteSpace(text))
            _ = App.RunActionAsync("new_note", text);
    }

    /// <summary>The files of a Share. Android puts them in the clip whichever way the sender passed them; a few senders bypass that.</summary>
    private static List<Uri> Sent(Intent intent)
    {
        var list = PhoneFiles.InClip(intent);
        if (list.Count == 0 && IntentCompat.GetParcelableExtra(intent, Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Uri))) is Uri single)
            list.Add(single);
        return list;
    }
}
