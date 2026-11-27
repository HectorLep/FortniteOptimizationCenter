using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FOC.App.Services;
using FOC.App.ViewModels;
using FOC.Core.Infrastructure;

namespace FOC.App;

public partial class App : Application
{
    private AppServices? _services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Proceso auxiliar elevado: sin ventana; aplica o revierte y termina.
        if (e.Args.Length == 2 && e.Args[0] == "--elevado")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(ChangeService.RunElevated(e.Args[1]));
            return;
        }
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => FileLog.Error("Excepción no controlada", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { FileLog.Error("Tarea con excepción no observada", a.Exception); a.SetObserved(); };

        try { _services = AppServices.Create(); }
        catch (Exception ex)
        {
            MessageBox.Show("No se pudo iniciar: " + ex.Message, "Fortnite Optimization Center", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var vm = new MainViewModel(_services);
        var window = new MainWindow { DataContext = vm };
        int cap = Array.FindIndex(e.Args, a => a.Equals("--captura", StringComparison.OrdinalIgnoreCase));
        if (cap >= 0) { window.Width = 1440; window.Height = 900; }
        MainWindow = window;
        window.Show();

        if (_services.CatalogError is { } err)
            MessageBox.Show(window, "No se pudo cargar el catálogo de optimizaciones:\n" + err, "Fortnite Optimization Center", MessageBoxButton.OK, MessageBoxImage.Warning);

        try { await vm.RefreshAsync(); }
        catch (Exception ex) { FileLog.Error("Primera lectura del sistema", ex); }
        vm.SelectedPage = vm.Hub;
        vm.SetWindowVisible(true);

        if (cap >= 0 && cap + 1 < e.Args.Length) await CaptureAsync(vm, window, e.Args[cap + 1]);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Live.Dispose();
        _services?.SafeAudit("cierre", "Aplicación cerrada");
        base.OnExit(e);
    }

    private bool _showingError;

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        FileLog.Error("Error de la interfaz", e.Exception);
        e.Handled = true;
        // El cuadro de mensaje procesa mensajes de ventana: si el mismo error se repite mientras está abierto,
        // solo se registra (evita la recursión que acabaría en un desbordamiento de pila).
        if (_showingError) return;
        _showingError = true;
        try
        {
            MessageBox.Show("Se produjo un error inesperado. La aplicación sigue abierta y el detalle está en el registro local.\n\n" + e.Exception.Message,
            "Fortnite Optimization Center", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _showingError = false; }
    }

    /// <summary>Modo de comprobación: recorre las páginas, guarda una captura PNG de cada una y cierra. Solo escribe en la carpeta indicada.</summary>
    private async Task CaptureAsync(MainViewModel vm, Window window, string folder)
    {
        Directory.CreateDirectory(folder);
        await Task.Delay(1500);
        int i = 0;
        // Página de optimizaciones: vista general, con filtro de categoría + búsqueda, y con la ficha abierta.
        vm.SelectedPage = vm.Hub;
        await Task.Delay(800);
        Render(window, Path.Combine(folder, $"{++i:00}_Optimizaciones.png"));
        vm.Hub.SelectedGroup = vm.Hub.Groups.FirstOrDefault(g => g.Key == "fortnite");
        vm.Hub.Selected = vm.Hub.Cards.FirstOrDefault(c => c.M.Id == "FN-FPS-01");
        await Task.Delay(800);
        Render(window, Path.Combine(folder, $"{++i:00}_Optimizaciones_Fortnite_ficha.png"));
        vm.Hub.Selected = null;
        vm.Hub.SelectedGroup = vm.Hub.Groups.FirstOrDefault();
        vm.Hub.Query = "inicio";
        await Task.Delay(600);
        Render(window, Path.Combine(folder, $"{++i:00}_Optimizaciones_busqueda.png"));
        vm.Hub.Query = "";
        vm.SelectedPage = vm.Dashboard;
        await Task.Delay(6000); // muestras en vivo para las gráficas
        foreach (var page in vm.Pages.ToList())
        {
            vm.SelectedPage = page;
            if (page is MaintenanceViewModel m) await m.RunAllCommandAsync();
            await Task.Delay(page is BenchmarksViewModel ? 3000 : 1500);
            Render(window, Path.Combine(folder, $"{++i:00}_{Sanitize(page.Title)}.png"));
        }
        var profiles = vm.Pages.OfType<ProfilesViewModel>().First();
        if (profiles.Profiles.FirstOrDefault() is { } p)
        {
            var sim = SimulationViewModel.CreateWindow(_services!, $"Perfil «{p.Name}»", p.Items.Select(x => x.Eval));
            sim.Width = 960; sim.Height = 900;
            sim.Show();
            await Task.Delay(1500);
            Render(sim, Path.Combine(folder, $"{++i:00}_simulacion.png"));
            sim.Close();
        }
        // Vista previa del Modo Competición (solo lectura: se muestra y se cierra sin aplicar nada).
        if (await CompetitionFlow.BuildActivationAsync(_services!) is { } act)
        {
            var dlg = new Views.CompetitionDialog { DataContext = act.Vm, Width = 980, Height = 900 };
            dlg.Show();
            await Task.Delay(1500);
            Render(dlg, Path.Combine(folder, $"{++i:00}_modo_competicion.png"));
            dlg.Close();
        }
        Shutdown(0);
    }

    private static string Sanitize(string s) => string.Concat(s.Where(char.IsLetterOrDigit));

    private static void Render(Window w, string file)
    {
        var root = (FrameworkElement)w.Content;
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
