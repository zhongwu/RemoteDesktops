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
        NotesBox.Text = _item.Notes;

        UpdatePasswordPanelVisibility();
        UpdateProtocolSpecificVisibility();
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
        RdpRedirectionPanel.Visibility = ProtocolCombo.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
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

        _item.Name = name;
        _item.Protocol = ProtocolCombo.SelectedIndex == 1 ? ProtocolType.Vnc : ProtocolType.Rdp;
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
