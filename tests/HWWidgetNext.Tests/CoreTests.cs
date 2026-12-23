using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HWWidgetNext;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Models;
using HWWidgetNext.Security;
using HWWidgetNext.Services;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Tests;

public static class CoreTests
{
    public static void Run()
    {
        ConfigTests();
        StoreTests();
        SecretTests();
        NetworkTests();
        LocalizationAndFormatTests();
        LegacyImportTests();
    }

    private static void ConfigTests()
    {
        Check.Equal(7, WidgetConfig.ElementKeys.Length, "chiavi elementi");
        var defaults = new WidgetConfig().Sanitized();
        Check.That(defaults.Elements.SequenceEqual(["net", "cpu", "gpu", "ram", "disk"]), "ordine default rows");
        defaults.Layout = WidgetLayout.PanelGraph;
        Check.That(defaults.Elements.SequenceEqual(["cpu", "gpu", "ram", "disk", "net"]), "ordine default pannello");

        var weird = new WidgetConfig
        {
            Id = "../evil", Name = "  Nome\u0001con\u0002controlli  ", Width = double.NaN, Height = double.PositiveInfinity,
            OffsetX = double.NegativeInfinity, PanelOpacity = -3, TextScale = 99, RowScale = 0, UiScale = 0,
            GraphWidthScale = 99, GraphHeightScale = -1, GraphSeconds = 999, IntervalSeconds = 3,
            Colors = new() { ["cpu"] = null!, ["gpu"] = "#GGGGGG", ["bad"] = "#112233", ["ram"] = "auto" },
            Order = new() { "cpu", "bogus", "cpu", null! }, AiProviders = new() { "deepseek", "evil", null! },
            AiBudgets = new() { ["openai"] = double.NaN, ["anthropic"] = -1, ["deepseek"] = 2_000_000, ["x"] = 1 },
            Monitor = new string('m', 500),
        }.Sanitized();
        Check.Equal("main", weird.Id, "id non valido → main");
        Check.That(!weird.Name.Any(char.IsControl) && weird.Name.Length <= 64, "nome ripulito e limitato");
        Check.Equal(WidgetConfig.DefaultWidth, weird.Width, "width NaN → default");
        Check.Equal(WidgetConfig.DefaultHeight, weird.Height, "height infinito → default");
        Check.Equal(0d, weird.PanelOpacity, "opacità clampata");
        Check.Equal(2.2, weird.TextScale, "text scale clampato");
        Check.Equal(0.6, weird.RowScale, "row scale clampato");
        Check.Equal(0.5, weird.UiScale, "ui scale clampato");
        Check.Equal(60, weird.GraphSeconds, "durata non ammessa → default");
        Check.Equal(1d, weird.IntervalSeconds, "intervallo non ammesso → default");
        Check.That(!weird.Colors.ContainsKey("cpu") && !weird.Colors.ContainsKey("gpu") && !weird.Colors.ContainsKey("bad")
                   && weird.Colors.ContainsKey("ram") && weird.Colors["ram"] == "auto", "colori validati senza NRE");
        Check.That(weird.Order.SequenceEqual(["cpu"]), "ordine filtrato/deduplicato");
        Check.That(weird.AiProviders.SequenceEqual(["deepseek"]), "provider filtrati");
        Check.That(weird.AiBudgets.Count == 0, "budget non validi rimossi");
        Check.That(weird.Monitor is { Length: <= 64 }, "monitor limitato");

        var empty = new WidgetConfig { ShowNetwork = false, ShowCpu = false, ShowGpu = false, ShowRam = false, ShowDisk = false }.Sanitized();
        Check.That(empty.ShowCpu && !empty.ShowNetwork, "almeno un elemento visibile");

        var json = Serialize.ToJson(new WidgetConfig { Id = "w9", Layout = WidgetLayout.Panel, Colors = new() { ["cpu"] = "#5CD66E" } });
        var round = Serialize.FromJson<WidgetConfig>(json);
        Check.That(round != null && round.Id == "w9" && round.Layout == WidgetLayout.Panel && round.Colors["cpu"] == "#5CD66E", "serializzazione config");

        foreach (var preset in WidgetPresets.All)
        {
            var c = new WidgetConfig { Id = "w2" };
            WidgetPresets.Apply(c, preset);
            c.Sanitized();
            Check.That(c.Elements.Count == preset.Elements.Length && c.Elements.All(e => preset.Elements.Contains(e)),
                $"preset {preset.Label}: solo gli elementi previsti");
        }
        var cpuCfg = new WidgetConfig { Id = "w2" };
        WidgetPresets.Apply(cpuCfg, WidgetPresets.Find("cpu")!);
        Check.That(!cpuCfg.ShowDisk && cpuCfg.ShowCpu && cpuCfg.Elements.SequenceEqual(["cpu"]), "preset CPU non include Disco");
        Check.Equal(WidgetLayout.PanelGraph, WidgetPresets.Find("ds")!.Layout, "preset DeepSeek panelgraph");

        var cfg = new WidgetConfig { Id = "w2" };
        WidgetPresets.Apply(cfg, WidgetPresets.Find(null)!);
        cfg.MoveElement("cpu", -1);
        Check.That(cfg.Elements[0] == "cpu", "riordino elementi");
        cfg.SetElementVisible("disk", false);
        Check.That(!cfg.Elements.Contains("disk"), "toggle elemento");
    }

    private static void StoreTests()
    {
        string temp = TempDir();
        try
        {
            var paths = AppPaths.Resolve(Array.Empty<string>(), temp);
            var store = new SettingsStore(paths);
            Check.That(paths.WidgetFile("main").StartsWith(paths.WidgetsDir, StringComparison.OrdinalIgnoreCase), "widget file nella cartella");
            Check.Throws<ArgumentException>(() => paths.WidgetFile("../fuori"), "traversal rifiutato da AppPaths");
            Check.Throws<ArgumentException>(() => store.Load("../fuori"), "traversal rifiutato da SettingsStore");
            Check.Equal(paths.InstanceKey, AppPaths.Resolve(Array.Empty<string>(), temp).InstanceKey, "instance key stabile");
            Check.That(paths.InstanceKey != AppPaths.Resolve(Array.Empty<string>(), TempDir()).InstanceKey, "instance key dipende dalla data dir");

            var a = new WidgetConfig { Id = "main", Name = "Primo", Width = 321, Layout = WidgetLayout.Cards };
            store.Save(a);
            var loaded = store.Load("main");
            Check.That(loaded.Name == "Primo" && loaded.Width == 321 && loaded.Layout == WidgetLayout.Cards, "round-trip settings");
            Check.That(File.Exists(paths.WidgetFile("main")) && !File.Exists(paths.WidgetBackupFile("main")), "primo salvataggio senza backup");

            var b = new WidgetConfig { Id = "main", Name = "Secondo", Width = 400 };
            store.Save(b);
            Check.Equal("Secondo", store.Load("main").Name, "nuovo salvataggio");
            Check.That(File.Exists(paths.WidgetBackupFile("main")) && Serialize.FromJson<WidgetConfig>(File.ReadAllText(paths.WidgetBackupFile("main")))?.Name == "Primo",
                "backup ruotato con la versione precedente");
            // corrompe il principale: si deve ripartire dal backup (Primo)
            File.WriteAllText(paths.WidgetFile("main"), "{rotto");
            var recovered = store.Load("main");
            Check.Equal("Primo", recovered.Name, "recupero da backup dopo corruzione");

            var w2 = new WidgetConfig { Id = "w2", Name = "Secondo", Closed = true };
            store.Save(w2);
            store.Save(new WidgetConfig { Id = "w3", Name = "Terzo" });
            store.Save(new WidgetConfig { Id = "w3", Name = "TerzoDue" });
            Check.That(store.UsedIds().SequenceEqual(["main", "w2", "w3"]), "elenco id ordinato");
            Check.That(store.OpenIds().Contains("w3") && !store.OpenIds().Contains("w2"), "aperti esclusi i chiusi");
            Check.That(store.ClosedIds().SequenceEqual(["w2"]), "elenco chiusi");
            Check.That(store.NewId() == "w4", "nuovo id riusa il primo libero");
            store.Delete("w2");
            Check.That(!store.UsedIds().Contains("w2") && !File.Exists(paths.WidgetBackupFile("w2")), "delete rimuove anche il backup");

            // file troppo grande: rifiutato e fallback al backup/default
            File.WriteAllBytes(paths.WidgetFile("w3"), new byte[SettingsStore.MaxConfigBytes + 10]);
            Check.Equal("Terzo", store.Load("w3").Name, "config oversize non blocca: fallback");

            var prefs = new PreferencesStore(paths);
            prefs.Save(new AppPreferences { RefreshMinutes = 999, CheckUpdatesOnStartup = false });
            var p = prefs.Load();
            Check.That(p.RefreshMinutes == 15 && !p.CheckUpdatesOnStartup, "preferenze normalizzate");

            var atom = Path.Combine(temp, "atomico.bin");
            AtomicFile.WriteAllBytes(atom, new byte[] { 1, 2, 3 });
            AtomicFile.WriteAllText(atom, "nuovo", atom + ".bak");
            Check.Equal("nuovo", File.ReadAllText(atom), "scrittura atomica con backup");
            Check.That(File.Exists(atom + ".bak") && new FileInfo(atom + ".bak").Length == 3, "backup ruotato");
            AtomicFile.ShredAndDelete(atom);
            Check.That(!File.Exists(atom), "shred elimina");
            Check.That(!Directory.EnumerateFiles(temp, ".*.tmp", SearchOption.AllDirectories).Any(), "nessun file tmp residuo");
        }
        finally { TryDelete(temp); }
    }

    private static void SecretTests()
    {
        string temp = TempDir();
        try
        {
            var paths = AppPaths.Resolve(Array.Empty<string>(), temp);
            var store = new SecretStore(paths);
            Check.That(!store.Exists && !store.Load().HasAny, "nessun segreto all'inizio");

            string token = "eyJhbGciOiJIUzI1NiJ9." + new string('a', 90) + ".firma";
            var secrets = new AiSecrets
            {
                DeepSeekApiKey = "  sk-prova-123  ", DeepSeekUsageToken = "{\"value\":\"" + token + "\"}",
                OpenAiAdminKey = "openai-admin-test", AnthropicAdminKey = "anthropic-admin-test",
            };
            store.Save(secrets);
            bool loadedOk = store.TryLoad(out var loaded, out var err);
            Check.That(store.Exists && loadedOk && err.Length == 0, "round-trip segreti");
            Check.That(loaded.DeepSeekApiKey == "sk-prova-123" && loaded.DeepSeekUsageToken == token
                       && loaded.OpenAiAdminKey == "openai-admin-test" && loaded.AnthropicAdminKey == "anthropic-admin-test",
                "normalizzazione e ripristino segreti");
            byte[] raw = File.ReadAllBytes(paths.SecretsFile);
            string asText = Encoding.UTF8.GetString(raw);
            Check.That(!asText.Contains("sk-prova", StringComparison.Ordinal) && !asText.Contains("anthropic", StringComparison.Ordinal)
                       && !asText.Contains("eyJhbGci", StringComparison.Ordinal), "nessun segreto in chiaro su disco");
            Check.That(!File.Exists(paths.SecretsFile + ".bak") && !Directory.EnumerateFiles(temp, "keys*", SearchOption.AllDirectories).Any(), "nessuna copia dei segreti");

            // manomissione del blob → lettura fallita, nessun segreto restituito
            byte[] tampered = (byte[])raw.Clone();
            tampered[^3] ^= 0x5A;
            File.WriteAllBytes(paths.SecretsFile, tampered);
            Check.That(!store.TryLoad(out var bad, out var badErr) && !bad.HasAny && badErr.Length > 0, "blob manomesso rifiutato");
            Check.That(!File.ReadAllText(paths.SecretsFile).Equals("x", StringComparison.Ordinal), "file ancora presente per diagnosi");

            store.Save(new AiSecrets { DeepSeekApiKey = "sk-secondo" });
            Check.Equal("sk-secondo", store.Load().DeepSeekApiKey, "sostituzione segreti");
            Check.That(store.Load().OpenAiAdminKey == "" && store.Load().AnthropicAdminKey == "", "rotazione senza residui");
            store.Clear();
            Check.That(!store.Exists && !store.Load().HasAny, "clear cancella i segreti");

            var inj = new AiSecrets { DeepSeekApiKey = "abc\r\nX-Evil: 1", DeepSeekUsageToken = "{\"value\":\"abc\\ndef\"}", OpenAiAdminKey = "ok" };
            inj.Normalize();
            Check.Equal("", inj.DeepSeekApiKey, "valore con CRLF rifiutato");
            Check.Equal("ok", inj.OpenAiAdminKey, "valore valido mantenuto");
            Check.Equal("", AiSecrets.NormalizeSecret(new string('x', 9000)), "valore oltre limite rifiutato");
            Check.Equal(token, AiSecrets.NormalizeToken("  \"" + token + "\"  "), "token tra virgolette normalizzato");
            Check.That(!new AiSecrets { DeepSeekApiKey = "sk-top-secret" }.PresenceSummary().Contains("sk-top-secret"), "summary senza segreti");
        }
        finally { TryDelete(temp); }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public int Calls;
        public Func<HttpRequestMessage, HttpResponseMessage> Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Responder(request));
        }
    }

    private static void NetworkTests()
    {
        NetworkPolicy.EnsureEndpoint(new Uri("https://api.deepseek.com/user/balance"), "api.deepseek.com");
        Check.Throws<InvalidOperationException>(() => NetworkPolicy.EnsureEndpoint(new Uri("http://api.deepseek.com/x"), "api.deepseek.com"), "HTTP rifiutato");
        Check.Throws<InvalidOperationException>(() => NetworkPolicy.EnsureEndpoint(new Uri("https://evil.example/x"), "api.deepseek.com"), "host estraneo rifiutato");
        Check.Throws<InvalidOperationException>(() => NetworkPolicy.EnsureEndpoint(new Uri("https://api.deepseek.com:8443/x"), "api.deepseek.com"), "porta esplicita rifiutata");
        Check.Throws<InvalidOperationException>(() => NetworkPolicy.EnsureEndpoint(new Uri("https://user:pass@api.deepseek.com/x"), "api.deepseek.com"), "userinfo rifiutato");
        Check.Throws<InvalidOperationException>(() => NetworkPolicy.EnsureEndpoint(new Uri("https://api.deepseek.com.evil.example/x"), "api.deepseek.com"), "suffisso host rifiutato");

        var stub = new StubHandler();
        stub.Responder = req =>
        {
            if (req.RequestUri!.AbsolutePath == "/redirect")
            {
                var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                r.Headers.Location = new Uri("https://evil.example/collect");
                return r;
            }
            if (req.RequestUri.AbsolutePath == "/big")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2048]) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
        };
        using var client = NetworkPolicy.CreateClient(stub);
        var resp = NetworkPolicy.SendGetAsync(client, new Uri("https://api.deepseek.com/redirect"), ["api.deepseek.com"], new Dictionary<string, string> { ["Authorization"] = "Bearer segreto" }).GetAwaiter().GetResult();
        Check.That(stub.Calls == 1 && (int)resp.StatusCode == 302, "redirect non seguito automaticamente");
        resp.Dispose();

        var big = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2048]) };
        try
        {
            NetworkPolicy.ReadLimitedAsync(big, 1000).GetAwaiter().GetResult();
            Check.That(false, "risposta oltre limite deve lanciare");
        }
        catch (InvalidDataException) { Check.That(true, "risposta oltre limite rifiutata"); }
        var declared = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2000]) };
        declared.Content.Headers.ContentLength = 5000;
        try
        {
            NetworkPolicy.ReadLimitedAsync(declared, 1000).GetAwaiter().GetResult();
            Check.That(false, "Content-Length oltre limite deve lanciare");
        }
        catch (InvalidDataException) { Check.That(true, "Content-Length oltre limite rifiutato"); }
        var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("ciao")) };
        Check.Equal("ciao", NetworkPolicy.ReadStringLimitedAsync(ok, 100).GetAwaiter().GetResult(), "lettura limitata ok");
        Check.That(NetworkPolicy.UserAgent.StartsWith("HWWidgetNext/"), "user agent onesto");
    }

    private static void LocalizationAndFormatTests()
    {
        string temp = TempDir();
        try
        {
            var paths = AppPaths.Resolve(Array.Empty<string>(), temp);
            Loc.Initialize(paths);
            Check.That(Loc.Languages.Count == 14 && Loc.Languages.Any(l => l.Code == "ar-SA"), "14 lingue");
            Loc.Set("en-GB");
            Check.Equal("Balance", Loc.T("Saldo"), "traduzione EN Saldo");
            Check.Equal("App settings", Loc.T("Impostazioni app"), "traduzione EN Impostazioni app");
            Check.Equal("Balance", Loc.T(Loc.T("Saldo")), "idempotenza traduzione");
            Loc.Set("ru-RU");
            Check.Equal("Использование", Loc.T("Uso"), "collisione Uso/Consumo: Uso russo");
            Check.Equal("Расход", Loc.T("Consumo"), "collisione Uso/Consumo: Consumo russo");
            Loc.Set("ar-SA");
            Check.That(Loc.IsRtl, "arabo RTL");
            Loc.Set("xx-XX");
            Check.Equal("it-IT", Loc.Current, "lingua sconosciuta → italiano");
            Check.Equal("it-IT", File.ReadAllText(paths.LanguageFile), "lingua persistita");
            Loc.Initialize(paths);
            Check.Equal("it-IT", Loc.Current, "lingua ricaricata");

            Check.Equal("1,0 MB/s", Formats.Rate(1048576), "formato MB/s");
            Check.Equal("1,0 GB/s", Formats.Rate(1073741824), "formato GB/s");
            Check.Equal("0 B/s", Formats.Rate(-5), "formato negativo → 0");
            Check.Equal("12,5%", Formats.Percent(12.5, 1), "formato percentuale IT");
            Check.Equal("22,0/64,0 GB", Formats.Memory(22, 64), "formato memoria IT");
            Check.Equal("1 Gbps", Formats.LinkRate(1e9), "formato link");
            Check.Equal("n/d", Formats.LinkRate(0), "link assente");
            Check.That(Formats.CurrencyMoney(2.5, "CNY").StartsWith('¥') && Formats.CurrencyMoney(2.5, "USD").StartsWith('$'), "simboli valuta");
            Check.Equal("1,5M", Formats.CompactTokens(1_500_000), "token compatti");
            Check.That(Palette.Dark.Panel.A == 0xFF && !Palette.Dark.IsLight && Palette.Light.IsLight, "palette");
            Check.That(Palette.SwatchList.Length == 8, "8 swatch");
            var brush = ColorUtil.Brush(System.Windows.Media.Color.FromRgb(1, 2, 3));
            Check.That(brush.IsFrozen && ReferenceEquals(brush, ColorUtil.Brush(System.Windows.Media.Color.FromRgb(1, 2, 3))), "brush congelati e in cache");
        }
        finally { TryDelete(temp); }
    }

    private static void LegacyImportTests()
    {
        string temp = TempDir();
        try
        {
            string legacy = Path.Combine(temp, "legacy");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "settings.json"), """
            {"Schema":1,"Id":"main","Name":"","HasPos":true,"Monitor":"\\\\.\\DISPLAY2","OffX":15,"OffY":14,"Width":326,"Height":1003,
             "ShowNet":true,"ShowCpu":true,"ShowGpu":true,"ShowRam":true,"ShowDisk":true,"ShowAi":false,"ShowDs":false,
             "AiProviders":["deepseek","openai","anthropic"],"AiBudgets":{},"ShowSecondary":true,"ShowTitle":false,"Order":[],
             "Layout":"panelgraph","GraphStyleName":"area","Theme":"system","Backdrop":"blur","PanelOpacity":0.015,
             "TextScale":0.92,"RowScale":0.6,"UiScale":0.98,"Colors":{"cpu":"#5CD66E","gpu":"#4CC2FF","ram":"#FF7AC6"},
             "GraphWidthScale":0.3,"GraphHeightScale":0.4,"GraphSeconds":180,"IntervalSeconds":1,"Topmost":false,
             "KeepOnDesktop":true,"Locked":true,"ClickThrough":false,"Closed":false,"SoftwareRender":true}
            """);
            File.WriteAllText(Path.Combine(legacy, "settings-w4.json"), """
            {"Schema":1,"Name":"Deepseek","Layout":"panelgraph","ShowNet":false,"ShowCpu":false,"ShowGpu":false,"ShowRam":false,"ShowDisk":false,
             "ShowDs":true,"TextScale":1.116,"RowScale":2.128,"UiScale":0.85,"GraphWidthScale":0.963,"GraphHeightScale":1.286,
             "PanelOpacity":0.45,"Backdrop":"blur","Theme":"system","Topmost":false,"Closed":false}
            """);
            File.WriteAllText(Path.Combine(legacy, "settings-old.json"), "{rotto");
            File.WriteAllText(Path.Combine(legacy, "keys.dat"), "SEGRETO-NON-COPIARE");
            Directory.CreateDirectory(Path.Combine(legacy, "webview"));
            File.WriteAllText(Path.Combine(legacy, "webview", "cookie"), "cookie-segreto");

            var paths = AppPaths.Resolve(Array.Empty<string>(), Path.Combine(temp, "newdata"));
            var result = LegacyConfigImporter.Import(paths, legacy);
            Check.That(result.Imported == 2 && result.Skipped == 1, "import legacy: 2 widget validi, 1 saltato");
            var store = new SettingsStore(paths);
            var main = store.Load("main");
            Check.That(main.Layout == WidgetLayout.PanelGraph && main.Width == 326 && main.GraphSeconds == 180
                       && main.TextScale == 0.92 && main.RowScale == 0.6 && main.PanelOpacity == 0.015
                       && main.Colors["cpu"] == "#5CD66E" && main.KeepOnDesktop && main.Locked && !main.Topmost,
                "import legacy: campi principali mappati");
            var ds = store.Load("w4");
            Check.That(ds.ShowDeepSeek && !ds.ShowCpu && ds.Name == "Deepseek" && ds.Elements.SequenceEqual(["ds"]), "import legacy: widget DeepSeek");
            Check.That(!File.Exists(Path.Combine(paths.DataDir, "keys.dat")) && !Directory.Exists(Path.Combine(paths.DataDir, "webview"))
                       && !Directory.EnumerateFiles(paths.DataDir, "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("SEGRETO-NON-COPIARE", StringComparison.Ordinal)),
                "import legacy: nessun segreto o profilo web copiato");
            var again = LegacyConfigImporter.Import(paths, legacy);
            Check.That(again.Imported == 0 && again.Messages.Any(m => m.Contains("--force")), "import legacy: rifiuta overwrite senza --force");
            var forced = LegacyConfigImporter.Import(paths, legacy, force: true);
            Check.Equal(2, forced.Imported, "import legacy: --force sovrascrive");
        }
        finally { TryDelete(temp); }
    }

    private static string TempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "HWWidgetNext-tests-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}

public static class SelfTestRunner
{
    public static void Run()
    {
        using var sw = new StringWriter();
        int rc = OfflineSelfTest.Run(sw);
        Check.Equal(0, rc, "OfflineSelfTest exit code");
        Check.That(sw.ToString().Contains("[FAIL]", StringComparison.Ordinal) == false, "OfflineSelfTest senza failure");
        Check.That(!sw.ToString().Contains("sk-test-value", StringComparison.Ordinal), "OfflineSelfTest non stampa segreti di test");
    }
}
