namespace VisaryNotes.App.Services;

public enum Handedness
{
    Left,
    Centre,
    Right
}

public enum Density
{
    Comfortable,
    Compact,
    Dense
}

/// <summary>User preferences, stored with MAUI Preferences.</summary>
public sealed class SettingsService
{
    /// <summary>Reading text size in points: the default and the range every screen allows.</summary>
    public const double DefaultReadingFontSize = 17, MinReadingFontSize = 14, MaxReadingFontSize = 28;

    public string ThemeName
    {
        get => Preferences.Get("theme", Core.Theming.ThemeCatalog.DefaultTheme);
        set => Preferences.Set("theme", value);
    }

    public Handedness Hand
    {
        get => Enum.TryParse<Handedness>(Preferences.Get("hand", nameof(Handedness.Centre)), out var h) ? h : Handedness.Centre;
        set => Preferences.Set("hand", value.ToString());
    }

    public Density Density
    {
        get => Enum.TryParse<Density>(Preferences.Get("density", nameof(Density.Compact)), out var d) ? d : Density.Compact;
        set => Preferences.Set("density", value.ToString());
    }

    public bool ReduceTransparency
    {
        get => Preferences.Get("reduceTransparency", false);
        set => Preferences.Set("reduceTransparency", value);
    }

    public double ReadingFontSize
    {
        get => Preferences.Get("readingFontSize", DefaultReadingFontSize);
        set => Preferences.Set("readingFontSize", Math.Clamp(value, MinReadingFontSize, MaxReadingFontSize));
    }

    /// <summary>The choices a backup carries to another phone.</summary>
    public IReadOnlyDictionary<string, string> Export() => new Dictionary<string, string>
    {
        ["theme"] = ThemeName,
        ["hand"] = Hand.ToString(),
        ["density"] = Density.ToString(),
        ["textSize"] = ReadingFontSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    public void Import(IReadOnlyDictionary<string, string> choices)
    {
        if (choices.TryGetValue("theme", out var theme) && Core.Theming.ThemeCatalog.Themes.Any(t => t.Name == theme))
            ThemeName = theme;
        if (choices.TryGetValue("hand", out var hand) && Enum.TryParse<Handedness>(hand, out var h))
            Hand = h;
        if (choices.TryGetValue("density", out var density) && Enum.TryParse<Density>(density, out var d))
            Density = d;
        if (choices.TryGetValue("textSize", out var size) && double.TryParse(size, System.Globalization.CultureInfo.InvariantCulture, out var s))
            ReadingFontSize = s;
    }

    public double RowHeight => Density switch
    {
        Density.Comfortable => Core.Theming.ThemeCatalog.Token("size", "h-row-comfortable"),
        Density.Dense => Core.Theming.ThemeCatalog.Token("size", "h-row-dense"),
        _ => Core.Theming.ThemeCatalog.Token("size", "h-row")
    };
}
