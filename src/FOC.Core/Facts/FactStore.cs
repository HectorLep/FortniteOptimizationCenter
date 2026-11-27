using System.Globalization;

namespace FOC.Core.Facts;

/// <summary>Un dato leído del sistema, con su origen. Solo existe si se pudo leer realmente.</summary>
public sealed record Fact(string Key, string Value, string Source, DateTimeOffset ReadAt);

/// <summary>
/// Almacén de hechos del sistema. Un hecho ausente significa "no verificado": la evaluación nunca lo
/// interpreta como verdadero ni como falso. Seguro para varios hilos.
/// </summary>
public sealed class FactStore
{
    private readonly Dictionary<string, Fact> _facts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _unavailable = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public void Set(string key, string? value, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (value is null) { MarkUnavailable(key, $"Sin valor ({source})"); return; }
        lock (_lock)
        {
            _facts[key] = new Fact(key, value.Trim(), source, DateTimeOffset.Now);
            _unavailable.Remove(key);
        }
    }

    public void Set(string key, bool value, string source) => Set(key, value ? "true" : "false", source);
    public void Set(string key, long value, string source) => Set(key, value.ToString(CultureInfo.InvariantCulture), source);
    public void Set(string key, double value, string source) => Set(key, value.ToString("0.###", CultureInfo.InvariantCulture), source);

    /// <summary>Registra por qué no se pudo leer un dato (p. ej. "requiere administrador").</summary>
    public void MarkUnavailable(string key, string reason)
    {
        lock (_lock)
        {
            if (!_facts.ContainsKey(key)) _unavailable[key] = reason;
        }
    }

    public bool TryGet(string key, out Fact fact)
    {
        lock (_lock) { return _facts.TryGetValue(key, out fact!); }
    }

    public string? Get(string key) => TryGet(key, out var f) ? f.Value : null;

    public double? GetNumber(string key) =>
        Get(key) is { } v && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    public bool? GetBool(string key) => Get(key) switch
    {
        null => null,
        var v when v.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
        var v when v.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
        _ => null
    };

    public string? UnavailableReason(string key)
    {
        lock (_lock) { return _unavailable.TryGetValue(key, out var r) ? r : null; }
    }

    public IReadOnlyList<Fact> All
    {
        get { lock (_lock) { return _facts.Values.OrderBy(f => f.Key, StringComparer.Ordinal).ToList(); } }
    }

    public IReadOnlyDictionary<string, string> Unavailable
    {
        get { lock (_lock) { return new Dictionary<string, string>(_unavailable, StringComparer.OrdinalIgnoreCase); } }
    }

    public int Count { get { lock (_lock) { return _facts.Count; } } }
}
