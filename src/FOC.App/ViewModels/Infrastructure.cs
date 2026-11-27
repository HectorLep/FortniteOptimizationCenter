using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FOC.Core.Evaluation;
using FOC.Core.Infrastructure;
using FOC.Windows.Live;

namespace FOC.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class RelayCommand(Action<object?> run, Func<object?, bool>? can = null) : ICommand
{
    public RelayCommand(Action run, Func<bool>? can = null) : this(_ => run(), can is null ? null : _ => can()) { }
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
    public bool CanExecute(object? p) => can?.Invoke(p) ?? true;
    public void Execute(object? p) => run(p);
}

/// <summary>Comando asíncrono: evita ejecuciones dobles y nunca deja escapar una excepción a la interfaz.</summary>
public sealed class AsyncCommand(Func<Task> run, Func<bool>? can = null) : ICommand
{
    private bool _busy;
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
    public bool CanExecute(object? p) => !_busy && (can?.Invoke() ?? true);
    public async void Execute(object? p)
    {
        if (_busy) return;
        _busy = true;
        CommandManager.InvalidateRequerySuggested();
        try { await run(); }
        catch (Exception ex)
        {
            FileLog.Error("Error en una acción de la interfaz", ex);
            MessageBox.Show($"No se pudo completar la acción:\n{ex.Message}\n\nEl detalle está en el registro local.", "Fortnite Optimization Center", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
    }
}

/// <summary>Comando asíncrono con parámetro tipado.</summary>
public sealed class AsyncCommand<T>(Func<T, Task> run) : ICommand where T : class
{
    private bool _busy;
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
    public bool CanExecute(object? p) => !_busy && p is T;
    public async void Execute(object? p)
    {
        if (_busy || p is not T t) return;
        _busy = true;
        CommandManager.InvalidateRequerySuggested();
        try { await run(t); }
        catch (Exception ex)
        {
            FileLog.Error("Error en una acción de la interfaz", ex);
            MessageBox.Show($"No se pudo completar la acción:\n{ex.Message}", "Fortnite Optimization Center", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
    }
}

public abstract class PageViewModel(string title, string glyph) : ObservableObject
{
    public string Title { get; } = title;
    public string Glyph { get; } = glyph;
    public virtual bool NeedsLive => false;
    public virtual void OnActivated() { }
    public virtual void OnDataChanged() { }
    public virtual void OnSample(LiveSample s) { }
}

/// <summary>Fila etiqueta/valor. El punto de color acompaña siempre a un texto (nunca color solo).</summary>
public sealed record InfoRow(string Label, string Value, Brush? Dot = null)
{
    public Visibility DotVisibility => Dot is null ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record CountChip(string Label, int Count, Brush Brush);

/// <summary>Paleta (validada para fondo oscuro; ver docs/ARQUITECTURA.md §8). Colores de estado reservados.</summary>
public static class Palette
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public static readonly Brush Good = B("#0CA30C"), Warn = B("#FAB219"), Serious = B("#EC835A"), Critical = B("#D03B3B");
    public static readonly Brush Accent = B("#3987E5"), Violet = B("#9085E9"), Muted = B("#898781"), Orange = B("#D95926"), Aqua = B("#199E70");

    public static Brush For(OptimizationState s) => s switch
    {
        OptimizationState.Aplicado => Good,
        OptimizationState.Disponible => Accent,
        OptimizationState.PendienteDePrueba => Warn,
        OptimizationState.RequiereIntervencionManual => Violet,
        OptimizationState.NoRecomendado => Serious,
        _ => Muted
    };

    public static string Icon(OptimizationState s) => s switch
    {
        OptimizationState.Aplicado => "✓",
        OptimizationState.Disponible => "●",
        OptimizationState.PendienteDePrueba => "◷",
        OptimizationState.RequiereIntervencionManual => "✎",
        OptimizationState.NoRecomendado => "⚠",
        _ => "⊘"
    };

    public static Brush For(CompatibilityStatus c) => c switch
    {
        CompatibilityStatus.Compatible => Good, CompatibilityStatus.NoCompatible => Muted, _ => Warn
    };

    public static Brush Level(bool? ok) => ok switch { true => Good, false => Critical, null => Muted };
}

public static class Fmt
{
    public static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
    public static string N(double? v, string f = "0") => v is { } x ? x.ToString(f, Es) : "—";
    public static string YesNo(bool? b, string yes = "Sí", string no = "No") => b switch { true => yes, false => no, null => "No verificado" };
}
