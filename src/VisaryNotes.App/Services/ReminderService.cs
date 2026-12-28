using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.App.Services;

/// <summary>Task reminders for pages, without platform code in them.</summary>
public static class ReminderService
{
    private const string ToldLate = "told_reminders_late";

    /// <summary>Schedules the next reminder after any change to tasks. Never throws.</summary>
    public static async Task RescheduleAsync()
    {
#if ANDROID
        try
        {
            await Platforms.Android.Reminders.Reminders.RescheduleAsync();
        }
        catch (Exception)
        {
            // A reminder that cannot be scheduled must never break saving a note.
        }
#else
        await Task.CompletedTask;
#endif
    }

    /// <summary>
    /// The one way a reminder time is chosen anywhere in the app: the sheet, then permission to notify when a
    /// time was picked, with a notice when notifications are off. Returns null when cancelled.
    /// </summary>
    public static async Task<Controls.BottomSheet.ReminderChoice?> AskAsync(ContentPage page, string task, DateTime? current, View? noticeAbove)
    {
        var choice = await Controls.BottomSheet.PickReminderAsync(page, task, current);
        if (choice?.At is null)
            return choice;
        if (!await EnsureNotificationsAsync())
            _ = Controls.Notice.ShowAsync(page, T("Notifications are off, so the time is saved but no reminder will show"), above: noticeAbove);
        else if (!ExactTimes && !Preferences.Default.Get(ToldLate, false))
        {
            // Said once, when it matters. Settings keeps the choice.
            Preferences.Default.Set(ToldLate, true);
            _ = Controls.Notice.ShowAsync(page, T("Android may show this up to 10 minutes late"), T("Make exact"),
                () => { OpenExactTimesSettings(); return Task.CompletedTask; }, noticeAbove);
        }
        return choice;
    }

    /// <summary>Asks once for permission to show notifications (Android 13 and later). True when allowed.</summary>
    public static async Task<bool> EnsureNotificationsAsync()
    {
        var status = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.PostNotifications>();
        return status == PermissionStatus.Granted;
    }

    /// <summary>
    /// Notes from a backup or an older phone can hold reminders this phone was never asked to show. Android itself stops
    /// asking after two refusals.
    /// </summary>
    public static async Task AskForSavedRemindersAsync(Core.Data.LibraryRepository repo)
    {
        if (await repo.NextReminderAsync(DateTime.Now) is null)
            return;
        await EnsureNotificationsAsync();
        // Android drops the alarms when it takes back the permission for exact times.
        await RescheduleAsync();
    }

    /// <summary>True when reminders arrive on the minute; otherwise Android may delay them while the phone is idle.</summary>
    public static bool ExactTimes =>
#if ANDROID
        Platforms.Android.Reminders.Reminders.CanBeExact();
#else
        true;
#endif

    public static void OpenExactTimesSettings()
    {
#if ANDROID
        Platforms.Android.Reminders.Reminders.OpenExactAlarmSettings();
#endif
    }
}
