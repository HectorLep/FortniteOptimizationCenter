using FOC.Core.Evaluation;

namespace FOC.Core.Catalog;

/// <summary>Clasificación de la v0.2 según el mecanismo de aplicación (A-F).</summary>
public enum OptimizationClass
{
    /// <summary>Automatizable con seguridad (API oficial, usuario estándar).</summary>
    A,
    /// <summary>Automatizable, pero requiere administrador.</summary>
    B,
    /// <summary>Requiere intervención manual (menú del juego, Adrenalin, BIOS, Configuración…).</summary>
    C,
    /// <summary>Experimental: necesita una prueba A/B antes de mantenerse.</summary>
    D,
    /// <summary>Incompatible con este hardware.</summary>
    E,
    /// <summary>No recomendada.</summary>
    F
}

/// <summary>Impacto esperado. "Alto" solo con evidencia alta; sin medición, "Desconocido".</summary>
public enum ImpactLevel { Alto, Medio, Bajo, Desconocido, NoAplica }

public sealed record CatalogGroup(string Key, string Name, string Glyph);

/// <summary>
/// Taxonomía de la interfaz 0.2: 12 categorías, clase A-F e impacto. Es una vista sobre el catálogo existente:
/// no cambia los manifiestos ni su evaluación.
/// </summary>
public static class Taxonomy
{
    public static readonly IReadOnlyList<CatalogGroup> Groups =
    [
        new("fps", "FPS y latencia", ""),
        new("cpu", "CPU y procesos", ""),
        new("gpu", "GPU y pantalla", ""),
        new("fortnite", "Fortnite", ""),
        new("windows", "Windows", ""),
        new("memoria", "Memoria y almacenamiento", ""),
        new("energia", "Energía", ""),
        new("red", "Red y ping", ""),
        new("registro", "Registro y servicios", ""),
        new("inicio", "Inicio y aplicaciones", ""),
        new("mantenimiento", "Mantenimiento", ""),
        new("avanzadas", "Avanzadas y experimentales", ""),
    ];

    /// <summary>Categoría principal (y secundarias) por identificador. Lo no listado cae en su módulo.</summary>
    private static readonly Dictionary<string, string[]> Map = new(StringComparer.Ordinal)
    {
        // FPS y latencia
        ["FN-FPS-01"] = ["fps", "fortnite", "gpu"], ["FN-FPS-02"] = ["fps", "fortnite"], ["FN-VSYNC-01"] = ["fps", "fortnite"],
        ["AMD-AL-01"] = ["fps", "gpu"], ["AMD-AL2-01"] = ["fps", "gpu"], ["FN-FG-01"] = ["fps", "fortnite"], ["FN-NV-01"] = ["fps", "fortnite"],
        ["AMD-CHILL-01"] = ["fps", "gpu"],
        // CPU y procesos
        ["WIN-BG-01"] = ["cpu", "fortnite"], ["WIN-BG-02"] = ["cpu", "fortnite"], ["WIN-PRIO-01"] = ["cpu"], ["WIN-DPC-01"] = ["cpu"],
        ["WIN-DPC-02"] = ["cpu"], ["WIN-TIMER-01"] = ["cpu", "registro"],
        // GPU y pantalla
        ["WIN-GPU-01"] = ["gpu"], ["WIN-DISP-01"] = ["gpu", "fortnite"], ["WIN-DISP-02"] = ["gpu"], ["AMD-DRV-01"] = ["gpu"],
        ["AMD-FS-01"] = ["gpu", "fortnite", "fps"], ["AMD-PROFILE-01"] = ["gpu", "fortnite"], ["AMD-RSR-01"] = ["gpu"], ["AMD-AFMF-01"] = ["gpu"],
        ["AMD-SAM-01"] = ["gpu"], ["AMD-TUNE-01"] = ["gpu"], ["AMD-STAB-01"] = ["gpu"], ["AMD-OC-01"] = ["gpu"], ["AMD-ULPS-01"] = ["gpu", "registro"],
        ["AMD-REC-01"] = ["gpu"], ["AMD-OVL-01"] = ["gpu", "fortnite"],
        // Fortnite (además de los FN-* por defecto)
        ["FN-OVL-01"] = ["fortnite", "cpu"], ["FN-SHADER-01"] = ["fortnite"], ["FN-SHADER-02"] = ["fortnite"], ["FN-DL-01"] = ["fortnite", "red"],
        ["FN-DL-02"] = ["fortnite", "memoria"],
        // Windows
        ["WIN-GAME-01"] = ["windows"], ["WIN-CAP-01"] = ["windows", "fortnite"], ["WIN-SYNC-01"] = ["windows"], ["WIN-OVL-01"] = ["windows"],
        ["SEC-FW-01"] = ["windows"], ["SEC-DEF-01"] = ["windows"], ["SEC-TAMPER-01"] = ["windows"], ["SEC-EXCL-01"] = ["windows"],
        ["SEC-OFF-01"] = ["windows"], ["SEC-EXCLFN-01"] = ["windows"], ["SEC-WU-01"] = ["windows"],
        // Memoria y almacenamiento
        ["WIN-STOR-01"] = ["memoria"], ["WIN-STOR-02"] = ["memoria"], ["WIN-VM-01"] = ["memoria"], ["WIN-VM-02"] = ["memoria"],
        ["WIN-VM-03"] = ["memoria"], ["WIN-VM-04"] = ["memoria"], ["WIN-RAM-01"] = ["memoria"], ["WIN-MOVE-01"] = ["memoria", "fortnite"],
        // Energía
        ["WIN-POWER-01"] = ["energia"], ["WIN-POWER-02"] = ["energia"], ["WIN-USB-01"] = ["energia", "red"],
        // Red y ping
        ["WIN-NET-01"] = ["red", "fortnite"], ["WIN-NET-02"] = ["red"], ["WIN-NET-03"] = ["red", "registro"],
        // Registro y servicios
        ["WIN-SVC-01"] = ["registro"], ["WIN-TWEAK-01"] = ["registro"], ["WIN-DEBLOAT-01"] = ["registro"],
        // Inicio y aplicaciones
        ["WIN-START-01"] = ["inicio"], ["WIN-START-02"] = ["inicio"], ["SEC-SHIELD-01"] = ["inicio"], ["SEC-JAVA-01"] = ["inicio"],
        // Mantenimiento
        ["SEC-RP-01"] = ["mantenimiento"], ["SEC-IMG-01"] = ["mantenimiento"], ["SEC-USB-01"] = ["mantenimiento"], ["SEC-BACKUP-01"] = ["mantenimiento"],
        // v0.3: NVIDIA y CPU/latencia
        ["FN-NV-01"] = ["fps", "fortnite", "gpu"], ["NV-VRR-01"] = ["gpu", "fps", "fortnite"], ["NV-PROFILE-01"] = ["gpu", "fortnite"],
        ["NV-DRV-01"] = ["gpu"], ["NV-REBAR-01"] = ["gpu", "avanzadas"], ["NV-OVL-01"] = ["gpu", "fortnite"], ["GPU-STAB-01"] = ["gpu"],
        ["GPU-OC-01"] = ["gpu"], ["NV-DLSS-01"] = ["gpu", "fortnite"], ["NV-LLM-01"] = ["fps", "gpu"],
        ["WIN-MMCSS-01"] = ["cpu", "registro"], ["WIN-PTHR-01"] = ["cpu", "energia"], ["WIN-SVCHOST-01"] = ["registro", "cpu"],
        ["WIN-HID-01"] = ["fps", "registro"], ["WIN-AI-01"] = ["windows", "registro"], ["WIN-WIDGETS-01"] = ["windows", "inicio"],
        ["WIN-FX-01"] = ["windows", "gpu"],
        // v0.4: rendimiento extremo de CPU
        ["WIN-PARK-01"] = ["cpu", "energia"], ["WIN-PCIE-01"] = ["energia", "gpu"], ["WIN-NETTHR-01"] = ["red", "registro"],
        ["WIN-SVC-02"] = ["registro", "cpu"], ["WIN-SVC-03"] = ["registro", "memoria"], ["WIN-SVC-04"] = ["registro"],
        ["SEC-VBS-01"] = ["cpu", "avanzadas"],
        // v0.5: debloat (referencia winutil), apps en segundo plano y perfil competitivo de Fortnite
        ["WIN-BGAPPS-01"] = ["inicio", "cpu"], ["WIN-CONTENT-01"] = ["inicio", "windows"], ["WIN-TELEM-02"] = ["registro", "windows"],
        ["WIN-ACT-01"] = ["registro", "windows"], ["WIN-TASKS-01"] = ["registro", "cpu"], ["WIN-DO-01"] = ["red", "windows"],
        ["WIN-SEARCH-01"] = ["windows", "red"], ["WIN-MENU-01"] = ["windows"],
        ["APP-EDGE-01"] = ["inicio", "cpu"], ["APP-CHROME-01"] = ["inicio", "cpu"], ["APP-HWACC-01"] = ["cpu", "avanzadas"], ["APP-DISCORD-01"] = ["cpu", "avanzadas"],
        ["FN-COMP-01"] = ["fortnite", "fps"],
        // Avanzadas
        ["SEC-BOOT-01"] = ["avanzadas"], ["SEC-HVCI-01"] = ["avanzadas"], ["SEC-VMP-01"] = ["avanzadas"],
    };

    /// <summary>Impacto con evidencia explícita (resto: regla general de <see cref="Impact"/>).</summary>
    private static readonly Dictionary<string, (ImpactLevel Level, string Area)> ImpactMap = new(StringComparer.Ordinal)
    {
        ["FN-RENDER-01"] = (ImpactLevel.Alto, "FPS"),
        ["GPU-STAB-01"] = (ImpactLevel.Alto, "estabilidad"),
        ["WIN-DISP-01"] = (ImpactLevel.Alto, "fluidez y latencia de visualización"),
        ["FN-NV-01"] = (ImpactLevel.Medio, "latencia del sistema"),
        ["NV-VRR-01"] = (ImpactLevel.Medio, "fluidez sin tearing"),
        ["WIN-NET-01"] = (ImpactLevel.Alto, "red (no FPS)"),
        ["WIN-START-01"] = (ImpactLevel.Medio, "tirones y CPU libre"),
        ["WIN-BG-01"] = (ImpactLevel.Medio, "tirones y memoria"),
        ["FN-OVL-01"] = (ImpactLevel.Medio, "estabilidad y tirones"),
        ["FN-SHADER-01"] = (ImpactLevel.Medio, "tirones tras actualizar"),
        ["WIN-STOR-01"] = (ImpactLevel.Medio, "recuperación y paginación"),
        ["SEC-WU-01"] = (ImpactLevel.Medio, "seguridad"),
        ["SEC-RP-01"] = (ImpactLevel.Medio, "recuperación"),
        ["SEC-IMG-01"] = (ImpactLevel.Medio, "recuperación"),
    };

    public static string PrimaryGroup(OptimizationManifest m) => GroupsOf(m)[0];

    public static IReadOnlyList<string> GroupsOf(OptimizationManifest m)
    {
        var list = Map.TryGetValue(m.Id, out var g) ? g.ToList() : [DefaultGroup(m)];
        if ((m.RequiresAbTest || m.Recommendation == Recommendation.Experimental) && !list.Contains("avanzadas")) list.Add("avanzadas");
        return list;
    }

    private static string DefaultGroup(OptimizationManifest m) => m.Category switch
    {
        ModuleKind.Fortnite => "fortnite",
        ModuleKind.Gpu => "gpu",
        ModuleKind.Mantenimiento => "mantenimiento",
        _ => "windows"
    };

    public static CatalogGroup Group(string key) => Groups_.TryGetValue(key, out var g) ? g : Groups[4];
    private static readonly Dictionary<string, CatalogGroup> Groups_ = Groups.ToDictionary(g => g.Key);

    public static OptimizationClass Classify(EvaluationResult e)
    {
        var m = e.Manifest;
        if (m.Recommendation == Recommendation.NoRecomendado) return OptimizationClass.F;
        if (e.State == OptimizationState.NoCompatible) return OptimizationClass.E;
        if (m.RequiresAbTest || m.Recommendation == Recommendation.Experimental) return OptimizationClass.D;
        if (m.Application.Mode == ApplicationMode.Automatizable) return m.RequiresAdmin ? OptimizationClass.B : OptimizationClass.A;
        return OptimizationClass.C;
    }

    public static string Describe(OptimizationClass c) => c switch
    {
        OptimizationClass.A => "A · Automatizable con seguridad",
        OptimizationClass.B => "B · Automatizable con administrador",
        OptimizationClass.C => "C · Intervención manual guiada",
        OptimizationClass.D => "D · Experimental (prueba A/B)",
        OptimizationClass.E => "E · Incompatible con este equipo",
        _ => "F · No recomendada"
    };

    /// <summary>
    /// Impacto esperado. Reglas: descartado o incompatible → No aplica; requiere A/B → Desconocido;
    /// valor explícito (con evidencia de la auditoría) si existe; si no, Bajo con evidencia ≥ media y Desconocido con evidencia baja.
    /// Nunca "Alto" sin evidencia alta.
    /// </summary>
    public static (ImpactLevel Level, string Area) Impact(EvaluationResult e)
    {
        var m = e.Manifest;
        if (m.Recommendation == Recommendation.NoRecomendado || e.State == OptimizationState.NoCompatible) return (ImpactLevel.NoAplica, "");
        if (m.RequiresAbTest) return (ImpactLevel.Desconocido, "requiere medición");
        if (ImpactMap.TryGetValue(m.Id, out var v))
            return v.Level == ImpactLevel.Alto && m.Evidence.Level != EvidenceLevel.Alta ? (ImpactLevel.Medio, v.Area) : v;
        return m.Evidence.Level is EvidenceLevel.Alta or EvidenceLevel.Media ? (ImpactLevel.Bajo, "") : (ImpactLevel.Desconocido, "");
    }

    public static string Label(ImpactLevel i) => i switch
    {
        ImpactLevel.Alto => "Impacto alto", ImpactLevel.Medio => "Impacto medio", ImpactLevel.Bajo => "Impacto bajo",
        ImpactLevel.Desconocido => "Impacto desconocido", _ => "Sin impacto aplicable"
    };

    /// <summary>¿Dónde se cambia? Distingue interfaz oficial externa de ajustes que solo se hacen dentro del juego.</summary>
    public static string Where(OptimizationManifest m)
    {
        var steps = string.Join(" ", m.Application.Steps);
        if (m.Application.Mode == ApplicationMode.NoAplica) return "No se aplica";
        if (steps.Contains("Fortnite → Configuración", StringComparison.Ordinal) || steps.StartsWith("Configuración → Vídeo", StringComparison.Ordinal) || steps.Contains("En Fortnite", StringComparison.Ordinal))
            return "Solo dentro de Fortnite";
        if (steps.Contains("Epic Games Launcher", StringComparison.Ordinal)) return "Epic Games Launcher";
        if (steps.Contains("Adrenalin", StringComparison.Ordinal)) return "AMD Adrenalin";
        if (steps.Contains("BIOS", StringComparison.Ordinal) || steps.Contains("UEFI", StringComparison.Ordinal)) return "BIOS / UEFI (nunca automatizado)";
        if (m.Application.SettingsUri is not null) return "Configuración de Windows";
        if (m.Application.Mode == ApplicationMode.Automatizable) return "API oficial de Windows";
        return "Manual";
    }
}
