using System.Text;
using System.Windows;
using System.Windows.Media;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Execution;

namespace FOC.App.ViewModels;

public sealed class ChangeItemViewModel : ObservableObject
{
    private bool _include;
    public ChangePreview Preview { get; }
    public OptimizationManifest M => Preview.Manifest;
    public ChangeItemViewModel(ChangePreview p)
    {
        Preview = p;
        _include = p.CanApply && !M.RequiresAbTest;   // los experimentos empiezan desmarcados
    }
    public string Title => $"{M.Name} ({M.Id})";
    public bool CanInclude => Preview.CanApply;
    public bool Include { get => _include; set => Set(ref _include, value && CanInclude); }
    public string Badges => string.Join(" · ", new[]
    {
        M.RequiresAbTest ? "experimental (medir antes y después)" : null,
        M.RequiresAdmin ? "administrador (UAC)" : "usuario",
        M.RequiresReboot ? "requiere reiniciar" : null,
        $"riesgo {Labels.Of(M.Risk).ToLowerInvariant()}"
    }.Where(x => x is not null));
    public IReadOnlyList<string> Ops => Preview.Ops.Select(o => $"{o.Description}:  {o.BeforeText}  →  {o.Target}{(o.AlreadyAtTarget ? "  (ya tiene este valor)" : "")}").ToList();
    public IReadOnlyList<string> Notes => [.. Preview.Blockers.Select(b => "⛔ " + b), .. Preview.Warnings.Select(w => "⚠ " + w)];
    public Brush Accent => CanInclude ? (M.RequiresAbTest ? Palette.Warn : Palette.Good) : Palette.Muted;
}

public sealed class ChangeDialogViewModel : ObservableObject
{
    public string Title { get; }
    public IReadOnlyList<ChangeItemViewModel> Items { get; }
    public IReadOnlyList<string> Manual { get; }
    public bool HasManual => Manual.Count > 0;
    public ChangeDialogViewModel(string title, IReadOnlyList<ChangeItemViewModel> items, IReadOnlyList<string> manual)
    {
        Title = title; Items = items; Manual = manual;
        foreach (var i in items) i.PropertyChanged += (_, _) => Raise(nameof(Summary));
    }
    public string Summary
    {
        get
        {
            var sel = Items.Where(i => i.Include).ToList();
            return sel.Count == 0 ? "No hay ningún cambio seleccionado."
                : $"{sel.Count} cambio(s) · {sel.Count(i => i.M.RequiresAdmin)} con administrador (un solo aviso de UAC) · {sel.Count(i => i.M.RequiresReboot)} requieren reiniciar. Se guarda el valor original de cada uno antes de tocarlo.";
        }
    }
}

/// <summary>Flujo completo de 9 pasos desde la interfaz: vista previa, confirmación, aplicación, verificación y relectura.</summary>
public static class ChangeFlow
{
    public static async Task ApplyAsync(AppServices s, string title, IEnumerable<EvaluationResult> evals)
    {
        var list = evals.DistinctBy(e => e.Manifest.Id).ToList();
        var auto = list.Where(e => e.Manifest.Application.Mode == ApplicationMode.Automatizable && e.State is not (OptimizationState.NoRecomendado or OptimizationState.NoCompatible)).ToList();
        var manual = list.Except(auto).Where(e => e.State != OptimizationState.Aplicado && e.State != OptimizationState.NoRecomendado && e.State != OptimizationState.NoCompatible)
            .Select(e => $"{e.Manifest.Name}: se hace a mano ({Taxonomy.Where(e.Manifest)}); vea los pasos en su ficha.").ToList();
        var items = auto.Select(e => new ChangeItemViewModel(s.Changes.Preview(e.Manifest))).ToList();
        if (items.Count == 0)
        {
            MessageBox.Show(Application.Current.MainWindow, "Ninguno de estos ajustes se puede aplicar automáticamente." + (manual.Count > 0 ? "\n\nManuales:\n• " + string.Join("\n• ", manual) : ""),
                "Fortnite Optimization Center", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var vm = new ChangeDialogViewModel(title, items, manual);
        var dlg = new Views.ChangeDialog { DataContext = vm, Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;
        var chosen = items.Where(i => i.Include).Select(i => i.M).ToList();
        if (chosen.Count == 0) return;
        if (!ConfirmSecurityTradeoffs(chosen)) return;
        var results = await s.Changes.ApplyAsync(chosen);
        await Refresh();
        Report("Resultado", results);
    }

    public static async Task RevertAsync(AppServices s, string id)
    {
        var rec = s.Changes.Engine.LoadRecord(id);
        if (rec is null) { MessageBox.Show("Esta aplicación no tiene ningún cambio activo en este ajuste.", "Restaurar", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var sb = new StringBuilder($"Restaurar «{rec.ManifestName}» a sus valores originales (aplicado el {rec.AppliedAt:dd-MM-yyyy HH:mm}):\n\n");
        foreach (var o in rec.Ops) sb.AppendLine($"• {o.Name}: {o.Applied} → {(o.Existed ? o.Original : "(se elimina: no existía)")}");
        if (rec.Elevated) sb.AppendLine("\nRequiere administrador: Windows pedirá permiso.");
        if (MessageBox.Show(sb.ToString(), "Restaurar el estado original", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var r = await s.Changes.RevertAsync(id, force: false);
        if (r.Outcome == ChangeOutcome.Conflicto &&
            MessageBox.Show(r.Message + "\n\n" + string.Join("\n", r.Details) + "\n\n¿Restaurar igualmente el valor original?", "Cambio externo detectado", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            r = await s.Changes.RevertAsync(id, force: true);
        await Refresh();
        Report("Restaurar", [r]);
    }

    public static async Task RevertAllAsync(AppServices s)
    {
        var recs = s.Changes.Engine.ActiveRecords();
        if (recs.Count == 0) { MessageBox.Show("No hay cambios de esta aplicación que revertir.", "Revertir todo", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (MessageBox.Show($"Se restaurarán los valores originales de {recs.Count} ajuste(s):\n\n• " + string.Join("\n• ", recs.Select(r => r.ManifestName)) +
                            "\n\nSi otro programa cambió alguno después, se restaura igualmente el original.", "Revertir todos los cambios de esta aplicación", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var results = await s.Changes.RevertAllAsync();
        await Refresh();
        Report("Revertir todo", results);
    }

    /// <summary>Segunda confirmación, explícita, para los ajustes que rebajan una protección (p. ej. VBS/HVCI).</summary>
    internal static bool ConfirmSecurityTradeoffs(IReadOnlyList<OptimizationManifest> chosen)
    {
        var risky = chosen.Where(m => m.Category == ModuleKind.Seguridad && m.Risk >= RiskLevel.Medio).ToList();
        if (risky.Count == 0) return true;
        var text = string.Join("\n\n", risky.Select(m => $"«{m.Name}»\n{m.RiskNotes}")) + "\n\nSe guarda el valor original y se puede restaurar desde la aplicación (requiere reiniciar). ¿Continuar con este cambio de seguridad?";
        return MessageBox.Show(Application.Current.MainWindow, text, "Advertencia de seguridad", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    internal static async Task Refresh()
    {
        if (MainViewModel.Instance is { } main) await main.RefreshAsync();
    }

    internal static void Report(string title, IEnumerable<ChangeResult> results, IEnumerable<string>? extra = null)
    {
        var sb = new StringBuilder();
        foreach (var r in results)
        {
            var icon = r.Ok ? "✓" : r.Outcome == ChangeOutcome.Bloqueado ? "⛔" : "✗";
            sb.AppendLine($"{icon} {r.ManifestId}: {r.Message}");
            foreach (var d in r.Details.Take(6)) sb.AppendLine("     " + d);
        }
        if (extra is not null) foreach (var e in extra) sb.AppendLine(e);
        MessageBox.Show(Application.Current.MainWindow, sb.ToString(), title, MessageBoxButton.OK, results.All(r => r.Ok) ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
