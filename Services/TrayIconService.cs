using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SearchFlow.Native;

namespace SearchFlow.Services;

public class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Icon _icon;
    private bool _disposed;

    public event Action? ToggleRequested;
    public event Action? SettingsRequested;
    public event Action? ReindexRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _icon = CreateTrayIcon();
        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            RenderMode = ToolStripRenderMode.Professional,
            Renderer = new DarkMenuRenderer()
        };

        var toggleItem = new ToolStripMenuItem("Suche öffnen / fokussieren")
        {
            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };
        toggleItem.Click += (_, _) => ToggleRequested?.Invoke();
        _menu.Items.Add(toggleItem);

        var reindexItem = new ToolStripMenuItem("Index neu aufbauen");
        reindexItem.Click += (_, _) => ReindexRequested?.Invoke();
        _menu.Items.Add(reindexItem);

        var settingsItem = new ToolStripMenuItem("Einstellungen…");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke();
        _menu.Items.Add(settingsItem);

        _menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Beenden");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "SearchFlow",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleRequested?.Invoke();
        };
    }

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // Pure black rounded badge matching app.ico
            using (var path = CreateRoundedRect(1, 1, 30, 30, 7))
            using (var bg = new SolidBrush(Color.Black))
            using (var border = new Pen(Color.FromArgb(255, 50, 50, 58), 1.2f))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            // Red handle + white lens circle
            using (var redPen = new Pen(Color.FromArgb(255, 239, 68, 68), 3.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var whitePen = new Pen(Color.White, 2.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(redPen, 18.2f, 18.2f, 23.8f, 23.8f);
                g.DrawEllipse(whitePen, 7.6f, 7.6f, 11.8f, 11.8f);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            ShellInterop.DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        float d = r * 2;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void ShowNotification(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = message;
            _notifyIcon.BalloonTipIcon = icon;
            _notifyIcon.ShowBalloonTip(4000);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }

    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Color.FromArgb(244, 244, 245);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkTable : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(22, 22, 26);
        private static readonly Color Hover = Color.FromArgb(46, 46, 56);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Color.FromArgb(56, 56, 66);
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
    }
}
