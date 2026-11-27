using System.Text;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Infrastructure;
using FOC.Windows;
using FOC.Windows.Live;

// foc-sondas [--hechos] [--inventario] [--evaluar] [--muestras N]
// Solo lectura: no modifica nada del sistema.
Console.OutputEncoding = Encoding.UTF8;
var opts = args.Select(a => a.ToLowerInvariant()).ToHashSet();
if (opts.Count == 0) opts = ["--hechos", "--inventario", "--evaluar"];

var paths = new AppPaths(root: Path.Combine(Path.GetTempPath(), "foc-sondas"));
paths.EnsureCreated();
FileLog.Initialize(paths.Logs);

var snap = SnapshotCollector.Collect(paths);
try { FOC.Core.Execution.ActionFacts.Annotate(snap.Facts, CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json")).ValidManifests, new FOC.Windows.Execution.WindowsSystemAccess()); } catch (Exception ex) { Console.WriteLine("Aviso: " + ex.Message); }
Console.WriteLine($"Instantánea: {snap.Facts.Count} hechos en {snap.Elapsed.TotalMilliseconds:0} ms");
foreach (var (probe, t) in snap.ProbeTimes) Console.WriteLine($"  {probe,-28} {t.TotalMilliseconds,7:0} ms");
foreach (var i in snap.Issues) Console.WriteLine($"  aviso [{i.Probe}] {i.Message}{(i.Expected ? " (esperado)" : "")}");

if (opts.Contains("--hechos"))
{
    Console.WriteLine("\n== Hechos ==");
    foreach (var f in snap.Facts.All) Console.WriteLine($"{f.Key,-34} = {f.Value,-40} [{f.Source}]");
    foreach (var (k, why) in snap.Facts.Unavailable) Console.WriteLine($"{k,-34} ? {why}");
}

if (opts.Contains("--inventario"))
{
    Console.WriteLine("\n== Inventario ==");
    foreach (var s in snap.Inventory.Sections)
    {
        Console.WriteLine($"[{s.Title}]");
        foreach (var it in s.Items) Console.WriteLine($"  {it.Label}: {it.Value}");
    }
    Console.WriteLine("[Inicio]");
    foreach (var e in snap.Startup) Console.WriteLine($"  {(e.Enabled == true ? "ON " : "off")} {e.Name} ({e.Executable}) · {e.Location}");
    Console.WriteLine("[Estabilidad]");
    Console.WriteLine($"  Bloqueos de GPU: {snap.Stability.GpuHangs} · apagados inesperados: {snap.Stability.UnexpectedShutdowns} · instantáneas perdidas: {snap.Stability.SnapshotLosses}");
    foreach (var inc in snap.Stability.Incidents()) Console.WriteLine($"  {inc.GpuHang:dd-MM HH:mm} bloqueo GPU → {(inc.UnexpectedShutdown is { } s2 ? $"apagado {s2:HH:mm} (+{inc.Gap!.Value.TotalMinutes:0} min)" : "sin apagado")}");
}

if (opts.Contains("--evaluar"))
{
    var cat = CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
    Console.WriteLine($"\n== Catálogo: {cat.ValidManifests.Count} válidos de {cat.Document.Manifests.Count} ==");
    foreach (var i in cat.Issues) Console.WriteLine($"  {i}");
    foreach (var e in CompatibilityEvaluator.EvaluateAll(cat.ValidManifests, snap.Facts).OrderBy(e => e.Manifest.Category).ThenBy(e => e.State))
        Console.WriteLine($"{e.Manifest.Id,-18} {Labels.Of(e.Compatibility),-14} {Labels.Of(e.State),-30} {e.Manifest.Name}");
}

if (opts.Contains("--clasificacion"))
{
    var cat = CatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "catalog", "catalogo.json"));
    var evals = CompatibilityEvaluator.EvaluateAll(cat.ValidManifests, snap.Facts);
    var md = new StringBuilder();
    md.AppendLine($"# Clasificación del catálogo (v0.2A) · {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine();
    md.AppendLine("Generado por `foc-sondas --clasificacion` con los datos reales del equipo. Clases: A automatizable con seguridad · B automatizable con administrador · C intervención manual · D experimental (A/B) · E incompatible · F no recomendada.").AppendLine();
    md.AppendLine("| Clase | Total |").AppendLine("|---|---|");
    foreach (var g in evals.GroupBy(Taxonomy.Classify).OrderBy(g => g.Key)) md.AppendLine($"| {Taxonomy.Describe(g.Key)} | {g.Count()} |");
    md.AppendLine().AppendLine("| Id | Ajuste | Categoría | Clase | Estado | Impacto | Dónde se cambia |").AppendLine("|---|---|---|---|---|---|---|");
    foreach (var e in evals.OrderBy(Taxonomy.Classify).ThenBy(e => e.Manifest.Id))
    {
        var (imp, area) = Taxonomy.Impact(e);
        md.AppendLine($"| {e.Manifest.Id} | {e.Manifest.Name.Replace("|", "/")} | {Taxonomy.Group(Taxonomy.PrimaryGroup(e.Manifest)).Name} | {Taxonomy.Classify(e)} | {Labels.Of(e.State)} | {Taxonomy.Label(imp)}{(area.Length > 0 ? " (" + area + ")" : "")} | {Taxonomy.Where(e.Manifest)} |");
    }
    var outFile = args.SkipWhile(a => !a.Equals("--clasificacion", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault();
    if (outFile is not null && !outFile.StartsWith("--")) { File.WriteAllText(outFile, md.ToString(), new UTF8Encoding(false)); Console.WriteLine("Escrito: " + outFile); }
    else Console.WriteLine(md);
}

if (opts.Contains("--apps"))
{
    // Solo lectura: lo que el Modo Competición ofrecería cerrar (no cierra nada).
    Console.WriteLine("\n== Modo Competición: aplicaciones abiertas ==");
    foreach (var a in FOC.Windows.Execution.ProcessCloser.Scan())
        Console.WriteLine($"{(a.DefaultChecked ? "[x]" : "[ ]")} {a.Class,-15} {a.Name,-26} {a.Count,3} proc {a.CpuPercent,5:0.0} % CPU {a.MemoryMB,7:0} MB  {a.Display}");
}

if (opts.Contains("--v05"))
{
    // Solo lectura: estado de las tareas permitidas, paquetes AppX quitables, API de paquetes y selector en vivo.
    var sys = new FOC.Windows.Execution.WindowsSystemAccess();
    Console.WriteLine("\n== Tareas programadas (lista permitida) ==");
    foreach (var t in FOC.Core.Catalog.ManifestValidator.AllowedTasks)
        Console.WriteLine($"{(sys.ReadTaskEnabled(t) is { } e ? (e ? "habilitada   " : "deshabilitada") : "no existe    ")} {t}");
    Console.WriteLine("\n== Paquetes AppX quitables instalados ==");
    foreach (var p in FOC.Windows.Execution.AppxRemover.ListInstalled()) Console.WriteLine($"{(p.DefaultChecked ? "[x]" : "[ ]")} {p.Name,-40} {p.FamilyName}");
    Console.WriteLine("API PackageManager: " + (FOC.Windows.Execution.AppxRemover.ProbeApi() ?? "activada correctamente (no se quitó nada)"));
    Console.WriteLine("Discord enableHardwareAcceleration: " + sys.ReadJson("DiscordSettings", "enableHardwareAcceleration"));
    Console.WriteLine("\n== Selector en vivo (2 lecturas, 1 s) ==");
    var sc = new FOC.Windows.Live.LiveAppScanner();
    sc.Scan(); Thread.Sleep(1000);
    foreach (var a in sc.Scan()) Console.WriteLine($"{a.Kind,-10} {a.Process,-28} {a.CpuPercent,5:0.0} % {a.RamMB,7:0} MB  {a.Display}{(a.Protected ? " (protegido)" : "")}");
}

if (opts.Contains("--muestras"))
{
    int n = 5;
    var idx = Array.FindIndex(args, a => a.Equals("--muestras", StringComparison.OrdinalIgnoreCase));
    if (idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out var k)) n = Math.Clamp(k, 1, 120);
    using var live = new LiveSampler();
    live.Sample();
    for (int i = 0; i < n; i++)
    {
        Thread.Sleep(1000);
        var s = live.Sample();
        Console.WriteLine($"CPU {s.CpuPct:0.0}% (núcleo máx {s.CpuMaxCorePct:0}%, {s.CpuMHz:0} MHz) · GPU {s.GpuPct:0.0}% {s.GpuTempC:0.0}°C {s.GpuCoreMHz:0}/{s.GpuMemMHz:0} MHz pot {s.GpuPowerRaw} VRAM {s.VramUsedMB:0} MB · RAM {s.RamUsedGB:0.0}/{s.RamTotalGB:0.0} · commit {s.CommitGB:0.0}/{s.CommitLimitGB:0.0} · disco {s.DiskActivePct:0}% · FN {s.FortniteRunning} · app {s.SelfCpuPct:0.00}% {s.SelfRamMB:0} MB");
    }
}
