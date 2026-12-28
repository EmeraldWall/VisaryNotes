using VisaryNotes.Core.Localization;

namespace VisaryNotes.App.Localization;

/// <summary>A text of the app in XAML: Text="{l:T 'Settings'}".</summary>
[ContentProperty(nameof(Text)), AcceptEmptyServiceProvider]
public sealed class TExtension : IMarkupExtension<string>
{
    public string Text { get; set; } = "";
    public string ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider) => ProvideValue(serviceProvider);
}
