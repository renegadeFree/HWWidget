using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using HWWidgetNext.Services.Ai;

namespace HWWidgetNext.Services;

/// <summary>Limiti di scansione (valori predefiniti fissi; sovrascrivibili solo dai test).</summary>
public sealed record LocalCliScanLimits
{
    public int MaxFiles { get; init; } = LocalCliTokenScanner.DefaultMaxFiles;
    public int MaxBytesPerFile { get; init; } = LocalCliTokenScanner.DefaultMaxBytesPerFile;
    public int MaxDepth { get; init; } = LocalCliTokenScanner.DefaultMaxDepth;
    public int ClaudeMaxAgeDays { get; init; } = LocalCliTokenScanner.DefaultClaudeMaxAgeDays;
    public int CodexWeekDays { get; init; } = LocalCliTokenScanner.DefaultCodexWeekDays;
}

/// <summary>
/// Token totali dai log locali delle CLI, senza chiavi e senza rete.
/// - Codex: ~/.codex/sessions/**/*.jsonl → ultimo evento token_count.total_token_usage.total_tokens
///   (valore cumulativo della sessione); settimana = file con LastWriteTimeUtc ≥ adesso−7g.
/// - Claude: ~/.claude/projects/**/*.jsonl, solo file modificati negli ultimi 30 giorni →
///   somma di message.usage.{input,output,cache_creation_input,cache_read_input}_tokens
///   per i messaggi assistant.
/// Per ogni file si legge solo la coda (max 2 MB), solo *.jsonl, max 3000 file, profondità max 6,
/// niente reparse point (junction/symlink). Cache per path+lunghezza+mtime con potatura.
/// Nessun contenuto dei log viene conservato oltre ai numeri; nessuna eccezione verso l'esterno.
/// </summary>
public sealed class LocalCliTokenScanner
{
    public const int DefaultMaxFiles = 3000;
    public const int DefaultMaxBytesPerFile = 2 * 1024 * 1024;
    public const int DefaultMaxDepth = 6;
    public const int DefaultClaudeMaxAgeDays = 30;
    public const int DefaultCodexWeekDays = 7;

    private static readonly string[] ClaudeUsageFields =
    {
        "input_tokens",
        "output_tokens",
        "cache_creation_input_tokens",
        "cache_read_input_tokens",
    };

    private readonly object _gate = new();
    private readonly string? _profile;
    private readonly LocalCliScanLimits _limits;
    private readonly Dictionary<string, CodexCacheEntry> _codexCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ClaudeCacheEntry> _claudeCache = new(StringComparer.OrdinalIgnoreCase);

    public LocalCliTokenScanner(string? userProfileDirectory = null)
        : this(userProfileDirectory, null)
    {
    }

    public LocalCliTokenScanner(string? userProfileDirectory, LocalCliScanLimits? limits)
    {
        _profile = ResolveProfile(userProfileDirectory);
        var l = limits ?? new LocalCliScanLimits();
        _limits = new LocalCliScanLimits
        {
            MaxFiles = Math.Clamp(l.MaxFiles, 1, 100_000),
            MaxBytesPerFile = Math.Clamp(l.MaxBytesPerFile, 256, 16 * 1024 * 1024),
            MaxDepth = Math.Clamp(l.MaxDepth, 0, 32),
            ClaudeMaxAgeDays = Math.Clamp(l.ClaudeMaxAgeDays, 1, 3650),
            CodexWeekDays = Math.Clamp(l.CodexWeekDays, 1, 3650),
        };
    }

    public LocalCliScanLimits Limits => _limits;

    /// <summary>Numero di voci attualmente in cache (diagnostica/test).</summary>
    public int CachedEntries
    {
        get
        {
            lock (_gate) return _codexCache.Count + _claudeCache.Count;
        }
    }

    public (double CodexTotal, double CodexWeek, double ClaudeTotal) Scan()
    {
        lock (_gate)
        {
            double codexTotal = 0, codexWeek = 0, claudeTotal = 0;
            try
            {
                DateTime utcNow = DateTime.UtcNow;
                string profile = _profile ?? "";
                if (profile.Length > 0)
                {
                    // ---------------- Codex ----------------
                    try
                    {
                        string root = Path.Combine(profile, ".codex", "sessions");
                        var files = CollectFiles(root, claude: false, utcNow);
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        DateTime weekCutoff = utcNow.AddDays(-_limits.CodexWeekDays);
                        foreach (var fi in files)
                        {
                            string full = fi.FullName;
                            seen.Add(full);
                            try
                            {
                                if (!TryStat(full, out long length, out DateTime writeUtc)) continue;
                                if (!_codexCache.TryGetValue(full, out var hit) || hit.Length != length || hit.WriteUtc != writeUtc)
                                {
                                    double? tokens = ParseCodexTail(ReadTail(full, _limits.MaxBytesPerFile));
                                    hit = new CodexCacheEntry(length, writeUtc, tokens);
                                    _codexCache[full] = hit;
                                }
                                if (hit.Tokens is double value && double.IsFinite(value) && value >= 0)
                                {
                                    codexTotal += value;
                                    if (writeUtc >= weekCutoff) codexWeek += value;
                                }
                            }
                            catch
                            {
                                // Un file illeggibile non deve fermare la scansione.
                            }
                        }
                        PruneCache(_codexCache, seen);
                    }
                    catch
                    {
                        // Radice Codex non accessibile: si prosegue con Claude.
                    }

                    // ---------------- Claude ----------------
                    try
                    {
                        string root = Path.Combine(profile, ".claude", "projects");
                        var files = CollectFiles(root, claude: true, utcNow);
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var fi in files)
                        {
                            string full = fi.FullName;
                            seen.Add(full);
                            try
                            {
                                if (!TryStat(full, out long length, out DateTime writeUtc)) continue;
                                if (!_claudeCache.TryGetValue(full, out var hit) || hit.Length != length || hit.WriteUtc != writeUtc)
                                {
                                    double tokens = ParseClaudeTail(ReadTail(full, _limits.MaxBytesPerFile));
                                    hit = new ClaudeCacheEntry(length, writeUtc, tokens);
                                    _claudeCache[full] = hit;
                                }
                                if (double.IsFinite(hit.Tokens) && hit.Tokens > 0) claudeTotal += hit.Tokens;
                            }
                            catch
                            {
                                // Un file illeggibile non deve fermare la scansione.
                            }
                        }
                        PruneCache(_claudeCache, seen);
                    }
                    catch
                    {
                        // Radice Claude non accessibile.
                    }
                }
                else
                {
                    _codexCache.Clear();
                    _claudeCache.Clear();
                }
            }
            catch
            {
                // Migliore sforzo: si restituiscono i totali parziali già calcolati.
            }
            if (!double.IsFinite(codexTotal) || codexTotal < 0) codexTotal = 0;
            if (!double.IsFinite(codexWeek) || codexWeek < 0) codexWeek = 0;
            if (!double.IsFinite(claudeTotal) || claudeTotal < 0) claudeTotal = 0;
            return (codexTotal, codexWeek, claudeTotal);
        }
    }

    // ------------------------------------------------------------------ enumerazione limitata

    private List<FileInfo> CollectFiles(string root, bool claude, DateTime utcNow)
    {
        var result = new List<FileInfo>();
        try
        {
            if (root.Length == 0 || !Directory.Exists(root)) return result;
            DateTime cutoff = utcNow.AddDays(-_limits.ClaudeMaxAgeDays);
            var pending = new Stack<(string Dir, int Depth)>();
            pending.Push((root, 0));
            while (pending.Count > 0 && result.Count < _limits.MaxFiles)
            {
                var (dirPath, depth) = pending.Pop();
                FileSystemInfo[] entries;
                try
                {
                    var di = new DirectoryInfo(dirPath);
                    if (!di.Exists || IsReparse(di.Attributes)) continue;
                    entries = di.GetFileSystemInfos();
                }
                catch
                {
                    continue;
                }

                var files = new List<FileInfo>();
                var subdirs = new List<string>();
                foreach (var entry in entries)
                {
                    try
                    {
                        if (entry is DirectoryInfo sub)
                        {
                            if (depth < _limits.MaxDepth && !IsReparse(sub.Attributes)) subdirs.Add(sub.FullName);
                        }
                        else if (entry is FileInfo fi)
                        {
                            if (!fi.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) continue;
                            if (IsReparse(fi.Attributes)) continue;
                            if (fi.Length <= 0) continue;
                            if (claude && fi.LastWriteTimeUtc < cutoff) continue;
                            files.Add(fi);
                        }
                    }
                    catch
                    {
                        // Voce sparita o non leggibile: saltata.
                    }
                }
                try
                {
                    // Prima i file modificati più di recente, così il limite di 3000 privilegia i recenti.
                    files.Sort((a, b) =>
                    {
                        int byTime = b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                        return byTime != 0 ? byTime : string.CompareOrdinal(a.Name, b.Name);
                    });
                }
                catch
                {
                    // Ordine non disponibile: si tiene quello del filesystem.
                }
                foreach (var f in files)
                {
                    if (result.Count >= _limits.MaxFiles) break;
                    result.Add(f);
                }
                try { subdirs.Sort(StringComparer.Ordinal); } catch { }
                // Stack LIFO: i nomi più recenti (es. 2026/12/24) vengono visitati per primi.
                foreach (var sd in subdirs) pending.Push((sd, depth + 1));
            }
        }
        catch
        {
            // Si restituisce quanto raccolto.
        }
        return result;
    }

    private static bool IsReparse(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;

    private static bool TryStat(string path, out long length, out DateTime writeUtc)
    {
        length = 0;
        writeUtc = default;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || IsReparse(fi.Attributes)) return false;
            length = fi.Length;
            writeUtc = fi.LastWriteTimeUtc;
            return length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void PruneCache<T>(Dictionary<string, T> cache, HashSet<string> seen)
    {
        if (cache.Count == 0) return;
        var stale = new List<string>();
        foreach (var key in cache.Keys)
            if (!seen.Contains(key)) stale.Add(key);
        foreach (var key in stale) cache.Remove(key);
    }

    // ------------------------------------------------------------------ lettura coda e parsing

    /// <summary>Legge solo gli ultimi maxBytes del file; se parte a metà riga scarta la riga parziale.</summary>
    private static string? ReadTail(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                16 * 1024, FileOptions.SequentialScan);
            long length = fs.Length;
            if (length <= 0) return null;
            long start = Math.Max(0, length - maxBytes);
            bool partialStart = false;
            if (start > 0)
            {
                fs.Seek(start - 1, SeekOrigin.Begin);
                partialStart = fs.ReadByte() != '\n';
            }
            fs.Seek(start, SeekOrigin.Begin);
            long remaining = length - start;
            if (remaining <= 0) return null;
            if (remaining > int.MaxValue) remaining = int.MaxValue;
            var buffer = new byte[(int)remaining];
            int read = 0;
            while (read < buffer.Length)
            {
                int n = fs.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read == 0) return null;
            string text = Encoding.UTF8.GetString(buffer, 0, read);
            if (partialStart)
            {
                int newline = text.IndexOf('\n');
                if (newline < 0) return "";
                text = text[(newline + 1)..];
            }
            return text;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Ultimo total_token_usage.total_tokens dell'evento token_count nella coda del file.</summary>
    private static double? ParseCodexTail(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        double? found = null;
        try
        {
            using var reader = new StringReader(text);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0 || !line.Contains("\"token_count\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) continue;
                    if (payload.TryGetProperty("type", out var payloadType))
                    {
                        if (payloadType.ValueKind != JsonValueKind.String ||
                            !string.Equals(payloadType.GetString(), "token_count", StringComparison.Ordinal)) continue;
                    }
                    if (!payload.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) continue;
                    if (!info.TryGetProperty("total_token_usage", out var totalUsage) || totalUsage.ValueKind != JsonValueKind.Object) continue;
                    if (!JsonRead.TryNumber(totalUsage, "total_tokens", out double total)) continue;
                    if (!double.IsFinite(total) || total < 0) continue;
                    found = total;
                }
                catch
                {
                    // Riga non JSON o troncata: ignorata.
                }
            }
        }
        catch
        {
            // Nessun contenuto utilizzabile.
        }
        return found;
    }

    /// <summary>Somma input+output+cache_creation+cache_read dei messaggi assistant nella coda del file.</summary>
    private static double ParseClaudeTail(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        double total = 0;
        try
        {
            using var reader = new StringReader(text);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0 || !line.Contains("\"usage\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) continue;

                    bool assistant;
                    if (message.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String)
                        assistant = string.Equals(role.GetString(), "assistant", StringComparison.OrdinalIgnoreCase);
                    else if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
                        assistant = string.Equals(type.GetString(), "assistant", StringComparison.OrdinalIgnoreCase);
                    else
                        assistant = false;
                    if (!assistant) continue;

                    if (!message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) continue;
                    double sum = 0;
                    foreach (string field in ClaudeUsageFields)
                    {
                        if (JsonRead.TryNumber(usage, field, out double v) && double.IsFinite(v) && v > 0)
                            sum += v;
                    }
                    if (!double.IsFinite(sum)) continue;
                    double next = total + sum;
                    if (!double.IsFinite(next)) continue;
                    total = next;
                }
                catch
                {
                    // Riga non JSON o troncata: ignorata.
                }
            }
        }
        catch
        {
            // Nessun contenuto utilizzabile.
        }
        return total;
    }

    // ------------------------------------------------------------------ utilità

    private static string? ResolveProfile(string? userProfileDirectory)
    {
        try
        {
            string p = userProfileDirectory ?? "";
            if (p.Trim().Length == 0) p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(p)) return null;
            return Path.GetFullPath(p);
        }
        catch
        {
            return null;
        }
    }

    private readonly record struct CodexCacheEntry(long Length, DateTime WriteUtc, double? Tokens);
    private readonly record struct ClaudeCacheEntry(long Length, DateTime WriteUtc, double Tokens);
}
