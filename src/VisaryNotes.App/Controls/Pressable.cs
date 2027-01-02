using Microsoft.Maui.Controls.Shapes;
using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;

namespace VisaryNotes.App.Controls;

/// <summary>A tappable area with a pressed state: every button, menu row and card in the app.</summary>
public class Pressable : Border
{
    private readonly Func<Task>? _run;
    private bool _pressed;
    private Color? _rest;
    private bool _wentOn;

    /// <summary>False for a surface that only holds other controls.</summary>
    protected bool ShowsPress { get; set; } = true;

    // XAML needs a parameterless constructor. Pages that declare a Pressable in XAML attach their own tap handler.
    public Pressable() : this(null)
    {
    }

    public Pressable(Func<Task>? run)
    {
        _run = run;
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (_run is not null && !_wentOn)
                await _run();
        };
        GestureRecognizers.Add(tap);
        var pointer = new PointerGestureRecognizer();
        pointer.PointerPressed += (_, _) => Press(true);
        pointer.PointerReleased += (_, _) => Press(false);
        pointer.PointerExited += (_, _) => Press(false);
        GestureRecognizers.Add(pointer);
    }

    /// <summary>A button with only an icon and no fill of its own, for bars.</summary>
    public static Pressable Quiet(View content, string description, Action run)
    {
        var size = ThemeCatalog.Token("size", "h-control");
        var button = new Pressable(() =>
        {
            run();
            return Task.CompletedTask;
        })
        {
            WidthRequest = size,
            HeightRequest = size,
            Content = content
        };
        SemanticProperties.SetDescription(button, description);
        return button;
    }

    /// <summary>The same button with the fill and outline of a standard button, for steps such as plus and minus.</summary>
    public static Pressable Step(string icon, string description, Action run)
    {
        var button = Quiet(Icons.Make(icon), description, run);
        button.Style = (Style)Application.Current!.Resources["StandardButton"];
        button.Padding = 0;
#if ANDROID
        button.GoOnWhileHeld(run);
#endif
        return button;
    }

#if ANDROID
    /// <summary>After a short wait, a held button repeats what it does until the finger lifts or a scroll takes over.</summary>
    private void GoOnWhileHeld(Action run)
    {
        var timer = Dispatcher.CreateTimer();
        timer.Tick += (_, _) =>
        {
            _wentOn = true;
            timer.Interval = TimeSpan.FromMilliseconds(90);
            run();
        };
        HandlerChanged += (_, _) =>
        {
            if (Handler?.PlatformView is not Android.Views.View view)
            {
                timer.Stop();
                return;
            }
            view.Touch += (_, e) =>
            {
                switch (e.Event?.ActionMasked)
                {
                    case Android.Views.MotionEventActions.Down:
                        _wentOn = false;
                        timer.Interval = TimeSpan.FromMilliseconds(400);
                        timer.Start();
                        break;
                    case Android.Views.MotionEventActions.Up or Android.Views.MotionEventActions.Cancel:
                        timer.Stop();
                        break;
                }
            };
        };
        Unloaded += (_, _) => timer.Stop();
    }
#endif

    /// <summary>Shows a button that stays on or off, also when it is being pressed as it changes.</summary>
    public void Mark(bool on)
    {
        _rest = on ? ThemeService.Res("Fill") : Colors.Transparent;
        BackgroundColor = _rest;
    }

    /// <summary>A pressed button lets a little of the page through when it has a fill, and gets a faint one when it has none.</summary>
    private void Press(bool on)
    {
        if (on == _pressed || on && !ShowsPress)
            return;
        _pressed = on;
        if (!on)
        {
            Opacity = 1;
            if (_rest is null)
                ClearValue(BackgroundColorProperty);
            else if (_rest.Alpha < 0.01)
                BackgroundColor = _rest;
            return;
        }
        _rest = BackgroundColor;
        if (_rest is null || _rest.Alpha < 0.01)
            BackgroundColor = ThemeService.Res("Fill");
        else
            Opacity = 0.8;
    }

    /// <summary>The corner every control has.</summary>
    public static RoundRectangle Corner => new() { CornerRadius = ThemeCatalog.Token("radius", "r-1") };
}
