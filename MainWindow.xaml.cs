using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RemoteDesktops.Controls;
using RemoteDesktops.Models;
using RemoteDesktops.Services;
using RemoteDesktops.Views;

namespace RemoteDesktops;

public partial class MainWindow : Window
{
    private readonly StorageService _storage = new();
    private AppDataStore _store = new();
    private readonly ObservableCollection<FolderItem> _rootTreeNodes = new();
    private readonly ObservableCollection<ConnectionItem> _filteredConnections = new();
    private string? _selectedFolderId; // null = All Connections
    private bool _isInitialized;

    // Fullscreen state: the main window itself goes fullscreen showing one session, so live sessions
    // are never re-parented (which would break the native RDP control).
    private TabItem? _fullscreenTab;
    private WindowStyle _previousWindowStyle;
    private WindowState _previousWindowState;
    private ResizeMode _previousResizeMode;

    public MainWindow()
    {
        InitializeComponent();

        _store = _storage.Load();
        FolderTree.ItemsSource = _rootTreeNodes;
        ThumbnailItemsControl.ItemsSource = _filteredConnections;
        TableViewGrid.ItemsSource = _filteredConnections;
        CompactListView.ItemsSource = _filteredConnections;

        RebuildFolderTree();
        ApplyViewMode(_store.PreferredViewMode, persist: false);
        RefreshConnections();
        _isInitialized = true;
        ShowSelectedTab();

        Loaded += (_, _) =>
        {
            if (_storage.LoadWarning is { } warning)
            {
                System.Windows.MessageBox.Show(this, warning, "RemoteDesktops",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
    }

    private void SaveData()
    {
        try
        {
            _storage.Save(_store);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Your changes could not be saved to\n{_storage.DataFilePath}\n\n{ex.Message}",
                "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RebuildFolderTree()
    {
        _rootTreeNodes.Clear();

        var allNode = new FolderItem
        {
            Id = "__ALL__",
            Name = "All Connections",
            IsSystemNode = true
        };
        _rootTreeNodes.Add(allNode);

        var lookup = _store.Folders.ToDictionary(f => f.Id);
        foreach (var f in _store.Folders)
            f.Children.Clear();

        foreach (var f in _store.Folders)
        {
            if (!string.IsNullOrEmpty(f.ParentId) && lookup.TryGetValue(f.ParentId, out var parent))
                parent.Children.Add(f);
            else
                _rootTreeNodes.Add(f);
        }
    }

    private void RefreshConnections()
    {
        _filteredConnections.Clear();
        var folderMap = _store.Folders.ToDictionary(f => f.Id, f => f.Name);

        HashSet<string>? allowedFolders = null;
        if (!string.IsNullOrEmpty(_selectedFolderId))
        {
            allowedFolders = new HashSet<string> { _selectedFolderId };
            CollectChildFolderIds(_selectedFolderId, allowedFolders);
        }

        string query = SearchBox?.Text?.Trim() ?? string.Empty;
        int protoIndex = ProtocolFilterCombo?.SelectedIndex ?? 0;

        foreach (var conn in _store.Connections)
        {
            conn.FolderDisplayName = !string.IsNullOrEmpty(conn.FolderId) && folderMap.TryGetValue(conn.FolderId, out var fname)
                ? fname
                : "Root";

            if (allowedFolders != null && (string.IsNullOrEmpty(conn.FolderId) || !allowedFolders.Contains(conn.FolderId)))
                continue;

            if (protoIndex == 1 && conn.Protocol != ProtocolType.Rdp) continue;
            if (protoIndex == 2 && conn.Protocol != ProtocolType.Vnc) continue;

            if (!string.IsNullOrEmpty(query))
            {
                bool match = conn.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || conn.Host.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || conn.Username.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || conn.FolderDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!match) continue;
            }

            _filteredConnections.Add(conn);
        }

        StatusBarText.Text = $"{_filteredConnections.Count} connection(s) shown • {_store.Folders.Count} folder(s)";
    }

    private void CollectChildFolderIds(string parentId, HashSet<string> result)
    {
        foreach (var f in _store.Folders.Where(x => x.ParentId == parentId))
        {
            if (result.Add(f.Id))
                CollectChildFolderIds(f.Id, result);
        }
    }

    private void ApplyViewMode(ViewMode mode, bool persist = true)
    {
        _store.PreferredViewMode = mode;
        ThumbnailViewContainer.Visibility = mode == ViewMode.Thumbnail ? Visibility.Visible : Visibility.Collapsed;
        TableViewGrid.Visibility = mode == ViewMode.Table ? Visibility.Visible : Visibility.Collapsed;
        CompactListView.Visibility = mode == ViewMode.CompactList ? Visibility.Visible : Visibility.Collapsed;

        ThumbViewBtn.BorderBrush = mode == ViewMode.Thumbnail ? (System.Windows.Media.Brush)FindResource("AccentBrush") : (System.Windows.Media.Brush)FindResource("BorderBrushDark");
        TableViewBtn.BorderBrush = mode == ViewMode.Table ? (System.Windows.Media.Brush)FindResource("AccentBrush") : (System.Windows.Media.Brush)FindResource("BorderBrushDark");
        ListViewBtn.BorderBrush = mode == ViewMode.CompactList ? (System.Windows.Media.Brush)FindResource("AccentBrush") : (System.Windows.Media.Brush)FindResource("BorderBrushDark");

        if (persist)
            SaveData();
    }

    #region Folder Actions

    private FolderItem? GetSelectedUserFolder()
    {
        return FolderTree.SelectedItem is FolderItem f && !f.IsSystemNode ? f : null;
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderItem f)
            _selectedFolderId = f.IsSystemNode ? null : f.Id;
        else
            _selectedFolderId = null;

        if (_isInitialized)
            RefreshConnections();
    }

    private void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new RenameDialog("New Folder", "Folder name:", "New Folder") { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _store.Folders.Add(new FolderItem { Name = dlg.NewName });
            SaveData();
            RebuildFolderTree();
            RefreshConnections();
        }
    }

    private void NewSubfolder_Click(object sender, RoutedEventArgs e)
    {
        var parent = GetSelectedUserFolder();
        var dlg = new RenameDialog("New Subfolder", parent != null ? $"Subfolder inside '{parent.Name}':" : "Folder name:", "Subfolder") { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _store.Folders.Add(new FolderItem { Name = dlg.NewName, ParentId = parent?.Id });
            SaveData();
            RebuildFolderTree();
            RefreshConnections();
        }
    }

    private void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = GetSelectedUserFolder();
        if (folder == null)
        {
            System.Windows.MessageBox.Show("Select a custom folder to rename.", "Rename Folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new RenameDialog("Rename Folder", "New folder name:", folder.Name) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            folder.Name = dlg.NewName;
            SaveData();
            RefreshConnections();
        }
    }

    private void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = GetSelectedUserFolder();
        if (folder == null)
        {
            System.Windows.MessageBox.Show("Select a custom folder to delete.", "Delete Folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Delete folder '{folder.Name}'? Connections inside will be moved to Root.",
            "Delete Folder", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var toDelete = new HashSet<string> { folder.Id };
        CollectChildFolderIds(folder.Id, toDelete);

        foreach (var conn in _store.Connections.Where(c => c.FolderId != null && toDelete.Contains(c.FolderId)))
            conn.FolderId = null;

        _store.Folders.RemoveAll(f => toDelete.Contains(f.Id));
        _selectedFolderId = null;
        SaveData();
        RebuildFolderTree();
        RefreshConnections();
    }

    #endregion

    #region Connection CRUD

    private void NewConnection_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ConnectionDialog(null, _store.Folders, _selectedFolderId) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _store.Connections.Add(dlg.Result);
            SaveData();
            RefreshConnections();
        }
    }

    private void EditConnection(ConnectionItem? item)
    {
        if (item == null) return;
        var dlg = new ConnectionDialog(item, _store.Folders) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            SaveData();
            RefreshConnections();
        }
    }

    private void RenameConnection(ConnectionItem? item)
    {
        if (item == null) return;
        var dlg = new RenameDialog("Rename Remote", "New remote name:", item.Name) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            item.Name = dlg.NewName;
            SaveData();
            RefreshConnections();
        }
    }

    private void DeleteConnection(ConnectionItem? item)
    {
        if (item == null) return;
        var confirm = System.Windows.MessageBox.Show(
            $"Delete remote connection '{item.Name}' ({item.Endpoint})?",
            "Delete Connection", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        _store.Connections.Remove(item);
        SaveData();
        RefreshConnections();
    }

    private ConnectionItem? GetSelectedConnection()
    {
        if (TableViewGrid.Visibility == Visibility.Visible)
            return TableViewGrid.SelectedItem as ConnectionItem;
        if (CompactListView.Visibility == Visibility.Visible)
            return CompactListView.SelectedItem as ConnectionItem;
        return null;
    }

    private static ConnectionItem? GetConnectionFromContextMenu(object sender)
    {
        if (sender is System.Windows.Controls.MenuItem mi && mi.Parent is System.Windows.Controls.ContextMenu cm && cm.PlacementTarget is FrameworkElement fe)
            return fe.DataContext as ConnectionItem;
        return null;
    }

    #endregion

    #region Sessions (tabs & fullscreen)

    /// <param name="fullscreen">
    /// true = open fullscreen, false = open in a tab, null = use the connection's own preference.
    /// </param>
    private void LaunchConnection(ConnectionItem? item, bool? fullscreen = null)
    {
        if (item == null) return;

        string? password = null;
        bool needsPrompt = true;

        if (item.SavePassword && !string.IsNullOrEmpty(item.EncryptedPassword))
        {
            if (EncryptionService.TryDecrypt(item.EncryptedPassword, out string saved))
            {
                password = saved;
                needsPrompt = false;
            }
            else
            {
                System.Windows.MessageBox.Show(this,
                    $"The saved password for '{item.Name}' cannot be decrypted. It may have been saved by a different " +
                    "Windows user or on another computer.\n\nPlease enter the password now; edit the connection to save it again.",
                    "Saved password unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        if (needsPrompt)
        {
            var pwdDlg = new PasswordPromptDialog(item.Name, item.Endpoint) { Owner = this };
            if (pwdDlg.ShowDialog() != true) return;
            password = pwdDlg.Password;
        }

        string? gatewayPassword = null;
        if (item.Protocol == ProtocolType.Rdp && item.UseRdGateway && !item.GatewayShareCredentials)
        {
            bool needsGatewayPrompt = true;
            if (!string.IsNullOrEmpty(item.GatewayEncryptedPassword))
            {
                if (EncryptionService.TryDecrypt(item.GatewayEncryptedPassword, out string savedGwPassword))
                {
                    gatewayPassword = savedGwPassword;
                    needsGatewayPrompt = false;
                }
                else
                {
                    System.Windows.MessageBox.Show(this,
                        $"The saved RD Gateway password for '{item.Name}' cannot be decrypted. It may have been saved by a different " +
                        "Windows user or on another computer.\n\nPlease enter the gateway password now; edit the connection to save it again.",
                        "Saved gateway password unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            if (needsGatewayPrompt)
            {
                var gwPwdDlg = new PasswordPromptDialog($"{item.Name} — RD Gateway", item.GatewayHost) { Owner = this };
                if (gwPwdDlg.ShowDialog() != true) return;
                gatewayPassword = gwPwdDlg.Password;
            }
        }

        ISessionView view = item.Protocol == ProtocolType.Rdp
            ? new RdpSessionView(item)
            : new VncSessionView(item);

        if (view is RdpSessionView rdpView)
            rdpView.SetGatewayPassword(gatewayPassword);

        // The "last connected" time is only recorded once the session is really established.
        view.ConnectionEstablished += () =>
        {
            item.LastConnectedAt = DateTime.UtcNow;
            SaveData();
        };

        var element = (UIElement)view;
        element.Visibility = Visibility.Collapsed;
        ContentHost.Children.Add(element);

        var tab = CreateSessionTab(view);
        WorkspaceTabs.Items.Add(tab);
        WorkspaceTabs.SelectedItem = tab; // makes the session visible

        view.Connect(password);

        if (fullscreen ?? item.OpenFullscreen)
            EnterFullscreen(tab);
    }

    private TabItem CreateSessionTab(ISessionView sessionView)
    {
        var tab = new TabItem { Tag = sessionView };

        var headerPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var badge = new Border
        {
            Background = (System.Windows.Media.Brush)FindResource(sessionView.Connection.Protocol == ProtocolType.Rdp ? "RdpBadgeBrush" : "VncBadgeBrush"),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock { Text = sessionView.Connection.ProtocolLabel, Foreground = System.Windows.Media.Brushes.White, FontSize = 10, FontWeight = FontWeights.Bold }
        };
        var title = new TextBlock { Text = sessionView.Connection.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

        var fsBtn = new System.Windows.Controls.Button
        {
            Content = "⛶",
            ToolTip = "Fullscreen (F11)",
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 0, 4, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        fsBtn.Click += (_, _) => ToggleFullscreen(tab);

        var closeBtn = new System.Windows.Controls.Button
        {
            Content = "×",
            ToolTip = "Disconnect & Close Tab",
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(5, 0, 2, 0),
            FontSize = 14,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        closeBtn.Click += (_, _) => CloseSessionTab(tab, sessionView);

        headerPanel.Children.Add(badge);
        headerPanel.Children.Add(title);
        headerPanel.Children.Add(fsBtn);
        headerPanel.Children.Add(closeBtn);
        tab.Header = headerPanel;

        sessionView.FullscreenRequested += () => ToggleFullscreen(tab);
        sessionView.CloseRequested += () => CloseSessionTab(tab, sessionView);

        return tab;
    }

    /// <summary>Shows exactly one workspace: the manager or the selected session. Sessions stay alive when hidden.</summary>
    private void ShowSelectedTab()
    {
        var selected = WorkspaceTabs.SelectedItem as TabItem;
        bool managerSelected = selected == null || ReferenceEquals(selected, ManagerTab);

        ManagerRoot.Visibility = managerSelected ? Visibility.Visible : Visibility.Collapsed;

        foreach (UIElement child in ContentHost.Children)
        {
            if (child is ISessionView sv)
                child.Visibility = !managerSelected && ReferenceEquals(selected!.Tag, sv)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
    }

    private void WorkspaceTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || !ReferenceEquals(e.OriginalSource, WorkspaceTabs)) return;

        if (_fullscreenTab != null && !ReferenceEquals(WorkspaceTabs.SelectedItem, _fullscreenTab))
            ExitFullscreen();

        ShowSelectedTab();
    }

    private void ToggleFullscreen(TabItem tab)
    {
        if (ReferenceEquals(_fullscreenTab, tab))
            ExitFullscreen();
        else
            EnterFullscreen(tab);
    }

    private void EnterFullscreen(TabItem tab)
    {
        if (!WorkspaceTabs.Items.Contains(tab)) return;
        if (_fullscreenTab != null)
            ExitFullscreen();

        WorkspaceTabs.SelectedItem = tab;

        _previousWindowStyle = WindowStyle;
        _previousWindowState = WindowState;
        _previousResizeMode = ResizeMode;
        _fullscreenTab = tab;

        WorkspaceTabs.Visibility = Visibility.Collapsed;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Normal; // required so the borderless window covers the taskbar
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
    }

    private void ExitFullscreen()
    {
        if (_fullscreenTab == null) return;
        _fullscreenTab = null;

        WindowStyle = _previousWindowStyle;
        ResizeMode = _previousResizeMode;
        WindowState = WindowState.Normal;
        WindowState = _previousWindowState;
        WorkspaceTabs.Visibility = Visibility.Visible;
    }

    private void CloseSessionTab(TabItem tab, ISessionView sessionView)
    {
        if (!WorkspaceTabs.Items.Contains(tab)) return; // already closed

        if (ReferenceEquals(_fullscreenTab, tab))
            ExitFullscreen();

        bool wasSelected = ReferenceEquals(WorkspaceTabs.SelectedItem, tab);

        sessionView.Disconnect();
        sessionView.Dispose();
        ContentHost.Children.Remove((UIElement)sessionView);
        WorkspaceTabs.Items.Remove(tab);

        if (wasSelected)
            WorkspaceTabs.SelectedItem = ManagerTab;
        ShowSelectedTab();
    }

    #endregion

    #region UI Event Handlers

    private void FilterChanged(object sender, EventArgs e)
    {
        if (!_isInitialized) return;
        RefreshConnections();
    }

    private void SetThumbView_Click(object sender, RoutedEventArgs e) => ApplyViewMode(ViewMode.Thumbnail);
    private void SetTableView_Click(object sender, RoutedEventArgs e) => ApplyViewMode(ViewMode.Table);
    private void SetListView_Click(object sender, RoutedEventArgs e) => ApplyViewMode(ViewMode.CompactList);

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is ConnectionItem item)
            LaunchConnection(item);
    }

    // Plain "Connect" honors the connection's own fullscreen preference; the explicit buttons override it.
    private void CardConnect_Click(object sender, RoutedEventArgs e)
        => LaunchConnection((sender as FrameworkElement)?.Tag as ConnectionItem);

    private void CardFullscreen_Click(object sender, RoutedEventArgs e)
        => LaunchConnection((sender as FrameworkElement)?.Tag as ConnectionItem, true);

    private void CardEdit_Click(object sender, RoutedEventArgs e)
        => EditConnection((sender as FrameworkElement)?.Tag as ConnectionItem);

    private void CardRename_Click(object sender, RoutedEventArgs e)
        => RenameConnection((sender as FrameworkElement)?.Tag as ConnectionItem);

    private void ContextConnectTab_Click(object sender, RoutedEventArgs e)
        => LaunchConnection(GetConnectionFromContextMenu(sender), false);

    private void ContextConnectFullscreen_Click(object sender, RoutedEventArgs e)
        => LaunchConnection(GetConnectionFromContextMenu(sender), true);

    private void ContextEdit_Click(object sender, RoutedEventArgs e)
        => EditConnection(GetConnectionFromContextMenu(sender));

    private void ContextRename_Click(object sender, RoutedEventArgs e)
        => RenameConnection(GetConnectionFromContextMenu(sender));

    private void ContextDelete_Click(object sender, RoutedEventArgs e)
        => DeleteConnection(GetConnectionFromContextMenu(sender));

    private void TableOrList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on a row counts: not on headers, scrollbars, empty space, or a row's own
        // buttons (which already act on the first click).
        if (e.OriginalSource is not DependencyObject source) return;
        bool onRow = FindAncestor<DataGridRow>(source) != null || FindAncestor<ListBoxItem>(source) != null;
        if (!onRow || FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) != null) return;

        LaunchConnection(GetSelectedConnection());
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null && element is not T)
        {
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element); // e.g. a Run inside a TextBlock
        }
        return element as T;
    }

    private void SelectedConnectTab_Click(object sender, RoutedEventArgs e)
        => LaunchConnection(GetSelectedConnection(), false);

    private void SelectedConnectFullscreen_Click(object sender, RoutedEventArgs e)
        => LaunchConnection(GetSelectedConnection(), true);

    private void SelectedEdit_Click(object sender, RoutedEventArgs e)
        => EditConnection(GetSelectedConnection());

    private void SelectedRename_Click(object sender, RoutedEventArgs e)
        => RenameConnection(GetSelectedConnection());

    private void SelectedDelete_Click(object sender, RoutedEventArgs e)
        => DeleteConnection(GetSelectedConnection());

    private void MainWindow_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F11 && WorkspaceTabs.SelectedItem is TabItem tab && tab.Tag is ISessionView)
        {
            e.Handled = true;
            ToggleFullscreen(tab);
        }
        else if (e.Key == Key.F2 && ReferenceEquals(WorkspaceTabs.SelectedItem, ManagerTab))
        {
            var selectedConn = GetSelectedConnection();
            if (selectedConn != null)
            {
                e.Handled = true;
                RenameConnection(selectedConn);
            }
            else if (GetSelectedUserFolder() != null)
            {
                e.Handled = true;
                RenameFolder_Click(sender, e);
            }
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        foreach (var tab in WorkspaceTabs.Items.OfType<TabItem>().ToList())
        {
            if (tab.Tag is ISessionView sv)
            {
                sv.Disconnect();
                sv.Dispose();
            }
        }
    }

    #endregion
}
