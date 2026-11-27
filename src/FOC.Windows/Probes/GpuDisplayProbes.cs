using System.Runtime.InteropServices;
using FOC.Core.Hardware;
using FOC.Core.Parsing;
using FOC.Windows.Native;
using Microsoft.Win32;
using static Microsoft.Win32.RegistryHive;

namespace FOC.Windows.Probes;

public sealed class GpuProbe : IProbe
{
    public string Name => "Tarjeta gráfica";
    internal const string DisplayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Tarjeta gráfica", "");
        const string kmt = "D3DKMT (misma fuente que el Administrador de tareas)";

        int vendor = 0, device = 0;
        using (var a = D3dkmtAdapter.OpenPreferred())
        {
            if (a?.Ids is { } ids)
            {
                vendor = ids.VendorId; device = ids.DeviceId;
                f.Set("gpu.vendorId", ids.VendorId.ToString("X4"), kmt);
                f.Set("gpu.deviceId", ids.DeviceId.ToString("X4"), kmt);
                f.Set("gpu.revision", ids.RevisionId.ToString("X2"), kmt);
                f.Set("gpu.subsys", $"{ids.SubSystemId:X4}{ids.SubVendorId:X4}", kmt);
                s.Add("Identificadores PCI", $"VEN_{ids.VendorId:X4} DEV_{ids.DeviceId:X4} SUBSYS_{ids.SubSystemId:X4}{ids.SubVendorId:X4} REV_{ids.RevisionId:X2}", kmt);
            }
            else ctx.Issue(Name, "D3DKMT no devolvió los identificadores del adaptador");

            if (a?.QueryUmdVersion() is { } umd) f.Set("gpu.driver.umdVersion", umd, kmt);
            if (a?.QueryHagsCaps() is { } hags)
            {
                f.Set("gpu.hags.supported", hags.Supported, kmt + " (capacidades WDDM 2.7)");
                f.Set("gpu.hags.enabled", hags.Enabled, kmt + " (capacidades WDDM 2.7)");
            }
            else f.MarkUnavailable("gpu.hags.supported", "el controlador no informa de las capacidades WDDM 2.7");
            if (a?.QueryPerfCaps() is { } caps)
            {
                if (caps.TemperatureWarningC is { } tw) f.Set("gpu.tempWarnC", tw, kmt);
                if (caps.TemperatureMaxC is { } tm) f.Set("gpu.tempMaxC", tm, kmt);
                if (caps.MaxFanRpm is { } mf) f.Set("gpu.fanMaxRpm", mf, kmt);
            }
            if (a?.QueryPerf() is { } perf)
            {
                if (perf.TemperatureC is { } t) f.Set("gpu.tempNowC", t, kmt);
                f.Set("gpu.fanReports", perf.FanRpm is > 0, kmt + ": RPM del ventilador " + (perf.FanRpm?.ToString(Fmt.Es) ?? "sin dato"));
            }
        }

        // Clave del controlador en el registro (solo lectura).
        string? key = null;
        foreach (var sub in Reg.SubKeys(LocalMachine, DisplayClass).Where(k => k.Length == 4 && k.All(char.IsDigit)))
        {
            var id = Reg.GetString(LocalMachine, $@"{DisplayClass}\{sub}", "MatchingDeviceId") ?? "";
            if (vendor != 0 && id.Contains($"ven_{vendor:x4}&dev_{device:x4}", StringComparison.OrdinalIgnoreCase)) { key = $@"{DisplayClass}\{sub}"; break; }
            if (vendor == 0 && id.Contains("ven_1002", StringComparison.OrdinalIgnoreCase)) { key = $@"{DisplayClass}\{sub}"; break; }
        }
        const string rsrc = @"registro HKLM\...\Class\{4d36e968...}";
        if (key is not null)
        {
            var desc = Reg.GetString(LocalMachine, key, "DriverDesc");
            var ver = Reg.GetString(LocalMachine, key, "DriverVersion");
            var date = Reg.GetString(LocalMachine, key, "DriverDate");
            var provider = Reg.GetString(LocalMachine, key, "ProviderName");
            var radeon = Reg.GetString(LocalMachine, key, "RadeonSoftwareVersion");
            var inf = Reg.GetString(LocalMachine, key, "InfPath");
            long? vram = Reg.Get(LocalMachine, key, "HardwareInformation.qwMemorySize") switch
            {
                long l => l, byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0), byte[] b4 when b4.Length >= 4 => BitConverter.ToUInt32(b4, 0), int i => (uint)i, _ => null
            };
            f.Set("gpu.name", desc, rsrc);
            f.Set("gpu.driver.version", ver, rsrc);
            f.Set("gpu.driver.date", date, rsrc);
            f.Set("gpu.driver.provider", provider, rsrc);
            f.Set("gpu.radeonSoftware", radeon, rsrc);
            if (vram is > 0) f.Set("gpu.vramMB", vram.Value / 1048576, rsrc);

            s.Items.Insert(0, new("Modelo", desc ?? "?", rsrc));
            s.Add("Controlador", $"{ver} ({date})" + (radeon is not null ? $" · Adrenalin {radeon}" : ""), rsrc);
            s.Add("Paquete INF", inf, rsrc);
            if (vram is > 0) s.Add("VRAM", $"{vram.Value / 1073741824.0:0.#} GB", rsrc);
        }
        else
        {
            ctx.Issue(Name, "No se encontró la clave del controlador de pantalla en el registro");
            f.MarkUnavailable("gpu.driver.version", "clave del controlador no legible");
        }

        if (GpuDatabase.Classify(vendor, device) is { } arch)
        {
            f.Set("gpu.arch", arch.Name, "tabla de identificadores PCI");
            f.Set("gpu.archLevel", arch.Level, "tabla de identificadores PCI");
            s.Add("Arquitectura", $"{arch.Name} ({arch.Family})", "tabla de identificadores PCI");
        }
        else if (vendor != 0) f.MarkUnavailable("gpu.archLevel", "identificador de GPU no incluido en la tabla");
        if (GpuDatabase.KnownName(vendor, device) is { } known) { f.Set("gpu.model", known, "tabla de identificadores PCI"); s.Add("Identificación exacta", known, "tabla de identificadores PCI"); }
        f.Set("gpu.isAmd", vendor == GpuDatabase.AmdVendor, kmt);
        f.Set("gpu.isNvidia", vendor == GpuDatabase.NvidiaVendor, kmt);
        if (GpuDatabase.ClassifyNvidia(vendor, device) is { } nv)
        {
            f.Set("gpu.arch", nv.Name, "tabla de identificadores PCI");
            f.Set("gpu.nv.gen", nv.Level, "tabla de identificadores PCI");
            s.Add("Arquitectura", $"{nv.Name} ({nv.Family})", "tabla de identificadores PCI");
        }
        if (vendor == GpuDatabase.NvidiaVendor && GpuDatabase.NvidiaMarketingVersion(f.Get("gpu.driver.version")) is { } nvv)
        {
            f.Set("gpu.nv.driver", nvv, "derivado de la versión del controlador de Windows");
            s.Add("Controlador NVIDIA", nvv, "derivado de la versión del controlador");
        }
        if (vendor == GpuDatabase.NvidiaVendor) NvmlProbe.Collect(f, s);

        var hw = Reg.GetNumber(LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
        if (hw is { } h) f.Set("win.hags.registry", h, @"registro ...\GraphicsDrivers\HwSchMode (2 = activado, 1 = desactivado)");
        s.Add("Programación de GPU por hardware (HAGS)",
            f.GetBool("gpu.hags.supported") == false ? "No admitida por el controlador" : f.GetBool("gpu.hags.enabled") == true ? "Activada" : f.GetBool("gpu.hags.supported") == true ? "Admitida, desactivada" : null, kmt);
        if (f.GetNumber("gpu.tempWarnC") is { } w) s.Add("Temperatura de aviso del controlador", $"{w:0} °C", kmt);
        if (f.GetBool("gpu.fanReports") == false && vendor == GpuDatabase.AmdVendor) s.Add("Sensor del ventilador", "El controlador no informa de RPM (0); usted confirmó que los ventiladores giran", kmt);

        // AMD: ReLive / grabación (HKCU\Software\AMD\DVR, leído en la auditoría).
        if (Reg.GetNumber(CurrentUser, @"Software\AMD\DVR", "DvrEnabled") is { } dvr)
            f.Set("amd.relive.enabled", dvr != 0, @"registro HKCU\Software\AMD\DVR\DvrEnabled");
        var cnext = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"AMD\CNext\CNext\RadeonSoftware.exe");
        f.Set("amd.adrenalin.installed", File.Exists(cnext), "existencia de RadeonSoftware.exe");
    }
}

public sealed class DisplayProbe : IProbe
{
    public string Name => "Pantalla";

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Pantalla", "");
        const string src = "EnumDisplaySettings";

        var adapter = new NativeMethods.DISPLAY_DEVICEW { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICEW>() };
        string? primary = null;
        for (uint i = 0; NativeMethods.EnumDisplayDevicesW(null, i, ref adapter, 0); i++)
        {
            if ((adapter.StateFlags & NativeMethods.DISPLAY_DEVICE_PRIMARY) != 0) { primary = adapter.DeviceName; break; }
            adapter.cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICEW>();
        }

        var dm = NewMode();
        if (NativeMethods.EnumDisplaySettingsW(primary, NativeMethods.ENUM_CURRENT_SETTINGS, ref dm))
        {
            f.Set("display.width", dm.dmPelsWidth, src);
            f.Set("display.height", dm.dmPelsHeight, src);
            f.Set("display.refreshHz", dm.dmDisplayFrequency, src);
            f.Set("display.bpp", dm.dmBitsPerPel, src);
            uint max = 0;
            var m = NewMode();
            for (int i = 0; NativeMethods.EnumDisplaySettingsW(primary, i, ref m) && i < 2000; i++)
            {
                if (m.dmPelsWidth == dm.dmPelsWidth && m.dmPelsHeight == dm.dmPelsHeight) max = Math.Max(max, m.dmDisplayFrequency);
                m = NewMode();
            }
            if (max > 0) f.Set("display.maxRefreshHz", max, src + " (modos de la resolución actual)");
            s.Add("Modo actual", $"{dm.dmPelsWidth} × {dm.dmPelsHeight} a {dm.dmDisplayFrequency} Hz, {dm.dmBitsPerPel} bits", src);
            if (max > 0) s.Add("Frecuencia máxima a esta resolución", $"{max} Hz", src);
        }
        else ctx.Issue(Name, "No se pudo leer el modo de pantalla");

        // Monitor activo → su EDID en HKLM\SYSTEM\CurrentControlSet\Enum\DISPLAY\<id>\<instancia>\Device Parameters.
        if (primary is null) return;
        var mon = new NativeMethods.DISPLAY_DEVICEW { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICEW>() };
        if (!NativeMethods.EnumDisplayDevicesW(primary, 0, ref mon, NativeMethods.EDD_GET_DEVICE_INTERFACE_NAME)) return;
        var parts = (mon.DeviceID ?? "").Split('#');
        if (parts.Length < 3) return;
        var edidKey = $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters";
        var edid = EdidParser.Parse(Reg.Get(LocalMachine, edidKey, "EDID") as byte[]);
        const string esrc = "EDID del monitor (registro)";
        if (edid is null) { ctx.Issue(Name, "No se pudo leer el EDID del monitor activo", expected: true); return; }

        f.Set("display.name", edid.MonitorName ?? $"{edid.ManufacturerId}{edid.ProductCode:X4}", esrc);
        f.Set("display.hdmiVsdb", edid.HasHdmiVsdb, esrc);
        f.Set("display.vrr.amdVsdb", edid.HasAmdVsdb, esrc);
        if (edid.RangeMinVHz is { } rmin) f.Set("display.edid.rangeMin", rmin, esrc);
        if (edid.RangeMaxVHz is { } rmax) f.Set("display.edid.rangeMax", rmax, esrc);
        if (edid.FreeSyncMinHz is { } fmin) f.Set("display.freesync.min", fmin, esrc + ": bloque AMD");
        if (edid.FreeSyncMaxHz is { } fmax) f.Set("display.freesync.max", fmax, esrc + ": bloque AMD");
        f.Set("display.freesync.supported", edid.FreeSyncMinHz is not null, esrc + ": bloque AMD (OUI 00-00-1A)");

        s.Items.Insert(0, new("Monitor", $"{edid.MonitorName ?? "?"} ({edid.ManufacturerId}{edid.ProductCode:X4}, {edid.ManufactureYear})", esrc));
        s.Add("Rango de refresco declarado", edid.RangeMinVHz is { } a && edid.RangeMaxVHz is { } b ? $"{a}-{b} Hz" : null, esrc);
        s.Add("FreeSync (bloque AMD del EDID)", edid.FreeSyncMinHz is { } x && edid.FreeSyncMaxHz is { } y ? $"Admitido: {x}-{y} Hz" : "No declarado", esrc);
        s.Add("Interfaz", edid.HasHdmiVsdb ? "HDMI (bloque HDMI en el EDID)" : null, esrc);
        s.Add("Estado de FreeSync en Adrenalin", "No legible de forma fiable: compruébelo en Adrenalin → Pantalla", "—");
    }

    private static NativeMethods.DEVMODEW NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<NativeMethods.DEVMODEW>(), dmDeviceName = "", dmFormName = "" };
}
