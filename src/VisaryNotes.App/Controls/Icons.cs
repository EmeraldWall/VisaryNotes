namespace VisaryNotes.App.Controls;

/// <summary>
/// Microsoft's Fluent System Icons, regular weight, as characters of the small font made by tools/design/icons.py.
/// Generated together with the font. Do not edit.
/// </summary>
public static class Icons
{
    public const string Alarm = "\U0000F2E2";
    public const string Archive = "\U0000F13A";
    public const string Open = "\U0000F583";
    public const string Storage = "\U0000F72C";
    public const string AddFile = "\U0000E4DC";
    public const string Back = "\U0000F15C";
    public const string Bold = "\U0000F7A5";
    public const string Bullets = "\U0000ECDA";
    public const string Camera = "\U0000F255";
    public const string Crop = "\U0000F331";
    public const string Draw = "\U0000F4A8";
    public const string Pages = "\U0000E521";
    public const string Pictures = "\U0000E726";
    public const string Print = "\U0000F62B";
    public const string Scan = "\U0000EA57";
    public const string Sign = "\U0000F6DD";
    public const string Text = "\U0000ED64";
    public const string Turn = "\U0000F186";
    public const string Move = "\U0000E4E7";
    public const string Look = "\U0000EE38";
    public const string Calendar = "\U0000E24F";
    public const string BoxOff = "\U0000F292";
    public const string BoxOn = "\U0000F28E";
    public const string Check = "\U0000F295";
    public const string Checklist = "\U0000EC93";
    public const string CleanUp = "\U0000F202";
    public const string Close = "\U0000F36A";
    public const string Code = "\U0000F2F0";
    public const string Contents = "\U0000F7AF";
    public const string Copy = "\U0000F32C";
    public const string Delete = "\U0000F34D";
    public const string Density = "\U0000F7F7";
    public const string Down = "\U0000F2A4";
    public const string Edit = "\U0000F3DE";
    public const string Folder = "\U0000F42F";
    public const string Forward = "\U0000F2B1";
    public const string GoToPage = "\U0000F3A4";
    public const string Hand = "\U0000E6E0";
    public const string Heading = "\U0000ED20";
    public const string Highlight = "\U0000F47D";
    public const string Import = "\U0000F15A";
    public const string Italic = "\U0000F7F5";
    public const string Language = "\U0000F4F4";
    public const string Licence = "\U0000E558";
    public const string Link = "\U0000F4E5";
    public const string Minus = "\U0000EBD1";
    public const string More = "\U0000E825";
    public const string MoreVertical = "\U0000F557";
    public const string Notes = "\U0000F56C";
    public const string Pin = "\U0000F602";
    public const string Plus = "\U0000F10A";
    public const string Preview = "\U0000E179";
    public const string Previous = "\U0000F2AB";
    public const string Quote = "\U0000F801";
    public const string Redo = "\U0000F16F";
    public const string RemoveReminder = "\U0000F119";
    public const string Rename = "\U0000F66A";
    public const string Restore = "\U0000F140";
    public const string Save = "\U0000F680";
    public const string Search = "\U0000F690";
    public const string Select = "\U0000E84D";
    public const string Send = "\U0000F69A";
    public const string Settings = "\U0000F6AA";
    public const string Share = "\U0000F6B2";
    public const string Shield = "\U0000F6BF";
    public const string TextSize = "\U0000F7E7";
    public const string Theme = "\U0000F33C";
    public const string Underline = "\U0000F80B";
    public const string Undo = "\U0000F19A";
    public const string Unpin = "\U0000F604";
    public const string Up = "\U0000F2B7";

    public static Label Make(string icon, string color = "Ink")
    {
        var label = new Label { Text = icon, Style = (Style)Application.Current!.Resources["Icon24"] };
        label.SetDynamicResource(Label.TextColorProperty, color);
        return label;
    }
}
