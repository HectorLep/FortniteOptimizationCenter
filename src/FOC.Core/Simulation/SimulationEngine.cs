using System.Security.Cryptography;
using System.Text;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;

namespace FOC.Core.Simulation;

public sealed record SimulationStep(
    int Order,
    EvaluationResult Item,
    string Current,
    string Proposed,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Backups,
    string Measurement,
    IReadOnlyList<string> Reversion,
    IReadOnlyList<string> Warnings);

public sealed record SimulationSkip(EvaluationResult Item, string Reason);

/// <summary>Resultado de una simulación. Por construcción no cambia nada: es solo un plan.</summary>
public sealed record SimulationPlan(
    DateTimeOffset CreatedAt,
    string Title,
    IReadOnlyList<SimulationStep> Steps,
    IReadOnlyList<SimulationSkip> Skipped,
    IReadOnlyList<string> GlobalWarnings,
    int AdminAuthorizations,
    int Reboots,
    string Fingerprint)
{
    public bool ChangesSystem => false;
}

/// <summary>
/// Modo de simulación: ordena los cambios elegidos, descarta los que no proceden y describe para cada uno
/// el estado actual, el propuesto, el respaldo, la medición y la reversión. Este tipo no tiene acceso a
/// ninguna API del sistema (FOC.Core no referencia Windows) y no ejecuta nada.
/// </summary>
public static class SimulationEngine
{
    public static SimulationPlan Simulate(string title, IEnumerable<EvaluationResult> selected, DateTimeOffset? now = null)
    {
        var items = selected.DistinctBy(e => e.Manifest.Id).ToList();
        var skipped = new List<SimulationSkip>();
        var candidates = new List<EvaluationResult>();

        foreach (var e in items)
        {
            string? why = e.State switch
            {
                OptimizationState.NoRecomendado => "No recomendado: " + e.StateReason,
                OptimizationState.NoCompatible => "No compatible con este equipo: " + e.StateReason,
                OptimizationState.Aplicado => "Ya está aplicado: no hay nada que cambiar.",
                _ => null
            };
            if (why is null && e.Compatibility == CompatibilityStatus.SinVerificar && e.Manifest.Application.Mode == ApplicationMode.Automatizable)
                why = "La compatibilidad no está verificada: no se puede planificar un cambio automático.";
            if (why is null) candidates.Add(e); else skipped.Add(new(e, why));
        }

        // Conflictos: se conserva el primero según el orden de prioridad y se descarta el otro.
        var ordered = candidates.OrderBy(Priority).ThenBy(e => e.Manifest.Risk).ThenBy(e => e.Manifest.Id, StringComparer.Ordinal).ToList();
        var kept = new List<EvaluationResult>();
        foreach (var e in ordered)
        {
            var clash = kept.FirstOrDefault(k => k.Manifest.ConflictsWith.Contains(e.Manifest.Id) || e.Manifest.ConflictsWith.Contains(k.Manifest.Id));
            if (clash is not null) skipped.Add(new(e, $"Entra en conflicto con {clash.Manifest.Id} ({clash.Manifest.Name}), que tiene prioridad."));
            else kept.Add(e);
        }

        var steps = new List<SimulationStep>();
        int order = 1;
        foreach (var e in kept)
        {
            var m = e.Manifest;
            var warnings = new List<string>();
            if (m.RequiresAdmin) warnings.Add("Requiere privilegios de administrador: se pedirá una autorización específica para este cambio.");
            if (m.RequiresReboot) warnings.Add("Requiere reiniciar el equipo.");
            if (m.Risk >= RiskLevel.Medio) warnings.Add($"Riesgo {Labels.Of(m.Risk).ToLowerInvariant()}: {m.RiskNotes ?? "ver el manifiesto"}");
            if (e.Compatibility == CompatibilityStatus.SinVerificar) warnings.Add("Compatibilidad sin verificar: compruébela antes (" + FirstUnknown(e) + ").");
            if (e.State == OptimizationState.PendienteDePrueba) warnings.Add("Es una prueba A/B: si no mejora según el criterio de aceptación, se revierte.");
            if (m.Evidence.Level is EvidenceLevel.Baja or EvidenceLevel.Ninguna) warnings.Add("Evidencia baja: el beneficio no está demostrado.");

            var current = e.CurrentValues.Count == 0
                ? "No se puede leer automáticamente."
                : string.Join(" · ", e.CurrentValues.Select(v => $"{v.Key} = {v.Value ?? "(no disponible)"}"));
            var backups = m.Backup.Count > 0 ? m.Backup : ["No necesita respaldo de archivos: el valor anterior queda anotado en el registro de auditoría."];

            steps.Add(new SimulationStep(order++, e, current, m.ProposedState, m.Application.Steps, backups, m.RecommendedTest, m.Reversion.Steps, warnings));
        }

        var global = new List<string>
        {
            "Simulación: no se ha modificado nada en Windows, en Fortnite ni en el controlador.",
            "Un cambio cada vez: medir antes y después de cada paso y no pasar al siguiente sin la medición (no combinar cambios).",
            "Antes de cada cambio del sistema: crear un punto de restauración y comprobar con 'vssadmin list shadows' que existe (DIAGNOSTICO_RESTAURACION.md, R3)."
        };
        if (steps.Count > 5) global.Add($"Plan largo ({steps.Count} pasos): conviene repartirlo en varias sesiones de medición.");
        if (steps.Count == 0) global.Add("No queda ningún cambio que aplicar con la selección actual.");

        var created = now ?? DateTimeOffset.Now;
        var fingerprint = Fingerprint(title, steps, skipped);
        return new SimulationPlan(created, title, steps, skipped, global,
            steps.Count(s => s.Item.Manifest.RequiresAdmin), steps.Count(s => s.Item.Manifest.RequiresReboot), fingerprint);
    }

    /// <summary>Estabilidad y seguridad primero; después recomendados, opcionales y experimentos.</summary>
    private static int Priority(EvaluationResult e)
    {
        var m = e.Manifest;
        int module = m.Category switch { ModuleKind.Seguridad => 0, ModuleKind.Mantenimiento => 1, _ => 2 };
        int rec = m.Recommendation switch { Recommendation.Recomendado => 0, Recommendation.Opcional => 1, _ => 2 };
        int test = m.RequiresAbTest ? 1 : 0;
        return module * 100 + rec * 10 + test;
    }

    private static string FirstUnknown(EvaluationResult e) =>
        e.CompatibilityDetails.FirstOrDefault(r => r.Result == Tri.Unknown)?.Explanation ?? "dato no disponible";

    private static string Fingerprint(string title, IEnumerable<SimulationStep> steps, IEnumerable<SimulationSkip> skipped)
    {
        var sb = new StringBuilder(title);
        foreach (var s in steps) sb.Append('|').Append(s.Order).Append(':').Append(s.Item.Manifest.Id);
        foreach (var s in skipped) sb.Append("|x:").Append(s.Item.Manifest.Id);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    /// <summary>Informe Markdown de la simulación (para guardar o compartir).</summary>
    public static string ToMarkdown(SimulationPlan p)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Simulación: {p.Title}");
        sb.AppendLine();
        sb.AppendLine($"Fecha: {p.CreatedAt:yyyy-MM-dd HH:mm} · Huella: `{p.Fingerprint}` · **Sin cambios en el sistema**");
        sb.AppendLine();
        foreach (var w in p.GlobalWarnings) sb.AppendLine($"- {w}");
        sb.AppendLine();
        sb.AppendLine($"Pasos: {p.Steps.Count} · Autorizaciones de administrador: {p.AdminAuthorizations} · Reinicios: {p.Reboots}");
        foreach (var s in p.Steps)
        {
            var m = s.Item.Manifest;
            sb.AppendLine();
            sb.AppendLine($"## {s.Order}. {m.Name} ({m.Id})");
            sb.AppendLine($"- Estado: {Labels.Of(s.Item.State)} · Compatibilidad: {Labels.Of(s.Item.Compatibility)} · Riesgo: {Labels.Of(m.Risk)}");
            sb.AppendLine($"- Actual: {s.Current}");
            sb.AppendLine($"- Propuesto: {s.Proposed}");
            sb.AppendLine($"- Impacto esperado: {m.ExpectedImpact}");
            sb.AppendLine($"- Medición: {s.Measurement}");
            if (s.Steps.Count > 0) { sb.AppendLine("- Pasos:"); foreach (var x in s.Steps) sb.AppendLine($"  1. {x}"); }
            if (s.Backups.Count > 0) { sb.AppendLine("- Respaldo previo:"); foreach (var x in s.Backups) sb.AppendLine($"  - {x}"); }
            if (s.Reversion.Count > 0) { sb.AppendLine("- Reversión:"); foreach (var x in s.Reversion) sb.AppendLine($"  1. {x}"); }
            foreach (var w in s.Warnings) sb.AppendLine($"- ⚠ {w}");
        }
        if (p.Skipped.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Excluidos");
            foreach (var s in p.Skipped) sb.AppendLine($"- {s.Item.Manifest.Name} ({s.Item.Manifest.Id}): {s.Reason}");
        }
        return sb.ToString();
    }
}
