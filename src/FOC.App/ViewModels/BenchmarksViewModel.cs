using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using FOC.App.Services;
using FOC.Core.Benchmarks;
using FOC.Windows;
using Microsoft.Win32;

namespace FOC.App.ViewModels;

public sealed record ChartViewModel(string Title, string Unit, IReadOnlyList<double> Values, double Min, double Max, Brush Stroke, double SecondsPerPoint, string Summary);

public sealed record HitchRow(string Source, string Start, string Minutes, string Count, string PerMinute, string Over100, string Over300, string Units);

public sealed record MetricRow(string Metric, string A, string B, string Delta, string Verdict, Brush VerdictBrush);

/// <summary>Una sesión de medición: del monitor de la auditoría o una captura de PresentMon.</summary>
public sealed class SessionViewModel
{
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public MonitorSession? Monitor { get; init; }
    public PresentMonSession? PresentMon { get; init; }
    public string Display => $"{Kind} · {Name}";
    public override string ToString() => Display;
}

public sealed class BenchmarksViewModel : PageViewModel
{
    private readonly AppServices _s;
    private SessionViewModel? _selected, _a, _b;
    private IReadOnlyList<InfoRow> _rows = [];
    private IReadOnlyList<ChartViewModel> _charts = [];
    private IReadOnlyList<HitchRow> _hitches = [];
    private IReadOnlyList<MetricRow> _comparison = [];
    private IReadOnlyList<string> _caveats = [];
    private string _hitchSource = "", _message = "", _reportText = "";
    private ComparisonReport? _lastReport;
    private bool _loaded;

    public ObservableCollection<SessionViewModel> Sessions { get; } = [];
    public AsyncCommand ImportCommand { get; }
    public AsyncCommand AnalyzeLogsCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand OpenPresentMonPageCommand { get; }
    public RelayCommand OpenReportsCommand { get; }

    public BenchmarksViewModel(AppServices s) : base("Benchmarks", "")
    {
        _s = s;
        ImportCommand = new AsyncCommand(ImportAsync);
        AnalyzeLogsCommand = new AsyncCommand(AnalyzeLogsAsync);
        CompareCommand = new RelayCommand(Compare, () => A is not null && B is not null && A != B && A.Kind == B.Kind);
        ExportCommand = new RelayCommand(Export, () => _lastReport is not null);
        OpenPresentMonPageCommand = new RelayCommand(() => ShellLauncher.OpenOfficialPage("https://github.com/GameTechDev/PresentMon"));
        OpenReportsCommand = new RelayCommand(() => ShellLauncher.ShowInExplorer(_s.Paths.Reports, _s.Paths));
    }

    public SessionViewModel? Selected { get => _selected; set { if (Set(ref _selected, value)) ShowSession(value); } }
    public SessionViewModel? A { get => _a; set => Set(ref _a, value); }
    public SessionViewModel? B { get => _b; set => Set(ref _b, value); }
    public IReadOnlyList<InfoRow> Rows { get => _rows; private set => Set(ref _rows, value); }
    public IReadOnlyList<ChartViewModel> Charts { get => _charts; private set => Set(ref _charts, value); }
    public IReadOnlyList<HitchRow> Hitches { get => _hitches; private set => Set(ref _hitches, value); }
    public string HitchSource { get => _hitchSource; private set => Set(ref _hitchSource, value); }
    public IReadOnlyList<MetricRow> Comparison { get => _comparison; private set => Set(ref _comparison, value); }
    public IReadOnlyList<string> Caveats { get => _caveats; private set => Set(ref _caveats, value); }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public string ReportText { get => _reportText; private set => Set(ref _reportText, value); }

    public IReadOnlyList<InfoRow> PresentMonStatus =>
    [
        new("Estado", _s.Snapshot?.Facts.GetBool("proc.presentmon.running") == true ? "PresentMon en ejecución" : "No instalado por esta aplicación (descarga pendiente de su autorización)", Palette.Warn),
        new("Compatibilidad", "Usa el seguimiento de eventos de Windows (ETW): no inyecta código ni toca el proceso del juego ni Easy Anti-Cheat."),
        new("Requisitos", "Consola de administrador o pertenecer al grupo 'Usuarios del registro de rendimiento'. Versión 2.x para GPUBusy."),
        new("Uso en la v0.1", "Capture fuera de la app (p. ej. PresentMon --process_name FortniteClient-Win64-Shipping.exe --output_file captura.csv) e impórtela aquí."),
        new("Qué mide", "FPS, frametimes, percentiles, 1 % y 0,1 % low (con ≥ 30.000 fotogramas), GPUBusy. DisplayLatency es solo una aproximación: no es la latencia de entrada."),
    ];

    public override void OnActivated()
    {
        if (_loaded) return;
        _loaded = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        Message = "Cargando las mediciones de la auditoría…";
        await Task.Run(_s.Benchmarks.EnsureLoaded);
        Sessions.Clear();
        foreach (var m in _s.Benchmarks.Monitor.OrderByDescending(m => m.Start))
            Sessions.Add(new SessionViewModel
            {
                Kind = "Monitor", Name = m.Name.Replace("monitor_", ""), Monitor = m,
                Subtitle = $"{m.Start:dd-MM-yyyy HH:mm} · {m.Duration.TotalMinutes:0} min · {m.FortniteSamples * 2 / 60.0:0} min con Fortnite"
            });
        foreach (var p in _s.Benchmarks.PresentMon) AddPresentMon(p);
        ShowHitches(_s.Benchmarks.AuditHitches, "CSV de tirones de la auditoría (línea base del 8-nov; duración aproximada por el primer y el último tirón)");
        Message = _s.Benchmarks.Errors.Count > 0 ? string.Join(" · ", _s.Benchmarks.Errors) : $"{Sessions.Count} sesiones del monitor de la auditoría ({_s.Paths.AuditMeasurements}).";
        Selected ??= Sessions.FirstOrDefault();
        if (Sessions.Count >= 2) { A = Sessions.FirstOrDefault(x => x.Name.Contains("20261108_230706")) ?? Sessions[1]; B = Sessions.FirstOrDefault(x => x.Name.Contains("20261109_003000")) ?? Sessions[0]; }
    }

    private void AddPresentMon(PresentMonSession p) =>
        Sessions.Insert(0, new SessionViewModel
        {
            Kind = "PresentMon", Name = p.Name, PresentMon = p,
            Subtitle = $"{p.Stats.Frames:N0} fotogramas · {p.Stats.DurationSec:0} s · {p.Capture.Application}"
        });

    private void ShowSession(SessionViewModel? s)
    {
        if (s?.Monitor is { } m)
        {
            SeriesSummary S(string c, bool fn = true) => m.Summarize(c, fn);
            var t = S("GPU_TempC"); var g = S("GPU_3D_Pct"); var c = S("CPU_Pct"); var core = S("CPU_NucleoMax_Pct"); var cm = S("Commit_Pct", false); var dpc = S("CPU_DPC_Pct");
            Rows =
            [
                new("Periodo", $"{m.Start:dd-MM-yyyy HH:mm:ss} → {m.End:HH:mm:ss} ({m.Duration.TotalMinutes:0} min, {m.Times.Count} muestras)"),
                new("Con Fortnite abierto", $"{m.FortniteSamples * 2 / 60.0:0.#} min (las cifras 'en juego' usan solo esas muestras)"),
                new("Temperatura GPU en juego", $"media {Fmt.N(t.Avg, "0.0")} °C · máx. {Fmt.N(t.Max)} °C", t.Max is >= 85 ? Palette.Critical : Palette.Good),
                new("Uso GPU 3D en juego", $"media {Fmt.N(g.Avg, "0.0")} % · máx. {Fmt.N(g.Max)} %"),
                new("Uso CPU en juego", $"media {Fmt.N(c.Avg, "0.0")} % · núcleo más cargado {Fmt.N(core.Avg, "0.0")} % de media"),
                new("Memoria comprometida", $"máx. {Fmt.N(cm.Max, "0.0")} %", cm.Max is >= 85 ? Palette.Warn : Palette.Good),
                new("Tiempo DPC", $"media {Fmt.N(dpc.Avg, "0.00")} % · máx. {Fmt.N(dpc.Max, "0.0")} %"),
                new("FPS", "El monitor no mide FPS ni frametimes (para eso, PresentMon).", Palette.Muted),
            ];
            ChartViewModel C(string col, string title, string unit, double min, double max, Brush b)
            {
                var sm = m.Summarize(col, false);
                return new(title, unit, m.Series(col), min, max, b, 2, $"media {Fmt.N(sm.Avg, "0.0")} · máx. {Fmt.N(sm.Max, "0.0")} {unit}");
            }
            Charts =
            [
                C("GPU_TempC", "Temperatura de la GPU", "°C", 30, 90, Palette.Accent),
                C("GPU_3D_Pct", "Uso de GPU 3D", "%", 0, 100, Palette.Accent),
                C("CPU_Pct", "Uso de CPU", "%", 0, 100, Palette.Accent),
                C("Commit_Pct", "Memoria comprometida", "%", 0, 100, Palette.Accent),
            ];
        }
        else if (s?.PresentMon is { } p)
        {
            var st = p.Stats;
            var ratio = p.Capture.GpuBusyRatio;
            Rows =
            [
                new("Aplicación", $"{p.Capture.Application} · columna {p.Capture.FrameTimeColumn}"),
                new("Duración", $"{st.DurationSec:0} s · {st.Frames:N0} fotogramas", st.ValidDuration ? Palette.Good : Palette.Warn),
                new("FPS medio", st.AvgFps.ToString("0.0", Fmt.Es)),
                new("1 % low (1000 / P99)", st.Low1Fps.ToString("0.0", Fmt.Es)),
                new("0,1 % low (1000 / P99,9)", st.Low01Fps is { } l ? l.ToString("0.0", Fmt.Es) : "No se informa (< 30.000 fotogramas)"),
                new("Frametime P50 / P95 / P99", $"{st.MedianMs:0.00} / {st.P95Ms:0.00} / {st.P99Ms:0.00} ms"),
                new("Desviación típica", $"{st.StdDevMs:0.00} ms · {st.PctOver2xMedian:0.00} % de fotogramas > 2× la mediana"),
                new("Picos", $"> 50 ms: {st.Over50Ms} ({st.Over50PerMin:0.0}/min) · > 100 ms: {st.Over100Ms} ({st.Over100PerMin:0.0}/min) · máx. {st.MaxMs:0} ms"),
                new("GPUBusy / frametime", ratio is { } r ? $"{r * 100:0} % → {(r >= 0.9 ? "limitado por la GPU" : "no limitado por la GPU (CPU, motor o límite de FPS)")}" : "No disponible en esta captura", Palette.Muted),
                .. st.Notes.Concat(p.Capture.Notes).Select(n => new InfoRow("Nota", n, Palette.Muted)),
            ];
            Charts = [new("Frametime por fotograma", "ms", p.Capture.FrameTimesMs, 0, double.NaN, Palette.Accent, 0, $"P99 {st.P99Ms:0.0} ms · máx. {st.MaxMs:0} ms")];
        }
        else { Rows = []; Charts = []; }
    }

    private void ShowHitches(IEnumerable<HitchSession> sessions, string source)
    {
        HitchSource = source;
        Hitches = sessions.Select(h => new HitchRow(h.Source, h.StartUtc?.ToLocalTime().ToString("dd-MM HH:mm") ?? "—", h.Minutes.ToString("0", Fmt.Es) + (h.MinutesApproximate ? "*" : ""),
            h.Count.ToString(Fmt.Es), h.PerMinute.ToString("0.00", Fmt.Es), h.Over100.ToString(Fmt.Es), h.Over300.ToString(Fmt.Es),
            string.Join(", ", h.ByUnit.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} {kv.Value}")))).ToList();
    }

    private async Task AnalyzeLogsAsync()
    {
        Message = "Analizando los logs de Fortnite (solo las líneas de tirones)…";
        var list = await Task.Run(_s.Benchmarks.AnalyzeFortniteLogs);
        ShowHitches(list.OrderByDescending(h => h.StartUtc), $"Logs actuales de Fortnite ({list.Count} sesiones de más de 30 s) · tirones ≥ ~60 ms registrados por el juego");
        Message = $"{list.Count} sesiones analizadas.";
        _s.SafeAudit("benchmark", $"Análisis de tirones en {list.Count} logs de Fortnite");
    }

    private async Task ImportAsync()
    {
        var dlg = new OpenFileDialog { Title = "Importar captura CSV de PresentMon", Filter = "CSV de PresentMon (*.csv)|*.csv", CheckFileExists = true };
        if (dlg.ShowDialog() != true) return;
        var file = dlg.FileName;
        Message = "Importando " + Path.GetFileName(file) + "…";
        var s = await Task.Run(() => _s.Benchmarks.ImportPresentMon(file));
        AddPresentMon(s);
        Selected = Sessions[0];
        Message = $"Importado: {s.Stats.Frames:N0} fotogramas.";
        _s.SafeAudit("benchmark", $"Captura PresentMon importada: {Path.GetFileName(file)}", new Dictionary<string, string> { ["fotogramas"] = s.Stats.Frames.ToString(), ["fps_medio"] = s.Stats.AvgFps.ToString("0.0") });
    }

    private void Compare()
    {
        if (A is null || B is null) return;
        _lastReport = A.Monitor is { } ma && B.Monitor is { } mb ? SessionComparison.CompareMonitor(ma, mb)
            : A.PresentMon is { } pa && B.PresentMon is { } pb ? SessionComparison.Compare(pa.Name, pa.Stats, pb.Name, pb.Stats) : null;
        if (_lastReport is null) return;
        Comparison = _lastReport.Metrics.Select(m => new MetricRow($"{m.Metric} ({m.Unit})", Fmt.N(m.A, "0.0"), Fmt.N(m.B, "0.0"),
            m.Delta is { } d ? $"{d.ToString("+0.0;-0.0;0", Fmt.Es)} ({(m.DeltaPct is { } p ? p.ToString("+0.0;-0.0;0", Fmt.Es) + " %" : "—")})" : "—",
            m.Verdict, m.Verdict switch { "Mejor" => Palette.Good, "Peor" => Palette.Serious, _ => Palette.Muted })).ToList();
        Caveats = _lastReport.Caveats;
        ReportText = "";
    }

    private void Export()
    {
        if (_lastReport is null) return;
        var file = Path.Combine(_s.Paths.Reports, $"comparacion_{DateTime.Now:yyyyMMdd_HHmmss}.md");
        File.WriteAllText(file, SessionComparison.ToMarkdown(_lastReport, $"Comparación: {_lastReport.NameA} frente a {_lastReport.NameB}"));
        ReportText = "Informe guardado en " + file;
        _s.SafeAudit("exportacion", "Informe de comparación exportado", new Dictionary<string, string> { ["archivo"] = file });
        ShellLauncher.ShowInExplorer(file, _s.Paths);
    }
}
