namespace ServiceLib.ViewModels;

public partial class ConnectionRulesViewModel
{
    [Reactive] public partial string PreviewAddress { get; set; } = "";
    [Reactive] public partial string PreviewApp { get; set; } = "";
    [Reactive] public partial bool PreviewUdp { get; set; }
    [Reactive] public partial string PreviewText { get; set; } = "";
    [Reactive] public partial string EditorWarning { get; set; } = "";
    [Reactive] public partial bool CanUndo { get; set; }
    public ReactiveCommand<RxVoid, RxVoid> PreviewCmd { get; private set; }
    public ReactiveCommand<RxVoid, RxVoid> UndoCmd { get; private set; }

    private string _savedMode = "";
    private int _previewRevision;
    private RuleEdit? _undo;
    private Config? _preset;

    private void InitPreview()
    {
        PreviewCmd = ReactiveCommand.CreateFromTask(PreviewAsync);
        UndoCmd = ReactiveCommand.CreateFromTask(UndoAsync, this.WhenAnyValue(x => x.CanUndo));
        this.WhenAnyValue(x => x.RulesText, x => x.OverrideMode, (text, mode) => (text, mode))
            .Subscribe(_ =>
            {
                if (CancelDeferred()) StatusText = AppText.RulesWaitCancelled;
                UpdateDirty();
            });
        this.WhenAnyValue(x => x.PreviewAddress, x => x.PreviewApp, x => x.PreviewUdp,
            (address, app, udp) => (address, app, udp)).Subscribe(_ => ClearPreview());
    }

    private void ClearPreview()
    {
        _previewRevision++;
        PreviewText = "";
    }

    private void UpdateDirty()
    {
        ClearPreview();
        IsDirty = _preset != null || RulesText != _savedText || OverrideMode != _savedMode;
        CanUndo = !IsDirty && _undo != null;
        RefreshDeferred();
        EditorWarning = "";
        if (!IsDirty) return;

        var warnings = new List<string>();
        var draft = new Config();
        if (ConnectionRulesManager.ReplaceFromText(draft, RulesText).Count == 0)
        {
            var enabled = draft.ConnectionRules.Where(r => r.Enabled).Select(r => (r.Target, r.Mode)).ToHashSet();
            lock (ConnectionRulesManager.RulesLock)
            {
                var old = (_config.ConnectionRules ?? []).Where(r => r.Enabled).Select(r => (r.Target, r.Mode)).ToHashSet();
                if (OverrideMode is nameof(EConnectionMode.Direct) or nameof(EConnectionMode.Zapret) && OverrideMode != _savedMode ||
                    enabled.Except(old).Any(rule => rule.Mode is EConnectionMode.Direct or EConnectionMode.Zapret))
                    warnings.Add(AppText.PreviewDirect);
                if (old.Except(enabled).Any(r => r.Mode == EConnectionMode.Block))
                    warnings.Add(AppText.PreviewUnblocked);
            }
        }
        EditorWarning = string.Join(" ", warnings);
    }

    private Config Draft(Config before, out List<string> errors, List<int>? lines = null)
    {
        var draft = before.RuleDraft();
        if (_preset != null) draft.ConnectionRules = _preset.ConnectionRules;
        draft.ConnectionRulesOverride = Enum.TryParse<EConnectionMode>(OverrideMode, out var mode) ? mode : null;
        errors = ConnectionRulesManager.ReplaceFromText(draft, RulesText, lines);
        return draft;
    }

    public Task PreviewServiceAsync(string host)
    {
        PreviewAddress = host;
        PreviewApp = "";
        PreviewUdp = false;
        return PreviewAsync();
    }

    private async Task PreviewAsync()
    {
        var revision = ++_previewRevision;
        try
        {
            var query = RulePreview.Query.Parse(PreviewAddress, PreviewApp, PreviewUdp);
            if (query == null)
            {
                PreviewText = AppText.PreviewInvalid;
                return;
            }
            var before = _config.RuleDraft();
            var lines = new List<int>();
            var draft = Draft(before, out var errors, lines);
            if (errors.Count != 0)
            {
                PreviewText = string.Join(Environment.NewLine, errors);
                return;
            }
            var description = await RulePreview.CompareAsync(before, draft, query, lines);
            if (revision == _previewRevision)
                PreviewText = RuleEdit.Snapshot.Read(before) == RuleEdit.Snapshot.Read(_config) && before.IndexId == _config.IndexId
                    ? description : AppText.RulesStale;
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"Rule preview: {ex.GetType().Name}");
            if (revision == _previewRevision) PreviewText = AppText.PreviewUnavailable;
        }
    }

    private async Task<bool> CommitAsync(RuleEdit edit)
    {
        if (!await edit.ApplyAsync(_config))
        {
            FailSave();
            return false;
        }
        if (edit.Changed) _undo = edit;
        return true;
    }

    private async Task UndoAsync()
    {
        var editor = (RulesText, OverrideMode);
        if (IsDirty || _undo == null || !await _undo.ApplyAsync(_config, undo: true))
        {
            FailSave();
            return;
        }
        _undo = null;
        RefreshAfterWrite(editor);
        StatusText = AppText.RulesUndone;
        AppEvents.CoreReloadRequested.Publish();
    }

    private void FailSave()
    {
        HasErrors = true;
        StatusText = AppText.RulesStale;
    }
}
