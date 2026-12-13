using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;

namespace OwlAI.Installer;

public sealed record InstallOptions(
    string InstallDir,
    bool CreateDesktopShortcut = true,
    bool CreateStartMenuShortcut = true,
    bool RunAtStartup = false,
    bool RegisterWindowsApps = true);

public sealed record InstallResult(
    string InstallDir,
    string ExecutablePath,
    string UninstallerPath,
    long InstalledBytes,
    string? DesktopShortcutPath,
    string? StartMenuShortcutPath);

public static class InstallEngine
{
    public const string AppName = "Owl AI";
    public const string AppVersion = "1.0.0";
    public const string UninstallRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OwlAI";
    public const string RunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "OwlAI";

    public static string GetDefaultInstallDir()
    {
        string localPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs");
        return Path.Combine(localPrograms, "OwlAI");
    }

    public static Stream? OpenEmbeddedPayload()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceStream("OwlAI.Payload.zip");
    }

    public static bool IsAlreadyInstalled(out string? existingInstallDir)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistrySubKey);
            existingInstallDir = key?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(existingInstallDir) && Directory.Exists(existingInstallDir))
                return true;
        }
        catch
        {
        }

        string defaultDir = GetDefaultInstallDir();
        if (File.Exists(Path.Combine(defaultDir, "OwlAI.exe")))
        {
            existingInstallDir = defaultDir;
            return true;
        }

        existingInstallDir = null;
        return false;
    }

    public static InstallResult Install(
        Stream payloadZipStream,
        InstallOptions options,
        string? desktopFolderOverride = null,
        string? startMenuFolderOverride = null,
        Action<string>? onStatus = null)
    {
        if (string.IsNullOrWhiteSpace(options.InstallDir))
            throw new ArgumentException("Install directory is required.", nameof(options));

        onStatus?.Invoke("Stopping running Owl AI instances...");
        StopRunningOwlAi();

        string installDir = Path.GetFullPath(options.InstallDir);
        Directory.CreateDirectory(installDir);

        onStatus?.Invoke("Extracting application files...");
        long totalBytes = 0;
        using (var archive = new ZipArchive(payloadZipStream, ZipArchiveMode.Read, leaveOpen: true))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string destPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
                if (!destPath.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invalid zip entry path.");

                string? destParent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destParent))
                    Directory.CreateDirectory(destParent);

                entry.ExtractToFile(destPath, overwrite: true);
                totalBytes += entry.Length;
            }
        }

        string exePath = Path.Combine(installDir, "OwlAI.exe");
        string iconPath = File.Exists(exePath) ? exePath : string.Empty;

        // Copy installer/uninstaller binaries alongside the app so Windows Settings -> Apps can uninstall cleanly.
        onStatus?.Invoke("Installing uninstaller...");
        string uninstallerDir = Path.Combine(installDir, "Uninstall");
        Directory.CreateDirectory(uninstallerDir);
        string selfExe = Environment.ProcessPath ?? string.Empty;
        string? selfDir = Path.GetDirectoryName(selfExe);
        string uninstallerExe = Path.Combine(uninstallerDir, "OwlAI-Setup.exe");

        if (!string.IsNullOrEmpty(selfDir) && Directory.Exists(selfDir) && File.Exists(selfExe))
        {
            foreach (string file in Directory.GetFiles(selfDir))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.StartsWith("OwlAI-Setup", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(file, Path.Combine(uninstallerDir, fileName), overwrite: true);
                }
            }
        }

        string? desktopShortcutPath = null;
        if (options.CreateDesktopShortcut)
        {
            onStatus?.Invoke("Creating Desktop shortcut...");
            string desktopDir = desktopFolderOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            desktopShortcutPath = Path.Combine(desktopDir, $"{AppName}.lnk");
            ShortcutHelper.CreateShortcut(
                desktopShortcutPath,
                exePath,
                workingDirectory: installDir,
                description: "Stealth AI Meeting & Interview Copilot",
                iconPath: iconPath);
        }

        string? startMenuShortcutPath = null;
        if (options.CreateStartMenuShortcut)
        {
            onStatus?.Invoke("Creating Start Menu shortcuts...");
            string startPrograms = startMenuFolderOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string appStartFolder = Path.Combine(startPrograms, AppName);
            startMenuShortcutPath = Path.Combine(appStartFolder, $"{AppName}.lnk");
            ShortcutHelper.CreateShortcut(
                startMenuShortcutPath,
                exePath,
                workingDirectory: installDir,
                description: "Stealth AI Meeting & Interview Copilot",
                iconPath: iconPath);

            if (File.Exists(uninstallerExe))
            {
                ShortcutHelper.CreateShortcut(
                    Path.Combine(appStartFolder, $"Uninstall {AppName}.lnk"),
                    uninstallerExe,
                    arguments: $"--uninstall --install-dir \"{installDir}\"",
                    workingDirectory: uninstallerDir,
                    description: $"Uninstall {AppName}",
                    iconPath: iconPath);
            }
        }

        if (options.RegisterWindowsApps)
        {
            onStatus?.Invoke("Registering in Windows Installed Apps...");
            RegisterUninstallEntry(installDir, exePath, uninstallerExe, totalBytes);
            UpdateStartupRegistry(exePath, options.RunAtStartup);
        }

        onStatus?.Invoke("Installation complete.");
        return new InstallResult(installDir, exePath, uninstallerExe, totalBytes, desktopShortcutPath, startMenuShortcutPath);
    }

    public static void Uninstall(
        string installDir,
        bool removeUserSettings,
        string? desktopFolderOverride = null,
        string? startMenuFolderOverride = null,
        bool modifyRegistry = true,
        Action<string>? onStatus = null)
    {
        onStatus?.Invoke("Stopping Owl AI...");
        StopRunningOwlAi();

        string desktopDir = desktopFolderOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string desktopLnk = Path.Combine(desktopDir, $"{AppName}.lnk");
        if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

        string startPrograms = startMenuFolderOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        string startFolder = Path.Combine(startPrograms, AppName);
        if (Directory.Exists(startFolder)) Directory.Delete(startFolder, recursive: true);

        if (modifyRegistry)
        {
            onStatus?.Invoke("Removing Windows registry entries...");
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistrySubKey, throwOnMissingSubKey: false);
            }
            catch
            {
            }

            try
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(RunRegistrySubKey, writable: true);
                runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            catch
            {
            }
        }

        if (removeUserSettings)
        {
            string userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OwlAI");
            if (Directory.Exists(userDataDir))
                Directory.Delete(userDataDir, recursive: true);
        }

        if (Directory.Exists(installDir))
        {
            onStatus?.Invoke("Removing installed files...");
            string selfExe = Environment.ProcessPath ?? string.Empty;
            bool runningInsideInstallDir = !string.IsNullOrEmpty(selfExe) &&
                Path.GetFullPath(selfExe).StartsWith(Path.GetFullPath(installDir), StringComparison.OrdinalIgnoreCase);

            if (runningInsideInstallDir)
            {
                // Schedule folder cleanup right after uninstaller exits.
                var psi = new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{installDir}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                Process.Start(psi);
            }
            else
            {
                Directory.Delete(installDir, recursive: true);
            }
        }

        onStatus?.Invoke("Uninstall complete.");
    }

    private static void RegisterUninstallEntry(string installDir, string exePath, string uninstallerExe, long totalBytes)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegistrySubKey);
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", "Owl AI");
        key.SetValue("DisplayIcon", exePath);
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall --install-dir \"{installDir}\"");
        key.SetValue("QuietUninstallString", $"\"{uninstallerExe}\" --uninstall --silent --install-dir \"{installDir}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", Math.Max(1, (int)(totalBytes / 1024)), RegistryValueKind.DWord);
    }

    private static void UpdateStartupRegistry(string exePath, bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunRegistrySubKey, writable: true);
        if (key is null) return;

        if (enabled)
            key.SetValue(RunValueName, $"\"{exePath}\"");
        else
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
    }

    private static void StopRunningOwlAi()
    {
        foreach (var proc in Process.GetProcessesByName("OwlAI"))
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.CloseMainWindow();
                    if (!proc.WaitForExit(1500))
                        proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }
    }
}

