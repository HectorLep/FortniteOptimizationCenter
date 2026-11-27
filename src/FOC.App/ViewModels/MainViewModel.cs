using System.Collections.ObjectModel;
using System.Windows;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Windows.Live;

namespace FOC.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public AppServices Services { get; }
    public ObservableCollection<PageViewModel> Pages { get; } = [];
    private PageViewModel? _selected;
    private string _status = "Leyendo el sistema…";
    private bool _busy;
    private bool _windowVisible = true;

    public DashboardViewModel Dashboard { get; }
    public OptimizationsHubViewModel Hub { get; }
    public AsyncCommand RefreshCommand { get; }

    /// <summary>
    /// Al volver a la ventana, si la última lectura tiene más de 60 s, se vuelve a leer el sistema: así la interfaz
    /// refleja cambios hechos por otras aplicaciones (sin vigilancia en segundo plano).
    /// </summary>
    public async void RefreshIfStale()
    {
        if (_busy || Services.Snapshot is null || DateTimeOffset.Now - Services.Snapshot.At < TimeSpan.FromSeconds(60)) return;
        try { await RefreshAsync(); } catch (Exception ex) { FOC.Core.Infrastructure.FileLog.Warn("Relectura automática", ex); }
    }
    public string VersionText => $"v{Services.Version} · cambios reversibles";

    public static MainViewModel? Instance { get; private set; }

    public MainViewModel(AppServices services)
    {
        Instance = this;
        Services = services;
        Dashboard = new DashboardViewModel(services);
        Hub = new OptimizationsHubViewModel(services);
        Pages.Add(Hub);
        Pages.Add(Dashboard);
        Pages.Add(new InventoryViewModel(services));
        Pages.Add(new OptimizationsViewModel(services, ModuleKind.Fortnite, "Fortnite", ""));
        Pages.Add(new OptimizationsViewModel(services, ModuleKind.Windows, "Windows", ""));
        Pages.Add(new OptimizationsViewModel(services, ModuleKind.Gpu, "GPU NVIDIA", ""));
        Pages.Add(new BenchmarksViewModel(services));
        Pages.Add(new ProfilesViewModel(services));
        Pages.Add(new SecurityViewModel(services));
        Pages.Add(new MaintenanceViewModel(services));
        RefreshCommand = new AsyncCommand(RefreshAsync, () => !_busy);
        services.Live.Sampled += OnSampled;
        _selected = Hub;
    }

    public PageViewModel? SelectedPage
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value) || value is null) return;
            value.OnActivated();
            UpdateLive();
        }
    }

    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }

    /// <summary>Ventana minimizada → se detiene el muestreo en vivo.</summary>
    public void SetWindowVisible(bool visible) { _windowVisible = visible; UpdateLive(); }

    private void UpdateLive() => Services.Live.SetActive(_windowVisible && _selected?.NeedsLive == true);

    private void OnSampled(LiveSample s)
    {
        var app = Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(() => { if (_selected?.NeedsLive == true) _selected.OnSample(s); });
    }

    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(p => Status = $"Leyendo: {p}…");
            await Services.RefreshAsync(progress);
            foreach (var p in Pages) p.OnDataChanged();
            var snap = Services.Snapshot!;
            Status = $"Última lectura {snap.At:HH:mm:ss} · {snap.Facts.Count} datos · {snap.Elapsed.TotalSeconds:0.0} s" + (snap.Issues.Count(i => !i.Expected) is > 0 and var n ? $" · {n} avisos" : "");
            _selected?.OnActivated();
            UpdateLive();
        }
        finally { IsBusy = false; }
    }
}

public sealed class DashboardViewModel : PageViewModel
{
    private readonly AppServices _s;
    private const int Window = 120;
    private readonly List<double> _cpu = [], _gpu = [], _temp = [], _ram = [];

    public DashboardViewModel(AppServices s) : base("Panel", "") 
    {
        _s = s;
        Competition = new CompetitionCardViewModel(s);
        Live = new LiveSelectorViewModel(s, () => MainViewModel.Instance?.SelectedPage == this && Application.Current?.MainWindow?.WindowState != WindowState.Minimized);
    }
    public CompetitionCardViewModel Competition { get; }
    public LiveSelectorViewModel Live { get; }
    public override void OnActivated() { base.OnActivated(); _ = Live.ScanAsync(); }
    public override bool NeedsLive => true;

    private string _cpuValue = "—", _cpuSub = "", _gpuValue = "—", _gpuSub = "", _ramValue = "—", _ramSub = "", _vramValue = "—", _vramSub = "";
    private string _diskValue = "—", _diskSub = "", _fnValue = "—", _fnSub = "", _self = "", _tempNow = "—", _liveError = "";
    private double[] _cpuS = [], _gpuS = [], _tempS = [], _ramS = [];
    private IReadOnlyList<InfoRow> _hw = [], _stab = [], _fn = [], _bench = [];
    private IReadOnlyList<CountChip> _counts = [];

    public string CpuValue { get => _cpuValue; set => Set(ref _cpuValue, value); }
    public string CpuSub { get => _cpuSub; set => Set(ref _cpuSub, value); }
    public string GpuValue { get => _gpuValue; set => Set(ref _gpuValue, value); }
    public string GpuSub { get => _gpuSub; set => Set(ref _gpuSub, value); }
    public string RamValue { get => _ramValue; set => Set(ref _ramValue, value); }
    public string RamSub { get => _ramSub; set => Set(ref _ramSub, value); }
    public string VramValue { get => _vramValue; set => Set(ref _vramValue, value); }
    public string VramSub { get => _vramSub; set => Set(ref _vramSub, value); }
    public string DiskValue { get => _diskValue; set => Set(ref _diskValue, value); }
    public string DiskSub { get => _diskSub; set => Set(ref _diskSub, value); }
    public string FnValue { get => _fnValue; set => Set(ref _fnValue, value); }
    public string FnSub { get => _fnSub; set => Set(ref _fnSub, value); }
    public string TempNow { get => _tempNow; set => Set(ref _tempNow, value); }
    public string SelfUsage { get => _self; set => Set(ref _self, value); }
    public string LiveError { get => _liveError; set => Set(ref _liveError, value); }
    public double[] CpuSeries { get => _cpuS; set => Set(ref _cpuS, value); }
    public double[] GpuSeries { get => _gpuS; set => Set(ref _gpuS, value); }
    public double[] TempSeries { get => _tempS; set => Set(ref _tempS, value); }
    public double[] RamSeries { get => _ramS; set => Set(ref _ramS, value); }
    public IReadOnlyList<InfoRow> HardwareRows { get => _hw; set => Set(ref _hw, value); }
    public IReadOnlyList<InfoRow> StabilityRows { get => _stab; set => Set(ref _stab, value); }
    public IReadOnlyList<InfoRow> FortniteRows { get => _fn; set => Set(ref _fn, value); }
    public IReadOnlyList<InfoRow> BenchmarkRows { get => _bench; set => Set(ref _bench, value); }
    public IReadOnlyList<CountChip> Counts { get => _counts; set => Set(ref _counts, value); }
    public string FpsNote => "FPS y frametimes en vivo: no disponibles en la v0.1. Requieren Intel PresentMon (ETW, sin inyección), cuya descarga está pendiente de su autorización. Mientras tanto, importe capturas en Benchmarks. La latencia de entrada no se mide: haría falta hardware dedicado.";

    private static void Push(List<double> l, double? v) { l.Add(v ?? double.NaN); if (l.Count > Window) l.RemoveAt(0); }

    public override void OnSample(LiveSample s)
    {
        Push(_cpu, s.CpuPct); Push(_gpu, s.GpuPct); Push(_temp, s.GpuTempC); Push(_ram, s.RamUsedGB / s.RamTotalGB * 100);
        CpuSeries = [.. _cpu]; GpuSeries = [.. _gpu]; TempSeries = [.. _temp]; RamSeries = [.. _ram];

        CpuValue = $"{Fmt.N(s.CpuPct)} %";
        CpuSub = $"Núcleo más cargado {Fmt.N(s.CpuMaxCorePct)} % · {Fmt.N(s.CpuMHz)} MHz";
        GpuValue = $"{Fmt.N(s.GpuPct)} %";
        GpuSub = $"{Fmt.N(s.GpuTempC)} °C · " + (s.GpuPowerW is { } pw ? $"{pw:0} W" : s.GpuPowerRaw is { } p ? $"potencia {p} (controlador)" : "potencia —") + (s.GpuCoreMHz is { } mhz ? $" · {mhz:0} MHz" : "");
        TempNow = $"{Fmt.N(s.GpuTempC)} °C";
        RamValue = $"{s.RamUsedGB.ToString("0.0", Fmt.Es)} / {s.RamTotalGB.ToString("0.0", Fmt.Es)} GB";
        RamSub = $"Memoria comprometida {s.CommitGB.ToString("0.0", Fmt.Es)} de {s.CommitLimitGB.ToString("0.0", Fmt.Es)} GB ({s.CommitGB / s.CommitLimitGB * 100:0} %)";
        double? vramTotal = _s.Snapshot?.Facts.GetNumber("gpu.vramMB");
        VramValue = s.VramUsedMB is { } v ? $"{v / 1024:0.0} GB".Replace('.', ',') : "—";
        VramSub = vramTotal is { } t ? $"de {t / 1024:0} GB dedicados" : "";
        DiskValue = $"{Fmt.N(s.DiskActivePct)} %";
        DiskSub = $"{Fmt.N(s.DiskMBps, "0.0")} MB/s · latencia {Fmt.N(s.DiskLatencyMs, "0.0")} ms (todos los discos)";
        FnValue = s.FortniteRunning ? "En ejecución" : "Cerrado";
        FnSub = s.FortniteRunning ? $"RAM {Fmt.N(s.FortniteRamMB)} MB · CPU {Fmt.N(s.FortniteCpuPct, "0.0")} %"
            : "Versión " + (_s.Snapshot?.Facts.Get("fortnite.version") ?? "—").Replace("++Fortnite+Release-", "").Replace("-Windows", "");
        SelfUsage = $"Esta aplicación: {s.SelfCpuPct.ToString("0.0", Fmt.Es)} % de CPU · {s.SelfRamMB:0} MB de RAM. El muestreo se detiene al salir del Panel o minimizar.";
        LiveError = _s.Live.Error is { } e ? "Aviso del muestreo: " + e : "";
    }

    public override void OnDataChanged()
    {
        var snap = _s.Snapshot;
        if (snap is null) return;
        Competition.Update();
        var f = snap.Facts;
        string G(string k) => f.Get(k) ?? "—";

        HardwareRows =
        [
            new("Procesador", $"{G("cpu.name").Replace("(R)", "").Replace("(TM)", "").Replace(" CPU", "")} · {G("cpu.cores")} núcleos / {G("cpu.threads")} hilos"),
            new("Tarjeta gráfica", $"{f.Get("gpu.model") ?? G("gpu.name")} · {Fmt.N(f.GetNumber("gpu.vramMB") / 1024)} GB"),
            new("Controlador de GPU", f.GetBool("gpu.isNvidia") == true ? $"NVIDIA {G("gpu.nv.driver")} ({G("gpu.driver.version")})" : G("gpu.driver.version")),
            new("Memoria", $"{Fmt.N(f.GetNumber("mem.totalGB"), "0")} GB {G("mem.type")} {G("mem.configuredMTs")} MT/s" + (f.GetBool("mem.dualChannel") == true ? " · doble canal" : "")),
            new("Placa base", $"{G("board.product")} · BIOS {G("bios.version")}"),
            new("Pantalla", $"{G("display.width")}×{G("display.height")} a {G("display.refreshHz")} Hz · FreeSync {G("display.freesync.min")}-{G("display.freesync.max")} Hz"),
            new("Sistema", $"{G("os.name")} {G("os.displayVersion")} ({G("os.build")}.{G("os.ubr")})"),
            new("Discos", string.Join(" · ", Enumerable.Range('C', 24).Select(i => (char)i).Where(l => f.Get($"disk.{l}.totalGB") is not null)
                .Select(l => $"{l}: {Fmt.N(f.GetNumber($"disk.{l}.freeGB"))} GB libres ({G($"disk.{l}.media")})"))),
        ];

        var st = snap.Stability;
        int hangs = (int)(f.GetNumber("stab.gpuHangs30d") ?? -1);
        StabilityRows =
        [
            new("Bloqueos de GPU (30 días)", hangs < 0 ? "No verificado" : $"{hangs}" + (st.LastGpuHang is { } lh ? $" · último {lh:dd-MM HH:mm} (hace {(DateTime.Now - lh).TotalDays:0.#} días)" : ""), hangs switch { < 0 => Palette.Muted, 0 => Palette.Good, _ => Palette.Critical }),
            new("Apagados sin cierre limpio (30 días)", $"{st.UnexpectedShutdowns}", st.UnexpectedShutdowns == 0 ? Palette.Good : Palette.Critical),
            new("Instantáneas perdidas (30 días)", $"{st.SnapshotLosses} eventos volsnap", st.SnapshotLosses == 0 ? Palette.Good : Palette.Warn),
            new("Windows", f.GetBool("os.supported") == false ? $"{G("os.displayVersion")} sin soporte desde {G("os.endOfServicing")}" : $"{G("os.displayVersion")} con soporte", Palette.Level(f.GetBool("os.supported"))),
            new("Firewall", f.GetBool("sec.firewall.private") == true && f.GetBool("sec.firewall.public") == true ? "Activado (Privado y Público)" : "Revisar", Palette.Level(f.GetBool("sec.firewall.private") == true && f.GetBool("sec.firewall.public") == true)),
            new("Defender", $"Tiempo real {Fmt.YesNo(f.GetBool("sec.defender.realtime"))} · Protección contra alteraciones {Fmt.YesNo(f.GetBool("sec.defender.tamper"))}", f.GetBool("sec.defender.tamper") == true ? Palette.Good : Palette.Warn),
            new("Respaldo en otro disco", f.GetBool("disk.backup.separatePhysical") == true ? $"{G("backup.latest")} en D: (disco físico distinto, comprobado)" : "No verificado", Palette.Level(f.GetBool("disk.backup.separatePhysical"))),
        ];

        FortniteRows = f.GetBool("fortnite.installed") != true ? [new("Fortnite", "No se encontró la instalación", Palette.Muted)] :
        [
            new("Versión", G("fortnite.version").Replace("++Fortnite+Release-", "").Replace("-Windows", "")),
            new("Instalación", $"{G("fortnite.installPath")} ({G("fortnite.installMedia")})"),
            new("Modo de renderizado", f.Get("fortnite.api") ?? "—", Palette.Level(f.GetBool("fortnite.perfMode"))),
            new("Resolución", $"{G("fortnite.resX")}×{G("fortnite.resY")} · 3D {G("fortnite.resolutionQuality")} %"),
            new("Límite de FPS / V-Sync", $"{G("fortnite.frameRateLimit")} FPS / {(f.GetBool("fortnite.vsync") == true ? "activado" : "desactivado")}"),
            new("Streaming de cosméticos", G("fortnite.cosmeticStreaming") + $" · caché {Fmt.N(f.GetNumber("fortnite.downloadCacheGB"), "0.0")} GB en C:"),
        ];

        _s.Benchmarks.EnsureLoaded();
        var last = _s.Benchmarks.Monitor.OrderByDescending(m => m.Start).FirstOrDefault();
        var pm = _s.Benchmarks.PresentMon.LastOrDefault();
        var rows = new List<InfoRow>();
        if (last is not null)
        {
            var t = last.Summarize("GPU_TempC", true); var c = last.Summarize("CPU_Pct", true); var g = last.Summarize("GPU_3D_Pct", true); var cm = last.Summarize("Commit_Pct");
            rows.Add(new("Última sesión del monitor", $"{last.Start:dd-MM HH:mm} · {last.Duration.TotalMinutes:0} min · {last.FortniteSamples * 2 / 60.0:0} min con Fortnite"));
            rows.Add(new("Temperatura GPU en juego", $"media {Fmt.N(t.Avg, "0.0")} °C · máx. {Fmt.N(t.Max)} °C"));
            rows.Add(new("Uso medio en juego", $"CPU {Fmt.N(c.Avg)} % · GPU 3D {Fmt.N(g.Avg)} %"));
            rows.Add(new("Memoria comprometida máx.", $"{Fmt.N(cm.Max)} %"));
        }
        else rows.Add(new("Monitor", "No hay sesiones en la carpeta de mediciones de la auditoría", Palette.Muted));
        rows.Add(pm is not null
            ? new("Última captura PresentMon", $"{pm.Name}: {pm.Stats.AvgFps:0} FPS medios · 1 % low {pm.Stats.Low1Fps:0}")
            : new("PresentMon", "Sin capturas importadas (FPS y 1 % low)", Palette.Muted));
        BenchmarkRows = rows;

        Counts = _s.Evaluations.GroupBy(e => e.State).OrderBy(g => g.Key)
            .Select(g => new CountChip($"{Palette.Icon(g.Key)} {Labels.Of(g.Key)}", g.Count(), Palette.For(g.Key))).ToList();
    }
}

public sealed record InventorySectionViewModel(string Title, string Glyph, IReadOnlyList<InfoRow> Rows);

public sealed class InventoryViewModel(AppServices s) : PageViewModel("Inventario", "")
{
    private IReadOnlyList<InventorySectionViewModel> _sections = [];
    public IReadOnlyList<InventorySectionViewModel> Sections { get => _sections; private set => Set(ref _sections, value); }

    public override void OnDataChanged()
    {
        var snap = s.Snapshot;
        if (snap is null) return;
        var list = snap.Inventory.Sections.Select(x => new InventorySectionViewModel(x.Title, x.Glyph, x.Items.Select(i => new InfoRow(i.Label, i.Value)).ToList())).ToList();
        list.Add(new("Aplicaciones de inicio", "", snap.Startup.OrderByDescending(e => e.Enabled == true).ThenBy(e => e.Name)
            .Select(e => new InfoRow(e.Name, $"{(e.Enabled == true ? "Habilitada" : "Deshabilitada")} · {e.Location}", e.Enabled == true ? Palette.Accent : Palette.Muted)).ToList()));
        list.Add(new("Procesos con más memoria", "", snap.TopProcesses.Select(p => new InfoRow(p.Name + (p.Count > 1 ? $" ({p.Count})" : ""), $"{p.WorkingSetMB:0} MB")).ToList()));
        var unread = snap.Facts.Unavailable.Select(kv => new InfoRow(kv.Key, kv.Value, Palette.Muted))
            .Concat(snap.Issues.Where(i => !i.Expected).Select(i => new InfoRow(i.Probe, i.Message, Palette.Warn))).ToList();
        if (unread.Count > 0) list.Add(new("Datos no disponibles (se muestran como 'Sin verificar')", "", unread));
        list.Add(new("Tiempos de lectura", "", snap.ProbeTimes.Select(kv => new InfoRow(kv.Key, $"{kv.Value.TotalMilliseconds:0} ms")).ToList()));
        Sections = list;
    }
}
