namespace VisaryNotes.App.Controls;

/// <summary>Moves between pages. A second tap while a page is on its way does nothing, so no page opens twice.</summary>
public static class Go
{
    private static bool _moving;

    public static async Task ToAsync(string route)
    {
        if (_moving)
            return;
        _moving = true;
        try
        {
            await Shell.Current.GoToAsync(route);
        }
        finally
        {
            _moving = false;
        }
    }

    /// <summary>Leaves a page, unless the user has left it already.</summary>
    public static Task BackAsync(Page page) =>
        Shell.Current is { } shell && shell.Navigation.NavigationStack.LastOrDefault() == page ? shell.GoToAsync("..") : Task.CompletedTask;
}
