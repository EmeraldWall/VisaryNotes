using System.Globalization;
using VisaryNotes.Core.Localization;

namespace VisaryNotes.App.Services;

/// <summary>
/// The app's language: the phone's, or one the user chose here or, from Android 13, on the phone's own App languages
/// page. The two pages always show the same choice.
/// </summary>
public static class LanguageService
{
    /// <summary>A language code, or empty to follow the phone.</summary>
    public static string Chosen
    {
        get
        {
#if ANDROID33_0_OR_GREATER
            if (OperatingSystem.IsAndroidVersionAtLeast(33) && Manager is { } manager)
                return manager.ApplicationLocales is { IsEmpty: false } own ? own.Get(0)!.Language : "";
#endif
            return Preferences.Get("language", "");
        }
        set
        {
            Preferences.Set("language", value);
#if ANDROID33_0_OR_GREATER
            if (OperatingSystem.IsAndroidVersionAtLeast(33) && Manager is { } manager)
                manager.ApplicationLocales = value.Length == 0 ? Android.OS.LocaleList.EmptyLocaleList! : Android.OS.LocaleList.ForLanguageTags(value)!;
#endif
        }
    }

#if ANDROID33_0_OR_GREATER
    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    private static Android.App.LocaleManager? Manager =>
        (Android.App.LocaleManager?)Android.App.Application.Context.GetSystemService(Java.Lang.Class.FromType(typeof(Android.App.LocaleManager)));
#endif

    /// <summary>Puts the language in use. Returns true when it changed.</summary>
    public static bool Apply()
    {
        var before = L.Language;
        L.Use(Chosen, Phone());
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = L.Culture;
        return before != L.Language;
    }

    /// <summary>The phone's language as it is now. .NET only reads it once, when the app starts.</summary>
    private static CultureInfo Phone()
    {
#if ANDROID
        try
        {
            if (Android.Content.Res.Resources.System?.Configuration?.Locales.Get(0)?.ToLanguageTag() is { Length: > 0 } tag)
                return CultureInfo.GetCultureInfo(tag);
        }
        catch (CultureNotFoundException)
        {
        }
#endif
        return CultureInfo.CurrentUICulture;
    }

    /// <summary>A time the way this phone writes it: 18:00 or 6:00 pm.</summary>
    public static string Time(DateTime at) => at.ToString(Uses24Hours ? "HH:mm" : "h:mm tt", L.Culture);

    public static bool Uses24Hours =>
#if ANDROID
        Android.Text.Format.DateFormat.Is24HourFormat(Android.App.Application.Context);
#else
        true;
#endif
}
