using System.Text.Json;

namespace FOC.Core.Catalog;

public sealed record LoadedCatalog(CatalogDocument Document, IReadOnlyList<OptimizationManifest> ValidManifests, IReadOnlyList<ValidationIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

public static class CatalogLoader
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Una propiedad desconocida es casi siempre un error de escritura: mejor fallar que ignorarla.
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16,
    };

    /// <summary>Tamaño máximo del catálogo (protección frente a archivos anómalos).</summary>
    public const long MaxBytes = 4 * 1024 * 1024;

    public static LoadedCatalog LoadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("No se encontró el catálogo de optimizaciones", path);
        if (info.Length > MaxBytes) throw new InvalidDataException($"El catálogo supera {MaxBytes / 1024 / 1024} MB");
        return LoadJson(File.ReadAllText(path));
    }

    public static LoadedCatalog LoadJson(string json)
    {
        CatalogDocument doc;
        try
        {
            doc = JsonSerializer.Deserialize<CatalogDocument>(json, JsonOptions)
                  ?? throw new InvalidDataException("El catálogo está vacío");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"El catálogo no es un JSON válido: {ex.Message}", ex);
        }

        var issues = ManifestValidator.Validate(doc);
        var bad = issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.ManifestId).ToHashSet(StringComparer.Ordinal);
        var valid = doc.Manifests.Where(m => !bad.Contains(m.Id)).ToList();
        return new LoadedCatalog(doc, valid, issues);
    }
}
