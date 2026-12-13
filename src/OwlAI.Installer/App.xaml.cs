using System.IO;
using System.Windows;

namespace OwlAI.Installer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isUninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        bool isSilent = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        string? customDir = GetArgValue(e.Args, "--install-dir");

        if (isSilent)
        {
            try
            {
                if (isUninstall)
                {
                    string dir = customDir ?? InstallEngine.GetDefaultInstallDir();
                    InstallEngine.Uninstall(dir, removeUserSettings: false);
                }
                else
                {
                    using var payload = InstallEngine.OpenEmbeddedPayload()
                        ?? throw new InvalidOperationException("Embedded OwlAI payload not found.");
                    string dir = customDir ?? InstallEngine.GetDefaultInstallDir();
                    InstallEngine.Install(payload, new InstallOptions(dir));
                }
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        var win = new MainWindow(isUninstall, customDir);
        MainWindow = win;
        win.Show();
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}

