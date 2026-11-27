using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Simulation;
using FOC.Windows;
using FOC.Windows.Live;

namespace FOC.App.ViewModels;

public sealed record DetailField(string Label, IReadOnlyList<string> Lines);

/// <summary>Una optimización tal como se muestra: estado, compatibilidad y la ficha completa del módulo 7.</summary>
public sealed class OptimizationItemViewModel : ObservableObject
{
    private bool _checked;
    public EvaluationResult Eval { get; }
    public OptimizationManifest M => Eval.Manifest;

    public OptimizationItemViewModel(EvaluationResult e) => Eval = e;

    public string Id => M.Id;
    public string Name => M.Name;
    public string Section => M.Section;
    public string StateLabel => $"{Palette.Icon(Eval.State)} {Labels.Of(Eval.State)}";
    public Brush StateBrush => Palette.For(Eval.State);
    public bool HasCompatibility => M.Compatibility.Count > 0;
    public string CompatLabel => HasCompatibility ? Labels.Of(Eval.Compatibility) : "Compatibilidad: no aplica";
    public Brush CompatBrush => HasCompatibility ? Palette.For(Eval.Compatibility) : Palette.Muted;
    public string RiskLabel => $"Riesgo {Labels.Of(M.Risk).ToLowerInvariant()}";
    public string Subtitle => $"{M.Id}{(M.AuditRef is { Length: > 0 } r && r != "—" ? " · auditoría " + r : "")} · {RiskLabel}{(M.RequiresAdmin ? " · administrador" : "")}{(M.RequiresReboot ? " · reinicio" : "")}";
    public bool IsSelectable => Eval.State is not (OptimizationState.Aplicado or OptimizationState.NoRecomendado or OptimizationState.NoCompatible);
    public bool IsChecked { get => _checked; set { if (IsSelectable) Set(ref _checked, value); } }
    public bool IsDiscarded => Eval.State is OptimizationState.NoRecomendado or OptimizationState.NoCompatible;
    public string StateReason => Eval.StateReason;
    public string Description => M.Description;
    public bool HasSettings => M.Application.SettingsUri is not null || M.Reversion.SettingsUri is not null;
    public RelayCommand OpenSettingsCommand => new(() => ShellLauncher.OpenSettings(M.Application.SettingsUri ?? M.Reversion.SettingsUri));

    public IReadOnlyList<DetailField> Fields
    {
        get
        {
            static string Ok(Tri t) => t switch { Tri.True => "✓", Tri.False => "✗", _ => "?" };
            var current = Eval.CurrentValues.Count == 0
                ? ["No se puede leer automáticamente: " + M.Detection.Method]
                : Eval.CurrentValues.Select(v => $"{v.Key} = {v.Value ?? "(no disponible)"}  [{v.Source}]").ToList();
            var list = new List<DetailField>
            {
                new("Estado actual", current),
                new("Estado propuesto", [M.ProposedState is { Length: > 0 } p ? p : "—"]),
                new("Impacto esperado", [M.ExpectedImpact]),
                new($"Evidencia ({M.Evidence.Level})", [M.Evidence.Summary, .. M.Evidence.Sources.Select(s => "Fuente: " + s)]),
                new("Compatibilidad con su equipo", M.Compatibility.Count == 0 ? ["No aplica (ajuste descartado o informativo)."] :
                    Eval.CompatibilityDetails.Select(c => $"{Ok(c.Result)} {c.Explanation}" + (c.Actual is not null ? $" (actual: {c.Actual})" : "")).ToList()),
                new("Riesgo", [Labels.Of(M.Risk) + (M.RiskNotes is { } rn ? $": {rn}" : "")]),
                new("Privilegios necesarios", [M.RequiresAdmin ? "Administrador: se pedirá una autorización específica para este cambio." : "Usuario estándar."]),
                new("Necesita reiniciar", [M.RequiresReboot ? "Sí" : "No"]),
                new("Cómo medir el resultado", [M.RecommendedTest is { Length: > 0 } t ? t : "No aplica."]),
            };
            var mode = M.Application.Mode switch
            {
                ApplicationMode.Manual => "Manual, guiado (no hay una vía automática oficial y segura)",
                ApplicationMode.Automatizable => "Automatizable con una API oficial (se habilitará en la 2.ª entrega, con su aprobación)",
                _ => "No aplica"
            };
            if (M.Application.Mode != ApplicationMode.NoAplica)
            {
                list.Add(new($"Cómo aplicarlo · {mode}", M.Application.Steps.Select((s, i) => $"{i + 1}. {s}").ToList()));
                list.Add(new("Procedimiento de reversión", M.Reversion.Steps.Select((s, i) => $"{i + 1}. {s}").ToList()));
            }
            if (M.Backup.Count > 0) list.Add(new("Respaldo previo", M.Backup));
            if (M.ConflictsWith.Count > 0) list.Add(new("Incompatible con", M.ConflictsWith));
            return list;
        }
    }
}

public sealed record FilterOption(string Label, Func<OptimizationItemViewModel, bool> Predicate);

public sealed class OptimizationsViewModel : PageViewModel
{
    private readonly AppServices _s;
    private OptimizationItemViewModel? _selected;
    private FilterOption _filter;
    private IReadOnlyList<InfoRow> _header = [];
    private IReadOnlyList<InfoRow> _live = [];
    private string _summary = "";
    public ModuleKind Module { get; }
    public ObservableCollection<OptimizationItemViewModel> Items { get; } = [];
    public ICollectionView ItemsView { get; }
    public IReadOnlyList<FilterOption> Filters { get; }
    public RelayCommand SimulateCommand { get; }
    public RelayCommand ClearCommand { get; }

    public OptimizationsViewModel(AppServices s, ModuleKind module, string title, string glyph) : base(title, glyph)
    {
        _s = s;
        Module = module;
        FortniteCard = module == ModuleKind.Fortnite ? new FortniteCardViewModel(s) : null;
        Filters =
        [
            new("Todos", _ => true),
            new("Por hacer", i => i.Eval.State is OptimizationState.Disponible or OptimizationState.PendienteDePrueba or OptimizationState.RequiereIntervencionManual),
            new("Aplicados", i => i.Eval.State == OptimizationState.Aplicado),
            new("No compatibles y descartados", i => i.IsDiscarded),
        ];
        _filter = Filters[0];
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(OptimizationItemViewModel.Section)));
        ItemsView.Filter = o => o is OptimizationItemViewModel i && _filter.Predicate(i);
        SimulateCommand = new RelayCommand(Simulate, () => Items.Any(i => i.IsChecked));
        ClearCommand = new RelayCommand(() => { foreach (var i in Items) i.IsChecked = false; }, () => Items.Any(i => i.IsChecked));
    }

    public override bool NeedsLive => Module == ModuleKind.Gpu;
    /// <summary>Solo en la página Fortnite: tarjeta del perfil competitivo y de las opciones del launcher.</summary>
    public FortniteCardViewModel? FortniteCard { get; }
    public override void OnActivated() { base.OnActivated(); FortniteCard?.Update(); }
    public OptimizationItemViewModel? SelectedItem { get => _selected; set => Set(ref _selected, value); }
    public FilterOption Filter { get => _filter; set { if (Set(ref _filter, value)) ItemsView.Refresh(); } }
    public IReadOnlyList<InfoRow> HeaderRows { get => _header; private set => Set(ref _header, value); }
    public IReadOnlyList<InfoRow> LiveRows { get => _live; private set => Set(ref _live, value); }
    public bool HasLive => Module == ModuleKind.Gpu;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public override void OnDataChanged()
    {
        FortniteCard?.Update();
        var keep = Items.Where(i => i.IsChecked).Select(i => i.Id).ToHashSet();
        var sel = _selected?.Id;
        Items.Clear();
        var order = new Dictionary<OptimizationState, int>
        {
            [OptimizationState.PendienteDePrueba] = 0, [OptimizationState.Disponible] = 1, [OptimizationState.RequiereIntervencionManual] = 2,
            [OptimizationState.Aplicado] = 3, [OptimizationState.NoCompatible] = 4, [OptimizationState.NoRecomendado] = 5,
        };
        var evals = _s.Evaluations.Where(e => e.Manifest.Category == Module).ToList();
        var sectionOrder = evals.Select(e => e.Manifest.Section).Distinct().ToList();
        foreach (var e in evals.OrderBy(e => sectionOrder.IndexOf(e.Manifest.Section)).ThenBy(e => order[e.State]))
            Items.Add(new OptimizationItemViewModel(e) { IsChecked = keep.Contains(e.Manifest.Id) });
        SelectedItem = Items.FirstOrDefault(i => i.Id == sel) ?? Items.FirstOrDefault(i => !i.IsDiscarded) ?? Items.FirstOrDefault();
        Summary = string.Join(" · ", evals.GroupBy(e => e.State).OrderBy(g => order[g.Key]).Select(g => $"{Labels.Of(g.Key)}: {g.Count()}"));
        HeaderRows = BuildHeader();
    }

    private IReadOnlyList<InfoRow> BuildHeader()
    {
        var f = _s.Snapshot?.Facts;
        if (f is null) return [];
        string G(string k) => f.Get(k) ?? "—";
        return Module switch
        {
            ModuleKind.Fortnite =>
            [
                new("Versión", G("fortnite.version").Replace("++Fortnite+Release-", "").Replace("-Windows", "")),
                new("Modo", f.Get("fortnite.api") ?? "—", Palette.Level(f.GetBool("fortnite.perfMode"))),
                new("Límite de FPS", $"{G("fortnite.frameRateLimit")} (pantalla {G("display.refreshHz")} Hz, FreeSync {G("display.freesync.min")}-{G("display.freesync.max")})"),
                new("En ejecución", Fmt.YesNo(f.GetBool("fortnite.running"))),
                new("Nota", "Los ajustes del juego se cambian siempre desde su menú. La app solo lee GameUserSettings.ini; no toca archivos del juego ni Easy Anti-Cheat."),
            ],
            ModuleKind.Windows =>
            [
                new("Sistema", $"{G("os.name")} {G("os.displayVersion")}", Palette.Level(f.GetBool("os.supported"))),
                new("Plan de energía", G("win.power.schemeName")),
                new("Inicio", $"{G("startup.enabledCount")} aplicaciones habilitadas"),
                new("Red", $"{G("net.active.type")} a {G("net.active.speedMbps")} Mb/s" + (f.GetBool("net.ethernet.present") == true && f.Get("net.active.type") != "Ethernet" ? " · hay Ethernet sin usar" : "")),
                new("Memoria comprometida (pico)", $"{Fmt.N(f.GetNumber("mem.commitPeakGB"), "0.0")} de {Fmt.N(f.GetNumber("mem.commitLimitGB"), "0.0")} GB"),
            ],
            ModuleKind.Gpu =>
            [
                new("GPU", $"{f.Get("gpu.model") ?? G("gpu.name")} · {G("gpu.arch")}"),
                new("PCI", $"VEN_{G("gpu.vendorId")} DEV_{G("gpu.deviceId")} SUBSYS_{G("gpu.subsys")} REV_{G("gpu.revision")}"),
                new("Controlador", f.GetBool("gpu.isNvidia") == true ? $"NVIDIA {G("gpu.nv.driver")} · {G("gpu.driver.version")} ({G("gpu.driver.date")})" : $"{G("gpu.driver.version")} ({G("gpu.driver.date")})"),
                new("HAGS / Resizable BAR", $"HAGS {(f.GetBool("gpu.hags.enabled") == true ? "activado" : f.GetBool("gpu.hags.supported") == true ? "admitido, desactivado" : "no admitido")} · Resizable BAR {Fmt.YesNo(f.GetBool("gpu.rebar.enabled"), "activo", "inactivo")}" + (f.GetNumber("gpu.nv.bar1MB") is { } b1 ? $" (BAR1 {b1:0} MB)" : "")),
                new("Estabilidad", $"{G("stab.gpuHangs30d")} bloqueos de GPU en 30 días · {Fmt.N(f.GetNumber("stab.daysSinceGpuHang"), "0.#")} días desde el último", (f.GetNumber("stab.daysSinceGpuHang") ?? 0) >= 14 ? Palette.Good : Palette.Warn),
                new("Pantalla", $"{G("display.refreshHz")} Hz de {G("display.maxRefreshHz")} Hz posibles · VRR {G("display.freesync.min")}-{G("display.freesync.max")} Hz (G-SYNC Compatible)", Palette.Level(f.GetBool("display.atMaxRefresh"))),
                new("Límites", "Sin overclock, undervolt, cambios de potencia ni de VBIOS: la app nunca los automatiza."),
            ],
            ModuleKind.Seguridad =>
            [
                new("Firewall", $"Privado {Fmt.YesNo(f.GetBool("sec.firewall.private"))} · Público {Fmt.YesNo(f.GetBool("sec.firewall.public"))}"),
                new("Defender", $"Tiempo real {Fmt.YesNo(f.GetBool("sec.defender.realtime"))} · alteraciones {Fmt.YesNo(f.GetBool("sec.defender.tamper"))}"),
                new("Arranque", $"Secure Boot {Fmt.YesNo(f.GetBool("sec.secureBoot"))} · VBS {Fmt.YesNo(f.GetBool("sec.vbs.running"))} · HVCI {Fmt.YesNo(f.GetBool("sec.hvci.running"))}"),
            ],
            _ =>
            [
                new("C:", $"{Fmt.N(f.GetNumber("disk.C.freeGB"), "0.0")} GB libres (objetivo ≥ 40 GB)", Palette.Level(f.GetBool("disk.C.freeOk"))),
                new("Paginación", G("win.pagefile.config")),
            ],
        };
    }

    public override void OnSample(LiveSample s)
    {
        if (Module != ModuleKind.Gpu) return;
        var f = _s.Snapshot?.Facts;
        LiveRows =
        [
            new("Temperatura", $"{Fmt.N(s.GpuTempC)} °C" + (f?.GetNumber("gpu.tempWarnC") is { } w ? $" (aviso del controlador: {w:0} °C)" : ""), s.GpuTempC is >= 85 ? Palette.Critical : s.GpuTempC is >= 75 ? Palette.Warn : Palette.Good),
            new("Uso 3D", $"{Fmt.N(s.GpuPct)} %"),
            new("VRAM en uso", s.VramUsedMB is { } v ? $"{v:0} MB" : "—"),
            new("Potencia", s.GpuPowerW is { } pw ? $"{pw:0} W" + (f?.GetNumber("gpu.nv.powerLimitW") is { } pl ? $" de {pl:0} W de límite" : "") : s.GpuPowerRaw is { } p ? $"{p} (valor del controlador)" : "No expuesta"),
            new("Frecuencias de GPU y memoria", s.GpuCoreMHz is not null || s.GpuMemMHz is not null ? $"{Fmt.N(s.GpuCoreMHz)} / {Fmt.N(s.GpuMemMHz)} MHz" : "No expuestas por el controlador", Palette.Muted),
            new("Ventilador", s.GpuFanPct is { } fp ? (fp > 0 ? $"{fp:0} %" : "0 % (modo semipasivo: los ventiladores se paran en reposo)") : s.GpuFanRpm is > 0 ? $"{s.GpuFanRpm} RPM" : "El sensor no informa", Palette.Muted),
        ];
    }

    private void Simulate()
    {
        var chosen = Items.Where(i => i.IsChecked).Select(i => i.Eval).ToList();
        SimulationViewModel.Show(_s, $"{Title}: {chosen.Count} ajustes seleccionados", chosen);
    }
}

public sealed class ProfileViewModel(ProfileDefinition def, IReadOnlyList<OptimizationItemViewModel> items)
{
    public ProfileDefinition Def { get; } = def;
    public string Name => Def.Name;
    public string Goal => Def.Goal;
    public string Description => Def.Description;
    public string Metric => Def.Metric;
    public bool IsRestore => Def.IsRestore;
    public IReadOnlyList<OptimizationItemViewModel> Items { get; } = items;
    public string CountsText => IsRestore ? "Historial y respaldos" :
        $"{Items.Count} ajustes · {Items.Count(i => i.Eval.State == OptimizationState.Aplicado)} aplicados · {Items.Count(i => i.IsSelectable)} por hacer · {Items.Count(i => i.Eval.State == OptimizationState.NoCompatible)} no compatibles";
}

public sealed class ProfilesViewModel(AppServices s) : PageViewModel("Perfiles", "\uE77B")
{
    private IReadOnlyList<ProfileViewModel> _profiles = [];
    private ProfileViewModel? _selected;
    private IReadOnlyList<InfoRow> _history = [];
    public IReadOnlyList<ProfileViewModel> Profiles { get => _profiles; private set => Set(ref _profiles, value); }
    public ProfileViewModel? Selected { get => _selected; set => Set(ref _selected, value); }
    public IReadOnlyList<InfoRow> HistoryRows { get => _history; private set => Set(ref _history, value); }
    public CompetitionCardViewModel Competition { get; } = new(s);
    private LiveSelectorViewModel? _live;
    public LiveSelectorViewModel Live => _live ??= new LiveSelectorViewModel(s, () => MainViewModel.Instance?.SelectedPage == this && System.Windows.Application.Current?.MainWindow?.WindowState != System.Windows.WindowState.Minimized);
    public override void OnActivated() { base.OnActivated(); _ = Live.ScanAsync(); }
    public RelayCommand SimulateCommand => new(() =>
    {
        if (Selected is { IsRestore: false } p) SimulationViewModel.Show(s, $"Perfil «{p.Name}»", p.Items.Select(i => i.Eval));
    }, () => Selected is { IsRestore: false });

    /// <summary>Aplicación secuencial del perfil: vista previa de todo (experimentos desmarcados) y confirmación.</summary>
    public AsyncCommand ApplyCommand => _apply ??= new AsyncCommand(async () =>
    {
        if (Selected is { IsRestore: false } p) await ChangeFlow.ApplyAsync(s, $"Aplicar perfil «{p.Name}»", p.Items.Select(i => i.Eval));
        else if (Selected is { IsRestore: true }) await ChangeFlow.RevertAllAsync(s);
    }, () => Selected is not null);
    private AsyncCommand? _apply;

    public override void OnDataChanged()
    {
        var doc = s.Catalog?.Document;
        if (doc is null) return;
        var sel = _selected?.Def.Id;
        Competition.Update();
        Profiles = doc.Profiles.Select(p => new ProfileViewModel(p, p.Items.Select(s.Find).Where(e => e is not null).Select(e => new OptimizationItemViewModel(e!)).ToList())).ToList();
        Selected = Profiles.FirstOrDefault(p => p.Def.Id == sel) ?? Profiles.FirstOrDefault();
        var appChanges = s.Audit.ReadAll().Count(e => e.Kind == "cambio");
        HistoryRows =
        [
            new("Cambios hechos por esta aplicación", appChanges == 0 ? "Ninguno: la v0.1 es de solo lectura, no hay nada que revertir desde aquí." : $"{appChanges}", Palette.Good),
            .. doc.AuditChanges.Select(c => new InfoRow($"{c.Date} · {c.Change}", $"Resultado: {c.Result} · Reversión: {c.Reversion} ({c.Document})")),
            new("Respaldo disponible", s.Snapshot?.Facts.Get("backup.latest") is { } b ? $@"{s.Paths.BackupsRoot}\{b} ({s.Snapshot.Facts.Get("backup.manifestFiles")} archivos con huella SHA-256)" : "No encontrado", Palette.Level(s.Snapshot?.Facts.GetBool("backup.exists"))),
        ];
    }
}

public sealed record StepViewModel(int Order, string Name, string Id, string State, Brush StateBrush, IReadOnlyList<DetailField> Fields, IReadOnlyList<string> Warnings);

public sealed class SimulationViewModel : ObservableObject
{
    private readonly AppServices _s;
    private string _saved = "";
    public SimulationPlan Plan { get; }
    public string Title => Plan.Title;
    public string Header => $"{Plan.Steps.Count} pasos · {Plan.AdminAuthorizations} con autorización de administrador · {Plan.Reboots} con reinicio · huella {Plan.Fingerprint}";
    public IReadOnlyList<string> GlobalWarnings => Plan.GlobalWarnings;
    public IReadOnlyList<StepViewModel> Steps { get; }
    public IReadOnlyList<InfoRow> Skipped { get; }
    public string SavedText { get => _saved; private set => Set(ref _saved, value); }
    public RelayCommand SaveCommand { get; }

    private SimulationViewModel(AppServices s, SimulationPlan plan)
    {
        _s = s;
        Plan = plan;
        Steps = plan.Steps.Select(st => new StepViewModel(st.Order, st.Item.Manifest.Name, st.Item.Manifest.Id, $"{Palette.Icon(st.Item.State)} {Labels.Of(st.Item.State)}", Palette.For(st.Item.State),
        [
            new("Actual", [st.Current]),
            new("Propuesto", [st.Proposed]),
            new("Pasos (los haría usted o, en la 2.ª entrega, la app con su aprobación)", st.Steps.Select((x, i) => $"{i + 1}. {x}").ToList()),
            new("Respaldo antes del cambio", st.Backups),
            new("Medición después del cambio", [st.Measurement]),
            new("Reversión", st.Reversion.Select((x, i) => $"{i + 1}. {x}").ToList()),
        ], st.Warnings)).ToList();
        Skipped = plan.Skipped.Select(x => new InfoRow(x.Item.Manifest.Name, x.Reason, Palette.For(x.Item.State))).ToList();
        SaveCommand = new RelayCommand(Save);
    }

    private void Save()
    {
        var file = Path.Combine(_s.Paths.Reports, $"simulacion_{Plan.CreatedAt:yyyyMMdd_HHmmss}.md");
        File.WriteAllText(file, SimulationEngine.ToMarkdown(Plan));
        SavedText = "Guardado en " + file;
        ShellLauncher.ShowInExplorer(file, _s.Paths);
    }

    public static void Show(AppServices s, string title, IEnumerable<EvaluationResult> items) => CreateWindow(s, title, items).ShowDialog();

    public static Views.SimulationWindow CreateWindow(AppServices s, string title, IEnumerable<EvaluationResult> items)
    {
        var plan = SimulationEngine.Simulate(title, items);
        s.SafeAudit("simulacion", $"Simulación «{title}»: {plan.Steps.Count} pasos, {plan.Skipped.Count} excluidos (sin cambios en el sistema)",
            new Dictionary<string, string> { ["huella"] = plan.Fingerprint, ["pasos"] = string.Join(",", plan.Steps.Select(x => x.Item.Manifest.Id)) });
        return new Views.SimulationWindow { DataContext = new SimulationViewModel(s, plan), Owner = Application.Current.MainWindow };
    }
}
