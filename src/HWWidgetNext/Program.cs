using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using HWWidgetNext.Services;
using HWWidgetNext.Ui;

namespace HWWidgetNext;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int pid);

    [STAThread]
    private static int Main(string[] args)
    {
        bool console = args.Contains("--version", StringComparer.OrdinalIgnoreCase) ||
                       args.Contains("--help", StringComparer.OrdinalIgnoreCase) ||
                       args.Contains("--selftest", StringComparer.OrdinalIgnoreCase) ||
                       args.Contains("--import-legacy", StringComparer.OrdinalIgnoreCase);
        if (console && !Console.IsOutputRedirected)
            try { AttachConsole(-1); } catch { }

        if (args.Contains("--version", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"HW Widget Next {AppVersion.Text} (fork sicuro; .NET 10 LTS)");
            return 0;
        }
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("""
HW Widget Next — widget di monitoraggio per Windows 11

Uso:
  HWWidgetNext.exe [--hub] [--data-dir <cartella>]
  HWWidgetNext.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]
  HWWidgetNext.exe --version
  HWWidgetNext.exe --selftest      diagnostica offline, senza rete/registro/chiavi

Note:
  - dati e segreti: %LOCALAPPDATA%\\HWWidgetNext (nessuna condivisione con HWWidget)
  - --import-legacy copia SOLO i widget da %APPDATA%\\HWWidget; chiavi/token/WebView non vengono toccati
  - istanza singola per cartella dati; --hub apre l'Hub nell'istanza attiva
  - aggiornamenti automatici solo se la build include feed e chiave pubblica fidata
""");
            return 0;
        }
        if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            int code = OfflineSelfTest.Run(Console.Out);
            Console.Out.Flush();
            return code;
        }
        if (args.Contains("--import-legacy", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var importPaths = AppPaths.Resolve(args);
                string? legacyDir = null;
                int li = Array.FindIndex(args, a => a == "--legacy-dir");
                if (li >= 0 && li + 1 < args.Length) legacyDir = args[li + 1];
                var result = LegacyConfigImporter.Import(importPaths, legacyDir, args.Contains("--force", StringComparer.OrdinalIgnoreCase));
                foreach (var m in result.Messages) Console.WriteLine(m);
                Console.WriteLine($"Importazione completata: {result.Imported} widget, {result.Skipped} saltati. Dati in {importPaths.DataDir}");
                return result.Imported > 0 || result.Skipped == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Importazione non riuscita: " + ex.Message);
                return 2;
            }
        }

        AppPaths paths;
        try { paths = AppPaths.Resolve(args); }
        catch (Exception ex)
        {
            if (!Console.IsOutputRedirected) AttachConsole(-1);
            Console.Error.WriteLine("HW Widget Next: " + ex.Message);
            return 2;
        }

        string key = paths.InstanceKey;
        string mutexName = $@"Local\HWWidgetNext.{key}.Instance";
        string eventName = $@"Local\HWWidgetNext.{key}.ShowHub";
        using var showHubEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        using var mutex = new Mutex(initiallyOwned: true, mutexName, out bool first);
        if (!first)
        {
            try { showHubEvent.Set(); } catch { }
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            LogError(paths, e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) LogError(paths, ex);
        };

        var controller = new AppController(paths);
        try
        {
            controller.Start();
        }
        catch (Exception ex)
        {
            LogError(paths, ex);
            try { controller.Dispose(); } catch { }
            return 1;
        }

        var listener = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (!showHubEvent.WaitOne()) break;
                    app.Dispatcher.BeginInvoke(new Action(controller.ShowHub));
                }
                catch { break; }
            }
        }) { IsBackground = true, Name = "HWWidgetNext.ShowHub" };
        listener.Start();
        if (args.Contains("--hub", StringComparer.OrdinalIgnoreCase)) controller.ShowHub();
        try { app.Run(); }
        finally { try { controller.Dispose(); } catch { } }
        return 0;
    }

    /// <summary>Log minimale e locale per errori imprevisti; nessun segreto o corpo HTTP.</summary>
    private static void LogError(AppPaths paths, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(paths.ReportDir);
            string file = Path.Combine(paths.ReportDir, "error.log");
            if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024) File.Delete(file);
            File.AppendAllText(file,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex.GetType().FullName}: {ex.Message}\r\n{ex.StackTrace}\r\n\r\n");
        }
        catch { }
    }
}

internal static class AppVersion
{
    public static string Text
    {
        get
        {
            var v = typeof(AppVersion).Assembly.GetName().Version;
            return v == null ? "2.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
}
