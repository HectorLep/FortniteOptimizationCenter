using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FOC.Core.Competition;
using FOC.Core.Games;
using FOC.Windows.Execution;

namespace FOC.Windows.Live;

public enum LiveKind { Juego, AppPesada, App }

/// <summary>Aplicación o juego abierto ahora mismo (agrupado por nombre de proceso).</summary>
public sealed record LiveApp(string Process, string Display, string? Title, string? ExePath, LiveKind Kind, int Count, double CpuPercent, double RamMB, bool Protected, bool OtherSession = false)
{
    /// <summary>Sin ventana visible (bandeja o segundo plano).</summary>
    public bool Background => Title is null;
    /// <summary>Supera el umbral de consumo real del Modo Competición.</summary>
    public bool Heavy => CpuPercent > CompetitionPolicy.HeavyCpuPercent || RamMB > CompetitionPolicy.HeavyRamMB;
}

/// <summary>
/// Lista en vivo de las aplicaciones con ventana visible y de los juegos de la biblioteca, con su CPU (% del
/// total de los 6 hilos, medido entre dos lecturas) y su memoria (conjunto de trabajo). Solo lectura: no abre
/// los procesos más que con PROCESS_QUERY_LIMITED_INFORMATION ni lee su memoria.
/// </summary>
public sealed class LiveAppScanner
{
    private Dictionary<int, TimeSpan> _lastCpu = [];
    private DateTime _lastAt = DateTime.MinValue;

    public IReadOnlyList<LiveApp> Scan()
    {
        var windows = VisibleWindows();
        int self = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;
        var now = DateTime.UtcNow;
        double elapsed = _lastAt == DateTime.MinValue ? 0 : (now - _lastAt).TotalMilliseconds;
        var cpuNow = new Dictionary<int, TimeSpan>();

        var groups = new Dictionary<string, List<Process>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            string name;
            try { name = p.ProcessName; } catch (InvalidOperationException) { p.Dispose(); continue; }
            if (p.Id == self || p.Id <= 4) { p.Dispose(); continue; }
            if (!groups.TryGetValue(name, out var l)) groups[name] = l = [];
            l.Add(p);
        }

        var result = new List<LiveApp>();
        foreach (var (name, procs) in groups)
        {
            try
            {
                bool game = GameLibrary.IsGame(name);
                var title = procs.Select(p => windows.TryGetValue(p.Id, out var t) ? t : null).FirstOrDefault(t => t is not null);
                bool lighten = GameLibrary.Apps.ContainsKey(name) || CompetitionPolicy.IsUserHeavy(name);
                bool otherSession = procs.Any(p => Safe(() => p.SessionId, -1) != session);

                double cpuDelta = 0;
                foreach (var p in procs)
                {
                    var t = TrackCpu(p, cpuNow);
                    if (t is { } cur && _lastCpu.TryGetValue(p.Id, out var prev) && cur >= prev) cpuDelta += (cur - prev).TotalMilliseconds;
                }
                double cpu = elapsed > 0 ? Math.Min(100, cpuDelta / (elapsed * Environment.ProcessorCount) * 100) : 0;
                double ram = procs.Sum(p => Safe(() => p.WorkingSet64, 0L)) / 1048576.0;
                bool heavy = cpu > CompetitionPolicy.HeavyCpuPercent || ram > CompetitionPolicy.HeavyRamMB;

                // Apps con ventana visible, juegos (de la biblioteca o de su lista), apps pesadas conocidas aunque estén
                // en la bandeja, y procesos de fondo sin ventana que superan el umbral de consumo.
                if (!game && title is null && !lighten && !heavy) continue;
                if (otherSession && !game) continue;
                if (CompetitionPolicy.InfoOnly.ContainsKey(name)) continue;

                string? path = procs.Select(ProcessCloser.ImagePath).FirstOrDefault(x => x is not null);
                bool prot = !game && CompetitionPolicy.IsProtected(name, path);
                if (prot && !lighten) continue;   // procesos del sistema, de seguridad, NVIDIA, EAC…: no se listan
                var kind = game ? LiveKind.Juego : lighten || CompetitionPolicy.IsKnown(name) ? LiveKind.AppPesada : LiveKind.App;
                string display = GameLibrary.Find(name)?.Name
                                 ?? (GameLibrary.Apps.TryGetValue(name, out var a) ? a.Display : null)
                                 ?? (CompetitionPolicy.TryGetKnown(name, out var k) ? k.Display : null)
                                 ?? Describe(path) ?? name;
                result.Add(new LiveApp(name, display, title, path, kind, procs.Count, Math.Round(cpu, 1), Math.Round(ram), prot, otherSession));
            }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        _lastCpu = cpuNow;
        _lastAt = now;
        return result.OrderBy(r => r.Kind).ThenByDescending(r => r.CpuPercent).ThenByDescending(r => r.RamMB).ToList();
    }

    private static TimeSpan? TrackCpu(Process p, Dictionary<int, TimeSpan> into)
    {
        try { var t = p.TotalProcessorTime; into[p.Id] = t; return t; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    private static string? Describe(string? path)
    {
        if (path is null) return null;
        try { var d = FileVersionInfo.GetVersionInfo(path).FileDescription; return string.IsNullOrWhiteSpace(d) ? null : d.Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return fallback; }
    }

    // ---------- Ventanas visibles de nivel superior (no ocultas ni "cloaked") ----------

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    private static Dictionary<int, string> VisibleWindows()
    {
        var map = new Dictionary<int, string>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
            if ((GetWindowLongW(h, -20 /*GWL_EXSTYLE*/) & 0x80 /*WS_EX_TOOLWINDOW*/) != 0) return true;
            if (DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out var cloaked, 4) == 0 && cloaked != 0) return true;
            int len = GetWindowTextLengthW(h);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowTextW(h, sb, sb.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            map.TryAdd(pid, sb.ToString());
            return true;
        }, IntPtr.Zero);
        return map;
    }
}
