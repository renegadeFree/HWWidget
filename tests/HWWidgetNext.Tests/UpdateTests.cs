#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext.Security;

namespace HWWidgetNext.Tests;

/// <summary>
/// Test offline di manifest firmato, verifier fail-closed, download vincolato e avvio
/// installer. Usa solo chiavi effimere e un handler HTTP finto; nessuna rete reale.
/// </summary>
public static class UpdateTests
{
    private const string Feed = "https://updates.example.test/feed.json";
    private const string Asset = "https://updates.example.test/releases/HWWidgetNextSetup.exe";
    private const string GitHubFeed = "https://github.com/acme/hwwidget-next/releases/latest/download/update.json";
    private const string GitHubAsset = "https://github.com/acme/hwwidget-next/releases/download/v2.0.1/HWWidgetNextSetup.exe";
    private const string OtherAsset = "https://updates.example.test/releases/HWWidgetNextSetup-other.exe";
    private static readonly DateTimeOffset Published = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);

    public static void Run()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "hwwidget-next-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string publicPem = key.ExportSubjectPublicKeyInfoPem();
            string otherPublicPem = otherKey.ExportSubjectPublicKeyInfoPem();

            RunManifestAndVerifierTests(key, otherKey, publicPem, otherPublicPem);
            RunConfigurationTests(sandbox, publicPem);

            byte[] payload = BuildPayload();
            string payloadHash = Sha256Hex(payload);
            RunDownloadTests(sandbox, key, publicPem, payload, payloadHash);
        }
        finally
        {
            try { if (Directory.Exists(sandbox)) Directory.Delete(sandbox, recursive: true); } catch { }
        }
    }

    // ------------------------------------------------------------------ manifest e verifier

    private static void RunManifestAndVerifierTests(ECDsa key, ECDsa otherKey, string publicPem, string otherPublicPem)
    {
        var verifier = new UpdateVerifier(publicPem);
        var feedUri = new Uri(Feed);
        var current = new Version(2, 0, 0);

        UpdateManifest manifest = NewManifest(key, notes: "release di prova");
        string json = manifest.ToJson();
        UpdateVerification valid = verifier.Verify(Utf8(json), current, feedUri);
        Check.That(valid.Ok && valid.Update is not null, "manifest valido deve essere accettato: " + valid.Error);
        if (valid.Update is not null)
        {
            Check.Equal("2.0.1", valid.Update.Version.ToString(), "versione estratta dal manifest");
            Check.Equal("v2.0.1", valid.Update.Tag, "tag estratto dal manifest");
            Check.Equal(UpdatePolicy.ExpectedAssetName, valid.Update.AssetName, "assetName");
            Check.Equal(Asset, valid.Update.AssetUrl, "assetUrl");
            Check.Equal(Sha256Hex(Encoding.UTF8.GetBytes("dummy")).ToLowerInvariant(), valid.Update.Sha256, "sha256");
            Check.Equal(6L * 1024 * 1024, valid.Update.Size, "size");
            Check.Equal("release di prova", valid.Update.Notes, "notes");
        }
        Check.Equal("", valid.Error, "errore vuoto su manifest valido");

        // La forma canonica è condivisa e deterministica; include dominio e campi in ordine fisso.
        UpdateManifest signedAgain = UpdateManifest.Sign(manifest, key);
        Check.That(signedAgain.CanonicalBytes().SequenceEqual(manifest.CanonicalBytes()), "CanonicalBytes deterministico");
        string canonicalText = Encoding.UTF8.GetString(manifest.CanonicalBytes());
        Check.That(canonicalText.StartsWith("HWWidgetNext.UpdateManifest.v1\nschema=1\nversion=2.0.1\ntag=v2.0.1\n", StringComparison.Ordinal),
            "forma canonica: dominio, schema, versione e tag in ordine fisso");
        Check.That(canonicalText.Contains("\nnotes=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("release di prova")) + "\n", StringComparison.Ordinal),
            "forma canonica: notes in base64 UTF-8");
        Check.That(!canonicalText.Contains("signature=", StringComparison.Ordinal), "la firma non fa parte della forma canonica");

        // Tag = versione senza prefisso accettato; tag incoerente rifiutato già in creazione.
        UpdateManifest noPrefix = NewManifest(key, tag: "2.0.1");
        Check.That(verifier.Verify(Utf8(noPrefix.ToJson()), current, feedUri).Ok, "tag uguale alla versione deve essere accettato");
        Check.Throws<ArgumentException>(() => NewManifest(key, tag: "release-2.0.1"), "tag incoerente rifiutato");
        Check.That(verifier.Verify(Utf8(manifest.ToJson()), new Version(2, 0, 1), feedUri).Ok == false, "versione uguale rifiutata");
        Check.That(verifier.Verify(Utf8(manifest.ToJson()), new Version(2, 0, 1, 0), feedUri).Ok == false, "2.0.1.0 e 2.0.1 sono equivalenti");
        UpdateManifest older = NewManifest(key, version: "2.0.0");
        Check.That(!verifier.Verify(Utf8(older.ToJson()), new Version(2, 0, 1), feedUri).Ok, "downgrade rifiutato");
        UpdateManifest newer = NewManifest(key, version: "2.0.2");
        Check.That(verifier.Verify(Utf8(newer.ToJson()), new Version(2, 0, 1), feedUri).Ok, "versione strettamente maggiore accettata");

        // Firma con un'altra chiave.
        UpdateManifest other = NewManifest(otherKey);
        UpdateVerification wrongKey = verifier.Verify(Utf8(other.ToJson()), current, feedUri);
        Check.That(!wrongKey.Ok && wrongKey.Update is null && wrongKey.Error.Contains("Firma", StringComparison.OrdinalIgnoreCase),
            "firma con altra chiave rifiutata");

        // Manomissione di ogni campo principale (il JSON viene alterato senza rifirmare).
        var tamperCases = new (string Name, Action<JsonObject> Mutate)[]
        {
            ("version+tag", o => { o["version"] = "2.0.2"; o["tag"] = "v2.0.2"; }),
            ("sha256", o => o["sha256"] = new string('b', 64)),
            ("assetUrl", o => o["assetUrl"] = OtherAsset),
            ("size", o => o["size"] = o["size"]!.GetValue<long>() + 1),
            ("assetName", o => o["assetName"] = "HWWidgetNextSetup-alt.exe"),
            ("publishedAt", o => o["publishedAt"] = "2026-12-25T00:00:00Z"),
            ("notes", o => o["notes"] = "note manomesse"),
            ("schema", o => o["schema"] = 2),
        };
        foreach (var (name, mutate) in tamperCases)
        {
            var node = JsonNode.Parse(json)!.AsObject();
            mutate(node);
            UpdateVerification result = verifier.Verify(Utf8(node.ToJsonString()), current, feedUri);
            Check.That(!result.Ok && result.Update is null && result.Error.Length > 0, "manomissione " + name + " rifiutata");
        }

        // Firma mancante, malformata o non valida.
        var noSig = JsonNode.Parse(json)!.AsObject();
        noSig.Remove("signature");
        Check.That(!verifier.Verify(Utf8(noSig.ToJsonString()), current, feedUri).Ok, "firma mancante rifiutata");
        var badSig = JsonNode.Parse(json)!.AsObject();
        badSig["signature"] = "non-base64!!";
        Check.That(!verifier.Verify(Utf8(badSig.ToJsonString()), current, feedUri).Ok, "firma non base64 rifiutata");
        var shortSig = JsonNode.Parse(json)!.AsObject();
        shortSig["signature"] = Convert.ToBase64String(new byte[32]);
        Check.That(!verifier.Verify(Utf8(shortSig.ToJsonString()), current, feedUri).Ok, "firma di lunghezza errata rifiutata");
        var sigBytes = Convert.FromBase64String(manifest.Signature!);
        sigBytes[0] ^= 0x01;
        var flippedSig = JsonNode.Parse(json)!.AsObject();
        flippedSig["signature"] = Convert.ToBase64String(sigBytes);
        Check.That(!verifier.Verify(Utf8(flippedSig.ToJsonString()), current, feedUri).Ok, "firma alterata rifiutata");

        // JSON malformato / troppo grande / campi sconosciuti o duplicati.
        Check.That(!verifier.Verify(Utf8("{"), current, feedUri).Ok, "JSON malformato rifiutato");
        Check.That(!verifier.Verify(new byte[UpdatePolicy.MaxManifestBytes + 1], current, feedUri).Ok, "manifest oltre 64 KB rifiutato");
        var extra = JsonNode.Parse(json)!.AsObject();
        extra["extra"] = "x";
        Check.That(!verifier.Verify(Utf8(extra.ToJsonString()), current, feedUri).Ok, "campo sconosciuto rifiutato");
        string duplicate = json.Replace("\"schema\": 1,", "\"schema\": 1, \"schema\": 1,", StringComparison.Ordinal);
        Check.That(!verifier.Verify(Utf8(duplicate), current, feedUri).Ok, "campo duplicato rifiutato");

        // Host non consentito: un URL HTTPS valido ma su host estraneo al feed.
        UpdateManifest evilHost = NewManifest(key, assetUrl: "https://evil.example/HWWidgetNextSetup.exe");
        UpdateVerification evil = verifier.Verify(Utf8(evilHost.ToJson()), current, feedUri);
        Check.That(!evil.Ok && evil.Error.Contains("Host", StringComparison.OrdinalIgnoreCase), "host asset non consentito rifiutato");

        // Feed GitHub: allowlist estesa agli host di release; feed non GitHub: nessuna estensione.
        UpdateManifest ghAsset = NewManifest(key, assetUrl: GitHubAsset);
        Check.That(verifier.Verify(Utf8(ghAsset.ToJson()), current, new Uri(GitHubFeed)).Ok, "asset github.com ammesso con feed GitHub");
        UpdateManifest ghObjects = NewManifest(key, assetUrl: "https://objects.githubusercontent.com/acme/hw/HWWidgetNextSetup.exe");
        Check.That(verifier.Verify(Utf8(ghObjects.ToJson()), current, new Uri(GitHubFeed)).Ok, "objects.githubusercontent.com ammesso con feed GitHub");
        UpdateManifest ghRelease = NewManifest(key, assetUrl: "https://release-assets.githubusercontent.com/acme/hw/HWWidgetNextSetup.exe");
        Check.That(verifier.Verify(Utf8(ghRelease.ToJson()), current, new Uri(GitHubFeed)).Ok, "release-assets.githubusercontent.com ammesso con feed GitHub");
        Check.That(!verifier.Verify(Utf8(ghObjects.ToJson()), current, feedUri).Ok, "host GitHub non ammesso con feed non GitHub");

        // Feed non valido (non HTTPS, localhost, IP letterale, userinfo, porta, frammento).
        foreach (string badFeed in new[]
                 {
                     "http://updates.example.test/feed.json",
                     "https://localhost/feed.json",
                     "https://127.0.0.1/feed.json",
                     "https://[::1]/feed.json",
                     "https://user:pass@updates.example.test/feed.json",
                     "https://updates.example.test:8443/feed.json",
                     "https://updates.example.test/feed.json#x",
                 })
        {
            Check.That(!verifier.Verify(Utf8(json), current, new Uri(badFeed)).Ok, "feed non valido rifiutato: " + badFeed);
        }

        // URL asset proibiti: rifiutati già alla creazione (e quindi mai firmabili).
        foreach (string badAsset in new[]
                 {
                     "http://updates.example.test/HWWidgetNextSetup.exe",
                     "https://localhost/HWWidgetNextSetup.exe",
                     "https://127.0.0.1/HWWidgetNextSetup.exe",
                     "https://[::1]/HWWidgetNextSetup.exe",
                     "https://user:pass@updates.example.test/HWWidgetNextSetup.exe",
                     "https://updates.example.test:8443/HWWidgetNextSetup.exe",
                     "https://updates.example.test:443/HWWidgetNextSetup.exe",
                     "https://updates.example.test/HWWidgetNextSetup.exe#frag",
                 })
        {
            Check.Throws<ArgumentException>(() => NewManifest(key, assetUrl: badAsset), "assetUrl non valido rifiutato: " + badAsset);
        }

        // Confini dimensione e nomi asset.
        UpdateManifest minSize = NewManifest(key, size: UpdatePolicy.MinAssetBytes);
        Check.That(verifier.Verify(Utf8(minSize.ToJson()), current, feedUri).Ok, "size pari al minimo accettato");
        UpdateManifest maxSize = NewManifest(key, size: UpdatePolicy.MaxAssetBytes);
        Check.That(verifier.Verify(Utf8(maxSize.ToJson()), current, feedUri).Ok, "size pari al massimo accettato");
        Check.Throws<ArgumentException>(() => NewManifest(key, size: UpdatePolicy.MinAssetBytes - 1), "size sotto il minimo rifiutato");
        Check.Throws<ArgumentException>(() => NewManifest(key, size: UpdatePolicy.MaxAssetBytes + 1), "size oltre il massimo rifiutato");
        Check.Throws<ArgumentException>(() => NewManifest(key, assetName: "Altro.exe"), "assetName diverso rifiutato");
        Check.Throws<ArgumentException>(() => NewManifest(key, version: "2.0"), "versione senza patch rifiutata");

        // Firma prodotta con una chiave pubblica diversa non deve verificare.
        Check.That(!new UpdateVerifier(otherPublicPem).Verify(Utf8(json), current, feedUri).Ok, "verifier con altra chiave rifiuta");
        Check.Throws<ArgumentException>(() => new UpdateVerifier("not a pem"), "PEM pubblico non valido rifiutato");
    }

    // ------------------------------------------------------------------ configurazione

    private static void RunConfigurationTests(string sandbox, string publicPem)
    {
        UpdateBuildOptions fromAssembly = UpdateBuildOptions.FromAssembly();
        Check.That(!fromAssembly.IsConfigured, "build senza metadata: canale non configurato");
        Check.That(fromAssembly.ConfigError.Length > 0, "build senza metadata: ConfigError esplicativo");

        UpdateBuildOptions missingKey = UpdateBuildOptions.Create(Feed, "");
        Check.That(!missingKey.IsConfigured && missingKey.ConfigError.Length > 0, "chiave mancante: non configurato");
        UpdateBuildOptions missingFeed = UpdateBuildOptions.Create("", publicPem);
        Check.That(!missingFeed.IsConfigured && missingFeed.ConfigError.Length > 0, "feed mancante: non configurato");
        Check.That(!UpdateBuildOptions.Create("http://updates.example.test/feed.json", publicPem).IsConfigured, "feed non HTTPS: non configurato");
        Check.That(!UpdateBuildOptions.Create(Feed, "pem non valido").IsConfigured, "chiave non valida: non configurato");
        Check.That(!UpdateBuildOptions.Create("https://localhost/feed.json", publicPem).IsConfigured, "feed localhost: non configurato");
        Check.That(!UpdateBuildOptions.Create("https://127.0.0.1/feed.json", publicPem).IsConfigured, "feed IP: non configurato");
        UpdateBuildOptions configured = UpdateBuildOptions.Create(Feed, publicPem);
        Check.That(configured.IsConfigured && configured.ConfigError.Length == 0 && configured.FeedUri is not null,
            "feed HTTPS + chiave P-256: configurato");

        AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-unconfigured"));
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new UpdateService(paths, fromAssembly, handler, new Version(2, 0, 0));
        Check.That(!service.IsConfigured && service.ConfigError.Length > 0, "servizio senza metadata non configurato");
        UpdateCheckResult result = service.CheckAsync().GetAwaiter().GetResult();
        Check.That(!result.Ok && !result.UpdateAvailable && result.Update is null, "CheckAsync senza configurazione: nessun aggiornamento");
        Check.That(result.Error.Length > 0 && result.Message.Length > 0, "CheckAsync senza configurazione: messaggio esplicativo");
        Check.Equal(0, handler.RequestedUris.Count, "nessuna richiesta di rete se non configurato");
        Check.That(CatchAsync(() => service.DownloadAsync(DummyInfo())) is not null, "DownloadAsync senza configurazione rifiutato");
        Check.Equal(0, handler.RequestedUris.Count, "nessuna richiesta di rete neppure tentando il download");
    }

    // ------------------------------------------------------------------ download

    private static void RunDownloadTests(string sandbox, ECDsa key, string publicPem, byte[] payload, string payloadHash)
    {
        UpdateBuildOptions options = UpdateBuildOptions.Create(Feed, publicPem);
        string[] tempBefore = TopLevelTempUpdateFiles();

        // 1) CheckAsync + DownloadAsync con redirect same-host; successo, hash e dimensione verificate.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-success"));
            UpdateManifest manifest = MakeManifest(key, Asset, payloadHash, payload.Length);
            string assetRedirect = "https://updates.example.test/files/HWWidgetNextSetup.exe";
            using var handler = new StubHandler(req =>
            {
                string uri = req.RequestUri!.AbsoluteUri;
                if (uri == Feed) return OkBytes(Utf8(manifest.ToJson()));
                if (uri == Asset) return Redirect("/files/HWWidgetNextSetup.exe");
                if (uri == assetRedirect) return OkBytes(payload);
                return Status(HttpStatusCode.NotFound);
            });
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            Check.That(service.IsConfigured && service.CurrentText == "2.0.0", "servizio configurato e CurrentText");

            UpdateCheckResult check = service.CheckAsync().GetAwaiter().GetResult();
            Check.That(check.Ok && check.UpdateAvailable && check.Update is not null && check.Error.Length == 0,
                "CheckAsync con feed valido accetta l'aggiornamento: " + check.Error);
            Check.That(check.Message.Length > 0, "CheckAsync fornisce un messaggio leggibile");
            Check.Equal(1, handler.RequestedUris.Count, "CheckAsync: una sola richiesta al feed");

            var reports = new List<double>();
            var progress = new SyncProgress(reports.Add);
            string path = service.DownloadAsync(check.Update!, progress).GetAwaiter().GetResult();
            string updateRoot = Path.GetFullPath(paths.UpdateDir) + Path.DirectorySeparatorChar;
            Check.That(Path.GetFullPath(path).StartsWith(updateRoot, StringComparison.OrdinalIgnoreCase),
                "file finale sotto paths.UpdateDir");
            Check.Equal(UpdatePolicy.ExpectedAssetName, Path.GetFileName(path), "nome file finale");
            Check.That(File.Exists(path), "file scaricato presente");
            Check.Equal(payload.Length, (int)new FileInfo(path).Length, "dimensione file scaricato");
            Check.Equal(payloadHash, Sha256Hex(File.ReadAllBytes(path)), "hash del file scaricato");
            Check.That(reports.Count >= 2 && reports[0] == 0.0 && reports[^1] == 1.0, "progress da 0 a 1");
            Check.That(reports.Count <= 101, "progress throttled (non una callback per chunk)");
            Check.That(reports.Zip(reports.Skip(1), (a, b) => b >= a).All(x => x), "progress monotono");
            Check.That(handler.RequestedUris.All(u => u.StartsWith("https://updates.example.test/", StringComparison.Ordinal)),
                "tutte le richieste di download restano sull'host del feed");
            Check.Equal(3, handler.RequestedUris.Count, "download: asset + un redirect + destinazione");
            CheckNoNewTempUpdateFiles(tempBefore);

            // LaunchInstaller: controlli di esistenza, contenimento e PID prima di avviare processi reali.
            string missing = Path.Combine(paths.UpdateDir, "run-inesistente", UpdatePolicy.ExpectedAssetName);
            Check.Throws<FileNotFoundException>(() => service.LaunchInstaller(missing, Environment.ProcessId), "installer inesistente rifiutato");
            string outside = Path.Combine(sandbox, "HWWidgetNextSetup.exe");
            File.WriteAllBytes(outside, new byte[] { 1 });
            Check.Throws<InvalidOperationException>(() => service.LaunchInstaller(outside, Environment.ProcessId), "installer fuori UpdateDir rifiutato");
            Check.Throws<ArgumentOutOfRangeException>(() => service.LaunchInstaller(path, 0), "PID non valido rifiutato");
            string wrongNameDir = Path.Combine(paths.UpdateDir, "run-nome-errato");
            Directory.CreateDirectory(wrongNameDir);
            string wrongName = Path.Combine(wrongNameDir, "Altro.exe");
            File.WriteAllBytes(wrongName, new byte[] { 1 });
            Check.Throws<InvalidOperationException>(() => service.LaunchInstaller(wrongName, Environment.ProcessId), "nome installer non valido rifiutato");
        }

        // 2) Hash errato: file rifiutato e cleanup completo.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-hash"));
            UpdateInfo info = MakeInfo(key, publicPem, Feed, Asset, new string('0', 64), payload.Length);
            using var handler = new StubHandler(req => req.RequestUri!.AbsoluteUri == Asset ? OkBytes(payload) : Status(HttpStatusCode.NotFound));
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            Exception? ex = CatchAsync(() => service.DownloadAsync(info));
            Check.That(ex is InvalidDataException && ex.Message.Contains("Hash", StringComparison.OrdinalIgnoreCase),
                "hash errato rifiutato con InvalidDataException: " + ex);
            Check.That(!Directory.Exists(paths.UpdateDir) || Directory.GetFiles(paths.UpdateDir, "*", SearchOption.AllDirectories).Length == 0,
                "hash errato: nessun file residuo in UpdateDir");
            Check.That(!Directory.Exists(paths.UpdateDir) || Directory.GetDirectories(paths.UpdateDir).Length == 0,
                "hash errato: directory di download rimossa");
            CheckNoNewTempUpdateFiles(tempBefore);
        }

        // 3) Dimensione oltre il limite firmato (Content-Length assente, controllo sullo stream).
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-overflow"));
            UpdateInfo info = MakeInfo(key, publicPem, Feed, Asset, payloadHash, payload.Length);
            byte[] tooBig = new byte[payload.Length + 1];
            Buffer.BlockCopy(payload, 0, tooBig, 0, payload.Length);
            using var handler = new StubHandler(req => req.RequestUri!.AbsoluteUri == Asset
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(tooBig) }
                : Status(HttpStatusCode.NotFound));
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            Exception? ex = CatchAsync(() => service.DownloadAsync(info));
            Check.That(ex is InvalidDataException, "payload oltre size firmato rifiutato: " + ex);
            Check.That(!Directory.Exists(paths.UpdateDir) || Directory.GetFiles(paths.UpdateDir, "*", SearchOption.AllDirectories).Length == 0,
                "overflow: nessun file residuo");
            CheckNoNewTempUpdateFiles(tempBefore);
        }

        // 4) Redirect verso host non consentito: rifiutato senza contattare l'host estraneo.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-redir-evil"));
            UpdateInfo info = MakeInfo(key, publicPem, Feed, Asset, payloadHash, payload.Length);
            const string evil = "https://evil.example/HWWidgetNextSetup.exe";
            using var handler = new StubHandler(req => req.RequestUri!.AbsoluteUri == Asset
                ? Redirect(evil)
                : Status(HttpStatusCode.OK));
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            Exception? ex = CatchAsync(() => service.DownloadAsync(info));
            Check.That(ex is InvalidOperationException, "redirect cross-host rifiutato: " + ex);
            Check.Equal(1, handler.RequestedUris.Count, "redirect cross-host: nessuna richiesta all'host estraneo");
            Check.That(!handler.RequestedUris.Any(u => u.Contains("evil.example", StringComparison.OrdinalIgnoreCase)),
                "l'host estraneo non viene mai contattato");
            Check.That(!Directory.Exists(paths.UpdateDir) || Directory.GetFiles(paths.UpdateDir, "*", SearchOption.AllDirectories).Length == 0,
                "redirect rifiutato: nessun file residuo");
            CheckNoNewTempUpdateFiles(tempBefore);
        }

        // 5) 3xx senza Location: errore, nessun file.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-no-location"));
            UpdateInfo info = MakeInfo(key, publicPem, Feed, Asset, payloadHash, payload.Length);
            using var handler = new StubHandler(req => req.RequestUri!.AbsoluteUri == Asset
                ? new HttpResponseMessage(HttpStatusCode.Found)
                : Status(HttpStatusCode.NotFound));
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            Exception? ex = CatchAsync(() => service.DownloadAsync(info));
            Check.That(ex is InvalidDataException && ex.Message.Contains("Location", StringComparison.OrdinalIgnoreCase),
                "3xx senza Location rifiutato: " + ex);
            Check.That(!Directory.Exists(paths.UpdateDir) || Directory.GetFiles(paths.UpdateDir, "*", SearchOption.AllDirectories).Length == 0,
                "3xx senza Location: nessun file residuo");
            CheckNoNewTempUpdateFiles(tempBefore);
        }

        // 6) Oltre 3 redirect: rifiutato al quarto salto.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-too-many"));
            const string start = "https://updates.example.test/hop0";
            UpdateInfo info = MakeInfo(key, publicPem, Feed, start, payloadHash, payload.Length);
            using var handler = new StubHandler(req =>
            {
                string uri = req.RequestUri!.AbsoluteUri;
                for (int i = 0; i < 4; i++)
                    if (uri == "https://updates.example.test/hop" + i)
                        return Redirect("https://updates.example.test/hop" + (i + 1));
                return OkBytes(payload);
            });
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            Exception? ex = CatchAsync(() => service.DownloadAsync(info));
            Check.That(ex is InvalidDataException && ex.Message.Contains("redirect", StringComparison.OrdinalIgnoreCase),
                "oltre 3 redirect rifiutato: " + ex);
            Check.Equal(4, handler.RequestedUris.Count, "oltre 3 redirect: sole 4 richieste (iniziale + 3 salti)");
            Check.That(!Directory.Exists(paths.UpdateDir) || Directory.GetFiles(paths.UpdateDir, "*", SearchOption.AllDirectories).Length == 0,
                "troppi redirect: nessun file residuo");
            CheckNoNewTempUpdateFiles(tempBefore);
        }

        // 7) Feed GitHub: redirect verso objects.githubusercontent.com consentito e download riuscito.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-github"));
            UpdateManifest manifest = MakeManifest(key, GitHubAsset, payloadHash, payload.Length);
            const string objects = "https://objects.githubusercontent.com/acme/hw/releases/v2.0.1/HWWidgetNextSetup.exe";
            using var handler = new StubHandler(req =>
            {
                string uri = req.RequestUri!.AbsoluteUri;
                if (uri == GitHubFeed) return OkBytes(Utf8(manifest.ToJson()));
                if (uri == GitHubAsset) return Redirect(objects);
                if (uri == objects) return OkBytes(payload);
                return Status(HttpStatusCode.NotFound);
            });
            UpdateBuildOptions ghOptions = UpdateBuildOptions.Create(GitHubFeed, publicPem);
            using var service = new UpdateService(paths, ghOptions, handler, new Version(2, 0, 0));
            UpdateCheckResult check = service.CheckAsync().GetAwaiter().GetResult();
            Check.That(check.Ok && check.Update is not null, "feed GitHub: CheckAsync accetta il manifest: " + check.Error);
            string path = service.DownloadAsync(check.Update!).GetAwaiter().GetResult();
            Check.That(Path.GetFullPath(path).StartsWith(Path.GetFullPath(paths.UpdateDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "feed GitHub: file sotto UpdateDir");
            Check.Equal(payloadHash, Sha256Hex(File.ReadAllBytes(path)), "feed GitHub: hash del file scaricato");
            Check.That(handler.RequestedUris.Contains(objects, StringComparer.Ordinal), "feed GitHub: redirect a objects.githubusercontent.com seguito");
            CheckNoNewTempUpdateFiles(tempBefore);
        }

        // 8) Feed non configurato / manifest con host estraneo: CheckAsync non deve scaricare nulla.
        {
            AppPaths paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(sandbox, "data-evil-feed"));
            UpdateManifest evil = MakeManifest(key, "https://evil.example/HWWidgetNextSetup.exe", payloadHash, payload.Length);
            using var handler = new StubHandler(req => req.RequestUri!.AbsoluteUri == Feed ? OkBytes(Utf8(evil.ToJson())) : Status(HttpStatusCode.NotFound));
            using var service = new UpdateService(paths, options, handler, new Version(2, 0, 0));
            UpdateCheckResult result = service.CheckAsync().GetAwaiter().GetResult();
            Check.That(!result.Ok && !result.UpdateAvailable && result.Update is null, "manifest con host estraneo rifiutato da CheckAsync");
            Check.That(result.Error.Length > 0 && result.Message.Length > 0, "manifest host estraneo: messaggio chiaro");
            Check.That(!Directory.Exists(paths.UpdateDir), "manifest rifiutato: nessun file scaricato");
        }
    }

    // ------------------------------------------------------------------ helper

    private static UpdateManifest NewManifest(ECDsa key, string version = "2.0.1", string? tag = null,
        string assetName = UpdatePolicy.ExpectedAssetName, string assetUrl = Asset, string? sha256 = null,
        long? size = null, DateTimeOffset? publishedAt = null, string? notes = "release di prova") =>
        UpdateManifest.CreateSigned(version, tag ?? "v" + version, assetName, assetUrl,
            sha256 ?? Sha256Hex(Encoding.UTF8.GetBytes("dummy")), size ?? 6L * 1024 * 1024,
            publishedAt ?? Published, notes, key);

    private static UpdateManifest MakeManifest(ECDsa key, string assetUrl, string sha256, long size) =>
        UpdateManifest.CreateSigned("2.0.1", "v2.0.1", UpdatePolicy.ExpectedAssetName, assetUrl, sha256, size,
            Published, "release di prova", key);

    private static UpdateInfo MakeInfo(ECDsa key, string publicPem, string feedUrl, string assetUrl,
        string sha256, long size)
    {
        UpdateManifest manifest = MakeManifest(key, assetUrl, sha256, size);
        UpdateVerification verification = new UpdateVerifier(publicPem)
            .Verify(Utf8(manifest.ToJson()), new Version(2, 0, 0), new Uri(feedUrl));
        Check.That(verification.Ok && verification.Update is not null, "preparazione UpdateInfo: " + verification.Error);
        return verification.Update ?? throw new InvalidOperationException("UpdateInfo non disponibile: " + verification.Error);
    }

    private static UpdateInfo DummyInfo() => new()
    {
        Version = new Version(2, 0, 1),
        Tag = "v2.0.1",
        AssetName = UpdatePolicy.ExpectedAssetName,
        AssetUrl = Asset,
        Sha256 = new string('a', 64),
        Size = 6L * 1024 * 1024,
        PublishedAt = Published,
        FeedUri = new Uri(Feed),
    };

    private static byte[] BuildPayload()
    {
        byte[] data = new byte[UpdatePolicy.MinAssetBytes];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)((i * 31 + 7) & 0xFF);
        return data;
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static string[] TopLevelTempUpdateFiles() =>
        Directory.EnumerateFiles(Path.GetTempPath(), "HWWidgetNextSetup*", SearchOption.TopDirectoryOnly).ToArray();

    private static void CheckNoNewTempUpdateFiles(string[] before)
    {
        string[] after = TopLevelTempUpdateFiles();
        string[] added = after.Except(before, StringComparer.OrdinalIgnoreCase).ToArray();
        Check.That(added.Length == 0, "nessun file HWWidgetNextSetup* scritto direttamente in %TEMP%: " + string.Join(", ", added));
    }

    private static Exception? CatchAsync(Func<Task> action)
    {
        try { action().GetAwaiter().GetResult(); return null; }
        catch (Exception ex) { return ex; }
    }

    private static HttpResponseMessage OkBytes(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentLength = bytes.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
    };

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _report;
        public SyncProgress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<string> RequestedUris { get; } = new();

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedUris.Add(request.RequestUri?.AbsoluteUri ?? "");
            return Task.FromResult(_responder(request));
        }
    }

    /// <summary>Contenuto senza Content-Length per esercitare il limite sullo stream.</summary>
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] _data;
        public UnknownLengthContent(byte[] data) => _data = data;

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(_data.AsMemory(0, _data.Length)).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
