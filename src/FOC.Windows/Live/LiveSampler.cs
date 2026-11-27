using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FOC.Core.Infrastructure;
using FOC.Windows.Native;
using FOC.Windows.Probes;

namespace FOC.Windows.Live;

/// <summary>Una muestra de métricas reales. Un valor null significa "no disponible" (nunca se inventa).</summary>
public sealed record LiveSample(
    DateTime Time,
    double? CpuPct, double? CpuMaxCorePct, double? CpuMHz, double? DpcPct,
    double? GpuPct, double? GpuTempC, int? GpuFanRpm, int? GpuPowerRaw, double? GpuCoreMHz, double? GpuMemMHz, double? VramUsedMB,
    double RamUsedGB, double RamTotalGB, double CommitGB, double CommitLimitGB,
    double? DiskActivePct, double? DiskMBps, double? DiskLatencyMs,
    bool FortniteRunning, double? FortniteRamMB, double? FortniteCpuPct,
    double SelfCpuPct, double SelfRamMB,
    double? GpuPowerW = null, double? GpuFanPct = null);

/// <summary>
/// Lector de métricas en vivo: contadores de rendimiento de Windows (nombres en inglés, válidos también en
/// Windows en español), D3DKMT para la GPU y GlobalMemoryStatusEx. Solo funciona mientras la aplicación lo pide
/// (panel visible); no hay ningún proceso ni servicio residente.
/// </summary>
public sealed partial class LiveSampler : IDisposable
{
    private readonly D3dkmtAdapter? _gpu;
    private readonly PerformanceCounter? _cpu, _freq, _perf, _dpc, _diskIdle, _diskBytes, _diskLat, _vram;
    private readonly List<PerformanceCounter> _cores = [];
    private PerformanceCounter? _fnCpu;
    private readonly PerformanceCounterCategory? _gpuEngine;
    private Dictionary<string, CounterSample> _prevEngine = new(StringComparer.Ordinal);
    private readonly Process _self = Process.GetCurrentProcess();
    private TimeSpan _selfCpu0;
    private DateTime _t0;
    private int _tick;
    private bool _fnRunning;
    private double? _fnRam;
    private readonly int _ncpu = Environment.ProcessorCount;

    [GeneratedRegex(@"^\d+,\d+$")] private static partial Regex CoreRx();

    public LiveSampler()
    {
        try { _gpu = D3dkmtAdapter.OpenPreferred(); } catch (Exception ex) { FileLog.Warn("D3DKMT no disponible", ex); }
        _cpu = Pc("Processor Information", "% Processor Time", "_Total");
        _freq = Pc("Processor Information", "Processor Frequency", "_Total");
        _perf = Pc("Processor Information", "% Processor Performance", "_Total");
        _dpc = Pc("Processor Information", "% DPC Time", "_Total");
        _diskIdle = Pc("PhysicalDisk", "% Idle Time", "_Total");
        _diskBytes = Pc("PhysicalDisk", "Disk Bytes/sec", "_Total");
        _diskLat = Pc("PhysicalDisk", "Avg. Disk sec/Transfer", "_Total");
        try
        {
            foreach (var inst in new PerformanceCounterCategory("Processor Information").GetInstanceNames().Where(i => CoreRx().IsMatch(i)).OrderBy(i => i))
                if (Pc("Processor Information", "% Processor Time", inst) is { } c) _cores.Add(c);
        }
        catch (Exception ex) { FileLog.Warn("Contadores por núcleo no disponibles", ex); }
        try { _gpuEngine = new PerformanceCounterCategory("GPU Engine"); _ = _gpuEngine.CategoryType; }
        catch (Exception ex) { _gpuEngine = null; FileLog.Warn("Contadores GPU Engine no disponibles", ex); }
        if (_gpu is not null)
        {
            try
            {
                var inst = new PerformanceCounterCategory("GPU Adapter Memory").GetInstanceNames()
                    .FirstOrDefault(i => i.StartsWith(_gpu.LuidCounterName, StringComparison.OrdinalIgnoreCase));
                if (inst is not null) _vram = Pc("GPU Adapter Memory", "Dedicated Usage", inst);
            }
            catch (Exception ex) { FileLog.Warn("Contador de VRAM no disponible", ex); }
        }
        _selfCpu0 = _self.TotalProcessorTime;
        _t0 = DateTime.UtcNow;
    }

    private static PerformanceCounter? Pc(string cat, string name, string inst)
    {
        try { var c = new PerformanceCounter(cat, name, inst, readOnly: true); c.NextValue(); return c; }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or FormatException)
        {
            FileLog.Warn($"Contador no disponible: {cat}\\{name}({inst})", ex);
            return null;
        }
    }

    private static double? Read(PerformanceCounter? c)
    {
        if (c is null) return null;
        try { var v = c.NextValue(); return float.IsFinite(v) ? v : null; } catch { return null; }
    }

    public LiveSample Sample()
    {
        _tick++;
        double? cpu = Clamp(Read(_cpu));
        double? maxCore = _cores.Count > 0 ? _cores.Select(Read).Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Max() : null;
        if (maxCore is { } mc && double.IsNaN(mc)) maxCore = null;
        double? mhz = Read(_freq) is { } fq && Read(_perf) is { } pf ? fq * pf / 100.0 : null;

        GpuPerf? gp = null; double? core = null;
        try { gp = _gpu?.QueryPerf(); core = _gpu?.QueryNodeClockMHz(0); } catch { }
        // NVIDIA: NVML da relojes, potencia (W) y ventilador reales.
        var nv = _gpu?.Ids?.VendorId == 0x10DE ? Nvml.Sample() : null;
        if (nv is not null) { core = nv.CoreMHz ?? core; }
        double? vram = Read(_vram) is { } vb ? vb / 1048576.0 : null;

        var ms = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        NativeMethods.GlobalMemoryStatusEx(ref ms);
        double gb = 1073741824.0;

        if (_tick % 5 == 1) RefreshFortnite();
        double? fnCpu = _fnRunning && Read(_fnCpu) is { } fc ? fc / _ncpu : null;

        var now = DateTime.UtcNow;
        var selfCpu = _self.TotalProcessorTime;
        _self.Refresh();
        double el = (now - _t0).TotalMilliseconds;
        double selfPct = el > 0 ? (selfCpu - _selfCpu0).TotalMilliseconds / el / _ncpu * 100 : 0;
        _selfCpu0 = selfCpu; _t0 = now;

        return new LiveSample(DateTime.Now, cpu, Clamp(maxCore), mhz, Read(_dpc),
            ReadGpu3D(), nv?.TempC ?? gp?.TemperatureC, gp?.FanRpm, gp?.PowerRaw, core, nv?.MemMHz ?? gp?.MemoryClockMHz, vram,
            (ms.ullTotalPhys - ms.ullAvailPhys) / gb, ms.ullTotalPhys / gb, (ms.ullTotalPageFile - ms.ullAvailPageFile) / gb, ms.ullTotalPageFile / gb,
            Read(_diskIdle) is { } idle ? Clamp(100 - idle) : null, Read(_diskBytes) is { } bps ? bps / 1048576.0 : null, Read(_diskLat) is { } lat ? lat * 1000 : null,
            _fnRunning, _fnRam, Clamp(fnCpu), Math.Max(0, selfPct), _self.WorkingSet64 / 1048576.0, nv?.PowerW, nv?.FanPct);
    }

    /// <summary>Uso 3D de la GPU: suma de los motores 3D del adaptador (como el Administrador de tareas).</summary>
    private double? ReadGpu3D()
    {
        if (_gpuEngine is null || _gpu is null) return null;
        try
        {
            var data = _gpuEngine.ReadCategory();
            InstanceDataCollection? util = data.Contains("Utilization Percentage") ? data["Utilization Percentage"] : null;
            if (util is null)
                foreach (InstanceDataCollection col in data.Values)
                    foreach (InstanceData d in col.Values) { if (d.Sample.CounterType == PerformanceCounterType.Timer100Ns) util = col; break; }
            if (util is null) return null;
            var cur = new Dictionary<string, CounterSample>(StringComparer.Ordinal);
            double total = 0; bool any = false;
            foreach (InstanceData d in util.Values)
            {
                if (!d.InstanceName.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase) || !d.InstanceName.Contains(_gpu.LuidCounterName, StringComparison.OrdinalIgnoreCase)) continue;
                cur[d.InstanceName] = d.Sample;
                if (_prevEngine.TryGetValue(d.InstanceName, out var prev)) { total += CounterSample.Calculate(prev, d.Sample); any = true; }
            }
            _prevEngine = cur;
            return any ? Clamp(total) : (cur.Count > 0 ? 0 : null);
        }
        catch (Exception) { return null; }
    }

    private void RefreshFortnite()
    {
        Process[] ps = [];
        try
        {
            ps = Process.GetProcessesByName(FortniteProbe.ProcessName);
            bool running = ps.Length > 0;
            _fnRam = running ? ps.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } }) / 1048576.0 : null;
            if (running && !_fnRunning) _fnCpu = Pc("Process", "% Processor Time", FortniteProbe.ProcessName);
            if (!running && _fnRunning) { _fnCpu?.Dispose(); _fnCpu = null; }
            _fnRunning = running;
        }
        catch { }
        finally { foreach (var p in ps) p.Dispose(); }
    }

    private static double? Clamp(double? v) => v is { } x ? Math.Clamp(x, 0, 100) : null;

    public void Dispose()
    {
        foreach (var c in new[] { _cpu, _freq, _perf, _dpc, _diskIdle, _diskBytes, _diskLat, _vram, _fnCpu }) c?.Dispose();
        foreach (var c in _cores) c.Dispose();
        _gpu?.Dispose();
        _self.Dispose();
    }
}
