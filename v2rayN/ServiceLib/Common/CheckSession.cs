using System.Numerics;

namespace ServiceLib.Common;

public enum ServiceCheckMode { Standard, Economy, Manual }

internal enum CheckScope { None, Web, Video, Combined }
internal enum CheckFailure { None, Timeout, Dns, Http, Content, Incomplete, Transport, RateLimit, RetryLater, Challenge }
internal enum CheckEvent
{
    Started, Disconnected, Sleep, NetworkChanged, RouteLost, Restarting, Restarted, RestartFailed,
    Checked, CheckFailed, Switched, Native, Reverted, Empty, Standard, Economy, Manual, Held
}

internal sealed record CheckEpisode(DateTimeOffset Started, int Missing, CheckFailure Cause, bool Early,
    CheckEvent Decision = CheckEvent.Checked, int Rounds = 0, long? FirstDataMs = null, bool Resolved = false);

// Only fixed event codes, counts and times can enter the session history.
internal sealed class CheckSession
{
    internal readonly record struct Entry(DateTimeOffset At, CheckEvent Event, CheckScope Scope,
        int Passed, int Total, int Tested, int Members, CheckFailure Failure, CheckEpisode? Episode, bool Early);

    internal const int Limit = 50;
    private readonly Queue<Entry> _events = new();
    private long _bytes;
    internal long Bytes => Interlocked.Read(ref _bytes);
    internal void Received(int count) => Interlocked.Add(ref _bytes, count);

    internal void Record(CheckEvent action, ServiceBalancer.Group? group = null)
    {
        lock (_events)
        {
            if (_events.Count == Limit) _events.Dequeue();
            _events.Enqueue(new(DateTimeOffset.Now, action, group?.Scope ?? CheckScope.None,
                BitOperations.PopCount((uint)Math.Max(group?.LastScore ?? 0, 0)), group?.Targets.Length ?? 0,
                group?.Tested ?? 0, group?.Candidates.Length ?? 0,
                group?.Errors.FirstOrDefault(e => e != CheckFailure.None) ?? CheckFailure.None,
                group?.Episode, group?.Early == true));
        }
    }

    internal Entry[] Snapshot()
    {
        lock (_events) return _events.Reverse().ToArray();
    }
}
