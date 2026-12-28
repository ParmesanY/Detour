namespace ServiceLib.ViewModels;

public partial class ConnectionRulesViewModel
{
    private readonly Func<Func<bool>, Task<bool>>? _reloadAfterSession;
    private CancellationTokenSource? _pending;
    [Reactive] public partial bool CanDefer { get; set; }
    [Reactive] public partial bool WaitingForSession { get; set; }
    [Reactive] public partial string ProtectionWarning { get; set; } = "";
    [Reactive] public partial string SaveCaption { get; set; } = AppText.RulesSave;
    public ReactiveCommand<RxVoid, RxVoid> DeferCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> CancelDeferredCmd { get; private set; } = null!;

    private void InitDeferred()
    {
        DeferCmd = ReactiveCommand.CreateFromTask(ApplyLaterAsync, this.WhenAnyValue(x => x.CanDefer));
        CancelDeferredCmd = ReactiveCommand.Create(() =>
        {
            if (CancelDeferred()) StatusText = AppText.RulesWaitCancelled;
        });
        SwitchPause.Instance.Changed += () => RxSchedulers.MainThreadScheduler.Schedule(RefreshDeferred);
    }

    private void RefreshDeferred()
    {
        var held = SwitchPause.Instance.Current.ProfileHeld;
        WaitingForSession = _pending != null;
        SaveCaption = held ? AppText.RulesApplyNow : AppText.RulesSave;
        CanDefer = held && IsDirty && !WaitingForSession && CoreManager.Instance.ChecksConnected && _reloadAfterSession != null;
        ProtectionWarning = WaitingForSession ? AppText.RulesWaiting
            : held && (IsDirty || CanUndo) ? AppText.PreviewProtected : "";
    }

    private bool CancelDeferred()
    {
        if (_pending is not { } pending) return false;
        _pending = null;
        pending.Cancel();
        RefreshDeferred();
        return true;
    }

    private async Task ApplyLaterAsync()
    {
        var pause = SwitchPause.Instance;
        if (_pending != null || _reloadAfterSession == null || !pause.Current.ProfileHeld || ReadEdit() is not { } edit) return;
        var editor = (RulesText, OverrideMode);
        var generation = NetworkResumeManager.Instance.NetworkGeneration;
        bool Connected() => CoreManager.Instance.ChecksConnected && !KillSwitchManager.Instance.IsEngaged
            && generation == NetworkResumeManager.Instance.NetworkGeneration;
        using var pending = new CancellationTokenSource();
        _pending = pending;
        StatusText = "";
        HasErrors = false;
        RefreshDeferred();
        try
        {
            while (true)
            {
                await pause.WaitForReleaseAsync(pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                var released = pause.CaptureProfileGuard();
                bool Ready() => !pending.IsCancellationRequested && Connected() && released();
                if (Ready() && edit.Current(_config) && await ConfigHandler.SaveConfig(_config, edit, Ready) == 0) break;
                pending.Token.ThrowIfCancellationRequested();
                if (!Connected() || !edit.Current(_config))
                {
                    await ShowConflictAsync();
                    return;
                }
                if (!released()) continue;
                FailSave();
                return;
            }

            _pending = null;
            if (edit.Changed) _undo = edit;
            RefreshAfterWrite(editor);
            StatusText = AppText.RulesStored;
            // Another hold can begin between the write and the coalesced core restart.
            while (edit.Changed && Connected() && edit.Current(_config, applied: true))
            {
                await pause.WaitForReleaseAsync();
                var released = pause.CaptureProfileGuard();
                if (await _reloadAfterSession(() => Connected() && released() && edit.Current(_config, applied: true)))
                {
                    if (!IsDirty && _undo == edit) StatusText = AppText.RulesSaved;
                    break;
                }
                if (released()) break;
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logging.SaveLog($"Deferred rules: {ex.GetType().Name}");
            FailSave();
        }
        finally
        {
            if (_pending == pending) _pending = null;
            RefreshDeferred();
        }
    }

    private async Task ShowConflictAsync()
    {
        var live = _config.RuleDraft();
        _savedText = ConnectionRulesManager.ToText(live);
        _savedMode = live.ConnectionRulesOverride?.ToString() ?? "";
        _undo = null;
        UpdateDirty();
        HasErrors = true;
        StatusText = AppText.RulesConflict;
        if (RulePreview.Query.Parse(PreviewAddress, PreviewApp, PreviewUdp) != null)
            await PreviewAsync();
        else
        {
            var draft = Draft(live, out _);
            PreviewText = string.Format(AppText.RulesComparison, live.ConnectionRules.Count, draft.ConnectionRules.Count);
        }
    }
}
