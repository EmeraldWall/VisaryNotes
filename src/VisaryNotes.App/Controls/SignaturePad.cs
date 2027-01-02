using VisaryNotes.App.Services;
using VisaryNotes.Core.Documents;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>Paper to sign on with a finger. It stays white with dark ink in every theme, as the page that gets the signature is.</summary>
public sealed class SignaturePad : Grid
{
    private readonly GraphicsView _paper = new() { HeightRequest = 180, BackgroundColor = Colors.Transparent };
    private readonly List<List<PointF>> _strokes = [];

    public SignaturePad()
    {
        _paper.Drawable = new Ink(_strokes);
        SemanticProperties.SetDescription(_paper, T("Your signature"));
#if ANDROID
        _paper.HandlerChanged += (_, _) =>
        {
            if (_paper.Handler?.PlatformView is Android.Views.View view)
                view.Touch += OnTouch;
        };
#endif
        var clear = Pressable.Quiet(Icons.Make(Icons.Undo), T("Remove the last stroke"), () =>
        {
            if (_strokes.Count > 0)
                _strokes.RemoveAt(_strokes.Count - 1);
            _paper.Invalidate();
        });
        ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)];
        ColumnSpacing = ThemeCatalog.Token("space", "sp-1");
        var sheet = new Border { StrokeThickness = 1, StrokeShape = Pressable.Corner, BackgroundColor = Colors.White, Content = _paper };
        sheet.SetDynamicResource(Border.StrokeProperty, "LineBrush");
        this.Add(sheet, 0);
        this.Add(clear, 1);
    }

#if ANDROID
    /// <summary>
    /// Every point the screen recorded, also those between two frames. A signature is quick, and with one point per
    /// frame its curves turn into corners.
    /// </summary>
    private void OnTouch(object? sender, Android.Views.View.TouchEventArgs e)
    {
        if (e.Event is not { } touch || sender is not Android.Views.View view)
            return;
        e.Handled = true;
        var density = view.Resources?.DisplayMetrics?.Density ?? 1;
        switch (touch.ActionMasked)
        {
            case Android.Views.MotionEventActions.Down:
                view.Parent?.RequestDisallowInterceptTouchEvent(true);
                _strokes.Add([]);
                break;
            case Android.Views.MotionEventActions.Move or Android.Views.MotionEventActions.Up when _strokes.Count > 0:
                break;
            default:
                return;
        }
        for (var i = 0; i < touch.HistorySize; i++)
            _strokes[^1].Add(new PointF(touch.GetHistoricalX(i) / density, touch.GetHistoricalY(i) / density));
        _strokes[^1].Add(new PointF(touch.GetX() / density, touch.GetY() / density));
        _paper.Invalidate();
    }
#endif

    /// <summary>The signature as a mark for a page, or null when nothing was drawn.</summary>
    public string? Mark => PageStamps.Signature(_strokes.Select(s => (IReadOnlyList<double>)s.SelectMany(p => new[] { (double)p.X, p.Y }).ToList()).ToList());

    private sealed class Ink(List<List<PointF>> strokes) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF area)
        {
            // The line to sign on.
            canvas.StrokeColor = Color.FromArgb("#C8C8C8");
            canvas.DrawLine(16, area.Height * 0.72f, area.Width - 16, area.Height * 0.72f);
            canvas.StrokeColor = Color.FromArgb("#1A3E8C");
            canvas.StrokeSize = 3;
            canvas.StrokeLineCap = LineCap.Round;
            canvas.StrokeLineJoin = LineJoin.Round;
            foreach (var stroke in strokes)
            {
                var path = new PathF(stroke[0]);
                if (stroke.Count == 1)
                    path.LineTo(stroke[0].X + 0.1f, stroke[0].Y);
                foreach (var point in stroke.Skip(1))
                    path.LineTo(point);
                canvas.DrawPath(path);
            }
        }
    }
}
