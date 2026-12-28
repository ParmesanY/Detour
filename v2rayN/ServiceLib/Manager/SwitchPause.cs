namespace ServiceLib.Manager;

/// <summary>Session-only hold. A decision predating even a completed pause must be rechecked.</summary>
internal sealed class SwitchPause
{
    internal static SwitchPause Instance { get; } = new() { Recheck = ct => StallWatchManager.Instance.RecheckAsync(ct) };
    internal Func<CancellationToken, Task<bool>>? Recheck { get; init; }
    internal readonly record struct State(long Revision, DateTimeOffset? Until, bool Game, AppHold[] Apps)
    {
        internal bool Held => Game || Until.HasValue;
        internal bool HasApp => Apps is { Length: > 0 };
        internal bool ProfileHeld => Held || HasApp;
        internal bool Holds(CheckScope scope) => Held || HasApp && Apps.Any(a => a.Route.Affects(scope));
        internal bool HoldsSelector(string? tag) => Held || HasApp && (tag == null || Apps.Any(a => a.Route.Affects(tag)));
    }

    internal sealed record AppHold(int Number, AppRoute Route);

    private readonly object _gate = new();
    private State _state = new(0, null, false, []);
    internal event Action? Changed;
    internal State Current => Update(DateTimeOffset.UtcNow);
    internal bool HasApp { get { lock (_gate) return _state.HasApp; } }
    internal string Caption => Current.Until is { } until
        ? string.Format(AppText.ResumeSwitches, until.ToLocalTime().ToString("HH:mm")) : AppText.PauseSwitches;

    internal void Toggle() => Update(DateTimeOffset.UtcNow, manual: Current.Until == null);

    internal async Task WaitForReleaseAsync(CancellationToken token = default)
    {
        while (Current.ProfileHeld)
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Signal() => changed.TrySetResult();
            Changed += Signal;
            try
            {
                var state = Current;
                if (!state.ProfileHeld) return;
                var timeout = state.Until is { } until
                    ? TimeSpan.FromMilliseconds(Math.Max(1, (until - DateTimeOffset.UtcNow).TotalMilliseconds))
                    : Timeout.InfiniteTimeSpan;
                await changed.Task.WaitAsync(timeout, token);
            }
            catch (TimeoutException) { }
            finally { Changed -= Signal; }
        }
    }

    internal Func<bool> CaptureProfileGuard()
    {
        var state = Current;
        return () => !state.ProfileHeld && state == Current;
    }

    // An app may have opened a shared route while the reserve was being tested.
    internal async Task<bool> ConfirmAsync(CancellationToken token, bool recheckApp = false)
    {
        var state = Current;
        if (state.Held) return false;
        if (!recheckApp && !state.HasApp) return true;
        if (Recheck == null) return !recheckApp;
        return await Recheck(token).ConfigureAwait(false) && state == Current;
    }

    internal State Update(DateTimeOffset now, bool? manual = null, bool? game = null)
    {
        State state;
        lock (_gate)
        {
            var until = manual == true ? now.AddMinutes(30)
                : manual == false || _state.Until <= now ? null : _state.Until;
            var playing = game ?? _state.Game;
            if (until == _state.Until && playing == _state.Game) return _state;
            state = _state = new(_state.Revision + 1, until, playing, _state.Apps);
        }
        Changed?.Invoke();
        return state;
    }

    internal void SetApps(AppHold[] apps)
    {
        lock (_gate)
        {
            if (_state.Apps.SequenceEqual(apps)) return;
            _state = _state with { Revision = _state.Revision + 1, Apps = apps };
        }
        Changed?.Invoke();
    }
}
