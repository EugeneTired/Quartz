using Microsoft.Toolkit.Uwp.Notifications;
using Quartz.Models;
using Windows.System.Power;

namespace Quartz.Services;

public sealed class NotificationService
{
    private const int LowBatteryResetPercent = 40;

    private readonly object _gate = new();
    private readonly Action<string, string> _log;
    private readonly Action<string, string>? _fallbackBalloon;

    private bool _lowBatteryNotified;
    private bool _wasCharging;
    private bool _fullChargeNotified;

    public NotificationService(Action<string, string> log, Action<string, string>? fallbackBalloon = null)
    {
        _log = log;
        _fallbackBalloon = fallbackBalloon;
    }

    public NotificationStateSnapshot GetState()
    {
        lock (_gate)
        {
            return new NotificationStateSnapshot(_lowBatteryNotified, _wasCharging, _fullChargeNotified);
        }
    }

    public void Evaluate(BatteryStatusSnapshot snapshot, AppSettings settings)
    {
        string? toastTitle = null;
        string? toastBody = null;

        lock (_gate)
        {
            var pct = snapshot.DisplayPercent;
            var primaryWinRtStatus = snapshot.WinRtDevices
                .FirstOrDefault(d => d.HasBatteryReport)?.Status;

            if (!snapshot.IsConnected)
            {
                if (_wasCharging)
                {
                    _log("Notify", "Контроллер отключён — сброс флага зарядки.");
                }

                _wasCharging = false;
                _fullChargeNotified = false;
                return;
            }

            // 1. Отслеживание цикла зарядки для уведомления о полном заряде.
            // Для Bluetooth (без статуса Charging) не допускаем ложных срабатываний на 100%.
            var supportsChargingDetection = snapshot.ConnectionType is ConnectionType.Usb or ConnectionType.Dongle24Ghz;
            var isChargingNow = supportsChargingDetection
                && (snapshot.IsCharging || (snapshot.ConnectionType == ConnectionType.Usb && primaryWinRtStatus == BatteryStatus.Charging));

            if (snapshot.ConnectionType == ConnectionType.Bluetooth)
            {
                if (_wasCharging)
                {
                    _log("Notify", "Переход на Bluetooth — сброс флага зарядки (защита от ложных 100%).");
                    _wasCharging = false;
                    _fullChargeNotified = false;
                }
            }
            else if (isChargingNow)
            {
                if (!_wasCharging)
                {
                    _wasCharging = true;
                    _fullChargeNotified = false;
                    _log("Notify", $"Зафиксирована зарядка ({snapshot.ConnectionDescription}) — отслеживаем завершение до 100%.");
                }
                else if (!_fullChargeNotified && pct is >= 100 && primaryWinRtStatus == BatteryStatus.Idle)
                {
                    _fullChargeNotified = true;
                    _wasCharging = false;
                    toastTitle = $"Зарядка {snapshot.ControllerName} завершена";
                    toastBody = "Аккумулятор заряжен до 100%. Можно снимать с зарядки!";
                    _log("Notify", "Отправлено уведомление о полном заряде (Charging -> Idle/100%).");
                }
            }
            else if (_wasCharging && !_fullChargeNotified && supportsChargingDetection)
            {
                var reachedIdleOrFull = (snapshot.ConnectionType == ConnectionType.Usb && primaryWinRtStatus == BatteryStatus.Idle)
                    || (pct is >= 99 && primaryWinRtStatus != BatteryStatus.Discharging);

                if (reachedIdleOrFull)
                {
                    _fullChargeNotified = true;
                    _wasCharging = false;
                    var pctText = pct.HasValue ? $"{pct.Value}%" : "100%";
                    toastTitle = $"Зарядка {snapshot.ControllerName} завершена";
                    toastBody = $"Аккумулятор полностью заряжен ({pctText}). Можно снимать с зарядки!";
                    _log("Notify", $"Отправлено уведомление о полном заряде ({snapshot.ConnectionDescription}, {pctText}).");
                }
            }

            // 2. Умное уведомление о низком заряде с гистерезисом сброса (> 40%).
            if (_lowBatteryNotified && pct is > LowBatteryResetPercent)
            {
                _lowBatteryNotified = false;
                _log("Notify", $"Заряд поднялся до {pct.Value}% (> {LowBatteryResetPercent}%) — флаг низкого заряда сброшен.");
            }

            if (toastTitle is null && !snapshot.IsCharging)
            {
                var threshold = Math.Clamp(settings.LowBatteryThreshold, 5, 50);
                var isLowCondition = (pct.HasValue && pct.Value <= threshold)
                    || (!pct.HasValue && snapshot.LevelTier == BatteryLevelTier.Low);

                if (isLowCondition && !_lowBatteryNotified)
                {
                    _lowBatteryNotified = true;
                    var pctText = pct.HasValue ? $"{pct.Value}%" : "низкий уровень";
                    toastTitle = $"Низкий заряд: {snapshot.ControllerName}";
                    toastBody = $"Осталось {pctText} ({snapshot.LevelDescription}, {snapshot.ConnectionDescription}). Пора на зарядку!";
                    _log("Notify", $"Отправлено уведомление о низком заряде ({pctText}, порог <= {threshold}%).");
                }
            }
        }

        if (toastTitle is not null && toastBody is not null)
        {
            SendToast(toastTitle, toastBody, settings.SoundEnabled);
        }
    }

    private void SendToast(string title, string body, bool soundEnabled)
    {
        try
        {
            var builder = new ToastContentBuilder()
                .AddText(title)
                .AddText(body);

            if (!soundEnabled)
            {
                builder.AddAudio(new ToastAudio { Silent = true });
            }

            builder.Show();
        }
        catch (Exception ex)
        {
            _log("Notify", $"Ошибка Windows Toast ({ex.Message}), используем fallback-подсказку трея.");
            _fallbackBalloon?.Invoke(title, body);
        }
    }
}
