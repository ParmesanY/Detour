namespace ServiceLib.Manager;

/// <summary>Session-only hold. A decision predating even a completed pause must be rechecked.</summary>
internal sealed class SwitchPause
{
    internal static SwitchPause Instance { get; } = new();
    internal readonly record struct State(long Revision, DateTimeOffset? Until, bool Game)
    {
        internal bool Held => Game || Until.HasValue;
    }

    private readonly object _gate = new();
    private State _state;
    internal event Action? Changed;
    internal State Current => Update(DateTimeOffset.UtcNow);
    internal string Caption => Current.Until is { } until
        ? string.Format(AppText.ResumeSwitches, until.ToLocalTime().ToString("HH:mm")) : AppText.PauseSwitches;

    internal void Toggle() => Update(DateTimeOffset.UtcNow, manual: Current.Until == null);

    internal State Update(DateTimeOffset now, bool? manual = null, bool? game = null)
    {
        State state;
        lock (_gate)
        {
            var until = manual == true ? now.AddMinutes(30)
                : manual == false || _state.Until <= now ? null : _state.Until;
            var playing = game ?? _state.Game;
            if (until == _state.Until && playing == _state.Game) return _state;
            state = _state = new(_state.Revision + 1, until, playing);
        }
        Changed?.Invoke();
        return state;
    }
}
