using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace OwlAI.Installer;

public partial class MainWindow : Window
{
    private bool _isUninstallMode;
    private bool _finished;
    private string? _installedExePath;

    public MainWindow(bool isUninstallMode, string? customInstallDir)
    {
        InitializeComponent();
        _isUninstallMode = isUninstallMode;

        bool alreadyInstalled = InstallEngine.IsAlreadyInstalled(out string? existingDir);
        string targetDir = !string.IsNullOrWhiteSpace(customInstallDir)
            ? customInstallDir
            : existingDir ?? InstallEngine.GetDefaultInstallDir();

        InstallDirBox.Text = targetDir;

        if (_isUninstallMode)
        {
            ShowUninstallMode(targetDir);
        }
        else if (alreadyInstalled)
        {
            TitleText.Text = "Update or Repair Owl AI";
            PrimaryButton.Content = "Update Owl AI";
            SwitchToUninstallButton.Visibility = Visibility.Visible;
            StatusText.Text = $"Existing installation found at {targetDir}";
        }
    }

    private void ShowUninstallMode(string targetDir)
    {
        _isUninstallMode = true;
        TitleText.Text = "Uninstall Owl AI";
        SubtitleText.Text = "Remove Owl AI from Windows";
        InstallPanel.Visibility = Visibility.Collapsed;
        UninstallPanel.Visibility = Visibility.Visible;
        UninstallPathText.Text = $"Install folder: {targetDir}";
        SwitchToUninstallButton.Visibility = Visibility.Collapsed;
        PrimaryButton.Content = "Uninstall";
        PrimaryButton.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        PrimaryButton.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        StatusText.Text = "Click Uninstall to remove Owl AI.";
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose Owl AI Installation Folder",
            InitialDirectory = Directory.Exists(InstallDirBox.Text)
                ? InstallDirBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };

        if (dialog.ShowDialog() == true)
        {
            InstallDirBox.Text = Path.Combine(dialog.FolderName, "OwlAI");
        }
    }

    private void SwitchToUninstallButton_Click(object sender, RoutedEventArgs e)
        => ShowUninstallMode(InstallDirBox.Text.Trim());

    private async void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            if (!_isUninstallMode && LaunchAfterCheck.IsChecked == true && !string.IsNullOrEmpty(_installedExePath) && File.Exists(_installedExePath))
            {
                Process.Start(new ProcessStartInfo(_installedExePath) { UseShellExecute = true });
            }
            Close();
            return;
        }

        PrimaryButton.IsEnabled = false;
        InstallProgress.Visibility = Visibility.Visible;
        InstallProgress.IsIndeterminate = true;

        try
        {
            if (_isUninstallMode)
            {
                string dir = InstallDirBox.Text.Trim();
                bool removeUserData = RemoveSettingsCheck.IsChecked == true;
                await Task.Run(() =>
                {
                    InstallEngine.Uninstall(
                        dir,
                        removeUserData,
                        onStatus: msg => Dispatcher.BeginInvoke(() => StatusText.Text = msg));
                });

                InstallProgress.IsIndeterminate = false;
                InstallProgress.Value = 100;
                StatusText.Foreground = (Brush)FindResource("AccentGreen");
                StatusText.Text = "Owl AI has been uninstalled.";
                PrimaryButton.Content = "Finish";
                PrimaryButton.Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
                PrimaryButton.BorderBrush = new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA));
                _finished = true;
            }
            else
            {
                var options = new InstallOptions(
                    InstallDirBox.Text.Trim(),
                    DesktopShortcutCheck.IsChecked == true,
                    StartMenuShortcutCheck.IsChecked == true,
                    StartupCheck.IsChecked == true);

                var result = await Task.Run(() =>
                {
                    using var payload = InstallEngine.OpenEmbeddedPayload()
                        ?? throw new InvalidOperationException("Embedded OwlAI payload was not found inside the installer.");
                    return InstallEngine.Install(
                        payload,
                        options,
                        onStatus: msg => Dispatcher.BeginInvoke(() => StatusText.Text = msg));
                });

                _installedExePath = result.ExecutablePath;
                InstallProgress.IsIndeterminate = false;
                InstallProgress.Value = 100;
                StatusText.Foreground = (Brush)FindResource("AccentGreen");
                StatusText.Text = $"Installed cleanly to {result.InstallDir}. Added to Windows Installed Apps & Start Menu.";
                PrimaryButton.Content = LaunchAfterCheck.IsChecked == true ? "Finish & Launch" : "Finish";
                _finished = true;
            }
        }
        catch (Exception ex)
        {
            InstallProgress.IsIndeterminate = false;
            StatusText.Foreground = (Brush)FindResource("AccentRed");
            StatusText.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            PrimaryButton.IsEnabled = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}

