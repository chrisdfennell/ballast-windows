// Ballast for Windows — GPL-3.0.

using Microsoft.Toolkit.Uwp.Notifications;
using Windows.UI.Notifications;

namespace Ballast.Windows;

/// <summary>
/// Windows notifications with buttons. A click on the notification or a button comes back as its
/// argument on the UI thread. Where Windows won't show them (policy, an older build, no shell),
/// a plain tray balloon without buttons takes their place.
/// </summary>
internal sealed class Notifier
{
    /// <summary>The argument of a click on the notification itself.</summary>
    public const string OpenArgument = "open";

    /// <summary>The last notification asked for, title and button arguments, for the smoke test.</summary>
    public (string Title, string[] Arguments) Last { get; private set; } = ("", []);

    private readonly NotifyIcon _fallback;
    private readonly bool _toasts;

    /// <param name="onActivated">Called on the UI thread; the notifier must be made on it.</param>
    public Notifier(NotifyIcon fallback, Action<string> onActivated)
    {
        _fallback = fallback;
        var ui = SynchronizationContext.Current ?? throw new InvalidOperationException("The notifier must be made on the UI thread");
        try
        {
            // Clicks arrive on a background thread, also the one that started Ballast when it wasn't running.
            ToastNotificationManagerCompat.OnActivated += e => ui.Post(_ => onActivated(e.Argument ?? ""), null);
            _toasts = true;
        }
        catch (Exception e)
        {
            Log.Write("Notifications with buttons", e);
        }
    }

    /// <param name="icon">Only for the balloon that stands in when Windows won't show notifications.</param>
    public void Show(string title, string body, ToolTipIcon icon = ToolTipIcon.Info, params (string Label, string Argument)[] buttons)
    {
        Last = (title, buttons.Select(b => b.Argument).ToArray());
        if (_toasts)
        {
            try
            {
                var builder = new ToastContentBuilder().AddText(title).AddText(body);
                foreach (var (label, argument) in buttons) builder.AddButton(new ToastButton(label, argument));
                var content = builder.GetToastContent();
                content.Launch = OpenArgument;
                // A day on, a container's state has moved on; Action Center drops the notification by then.
                ToastNotificationManagerCompat.CreateToastNotifier().Show(new ToastNotification(content.GetXml()) { ExpirationTime = DateTimeOffset.Now.AddDays(1) });
                return;
            }
            catch (Exception e)
            {
                Log.Write("Show a notification", e);
            }
        }
        _fallback.ShowBalloonTip(8000, title, body, icon);
    }

    /// <summary>For the uninstaller: takes Ballast's notifications, and what Windows keeps to show them, away.</summary>
    public static void Cleanup()
    {
        try { ToastNotificationManagerCompat.Uninstall(); }
        catch (Exception e) { Log.Write("Remove notifications", e); }
    }
}
