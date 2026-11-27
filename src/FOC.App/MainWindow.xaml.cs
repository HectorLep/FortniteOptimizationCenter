using System.Windows;
using FOC.App.ViewModels;

namespace FOC.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Minimizada → sin muestreo en vivo (no consume recursos en segundo plano).
        StateChanged += (_, _) => (DataContext as MainViewModel)?.SetWindowVisible(WindowState != WindowState.Minimized);
        Activated += (_, _) => (DataContext as MainViewModel)?.RefreshIfStale();
    }
}
