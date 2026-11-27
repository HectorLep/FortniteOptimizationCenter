using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FOC.App.Services;
using FOC.Core.Catalog;
using FOC.Core.Evaluation;
using FOC.Core.Games;
using FOC.Windows;
using FOC.Windows.Execution;
using FOC.Windows.Live;

namespace FOC.App.ViewModels;

/// <summary>Iconos de ejecutables (ExtractIconEx, con caché por ruta).</summary>
internal static class ExeIcons
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint n);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    public static ImageSource? Get(string? path)
    {
        if (path is null) return null;
        if (Cache.TryGetValue(path, out var c)) return c;
        ImageSource? img = null;
        var small = new IntPtr[1];
        try
        {
            if (ExtractIconExW(path, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(small[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                img = bmp;
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException) { }
        finally { if (small[0] != IntPtr.Zero) DestroyIcon(small[0]); }
        return Cache[path] = img;
    }
}

public sealed class LiveAppItemViewModel : ObservableObject
{
    private LiveApp _app;
    public LiveAppItemViewModel(LiveApp app) { _app = app; Icon = ExeIcons.Get(app.ExePath); }
    public LiveApp App { get => _app; set { _app = value; Raise(nameof(Metrics)); Raise(nameof(App)); } }
    public string Key => _app.Process;
    public ImageSource? Icon { get; }
    public bool HasIcon => Icon is not null;
    public string Display => _app.Display;
    public string KindLabel => _app.Kind switch { LiveKind.Juego => "Juego", LiveKind.AppPesada => "App de fondo", _ => "App" };
    public Brush KindBrush => _app.Kind switch { LiveKind.Juego => Palette.Orange, LiveKind.AppPesada => Palette.Accent, _ => Palette.Muted };
    public string Metrics => $"CPU {Fmt.N(_app.CpuPercent, "0.0")} % · {Fmt.N(_app.RamMB)} MB · {_app.Count} proceso(s)";
    public bool IsGame => _app.Kind == LiveKind.Juego;
}

/// <summary>
/// Selector en vivo de juego o aplicación abierta (Panel y Perfiles). Se actualiza cada 3 s solo mientras una de
/// esas páginas está visible; detecta al abrirse un juego de la biblioteca y lo selecciona. Las acciones pasan por
/// los flujos existentes (vista previa, confirmación, reversión): aquí no se cambia nada directamente.
/// </summary>
public sealed class LiveSelectorViewModel : ObservableObject
{
    private readonly AppServices _s;
    private readonly LiveAppScanner _scanner = new();
    private readonly DispatcherTimer _timer;
    private readonly Func<bool> _isVisible;
    private LiveAppItemViewModel? _selected;
    private string _banner = "", _status = "Pulse «Actualizar lista» o espere unos segundos.";
    private bool _scanning;
    private HashSet<string> _knownGames = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<LiveAppItemViewModel> Items { get; } = [];

    public LiveSelectorViewModel(AppServices s, Func<bool> isVisible)
    {
        _s = s;
        _isVisible = isVisible;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, async (_, _) => { if (_isVisible()) await ScanAsync(); }, Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    public LiveAppItemViewModel? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) RaiseSelection(); }
    }

    private void RaiseSelection()
    {
        foreach (var n in new[] { nameof(HasSelection), nameof(IsGame), nameof(IsApp), nameof(Guide), nameof(GuideTitle), nameof(Tips), nameof(HasTips), nameof(CanClose), nameof(CloseNote), nameof(HasTweaks), nameof(TweaksText), nameof(SelectedSummary) })
            Raise(n);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    public bool HasSelection => _selected is not null;
    public bool IsGame => _selected?.IsGame == true;
    public bool IsApp => _selected is { IsGame: false };
    public string Banner { get => _banner; private set => Set(ref _banner, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string SelectedSummary => _selected is null ? "" : $"{_selected.Display} ({_selected.Key}.exe) · {_selected.Metrics}";

    private GameProfile? Game => _selected is null ? null : GameLibrary.Find(_selected.Key);
    private AppLightenInfo? Lighten => _selected is null ? null : GameLibrary.Apps.GetValueOrDefault(_selected.Key);
    public string GuideTitle => Game is { } g ? $"Guía de ajustes para {g.Name} ({g.Engine}) · i5-9400F + RTX 3060 12 GB" : "";
    public IReadOnlyList<string> Guide => Game?.Guide ?? [];
    public IReadOnlyList<string> Tips => Lighten?.ManualTips ?? [];
    public bool HasTips => Tips.Count > 0;
    public bool CanClose => IsApp && !(_selected!.App.Protected) && (Lighten?.MayClose ?? true);
    public string CloseNote => !IsApp ? "" : _selected!.App.Protected || Lighten?.MayClose == false
        ? Lighten?.CloseNote ?? "Proceso protegido: no se cierra desde aquí."
        : (Lighten?.CloseNote ?? "") + (_selected.App.Kind == LiveKind.App ? " App no reconocida: se pide cerrar (como la X), nunca se fuerza." : " Se pide cerrar (como la X); si no responde en 3 s se fuerza (lo no guardado se perdería).");
    public bool HasTweaks => Lighten?.ManifestIds.Count > 0;
    public string TweaksText => Lighten is { ManifestIds.Count: > 0 } l
        ? "Ajustes de bajo consumo (vista previa y reversibles): " + string.Join(", ", l.ManifestIds.Select(id => _s.Catalog?.ValidManifests.FirstOrDefault(m => m.Id == id)?.Name ?? id))
        : "";

    public AsyncCommand RefreshCommand => _refresh ??= new(ScanAsync);
    private AsyncCommand? _refresh;

    /// <summary>Juego: Modo Juego global (Modo Competición) sin tocar el proceso del juego ni EAC.</summary>
    public AsyncCommand OptimizeGameCommand => _opt ??= new(async () =>
    {
        if (Game is not { } g) return;
        await CompetitionFlow.ActivateAsync(_s, g);
        await ScanAsync();
    }, () => IsGame);
    private AsyncCommand? _opt;

    public AsyncCommand CloseAppCommand => _close ??= new(async () =>
    {
        if (_selected is not { } item || !CanClose) return;
        if (MessageBox.Show(Application.Current.MainWindow, $"¿Cerrar {item.Display} ({item.App.Count} proceso(s), {Fmt.N(item.App.RamMB)} MB)?\n\n{CloseNote.Trim()}", "Cerrar aplicación",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var r = await ProcessCloser.CloseAsync(item.Key);
        _s.SafeAudit("cierre", $"Selector en vivo: {r.Display}: {r.Message}");
        MessageBox.Show(Application.Current.MainWindow, $"{r.Display}: {r.Message}", "Cerrar aplicación", MessageBoxButton.OK, r.Closed ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await ScanAsync();
    }, () => CanClose);
    private AsyncCommand? _close;

    public AsyncCommand ApplyTweaksCommand => _tweaks ??= new(async () =>
    {
        if (Lighten is not { ManifestIds.Count: > 0 } l) return;
        var evals = l.ManifestIds.Select(_s.Find).OfType<EvaluationResult>().ToList();
        await ChangeFlow.ApplyAsync(_s, $"Aligerar {l.Display}", evals);
    }, () => HasTweaks);
    private AsyncCommand? _tweaks;

    public async Task ScanAsync()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var apps = await Task.Run(_scanner.Scan);
            var byKey = Items.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
            var keys = apps.Select(a => a.Process).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gone in Items.Where(i => !keys.Contains(i.Key)).ToList())
            {
                if (gone == _selected) Selected = null;
                Items.Remove(gone);
            }
            for (int idx = 0; idx < apps.Count; idx++)
            {
                var a = apps[idx];
                if (byKey.TryGetValue(a.Process, out var vm)) { vm.App = a; int cur = Items.IndexOf(vm); if (cur != idx && cur >= 0 && idx < Items.Count) Items.Move(cur, idx); }
                else Items.Insert(Math.Min(idx, Items.Count), new LiveAppItemViewModel(a));
            }
            // Detección automática: un juego de la biblioteca que no estaba en la lectura anterior.
            var games = apps.Where(a => a.Kind == LiveKind.Juego).Select(a => a.Process).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh = games.Except(_knownGames).FirstOrDefault();
            if (fresh is not null)
            {
                var item = Items.First(i => i.Key.Equals(fresh, StringComparison.OrdinalIgnoreCase));
                Selected = item;
                Banner = $"Detectado: {item.Display} se está ejecutando. Pulse «Optimizar para este juego» para activar el Modo Juego.";
            }
            else if (games.Count == 0) Banner = "";
            _knownGames = games;
            if (_selected is null && Items.Count > 0) Selected = Items[0];
            RaiseSelection();
            Status = $"{Items.Count} aplicaciones y juegos abiertos · actualizado {DateTime.Now:HH:mm:ss} (cada 3 s mientras esta página está visible). CPU = % del total de los 6 hilos.";
        }
        catch (Exception ex) { Status = "No se pudo leer la lista de procesos: " + ex.Message; }
        finally { _scanning = false; }
    }
}

/// <summary>Tarjeta del perfil competitivo de Fortnite (página Fortnite).</summary>
public sealed class FortniteCardViewModel(AppServices s) : ObservableObject
{
    public const string ManifestId = "FN-COMP-01";
    private string _status = "", _detail = "";
    private bool _canRestore;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public bool CanRestore { get => _canRestore; private set => Set(ref _canRestore, value); }

    public IReadOnlyList<string> LauncherSteps { get; } =
    [
        "Epic Games Launcher → Biblioteca → Fortnite → (…) → Opciones.",
        "Desmarque «Texturas de alta resolución» y pulse Aplicar: el launcher quita ese paquete.",
        "En el mismo diálogo, desactive el streaming de cosméticos o active su pre-descarga (el nombre cambia entre versiones; ver FN-DL-01). Pre-descargar evita las descargas en mitad de la partida.",
        "Aquí puede desmarcar también Salva el mundo y LEGO Fortnite si no los juega (FN-DL-02).",
        "Con Texturas en Bajo (perfil competitivo) el juego ya no carga el paquete de alta resolución, así que quitarlo libera sobre todo disco. Lo que más ayuda a la CPU en partida es evitar el streaming de cosméticos.",
    ];

    public AsyncCommand ApplyCommand => _apply ??= new(async () =>
    {
        if (s.Find(ManifestId) is not { } e) return;
        await ChangeFlow.ApplyAsync(s, "Perfil competitivo de Fortnite (máximo FPS)", [e]);
        Update();
    });
    private AsyncCommand? _apply;
    public AsyncCommand RestoreCommand => _restore ??= new(async () => { await ChangeFlow.RevertAsync(s, ManifestId); Update(); }, () => CanRestore);
    private AsyncCommand? _restore;
    public RelayCommand OpenLauncherCommand => new(() =>
    {
        if (!ShellLauncher.OpenEpicLauncher())
            MessageBox.Show(Application.Current.MainWindow, "No se encontró Epic Games Launcher en su ruta habitual. Ábralo desde el menú Inicio y siga los pasos de la tarjeta.", "Epic Games Launcher", MessageBoxButton.OK, MessageBoxImage.Information);
    });

    public void Update()
    {
        var m = s.Catalog?.ValidManifests.FirstOrDefault(x => x.Id == ManifestId);
        if (m is null) { Status = "No disponible: el catálogo no contiene FN-COMP-01."; return; }
        CanRestore = s.Changes.Engine.HasActiveRecord(ManifestId);
        try
        {
            var pv = s.Changes.Preview(m);
            int at = pv.Ops.Count(o => o.AlreadyAtTarget);
            Status = pv.Ops.Count == 0 ? "No se encontró GameUserSettings.ini." : $"{at} de {pv.Ops.Count} claves ya tienen el valor del perfil" + (CanRestore ? " · aplicado por esta aplicación (restaurable)" : "");
            Detail = string.Join(" · ", pv.Ops.Where(o => !o.AlreadyAtTarget).Select(o => $"{o.Name}: {o.BeforeText} → {o.Target}")) is { Length: > 0 } d ? "Cambiaría: " + d
                   : "Su ini ya está en el perfil competitivo: no hay nada que cambiar.";
            if (pv.Blockers.FirstOrDefault(b => b.StartsWith("Fortnite está abierto", StringComparison.Ordinal)) is { } fb) Detail = "⛔ " + fb + "\n" + Detail;
        }
        catch (Exception ex) { Status = "No se pudo leer el ini: " + ex.Message; }
    }
}

/// <summary>Quitar apps preinstaladas (AppX de la lista permitida) y reinstalarlas desde Microsoft Store.</summary>
public sealed class AppxDebloatViewModel(AppServices s) : ObservableObject
{
    private IReadOnlyList<CheckItemViewModel> _items = [];
    private IReadOnlyList<AppxRemoval> _removed = [];
    private string _status = "";
    private bool _loaded;
    public IReadOnlyList<CheckItemViewModel> Items { get => _items; private set => Set(ref _items, value); }
    public IReadOnlyList<AppxRemoval> Removed { get => _removed; private set { Set(ref _removed, value); Raise(nameof(HasRemoved)); } }
    public bool HasRemoved => _removed.Count > 0;
    public string Status { get => _status; private set => Set(ref _status, value); }

    public void EnsureLoaded() { if (!_loaded) Load(); }

    public void Load()
    {
        _loaded = true;
        AppxRemover.Reconcile(s.Paths.Root);
        var installed = AppxRemover.ListInstalled();
        Items = installed.Select(p => new CheckItemViewModel(p.Name, p.Display, p.FamilyName, p.Note, p.DefaultChecked, true, Palette.Accent)).ToList();
        Removed = AppxRemover.LoadRemoved(s.Paths.Root);
        Status = installed.Count == 0 ? "No queda ningún paquete de la lista instalado para este usuario." : $"{installed.Count} paquetes de la lista instalados para este usuario.";
    }

    public RelayCommand ReloadCommand => new(Load);

    public AsyncCommand RemoveCommand => _remove ??= new(async () =>
    {
        var chosen = Items.Where(i => i.Include).ToList();
        if (chosen.Count == 0) return;
        var text = "Se quitarán para este usuario:\n\n• " + string.Join("\n• ", chosen.Select(c => c.Title)) +
                   "\n\nEsto NO se deshace restaurando un valor: para recuperarlos se reinstalan desde Microsoft Store (la aplicación guarda la lista y abre la página de cada uno). " +
                   "No se tocan la Tienda, Xbox, Terminal, Fotos ni ninguna app del sistema. ¿Continuar?";
        if (MessageBox.Show(Application.Current.MainWindow, text, "Quitar apps preinstaladas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Status = "Quitando… (puede tardar unos segundos por paquete)";
        var outcomes = await Task.Run(() => AppxRemover.Remove(chosen.Select(c => c.Key), s.Paths.Root));
        s.SafeAudit("appx", "Quitar apps: " + string.Join(" | ", outcomes.Select(o => $"{o.Name}: {o.Message}")));
        Load();
        MessageBox.Show(Application.Current.MainWindow, string.Join("\n", outcomes.Select(o => $"{(o.Removed ? "✓" : "✗")} {o.Display}: {o.Message}")), "Quitar apps preinstaladas",
            MessageBoxButton.OK, outcomes.All(o => o.Removed) ? MessageBoxImage.Information : MessageBoxImage.Warning);
    });
    private AsyncCommand? _remove;

    public RelayCommand ReinstallCommand => new(p =>
    {
        if (p is AppxRemoval r && !ShellLauncher.OpenStoreProduct(r.FamilyName))
            MessageBox.Show(Application.Current.MainWindow, "No se pudo abrir Microsoft Store.", "Reinstalar", MessageBoxButton.OK, MessageBoxImage.Warning);
    });
}
