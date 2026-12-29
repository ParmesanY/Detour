namespace v2rayN.Desktop.Views;

public partial class ConnectionPanelView : UserControl
{
    public ConnectionPanelView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            traffic.IsVisible = e.NewSize.Width >= 860;
            traffic.Width = Math.Max(250, e.NewSize.Width - 620);
        };
        // The kill switch is built on the Windows firewall.
        tglKillSwitch.IsVisible = Utils.IsWindows();
        btnServices.Click += (_, _) => (TopLevel.GetTopLevel(this) as MainWindow)?.ShowServices();
        btnChecks.Click += (_, _) => ShowChecks(false);
        btnSessions.Click += (_, _) => ShowChecks(true);
        void ShowChecks(bool sessions)
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var window = owner.OwnedWindows.OfType<NetworkChecksWindow>().FirstOrDefault() ?? new NetworkChecksWindow();
            window.SelectPage(sessions);
            if (window.IsVisible) window.Activate();
            else window.Show(owner);
        }
    }
}
