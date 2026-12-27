namespace v2rayN.Desktop.Views;

public partial class NetworkChecksWindow : Window
{
    private readonly NetworkChecksViewModel _model = new();

    public NetworkChecksWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Closed += (_, _) => _model.Dispose();
        btnPreview.Click += async (_, _) => await new DiagnosticsWindow(_model.Preview()).ShowDialog(this);
    }
}
