using VisaryNotes.App.Controls;
using VisaryNotes.App.Pages;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Data;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services, ThemeService themes)
    {
        _services = services;
        InitializeComponent();
        themes.Apply();
    }

    protected override Window CreateWindow(IActivationState? activationState) => new(_services.GetRequiredService<AppShell>()) { Title = "VisaryNotes" };

    protected override void OnStart()
    {
        base.OnStart();
        // Alarms are lost when the app is updated or force stopped, so the next reminder is set on every start.
        _ = Task.Run(ReminderService.RescheduleAsync);
        Service<DocumentService>().StartBackgroundWork();
    }

    private static T Service<T>() where T : notnull => IPlatformApplication.Current!.Services.GetRequiredService<T>();

    /// <summary>The user can change the language here, or on the phone's own page while the app is open.</summary>
    public static async void OnLanguageMayHaveChanged()
    {
        if (!LanguageService.Apply() || Current?.Windows.FirstOrDefault() is not { } window)
            return;
        var inSettings = Shell.Current?.CurrentPage is Pages.SettingsPage;
        window.Page = Service<AppShell>();
        if (!inSettings)
            return;
        // The choice is made in Settings, so that is where it shows its effect.
        await WhenShellReadyAsync();
        await Shell.Current!.GoToAsync("settings", false);
    }

    /// <summary>Called by MainActivity when another app sends or opens files.</summary>
    public static async Task OpenIncomingAsync(IReadOnlyList<IncomingFile> files)
    {
        await WhenShellReadyAsync();
        await MainThread.InvokeOnMainThreadAsync(() => TakeInAsync(files, fromOtherApp: true));
    }

    /// <summary>Takes files into the Library and opens the file, or lists them when there are several.</summary>
    public static async Task TakeInAsync(IReadOnlyList<IncomingFile> files, bool fromOtherApp = false)
    {
        var import = Service<DocumentService>().ImportAsync(files);
        // Most files open before anyone could read this.
        if (await Task.WhenAny(import, Task.Delay(500)) != import && Shell.Current.CurrentPage is ContentPage page)
            _ = Notice.ShowAsync(page, N(files.Count, "Opening the file", "Adding {0} files"), above: (page as LibraryPage)?.NoticeAnchor, until: import);
        await ShowImportedAsync(await import, fromOtherApp);
    }

    /// <summary>One new file opens; several are listed in the Library. Files that could not be read are named with the reason.</summary>
    private static async Task ShowImportedAsync(ImportResult result, bool fromOtherApp = false)
    {
        if (result.Added.Count == 1 && result.Failed.Count == 0)
        {
            await GoHomeAsync();
            await Shell.Current.GoToAsync($"reader?doc={result.Added[0].Id}{(fromOtherApp ? "&back=app" : "")}");
            return;
        }
        if (result.Added.Count > 0)
            await GoHomeAsync();
        if (Shell.Current.CurrentPage is not ContentPage page)
            return;
        if (result.Failed.Count > 0)
        {
            var reasons = string.Join("\n\n", result.Failed.Take(4).Select(f => result.Failed.Count + result.Added.Count == 1 ? f.Reason : $"{f.Name}\n{f.Reason}"));
            await BottomSheet.AlertAsync(page, N(result.Failed.Count, "This file could not be opened", "{0} files could not be opened"), reasons);
        }
        if (result.Added.Count > 0)
            _ = Notice.ShowAsync(page, N(result.Added.Count, "1 file added to your Library", "{0} files added to your Library"), above: (page as LibraryPage)?.NoticeAnchor);
    }

    /// <summary>Shows a file that was just made, with the Library behind it.</summary>
    public static async Task OpenMadeAsync(DocumentEntry entry)
    {
        await GoHomeAsync();
        await Shell.Current.GoToAsync($"reader?doc={entry.Id}");
    }

    /// <summary>Back to the Library, so files opened one after another from a chat do not pile up behind each other.</summary>
    private static async Task GoHomeAsync()
    {
        if (Shell.Current.Navigation.NavigationStack.Count > 1)
            await Shell.Current.Navigation.PopToRootAsync(false);
    }

    /// <summary>Called for widget buttons, reminders and shared text.</summary>
    public static async Task RunActionAsync(string action, string? text = null)
    {
        await WhenShellReadyAsync();
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            switch (action)
            {
                case "new_note" when text is not null:
                    await Shell.Current.GoToAsync("editor", new Dictionary<string, object> { ["text"] = text });
                    break;
                case "new_note":
                    await Shell.Current.GoToAsync("editor");
                    break;
                case "new_checklist":
                    await Shell.Current.GoToAsync("editor?template=checklist");
                    break;
                case "open_file":
                    if (await Service<DocumentService>().PickAsync() is { Count: > 0 } files)
                        await TakeInAsync(files);
                    break;
                case var open when open.StartsWith("open_note:", StringComparison.Ordinal) && int.TryParse(open["open_note:".Length..], out var noteId):
                    await Shell.Current.GoToAsync($"editor?note={noteId}&mode=view");
                    break;
                case "continue_reading":
                    if (await Service<LibraryRepository>().GetContinueReadingAsync() is { } doc)
                        await Shell.Current.GoToAsync($"reader?doc={doc.Id}");
                    break;
            }
        });
    }

    /// <summary>On a cold start from a widget or another app, the intent arrives before the first page is up.</summary>
    private static async Task WhenShellReadyAsync()
    {
        for (var i = 0; i < 200 && !await MainThread.InvokeOnMainThreadAsync(() => Shell.Current?.CurrentPage?.IsLoaded == true); i++)
            await Task.Delay(50);
    }
}
