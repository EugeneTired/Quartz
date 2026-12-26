using Quartz.Models;

namespace Quartz.UI;

public sealed class SettingsForm : Form
{
    private readonly NumericUpDown _thresholdInput;
    private readonly CheckBox _soundCheckBox;
    private readonly CheckBox _autoStartCheckBox;

    public AppSettings ResultSettings { get; private set; }

    public SettingsForm(AppSettings currentSettings)
    {
        ResultSettings = currentSettings.Clone();

        Text = "Quartz — Настройки";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = WinterTheme.BgDeep;
        ForeColor = WinterTheme.TextPrimary;
        ClientSize = new Size(420, 255);

        HandleCreated += (_, _) => WinterTheme.ApplyDarkTitleBar(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            BackColor = WinterTheme.BgDeep,
            ColumnCount = 2,
            RowCount = 5
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 74));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var thresholdLabel = new Label
        {
            Text = "Порог уведомления о низком заряде (%):",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = WinterTheme.TextPrimary,
            Margin = new Padding(0, 6, 8, 4)
        };

        _thresholdInput = new NumericUpDown
        {
            Minimum = 5,
            Maximum = 50,
            Increment = 5,
            Value = Math.Clamp(currentSettings.LowBatteryThreshold, 5, 50),
            Anchor = AnchorStyles.Right,
            Width = 78,
            BackColor = WinterTheme.BgInput,
            ForeColor = WinterTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 3, 0, 4)
        };

        var hintLabel = new Label
        {
            Text = "Повторное уведомление придёт только после подзарядки выше 40%.",
            AutoSize = true,
            ForeColor = WinterTheme.TextMuted,
            MaximumSize = new Size(380, 0),
            Margin = new Padding(0, 0, 0, 14)
        };

        _soundCheckBox = new CheckBox
        {
            Text = "Воспроизводить звук в Windows-уведомлениях",
            Checked = currentSettings.SoundEnabled,
            ForeColor = WinterTheme.TextPrimary,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 10)
        };

        _autoStartCheckBox = new CheckBox
        {
            Text = "Запускать Quartz вместе с Windows (сразу в трей)",
            Checked = currentSettings.StartWithWindows,
            ForeColor = WinterTheme.TextPrimary,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 10)
        };

        var buttonsPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = WinterTheme.BgDeep,
            Margin = new Padding(0, 14, 0, 0)
        };

        var cancelButton = WinterTheme.CreateStyledButton("Отмена", 96, 34, accent: false);
        cancelButton.DialogResult = DialogResult.Cancel;

        var saveButton = WinterTheme.CreateStyledButton("Сохранить", 112, 34, accent: true);
        saveButton.Click += OnSaveClick;

        buttonsPanel.Controls.Add(cancelButton);
        buttonsPanel.Controls.Add(saveButton);

        root.Controls.Add(thresholdLabel, 0, 0);
        root.Controls.Add(_thresholdInput, 1, 0);
        root.Controls.Add(hintLabel, 0, 1);
        root.SetColumnSpan(hintLabel, 2);
        root.Controls.Add(_soundCheckBox, 0, 2);
        root.SetColumnSpan(_soundCheckBox, 2);
        root.Controls.Add(_autoStartCheckBox, 0, 3);
        root.SetColumnSpan(_autoStartCheckBox, 2);
        root.Controls.Add(buttonsPanel, 0, 4);
        root.SetColumnSpan(buttonsPanel, 2);

        Controls.Add(root);
        AcceptButton = saveButton;
        CancelButton = cancelButton;
    }

    private void OnSaveClick(object? sender, EventArgs e)
    {
        ResultSettings = new AppSettings
        {
            LowBatteryThreshold = (int)_thresholdInput.Value,
            SoundEnabled = _soundCheckBox.Checked,
            StartWithWindows = _autoStartCheckBox.Checked
        };

        DialogResult = DialogResult.OK;
        Close();
    }
}
