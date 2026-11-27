namespace FOC.Core.Catalog;

/// <summary>Raíz del archivo catalog/catalogo.json.</summary>
public sealed class CatalogDocument
{
    public int SchemaVersion { get; init; }
    public string CatalogVersion { get; init; } = "";
    public string Updated { get; init; } = "";
    public string Source { get; init; } = "";
    public List<OptimizationManifest> Manifests { get; init; } = [];
    public List<ProfileDefinition> Profiles { get; init; } = [];
    public List<KnownDriver> KnownDrivers { get; init; } = [];
    public List<HistoricalChange> AuditChanges { get; init; } = [];
}

/// <summary>Perfil: un conjunto de manifiestos con un objetivo y una métrica para juzgarlo.</summary>
public sealed class ProfileDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Goal { get; init; } = "";
    public string Description { get; init; } = "";
    public string Metric { get; init; } = "";
    public List<string> Items { get; init; } = [];
    /// <summary>El perfil "Restaurar ajustes anteriores": trabaja con el historial, no con manifiestos.</summary>
    public bool IsRestore { get; init; }
}

/// <summary>Último controlador oficial conocido (dato con fecha y fuente; la app no consulta Internet).</summary>
public sealed class KnownDriver
{
    public string Vendor { get; init; } = "";
    public string Branch { get; init; } = "";
    public string Version { get; init; } = "";
    public string DriverVersion { get; init; } = "";
    public string ReleaseDate { get; init; } = "";
    public string VerifiedOn { get; init; } = "";
    public string Source { get; init; } = "";
}

/// <summary>Cambio realizado en el equipo durante la auditoría (fuera de esta aplicación), con su reversión.</summary>
public sealed class HistoricalChange
{
    public string Date { get; init; } = "";
    public string Change { get; init; } = "";
    public string Result { get; init; } = "";
    public string Reversion { get; init; } = "";
    public string Document { get; init; } = "";
}
