using System.Windows;

namespace RemoteDesktops.Views;

public partial class PasswordPromptDialog : Window
{
    public string Password => PasswordInput.Password;

    public PasswordPromptDialog(string connectionName, string endpoint)
    {
        InitializeComponent();
        HeaderText.Text = $"Password for {connectionName}";
        SubText.Text = $"Target: {endpoint} (not saved on disk)";
        Loaded += (_, _) => PasswordInput.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
