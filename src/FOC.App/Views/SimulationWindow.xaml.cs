using System.Windows;

namespace FOC.App.Views;

public partial class SimulationWindow : Window
{
    public SimulationWindow() => InitializeComponent();
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
