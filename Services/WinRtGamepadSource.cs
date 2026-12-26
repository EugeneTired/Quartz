using Quartz.Models;
using Windows.Devices.Power;
using Windows.Gaming.Input;
using Windows.System.Power;

namespace Quartz.Services;

public sealed class WinRtGamepadSource : IDisposable
{
    private bool _disposed;

    public event EventHandler<string>? TopologyChanged;

    public WinRtGamepadSource()
    {
        Gamepad.GamepadAdded += OnGamepadAdded;
        Gamepad.GamepadRemoved += OnGamepadRemoved;
        RawGameController.RawGameControllerAdded += OnRawControllerAdded;
        RawGameController.RawGameControllerRemoved += OnRawControllerRemoved;
    }

    public IReadOnlyList<WinRtBatterySnapshot> Poll(DateTimeOffset now)
    {
        var results = new List<WinRtBatterySnapshot>();
        var seenRawIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<Gamepad> gamepads;
        try
        {
            gamepads = Gamepad.Gamepads.ToArray();
        }
        catch
        {
            gamepads = Array.Empty<Gamepad>();
        }

        foreach (var gamepad in gamepads)
        {
            try
            {
                RawGameController? raw = null;
                try
                {
                    raw = RawGameController.FromGameController(gamepad);
                }
                catch
                {
                    // Контроллер мог отключиться во время сопоставления.
                }

                var nonRoamableId = raw?.NonRoamableId ?? string.Empty;
                if (!string.IsNullOrEmpty(nonRoamableId))
                {
                    seenRawIds.Add(nonRoamableId);
                }

                BatteryReport? report = null;
                try
                {
                    report = gamepad.TryGetBatteryReport();
                }
                catch
                {
                    // Пробуем получить отчёт через RawGameController ниже.
                }

                if (report is null && raw is not null)
                {
                    try
                    {
                        report = raw.TryGetBatteryReport();
                    }
                    catch
                    {
                        // Игнорируем ошибку чтения при отключении.
                    }
                }

                var sourceName = raw is not null ? "Gamepad + RawGameController" : "Gamepad";
                var displayName = !string.IsNullOrWhiteSpace(raw?.DisplayName)
                    ? raw.DisplayName
                    : "Xbox Gamepad";

                results.Add(BuildSnapshot(
                    sourceName,
                    displayName,
                    nonRoamableId,
                    raw?.HardwareVendorId ?? 0,
                    raw?.HardwareProductId ?? 0,
                    report,
                    now));
            }
            catch
            {
                // Пропускаем контроллер, если он исчез в момент опроса.
            }
        }

        IReadOnlyList<RawGameController> rawControllers;
        try
        {
            rawControllers = RawGameController.RawGameControllers.ToArray();
        }
        catch
        {
            rawControllers = Array.Empty<RawGameController>();
        }

        foreach (var raw in rawControllers)
        {
            try
            {
                var nonRoamableId = raw.NonRoamableId ?? string.Empty;
                if (!string.IsNullOrEmpty(nonRoamableId) && seenRawIds.Contains(nonRoamableId))
                {
                    continue;
                }

                BatteryReport? report = null;
                try
                {
                    report = raw.TryGetBatteryReport();
                }
                catch
                {
                    // Игнорируем ошибку чтения при отключении.
                }

                var displayName = !string.IsNullOrWhiteSpace(raw.DisplayName)
                    ? raw.DisplayName
                    : "Raw Game Controller";

                results.Add(BuildSnapshot(
                    "RawGameController",
                    displayName,
                    nonRoamableId,
                    raw.HardwareVendorId,
                    raw.HardwareProductId,
                    report,
                    now));
            }
            catch
            {
                // Пропускаем контроллер, если он исчез в момент опроса.
            }
        }

        return results;
    }

    private static WinRtBatterySnapshot BuildSnapshot(
        string sourceCollection,
        string displayName,
        string nonRoamableId,
        ushort vendorId,
        ushort productId,
        BatteryReport? report,
        DateTimeOffset now)
    {
        if (report is null)
        {
            return new WinRtBatterySnapshot(
                SourceCollection: sourceCollection,
                ControllerName: displayName,
                NonRoamableId: nonRoamableId,
                HardwareVendorId: vendorId,
                HardwareProductId: productId,
                HasBatteryReport: false,
                Status: null,
                StatusText: "Unavailable",
                RemainingMwh: null,
                FullMwh: null,
                ChargeRateMw: null,
                ComputedPercent: null,
                CapturedAt: now);
        }

        var status = report.Status;
        var remaining = report.RemainingCapacityInMilliwattHours;
        var full = report.FullChargeCapacityInMilliwattHours;
        var rate = report.ChargeRateInMilliwatts;

        int? computedPercent = null;
        if (remaining is int rem && full is int fullCap && fullCap > 0)
        {
            computedPercent = Math.Clamp((int)Math.Round(rem * 100.0 / fullCap), 0, 100);
        }

        return new WinRtBatterySnapshot(
            SourceCollection: sourceCollection,
            ControllerName: displayName,
            NonRoamableId: nonRoamableId,
            HardwareVendorId: vendorId,
            HardwareProductId: productId,
            HasBatteryReport: true,
            Status: status,
            StatusText: status.ToString(),
            RemainingMwh: remaining,
            FullMwh: full,
            ChargeRateMw: rate,
            ComputedPercent: computedPercent,
            CapturedAt: now);
    }

    private void OnGamepadAdded(object? sender, Gamepad e) =>
        TopologyChanged?.Invoke(this, "WinRT: Gamepad подключён");

    private void OnGamepadRemoved(object? sender, Gamepad e) =>
        TopologyChanged?.Invoke(this, "WinRT: Gamepad отключён");

    private void OnRawControllerAdded(object? sender, RawGameController e) =>
        TopologyChanged?.Invoke(this, $"WinRT: RawGameController подключён ({e.DisplayName})");

    private void OnRawControllerRemoved(object? sender, RawGameController e) =>
        TopologyChanged?.Invoke(this, $"WinRT: RawGameController отключён ({e.DisplayName})");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Gamepad.GamepadAdded -= OnGamepadAdded;
        Gamepad.GamepadRemoved -= OnGamepadRemoved;
        RawGameController.RawGameControllerAdded -= OnRawControllerAdded;
        RawGameController.RawGameControllerRemoved -= OnRawControllerRemoved;
    }
}
