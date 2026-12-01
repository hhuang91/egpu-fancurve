using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace EgpuFanCurve;

/// <summary>Draws the three-blade fan icon at runtime (no binary assets).</summary>
internal static class AppIcon
{
    public static readonly Color Accent = Color.FromArgb(0x2F, 0x9B, 0xE8);
    public static readonly Color AccentDark = Color.FromArgb(0x1C, 0x6C, 0xB0);

    public static Icon Create(int size, Color bladeColor)
    {
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float c = size / 2f;
            using var blade = new SolidBrush(bladeColor);
            for (int i = 0; i < 3; i++)
            {
                var state = g.Save();
                g.TranslateTransform(c, c);
                g.RotateTransform(i * 120 + 20);
                g.FillEllipse(blade, -size * 0.15f, -size * 0.50f, size * 0.30f, size * 0.46f);
                g.Restore(state);
            }
            using var hubEdge = new SolidBrush(bladeColor);
            using var hub = new SolidBrush(Color.FromArgb(0x20, 0x20, 0x20));
            g.FillEllipse(hubEdge, c - size * 0.17f, c - size * 0.17f, size * 0.34f, size * 0.34f);
            g.FillEllipse(hub, c - size * 0.11f, c - size * 0.11f, size * 0.22f, size * 0.22f);
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
