using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Security;

namespace HWWidgetNext.Release;

/// <summary>
/// Strumento di release offline: genera la coppia di chiavi ECDSA P-256, firma il manifest
/// canonico dell'installer e verifica un manifest con la stessa implementazione del Core.
/// Non stampa mai la chiave privata e non fa rete.
/// </summary>
internal static class Program
{
    private const string Usage = """
        HWWidgetNext.Release — strumenti di release firmata

        Comandi:
          keygen --private <priv.pem> --public <pub.pem>
              Genera ECDSA P-256 (PKCS#8 PEM privato, SPKI PEM pubblico). Non sovrascrive file esistenti.

          sign --version <x.y.z> --tag <vX.Y.Z> --asset <file> --url <assetUrl>
               --feed-url <feedUrl> --private <priv.pem> --out <update.json>
               [--published-at <ISO-8601 UTC>] [--notes <testo>]
              Calcola SHA-256 e dimensione dall'asset, verifica feed/URL contro l'allowlist
              e scrive il manifest JSON firmato (schema 1, ECDSA P-256/SHA-256 IEEE P1363).

          verify --manifest <update.json> --public <pub.pem> --feed-url <feedUrl>
                 [--current-version <x.y.z>]
              Verifica il manifest con lo stesso verifier del Core. Senza --current-version
              usa 0.0.0 (controlla integrità, campi e versione positiva).

        Forma canonica firmata: UpdateManifest.CanonicalBytes() nel Core.
        Il feed URL deve restituire direttamente il manifest JSON (es. asset update.json
        della release: https://github.com/ORG/REPO/releases/latest/download/update.json).
        """;

    private static readonly string[] KeygenOptions = { "private", "public" };
    private static readonly string[] SignOptions =
    {
        "version", "tag", "asset", "url", "feed-url", "private", "out", "published-at", "notes",
    };
    private static readonly string[] VerifyOptions =
    {
        "manifest", "public", "feed-url", "current-version",
    };

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 1 : 0;
            }
            string command = args[0].ToLowerInvariant();
            switch (command)
            {
                case "keygen":
                    return Keygen(ParseOptions(args, 1, KeygenOptions));
                case "sign":
                    return Sign(ParseOptions(args, 1, SignOptions));
                case "verify":
                    return Verify(ParseOptions(args, 1, VerifyOptions));
                default:
                    Console.Error.WriteLine("ERRORE: comando sconosciuto: " + args[0]);
                    Console.Error.WriteLine(Usage);
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERRORE: " + ex.Message);
            return 1;
        }
    }

    private static int Keygen(Dictionary<string, string> options)
    {
        string privatePath = Path.GetFullPath(Required(options, "private"));
        string publicPath = Path.GetFullPath(Required(options, "public"));
        if (string.Equals(privatePath, publicPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("I percorsi di chiave privata e pubblica devono essere diversi.");
        if (File.Exists(privatePath))
            throw new IOException("Il file di chiave privata esiste già: non verrà sovrascritto.");
        if (File.Exists(publicPath))
            throw new IOException("Il file di chiave pubblica esiste già: non verrà sovrascritto.");

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string privatePem = key.ExportPkcs8PrivateKeyPem();
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        byte[] spki = key.ExportSubjectPublicKeyInfo();
        string fingerprint = Convert.ToHexString(SHA256.HashData(spki));

        bool privateWritten = false;
        try
        {
            WriteNewFile(privatePath, privatePem);
            privateWritten = true;
            WriteNewFile(publicPath, publicPem);
        }
        catch
        {
            if (privateWritten)
            {
                try { File.Delete(privatePath); } catch { }
            }
            throw;
        }

        Console.WriteLine("Chiavi ECDSA P-256 generate.");
        Console.WriteLine("  privata (PKCS#8 PEM): " + privatePath);
        Console.WriteLine("  pubblica (SPKI PEM):  " + publicPath);
        Console.WriteLine("  impronta pubblica SHA-256(SPKI): " + fingerprint);
        Console.WriteLine("Conservare la chiave privata offline, con ACL ristrette e backup cifrato; non condividerla.");
        return 0;
    }

    private static int Sign(Dictionary<string, string> options)
    {
        string version = Required(options, "version");
        string tag = Required(options, "tag");
        string assetPath = Path.GetFullPath(Required(options, "asset"));
        string assetUrl = Required(options, "url");
        string feedUrl = Required(options, "feed-url");
        string privatePath = Path.GetFullPath(Required(options, "private"));
        string outPath = Path.GetFullPath(Required(options, "out"));
        if (string.Equals(outPath, privatePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--out non può coincidere con la chiave privata.");
        if (string.Equals(outPath, assetPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--out non può coincidere con l'asset.");

        if (!UpdatePolicy.TryValidateFeedUri(feedUrl, out var feedUri, out string feedError))
            throw new ArgumentException("--feed-url non valido: " + feedError);
        if (!UpdatePolicy.TryValidateAssetUri(assetUrl, feedUri!, out var assetUri, out string assetError))
            throw new ArgumentException("--url non valido: " + assetError);
        if (!File.Exists(assetPath))
            throw new FileNotFoundException("Asset non trovato.", assetPath);
        var assetInfo = new FileInfo(assetPath);
        if (assetInfo.Length < UpdatePolicy.MinAssetBytes || assetInfo.Length > UpdatePolicy.MaxAssetBytes)
        {
            throw new InvalidOperationException(
                $"Dimensione asset fuori intervallo: {assetInfo.Length} byte (consentiti {UpdatePolicy.MinAssetBytes}..{UpdatePolicy.MaxAssetBytes}).");
        }
        if (!File.Exists(privatePath))
            throw new FileNotFoundException("Chiave privata non trovata.", privatePath);

        string sha256;
        using (var fs = new FileStream(assetPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                   FileOptions.SequentialScan))
        {
            sha256 = Convert.ToHexString(SHA256.HashData(fs));
        }

        DateTimeOffset publishedAt;
        if (options.TryGetValue("published-at", out string? publishedText))
        {
            if (!UpdatePolicy.TryParsePublishedAtUtc(publishedText, out publishedAt, out _, out string dateError))
                throw new ArgumentException("--published-at non valido: " + dateError);
        }
        else
        {
            publishedAt = DateTimeOffset.UtcNow;
        }
        string? notes = options.TryGetValue("notes", out string? noteText) && noteText.Length > 0 ? noteText : null;
        if (notes is { Length: > UpdatePolicy.MaxNotesChars })
            throw new ArgumentException("--notes troppo lungo (massimo " + UpdatePolicy.MaxNotesChars + " caratteri).");

        string privatePem = File.ReadAllText(privatePath);
        using var signingKey = LoadPrivateKey(privatePem);
        UpdateManifest manifest = UpdateManifest.CreateSigned(
            version, tag, UpdatePolicy.ExpectedAssetName, assetUri!.AbsoluteUri, sha256,
            assetInfo.Length, publishedAt, notes, signingKey);
        string json = manifest.ToJson() + "\n";
        AtomicFile.WriteAllText(outPath, json);

        Console.WriteLine("Manifest firmato scritto.");
        Console.WriteLine("  file:        " + outPath);
        Console.WriteLine("  versione:    " + manifest.Version + " (tag " + manifest.Tag + ")");
        Console.WriteLine("  asset:       " + manifest.AssetName + " (" + manifest.Size + " byte)");
        Console.WriteLine("  URL asset:   " + manifest.AssetUrl);
        Console.WriteLine("  SHA-256:     " + manifest.Sha256);
        Console.WriteLine("  publishedAt: " + manifest.PublishedAt);
        Console.WriteLine("  firma:       ECDSA P-256/SHA-256 IEEE P1363, " + Convert.FromBase64String(manifest.Signature!).Length + " byte");
        return 0;
    }

    private static int Verify(Dictionary<string, string> options)
    {
        string manifestPath = Path.GetFullPath(Required(options, "manifest"));
        string publicPath = Path.GetFullPath(Required(options, "public"));
        string feedUrl = Required(options, "feed-url");
        Version current = new(0, 0, 0);
        if (options.TryGetValue("current-version", out string? currentText))
        {
            if (!Version.TryParse(currentText, out Version? parsed) || parsed is null || parsed.Build < 0)
                throw new ArgumentException("--current-version non valida: attesa una versione x.y.z o x.y.z.w.");
            current = parsed;
        }
        if (!UpdatePolicy.TryValidateFeedUri(feedUrl, out var feedUri, out string feedError))
            throw new ArgumentException("--feed-url non valido: " + feedError);
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException("Manifest non trovato.", manifestPath);
        if (!File.Exists(publicPath))
            throw new FileNotFoundException("Chiave pubblica non trovata.", publicPath);

        byte[] bytes = AtomicFile.ReadAllBytesLimited(manifestPath, UpdatePolicy.MaxManifestBytes);
        string publicPem = File.ReadAllText(publicPath);
        var verifier = new UpdateVerifier(publicPem);
        UpdateVerification result = verifier.Verify(bytes, current, feedUri!);
        if (!result.Ok || result.Update is null)
        {
            Console.Error.WriteLine("MANIFEST NON VALIDO: " + (result.Error.Length > 0 ? result.Error : "verifica fallita"));
            return 1;
        }

        UpdateInfo u = result.Update;
        Console.WriteLine("MANIFEST VALIDO E AUTENTICO.");
        Console.WriteLine("  versione:    " + u.Version + " (tag " + u.Tag + ")");
        Console.WriteLine("  asset:       " + u.AssetName + " (" + u.Size + " byte)");
        Console.WriteLine("  URL asset:   " + u.AssetUrl);
        Console.WriteLine("  SHA-256:     " + u.Sha256);
        Console.WriteLine("  publishedAt: " + u.PublishedAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        if (u.Notes.Length > 0) Console.WriteLine("  note:        " + u.Notes);
        Console.WriteLine("  firma:       valida (ECDSA P-256/SHA-256, IEEE P1363)");
        Console.WriteLine("  versione corrente: " + current);
        return 0;
    }

    private static Dictionary<string, string> ParseOptions(string[] args, int start, string[] allowed)
    {
        var allowedSet = new HashSet<string>(allowed, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = start; i < args.Length; i++)
        {
            string raw = args[i];
            if (!raw.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Argomento inatteso: " + raw);
            string name;
            string value;
            int equals = raw.IndexOf('=');
            if (equals > 2)
            {
                name = raw[2..equals];
                value = raw[(equals + 1)..];
            }
            else
            {
                name = raw[2..];
                if (i + 1 >= args.Length)
                    throw new ArgumentException("Valore mancante per --" + name);
                value = args[++i];
            }
            if (!allowedSet.Contains(name))
                throw new ArgumentException("Opzione sconosciuta: --" + name);
            if (!result.TryAdd(name, value))
                throw new ArgumentException("Opzione ripetuta: --" + name);
        }
        return result;
    }

    private static string Required(Dictionary<string, string> options, string name)
    {
        if (!options.TryGetValue(name, out string? value) || string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Opzione obbligatoria mancante: --" + name);
        return value;
    }

    private static ECDsa LoadPrivateKey(string pem)
    {
        ReadOnlySpan<char> text = pem.AsSpan().Trim();
        if (!PemEncoding.TryFind(text, out PemFields fields)
            || !text[fields.Label].SequenceEqual("PRIVATE KEY".AsSpan())
            || text[..fields.Location.Start.Value].Trim().Length != 0
            || text[fields.Location.End.Value..].Trim().Length != 0)
        {
            throw new CryptographicException("La chiave privata deve essere un singolo blocco PKCS#8 PEM 'PRIVATE KEY'.");
        }
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            if (key.KeySize != 256)
                throw new CryptographicException("La chiave privata deve essere ECDSA P-256.");
            ECParameters privateParameters = key.ExportParameters(includePrivateParameters: true);
            ECParameters publicParameters = key.ExportParameters(includePrivateParameters: false);
            if (privateParameters.D is null || privateParameters.D.Length == 0
                || !publicParameters.Curve.IsNamed
                || !string.Equals(publicParameters.Curve.Oid?.Value, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal))
            {
                throw new CryptographicException("La chiave privata deve essere ECDSA P-256 con parte privata.");
            }
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static void WriteNewFile(string path, string content)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
            FileOptions.WriteThrough);
        fs.Write(bytes);
        fs.Flush(flushToDisk: true);
    }
}
