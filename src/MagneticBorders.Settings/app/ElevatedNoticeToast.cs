using MagneticBorders.Settings.Core;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MagneticBorders.Settings;

/// <summary>
/// The Windows notification that tells the user Magnetic Borders cannot move the windows of apps running as
/// administrator (UI-072). An engine starts the settings app with <c>--elevated-notice</c> to show it; the settings app
/// shows it and exits. Choosing Don't show again starts the settings app with a notification activation, which records
/// the time (ENG-113) and exits. Learn more opens the troubleshooting page in the browser and starts nothing.
/// </summary>
internal static class ElevatedNoticeToast
{
    /// <summary>The argument engines pass to show the notice (ENG-114).</summary>
    public const string Argument = "--elevated-notice";

    /// <summary>The notification argument of the Don't show again button.</summary>
    private const string ActionKey = "action";
    private const string DismissAction = "dont-show-elevated-notice";

    /// <summary>The troubleshooting section the Learn more button opens.</summary>
    private static readonly Uri LearnMore =
        new("https://voltagesolutions.github.io/MagneticBorders/troubleshooting/#elevated-administrative-applications");

    /// <summary>Registers the app for notifications under its own name and icon, so the notification shows them.</summary>
    private static void Register()
    {
        var icon = new Uri(Path.Join(AppContext.BaseDirectory, "Assets", "icon-256.png"));
        AppNotificationManager.Default.NotificationInvoked += (_, e) => Handle(e);
        AppNotificationManager.Default.Register(Fmt.Get("ElevatedNoticeAppName"), icon);
    }

    /// <summary>Shows the notice. Returns false when notifications are off for the app or not supported.</summary>
    public static bool Show()
    {
        if (!AppNotificationManager.IsSupported()) return false;
        Register();
        if (AppNotificationManager.Default.Setting != AppNotificationSetting.Enabled) return false;
        var notification = new AppNotificationBuilder()
            .AddText(Fmt.Get("ElevatedNoticeText"))
            .AddButton(new AppNotificationButton(Fmt.Get("ElevatedNoticeLearnMore")).SetInvokeUri(LearnMore))
            .AddButton(new AppNotificationButton(Fmt.Get("ElevatedNoticeDontShowAgain")).AddArgument(ActionKey, DismissAction))
            .BuildNotification();
        AppNotificationManager.Default.Show(notification);
        return true;
    }

    /// <summary>Stops handling notifications in this process, so a later click starts a new one.</summary>
    public static void Done()
    {
        if (AppNotificationManager.IsSupported()) AppNotificationManager.Default.Unregister();
    }

    /// <summary>Handles a notification activation that started this process (a click on Don't show again).</summary>
    public static void Activated(AppNotificationActivatedEventArgs e)
    {
        Register();
        Handle(e);
    }

    /// <summary>Records Don't show again (UI-072). Ignores any other activation, and a registry that refuses the write.</summary>
    private static void Handle(AppNotificationActivatedEventArgs e)
    {
        if (!e.Arguments.TryGetValue(ActionKey, out var action) || action != DismissAction) return;
        try { new ElevatedNoticeDismissal().Dismiss(DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }
}
