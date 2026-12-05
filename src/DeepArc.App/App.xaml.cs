using static DeepArc.Core.Localization.TextCatalog;
using System.Windows;
using System.Windows.Threading;

namespace DeepArc.App;

public partial class App : Application
{
    public App() => LanguageSettings.Load();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Appearance.Load();
        DispatcherUnhandledException += OnUnhandledException;

        if (e.Args is ["--associations"])
        {
            OpenAssociationSettings();
            Shutdown();
            return;
        }

        if (e.Args.Length == 0 || !ShellCompression.IsCommand(e.Args[0]))
        {
            MainWindow = new MainWindow();
            MainWindow.Show();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (e.Args.Length != 2)
                throw new ArgumentException(T("OneFileOrFolder"));

            await ShellCompression.RunAsync(e.Args[0], e.Args[1]);
            Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, T("ShellErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static void OpenAssociationSettings()
    {
        const string settings = "ms-settings:defaultapps";
        const string appPage = settings + "?registeredAppUser=DeepArc";
        using var registrations = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications");
        string target = registrations?.GetValue("DeepArc") is string ? appPage : settings;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(T("AssociationFallback"), T("Associations"));
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            e.Exception.Message,
            T("UnexpectedError"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
    }
}
