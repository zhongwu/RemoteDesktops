using System.Runtime.InteropServices;

namespace RemoteDesktops.Services;

/// <summary>
/// Reference-counted Win32 clipboard format listener (WM_CLIPBOARDUPDATE) per HWND.
/// Multiple session tabs share the same host window handle, so subscribing directly
/// per view would collide on AddClipboardFormatListener / RemoveClipboardFormatListener.
/// </summary>
public static class ClipboardMonitor
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    private static readonly Dictionary<IntPtr, WindowEntry> Windows = new();

    public static IDisposable? Subscribe(System.Windows.Media.Visual visual, Action onClipboardChanged)
    {
        if (System.Windows.Interop.HwndSource.FromVisual(visual) is not System.Windows.Interop.HwndSource source
            || source.Handle == IntPtr.Zero)
        {
            return null;
        }

        IntPtr hwnd = source.Handle;
        if (!Windows.TryGetValue(hwnd, out var entry))
        {
            entry = new WindowEntry(source);
            Windows[hwnd] = entry;
            AddClipboardFormatListener(hwnd);
            source.AddHook(entry.Hook);
        }

        entry.Subscribers.Add(onClipboardChanged);
        return new Subscription(hwnd, entry, onClipboardChanged);
    }

    private sealed class WindowEntry
    {
        public System.Windows.Interop.HwndSource Source { get; }
        public System.Windows.Interop.HwndSourceHook Hook { get; }
        public List<Action> Subscribers { get; } = new();

        public WindowEntry(System.Windows.Interop.HwndSource source)
        {
            Source = source;
            Hook = WndProc;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_CLIPBOARDUPDATE)
            {
                foreach (var callback in Subscribers.ToArray())
                    callback();
            }

            return IntPtr.Zero;
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly IntPtr _hwnd;
        private readonly WindowEntry _entry;
        private readonly Action _callback;
        private bool _disposed;

        public Subscription(IntPtr hwnd, WindowEntry entry, Action callback)
        {
            _hwnd = hwnd;
            _entry = entry;
            _callback = callback;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _entry.Subscribers.Remove(_callback);
            if (_entry.Subscribers.Count == 0 && Windows.Remove(_hwnd))
            {
                try { _entry.Source.RemoveHook(_entry.Hook); } catch { }
                try { RemoveClipboardFormatListener(_hwnd); } catch { }
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
