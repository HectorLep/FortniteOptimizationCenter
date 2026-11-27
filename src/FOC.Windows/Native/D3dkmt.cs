using System.Runtime.InteropServices;

namespace FOC.Windows.Native;

public sealed record GpuDeviceIds(int VendorId, int DeviceId, int SubVendorId, int SubSystemId, int RevisionId);

/// <summary>Telemetría del adaptador (la misma fuente que usa el Administrador de tareas).</summary>
public sealed record GpuPerf(double? TemperatureC, int? FanRpm, int? PowerRaw, double? MemoryClockMHz);

public sealed record GpuPerfCaps(int? MaxFanRpm, double? TemperatureMaxC, double? TemperatureWarningC);

/// <summary>
/// Consultas D3DKMT de solo lectura (D3DKMTEnumAdapters2 / D3DKMTQueryAdapterInfo / D3DKMTCloseAdapter).
/// Estructuras con distribución manual comprobada: ADAPTERINFO = 20 bytes (handle 0, LUID 4..11);
/// ADAPTERPERFDATA = 64 bytes (MemoryFrequency 8, FanRPM 48, Power 52, Temperature 56 en décimas de °C);
/// NODEPERFDATA: Frequency en 8; QUERY_DEVICE_IDS: Vendor 4, Device 8, SubVendor 12, SubSystem 16, Revision 20.
/// </summary>
public sealed class D3dkmtAdapter : IDisposable
{
    private const int KMTQAITYPE_UMD_DRIVER_VERSION = 18;
    private const int KMTQAITYPE_PHYSICALADAPTERDEVICEIDS = 31;
    private const int KMTQAITYPE_NODEPERFDATA = 61;
    private const int KMTQAITYPE_ADAPTERPERFDATA = 62;
    private const int KMTQAITYPE_ADAPTERPERFDATA_CAPS = 63;
    private const int KMTQAITYPE_WDDM_2_7_CAPS = 70;

    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(IntPtr p);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(IntPtr p);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(IntPtr p);

    public uint Handle { get; }
    public uint LuidLow { get; }
    public int LuidHigh { get; }
    public GpuDeviceIds? Ids { get; }
    private bool _disposed;

    /// <summary>Nombre de LUID tal como aparece en los contadores "GPU Engine" (luid_0x00000000_0x0000D2C4).</summary>
    public string LuidCounterName => $"luid_0x{LuidHigh:X8}_0x{LuidLow:X8}";

    private D3dkmtAdapter(uint handle, uint luidLow, int luidHigh)
    {
        Handle = handle; LuidLow = luidLow; LuidHigh = luidHigh;
        Ids = QueryDeviceIds();
    }

    /// <summary>Abre el adaptador físico preferido: AMD si existe; si no, el primero que no sea el render básico de Microsoft.</summary>
    public static D3dkmtAdapter? OpenPreferred()
    {
        var all = EnumerateAll();
        var pick = all.FirstOrDefault(a => a.Ids?.VendorId == 0x1002)
                   ?? all.FirstOrDefault(a => a.Ids is { VendorId: not 0x1414 })
                   ?? all.FirstOrDefault();
        foreach (var a in all.Where(a => !ReferenceEquals(a, pick))) a.Dispose();
        return pick;
    }

    private static List<D3dkmtAdapter> EnumerateAll()
    {
        var list = new List<D3dkmtAdapter>();
        IntPtr e = Marshal.AllocHGlobal(16), arr = IntPtr.Zero;
        try
        {
            Zero(e, 16);
            if (D3DKMTEnumAdapters2(e) != 0) return list;
            int n = Marshal.ReadInt32(e, 0);
            if (n <= 0 || n > 64) return list;
            arr = Marshal.AllocHGlobal(20 * n);
            Zero(arr, 20 * n);
            Marshal.WriteInt32(e, 0, n);
            Marshal.WriteIntPtr(e, 8, arr);
            if (D3DKMTEnumAdapters2(e) != 0) return list;
            n = Math.Min(n, Marshal.ReadInt32(e, 0));
            for (int i = 0; i < n; i++)
            {
                uint h = (uint)Marshal.ReadInt32(arr, i * 20);
                uint lo = (uint)Marshal.ReadInt32(arr, i * 20 + 4);
                int hi = Marshal.ReadInt32(arr, i * 20 + 8);
                if (h != 0) list.Add(new D3dkmtAdapter(h, lo, hi));
            }
            return list;
        }
        finally
        {
            if (arr != IntPtr.Zero) Marshal.FreeHGlobal(arr);
            Marshal.FreeHGlobal(e);
        }
    }

    private bool Query(int type, IntPtr buffer, int size)
    {
        if (_disposed) return false;
        IntPtr q = Marshal.AllocHGlobal(24);
        try
        {
            Zero(q, 24);
            Marshal.WriteInt32(q, 0, (int)Handle);
            Marshal.WriteInt32(q, 4, type);
            Marshal.WriteIntPtr(q, 8, buffer);
            Marshal.WriteInt32(q, 16, size);
            return D3DKMTQueryAdapterInfo(q) == 0;
        }
        finally { Marshal.FreeHGlobal(q); }
    }

    private T? WithBuffer<T>(int type, int size, Func<IntPtr, T?> read, Action<IntPtr>? init = null)
    {
        IntPtr b = Marshal.AllocHGlobal(size);
        try
        {
            Zero(b, size);
            init?.Invoke(b);
            return Query(type, b, size) ? read(b) : default;
        }
        finally { Marshal.FreeHGlobal(b); }
    }

    private GpuDeviceIds? QueryDeviceIds() => WithBuffer(KMTQAITYPE_PHYSICALADAPTERDEVICEIDS, 28, b =>
        new GpuDeviceIds(Marshal.ReadInt32(b, 4), Marshal.ReadInt32(b, 8), Marshal.ReadInt32(b, 12), Marshal.ReadInt32(b, 16), Marshal.ReadInt32(b, 20)));

    public GpuPerf? QueryPerf() => WithBuffer(KMTQAITYPE_ADAPTERPERFDATA, 64, b =>
    {
        long memHz = Marshal.ReadInt64(b, 8);
        int fan = Marshal.ReadInt32(b, 48), power = Marshal.ReadInt32(b, 52), temp = Marshal.ReadInt32(b, 56);
        // Un valor por debajo de 50 MHz no es una frecuencia real (unidad no documentada en este controlador): se trata como "no disponible".
        return new GpuPerf(temp > 0 ? temp / 10.0 : null, fan >= 0 ? fan : null, power > 0 ? power : null, memHz > 50_000_000 ? memHz / 1e6 : null);
    });

    public GpuPerfCaps? QueryPerfCaps() => WithBuffer(KMTQAITYPE_ADAPTERPERFDATA_CAPS, 40, b =>
    {
        int maxFan = Marshal.ReadInt32(b, 24), tMax = Marshal.ReadInt32(b, 28), tWarn = Marshal.ReadInt32(b, 32);
        return new GpuPerfCaps(maxFan > 0 ? maxFan : null, tMax > 0 ? tMax / 10.0 : null, tWarn > 0 ? tWarn / 10.0 : null);
    });

    /// <summary>Frecuencia del nodo (motor) indicado en MHz; el nodo 0 suele ser el 3D.</summary>
    public double? QueryNodeClockMHz(int node = 0) => WithBuffer(KMTQAITYPE_NODEPERFDATA, 56, b =>
    {
        long hz = Marshal.ReadInt64(b, 8);
        return hz > 50_000_000 ? hz / 1e6 : (double?)null;
    }, b => Marshal.WriteInt32(b, 0, node));

    /// <summary>Versión del controlador en modo usuario (p. ej. 31.0.21925.1001).</summary>
    public string? QueryUmdVersion() => WithBuffer(KMTQAITYPE_UMD_DRIVER_VERSION, 8, b =>
    {
        long v = Marshal.ReadInt64(b, 0);
        if (v <= 0) return null;
        return $"{(v >> 48) & 0xFFFF}.{(v >> 32) & 0xFFFF}.{(v >> 16) & 0xFFFF}.{v & 0xFFFF}";
    });

    /// <summary>Capacidades WDDM 2.7: bit 0 = programación de GPU por hardware (HAGS) admitida; bit 1 = activada.</summary>
    public (bool Supported, bool Enabled)? QueryHagsCaps() => WithBuffer<(bool, bool)?>(KMTQAITYPE_WDDM_2_7_CAPS, 4, b =>
    {
        int v = Marshal.ReadInt32(b, 0);
        return ((v & 1) != 0, (v & 2) != 0);
    });

    private static void Zero(IntPtr p, int n) { for (int i = 0; i < n; i++) Marshal.WriteByte(p, i, 0); }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IntPtr c = Marshal.AllocHGlobal(4);
        try { Marshal.WriteInt32(c, 0, (int)Handle); D3DKMTCloseAdapter(c); }
        catch { /* el cierre nunca debe tumbar la aplicación */ }
        finally { Marshal.FreeHGlobal(c); }
    }
}
