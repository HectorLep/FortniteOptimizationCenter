using System.Globalization;
using FOC.Core.Catalog;
using FOC.Core.Facts;

namespace FOC.Core.Evaluation;

/// <summary>Lógica de tres valores: un hecho que no se pudo leer da "Desconocido", nunca verdadero.</summary>
public enum Tri { True, False, Unknown }

public enum CompatibilityStatus { Compatible, NoCompatible, SinVerificar }

public enum OptimizationState { Aplicado, Disponible, PendienteDePrueba, NoRecomendado, RequiereIntervencionManual, NoCompatible }

public sealed record ConditionResult(Condition Condition, Tri Result, string? Actual, string Explanation);

public sealed record CurrentValue(string Key, string? Value, string Source);

public sealed record EvaluationResult(
    OptimizationManifest Manifest,
    CompatibilityStatus Compatibility,
    Tri Applied,
    OptimizationState State,
    string StateReason,
    IReadOnlyList<ConditionResult> CompatibilityDetails,
    IReadOnlyList<ConditionResult> DetectionDetails,
    IReadOnlyList<CurrentValue> CurrentValues);

public static class Labels
{
    public static string Of(OptimizationState s) => s switch
    {
        OptimizationState.Aplicado => "Aplicado",
        OptimizationState.Disponible => "Disponible",
        OptimizationState.PendienteDePrueba => "Pendiente de prueba",
        OptimizationState.NoRecomendado => "No recomendado",
        OptimizationState.RequiereIntervencionManual => "Requiere intervención manual",
        OptimizationState.NoCompatible => "No compatible",
        _ => s.ToString()
    };

    public static string Of(CompatibilityStatus c) => c switch
    {
        CompatibilityStatus.Compatible => "Compatible",
        CompatibilityStatus.NoCompatible => "No compatible",
        _ => "Sin verificar"
    };

    public static string Of(RiskLevel r) => r switch
    {
        RiskLevel.Ninguno => "Ninguno", RiskLevel.Bajo => "Bajo", RiskLevel.Medio => "Medio", _ => "Alto"
    };

    public static string Of(ModuleKind m) => m switch
    {
        ModuleKind.Fortnite => "Fortnite", ModuleKind.Windows => "Windows", ModuleKind.Gpu => "GPU NVIDIA",
        ModuleKind.Seguridad => "Seguridad y reversión", _ => "Mantenimiento"
    };
}

public static class ConditionEvaluator
{
    public static ConditionResult Evaluate(Condition c, FactStore facts)
    {
        var label = c.Label ?? Describe(c);
        bool has = facts.TryGet(c.Fact, out var fact);

        if (c.Op == "exists") return new(c, has ? Tri.True : Tri.False, fact?.Value, label);
        if (c.Op == "missing") return new(c, has ? Tri.False : Tri.True, fact?.Value, label);
        if (!has)
        {
            var why = facts.UnavailableReason(c.Fact) ?? "dato no disponible";
            return new(c, Tri.Unknown, null, $"{label} — no verificado ({why})");
        }

        var actual = fact.Value;
        Tri r = c.Op switch
        {
            "eq" => FromBool(EqualsLoose(actual, c.Value!)),
            "ne" => FromBool(!EqualsLoose(actual, c.Value!)),
            "gt" => Compare(actual, c.Value!, d => d > 0),
            "gte" => Compare(actual, c.Value!, d => d >= 0),
            "lt" => Compare(actual, c.Value!, d => d < 0),
            "lte" => Compare(actual, c.Value!, d => d <= 0),
            "in" => FromBool(c.Values!.Any(v => EqualsLoose(actual, v))),
            "notIn" => FromBool(!c.Values!.Any(v => EqualsLoose(actual, v))),
            "contains" => FromBool(actual.Contains(c.Value!, StringComparison.OrdinalIgnoreCase)),
            "notContains" => FromBool(!actual.Contains(c.Value!, StringComparison.OrdinalIgnoreCase)),
            "isTrue" => ParseBool(actual) is { } b ? FromBool(b) : Tri.Unknown,
            "isFalse" => ParseBool(actual) is { } b2 ? FromBool(!b2) : Tri.Unknown,
            "versionGte" => CompareVersion(actual, c.Value!, d => d >= 0),
            "versionLt" => CompareVersion(actual, c.Value!, d => d < 0),
            _ => Tri.Unknown
        };
        return new(c, r, actual, label);
    }

    /// <summary>AND de tres valores: cualquier falso → falso; si no, cualquier desconocido → desconocido.</summary>
    public static Tri All(IEnumerable<ConditionResult> results)
    {
        bool unknown = false, any = false;
        foreach (var r in results)
        {
            any = true;
            if (r.Result == Tri.False) return Tri.False;
            if (r.Result == Tri.Unknown) unknown = true;
        }
        if (!any) return Tri.Unknown;
        return unknown ? Tri.Unknown : Tri.True;
    }

    private static Tri FromBool(bool b) => b ? Tri.True : Tri.False;

    private static bool? ParseBool(string v) =>
        v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" ? true :
        v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0" ? false : null;

    private static bool TryNum(string s, out double d) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    private static bool EqualsLoose(string actual, string expected)
    {
        if (TryNum(actual, out var a) && TryNum(expected, out var e)) return Math.Abs(a - e) < 1e-9;
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static Tri Compare(string actual, string expected, Func<int, bool> pred) =>
        TryNum(actual, out var a) && TryNum(expected, out var e) ? FromBool(pred(a.CompareTo(e))) : Tri.Unknown;

    private static Tri CompareVersion(string actual, string expected, Func<int, bool> pred) =>
        TryVersion(actual, out var a) && TryVersion(expected, out var e) ? FromBool(pred(a.CompareTo(e))) : Tri.Unknown;

    internal static bool TryVersion(string s, out Version v)
    {
        var parts = s.Trim().Split('.');
        if (parts.Length is < 1 or > 4 || parts.Any(p => !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) { v = new Version(); return false; }
        var n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).Concat(Enumerable.Repeat(0, 4 - parts.Length)).ToArray();
        v = new Version(n[0], n[1], n[2], n[3]);
        return true;
    }

    public static string Describe(Condition c) => c.Op switch
    {
        "in" => $"{c.Fact} ∈ {{{string.Join(", ", c.Values ?? [])}}}",
        "notIn" => $"{c.Fact} ∉ {{{string.Join(", ", c.Values ?? [])}}}",
        "isTrue" => $"{c.Fact} = sí",
        "isFalse" => $"{c.Fact} = no",
        "exists" => $"{c.Fact} existe",
        "missing" => $"{c.Fact} no existe",
        _ => $"{c.Fact} {OpSymbol(c.Op)} {c.Value}"
    };

    private static string OpSymbol(string op) => op switch
    {
        "eq" => "=", "ne" => "≠", "gt" => ">", "gte" => "≥", "lt" => "<", "lte" => "≤",
        "contains" => "contiene", "notContains" => "no contiene", "versionGte" => "≥ (versión)", "versionLt" => "< (versión)", _ => op
    };
}

public static class CompatibilityEvaluator
{
    public static EvaluationResult Evaluate(OptimizationManifest m, FactStore facts)
    {
        var compat = m.Compatibility.Select(c => ConditionEvaluator.Evaluate(c, facts)).ToList();
        var detect = m.Detection.AppliedWhen.Select(c => ConditionEvaluator.Evaluate(c, facts)).ToList();

        var compatTri = ConditionEvaluator.All(compat);
        var compatibility = compatTri switch
        {
            Tri.True => CompatibilityStatus.Compatible,
            Tri.False => CompatibilityStatus.NoCompatible,
            _ => CompatibilityStatus.SinVerificar
        };
        var applied = m.Detection.Manual ? Tri.Unknown : ConditionEvaluator.All(detect);

        var keys = m.Detection.Facts.Count > 0
            ? m.Detection.Facts
            : m.Detection.AppliedWhen.Select(c => c.Fact).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var current = keys.Select(k => facts.TryGet(k, out var f)
            ? new CurrentValue(k, f.Value, f.Source)
            : new CurrentValue(k, null, facts.UnavailableReason(k) ?? "no disponible")).ToList();

        // Ajustes automatizables: el estado se lee directamente de los valores que el motor modificaría.
        if (m.Application.Mode == ApplicationMode.Automatizable)
        {
            var ak = FOC.Core.Execution.ActionFacts.Key(m.Id);
            if (m.Detection.AppliedWhen.Count == 0 && facts.GetBool(ak + ".applied") is { } real)
            {
                applied = real ? Tri.True : Tri.False;
                current.Insert(0, new CurrentValue("valores reales", facts.Get(ak + ".state"), "lectura directa de lo que el ajuste modifica"));
            }
            else if (m.Detection.AppliedWhen.Count == 0) applied = Tri.Unknown;
            if (m.Detection.AppliedWhen.Count > 0 && facts.Get(ak + ".state") is { } st) current.Add(new CurrentValue("valores que escribe el ajuste", st, "lectura directa"));
        }

        var (state, reason) = DeriveState(m, compatibility, applied, compat, detect);

        return new EvaluationResult(m, compatibility, applied, state, reason, compat, detect, current);
    }

    public static IReadOnlyList<EvaluationResult> EvaluateAll(IEnumerable<OptimizationManifest> manifests, FactStore facts) =>
        manifests.Select(m => Evaluate(m, facts)).ToList();

    /// <summary>
    /// Orden de decisión del estado (documentado en docs/ARQUITECTURA.md §6):
    /// No recomendado → No compatible → Aplicado → Pendiente de prueba → Requiere intervención manual → Disponible.
    /// "Disponible" exige compatibilidad verificada, estado leído y un mecanismo oficial automatizable.
    /// </summary>
    private static (OptimizationState, string) DeriveState(OptimizationManifest m, CompatibilityStatus compat, Tri applied,
        List<ConditionResult> compatDetails, List<ConditionResult> detectDetails)
    {
        if (m.Recommendation == Recommendation.NoRecomendado)
        {
            var extra = applied == Tri.True ? " Atención: se ha detectado como aplicado en este equipo; conviene revertirlo." : "";
            return (OptimizationState.NoRecomendado, (m.RecommendationReason ?? "Descartado por la auditoría.") + extra);
        }
        if (compat == CompatibilityStatus.NoCompatible)
        {
            var failed = compatDetails.Where(r => r.Result == Tri.False).Select(r => $"{r.Explanation} (valor actual: {r.Actual ?? "—"})");
            return (OptimizationState.NoCompatible, "No se cumple: " + string.Join("; ", failed));
        }
        if (applied == Tri.True)
            return (OptimizationState.Aplicado, "El estado actual del equipo ya coincide con el propuesto.");
        if (m.RequiresAbTest)
            return (OptimizationState.PendienteDePrueba, "Necesita una prueba A/B en este equipo antes de mantenerlo (criterio de BENCHMARKS_Y_METODOLOGIA §5).");
        if (m.Application.Mode == ApplicationMode.Manual)
            return (OptimizationState.RequiereIntervencionManual, "Se aplica a mano siguiendo los pasos guiados (no hay una interfaz automatizable oficial y segura).");
        if (compat == CompatibilityStatus.SinVerificar)
        {
            var unk = compatDetails.Where(r => r.Result == Tri.Unknown).Select(r => r.Explanation);
            return (OptimizationState.RequiereIntervencionManual, "Compatibilidad no verificada automáticamente: " + string.Join("; ", unk));
        }
        if (applied == Tri.Unknown)
        {
            var why = m.Detection.Manual ? "el estado solo se puede comprobar a mano" : string.Join("; ", detectDetails.Where(r => r.Result == Tri.Unknown).Select(r => r.Explanation));
            return (OptimizationState.RequiereIntervencionManual, "No se pudo leer el estado actual: " + why);
        }
        if (m.Application.Mode == ApplicationMode.NoAplica)
            return (OptimizationState.RequiereIntervencionManual, "No hay una acción que aplicar.");
        return (OptimizationState.Disponible, "Compatible y con un mecanismo oficial. La v0.1 solo lo simula; aplicarlo requerirá su aprobación en la 2.ª entrega.");
    }
}
