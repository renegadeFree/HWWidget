using System;
using System.IO;
using System.Text;
using HWWidgetNext.Models;

namespace HWWidgetNext.Infrastructure;

/// <summary>
/// Unico contenitore dei segreti: blob DPAPI in %LOCALAPPDATA%, senza copie .bak.
/// Gli errori di scrittura vengono propagati (il chiamante deve sapere se il salvataggio
/// è riuscito); la lettura di un file assente restituisce segreti vuoti.
/// </summary>
public sealed class SecretStore
{
    private const int MaxFileBytes = 64 * 1024;
    private static readonly byte[] Magic = "HWN1"u8.ToArray();
    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public SecretStore(AppPaths paths) => _paths = paths;

    public bool Exists => File.Exists(_paths.SecretsFile);
    public string PathOnDisk => _paths.SecretsFile;

    public AiSecrets Load()
    {
        TryLoad(out var secrets, out _);
        return secrets;
    }

    public bool TryLoad(out AiSecrets secrets, out string error)
    {
        secrets = new AiSecrets();
        error = "";
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_paths.SecretsFile)) return true;
                var info = new FileInfo(_paths.SecretsFile);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    error = "Il file dei segreti è un collegamento: lettura rifiutata.";
                    return false;
                }
                byte[] raw = AtomicFile.ReadAllBytesLimited(_paths.SecretsFile, MaxFileBytes);
                if (raw.Length <= Magic.Length || !raw.AsSpan(0, Magic.Length).SequenceEqual(Magic))
                {
                    error = "File dei segreti non riconosciuto o corrotto.";
                    return false;
                }
                byte[] plain = Dpapi.Unprotect(raw[Magic.Length..]);
                try
                {
                    var loaded = Serialize.FromJson<AiSecrets>(Encoding.UTF8.GetString(plain));
                    if (loaded == null)
                    {
                        error = "Contenuto dei segreti non leggibile.";
                        return false;
                    }
                    loaded.Normalize();
                    secrets = loaded;
                    return true;
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (Exception)
            {
                error = "Impossibile decifrare i segreti salvati (file corrotto o profilo diverso).";
                return false;
            }
        }
    }

    public void Save(AiSecrets secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        secrets.Normalize();
        lock (_gate)
        {
            if (!secrets.HasAny)
            {
                AtomicFile.ShredAndDelete(_paths.SecretsFile);
                return;
            }
            // Un'unica scrittura atomica, nessun backup: una credenziale ruotata non resta su disco.
            byte[] plain = Encoding.UTF8.GetBytes(Serialize.ToJson(secrets));
            try
            {
                byte[] blob = Dpapi.Protect(plain);
                byte[] payload = new byte[Magic.Length + blob.Length];
                Magic.CopyTo(payload, 0);
                blob.CopyTo(payload, Magic.Length);
                AtomicFile.WriteAllBytes(_paths.SecretsFile, payload);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            AtomicFile.ShredAndDelete(_paths.SecretsFile);
            try { File.Delete(_paths.SecretsFile + ".tmp"); } catch { }
        }
    }
}
