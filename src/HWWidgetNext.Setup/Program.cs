using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace HWWidgetNext.Setup;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int pid);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--verify", StringComparer.OrdinalIgnoreCase))
        {
            AttachConsole(-1);
            try
            {
                var (version, sha, size) = Installer.VerifyPayload();
                Console.WriteLine($"Payload HW Widget Next {version} · {size} byte · SHA-256 {sha} · OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Verifica fallita: " + ex.Message);
                return 1;
            }
        }

        if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            Installer.Uninstall(interactive: true);
            return 0;
        }

        if (args.Contains("--update", StringComparer.OrdinalIgnoreCase))
        {
            int? pid = null;
            int idx = Array.FindIndex(args, a => string.Equals(a, "--wait-pid", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out int parsed)) pid = parsed;
            try
            {
                Installer.Update(pid);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Aggiornamento non riuscito:\n" + ex.Message, "HW Widget Next",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new SetupWindow());
        return 0;
    }
}
