using System.Windows.Interop;
using SearchFlow.Native;

namespace SearchFlow.Services;

public class HotkeyService : IDisposable
{
    private const int HotkeyId = 0x5200;
    private const uint MOD_NOREPEAT = 0x4000;

    private HwndSource? _hwndSource;
    private bool _ownsHwnd;
    private bool _registered;
    private bool _disposed;

    public bool IsRegistered => _registered;
    public int LastWin32Error { get; private set; }

    public event Action? Triggered;

    public void AttachToWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        Unregister();
        DetachHwnd();

        _hwndSource = HwndSource.FromHwnd(hwnd);
        if (_hwndSource != null)
        {
            _ownsHwnd = false;
            _hwndSource.AddHook(WndProc);
        }
    }

    public void Initialize()
    {
        if (_hwndSource != null) return;
        // Use a real top-level hidden window (NOT HWND_MESSAGE = -3) so Alt+Space works 100% reliably
        var parameters = new HwndSourceParameters("SearchFlowHotkeyWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _ownsHwnd = true;
        _hwndSource.AddHook(WndProc);
    }

    public bool Register(uint modifiers, uint virtualKey)
    {
        Initialize();
        Unregister();

        if (virtualKey == 0 || _hwndSource == null)
            return false;

        // Prefer MOD_NOREPEAT so holding Alt+Space doesn't flicker/re-trigger
        _registered = ShellInterop.RegisterHotKey(_hwndSource.Handle, HotkeyId, modifiers | MOD_NOREPEAT, virtualKey);
        if (!_registered)
        {
            _registered = ShellInterop.RegisterHotKey(_hwndSource.Handle, HotkeyId, modifiers, virtualKey);
        }
        LastWin32Error = _registered ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return _registered;
    }

    public void Unregister()
    {
        if (_hwndSource != null && _registered)
        {
            ShellInterop.UnregisterHotKey(_hwndSource.Handle, HotkeyId);
            _registered = false;
        }
    }

    private void DetachHwnd()
    {
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            if (_ownsHwnd)
                _hwndSource.Dispose();
            _hwndSource = null;
            _ownsHwnd = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == ShellInterop.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Triggered?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
        DetachHwnd();
    }
}
