using System.Globalization;
using FOC.Core.Audit;
using FOC.Core.Benchmarks;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Infrastructure;
using FOC.Core.Inventory;
using FOC.Windows;
using FOC.Windows.Live;

namespace FOC.App.Services;

/// <summary>Servicios compartidos de la aplicación. Todo es de solo lectura sobre el sistema.</summary>
public sealed class AppServices
{
    public AppPaths Paths { get; }
    public AuditLog Audit { get; }
    public LoadedCatalog? Catalog { get; private set; }
    public string? CatalogError { get; private set; }
    public SystemSnapshot? Snapshot { get; private set; }
    public IReadOnlyList<EvaluationResult> Evaluations { get; private set; } = [];
    public LiveMonitor Live { get; } = new();
    public BenchmarkStore Benchmarks { get; }
    /// <summary>Lista personal de juegos y apps pesadas (games.json, «Guardar en mi lista»).</summary>
    public FOC.Core.Games.UserAppList UserApps { get; }
    public ChangeService Changes => _changes ??= new ChangeService(this);
    private ChangeService? _changes;
    public string Version => typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    private AppServices(AppPaths paths)
    {
        Paths = paths;
        Audit = new AuditLog(paths.AuditFile);
        Benchmarks = new BenchmarkStore(paths);
        UserApps = FOC.Core.Games.UserAppList.Load(Path.Combine(paths.Root, "games.json"));
        UserApps.Activate();
    }

    public static AppServices Create()
    {
        var paths = new AppPaths();
        paths.EnsureCreated();
        FileLog.Initialize(paths.Logs);
        var s = new AppServices(paths);
        try
        {
            s.Catalog = CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
            foreach (var i in s.Catalog.Issues.Where(i => i.Severity == IssueSeverity.Error)) FileLog.Warn("Catálogo: " + i);
        }
        catch (Exception ex)
        {
            s.CatalogError = ex.Message;
            FileLog.Error("No se pudo cargar el catálogo", ex);
        }
        s.SafeAudit("inicio", $"Aplicación iniciada (v{s.Version}, solo lectura)", new Dictionary<string, string>
        {
            ["modo"] = "solo lectura", ["usuario_admin"] = IsAdmin() ? "sí" : "no", ["catalogo"] = s.Catalog?.Document.CatalogVersion ?? "error"
        });
        return s;
    }

    /// <summary>Ejecuta las sondas en segundo plano y vuelve a evaluar el catálogo.</summary>
    public async Task RefreshAsync(IProgress<string>? progress = null)
    {
        var snap = await Task.Run(() =>
        {
            var sn = SnapshotCollector.Collect(Paths, progress);
            // Estado real de lo que cada ajuste automatizable modificaría (lectura directa de esos valores).
            if (Catalog is not null) FOC.Core.Execution.ActionFacts.Annotate(sn.Facts, Catalog.ValidManifests, Changes.System);
            return sn;
        });
        Snapshot = snap;
        Evaluations = Catalog is null ? [] : CompatibilityEvaluator.EvaluateAll(Catalog.ValidManifests, snap.Facts);
        var counts = Evaluations.GroupBy(e => e.State).ToDictionary(g => Labels.Of(g.Key), g => g.Count().ToString(CultureInfo.InvariantCulture));
        counts["hechos"] = snap.Facts.Count.ToString(CultureInfo.InvariantCulture);
        counts["avisos"] = snap.Issues.Count.ToString(CultureInfo.InvariantCulture);
        SafeAudit("evaluacion", $"Lectura del sistema y evaluación del catálogo ({Evaluations.Count} ajustes)", counts);
    }

    public EvaluationResult? Find(string id) => Evaluations.FirstOrDefault(e => e.Manifest.Id == id);

    public void SafeAudit(string kind, string summary, IDictionary<string, string>? data = null)
    {
        try { Audit.Append(kind, summary, data); }
        catch (Exception ex) { FileLog.Error("No se pudo escribir en el registro de auditoría", ex); }
    }

    private static bool IsAdmin()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}

/// <summary>
/// Muestreo en vivo en un único hilo de fondo. Solo muestrea mientras una página visible lo necesita;
/// el resto del tiempo el hilo está bloqueado sin consumir CPU. Se detiene al cerrar la aplicación.
/// </summary>
public sealed class LiveMonitor : IDisposable
{
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _active;
    private Task? _loop;
    private LiveSampler? _sampler;
    public event Action<LiveSample>? Sampled;
    public string? Error { get; private set; }

    public void SetActive(bool active)
    {
        _active = active;
        _loop ??= Task.Run(LoopAsync);
        if (active && _wake.CurrentCount == 0) _wake.Release();
    }

    private async Task LoopAsync()
    {
        var ct = _cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!_active) { await _wake.WaitAsync(ct); continue; }
                try
                {
                    if (_sampler is null) { _sampler = new LiveSampler(); _sampler.Sample(); await Task.Delay(1000, ct); }
                    var s = _sampler.Sample();
                    if (_active) Sampled?.Invoke(s);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Error = ex.Message;
                    FileLog.Error("Muestreo en vivo", ex);
                    await Task.Delay(5000, ct);
                }
                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(2000); } catch { }
        _sampler?.Dispose();
    }
}

public sealed record PresentMonSession(string Name, string File, DateTime ImportedAt, PresentMonCapture Capture, FrameStatsResult Stats);

/// <summary>Sesiones de medición: monitor de la auditoría, tirones de Fortnite y capturas de PresentMon importadas.</summary>
public sealed class BenchmarkStore(AppPaths paths)
{
    private readonly Lock _lock = new();
    private bool _loaded;
    public List<MonitorSession> Monitor { get; } = [];
    public List<HitchSession> AuditHitches { get; } = [];
    public List<HitchSession> LogHitches { get; } = [];
    public List<PresentMonSession> PresentMon { get; } = [];
    public List<string> Errors { get; } = [];

    public void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_loaded) return;
            _loaded = true;
            var dir = paths.AuditMeasurements;
            if (!Directory.Exists(dir)) { Errors.Add($"No se encontró la carpeta de mediciones: {dir}"); return; }
            foreach (var f in Directory.GetFiles(dir, "monitor_*.csv").OrderBy(f => f))
            {
                try
                {
                    using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    var s = MonitorCsv.Parse(r, Path.GetFileNameWithoutExtension(f));
                    if (s.Times.Count > 0) Monitor.Add(s);
                }
                catch (Exception ex) { Errors.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
            }
            foreach (var f in Directory.GetFiles(dir, "*tirones*.csv"))
            {
                try { using var r = new StreamReader(f); AuditHitches.AddRange(HitchLog.ParseExportCsv(r)); }
                catch (Exception ex) { Errors.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
            }
        }
    }

    /// <summary>Analiza los logs de Fortnite (actual y copias) en busca de tirones. Solo lee las líneas técnicas.</summary>
    public IReadOnlyList<HitchSession> AnalyzeFortniteLogs()
    {
        var dir = FOC.Windows.Probes.FortniteProbe.LogsDir;
        var list = new List<HitchSession>();
        if (!Directory.Exists(dir)) return list;
        foreach (var f in new DirectoryInfo(dir).GetFiles("FortniteGame*.log").OrderByDescending(f => f.LastWriteTime).Take(20))
        {
            try
            {
                using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(fs);
                var s = HitchLog.ParseLog(r, f.Name);
                if (s.Minutes > 0.5) list.Add(s);
            }
            catch (IOException ex) { FileLog.Warn($"Log {f.Name}", ex); }
        }
        lock (_lock) { LogHitches.Clear(); LogHitches.AddRange(list.OrderByDescending(s => s.StartUtc)); }
        return list;
    }

    public PresentMonSession ImportPresentMon(string file)
    {
        var info = new FileInfo(file);
        if (info.Length > PresentMonCsv.MaxBytes) throw new InvalidDataException("El archivo supera 512 MB.");
        using var r = new StreamReader(file);
        var cap = PresentMonCsv.Parse(r);
        var stats = FrameStats.Compute(cap.FrameTimesMs);
        var s = new PresentMonSession(Path.GetFileNameWithoutExtension(file), file, DateTime.Now, cap, stats);
        lock (_lock) PresentMon.Add(s);
        return s;
    }
}
