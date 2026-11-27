using System.Windows;
using System.Windows.Media;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Competition;
using FOC.Core.Evaluation;
using FOC.Core.Execution;
using FOC.Core.Games;
using FOC.Windows.Execution;

namespace FOC.App.ViewModels;

/// <summary>Elemento marcable genérico (aplicación que cerrar/reabrir o ajuste que revertir).</summary>
public sealed class CheckItemViewModel(string key, string title, string detail, string? note, bool include, bool canInclude, Brush accent) : ObservableObject
{
    private bool _include = include && canInclude;
    public string Key { get; } = key;
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public string? Note { get; } = note;
    public bool HasNote => !string.IsNullOrEmpty(Note);
    public bool CanInclude { get; } = canInclude;
    public Brush Accent { get; } = accent;
    public bool Include { get => _include; set => Set(ref _include, value && CanInclude); }
}

public sealed class CompetitionDialogViewModel : ObservableObject
{
    public string Title { get; init; } = "";
    public string Intro { get; init; } = "";
    public string ConfirmText { get; init; } = "Aceptar";
    public string ChangesHeader { get; init; } = "";
    public string AppsHeader { get; init; } = "";
    public string AppsIntro { get; init; } = "";
    public IReadOnlyList<ChangeItemViewModel> Changes { get; init; } = [];
    public IReadOnlyList<CheckItemViewModel> Reverts { get; init; } = [];
    public IReadOnlyList<CheckItemViewModel> Apps { get; init; } = [];
    public IReadOnlyList<string> Manual { get; init; } = [];
    public bool HasChanges => Changes.Count > 0;
    public bool HasReverts => Reverts.Count > 0;
    public bool HasApps => Apps.Count > 0;
    public bool HasManual => Manual.Count > 0;
    public bool NoApps => Apps.Count == 0;
    public string NoAppsText { get; init; } = "";

    public void Hook()
    {
        foreach (var i in Changes) i.PropertyChanged += (_, _) => Raise(nameof(Summary));
        foreach (var i in Reverts) i.PropertyChanged += (_, _) => Raise(nameof(Summary));
        foreach (var i in Apps) i.PropertyChanged += (_, _) => Raise(nameof(Summary));
    }

    public string Summary
    {
        get
        {
            int ch = Changes.Count(c => c.Include), adm = Changes.Count(c => c.Include && c.M.RequiresAdmin), rv = Reverts.Count(r => r.Include), ap = Apps.Count(a => a.Include);
            var parts = new List<string>();
            if (HasChanges) parts.Add($"{ch} ajuste(s) que aplicar" + (adm > 0 ? $" ({adm} con un solo aviso de UAC)" : ""));
            if (HasReverts) parts.Add($"{rv} ajuste(s) que restaurar");
            if (HasApps) parts.Add($"{ap} aplicación(es) que {(HasChanges ? "cerrar" : "reabrir")}");
            return parts.Count == 0 ? "Nada seleccionado." : string.Join(" · ", parts) + ".";
        }
    }
}

/// <summary>Tarjeta del Modo Competición (Panel y Perfiles).</summary>
public sealed class CompetitionCardViewModel(AppServices s) : ObservableObject
{
    private bool _active;
    private string _status = "", _detail = "";
    public bool IsActive { get => _active; private set { if (Set(ref _active, value)) Raise(nameof(IsInactive)); } }
    public bool IsInactive => !_active;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }

    public AsyncCommand ActivateCommand => _activate ??= new AsyncCommand(async () => { await CompetitionFlow.ActivateAsync(s); Update(); });
    public AsyncCommand ExitCommand => _exit ??= new AsyncCommand(async () => { await CompetitionFlow.ExitAsync(s); Update(); });
    private AsyncCommand? _activate, _exit;

    public void Update()
    {
        if (s.Catalog is null) return;
        var store = CompetitionFlow.Store(s);
        var st = store.LoadState();
        var recs = CompetitionFlow.ActiveRecords(s);
        var closed = store.LoadClosedApps();
        IsActive = st.Active;
        var items = CompetitionFlow.ProfileItems(s);
        int done = items.Count(e => e.State == OptimizationState.Aplicado);
        Status = st.Active ? $"Activo desde {st.ActivatedAt:dd-MM HH:mm}" : "Inactivo";
        Detail = $"{done} de {items.Count} ajustes del modo ya están como se proponen · {recs.Count} cambiados por esta aplicación (reversibles)" +
                 (closed.Count > 0 ? $" · {closed.Count} aplicación(es) cerradas para reabrir" : "") +
                 (s.Snapshot?.Facts.GetBool("fortnite.installed") == true ? $" · Fortnite en {s.Snapshot.Facts.Get("fortnite.installPath")}" : " · Fortnite no localizado");
    }
}

/// <summary>
/// Modo Competición: una vista previa única con los ajustes seguros del perfil «competicion» y las aplicaciones
/// pesadas abiertas; una confirmación; aplicación por el motor transaccional; cierre limpio de las aplicaciones
/// elegidas. Al salir: restauración selectiva y reapertura de las aplicaciones cerradas.
/// </summary>
public static class CompetitionFlow
{
    public static CompetitionStore Store(AppServices s) => new(Path.Combine(s.Paths.Root, "Competicion"));

    public static IReadOnlyList<EvaluationResult> ProfileItems(AppServices s) =>
        s.Catalog?.Document.Profiles.FirstOrDefault(p => p.Id == CompetitionPolicy.ProfileId)?.Items.Select(s.Find).OfType<EvaluationResult>().ToList() ?? [];

    /// <summary>Ajustes del modo que tienen un cambio activo de esta aplicación (registro de reversión).</summary>
    public static IReadOnlyList<RevertRecord> ActiveRecords(AppServices s)
    {
        var ids = ProfileItems(s).Select(e => e.Manifest.Id).Concat(Store(s).LoadState().AppliedIds).ToHashSet(StringComparer.Ordinal);
        return s.Changes.Engine.ActiveRecords().Where(r => ids.Contains(r.ManifestId)).ToList();
    }

    internal sealed record Activation(CompetitionDialogViewModel Vm, List<ChangeItemViewModel> Changes, List<CheckItemViewModel> Apps, IReadOnlyList<RunningApp> Running);

    /// <summary>Prepara la vista previa (solo lectura: no cambia nada).</summary>
    internal static async Task<Activation?> BuildActivationAsync(AppServices s, GameProfile? game = null)
    {
        var evals = ProfileItems(s);
        if (evals.Count == 0) return null;

        var auto = evals.Where(e => e.Manifest.Application.Mode == ApplicationMode.Automatizable && e.State is not (OptimizationState.NoRecomendado or OptimizationState.NoCompatible)).ToList();
        var changes = auto.Select(e =>
        {
            var vm = new ChangeItemViewModel(s.Changes.Preview(e.Manifest));
            if (e.State == OptimizationState.Aplicado) vm.Include = false;   // ya está como se quiere: no se reescribe
            return vm;
        }).ToList();
        var manual = evals.Except(auto).Where(e => e.State != OptimizationState.Aplicado)
            .Select(e => $"{e.Manifest.Name}: {Labels.Of(e.State).ToLowerInvariant()} ({e.StateReason})").ToList();

        var running = (await Task.Run(ProcessCloser.Scan)).Where(a => !GameLibrary.IsGame(a.Name)).ToList();   // nunca se ofrece cerrar un juego
        var apps = running.Select(a => new CheckItemViewModel(a.Name, $"{a.Display}",
            $"{a.Name}.exe · {a.Count} proceso(s) · CPU {a.CpuPercent:0.#} % · {a.MemoryMB:N0} MB" + (a.HasWindow ? "" : " · sin ventana")
                + a.Class switch { ProcessClass.Otro => " · no reconocida", ProcessClass.Pesado => " · consumo alto", _ => "" },
            a.Note, a.DefaultChecked, a.Class is ProcessClass.Conocido or ProcessClass.Otro or ProcessClass.Pesado,
            a.Class switch { ProcessClass.Conocido => Palette.Accent, ProcessClass.Pesado => Palette.Orange, ProcessClass.Otro => Palette.Warn, _ => Palette.Muted })).ToList();

        var vmDlg = new CompetitionDialogViewModel
        {
            Title = game is null ? "Activar Modo Competición (Centrarme en Fortnite)" : $"Activar Modo Juego para {game.Name}",
            Intro = "Revise qué se cambia y qué se cierra. Nada se toca hasta pulsar el botón. Cada valor original se guarda antes y se puede restaurar al salir del modo. No se modifican Defender, Firewall, Windows Update, la BIOS, los archivos del juego ni Easy Anti-Cheat, ni la prioridad o afinidad de ningún proceso.",
            ChangesHeader = "Ajustes seguros (motor transaccional con copia del valor original)",
            AppsHeader = $"Aplicaciones en segundo plano que compiten por los {Environment.ProcessorCount} hilos de la CPU",
            AppsIntro = $"Se cierran como al pulsar la X; si una aplicación conocida (o de su lista) no responde en 3 s, se fuerza su cierre (lo no guardado se perdería). Las no reconocidas que consumen más de {CompetitionPolicy.HeavyCpuPercent:0} % de CPU o {CompetitionPolicy.HeavyRamMB:0} MB de RAM vienen marcadas; si tienen ventana no se fuerzan, y si no la tienen se fuerzan tras 3 s. Los editores e IDE no se marcan por consumo. Los procesos del sistema, de seguridad, de NVIDIA, de Epic, de Easy Anti-Cheat y las terminales no aparecen.",
            NoAppsText = "No hay aplicaciones pesadas abiertas ahora mismo.",
            ConfirmText = "Activar Modo Competición",
            Changes = changes, Apps = apps, Manual = manual,
        };
        vmDlg.Hook();
        return new Activation(vmDlg, changes, apps, running);
    }

    public static async Task ActivateAsync(AppServices s, GameProfile? game = null)
    {
        if (await BuildActivationAsync(s, game) is not { } act) { MessageBox.Show("El catálogo no contiene el perfil del Modo Competición.", "Modo Competición", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var (vmDlg, changes, apps, running) = act;
        var dlg = new Views.CompetitionDialog { DataContext = vmDlg, Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        var chosen = changes.Where(c => c.Include).Select(c => c.M).ToList();
        var results = chosen.Count > 0 ? await s.Changes.ApplyAsync(chosen) : [];

        // Cierre de aplicaciones: en paralelo (cada una espera como mucho 3 s antes de forzar).
        var toClose = apps.Where(a => a.Include).Select(a => running.First(r => r.Name == a.Key)).ToList();
        var outcomes = await Task.WhenAll(toClose.Select(a => ProcessCloser.CloseAsync(a.Name, a.Class)));

        var store = Store(s);
        var closed = store.LoadClosedApps();
        foreach (var o in outcomes.Where(o => o.Closed))
        {
            var src = toClose.First(a => a.Name == o.Name);
            if (!CompetitionPolicy.ShouldOfferReopen(o.Name, src.HasWindow) || o.Path is null) continue;
            if (closed.Any(c => c.Path is not null && c.Path.Equals(o.Path, StringComparison.OrdinalIgnoreCase))) continue;
            closed.Add(new ClosedApp { Name = o.Name, Display = src.Display, Path = o.Path, Forced = o.Forced });
        }
        if (closed.Count > 0) store.SaveClosedApps(closed);

        var state = store.LoadState();
        state.Active = true;
        state.ActivatedAt ??= DateTimeOffset.Now;
        state.AppliedIds = state.AppliedIds.Union(results.Where(r => r.Ok).Select(r => r.ManifestId)).Distinct().ToList();
        store.SaveState(state);

        await ChangeFlow.Refresh();
        var extra = new List<string>();
        if (outcomes.Length > 0)
        {
            extra.Add("");
            extra.Add("Aplicaciones:");
            extra.AddRange(outcomes.Select(o => $"{(o.Closed ? "✓" : "•")} {o.Display}: {o.Message}"));
        }
        extra.Add("");
        extra.Add("Modo Competición activo. Para volver atrás: «Salir del Modo Competición».");
        if (game is not null) { extra.Add(""); extra.Add($"Guía para {game.Name}:"); extra.AddRange(game.Guide.Select(g => "• " + g)); }
        if (results.Count == 0 && outcomes.Length == 0) MessageBox.Show(Application.Current.MainWindow, string.Join("\n", extra), "Modo Competición", MessageBoxButton.OK, MessageBoxImage.Information);
        else ChangeFlow.Report("Modo Competición activado", results, extra);
    }

    public static async Task ExitAsync(AppServices s)
    {
        var store = Store(s);
        var records = ActiveRecords(s);
        var closed = store.LoadClosedApps();
        var state = store.LoadState();
        if (records.Count == 0 && closed.Count == 0)
        {
            state.Active = false; state.AppliedIds.Clear(); store.SaveState(state);
            MessageBox.Show(Application.Current.MainWindow, "No hay cambios del Modo Competición que restaurar ni aplicaciones que reabrir.", "Salir del Modo Competición", MessageBoxButton.OK, MessageBoxImage.Information);
            MainViewModel.Instance?.Dashboard.OnDataChanged();
            return;
        }

        var reverts = records.Select(r => new CheckItemViewModel(r.ManifestId, $"{r.ManifestName} ({r.ManifestId})",
            string.Join(" · ", r.Ops.Select(o => $"{o.Name}: {o.Applied} → {(o.Existed ? o.Original : "(se elimina)")}")) + (r.Elevated ? " · administrador (UAC)" : ""),
            CompetitionPolicy.PermanentByDefault.Contains(r.ManifestId) ? "Se propone conservarlo: no tiene inconvenientes para el uso normal del equipo." : null,
            !CompetitionPolicy.PermanentByDefault.Contains(r.ManifestId), true, Palette.Accent)).ToList();
        var apps = closed.Select(c => new CheckItemViewModel(c.Path ?? c.Name, c.Display, c.Path ?? c.Name, c.Forced ? "Se forzó su cierre al activar el modo." : null,
            true, CompetitionPolicy.IsReopenable(c.Path), Palette.Accent)).ToList();

        var vmDlg = new CompetitionDialogViewModel
        {
            Title = "Salir del Modo Competición",
            Intro = "Elija qué ajustes vuelven a su valor original (el guardado antes de activarlo) y qué aplicaciones se reabren. Los que deje sin marcar se quedan como están; podrá restaurarlos más tarde desde su ficha o desde Seguridad y reversión.",
            ChangesHeader = "Restaurar el valor original",
            AppsHeader = "Reabrir aplicaciones cerradas al activar el modo",
            AppsIntro = "Se abren con su ejecutable (las pestañas o sesiones dependen de cada aplicación).",
            NoAppsText = "No hay aplicaciones cerradas por el modo.",
            ConfirmText = "Salir del Modo Competición",
            Reverts = reverts, Apps = apps,
        };
        vmDlg.Hook();
        var dlg = new Views.CompetitionDialog { DataContext = vmDlg, Owner = Application.Current.MainWindow };
        if (dlg.ShowDialog() != true) return;

        var ids = reverts.Where(r => r.Include).Select(r => r.Key).ToList();
        var results = ids.Count > 0 ? await s.Changes.RevertManyAsync(ids) : [];
        var reopened = apps.Where(a => a.Include).Select(a => ProcessCloser.Reopen(closed.First(c => (c.Path ?? c.Name) == a.Key))).ToList();
        store.ClearClosedApps();

        var still = s.Changes.Engine.ActiveRecords().Select(r => r.ManifestId).ToHashSet();
        state.Active = false;
        state.ActivatedAt = null;
        state.AppliedIds = state.AppliedIds.Where(still.Contains).ToList();
        store.SaveState(state);

        await ChangeFlow.Refresh();
        var extra = new List<string>();
        if (reopened.Count > 0) { extra.Add(""); extra.Add("Aplicaciones:"); extra.AddRange(reopened.Select(r => "• " + r)); }
        var kept = records.Where(r => !ids.Contains(r.ManifestId)).Select(r => r.ManifestName).ToList();
        if (kept.Count > 0) { extra.Add(""); extra.Add("Se conservan: " + string.Join(", ", kept) + "."); }
        if (results.Count == 0) MessageBox.Show(Application.Current.MainWindow, "Modo Competición desactivado." + string.Join("\n", extra), "Salir del Modo Competición", MessageBoxButton.OK, MessageBoxImage.Information);
        else ChangeFlow.Report("Salir del Modo Competición", results, extra);
    }
}
