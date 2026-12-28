using System.Numerics;

namespace ServiceLib.Manager;

internal static class CheckReport
{
    internal static (string Port, string Route, string App) Timing(ConnectionProgress? current)
    {
        if (current == null) return ("—", "—", "—");
        var times = current.Times;
        static string Show(long ms, bool available = true) => ms >= 0 ? string.Format(AppText.TimingMs, ms)
            : available ? AppText.TimingPending : "—";
        return (Show(times.PortMs, current.SocksPort > 0), Show(times.RouteMs), Show(times.AppMs, current.Tun));
    }

    internal static string Summary(ServiceBalancer.Group group)
    {
        var score = group.LastScore;
        if (score == ServiceBalancer.Group.MonitorLost) return AppText.StepMonitorLost;
        if (group.Checking || score < 0 && !group.Manual) return AppText.StepLooking;
        if (score < 0) return AppText.ChecksNotRun;
        if (score == 0 && group.DeferredMask == group.FullScore) return AppText.ChecksDeferred;
        if (score == 0 && group.Tested < group.Candidates.Length) return AppText.ChecksIncomplete;
        return string.Format(AppText.ChecksPassed, BitOperations.PopCount((uint)score), group.Targets.Length);
    }

    private static string Nodes(int tested, int total, int passed) => tested == 0 && passed > 0
        ? string.Format(AppText.ChecksUnknownNode, total) : string.Format(AppText.ChecksNodes, tested, total);

    internal static string Details(ServiceBalancer.Group group)
    {
        var nodes = Nodes(group.Tested, group.Candidates.Length, group.LastScore);
        var last = group.LastSuccess?.ToLocalTime().ToString("HH:mm:ss") ?? "—";
        var next = !group.Manual && group.NextCheck is { } time
            ? Environment.NewLine + string.Format(AppText.ChecksNext, time.ToLocalTime().ToString("HH:mm:ss")) : "";
        return $"{nodes}  ·  {AppText.ChecksLast} {last}{next}";
    }

    private static string? TargetName(CheckScope scope, int i)
    {
        var targets = scope == CheckScope.Video ? ServiceBalancer.Video : ServiceBalancer.General;
        return i < targets.Length ? targets[i].Name : ServiceBalancer.Video.ElementAtOrDefault(i - targets.Length)?.Name;
    }

    internal static string Problems(ServiceBalancer.Group group)
    {
        if (group.Checking || group.LastScore < 0) return "";
        // Use the built-in service labels only. Never include a tag, URL or exception text.
        var errors = group.Errors;
        var problems = new List<string>();
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < errors.Length && i < group.Targets.Length; i++)
        {
            var wait = group.Deferred(i, now);
            if (errors[i] == CheckFailure.None && wait == null || TargetName(group.Scope, i) is not { } target) continue;
            var after = wait == null ? "" : " · " + string.Format(AppText.ChecksAfter, wait.Until.ToLocalTime().ToString("HH:mm:ss"));
            problems.Add($"{target} — {AppText.CheckReason(wait?.Reason ?? errors[i])}{after}");
        }
        if (group.BlockedFallback && group.LastScore == 0 && group.DeferredMask != group.FullScore) problems.Add(AppText.StepBlocked);
        return string.Join(Environment.NewLine, problems);
    }

    internal static string ActionText(CheckEpisode episode)
    {
        var action = episode.Decision == CheckEvent.Checked ? AppText.ChecksKept : AppText.CheckAction(episode.Decision);
        if (episode.FirstDataMs is { } ms)
            action += " · " + string.Format(AppText.ChecksFirstData, (ms / 1000d).ToString("0.###"));
        return action;
    }

    private static string Outcome(CheckEpisode episode, CheckScope scope)
    {
        var parts = new List<string>();
        if (episode.Early) parts.Add(AppText.ChecksEarly);
        var names = Enumerable.Range(0, 5).Where(i => (episode.Missing & 1 << i) != 0).Select(i => TargetName(scope, i));
        var issue = string.Join(", ", names);
        if (episode.Cause != CheckFailure.None) issue += " — " + AppText.CheckReason(episode.Cause);
        parts.Add(issue);
        parts.Add(ActionText(episode));
        if (episode.Rounds > 1) parts.Add(string.Format(AppText.ChecksRounds, episode.Rounds));
        if (episode.Resolved) parts.Add(AppText.ChecksRestored);
        return string.Join(" · ", parts);
    }

    internal static string PathResult(AppSessions.Row row, CheckScope scope)
    {
        if (!row.Results.TryGetValue(scope, out var result)) return "";
        var check = result.Check;
        var probe = check.Outcome switch
        {
            CheckEvent.Checked => AppText.ChecksKept,
            CheckEvent.AppCheckOnly => AppText.ChecksOnly,
            _ => AppText.CheckAction(check.Outcome)
        };
        if (check.Event != CheckEvent.CheckFailed && check.Total > 0)
            probe += " · " + string.Format(AppText.ProbeReply, check.Passed, check.Total);
        if (check.ElapsedMs >= 0) probe += " · " + string.Format(AppText.TimingMs, check.ElapsedMs);
        var data = !result.Attributed || row.Ambiguous || !row.Scopes.Contains(scope) ? AppText.PathUncertain
            : result.DataMs is not { } ms ? AppText.PathWaiting
            : AppText.CheckAction(result.NewFlow ? CheckEvent.NewFlowReceived : CheckEvent.PathReceived)
                + " · " + string.Format(AppText.PathDelay, ms);
        return $"{check.At:HH:mm:ss}   {probe}{Environment.NewLine}{data}";
    }

    internal static string ServiceHistory(IReadOnlyList<ServiceDecision> decisions, CheckSession.Entry[] events)
    {
        var lines = new List<(DateTime At, string Text)>();
        foreach (var d in decisions)
        {
            var service = ConnectionPresets.Services.First(p => p.Id == d.ServiceId);
            var reason = d.To == EConnectionMode.Vpn ? AppText.ServiceFailed : AppText.ServiceRecovered;
            var result = d.CheckedAt is { } time
                ? $"{AppText.CenterPage} · {AppText.ServiceHealthName(d.Result)} {time:HH:mm:ss}" : AppText.ServicePending;
            lines.Add((d.At, $"{d.At:HH:mm:ss}   {service.Name} · {AppText.ModeName(d.From)} → {AppText.ModeName(d.To)}"
                + Environment.NewLine + $"{reason} · {result}"));
        }

        foreach (var attempt in events.Where(e => e.ServiceId != null && e.Attempt > 0).GroupBy(e => e.Attempt))
        {
            var start = attempt.Last();
            var service = ConnectionPresets.Services.First(p => p.Id == start.ServiceId);
            var parts = new List<string>();
            var cause = attempt.FirstOrDefault(e => e.Episode?.Cause is not (null or CheckFailure.None)).Episode;
            if (cause != null) parts.Add(AppText.CheckReason(cause.Cause));
            foreach (var e in attempt.Reverse())
            {
                var part = AppText.CheckAction(e.Event);
                if (e.Event == CheckEvent.Checked)
                {
                    part += $" {e.Passed}/{e.Total}";
                    if (e.Failure != CheckFailure.None && cause == null) part += " · " + AppText.CheckReason(e.Failure);
                }
                if (e.ElapsedMs >= 0 && e.Event is CheckEvent.PathReceived or CheckEvent.NewFlowReceived)
                    part += " · " + string.Format(AppText.PathDelay, e.ElapsedMs);
                parts.Add(part);
            }
            if (attempt.First().Event is CheckEvent.AppRecovery or CheckEvent.AppCheckOnly) parts.Add(AppText.CenterPending);
            lines.Add((start.At.LocalDateTime, $"{start.At:HH:mm:ss}   {service.Name} · #{start.App} · {AppText.CheckName(start.Scope)}"
                + Environment.NewLine + string.Join(" · ", parts)));
        }
        return lines.Count == 0 ? AppText.ServiceEmpty
            : string.Join(Environment.NewLine + Environment.NewLine, lines.OrderByDescending(l => l.At).Take(ServiceJournal.Limit).Select(l => l.Text));
    }

    internal static string History(CheckSession session)
    {
        var events = session.Snapshot();
        if (events.Length == 0) return AppText.ChecksNoHistory;
        var text = new StringBuilder();
        var shown = new HashSet<(CheckScope, DateTimeOffset)>();
        foreach (var e in events)
        {
            if (e.Episode != null && !shown.Add((e.Scope, e.Episode.Started)) && e.App == 0) continue;
            text.Append($"{e.At:HH:mm:ss}   ");
            if (e.App != 0) text.Append($"#{e.App} · ");
            if (e.Scope != CheckScope.None) text.Append(AppText.CheckName(e.Scope)).Append(" · ");
            if (e.ElapsedMs >= 0) text.Append(string.Format(AppText.TimingMs, e.ElapsedMs)).Append(" · ");
            if (e.Episode != null && e.App == 0)
            {
                text.Append(Outcome(e.Episode, e.Scope));
                if (e.Event == CheckEvent.Checked) text.Append($" · {AppText.CheckAction(e.Event)} {e.Passed}/{e.Total}");
                if (e.Event == CheckEvent.CheckFailed) text.Append(" · ").Append(AppText.CheckAction(e.Event));
                text.AppendLine();
                continue;
            }
            if (e.Early) text.Append(AppText.ChecksEarly).Append(" · ");
            text.Append(AppText.CheckAction(e.Event));
            if (e.Event == CheckEvent.Checked)
            {
                text.Append($" {e.Passed}/{e.Total} · ").Append(Nodes(e.Tested, e.Members, e.Passed));
                if (e.Failure != CheckFailure.None) text.Append(" · ").Append(AppText.CheckReason(e.Failure));
            }
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    internal static string Build(CheckSession session, ServiceCheckMode mode, ConnectionProgress? current)
    {
        var text = new StringBuilder($"Detour · {AppText.ChecksTitle} · {AppText.CheckMode(mode)}").AppendLine()
            .AppendLine($"{AppText.ChecksUsage} · {session.Bytes} B");
        if (session.Skipped > 0) text.AppendLine(string.Format(AppText.ChecksSkipped, session.Skipped));
        if (current?.EmptyBlockedPool == true) text.AppendLine(AppText.StepEmpty);
        if (current != null)
        {
            var (port, route, app) = Timing(current);
            text.AppendLine($"{AppText.TimingPort} {port} · {AppText.TimingRoute} {route} · {AppText.TimingApp} {app}");
            foreach (var group in current.Groups)
            {
                text.AppendLine().AppendLine($"{AppText.CheckName(group.Scope)} · {Summary(group)}")
                    .AppendLine(Details(group));
                var issues = Problems(group);
                if (issues.Length > 0) text.AppendLine(issues);
            }
        }
        return text.AppendLine().AppendLine(AppText.ChecksHistory).Append(History(session)).ToString();
    }
}
