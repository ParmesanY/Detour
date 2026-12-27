using System.Windows;

namespace v2rayN.Views;

public partial class NetworkChecksWindow
{
    private readonly NetworkChecksViewModel _model = new();

    public NetworkChecksWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Closed += (_, _) => _model.Dispose();
    }

    private void BtnPreview_Click(object sender, RoutedEventArgs e)
        => new DiagnosticsWindow(_model.Preview()) { Owner = this }.ShowDialog();
}
