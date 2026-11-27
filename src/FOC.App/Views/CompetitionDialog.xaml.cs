using System.Windows;

namespace FOC.App.Views;

public partial class CompetitionDialog : Window
{
    public CompetitionDialog() => InitializeComponent();
    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
