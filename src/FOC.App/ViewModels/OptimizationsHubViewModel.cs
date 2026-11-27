using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;

namespace FOC.App.ViewModels;

/// <summary>Tarjeta de optimización de la página principal (v0.2A).</summary>
public sealed class OptimizationCardViewModel : ObservableObject
{
    public OptimizationItemViewModel Item { get; }
    public EvaluationResult Eval => Item.Eval;
    public OptimizationManifest M => Item.M;
    public IReadOnlyList<string> GroupKeys { get; }
    public CatalogGroup Group { get; }
    public OptimizationClass Class { get; }
    public ImpactLevel Impact { get; }
    public string ImpactArea { get; }
    private readonly string _haystack;

    public OptimizationCardViewModel(EvaluationResult e)
    {
        Item = new OptimizationItemViewModel(e);
        GroupKeys = Taxonomy.GroupsOf(e.Manifest);
        Group = Taxonomy.Group(GroupKeys[0]);
        Class = Taxonomy.Classify(e);
        (Impact, ImpactArea) = Taxonomy.Impact(e);
        _haystack = string.Join(' ', M.Id, M.Name, M.Description, M.Section, Group.Name, M.AuditRef, Labels.Of(e.State)).ToLowerInvariant();
    }

    public string Name => M.Name;
    public string GroupName => Group.Name;
    public string GroupGlyph => Group.Glyph;
    public string Short
    {
        get
        {
            // Primera frase, sin cortar abreviaturas como "p. ej."; el recorte visual lo hace la tarjeta.
            var d = M.Description;
            int i = 0;
            while ((i = d.IndexOf(". ", i, StringComparison.Ordinal)) > 0)
            {
                if (i >= 2 && (d.Substring(Math.Max(0, i - 2), 2) is " p" or "ej" or "(p")) { i += 2; continue; }
                return d[..(i + 1)];
            }
            return d;
        }
    }
    public string StateLabel => Item.StateLabel;
    public Brush StateBrush => Item.StateBrush;
    public string CompatLabel => Item.HasCompatibility ? Labels.Of(Eval.Compatibility) : "No aplica";
    public Brush CompatBrush => Item.CompatBrush;
    public string ImpactLabel => Taxonomy.Label(Impact) + (ImpactArea.Length > 0 ? $" · {ImpactArea}" : "");
    public Brush ImpactBrush => Impact switch
    {
        ImpactLevel.Alto => Palette.Orange, ImpactLevel.Medio => Palette.Accent, ImpactLevel.Bajo => Palette.Aqua, _ => Palette.Muted
    };
    public string EvidenceLabel => $"Evidencia {M.Evidence.Level.ToString().ToLowerInvariant()}";
    public string ClassLetter => Class.ToString();
    public string ClassLabel => Taxonomy.Describe(Class);
    public string Where => Taxonomy.Where(M);
    public string Current => Eval.CurrentValues.Count == 0 ? "Comprobación manual" : string.Join(" · ", Eval.CurrentValues.Take(2).Select(v => $"{v.Key.Split('.').Last()} = {v.Value ?? "?"}"));

    /// <summary>Lo aplicó esta aplicación (hay un registro de reversión activo).</summary>
    public bool AppliedByApp { get; init; }
    /// <summary>El interruptor refleja el estado real leído del sistema.</summary>
    public bool IsOn => Eval.Applied == Tri.True || AppliedByApp;
    public bool HasSwitch => Class is OptimizationClass.A or OptimizationClass.B || (Class == OptimizationClass.D && M.Application.Mode == ApplicationMode.Automatizable);
    public bool CanRestore => AppliedByApp;
    public string AppliedText => AppliedByApp ? "Aplicado por esta aplicación: se puede restaurar el valor original." : Eval.Applied == Tri.True ? "Ya estaba así en el sistema (no lo cambió esta aplicación)." : "";
    public string SwitchHint => HasSwitch
        ? (AppliedByApp ? "Pulse para restaurar el valor original guardado." : Eval.Applied == Tri.True ? "El sistema ya tiene el valor propuesto." :
            "Pulse para ver la vista previa exacta del cambio y confirmarlo." + (M.RequiresAdmin ? " Requiere administrador (UAC)." : "") + (M.RequiresAbTest ? " Experimental: mida antes y después." : ""))
        : Class switch
        {
            OptimizationClass.C => "Ajuste manual: abra la ficha para ver los pasos guiados.",
            OptimizationClass.D => "Experimento: necesita una prueba A/B antes de mantenerse.",
            OptimizationClass.E => "No disponible en este equipo.",
            _ => "No recomendado: no se ofrece como interruptor."
        };
    public string ActionLabel => Class switch
    {
        OptimizationClass.A or OptimizationClass.B => "Interruptor",
        OptimizationClass.C => "Guía manual",
        OptimizationClass.D => "Prueba A/B",
        OptimizationClass.E => "Incompatible",
        _ => "Descartado"
    };
    public bool IsDiscarded => Class is OptimizationClass.E or OptimizationClass.F;

    public bool Matches(string query) => query.Length == 0 || query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t => _haystack.Contains(t));
}

public sealed class GroupChipViewModel(string key, string name, string glyph, int count) : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string Glyph { get; } = glyph;
    public int Count { get; } = count;
    public string Text => $"{Name}  {Count}";
}

public sealed class OptimizationsHubViewModel : PageViewModel
{
    private readonly AppServices _s;
    private string _query = "";
    private GroupChipViewModel? _group;
    private FilterOption _state;
    private string _classFilter = "Todas";
    private bool _hideDiscarded = true;
    private OptimizationCardViewModel? _selected;
    private IReadOnlyList<GroupChipViewModel> _groups = [];
    private string _resultText = "";

    public ObservableCollection<OptimizationCardViewModel> Cards { get; } = [];
    public ICollectionView CardsView { get; }
    public IReadOnlyList<FilterOption> StateFilters { get; }
    public IReadOnlyList<string> ClassFilters { get; } = ["Todas", "A", "B", "C", "D", "E", "F"];
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand SimulateCommand { get; }
    public RelayCommand ResetFiltersCommand { get; }
    public RelayCommand CloseDetailCommand { get; }
    public RelayCommand ShowDetailCommand => new(p => { if (p is OptimizationCardViewModel c) Selected = c; });

    /// <summary>Interruptor: si lo aplicó la app, restaura; si no, abre la vista previa para aplicarlo.</summary>
    public AsyncCommand<OptimizationCardViewModel> ToggleCommand => _toggle ??= new(async c =>
    {
        Selected = c;
        if (c.AppliedByApp) await ChangeFlow.RevertAsync(_s, c.M.Id);
        else if (c.Eval.Applied == Tri.True)
            System.Windows.MessageBox.Show("El sistema ya tiene el valor propuesto y no lo cambió esta aplicación, así que no hay nada que aplicar ni que restaurar desde aquí.", c.Name);
        else await ChangeFlow.ApplyAsync(_s, c.Name, [c.Eval]);
    });
    private AsyncCommand<OptimizationCardViewModel>? _toggle;
    public AsyncCommand<OptimizationCardViewModel> RestoreCommand => _restore ??= new(c => ChangeFlow.RevertAsync(_s, c.M.Id));
    private AsyncCommand<OptimizationCardViewModel>? _restore;
    public AsyncCommand ApplySelectionCommand => _applySel ??= new(() =>
        ChangeFlow.ApplyAsync(_s, "Perfil personalizado: selección actual", Cards.Where(c => c.Item.IsChecked).Select(c => c.Eval)), () => Cards.Any(c => c.Item.IsChecked));
    private AsyncCommand? _applySel;

    /// <summary>
    /// Todos los automatizables pendientes (recomendados, opcionales y experimentales) en una sola vista previa y una
    /// sola confirmación. Los experimentales empiezan desmarcados; los que rebajan una protección piden además una
    /// segunda confirmación.
    /// </summary>
    public AsyncCommand ApplyAllRecommendedCommand => _applyAll ??= new(() =>
        ChangeFlow.ApplyAsync(_s, "Aplicar todas las recomendadas", _s.Evaluations
            .Where(e => e.Manifest.Application.Mode == ApplicationMode.Automatizable && e.Manifest.Recommendation != Recommendation.NoRecomendado
                        && e.State is OptimizationState.Disponible or OptimizationState.PendienteDePrueba)
            .OrderBy(e => e.Manifest.RequiresAbTest).ThenBy(e => e.Manifest.RequiresAdmin)));
    private AsyncCommand? _applyAll;

    public OptimizationsHubViewModel(AppServices s) : base("Optimizaciones", "")
    {
        _s = s;
        StateFilters =
        [
            new("Todos los estados", _ => true),
            new("Por hacer", c => c.Eval.State is OptimizationState.Disponible or OptimizationState.PendienteDePrueba or OptimizationState.RequiereIntervencionManual),
            new("Aplicados (verificado)", c => c.Eval.State == OptimizationState.Aplicado),
            new("Pendientes de prueba", c => c.Eval.State == OptimizationState.PendienteDePrueba),
            new("Intervención manual", c => c.Eval.State == OptimizationState.RequiereIntervencionManual),
        ];
        _state = StateFilters[0];
        CardsView = CollectionViewSource.GetDefaultView(Cards);
        CardsView.Filter = o => o is OptimizationCardViewModel c && Visible(c);
        ClearSelectionCommand = new RelayCommand(() => { foreach (var c in Cards) c.Item.IsChecked = false; }, () => Cards.Any(c => c.Item.IsChecked));
        SimulateCommand = new RelayCommand(() =>
        {
            var chosen = Cards.Where(c => c.Item.IsChecked).Select(c => c.Eval).ToList();
            SimulationViewModel.Show(_s, $"Optimizaciones: {chosen.Count} ajustes seleccionados", chosen);
        }, () => Cards.Any(c => c.Item.IsChecked));
        ResetFiltersCommand = new RelayCommand(() => { Query = ""; SelectedGroup = Groups.FirstOrDefault(); StateFilter = StateFilters[0]; ClassFilter = "Todas"; HideDiscarded = true; });
        CloseDetailCommand = new RelayCommand(() => Selected = null);
    }

    public string Query { get => _query; set { if (Set(ref _query, value ?? "")) Refresh(); } }
    public GroupChipViewModel? SelectedGroup { get => _group; set { if (Set(ref _group, value)) Refresh(); } }
    public FilterOption StateFilter { get => _state; set { if (Set(ref _state, value)) Refresh(); } }
    public string ClassFilter { get => _classFilter; set { if (Set(ref _classFilter, value)) Refresh(); } }
    public bool HideDiscarded { get => _hideDiscarded; set { if (Set(ref _hideDiscarded, value)) Refresh(); } }
    public IReadOnlyList<GroupChipViewModel> Groups { get => _groups; private set => Set(ref _groups, value); }
    public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public OptimizationCardViewModel? Selected { get => _selected; set { if (Set(ref _selected, value)) Raise(nameof(HasSelection)); } }
    public bool HasSelection => _selected is not null;
    public string ClassSummary => string.Join("  ·  ", Enum.GetValues<OptimizationClass>().Select(k => $"{Taxonomy.Describe(k)}: {Cards.Count(c => c.Class == k)}"));

    private bool Visible(OptimizationCardViewModel c) =>
        (_group is null || _group.Key == "todas" || c.GroupKeys.Contains(_group.Key))
        && _state.Predicate(c.Item)
        && (_classFilter == "Todas" || c.ClassLetter == _classFilter)
        && (!_hideDiscarded || !c.IsDiscarded || _classFilter is "E" or "F")
        && c.Matches(_query.Trim().ToLowerInvariant());

    private void Refresh()
    {
        CardsView.Refresh();
        int shown = Cards.Count(Visible);
        ResultText = $"{shown} de {Cards.Count} optimizaciones" + (_hideDiscarded ? " (ocultas las incompatibles y no recomendadas)" : "");
    }

    public override void OnDataChanged()
    {
        var keep = Cards.Where(c => c.Item.IsChecked).Select(c => c.M.Id).ToHashSet();
        var sel = _selected?.M.Id;
        Cards.Clear();
        var order = new Dictionary<OptimizationClass, int> { [OptimizationClass.A] = 0, [OptimizationClass.B] = 1, [OptimizationClass.D] = 2, [OptimizationClass.C] = 3, [OptimizationClass.E] = 4, [OptimizationClass.F] = 5 };
        var engine = _s.Changes.Engine;
        foreach (var c in _s.Evaluations.Select(e => new OptimizationCardViewModel(e) { AppliedByApp = engine.HasActiveRecord(e.Manifest.Id) })
                     .OrderBy(c => Taxonomy.Groups.ToList().FindIndex(g => g.Key == c.Group.Key)).ThenBy(c => order[c.Class]).ThenBy(c => c.Impact))
        {
            c.Item.IsChecked = keep.Contains(c.M.Id);
            Cards.Add(c);
        }
        var groupKey = _group?.Key;
        var chips = new List<GroupChipViewModel> { new("todas", "Todas", "", Cards.Count) };
        chips.AddRange(Taxonomy.Groups.Select(g => new GroupChipViewModel(g.Key, g.Name, g.Glyph, Cards.Count(c => c.GroupKeys.Contains(g.Key)))));
        Groups = chips;
        _group = chips.FirstOrDefault(g => g.Key == groupKey) ?? chips[0];
        Raise(nameof(SelectedGroup));
        Selected = sel is null ? null : Cards.FirstOrDefault(c => c.M.Id == sel);
        Raise(nameof(ClassSummary));
        Refresh();
    }
}
