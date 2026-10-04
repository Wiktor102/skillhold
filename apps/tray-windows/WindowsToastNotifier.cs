using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Skillhold.Notifications;

namespace Skillhold.Tray;

internal sealed class WindowsToastNotifier : IDisposable
{
    private bool _registered;
    private bool _disposed;

    public bool IsSupported { get; private set; }

    public string Status { get; private set; } = "Native notifications are unavailable until the Windows App SDK runtime is installed.";

    public void Register(Action<string>? activationHandler = null)
    {
        if (_registered || _disposed)
        {
            return;
        }

        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                Status = "Windows reports that native notifications are unavailable.";
                return;
            }

            if (activationHandler is not null)
            {
                AppNotificationManager.Default.NotificationInvoked += (_, args) => activationHandler(args.Argument);
            }

            // Register before the first Show call. For unpackaged desktop apps the
            // Windows App SDK registers the COM activation server for this process.
            AppNotificationManager.Default.Register();
            _registered = true;
            IsSupported = AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled;
            Status = IsSupported
                ? "Native notifications are enabled."
                : $"Windows notifications are {AppNotificationManager.Default.Setting}.";
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or TypeInitializationException or DllNotFoundException or BadImageFormatException or PlatformNotSupportedException)
        {
            Status = $"Native notifications could not be registered: {exception.Message}";
            IsSupported = false;
        }
    }

    public bool Show(NotificationItem item)
    {
        if (_disposed || !_registered || !IsSupported)
        {
            return false;
        }

        try
        {
            var builder = new AppNotificationBuilder()
                .AddArgument("action", "dashboard")
                .AddArgument("kind", item.Kind.ToString())
                .AddArgument("sequence", item.LastSequence.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AddText(item.Title)
                .AddText(BuildBody(item));
            var notification = builder.BuildNotification();
            notification.Group = "skillhold";
            notification.Tag = $"{item.Kind}-{item.LastSequence}";
            AppNotificationManager.Default.Show(notification);
            if (notification.Id == 0)
            {
                Status = "Windows accepted the notification without assigning an identifier.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or DllNotFoundException or BadImageFormatException or PlatformNotSupportedException)
        {
            Status = $"Windows rejected a native notification: {exception.Message}";
            return false;
        }
    }

    public void RefreshSetting()
    {
        if (!_registered)
        {
            return;
        }

        try
        {
            IsSupported = AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled;
            Status = IsSupported
                ? "Native notifications are enabled."
                : $"Windows notifications are {AppNotificationManager.Default.Setting}.";
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or TypeInitializationException or DllNotFoundException or BadImageFormatException or PlatformNotSupportedException)
        {
            IsSupported = false;
            Status = $"Windows notification settings could not be read: {exception.Message}";
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_registered)
        {
            try
            {
                AppNotificationManager.Default.Unregister();
            }
            catch (COMException)
            {
                // A session ending or a runtime update can make unregister fail.
            }
        }
    }

    private static string BuildBody(NotificationItem item)
    {
        var details = new List<string> { item.Detail };
        var sources = item.Sources
            .Select(source => source.SourceDeviceName)
            .Where(source => !string.IsNullOrWhiteSpace(source))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        if (sources.Length != 0)
        {
            details.Add($"Source: {string.Join(", ", sources)}");
        }

        var revisions = item.Sources
            .Select(source => source.RevisionId)
            .Where(revision => revision is not null)
            .Select(revision => revision!.Value.ToString("D"))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        if (revisions.Length != 0)
        {
            details.Add($"Revision: {string.Join(", ", revisions)}");
        }

        return string.Join(Environment.NewLine, details);
    }
}
