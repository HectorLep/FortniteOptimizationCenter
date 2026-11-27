using System.Runtime.InteropServices;
using FOC.Core.Facts;
using FOC.Core.Inventory;

namespace FOC.Windows.Native;

public sealed record NvmlSample(double? TempC, double? PowerW, double? CoreMHz, double? MemMHz, double? FanPct, double? UtilPct, double? VramUsedMB);

/// <summary>
/// NVIDIA Management Library (nvml.dll, instalada por el controlador de NVIDIA). Solo funciones de consulta:
/// temperatura, potencia, relojes, ventilador, uso y BAR1 (Resizable BAR). Nunca se llama a funciones Set*.
/// </summary>
public static class Nvml
{
    [StructLayout(LayoutKind.Sequential)] private struct Bar1 { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] private struct Mem { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] private struct Util { public uint Gpu, Memory; }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetBAR1MemoryInfo(IntPtr device, out Bar1 bar1);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Mem mem);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Util util);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);

    private static readonly Lock Gate = new();
    private static bool _init, _failed;
    private static IntPtr _dev;

    private static bool Ensure()
    {
        lock (Gate)
        {
            if (_init) return true;
            if (_failed) return false;
            try
            {
                if (nvmlInit_v2() != 0 || nvmlDeviceGetHandleByIndex_v2(0, out _dev) != 0) { _failed = true; return false; }
                _init = true;
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { _failed = true; return false; }
        }
    }

    public static NvmlSample? Sample()
    {
        if (!Ensure()) return null;
        lock (Gate)
        {
            double? T = nvmlDeviceGetTemperature(_dev, 0, out var t) == 0 ? t : null;
            double? P = nvmlDeviceGetPowerUsage(_dev, out var mw) == 0 ? mw / 1000.0 : null;
            double? C = nvmlDeviceGetClockInfo(_dev, 0, out var c) == 0 ? c : null;
            double? M = nvmlDeviceGetClockInfo(_dev, 2, out var m) == 0 ? m : null;
            double? F = nvmlDeviceGetFanSpeed(_dev, out var fan) == 0 ? fan : null;
            double? U = nvmlDeviceGetUtilizationRates(_dev, out var u) == 0 ? u.Gpu : null;
            double? V = nvmlDeviceGetMemoryInfo(_dev, out var mem) == 0 ? mem.Used / 1048576.0 : null;
            return new NvmlSample(T, P, C, M, F, U, V);
        }
    }

    /// <summary>BAR1 en MB: ~256 MB sin Resizable BAR; del orden de la VRAM con Resizable BAR activo.</summary>
    public static double? Bar1TotalMB()
    {
        if (!Ensure()) return null;
        lock (Gate) return nvmlDeviceGetBAR1MemoryInfo(_dev, out var b) == 0 ? b.Total / 1048576.0 : null;
    }

    public static double? PowerLimitW()
    {
        if (!Ensure()) return null;
        lock (Gate) return nvmlDeviceGetPowerManagementLimit(_dev, out var mw) == 0 ? mw / 1000.0 : null;
    }

    public static void Shutdown()
    {
        lock (Gate) { if (_init) { try { nvmlShutdown(); } catch { } _init = false; } }
    }
}

internal static class NvmlProbe
{
    public static void Collect(FactStore f, InventorySection s)
    {
        const string src = "NVML (nvml.dll del controlador de NVIDIA)";
        if (Nvml.Bar1TotalMB() is { } bar1)
        {
            bool rebar = bar1 >= 1024;
            f.Set("gpu.nv.bar1MB", Math.Round(bar1), src);
            f.Set("gpu.rebar.enabled", rebar, src + ": BAR1 ≥ 1 GB indica Resizable BAR activo");
            s.Add("Resizable BAR", rebar ? $"Activo (BAR1 = {bar1 / 1024:0.#} GB)" : $"Inactivo (BAR1 = {bar1:0} MB)", src);
        }
        else f.MarkUnavailable("gpu.rebar.enabled", "NVML no disponible");
        if (Nvml.Sample() is { } x)
        {
            if (x.TempC is { } t) f.Set("gpu.tempNowC", t, src);
            if (x.PowerW is { } p) s.Add("Potencia actual", $"{p:0} W", src);
            if (x.CoreMHz is { } c && x.MemMHz is { } m) s.Add("Relojes actuales", $"GPU {c:0} MHz · memoria {m:0} MHz", src);
        }
        if (Nvml.PowerLimitW() is { } pl) { f.Set("gpu.nv.powerLimitW", Math.Round(pl), src); s.Add("Límite de potencia", $"{pl:0} W (no se modifica)", src); }
    }
}
