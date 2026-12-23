using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace HWWidgetNext.Setup;

/// <summary>
/// Installazione per-utente senza elevazione. Payload incorporato verificato con SHA-256,
/// scrittura atomica, nessuna copia di segreti, nessun flag silenzioso distruttivo.
/// </summary>
internal static class Installer
{
    public const string AppName = "HW Widget Next";
    public const string RunValue = "HWWidgetNext";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\HWWidgetNext";
    private const string PayloadResource = "HWWidgetNext.exe";
    private const string HashResource = "HWWidgetNext.sha256";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const uint MoveFileDelayUntilReboot = 0x4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? newName, uint flags);

    public static string TargetDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HWWidgetNext");
    public static string TargetExe => Path.Combine(TargetDir, "HWWidgetNext.exe");
    public static string SetupCopy => Path.Combine(TargetDir, "HWWidgetNextSetup.exe");
    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HWWidgetNext");
    public static string DesktopLink => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "HW Widget Next.lnk");
    public static string StartMenuLink => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "HW Widget Next.lnk");

    public static bool Installed => File.Exists(TargetExe);

    public static (string Version, string Sha256, long Size) VerifyPayload()
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource)
            ?? throw new InvalidOperationException("Payload applicazione mancante nell'installer.");
        using var hashStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(HashResource)
            ?? throw new InvalidOperationException("Hash del payload mancante: installer non valido.");
        using var reader = new StreamReader(hashStream, Encoding.UTF8);
        string expected = (reader.ReadToEnd().Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "").ToLowerInvariant();
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("Hash del payload non valido.");
        using var sha = SHA256.Create();
        byte[] digest = sha.ComputeHash(payload);
        string actual = Convert.ToHexString(digest).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual)))
            throw new InvalidDataException("Integrità del payload non verificata: installazione annullata.");
        return (PayloadVersion(), actual, payload.Length);
    }

    private static string PayloadVersion()
    {
        try
        {
            using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource);
            if (payload == null) return "2.0.0";
            // Il payload single-file non è un PE gestito leggibile: la versione arriva dal nome
            // della risorsa incorporata? No: la leggiamo dall'assembly Setup (stessa release).
            return typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";
        }
        catch { return "2.0.0"; }
    }

    public static bool StartupEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(RunValue) is string s && s.Length > 0;
            }
            catch { return false; }
        }
    }

    public static void Install(bool startup, bool desktop, out string report)
    {
        var (version, sha, size) = VerifyPayload();
        Directory.CreateDirectory(TargetDir);

        byte[] appBytes;
        using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource)!)
        {
            appBytes = new byte[src.Length];
            int read = 0;
            while (read < appBytes.Length)
            {
                int n = src.Read(appBytes, read, appBytes.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read != appBytes.Length) throw new IOException("Payload incompleto.");
        }

        string newExeTemp = Path.Combine(TargetDir, "." + Guid.NewGuid().ToString("N")[..10] + ".new");
        string backup = Path.Combine(TargetDir, "HWWidgetNext.exe.previous");
        try
        {
            WriteExclusiveDurable(newExeTemp, appBytes);
            if (File.Exists(TargetExe))
            {
                try { File.Delete(backup); } catch { }
                File.Replace(newExeTemp, TargetExe, backup, ignoreMetadataErrors: true);
            }
            else File.Move(newExeTemp, TargetExe);
            // Copia dell'installer per la disinstallazione, anch'essa atomica.
            string setupTemp = Path.Combine(TargetDir, "." + Guid.NewGuid().ToString("N")[..10] + ".setup");
            try
            {
                File.Copy(Environment.ProcessPath!, setupTemp, overwrite: false);
                if (File.Exists(SetupCopy)) File.Replace(setupTemp, SetupCopy, null, ignoreMetadataErrors: true);
                else File.Move(setupTemp, SetupCopy);
            }
            finally { try { if (File.Exists(setupTemp)) File.Delete(setupTemp); } catch { } }
        }
        catch
        {
            try { if (File.Exists(newExeTemp)) File.Delete(newExeTemp); } catch { }
            if (!File.Exists(TargetExe) && File.Exists(backup))
            {
                try { File.Move(backup, TargetExe); } catch { }
            }
            throw;
        }
        finally { try { if (File.Exists(backup)) File.Delete(backup); } catch { } }

        ShellLink.Create(StartMenuLink, TargetExe, TargetDir, "HW Widget Next — monitor di sistema in stile acrylic");
        if (desktop) ShellLink.Create(DesktopLink, TargetExe, TargetDir, "HW Widget Next — monitor di sistema in stile acrylic");
        else TryDelete(DesktopLink);

        using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (startup) key?.SetValue(RunValue, "\"" + TargetExe + "\"", RegistryValueKind.String);
            else key?.DeleteValue(RunValue, false);
        }
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key?.SetValue("DisplayName", AppName);
            key?.SetValue("DisplayVersion", version);
            key?.SetValue("Publisher", "HW Widget Next");
            key?.SetValue("DisplayIcon", TargetExe);
            key?.SetValue("InstallLocation", TargetDir);
            key?.SetValue("UninstallString", "\"" + SetupCopy + "\" --uninstall");
            key?.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key?.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key?.SetValue("EstimatedSize", (int)(new FileInfo(TargetExe).Length / 1024), RegistryValueKind.DWord);
        }
        report = $"Installato in {TargetDir} · versione {version} · SHA-256 verificato ({size / 1048576.0:0.0} MB)" +
                 (startup ? " · avvio con Windows attivo" : "") + (desktop ? " · collegamento sul desktop" : "");
    }

    private static void WriteExclusiveDurable(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192,
            FileOptions.WriteThrough | FileOptions.SequentialScan);
        fs.Write(bytes);
        fs.Flush(flushToDisk: true);
    }

    public static void Update(int? waitPid = null)
    {
        if (!Installed)
            throw new InvalidOperationException("HW Widget Next non risulta installato in " + TargetDir);
        WaitForOldInstance(waitPid);
        bool hadStartup = StartupEnabled;
        bool hadDesktop = File.Exists(DesktopLink);
        Install(hadStartup, hadDesktop, out _);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = TargetExe, WorkingDirectory = TargetDir, UseShellExecute = true });
        }
        catch { }
    }

    private static void WaitForOldInstance(int? waitPid)
    {
        if (waitPid is int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (string.Equals(SafePath(p), TargetExe, StringComparison.OrdinalIgnoreCase))
                    p.WaitForExit(12000);
            }
            catch { }
        }
        foreach (var p in MatchingAppProcesses())
        {
            try { p.WaitForExit(4000); } catch { }
            if (!p.HasExited)
                throw new InvalidOperationException("Chiudi HW Widget Next prima di aggiornare.");
        }
    }

    private static IEnumerable<Process> MatchingAppProcesses()
    {
        foreach (var name in new[] { "HWWidgetNext" })
        {
            Process[] list;
            try { list = Process.GetProcessesByName(name); } catch { continue; }
            foreach (var p in list)
            {
                bool mine = false;
                try { mine = string.Equals(SafePath(p), TargetExe, StringComparison.OrdinalIgnoreCase); } catch { }
                if (mine) yield return p;
                else p.Dispose();
            }
        }
    }

    private static string SafePath(Process p)
    {
        try { return p.MainModule?.FileName ?? ""; } catch { return ""; }
    }

    /// <summary>La disinstallazione lascia le impostazioni widget ma elimina i segreti e i download.</summary>
    public static void Uninstall(bool interactive)
    {
        if (!Installed && !Directory.Exists(TargetDir))
        {
            if (interactive)
                System.Windows.MessageBox.Show("HW Widget Next non risulta installato.", AppName,
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        if (interactive)
        {
            var answer = System.Windows.MessageBox.Show(
                "Rimuovere HW Widget Next da questo PC?\n\n" +
                "Verranno chiusi i widget, rimossi i file applicativi, i collegamenti, l'avvio automatico " +
                "e i segreti salvati (secrets.dat).\n\n" +
                "Le impostazioni dei widget restano in:\n" + DataDir + "\n" +
                "Puoi eliminarle manualmente in seguito.",
                "Disinstalla HW Widget Next", System.Windows.MessageBoxButton.OKCancel,
                System.Windows.MessageBoxImage.Question);
            if (answer != System.Windows.MessageBoxResult.OK) return;
        }

        foreach (var p in MatchingAppProcesses().ToList())
        {
            try { p.Kill(); p.WaitForExit(4000); } catch { }
            finally { p.Dispose(); }
        }
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue(RunValue) is string value && value.Contains("HWWidgetNext", StringComparison.OrdinalIgnoreCase))
                run.DeleteValue(RunValue, false);
        }
        catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); } catch { }
        TryDelete(DesktopLink);
        TryDelete(StartMenuLink);

        // Segreti: sovrascrittura e cancellazione; nessun backup o profilo browser da rimuovere.
        TryShred(Path.Combine(DataDir, "secrets.dat"));
        TryDelete(Path.Combine(DataDir, "secrets.dat.tmp"));
        TryDeleteDirectory(Path.Combine(DataDir, "updates"));

        bool complete = true;
        bool setupDeferred = false;
        try
        {
            foreach (var f in Directory.Exists(TargetDir) ? Directory.GetFiles(TargetDir) : Array.Empty<string>())
            {
                if (string.Equals(f, SetupCopy, StringComparison.OrdinalIgnoreCase))
                {
                    MoveFileEx(f, null, MoveFileDelayUntilReboot);
                    setupDeferred = true;
                    continue;
                }
                TryDelete(f);
                if (File.Exists(f)) complete = false;
            }
            if (Directory.Exists(TargetDir) && !Directory.EnumerateFileSystemEntries(TargetDir).Any())
                Directory.Delete(TargetDir);
            MoveFileEx(TargetDir, null, MoveFileDelayUntilReboot);
        }
        catch { complete = false; }

        if (interactive)
        {
            string tail = setupDeferred
                ? "\n\nIl file dell'installer in esecuzione verrà eliminato automaticamente al prossimo riavvio."
                : "";
            System.Windows.MessageBox.Show(
                complete
                    ? "HW Widget Next rimosso." + tail + "\n\nLe impostazioni dei widget restano in:\n" + DataDir
                    : "Rimozione parziale: alcuni file verranno eliminati al prossimo riavvio.\n\nImpostazioni in:\n" + DataDir,
                "Disinstalla HW Widget Next", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
    }

    private static void TryShred(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            long len = new FileInfo(path).Length;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var junk = new byte[Math.Min(8192, (int)Math.Max(1, len))];
                long left = len;
                while (left > 0)
                {
                    RandomNumberGenerator.Fill(junk);
                    int n = (int)Math.Min(junk.Length, left);
                    fs.Write(junk, 0, n);
                    left -= n;
                }
                fs.Flush(flushToDisk: true);
            }
        }
        catch { }
        TryDelete(path);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
