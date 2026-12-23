using System;
using System.Collections.Generic;
using System.Globalization;

namespace HWWidgetNext.Tests;

/// <summary>Micro-runner senza dipendenze: i gruppi di test sono classi statiche con Run().</summary>
public static class Check
{
    private static readonly List<string> Failures = new();
    public static int Passed { get; private set; }
    public static int Failed => Failures.Count;
    public static IReadOnlyList<string> FailureMessages => Failures;
    public static string CurrentGroup = "";

    public static void That(bool condition, string message)
    {
        if (condition) { Passed++; return; }
        Failures.Add($"[{CurrentGroup}] {message}");
        Console.WriteLine($"  FALLITO: {message}");
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual)) { Passed++; return; }
        string msg = $"{message}: atteso <{expected}>, ottenuto <{actual}>";
        Failures.Add($"[{CurrentGroup}] {msg}");
        Console.WriteLine($"  FALLITO: {msg}");
    }

    public static void Near(double expected, double actual, double tolerance, string message)
    {
        if (double.IsFinite(actual) && Math.Abs(expected - actual) <= tolerance) { Passed++; return; }
        string msg = FormattableString.Invariant($"{message}: atteso {expected} ± {tolerance}, ottenuto {actual}");
        Failures.Add($"[{CurrentGroup}] {msg}");
        Console.WriteLine($"  FALLITO: {msg}");
    }

    public static void Throws<TException>(Action action, string message) where TException : Exception
    {
        try { action(); }
        catch (TException) { Passed++; return; }
        catch (Exception ex)
        {
            string msg = $"{message}: atteso {typeof(TException).Name}, ottenuto {ex.GetType().Name}";
            Failures.Add($"[{CurrentGroup}] {msg}");
            Console.WriteLine($"  FALLITO: {msg}");
            return;
        }
        string m2 = $"{message}: nessuna eccezione";
        Failures.Add($"[{CurrentGroup}] {m2}");
        Console.WriteLine($"  FALLITO: {m2}");
    }

    public static void Reset()
    {
        Failures.Clear();
        Passed = 0;
    }
}
