using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Quartz.Models;
using Quartz.Services;

namespace Quartz.UI;

public sealed class MainDashboardForm : Form
{
    private readonly BatteryMonitorService _monitor;
    private readonly Action _openDiagnostics;
    private readonly Action _openSettings;
    private readonly Image? _backgroundImage;
    private readonly System.Windows.Forms.Timer _ageTimer;

    private readonly List<DashboardButton> _buttons = new();
    private DashboardButton? _hoveredButton;
    private DashboardButton? _pressedButton;
    private BatteryStatusSnapshot _snapshot;
    private Icon? _ownedWindowIcon;
    private bool _allowExit;
    private bool _isRefreshing;

    private sealed class DashboardButton
    {
        public required string Id { get; init; }
        public required string Label { get; set; }
        public required RectangleF Bounds { get; set; }
        public bool IsAccent { get; init; }
    }

    public MainDashboardForm(
        BatteryMonitorService monitor,
        Action openDiagnostics,
        Action openSettings)
    {
        _monitor = monitor;
        _openDiagnostics = openDiagnostics;
        _openSettings = openSettings;
        _snapshot = monitor.CurrentSnapshot;
        _backgroundImage = WinterTheme.LoadWinterBackground();

        Text = "Quartz — Монитор геймпада";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(928, 522);
        BackColor = WinterTheme.BgDeep;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        InitButtons();

        _ageTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _ageTimer.Tick += (_, _) =>
        {
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                Invalidate();
            }
        };
        _ageTimer.Start();

        _monitor.SnapshotUpdated += OnSnapshotUpdated;

        HandleCreated += (_, _) => WinterTheme.ApplyDarkTitleBar(this);
        MouseMove += OnCanvasMouseMove;
        MouseDown += OnCanvasMouseDown;
        MouseUp += OnCanvasMouseUp;
        MouseLeave += (_, _) =>
        {
            if (_hoveredButton is not null)
            {
                _hoveredButton = null;
                Cursor = Cursors.Default;
                Invalidate();
            }
        };

        UpdateWindowIcon(_snapshot);
    }

    public void AllowCloseForExit() => _allowExit = true;

    public void ShowFromTray()
    {
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
        Invalidate();
    }

    private void InitButtons()
    {
        // Центральная карточка: x=244, width=440 -> кнопки ровно внизу карточки.
        const float y = 414f;
        const float h = 36f;
        const float gap = 8f;

        _buttons.Add(new DashboardButton { Id = "refresh", Label = "Обновить", Bounds = new RectangleF(268, y, 96, h), IsAccent = true });
        _buttons.Add(new DashboardButton { Id = "diag", Label = "Диагностика", Bounds = new RectangleF(268 + 96 + gap, y, 108, h) });
        _buttons.Add(new DashboardButton { Id = "settings", Label = "Настройки", Bounds = new RectangleF(268 + 96 + gap + 108 + gap, y, 92, h) });
        _buttons.Add(new DashboardButton { Id = "tray", Label = "В трей", Bounds = new RectangleF(268 + 96 + gap + 108 + gap + 92 + gap, y, 72, h) });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _monitor.SnapshotUpdated -= OnSnapshotUpdated;
            _ageTimer.Stop();
            _ageTimer.Dispose();
            _backgroundImage?.Dispose();
            _ownedWindowIcon?.Dispose();
            _ownedWindowIcon = null;
        }

        base.Dispose(disposing);
    }

    private void OnSnapshotUpdated(object? sender, BatteryStatusSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                _snapshot = snapshot;
                UpdateWindowIcon(snapshot);
                Invalidate();
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void UpdateWindowIcon(BatteryStatusSnapshot snapshot)
    {
        var newIcon = TrayIconRenderer.CreateBatteryIcon(snapshot);
        Icon = newIcon;
        _ownedWindowIcon?.Dispose();
        _ownedWindowIcon = newIcon;
    }

    private void OnCanvasMouseMove(object? sender, MouseEventArgs e)
    {
        var hit = _buttons.FirstOrDefault(b => b.Bounds.Contains(e.Location));
        if (!ReferenceEquals(hit, _hoveredButton))
        {
            _hoveredButton = hit;
            Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    private void OnCanvasMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        _pressedButton = _buttons.FirstOrDefault(b => b.Bounds.Contains(e.Location));
        if (_pressedButton is not null)
        {
            Invalidate();
        }
    }

    private async void OnCanvasMouseUp(object? sender, MouseEventArgs e)
    {
        var clicked = _pressedButton;
        _pressedButton = null;
        Invalidate();

        if (clicked is null || !clicked.Bounds.Contains(e.Location))
        {
            return;
        }

        switch (clicked.Id)
        {
            case "refresh":
                if (_isRefreshing) return;
                _isRefreshing = true;
                clicked.Label = "...";
                Invalidate();
                try
                {
                    await _monitor.RefreshNowAsync("Кнопка на дашборде");
                }
                finally
                {
                    _isRefreshing = false;
                    clicked.Label = "Обновить";
                    if (!IsDisposed) Invalidate();
                }
                break;

            case "diag":
                _openDiagnostics();
                break;

            case "settings":
                _openSettings();
                break;

            case "tray":
                Hide();
                break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        DrawBackground(g);
        DrawGlassCard(g);
        DrawButtons(g);
    }

    private void DrawBackground(Graphics g)
    {
        var fullRect = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
        if (_backgroundImage is not null)
        {
            g.DrawImage(_backgroundImage, fullRect);
            // Лёгкая мягкая виньетка сверху и снизу, чтобы арт с лисичкой и снеговиком сиял, а центр читался идеально.
            using var vignette = new LinearGradientBrush(
                fullRect,
                Color.FromArgb(65, 16, 8, 34),
                Color.FromArgb(75, 20, 10, 40),
                LinearGradientMode.Vertical);
            g.FillRectangle(vignette, fullRect);
        }
        else
        {
            using var fallbackBg = new LinearGradientBrush(
                fullRect,
                Color.FromArgb(24, 12, 48),
                Color.FromArgb(64, 42, 122),
                LinearGradientMode.Vertical);
            g.FillRectangle(fallbackBg, fullRect);
        }
    }

    private void DrawGlassCard(Graphics g)
    {
        var cardRect = new RectangleF(244, 42, 440, 434);
        var accentColor = GetAccentColor(_snapshot);

        // Мягкая тень под карточкой
        for (var i = 3; i >= 1; i--)
        {
            var shadowRect = RectangleF.Inflate(cardRect, i * 3f, i * 3f);
            shadowRect.Offset(0, i * 2.5f);
            using var shadowPath = WinterTheme.CreateRoundedRect(shadowRect, 26f + i * 2f);
            using var shadowBrush = new SolidBrush(Color.FromArgb(28, 8, 4, 22));
            g.FillPath(shadowBrush, shadowPath);
        }

        // Полупрозрачная стеклянная подложка
        using (var cardPath = WinterTheme.CreateRoundedRect(cardRect, 24f))
        {
            using var glassBrush = new LinearGradientBrush(
                cardRect,
                Color.FromArgb(212, 34, 19, 68),
                Color.FromArgb(224, 22, 12, 46),
                LinearGradientMode.Vertical);
            g.FillPath(glassBrush, cardPath);

            // Лёгкий верхний блик стекла
            var highlightRect = new RectangleF(cardRect.X + 1, cardRect.Y + 1, cardRect.Width - 2, 90);
            using var clipRegion = new Region(cardPath);
            var oldClip = g.Clip;
            g.SetClip(clipRegion, CombineMode.Intersect);
            using var topGloss = new LinearGradientBrush(
                highlightRect,
                Color.FromArgb(34, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                LinearGradientMode.Vertical);
            g.FillRectangle(topGloss, highlightRect);
            g.Clip = oldClip;

            // Градиентная лавандовая рамка
            using var borderBrush = new LinearGradientBrush(
                cardRect,
                Color.FromArgb(185, 198, 166, 255),
                Color.FromArgb(95, 122, 98, 212),
                LinearGradientMode.Vertical);
            using var borderPen = new Pen(borderBrush, 1.5f);
            g.DrawPath(borderPen, cardPath);
        }

        // 1. Шапка карточки: бренд QUARTZ слева и пилюля подключения справа
        using (var brandFont = new Font("Segoe UI Semibold", 10f))
        using (var brandBrush = new SolidBrush(Color.FromArgb(225, 214, 255)))
        {
            g.DrawString("QUARTZ", brandFont, brandBrush, 268, 60);
        }

        // Маленький рыжий лисий огонёк рядом с QUARTZ
        using (var dotBrush = new SolidBrush(WinterTheme.AccentFox))
        {
            g.FillEllipse(dotBrush, 329, 66, 7, 7);
        }

        DrawConnectionPill(g, 660, 56, _snapshot.ConnectionDescription, accentColor);

        // 2. Мини-иллюстрация контроллера с мягким свечением
        DrawControllerIllustration(g, new RectangleF(352, 86, 224, 132), accentColor, _snapshot.IsConnected, _snapshot.IsCharging);

        // 3. Название контроллера
        using (var nameFont = new Font("Segoe UI Semibold", 12.5f))
        using (var nameBrush = new SolidBrush(WinterTheme.TextPrimary))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
        {
            g.DrawString(_snapshot.ControllerName, nameFont, nameBrush, new RectangleF(262, 224, 404, 26), sf);
        }

        // 4. Крупный процент заряда + пилюля оценки
        var pctText = _snapshot.IsConnected
            ? (_snapshot.DisplayPercent.HasValue ? $"{_snapshot.DisplayPercent.Value}%" : "—%")
            : "—";

        using (var pctFont = new Font("Segoe UI", 34f, FontStyle.Bold))
        using (var tierFont = new Font("Segoe UI Semibold", 9.5f))
        {
            var pctSize = g.MeasureString(pctText, pctFont);
            var tierText = _snapshot.LevelDescription;
            var tierSize = g.MeasureString(tierText, tierFont);
            var pillWidth = tierSize.Width + 22f;
            var totalWidth = pctSize.Width + 10f + pillWidth;
            var startX = 464f - totalWidth / 2f;

            using var pctBrush = new SolidBrush(WinterTheme.TextPrimary);
            g.DrawString(pctText, pctFont, pctBrush, startX, 252);

            var tierPill = new RectangleF(startX + pctSize.Width + 8f, 270f, pillWidth, 27f);
            using var pillPath = WinterTheme.CreateRoundedRect(tierPill, 13.5f);
            using var pillBg = new SolidBrush(Color.FromArgb(52, accentColor.R, accentColor.G, accentColor.B));
            using var pillPen = new Pen(Color.FromArgb(190, accentColor.R, accentColor.G, accentColor.B), 1.2f);
            g.FillPath(pillBg, pillPath);
            g.DrawPath(pillPen, pillPath);

            using var tierBrush = new SolidBrush(Color.FromArgb(250, 245, 255));
            using var centerSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(tierText, tierFont, tierBrush, tierPill, centerSf);
        }

        // 5. Плавная полоса заряда
        DrawBatteryProgressBar(g, new RectangleF(274, 318, 380, 16), _snapshot, accentColor);

        // 6. Две аккуратные строки мета-данных
        var profilePart = _snapshot.ActiveProfile is byte p && p > 0 ? $"  •  Профиль {p}" : string.Empty;
        var sourceLine = _snapshot.IsConnected
            ? $"Источник: {_snapshot.PercentSource}{profilePart}"
            : (_snapshot.GameSirDevices.Count > 0 ? "Донгл GameSir активен — включите контроллер" : "Подключите контроллер по донглу, USB или Bluetooth");

        var timeLine = $"Изменение: {_snapshot.FormatTimeSinceChange(DateTimeOffset.Now)}  •  Опрос: {_snapshot.CapturedAt.LocalDateTime:HH:mm:ss}";

        using (var metaFont = new Font("Segoe UI", 9.0f))
        using (var metaBrush = new SolidBrush(WinterTheme.TextMuted))
        using (var subBrush = new SolidBrush(Color.FromArgb(166, 152, 208)))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
        {
            g.DrawString(sourceLine, metaFont, metaBrush, new RectangleF(262, 348, 404, 22), sf);
            g.DrawString(timeLine, metaFont, subBrush, new RectangleF(262, 372, 404, 22), sf);
        }
    }

    private static void DrawConnectionPill(Graphics g, float rightEdge, float top, string text, Color dotColor)
    {
        using var font = new Font("Segoe UI Semibold", 8.8f);
        var textSize = g.MeasureString(text, font);
        var width = textSize.Width + 30f;
        var rect = new RectangleF(rightEdge - width, top, width, 26f);

        using var path = WinterTheme.CreateRoundedRect(rect, 13f);
        using var bg = new SolidBrush(WinterTheme.BgChip);
        using var pen = new Pen(WinterTheme.BorderSubtle, 1f);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);

        using var dotBrush = new SolidBrush(dotColor);
        g.FillEllipse(dotBrush, rect.X + 10f, rect.Y + 9f, 8f, 8f);

        using var textBrush = new SolidBrush(WinterTheme.TextPrimary);
        g.DrawString(text, font, textBrush, rect.X + 22f, rect.Y + 4.5f);
    }

    private static void DrawBatteryProgressBar(Graphics g, RectangleF barRect, BatteryStatusSnapshot snapshot, Color accentColor)
    {
        using var trackPath = WinterTheme.CreateRoundedRect(barRect, 8f);
        using var trackBrush = new SolidBrush(Color.FromArgb(160, 14, 8, 30));
        using var trackPen = new Pen(Color.FromArgb(110, 142, 118, 224), 1f);
        g.FillPath(trackBrush, trackPath);
        g.DrawPath(trackPen, trackPath);

        if (!snapshot.IsConnected)
        {
            return;
        }

        var pct = Math.Clamp(snapshot.DisplayPercent ?? 0, 0, 100);
        if (pct <= 0)
        {
            return;
        }

        var fillWidth = Math.Max(16f, (barRect.Width - 4f) * (pct / 100f));
        var fillRect = new RectangleF(barRect.X + 2f, barRect.Y + 2f, fillWidth, barRect.Height - 4f);

        var startColor = snapshot.IsCharging
            ? WinterTheme.AccentFox
            : Color.FromArgb(
                Math.Max(0, accentColor.R - 35),
                Math.Max(0, accentColor.G - 25),
                Math.Min(255, accentColor.B + 30));

        using var fillPath = WinterTheme.CreateRoundedRect(fillRect, 6f);
        using var fillBrush = new LinearGradientBrush(fillRect, startColor, accentColor, LinearGradientMode.Horizontal);
        g.FillPath(fillBrush, fillPath);

        // Светлый блик по верхней грани полосы
        var sheenRect = new RectangleF(fillRect.X + 2f, fillRect.Y + 1f, Math.Max(4f, fillRect.Width - 4f), fillRect.Height * 0.42f);
        using var sheenPath = WinterTheme.CreateRoundedRect(sheenRect, 3f);
        using var sheenBrush = new SolidBrush(Color.FromArgb(65, 255, 255, 255));
        g.FillPath(sheenBrush, sheenPath);
    }

    private static void DrawControllerIllustration(Graphics g, RectangleF area, Color accentColor, bool isConnected, bool isCharging)
    {
        var cx = area.X + area.Width / 2f;
        var cy = area.Y + area.Height / 2f + 2f;

        // Мягкое свечение (radial glow) позади геймпада
        using (var glowPath = new GraphicsPath())
        {
            glowPath.AddEllipse(cx - 86f, cy - 58f, 172f, 118f);
            using var pgb = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb(isConnected ? 80 : 34, accentColor.R, accentColor.G, accentColor.B),
                SurroundColors = [Color.FromArgb(0, accentColor.R, accentColor.G, accentColor.B)]
            };
            g.FillPath(pgb, glowPath);
        }

        // Дугообразные бамперы LB / RB, повторяющие линию плеч контроллера
        using (var bumperBrush = new SolidBrush(Color.FromArgb(74, 54, 124)))
        using (var bumperPen = new Pen(Color.FromArgb(135, 168, 144, 232), 1.0f))
        {
            using var lbPath = new GraphicsPath();
            lbPath.AddBezier(
                new PointF(cx - 56, cy - 35),
                new PointF(cx - 50, cy - 49),
                new PointF(cx - 32, cy - 50),
                new PointF(cx - 21, cy - 44));
            lbPath.AddLine(new PointF(cx - 21, cy - 44), new PointF(cx - 24, cy - 36));
            lbPath.AddLine(new PointF(cx - 24, cy - 36), new PointF(cx - 56, cy - 35));
            lbPath.CloseFigure();
            g.FillPath(bumperBrush, lbPath);
            g.DrawPath(bumperPen, lbPath);

            using var rbPath = new GraphicsPath();
            rbPath.AddBezier(
                new PointF(cx + 21, cy - 44),
                new PointF(cx + 32, cy - 50),
                new PointF(cx + 50, cy - 49),
                new PointF(cx + 56, cy - 35));
            rbPath.AddLine(new PointF(cx + 56, cy - 35), new PointF(cx + 24, cy - 36));
            rbPath.AddLine(new PointF(cx + 24, cy - 36), new PointF(cx + 21, cy - 44));
            rbPath.CloseFigure();
            g.FillPath(bumperBrush, rbPath);
            g.DrawPath(bumperPen, rbPath);
        }

        // Основной корпус в естественных пропорциях Xbox / GameSir G7 Pro (~1.48:1)
        using var bodyPath = new GraphicsPath();
        bodyPath.StartFigure();
        // Верхняя грань от левого плеча к правому
        bodyPath.AddBezier(
            new PointF(cx - 50, cy - 40),
            new PointF(cx - 20, cy - 44),
            new PointF(cx + 20, cy - 44),
            new PointF(cx + 50, cy - 40));
        // Правое плечо и внешняя линия правой рукоятки
        bodyPath.AddBezier(
            new PointF(cx + 50, cy - 40),
            new PointF(cx + 68, cy - 34),
            new PointF(cx + 78, cy + 4),
            new PointF(cx + 75, cy + 36));
        // Округлый низ правой рукоятки
        bodyPath.AddBezier(
            new PointF(cx + 75, cy + 36),
            new PointF(cx + 73, cy + 54),
            new PointF(cx + 54, cy + 56),
            new PointF(cx + 45, cy + 40));
        // Внутренняя дуга от правой рукоятки к центру
        bodyPath.AddBezier(
            new PointF(cx + 45, cy + 40),
            new PointF(cx + 37, cy + 25),
            new PointF(cx + 22, cy + 20),
            new PointF(cx, cy + 20));
        // Внутренняя дуга от центра к левой рукоятке
        bodyPath.AddBezier(
            new PointF(cx, cy + 20),
            new PointF(cx - 22, cy + 20),
            new PointF(cx - 37, cy + 25),
            new PointF(cx - 45, cy + 40));
        // Округлый низ левой рукоятки
        bodyPath.AddBezier(
            new PointF(cx - 45, cy + 40),
            new PointF(cx - 54, cy + 56),
            new PointF(cx - 73, cy + 54),
            new PointF(cx - 75, cy + 36));
        // Внешняя линия левой рукоятки вверх к плечу
        bodyPath.AddBezier(
            new PointF(cx - 75, cy + 36),
            new PointF(cx - 78, cy + 4),
            new PointF(cx - 68, cy - 34),
            new PointF(cx - 50, cy - 40));
        bodyPath.CloseFigure();

        var bodyRect = bodyPath.GetBounds();
        using (var bodyBrush = new LinearGradientBrush(
            bodyRect,
            isConnected ? Color.FromArgb(66, 48, 114) : Color.FromArgb(52, 44, 78),
            isConnected ? Color.FromArgb(29, 19, 58) : Color.FromArgb(32, 26, 52),
            LinearGradientMode.Vertical))
        {
            g.FillPath(bodyBrush, bodyPath);
        }

        // Тонкий верхний блик корпуса
        using (var clipRegion = new Region(bodyPath))
        {
            var oldClip = g.Clip;
            g.SetClip(clipRegion, CombineMode.Intersect);
            var sheenRect = new RectangleF(bodyRect.X, bodyRect.Y, bodyRect.Width, 30f);
            using var sheenBrush = new LinearGradientBrush(
                sheenRect,
                Color.FromArgb(30, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                LinearGradientMode.Vertical);
            g.FillRectangle(sheenBrush, sheenRect);
            g.Clip = oldClip;
        }

        using (var rimPen = new Pen(Color.FromArgb(isConnected ? 190 : 95, 196, 170, 255), 1.6f))
        {
            g.DrawPath(rimPen, bodyPath);
        }

        // Декоративная светящаяся полоска на верхней грани
        using (var stripPen = new Pen(Color.FromArgb(isConnected ? 180 : 60, accentColor.R, accentColor.G, accentColor.B), 2.1f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        })
        {
            g.DrawLine(stripPen, cx - 18, cy - 37, cx + 18, cy - 37);
        }

        // Левый стик (асимметричная раскладка GameSir G7 Pro / Xbox)
        DrawStick(g, cx - 39, cy - 14, 12.5f, accentColor, isConnected);

        // Правый стик
        DrawStick(g, cx + 21, cy + 9, 12.0f, accentColor, isConnected);

        // Крестовина D-pad
        using (var dpadBrush = new SolidBrush(Color.FromArgb(36, 26, 68)))
        using (var dpadPen = new Pen(Color.FromArgb(130, 158, 138, 224), 1.0f))
        {
            using var hPath = WinterTheme.CreateRoundedRect(new RectangleF(cx - 32, cy + 5.5f, 20, 7), 2.2f);
            using var vPath = WinterTheme.CreateRoundedRect(new RectangleF(cx - 25.5f, cy - 1f, 7, 20), 2.2f);
            g.FillPath(dpadBrush, hPath);
            g.FillPath(dpadBrush, vPath);
            g.DrawPath(dpadPen, hPath);
            g.DrawPath(dpadPen, vPath);
        }

        // Кнопки ABXY (ровный ромб)
        DrawFaceButton(g, cx + 40, cy - 24.5f, Color.FromArgb(255, 206, 72), isConnected);  // Y
        DrawFaceButton(g, cx + 50.5f, cy - 14f, Color.FromArgb(245, 102, 122), isConnected); // B
        DrawFaceButton(g, cx + 40, cy - 3.5f, Color.FromArgb(62, 214, 152), isConnected);    // A
        DrawFaceButton(g, cx + 29.5f, cy - 14f, Color.FromArgb(106, 178, 255), isConnected); // X

        // Центральная кнопка Home / GameSir со светящимся кольцом
        var homeRect = new RectangleF(cx - 8.5f, cy - 26.5f, 17, 17);
        using (var homeBg = new SolidBrush(Color.FromArgb(24, 15, 48)))
        using (var homeRing = new Pen(isConnected ? accentColor : WinterTheme.AccentOffline, 2.0f))
        {
            g.FillEllipse(homeBg, homeRect);
            g.DrawEllipse(homeRing, homeRect);
        }

        if (isCharging)
        {
            PointF[] bolt =
            [
                new(cx + 1.5f, cy - 24.5f),
                new(cx - 4.2f, cy - 17.0f),
                new(cx - 0.3f, cy - 17.0f),
                new(cx - 1.8f, cy - 11.0f),
                new(cx + 4.5f, cy - 18.6f),
                new(cx + 0.5f, cy - 18.6f)
            ];
            using var boltBrush = new SolidBrush(WinterTheme.AccentFox);
            g.FillPolygon(boltBrush, bolt);
        }
        else
        {
            using var coreBrush = new SolidBrush(Color.FromArgb(isConnected ? 228 : 90, accentColor.R, accentColor.G, accentColor.B));
            g.FillEllipse(coreBrush, cx - 3.3f, cy - 21.3f, 6.6f, 6.6f);
        }

        // Мелкие системные кнопки View / Menu / Share
        using (var miniBrush = new SolidBrush(Color.FromArgb(155, 142, 208)))
        {
            g.FillEllipse(miniBrush, cx - 16.5f, cy - 12.5f, 4.4f, 4.4f);
            g.FillEllipse(miniBrush, cx + 12.1f, cy - 12.5f, 4.4f, 4.4f);
            using var sharePath = WinterTheme.CreateRoundedRect(new RectangleF(cx - 3.5f, cy - 5.5f, 7f, 3.6f), 1.8f);
            g.FillPath(miniBrush, sharePath);
        }
    }

    private static void DrawStick(Graphics g, float x, float y, float radius, Color accentColor, bool isConnected)
    {
        var outer = new RectangleF(x - radius, y - radius, radius * 2f, radius * 2f);
        var inner = new RectangleF(x - radius * 0.68f, y - radius * 0.68f, radius * 1.36f, radius * 1.36f);

        using var ringPen = new Pen(Color.FromArgb(isConnected ? 150 : 65, accentColor.R, accentColor.G, accentColor.B), 1.6f);
        using var outerBrush = new SolidBrush(Color.FromArgb(28, 18, 52));
        using var capBrush = new LinearGradientBrush(
            inner,
            Color.FromArgb(74, 58, 126),
            Color.FromArgb(36, 26, 68),
            LinearGradientMode.Vertical);

        g.FillEllipse(outerBrush, outer);
        g.DrawEllipse(ringPen, outer);
        g.FillEllipse(capBrush, inner);
    }

    private static void DrawFaceButton(Graphics g, float x, float y, Color color, bool isConnected)
    {
        var rect = new RectangleF(x - 4.2f, y - 4.2f, 8.4f, 8.4f);
        using var brush = new SolidBrush(Color.FromArgb(isConnected ? 215 : 85, color.R, color.G, color.B));
        g.FillEllipse(brush, rect);
    }

    private void DrawButtons(Graphics g)
    {
        using var font = new Font("Segoe UI Semibold", 9.0f);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        foreach (var btn in _buttons)
        {
            var isHover = ReferenceEquals(btn, _hoveredButton);
            var isPressed = ReferenceEquals(btn, _pressedButton);

            Color fill;
            Color border;
            if (btn.IsAccent)
            {
                fill = isPressed
                    ? Color.FromArgb(225, 114, 52, 184)
                    : (isHover ? Color.FromArgb(235, 156, 78, 232) : Color.FromArgb(215, 130, 62, 206));
                border = isHover ? WinterTheme.AccentFox : Color.FromArgb(215, 208, 152, 255);
            }
            else
            {
                fill = isPressed
                    ? Color.FromArgb(215, 42, 26, 78)
                    : (isHover ? Color.FromArgb(225, 78, 52, 138) : Color.FromArgb(190, 52, 34, 96));
                border = isHover ? Color.FromArgb(220, 198, 168, 255) : WinterTheme.BorderSubtle;
            }

            using var path = WinterTheme.CreateRoundedRect(btn.Bounds, 10f);
            using var bgBrush = new SolidBrush(fill);
            using var borderPen = new Pen(border, 1.2f);
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);

            using var textBrush = new SolidBrush(WinterTheme.TextPrimary);
            g.DrawString(btn.Label, font, textBrush, btn.Bounds, sf);
        }
    }

    private static Color GetAccentColor(BatteryStatusSnapshot snapshot)
    {
        if (!snapshot.IsConnected)
        {
            return WinterTheme.AccentOffline;
        }

        return snapshot.LevelTier switch
        {
            BatteryLevelTier.Charging => WinterTheme.AccentTeal,
            BatteryLevelTier.High => WinterTheme.AccentTeal,
            BatteryLevelTier.Medium => WinterTheme.AccentAmber,
            BatteryLevelTier.Low => WinterTheme.AccentCoral,
            _ => WinterTheme.AccentOffline
        };
    }
}
