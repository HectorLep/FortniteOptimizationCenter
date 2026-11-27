using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FOC.Core.Competition;

namespace FOC.Windows.Execution;

/// <summary>Grupo de procesos con el mismo nombre (p. ej. todas las pestañas de Chrome).</summary>
public sealed record RunningApp(string Name, string Display, ProcessClass Class, int Count, double MemoryMB, bool HasWindow, string? Path, string? Note)
{
    public bool DefaultChecked => Class == ProcessClass.Conocido && (CompetitionPolicy.Known.TryGetValue(Name, out var k) ? k.DefaultChecked : false);
}

public sealed record CloseOutcome(string Name, string Display, bool Closed, bool Forced, string Message, string? Path);

/// <summary>
/// Cierre limpio de aplicaciones para el Modo Competición: primero CloseMainWindow (lo mismo que pulsar la X) y,
/// solo si en 3 s no ha salido y es una aplicación conocida, Kill. Nunca toca procesos de otra sesión, del
/// sistema, de seguridad, de NVIDIA, de Epic ni de Easy Anti-Cheat (CompetitionPolicy). No cambia prioridades ni
/// afinidades de ningún proceso.
/// </summary>
public static class ProcessCloser
{
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(3);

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

        var result = new List<RunningApp>();
        foreach (var (name, procs) in groups)
        {
            try
            {
                bool otherSession = procs.Any(p => Safe(() => p.SessionId, -1) != session);
                double mem = procs.Sum(p => Safe(() => p.WorkingSet64, 0L)) / 1048576.0;
                bool window = procs.Any(p => Safe(() => p.MainWindowHandle, IntPtr.Zero) != IntPtr.Zero);
                string? path = procs.Select(ImagePath).FirstOrDefault(x => x is not null);
                var cls = CompetitionPolicy.Classify(name, path, otherSession, mem, window);
                if (cls == ProcessClass.Protegido) continue;
                string display = CompetitionPolicy.Known.TryGetValue(name, out var k) ? k.Display : DescribeFile(path) ?? name;
                string? note = cls == ProcessClass.SoloInformativo ? CompetitionPolicy.InfoOnly[name]
                    : cls == ProcessClass.Otro ? "Aplicación no reconocida: se pide cerrar, pero no se fuerza (podría estar pidiendo guardar)." : k?.Note;
                if (cls == ProcessClass.SoloInformativo && mem < 100) continue;
                result.Add(new RunningApp(name, display, cls, procs.Count, Math.Round(mem), window, path, note));
            }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        return result.OrderBy(r => r.Class switch { ProcessClass.Conocido => 0, ProcessClass.Otro => 1, _ => 2 }).ThenByDescending(r => r.MemoryMB).ToList();
    }

    /// <summary>Cierra un grupo. Vuelve a comprobar la política con los datos actuales antes de tocar nada.</summary>
    public static async Task<CloseOutcome> CloseAsync(string name)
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
            string display = CompetitionPolicy.Known.TryGetValue(name, out var k) ? k.Display : name;
            if (cls is ProcessClass.Protegido or ProcessClass.SoloInformativo)
                return new(name, display, false, false, "Proceso protegido: no se cierra.", path);

            foreach (var p in procs) Safe(() => p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow(), false);
            var deadline = DateTime.UtcNow + GracePeriod;
            while (DateTime.UtcNow < deadline && procs.Any(p => !HasExited(p))) await Task.Delay(150);

            var alive = procs.Where(p => !HasExited(p)).ToList();
            if (alive.Count == 0) return new(name, display, true, false, "Cerrada correctamente.", path);
            if (!CompetitionPolicy.MayForceKill(cls))
                return new(name, display, false, false, "Sigue abierta: no respondió en 3 s y no se fuerza (puede estar pidiendo guardar).", path);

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
