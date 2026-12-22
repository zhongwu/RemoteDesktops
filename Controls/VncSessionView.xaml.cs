using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RemoteDesktops.Models;
using RemoteDesktops.Services;

namespace RemoteDesktops.Controls;

public partial class VncSessionView : System.Windows.Controls.UserControl, ISessionView
{
    // Auto-hide bar: shown after the mouse rests at the top edge, hidden shortly after it leaves.
    private const double BarHotZoneHeight = 6;
    private const double BarHoverMargin = 12;
    private static readonly TimeSpan BarShowDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan BarHideDelay = TimeSpan.FromMilliseconds(700);

    private readonly VncClient _client = new();
    private readonly Dictionary<Key, uint> _downKeys = new();
    private readonly DispatcherTimer _barTimer;
    private WriteableBitmap? _bitmap;
    private IDisposable? _clipboardSubscription;
    private SshTunnel? _tunnel;
    private CancellationTokenSource? _tunnelCts;
    private string? _lastSyncedClipboardText;
    private string? _lastPassword;
    private byte _buttonMask;
    private bool _barPinned = true;
    private DateTime? _barHotSince;
    private DateTime? _barLeftAt;
    private bool _scaleToFit = true;
    private bool _viewOnly;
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
        TitleText.Text = Connection.Name;
        TitleText.ToolTip = SessionTitle;
        SetBarPinned(true);

        _barTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _barTimer.Tick += (_, _) => UpdateFloatingBar();

        _client.Connected += OnVncConnected;
        _client.FramebufferUpdated += OnFramebufferUpdated;
        _client.CopyRectReceived += OnCopyRectReceived;
        _client.ServerClipboardReceived += OnServerClipboardReceived;
        _client.Disconnected += OnVncDisconnected;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
        GotKeyboardFocus += OnGotKeyboardFocus;
        SessionArea.SizeChanged += OnSessionAreaSizeChanged;
    }

    public async void Connect(string? password)
    {
        if (_disposed) return;
        int attempt = ++_connectAttempt;
        _lastPassword = password;
        HideOverlay();
        CloseTunnel();

        string targetHost = Connection.Host;
        int targetPort = Connection.Port > 0 ? Connection.Port : 5900;

        try
        {
            if (Connection.UseSshTunnel)
            {
                SetStatus($"Opening SSH tunnel via {Connection.SshHost}:{Connection.SshPort}...");
                var cts = new CancellationTokenSource();
                _tunnelCts = cts;

                SshTunnel tunnel = await SshTunnel.StartAsync(Connection, targetHost, targetPort, cts.Token);
                if (_disposed || attempt != _connectAttempt)
                {
                    tunnel.Dispose();
                    return;
                }

                _tunnel = tunnel;
                targetHost = "127.0.0.1";
                targetPort = tunnel.LocalPort;
            }

            SetStatus($"Connecting to {Connection.Endpoint}...");
            await _client.ConnectAsync(targetHost, targetPort, password, Connection.Username);
        }
        catch (OperationCanceledException)
        {
            // closed by the user while connecting
        }
        catch (Exception ex)
        {
            // A newer attempt tears down this one, which surfaces here as an error; don't report it.
            if (_disposed || attempt != _connectAttempt) return;
            CloseTunnel();
            ShowOverlay("VNC Connection Failed", ex.Message);
        }
    }

    public void Disconnect()
    {
        _connectAttempt++;
        CloseTunnel();
        ReleaseAllKeys();
        _buttonMask = 0;
        _client.Disconnect();
        SetStatus("Disconnected");
    }

    private void CloseTunnel()
    {
        try { _tunnelCts?.Cancel(); } catch { }
        try { _tunnelCts?.Dispose(); } catch { }
        _tunnelCts = null;

        try { _tunnel?.Dispose(); } catch { }
        _tunnel = null;
    }

    public void SendCtrlAltDel()
    {
        if (_viewOnly) return;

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

        _barTimer.Stop();
        CloseFloatingBar();

        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        IsVisibleChanged -= OnIsVisibleChanged;
        GotKeyboardFocus -= OnGotKeyboardFocus;
        SessionArea.SizeChanged -= OnSessionAreaSizeChanged;

        _clipboardSubscription?.Dispose();
        _clipboardSubscription = null;
        CloseTunnel();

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
        // Do not close the SSH tunnel here: reparenting a live VncSessionView between MainWindow
        // and SessionWindow fires Unloaded without ending the session. Disconnect/Dispose clean it up.
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            SyncLocalClipboardToServer();
        else
            CloseFloatingBar();
    }

    private void OnSessionAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (FloatingBar.IsOpen)
            PositionFloatingBar();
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
        if (_viewOnly || !_client.IsConnected) return;
        var (x, y) = GetPointerCoords(e);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void Screen_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (_viewOnly || !_client.IsConnected) return;

        UpdateButtonMask(e.ChangedButton, true);
        ScreenImage.CaptureMouse(); // keep receiving events if the pointer leaves while a button is held
        var (x, y) = GetPointerCoords(e);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void Screen_MouseUp(object sender, MouseButtonEventArgs e)
    {
        UpdateButtonMask(e.ChangedButton, false);
        if (_buttonMask == 0 && ScreenImage.IsMouseCaptured)
            ScreenImage.ReleaseMouseCapture();

        if (_viewOnly || !_client.IsConnected) return;
        var (x, y) = GetPointerCoords(e);
        _client.SendPointerEvent(_buttonMask, x, y);
    }

    private void Screen_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewOnly || !_client.IsConnected) return;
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

        if (_viewOnly) return;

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

    // ---------------------------------------------------------------- toolbar & floating bar

    private void PinBar_Click(object sender, RoutedEventArgs e) => SetBarPinned(!_barPinned);

    private void SetBarPinned(bool pinned)
    {
        _barPinned = pinned;
        PinButton.Content = pinned ? "\uE840" : "\uE718";
        PinButton.ToolTip = pinned
            ? "Auto-hide the bar (move the mouse to the top edge to show it)"
            : "Keep the bar visible";

        if (pinned)
        {
            _barTimer?.Stop();
            CloseFloatingBar();
            FloatingBarBorder.Child = null;
            DockedBar.Child = BarContent;
            DockedBar.Visibility = Visibility.Visible;
        }
        else
        {
            DockedBar.Child = null;
            DockedBar.Visibility = Visibility.Collapsed;
            FloatingBarBorder.Child = BarContent;
            _barHotSince = null;
            ShowFloatingBar();
            _barTimer.Start();
        }
    }

    private void ShowFloatingBar()
    {
        if (FloatingBar.IsOpen) return;

        PositionFloatingBar();
        FloatingBar.IsOpen = true;
        _barLeftAt = null;
    }

    private void PositionFloatingBar()
    {
        FloatingBarBorder.MaxWidth = Math.Max(0, SessionArea.ActualWidth);
        FloatingBarBorder.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = Math.Min(FloatingBarBorder.DesiredSize.Width, SessionArea.ActualWidth);
        FloatingBar.HorizontalOffset = Math.Max(0, (SessionArea.ActualWidth - width) / 2);
        FloatingBar.VerticalOffset = 0;
    }

    private void CloseFloatingBar()
    {
        FloatingBar.IsOpen = false;
        _barLeftAt = null;
    }

    private void UpdateFloatingBar()
    {
        if (_disposed || _barPinned) return;

        var window = Window.GetWindow(this);
        if (!IsVisible || window == null || !window.IsActive || window.WindowState == WindowState.Minimized)
        {
            CloseFloatingBar();
            _barHotSince = null;
            return;
        }

        var cursor = System.Windows.Forms.Cursor.Position;
        var screenPoint = new System.Windows.Point(cursor.X, cursor.Y);

        System.Windows.Point p;
        try { p = SessionArea.PointFromScreen(screenPoint); }
        catch (InvalidOperationException) { return; }

        bool inHotZone = p.X >= 0 && p.X <= SessionArea.ActualWidth && p.Y >= -1 && p.Y <= BarHotZoneHeight;

        if (FloatingBar.IsOpen)
        {
            bool overBar = false;
            try
            {
                var q = FloatingBarBorder.PointFromScreen(screenPoint);
                overBar = q.X >= -BarHoverMargin && q.X <= FloatingBarBorder.ActualWidth + BarHoverMargin
                       && q.Y >= -BarHoverMargin && q.Y <= FloatingBarBorder.ActualHeight + BarHoverMargin;
            }
            catch (InvalidOperationException) { }

            if (overBar || inHotZone)
            {
                _barLeftAt = null;
                return;
            }

            _barLeftAt ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _barLeftAt >= BarHideDelay)
                CloseFloatingBar();
            return;
        }

        if (!inHotZone)
        {
            _barHotSince = null;
            return;
        }

        _barHotSince ??= DateTime.UtcNow;
        if (DateTime.UtcNow - _barHotSince >= BarShowDelay)
        {
            _barHotSince = null;
            ShowFloatingBar();
        }
    }

    private void ToggleScale_Click(object sender, RoutedEventArgs e)
    {
        _scaleToFit = !_scaleToFit;
        ScreenScrollViewer.HorizontalScrollBarVisibility = _scaleToFit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ScreenScrollViewer.VerticalScrollBarVisibility = _scaleToFit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ScreenViewbox.Stretch = _scaleToFit ? Stretch.Uniform : Stretch.None;
        ScaleButton.Content = _scaleToFit ? "Fit" : "1:1";
        ScaleButton.ToolTip = _scaleToFit
            ? "Scaling: Fit to window (click for 1:1 actual size)"
            : "Scaling: 1:1 actual size (click to fit window)";
    }

    private void ToggleViewOnly_Click(object sender, RoutedEventArgs e)
    {
        _viewOnly = !_viewOnly;
        if (_viewOnly)
        {
            ReleaseAllKeys();
            _buttonMask = 0;
            if (ScreenImage.IsMouseCaptured)
                ScreenImage.ReleaseMouseCapture();
        }

        ViewOnlyButton.BorderBrush = _viewOnly
            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
            : (System.Windows.Media.Brush)FindResource("BorderBrushDark");
        ViewOnlyButton.Background = _viewOnly
            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2D, 0x32, 0x3E));
        ViewOnlyButton.ToolTip = _viewOnly
            ? "View-Only is ON (click to re-enable mouse and keyboard input)"
            : "Disable mouse and keyboard input (read-only view)";
        CtrlAltDelButton.IsEnabled = !_viewOnly;
    }

    private void CtrlAltDel_Click(object sender, RoutedEventArgs e) => SendCtrlAltDel();
    private void Reconnect_Click(object sender, RoutedEventArgs e) => Connect(_lastPassword);
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        Disconnect();
        CloseRequested?.Invoke();
    }
}
