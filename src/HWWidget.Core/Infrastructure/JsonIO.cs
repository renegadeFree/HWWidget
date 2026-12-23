using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HWWidgetNext.Infrastructure;

public static class Serialize
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? FromJson<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Options); }
        catch { return null; }
    }
}

public static class AtomicFile
{
    public static byte[] ReadAllBytesLimited(string path, int maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("File non trovato", path);
        if (info.Length > maxBytes) throw new InvalidDataException($"File troppo grande ({info.Length} byte)");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        if (fs.Length > maxBytes) throw new InvalidDataException("File troppo grande");
        var data = new byte[fs.Length];
        int read = 0;
        while (read < data.Length)
        {
            int n = fs.Read(data, read, data.Length - read);
            if (n <= 0) break;
            read += n;
        }
        return read == data.Length ? data : data[..read];
    }

    /// <summary>
    /// Scrittura atomica: file temporaneo casuale nella stessa cartella, flush su disco,
    /// poi replace atomico. Se backupPath è indicato, il file precedente viene ruotato lì.
    /// </summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data, string? backupPath = null)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full) ?? throw new InvalidOperationException("Percorso senza cartella");
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..10] + ".tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192,
                       FileOptions.WriteThrough | FileOptions.SequentialScan))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(full))
            {
                File.Replace(tmp, full, backupPath, ignoreMetadataErrors: true);
            }
            else
            {
                if (backupPath != null && File.Exists(backupPath)) File.Delete(backupPath);
                File.Move(tmp, full);
            }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public static void WriteAllText(string path, string text, string? backupPath = null) =>
        WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(text), backupPath);

    /// <summary>Sovrascrive con byte casuali e cancella; usata per i segreti.</summary>
    public static void ShredAndDelete(string path)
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
                    System.Security.Cryptography.RandomNumberGenerator.Fill(junk);
                    int n = (int)Math.Min(junk.Length, left);
                    fs.Write(junk, 0, n);
                    left -= n;
                }
                fs.Flush(flushToDisk: true);
            }
            File.Delete(path);
        }
        catch
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
