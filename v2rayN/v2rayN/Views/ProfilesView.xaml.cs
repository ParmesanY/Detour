using System.Windows.Automation;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using v2rayN.Base;
using Point = System.Windows.Point;

namespace v2rayN.Views;

public partial class ProfilesView
{
    private static Config _config;
    private static readonly string _tag = "ProfilesView";

    public ProfilesView()
    {
        InitializeComponent();
        _tableName = nameColumn.CellTemplate;
        _inTable = true;
        btnLayout.Click += (_, _) =>
        {
            if (_inTable) StorageUI();
            SetTable(_config.UiItem.ShowServerTable = !_inTable);
        };
        btnExpand.Click += (_, _) => ExpandPhoto(listPanel.Visibility == Visibility.Visible);
        btnStar.Click += (_, _) => ViewModel?.ToggleFavorite();
        btnCompare.Click += (_, _) => ShowQuality(false);
        btnHistory.Click += (_, _) => ShowQuality(true);
        btnFavorites.Click += (_, _) => ViewModel?.ShowFavorites(!ViewModel.FavoritesOnly);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || listPanel.Visibility == Visibility.Visible) return;
            ExpandPhoto(false);
            lstProfiles.Focus();
            e.Handled = true;
        };

        _config = AppManager.Instance.Config;

        btnAutofitColumnWidth.Click += BtnAutofitColumnWidth_Click;
        txtServerFilter.PreviewKeyDown += TxtServerFilter_PreviewKeyDown;
        lstProfiles.PreviewKeyDown += LstProfiles_PreviewKeyDown;
        lstProfiles.SelectionChanged += LstProfiles_SelectionChanged;
        lstProfiles.SizeChanged += (_, e) =>
        {
            if (!_inTable && e.NewSize.Height < e.PreviousSize.Height && lstProfiles.SelectedItem is { } selected)
                lstProfiles.ScrollIntoView(selected, null);
        };
        lstProfiles.LoadingRow += LstProfiles_LoadingRow;
        lstProfiles.MouseDoubleClick += LstProfiles_MouseDoubleClick;
        menuSelectAll.Click += menuSelectAll_Click;

        if (_config.UiItem.EnableDragDropSort)
        {
            lstProfiles.AllowDrop = true;
            lstProfiles.PreviewMouseLeftButtonDown += LstProfiles_PreviewMouseLeftButtonDown;
            lstProfiles.MouseMove += LstProfiles_MouseMove;
            lstProfiles.DragEnter += LstProfiles_DragEnter;
            lstProfiles.Drop += LstProfiles_Drop;
        }

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.ProfileItems, v => v.lstProfiles.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedProfile, v => v.lstProfiles.SelectedItem).DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.lstGroup.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedSub, v => v.lstGroup.SelectedItem).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ServerFilter, v => v.txtServerFilter.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.btnAddSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.btnEditSub).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SetDefaultServerCmd, v => v.btnSwitch).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SelectedProfile.Delay, v => v.latency.Text,
                delay => ServerPanorama.Latency(delay)).DisposeWith(disposables);
            ViewModel.WhenAnyValue(vm => vm.IsFavorite).Subscribe(starred =>
            {
                btnStar.Content = starred ? "★" : "☆";
                btnStar.Foreground = starred ? Brushes.Gold : Brushes.White;
                btnStar.ToolTip = starred ? AppText.PanoramaUnfavorite : AppText.PanoramaFavorite;
                AutomationProperties.SetName(btnStar, (string)btnStar.ToolTip);
            }).DisposeWith(disposables);
            ViewModel.WhenAnyValue(vm => vm.FavoritesOnly).Subscribe(only =>
            {
                btnFavorites.Content = only ? "★" : "☆";
                btnFavorites.ToolTip = only ? AppText.PanoramaAll : AppText.PanoramaFavorites;
                AutomationProperties.SetName(btnFavorites, (string)btnFavorites.ToolTip);
                listTitle.Text = only ? AppText.PanoramaFavorites : AppText.NavServers;
            }).DisposeWith(disposables);

            //servers delete
            this.BindCommand(ViewModel, vm => vm.EditServerCmd, v => v.menuEditServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveServerCmd, v => v.menuRemoveServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveDuplicateServerCmd, v => v.menuRemoveDuplicateServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CopyServerCmd, v => v.menuCopyServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ChainViaServerCmd, v => v.menuChainViaServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SetDefaultServerCmd, v => v.menuSetDefaultServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ShareServerCmd, v => v.menuShareServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GenGroupAllServerCmd, v => v.menuGenGroupAllServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GenGroupRegionServerCmd, v => v.menuGenGroupRegionServer).DisposeWith(disposables);

            //servers move
            this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.cmbMoveToGroup.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedMoveToGroup, v => v.cmbMoveToGroup.SelectedItem).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.MoveTopCmd, v => v.menuMoveTop).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveUpCmd, v => v.menuMoveUp).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveDownCmd, v => v.menuMoveDown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveBottomCmd, v => v.menuMoveBottom).DisposeWith(disposables);

            //servers ping
            this.BindCommand(ViewModel, vm => vm.MixedTestServerCmd, v => v.menuMixedTestServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.TcpingServerCmd, v => v.menuTcpingServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RealPingServerCmd, v => v.menuRealPingServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.PickCoreCmd, v => v.menuPickCore).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.PickCoreCmd, v => v.btnPickCore).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.UdpTestServerCmd, v => v.menuUdpTestServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SpeedServerCmd, v => v.menuSpeedServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SortServerResultCmd, v => v.menuSortServerResult).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveInvalidServerResultCmd, v => v.menuRemoveInvalidServerResult).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.FastRealPingCmd, v => v.btnFastRealPing).DisposeWith(disposables);

            //servers export
            this.BindCommand(ViewModel, vm => vm.Export2ClientConfigCmd, v => v.menuExport2ClientConfig).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2ClientConfigClipboardCmd, v => v.menuExport2ClientConfigClipboard).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2ShareUrlCmd, v => v.menuExport2ShareUrl).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2ShareUrlBase64Cmd, v => v.menuExport2ShareUrlBase64).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2InnerUriCmd, v => v.menuExport2InnerUri).DisposeWith(disposables);

            ViewModel.ShowYesNoInteraction.RegisterHandler(interaction =>
            {
                var message = interaction.Input;
                var result = UI.ShowYesNo(message) != MessageBoxResult.No;
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.SaveFileDialogInteraction.RegisterHandler(async interaction =>
            {
                var viewModel = ViewModel;
                if (viewModel is null)
                {
                    interaction.SetOutput(false);
                    return;
                }
                var profileItem = interaction.Input;
                if (UI.SaveFileDialog(out var fileName, "Config|*.json") != true)
                {
                    interaction.SetOutput(false);
                    return;
                }
                await viewModel.Export2ClientConfigResult(fileName, profileItem);
                interaction.SetOutput(true);
            }).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(interaction =>
            {
                var strData = interaction.Input;
                WindowsUtils.SetClipboardData(strData);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.ProfilesFocusInteraction.RegisterHandler(interaction =>
            {
                lstProfiles.Focus();
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.ShareServerInteraction.RegisterHandler(async interaction =>
            {
                var url = interaction.Input;
                if (url.IsNullOrEmpty())
                {
                    interaction.SetOutput(RxVoid.Default);
                    return;
                }
                await ShareServer(url);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.DispatcherRefreshServersBizInteraction.RegisterHandler(interaction =>
            {
                Application.Current?.Dispatcher.Invoke(RefreshServersBiz, DispatcherPriority.Normal);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.AdjustMainLvColWidthInteraction.RegisterHandler(interaction =>
            {
                AutofitColumnWidth();
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            AppEvents.AppExitRequested
              .AsObservable()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .Subscribe(_ => StorageUI())
              .DisposeWith(disposables);
        });

        RestoreUI();
        SetTable(_config.UiItem.ShowServerTable);
    }

    private readonly Dictionary<DataGridColumn, Visibility> _tableColumns = [];
    private readonly DataTemplate _tableName;
    private DataGridLength _tableWidth;
    private bool _inTable;
    private ServerPanorama? _photo;

    internal void FocusSearch()
    {
        txtServerFilter.Focus();
        txtServerFilter.SelectAll();
    }

    private void SetTable(bool table)
    {
        if (_inTable != table)
        {
            if (!table)
            {
                _tableWidth = nameColumn.Width;
                foreach (var column in lstProfiles.Columns) _tableColumns[column] = column.Visibility;
            }
            nameColumn.Visibility = Visibility.Visible;
            foreach (var column in lstProfiles.Columns)
            {
                if (column != nameColumn)
                    column.Visibility = table ? _tableColumns[column] : Visibility.Collapsed;
            }
            nameColumn.CellTemplate = table ? _tableName : (DataTemplate)Resources["NameTemplate"];
            nameColumn.Width = table ? _tableWidth : new DataGridLength(1, DataGridLengthUnitType.Star);
            nameColumn.Visibility = table ? _tableColumns[nameColumn] : Visibility.Visible;
            _inTable = table;
        }
        lstProfiles.HeadersVisibility = table ? DataGridHeadersVisibility.Column : DataGridHeadersVisibility.None;
        lstProfiles.GridLinesVisibility = table ? DataGridGridLinesVisibility.Horizontal : DataGridGridLinesVisibility.None;
        lstProfiles.RowHeight = table ? 38 : 42;
        lstProfiles.CanUserResizeColumns = table;
        lstProfiles.Margin = table ? default : new Thickness(5);
        if (table)
        {
            lstProfiles.ClearValue(DataGrid.RowStyleProperty);
            lstProfiles.ClearValue(DataGrid.CellStyleProperty);
        }
        else
        {
            lstProfiles.RowStyle = (Style)Resources["NameRow"];
            lstProfiles.CellStyle = (Style)Resources["NameCell"];
        }
        btnAutofitColumnWidth.Visibility = table ? Visibility.Visible : Visibility.Collapsed;
        btnLayout.Content = table ? AppText.PanoramaView : AppText.PanoramaTable;
        Grid.SetColumnSpan(listPanel, table ? 2 : 1);
        previewPanel.Visibility = table ? Visibility.Collapsed : Visibility.Visible;
        ExpandPhoto(false);
        RefreshServersBiz();
    }

    private void ExpandPhoto(bool expanded)
    {
        listPanel.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(previewPanel, expanded ? 0 : 1);
        Grid.SetColumnSpan(previewPanel, expanded ? 2 : 1);
        previewPanel.Margin = expanded ? default : new Thickness(12, 0, 0, 0);
        btnExpand.ToolTip = expanded ? AppText.PanoramaRestore : AppText.PanoramaExpand;
        AutomationProperties.SetName(btnExpand, (string)btnExpand.ToolTip);
        ((Wpf.Ui.Controls.SymbolIcon)btnExpand.Content).Symbol = expanded
            ? Wpf.Ui.Controls.SymbolRegular.FullScreenMinimize24 : Wpf.Ui.Controls.SymbolRegular.FullScreenMaximize24;
    }

    private void UpdatePreview()
    {
        var item = lstProfiles.SelectedItem as ProfileItemModel;
        var empty = lstProfiles.Items.Count == 0;
        emptyList.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        chooseProfile.Visibility = item == null ? Visibility.Visible : Visibility.Collapsed;
        (emptyList.Text, chooseProfile.Text) = AppText.PanoramaHints(empty, ViewModel?.FavoritesOnly == true, txtServerFilter.Text);
        if (_inTable || item == null)
        {
            card.Visibility = Visibility.Collapsed;
            ExpandPhoto(false);
            LoadPhoto(null);
            return;
        }

        card.Visibility = Visibility.Visible;
        var scene = ServerPanorama.Find(item.Remarks);
        var code = scene?.Code ?? ServerNameFormatter.ExitCountry(item.Remarks);
        profileTitle.Text = item.DisplayName;
        panorama.ToolTip = scene == null ? item.Remarks : $"{item.DisplayName}\n{AppText.PanoramaPhoto} · {scene.City}, {scene.Country}";
        AutomationProperties.SetName(panorama, (string)panorama.ToolTip);
        flag.Source = Converters.ServerFlagConverter.GetFlag(code);
        flag.Visibility = flag.Source == null ? Visibility.Collapsed : Visibility.Visible;
        country.Text = scene?.Country ?? code;
        location.Visibility = code == null ? Visibility.Collapsed : Visibility.Visible;
        groupName.ToolTip = groupName.Text = string.IsNullOrWhiteSpace(item.SubRemarks) ? "—" : item.SubRemarks;
        protocol.ToolTip = protocol.Text = ServerPanorama.Protocol(item);
        latency.Text = ServerPanorama.Latency(item.Delay);
        current.Visibility = item.IsActive ? Visibility.Visible : Visibility.Collapsed;
        btnSwitch.Visibility = item.IsActive ? Visibility.Collapsed : Visibility.Visible;
        LoadPhoto(scene);
    }

    private void ShowQuality(bool history)
    {
        if (ViewModel == null || Window.GetWindow(this) is not Window parent) return;
        new QualityWindow(ViewModel, history) { Owner = parent }.ShowDialog();
    }

    private void LoadPhoto(ServerPanorama? scene)
    {
        if (_photo == scene) return;
        _photo = scene;
        DisplayPhoto(scene, panorama, brandWatermark, () => _photo == scene);
    }

    internal static async void DisplayPhoto(ServerPanorama? scene, Image panorama, Image brandWatermark, Func<bool> current)
    {
        panorama.Source = null;
        brandWatermark.Visibility = scene == null ? Visibility.Visible : Visibility.Collapsed;
        if (scene == null) return;
        try
        {
            // Coalesce keyboard repeats. Never install a decoded image for a stale selection.
            await Task.Delay(60);
            if (!current()) return;
            var bitmap = await Task.Run(() =>
            {
                using var stream = typeof(ProfilesView).Assembly.GetManifestResourceStream(scene.ResourceName);
                if (stream == null) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            });
            if (!current()) return;
            panorama.Source = bitmap;
            if (bitmap == null) brandWatermark.Visibility = Visibility.Visible;
            if (SystemParameters.ClientAreaAnimation)
                panorama.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(165)));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        {
            if (current()) brandWatermark.Visibility = Visibility.Visible;
            Logging.SaveLog(_tag, ex);
        }
    }

    #region Event

    public async Task ShareServer(string url)
    {
        var img = QRCodeWindowsUtils.GetQRCode(url);
        var dialog = new QrcodeView()
        {
            imgQrcode = { Source = img },
            txtContent = { Text = url },
        };

        await DialogHost.Show(dialog, "RootDialog");
    }

    public void RefreshServersBiz()
    {
        UpdatePreview();
        if (lstProfiles.SelectedIndex >= 0)
        {
            lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, null);
        }
    }

    private void LstProfiles_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.SelectedProfiles = lstProfiles.SelectedItems.Cast<ProfileItemModel>().ToList();
        }
        UpdatePreview();
    }

    private void LstProfiles_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.Header = $" {e.Row.GetIndex() + 1}";
    }

    /// <summary>Double click connects to the server; its properties are in the right-click menu.</summary>
    /// <summary>
    /// Subscribed on the DataGrid itself: an implicit DataGridRow style with an EventSetter is
    /// overridden by the explicit RowStyle the theme sets, so the handler never reached the rows.
    /// The server is taken from the row under the click, not from SelectedProfile, which can lag.
    /// </summary>
    private void LstProfiles_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source)
        {
            return;
        }
        var row = FindAncestor<DataGridRow>(source);
        if (row?.Item is ProfileItemModel item && item.IndexId.IsNotEmpty())
        {
            Logging.SaveLog($"ProfilesView: double click on {item.Remarks}");
            _ = ViewModel?.SetDefaultServer(item.IndexId);
        }
    }

    private void LstProfiles_ColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGridColumnHeader colHeader || colHeader.TabIndex < 0 || colHeader.Column == null)
        {
            return;
        }

        if (colHeader.Column is IExNameColumn col)
        {
            ViewModel?.SortServer(col.ExName);
        }
    }

    private void menuSelectAll_Click(object sender, RoutedEventArgs e)
    {
        lstProfiles.SelectAll();
    }

    private void LstProfiles_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl))
        {
            switch (e.Key)
            {
                case Key.A:
                    menuSelectAll_Click(null, null);
                    break;

                case Key.C:
                    ViewModel?.Export2ShareUrlAsync(false);
                    break;

                case Key.D:
                    ViewModel?.EditServerAsync();
                    break;

                case Key.F:
                    ViewModel?.ShareServerAsync();
                    break;

                case Key.O:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Tcping);
                    break;

                case Key.R:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Realping);
                    break;

                case Key.T:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Speedtest);
                    break;

                case Key.E:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Mixedtest);
                    break;
            }
        }
        else
        {
            switch (e.Key)
            {
                case Key.Enter:
                    //case Key.Return:
                    ViewModel?.SetDefaultServer();
                    break;

                case Key.Delete:
                case Key.Back:
                    ViewModel?.RemoveServerAsync();
                    break;

                case Key.T:
                    ViewModel?.MoveServer(EMove.Top);
                    break;

                case Key.U:
                    ViewModel?.MoveServer(EMove.Up);
                    break;

                case Key.D:
                    ViewModel?.MoveServer(EMove.Down);
                    break;

                case Key.B:
                    ViewModel?.MoveServer(EMove.Bottom);
                    break;

                case Key.Escape:
                    ViewModel?.ServerSpeedtestStop();
                    break;
            }
        }
    }

    private void BtnAutofitColumnWidth_Click(object sender, RoutedEventArgs e)
    {
        AutofitColumnWidth();
    }

    private void AutofitColumnWidth()
    {
        if (!_inTable) return;
        try
        {
            foreach (var it in lstProfiles.Columns)
            {
                it.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void TxtServerFilter_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return)
        {
            ViewModel?.RefreshServers();
        }
    }

    #endregion Event

    #region UI

    private void RestoreUI()
    {
        try
        {
            // Saved widths and hidden columns are restored; the column order is the one in the XAML
            // (the server name first), so layouts saved by the upstream table don't reshuffle it.
            var lvColumnItem = _config.UiItem.MainColumnItem.OrderBy(t => t.Index).ToList();
            foreach (var item in lvColumnItem)
            {
                foreach (var item2 in lstProfiles.Columns)
                {
                    if (item2 is IExNameColumn named && named.ExName == item.Name)
                    {
                        if (item.Width < 0)
                        {
                            item2.Visibility = Visibility.Hidden;
                        }
                        else
                        {
                            // The name column now also holds the country badge; keep it readable.
                            item2.Width = item.Name == "Remarks" ? Math.Max(item.Width, 260) : item.Width;
                        }
                        if (item.Name.StartsWith("to", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.Visibility = _config.GuiItem.EnableStatistics ? Visibility.Visible : Visibility.Hidden;
                        }
                        if (item.Name.Equals("IpInfo", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.Visibility = _config.SpeedTestItem.IPAPIUrl.IsNotEmpty() && !_config.UiItem.HideColumnIpInfo ? Visibility.Visible : Visibility.Hidden;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void StorageUI()
    {
        if (!_inTable) return;
        try
        {
            List<ColumnItem> lvColumnItem = [];
            foreach (var item2 in lstProfiles.Columns)
            {
                if (item2 is not IExNameColumn named)
                {
                    continue;
                }
                lvColumnItem.Add(new()
                {
                    Name = named.ExName,
                    Width = (int)(item2.Visibility == Visibility.Visible ? item2.ActualWidth : -1),
                    Index = item2.DisplayIndex
                });
            }
            _config.UiItem.MainColumnItem = lvColumnItem;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    #endregion UI

    #region Drag and Drop

    private Point startPoint = new();
    private int startIndex = -1;
    private readonly string formatData = "ProfileItemModel";

    /// <summary>
    /// Helper to search up the VisualTree
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="current"></param>
    /// <returns></returns>
    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        do
        {
            if (current is T)
            {
                return (T)current;
            }
            // Text runs inside a cell are not visuals: VisualTreeHelper would throw for them.
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        while (current != null);
        return null;
    }

    private void LstProfiles_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Get current mouse position
        startPoint = e.GetPosition(null);
    }

    private void LstProfiles_MouseMove(object sender, MouseEventArgs e)
    {
        // Get the current mouse position
        var mousePos = e.GetPosition(null);
        var diff = startPoint - mousePos;

        if (e.LeftButton == MouseButtonState.Pressed &&
            (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                   Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance))
        {
            // Get the dragged Item
            if (sender is not DataGrid listView)
            {
                return;
            }

            var listViewItem = FindAncestor<DataGridRow>((DependencyObject)e.OriginalSource);
            if (listViewItem == null)
            {
                return;           // Abort
            }
            // Find the data behind the ListViewItem
            var item = (ProfileItemModel)listView.ItemContainerGenerator.ItemFromContainer(listViewItem);
            if (item == null)
            {
                return;                   // Abort
            }
            // Initialize the drag & drop operation
            startIndex = lstProfiles.SelectedIndex;
            DataObject dragData = new(formatData, item);
            DragDrop.DoDragDrop(listViewItem, dragData, DragDropEffects.Copy | DragDropEffects.Move);
        }
    }

    private void LstProfiles_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(formatData) || sender != e.Source)
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void LstProfiles_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(formatData) && sender == e.Source)
        {
            // Get the drop Item destination
            if (sender is not DataGrid listView)
            {
                return;
            }

            var listViewItem = FindAncestor<DataGridRow>((DependencyObject)e.OriginalSource);
            if (listViewItem == null)
            {
                // Abort
                e.Effects = DragDropEffects.None;
                return;
            }
            // Find the data behind the Item
            var item = (ProfileItemModel)listView.ItemContainerGenerator.ItemFromContainer(listViewItem);
            if (item == null)
            {
                return;
            }
            // Move item into observable collection
            // (this will be automatically reflected to lstView.ItemsSource)
            e.Effects = DragDropEffects.Move;

            ViewModel?.MoveServerTo(startIndex, item);

            startIndex = -1;
        }
    }

    #endregion Drag and Drop
}
