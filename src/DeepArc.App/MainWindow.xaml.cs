using static DeepArc.Core.Localization.TextCatalog;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeepArc.App.ViewModels;

namespace DeepArc.App;

public partial class MainWindow : Window
{
    private const uint SpiGetWorkArea = 0x0030;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref Rect workArea, uint winIni);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    public MainWindow()
    {
        InitializeComponent();
        Appearance.Attach(this);
        UpdateThemeButton();
        Loaded += OnLoaded;
        Closing += (_, e) => e.Cancel = ViewModel.IsWritingArchive;
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void OnOpenAssociationSettings(object sender, RoutedEventArgs e) => App.OpenAssociationSettings();

    private void OnChooseLanguage(object sender, RoutedEventArgs e)
    {
        var menu = LanguageButton.ContextMenu;
        foreach (MenuItem item in menu.Items)
            item.IsChecked = Equals(item.Tag, LanguageSettings.Current);
        menu.PlacementTarget = LanguageButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnSelectLanguage(object sender, RoutedEventArgs e)
    {
        if (((MenuItem)sender).Tag is not string language || language == LanguageSettings.Current || ViewModel.IsBusy)
            return;
        if (MessageBox.Show(this, T("LanguageRestart"), T("Language"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        if (!LanguageSettings.Save(language))
        {
            MessageBox.Show(this, T("RestartFailed"), T("Language"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException();
            var start = new ProcessStartInfo(processPath);
            if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            if (ViewModel.ArchivePath is { } archive)
                start.ArgumentList.Add(archive);
            using var restarted = Process.Start(start) ?? throw new InvalidOperationException();
            Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            MessageBox.Show(this, T("RestartFailed"), T("Language"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        Appearance.Toggle();
        UpdateThemeButton();
    }

    private void UpdateThemeButton() => ThemeToggle.Content = Appearance.IsDark ? T("ThemeLight") : T("ThemeDark");

    private void OnShowDeveloperMark(object sender, RoutedEventArgs e)
    {
        var logo = new BitmapImage();
        logo.BeginInit();
        logo.UriSource = new Uri("pack://application:,,,/Assets/developer-mark-original.png");
        logo.DecodePixelWidth = 416;
        logo.EndInit();
        var content = new StackPanel { Margin = new Thickness(28) };
        content.Children.Add(new Image
        {
            Source = logo, Width = 208, Height = 208,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
            Clip = new RectangleGeometry(new System.Windows.Rect(0, 0, 208, 208), 12, 12),
        });
        content.Children.Add(new TextBlock
        {
            Text = T("Product"),
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var credit = new TextBlock
        {
            Text = T("Credit"),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        credit.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryInk");
        content.Children.Add(credit);

        var about = new Window
        {
            Title = T("AboutTitle"), Owner = this, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 300, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Icon = Icon, Content = content,
        };
        Appearance.Attach(about);
        about.ShowDialog();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        FitToDesktop();

        string[] args = Environment.GetCommandLineArgs();
        if (args.Length < 2) return;

        string candidate = args[1].Trim('"');
        if (File.Exists(candidate))
            ViewModel.OpenArchive(candidate);
    }

    /// <summary>
    /// Keeps the window inside the visible desktop.
    ///
    /// This matters on high-DPI laptops and small screens: the XAML size is in
    /// device-independent pixels, and at 150% scaling a 1280x720 panel is only about
    /// 853x480 DIP. A 1160-DIP window then renders 1740 physical pixels wide and the
    /// preview pane ends up entirely off-screen. SystemParameters.WorkArea reports
    /// physical pixels here, so we convert with the window's own DPI scale.
    /// </summary>
    private void FitToDesktop()
    {
        try
        {
            var area = new Rect();
            if (!SystemParametersInfo(SpiGetWorkArea, 0, ref area, 0)) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
            double scaleY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

            // Two independent sources, and we take the smaller one. On some virtualised
            // and multi-monitor setups SPI_GETWORKAREA reports a work area larger than the
            // actual screen, and WPF's own figures can disagree with it; trusting either
            // alone can leave the window hanging off the edge.
            double availableWidth = Math.Min((area.Right - area.Left) / scaleX, SystemParameters.WorkArea.Width);
            double availableHeight = Math.Min((area.Bottom - area.Top) / scaleY, SystemParameters.WorkArea.Height);

            if (Width > availableWidth - 16)
                Width = Math.Max(MinWidth, availableWidth - 24);

            if (Height > availableHeight - 16)
                Height = Math.Max(MinHeight, availableHeight - 24);

            Left = Math.Max(area.Left / scaleX, 0) + 8;
            Top = Math.Max(area.Top / scaleY, 0) + 8;
        }
        catch
        {
            // Never let cosmetic sizing stop the app from opening.
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box) ViewModel.Password = box.Password;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool canOpen = e.Data.GetDataPresent(DataFormats.FileDrop) && ViewModel.IsIdle;
        e.Effects = canOpen ? DragDropEffects.Copy : DragDropEffects.None;
        if (canOpen && !ViewModel.HasArchive)
        {
            DropArea.Background = (Brush)FindResource("AccentSoft");
            DropArea.BorderBrush = (Brush)FindResource("Accent");
        }
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => ResetDropArea();

    private void ResetDropArea()
    {
        DropArea.ClearValue(Border.BackgroundProperty);
        DropArea.ClearValue(Border.BorderBrushProperty);
    }

    private void OnListPaneSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ModifiedColumn.Visibility = e.NewSize.Width >= 542 ? Visibility.Visible : Visibility.Collapsed;
        RiskColumn.Visibility = e.NewSize.Width >= 625 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Double-clicking a folder row steps into it.</summary>
    private void OnEntryDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // ignore double-clicks on the header/padding, not on a row
        if (sender is DataGrid grid && grid.SelectedItem is not null && !IsWithinCell(e.OriginalSource as DependencyObject))
            return;

        ViewModel.ActivateSelected();
    }

    /// <summary>Enter opens the selected folder, or previews the selected file.</summary>
    private void OnEntryKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;

        ViewModel.ActivateSelected();
        e.Handled = true;
    }

    /// <summary>Ctrl + wheel zooms the preview image, the way every other image viewer behaves.</summary>
    private void OnPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;

        ViewModel.PreviewZoom *= e.Delta > 0 ? 1.15 : 1 / 1.15;
        e.Handled = true;
    }

    private static bool IsWithinCell(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is DataGridCell) return true;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        ResetDropArea();
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        ViewModel.OpenArchive(files[0]);
    }
}
