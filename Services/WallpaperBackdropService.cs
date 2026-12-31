using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SearchFlow.Native;
using Color = System.Windows.Media.Color;
using Rect = System.Windows.Rect;

namespace SearchFlow.Services;

public class MonitorWallpaperEntry
{
    public NativeRect Bounds { get; init; }
    public string WallpaperPath { get; init; } = string.Empty;
    public BitmapSource? RenderedMonitorBitmap { get; init; }
}

public class WallpaperBackdropService
{
    private readonly List<MonitorWallpaperEntry> _monitors = [];
    public bool IncludeDesktopIcons { get; set; } = true;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect lpRect);

    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    public int LoadedMonitorCount => _monitors.Count(m => m.RenderedMonitorBitmap != null);

    /// <summary>
    /// Captures the exact live screen pixels currently visible inside the given screen rectangle
    /// (including open games like F1 25, browsers, Discord, etc.) before SearchFlow is brought forward.
    /// </summary>
    public BitmapSource? CaptureLiveScreenRegion(Rect screenRectPx, double expandPx)
    {
        try
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            int x = Math.Max(vs.Left, (int)Math.Floor(screenRectPx.X - expandPx));
            int y = Math.Max(vs.Top, (int)Math.Floor(screenRectPx.Y - expandPx));
            int right = Math.Min(vs.Right, (int)Math.Ceiling(screenRectPx.Right + expandPx));
            int bottom = Math.Min(vs.Bottom, (int)Math.Ceiling(screenRectPx.Bottom + expandPx));
            int w = right - x;
            int h = bottom - y;
            if (w < 16 || h < 16) return null;

            using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h), System.Drawing.CopyPixelOperation.SourceCopy);
            }

            IntPtr hBmp = bmp.GetHbitmap();
            try
            {
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                ShellInterop.DeleteObject(hBmp);
            }
        }
        catch
        {
            return null;
        }
    }

    public void Reload()
    {
        _monitors.Clear();

        if (IncludeDesktopIcons && TryCaptureDesktopShellBitmap())
            return;

        LoadWallpapersFromCom();
    }

    private bool TryCaptureDesktopShellBitmap()
    {
        try
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero || !GetWindowRect(progman, out NativeRect fullRect))
                return false;

            if (fullRect.Width <= 0 || fullRect.Height <= 0)
                return false;

            using var fullBmp = new System.Drawing.Bitmap(fullRect.Width, fullRect.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(fullBmp))
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    bool ok = PrintWindow(progman, hdc, PW_RENDERFULLCONTENT);
                    if (!ok) return false;
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            // Convert each monitor slice to a frozen half-res BitmapSource for fast GPU blur
            bool anyLoaded = false;
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                var b = screen.Bounds;
                int srcX = b.Left - fullRect.Left;
                int srcY = b.Top - fullRect.Top;
                if (srcX < 0 || srcY < 0 || srcX + b.Width > fullBmp.Width || srcY + b.Height > fullBmp.Height)
                    continue;

                int rw = Math.Max(320, b.Width / 2);
                int rh = Math.Max(180, b.Height / 2);
                using var slice = new System.Drawing.Bitmap(rw, rh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var sg = System.Drawing.Graphics.FromImage(slice))
                {
                    sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    sg.DrawImage(fullBmp,
                        new System.Drawing.Rectangle(0, 0, rw, rh),
                        new System.Drawing.Rectangle(srcX, srcY, b.Width, b.Height),
                        System.Drawing.GraphicsUnit.Pixel);
                }

                // Quick sanity check: verify image isn't completely transparent/black from Progman
                var centerPx = slice.GetPixel(rw / 2, rh / 2);
                if (centerPx.A == 0) continue;

                IntPtr hBmp = slice.GetHbitmap();
                try
                {
                    var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                        hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();

                    _monitors.Add(new MonitorWallpaperEntry
                    {
                        Bounds = new NativeRect { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Bottom },
                        WallpaperPath = "DesktopShell",
                        RenderedMonitorBitmap = src
                    });
                    anyLoaded = true;
                }
                finally
                {
                    ShellInterop.DeleteObject(hBmp);
                }
            }

            return anyLoaded;
        }
        catch
        {
            _monitors.Clear();
            return false;
        }
    }

    private void LoadWallpapersFromCom()
    {

        try
        {
            var com = (IDesktopWallpaper)new DesktopWallpaperClass();
            try
            {
                var position = DesktopWallpaperPosition.Fill;
                try { position = com.GetPosition(); } catch { }

                uint bgColorRef = 0x00181818;
                try { bgColorRef = com.GetBackgroundColor(); } catch { }
                var bgColor = Color.FromRgb(
                    (byte)(bgColorRef & 0xFF),
                    (byte)((bgColorRef >> 8) & 0xFF),
                    (byte)((bgColorRef >> 16) & 0xFF));

                uint count = com.GetMonitorDevicePathCount();
                for (uint i = 0; i < count; i++)
                {
                    try
                    {
                        string id = com.GetMonitorDevicePathAt(i);
                        if (string.IsNullOrWhiteSpace(id)) continue;

                        NativeRect rect;
                        try { rect = com.GetMonitorRECT(id); } catch { continue; }
                        if (rect.Width <= 0 || rect.Height <= 0) continue;

                        string wpPath = string.Empty;
                        try { wpPath = com.GetWallpaper(id); } catch { }
                        if (string.IsNullOrWhiteSpace(wpPath) || !File.Exists(wpPath))
                            wpPath = GetFallbackWallpaperPath();

                        BitmapSource? rendered = null;
                        if (!string.IsNullOrWhiteSpace(wpPath) && File.Exists(wpPath))
                        {
                            rendered = RenderWallpaperToMonitor(wpPath, rect.Width, rect.Height, position, bgColor);
                        }

                        _monitors.Add(new MonitorWallpaperEntry
                        {
                            Bounds = rect,
                            WallpaperPath = wpPath,
                            RenderedMonitorBitmap = rendered
                        });
                    }
                    catch
                    {
                        // Skip individual monitor error
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(com);
            }
        }
        catch
        {
            // Fallback: primary screen with registry/transcoded wallpaper
            var wp = GetFallbackWallpaperPath();
            var primary = System.Windows.Forms.Screen.PrimaryScreen;
            if (!string.IsNullOrWhiteSpace(wp) && File.Exists(wp) && primary != null)
            {
                var r = primary.Bounds;
                var rendered = RenderWallpaperToMonitor(wp, r.Width, r.Height, DesktopWallpaperPosition.Fill, Color.FromRgb(20, 20, 26));
                _monitors.Add(new MonitorWallpaperEntry
                {
                    Bounds = new NativeRect { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom },
                    WallpaperPath = wp,
                    RenderedMonitorBitmap = rendered
                });
            }
        }
    }

    public bool TryGetViewboxForScreenRect(
        Rect screenRectPx,
        double expandPx,
        double refractionZoom,
        out BitmapSource? image,
        out Rect viewbox)
    {
        image = null;
        viewbox = new Rect(0, 0, 1, 1);

        if (_monitors.Count == 0)
            return false;

        double cx = screenRectPx.X + screenRectPx.Width / 2.0;
        double cy = screenRectPx.Y + screenRectPx.Height / 2.0;

        var entry = _monitors.FirstOrDefault(m =>
            cx >= m.Bounds.Left && cx <= m.Bounds.Right &&
            cy >= m.Bounds.Top && cy <= m.Bounds.Bottom)
            ?? _monitors.FirstOrDefault(m => m.RenderedMonitorBitmap != null);

        if (entry?.RenderedMonitorBitmap == null)
            return false;

        double mw = entry.Bounds.Width;
        double mh = entry.Bounds.Height;

        double x = screenRectPx.X - entry.Bounds.Left - expandPx;
        double y = screenRectPx.Y - entry.Bounds.Top - expandPx;
        double w = screenRectPx.Width + expandPx * 2.0;
        double h = screenRectPx.Height + expandPx * 2.0;

        // Optional optical lens zoom (shrinks sampled region slightly around center so edges bend outward like real glass!)
        if (Math.Abs(refractionZoom - 1.0) > 0.001)
        {
            double midX = x + w / 2.0;
            double midY = y + h / 2.0;
            w *= refractionZoom;
            h *= refractionZoom;
            x = midX - w / 2.0;
            y = midY - h / 2.0;
        }

        double nx = Math.Clamp(x / mw, 0.0, 1.0);
        double ny = Math.Clamp(y / mh, 0.0, 1.0);
        double nw = Math.Clamp(w / mw, 0.001, 1.0 - nx);
        double nh = Math.Clamp(h / mh, 0.001, 1.0 - ny);

        image = entry.RenderedMonitorBitmap;
        viewbox = new Rect(nx, ny, nw, nh);
        return true;
    }

    private static string GetFallbackWallpaperPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: false);
            var regPath = key?.GetValue("WallPaper") as string;
            if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath))
                return regPath;
        }
        catch { }

        var transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : string.Empty;
    }

    private static BitmapSource? RenderWallpaperToMonitor(
        string filePath,
        int targetW,
        int targetH,
        DesktopWallpaperPosition pos,
        Color bgColor)
    {
        try
        {
            // Render at half resolution for ultra-fast GPU blur and minimal RAM — visually identical once blurred!
            int renderW = Math.Max(320, targetW / 2);
            int renderH = Math.Max(180, targetH / 2);

            var src = new BitmapImage();
            src.BeginInit();
            src.CacheOption = BitmapCacheOption.OnLoad;
            src.DecodePixelWidth = Math.Min(1920, targetW);
            src.UriSource = new Uri(Path.GetFullPath(filePath), UriKind.Absolute);
            src.EndInit();
            src.Freeze();

            double sw = src.PixelWidth;
            double sh = src.PixelHeight;
            if (sw <= 0 || sh <= 0) return null;

            Rect drawRect;
            switch (pos)
            {
                case DesktopWallpaperPosition.Stretch:
                    drawRect = new Rect(0, 0, renderW, renderH);
                    break;
                case DesktopWallpaperPosition.Fit:
                {
                    double scale = Math.Min(renderW / sw, renderH / sh);
                    double dw = sw * scale;
                    double dh = sh * scale;
                    drawRect = new Rect((renderW - dw) / 2.0, (renderH - dh) / 2.0, dw, dh);
                    break;
                }
                case DesktopWallpaperPosition.Center:
                    drawRect = new Rect((renderW - sw / 2.0) / 2.0, (renderH - sh / 2.0) / 2.0, sw / 2.0, sh / 2.0);
                    break;
                default: // Fill / Span / Tile
                {
                    double scale = Math.Max(renderW / sw, renderH / sh);
                    double dw = sw * scale;
                    double dh = sh * scale;
                    drawRect = new Rect((renderW - dw) / 2.0, (renderH - dh) / 2.0, dw, dh);
                    break;
                }
            }

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(bgColor), null, new Rect(0, 0, renderW, renderH));
                dc.DrawImage(src, drawRect);
            }

            var rtb = new RenderTargetBitmap(renderW, renderH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }
        catch
        {
            return null;
        }
    }
}
