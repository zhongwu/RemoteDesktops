using RemoteDesktops.Models;

namespace RemoteDesktops.Controls;

public interface ISessionView : IDisposable
{
    ConnectionItem Connection { get; }
    string SessionTitle { get; }
    bool IsConnected { get; }
    event Action<string>? StatusChanged;

    /// <summary>Raised once the remote session is really established (not merely requested).</summary>
    event Action? ConnectionEstablished;

    /// <summary>The user asked to toggle fullscreen for this session.</summary>
    event Action? FullscreenRequested;

    event Action? CloseRequested;
    void Connect(string? password);
    void Disconnect();
    void SendCtrlAltDel();
}
