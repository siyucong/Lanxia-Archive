using System.Windows;

namespace DeepArc.App;

public partial class CompressionPasswordWindow : Window
{
    public CompressionPasswordWindow(string archiveName)
    {
        InitializeComponent();
        ArchiveName.Text = archiveName;
        ArchiveName.ToolTip = archiveName;
    }

    public string Password => PasswordInput.Password;

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        string confirmation = ConfirmationInput.Password;
        bool matches = Password == confirmation;
        CreateButton.IsEnabled = !string.IsNullOrWhiteSpace(Password) && matches;
        ValidationText.Text = confirmation.Length > 0 && !matches ? "两次输入的密码不一致。" : string.Empty;
    }

    private void OnCreate(object sender, RoutedEventArgs e) => DialogResult = true;
}
