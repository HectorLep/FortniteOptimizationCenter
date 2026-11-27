namespace FOC.Core.Hardware;

/// <summary>Arquitectura de GPU AMD. El nivel numérico permite condiciones "≥ RDNA 1" en el catálogo.</summary>
public sealed record GpuArch(string Name, int Level, string Family);

/// <summary>
/// Identificación de GPU por identificadores PCI. Solo se incluyen familias que se pueden afirmar con
/// seguridad; un identificador desconocido devuelve null (la compatibilidad queda "Sin verificar").
/// Niveles: 4 = GCN 4 (Polaris), 5 = GCN 5 (Vega), 10 = RDNA 1, 20 = RDNA 2, 30 = RDNA 3, 40 = RDNA 4.
/// </summary>
public static class GpuDatabase
{
    public const int AmdVendor = 0x1002;

    private static readonly Dictionary<int, string> ExactNames = new()
    {
        [0x6FDF] = "Radeon RX 580 2048SP (Polaris 20 XL)",
        [0x67DF] = "Radeon RX 470/480/570/580 (Polaris 10/20)",
        [0x67EF] = "Radeon RX 460/560 (Polaris 11/21)",
        [0x67FF] = "Radeon RX 550/560 (Polaris 11/21)",
        [0x699F] = "Radeon RX 540/550 (Polaris 12)",
        [0x687F] = "Radeon RX Vega 56/64 (Vega 10)",
        [0x731F] = "Radeon RX 5600/5700 (Navi 10)",
        [0x7340] = "Radeon RX 5500 (Navi 14)",
    };

    public static GpuArch? Classify(int vendorId, int deviceId)
    {
        if (vendorId != AmdVendor) return null;
        return deviceId switch
        {
            0x6FDF or (>= 0x67C0 and <= 0x67FF) or 0x699F or 0x6980 or 0x6981 or 0x6985 or 0x6986 or 0x6987 or 0x6995 or 0x6997
                => new GpuArch("Polaris", 4, "GCN 4"),
            0x687F or 0x6860 or 0x6861 or 0x6862 or 0x6863 or 0x6864 or 0x6867 or 0x6868 or 0x686C or 0x69AF or 0x66AF
                => new GpuArch("Vega", 5, "GCN 5"),
            0x7310 or 0x7312 or 0x7318 or 0x7319 or 0x731A or 0x731B or 0x731F or 0x7340 or 0x7341 or 0x7347 or 0x734F
                => new GpuArch("RDNA 1", 10, "RDNA 1"),
            (>= 0x73A0 and <= 0x73FF) or (>= 0x7420 and <= 0x743F)
                => new GpuArch("RDNA 2", 20, "RDNA 2"),
            0x744C or 0x7448 or 0x745E or 0x747E or 0x7480 or 0x7483 or 0x7489
                => new GpuArch("RDNA 3", 30, "RDNA 3"),
            0x7550 or 0x7551 or 0x7590
                => new GpuArch("RDNA 4", 40, "RDNA 4"),
            _ => null
        };
    }

    public const int NvidiaVendor = 0x10DE;

    private static readonly Dictionary<int, string> NvidiaNames = new()
    {
        [0x2503] = "GeForce RTX 3060 (GA106, Ampere)",
        [0x2504] = "GeForce RTX 3060 12 GB (GA106, Ampere)",
        [0x2544] = "GeForce RTX 3060 (GA106, Ampere)",
        [0x2487] = "GeForce RTX 3060 8 GB (GA104, Ampere)",
        [0x2489] = "GeForce RTX 3060 Ti (GA104, Ampere)",
        [0x2484] = "GeForce RTX 3070 (GA104, Ampere)",
    };

    /// <summary>Generación NVIDIA por rango de identificador PCI: 20 Turing, 30 Ampere, 40 Ada, 50 Blackwell.</summary>
    public static GpuArch? ClassifyNvidia(int vendorId, int deviceId)
    {
        if (vendorId != NvidiaVendor) return null;
        return deviceId switch
        {
            (>= 0x1E00 and <= 0x1FFF) or (>= 0x2180 and <= 0x21FF) => new GpuArch("Turing", 20, "RTX 20 / GTX 16"),
            >= 0x2200 and <= 0x25FF => new GpuArch("Ampere", 30, "RTX 30"),
            >= 0x2680 and <= 0x28FF => new GpuArch("Ada Lovelace", 40, "RTX 40"),
            >= 0x2B00 and <= 0x2FFF => new GpuArch("Blackwell", 50, "RTX 50"),
            _ => null
        };
    }

    /// <summary>Versión comercial de NVIDIA a partir de la del controlador de Windows: 32.0.16.2124 → 621.24.</summary>
    public static string? NvidiaMarketingVersion(string? driverVersion)
    {
        var p = driverVersion?.Split('.');
        if (p is not { Length: 4 } || !int.TryParse(p[2], out var a) || !int.TryParse(p[3], out var b)) return null;
        int n = (a % 10) * 10000 + b;
        return $"{n / 100}.{n % 100:00}";
    }

    public static string? KnownName(int vendorId, int deviceId) =>
        vendorId == AmdVendor && ExactNames.TryGetValue(deviceId, out var n) ? n
        : vendorId == NvidiaVendor && NvidiaNames.TryGetValue(deviceId, out var nv) ? nv : null;

    public static string VendorName(int vendorId) => vendorId switch
    {
        0x1002 => "AMD", 0x10DE => "NVIDIA", 0x8086 => "Intel", 0x1414 => "Microsoft (render básico)", _ => $"0x{vendorId:X4}"
    };
}
