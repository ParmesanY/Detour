namespace ServiceLib.Manager;

/// <summary>Session-only hold. A decision predating even a completed pause must be rechecked.</summary>
internal sealed class SwitchPause
{
    internal static SwitchPause Instance { get; } = new() { Recheck = ct => StallWatchManager.Instance.RecheckAsync(ct) };
    internal Func<CancellationToken, Task<bool>>? Recheck { get; init; }
    internal readonly record struct State(long Revision, DateTimeOffset? Until, bool Game, AppHold? App = null)
    {
        internal bool Held => Game || Until.HasValue;
        internal bool ProfileHeld => Held || App != null;
        internal bool Holds(CheckScope scope) => Held || App?.Route.Affects(scope) == true;
        internal bool HoldsSelector(string? tag) => Held || App != null && (tag == null || App.Route.Affects(tag));
    }

    internal sealed record AppHold(int Number, AppRoute Route);

    private readonly object _gate = new();
    private State _state;
    internal event Action? Changed;
    internal State Current => Update(DateTimeOffset.UtcNow);
    internal bool HasApp { get { lock (_gate) return _state.App != null; } }
    internal string Caption => Current.Until is { } until
        ? string.Format(AppText.ResumeSwitches, until.ToLocalTime().ToString("HH:mm")) : AppText.PauseSwitches;

    internal void Toggle() => Update(DateTimeOffset.UtcNow, manual: Current.Until == null);

    internal async Task WaitForReleaseAsync()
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
                if (state.Until is { } until)
                    await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, (until - DateTimeOffset.UtcNow).TotalMilliseconds))));
                else
                    await changed.Task;
            }
            finally { Changed -= Signal; }
        }
    }

    internal Func<bool> CaptureProfileGuard()
    {
        var state = Current;
        return () => !state.ProfileHeld && state == Current;
    }

    // An app may have opened a shared route while the reserve was being tested.
    internal async Task<bool> ConfirmAsync(CancellationToken token)
    {
        var state = Current;
        if (state.Held) return false;
        if (state.App == null || Recheck == null) return true;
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
            state = _state = new(_state.Revision + 1, until, playing, _state.App);
        }
        Changed?.Invoke();
        return state;
    }

    internal void Protect(AppHold? app)
    {
        lock (_gate)
        {
            if (_state.App == app) return;
            _state = _state with { Revision = _state.Revision + 1, App = app };
        }
        Changed?.Invoke();
    }
}
