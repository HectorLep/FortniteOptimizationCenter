using FOC.Windows.Native;
using static Microsoft.Win32.RegistryHive;

namespace FOC.Windows.Probes;

public sealed class StorageProbe : IProbe
{
    public string Name => "Almacenamiento";

    public void Collect(ProbeContext ctx)
    {
        var f = ctx.Facts;
        var s = ctx.Inventory.Section("Almacenamiento", "");

        // Unidad → número de disco físico y datos del disco (WMI de almacenamiento, sin administrador).
        var letterToDisk = new Dictionary<char, int>();
        var disks = new Dictionary<int, (string Name, string Media, string Bus, string Health)>();
        try
        {
            foreach (var p in Wmi.Query(@"root\Microsoft\Windows\Storage", "SELECT DriveLetter, DiskNumber FROM MSFT_Partition", "DriveLetter", "DiskNumber"))
            {
                var dl = p["DriveLetter"];
                char letter = dl switch
                {
                    char ch => ch, string str when str.Length > 0 => str[0], ushort u => (char)u, short sh => (char)sh,
                    int i => (char)i, byte b => (char)b, _ => '\0'
                };
                if (letter == '\0' && dl is not (null or char or string or ushort or short or int or byte))
                    ctx.Issue(Name, $"Tipo de letra de unidad no reconocido: {dl.GetType().Name}", true);
                if (letter != '\0' && Wmi.AsLong(p["DiskNumber"]) is { } n) letterToDisk[char.ToUpperInvariant(letter)] = (int)n;
            }
            foreach (var d in Wmi.Query(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk",
                         "DeviceId", "FriendlyName", "MediaType", "BusType", "HealthStatus"))
            {
                if (!int.TryParse(Wmi.AsString(d["DeviceId"]), out var id)) continue;
                disks[id] = (Wmi.AsString(d["FriendlyName"]) ?? "?",
                    Wmi.AsLong(d["MediaType"]) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Sin especificar" },
                    Wmi.AsLong(d["BusType"]) switch { 7 => "USB", 11 => "SATA", 17 => "NVMe", 8 => "RAID", 10 => "SAS", _ => "otro" },
                    Wmi.AsLong(d["HealthStatus"]) switch { 0 => "Correcto", 1 => "Advertencia", 2 => "Incorrecto", _ => "Desconocido" });
            }
        }
        catch (Exception ex)
        {
            ctx.Issue(Name, "WMI de almacenamiento no disponible: " + ex.Message);
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            try
            {
                if (!drive.IsReady) continue;
                char L = char.ToUpperInvariant(drive.Name[0]);
                double total = drive.TotalSize, free = drive.AvailableFreeSpace;
                const string src = "DriveInfo";
                f.Set($"disk.{L}.totalGB", Math.Round(total / 1073741824.0, 1), src);
                f.Set($"disk.{L}.freeGB", Math.Round(free / 1073741824.0, 1), src);
                f.Set($"disk.{L}.freePct", Math.Round(100 * free / total, 1), src);
                string detail = "";
                if (letterToDisk.TryGetValue(L, out var num))
                {
                    f.Set($"disk.{L}.diskNumber", num, "WMI MSFT_Partition");
                    if (disks.TryGetValue(num, out var dk))
                    {
                        f.Set($"disk.{L}.media", dk.Media, "WMI MSFT_PhysicalDisk");
                        f.Set($"disk.{L}.model", dk.Name, "WMI MSFT_PhysicalDisk");
                        f.Set($"disk.{L}.health", dk.Health, "WMI MSFT_PhysicalDisk (HealthStatus)");
                        detail = $" · disco {num}: {dk.Name} ({dk.Media}, {dk.Bus}) · estado {dk.Health}";
                    }
                }
                s.Add($"{L}: {drive.VolumeLabel}".Trim(), $"{Fmt.Gb(free)} libres de {Fmt.Gb(total)} ({100 * free / total:0.#} %) · {drive.DriveFormat}{detail}", src);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ctx.Issue(Name, $"Unidad {drive.Name}: {ex.Message}", expected: true); }
        }

        // ¿La carpeta de respaldos está en un disco físico distinto del sistema? Se comprueba, no se supone.
        // Las letras se deducen (unidad del sistema y unidad de la carpeta de respaldos), no se fijan.
        char sys = char.ToUpperInvariant(Environment.SystemDirectory[0]);
        f.Set("disk.system.letter", sys.ToString(), "Environment.SystemDirectory");
        var bkRoot = Path.GetPathRoot(ctx.Paths.BackupsRoot);
        char? bk = string.IsNullOrEmpty(bkRoot) ? null : char.ToUpperInvariant(bkRoot[0]);
        if (bk is { } bkl)
        {
            f.Set("disk.backup.letter", bkl.ToString(), ctx.Paths.BackupsRoot);
            if (f.GetNumber($"disk.{bkl}.freeGB") is { } bf) f.Set("disk.backup.freeGB", bf, $"DriveInfo ({bkl}:)");
            if (f.Get($"disk.{bkl}.model") is { } bm) f.Set("disk.backup.model", bm, $"WMI ({bkl}:)");
        }
        if (bk is { } b2 && f.GetNumber($"disk.{sys}.diskNumber") is { } c && f.GetNumber($"disk.{b2}.diskNumber") is { } d2)
            f.Set("disk.backup.separatePhysical", Math.Abs(c - d2) > 0.5, $"WMI: {sys}: en el disco {c}, {b2}: en el disco {d2}");
        else f.MarkUnavailable("disk.backup.separatePhysical", "no hay carpeta de respaldos en otra unidad o no se pudo relacionar con los discos físicos");

        var trim = Reg.GetNumber(LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "DisableDeleteNotification");
        if (trim is { } t) f.Set("win.trimEnabled", t == 0, @"registro ...\FileSystem\DisableDeleteNotification (0 = TRIM activo)");
        s.Add("TRIM (NTFS)", trim switch { 0 => "Activo", null => null, _ => "Desactivado" }, "registro");
        s.Add("SMART detallado", "Requiere administrador: ver el último resultado de la auditoría en Mantenimiento", "—");
    }
}
