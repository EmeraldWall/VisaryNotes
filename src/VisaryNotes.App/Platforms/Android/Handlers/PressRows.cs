using Android.Content.Res;
using Android.Graphics.Drawables;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using VisaryNotes.App.Controls;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;
using AView = Android.Views.View;

namespace VisaryNotes.App.Platforms.Android.Handlers;

/// <summary>Native click, long click, press ripple and selected fill for <see cref="PressRow"/>.</summary>
public static class PressRows
{
    public static void Register()
    {
        LayoutHandler.Mapper.AppendToMapping("VisaryPressRow", (handler, view) =>
        {
            if (view is not PressRow row || handler.PlatformView.Tag is Java.Lang.String)
                return;
            var platform = handler.PlatformView;
            platform.Tag = new Java.Lang.String("visary-press-row");
            // The ripple is drawn over the row, inside the same corners as every control.
            platform.Foreground = new RippleDrawable(ColorStateList.ValueOf(ThemeService.Res("Ink").WithAlpha(0.10f).ToPlatform()), null,
                Card(platform, Colors.White));
            platform.Clickable = true;
            platform.LongClickable = true;
            platform.Click += (_, _) => row.RaiseTapped();
            platform.LongClick += (_, e) =>
            {
                e.Handled = true;
                row.RaiseLongPressed();
            };
        });
        LayoutHandler.Mapper.AppendToMapping(nameof(PressRow.IsSelected), (handler, view) =>
        {
            if (view is PressRow row)
                handler.PlatformView.Background = row.IsSelected ? Card(handler.PlatformView, ThemeService.Res("Selection")) : null;
        });
    }

    private static GradientDrawable Card(AView view, Color fill)
    {
        var card = new GradientDrawable();
        card.SetColor(fill.ToPlatform());
        card.SetCornerRadius((float)ThemeCatalog.Token("radius", "r-1") * (view.Resources?.DisplayMetrics?.Density ?? 1));
        return card;
    }
}
