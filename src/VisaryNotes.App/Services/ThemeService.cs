using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Services;

/// <summary>
/// Pushes the active theme into the application resources so every DynamicResource updates at once.
/// Colours come from tools/design/themes.json through the core library.
/// </summary>
public sealed class ThemeService
{
    private readonly SettingsService _settings;

    public ThemeService(SettingsService settings)
    {
        _settings = settings;
        Current = Chosen();
    }

    /// <summary>The choice that is light when the phone is light, and dark when it is dark.</summary>
    public const string Phone = "Phone";

    private bool _watching;

    public event EventHandler? Changed;

    public bool FollowsPhone => _settings.ThemeName == Phone;

    private Theme Chosen() => ThemeCatalog.Get(!FollowsPhone ? _settings.ThemeName : PhoneIsDark ? "Dusk" : "Daylight");

    private static bool PhoneIsDark =>
#if ANDROID
        // The phone's own setting. The app's resources carry whatever theme was last chosen here.
        Android.Content.Res.Resources.System?.Configuration is { } phone && (phone.UiMode & Android.Content.Res.UiMode.NightMask) == Android.Content.Res.UiMode.NightYes;
#else
        false;
#endif

    public Theme Current { get; private set; }

    public void Apply(string? name = null)
    {
        if (name is not null)
            _settings.ThemeName = name;
        Current = Chosen();
        var r = Application.Current!.Resources;
        var t = Current;

        // Three surfaces, as in WinUI 3: the page behind everything, what lies on it, and the paper that is read.
        r["Paper"] = C(t.Paper);
        r["Base"] = C(t.Base);
        r["Card"] = C(t.Card);
        r["Ink"] = C(t.Ink);
        r["Soft"] = C(t.Soft);
        r["Accent"] = C(t.Accent);
        r["AccentText"] = C(t.AccentText);
        r["OnAccent"] = C(t.OnAccent);
        r["Highlight"] = C(t.Highlight);
        r["Selection"] = C(t.Selection);
        // A control that needs its outline to be seen uses Line; everything else gets the thin Hair.
        r["Line"] = C(t.Line);
        r["Hair"] = C(t.Ink).WithAlpha((float)t.HairAlpha);
        r["Fill"] = C(t.Ink).WithAlpha(t.IsDark ? 0.08f : 0.05f);
        r["Track"] = C(t.Ink).WithAlpha(t.IsDark ? 0.10f : 0.06f);
        r["Clear"] = Colors.Transparent;
        foreach (var key in new[] { "Hair", "Line", "Accent", "OnAccent" })
            r[key + "Brush"] = new SolidColorBrush((Color)r[key]);
        foreach (var kind in new[] { "word", "sheet", "slides", "pdf" })
            r["Kind-" + kind] = C(t[kind]);

        Application.Current.UserAppTheme = FollowsPhone ? AppTheme.Unspecified : t.IsDark ? AppTheme.Dark : AppTheme.Light;
        if (!_watching)
        {
            _watching = true;
            Application.Current.RequestedThemeChanged += (_, _) =>
            {
                if (FollowsPhone && Chosen() != Current)
                    Apply();
            };
        }
        ApplySystemBars();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static Color C(string hex) => Color.FromArgb(hex);

    /// <summary>
    /// Repaints a control now and whenever the theme changes, while it is on screen. The subscription ends when
    /// the control unloads, so a control that loads again never gets a second one.
    /// </summary>
    public static void Follow(VisualElement element, Action repaint)
    {
        EventHandler handler = (_, _) => repaint();
        element.Loaded += (_, _) =>
        {
            repaint();
            if (element.Handler?.MauiContext?.Services.GetService<ThemeService>() is { } themes)
            {
                themes.Changed -= handler;
                themes.Changed += handler;
            }
        };
        element.Unloaded += (_, _) =>
        {
            if (element.Handler?.MauiContext?.Services.GetService<ThemeService>() is { } themes)
                themes.Changed -= handler;
        };
    }

    public static Color Res(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Color c ? c : Colors.Magenta;

    /// <summary>Status and navigation bar icons follow the theme's polarity so they stay legible.</summary>
    public void ApplySystemBars()
    {
#if ANDROID
        var window = Platform.CurrentActivity?.Window;
        if (window is null)
            return;
        var bars = AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView!)!;
        bars.AppearanceLightStatusBars = !Current.IsDark;
        bars.AppearanceLightNavigationBars = !Current.IsDark;
        // Before Android 15 apps are not drawn behind the system bars, so the bars take the colour of the page.
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            var page = Microsoft.Maui.Platform.ColorExtensions.ToPlatform(C(Current.Base));
#pragma warning disable CA1422 // Only reached below Android 15.
            window.SetStatusBarColor(page);
            window.SetNavigationBarColor(page);
#pragma warning restore CA1422
        }
#endif
    }
}
