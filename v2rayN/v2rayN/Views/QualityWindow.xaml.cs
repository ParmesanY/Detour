using System.Windows.Controls;

namespace v2rayN.Views;

public partial class QualityWindow
{
    internal QualityViewModel Model { get; }
    private ServerPanorama? _photo;

    public QualityWindow(ProfilesViewModel source, bool showHistory)
    {
        InitializeComponent();
        DataContext = Model = new QualityViewModel(source, showHistory);
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Model.Selected)) ShowPhoto();
            if (e.PropertyName == nameof(Model.DialogOpen))
                Dispatcher.InvokeAsync(() =>
                {
                    if (!Model.DialogOpen) list.Focus();
                    else if (Model.HasSecondary) secondary.Focus();
                    else if (Model.HasPrimary) primary.Focus();
                });
        };
        Loaded += async (_, _) =>
        {
            await Model.LoadAsync();
            network.SelectedIndex = Model.Network;
            if (showHistory) await Dispatcher.InvokeAsync(() => body.ScrollToEnd());
            else list.Focus();
        };
        Closing += (_, e) => e.Cancel = !Model.CanClose();
        Closed += (_, _) =>
        {
            Model.Dispose();
            _photo = null;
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

    private void ToggleServer(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: QualityChoice item }) Model.Toggle(item);
    }

    private void ShowPhoto()
    {
        var item = Model.Selected;
        flag.Source = Converters.ServerFlagConverter.GetFlag(item?.Code);
        flag.Visibility = flag.Source == null ? Visibility.Collapsed : Visibility.Visible;
        var scene = item?.Scene;
        if (scene == _photo) return;
        _photo = scene;
        ProfilesView.DisplayPhoto(scene, panorama, brandWatermark, () => _photo == scene);
    }
}
