using System.Text;
using Quartz.Models;
using Quartz.Services;

namespace Quartz.UI;

public sealed class DiagnosticsForm : Form
{
    private readonly BatteryMonitorService _monitor;
    private readonly Label _summaryLabel;
    private readonly Label _flagsLabel;
    private readonly BufferedListView _sourcesTable;
    private readonly TextBox _logTextBox;
    private readonly Button _copyButton;
    private readonly System.Windows.Forms.Timer _ageTimer;

    public DiagnosticsForm(BatteryMonitorService monitor)
    {
        _monitor = monitor;

        Text = "Quartz — Окно диагностики (Debug Console)";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        BackColor = WinterTheme.BgDeep;
        ForeColor = WinterTheme.TextPrimary;
        MinimumSize = new Size(800, 540);
        ClientSize = new Size(960, 640);

        HandleCreated += (_, _) => WinterTheme.ApplyDarkTitleBar(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14),
            BackColor = WinterTheme.BgDeep,
            ColumnCount = 1,
            RowCount = 4
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. Сводка состояния
        var headerPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(12, 10, 12, 10),
            BackColor = WinterTheme.BgPanel,
            Margin = new Padding(0, 0, 0, 10)
        };

        var headerStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = WinterTheme.BgPanel,
            ColumnCount = 1,
            RowCount = 2
        };

        _summaryLabel = new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 10.2f),
            ForeColor = WinterTheme.TextPrimary,
            Text = "Инициализация..."
        };

        _flagsLabel = new Label
        {
            AutoSize = true,
            ForeColor = WinterTheme.TextMuted,
            Margin = new Padding(0, 4, 0, 0),
            Text = string.Empty
        };

        headerStack.Controls.Add(_summaryLabel, 0, 0);
        headerStack.Controls.Add(_flagsLabel, 0, 1);
        headerPanel.Controls.Add(headerStack);

        // 2. Таблица сырых данных из всех 3 источников
        var sourcesPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = WinterTheme.BgPanel,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 0, 10)
        };

        var sourcesTitle = new Label
        {
            Text = "Сырые данные источников (GameSir HID 0x12 • WinRT Gaming.Input • DEVPKEY_Bluetooth_Battery)",
            Dock = DockStyle.Top,
            Height = 22,
            Font = new Font("Segoe UI Semibold", 9.0f),
            ForeColor = WinterTheme.TextMuted
        };

        _sourcesTable = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = false,
            HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = WinterTheme.BgInput,
            ForeColor = WinterTheme.TextPrimary
        };
        _sourcesTable.Columns.Add("Источник", 170);
        _sourcesTable.Columns.Add("Устройство", 200);
        _sourcesTable.Columns.Add("Статус / Флаги", 175);
        _sourcesTable.Columns.Add("Сырые значения", 275);
        _sourcesTable.Columns.Add("Заряд", 80);

        sourcesPanel.Controls.Add(_sourcesTable);
        sourcesPanel.Controls.Add(sourcesTitle);

        // 3. Лог изменений
        var logPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = WinterTheme.BgPanel,
            Padding = new Padding(10)
        };

        var logTitle = new Label
        {
            Text = "Лог изменений и событий",
            Dock = DockStyle.Top,
            Height = 22,
            Font = new Font("Segoe UI Semibold", 9.0f),
            ForeColor = WinterTheme.TextMuted
        };

        _logTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9f),
            BackColor = Color.FromArgb(20, 11, 40),
            ForeColor = Color.FromArgb(232, 226, 250)
        };
        logPanel.Controls.Add(_logTextBox);
        logPanel.Controls.Add(logTitle);

        // 4. Панель кнопок
        var actionsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = WinterTheme.BgDeep,
            Margin = new Padding(0, 10, 0, 0)
        };

        var closeButton = WinterTheme.CreateStyledButton("Закрыть", 96, 34);
        closeButton.Click += (_, _) => Close();

        var refreshButton = WinterTheme.CreateStyledButton("Обновить сейчас", 136, 34, accent: true);
        refreshButton.Click += async (_, _) => await _monitor.RefreshNowAsync("Кнопка в диагностике");

        var clearButton = WinterTheme.CreateStyledButton("Очистить лог", 116, 34);
        clearButton.Click += (_, _) =>
        {
            _monitor.ClearLogs();
            ReloadLogs();
        };

        _copyButton = WinterTheme.CreateStyledButton("Скопировать лог", 140, 34);
        _copyButton.Click += OnCopyLogClick;

        actionsPanel.Controls.Add(closeButton);
        actionsPanel.Controls.Add(refreshButton);
        actionsPanel.Controls.Add(clearButton);
        actionsPanel.Controls.Add(_copyButton);

        root.Controls.Add(headerPanel, 0, 0);
        root.Controls.Add(sourcesPanel, 0, 1);
        root.Controls.Add(logPanel, 0, 2);
        root.Controls.Add(actionsPanel, 0, 3);
        Controls.Add(root);

        _ageTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _ageTimer.Tick += (_, _) => UpdateHeaderSummary(_monitor.CurrentSnapshot);
        _ageTimer.Start();

        _monitor.SnapshotUpdated += OnSnapshotUpdated;
        _monitor.LogAdded += OnLogAdded;

        RenderSnapshot(_monitor.CurrentSnapshot);
        ReloadLogs();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _ageTimer.Stop();
        _ageTimer.Dispose();
        _monitor.SnapshotUpdated -= OnSnapshotUpdated;
        _monitor.LogAdded -= OnLogAdded;
        base.OnFormClosed(e);
    }

    private void OnSnapshotUpdated(object? sender, BatteryStatusSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() => RenderSnapshot(snapshot));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnLogAdded(object? sender, DiagnosticLogEntry entry)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() => AppendLogEntry(entry));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RenderSnapshot(BatteryStatusSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        UpdateHeaderSummary(snapshot);

        _sourcesTable.BeginUpdate();
        try
        {
            _sourcesTable.Items.Clear();

            if (snapshot.GameSirDevices.Count == 0)
            {
                AddRow("GameSir HID (0xFFF0)", "(не обнаружен)", "—", "VID_3537 UsagePage=0xFFF0 не найден", "—");
            }
            else
            {
                foreach (var gs in snapshot.GameSirDevices)
                {
                    var mode = gs.IsWirelessDongle ? "2.4G Dongle" : "USB";
                    var status = gs.HasTelemetry
                        ? $"{mode}, {(gs.IsCharging ? "Charging" : "Discharging")}, Prof={gs.ProfileIndex}"
                        : $"{mode}, Нет телеметрии";
                    var rawInfo = gs.HasTelemetry
                        ? $"VID={gs.VendorId:X4} PID={gs.ProductId:X4} ChgRaw={gs.ChargeStateRaw} | {gs.RawHeaderHex}"
                        : $"VID={gs.VendorId:X4} PID={gs.ProductId:X4} | {gs.Error ?? "ожидание"}";
                    var pctText = gs.BatteryPercent.HasValue ? $"{gs.BatteryPercent.Value}%" : "—";
                    AddRow("GameSir HID (0x12)", gs.DeviceName, status, rawInfo, pctText);
                }
            }

            if (snapshot.WinRtDevices.Count == 0)
            {
                AddRow("WinRT Gaming.Input", "(нет активных контроллеров)", "—", "Gamepad=0, RawGameController=0", "—");
            }
            else
            {
                foreach (var w in snapshot.WinRtDevices)
                {
                    var rawInfo = $"Rem={FormatNullable(w.RemainingMwh, "mWh")}, Full={FormatNullable(w.FullMwh, "mWh")}, Rate={FormatNullable(w.ChargeRateMw, "mW")}, VID={w.HardwareVendorId:X4} PID={w.HardwareProductId:X4}";
                    var pctText = w.ComputedPercent.HasValue ? $"{w.ComputedPercent.Value}%" : "—";
                    AddRow($"WinRT ({w.SourceCollection})", w.ControllerName, w.StatusText, rawInfo, pctText);
                }
            }

            if (snapshot.BluetoothDevices.Count == 0)
            {
                AddRow("Bluetooth PnP", "(BT-геймпад не найден)", "—", "DEVPKEY_Bluetooth_Battery: нет", "—");
            }
            else
            {
                foreach (var b in snapshot.BluetoothDevices)
                {
                    var flags = $"Present={BoolRu(b.IsPresent)}, Started={BoolRu(b.IsStarted)}, Aep={NullableBoolRu(b.IsAepConnected)}";
                    var rawInfo = $"DEVPKEY_Bluetooth_Battery={(b.BatteryPercent.HasValue ? $"{b.BatteryPercent.Value}%" : "null")} | DevNode=0x{b.DevNodeStatus:X}, Prob={b.ProblemCode} | {b.InstanceId}";
                    var pctText = b.BatteryPercent.HasValue ? $"{b.BatteryPercent.Value}%" : "—";
                    AddRow("Bluetooth PnP", b.DeviceName, flags, rawInfo, pctText);
                }
            }
        }
        finally
        {
            _sourcesTable.EndUpdate();
        }
    }

    private void UpdateHeaderSummary(BatteryStatusSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        var pctText = snapshot.DisplayPercent.HasValue ? $"{snapshot.DisplayPercent.Value}%" : "—";
        var sinceText = snapshot.FormatTimeSinceChange(DateTimeOffset.Now);

        _summaryLabel.Text = snapshot.IsConnected
            ? $"{snapshot.ControllerName}: {pctText} ({snapshot.LevelDescription}) • {snapshot.ConnectionDescription} • Источник: {snapshot.PercentSource}"
            : $"{snapshot.ControllerName} • {snapshot.ConnectionDescription} • Последний опрос: {snapshot.CapturedAt.LocalDateTime:HH:mm:ss}";

        var notifyState = _monitor.NotificationState;
        var errorPart = string.IsNullOrWhiteSpace(snapshot.DiagnosticError)
            ? string.Empty
            : $" | Ошибка: {snapshot.DiagnosticError}";

        _flagsLabel.Text =
            $"Изменение уровня: {sinceText} | Последний опрос: {snapshot.CapturedAt.LocalDateTime:HH:mm:ss} | " +
            $"Уведомления: LowNotified={BoolRu(notifyState.LowBatteryNotified)}, WasCharging={BoolRu(notifyState.WasCharging)}, FullNotified={BoolRu(notifyState.FullChargeNotified)}{errorPart}";
    }

    private void AddRow(string source, string device, string status, string raw, string percent)
    {
        var item = new ListViewItem(source);
        item.SubItems.Add(device);
        item.SubItems.Add(status);
        item.SubItems.Add(raw);
        item.SubItems.Add(percent);
        _sourcesTable.Items.Add(item);
    }

    private void ReloadLogs()
    {
        var logs = _monitor.GetLogs();
        var sb = new StringBuilder(logs.Count * 96);
        foreach (var entry in logs)
        {
            sb.AppendLine(entry.FormatLine());
        }

        _logTextBox.Text = sb.ToString();
        ScrollLogToEnd();
    }

    private void AppendLogEntry(DiagnosticLogEntry entry)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_logTextBox.TextLength > 120_000)
        {
            ReloadLogs();
            return;
        }

        _logTextBox.AppendText(entry.FormatLine() + Environment.NewLine);
        ScrollLogToEnd();
    }

    private void ScrollLogToEnd()
    {
        _logTextBox.SelectionStart = _logTextBox.TextLength;
        _logTextBox.ScrollToCaret();
    }

    private void OnCopyLogClick(object? sender, EventArgs e)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== Quartz Diagnostics Snapshot ===");
            sb.AppendLine(_summaryLabel.Text);
            sb.AppendLine(_flagsLabel.Text);
            sb.AppendLine();
            sb.AppendLine("--- Sources ---");
            foreach (ListViewItem item in _sourcesTable.Items)
            {
                sb.AppendLine($"{item.SubItems[0].Text} | {item.SubItems[1].Text} | {item.SubItems[2].Text} | {item.SubItems[3].Text} | {item.SubItems[4].Text}");
            }

            sb.AppendLine();
            sb.AppendLine("--- Log ---");
            sb.Append(_logTextBox.Text);

            Clipboard.SetText(sb.ToString());
            _copyButton.Text = "Скопировано!";

            var resetTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            resetTimer.Tick += (_, _) =>
            {
                resetTimer.Stop();
                resetTimer.Dispose();
                if (!IsDisposed)
                {
                    _copyButton.Text = "Скопировать лог";
                }
            };
            resetTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Не удалось скопировать лог в буфер обмена: {ex.Message}",
                "Quartz",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private static string FormatNullable(int? value, string unit) =>
        value.HasValue ? $"{value.Value} {unit}" : "null";

    private static string BoolRu(bool value) => value ? "Да" : "Нет";

    private static string NullableBoolRu(bool? value) => value switch
    {
        true => "Да",
        false => "Нет",
        null => "—"
    };

    private sealed class BufferedListView : ListView
    {
        public BufferedListView()
        {
            DoubleBuffered = true;
        }
    }
}
