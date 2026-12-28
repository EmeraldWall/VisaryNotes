using System.Collections.Concurrent;
using Android.Graphics;
using Android.Graphics.Fonts;
using AFont = Android.Graphics.Fonts.Font;
using AFontFamily = Android.Graphics.Fonts.FontFamily;
using MFont = Microsoft.Maui.Font;

namespace VisaryNotes.App.Platforms.Android.Handlers;

/// <summary>
/// The app's fonts have no Hindi letters, so Android takes those from its own font. Loaded the usual way that is always
/// the regular weight; here the semibold font asks for semibold Hindi letters too, so a Hindi title stands out as much
/// as an English one.
/// </summary>
public sealed class WeightedFonts(IFontRegistrar registrar, IServiceProvider services) : IFontManager
{
    private static readonly Dictionary<string, string> Semibold = new()
    {
        ["FigtreeSemiBold"] = "Figtree-SemiBold.ttf",
        ["LiterataSemiBold"] = "Literata-SemiBold.ttf"
    };

    private readonly FontManager _maui = new(registrar, services);
    private readonly ConcurrentDictionary<string, Typeface?> _made = new();

    public Typeface DefaultTypeface => _maui.DefaultTypeface;

    public double DefaultFontSize => _maui.DefaultFontSize;

    public FontSize GetFontSize(MFont font, float defaultFontSize = 0) => _maui.GetFontSize(font, defaultFontSize);

    public Typeface? GetTypeface(MFont font) =>
        font.Family is { } family && Semibold.TryGetValue(family, out var file) && _made.GetOrAdd(family, _ => Make(file)) is { } made
            ? made
            : _maui.GetTypeface(font);

    private static Typeface? Make(string file)
    {
        try
        {
            using var font = new AFont.Builder(global::Android.App.Application.Context.Assets!, file).Build();
            using var family = new AFontFamily.Builder(font).Build();
            return new Typeface.CustomFallbackBuilder(family)
                .SetStyle(new FontStyle((int)FontWeight.Semibold, global::Android.Graphics.Fonts.FontSlant.Upright))
                .SetSystemFallback("sans-serif")
                .Build();
        }
        catch (Exception e) when (e is Java.Lang.Throwable or IOException)
        {
            return null;
        }
    }
}
