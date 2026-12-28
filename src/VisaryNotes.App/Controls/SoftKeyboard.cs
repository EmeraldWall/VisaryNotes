namespace VisaryNotes.App.Controls;

/// <summary>Putting the keyboard away. Taking the focus from a field does not do that on every version of Android.</summary>
public static class SoftKeyboard
{
    public static void PutAway(this InputView field)
    {
        // Asked while the field still has the focus: Android ignores the request from a field without it.
        _ = field.HideSoftInputAsync(CancellationToken.None);
        field.Unfocus();
    }
}
