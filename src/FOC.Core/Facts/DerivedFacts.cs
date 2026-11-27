using System.Globalization;

namespace FOC.Core.Facts;

/// <summary>Fin de servicio de Windows 11 (ediciones Home y Pro). Datos verificados el 8-nov-2026 (auditoría §0.5).</summary>
public static class WindowsLifecycle
{
    private static readonly Dictionary<string, DateOnly> HomePro = new(StringComparer.OrdinalIgnoreCase)
    {
        ["21H2"] = new(2023, 10, 10), ["22H2"] = new(2024, 10, 8), ["23H2"] = new(2025, 11, 11),
        ["24H2"] = new(2026, 10, 13), ["25H2"] = new(2027, 10, 12),
    };

    public static DateOnly? EndOfServicing(string? displayVersion) =>
        displayVersion is not null && HomePro.TryGetValue(displayVersion, out var d) ? d : null;
}

/// <summary>
/// Hechos calculados a partir de otros (funciones puras, con pruebas). Si falta algún dato de origen,
/// el hecho derivado no se crea y las condiciones que lo usan quedan "Sin verificar".
/// </summary>
public static class DerivedFacts
{
    public const string Src = "calculado";

    public static void Apply(FactStore f, DateOnly today)
    {
        // Modo Rendimiento de Fortnite = D3D12 con nivel de funciones ES3_1 (preferencias o log del juego).
        var rhi = f.Get("fortnite.log.rhi") ?? f.Get("fortnite.rhi");
        var fl = f.Get("fortnite.log.featureLevel") ?? f.Get("fortnite.featureLevel");
        if (rhi is not null && fl is not null)
        {
            bool dx12 = rhi.Contains("12", StringComparison.Ordinal);
            bool es31 = fl.Replace("_", "", StringComparison.Ordinal).Equals("es31", StringComparison.OrdinalIgnoreCase);
            f.Set("fortnite.perfMode", dx12 && es31, $"{Src}: RHI {rhi}, nivel {fl}");
            f.Set("fortnite.api", dx12 ? (es31 ? "DX12 Rendimiento" : "DX12") : rhi, $"{Src}: RHI {rhi}, nivel {fl}");
        }

        if (f.GetNumber("fortnite.resX") is { } rx && f.GetNumber("fortnite.resY") is { } ry &&
            f.GetNumber("display.width") is { } dw && f.GetNumber("display.height") is { } dh)
            f.Set("fortnite.nativeRes", Math.Abs(rx - dw) < 1 && Math.Abs(ry - dh) < 1, $"{Src}: {rx}x{ry} frente a {dw}x{dh}");

        if (f.GetNumber("fortnite.frameRateLimit") is { } cap && f.GetNumber("display.refreshHz") is { } hz)
        {
            string mode = cap <= 0 ? "SinLimite" : cap < hz ? "PorDebajoDelRefresco" : "PorEncimaDelRefresco";
            f.Set("fortnite.capMode", mode, $"{Src}: límite {cap} FPS, pantalla {hz} Hz");
            f.Set("fortnite.capBelowRefresh", cap > 0 && cap < hz, $"{Src}: límite {cap} FPS, pantalla {hz} Hz");
            if (f.GetNumber("display.freesync.min") is { } fmin)
                f.Set("fortnite.capInFreeSyncRange", cap >= fmin && cap < hz, $"{Src}: límite {cap}, FreeSync {fmin}-{hz}");
        }

        if (f.GetNumber("display.refreshHz") is { } cur && f.GetNumber("display.maxRefreshHz") is { } max)
            f.Set("display.atMaxRefresh", cur >= max - 1, $"{Src}: {cur} Hz de {max} Hz posibles");

        if (f.GetNumber("disk.C.freeGB") is { } free)
            f.Set("disk.C.freeOk", free >= 40, $"{Src}: {free.ToString("0.0", CultureInfo.InvariantCulture)} GB libres (objetivo ≥ 40 GB)");

        if (f.Get("os.displayVersion") is { } dv && WindowsLifecycle.EndOfServicing(dv) is { } eos)
        {
            f.Set("os.endOfServicing", eos.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Ciclo de vida de Microsoft (tabla interna, 8-nov-2026)");
            f.Set("os.supported", today <= eos, $"{Src}: fin de servicio {eos:yyyy-MM-dd}");
        }

        if (f.GetNumber("mem.commitPeakGB") is { } peak && f.GetNumber("mem.totalGB") is { } ram)
            f.Set("mem.commitPeakOverRam", peak > ram, $"{Src}: pico {peak:0.0} GB frente a {ram:0.0} GB de RAM");

        if (f.GetNumber("stab.gpuHangs30d") is { } hangs)
            f.Set("stab.gpuStable", hangs == 0, $"{Src}: {hangs} bloqueos de GPU en 30 días");
    }
}
