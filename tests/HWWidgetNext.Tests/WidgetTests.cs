using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using HWWidgetNext.Ui;

namespace HWWidgetNext.Tests;

/// <summary>
/// Test offline di grafici e delle cinque viste widget. Fixture deterministiche, nessuna
/// finestra reale, nessuna rete/registro; i PNG di verifica finiscono in
/// artifacts/screenshots/.
/// </summary>
public static class WidgetTests
{
    private static readonly DateTime BaseUtc = new(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ArtUtc = new(2026, 6, 15, 9, 55, 0, DateTimeKind.Utc);

    public static void Run()
    {
        TestSeriesWindowAndCapacity();
        TestSparklineStylesAndEdgeCases();
        TestFiveLayoutsFitAndGraphCounts();
        TestGraphConfigurationAndAutoScale();
        TestPersistentUpdateAndNoDuplicatePush();
        TestAiSectionAndDeepSeek();
        TestPartialSnapshotsAndSecondaryOption();
        TestAccessibleButtonsAndDetailContentHooks();
        TestExtraHeightFitAndDispose();
        SaveVerificationScreenshots();
    }

    // ------------------------------------------------------------------ fixture

    private static WidgetConfig FullConfig(WidgetLayout layout)
    {
        var c = new WidgetConfig
        {
            Id = "test",
            Name = "TEST",
            Layout = layout,
            Theme = AppTheme.Dark,
            ShowNetwork = true,
            ShowCpu = true,
            ShowGpu = true,
            ShowRam = true,
            ShowDisk = true,
            ShowAi = true,
            ShowDeepSeek = true,
            ShowSecondary = true,
            ShowTitle = layout is WidgetLayout.Panel or WidgetLayout.PanelGraph,
            GraphStyle = GraphStyle.Area,
            GraphSeconds = 60,
            IntervalSeconds = 1,
            TextScale = 1,
            RowScale = 1,
            UiScale = 1,
            GraphWidthScale = 1,
            GraphHeightScale = 1,
            AiProviders = new List<string> { "deepseek", "openai", "anthropic" },
            AiBudgets = new Dictionary<string, double> { ["deepseek"] = 5, ["openai"] = 10, ["anthropic"] = 20 },
        };
        return c.Sanitized();
    }

    private static SensorSnapshot Snapshot(int tick)
    {
        DateTime ts = BaseUtc.AddSeconds(tick);
        double cpu = Math.Clamp(38 + 26 * Math.Sin(tick * 0.29) + 8 * Math.Sin(tick * 0.71), 1, 99);
        var cores = new List<CoreLoad>();
        for (int i = 0; i < 8; i++)
            cores.Add(new CoreLoad($"Core {i}", Math.Clamp(20 + i * 5 + 25 * Math.Sin(tick * 0.3 + i * 0.6), 0, 100)));
        double gpu = Math.Clamp(31 + 18 * Math.Cos(tick * 0.22), 1, 99);
        double vramUsed = 2.6 + 0.35 * Math.Sin(tick * 0.17);
        var engines = new List<EngineLoad>
        {
            new("3D", Math.Clamp(28 + 22 * Math.Cos(tick * 0.25), 0, 100)),
            new("Copy", 7),
            new("Video", 3),
        };
        var cpuM = new CpuMetrics(cpu, 4200 + 250 * Math.Sin(tick * 0.13), 5000, "AMD Ryzen Test 8-Core", cores);
        var gpuM = new GpuMetrics(true, "NVIDIA Test GPU", gpu, 22, vramUsed, 12, 55 + 3 * Math.Sin(tick * 0.11), 93 + 6 * Math.Cos(tick * 0.19), 200, 1890, 1, engines);
        var ramM = new RamMetrics(22.1, 64, 34.5, "6000 MT/s");
        double read = 36_000 + 25_000 * (0.5 + 0.5 * Math.Sin(tick * 0.4));
        double write = 720_000 + 260_000 * (0.5 + 0.5 * Math.Cos(tick * 0.34));
        var volumes = new List<VolumeInfo> { new("C:", 512.0, 214.5), new("D:", 1024.0, 701.2) };
        var diskM = new DiskMetrics(true, read, write, volumes);
        double down = 1_900_000 + 900_000 * (0.5 + 0.5 * Math.Sin(tick * 0.43));
        double up = 18_000 + 12_000 * (0.5 + 0.5 * Math.Cos(tick * 0.31));
        var interfaces = new List<NetworkInterfaceInfo>
        {
            new("Ethernet", "Intel Test Ethernet", 1_000_000_000, true),
            new("Wi-Fi", "Test Wi-Fi", 866_000_000, false),
        };
        var netM = new NetworkMetrics(down, up, 1_000_000_000, "Ethernet", "Intel Test Ethernet", interfaces);

        var models = new List<DeepSeekModel>
        {
            new() { Key = "chat", Name = "deepseek-chat", Tokens = 8_500_000, Requests = 1200, Hit = 6_200_000, Miss = 1_400_000, Out = 900_000, Cost = 1.42 },
            new() { Key = "reasoner", Name = "deepseek-reasoner", Tokens = 4_100_000, Requests = 310, Hit = 900_000, Miss = 1_800_000, Out = 1_400_000, Cost = 3.28 },
            new() { Key = "v3", Name = "deepseek-v3.2", Tokens = 1_250_000, Requests = 95, Hit = 420_000, Miss = 500_000, Out = 330_000, Cost = 0.37 },
        };
        var days = new List<DeepSeekDay>();
        double[] tokensPerDay = { 3_100_000, 5_600_000, 4_200_000, 7_800_000, 2_400_000, 6_900_000, 8_300_000 };
        for (int i = 0; i < 7; i++)
        {
            DateOnly date = new(2026, 6, 9 + i);
            days.Add(new DeepSeekDay
            {
                Date = date,
                Tokens = tokensPerDay[i],
                Cost = 0.35 + i * 0.19,
                Label = date.ToString("dd/MM", CultureInfo.InvariantCulture),
            });
        }
        string dsBalance = Formats.CurrencyMoney(12.34, "CNY");
        string dsSpent = Formats.CurrencyMoney(8.90, "CNY");
        var deep = new DeepSeekUsage
        {
            Balance = dsBalance,
            Currency = "CNY",
            Spent = dsSpent,
            BalanceValue = 12.34,
            Available = true,
            TodayCost = "¥1.20",
            MonthCost = "¥8.90",
            TodayValue = 1.20,
            MonthValue = 8.90,
            Models = models,
            Days = days,
            FetchedUtc = ArtUtc,
            UsageOk = true,
        };
        var ai = new AiSnapshot
        {
            FetchedUtc = ArtUtc,
            Deep = deep,
            DeepSeekBalance = dsBalance,
            DeepSeekValue = 12.34,
            DeepSeekSpent = dsSpent,
            OpenAiMonth = Formats.Money(3.50),
            OpenAiMonthValue = 3.50,
            AnthropicMonth = Formats.Money(2.10),
            AnthropicMonthValue = 2.10,
            CodexTokens = "1,2 M",
            ClaudeTokens = "900 K",
        };
        return new SensorSnapshot(ts, cpuM, gpuM, ramM, diskM, netM, ai);
    }

    // ------------------------------------------------------------------ serie e grafici

    private static void TestSeriesWindowAndCapacity()
    {
        var buffer = new SeriesBuffer("cap", 1200);
        for (int i = 0; i < 1500; i++) buffer.Push(BaseUtc.AddSeconds(i), i);
        Check.Equal(1200, buffer.Count, "ring buffer: capacità rispettata");
        Check.Equal(1200, buffer.Capacity, "ring buffer: capacità dichiarata");
        Check.Equal(BaseUtc.AddSeconds(1499), buffer.LatestTimestampUtc!.Value, "ring buffer: ultimo timestamp");
        Check.Equal(61, buffer.CountInWindow(60), "finestra 60 s a 1 s: 61 campioni inclusi");
        Check.Equal(31, buffer.CountInWindow(30), "finestra 30 s a 1 s: 31 campioni inclusi");
        Check.Equal(300.0, buffer[0].TimestampUtc.Subtract(BaseUtc).TotalSeconds, "indice 0 = più vecchio conservato");

        var sparse = new SeriesBuffer("sparse", 10);
        foreach (int s in new[] { 0, 5, 10, 20, 40, 80 }) sparse.Push(BaseUtc.AddSeconds(s), s);
        Check.Equal(3, sparse.CountInWindow(60), "finestra temporale: 20, 40, 80 in 60 s");
        Check.Equal(1, sparse.CountInWindow(10), "finestra temporale: solo 80 in 10 s");
        Check.Equal(6, sparse.CountInWindow(1000), "finestra ampia: tutti i campioni");

        var spark = new Sparkline { Series = buffer, WindowSeconds = 60, Height = 40, Width = 258, GraphStyle = GraphStyle.Line, VMax = 0 };
        Check.Equal(61, spark.VisibleSampleCount, "Sparkline: finestra visibile per tempo");

        var store = new WidgetSeriesStore();
        SeriesBuffer first = store.Get("k");
        var store2 = new WidgetSeriesStore(4);
        Check.Equal(1200, first.Capacity, "store: capacità predefinita");
        Check.Equal(4, store2.Capacity, "store: capacità personalizzata");
        first.Push(BaseUtc, 1);
        Check.That(ReferenceEquals(first, store.Get("k")), "store: stessa serie su richieste successive");
    }

    private static Sparkline MakeSpark(SeriesBuffer buffer, GraphStyle style, double vmax = 0, int width = 258, int height = 48)
        => new()
        {
            Series = buffer,
            GraphStyle = style,
            VMax = vmax,
            WindowSeconds = 60,
            Width = width,
            Height = height,
            StrokeA = ColorUtil.Brush(Color.FromRgb(0x4C, 0xC2, 0xFF)),
            StrokeB = ColorUtil.Brush(Color.FromRgb(0x6C, 0xCB, 0x5F)),
            BaselineBrush = ColorUtil.Brush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
        };

    private static byte[] RenderBytes(FrameworkElement element, int width, int height)
    {
        element.Width = width;
        element.Height = height;
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(element);
        var pixels = new byte[width * height * 4];
        bmp.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static bool BytesDiffer(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return true;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return true;
        return false;
    }

    private static void TestSparklineStylesAndEdgeCases()
    {
        var buffer = new SeriesBuffer("shape", 100);
        double[] values = { 20, 84, 18, 72, 30, 90, 16, 60 };
        for (int i = 0; i < values.Length; i++) buffer.Push(BaseUtc.AddSeconds(i), values[i]);

        byte[] line = RenderBytes(MakeSpark(buffer, GraphStyle.Line, 0), 258, 48);
        byte[] step = RenderBytes(MakeSpark(buffer, GraphStyle.Step, 0), 258, 48);
        byte[] area = RenderBytes(MakeSpark(buffer, GraphStyle.Area, 0), 258, 48);
        Check.That(BytesDiffer(line, step), "Step produce una bitmap diversa da Line");
        Check.That(BytesDiffer(line, area), "Area produce una bitmap diversa da Line");

        byte[] barsDual = RenderBytes(MakeSpark(buffer, GraphStyle.Bars, 0), 258, 48);
        Check.That(barsDual.Any(b => b != 0), "Bars disegna pixel");

        var one = new SeriesBuffer("one", 10);
        one.Push(BaseUtc, 42);
        byte[] oneBar = RenderBytes(MakeSpark(one, GraphStyle.Bars, 0), 258, 40);
        Check.That(oneBar.Any(b => b != 0), "Bars con un solo campione disegna senza divisioni per zero");

        var empty = new SeriesBuffer("empty", 10);
        byte[] emptyPx = RenderBytes(MakeSpark(empty, GraphStyle.Area, 0), 258, 48);
        Check.That(emptyPx.All(b => b == 0), "Area senza campioni non disegna e non lancia");
    }

    // ------------------------------------------------------------------ cinque layout

    private static int ExpectedGraphCount(WidgetConfig c)
    {
        int n = 0;
        foreach (string el in c.Elements)
        {
            switch (c.Layout)
            {
                case WidgetLayout.Rows:
                case WidgetLayout.Tiles:
                    if (el is not ("ai" or "ds")) n++;
                    break;
                case WidgetLayout.Cards:
                    if (el is "ai" or "ds") break;
                    n += el switch
                    {
                        "net" => 2,
                        "cpu" => c.ShowSecondary ? 2 : 1,
                        "gpu" => c.ShowSecondary ? 3 : 2,
                        "ram" => 1,
                        "disk" => 2,
                        _ => 0,
                    };
                    break;
                case WidgetLayout.Panel:
                    if (el == "ds") n++;
                    break;
                case WidgetLayout.PanelGraph:
                    n += el switch
                    {
                        "cpu" => 1,
                        "gpu" => c.ShowSecondary ? 3 : 2,
                        "ram" => 1,
                        "disk" => 2,
                        "net" => 2,
                        "ds" => 1,
                        _ => 0,
                    };
                    break;
            }
        }
        return n;
    }

    private static double MeasureView(WidgetView view, double width)
    {
        view.Root.Measure(new Size(width, double.PositiveInfinity));
        return view.Root.DesiredSize.Height;
    }

    private static void TestFiveLayoutsFitAndGraphCounts()
    {
        var layouts = new[] { WidgetLayout.Rows, WidgetLayout.Cards, WidgetLayout.Tiles, WidgetLayout.Panel, WidgetLayout.PanelGraph };
        foreach (WidgetLayout layout in layouts)
        {
            WidgetConfig cfg = FullConfig(layout);
            foreach (double width in new[] { 220.0, 340.0, 520.0 })
            {
                try
                {
                    var store = new WidgetSeriesStore();
                    var view = new WidgetView(cfg, Palette.Dark, store, width);
                    double h0 = MeasureView(view, width);
                    Check.That(h0 > 0 && double.IsFinite(h0), $"{layout}@{width}: altezza naturale > 0 ({h0:0.0})");
                    Check.Equal(ExpectedGraphCount(cfg), view.GraphCount, $"{layout}@{width}: numero grafici");
                    view.Bind(Snapshot(0));
                    view.Bind(Snapshot(1));
                    double h1 = MeasureView(view, width);
                    Check.That(h1 > 0 && double.IsFinite(h1), $"{layout}@{width}: altezza dopo Bind > 0 ({h1:0.0})");
                    Check.That(h1 >= h0 - 1, $"{layout}@{width}: i Bind non riducono l'altezza");
                    view.Dispose();
                }
                catch (Exception ex)
                {
                    Check.That(false, $"{layout}@{width}: eccezione {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }

    private static void TestPersistentUpdateAndNoDuplicatePush()
    {
        WidgetConfig cfg = FullConfig(WidgetLayout.Rows);
        var store = new WidgetSeriesStore();
        var view = new WidgetView(cfg, Palette.Dark, store, 340);
        view.Bind(Snapshot(0));
        view.Bind(Snapshot(1));
        SeriesBuffer cpu = store.Get("rows.cpu.main");
        Check.Equal(2, cpu.Count, "Bind(true): due campioni distinct");
        view.Bind(Snapshot(1), pushSamples: false);
        view.Bind(Snapshot(1), pushSamples: false);
        Check.Equal(2, cpu.Count, "Bind(false) non aggiunge doppioni");

        view.Bind(Snapshot(1)); // stesso timestamp: il ring buffer ignora il replay
        Check.Equal(2, cpu.Count, "stesso timestamp non duplica la serie");
        view.Dispose();

        var rebuilt = new WidgetView(cfg, Palette.Dark, store, 340);
        Check.That(ReferenceEquals(cpu, store.Get("rows.cpu.main")), "rebuild: la serie storica è la stessa");
        Check.Equal(2, store.Get("rows.cpu.main").Count, "rebuild: storico conservato");
        rebuilt.Bind(Snapshot(2), pushSamples: false);
        Check.Equal(2, store.Get("rows.cpu.main").Count, "rebuild + Bind(false) non aggiunge campioni");
        rebuilt.Bind(Snapshot(3), pushSamples: true);
        Check.Equal(3, store.Get("rows.cpu.main").Count, "dopo rebuild il Bind(true) riprende");

        double measure = MeasureView(rebuilt, 340);
        Check.That(measure > 0, "vista ricostruita misurabile");
        rebuilt.Dispose();
        view.Bind(Snapshot(4)); // vista dismessa: nessun effetto
        Check.Equal(3, store.Get("rows.cpu.main").Count, "Bind dopo Dispose ignorato");
    }

    private static List<Sparkline> CollectSparklines(DependencyObject root)
    {
        var result = new List<Sparkline>();
        var seen = new HashSet<DependencyObject>();
        void Walk(DependencyObject d)
        {
            if (!seen.Add(d)) return;
            if (d is Sparkline spark) result.Add(spark);
            foreach (object child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject o) Walk(o);
            if (d is Visual)
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                    Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return result;
    }

    private static void TestGraphConfigurationAndAutoScale()
    {
        foreach (WidgetLayout layout in new[] { WidgetLayout.Rows, WidgetLayout.Cards, WidgetLayout.Tiles, WidgetLayout.Panel, WidgetLayout.PanelGraph })
        {
            WidgetConfig cfg = FullConfig(layout);
            cfg.GraphStyle = GraphStyle.Step;
            cfg.GraphSeconds = 300;
            var store = new WidgetSeriesStore();
            var view = new WidgetView(cfg, Palette.Dark, store, 340);
            view.Bind(Snapshot(0));
            view.Bind(Snapshot(1));
            List<Sparkline> sparks = CollectSparklines(view.Root);
            Check.Equal(view.GraphCount, sparks.Count, $"{layout}: GraphCount corrisponde alle Sparkline nell'albero");
            var metricSparks = sparks.Where(s => s.Series?.Key != "ds.days").ToList();
            Check.That(metricSparks.All(s => s.GraphStyle == GraphStyle.Step), $"{layout}: GraphStyle propagato ai grafici delle metriche");
            Check.That(metricSparks.All(s => Math.Abs(s.WindowSeconds - 300) < 0.001), $"{layout}: GraphSeconds propagato alla finestra temporale");
            var dsChart = sparks.Where(s => s.Series?.Key == "ds.days").ToList();
            if (layout is WidgetLayout.Panel or WidgetLayout.PanelGraph)
            {
                Check.That(dsChart.Count == 1 && dsChart[0].GraphStyle == GraphStyle.Bars && dsChart[0].VMax == 0,
                    $"{layout}: grafico DeepSeek dedicato = barre, auto-scala, finestra giorni");
            }
            var netOrDisk = sparks.Where(s => s.Series != null &&
                (s.Series.Key.Contains(".net.", StringComparison.Ordinal) || s.Series.Key.Contains(".disk.", StringComparison.Ordinal)))
                .ToList();
            if (layout != WidgetLayout.Panel)
            {
                Check.That(netOrDisk.Count > 0, $"{layout}: grafici rete/disco presenti");
                Check.That(netOrDisk.All(s => s.VMax == 0), $"{layout}: rete e disco usano auto-scala (VMax=0)");
            }
            view.Dispose();
        }
    }

    // ------------------------------------------------------------------ AI e DeepSeek

    private static List<TextBlock> CollectTexts(DependencyObject root)
    {
        var result = new List<TextBlock>();
        var seen = new HashSet<DependencyObject>();
        void Walk(DependencyObject d)
        {
            if (!seen.Add(d)) return;
            if (d is TextBlock tb) result.Add(tb);
            foreach (object child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject o) Walk(o);
            if (d is Visual)
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                    Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return result;
    }

    private static List<Button> CollectButtons(DependencyObject root)
    {
        var result = new List<Button>();
        var seen = new HashSet<DependencyObject>();
        void Walk(DependencyObject d)
        {
            if (!seen.Add(d)) return;
            if (d is Button b) result.Add(b);
            foreach (object child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject o) Walk(o);
            if (d is Visual)
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                    Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return result;
    }

    private static void TestAiSectionAndDeepSeek()
    {
        WidgetConfig cfg = FullConfig(WidgetLayout.PanelGraph);
        var store = new WidgetSeriesStore();
        var view = new WidgetView(cfg, Palette.Dark, store, 340);
        view.Bind(Snapshot(0));
        List<string> texts = CollectTexts(view.Root).Select(t => t.Text).ToList();
        Check.Equal(3, texts.Count(t => t == "Rimasto"), "AI: una riga Rimasto per ciascun provider attivo");
        Check.Equal(3, texts.Count(t => t == "Consumato"), "AI: una riga Consumato per provider");
        Check.Equal(3, texts.Count(t => t == "Token totali"), "AI: una riga Token totali per provider");
        Check.That(texts.Contains("DeepSeek") && texts.Contains("ChatGPT") && texts.Contains("Claude"), "AI: intestazioni dei tre provider");
        string dsBalance = Formats.CurrencyMoney(12.34, "CNY");
        string dsSpent = Formats.CurrencyMoney(8.90, "CNY");
        Check.That(texts.Contains(dsBalance), "AI: DeepSeek rimasto = saldo");
        Check.That(texts.Contains(Formats.Money(6.50)), "AI: OpenAI rimasto = budget - speso");
        Check.That(texts.Contains(Formats.Money(17.90)), "AI: Anthropic rimasto = budget - speso");
        Check.That(texts.Contains("1,2 M") && texts.Contains("900 K"), "AI: token Codex e Claude");
        Check.That(texts.Contains(dsSpent) && texts.Contains(Formats.Money(3.50)), "AI: consumato DeepSeek/OpenAI");
        Check.That(texts.Contains("Saldo") && texts.Contains("Oggi") && texts.Contains("Mese") && texts.Contains("Consumo"), "DeepSeek: saldo, oggi/mese, consumo");
        Check.That(texts.Contains("deepseek-chat") && texts.Contains("deepseek-reasoner") && texts.Contains("deepseek-v3.2"), "DeepSeek: massimo 3 modelli");
        Check.That(texts.Any(t => t.StartsWith("Totale ", StringComparison.Ordinal)), "DeepSeek: totale grafico");
        Check.That(texts.Contains("09/06") && texts.Contains("15/06"), "DeepSeek: etichette date ultimi 7 giorni");
        Check.Equal(1, CollectButtons(view.Root).Count(b => AutomationProperties.GetName(b).StartsWith("Aggiorna", StringComparison.OrdinalIgnoreCase)), "DeepSeek: pulsante refresh accessibile");
        view.Dispose();

        // Nessun fallback a DeepSeek: con solo OpenAI attivo non deve comparire DeepSeek.
        WidgetConfig onlyOpenAi = FullConfig(WidgetLayout.Rows);
        onlyOpenAi.ShowDeepSeek = false;
        onlyOpenAi.AiProviders = new List<string> { "openai" };
        var store2 = new WidgetSeriesStore();
        var view2 = new WidgetView(onlyOpenAi, Palette.Dark, store2, 340);
        view2.Bind(Snapshot(0));
        List<string> t2 = CollectTexts(view2.Root).Select(t => t.Text).ToList();
        Check.That(t2.Contains("ChatGPT"), "AI senza fallback: mostra il provider attivo");
        Check.That(!t2.Any(t => t.Contains("DeepSeek", StringComparison.OrdinalIgnoreCase)), "AI senza fallback: nessun DeepSeek");
        Check.That(!t2.Any(t => t.Contains("Claude", StringComparison.OrdinalIgnoreCase)), "AI senza fallback: nessun Claude");
        Check.That(t2.Contains(Formats.Money(6.50)), "AI senza fallback: budget OpenAI corretto");
        view2.Dispose();

        // DeepSeek compatto fuori da panel/panelgraph: saldo/speso, nessun grafico dedicato.
        WidgetConfig rows = FullConfig(WidgetLayout.Rows);
        var store3 = new WidgetSeriesStore();
        var view3 = new WidgetView(rows, Palette.Dark, store3, 340);
        view3.Bind(Snapshot(0));
        List<string> t3 = CollectTexts(view3.Root).Select(t => t.Text).ToList();
        Check.That(t3.Any(t => t.Contains("Saldo " + dsBalance, StringComparison.Ordinal) && t.Contains("Speso " + dsSpent, StringComparison.Ordinal)), "DeepSeek compatto in rows: saldo/speso");
        Check.That(!t3.Contains("Consumo"), "DeepSeek compatto: nessun grafico Consumo");
        Check.Equal(5, view3.GraphCount, "DeepSeek compatto: nessun grafico vuoto");
        Check.That(!t3.Contains("09/06"), "DeepSeek compatto: nessuna etichetta del grafico giornaliero");
        view3.Dispose();

        // Tema chiaro: overlay scuri (non bianchi invisibili) e testi presenti.
        WidgetConfig lightCfg = FullConfig(WidgetLayout.PanelGraph);
        lightCfg.Theme = AppTheme.Light;
        var store4 = new WidgetSeriesStore();
        var light = new WidgetView(lightCfg, Palette.Light, store4, 340);
        light.Bind(Snapshot(0));
        Check.That(CollectTexts(light.Root).Any(t => t.Text == dsBalance), "tema chiaro: DeepSeek popolato");
        light.Dispose();
    }

    private static void TestAccessibleButtonsAndDetailContentHooks()
    {
        WidgetConfig cfg = FullConfig(WidgetLayout.PanelGraph);
        var store = new WidgetSeriesStore();
        var view = new WidgetView(cfg, Palette.Dark, store, 340);
        view.Bind(Snapshot(0));
        List<Button> buttons = CollectButtons(view.Root);
        var detailNames = buttons.Select(b => AutomationProperties.GetName(b))
            .Where(n => n.StartsWith("Dettagli ", StringComparison.OrdinalIgnoreCase)).ToList();
        Check.Equal(5, detailNames.Count, "dettagli: 5 pulsanti icona accessibili in panelgraph");
        foreach (string needed in new[] { "Dettagli CPU", "Dettagli GPU", "Dettagli RAM", "Dettagli DISCO", "Dettagli NET" })
            Check.That(detailNames.Contains(needed), $"dettagli: nome accessibile '{needed}'");
        Check.That(buttons.Where(b => detailNames.Contains(AutomationProperties.GetName(b))).All(b => b.Focusable && b.ToolTip is string tip && tip.Length > 0), "dettagli: focus e tooltip presenti");
        string? refreshName = buttons.Select(b => AutomationProperties.GetName(b))
            .FirstOrDefault(n => n.StartsWith("Aggiorna", StringComparison.OrdinalIgnoreCase));
        Check.That(!string.IsNullOrEmpty(refreshName), "refresh: nome accessibile e tooltip");
        view.Dispose();
    }

    private static void TestPartialSnapshotsAndSecondaryOption()
    {
        // Snapshot parziale: GPU/disco/rete assenti e AI vuota non devono rompere nulla.
        SensorSnapshot empty = Snapshot(0) with
        {
            Gpu = GpuMetrics.Empty,
            Disk = DiskMetrics.Empty,
            Network = NetworkMetrics.Empty,
            Ai = AiSnapshot.Empty,
        };
        foreach (WidgetLayout layout in new[] { WidgetLayout.Rows, WidgetLayout.Cards, WidgetLayout.Tiles, WidgetLayout.Panel, WidgetLayout.PanelGraph })
        {
            try
            {
                WidgetConfig cfg = FullConfig(layout);
                var store = new WidgetSeriesStore();
                var view = new WidgetView(cfg, Palette.Dark, store, 340);
                view.Bind(empty);
                view.Bind(empty with { CapturedUtc = BaseUtc.AddSeconds(1) });
                double h = MeasureView(view, 340);
                Check.That(h > 0 && double.IsFinite(h), $"{layout}: snapshot parziale misurabile");
                Check.Equal(ExpectedGraphCount(cfg), view.GraphCount, $"{layout}: grafici invariati con dati parziali");
                if (layout == WidgetLayout.PanelGraph)
                {
                    List<string> texts = CollectTexts(view.Root).Select(t => t.Text).ToList();
                    Check.That(texts.Any(t => t.Contains("token di utilizzo non impostato", StringComparison.Ordinal)), "DeepSeek senza uso: hint mostrato");
                    Check.That(texts.Count(t => t == "n/d") >= 6, "dati parziali: n/d mostrati");
                }
                view.Dispose();
            }
            catch (Exception ex)
            {
                Check.That(false, $"{layout}: eccezione con snapshot parziale {ex.GetType().Name}: {ex.Message}");
            }
        }

        // ShowSecondary=false riduce le righe/grafici previsti.
        foreach (WidgetLayout layout in new[] { WidgetLayout.Cards, WidgetLayout.PanelGraph })
        {
            WidgetConfig cfg = FullConfig(layout);
            cfg.ShowSecondary = false;
            var store = new WidgetSeriesStore();
            var view = new WidgetView(cfg, Palette.Dark, store, 340);
            Check.Equal(ExpectedGraphCount(cfg), view.GraphCount, $"{layout}: grafici con ShowSecondary=false");
            view.Bind(Snapshot(0));
            Check.That(MeasureView(view, 340) > 0, $"{layout}: misura con ShowSecondary=false");
            view.Dispose();
        }
    }

    private static void TestExtraHeightFitAndDispose()
    {
        WidgetConfig cfg = FullConfig(WidgetLayout.PanelGraph);
        var store = new WidgetSeriesStore();
        var natural = new WidgetView(cfg, Palette.Dark, store, 340);
        var fit = new WidgetView(cfg, Palette.Dark, store, 340, 0.7);
        var extra = new WidgetView(cfg, Palette.Dark, store, 340, 1, 24);
        double hNatural = MeasureView(natural, 340);
        double hFit = MeasureView(fit, 340);
        double hExtra = MeasureView(extra, 340);
        Check.That(hFit < hNatural, $"fit 0.7 riduce l'altezza ({hFit:0.0} < {hNatural:0.0})");
        Check.That(hExtra > hNatural, $"extraGraphHeight aumenta l'altezza ({hExtra:0.0} > {hNatural:0.0})");
        natural.Dispose();
        fit.Dispose();
        extra.Dispose();
        natural.Dispose(); // idempotente
        Check.That(true, "Dispose ripetuto non lancia");
    }

    // ------------------------------------------------------------------ PNG di verifica

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "HWWidget.Next.sln"))) return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return Environment.CurrentDirectory;
    }

    private static void SavePng(WidgetView view, double innerWidth, bool light, string path)
    {
        const double padX = 12, padY = 10, padBottom = 12;
        Color hostColor = light ? Color.FromRgb(0xF3, 0xF4, 0xF7) : Color.FromRgb(0x1A, 0x1A, 0x1E);
        var host = new Border
        {
            Background = new SolidColorBrush(hostColor),
            Padding = new Thickness(padX, padY, padX, padBottom),
            Child = view.Root,
        };
        double canvasWidth = Math.Ceiling(innerWidth + padX * 2);
        host.Measure(new Size(canvasWidth, double.PositiveInfinity));
        double height = Math.Ceiling(host.DesiredSize.Height);
        host.Arrange(new Rect(0, 0, canvasWidth, height));
        host.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)canvasWidth, (int)height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream fs = File.Create(path);
        encoder.Save(fs);
    }

    private static void SaveVerificationScreenshots()
    {
        string dir = Path.Combine(FindRepoRoot(), "artifacts", "screenshots");
        Directory.CreateDirectory(dir);
        foreach (WidgetLayout layout in new[] { WidgetLayout.Rows, WidgetLayout.Cards, WidgetLayout.Tiles, WidgetLayout.Panel, WidgetLayout.PanelGraph })
        {
            try
            {
                WidgetConfig cfg = FullConfig(layout);
                var store = new WidgetSeriesStore();
                var view = new WidgetView(cfg, Palette.Dark, store, 340);
                for (int i = 0; i < 48; i++) view.Bind(Snapshot(i));
                MeasureView(view, 340);
                string file = Path.Combine(dir, $"widget-{layout.ToString().ToLowerInvariant()}.png");
                SavePng(view, 340, false, file);
                Check.That(File.Exists(file) && new FileInfo(file).Length > 1000, $"PNG {Path.GetFileName(file)} creato");
                view.Dispose();
            }
            catch (Exception ex)
            {
                Check.That(false, $"PNG {layout}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Variante chiara per l'ispezione del tema e del blocco DeepSeek.
        try
        {
            WidgetConfig cfg = FullConfig(WidgetLayout.PanelGraph);
            cfg.Theme = AppTheme.Light;
            var store = new WidgetSeriesStore();
            var view = new WidgetView(cfg, Palette.Light, store, 340);
            for (int i = 0; i < 48; i++) view.Bind(Snapshot(i));
            MeasureView(view, 340);
            string file = Path.Combine(dir, "widget-panelgraph-light.png");
            SavePng(view, 340, true, file);
            Check.That(File.Exists(file) && new FileInfo(file).Length > 1000, "PNG widget-panelgraph-light.png creato");
            view.Dispose();
        }
        catch (Exception ex)
        {
            Check.That(false, $"PNG light: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
