using Android.Graphics;
using Android.Views;
using Microsoft.Maui.Handlers;
using VisaryNotes.App.Controls;
using VisaryNotes.Core.Theming;
using AView = Android.Views.View;

namespace VisaryNotes.App.Platforms.Android.Handlers;

/// <summary>
/// Lifts a <see cref="Raised"/> surface with a native elevation shadow in its own shape. The GPU draws it, so no bitmap
/// is made for it.
/// </summary>
public static class Raise
{
    private const int Elevation = 8;

    public static void Register() => BorderHandler.Mapper.AppendToMapping("VisaryRaise", (handler, view) =>
    {
        if (view is not Raised)
            return;
        var density = handler.PlatformView.Resources?.DisplayMetrics?.Density ?? 1;
        handler.PlatformView.OutlineProvider = new Shape((float)ThemeCatalog.Token("radius", "r-2") * density);
        handler.PlatformView.Elevation = Elevation * density;
    });

    private sealed class Shape(float radius) : ViewOutlineProvider
    {
        public override void GetOutline(AView? view, Outline? outline)
        {
            if (view is not null)
                outline?.SetRoundRect(0, 0, view.Width, view.Height, radius);
        }
    }
}
