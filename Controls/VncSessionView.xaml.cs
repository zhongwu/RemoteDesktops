using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteDesktops.Models;
using RemoteDesktops.Services;

namespace RemoteDesktops.Controls;

public partial class VncSessionView : System.Windows.Controls.UserControl, ISessionView
{
    private readonly VncClient _client = new();
    private readonly Dictionary<Key, uint> _downKeys = new();
    private WriteableBitmap? _bitmap;
    private IDisposable? _clipboardSubscription;
    private string? _lastSyncedClipboardText;
    private string? _lastPassword;
    private byte _buttonMask;
    private bool _disposed;
    private int _connectAttempt; // results from superseded attempts (Reconnect, Disconnect) are ignored

    public ConnectionItem Connection { get; }
    public string SessionTitle => $"{Connection.Name} ({Connection.Endpoint})";
    public bool IsConnected => _client.IsConnected;

    public event Action<string>? StatusChanged;
    public event Action? ConnectionEstablished;
    public event Action? FullscreenRequested;
    public event Action? CloseRequested;

    public VncSessionView(ConnectionItem connection)
    {
        InitializeComponent();
        Connection = connection;
        TitleText.Text = SessionTitle;

        _client.Connected += OnVncConnected;
        _client.FramebufferUpdated += OnFramebufferUpdated;
        _client.CopyRectReceived += OnCopyRectReceived;
        _client.ServerClipboardReceived += OnServerClipboardReceived;
        _client.Disconnected += OnVncDisconnected;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
        GotKeyboardFocus += OnGotKeyboardFocus;
    }

    public async void Connect(string? password)
    {
        if (_disposed) return;
        int attempt = ++_connectAttempt;
        _lastPassword = password;
        HideOverlay();
        SetStatus($"Connecting to {Connection.Endpoint}...");

        try
        {
            await _client.ConnectAsync(Connection.Host, Connection.Port > 0 ? Connection.Port : 5900, password);
        }
        catch (OperationCanceledException)
        {
            // closed by the user while connecting
        }
        catch (Exception ex)
        {
            // A newer attempt tears down this one, which surfaces here as an error; don't report it.
            if (_disposed || attempt != _connectAttempt) return;
            ShowOverlay("VNC Connection Failed", ex.Message);
        }
    }

    public void Disconnect()
    {
        _connectAttempt++;
        ReleaseAllKeys();
        _buttonMask = 0;
        _client.Disconnect();
        SetStatus("Disconnected");
    }

    public void SendCtrlAltDel()
    {
        _client.SendKeyEvent(true, 0xFFE3);  // Control_L
        _client.SendKeyEvent(true, 0xFFE9);  // Alt_L
        _client.SendKeyEvent(true, 0xFFFF);  // Delete
        _client.SendKeyEvent(false, 0xFFFF);
        _client.SendKeyEvent(false, 0xFFE9);
        _client.SendKeyEvent(false, 0xFFE3);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        IsVisibleChanged -= OnIsVisibleChanged;
        GotKeyboardFocus -= OnGotKeyboardFocus;

        _clipboardSubscription?.Dispose();
        _clipboardSubscription = null;

        _client.Connected -= OnVncConnected;
        _client.FramebufferUpdated -= OnFramebufferUpdated;
        _client.CopyRectReceived -= OnCopyRectReceived;
        _client.ServerClipboardReceived -= OnServerClipboardReceived;
        _client.Disconnected -= OnVncDisconnected;
        _client.Dispose();
    }

    // ---------------------------------------------------------------- client events (background threads)

    private void OnVncConnected(int width, int height, string desktopName)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            HideOverlay();
            _bitmap = new WriteableBitmap(Math.Max(1, width), Math.Max(1, height), 96, 96, PixelFormats.Bgr32, null);
            ScreenImage.Source = _bitmap;
            SetStatus($"Connected — {desktopName} ({width}×{height})");
            Focus();
            SyncLocalClipboardToServer();
            ConnectionEstablished?.Invoke();
        });
    }

    private void OnFramebufferUpdated(int x, int y, int w, int h, byte[] pixels)
    {
        if (w <= 0 || h <= 0 || pixels.Length < w * h * 4) return;

        Dispatcher.InvokeAsync(() =>
        {
            if (_disposed || _bitmap == null) return;
            if (x + w > _bitmap.PixelWidth || y + h > _bitmap.PixelHeight) return;

            _bitmap.WritePixels(new Int32Rect(x, y, w, h), pixels, w * 4, 0);
        });
    }

    private void OnCopyRectReceived(int srcX, int srcY, int dstX, int dstY, int w, int h)
    {
        if (w <= 0 || h <= 0) return;

        Dispatcher.InvokeAsync(() =>
        {
            if (_disposed || _bitmap == null) return;
            if (srcX + w > _bitmap.PixelWidth || srcY + h > _bitmap.PixelHeight) return;
            if (dstX + w > _bitmap.PixelWidth || dstY + h > _bitmap.PixelHeight) return;

            int stride = w * 4;
            byte[] buffer = new byte[stride * h];
            _bitmap.CopyPixels(new Int32Rect(srcX, srcY, w, h), buffer, stride, 0);
            _bitmap.WritePixels(new Int32Rect(dstX, dstY, w, h), buffer, stride, 0);
        });
    }

    private void OnVncDisconnected(string reason)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _downKeys.Clear();
            _buttonMask = 0;
            ShowOverlay("VNC Disconnected", reason);
        });
    }

    private void OnServerClipboardReceived(string text)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_disposed || !Connection.RedirectClipboard || !_client.IsConnected) return;

            string normalized = NormalizeLineEndings(text);
            _lastSyncedClipboardText = normalized;
            string windowsText = normalized.Replace("\n", "\r\n");

            try
            {
                System.Windows.Clipboard.SetText(windowsText);
            }
            catch
            {
                // Clipboard may be temporarily locked by another process.
            }
        });
    }

    // ---------------------------------------------------------------- clipboard

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Connection.RedirectClipboard && _clipboardSubscription == null)
            _clipboardSubscription = ClipboardMonitor.Subscribe(this, OnLocalClipboardChanged);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _clipboardSubscription?.Dispose();
        _clipboardSubscription = null;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            SyncLocalClipboardToServer();
    }

    private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => SyncLocalClipboardToServer();

    private void OnLocalClipboardChanged() => SyncLocalClipboardToServer();

    private void SyncLocalClipboardToServer()
    {
        if (_disposed || !Connection.RedirectClipboard || !_client.IsConnected || !IsVisible) return;

        try
        {
            if (!System.Windows.Clipboard.ContainsText()) return;

            string localText = System.Windows.Clipboard.GetText();
            if (string.IsNullOrEmpty(localText)) return;

            string normalized = NormalizeLineEndings(localText);
            if (string.Equals(normalized, _lastSyncedClipboardText, StringComparison.Ordinal)) return;

            _lastSyncedClipboardText = normalized;
            _client.SendClipboardText(normalized);
        }
        catch
        {
            // Clipboard may be temporarily locked by another process.
        }
    }

    private static string NormalizeLineEndings(string text)
        => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // ---------------------------------------------------------------- UI helpers

    private void ShowOverlay(string title, string message)
    {
        OverlayTitle.Text = title;
        OverlayMessage.Text = message;
        OverlayPanel.Visibility = Visibility.Visible;
        SetStatus($"{title}: {message}");
    }

    private void HideOverlay() => OverlayPanel.Visibility = Visibility.Collapsed;

    private void SetStatus(string status)
    {
        StatusText.Text = status;
        StatusChanged?.Invoke(status);
    }

    // ---------------------------------------------------------------- mouse

    private (int x, int y) GetPointerCoords(System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(ScreenImage);
        return ((int)Math.Round(pos.X), (int)Math.Round(pos.Y));
    }

    private void Screen_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_client.IsConnected) return;
        var (x, y) = GetPointerCoords(e);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void Screen_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (!_client.IsConnected) return;

        UpdateButtonMask(e.ChangedButton, true);
        ScreenImage.CaptureMouse(); // keep receiving events if the pointer leaves while a button is held
        var (x, y) = GetPointerCoords(e);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void Screen_MouseUp(object sender, MouseButtonEventArgs e)
    {
        UpdateButtonMask(e.ChangedButton, false);
        if (_buttonMask == 0)
            ScreenImage.ReleaseMouseCapture();

        if (!_client.IsConnected) return;
        var (x, y) = GetPointerCoords(e);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void Screen_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_client.IsConnected) return;
        var (x, y) = GetPointerCoords(e);
        byte wheelBit = e.Delta > 0 ? (byte)8 : (byte)16;
        _client.SendPointerEvent((byte)(_buttonMask | wheelBit), x, y);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void UpdateButtonMask(MouseButton button, bool down)
    {
        byte bit = button switch
        {
            MouseButton.Left => 1,
            MouseButton.Middle => 2,
            MouseButton.Right => 4,
            _ => 0
        };
        if (down) _buttonMask |= bit;
        else _buttonMask &= (byte)~bit;
    }

    // ---------------------------------------------------------------- keyboard

    private void Session_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Only forward keys while the session surface itself has focus (not the toolbar buttons).
        if (!_client.IsConnected || !ReferenceEquals(Keyboard.FocusedElement, this)) return;

        Key key = ResolveKey(e);

        if (key == Key.F11)
        {
            // F11 always toggles local fullscreen instead of being sent to the remote machine.
            e.Handled = true;
            if (!e.IsRepeat) FullscreenRequested?.Invoke();
            return;
        }

        uint keysym = MapSpecialKey(key);
        if (keysym == 0) keysym = MapCharacterKey(key);
        if (keysym == 0) return;

        _downKeys[key] = keysym;
        _client.SendKeyEvent(true, keysym);
        e.Handled = true;
    }

    private void Session_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        Key key = ResolveKey(e);

        if (key == Key.F11)
        {
            e.Handled = true;
            return;
        }

        // Always release with the exact keysym that was pressed, even if modifiers changed meanwhile.
        if (_downKeys.Remove(key, out uint keysym))
        {
            _client.SendKeyEvent(false, keysym);
            e.Handled = true;
        }
    }

    private void Session_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Avoid keys getting "stuck" on the remote machine when focus moves away while a key is down.
        if (ReferenceEquals(e.OldFocus, this))
            ReleaseAllKeys();
    }

    private void ReleaseAllKeys()
    {
        foreach (uint keysym in _downKeys.Values)
            _client.SendKeyEvent(false, keysym);
        _downKeys.Clear();
    }

    private static Key ResolveKey(System.Windows.Input.KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key
    };

    /// <summary>Keys that don't produce text (X11 keysyms).</summary>
    private static uint MapSpecialKey(Key key)
    {
        switch (key)
        {
            case Key.Back: return 0xFF08;
            case Key.Tab: return 0xFF09;
            case Key.Return: return 0xFF0D;
            case Key.Escape: return 0xFF1B;
            case Key.Insert: return 0xFF63;
            case Key.Delete: return 0xFFFF;
            case Key.Home: return 0xFF50;
            case Key.End: return 0xFF57;
            case Key.PageUp: return 0xFF55;
            case Key.PageDown: return 0xFF56;
            case Key.Left: return 0xFF51;
            case Key.Up: return 0xFF52;
            case Key.Right: return 0xFF53;
            case Key.Down: return 0xFF54;
            case Key.LeftShift: return 0xFFE1;
            case Key.RightShift: return 0xFFE2;
            case Key.LeftCtrl: return 0xFFE3;
            case Key.RightCtrl: return 0xFFE4;
            case Key.CapsLock: return 0xFFE5;
            case Key.LeftAlt: return 0xFFE9;
            case Key.RightAlt: return 0xFFEA;
            case Key.LWin: return 0xFFEB;
            case Key.RWin: return 0xFFEC;
            case Key.Apps: return 0xFF67;
            case Key.NumLock: return 0xFF7F;
            case Key.Scroll: return 0xFF14;
            case Key.Pause: return 0xFF13;
            case Key.PrintScreen: return 0xFF61;
            case Key.Multiply: return 0xFFAA;
            case Key.Add: return 0xFFAB;
            case Key.Subtract: return 0xFFAD;
            case Key.Decimal: return 0xFFAE;
            case Key.Divide: return 0xFFAF;
        }

        if (key >= Key.F1 && key <= Key.F12)
            return (uint)(0xFFBE + (key - Key.F1));
        if (key >= Key.NumPad0 && key <= Key.NumPad9)
            return (uint)(0xFFB0 + (key - Key.NumPad0));

        return 0;
    }

    /// <summary>
    /// Translates a key to the character it types on the user's current keyboard layout, so letters,
    /// digits, punctuation and symbols all work (and Ctrl+C etc. send a plain 'c' with Ctrl held).
    /// </summary>
    private static uint MapCharacterKey(Key key)
    {
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return 0;

        byte[] state = new byte[256];
        if (!NativeMethods.GetKeyboardState(state)) return 0;

        bool altGr = (state[0xA5] & 0x80) != 0 && (state[0xA2] & 0x80) != 0;
        if (!altGr)
        {
            // Without AltGr, Ctrl/Alt would turn letters into control codes; look up the plain character.
            state[0x11] = state[0xA2] = state[0xA3] = 0; // Ctrl
            state[0x12] = state[0xA4] = state[0xA5] = 0; // Alt
        }

        uint scan = NativeMethods.MapVirtualKey(vk, 0);
        var buffer = new StringBuilder(8);
        int length = NativeMethods.ToUnicode(vk, scan, state, buffer, buffer.Capacity, 4); // 4 = don't alter key state
        if (length < 1) return 0; // dead key or no character

        char c = buffer[0];
        if (char.IsControl(c) || char.IsSurrogate(c)) return 0;

        return c < 0x100 ? c : 0x01000000u | c; // Latin-1 keysyms equal their code point; others use the Unicode range
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool GetKeyboardState(byte[] lpKeyState);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ToUnicode(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
            [Out, MarshalAs(UnmanagedType.LPWStr, SizeConst = 8)] StringBuilder pwszBuff, int cchBuff, uint wFlags);
    }

    // ---------------------------------------------------------------- toolbar

    private void CtrlAltDel_Click(object sender, RoutedEventArgs e) => SendCtrlAltDel();
    private void Reconnect_Click(object sender, RoutedEventArgs e) => Connect(_lastPassword);
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        Disconnect();
        CloseRequested?.Invoke();
    }
}
