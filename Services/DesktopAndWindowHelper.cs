using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SearchFlow.Models;
using SearchFlow.Native;

namespace SearchFlow.Services;

public static class DesktopAndWindowHelper
{
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_SHOWWINDOW = 0x0040;

    /// <summary>
    /// Returns true if the screen point lies directly on the Windows Desktop (WorkerW / Progman / SysListView32 / SHELLDLL_DefView).
    /// </summary>
    public static bool IsPointOnDesktop(int screenX, int screenY)
    {
        var hwnd = ShellInterop.WindowFromPoint(new ShellInterop.POINT { X = screenX, Y = screenY });
        if (hwnd == IntPtr.Zero) return false;

        var sb = new StringBuilder(64);
        ShellInterop.GetClassName(hwnd, sb, sb.Capacity);
        string cls = sb.ToString();
        return cls is "SysListView32" or "SHELLDLL_DefView" or "WorkerW" or "Progman";
    }

    /// <summary>
    /// Creates a .lnk or .url shortcut on the currently active Windows Desktop for the given SearchResultItem.
    /// </summary>
    public static bool CreateDesktopShortcut(SearchResultItem item, out string createdPath)
    {
        createdPath = string.Empty;
        if (string.IsNullOrWhiteSpace(item.TargetPath))
            return false;

        try
        {
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!Directory.Exists(desktopDir))
                return false;

            string safeName = SanitizeFileName(item.Title.Replace("DisplayFlow: ", string.Empty));
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "SearchFlow_Link";

            if (item.Kind == SearchResultKind.WebSearch)
            {
                string urlPath = Path.Combine(desktopDir, $"{safeName}.url");
                File.WriteAllText(urlPath, $"[InternetShortcut]{Environment.NewLine}URL={item.TargetPath}{Environment.NewLine}");
                ShellInterop.SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
                createdPath = urlPath;
                return true;
            }

            string target = item.TargetPath;
            string args = item.Arguments ?? string.Empty;
            string lnkPath = Path.Combine(desktopDir, $"{safeName}.lnk");

            // Avoid overwriting an unrelated shortcut unless same target
            int suffix = 2;
            while (File.Exists(lnkPath) && suffix < 20)
            {
                lnkPath = Path.Combine(desktopDir, $"{safeName} ({suffix}).lnk");
                suffix++;
            }

            // If dragging an existing .lnk shortcut itself, copy it cleanly instead of chaining .lnk -> .lnk
            if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(target) && string.IsNullOrEmpty(args))
            {
                File.Copy(target, lnkPath, overwrite: false);
            }
            else
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                dynamic shell = Activator.CreateInstance(shellType)!;
                try
                {
                    dynamic shortcut = shell.CreateShortcut(lnkPath);
                    shortcut.TargetPath = target;
                    if (!string.IsNullOrEmpty(args))
                        shortcut.Arguments = args;
                    if (File.Exists(target))
                        shortcut.WorkingDirectory = Path.GetDirectoryName(target) ?? desktopDir;
                    shortcut.Save();
                    Marshal.FinalReleaseComObject(shortcut);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(shell);
                }
            }

            ShellInterop.SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
            createdPath = lnkPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Captures all currently visible top-level window handles before launching an app.
    /// </summary>
    public static HashSet<IntPtr> SnapshotVisibleWindows()
    {
        var set = new HashSet<IntPtr>();
        ShellInterop.EnumWindows((hWnd, _) =>
        {
            if (ShellInterop.IsWindowVisible(hWnd))
                set.Add(hWnd);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    /// <summary>
    /// Waits briefly for a newly opened top-level window after launching an app and positions it centered at (dropX, dropY).
    /// </summary>
    public static async Task MoveNewWindowToPointAsync(HashSet<IntPtr> beforeWindows, IntPtr excludeHwnd, int dropX, int dropY)
    {
        for (int attempt = 0; attempt < 22; attempt++)
        {
            await Task.Delay(200).ConfigureAwait(false);

            IntPtr found = IntPtr.Zero;
            ShellInterop.EnumWindows((hWnd, _) =>
            {
                if (hWnd == excludeHwnd || beforeWindows.Contains(hWnd))
                    return true;
                if (!ShellInterop.IsWindowVisible(hWnd))
                    return true;
                if (!ShellInterop.GetWindowRect(hWnd, out var rect) || rect.Width < 160 || rect.Height < 100)
                    return true;

                var sb = new StringBuilder(64);
                ShellInterop.GetClassName(hWnd, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls is "Shell_TrayWnd" or "WorkerW" or "Progman" or "tooltips_class32" or "UAC_InputIndicatorOverlayWnd")
                    return true;

                found = hWnd;
                return false; // stop at first matching new app window
            }, IntPtr.Zero);

            if (found != IntPtr.Zero)
            {
                if (ShellInterop.GetWindowRect(found, out var rect))
                {
                    int w = rect.Width;
                    int h = rect.Height;
                    int targetX = dropX - (w / 2);
                    int targetY = dropY - (h / 2);

                    // Clamp cleanly within the target monitor's working area
                    var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(dropX, dropY));
                    var wa = screen.WorkingArea;
                    targetX = Math.Clamp(targetX, wa.Left, Math.Max(wa.Left, wa.Right - w));
                    targetY = Math.Clamp(targetY, wa.Top, Math.Max(wa.Top, wa.Bottom - h));

                    ShellInterop.SetWindowPos(found, IntPtr.Zero, targetX, targetY, w, h, SWP_NOZORDER | SWP_SHOWWINDOW);
                }
                return;
            }
        }
    }

    /// <summary>
    /// Creates a .lnk or .url shortcut on the Desktop and asks DisplayFlow to place it at the exact drop point.
    /// </summary>
    public static void PlaceDesktopIconAtPoint(string createdPath, int screenX, int screenY)
    {
        try
        {
            string iconName = Path.GetFileNameWithoutExtension(createdPath);
            if (string.IsNullOrWhiteSpace(iconName)) return;

            string? dfExe = DisplayFlowLocator.FindExecutable();

            if (string.IsNullOrWhiteSpace(dfExe) || !File.Exists(dfExe)) return;

            Process.Start(new ProcessStartInfo
            {
                FileName = dfExe,
                Arguments = $"--place-icon=\"{iconName}|{screenX}|{screenY}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }

    public static bool RunAsAdmin(SearchResultItem item)
    {
        if (string.IsNullOrWhiteSpace(item.TargetPath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.TargetPath,
                Arguments = item.Arguments ?? string.Empty,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool MoveToRecycleBin(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                return true;
            }
            if (Directory.Exists(path))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                    path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                return true;
            }
        }
        catch { }
        return false;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
    }
}
