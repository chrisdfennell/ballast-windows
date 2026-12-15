// Ballast for Windows — GPL-3.0.

using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Ballast.Windows;

/// <summary>Colours that follow Windows' light or dark app setting.</summary>
internal sealed class Theme
{
    public bool Dark { get; }
    public Color Background { get; }
    public Color Surface { get; }
    public Color Hover { get; }
    public Color Text { get; }
    public Color SubtleText { get; }
    public Color Border { get; }
    public Color Accent { get; }

    public static readonly Color Healthy = Color.FromArgb(0x2e, 0xa0, 0x43);
    public static readonly Color Degraded = Color.FromArgb(0xe0, 0x9b, 0x12);
    public static readonly Color Down = Color.FromArgb(0xd8, 0x3b, 0x2f);
    public static readonly Color Unknown = Color.FromArgb(0x8a, 0x8a, 0x8a);
    public static readonly Color Update = Color.FromArgb(0x2f, 0x6f, 0xd6);

    private Theme(bool dark)
    {
        Dark = dark;
        Background = dark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.FromArgb(0xf9, 0xf9, 0xf9);
        Surface = dark ? Color.FromArgb(0x2b, 0x2b, 0x2b) : Color.White;
        Hover = dark ? Color.FromArgb(0x38, 0x38, 0x38) : Color.FromArgb(0xec, 0xec, 0xec);
        Text = dark ? Color.FromArgb(0xf2, 0xf2, 0xf2) : Color.FromArgb(0x1b, 0x1b, 0x1b);
        SubtleText = dark ? Color.FromArgb(0xa8, 0xa8, 0xa8) : Color.FromArgb(0x60, 0x60, 0x60);
        Border = dark ? Color.FromArgb(0x45, 0x45, 0x45) : Color.FromArgb(0xd6, 0xd6, 0xd6);
        Accent = dark ? Color.FromArgb(0x6c, 0xa6, 0xff) : Color.FromArgb(0x1f, 0x5f, 0xc6);
    }

    public static Theme Current() => new(AppsUseDarkMode());

    private static bool AppsUseDarkMode()
    {
        // BALLAST_THEME=light or dark overrules Windows, so both looks can be checked and screenshot on one PC.
        if (Environment.GetEnvironmentVariable("BALLAST_THEME") is { Length: > 0 } wanted)
            return wanted.Equals("dark", StringComparison.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool TaskbarIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is not int v || v == 0;
        }
        catch
        {
            return true;
        }
    }

    public static Color For(ServiceStatus status) => status switch
    {
        ServiceStatus.Healthy => Healthy,
        ServiceStatus.Degraded => Degraded,
        ServiceStatus.Down => Down,
        _ => Unknown,
    };

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Draws the tray icon at runtime so it can carry the overall status.</summary>
internal static class TrayIconRenderer
{
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>The Ballast mark (a ring over a weight) in the taskbar's colour, with a status dot.</summary>
    public static Icon Render(ServiceStatus? status, int problems, bool busy, int size)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var ink = Theme.TaskbarIsDark() ? Color.White : Color.FromArgb(0x1b, 0x1b, 0x1b);
            if (status is null) ink = Color.FromArgb(160, ink);
            var s = size / 16f;
            using var pen = new Pen(ink, 1.6f * s);
            g.DrawEllipse(pen, 5f * s, 1.3f * s, 6f * s, 5.4f * s);
            using var brush = new SolidBrush(ink);
            g.FillRectangle(brush, 7.3f * s, 6.4f * s, 1.4f * s, 1.6f * s);
            g.FillEllipse(brush, 4.2f * s, 7.6f * s, 7.6f * s, 7.4f * s);

            if (status is ServiceStatus.Degraded or ServiceStatus.Down || busy)
            {
                var dot = busy && status is not (ServiceStatus.Degraded or ServiceStatus.Down) ? Theme.Unknown : Theme.For(status!.Value);
                var r = new RectangleF(size - 7.5f * s, size - 7.5f * s, 7.5f * s, 7.5f * s);
                using var outline = new SolidBrush(Theme.TaskbarIsDark() ? Color.Black : Color.White);
                g.FillEllipse(outline, RectangleF.Inflate(r, 0.8f * s, 0.8f * s));
                using var dotBrush = new SolidBrush(dot);
                g.FillEllipse(dotBrush, r);
            }
        }
        var handle = bmp.GetHicon();
        using var temp = Icon.FromHandle(handle);
        var icon = (Icon)temp.Clone();
        DestroyIcon(handle);
        return icon;
    }

    public static Icon AppIcon()
    {
        using var stream = typeof(TrayIconRenderer).Assembly.GetManifestResourceStream("Ballast.Windows.ballast.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream);
    }
}
