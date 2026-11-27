using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FOC.Core.Competition;

namespace FOC.Windows.Execution;

/// <summary>Grupo de procesos con el mismo nombre (p. ej. todas las pestañas de Chrome).</summary>
public sealed record RunningApp(string Name, string Display, ProcessClass Class, int Count, double MemoryMB, bool HasWindow, string? Path, string? Note, double CpuPercent = 0)
{
    public bool DefaultChecked => Class == ProcessClass.Pesado
                                  || (Class == ProcessClass.Conocido && CompetitionPolicy.TryGetKnown(Name, out var k) && k.DefaultChecked);
}

public sealed record CloseOutcome(string Name, string Display, bool Closed, bool Forced, string Message, string? Path);

/// <summary>
/// Cierre de aplicaciones para el Modo Competición y el selector en vivo: primero CloseMainWindow (lo mismo que
/// pulsar la X) y, solo si en 3 s no ha salido y la política lo permite, Kill. «Forzar cierre» (manual, con
/// confirmación) mata el árbol de procesos sin esperar. Nunca toca procesos de otra sesión, del sistema, de
/// seguridad, de NVIDIA, de Epic ni de Easy Anti-Cheat (CompetitionPolicy), tampoco como hijos de otra app. No
/// cambia prioridades ni afinidades de ningún proceso.
/// </summary>
public static class ProcessCloser
{
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(3);

    /// <summary>Ventana de medición de CPU del escaneo (dos lecturas de TotalProcessorTime).</summary>
    public static readonly TimeSpan CpuSample = TimeSpan.FromMilliseconds(700);

    public static IReadOnlyList<RunningApp> Scan()
    {
        int session = Process.GetCurrentProcess().SessionId;
        int self = Environment.ProcessId;
        var groups = new Dictionary<string, List<Process>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            if (p.Id == self || p.Id <= 4) { p.Dispose(); continue; }
            string name;
            try { name = p.ProcessName; } catch (InvalidOperationException) { p.Dispose(); continue; }
            if (!groups.TryGetValue(name, out var l)) groups[name] = l = [];
            l.Add(p);
        }

        // CPU real: dos lecturas separadas por CpuSample, en % del total de los hilos lógicos (como el Administrador de tareas).
        var cpu0 = new Dictionary<int, TimeSpan>();
        foreach (var p in groups.Values.SelectMany(x => x)) if (Cpu(p) is { } t) cpu0[p.Id] = t;
        var t0 = Stopwatch.GetTimestamp();
        Thread.Sleep(CpuSample);
        double elapsedMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

        var result = new List<RunningApp>();
        foreach (var (name, procs) in groups)
        {
            try
            {
                bool otherSession = procs.Any(p => Safe(() => p.SessionId, -1) != session);
                double mem = procs.Sum(p => Safe(() => p.WorkingSet64, 0L)) / 1048576.0;
                bool window = procs.Any(p => Safe(() => p.MainWindowHandle, IntPtr.Zero) != IntPtr.Zero);
                double cpuMs = procs.Sum(p => cpu0.TryGetValue(p.Id, out var a) && Cpu(p) is { } b && b >= a ? (b - a).TotalMilliseconds : 0);
                double cpu = Math.Round(Math.Min(100, cpuMs / (elapsedMs * Environment.ProcessorCount) * 100), 1);
                string? path = procs.Select(ImagePath).FirstOrDefault(x => x is not null);
                var cls = CompetitionPolicy.Classify(name, path, otherSession, mem, window, cpu);
                if (cls == ProcessClass.Protegido) continue;
                bool known = CompetitionPolicy.TryGetKnown(name, out var k);
                string display = known ? k.Display : DescribeFile(path) ?? name;
                string? note = cls switch
                {
                    ProcessClass.SoloInformativo => CompetitionPolicy.InfoOnly[name],
                    ProcessClass.Pesado => $"No reconocida, pero consume {CompetitionPolicy.HeavyReason(cpu, mem)}: se propone cerrarla. " +
                                           (window ? "Se pide cerrar como la X; si sigue abierta, use «Forzar cierre» en el selector en vivo." : "Sin ventana: si no sale en 3 s, se fuerza su cierre."),
                    ProcessClass.Otro when CompetitionPolicy.IsDevTool(name) => "Editor o IDE: no se marca por consumo (podría tener trabajo sin guardar).",
                    ProcessClass.Otro => "Aplicación no reconocida: se pide cerrar, pero no se fuerza (podría estar pidiendo guardar).",
                    _ => known ? k.Note : null,
                };
                if (cls == ProcessClass.SoloInformativo && mem < 100) continue;
                result.Add(new RunningApp(name, display, cls, procs.Count, Math.Round(mem), window, path, note, cpu));
            }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        return result.OrderBy(r => r.Class switch { ProcessClass.Conocido => 0, ProcessClass.Pesado => 1, ProcessClass.Otro => 2, _ => 3 })
            .ThenByDescending(r => r.CpuPercent).ThenByDescending(r => r.MemoryMB).ToList();
    }

    private static TimeSpan? Cpu(Process p) => Safe<TimeSpan?>(() => p.TotalProcessorTime, null);

    /// <summary>
    /// Cierra un grupo. Vuelve a comprobar la política con los datos actuales antes de tocar nada.
    /// <paramref name="scanned"/> es la clase que tenía en el escaneo (el consumo de CPU no se vuelve a medir aquí):
    /// solo se usa si el proceso sigue sin ser protegido.
    /// </summary>
    public static async Task<CloseOutcome> CloseAsync(string name, ProcessClass? scanned = null)
    {
        var procs = Process.GetProcessesByName(name).Where(p => p.Id != Environment.ProcessId).ToList();
        try
        {
            if (procs.Count == 0) return new(name, name, true, false, "Ya estaba cerrada.", null);
            int session = Process.GetCurrentProcess().SessionId;
            string? path = procs.Select(ImagePath).FirstOrDefault(x => x is not null);
            bool otherSession = procs.Any(p => Safe(() => p.SessionId, -1) != session);
            double mem = procs.Sum(p => Safe(() => p.WorkingSet64, 0L)) / 1048576.0;
            bool window = procs.Any(p => Safe(() => p.MainWindowHandle, IntPtr.Zero) != IntPtr.Zero);
            var cls = CompetitionPolicy.Classify(name, path, otherSession, mem, window);
            if (cls == ProcessClass.Protegido && scanned is ProcessClass.Pesado or ProcessClass.Otro && CompetitionPolicy.MayForceKillManually(name, path, otherSession))
                cls = scanned.Value;   // dejó de cumplir el umbral entre el escaneo y el cierre, pero no es protegido
            string display = CompetitionPolicy.TryGetKnown(name, out var k) ? k.Display : name;
            if (cls is ProcessClass.Protegido or ProcessClass.SoloInformativo)
                return new(name, display, false, false, "Proceso protegido: no se cierra.", path);

            foreach (var p in procs) Safe(() => p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow(), false);
            var deadline = DateTime.UtcNow + GracePeriod;
            while (DateTime.UtcNow < deadline && procs.Any(p => !HasExited(p))) await Task.Delay(150);

            var alive = procs.Where(p => !HasExited(p)).ToList();
            if (alive.Count == 0) return new(name, display, true, false, "Cerrada correctamente.", path);
            if (!CompetitionPolicy.MayForceKill(cls, window))
                return new(name, display, false, false, "Sigue abierta: no respondió en 3 s y no se fuerza (puede estar pidiendo guardar). Use «Forzar cierre» en el selector en vivo si no responde.", path);

            int failed = 0;
            foreach (var p in alive)
            {
                try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { failed++; }
            }
            await Task.Delay(300);
            int still = procs.Count(p => !HasExited(p));
            return still == 0
                ? new(name, display, true, true, "No respondió en 3 s: se forzó el cierre.", path)
                : new(name, display, false, failed > 0, $"{still} proceso(s) siguen abiertos (sin permiso para cerrarlos).", path);
        }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    /// <summary>
    /// «Forzar cierre» del selector en vivo (el usuario ya lo confirmó): Kill(entireProcessTree: true) de cada proceso
    /// del grupo, sin pedir cerrar antes. Revalida la política con los datos actuales. Si algún descendiente es un
    /// proceso protegido (p. ej. un launcher que arrancó Easy Anti-Cheat o una terminal), no se usa el árbol
    /// completo: se cierran uno a uno solo los procesos no protegidos y los protegidos siguen intactos.
    /// </summary>
    public static async Task<CloseOutcome> ForceKillAsync(string name)
    {
        var procs = Process.GetProcessesByName(name).Where(p => p.Id != Environment.ProcessId).ToList();
        try
        {
            if (procs.Count == 0) return new(name, name, true, false, "Ya estaba cerrada.", null);
            int session = Process.GetCurrentProcess().SessionId;
            string? path = procs.Select(ImagePath).FirstOrDefault(x => x is not null);
            bool otherSession = procs.Any(p => Safe(() => p.SessionId, -1) != session);
            string display = CompetitionPolicy.TryGetKnown(name, out var k) ? k.Display : DescribeFile(path) ?? name;
            if (!CompetitionPolicy.MayForceKillManually(name, path, otherSession))
                return new(name, display, false, false, "Proceso protegido (sistema, seguridad, controlador, Epic, Easy Anti-Cheat o terminal): no se fuerza.", path);

            var tree = ProcessTree.Snapshot();
            var roots = procs.Select(p => p.Id).ToHashSet();
            var descendants = tree.Descendants(roots);
            var protectedKids = new List<string>();
            var killables = new List<int>();
            foreach (var pid in descendants)
            {
                using var d = TryGet(pid);
                if (d is null) continue;
                string dn = Safe(() => d.ProcessName, "");
                if (dn.Equals("conhost", StringComparison.OrdinalIgnoreCase)) continue;   // la consola de un hijo: se cierra sola con él
                if (Safe(() => d.SessionId, -1) != session || CompetitionPolicy.IsProtected(dn, ImagePath(d))) protectedKids.Add(dn);
                else killables.Add(pid);
            }

            int failed = 0;
            bool wholeTree = protectedKids.Count == 0;
            foreach (var p in procs)
            {
                try { p.Kill(entireProcessTree: wholeTree); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { failed++; }
            }
            if (!wholeTree)
                foreach (var pid in killables)
                {
                    using var d = TryGet(pid);
                    try { d?.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                }

            await Task.Delay(400);
            int still = procs.Count(p => !HasExited(p));
            string kids = protectedKids.Count == 0 ? "" : $" Se dejaron intactos {protectedKids.Count} proceso(s) hijo(s) protegidos ({string.Join(", ", protectedKids.Distinct(StringComparer.OrdinalIgnoreCase))}).";
            return still == 0
                ? new(name, display, true, true, (wholeTree ? "Cierre forzado (con sus procesos hijos)." : "Cierre forzado.") + kids, path)
                : new(name, display, false, failed > 0, $"{still} proceso(s) siguen abiertos (sin permiso para cerrarlos: puede que se ejecuten como administrador).{kids}", path);
        }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    private static Process? TryGet(int pid)
    {
        try { return Process.GetProcessById(pid); } catch (ArgumentException) { return null; } catch (InvalidOperationException) { return null; }
    }

    /// <summary>Reabre una aplicación cerrada por el modo (solo rutas guardadas por la propia app y revalidadas).</summary>
    public static string Reopen(ClosedApp app)
    {
        if (!CompetitionPolicy.IsReopenable(app.Path) || !File.Exists(app.Path)) return $"{app.Display}: no se reabre (ruta no válida o ya no existe).";
        if (Process.GetProcessesByName(app.Name).Length > 0) return $"{app.Display}: ya está abierta.";
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(app.Path!) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(app.Path!) });
            return $"{app.Display}: reabierta.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return $"{app.Display}: no se pudo reabrir ({ex.Message})."; }
    }

    private static bool HasExited(Process p) => Safe(() => p.HasExited, true);

    private static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return fallback; }
    }

    private static string? DescribeFile(string? path)
    {
        if (path is null) return null;
        try { var d = FileVersionInfo.GetVersionInfo(path).FileDescription; return string.IsNullOrWhiteSpace(d) ? null : d.Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Ruta del ejecutable con permisos mínimos (PROCESS_QUERY_LIMITED_INFORMATION), sin leer su memoria.</summary>
    public static string? ImagePath(Process p)
    {
        IntPtr h = IntPtr.Zero;
        try
        {
            h = OpenProcess(0x1000, false, p.Id);
            if (h == IntPtr.Zero) return null;
            var sb = new StringBuilder(1024);
            int len = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString(0, len) : null;
        }
        catch (InvalidOperationException) { return null; }
        finally { if (h != IntPtr.Zero) CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
