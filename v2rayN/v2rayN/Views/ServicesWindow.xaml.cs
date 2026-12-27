using System.Windows.Controls;

namespace v2rayN.Views;

public partial class ServicesWindow
{
    private readonly Config _config = AppManager.Instance.Config;
    private readonly ServiceJournal _journal = ServiceJournal.Instance;
    private readonly CancellationTokenSource _closed = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private List<Card> _cards = [];
    private IReadOnlyList<ServiceDecision> _history = [];
    private List<SiteAutoFixPolicy.AddedRule> _automatic = [];

    public ServicesWindow()
    {
        InitializeComponent();
        LoadPins();
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _closed.Cancel();
            _closed.Dispose();
        };
    }

    private sealed record CardInfo(string Health, bool CanCheck, string Rule, string Route, string? Reason, string Details);

    private sealed class Card(ConnectionPreset preset) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public ConnectionPreset Preset { get; } = preset;
        public IReadOnlyList<ConnectionPreset> Choices => ConnectionPresets.Services;
        public CardInfo? Info { get; private set; }

        public void Update(CardInfo info)
        {
            if (info == Info) return;
            Info = info;
            PropertyChanged?.Invoke(this, new(nameof(Info)));
        }
    }

    private sealed record AutoRow(SiteAutoFixPolicy.AddedRule Rule)
    {
        public string Label => $"{Rule.Target}  ·  {AppText.ModeName(Rule.Mode)}";
    }

    private void LoadPins()
    {
        _cards = ServiceJournal.Pins(_config).Select(p => new Card(p)).ToList();
        Refresh();
        Cards.ItemsSource = _cards;
    }

    private async void PinChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: Card card, SelectedItem: ConnectionPreset next }
            || next == card.Preset || !_cards.Contains(card)) return;
        // Selecting another card's service swaps the two positions.
        _config.PinnedServiceIds = _cards.Select(c => c == card ? next.Id
            : c.Preset == next ? card.Preset.Id : c.Preset.Id).ToList();
        LoadPins();
        if (await ConfigHandler.SaveConfig(_config) != 0) ShowError(AppText.ServiceSaveError);
    }

    private static string SwitchText(ServiceDecision d)
        => $"{d.At:HH:mm:ss}   {AppText.ModeName(d.From)} → {AppText.ModeName(d.To)}";

    private static string Reason(ServiceDecision d)
        => d.To == EConnectionMode.Vpn ? AppText.ServiceFailed : AppText.ServiceRecovered;

    private string RuleText(ConnectionPreset preset)
    {
        var host = SiteCheckManager.ServiceProbeHost(preset);
        lock (ConnectionRulesManager.RulesLock)
        {
            var rule = SiteCheckManager.FindRule(_config.ConnectionRules, host);
            var mode = rule == null ? AppText.ServiceDefault : AppText.ModeName(rule.Mode);
            if (rule != null && rule.Mode != EConnectionMode.Block && _config.ConnectionRulesOverride is { } forced)
            {
                mode += $" ({AppText.ServiceOverride} · {AppText.ModeName(forced)})";
            }
            return $"{host}  ·  {mode}";
        }
    }

    private void Refresh()
    {
        var now = DateTime.Now;
        foreach (var card in _cards)
        {
            var state = _journal.Read(card.Preset.Id, now);
            var health = AppText.ServiceHealthName(state.Health);
            if (state.CheckDuration is { } elapsed)
            {
                health += "  ·  " + string.Format(AppText.ServiceCheckTime, Math.Ceiling(elapsed.TotalMilliseconds));
            }
            if (state.CheckedAt is { } at && state.Health != ServiceHealth.Checking) health += $"  ·  {at:HH:mm:ss}";
            var route = state.Route is { } mode ? $"{AppText.ModeName(mode)}  ·  {state.ConnectedAt:HH:mm:ss}" : AppText.ServiceUnknown;
            var reason = state.Decision is { } d ? $"{SwitchText(d)}  ·  {Reason(d)}" : null;
            card.Update(new(health, state.Health != ServiceHealth.Checking, RuleText(card.Preset), route, reason,
                AppText.ServiceProbeDetails(state.Probe)));
        }
        BatchSummary.Text = AppText.ServiceBatch(_journal.BatchHealth(_config, now));
        BatchSummary.Visibility = BatchSummary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CheckAll.IsEnabled = _cards.All(card => card.Info?.CanCheck == true);
        var decisions = _journal.Decisions();
        if (!_history.SequenceEqual(decisions))
        {
            _history = decisions;
            History.ItemsSource = decisions.Select(d => new
            {
                Title = $"{ConnectionPresets.Find(d.ServiceId)?.Name}  ·  {SwitchText(d)}",
                Detail = Reason(d) + "  ·  " + (d.CheckedAt is { } time
                    ? $"{AppText.ServiceHealthName(d.Result)} {time:HH:mm:ss}" : AppText.ServicePending),
            }).ToArray();
        }
        Empty.Visibility = decisions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var automatic = SiteAutoFixPolicy.AddedRules(_config);
        if (!_automatic.SequenceEqual(automatic))
        {
            _automatic = automatic;
            AutoRules.ItemsSource = automatic.Select(r => new AutoRow(r)).ToArray();
        }
        AutoSection.Visibility = automatic.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void CheckClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Card card }) return;
        await RunCheckAsync(card.Preset);
    }

    private async void CheckAllClicked(object sender, RoutedEventArgs e) => await RunCheckAsync(null);

    private async Task RunCheckAsync(ConnectionPreset? preset)
    {
        Error.Visibility = Visibility.Collapsed;
        try
        {
            var task = preset == null
                ? _journal.CheckPinnedAsync(_config, SiteCheckManager.CheckServiceAsync, _closed.Token)
                : _journal.CheckAsync(preset, SiteCheckManager.CheckServiceAsync, _closed.Token, _config);
            Refresh();
            await task;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(ServicesWindow), ex);
            ShowError(AppText.ServiceCheckError);
        }
        if (!_closed.IsCancellationRequested) Refresh();
    }

    private void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }

    private async void UndoClicked(object sender, RoutedEventArgs e) => await ReviewAsync(sender, false);
    private async void KeepClicked(object sender, RoutedEventArgs e) => await ReviewAsync(sender, true);

    private async Task ReviewAsync(object sender, bool keep)
    {
        if (sender is not FrameworkElement { DataContext: AutoRow row }) return;
        AutoRules.IsEnabled = false;
        Error.Visibility = Visibility.Collapsed;
        try
        {
            if (!await SiteAutoFixManager.Instance.ReviewAsync(_config, row.Rule, keep))
                ShowError(AppText.ServiceSaveError);
        }
        finally
        {
            AutoRules.IsEnabled = true;
            Refresh();
        }
    }
}
