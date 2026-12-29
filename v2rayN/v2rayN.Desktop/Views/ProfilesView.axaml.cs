using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Controls.DataGridDragDrop;
using Avalonia.VisualTree;
using DialogHostAvalonia;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

public partial class ProfilesView : ReactiveUserControl<ProfilesViewModel>
{
    private static Config _config;
    private static readonly string _tag = "ProfilesView";
    private bool _isDndRegistered = false;

    public ProfilesView()
    {
        InitializeComponent();

        _config = AppManager.Instance.Config;

        menuSelectAll.Click += menuSelectAll_Click;
        txtServerFilter.KeyDown += TxtServerFilter_KeyDown;
        lstProfiles.KeyDown += LstProfiles_KeyDown;
        lstProfiles.SelectionChanged += lstProfiles_SelectionChanged;
        lstProfiles.SizeChanged += (_, e) =>
        {
            if (!_inTable && e.NewSize.Height < e.PreviousSize.Height && lstProfiles.SelectedItem is { } selected)
                lstProfiles.ScrollIntoView(selected, null);
        };
        lstProfiles.DoubleTapped += LstProfiles_DoubleTapped;
        lstProfiles.Sorting += LstProfiles_Sorting;
        SetupColumnHeaderContextMenu();
        _nameColumn = new DataGridTemplateColumn
        {
            CellTemplate = (IDataTemplate)Resources["NameTemplate"]!,
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            IsReadOnly = true,
        };
        _tableRowHeight = lstProfiles.RowHeight;
        btnLayout.Click += (_, _) =>
        {
            if (_inTable) StorageUI();
            SetTable(_config.UiItem.ShowServerTable = !_inTable);
        };
        btnExpand.Click += (_, _) => ExpandPhoto(listPanel.IsVisible);
        btnStar.Click += (_, _) => ViewModel?.ToggleFavorite();
        btnCompare.Click += (_, _) => ShowQuality(false);
        btnHistory.Click += (_, _) => ShowQuality(true);
        btnFavorites.Click += (_, _) => ViewModel?.ShowFavorites(!ViewModel.FavoritesOnly);
        SizeChanged += (_, e) =>
        {
            lstGroup.Width = e.NewSize.Width < 632 ? 130 : 180;
            txtServerFilter.Width = e.NewSize.Width < 745 ? 108 : 152;
        };
        previewPanel.SizeChanged += (_, e) =>
        {
            groupPane.IsVisible = e.NewSize.Width >= 500;
            profileTitle.FontSize = e.NewSize.Width < 460 || e.NewSize.Height < 205 ? 20 : 27;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || listPanel.IsVisible) return;
            ExpandPhoto(false);
            lstProfiles.Focus();
            e.Handled = true;
        };

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.ProfileItems, v => v.lstProfiles.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedProfile, v => v.lstProfiles.SelectedItem).DisposeWith(disposables);

            // this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.lstGroup.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedSub, v => v.lstGroup.SelectedItem).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ServerFilter, v => v.txtServerFilter.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.btnAddSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.btnEditSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.menuSubEdit).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.menuSubAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteSubCmd, v => v.menuSubDelete).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SetDefaultServerCmd, v => v.btnSwitch).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SelectedProfile.Delay, v => v.latency.Text,
                delay => ServerPanorama.Latency(delay)).DisposeWith(disposables);
            ViewModel.WhenAnyValue(vm => vm.IsFavorite).Subscribe(starred =>
            {
                btnStar.Content = starred ? "★" : "☆";
                btnStar.Foreground = starred ? Brushes.Gold : Brushes.White;
                var hint = starred ? AppText.PanoramaUnfavorite : AppText.PanoramaFavorite;
                ToolTip.SetTip(btnStar, hint);
                AutomationProperties.SetName(btnStar, hint);
            }).DisposeWith(disposables);
            ViewModel.WhenAnyValue(vm => vm.FavoritesOnly).Subscribe(only =>
            {
                btnFavorites.Content = only ? "★" : "☆";
                var hint = only ? AppText.PanoramaAll : AppText.PanoramaFavorites;
                ToolTip.SetTip(btnFavorites, hint);
                AutomationProperties.SetName(btnFavorites, hint);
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
            //this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.cmbMoveToGroup.ItemsSource).DisposeWith(disposables);
            //this.Bind(ViewModel, vm => vm.SelectedMoveToGroup, v => v.cmbMoveToGroup.SelectedItem).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.MoveTopCmd, v => v.menuMoveTop).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveUpCmd, v => v.menuMoveUp).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveDownCmd, v => v.menuMoveDown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveBottomCmd, v => v.menuMoveBottom).DisposeWith(disposables);

            //servers ping
            this.BindCommand(ViewModel, vm => vm.MixedTestServerCmd, v => v.menuMixedTestServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.TcpingServerCmd, v => v.menuTcpingServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RealPingServerCmd, v => v.menuRealPingServer).DisposeWith(disposables);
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

            if (_config.UiItem.EnableDragDropSort && !_isDndRegistered)
            {
                lstProfiles.CanUserReorderRows = true;
                lstProfiles.RowDragHandle = DataGridRowDragHandle.RowHeaderAndRow;
                lstProfiles.RowDragHandleVisible = _inTable;
                var rowDragDropOptions = new DataGridRowDragDropOptions()
                {
                    AllowedEffects = DragDropEffects.Move,
                    DragSelectedRows = true,
                    SuppressSelectionDragFromDragHandle = true,
                };
                lstProfiles.RowDragDropOptions = rowDragDropOptions;
                lstProfiles.RowDropHandler = new ProfileRowDropHandler(ViewModel);
                _isDndRegistered = true;
            }

            ViewModel.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var message = interaction.Input;
                var result = await UI.ShowYesNo(message);
                interaction.SetOutput(result == ButtonResult.Yes);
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
                var fileName = await UI.SaveFileDialog("");
                if (fileName.IsNullOrEmpty())
                {
                    interaction.SetOutput(false);
                    return;
                }
                await viewModel.Export2ClientConfigResult(fileName, profileItem);
                interaction.SetOutput(true);
            }).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(async interaction =>
            {
                var strData = interaction.Input;
                await AvaUtils.SetClipboardData(this, strData);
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
                Dispatcher.UIThread.Post(RefreshServersBiz, DispatcherPriority.Default);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.AdjustMainLvColWidthInteraction.RegisterHandler(interaction =>
            {
                //AutofitColumnWidth();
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

    private readonly DataGridTemplateColumn _nameColumn;
    private readonly Dictionary<DataGridColumn, bool> _tableColumns = [];
    private readonly double _tableRowHeight;
    private bool _inTable = true;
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
            // ProDataGrid reuses cell templates on virtualized rows. Keep the table column intact.
            if (table)
            {
                foreach (var (column, visible) in _tableColumns) column.IsVisible = visible;
                lstProfiles.Columns.Remove(_nameColumn);
                lstProfiles.FrozenColumnCount = _config.UiItem.FrozenColumnCount ?? 0;
            }
            else
            {
                lstProfiles.FrozenColumnCount = 0;
                foreach (var column in lstProfiles.Columns) _tableColumns[column] = column.IsVisible;
                lstProfiles.Columns.Add(_nameColumn);
                foreach (var column in _tableColumns.Keys) column.IsVisible = false;
            }
            _inTable = table;
        }
        lstProfiles.HeadersVisibility = table ? DataGridHeadersVisibility.All : DataGridHeadersVisibility.None;
        lstProfiles.GridLinesVisibility = table ? DataGridGridLinesVisibility.All : DataGridGridLinesVisibility.None;
        lstProfiles.RowHeight = table ? _tableRowHeight : 42;
        lstProfiles.CanUserResizeColumns = table;
        lstProfiles.HorizontalScrollBarVisibility = table ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        lstProfiles.ShowRowNumbers = table;
        lstProfiles.RowDragHandleVisible = table && _config.UiItem.EnableDragDropSort;
        lstProfiles.BorderThickness = table ? new Thickness(1) : default;
        btnLayout.Content = table ? AppText.PanoramaView : AppText.PanoramaTable;
        Grid.SetColumnSpan(listPanel, table ? 2 : 1);
        previewPanel.IsVisible = !table;
        ExpandPhoto(false);
        RefreshServersBiz();
    }

    private void ExpandPhoto(bool expanded)
    {
        listPanel.IsVisible = !expanded;
        Grid.SetColumn(previewPanel, expanded ? 0 : 1);
        Grid.SetColumnSpan(previewPanel, expanded ? 2 : 1);
        previewPanel.Margin = expanded ? default : new Thickness(10, 0, 0, 0);
        var hint = expanded ? AppText.PanoramaRestore : AppText.PanoramaExpand;
        ToolTip.SetTip(btnExpand, hint);
        AutomationProperties.SetName(btnExpand, hint);
    }

    private void UpdatePreview()
    {
        var item = lstProfiles.SelectedItem as ProfileItemModel;
        var empty = ViewModel?.ProfileItems.Count is null or 0;
        emptyList.IsVisible = empty;
        chooseProfile.IsVisible = item == null;
        (emptyList.Text, chooseProfile.Text) = AppText.PanoramaHints(empty, ViewModel?.FavoritesOnly == true, txtServerFilter.Text);
        if (_inTable || item == null)
        {
            card.IsVisible = false;
            ExpandPhoto(false);
            LoadPhoto(null);
            return;
        }
        card.IsVisible = true;
        var scene = ServerPanorama.Find(item.Remarks);
        var code = scene?.Code ?? ServerNameFormatter.ExitCountry(item.Remarks);
        profileTitle.Text = item.DisplayName;
        var caption = scene == null ? item.DisplayName : $"{item.DisplayName}\n{AppText.PanoramaPhoto} · {scene.City}, {scene.Country}";
        ToolTip.SetTip(panorama, caption);
        AutomationProperties.SetName(panorama, caption);
        ShowFlag(flag, code);
        country.Text = scene?.Country ?? code;
        country.IsVisible = code != null;
        groupName.Text = string.IsNullOrWhiteSpace(item.SubRemarks) ? "—" : item.SubRemarks;
        ToolTip.SetTip(groupName, groupName.Text);
        protocol.Text = ServerPanorama.Protocol(item);
        ToolTip.SetTip(protocol, protocol.Text);
        latency.Text = ServerPanorama.Latency(item.Delay);
        current.IsVisible = item.IsActive;
        btnSwitch.IsVisible = !item.IsActive;
        LoadPhoto(scene);
    }

    internal static void ShowFlag(Image flag, string? code)
    {
        if (flag.Tag as string == code) return;
        flag.Tag = code;
        var old = flag.Source as Bitmap;
        flag.Source = null;
        old?.Dispose();
        if (code != null)
        {
            var uri = new Uri($"avares://v2rayN/Assets/Flags/{code.ToLowerInvariant()}.png");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                flag.Source = new Bitmap(stream);
            }
        }
        flag.IsVisible = flag.Source != null;
    }

    private async void ShowQuality(bool history)
    {
        if (ViewModel == null || TopLevel.GetTopLevel(this) is not Window parent) return;
        await new QualityWindow(ViewModel, history).ShowDialog(parent);
    }

    private void LoadPhoto(ServerPanorama? scene)
    {
        if (_photo == scene) return;
        _photo = scene;
        DisplayPhoto(scene, panorama, brandWatermark, () => _photo == scene);
    }

    internal static async void DisplayPhoto(ServerPanorama? scene, Image panorama, Image brandWatermark, Func<bool> current)
    {
        var old = panorama.Source as Bitmap;
        panorama.Source = null;
        old?.Dispose();
        panorama.Opacity = 0;
        brandWatermark.IsVisible = scene == null;
        if (scene == null) return;
        try
        {
            await Task.Delay(60);
            if (!current()) return;
            var bitmap = await Task.Run(() =>
            {
                using var stream = typeof(ProfilesView).Assembly.GetManifestResourceStream(scene.ResourceName);
                return stream == null ? null : new Bitmap(stream);
            });
            if (!current())
            {
                bitmap?.Dispose();
                return;
            }
            panorama.Source = bitmap;
            panorama.Opacity = 1;
            brandWatermark.IsVisible = bitmap == null;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            if (current()) brandWatermark.IsVisible = true;
            Logging.SaveLog(_tag, ex);
        }
    }

    private async void LstProfiles_Sorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;

        if (ViewModel != null && e.Column?.Tag?.ToString() != null)
        {
            await ViewModel.SortServer(e.Column.Tag.ToString());
        }

        e.Handled = false;
    }

    #region Event

    public async Task ShareServer(string url)
    {
        if (url.IsNullOrEmpty())
        {
            return;
        }

        var dialog = new QrcodeView(url);
        await DialogHost.Show(dialog);
    }

    public void RefreshServersBiz()
    {
        UpdatePreview();
        if (lstProfiles.SelectedIndex >= 0)
        {
            lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, null);
        }
    }

    private void lstProfiles_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.SelectedProfiles = lstProfiles.SelectedItems.Cast<ProfileItemModel>().ToList();
        }
        UpdatePreview();
    }

    private void LstProfiles_DoubleTapped(object? sender, TappedEventArgs e)
    {
        var source = e.Source as Border;
        if (source?.Name == "HeaderBackground")
        {
            return;
        }

        if (_config.UiItem.DoubleClick2Activate)
        {
            ViewModel?.SetDefaultServer();
        }
        else
        {
            ViewModel?.EditServerAsync();
        }
    }

    //private void LstProfiles_ColumnHeader_Click(object? sender, RoutedEventArgs e)
    //{
    //    var colHeader = sender as DataGridColumnHeader;
    //    if (colHeader == null || colHeader.TabIndex < 0 || colHeader.Column == null)
    //    {
    //        return;
    //    }

    //    var colName = ((MyDGTextColumn)colHeader.Column).ExName;
    //    ViewModel?.SortServer(colName);
    //}

    private void menuSelectAll_Click(object? sender, RoutedEventArgs e)
    {
        lstProfiles.SelectAll();
    }

    private void LstProfiles_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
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

    private void AutofitColumnWidth()
    {
        try
        {
            //First scroll horizontally to the initial position to avoid the control crash bug
            if (lstProfiles.SelectedIndex >= 0)
            {
                lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, lstProfiles.Columns[0]);
            }
            else
            {
                var model = lstProfiles.ItemsSource.Cast<ProfileItemModel>();
                if (model.Any())
                {
                    lstProfiles.ScrollIntoView(model.First(), lstProfiles.Columns[0]);
                }
                else
                {
                    return;
                }
            }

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

    private void TxtServerFilter_KeyDown(object? sender, KeyEventArgs e)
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
            var lvColumnItem = _config.UiItem.MainColumnItem.OrderBy(t => t.Index).ToList();
            var displayIndex = 0;
            foreach (var item in lvColumnItem)
            {
                foreach (var item2 in lstProfiles.Columns)
                {
                    if (item2.Tag == null)
                    {
                        continue;
                    }
                    if (item2.Tag.Equals(item.Name))
                    {
                        if (item.Width < 0)
                        {
                            item2.IsVisible = false;
                        }
                        else
                        {
                            item2.Width = new DataGridLength(item.Width, DataGridLengthUnitType.Pixel);
                            item2.DisplayIndex = displayIndex++;
                        }
                        if (item.Name.StartsWith("to", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.IsVisible = _config.GuiItem.EnableStatistics;
                        }
                        if (item.Name.Equals("IpInfo", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.IsVisible = _config.SpeedTestItem.IPAPIUrl.IsNotEmpty() && !_config.UiItem.HideColumnIpInfo;
                        }
                    }
                }
            }
            lstProfiles.FrozenColumnCount = _config.UiItem.FrozenColumnCount ?? 0;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private async void CopyIpInfo_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is MenuItem { CommandParameter: string text } && !text.IsNullOrEmpty())
            {
                await AvaUtils.SetClipboardData(this, text);
            }
        }
        catch
        {
            // Ignore
        }
    }

    private void StorageUI()
    {
        if (!_inTable) return;
        try
        {
            _config.UiItem.FrozenColumnCount = lstProfiles.FrozenColumnCount;
            List<ColumnItem> lvColumnItem = [];
            foreach (var item2 in lstProfiles.Columns)
            {
                if (item2.Tag == null)
                {
                    continue;
                }
                lvColumnItem.Add(new()
                {
                    Name = (string)item2.Tag,
                    Width = (int)(item2.IsVisible == true ? item2.ActualWidth : -1),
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

    private void SetupColumnHeaderContextMenu()
    {
        lstProfiles.AddHandler(PointerPressedEvent, (sender, e) =>
        {
            if (e.GetCurrentPoint(lstProfiles).Properties.IsRightButtonPressed)
            {
                var header = (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>();
                if (header?.OwningColumn != null)
                {
                    e.Handled = true;
                    ShowColumnHeaderContextMenu(header, header.OwningColumn);
                }
            }
        }, RoutingStrategies.Tunnel);
    }

    private void ShowColumnHeaderContextMenu(DataGridColumnHeader header, DataGridColumn column)
    {
        var menu = new ContextMenu();
        var colTitle = column.Header?.ToString() ?? string.Empty;

        var visibleColumns = lstProfiles.Columns
            .Where(c => c.IsVisible)
            .OrderBy(c => c.DisplayIndex < 0 ? int.MaxValue : c.DisplayIndex)
            
            .ToList();
        var targetIndex = visibleColumns.IndexOf(column);
        var targetCount = targetIndex >= 0 ? targetIndex + 1 : 0;

        var autofitColumnWidthColumn = new MenuItem
        {
            Header = ResUI.menuProfileAutofitColumnWidth,
        };
        autofitColumnWidthColumn.Click += (s, ev) =>
        {
            AutofitColumnWidth();
        };

        var hideColumn = new MenuItem
        {
            Header = ResUI.menuHideThisColumn,
            IsEnabled = column.IsVisible,
        };
        hideColumn.Click += (s, ev) =>
        {
            column.IsVisible = false;
        };

        var showColumns = new MenuItem
        {
            Header = ResUI.menuShowColumns,
        };
        var dgColumnLst = lstProfiles.Columns.OrderBy(c => c.DisplayIndex < 0 ? int.MaxValue : c.DisplayIndex).ToList();
        foreach (var col in dgColumnLst)
        {
            var columnItem = new MenuItem
            {
                Header = col.Header,
                IsChecked = col.IsVisible,
                IsEnabled = col.CanUserHide,
                Padding = new Thickness(6, 2),
                StaysOpenOnClick = true,
                ToggleType = MenuItemToggleType.CheckBox,
            };
            columnItem.Click += (_, _) => col.IsVisible = columnItem.IsChecked;
            showColumns.Items.Add(columnItem);
        }

        var freezeToHereStr = ResUI.menuFreezeToThisColumn;
        if (!string.IsNullOrEmpty(colTitle))
        {
            freezeToHereStr += $" ({colTitle})";
        }
        var freezeToHere = new MenuItem
        {
            Header = freezeToHereStr,
            IsEnabled = targetCount > 0,
        };
        freezeToHere.Click += (s, ev) =>
        {
            lstProfiles.FrozenColumnCount = targetCount;
        };

        var unfreezeAll = new MenuItem
        {
            Header = ResUI.menuUnfreezeAllColumns,
            IsEnabled = lstProfiles.FrozenColumnCount > 0,
        };
        unfreezeAll.Click += (s, ev) =>
        {
            lstProfiles.FrozenColumnCount = 0;
        };

        var statusItemStr = string.Format(ResUI.menuCurrentlyFrozenColumns, lstProfiles.FrozenColumnCount);
        var statusItem = new MenuItem
        {
            Header = statusItemStr,
            IsEnabled = false,
        };

        menu.Items.Add(autofitColumnWidthColumn);
        menu.Items.Add(new Separator());
        menu.Items.Add(hideColumn);
        menu.Items.Add(showColumns);
        menu.Items.Add(new Separator());
        menu.Items.Add(freezeToHere);
        menu.Items.Add(unfreezeAll);
        menu.Items.Add(new Separator());
        menu.Items.Add(statusItem);

        header.ContextMenu = menu;
        menu.Open(header);
    }

    #endregion UI

    private sealed class ProfileRowDropHandler(ProfilesViewModel viewModel) : IDataGridRowDropHandler
    {
        private readonly DataGridRowReorderHandler _reorderHandler = new();

        public bool Validate(DataGridRowDropEventArgs args)
        {
            ArgumentNullException.ThrowIfNull(args);
            return _reorderHandler.Validate(args);
        }

        public bool Execute(DataGridRowDropEventArgs args)
        {
            ArgumentNullException.ThrowIfNull(args);

            if (!_reorderHandler.Execute(args))
            {
                return false;
            }

            if (viewModel?.ProfileItems != null)
            {
                for (var index = 0; index < viewModel.ProfileItems.Count; index++)
                {
                    var item = viewModel.ProfileItems[index];
                    var sort = (index + 1) * 10;
                    item.Sort = sort;
                    ProfileExManager.Instance.SetSort(item.IndexId, sort);
                }
            }

            return true;
        }
    }
}
