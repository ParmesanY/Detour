namespace v2rayN.Desktop.Views;

public partial class QualityWindow : Window
{
    internal QualityViewModel Model { get; } = null!;
    private ServerPanorama? _photo;

    public QualityWindow() => InitializeComponent();

    public QualityWindow(ProfilesViewModel source, bool showHistory) : this()
    {
        DataContext = Model = new QualityViewModel(source, showHistory);
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.Selected)) ShowPhoto();
            if (e.PropertyName == nameof(Model.DialogOpen))
                Dispatcher.UIThread.Post(() =>
                {
                    if (!Model.DialogOpen) list.Focus();
                    else if (Model.HasSecondary) secondary.Focus();
                    else if (Model.HasPrimary) primary.Focus();
                });
        };
        Opened += async (_, _) =>
        {
            await Model.LoadAsync();
            network.SelectedIndex = Model.Network;
            if (showHistory) Dispatcher.UIThread.Post(() => body.ScrollToEnd());
            else list.Focus();
        };
        Closing += (_, e) => e.Cancel = !Model.CanClose();
        Closed += (_, _) =>
        {
            Model.Dispose();
            _photo = null;
            (panorama.Source as Bitmap)?.Dispose();
            (flag.Source as Bitmap)?.Dispose();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || network.IsDropDownOpen) return;
            e.Handled = true;
            Close();
        };
        goal0.Click += (_, _) => Model.Goal = 0;
        goal1.Click += (_, _) => Model.Goal = 1;
        goal2.Click += (_, _) => Model.Goal = 2;
        favorites.Click += (_, _) => Model.Favorites();
        measure.Click += (_, _) => Model.ConfirmTest(false);
        download.Click += (_, _) => Model.ConfirmTest(true);
        trial.Click += async (_, _) => await Model.PreviewTrialAsync();
        save.Click += async (_, _) => await Model.SetSavingAsync(save.IsChecked == true);
        forget.Click += (_, _) => Model.ConfirmClear(false);
        clear.Click += (_, _) => Model.ConfirmClear(true);
        primary.Click += async (_, _) => await Model.AnswerAsync(true);
        secondary.Click += async (_, _) => await Model.AnswerAsync(false);
    }

    private void ToggleServer(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: QualityChoice item }) Model.Toggle(item);
    }

    private void ShowPhoto()
    {
        var item = Model.Selected;
        ProfilesView.ShowFlag(flag, item?.Code);
        var scene = item?.Scene;
        if (scene == _photo) return;
        _photo = scene;
        ProfilesView.DisplayPhoto(scene, panorama, brandWatermark, () => _photo == scene);
    }
}
