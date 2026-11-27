using System.Text.Json.Serialization;

namespace FOC.Core.Catalog;

/// <summary>Módulo de la aplicación al que pertenece la optimización (la "categoría" del manifiesto).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModuleKind>))]
public enum ModuleKind { Fortnite, Windows, Gpu, Seguridad, Mantenimiento }

[JsonConverter(typeof(JsonStringEnumConverter<Recommendation>))]
public enum Recommendation { Recomendado, Opcional, Experimental, NoRecomendado }

[JsonConverter(typeof(JsonStringEnumConverter<RiskLevel>))]
public enum RiskLevel { Ninguno, Bajo, Medio, Alto }

[JsonConverter(typeof(JsonStringEnumConverter<ApplicationMode>))]
public enum ApplicationMode
{
    /// <summary>Se hace a mano (menú del juego, Adrenalin, Configuración de Windows, BIOS...). La app guía.</summary>
    Manual,
    /// <summary>Existe una API oficial y documentada. Solo se automatizará en la 2.ª entrega, con aprobación.</summary>
    Automatizable,
    /// <summary>No hay nada que aplicar (p. ej. ajustes descartados).</summary>
    NoAplica
}

[JsonConverter(typeof(JsonStringEnumConverter<EvidenceLevel>))]
public enum EvidenceLevel { Alta, Media, Baja, Ninguna }

/// <summary>Definición estructurada de una optimización. Es solo datos: no contiene código ni comandos.</summary>
public sealed class OptimizationManifest
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public ModuleKind Category { get; init; }
    public string Section { get; init; } = "";
    /// <summary>Referencia al punto del plan de la auditoría (A1, B2, C4, S5, M3, D-12...).</summary>
    public string? AuditRef { get; init; }
    public List<Condition> Compatibility { get; init; } = [];
    public Detection Detection { get; init; } = new();
    public ApplicationSpec Application { get; init; } = new();
    public ApplicationSpec Reversion { get; init; } = new();
    public RiskLevel Risk { get; init; }
    public string? RiskNotes { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool RequiresReboot { get; init; }
    public Evidence Evidence { get; init; } = new();
    public string RecommendedTest { get; init; } = "";
    public string ExpectedImpact { get; init; } = "";
    public string ProposedState { get; init; } = "";
    public Recommendation Recommendation { get; init; }
    public string? RecommendationReason { get; init; }
    /// <summary>Necesita una prueba A/B en este equipo antes de darlo por bueno.</summary>
    public bool RequiresAbTest { get; init; }
    public List<string> ConflictsWith { get; init; } = [];
    /// <summary>Respaldos que se harían antes de aplicarlo (descriptivo en la v0.1).</summary>
    public List<string> Backup { get; init; } = [];
}

/// <summary>Condición sobre un hecho del sistema. Operadores permitidos en <see cref="ConditionOps"/>.</summary>
public sealed class Condition
{
    public string Fact { get; init; } = "";
    public string Op { get; init; } = "";
    public string? Value { get; init; }
    public List<string>? Values { get; init; }
    /// <summary>Texto legible de la condición ("La GPU es AMD").</summary>
    public string? Label { get; init; }
}

public static class ConditionOps
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "eq", "ne", "gt", "gte", "lt", "lte", "in", "notIn", "contains", "notContains",
        "isTrue", "isFalse", "exists", "missing", "versionGte", "versionLt"
    };

    public static readonly IReadOnlySet<string> WithoutValue = new HashSet<string>(StringComparer.Ordinal)
    {
        "isTrue", "isFalse", "exists", "missing"
    };

    public static readonly IReadOnlySet<string> WithList = new HashSet<string>(StringComparer.Ordinal) { "in", "notIn" };
}

public sealed class Detection
{
    /// <summary>Cómo se comprueba el estado actual (texto para el usuario).</summary>
    public string Method { get; init; } = "";
    /// <summary>Hechos que se muestran como "estado actual".</summary>
    public List<string> Facts { get; init; } = [];
    /// <summary>Condiciones que, si se cumplen todas, indican que ya está aplicado.</summary>
    public List<Condition> AppliedWhen { get; init; } = [];
    /// <summary>El estado no se puede leer de forma fiable: hay que comprobarlo a mano.</summary>
    public bool Manual { get; init; }
}

public sealed class ApplicationSpec
{
    public ApplicationMode Mode { get; init; } = ApplicationMode.Manual;
    /// <summary>Instrucciones guiadas paso a paso.</summary>
    public List<string> Steps { get; init; } = [];
    /// <summary>Página oficial de Configuración que se puede abrir (solo ms-settings: o windowsdefender:).</summary>
    public string? SettingsUri { get; init; }
    /// <summary>Acción tipada de una lista cerrada.</summary>
    public ActionSpec? Action { get; init; }
    /// <summary>Acciones adicionales (un ajuste puede escribir varios valores en una sola transacción).</summary>
    public List<ActionSpec> Actions { get; init; } = [];

    public IReadOnlyList<ActionSpec> AllActions() => Action is null ? Actions : [Action, .. Actions];
}

/// <summary>Acción declarativa. Nunca es un comando: es un tipo de una lista cerrada con parámetros validados.</summary>
public sealed class ActionSpec
{
    public string Type { get; init; } = "";
    public Dictionary<string, string> Parameters { get; init; } = new(StringComparer.Ordinal);
}

public sealed class Evidence
{
    public EvidenceLevel Level { get; init; }
    public string Summary { get; init; } = "";
    public List<string> Sources { get; init; } = [];
}
