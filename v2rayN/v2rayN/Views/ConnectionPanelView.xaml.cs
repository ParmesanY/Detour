using System.Windows.Controls;

namespace v2rayN.Views;

public partial class ConnectionPanelView
{
    public ConnectionPanelView()
    {
        InitializeComponent();
        this.WhenAnyValue(v => v.ViewModel).Subscribe(vm => DataContext = vm);
    }

    private void PanelBodySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 750;
        if (narrow == (Grid.GetRow(TrafficPane) == 1)) return;
        Grid.SetRow(TrafficPane, narrow ? 1 : 0);
        Grid.SetColumn(TrafficPane, narrow ? 0 : 1);
        Grid.SetColumnSpan(TrafficPane, narrow ? 3 : 1);
        TrafficPane.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(16, 0, 16, 0);
        TrafficFrame.Height = narrow ? 42 : 74;
    }

    private void BtnChecks_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var window = owner?.OwnedWindows.OfType<NetworkChecksWindow>().FirstOrDefault() ?? new NetworkChecksWindow { Owner = owner };
        window.SelectPage(sender == btnSessions);
        if (window.IsVisible) window.Activate();
        else window.Show();
    }

    private void BtnServices_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (owner?.OwnedWindows.OfType<ServicesWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }
        new ServicesWindow { Owner = owner }.Show();
    }

    // Site check and block check live on the rules page: they edit the rules.
    private void BtnSiteCheck_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowRulesPage();

    private void BtnBlockCheck_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowRulesPage();

    private void BtnDiagnostics_Click(object sender, RoutedEventArgs e) => new DiagnosticsWindow { Owner = Window.GetWindow(this) }.Show();

    private void BtnBlockMap_Click(object sender, RoutedEventArgs e) => new BlockMapWindow { Owner = Window.GetWindow(this) }.Show();
}
