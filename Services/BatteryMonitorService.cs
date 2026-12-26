using Quartz.Models;
using Windows.System.Power;

namespace Quartz.Services;

public sealed class BatteryMonitorService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private const int MaxLogEntries = 500;

    private readonly GameSirHidSource _gameSirSource;
    private readonly WinRtGamepadSource _winRtSource;
    private readonly BluetoothBatterySource _bluetoothSource;
    private readonly NotificationService _notificationService;

    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly List<DiagnosticLogEntry> _logs = new();

    private System.Threading.Timer? _pollTimer;
    private System.Threading.Timer? _debounceTimer;
    private AppSettings _settings;

    private BatteryStatusSnapshot _currentSnapshot;
    private DateTimeOffset? _lastLevelChangedAt;
    private int? _lastTrackedPercent;
    private bool _lastTrackedConnected;
    private bool _lastTrackedCharging;
    private string _lastRawSignature = string.Empty;
    private bool _disposed;

    public event EventHandler<BatteryStatusSnapshot>? SnapshotUpdated;
    public event EventHandler<DiagnosticLogEntry>? LogAdded;

    public BatteryMonitorService(AppSettings initialSettings, Action<string, string>? fallbackBalloon = null)
    {
        _settings = initialSettings.Clone();
        _gameSirSource = new GameSirHidSource();
        _winRtSource = new WinRtGamepadSource();
        _bluetoothSource = new BluetoothBatterySource();
        _notificationService = new NotificationService(AddLog, fallbackBalloon);
        _currentSnapshot = BatteryStatusSnapshot.Disconnected(DateTimeOffset.Now, null);

        _winRtSource.TopologyChanged += OnWinRtTopologyChanged;
    }

    public BatteryStatusSnapshot CurrentSnapshot
    {
        get
        {
            lock (_stateLock)
            {
                return _currentSnapshot;
            }
        }
    }

    public AppSettings Settings
    {
        get
        {
            lock (_stateLock)
            {
                return _settings.Clone();
            }
        }
    }

    public NotificationStateSnapshot NotificationState => _notificationService.GetState();

    public IReadOnlyList<DiagnosticLogEntry> GetLogs()
    {
        lock (_stateLock)
        {
            return _logs.ToArray();
        }
    }

    public void ClearLogs()
    {
        lock (_stateLock)
        {
            _logs.Clear();
        }

        AddLog("System", "Лог диагностики очищен.");
    }

    public void UpdateSettings(AppSettings settings)
    {
        lock (_stateLock)
        {
            _settings = settings.Clone();
        }

        AddLog(
            "Settings",
            $"Настройки обновлены: порог <= {settings.LowBatteryThreshold}%, звук={(settings.SoundEnabled ? "вкл" : "выкл")}, автозапуск={(settings.StartWithWindows ? "вкл" : "выкл")}.");
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        AddLog("System", "Мониторинг запущен (GameSir HID + WinRT + Bluetooth PnP, опрос каждые 10 сек).");
        _pollTimer = new System.Threading.Timer(_ => _ = PollAsync("Таймер 10 сек"), null, TimeSpan.Zero, PollInterval);
    }

    public Task RefreshNowAsync(string reason = "Ручное обновление") => PollAsync(reason);

    private void OnWinRtTopologyChanged(object? sender, string reason)
    {
        if (_disposed)
        {
            return;
        }

        AddLog("WinRT", reason);

        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(
            _ => _ = PollAsync($"Событие ({reason})"),
            null,
            TimeSpan.FromMilliseconds(450),
            Timeout.InfiniteTimeSpan);
    }

    private async Task PollAsync(string reason)
    {
        if (_disposed)
        {
            return;
        }

        if (!await _pollLock.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.Now;
            var snapshot = await CollectSnapshotAsync(now).ConfigureAwait(false);

            AppSettings currentSettings;
            lock (_stateLock)
            {
                _currentSnapshot = snapshot;
                currentSettings = _settings.Clone();
            }

            LogRawChangesIfNeeded(snapshot, reason);
            _notificationService.Evaluate(snapshot, currentSettings);
            SnapshotUpdated?.Invoke(this, snapshot);
        }
        catch (Exception ex)
        {
            AddLog("Error", $"Сбой при опросе ({reason}): {ex.Message}");
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private async Task<BatteryStatusSnapshot> CollectSnapshotAsync(DateTimeOffset now)
    {
        IReadOnlyList<GameSirHidSnapshot> gameSirDevices = Array.Empty<GameSirHidSnapshot>();
        IReadOnlyList<WinRtBatterySnapshot> winRtDevices = Array.Empty<WinRtBatterySnapshot>();
        IReadOnlyList<BluetoothBatterySnapshot> btDevices = Array.Empty<BluetoothBatterySnapshot>();
        string? error = null;

        try
        {
            gameSirDevices = await _gameSirSource.PollAsync(now).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = $"GameSir HID: {ex.Message}";
        }

        try
        {
            winRtDevices = await Task.Run(() => _winRtSource.Poll(now)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = AppendError(error, $"WinRT: {ex.Message}");
        }

        try
        {
            btDevices = await Task.Run(() => _bluetoothSource.Poll(now)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = AppendError(error, $"Bluetooth PnP: {ex.Message}");
        }

        // 1. Приоритет №1: GameSir HID (прямая телеметрия 0x12 с точным процентом до 1%).
        var activeGameSir = gameSirDevices.FirstOrDefault(g => g.HasTelemetry && g.BatteryPercent.HasValue);
        if (activeGameSir is not null)
        {
            var connType = activeGameSir.IsWirelessDongle ? ConnectionType.Dongle24Ghz : ConnectionType.Usb;
            var isCharging = activeGameSir.IsCharging;
            int? displayPercent = activeGameSir.BatteryPercent;

            var (tier, levelDesc) = ClassifyLevel(true, isCharging, connType, displayPercent, null);
            var connDesc = activeGameSir.IsWirelessDongle ? "2.4 ГГц донгл" : "USB";

            UpdateChangeTracking(now, isConnected: true, isCharging, displayPercent);

            return new BatteryStatusSnapshot(
                IsConnected: true,
                ControllerName: activeGameSir.DeviceName,
                ConnectionType: connType,
                DisplayPercent: displayPercent,
                PercentSource: "GameSir HID (0x12)",
                IsCharging: isCharging,
                ActiveProfile: activeGameSir.ProfileIndex,
                LevelTier: tier,
                LevelDescription: levelDesc,
                ConnectionDescription: connDesc,
                CapturedAt: now,
                LastLevelChangedAt: _lastLevelChangedAt,
                GameSirDevices: gameSirDevices,
                WinRtDevices: winRtDevices,
                BluetoothDevices: btDevices,
                DiagnosticError: error);
        }

        var primaryWinRt = SelectPrimaryWinRt(winRtDevices);
        var activeBt = SelectActiveBluetooth(btDevices);

        // Если подключён только спящий донгл GameSir (телеметрии 0x12 нет), а WinRT видит лишь его XInput-эндпоинт без батареи:
        var sleepingGameSir = gameSirDevices.FirstOrDefault();
        if (sleepingGameSir is not null
            && activeBt is null
            && (primaryWinRt is null || (primaryWinRt.HardwareVendorId == GameSirHidSource.GameSirVendorId && !primaryWinRt.ComputedPercent.HasValue && primaryWinRt.Status != BatteryStatus.Charging)))
        {
            UpdateChangeTracking(now, isConnected: false, isCharging: false, displayPercent: null);
            return BatteryStatusSnapshot.Disconnected(
                now,
                _lastLevelChangedAt,
                controllerName: sleepingGameSir.DeviceName,
                connectionDesc: sleepingGameSir.IsWirelessDongle ? "2.4 ГГц донгл (сон)" : "USB (ожидание)",
                gameSirDevices: gameSirDevices,
                winRtDevices: winRtDevices,
                btDevices: btDevices,
                error: error);
        }

        // 2. Классическая связка для Xbox и Bluetooth-геймпадов (WinRT + Bluetooth PnP).
        var isWinRtCharging = primaryWinRt?.Status == BatteryStatus.Charging;
        var hasWinRt = primaryWinRt is not null;
        var hasActiveBt = activeBt is not null;

        ConnectionType connectionType;
        if (isWinRtCharging)
        {
            connectionType = ConnectionType.Usb;
        }
        else if (hasWinRt && !hasActiveBt)
        {
            connectionType = ConnectionType.Usb;
        }
        else if (hasActiveBt)
        {
            connectionType = ConnectionType.Bluetooth;
        }
        else if (hasWinRt)
        {
            connectionType = ConnectionType.Unknown;
        }
        else
        {
            connectionType = ConnectionType.Disconnected;
        }

        var isConnected = connectionType != ConnectionType.Disconnected;
        if (!isConnected)
        {
            UpdateChangeTracking(now, isConnected: false, isCharging: false, displayPercent: null);
            return BatteryStatusSnapshot.Disconnected(now, _lastLevelChangedAt, null, null, gameSirDevices, winRtDevices, btDevices, error);
        }

        int? fallbackPercent;
        string percentSource;

        if (connectionType == ConnectionType.Bluetooth)
        {
            if (activeBt?.BatteryPercent is byte btPct)
            {
                fallbackPercent = btPct;
                percentSource = "Bluetooth PnP";
            }
            else if (primaryWinRt?.ComputedPercent is int winRtPct)
            {
                fallbackPercent = winRtPct;
                percentSource = "WinRT BatteryReport";
            }
            else
            {
                fallbackPercent = null;
                percentSource = "Нет данных";
            }
        }
        else
        {
            if (primaryWinRt?.ComputedPercent is int winRtPct)
            {
                fallbackPercent = winRtPct;
                percentSource = "WinRT BatteryReport";
            }
            else if (activeBt?.BatteryPercent is byte btPct)
            {
                fallbackPercent = btPct;
                percentSource = "Bluetooth PnP";
            }
            else
            {
                fallbackPercent = null;
                percentSource = "Нет данных";
            }
        }

        var controllerName = ResolveControllerName(primaryWinRt, activeBt);
        var isChargingFallback = connectionType == ConnectionType.Usb && isWinRtCharging;
        var (fallbackTier, fallbackDesc) = ClassifyLevel(isConnected, isChargingFallback, connectionType, fallbackPercent, primaryWinRt?.Status);
        var connectionDesc = connectionType switch
        {
            ConnectionType.Bluetooth => "Bluetooth",
            ConnectionType.Usb => "USB",
            ConnectionType.Dongle24Ghz => "2.4 ГГц донгл",
            ConnectionType.Unknown => "Подключён",
            _ => "Не подключён"
        };

        UpdateChangeTracking(now, isConnected, isChargingFallback, fallbackPercent);

        return new BatteryStatusSnapshot(
            IsConnected: isConnected,
            ControllerName: controllerName,
            ConnectionType: connectionType,
            DisplayPercent: fallbackPercent,
            PercentSource: percentSource,
            IsCharging: isChargingFallback,
            ActiveProfile: null,
            LevelTier: fallbackTier,
            LevelDescription: fallbackDesc,
            ConnectionDescription: connectionDesc,
            CapturedAt: now,
            LastLevelChangedAt: _lastLevelChangedAt,
            GameSirDevices: gameSirDevices,
            WinRtDevices: winRtDevices,
            BluetoothDevices: btDevices,
            DiagnosticError: error);
    }

    private static string ResolveControllerName(WinRtBatterySnapshot? winRt, BluetoothBatterySnapshot? bt)
    {
        if (bt is not null && !string.IsNullOrWhiteSpace(bt.DeviceName))
        {
            return bt.DeviceName;
        }

        if (winRt is not null && !string.IsNullOrWhiteSpace(winRt.ControllerName))
        {
            return winRt.ControllerName;
        }

        return "Геймпад";
    }

    private static string AppendError(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : $"{current}; {next}";

    private void UpdateChangeTracking(DateTimeOffset now, bool isConnected, bool isCharging, int? displayPercent)
    {
        lock (_stateLock)
        {
            var isFirstObservation = _lastLevelChangedAt is null;
            var changed = isFirstObservation
                || _lastTrackedConnected != isConnected
                || _lastTrackedCharging != isCharging
                || _lastTrackedPercent != displayPercent;

            if (changed)
            {
                _lastLevelChangedAt = now;
                _lastTrackedConnected = isConnected;
                _lastTrackedCharging = isCharging;
                _lastTrackedPercent = displayPercent;
            }
        }
    }

    private void LogRawChangesIfNeeded(BatteryStatusSnapshot snapshot, string reason)
    {
        var primaryGameSir = snapshot.GameSirDevices.FirstOrDefault();
        var primaryWinRt = SelectPrimaryWinRt(snapshot.WinRtDevices);
        var primaryBt = SelectActiveBluetooth(snapshot.BluetoothDevices) ?? snapshot.BluetoothDevices.FirstOrDefault();

        var gsSig = primaryGameSir is null
            ? "GameSir=none"
            : $"GameSir={(primaryGameSir.HasTelemetry ? $"{primaryGameSir.BatteryPercent}%,Chg={primaryGameSir.ChargeStateRaw},Prof={primaryGameSir.ProfileIndex}" : primaryGameSir.Error ?? "no-telemetry")}";

        var winRtSig = primaryWinRt is null
            ? "WinRT=none"
            : $"WinRT={primaryWinRt.StatusText},Rem={primaryWinRt.RemainingMwh?.ToString() ?? "-"},Full={primaryWinRt.FullMwh?.ToString() ?? "-"},Pct={primaryWinRt.ComputedPercent?.ToString() ?? "-"}";

        var btSig = primaryBt is null
            ? "BT=none"
            : $"BT={primaryBt.BatteryPercent?.ToString() ?? "-"}%,Present={primaryBt.IsPresent},Started={primaryBt.IsStarted}";

        var summarySig = $"Dev={snapshot.ControllerName},Conn={snapshot.ConnectionType},Display={snapshot.DisplayPercent?.ToString() ?? "-"}% ({snapshot.LevelDescription}),Src={snapshot.PercentSource}|{gsSig}|{winRtSig}|{btSig}";

        bool changed;
        lock (_stateLock)
        {
            changed = !string.Equals(_lastRawSignature, summarySig, StringComparison.Ordinal);
            if (changed)
            {
                _lastRawSignature = summarySig;
            }
        }

        if (changed)
        {
            AddLog("State", $"{summarySig} [{reason}]");
        }
        else if (reason.StartsWith("Ручное", StringComparison.OrdinalIgnoreCase)
                 || reason.StartsWith("Кнопка", StringComparison.OrdinalIgnoreCase))
        {
            AddLog("Poll", $"Опрос ({reason}): изменений нет ({snapshot.ConnectionDescription}, {snapshot.DisplayPercent?.ToString() ?? "—"}%).");
        }
    }

    private static WinRtBatterySnapshot? SelectPrimaryWinRt(IReadOnlyList<WinRtBatterySnapshot> devices)
    {
        if (devices.Count == 0)
        {
            return null;
        }

        return devices
            .OrderByDescending(d => d.Status == BatteryStatus.Charging)
            .ThenByDescending(d => d.ControllerName.Contains("Xbox", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.HasBatteryReport)
            .ThenByDescending(d => d.ComputedPercent.HasValue)
            .First();
    }

    private static BluetoothBatterySnapshot? SelectActiveBluetooth(IReadOnlyList<BluetoothBatterySnapshot> devices)
    {
        if (devices.Count == 0)
        {
            return null;
        }

        return devices
            .Where(d => (d.IsPresent && d.IsStarted) || d.IsAepConnected == true)
            .OrderByDescending(d => d.BatteryPercent.HasValue)
            .ThenByDescending(d => d.IsAepConnected == true)
            .ThenByDescending(d => d.IsStarted)
            .FirstOrDefault();
    }

    private static (BatteryLevelTier Tier, string Description) ClassifyLevel(
        bool isConnected,
        bool isCharging,
        ConnectionType connectionType,
        int? percent,
        BatteryStatus? winRtStatus)
    {
        if (!isConnected)
        {
            return (BatteryLevelTier.Disconnected, "Не подключён");
        }

        if (isCharging)
        {
            var chargingLabel = connectionType == ConnectionType.Dongle24Ghz
                ? "Заряжается (док / USB)"
                : "Заряжается по USB";
            return (BatteryLevelTier.Charging, chargingLabel);
        }

        if (percent is int pct)
        {
            if (pct <= 25)
            {
                return (BatteryLevelTier.Low, "Низкий");
            }

            if (pct < 70)
            {
                return (BatteryLevelTier.Medium, "Средний");
            }

            return (BatteryLevelTier.High, "Высокий");
        }

        return winRtStatus == BatteryStatus.Idle
            ? (BatteryLevelTier.High, "Высокий")
            : (BatteryLevelTier.Medium, "Средний");
    }

    private void AddLog(string category, string message)
    {
        var entry = new DiagnosticLogEntry(DateTimeOffset.Now, category, message);
        lock (_stateLock)
        {
            _logs.Add(entry);
            if (_logs.Count > MaxLogEntries)
            {
                _logs.RemoveRange(0, _logs.Count - MaxLogEntries);
            }
        }

        LogAdded?.Invoke(this, entry);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _winRtSource.TopologyChanged -= OnWinRtTopologyChanged;
        _pollTimer?.Dispose();
        _debounceTimer?.Dispose();
        _winRtSource.Dispose();
        _pollLock.Dispose();
    }
}
