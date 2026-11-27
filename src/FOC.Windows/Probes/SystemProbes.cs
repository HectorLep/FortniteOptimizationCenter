using System.Runtime.InteropServices;
using FOC.Core.Parsing;
using FOC.Windows.Native;
using Microsoft.Win32;
using static Microsoft.Win32.RegistryHive;

namespace FOC.Windows.Probes;

public sealed class OsProbe : IProbe
{
    public string Name => "Sistema operativo";
    private const string CV = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        const string src = @"registro HKLM\...\Windows NT\CurrentVersion";
        var build = Reg.GetString(LocalMachine, CV, "CurrentBuildNumber");
        var ubr = Reg.GetNumber(LocalMachine, CV, "UBR");
        var display = Reg.GetString(LocalMachine, CV, "DisplayVersion");
        var edition = Reg.GetString(LocalMachine, CV, "EditionID");
        var product = Reg.GetString(LocalMachine, CV, "ProductName") ?? "Windows";
        int.TryParse(build, out var b);
        // ProductName sigue diciendo "Windows 10" en Windows 11: se corrige por número de compilación.
        var name = b >= 22000 ? product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal) : product;

        f.Set("os.name", name, src);
        if (b > 0) f.Set("os.build", b, src);
        if (ubr is { } u) f.Set("os.ubr", u, src);
        f.Set("os.displayVersion", display, src);
        f.Set("os.edition", edition, src);

        var s = ctx.Inventory.Section("Sistema operativo", "");
        s.Add("Sistema", name, src);
        s.Add("Versión", display, src);
        s.Add("Compilación", ubr is { } x ? $"{build}.{x}" : build, src);
        s.Add("Arquitectura", RuntimeInformation.OSArchitecture.ToString(), ".NET");
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        s.Add("Tiempo encendido", $"{(int)up.TotalDays} d {up.Hours} h {up.Minutes} min", "GetTickCount64");
    }
}

/// <summary>SMBIOS (BIOS, placa base, procesador y módulos de memoria) sin administrador.</summary>
public sealed class FirmwareProbe : IProbe
{
    public string Name => "Firmware (SMBIOS)";
    private const uint RSMB = 0x52534D42;

    public void Collect(ProbeContext ctx)
    {
        const string src = "SMBIOS (GetSystemFirmwareTable)";
        uint size = NativeMethods.GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0 || size > 1 << 20) { ctx.Issue(Name, "No se pudo leer la tabla SMBIOS"); return; }
        var buf = new byte[size];
        if (NativeMethods.GetSystemFirmwareTable(RSMB, 0, buf, size) == 0) { ctx.Issue(Name, "No se pudo leer la tabla SMBIOS"); return; }
        var info = SmbiosParser.Parse(buf);
        if (info is null) { ctx.Issue(Name, "Tabla SMBIOS no válida"); return; }

        var f = ctx.Facts;
        f.Set("board.manufacturer", info.BoardManufacturer, src);
        f.Set("board.product", info.BoardProduct, src);
        f.Set("bios.version", info.BiosVersion, src);
        f.Set("bios.date", info.BiosDate, src);
        if (info.CpuCores is { } c) f.Set("cpu.cores", c, src);

        var bs = ctx.Inventory.Section("Placa base y BIOS", "");
        bs.Add("Placa base", $"{info.BoardManufacturer} {info.BoardProduct}".Trim(), src);
        bs.Add("Revisión", info.BoardVersion, src);
        bs.Add("Sistema", $"{info.SystemManufacturer} {info.SystemProduct}".Trim(), src);
        bs.Add("BIOS", $"{info.BiosVendor} {info.BiosVersion} ({info.BiosDate})", src);
        bs.Add("SMBIOS", info.Version, src);

        var mods = info.Memory;
        if (mods.Count > 0)
        {
            f.Set("mem.modules", mods.Count, src);
            f.Set("mem.type", mods[0].Type, src);
            if (mods.Where(m => m.SpeedMTs.HasValue).Select(m => m.SpeedMTs!.Value).DefaultIfEmpty().Min() is var sp and > 0) f.Set("mem.speedMTs", sp, src);
            if (mods.Where(m => m.ConfiguredSpeedMTs.HasValue).Select(m => m.ConfiguredSpeedMTs!.Value).DefaultIfEmpty().Min() is var cs and > 0) f.Set("mem.configuredMTs", cs, src);
            // Doble canal: dos o más módulos cuyos localizadores indican canales distintos (A/B).
            var channels = mods.Select(m => ChannelOf(m.Locator + " " + m.Bank)).Where(ch => ch is not null).Distinct().Count();
            if (mods.Count >= 2 && channels >= 2) f.Set("mem.dualChannel", true, src + ": localizadores de canal");
            else if (mods.Count == 1) f.Set("mem.dualChannel", false, src + ": un solo módulo");

            var ms = ctx.Inventory.Section("Memoria", "");
            foreach (var m in mods)
                ms.Add(m.Locator, $"{m.SizeMB / 1024.0:0.#} GB {m.Type}"
                    + (m.SpeedMTs is { } s1 ? $" · {s1} MT/s" : "")
                    + (m.ConfiguredSpeedMTs is { } s2 ? $" (configurada {s2} MT/s)" : "")
                    + (m.Manufacturer is { } mf ? $" · {mf}" : "")
                    + (m.PartNumber is { } pn ? $" {pn}" : ""), src);
        }
    }

    private static string? ChannelOf(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s.ToUpperInvariant(), @"CHANNEL[\s_\-]?([A-D])\b|CHANNEL[\s_\-]?([A-D])[\s_\-]|DIMM[\s_\-]?([A-D])\d");
        return m.Success ? (m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value) : null;
    }
}

public sealed class CpuProbe : IProbe
{
    public string Name => "Procesador";
    public void Collect(ProbeContext ctx)
    {
        const string key = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", src = @"registro HKLM\HARDWARE\...\CentralProcessor\0";
        var f = ctx.Facts;
        var name = Reg.GetString(LocalMachine, key, "ProcessorNameString")?.Trim();
        var vendor = Reg.GetString(LocalMachine, key, "VendorIdentifier");
        var mhz = Reg.GetNumber(LocalMachine, key, "~MHz");
        f.Set("cpu.name", name, src);
        f.Set("cpu.vendor", vendor, src);
        f.Set("cpu.threads", Environment.ProcessorCount, "Environment.ProcessorCount");
        if (mhz is { } m) f.Set("cpu.baseMHz", m, src);
        var cores = f.GetNumber("cpu.cores");

        var s = ctx.Inventory.Section("Procesador", "");
        s.Add("Modelo", name, src);
        s.Add("Núcleos / hilos", $"{(cores is { } c ? c.ToString(Fmt.Es) : "?")} / {Environment.ProcessorCount}", "SMBIOS / Windows");
        if (cores is { } cc && (int)cc == Environment.ProcessorCount) s.Add("SMT / Hyper-Threading", "No (un hilo por núcleo)", "calculado");
        s.Add("Frecuencia nominal (registro)", mhz is { } x ? $"{x} MHz" : null, src);
    }
}

public sealed class MemoryProbe : IProbe
{
    public string Name => "Memoria";
    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var ms = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (NativeMethods.GlobalMemoryStatusEx(ref ms))
        {
            const string src = "GlobalMemoryStatusEx";
            f.Set("mem.totalGB", Math.Round(ms.ullTotalPhys / 1073741824.0, 1), src);
            f.Set("mem.commitLimitGB", Math.Round(ms.ullTotalPageFile / 1073741824.0, 1), src);
            f.Set("mem.commitPct", Math.Round(100.0 * (ms.ullTotalPageFile - ms.ullAvailPageFile) / ms.ullTotalPageFile, 1), src);
        }
        if (NativeMethods.GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<NativeMethods.PERFORMANCE_INFORMATION>()))
        {
            double page = pi.PageSize;
            f.Set("mem.commitPeakGB", Math.Round(pi.CommitPeak * page / 1073741824.0, 1), "GetPerformanceInfo (pico desde el arranque)");
            f.Set("mem.commitGB", Math.Round(pi.CommitTotal * page / 1073741824.0, 1), "GetPerformanceInfo");
        }

        const string mm = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", rsrc = @"registro ...\Memory Management\PagingFiles";
        if (Reg.Get(LocalMachine, mm, "PagingFiles") is string[] files)
        {
            var entries = files.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            f.Set("win.pagefile.config", string.Join(" | ", entries), rsrc);
            bool managed = entries.Length > 0 && entries.All(e => e.StartsWith("?:", StringComparison.Ordinal) || e.TrimEnd().EndsWith(" 0 0", StringComparison.Ordinal));
            f.Set("win.pagefile.systemManaged", managed, rsrc);
            f.Set("win.pagefile.onC", entries.Any(e => e.StartsWith("?:", StringComparison.Ordinal) || e.StartsWith("C:", StringComparison.OrdinalIgnoreCase)), rsrc);
            f.Set("win.pagefile.count", entries.Length, rsrc);
        }
        else ctx.Facts.MarkUnavailable("win.pagefile.systemManaged", "no se pudo leer PagingFiles");

        var s = ctx.Inventory.Section("Memoria", "");
        if (f.GetNumber("mem.totalGB") is { } t) s.Items.Insert(0, new("Total", $"{t:0.#} GB" + (f.GetBool("mem.dualChannel") == true ? " · doble canal" : ""), "GlobalMemoryStatusEx"));
        s.Add("Límite de memoria comprometida", f.GetNumber("mem.commitLimitGB") is { } cl ? $"{cl:0.#} GB" : null, "RAM + archivo de paginación");
        s.Add("Pico de memoria comprometida", f.GetNumber("mem.commitPeakGB") is { } cp ? $"{cp:0.#} GB (desde el arranque)" : null, "GetPerformanceInfo");
        s.Add("Archivo de paginación", f.Get("win.pagefile.config") is { } pc ? (f.GetBool("win.pagefile.systemManaged") == true ? "Gestionado por el sistema · " : "Tamaño manual · ") + pc : null, rsrc);
    }
}
