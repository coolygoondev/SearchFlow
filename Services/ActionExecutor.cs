using System.Diagnostics;
using System.IO;
using SearchFlow.Models;
using SearchFlow.Native;
using Clipboard = System.Windows.Clipboard;

namespace SearchFlow.Services;

public static class ActionExecutor
{
    public static bool Execute(SearchResultItem item, ConfigService configService, bool revealInExplorer = false)
    {
        if (string.IsNullOrWhiteSpace(item.TargetPath))
            return false;

        try
        {
            if (item.Kind == SearchResultKind.Calculator)
            {
                Clipboard.SetText(item.TargetPath);
                return true;
            }

            if (item.Kind == SearchResultKind.WebSearch)
            {
                Process.Start(new ProcessStartInfo { FileName = item.TargetPath, UseShellExecute = true });
                return true;
            }

            if (revealInExplorer && item.Kind is SearchResultKind.File or SearchResultKind.Folder or SearchResultKind.App)
            {
                var arg = File.Exists(item.TargetPath)
                    ? $"/select,\"{item.TargetPath}\""
                    : $"\"{item.TargetPath}\"";
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = arg, UseShellExecute = true });
                return true;
            }

            if (item.Kind == SearchResultKind.Command)
            {
                configService.RecordLaunch(item.TargetPath);
                switch (item.TargetPath)
                {
                    case "cmd:lock":
                        ShellInterop.LockWorkStation();
                        return true;
                    case "cmd:emptybin":
                        ShellInterop.SHEmptyRecycleBin(IntPtr.Zero, null, ShellInterop.SHERB_NOCONFIRMATION);
                        return true;
                    case "cmd:restart":
                        Process.Start(new ProcessStartInfo { FileName = "shutdown.exe", Arguments = "/r /t 0", CreateNoWindow = true, UseShellExecute = false });
                        return true;
                    case "cmd:shutdown":
                        Process.Start(new ProcessStartInfo { FileName = "shutdown.exe", Arguments = "/s /t 0", CreateNoWindow = true, UseShellExecute = false });
                        return true;
                    default:
                        Process.Start(new ProcessStartInfo { FileName = item.TargetPath, UseShellExecute = true });
                        return true;
                }
            }

            configService.RecordLaunch(item.Kind == SearchResultKind.DisplayProfile ? item.Id : item.TargetPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = item.TargetPath,
                Arguments = item.Arguments ?? string.Empty,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
