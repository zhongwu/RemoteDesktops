using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RemoteDesktops.Models;

public class ConnectionItem : INotifyPropertyChanged
{
    private string _name = "New Connection";
    private ProtocolType _protocol = ProtocolType.Rdp;
    private string _host = string.Empty;
    private int _port = 3389;
    private string _username = string.Empty;
    private string _domain = string.Empty;
    private bool _savePassword;
    private string? _encryptedPassword;
    private string? _folderId;
    private string _notes = string.Empty;
    private bool _openFullscreen;
    private bool _redirectClipboard = true;
    private bool _redirectDrives;
    private bool _redirectPrinters;
    private bool _redirectAudio = true;
    private bool _useRdGateway;
    private string _gatewayHost = string.Empty;
    private bool _gatewayBypassLocal = true;
    private bool _gatewayShareCredentials = true;
    private string _gatewayUsername = string.Empty;
    private string _gatewayDomain = string.Empty;
    private string? _gatewayEncryptedPassword;
    private bool _useSshTunnel;
    private string _sshHost = string.Empty;
    private int _sshPort = 22;
    private string _sshUsername = string.Empty;
    private string _sshPrivateKeyPath = string.Empty;
    private DateTime? _lastConnectedAt;
    private string _folderDisplayName = "Root";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public ProtocolType Protocol
    {
        get => _protocol;
        set
        {
            if (_protocol != value)
            {
                _protocol = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProtocolLabel));
            }
        }
    }

    public string Host
    {
        get => _host;
        set
        {
            if (_host != value)
            {
                _host = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Endpoint));
            }
        }
    }

    public int Port
    {
        get => _port;
        set
        {
            if (_port != value)
            {
                _port = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Endpoint));
            }
        }
    }

    public string Username
    {
        get => _username;
        set { if (_username != value) { _username = value; OnPropertyChanged(); } }
    }

    public string Domain
    {
        get => _domain;
        set { if (_domain != value) { _domain = value; OnPropertyChanged(); } }
    }

    public bool SavePassword
    {
        get => _savePassword;
        set
        {
            if (_savePassword != value)
            {
                _savePassword = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PasswordStatus));
            }
        }
    }

    /// <summary>
    /// Base64-encoded Windows DPAPI-protected password (CurrentUser scope).
    /// </summary>
    public string? EncryptedPassword
    {
        get => _encryptedPassword;
        set
        {
            if (_encryptedPassword != value)
            {
                _encryptedPassword = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PasswordStatus));
            }
        }
    }

    public string? FolderId
    {
        get => _folderId;
        set { if (_folderId != value) { _folderId = value; OnPropertyChanged(); } }
    }

    public string Notes
    {
        get => _notes;
        set { if (_notes != value) { _notes = value; OnPropertyChanged(); } }
    }

    public bool OpenFullscreen
    {
        get => _openFullscreen;
        set { if (_openFullscreen != value) { _openFullscreen = value; OnPropertyChanged(); } }
    }

    public bool RedirectClipboard
    {
        get => _redirectClipboard;
        set { if (_redirectClipboard != value) { _redirectClipboard = value; OnPropertyChanged(); } }
    }

    public bool RedirectDrives
    {
        get => _redirectDrives;
        set { if (_redirectDrives != value) { _redirectDrives = value; OnPropertyChanged(); } }
    }

    public bool RedirectPrinters
    {
        get => _redirectPrinters;
        set { if (_redirectPrinters != value) { _redirectPrinters = value; OnPropertyChanged(); } }
    }

    public bool RedirectAudio
    {
        get => _redirectAudio;
        set { if (_redirectAudio != value) { _redirectAudio = value; OnPropertyChanged(); } }
    }

    public bool UseRdGateway
    {
        get => _useRdGateway;
        set { if (_useRdGateway != value) { _useRdGateway = value; OnPropertyChanged(); } }
    }

    public string GatewayHost
    {
        get => _gatewayHost;
        set { if (_gatewayHost != value) { _gatewayHost = value; OnPropertyChanged(); } }
    }

    public bool GatewayBypassLocal
    {
        get => _gatewayBypassLocal;
        set { if (_gatewayBypassLocal != value) { _gatewayBypassLocal = value; OnPropertyChanged(); } }
    }

    public bool GatewayShareCredentials
    {
        get => _gatewayShareCredentials;
        set { if (_gatewayShareCredentials != value) { _gatewayShareCredentials = value; OnPropertyChanged(); } }
    }

    public string GatewayUsername
    {
        get => _gatewayUsername;
        set { if (_gatewayUsername != value) { _gatewayUsername = value; OnPropertyChanged(); } }
    }

    public string GatewayDomain
    {
        get => _gatewayDomain;
        set { if (_gatewayDomain != value) { _gatewayDomain = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// Base64-encoded Windows DPAPI-protected RD Gateway password (CurrentUser scope).
    /// </summary>
    public string? GatewayEncryptedPassword
    {
        get => _gatewayEncryptedPassword;
        set { if (_gatewayEncryptedPassword != value) { _gatewayEncryptedPassword = value; OnPropertyChanged(); } }
    }

    public bool UseSshTunnel
    {
        get => _useSshTunnel;
        set { if (_useSshTunnel != value) { _useSshTunnel = value; OnPropertyChanged(); } }
    }

    public string SshHost
    {
        get => _sshHost;
        set { if (_sshHost != value) { _sshHost = value; OnPropertyChanged(); } }
    }

    public int SshPort
    {
        get => _sshPort;
        set { if (_sshPort != value) { _sshPort = value; OnPropertyChanged(); } }
    }

    public string SshUsername
    {
        get => _sshUsername;
        set { if (_sshUsername != value) { _sshUsername = value; OnPropertyChanged(); } }
    }

    public string SshPrivateKeyPath
    {
        get => _sshPrivateKeyPath;
        set { if (_sshPrivateKeyPath != value) { _sshPrivateKeyPath = value; OnPropertyChanged(); } }
    }

    public DateTime? LastConnectedAt
    {
        get => _lastConnectedAt;
        set
        {
            if (_lastConnectedAt != value)
            {
                _lastConnectedAt = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LastConnectedDisplay));
            }
        }
    }

    [JsonIgnore]
    public string FolderDisplayName
    {
        get => _folderDisplayName;
        set { if (_folderDisplayName != value) { _folderDisplayName = value; OnPropertyChanged(); } }
    }

    [JsonIgnore]
    public string ProtocolLabel => Protocol == ProtocolType.Rdp ? "RDP" : "VNC";

    [JsonIgnore]
    public string Endpoint => string.IsNullOrWhiteSpace(Host) ? "(no host)" : $"{Host}:{Port}";

    [JsonIgnore]
    public string PasswordStatus => SavePassword && !string.IsNullOrEmpty(EncryptedPassword)
        ? "Encrypted"
        : "Prompt";

    [JsonIgnore]
    public string LastConnectedDisplay => LastConnectedAt.HasValue
        ? LastConnectedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
        : "Never";

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
