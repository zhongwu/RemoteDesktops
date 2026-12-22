using System.Windows;
using System.Windows.Controls;
using RemoteDesktops.Models;
using RemoteDesktops.Services;

namespace RemoteDesktops.Views;

public partial class ConnectionDialog : Window
{
    private readonly ConnectionItem _item;
    private readonly List<FolderOption> _folderOptions = new();
    private bool _initializing = true;
    private bool _decryptFailed;
    private bool _gatewayDecryptFailed;

    public ConnectionItem Result => _item;

    private record FolderOption(string? Id, string Name);

    public ConnectionDialog(ConnectionItem? existing, IEnumerable<FolderItem> folders, string? defaultFolderId = null)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        _item = existing ?? new ConnectionItem { FolderId = defaultFolderId };
        Title = existing == null ? "New Remote Connection" : $"Edit — {existing.Name}";

        _folderOptions.Add(new FolderOption(null, "(No Folder / Root)"));
        foreach (var f in folders)
            _folderOptions.Add(new FolderOption(f.Id, f.Name));

        FolderCombo.ItemsSource = _folderOptions;
        FolderCombo.SelectedItem = _folderOptions.FirstOrDefault(f => f.Id == _item.FolderId) ?? _folderOptions[0];

        NameBox.Text = _item.Name;
        ProtocolCombo.SelectedIndex = _item.Protocol == ProtocolType.Vnc ? 1 : 0;
        HostBox.Text = _item.Host;
        PortBox.Text = _item.Port.ToString();
        UsernameBox.Text = _item.Username;
        DomainBox.Text = _item.Domain;
        SavePasswordCheck.IsChecked = _item.SavePassword;
        if (_item.SavePassword && !string.IsNullOrEmpty(_item.EncryptedPassword))
        {
            if (EncryptionService.TryDecrypt(_item.EncryptedPassword, out string savedPassword))
            {
                PasswordInput.Password = savedPassword;
            }
            else
            {
                // Don't treat a failed decryption as an empty password: keep the stored value untouched
                // unless the user types a new one.
                _decryptFailed = true;
                Loaded += (_, _) => System.Windows.MessageBox.Show(this,
                    "The saved password could not be decrypted (it may have been saved by a different Windows user " +
                    "or on another computer).\n\nLeave the password empty to keep the stored value, or type the " +
                    "password again to replace it.",
                    "Saved password unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        FullscreenCheck.IsChecked = _item.OpenFullscreen;
        ClipboardCheck.IsChecked = _item.RedirectClipboard;
        DrivesCheck.IsChecked = _item.RedirectDrives;
        PrintersCheck.IsChecked = _item.RedirectPrinters;
        AudioCheck.IsChecked = _item.RedirectAudio;

        UseRdGatewayCheck.IsChecked = _item.UseRdGateway;
        GatewayHostBox.Text = _item.GatewayHost;
        GatewayBypassLocalCheck.IsChecked = _item.GatewayBypassLocal;
        GatewayShareCredsCheck.IsChecked = _item.GatewayShareCredentials;
        GatewayUsernameBox.Text = _item.GatewayUsername;
        GatewayDomainBox.Text = _item.GatewayDomain;
        if (_item.UseRdGateway && !_item.GatewayShareCredentials && !string.IsNullOrEmpty(_item.GatewayEncryptedPassword))
        {
            if (EncryptionService.TryDecrypt(_item.GatewayEncryptedPassword, out string savedGwPassword))
                GatewayPasswordInput.Password = savedGwPassword;
            else
                _gatewayDecryptFailed = true;
        }

        UseSshTunnelCheck.IsChecked = _item.UseSshTunnel;
        SshHostBox.Text = _item.SshHost;
        SshPortBox.Text = (_item.SshPort > 0 ? _item.SshPort : 22).ToString();
        SshUsernameBox.Text = _item.SshUsername;
        SshPrivateKeyBox.Text = _item.SshPrivateKeyPath;

        NotesBox.Text = _item.Notes;

        UpdatePasswordPanelVisibility();
        UpdateProtocolSpecificVisibility();
        UpdateGatewayVisibility();
        UpdateSshTunnelVisibility();
        _initializing = false;
    }

    private void ProtocolCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        bool isVnc = ProtocolCombo.SelectedIndex == 1;
        if (PortBox.Text is "3389" or "5900" or "")
            PortBox.Text = isVnc ? "5900" : "3389";
        UpdateProtocolSpecificVisibility();
    }

    private void UpdateProtocolSpecificVisibility()
    {
        bool isVnc = ProtocolCombo.SelectedIndex == 1;
        RdpRedirectionPanel.Visibility = isVnc ? Visibility.Collapsed : Visibility.Visible;
        RdGatewaySection.Visibility = isVnc ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UseRdGatewayCheck_Changed(object sender, RoutedEventArgs e) => UpdateGatewayVisibility();
    private void GatewayShareCredsCheck_Changed(object sender, RoutedEventArgs e) => UpdateGatewayVisibility();
    private void UseSshTunnelCheck_Changed(object sender, RoutedEventArgs e) => UpdateSshTunnelVisibility();

    private void UpdateGatewayVisibility()
    {
        bool useGateway = UseRdGatewayCheck.IsChecked == true;
        RdGatewayPanel.Visibility = useGateway ? Visibility.Visible : Visibility.Collapsed;
        GatewayCredsPanel.Visibility = useGateway && GatewayShareCredsCheck.IsChecked != true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateSshTunnelVisibility()
    {
        SshTunnelPanel.Visibility = UseSshTunnelCheck.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BrowseSshKey_Click(object sender, RoutedEventArgs e)
    {
        string sshDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select SSH Private Key",
            Filter = "All files (*.*)|*.*",
            InitialDirectory = System.IO.Directory.Exists(sshDir) ? sshDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dlg.ShowDialog(this) == true)
            SshPrivateKeyBox.Text = dlg.FileName;
    }

    private void SavePasswordCheck_Changed(object sender, RoutedEventArgs e) => UpdatePasswordPanelVisibility();

    private void UpdatePasswordPanelVisibility()
    {
        PasswordPanel.Visibility = SavePasswordCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        string host = HostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            System.Windows.MessageBox.Show("Please enter a remote name.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(host))
        {
            System.Windows.MessageBox.Show("Please enter a host or IP address.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (host.Any(char.IsWhiteSpace) || host.StartsWith('-') || host.StartsWith('/'))
        {
            System.Windows.MessageBox.Show("The host can't contain spaces or start with '-' or '/'.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(PortBox.Text.Trim(), out int port) || port <= 0 || port > 65535)
        {
            System.Windows.MessageBox.Show("Please enter a valid port (1–65535).", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool isVnc = ProtocolCombo.SelectedIndex == 1;
        bool useGateway = !isVnc && UseRdGatewayCheck.IsChecked == true;
        string gatewayHost = GatewayHostBox.Text.Trim();
        if (useGateway)
        {
            if (string.IsNullOrWhiteSpace(gatewayHost))
            {
                System.Windows.MessageBox.Show("Please enter an RD Gateway server.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (gatewayHost.Any(char.IsWhiteSpace) || gatewayHost.StartsWith('-') || gatewayHost.StartsWith('/'))
            {
                System.Windows.MessageBox.Show("The RD Gateway server can't contain spaces or start with '-' or '/'.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        bool useSsh = UseSshTunnelCheck.IsChecked == true;
        string sshHost = SshHostBox.Text.Trim();
        string sshUser = SshUsernameBox.Text.Trim();
        int sshPort = 22;
        if (useSsh)
        {
            if (string.IsNullOrWhiteSpace(sshHost))
            {
                System.Windows.MessageBox.Show("Please enter an SSH host.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (sshHost.Any(char.IsWhiteSpace) || sshHost.StartsWith('-') || sshHost.StartsWith('/'))
            {
                System.Windows.MessageBox.Show("The SSH host can't contain spaces or start with '-' or '/'.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!int.TryParse(SshPortBox.Text.Trim(), out sshPort) || sshPort <= 0 || sshPort > 65535)
            {
                System.Windows.MessageBox.Show("Please enter a valid SSH port (1–65535).", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!string.IsNullOrEmpty(sshUser) && (sshUser.Any(char.IsWhiteSpace) || sshUser.StartsWith('-')))
            {
                System.Windows.MessageBox.Show("The SSH username can't contain spaces or start with '-'.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        else if (int.TryParse(SshPortBox.Text.Trim(), out int parsedSshPort) && parsedSshPort is > 0 and <= 65535)
        {
            sshPort = parsedSshPort;
        }

        _item.Name = name;
        _item.Protocol = isVnc ? ProtocolType.Vnc : ProtocolType.Rdp;
        _item.Host = host;
        _item.Port = port;
        _item.Username = UsernameBox.Text.Trim();
        _item.Domain = DomainBox.Text.Trim();
        _item.FolderId = (FolderCombo.SelectedItem as FolderOption)?.Id;
        _item.OpenFullscreen = FullscreenCheck.IsChecked == true;
        _item.RedirectClipboard = ClipboardCheck.IsChecked == true;
        _item.RedirectDrives = DrivesCheck.IsChecked == true;
        _item.RedirectPrinters = PrintersCheck.IsChecked == true;
        _item.RedirectAudio = AudioCheck.IsChecked == true;

        _item.UseRdGateway = useGateway;
        _item.GatewayHost = gatewayHost;
        _item.GatewayBypassLocal = GatewayBypassLocalCheck.IsChecked == true;
        bool shareGatewayCreds = GatewayShareCredsCheck.IsChecked == true;
        _item.GatewayShareCredentials = shareGatewayCreds;
        _item.GatewayUsername = GatewayUsernameBox.Text.Trim();
        _item.GatewayDomain = GatewayDomainBox.Text.Trim();
        if (!useGateway || shareGatewayCreds)
            _item.GatewayEncryptedPassword = null;
        else if (!string.IsNullOrEmpty(GatewayPasswordInput.Password))
            _item.GatewayEncryptedPassword = EncryptionService.Encrypt(GatewayPasswordInput.Password);
        else if (!_gatewayDecryptFailed)
            _item.GatewayEncryptedPassword = null;

        _item.UseSshTunnel = useSsh;
        _item.SshHost = sshHost;
        _item.SshPort = sshPort;
        _item.SshUsername = sshUser;
        _item.SshPrivateKeyPath = SshPrivateKeyBox.Text.Trim();

        _item.Notes = NotesBox.Text.Trim();

        bool savePwd = SavePasswordCheck.IsChecked == true;
        _item.SavePassword = savePwd;
        if (!savePwd)
            _item.EncryptedPassword = null;
        else if (!string.IsNullOrEmpty(PasswordInput.Password))
            _item.EncryptedPassword = EncryptionService.Encrypt(PasswordInput.Password);
        else if (!_decryptFailed)
            _item.EncryptedPassword = null;
        // else: decryption failed earlier and nothing new was typed -> leave the stored value alone

        DialogResult = true;
    }
}
