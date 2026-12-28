namespace VisaryNotes.App.Controls;

/// <summary>WinUI 3's two durations and its one curve, which starts fast and settles gently (0, 0, 0, 1).</summary>
public static class Motion
{
    public const uint Fast = 167, Normal = 250;

    public static readonly Easing Curve = new(t => 1 - Math.Pow(1 - t, 4));
}
