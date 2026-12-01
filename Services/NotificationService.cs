using System.Collections.Concurrent;
using System.Diagnostics;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using WinBatteryHub.Models;

namespace WinBatteryHub.Services
{
    public class NotificationService
    {
        private const int ElementNotFound = unchecked((int)0x80070490);
        private const int NoPackageIdentity = unchecked((int)0x80073D54);
        private readonly ConcurrentDictionary<string, NotificationAttempt> _lastNotified = new(StringComparer.OrdinalIgnoreCase);
        private readonly Func<XmlDocument, Action, bool> _show;
        private readonly TimeProvider _clock;
        private static readonly TimeSpan NotificationCooldown = TimeSpan.FromMinutes(30);

        public NotificationService() : this(null) { }

        internal NotificationService(Func<string, string, bool>? showTrayAlert) : this(
            (xml, deliveryFailed) => ShowDesktopToast(xml, deliveryFailed, showTrayAlert), TimeProvider.System)
        {
        }

        internal NotificationService(Func<XmlDocument, Action, bool> show, TimeProvider clock)
        {
            _show = show;
            _clock = clock;
        }

        public void NotifyLowBattery(DeviceBatteryInfo device, int threshold)
        {
            if (!device.IsConnected || device.IsCharging || device.IsBatteryReadingStale ||
                device.BatteryPercentage is < 0 or > 100 || device.BatteryPercentage > threshold)
            {
                return;
            }

            var now = _clock.GetUtcNow();
            if (StillInCooldown(device.Id, now) || device.LegacyIds.Any(id => StillInCooldown(id, now))) return;

            try
            {
                var xml = new XmlDocument();
                xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text/><text/></binding></visual></toast>");
                var text = xml.GetElementsByTagName("text");
                text[0].InnerText = "低电量提醒";
                text[1].InnerText = $"设备「{device.DisplayName}」电量剩余 {device.BatteryPercentage}%，请及时充电。";

                string id = device.Id;
                var attempt = new NotificationAttempt(now);
                var submitted = new KeyValuePair<string, NotificationAttempt>(id, attempt);
                int failed = 0;
                void DeliveryFailed()
                {
                    Interlocked.Exchange(ref failed, 1);
                    _lastNotified.TryRemove(submitted);
                }

                if (_show(xml, DeliveryFailed))
                {
                    _lastNotified[id] = attempt;
                    if (Volatile.Read(ref failed) != 0) _lastNotified.TryRemove(submitted);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Failed to send low-battery notification: {ex.Message}");
            }
        }

        internal void ForgetDevice(string id) => _lastNotified.TryRemove(id, out _);

        private bool StillInCooldown(string id, DateTimeOffset now) =>
            _lastNotified.TryGetValue(id, out var last) && now - last.Time < NotificationCooldown;

        private static bool ShowDesktopToast(XmlDocument xml, Action deliveryFailed, Func<string, string, bool>? showTrayAlert)
        {
            bool ShowFromTray()
            {
                var text = xml.GetElementsByTagName("text");
                return showTrayAlert?.Invoke(text[0].InnerText, text[1].InnerText) == true;
            }

            if (!DesktopToastRegistration.TryRegister()) return ShowFromTray();

            try
            {
                var notifier = ToastNotificationManager.CreateToastNotifier(DesktopToastRegistration.AppId);
                if (notifier.Setting != NotificationSetting.Enabled) return false;

                var toast = new ToastNotification(xml)
                {
                    ExpirationTime = DateTimeOffset.Now.AddMinutes(5)
                };
                toast.Failed += (_, args) =>
                {
                    deliveryFailed();
                    Trace.TraceWarning($"Windows could not deliver the low-battery notification: {args.ErrorCode?.Message}");
                };
                notifier.Show(toast);
                return true;
            }
            catch (Exception ex) when (ex.HResult is ElementNotFound or NoPackageIdentity)
            {
                return ShowFromTray();
            }
        }

        private sealed class NotificationAttempt(DateTimeOffset time)
        {
            public DateTimeOffset Time { get; } = time;
        }
    }
}
