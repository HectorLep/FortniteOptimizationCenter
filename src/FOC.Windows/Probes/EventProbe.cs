using System.Diagnostics.Eventing.Reader;
using FOC.Core.Inventory;

namespace FOC.Windows.Probes;

/// <summary>
/// Eventos de estabilidad de los últimos N días (registros System y Application, legibles sin administrador):
/// bloqueos de GPU (LiveKernelEvent 141/117), recuperaciones (Display 4101), apagados sin cierre limpio
/// (Kernel-Power 41), pérdida de instantáneas (volsnap 25/33/35/36), errores de disco y WHEA.
/// </summary>
public sealed class EventProbe(int days = 30) : IProbe
{
    public string Name => "Eventos de estabilidad";
    private const int MaxPerQuery = 400;

    public void Collect(ProbeContext ctx)
    {
        var events = new List<SystemEvent>();
        long ms = days * 86_400_000L;
        string T = $"TimeCreated[timediff(@SystemTime) <= {ms}]";
        string? error = null;
        bool readable = true;

        void Run(string log, string xpath, Func<EventRecord, SystemEvent?> map)
        {
            try
            {
                var q = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
                using var reader = new EventLogReader(q);
                int n = 0;
                for (var rec = reader.ReadEvent(); rec is not null && n < MaxPerQuery; rec = reader.ReadEvent(), n++)
                {
                    using (rec) { if (map(rec) is { } e) events.Add(e); }
                }
            }
            catch (UnauthorizedAccessException ex) { readable = false; error = ex.Message; ctx.Issue(Name, $"{log}: sin permiso de lectura"); }
            catch (EventLogException ex) { error = ex.Message; ctx.Issue(Name, $"{log}: {ex.Message}"); }
        }

        SystemEvent Ev(EventRecord r, string kind, string summary) =>
            new(r.TimeCreated ?? DateTime.MinValue, r.LogName ?? "", r.ProviderName ?? "", r.Id, LevelName(r.Level), kind, summary);

        Run("System", $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and {T}]]",
            r => Ev(r, "ApagadoInesperado", "Kernel-Power 41: el sistema se reinició sin apagarse correctamente"));
        Run("System", $"*[System[Provider[@Name='Display'] and EventID=4101 and {T}]]",
            r => Ev(r, "GPURecuperada", "Display 4101: el controlador de pantalla dejó de responder y se recuperó"));
        Run("System", $"*[System[Provider[@Name='volsnap'] and (EventID=25 or EventID=33 or EventID=35 or EventID=36) and {T}]]",
            r => Ev(r, "InstantaneaPerdida", $"volsnap {r.Id}: " + r.Id switch
            {
                36 => "se anularon las instantáneas (límite de espacio)", 33 => "se eliminó la instantánea más antigua (límite)",
                25 => "instantáneas eliminadas (E/S lenta o falta de espacio)", _ => "instantáneas eliminadas"
            }));
        Run("System", $"*[System[(Provider[@Name='disk'] and (EventID=7 or EventID=51 or EventID=153)) and {T}]]",
            r => Ev(r, "Disco", $"disk {r.Id}: " + r.Id switch { 7 => "sector defectuoso", 51 => "error durante la paginación", _ => "operación de E/S reintentada" }));
        Run("System", $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and {T}]]",
            r => Ev(r, "WHEA", $"WHEA {r.Id}: error de hardware notificado"));
        // Bloqueos de GPU: se cuentan los informes de Windows Error Reporting (carpetas Kernel_141 / Kernel_117 de la
        // cola y del archivo de WER, legibles sin administrador), agrupando los que distan menos de 5 minutos.
        // NO se usan los eventos 1001 "LiveKernelEvent": WER los vuelve a registrar en cada reintento de envío
        // (en este equipo, cientos de entradas para solo 4 bloqueos).
        bool werReadable = false;
        var reports = new List<DateTime>();
        foreach (var dir in new[] { "ReportQueue", "ReportArchive" }.Select(d => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER", d)))
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories("Kernel_*"))
                {
                    werReadable = true;
                    var code = d.Name.Split('_') is { Length: > 1 } parts ? parts[1].ToLowerInvariant() : "";
                    if (code is "141" or "117" && d.CreationTime >= DateTime.Now.AddDays(-days)) reports.Add(d.CreationTime);
                }
                werReadable = true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { ctx.Issue(Name, $"WER: sin acceso a {dir}", true); }
        }
        DateTime? lastCluster = null;
        foreach (var t in reports.OrderBy(t => t))
        {
            if (lastCluster is { } lc && t - lc < TimeSpan.FromMinutes(5)) continue;
            lastCluster = t;
            events.Add(new SystemEvent(t, "WER", "LiveKernelEvent", 141, "Error", "BloqueoGPU", "Bloqueo del motor de vídeo (LiveKernelEvent 141): la GPU dejó de responder"));
        }
        if (!werReadable) ctx.Facts.MarkUnavailable("stab.gpuHangs30d", "no se pudo leer la cola de informes de WER");

        var report = new StabilityReport { Events = events.OrderByDescending(e => e.Time).ToList(), Days = days, EventLogReadable = readable, Error = error };
        ctx.Snapshot.Stability = report;

        var f = ctx.Facts;
        string src = $"registros de eventos ({days} días)";
        if (werReadable) f.Set("stab.gpuHangs30d", report.GpuHangs, $"informes de WER Kernel_141 ({days} días, agrupados a 5 min)");
        f.Set("stab.gpuRecovered30d", report.GpuRecovered, src);
        f.Set("stab.unexpectedShutdowns30d", report.UnexpectedShutdowns, src);
        f.Set("stab.snapshotLosses30d", report.SnapshotLosses, src);
        f.Set("stab.diskErrors30d", report.DiskErrors, src);
        f.Set("stab.whea30d", report.HardwareErrors, src);
        if (report.LastGpuHang is { } last) f.Set("stab.daysSinceGpuHang", Math.Round((DateTime.Now - last).TotalDays, 1), src);
        else f.Set("stab.daysSinceGpuHang", days, src + " (ninguno en el periodo)");
    }

    private static string LevelName(byte? level) => level switch { 1 => "Crítico", 2 => "Error", 3 => "Advertencia", 4 => "Información", _ => "—" };
}

/// <summary>Respaldos de la auditoría y documentos de origen (comprobación rápida, sin calcular huellas).</summary>
public sealed class BackupProbe : IProbe
{
    public string Name => "Respaldos";
    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Respaldos y recuperación", "");
        var root = ctx.Paths.BackupsRoot;
        try
        {
            var latest = Directory.Exists(root) ? new DirectoryInfo(root).GetDirectories("respaldo_*").OrderByDescending(d => d.Name).FirstOrDefault() : null;
            f.Set("backup.exists", latest is not null, $"carpeta {root}");
            if (latest is not null)
            {
                f.Set("backup.latest", latest.Name, $"carpeta {root}");
                var man = Path.Combine(latest.FullName, "manifiesto_sha256.csv");
                int files = File.Exists(man) ? Math.Max(0, File.ReadLines(man).Count() - 1) : 0;
                f.Set("backup.manifestFiles", files, "manifiesto_sha256.csv");
                f.Set("backup.driver2581", Directory.Exists(Path.Combine(latest.FullName, "controlador_amd_25.8.1_oem0")), "carpeta del respaldo");
                s.Add("Último respaldo", $"{latest.FullName} · {files} archivos en el manifiesto", "carpeta");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ctx.Issue(Name, ex.Message, true); }
        s.Add("Disco del respaldo", f.GetBool("disk.backup.separatePhysical") switch
        {
            true => $"{f.Get("disk.backup.letter")}: está en otro disco físico ({f.Get("disk.backup.model") ?? "?"}) distinto del sistema {f.Get("disk.system.letter")}: — comprobado",
            false => $"¡{f.Get("disk.backup.letter")}: está en el MISMO disco físico que el sistema!",
            _ => Directory.Exists(root) ? "No comprobado" : $"Sin carpeta de respaldos ({root}): opcional"
        }, "WMI");
        f.Set("audit.docsFound", Directory.Exists(ctx.Paths.AuditDocs), ctx.Paths.AuditDocs);
        s.Add("Carpeta de la auditoría", Directory.Exists(ctx.Paths.AuditDocs) ? ctx.Paths.AuditDocs : "No encontrada", "—");
        s.Add("Puntos de restauración", "Requiere administrador para listarlos (ver SEC-RP-01).", "—");
        f.MarkUnavailable("sec.restorePoints", "listar los puntos requiere administrador");
    }
}
