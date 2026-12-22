using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using RemoteDesktops.Controls;
using RemoteDesktops.Models;

namespace RemoteDesktops.Views;

public partial class SessionWindow : Window
{
    private const int WM_ENTERSIZEMOVE = 0x0231;
    private const int WM_EXITSIZEMOVE = 0x0232;

    private readonly MainWindow _ownerMain;
    private readonly ISessionView _sessionView;
    private readonly Action? _onConnectionEstablished;
    private readonly Action _onFullscreenRequested;
    private readonly Action _onCloseRequested;

    private System.Windows.Interop.HwndSource? _hwndSource;
    private bool _trackingMove;
    private bool _isDocking;
    private bool _isFullscreen;
    private WindowStyle _previousWindowStyle;
    private WindowState _previousWindowState;
    private ResizeMode _previousResizeMode;

    public ISessionView SessionView => _sessionView;

    public SessionWindow(MainWindow ownerMain, ISessionView sessionView, Action? onConnectionEstablished = null)
    {
        InitializeComponent();

        _ownerMain = ownerMain;
        _sessionView = sessionView;
        _onConnectionEstablished = onConnectionEstablished;
        _onFullscreenRequested = ToggleFullscreen;
        _onCloseRequested = Close;

        Title = $"{sessionView.Connection.Name} — RemoteDesktops";
        HeaderTitle.Text = sessionView.SessionTitle;
        ProtocolBadge.Background = (System.Windows.Media.Brush)FindResource(
            sessionView.Connection.Protocol == ProtocolType.Rdp ? "RdpBadgeBrush" : "VncBadgeBrush");
        ProtocolBadgeText.Text = sessionView.Connection.ProtocolLabel;

        var element = (UIElement)sessionView;
        element.Visibility = Visibility.Visible;
        SessionHost.Children.Add(element);

        if (_onConnectionEstablished != null)
            _sessionView.ConnectionEstablished += _onConnectionEstablished;
        _sessionView.FullscreenRequested += _onFullscreenRequested;
        _sessionView.CloseRequested += _onCloseRequested;

        SourceInitialized += OnSourceInitialized;
        LocationChanged += OnLocationChanged;
    }

    public void StartInteractiveDrag()
    {
        try
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }
        catch
        {
            // Mouse button may have already been released.
        }
    }

    public void DetachSessionViewForDock()
    {
        _isDocking = true;
        _trackingMove = false;
        _ownerMain.SetDockDropHighlight(false);

        if (_isFullscreen)
            ExitFullscreen();

        UnsubscribeSessionHandlers();
        DetachHwndHook();
        SessionHost.Children.Remove((UIElement)_sessionView);
        Close();
    }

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
            _trackingMove = true;
        }
        else if (msg == WM_EXITSIZEMOVE && _trackingMove)
        {
            _trackingMove = false;
            var cursor = System.Windows.Forms.Cursor.Position;
            _ownerMain.SetDockDropHighlight(false);

            if (!_isDocking && _ownerMain.IsPointInDockZone(cursor.X, cursor.Y))
            {
                int dropX = cursor.X;
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_isDocking)
                        _ownerMain.DockFromWindow(this, dropX);
                });
            }
        }

        return IntPtr.Zero;
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        if (!_trackingMove || _isDocking) return;
        var cursor = System.Windows.Forms.Cursor.Position;
        _ownerMain.UpdateDockDropHighlight(cursor.X, cursor.Y);
    }

    private void DockBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src
            && FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(src) != null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        StartInteractiveDrag();
    }

    private void Dock_Click(object sender, RoutedEventArgs e)
        => _ownerMain.DockFromWindow(this, dropCursorX: null);

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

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

        DockBar.Visibility = Visibility.Collapsed;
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
        DockBar.Visibility = Visibility.Visible;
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
        _trackingMove = false;
        _ownerMain.SetDockDropHighlight(false);
        DetachHwndHook();

        if (_isDocking) return;

        UnsubscribeSessionHandlers();
        try { _sessionView.Disconnect(); } catch { }
        try { _sessionView.Dispose(); } catch { }
        _ownerMain.UnregisterDetachedWindow(this);
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null && element is not T)
        {
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return element as T;
    }
}
