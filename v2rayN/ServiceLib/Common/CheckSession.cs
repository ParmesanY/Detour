using System.Numerics;

namespace ServiceLib.Common;

public enum ServiceCheckMode { Standard, Economy, Manual }

internal enum CheckScope { None, Web, Video, Combined }
internal enum CheckFailure { None, Timeout, Dns, Http, Content, Incomplete, Transport, RateLimit, RetryLater, Challenge }
internal enum CheckEvent
{
    Started, Disconnected, Sleep, NetworkChanged, RouteLost, Restarting, Restarted, RestartFailed,
    Checked, CheckFailed, Switched, Native, Reverted, Empty, Standard, Economy, Manual, Held,
    Protected, Released, AppExited, AppReceived, PathReceived, NewFlowReceived, AppCheckOnly, AppRecovery, AppRecheckFailed, AppProbeRetry,
    NoInterface, WaitingAddress, ProbeUnavailable, RecheckPending, RouteWorking, RecoveryHeld, RecoveryRequested
}

internal sealed record CheckEpisode(DateTimeOffset Started, int Missing, CheckFailure Cause, bool Early,
    CheckEvent Decision = CheckEvent.Checked, int Rounds = 0, long? FirstDataMs = null, bool Resolved = false);

// Only fixed event codes, built-in service IDs, counts and times can enter the session history.
internal sealed class CheckSession
{
    internal readonly record struct Entry(DateTimeOffset At, CheckEvent Event, CheckScope Scope,
        int Passed, int Total, int Tested, int Members, CheckFailure Failure, CheckEpisode? Episode, bool Early, int App, long Sequence,
        long Tick, long ElapsedMs, CheckEvent Outcome, string? ServiceId, bool Media, long Attempt);

    internal const int Limit = 50;
    private readonly Queue<Entry> _events = new();
    private long _sequence;
    private long _bytes;
    private int _skipped;
    internal int Skipped => Volatile.Read(ref _skipped);
    internal void SkippedLastTarget() => Interlocked.Increment(ref _skipped);
    internal long Bytes => Interlocked.Read(ref _bytes);
    internal void Received(int count) => Interlocked.Add(ref _bytes, count);

    internal void Record(CheckEvent action, ServiceBalancer.Group? group = null, int app = 0,
        CheckScope scope = CheckScope.None, long elapsedMs = -1, Entry? receiptFor = null)
    {
        lock (_events)
        {
            if (_events.Count == Limit) _events.Dequeue();
            var request = group?.Request;
            var service = request?.ServiceId ?? receiptFor?.ServiceId;
            if (service != null && !ConnectionPresets.Services.Any(p => p.Id == service)) service = null;
            var sequence = ++_sequence;
            if (request != null && request.Attempt == 0) request.Attempt = sequence;
            _events.Enqueue(new(DateTimeOffset.Now, action, group?.Scope ?? scope,
                BitOperations.PopCount((uint)Math.Max(group?.LastScore ?? 0, 0)), group?.Targets.Length ?? 0,
                group?.Tested ?? 0, group?.Candidates.Length ?? 0,
                group?.Errors.FirstOrDefault(e => e != CheckFailure.None) ?? CheckFailure.None,
                group?.Episode, group?.Early == true, app, sequence, Environment.TickCount64, elapsedMs,
                action == CheckEvent.Checked && request != null ? request.Outcome : action,
                service, request?.Media ?? receiptFor?.Media ?? false, request?.Attempt ?? receiptFor?.Attempt ?? 0));
        }
    }

    internal Entry[] Snapshot()
    {
        lock (_events) return _events.Reverse().ToArray();
    }
}
