using Quartz.Models;
using Quartz.Services;

namespace Quartz.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly Control _uiInvoker;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusHeaderItem;
    private readonly ToolStripMenuItem _detailsItem;
    private readonly BatteryMonitorService _monitor;
    private readonly MainDashboardForm _dashboardForm;
    private readonly RegisteredWaitHandle? _showEventWaitRegistration;

    private Icon? _currentIcon;
    private DiagnosticsForm? _diagnosticsForm;
    private SettingsForm? _settingsForm;
    private bool _exiting;
    private bool _disposed;

    public TrayApplicationContext(bool startMinimized, EventWaitHandle? showDashboardEvent)
    {
        _uiInvoker = new Control();
        _ = _uiInvoker.Handle;

        var initialSettings = SettingsStore.Load();
        _monitor = new BatteryMonitorService(initialSettings, ShowFallbackBalloon);

        _dashboardForm = new MainDashboardForm(_monitor, OpenDiagnostics, OpenSettings);

        _menu = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new WinterMenuColorTable()),
            ForeColor = WinterTheme.TextPrimary,
            BackColor = WinterTheme.BgPanel,
            ShowImageMargin = false
        };

        var openDashboardItem = new ToolStripMenuItem("Открыть Quartz", null, (_, _) => ShowDashboard())
        {
            Font = new Font(SystemFonts.MenuFont ?? SystemFonts.DefaultFont, FontStyle.Bold),
            ForeColor = WinterTheme.TextPrimary
        };

        _statusHeaderItem = new ToolStripMenuItem("Ожидание данных...")
        {
            Enabled = false,
            ForeColor = WinterTheme.TextMuted
        };
        _detailsItem = new ToolStripMenuItem("Подключение: проверка...")
        {
            Enabled = false,
            ForeColor = WinterTheme.TextMuted
        };

        var diagnosticsItem = new ToolStripMenuItem("Окно диагностики", null, (_, _) => OpenDiagnostics())
        {
            ForeColor = WinterTheme.TextPrimary
        };
        var settingsItem = new ToolStripMenuItem("Настройки...", null, (_, _) => OpenSettings())
        {
            ForeColor = WinterTheme.TextPrimary
        };
        var refreshItem = new ToolStripMenuItem("Обновить", null, async (_, _) => await _monitor.RefreshNowAsync("Меню трея"))
        {
            ForeColor = WinterTheme.TextPrimary
        };
        var exitItem = new ToolStripMenuItem("Выход", null, (_, _) => ExitApplication())
        {
            ForeColor = WinterTheme.AccentCoral
        };

        _menu.Items.Add(openDashboardItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_statusHeaderItem);
        _menu.Items.Add(_detailsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(diagnosticsItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(refreshItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) => UpdateTrayVisuals(_monitor.CurrentSnapshot);

        _currentIcon = TrayIconRenderer.CreateBatteryIcon(_monitor.CurrentSnapshot);
        _notifyIcon = new NotifyIcon
        {
            Icon = _currentIcon,
            ContextMenuStrip = _menu,
            Visible = true,
            Text = "Quartz — мониторинг контроллера"
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowDashboard();
            }
        };
        _notifyIcon.DoubleClick += (_, _) => ShowDashboard();
        _notifyIcon.MouseMove += (_, _) => UpdateTooltipText(_monitor.CurrentSnapshot);

        if (showDashboardEvent is not null)
        {
            _showEventWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
                showDashboardEvent,
                (_, _) =>
                {
                    if (!_disposed && !_uiInvoker.IsDisposed)
                    {
                        try
                        {
                            _uiInvoker.BeginInvoke(ShowDashboard);
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }

        _monitor.SnapshotUpdated += OnSnapshotUpdated;
        UpdateTrayVisuals(_monitor.CurrentSnapshot);
        _monitor.Start();

        if (!startMinimized)
        {
            ShowDashboard();
        }
    }

    private void ShowDashboard()
    {
        if (_disposed || _dashboardForm.IsDisposed)
        {
            return;
        }

        _dashboardForm.ShowFromTray();
    }

    private void OnSnapshotUpdated(object? sender, BatteryStatusSnapshot snapshot)
    {
        if (_disposed || _uiInvoker.IsDisposed)
        {
            return;
        }

        try
        {
            _uiInvoker.BeginInvoke(() => UpdateTrayVisuals(snapshot));
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void UpdateTrayVisuals(BatteryStatusSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        var oldIcon = _currentIcon;
        var newIcon = TrayIconRenderer.CreateBatteryIcon(snapshot);
        _currentIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        oldIcon?.Dispose();

        var sinceText = snapshot.FormatTimeSinceChange(DateTimeOffset.Now);

        if (snapshot.IsConnected)
        {
            var pctPart = snapshot.DisplayPercent.HasValue ? $"{snapshot.DisplayPercent.Value}%" : "—";
            _statusHeaderItem.Text = $"{snapshot.ControllerName}: {pctPart} ({snapshot.LevelDescription})";
            _detailsItem.Text = $"{snapshot.ConnectionDescription} • изм. {sinceText}";
        }
        else
        {
            _statusHeaderItem.Text = snapshot.ControllerName;
            _detailsItem.Text = $"{snapshot.ConnectionDescription} • изм. {sinceText}";
        }

        UpdateTooltipText(snapshot);
    }

    private void UpdateTooltipText(BatteryStatusSnapshot snapshot)
    {
        if (_disposed)
        {
            return;
        }

        var sinceText = snapshot.FormatTimeSinceChange(DateTimeOffset.Now);
        string tooltip;

        if (snapshot.IsConnected)
        {
            var pctPart = snapshot.DisplayPercent.HasValue ? $"{snapshot.DisplayPercent.Value}%" : "—";
            tooltip = $"{snapshot.ControllerName}: {pctPart} ({snapshot.LevelDescription})\n{snapshot.ConnectionDescription} • изм. {sinceText}";
        }
        else
        {
            tooltip = $"Quartz: {snapshot.ConnectionDescription}\nизм. {sinceText}";
        }

        if (tooltip.Length > 120)
        {
            tooltip = tooltip[..117] + "...";
        }

        if (!string.Equals(_notifyIcon.Text, tooltip, StringComparison.Ordinal))
        {
            _notifyIcon.Text = tooltip;
        }
    }

    private void ShowFallbackBalloon(string title, string message)
    {
        if (_disposed || _uiInvoker.IsDisposed)
        {
            return;
        }

        try
        {
            _uiInvoker.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    _notifyIcon.ShowBalloonTip(5000, title, message, ToolTipIcon.Info);
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OpenDiagnostics()
    {
        if (_diagnosticsForm is { IsDisposed: false })
        {
            if (_diagnosticsForm.WindowState == FormWindowState.Minimized)
            {
                _diagnosticsForm.WindowState = FormWindowState.Normal;
            }

            _diagnosticsForm.BringToFront();
            _diagnosticsForm.Activate();
            return;
        }

        _diagnosticsForm = new DiagnosticsForm(_monitor);
        _diagnosticsForm.FormClosed += (_, _) => _diagnosticsForm = null;
        _diagnosticsForm.Show();
    }

    private void OpenSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.BringToFront();
            _settingsForm.Activate();
            return;
        }

        using var form = new SettingsForm(_monitor.Settings);
        _settingsForm = form;
        try
        {
            if (form.ShowDialog() == DialogResult.OK)
            {
                var (ok, error) = SettingsStore.Save(form.ResultSettings);
                _monitor.UpdateSettings(form.ResultSettings);

                if (!ok && !string.IsNullOrWhiteSpace(error))
                {
                    MessageBox.Show(
                        error,
                        "Quartz — Настройки",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
        }
        finally
        {
            _settingsForm = null;
        }
    }

    private void ExitApplication()
    {
        if (_exiting || _disposed)
        {
            return;
        }

        _exiting = true;
        _notifyIcon.Visible = false;

        // Завершаем цикл сообщений на следующем тике, чтобы ContextMenuStrip успел корректно закрыться
        // до того, как DisposeResources() освободит _menu.
        if (!_uiInvoker.IsDisposed && _uiInvoker.IsHandleCreated)
        {
            _uiInvoker.BeginInvoke(ExitThread);
        }
        else
        {
            ExitThread();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeResources();
        }

        base.Dispose(disposing);
    }

    private void DisposeResources()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _showEventWaitRegistration?.Unregister(null);
        _monitor.SnapshotUpdated -= OnSnapshotUpdated;

        if (_diagnosticsForm is { IsDisposed: false })
        {
            _diagnosticsForm.Close();
            _diagnosticsForm.Dispose();
            _diagnosticsForm = null;
        }

        if (!_dashboardForm.IsDisposed)
        {
            _dashboardForm.AllowCloseForExit();
            _dashboardForm.Close();
            _dashboardForm.Dispose();
        }

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
        _monitor.Dispose();
        _uiInvoker.Dispose();
    }

    private sealed class WinterMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => WinterTheme.BgPanel;
        public override Color MenuBorder => Color.FromArgb(124, 102, 198);
        public override Color MenuItemBorder => Color.FromArgb(164, 130, 232);
        public override Color MenuItemSelected => Color.FromArgb(80, 52, 142);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(84, 54, 148);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(68, 42, 126);
        public override Color SeparatorDark => Color.FromArgb(88, 66, 146);
        public override Color SeparatorLight => Color.FromArgb(88, 66, 146);
    }
}
