using Windows.System.Power;

namespace Quartz.Models;

public enum ConnectionType
{
    Disconnected,
    Dongle24Ghz,
    Bluetooth,
    Usb,
    Unknown
}

public enum BatteryLevelTier
{
    Disconnected,
    Charging,
    Low,
    Medium,
    High
}

public sealed record GameSirHidSnapshot(
    string DeviceName,
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    ushort VersionNumber,
    bool IsWirelessDongle,
    bool HasTelemetry,
    byte? ReportId,
    byte? ChargeStateRaw,
    byte? BatteryPercent,
    byte? ProfileIndex,
    string RawHeaderHex,
    string? Error,
    DateTimeOffset CapturedAt)
{
    public bool IsCharging => ChargeStateRaw == 1 || BatteryPercent == 0xFF;
}

public sealed record WinRtBatterySnapshot(
    string SourceCollection,
    string ControllerName,
    string NonRoamableId,
    ushort HardwareVendorId,
    ushort HardwareProductId,
    bool HasBatteryReport,
    BatteryStatus? Status,
    string StatusText,
    int? RemainingMwh,
    int? FullMwh,
    int? ChargeRateMw,
    int? ComputedPercent,
    DateTimeOffset CapturedAt);

public sealed record BluetoothBatterySnapshot(
    string DeviceName,
    string InstanceId,
    bool IsPresent,
    bool IsStarted,
    bool? IsAepConnected,
    byte? BatteryPercent,
    uint DevNodeStatus,
    uint ProblemCode,
    DateTimeOffset CapturedAt);

public sealed record BatteryStatusSnapshot(
    bool IsConnected,
    string ControllerName,
    ConnectionType ConnectionType,
    int? DisplayPercent,
    string PercentSource,
    bool IsCharging,
    byte? ActiveProfile,
    BatteryLevelTier LevelTier,
    string LevelDescription,
    string ConnectionDescription,
    DateTimeOffset CapturedAt,
    DateTimeOffset? LastLevelChangedAt,
    IReadOnlyList<GameSirHidSnapshot> GameSirDevices,
    IReadOnlyList<WinRtBatterySnapshot> WinRtDevices,
    IReadOnlyList<BluetoothBatterySnapshot> BluetoothDevices,
    string? DiagnosticError)
{
    public static BatteryStatusSnapshot Disconnected(
        DateTimeOffset now,
        DateTimeOffset? lastChangedAt,
        string? controllerName = null,
        string? connectionDesc = null,
        IReadOnlyList<GameSirHidSnapshot>? gameSirDevices = null,
        IReadOnlyList<WinRtBatterySnapshot>? winRtDevices = null,
        IReadOnlyList<BluetoothBatterySnapshot>? btDevices = null,
        string? error = null) =>
        new(
            IsConnected: false,
            ControllerName: controllerName ?? "Контроллер не подключён",
            ConnectionType: ConnectionType.Disconnected,
            DisplayPercent: null,
            PercentSource: "Нет данных",
            IsCharging: false,
            ActiveProfile: null,
            LevelTier: BatteryLevelTier.Disconnected,
            LevelDescription: "Не подключён",
            ConnectionDescription: connectionDesc ?? "Не подключён",
            CapturedAt: now,
            LastLevelChangedAt: lastChangedAt,
            GameSirDevices: gameSirDevices ?? Array.Empty<GameSirHidSnapshot>(),
            WinRtDevices: winRtDevices ?? Array.Empty<WinRtBatterySnapshot>(),
            BluetoothDevices: btDevices ?? Array.Empty<BluetoothBatterySnapshot>(),
            DiagnosticError: error);

    public string FormatTimeSinceChange(DateTimeOffset now)
    {
        if (LastLevelChangedAt is null)
        {
            return "нет изменений";
        }

        var elapsed = now - LastLevelChangedAt.Value;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed.TotalSeconds < 60)
        {
            return "только что";
        }

        if (elapsed.TotalMinutes < 60)
        {
            return $"{(int)elapsed.TotalMinutes} мин назад";
        }

        if (elapsed.TotalHours < 24)
        {
            return $"{(int)elapsed.TotalHours} ч {elapsed.Minutes} мин назад";
        }

        return $"{(int)elapsed.TotalDays} дн {elapsed.Hours} ч назад";
    }
}

public sealed record NotificationStateSnapshot(
    bool LowBatteryNotified,
    bool WasCharging,
    bool FullChargeNotified);

public sealed record DiagnosticLogEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Message)
{
    public string FormatLine() => $"[{Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss}] [{Category}] {Message}";
}
