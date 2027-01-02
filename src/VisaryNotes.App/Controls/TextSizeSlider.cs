using VisaryNotes.App.Services;
using VisaryNotes.Core.Theming;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Controls;

/// <summary>
/// The size of the text people read: dragged to any size in one go, or moved by one with the buttons at its ends, which
/// go on while they are held.
/// </summary>
public sealed class TextSizeSlider : Grid
{
    private readonly SettingsService _settings;
    private readonly Slider _slider;
    private readonly Label _value = new() { Style = (Style)Application.Current!.Resources["Body"], HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center };

    /// <summary>The size has changed, also while the finger is still moving.</summary>
    public event Action<double>? Changed;

    public TextSizeSlider(SettingsService settings)
    {
        _settings = settings;
        _slider = new Slider(SettingsService.MinReadingFontSize, SettingsService.MaxReadingFontSize, settings.ReadingFontSize)
        {
            VerticalOptions = LayoutOptions.Center,
            HeightRequest = ThemeCatalog.Token("size", "h-control")
        };
        _slider.SetDynamicResource(Slider.ThumbColorProperty, "Accent");
        _slider.SetDynamicResource(Slider.MinimumTrackColorProperty, "Accent");
        _slider.SetDynamicResource(Slider.MaximumTrackColorProperty, "Soft");
        _slider.ValueChanged += (_, e) => Set(Math.Round(e.NewValue));
        _slider.DragCompleted += (_, _) => _slider.Value = _settings.ReadingFontSize;
        ShowValue();

        ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(ThemeCatalog.Token("space", "sp-8")), new(GridLength.Auto)];
        ColumnSpacing = ThemeCatalog.Token("space", "sp-1");
        this.Add(Pressable.Step(Icons.Minus, T("Smaller text"), () => Step(-1)), 0);
        this.Add(_slider, 1);
        this.Add(_value, 2);
        this.Add(Pressable.Step(Icons.Plus, T("Larger text"), () => Step(1)), 3);
    }

    public void Reset() => Set(SettingsService.DefaultReadingFontSize);

    private void Step(int by)
    {
        Set(_settings.ReadingFontSize + by);
        _slider.Value = _settings.ReadingFontSize;
    }

    private void Set(double size)
    {
        var before = _settings.ReadingFontSize;
        _settings.ReadingFontSize = size;
        if (Math.Abs(before - _settings.ReadingFontSize) < 0.01)
            return;
        ShowValue();
        Changed?.Invoke(_settings.ReadingFontSize);
    }

    private void ShowValue()
    {
        _value.Text = _settings.ReadingFontSize.ToString("0", Culture);
        SemanticProperties.SetDescription(_slider, $"{T("Text size")}, {_value.Text}");
    }
}
