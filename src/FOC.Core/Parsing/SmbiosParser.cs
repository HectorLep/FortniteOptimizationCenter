using System.Text;

namespace FOC.Core.Parsing;

public sealed record MemoryModule(string Locator, string? Bank, int SizeMB, string Type, int? SpeedMTs, int? ConfiguredSpeedMTs, string? Manufacturer, string? PartNumber);

public sealed record SmbiosInfo(
    string Version,
    string? BiosVendor, string? BiosVersion, string? BiosDate,
    string? SystemManufacturer, string? SystemProduct,
    string? BoardManufacturer, string? BoardProduct, string? BoardVersion,
    int? CpuMaxSpeedMHz, int? CpuCurrentSpeedMHz, int? CpuCores, int? CpuThreads,
    IReadOnlyList<MemoryModule> Memory);

/// <summary>
/// Analiza la tabla SMBIOS que devuelve GetSystemFirmwareTable('RSMB') (no requiere administrador).
/// No extrae números de serie, UUID ni etiquetas de inventario.
/// </summary>
public static class SmbiosParser
{
    public static SmbiosInfo? Parse(byte[]? raw)
    {
        // RawSMBIOSData: 1 byte método, 1 major, 1 minor, 1 revisión DMI, 4 bytes longitud, tabla.
        if (raw is null || raw.Length < 8) return null;
        string version = $"{raw[1]}.{raw[2]}";
        int len = BitConverter.ToInt32(raw, 4);
        int end = Math.Min(raw.Length, 8 + Math.Max(0, len));
        int p = 8;

        string? biosVendor = null, biosVersion = null, biosDate = null, sysMfg = null, sysProd = null, bMfg = null, bProd = null, bVer = null;
        int? cpuMax = null, cpuCur = null, cores = null, threads = null;
        var mem = new List<MemoryModule>();

        while (p + 4 <= end)
        {
            byte type = raw[p], fl = raw[p + 1];
            if (fl < 4 || p + fl > end) break;
            var strings = ReadStrings(raw, p + fl, end, out int next);
            string? S(int off) => off < fl ? Str(strings, raw[p + off]) : null;
            int? W(int off) => off + 1 < fl ? BitConverter.ToUInt16(raw, p + off) : null;
            int? B(int off) => off < fl ? raw[p + off] : null;

            switch (type)
            {
                case 0: biosVendor = S(4); biosVersion = S(5); biosDate = S(8); break;
                case 1: sysMfg = S(4); sysProd = S(5); break;
                case 2: bMfg ??= S(4); bProd ??= S(5); bVer ??= S(6); break;
                case 4:
                    cpuMax ??= W(0x14); cpuCur ??= W(0x16);
                    cores ??= B(0x23) is { } c && c > 0 ? c : null;
                    threads ??= B(0x25) is { } t && t > 0 ? t : null;
                    break;
                case 17:
                {
                    int? size = W(0x0C);
                    if (size is null or 0 or 0xFFFF) break;
                    int mb = size.Value == 0x7FFF && fl > 0x1F ? BitConverter.ToInt32(raw, p + 0x1C)
                           : (size.Value & 0x8000) != 0 ? (size.Value & 0x7FFF) / 1024 : size.Value;
                    int? speed = W(0x15) is { } sp and > 0 and < 0xFFFF ? sp : null;
                    int? conf = fl > 0x21 && W(0x20) is { } cs and > 0 and < 0xFFFF ? cs : null;
                    mem.Add(new MemoryModule(S(0x10) ?? "?", S(0x11), mb, MemoryType(B(0x12) ?? 0), speed, conf, Clean(S(0x17)), Clean(S(0x1A))));
                    break;
                }
                case 127: p = end; continue;
            }
            p = next;
        }

        return new SmbiosInfo(version, biosVendor, biosVersion, biosDate, sysMfg, sysProd, bMfg, bProd, bVer,
            cpuMax, cpuCur, cores, threads, mem);
    }

    private static List<string> ReadStrings(byte[] raw, int start, int end, out int next)
    {
        var list = new List<string>();
        int i = start;
        if (i + 1 < end && raw[i] == 0 && raw[i + 1] == 0) { next = i + 2; return list; }
        while (i < end)
        {
            int s = i;
            while (i < end && raw[i] != 0) i++;
            list.Add(Encoding.ASCII.GetString(raw, s, i - s).Trim());
            i++;
            if (i < end && raw[i] == 0) { i++; break; }
        }
        next = i;
        return list;
    }

    private static string? Str(List<string> strings, byte index) =>
        index == 0 || index > strings.Count ? null : strings[index - 1] is { Length: > 0 } s ? s : null;

    private static string? Clean(string? s) =>
        s is null || s.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || s.All(ch => ch == '0' || ch == ' ') ? null : s.Trim();

    private static string MemoryType(int t) => t switch
    {
        0x18 => "DDR3", 0x1A => "DDR4", 0x1B => "LPDDR", 0x1E => "LPDDR4", 0x22 => "DDR5", 0x23 => "LPDDR5", _ => $"tipo {t}"
    };
}
