using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;

namespace HWWidgetNext.Tests;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = new CultureInfo("it-IT");
        CultureInfo.CurrentCulture = new CultureInfo("it-IT");
        if (Application.Current == null)
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        bool listOnly = args.Contains("--list", StringComparer.OrdinalIgnoreCase);
        string filter = "";
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--filter") filter = args[i + 1];

        var exported = typeof(Program).Assembly.GetTypes();
        var groups = exported
            .Where(t => t.IsClass && t.IsSealed &&
                        t.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null) != null)
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
        if (listOnly)
        {
            foreach (var g in groups) Console.WriteLine(g.Name);
            return 0;
        }

        Console.WriteLine($"HW Widget Next — test offline ({groups.Count} gruppi)");
        int failedGroups = 0;
        foreach (var g in groups)
        {
            if (filter.Length > 0 && !g.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            int beforeFailures = Check.Failed;
            int beforePassed = Check.Passed;
            Check.CurrentGroup = g.Name;
            Console.WriteLine($"== {g.Name} ==");
            try
            {
                g.GetMethod("Run")!.Invoke(null, null);
                if (Check.Failed > beforeFailures) failedGroups++;
            }
            catch (Exception ex)
            {
                failedGroups++;
                var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                Console.WriteLine($"  ECCEZIONE: {inner.GetType().Name}: {inner.Message}");
                if (Environment.GetEnvironmentVariable("HWWIDGET_TEST_TRACE") == "1") Console.WriteLine(inner);
            }
            Console.WriteLine($"  {Check.Passed - beforePassed} ok, {Check.Failed - beforeFailures} falliti");
        }
        Console.WriteLine();
        Console.WriteLine($"RISULTATO: {Check.Passed} verifiche superate, {Check.Failed} fallite, {failedGroups} gruppi con errori");
        if (Check.Failed > 0)
            foreach (var f in Check.FailureMessages) Console.WriteLine(" - " + f);
        return Check.Failed == 0 ? 0 : 1;
    }
}
