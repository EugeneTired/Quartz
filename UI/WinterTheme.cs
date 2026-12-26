using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Quartz.UI;

public static class WinterTheme
{
    public static readonly Color BgDeep = Color.FromArgb(24, 13, 46);          // #180D2E — ночное небо
    public static readonly Color BgPanel = Color.FromArgb(37, 22, 70);         // #251646 — панели
    public static readonly Color BgInput = Color.FromArgb(49, 31, 90);         // #311F5A — поля и таблицы
    public static readonly Color BgCardGlass = Color.FromArgb(206, 26, 15, 54);// полупрозрачное стекло поверх арта
    public static readonly Color BgChip = Color.FromArgb(190, 56, 36, 104);    // бейджи-капсулы

    public static readonly Color BorderLavender = Color.FromArgb(155, 168, 142, 248);
    public static readonly Color BorderSubtle = Color.FromArgb(95, 138, 114, 214);

    public static readonly Color TextPrimary = Color.FromArgb(246, 244, 255);  // снежно-белый
    public static readonly Color TextMuted = Color.FromArgb(196, 184, 232);    // лавандовый приглушённый

    public static readonly Color AccentFox = Color.FromArgb(255, 158, 36);     // рыжий акцент лисички
    public static readonly Color AccentMagenta = Color.FromArgb(198, 92, 255); // сиренево-маджентовый шарф/шапка
    public static readonly Color AccentTeal = Color.FromArgb(46, 213, 158);    // высокий заряд / зарядка
    public static readonly Color AccentAmber = Color.FromArgb(255, 196, 61);   // средний заряд
    public static readonly Color AccentCoral = Color.FromArgb(245, 96, 112);   // низкий заряд
    public static readonly Color AccentOffline = Color.FromArgb(148, 142, 176);// отключён

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    public static void ApplyDarkTitleBar(Form form)
    {
        if (!form.IsHandleCreated)
        {
            return;
        }

        try
        {
            var dark = 1;
            _ = DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            // COLORREF в формате 0x00BBGGRR: #1A0D35 -> R=0x1A, G=0x0D, B=0x35
            var captionColor = 0x00350D1A;
            _ = DwmSetWindowAttribute(form.Handle, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));

            var textColor = 0x00FFF4F6;
            _ = DwmSetWindowAttribute(form.Handle, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
        }
        catch
        {
            // На более старых сборках Windows 10 просто оставляем системную рамку.
        }
    }

    public static Image? LoadWinterBackground()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("Quartz.Assets.winter-bg.jpg");
            if (stream is null)
            {
                return null;
            }

            using var original = Image.FromStream(stream);
            return new Bitmap(original);
        }
        catch
        {
            return null;
        }
    }

    public static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (diameter <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Button CreateStyledButton(string text, int width, int height = 34, bool accent = false)
    {
        var button = new Button
        {
            Text = text,
            Width = width,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI Semibold", 9.2f),
            ForeColor = TextPrimary,
            BackColor = accent ? Color.FromArgb(124, 62, 198) : Color.FromArgb(60, 38, 108),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };

        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = accent ? Color.FromArgb(204, 134, 255) : Color.FromArgb(126, 102, 196);
        button.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(148, 78, 224) : Color.FromArgb(84, 56, 146);
        button.FlatAppearance.MouseDownBackColor = accent ? Color.FromArgb(104, 50, 170) : Color.FromArgb(48, 30, 88);
        return button;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
