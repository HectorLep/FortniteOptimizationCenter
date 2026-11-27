using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Parsing;
using FOC.Windows;
using FOC.Windows.Execution;

namespace FOC.App.ViewModels;

public sealed record AuditRowViewModel(string Seq, string Time, string Kind, string Summary);

public sealed record ActiveChangeViewModel(string Id, string Name, string When, IReadOnlyList<string> Ops);

/// <summary>Entrada de inicio con interruptor real (solo las de usuario, HKCU\...\Run).</summary>
public sealed class StartupItemViewModel(FOC.Core.Inventory.StartupEntry e, bool appliedByApp)
{
    public string Name => e.Name;
    public string Detail => $"{e.Executable} · {e.Location}";
    public bool IsOn => e.Enabled == true;
    public bool CanToggle => e.Location.StartsWith("HKCU", StringComparison.Ordinal);
    public bool AppliedByApp => appliedByApp;
    public string Hint => CanToggle
        ? (appliedByApp ? "Deshabilitada por esta aplicación: pulse para restaurar." : IsOn ? "Pulse para deshabilitarla al inicio (vista previa y confirmación)." : "Deshabilitada fuera de esta aplicación: actívela en Configuración → Aplicaciones → Inicio.")
        : "Entrada del equipo o de una app de la Store: se gestiona en Configuración → Aplicaciones → Inicio.";
    public string ManifestId => StartupManifest.IdFor(e.Name);
}

/// <summary>Manifiestos generados para el gestor de inicio (solo HKCU, StartupToggle por nombre exacto).</summary>
public static class StartupManifest
{
    public static string IdFor(string name) => "INICIO-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..10] + "-01";

    public static OptimizationManifest For(string name) => new()
    {
        Id = IdFor(name), Name = $"Deshabilitar al inicio: {name}", Description = "Gestor de inicio", Category = ModuleKind.Windows, Section = "Aplicaciones de inicio",
        ExpectedImpact = "Menos procesos al iniciar sesión", RecommendedTest = "No aplica", ProposedState = "Deshabilitada", Recommendation = Recommendation.Opcional,
        Evidence = new Evidence { Level = EvidenceLevel.Media, Summary = "Mismo mecanismo que el Administrador de tareas (StartupApproved)." },
        Compatibility = [new Condition { Fact = "startup.enabledCount", Op = "exists" }],
        Application = new ApplicationSpec { Mode = ApplicationMode.Automatizable, Steps = ["Marcar la entrada como deshabilitada en StartupApproved."],
            Action = new ActionSpec { Type = "StartupToggle", Parameters = new() { ["match"] = name, ["exact"] = "true", ["enabled"] = "false" } } },
        Reversion = new ApplicationSpec { Mode = ApplicationMode.Manual, Steps = ["Restaurar desde la aplicación o activarla en Configuración → Aplicaciones → Inicio."] },
    };
}

public sealed class SecurityViewModel : PageViewModel
{
    private readonly AppServices _s;
    private IReadOnlyList<AuditRowViewModel> _entries = [];
    private string _integrity = "";
    private IReadOnlyList<InfoRow> _changes = [], _backups = [];
    public OptimizationsViewModel Catalog { get; }
    public RelayCommand VerifyCommand { get; }
    public RelayCommand OpenDataCommand { get; }
    public RelayCommand OpenBackupsCommand { get; }
    public RelayCommand OpenAuditDocsCommand { get; }

    public SecurityViewModel(AppServices s) : base("Seguridad y reversión", "")
    {
        _s = s;
        Catalog = new OptimizationsViewModel(s, ModuleKind.Seguridad, "Seguridad y reversión", "");
        VerifyCommand = new RelayCommand(LoadAudit);
        OpenDataCommand = new RelayCommand(() => ShellLauncher.ShowInExplorer(_s.Paths.Root, _s.Paths));
        OpenBackupsCommand = new RelayCommand(() => ShellLauncher.ShowInExplorer(_s.Paths.BackupsRoot, _s.Paths));
        OpenAuditDocsCommand = new RelayCommand(() => ShellLauncher.ShowInExplorer(_s.Paths.AuditDocs, _s.Paths));
    }

    public IReadOnlyList<ActiveChangeViewModel> ActiveChanges { get => _active; private set => Set(ref _active, value); }
    private IReadOnlyList<ActiveChangeViewModel> _active = [];
    public string ActiveSummary => ActiveChanges.Count == 0 ? "Esta aplicación no tiene ningún cambio activo en el sistema." :
        $"{ActiveChanges.Count} cambio(s) activos aplicados por esta aplicación. Cada uno guarda el valor original en {_s.Changes.RevertDir}.";
    public AsyncCommand RevertAllCommand => _revertAll ??= new AsyncCommand(() => ChangeFlow.RevertAllAsync(_s), () => ActiveChanges.Count > 0);
    private AsyncCommand? _revertAll;
    public AsyncCommand<ActiveChangeViewModel> RevertOneCommand => _revertOne ??= new(a => ChangeFlow.RevertAsync(_s, a.Id));
    private AsyncCommand<ActiveChangeViewModel>? _revertOne;

    private void LoadActive()
    {
        ActiveChanges = _s.Changes.Engine.ActiveRecords().Select(r => new ActiveChangeViewModel(r.ManifestId, r.ManifestName,
            $"Aplicado el {r.AppliedAt:dd-MM-yyyy HH:mm}{(r.Elevated ? " · administrador" : "")}{(r.RequiresReboot ? " · requiere reinicio" : "")}",
            r.Ops.Select(o => $"{o.Name}: {(o.Existed ? o.Original : "(no existía)")} → {o.Applied}").ToList())).ToList();
        Raise(nameof(ActiveSummary));
    }

    public IReadOnlyList<AuditRowViewModel> Entries { get => _entries; private set => Set(ref _entries, value); }
    public string Integrity { get => _integrity; private set => Set(ref _integrity, value); }
    public IReadOnlyList<InfoRow> Changes { get => _changes; private set => Set(ref _changes, value); }
    public IReadOnlyList<InfoRow> Backups { get => _backups; private set => Set(ref _backups, value); }

    public override void OnActivated() { LoadAudit(); LoadActive(); }

    public override void OnDataChanged()
    {
        Catalog.OnDataChanged();
        LoadActive();
        Changes = _s.Catalog?.Document.AuditChanges.Select(c => new InfoRow($"{c.Date} · {c.Change}", $"{c.Result}. Reversión: {c.Reversion} ({c.Document})")).ToList() ?? [];
        var f = _s.Snapshot?.Facts;
        Backups =
        [
            new("Respaldo de configuración", f?.Get("backup.latest") is { } b ? $@"{_s.Paths.BackupsRoot}\{b} · {f.Get("backup.manifestFiles")} archivos con huella" : "No encontrado", Palette.Level(f?.GetBool("backup.exists"))),
            new("Carpeta de respaldos", Directory.Exists(_s.Paths.BackupsRoot) ? _s.Paths.BackupsRoot : $"No existe ({_s.Paths.BackupsRoot}). Es opcional: cree una carpeta PC_RESPALDOS en otro disco o defina FOC_BACKUPS_DIR.", Palette.Level(Directory.Exists(_s.Paths.BackupsRoot))),
            new("Disco físico del respaldo", f?.GetBool("disk.backup.separatePhysical") switch
            {
                true => $"{f.Get("disk.backup.letter")}: ({f.Get("disk.backup.model")}) es distinto del disco del sistema — comprobado", false => $"{f.Get("disk.backup.letter")}: está en el mismo disco que el sistema", _ => "No comprobado"
            }, Palette.Level(f?.GetBool("disk.backup.separatePhysical"))),
            new("Puntos de restauración", "Listarlos requiere administrador; ver SEC-RP-01.", Palette.Muted),
            new("WinRE", "Compruébelo con reagentc /info (requiere administrador).", Palette.Muted),
            new("Verificar el respaldo", "Mantenimiento → 'Verificar respaldos' recalcula las huellas SHA-256 del manifiesto (solo lectura)."),
        ];
    }

    private void LoadAudit()
    {
        var all = _s.Audit.ReadAll();
        Entries = all.OrderByDescending(e => e.Seq).Take(300)
            .Select(e => new AuditRowViewModel(e.Seq.ToString(CultureInfo.InvariantCulture), e.Time.LocalDateTime.ToString("dd-MM-yyyy HH:mm:ss"), e.Kind, e.Summary)).ToList();
        var v = _s.Audit.Verify();
        Integrity = (v.Ok ? "✓ " : "✗ ") + v.Message + $" · {_s.Paths.AuditFile}";
    }
}

public sealed class DiagnosticViewModel(string title, string description, string glyph, Func<Task<IReadOnlyList<InfoRow>>> run) : ObservableObject
{
    private IReadOnlyList<InfoRow> _rows = [];
    private string _status = "Sin ejecutar";
    public string Title { get; } = title;
    public string Description { get; } = description;
    public string Glyph { get; } = glyph;
    public IReadOnlyList<InfoRow> Rows { get => _rows; private set => Set(ref _rows, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public AsyncCommand RunCommand => _cmd ??= new AsyncCommand(RunAsync);
    private AsyncCommand? _cmd;

    public async Task RunAsync()
    {
        Status = "Ejecutando…";
        try { Rows = await run(); Status = $"Ejecutado {DateTime.Now:HH:mm:ss}"; }
        catch (Exception ex) { Rows = [new InfoRow("Error", ex.Message, Palette.Critical)]; Status = "Error"; }
    }
}

public sealed class MaintenanceViewModel : PageViewModel
{
    private readonly AppServices _s;
    public OptimizationsViewModel Catalog { get; }
    public ObservableCollection<DiagnosticViewModel> Diagnostics { get; } = [];
    public AsyncCommand RunAllCommand { get; }

    public MaintenanceViewModel(AppServices s) : base("Mantenimiento", "")
    {
        _s = s;
        Catalog = new OptimizationsViewModel(s, ModuleKind.Mantenimiento, "Mantenimiento", "");
        RunAllCommand = new AsyncCommand(RunAllAsync);
        Add("Espacio de almacenamiento", "Espacio libre por unidad y disco físico, y la caché de descargas de Fortnite.", "", Storage);
        Add("Estado de los discos", "Estado de salud que Windows expone sin administrador (el SMART detallado requiere administrador).", "", Disks);
        Add("Integridad de Windows", "SFC y DISM requieren administrador: se muestra el último resultado de la auditoría.", "", Integrity);
        Add("Errores de GPU", "Bloqueos del motor de vídeo (WER Kernel_141) y recuperaciones del controlador.", "", Gpu);
        Add("Eventos críticos", "Apagados sin cierre limpio, pérdida de instantáneas, errores de disco y WHEA (30 días).", "", Critical);
        Add("Historial de congelamientos", "Cada bloqueo de GPU emparejado con el reinicio forzado posterior.", "", Freezes);
        Add("Aplicaciones de inicio", "Todo lo que arranca con Windows y si está habilitado.", "", Startup);
        Add("Controladores", "Versión del controlador de la GPU instalada (la app no consulta Internet).", "", Drivers);
        Add("Memoria comprometida", "Uso, pico desde el arranque y límite, con los procesos que más memoria usan.", "", Memory);
        Add("Verificar respaldos", "Recalcula las huellas SHA-256 del respaldo en D: y las compara con su manifiesto (solo lectura).", "", VerifyBackups);
    }

    private void Add(string t, string d, string g, Func<Task<IReadOnlyList<InfoRow>>> f) => Diagnostics.Add(new DiagnosticViewModel(t, d, g, f));

    public override void OnDataChanged()
    {
        Catalog.OnDataChanged();
        var engine = _s.Changes.Engine;
        StartupItems = _s.Snapshot?.Startup.OrderByDescending(e => e.Location.StartsWith("HKCU")).ThenBy(e => e.Name)
            .Select(e => new StartupItemViewModel(e, engine.HasActiveRecord(StartupManifest.IdFor(e.Name)))).ToList() ?? [];
    }

    public IReadOnlyList<StartupItemViewModel> StartupItems { get => _startup; private set => Set(ref _startup, value); }
    private IReadOnlyList<StartupItemViewModel> _startup = [];

    /// <summary>Interruptor de inicio: deshabilitar con vista previa, o restaurar si lo hizo esta aplicación.</summary>
    public AsyncCommand<StartupItemViewModel> ToggleStartupCommand => _toggleStartup ??= new(async it =>
    {
        if (!it.CanToggle) { System.Windows.MessageBox.Show(it.Hint, it.Name); return; }
        if (it.AppliedByApp) { await ChangeFlow.RevertAsync(_s, it.ManifestId); return; }
        if (!it.IsOn) { System.Windows.MessageBox.Show(it.Hint, it.Name); return; }
        var m = StartupManifest.For(it.Name);
        await ChangeFlow.ApplyAsync(_s, m.Name, [CompatibilityEvaluator.Evaluate(m, _s.Snapshot!.Facts)]);
    });
    private AsyncCommand<StartupItemViewModel>? _toggleStartup;

    // ---------- Limpieza rápida (Boost Up) ----------

    private IReadOnlyList<CheckItemViewModel> _clean = [];
    public IReadOnlyList<CheckItemViewModel> CleanItems { get => _clean; private set => Set(ref _clean, value); }
    private bool _measured;

    public override void OnActivated()
    {
        base.OnActivated();
        if (!_measured) { _measured = true; _ = MeasureCleanAsync(); }
        try { Appx.EnsureLoaded(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    public AsyncCommand MeasureCleanCommand => _measure ??= new(MeasureCleanAsync);
    private AsyncCommand? _measure;

    private static string? CleanNote(CleanTarget t) => t switch
    {
        CleanTarget.Prefetch => "Windows la vuelve a crear sola; los primeros arranques de cada programa (y de Windows) serán algo más lentos. No mejora los FPS.",
        CleanTarget.D3DSCache => "Fortnite tendrá que recompilar sus sombreadores: las primeras partidas tendrán MÁS tirones (ver FN-SHADER-01/02). Úsela solo si sospecha de una caché dañada.",
        CleanTarget.TempWindows => "Requiere administrador.",
        CleanTarget.RestosWindowsUpdate => "Descargas de actualizaciones ya instaladas (solo las de más de 10 días; nunca mientras Windows instala). Windows Update sigue funcionando; si necesita algo, lo vuelve a descargar. Requiere administrador. No mejora los FPS: libera disco.",
        _ => null
    };

    // ---------- Quitar apps preinstaladas (referencia winutil, API nativa de paquetes) ----------

    private AppxDebloatViewModel? _appx;
    public AppxDebloatViewModel Appx => _appx ??= new AppxDebloatViewModel(_s);

    private async Task MeasureCleanAsync()
    {
        var prev = CleanItems.ToDictionary(c => c.Key, c => c.Include);
        var list = new List<CheckItemViewModel>();
        foreach (var t in Enum.GetValues<CleanTarget>())
        {
            var m = await Task.Run(() => QuickCleaner.Measure(t));
            string detail = $"{QuickCleaner.FolderOf(t)} · " + (m is { } x ? $"{x.Files:N0} archivos, {x.Bytes / 1048576.0:N0} MB que se pueden borrar" : "no se pudo medir sin administrador");
            bool def = t is CleanTarget.TempUsuario or CleanTarget.TempWindows;   // Prefetch y D3DSCache: solo si se marcan
            list.Add(new CheckItemViewModel(t.ToString(), QuickCleaner.Label(t), detail, CleanNote(t), prev.TryGetValue(t.ToString(), out var p) ? p : def, true,
                t is CleanTarget.D3DSCache or CleanTarget.Prefetch ? Palette.Warn : Palette.Accent));
        }
        CleanItems = list;
    }

    public AsyncCommand CleanCommand => _cleanCmd ??= new(async () =>
    {
        var targets = CleanItems.Where(c => c.Include).Select(c => Enum.Parse<CleanTarget>(c.Key)).ToList();
        if (targets.Count == 0) { System.Windows.MessageBox.Show("No hay ninguna carpeta marcada.", "Limpieza rápida"); return; }
        var text = "Se borrarán (sin posibilidad de deshacer):\n\n• " + string.Join("\n• ", targets.Select(QuickCleaner.Label)) +
                   (targets.Any(QuickCleaner.NeedsAdmin) ? "\n\nWindows pedirá permiso de administrador una vez." : "");
        if (System.Windows.MessageBox.Show(text, "Limpieza rápida (Boost Up)", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.OK) return;
        var results = await _s.Changes.CleanAsync(targets);
        await MeasureCleanAsync();
        ChangeFlow.Report("Limpieza rápida", results);
    });
    private AsyncCommand? _cleanCmd;

    public Task RunAllCommandAsync() => RunAllAsync();

    private async Task RunAllAsync()
    {
        await _s.RefreshAsync();
        foreach (var d in Diagnostics.Where(d => d.Title != "Verificar respaldos")) await d.RunAsync();
        _s.SafeAudit("mantenimiento", "Diagnóstico completo de solo lectura ejecutado");
    }

    private async Task<FOC.Core.Inventory.SystemSnapshot> Fresh()
    {
        if (_s.Snapshot is null || DateTimeOffset.Now - _s.Snapshot.At > TimeSpan.FromSeconds(60)) await _s.RefreshAsync();
        return _s.Snapshot!;
    }

    private async Task<IReadOnlyList<InfoRow>> Storage()
    {
        var f = (await Fresh()).Facts;
        var rows = new List<InfoRow>();
        foreach (var l in Enumerable.Range('C', 24).Select(i => (char)i).Where(l => f.Get($"disk.{l}.totalGB") is not null))
        {
            var free = f.GetNumber($"disk.{l}.freeGB") ?? 0;
            rows.Add(new($"{l}: ({f.Get($"disk.{l}.model") ?? "?"}, {f.Get($"disk.{l}.media") ?? "?"})", $"{free:0.0} GB libres de {f.GetNumber($"disk.{l}.totalGB"):0} GB ({f.GetNumber($"disk.{l}.freePct"):0.#} %)",
                l == Environment.SystemDirectory[0] ? (free >= 40 ? Palette.Good : Palette.Warn) : (f.GetNumber($"disk.{l}.freePct") < 10 ? Palette.Warn : Palette.Good)));
        }
        rows.Add(new($"Objetivo para {Environment.SystemDirectory[0]}: (sistema)", "≥ 40 GB libres (puntos de restauración y paginación con margen)"));
        rows.Add(new("Caché de descargas de Fortnite", $"{Fmt.N(f.GetNumber("fortnite.downloadCacheGB"), "0.0")} GB"));
        return rows;
    }

    private async Task<IReadOnlyList<InfoRow>> Disks()
    {
        var f = (await Fresh()).Facts;
        var rows = Enumerable.Range('C', 24).Select(i => (char)i).Where(l => f.Get($"disk.{l}.health") is not null)
            .Select(l => new InfoRow($"{f.Get($"disk.{l}.model")} ({l}:)", f.Get($"disk.{l}.health")!, f.Get($"disk.{l}.health") == "Correcto" ? Palette.Good : Palette.Critical)).ToList();
        rows.Add(new("Errores de disco en eventos (30 días)", f.Get("stab.diskErrors30d") ?? "—", f.GetNumber("stab.diskErrors30d") > 0 ? Palette.Warn : Palette.Good));
        rows.Add(new("SMART detallado", "Requiere administrador (no se lee desde la aplicación).", Palette.Muted));
        return rows;
    }

    private Task<IReadOnlyList<InfoRow>> Integrity() => Task.Run<IReadOnlyList<InfoRow>>(() =>
    {
        var dir = _s.Paths.AuditMeasurements;
        var rows = new List<InfoRow>();
        foreach (var pattern in new[] { "admin_solo_lectura_*.txt", "dism_scanhealth_*.txt" })
            foreach (var file in Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : [])
            {
                var lines = File.ReadLines(file).Where(l => l.Contains("infracci", StringComparison.OrdinalIgnoreCase) || l.Contains("corrup", StringComparison.OrdinalIgnoreCase)
                    || l.Contains("reparable", StringComparison.OrdinalIgnoreCase) || l.Contains("No component store", StringComparison.OrdinalIgnoreCase)).Take(3).Select(l => l.Trim()).ToList();
                rows.Add(new(Path.GetFileName(file), lines.Count > 0 ? string.Join(" · ", lines) : $"Resultado del {File.GetLastWriteTime(file):dd-MM-yyyy HH:mm} (abrir el archivo para el detalle)"));
            }
        if (rows.Count == 0) rows.Add(new("Sin resultados previos", "Ejecute scripts\\02_comprobaciones_admin_solo_lectura.ps1 como administrador (auditoría).", Palette.Muted));
        rows.Add(new("Reparación (sfc /scannow)", "Pendiente de su aprobación: ver MNT-SFC-01.", Palette.Muted));
        return rows;
    });

    private async Task<IReadOnlyList<InfoRow>> Gpu()
    {
        var snap = await Fresh();
        var st = snap.Stability;
        var rows = new List<InfoRow>
        {
            new("Bloqueos de GPU (30 días)", $"{st.GpuHangs}", st.GpuHangs == 0 ? Palette.Good : Palette.Critical),
            new("Recuperaciones del controlador (Display 4101)", $"{st.GpuRecovered} (0 = los bloqueos no se recuperaron solos)", Palette.Muted),
            new("Controlador actual", (snap.Facts.Get("gpu.radeonSoftware") is { } rs ? $"Adrenalin {rs} " : "") + $"({snap.Facts.Get("gpu.driver.version")})"),
        };
        rows.AddRange(st.Events.Where(e => e.Kind == "BloqueoGPU").Select(e => new InfoRow(e.Time.ToString("dd-MM-yyyy HH:mm:ss"), e.Summary, Palette.Critical)));
        rows.Add(new("Volcados de LiveKernelReports", "Requieren administrador; se analizan en local con WinDbg (script 05 de la auditoría).", Palette.Muted));
        return rows;
    }

    private async Task<IReadOnlyList<InfoRow>> Critical()
    {
        var st = (await Fresh()).Stability;
        var rows = st.Events.Where(e => e.Kind != "BloqueoGPU").OrderByDescending(e => e.Time).Take(40)
            .Select(e => new InfoRow(e.Time.ToString("dd-MM-yyyy HH:mm"), e.Summary, e.Kind switch { "ApagadoInesperado" or "WHEA" or "Disco" => Palette.Critical, "InstantaneaPerdida" => Palette.Warn, _ => Palette.Muted })).ToList();
        if (rows.Count == 0) rows.Add(new("Sin eventos críticos", "en los últimos 30 días", Palette.Good));
        if (!st.EventLogReadable) rows.Insert(0, new("Aviso", "No se pudo leer algún registro de eventos: " + st.Error, Palette.Warn));
        return rows;
    }

    private async Task<IReadOnlyList<InfoRow>> Freezes()
    {
        var st = (await Fresh()).Stability;
        var rows = st.Incidents().OrderByDescending(i => i.GpuHang).Select(i => new InfoRow(i.GpuHang.ToString("dd-MM-yyyy HH:mm"),
            i.UnexpectedShutdown is { } s ? $"Bloqueo de GPU → reinicio forzado a las {s:HH:mm} ({i.Gap!.Value.TotalMinutes:0} min después)" : "Bloqueo de GPU sin reinicio forzado posterior",
            Palette.Critical)).ToList<InfoRow>();
        if (rows.Count == 0) rows.Add(new("Sin congelamientos", "en los últimos 30 días", Palette.Good));
        rows.Add(new("Criterio de estabilidad", "≥ 14 días sin bloqueos con el controlador 26.5.2 (AMD-STAB-01)"));
        return rows;
    }

    private async Task<IReadOnlyList<InfoRow>> Startup()
    {
        var snap = await Fresh();
        return snap.Startup.OrderByDescending(e => e.Enabled == true).ThenBy(e => e.Name)
            .Select(e => new InfoRow(e.Name, $"{(e.Enabled == true ? "Habilitada" : "Deshabilitada")} · {e.Executable} · {e.Location}", e.Enabled == true ? Palette.Accent : Palette.Muted)).ToList();
    }

    private async Task<IReadOnlyList<InfoRow>> Drivers()
    {
        var f = (await Fresh()).Facts;
        var rows = new List<InfoRow>();
        foreach (var k in _s.Catalog?.Document.KnownDrivers ?? [])
        {
            var cur = f.Get("gpu.driver.version");
            bool? upToDate = cur is null ? null : ConditionEvaluator.Evaluate(new Condition { Fact = "gpu.driver.version", Op = "versionGte", Value = k.DriverVersion }, f).Result == Tri.True;
            rows.Add(new($"{k.Vendor} {k.Branch}", $"Instalado {f.Get("gpu.radeonSoftware")} ({cur}) · último conocido {k.Version} ({k.DriverVersion}, {k.ReleaseDate}; dato verificado el {k.VerifiedOn})", Palette.Level(upToDate)));
        }
        rows.Insert(0, new("GPU", $"{f.Get("gpu.model") ?? f.Get("gpu.name")} · controlador {(f.Get("gpu.nv.driver") is { } nv ? "NVIDIA " + nv + " · " : "")}{f.Get("gpu.driver.version")} ({f.Get("gpu.driver.date")})"));
        rows.Add(new("Comprobar novedades", "La app no consulta Internet: compruebe la app de NVIDIA o nvidia.com.", Palette.Muted));
        rows.Add(new("Otros controladores", "Chipset, red y audio: Windows Update o el fabricante de la placa (no se revisan en la v0.1).", Palette.Muted));
        return rows;
    }

    private async Task<IReadOnlyList<InfoRow>> Memory()
    {
        var snap = await _s.RefreshAsync().ContinueWith(_ => _s.Snapshot!);
        var f = snap.Facts;
        var rows = new List<InfoRow>
        {
            new("Memoria comprometida ahora", $"{Fmt.N(f.GetNumber("mem.commitGB"), "0.0")} de {Fmt.N(f.GetNumber("mem.commitLimitGB"), "0.0")} GB ({Fmt.N(f.GetNumber("mem.commitPct"), "0")} %)", f.GetNumber("mem.commitPct") >= 85 ? Palette.Warn : Palette.Good),
            new("Pico desde el arranque", $"{Fmt.N(f.GetNumber("mem.commitPeakGB"), "0.0")} GB (RAM física {Fmt.N(f.GetNumber("mem.totalGB"), "0.0")} GB)", f.GetBool("mem.commitPeakOverRam") == true ? Palette.Warn : Palette.Good),
            new("Archivo de paginación", f.Get("win.pagefile.config") ?? "—"),
        };
        rows.AddRange(snap.TopProcesses.Take(10).Select(p => new InfoRow(p.Name + (p.Count > 1 ? $" ×{p.Count}" : ""), $"{p.WorkingSetMB:0} MB")));
        rows.Add(new("Nota", "La app no 'limpia' la RAM: la memoria en espera es caché útil (ver WIN-RAM-01).", Palette.Muted));
        return rows;
    }

    private Task<IReadOnlyList<InfoRow>> VerifyBackups() => Task.Run<IReadOnlyList<InfoRow>>(() =>
    {
        var root = _s.Paths.BackupsRoot;
        var latest = Directory.Exists(root) ? new DirectoryInfo(root).GetDirectories("respaldo_*").OrderByDescending(d => d.Name).FirstOrDefault() : null;
        if (latest is null) return [new InfoRow("Respaldo", "No se encontró ningún respaldo en " + root, Palette.Critical)];
        var man = Path.Combine(latest.FullName, "manifiesto_sha256.csv");
        if (!File.Exists(man)) return [new InfoRow("Manifiesto", "No existe manifiesto_sha256.csv", Palette.Critical)];
        using var reader = new StreamReader(man);
        var rows = Csv.ReadRows(reader).ToList();
        var header = rows[0];
        int iFile = Array.FindIndex(header, h => h.Equals("Archivo", StringComparison.OrdinalIgnoreCase)), iHash = Array.FindIndex(header, h => h.Equals("Hash", StringComparison.OrdinalIgnoreCase));
        if (iFile < 0 || iHash < 0) return [new InfoRow("Manifiesto", "Formato no reconocido (faltan las columnas Archivo y Hash)", Palette.Critical)];
        int ok = 0, bad = 0, missing = 0; var problems = new List<InfoRow>();
        foreach (var r in rows.Skip(1).Where(r => r.Length > Math.Max(iFile, iHash)))
        {
            var rel = r[iFile].TrimStart('.', '\\');
            var full = Path.GetFullPath(Path.Combine(latest.FullName, rel));
            if (!full.StartsWith(latest.FullName, StringComparison.OrdinalIgnoreCase)) { bad++; continue; }
            if (!File.Exists(full)) { missing++; problems.Add(new(rel, "No existe", Palette.Critical)); continue; }
            using var fs = File.OpenRead(full);
            var h = Convert.ToHexString(SHA256.HashData(fs));
            if (h.Equals(r[iHash], StringComparison.OrdinalIgnoreCase)) ok++;
            else
            {
                bad++;
                bool bcd = rel.Contains("bcd_respaldo", StringComparison.OrdinalIgnoreCase);
                problems.Add(new(rel, bcd ? "Huella distinta: esperado (bcdedit actualiza la cabecera al abrirlo, ver DIAGNOSTICO_RESTAURACION §5); sigue siendo válido" : "Huella distinta", bcd ? Palette.Warn : Palette.Critical));
            }
        }
        var result = new List<InfoRow>
        {
            new("Respaldo", latest.FullName),
            new("Resultado", $"{ok} correctos · {bad} con huella distinta · {missing} ausentes", bad + missing == 0 ? Palette.Good : (problems.All(p => p.Dot == Palette.Warn) ? Palette.Warn : Palette.Critical)),
        };
        result.AddRange(problems.Take(20));
        _s.SafeAudit("mantenimiento", $"Verificación del respaldo: {ok} correctos, {bad} distintos, {missing} ausentes");
        return result;
    });
}
