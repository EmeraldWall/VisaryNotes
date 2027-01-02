using VisaryNotes.App.Pages;

namespace VisaryNotes.App;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute("reader", typeof(ReaderPage));
        Routing.RegisterRoute("editor", typeof(EditorPage));
        Routing.RegisterRoute("pages", typeof(PagesPage));
        Routing.RegisterRoute("scan", typeof(ScanPage));
        Routing.RegisterRoute("settings", typeof(SettingsPage));
        Routing.RegisterRoute("about", typeof(AboutPage));
    }
}
