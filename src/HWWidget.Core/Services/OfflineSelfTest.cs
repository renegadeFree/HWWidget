using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Models;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Services;

/// <summary>
/// Diagnostica offline (`HWWidgetNext.exe --selftest`): nessuna rete, nessun registro,
/// nessun segreto reale, directory temporanea casuale rimossa al termine.
/// </summary>
public static class OfflineSelfTest
{
    public static int Run(TextWriter output)
    {
        int passed = 0, failed = 0;
        void Check(bool ok, string name)
        {
            if (ok) { passed++; output.WriteLine("[OK] " + name); }
            else { failed++; output.WriteLine("[FAIL] " + name); }
        }

        string temp = Path.Combine(Path.GetTempPath(), "HWWidgetNext-selftest-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            var paths = AppPaths.Resolve(Array.Empty<string>(), temp);
            Check(AppPaths.IsValidWidgetId("main") && AppPaths.IsValidWidgetId("w12") && !AppPaths.IsValidWidgetId("../x") && !AppPaths.IsValidWidgetId("a/b"),
                "ID widget: allowlist e path traversal");
            Check(paths.WidgetFile("main").StartsWith(paths.WidgetsDir, StringComparison.OrdinalIgnoreCase), "Percorso widget contenuto nella data dir");

            var cfg = new WidgetConfig
            {
                Id = "main", Width = double.NaN, Height = -50, PanelOpacity = 99, TextScale = double.PositiveInfinity,
                IntervalSeconds = 7, GraphSeconds = 11, Colors = new() { ["cpu"] = "not-a-color", ["bad"] = "#112233" },
                Order = new() { "cpu", "bogus", "cpu" }, AiProviders = new() { "deepseek", "evil" },
                AiBudgets = new() { ["openai"] = double.NaN, ["anthropic"] = 12 },
            }.Sanitized();
            Check(double.IsFinite(cfg.Width) && cfg.Width >= 140 && cfg.Height == 70, "Config: dimensioni finite e clampate");
            Check(cfg.PanelOpacity == 1 && cfg.TextScale == 1 && cfg.IntervalSeconds == 1 && cfg.GraphSeconds == 60, "Config: scala/opzioni normalizzate");
            Check(!cfg.Colors.ContainsKey("cpu") && !cfg.Colors.ContainsKey("bad"), "Config: colori non validi rimossi");
            Check(cfg.Order.SequenceEqual(["cpu"]), "Config: ordine filtrato e deduplicato");
            Check(cfg.AiProviders.SequenceEqual(["deepseek"]) && cfg.AiBudgets.Count == 1 && cfg.AiBudgets["anthropic"] == 12, "Config: provider/budget normalizzati");

            var store = new SettingsStore(paths);
            store.Save(cfg);
            var loaded = store.Load("main");
            Check(loaded.Id == "main" && loaded.ShowCpu && loaded.Width == cfg.Width, "SettingsStore: round-trip atomico");
            Check(store.UsedIds().Contains("main"), "SettingsStore: elenco istanze");

            var presetsOk = WidgetPresets.All.All(p =>
            {
                var c = new WidgetConfig { Id = "w2" };
                WidgetPresets.Apply(c, p);
                c.Sanitized();
                return c.Elements.Count == p.Elements.Length && c.Elements.All(e => p.Elements.Contains(e));
            });
            Check(presetsOk, "Preset: ogni preset mostra esattamente i propri elementi (niente Disco residuo)");

            // DPAPI reale, ma solo su una directory temporanea casuale creata qui.
            var secrets = new SecretStore(paths);
            var input = new AiSecrets { DeepSeekApiKey = "sk-test-value", DeepSeekUsageToken = "eyJ-test-token-value", OpenAiAdminKey = "oa-test", AnthropicAdminKey = "an-test" };
            secrets.Save(input);
            Check(File.Exists(paths.SecretsFile), "SecretStore: file scritto");
            byte[] raw = File.ReadAllBytes(paths.SecretsFile);
            Check(raw.Length > 16 && !System.Text.Encoding.UTF8.GetString(raw).Contains("sk-test-value", StringComparison.Ordinal), "SecretStore: nessun segreto in chiaro su disco");
            var back = secrets.Load();
            Check(back.DeepSeekApiKey == input.DeepSeekApiKey && back.DeepSeekUsageToken == input.DeepSeekUsageToken && back.OpenAiAdminKey == input.OpenAiAdminKey && back.AnthropicAdminKey == input.AnthropicAdminKey,
                "SecretStore: round-trip DPAPI");
            Check(!File.Exists(paths.SecretsFile + ".bak"), "SecretStore: nessun backup dei segreti");
            secrets.Clear();
            Check(!File.Exists(paths.SecretsFile) && !secrets.Load().HasAny, "SecretStore: cancellazione effettiva");

            Loc.Initialize(paths);
            Check(Loc.Languages.Count >= 14, "Localizzazione: catalogo lingue caricato");
            Loc.Set("en-GB");
            Check(Loc.T("Saldo") == "Balance" && Loc.T("Impostazioni app") == "App settings", "Localizzazione: traduzione inglese");
            Loc.Set("it-IT");
            Check(Loc.T("Saldo") == "Saldo", "Localizzazione: italiano");

            Check(Palette.Dark.IsLight == false && Palette.Light.IsLight, "Tema: palette dark/light");
            Check(Formats.Rate(1048576) == "1,0 MB/s" && Formats.Rate(0) == "0 B/s", "Formattazione: velocità");
            Check(Formats.CurrencyMoney(12.5, "CNY").StartsWith('¥') && Formats.CurrencyMoney(12.5, "USD").StartsWith('$'), "Formattazione: valute DeepSeek");
        }
        catch (Exception ex)
        {
            failed++;
            output.WriteLine("[FAIL] Eccezione: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
        }
        output.WriteLine($"Selftest offline: {passed} superati, {failed} falliti");
        return failed == 0 ? 0 : 1;
    }
}
