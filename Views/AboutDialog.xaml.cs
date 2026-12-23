using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;
using RemoteDesktops.Services;

namespace RemoteDesktops.Views;

public partial class AboutDialog : Window
{
    private readonly Action<UpdateCheckResult>? _onResultUpdated;
    private readonly CancellationTokenSource _checkCts = new();
    private UpdateCheckResult? _currentResult;
    private bool _isChecking;

    public AboutDialog(UpdateCheckResult? initialResult = null, Action<UpdateCheckResult>? onResultUpdated = null)
    {
        InitializeComponent();

        _onResultUpdated = onResultUpdated;
        VersionText.Text = $"Version {UpdateChecker.FormatVersion(UpdateChecker.GetCurrentVersion())}";

        if (initialResult != null)
        {
            ApplyResult(initialResult);
        }
        else
        {
            Loaded += async (_, _) => await RunCheckAsync();
        }

        Closed += (_, _) =>
        {
            try { _checkCts.Cancel(); } catch { }
            _checkCts.Dispose();
        };
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        => await RunCheckAsync();

    private async Task RunCheckAsync()
    {
        if (_isChecking) return;
        _isChecking = true;

        CheckUpdatesBtn.IsEnabled = false;
        CheckUpdatesBtn.Content = "Checking...";
        UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary");
        UpdateStatusText.Text = "Checking GitHub Releases for updates...";

        try
        {
            UpdateCheckResult result = await UpdateChecker.CheckForUpdatesAsync(_checkCts.Token);
            if (_checkCts.IsCancellationRequested) return;

            ApplyResult(result);
            _onResultUpdated?.Invoke(result);
        }
        catch (OperationCanceledException)
        {
            // Dialog closed while request was in flight.
        }
        catch (Exception ex)
        {
            if (_checkCts.IsCancellationRequested) return;

            UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            UpdateStatusText.Text = $"Could not check for updates: {ex.Message}";
            DownloadMsiBtn.Visibility = Visibility.Collapsed;
            ReleaseNotesBox.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _isChecking = false;
            if (!_checkCts.IsCancellationRequested)
            {
                CheckUpdatesBtn.IsEnabled = true;
                CheckUpdatesBtn.Content = "Check for Updates";
            }
        }
    }

    private void ApplyResult(UpdateCheckResult result)
    {
        _currentResult = result;
        string currentStr = UpdateChecker.FormatVersion(result.CurrentVersion);
        string latestStr = UpdateChecker.FormatVersion(result.LatestVersion);

        if (result.IsUpdateAvailable)
        {
            string dateText = result.PublishedAt.HasValue
                ? $" (released {result.PublishedAt.Value.ToLocalTime():yyyy-MM-dd})"
                : string.Empty;

            UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            UpdateStatusText.Text = $"New version available: v{latestStr}{dateText} — you have v{currentStr}.";

            DownloadMsiBtn.Visibility = !string.IsNullOrEmpty(result.MsiDownloadUrl)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DownloadMsiBtn.ToolTip = result.MsiFileName != null
                ? $"Open {result.MsiFileName} download in your browser"
                : null;

            if (!string.IsNullOrWhiteSpace(result.ReleaseNotes))
            {
                ReleaseNotesBox.Text = result.ReleaseNotes;
                ReleaseNotesBox.Visibility = Visibility.Visible;
            }
            else
            {
                ReleaseNotesBox.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary");
            UpdateStatusText.Text = $"You are up to date (v{currentStr} is the latest release).";
            DownloadMsiBtn.Visibility = Visibility.Collapsed;
            ReleaseNotesBox.Visibility = Visibility.Collapsed;
        }
    }

    private void DownloadMsi_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(_currentResult?.MsiDownloadUrl);

    private void OpenReleases_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(_currentResult?.ReleaseUrl ?? UpdateChecker.ReleasesPageUrl);

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        OpenExternalUrl(e.Uri?.AbsoluteUri);
        e.Handled = true;
    }

    private void OpenExternalUrl(string? url)
    {
        if (!UpdateChecker.IsSafeHttpsUrl(url))
        {
            System.Windows.MessageBox.Show(this,
                "The link could not be opened because it is not a valid HTTPS URL.",
                "RemoteDesktops", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this,
                $"Could not open browser: {ex.Message}",
                "RemoteDesktops", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
