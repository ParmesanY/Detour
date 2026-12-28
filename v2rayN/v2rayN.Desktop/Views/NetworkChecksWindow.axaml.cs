namespace v2rayN.Desktop.Views;

public partial class NetworkChecksWindow : Window
{
    private readonly NetworkChecksViewModel _model = new();

    internal void SelectPage(bool sessions, int? number = null)
    {
        _model.FocusSession(number);
        pages.SelectedIndex = sessions ? 1 : 0;
        body.ScrollToHome();
    }

    public NetworkChecksWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Closed += (_, _) => _model.Dispose();
        btnPreview.Click += async (_, _) => await new DiagnosticsWindow(_model.Preview()).ShowDialog(this);
    }
}
