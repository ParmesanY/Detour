namespace v2rayN.Views;

public partial class ServicesWindow
{
    internal ServiceCenterViewModel Model { get; } = new();

    public ServicesWindow()
    {
        InitializeComponent();
        DataContext = Model;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.Selected)) Body.ScrollToHome();
        };
        Closed += (_, _) => Model.Dispose();
    }

    private async void OpenRule(object sender, RoutedEventArgs e)
    {
        if (Owner is not MainWindow owner) return;
        var host = Model.Selected.Host;
        Close();
        owner.Activate();
        await owner.ShowServiceRuleAsync(host);
    }

    private void OpenApp(object sender, RoutedEventArgs e)
    {
        if (Owner is not MainWindow owner) return;
        var window = owner.OwnedWindows.OfType<NetworkChecksWindow>().FirstOrDefault() ?? new NetworkChecksWindow { Owner = owner };
        window.SelectPage(true, Model.AppNumber);
        if (window.IsVisible) window.Activate();
        else window.Show();
    }

    private async void Keep(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AutoServiceRule row }) await Model.ReviewAsync(row, true);
    }

    private async void Undo(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AutoServiceRule row }) await Model.ReviewAsync(row, false);
    }
}
