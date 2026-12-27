using System.Numerics;

namespace ServiceLib.Manager;

internal static class CheckReport
{
    internal static string Summary(ServiceBalancer.Group group)
    {
        var score = group.LastScore;
        if (score == ServiceBalancer.Group.MonitorLost) return AppText.StepMonitorLost;
        if (group.Checking || score < 0 && !group.Manual) return AppText.StepLooking;
        if (score < 0) return AppText.ChecksNotRun;
        if (score == 0 && group.Tested < group.Candidates.Length) return AppText.ChecksIncomplete;
        return string.Format(AppText.ChecksPassed, BitOperations.PopCount((uint)score), group.Targets.Length);
    }

    private static string Nodes(int tested, int total, int passed) => tested == 0 && passed > 0
        ? string.Format(AppText.ChecksUnknownNode, total) : string.Format(AppText.ChecksNodes, tested, total);

    internal static string Details(ServiceBalancer.Group group)
    {
        var nodes = Nodes(group.Tested, group.Candidates.Length, group.LastScore);
        var last = group.LastSuccess?.ToLocalTime().ToString("HH:mm:ss") ?? "—";
        return $"{nodes}  ·  {AppText.ChecksLast} {last}";
    }

    internal static string Problems(ServiceBalancer.Group group)
    {
        if (group.Checking || group.LastScore < 0) return "";
        // Use the built-in service labels only. Never include a tag, URL or exception text.
        var targets = group.Scope == CheckScope.Video ? ServiceBalancer.Video : ServiceBalancer.General;
        var errors = group.Errors;
        var problems = new List<string>();
        for (int i = 0; i < errors.Length && i < group.Targets.Length; i++)
        {
            if (errors[i] == CheckFailure.None) continue;
            var target = i < targets.Length ? targets[i] : ServiceBalancer.Video.ElementAtOrDefault(i - targets.Length);
            if (target != null) problems.Add($"{target.Name} — {AppText.CheckReason(errors[i])}");
        }
        if (group.BlockedFallback && group.LastScore == 0) problems.Add(AppText.StepBlocked);
        return string.Join(Environment.NewLine, problems);
    }

    internal static string History(CheckSession session)
    {
        var events = session.Snapshot();
        if (events.Length == 0) return AppText.ChecksNoHistory;
        var text = new StringBuilder();
        foreach (var e in events)
        {
            text.Append($"{e.At:HH:mm:ss}   ");
            if (e.Scope != CheckScope.None) text.Append(AppText.CheckName(e.Scope)).Append(" · ");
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
        if (current?.EmptyBlockedPool == true) text.AppendLine(AppText.StepEmpty);
        if (current != null)
            foreach (var group in current.Groups)
            {
                text.AppendLine().AppendLine($"{AppText.CheckName(group.Scope)} · {Summary(group)}")
                    .AppendLine(Details(group));
                var issues = Problems(group);
                if (issues.Length > 0) text.AppendLine(issues);
            }
        return text.AppendLine().AppendLine(AppText.ChecksHistory).Append(History(session)).ToString();
    }
}
