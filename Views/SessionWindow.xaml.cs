using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using RemoteDesktops.Controls;

namespace RemoteDesktops.Views;

public partial class SessionWindow : Window
{
    private const int WM_MOVING = 0x0216;
    private const int WM_ENTERSIZEMOVE = 0x0231;
    private const int WM_EXITSIZEMOVE = 0x0232;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int WM_LBUTTONUP = 0x0202;
    private const int SC_MOVE_CAPTION = 0xF012;
    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;
    private const int SM_SWAPBUTTON = 23;

    private readonly MainWindow _ownerMain;
    private readonly ISessionView _sessionView;
    private readonly Action? _onConnectionEstablished;
    private readonly Action _onFullscreenRequested;
    private readonly Action _onCloseRequested;

    private System.Windows.Interop.HwndSource? _hwndSource;
    private bool _inSizeMove;
    private bool _isMoving;
    private bool _dockHoverActive;
    private bool _pendingDock;
    private bool _isDocking;
    private bool _isClosed;
    private bool _isFullscreen;
    private WindowStyle _previousWindowStyle;
    private WindowState _previousWindowState;
    private ResizeMode _previousResizeMode;

    public ISessionView SessionView => _sessionView;
    public bool IsClosedOrDocking => _isClosed || _isDocking || _pendingDock;

    public SessionWindow(MainWindow ownerMain, ISessionView sessionView, Action? onConnectionEstablished = null)
    {
        InitializeComponent();

        _ownerMain = ownerMain;
        _sessionView = sessionView;
        _onConnectionEstablished = onConnectionEstablished;
        _onFullscreenRequested = ToggleFullscreen;
        _onCloseRequested = Close;

        Title = $"{sessionView.Connection.Name} — RemoteDesktops";

        var element = (UIElement)sessionView;
        element.Visibility = Visibility.Visible;
        SessionHost.Children.Add(element);

        if (_onConnectionEstablished != null)
            _sessionView.ConnectionEstablished += _onConnectionEstablished;
        _sessionView.FullscreenRequested += _onFullscreenRequested;
        _sessionView.CloseRequested += _onCloseRequested;

        SourceInitialized += OnSourceInitialized;
    }

    public void BeginTearOffDrag()
    {
        if (IsClosedOrDocking || !IsPrimaryMouseButtonPhysicallyDown())
            return;

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var cursor = System.Windows.Forms.Cursor.Position;
        Left = cursor.X / dpi.DpiScaleX - 180;
        Top = cursor.Y / dpi.DpiScaleY - 16;

        Activate();
        BeginInteractiveMove();
    }

    private void BeginInteractiveMove()
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || IsClosedOrDocking)
            return;

        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(hwnd, WM_SYSCOMMAND, (IntPtr)SC_MOVE_CAPTION, IntPtr.Zero);

        if (!IsClosedOrDocking && hwnd != IntPtr.Zero)
            NativeMethods.SendMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, IntPtr.Zero);
    }

    private static bool IsPrimaryMouseButtonPhysicallyDown()
    {
        int primaryVk = NativeMethods.GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON;
        return (NativeMethods.GetAsyncKeyState(primaryVk) & 0x8000) != 0;
    }

    public void DetachSessionViewForDock()
    {
        _isDocking = true;
        _pendingDock = false;
        _inSizeMove = false;
        _isMoving = false;
        ClearDockHover();

        if (_isFullscreen)
            ExitFullscreen();

        UnsubscribeSessionHandlers();
        DetachHwndHook();
        SessionHost.Children.Remove((UIElement)_sessionView);
    }

    public void CloseAfterDock() => Close();

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwndSource = System.Windows.Interop.HwndSource.FromVisual(this) as System.Windows.Interop.HwndSource;
        _hwndSource?.AddHook(WndProc);
    }

    private void DetachHwndHook()
    {
        if (_hwndSource != null)
        {
            try { _hwndSource.RemoveHook(WndProc); } catch { }
            _hwndSource = null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_ENTERSIZEMOVE)
        {
            _inSizeMove = true;
            _isMoving = false;
        }
        else if (msg == WM_MOVING && _inSizeMove && !IsClosedOrDocking)
        {
            _isMoving = true;
            var cursor = System.Windows.Forms.Cursor.Position;
            UpdateDockHover(cursor.X, cursor.Y);
        }
        else if (msg == WM_EXITSIZEMOVE && _inSizeMove)
        {
            bool wasMoving = _isMoving;
            _inSizeMove = false;
            _isMoving = false;
            ClearDockHover();

            if (wasMoving && !IsClosedOrDocking)
            {
                var cursor = System.Windows.Forms.Cursor.Position;
                if (_ownerMain.IsPointInDockZone(cursor.X, cursor.Y))
                {
                    _pendingDock = true;
                    int dropX = cursor.X;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!_isDocking && !_isClosed)
                            _ownerMain.DockFromWindow(this, dropX);
                    });
                }
            }
        }

        return IntPtr.Zero;
    }

    private void UpdateDockHover(int screenX, int screenY)
    {
        if (_ownerMain.IsPointInDockZone(screenX, screenY))
        {
            _dockHoverActive = true;
            _ownerMain.UpdateDockDropHighlight(screenX, screenY);
        }
        else
        {
            ClearDockHover();
        }
    }

    private void ClearDockHover()
    {
        if (!_dockHoverActive) return;
        _dockHoverActive = false;
        _ownerMain.SetDockDropHighlight(false);
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
            ExitFullscreen();
        else
            EnterFullscreen();
    }

    private void EnterFullscreen()
    {
        if (_isFullscreen) return;
        _isFullscreen = true;

        _previousWindowStyle = WindowStyle;
        _previousWindowState = WindowState;
        _previousResizeMode = ResizeMode;

        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        _isFullscreen = false;

        WindowStyle = _previousWindowStyle;
        ResizeMode = _previousResizeMode;
        WindowState = WindowState.Normal;
        WindowState = _previousWindowState;
    }

    private void SessionWindow_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleFullscreen();
        }
    }

    private void UnsubscribeSessionHandlers()
    {
        if (_onConnectionEstablished != null)
            _sessionView.ConnectionEstablished -= _onConnectionEstablished;
        _sessionView.FullscreenRequested -= _onFullscreenRequested;
        _sessionView.CloseRequested -= _onCloseRequested;
    }

    private void SessionWindow_Closing(object? sender, CancelEventArgs e)
    {
        _isClosed = true;
        _inSizeMove = false;
        _isMoving = false;
        ClearDockHover();
        DetachHwndHook();

        if (_isDocking) return;

        UnsubscribeSessionHandlers();
        try { _sessionView.Disconnect(); } catch { }
        try { _sessionView.Dispose(); } catch { }
        _ownerMain.UnregisterDetachedWindow(this);
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}
