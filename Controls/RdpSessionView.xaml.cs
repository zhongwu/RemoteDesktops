using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using RemoteDesktops.Models;
using RemoteDesktops.Services;

namespace RemoteDesktops.Controls;

/// <summary>
/// Carries in-memory credentials and any active SSH tunnel across an RDP window transfer
/// so tear-off / re-dock reconnects seamlessly without re-prompting or dropping the tunnel.
/// </summary>
public sealed record RdpHandoffState(string? Password, string? GatewayPassword, SshTunnel? ActiveTunnel);

public partial class RdpSessionView : System.Windows.Controls.UserControl, ISessionView
{
    // RDP supports desktop sizes between 200 and 8192 pixels per side.
    private const int MinDesktopSize = 200;
    private const int MaxDesktopSize = 8192;

    // Auto-hide bar: shown after the mouse rests at the top edge, hidden shortly after it leaves.
    private const double BarHotZoneHeight = 6;
    private const double BarHoverMargin = 12;
    private static readonly TimeSpan BarShowDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan BarHideDelay = TimeSpan.FromMilliseconds(700);

    // The display-control channel isn't ready the instant the session connects, so resolution/scale
    // updates are retried for a few seconds.
    private const int MaxResizeRetries = 20;
    private static readonly TimeSpan ReconnectCloseTimeout = TimeSpan.FromSeconds(10);

    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _resizeTimer;
    private readonly DispatcherTimer _reconnectTimer;
    private readonly DispatcherTimer _barTimer;
    private int _resizeRetries;
    private string? _reconnectPassword;
    private DateTime _reconnectStartedUtc;
    private bool _barPinned = true;
    private DateTime? _barHotSince;
    private DateTime? _barLeftAt;
    private int _appliedWidth;
    private int _appliedHeight;
    private uint _appliedScale = 100; // the session starts at 100% until told otherwise

    private RdpAxHost? _rdp;
    private string? _lastPassword;
    private string? _gatewayPassword;
    private SshTunnel? _tunnel;
    private SshTunnel? _adoptedTunnel;
    private CancellationTokenSource? _tunnelCts;
    private int _connectAttempt;
    private bool _connectPending;
    private bool _attemptActive;
    private bool _sawActivity;
    private DateTime _attemptStartedUtc;
    private bool _disposed;

    public ConnectionItem Connection { get; }
    public string SessionTitle => $"{Connection.Name} ({Connection.Endpoint})";
    public bool IsConnected { get; private set; }

    public event Action<string>? StatusChanged;
    public event Action? ConnectionEstablished;
    public event Action? FullscreenRequested;
    public event Action? CloseRequested;

    public RdpSessionView(ConnectionItem connection)
    {
        InitializeComponent();
        Connection = connection;
        TitleText.Text = Connection.Name;
        TitleText.ToolTip = SessionTitle;
        SetBarPinned(true);

        _barTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _barTimer.Tick += (_, _) => UpdateFloatingBar();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _pollTimer.Tick += PollConnectionState;

        // Window resizes are debounced so dragging a window edge doesn't flood the server.
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            ApplyDesktopResize();
        };

        _reconnectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _reconnectTimer.Tick += (_, _) => ContinueReconnect();

        Loaded += OnLoaded;
        RdpHost.SizeChanged += OnHostSizeChanged;
        SessionArea.SizeChanged += (_, _) =>
        {
            if (FloatingBar.IsOpen) PositionFloatingBar();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) CloseFloatingBar();
        };
    }

    /// <summary>
    /// The usable area for the remote desktop in physical screen pixels (even numbers). WPF sizes are in
    /// device-independent units, but the RDP control draws in real pixels, so on a scaled display
    /// (e.g. 150%) the WPF size must be multiplied by the DPI scale or the session only fills part of the window.
    /// </summary>
    private (int width, int height) GetDesktopSize()
    {
        double w = RdpHost.ActualWidth;
        double h = RdpHost.ActualHeight;

        // The WinForms host can report 0 before its child exists; fall back to this view's own area
        // (minus the bar) rather than starting the session with an empty window.
        if (w < 100 || h < 100)
        {
            w = ActualWidth;
            h = ActualHeight - (DockedBar.IsVisible ? DockedBar.ActualHeight : 0);
        }

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Floor(w * dpi.DpiScaleX) & ~1;
        int height = (int)Math.Floor(h * dpi.DpiScaleY) & ~1;
        return (Math.Min(width, MaxDesktopSize), Math.Min(height, MaxDesktopSize));
    }

    /// <summary>
    /// The remote session's display scaling, matched to the local monitor (e.g. 150%) so text on the remote
    /// desktop is the same size as locally. RDP only accepts specific values.
    /// </summary>
    private uint GetDesktopScaleFactor()
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX * 100;
        uint[] allowed = { 100, 125, 150, 175, 200, 250, 300, 400, 500 };
        return allowed.OrderBy(a => Math.Abs(a - scale)).First();
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed) return;

        if (IsConnected)
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
        }
    }

    /// <summary>
    /// Asks the server to change the remote desktop resolution to match the window. If the server or
    /// control doesn't support dynamic resolution, SmartSizing keeps the picture scaled to fit.
    /// </summary>
    private void ApplyDesktopResize()
    {
        if (_disposed || !IsConnected || _rdp?.Ocx == null) return;

        var (w, h) = GetDesktopSize();
        if (w < MinDesktopSize || h < MinDesktopSize) return;
        uint scale = GetDesktopScaleFactor();
        if (w == _appliedWidth && h == _appliedHeight && scale == _appliedScale) return;

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        uint physicalWidthMm = ToMillimeters(w, dpi.PixelsPerInchX);
        uint physicalHeightMm = ToMillimeters(h, dpi.PixelsPerInchY);

        try
        {
            dynamic ocx = _rdp.Ocx;
            // width, height (pixels), physical width, height (mm), orientation, desktop scale %, device scale %
            ocx.UpdateSessionDisplaySettings((uint)w, (uint)h, physicalWidthMm, physicalHeightMm, 0u, scale, 100u);
            _appliedWidth = w;
            _appliedHeight = h;
            _appliedScale = scale;
            _resizeRetries = 0;
        }
        catch
        {
            // Usually the session isn't ready for display changes yet. If the server never supports
            // them, SmartSizing keeps scaling the existing desktop to fit instead.
            if (_resizeRetries++ < MaxResizeRetries)
                _resizeTimer.Start();
        }
    }

    private static uint ToMillimeters(int pixels, double pixelsPerInch)
        => (uint)Math.Clamp(Math.Round(pixels / pixelsPerInch * 25.4), 10, 10000);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The ActiveX control needs a real window to live in, so the first connect waits for Loaded.
        if (_connectPending)
        {
            _connectPending = false;
            StartConnect(_lastPassword);
        }
    }

    public void SetGatewayPassword(string? password) => _gatewayPassword = password;

    public void AdoptHandoff(RdpHandoffState state)
    {
        _gatewayPassword = state.GatewayPassword;
        _adoptedTunnel = state.ActiveTunnel;
    }

    public RdpHandoffState DetachForTransfer()
    {
        SshTunnel? tunnel = _tunnel is { IsRunning: true }
            ? _tunnel
            : (_adoptedTunnel is { IsRunning: true } ? _adoptedTunnel : null);
        _tunnel = null;
        _adoptedTunnel = null;

        var state = new RdpHandoffState(_lastPassword, _gatewayPassword, tunnel);
        Disconnect();
        Dispose();
        return state;
    }

    public void Connect(string? password)
    {
        if (_disposed) return;
        _lastPassword = password;

        if (!IsLoaded)
        {
            _connectPending = true;
            SetStatus("Initializing...");
            return;
        }

        StartConnect(password);
    }

    private void StartConnect(string? password)
    {
        int attempt = ++_connectAttempt;
        HideOverlay();
        RdpHost.UpdateLayout(); // make sure ActualWidth/ActualHeight are current

        if (_rdp?.Ocx != null && IsControlConnected())
        {
            _attemptActive = false;
            _pollTimer.Stop();
            IsConnected = false;
            try
            {
                dynamic activeOcx = _rdp.Ocx;
                activeOcx.Disconnect();
            }
            catch { }

            _reconnectPassword = password;
            _reconnectStartedUtc = DateTime.UtcNow;
            SetStatus("Closing the previous session...");
            _reconnectTimer.Start();
            return;
        }

        SshTunnel? adopted = _adoptedTunnel;
        _adoptedTunnel = null;
        CloseTunnel();

        if (adopted is { IsRunning: true })
        {
            _tunnel = adopted;
            StartRdpControlConnect(password, "127.0.0.1", adopted.LocalPort);
            return;
        }

        if (Connection.UseSshTunnel)
        {
            ConnectViaTunnelAsync(password, attempt);
            return;
        }

        int port = Connection.Port > 0 ? Connection.Port : 3389;
        StartRdpControlConnect(password, Connection.Host, port);
    }

    private async void ConnectViaTunnelAsync(string? password, int attempt)
    {
        SetStatus($"Opening SSH tunnel via {Connection.SshHost}:{Connection.SshPort}...");
        var cts = new CancellationTokenSource();
        _tunnelCts = cts;

        try
        {
            int remotePort = Connection.Port > 0 ? Connection.Port : 3389;
            SshTunnel tunnel = await SshTunnel.StartAsync(Connection, Connection.Host, remotePort, cts.Token);
            if (_disposed || attempt != _connectAttempt)
            {
                tunnel.Dispose();
                return;
            }

            _tunnel = tunnel;
            StartRdpControlConnect(password, "127.0.0.1", tunnel.LocalPort);
        }
        catch (OperationCanceledException)
        {
            // superseded or disconnected
        }
        catch (Exception ex)
        {
            if (_disposed || attempt != _connectAttempt) return;
            ShowOverlay("SSH tunnel failed", ex.Message);
        }
    }

    private void StartRdpControlConnect(string? password, string serverHost, int serverPort)
    {
        // Use the control's real size when it's laid out. If it isn't yet, fall back to a normal
        // desktop size instead of waiting; the remote desktop is resized to the window once connected.
        var (desktopWidth, desktopHeight) = GetDesktopSize();
        if (desktopWidth < MinDesktopSize || desktopHeight < MinDesktopSize)
        {
            desktopWidth = 1280;
            desktopHeight = 800;
        }

        SetStatus($"Connecting to {Connection.Endpoint}...");

        try
        {
            if (!EnsureControl(out string? controlError))
            {
                CloseTunnel();
                ShowOverlay("Unable to embed RDP session",
                    $"{controlError}\n\nYou can launch the external Windows mstsc.exe client instead.");
                return;
            }

            dynamic ocx = _rdp!.Ocx!;

            // A new session always starts at 100% scaling; the window's scale is applied once connected.
            _appliedScale = 100;
            _resizeRetries = 0;
            _resizeTimer.Stop();

            ocx.Server = serverHost;
            ocx.UserName = Connection.Username ?? string.Empty;
            ocx.Domain = Connection.Domain ?? string.Empty;

            try
            {
                ocx.DesktopWidth = desktopWidth;
                ocx.DesktopHeight = desktopHeight;
                _appliedWidth = desktopWidth;
                _appliedHeight = desktopHeight;
            }
            catch
            {
                // fall back to the control's own size
            }

            ConfigureAdvancedSettings(ocx, serverPort);

            if (!string.IsNullOrEmpty(password))
            {
                if (_rdp.Ocx is IMsTscNonScriptable nonScriptable)
                    nonScriptable.put_ClearTextPassword(password);
            }

            ocx.Connect();

            IsConnected = false;
            _sawActivity = false;
            _attemptActive = true;
            _attemptStartedUtc = DateTime.UtcNow;
            _pollTimer.Start();
        }
        catch (Exception ex)
        {
            _attemptActive = false;
            _pollTimer.Stop();
            IsConnected = false;
            CloseTunnel();
            ShowOverlay("RDP connection failed",
                $"{ex.Message}\n\nYou can retry or launch the external Windows mstsc.exe client.");
        }
    }

    /// <summary>
    /// Creates the ActiveX control, trying every available RDP client class until one that supports
    /// password injection initializes correctly.
    /// </summary>
    private bool EnsureControl(out string? error)
    {
        error = null;
        if (_rdp != null) return true;

        string lastError = "No Remote Desktop ActiveX control is available on this computer.";

        foreach (string clsid in RdpAxHost.GetCandidateClsids())
        {
            RdpAxHost? candidate = null;
            try
            {
                candidate = new RdpAxHost(clsid) { Dock = System.Windows.Forms.DockStyle.Fill };
                RdpHost.Child = candidate;
                candidate.CreateControl();
                _ = candidate.Handle; // force instantiation of the COM object

                if (candidate.Ocx is IMsTscNonScriptable)
                {
                    _rdp = candidate;
                    return true;
                }

                lastError = $"RDP class {clsid} does not support credential injection.";
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }

            try { RdpHost.Child = null; } catch { }
            try { candidate?.Dispose(); } catch { }
        }

        error = lastError;
        return false;
    }

    private void ConfigureAdvancedSettings(dynamic ocx, int port)
    {
        // Each AdvancedSettingsN interface extends the previous one, so the newest available has everything.
        dynamic? adv = null;
        try { adv = ocx.AdvancedSettings9; } catch { }
        if (adv is null) { try { adv = ocx.AdvancedSettings8; } catch { } }
        if (adv is null) { try { adv = ocx.AdvancedSettings7; } catch { } }
        if (adv is null) { try { adv = ocx.AdvancedSettings6; } catch { } }
        if (adv is null) { try { adv = ocx.AdvancedSettings5; } catch { } }
        if (adv is null) { try { adv = ocx.AdvancedSettings4; } catch { } }
        if (adv is null) { try { adv = ocx.AdvancedSettings2; } catch { } }

        if (adv is null)
        {
            if (port != 3389)
                throw new InvalidOperationException("This RDP control cannot be configured to use a custom port.");
            return;
        }

        try
        {
            adv.RDPPort = port;
        }
        catch (Exception ex) when (port != 3389)
        {
            throw new InvalidOperationException($"Could not set the RDP port: {ex.Message}", ex);
        }
        catch
        {
            // default port is already 3389
        }

        try { adv.SmartSizing = true; } catch { }
        try { adv.EnableCredSspSupport = true; } catch { }
        try { adv.AuthenticationLevel = 2; } catch { }
        try { adv.RedirectClipboard = Connection.RedirectClipboard; } catch { }
        try { adv.RedirectDrives = Connection.RedirectDrives; } catch { }
        try { adv.RedirectPrinters = Connection.RedirectPrinters; } catch { }

        dynamic? secured = null;
        try { secured = ocx.SecuredSettings3; } catch { }
        if (secured is null) { try { secured = ocx.SecuredSettings2; } catch { } }
        if (secured is null) { try { secured = ocx.SecuredSettings; } catch { } }
        if (secured is not null)
        {
            // 0 = play on this computer, 2 = do not play
            try { secured.AudioRedirectionMode = Connection.RedirectAudio ? 0 : 2; } catch { }
        }

        ConfigureGateway(ocx);
    }

    private void ConfigureGateway(dynamic ocx)
    {
        dynamic? ts = null;
        try { ts = ocx.TransportSettings2; } catch { }
        if (ts is null) { try { ts = ocx.TransportSettings; } catch { } }

        if (Connection.UseRdGateway && !string.IsNullOrWhiteSpace(Connection.GatewayHost))
        {
            if (ts is null)
                throw new InvalidOperationException("This RDP control does not support RD Gateway.");

            ts.GatewayProfileUsageMethod = 1u;
            ts.GatewayUsageMethod = Connection.GatewayBypassLocal ? 2u : 1u;
            ts.GatewayHostname = Connection.GatewayHost.Trim();
            ts.GatewayCredsSource = 4u;
            ts.GatewayCredSharing = Connection.GatewayShareCredentials ? 1u : 0u;

            if (!Connection.GatewayShareCredentials)
            {
                ts.GatewayUsername = Connection.GatewayUsername ?? string.Empty;
                ts.GatewayDomain = Connection.GatewayDomain ?? string.Empty;
                if (!string.IsNullOrEmpty(_gatewayPassword))
                    ts.GatewayPassword = _gatewayPassword;
            }
        }
        else if (ts is not null)
        {
            try
            {
                ts.GatewayProfileUsageMethod = 1u;
                ts.GatewayUsageMethod = 0u;
            }
            catch { }
        }
    }

    /// <summary>
    /// The control's events aren't wired up (no generated interop), so the connection state is polled.
    /// 0 = disconnected, 1 = connected, 2 = connecting.
    /// </summary>
    private void PollConnectionState(object? sender, EventArgs e)
    {
        if (!_attemptActive || _rdp?.Ocx == null) return;

        int state;
        try
        {
            dynamic ocx = _rdp.Ocx;
            state = (int)ocx.Connected;
        }
        catch
        {
            return;
        }

        if (state == 1)
        {
            _sawActivity = true;
            if (!IsConnected)
            {
                IsConnected = true;
                SetStatus($"Connected to {Connection.Endpoint}");
                ConnectionEstablished?.Invoke();

                // The window may have changed size (e.g. fullscreen) while the session was starting.
                ApplyDesktopResize();
            }
        }
        else if (state == 2)
        {
            _sawActivity = true;
        }
        else // 0
        {
            bool graceExpired = (DateTime.UtcNow - _attemptStartedUtc) > TimeSpan.FromSeconds(5);
            if (!_sawActivity && !graceExpired) return; // Connect() hasn't started yet

            bool wasConnected = IsConnected;
            _attemptActive = false;
            IsConnected = false;
            _pollTimer.Stop();

            string detail = GetDisconnectDetail();
            ShowOverlay(
                wasConnected ? "RDP session ended" : "RDP connection failed",
                (wasConnected
                    ? "The remote session was closed or the connection was lost."
                    : "Could not establish the RDP connection. Check the host, port, credentials and network.")
                + detail);
            SetStatus(wasConnected ? "Disconnected" : "Connection failed");
        }
    }

    private string GetDisconnectDetail()
    {
        try
        {
            dynamic ocx = _rdp!.Ocx!;
            int code = (int)ocx.ExtendedDisconnectReason;
            string? formatted = RdpDisconnectReasons.FormatExtendedReason(code);
            if (!string.IsNullOrEmpty(formatted))
                return $"\n\n{formatted}";
        }
        catch { }
        return string.Empty;
    }

    private bool IsControlConnected()
    {
        try
        {
            dynamic ocx = _rdp!.Ocx!;
            return (int)ocx.Connected != 0;
        }
        catch
        {
            return false;
        }
    }

    private void ContinueReconnect()
    {
        if (_disposed)
        {
            _reconnectTimer.Stop();
            return;
        }

        bool closed = !IsControlConnected();
        if (!closed && DateTime.UtcNow - _reconnectStartedUtc < ReconnectCloseTimeout) return;

        _reconnectTimer.Stop();
        if (closed)
            StartConnect(_reconnectPassword);
        else
            ShowOverlay("RDP reconnect failed",
                "The previous session did not close. Close this tab and connect again.");
    }

    public void Disconnect()
    {
        _connectAttempt++;
        _pollTimer.Stop();
        _reconnectTimer.Stop();
        _resizeTimer.Stop();
        _attemptActive = false;
        _connectPending = false;

        try
        {
            if (_rdp?.Ocx != null)
            {
                dynamic ocx = _rdp.Ocx;
                if ((int)ocx.Connected != 0)
                    ocx.Disconnect();
            }
        }
        catch { }

        CloseTunnel();
        IsConnected = false;
        SetStatus("Disconnected");
    }

    private void CloseTunnel()
    {
        try { _tunnelCts?.Cancel(); } catch { }
        try { _tunnelCts?.Dispose(); } catch { }
        _tunnelCts = null;

        try { _tunnel?.Dispose(); } catch { }
        _tunnel = null;

        try { _adoptedTunnel?.Dispose(); } catch { }
        _adoptedTunnel = null;
    }

    public void SendCtrlAltDel()
    {
        // The native control maps Ctrl+Alt+End to Ctrl+Alt+Del while it has keyboard focus.
        _rdp?.Focus();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pollTimer.Stop();
        _resizeTimer.Stop();
        _reconnectTimer.Stop();
        _barTimer.Stop();
        CloseFloatingBar();
        Disconnect();

        try { RdpHost.Child = null; } catch { }
        try { _rdp?.Dispose(); } catch { }
        _rdp = null;
    }

    // The WinForms ActiveX window always paints above WPF content ("airspace"), so it must be
    // hidden whenever the WPF overlay needs to be visible.
    private void ShowOverlay(string title, string message)
    {
        OverlayTitle.Text = title;
        OverlayMessage.Text = message;
        RdpHost.Visibility = Visibility.Collapsed;
        OverlayPanel.Visibility = Visibility.Visible;
        SetStatus(title);
    }

    private void HideOverlay()
    {
        OverlayPanel.Visibility = Visibility.Collapsed;
        RdpHost.Visibility = Visibility.Visible;
    }

    private void SetStatus(string status)
    {
        StatusText.Text = status;
        StatusChanged?.Invoke(status);
    }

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
            // Shown briefly so it's clear where the bar went; it hides once the mouse isn't over it.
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

    /// <summary>Centers the floating bar along the top edge of the session area.</summary>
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

    /// <summary>
    /// The RDP control swallows mouse events, so the cursor position is polled to decide when the
    /// auto-hide bar should appear (mouse resting at the top edge) or disappear (mouse moved away).
    /// </summary>
    private void UpdateFloatingBar()
    {
        if (_disposed || _barPinned) return;

        // Popups are topmost windows, so never leave one floating over other apps or hidden tabs.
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

    private void Reconnect_Click(object sender, RoutedEventArgs e) => Connect(_lastPassword);

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        Disconnect();
        CloseRequested?.Invoke();
    }

    private void LaunchExternal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string target = _tunnel is { IsRunning: true }
                ? $"127.0.0.1:{_tunnel.LocalPort}"
                : Connection.Port == 3389 ? Connection.Host : $"{Connection.Host}:{Connection.Port}";

            // ArgumentList quotes safely, so a host value can never inject extra mstsc switches.
            var psi = new ProcessStartInfo("mstsc.exe") { UseShellExecute = false };
            psi.ArgumentList.Add("/v:" + target);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Failed to launch mstsc.exe: {ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
