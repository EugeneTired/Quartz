using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Quartz.Models;

namespace Quartz.UI;

public static class TrayIconRenderer
{
    private const int IconSize = 32;

    public static Icon CreateBatteryIcon(BatteryStatusSnapshot snapshot)
    {
        using var bitmap = new Bitmap(IconSize, IconSize);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var bodyRect = new Rectangle(2, 7, 24, 18);
            var tipRect = new Rectangle(26, 12, 4, 8);

            var borderColor = snapshot.IsConnected
                ? Color.FromArgb(245, 244, 240, 255)
                : Color.FromArgb(200, 152, 146, 178);
            var bgColor = snapshot.IsConnected
                ? Color.FromArgb(228, 30, 18, 60)
                : Color.FromArgb(185, 58, 52, 76);
            var fillColor = GetFillColor(snapshot);

            using (var bgBrush = new SolidBrush(bgColor))
            using (var bodyPath = CreateRoundedRect(bodyRect, 3))
            {
                g.FillPath(bgBrush, bodyPath);
            }

            if (snapshot.IsConnected)
            {
                var pct = snapshot.DisplayPercent ?? (snapshot.IsCharging ? 60 : 50);
                pct = Math.Clamp(pct, 0, 100);
                var maxFillWidth = bodyRect.Width - 6;
                var fillWidth = Math.Max(pct > 0 ? 2 : 0, (int)Math.Round(maxFillWidth * (pct / 100.0)));

                if (fillWidth > 0)
                {
                    var fillRect = new Rectangle(bodyRect.X + 3, bodyRect.Y + 3, fillWidth, bodyRect.Height - 6);
                    using var fillBrush = new SolidBrush(fillColor);
                    g.FillRectangle(fillBrush, fillRect);
                }
            }
            else
            {
                using var slashPen = new Pen(Color.FromArgb(220, 172, 166, 198), 2.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLine(slashPen, bodyRect.Left + 4, bodyRect.Bottom - 4, bodyRect.Right - 4, bodyRect.Top + 4);
            }

            using (var borderPen = new Pen(borderColor, 2.0f))
            using (var bodyPath = CreateRoundedRect(bodyRect, 3))
            {
                g.DrawPath(borderPen, bodyPath);
            }

            using (var tipBrush = new SolidBrush(borderColor))
            {
                g.FillRectangle(tipBrush, tipRect);
            }

            if (snapshot.IsCharging)
            {
                DrawLightningBolt(g);
            }
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static Color GetFillColor(BatteryStatusSnapshot snapshot)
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

    private static void DrawLightningBolt(Graphics g)
    {
        PointF[] bolt =
        [
            new(16.5f, 3.0f),
            new(9.5f, 16.5f),
            new(14.5f, 16.5f),
            new(12.0f, 29.0f),
            new(21.5f, 14.0f),
            new(16.2f, 14.0f)
        ];

        using var outlinePen = new Pen(Color.FromArgb(245, 22, 12, 46), 2.4f)
        {
            LineJoin = LineJoin.Round
        };
        using var boltBrush = new SolidBrush(WinterTheme.AccentFox);

        g.DrawPolygon(outlinePen, bolt);
        g.FillPolygon(boltBrush, bolt);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
