namespace v2rayN.Desktop.Views;

public partial class ConnectionPanelView : UserControl
{
    public ConnectionPanelView()
    {
        InitializeComponent();
        // The kill switch is built on the Windows firewall.
        tglKillSwitch.IsVisible = Utils.IsWindows();
        btnChecks.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            if (owner.OwnedWindows.OfType<NetworkChecksWindow>().FirstOrDefault() is { } existing)
                existing.Activate();
            else new NetworkChecksWindow().Show(owner);
        };
    }
}
