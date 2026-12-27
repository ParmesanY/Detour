namespace ServiceLib.Manager;

/// <summary>One instance per core launch. Late probes can only update the instance they captured.</summary>
internal sealed class ConnectionProgress(string profile)
{
    internal enum Stage { Preparing, Dns, Port, Tun, Checking, Busy, PortFailed, Failed, Recovering, RecoveryFailed }
    internal enum Evidence { Pending, NoReply, Reply, Stalled, Data }
    internal readonly record struct Display(string Title, string Detail, bool Warning = false, bool CanRetry = false);

    internal readonly string Profile = profile;
    internal volatile Stage Phase;
    internal sealed class Timing
    {
        private readonly long _start = Environment.TickCount64;
        internal readonly DateTime Started = DateTime.UtcNow;
        private long _port = -1, _route = -1, _app = -1;
        internal long PortMs => Interlocked.Read(ref _port);
        internal long RouteMs => Interlocked.Read(ref _route);
        internal long AppMs => Interlocked.Read(ref _app);
        internal void Port() => Interlocked.CompareExchange(ref _port, Environment.TickCount64 - _start, -1);
        internal void Route() => Interlocked.CompareExchange(ref _route, Environment.TickCount64 - _start, -1);
        private long _lastIncoming = -1;
        internal bool Receiving => Interlocked.Read(ref _lastIncoming) is >= 0 and var last && Environment.TickCount64 - last < 12_000;
        internal void App(bool incoming = true)
        {
            Interlocked.CompareExchange(ref _app, Environment.TickCount64 - _start, -1);
            if (incoming) Interlocked.Exchange(ref _lastIncoming, Environment.TickCount64);
        }
        private volatile Evidence _result;
        internal Evidence Result
        {
            get => _result;
            set
            {
                if (value is Evidence.Data or Evidence.Reply) Route();
                _result = value;
            }
        }
    }

    internal volatile Timing Times = new();
    internal Evidence Result { get => Times.Result; set => Times.Result = value; }
    internal bool? CoreDns;
    internal int SocksPort;
    internal bool Tun;
    internal bool PortReady
    {
        get => Times.PortMs >= 0;
        set { if (value) Times.Port(); }
    }
    internal bool Restarted;
    internal bool EmptyBlockedPool;
    internal IReadOnlyList<ServiceBalancer.Group> Groups = [];

    internal void Availability(AvailabilityCheckResult result, Timing? timing = null)
    {
        if (Phase != Stage.Checking || Groups.Count != 0) return;
        (timing ?? Times).Result = result.Time <= 0 ? Evidence.NoReply
            : string.IsNullOrWhiteSpace(result.GetValidIp()) ? Evidence.Reply : Evidence.Data;
    }

    internal static Display Read(ConnectionProgress? progress, string profile, bool connected, bool died, bool killSwitch = false)
    {
        if (!connected) return new(AppText.PanelOffline, "");
        if (progress == null || profile != progress.Profile)
            return new(AppText.PanelConnecting, AppText.StepProfile);
        var stage = progress.Phase;
        if (stage == Stage.Recovering) return new(AppText.PanelRecovering, AppText.StepRestart);
        if (stage == Stage.RecoveryFailed || died && stage == Stage.Checking)
            return new(AppText.PanelUnavailable, AppText.StepStopped, true);
        if (stage == Stage.Busy) return new(AppText.PanelUnavailable, AppText.StepBusy, true);
        if (stage == Stage.PortFailed) return new(AppText.PanelUnavailable, AppText.StepPortFailed, true);
        if (stage == Stage.Failed) return new(AppText.PanelUnavailable, AppText.StepFailed, true);
        if (stage == Stage.Dns) return new(AppText.PanelConnecting, AppText.StepDns);
        if (stage == Stage.Preparing) return new(AppText.PanelConnecting, AppText.StepProfile);

        var dns = progress.CoreDns switch
        {
            true => AppText.StepDnsReady, false => AppText.StepDnsMissing, null => AppText.StepProfileDns
        };
        if (stage == Stage.Port) return new(AppText.PanelConnecting, $"{dns} · {AppText.StepPort}");
        if (stage == Stage.Tun) return new(AppText.PanelConnecting, $"{dns} · {AppText.StepPortReady} · {AppText.StepTun}");
        if (killSwitch) return new(AppText.PanelBlocked, AppText.StepKillSwitch, true);

        var groups = progress.Groups;
        var result = progress.Result;
        var port = progress.PortReady || result is Evidence.Reply or Evidence.Data or Evidence.Stalled
            || groups.Any(g => g.LastScore > 0) ? AppText.StepPortReady : AppText.StepProcess;
        var prefix = progress.Restarted ? AppText.StepRestarted + " · " : "";
        Display Show(string title, string detail, bool warn = false, bool retry = false)
            => new(title, $"{prefix}{dns} · {port} · {detail}", warn || progress.CoreDns == false,
                retry && groups.Any(g => g.CanRetry));

        if (progress.EmptyBlockedPool) return Show(AppText.PanelUnavailable, AppText.StepEmpty, true);
        if (groups.Count != 0)
        {
            int passed = 0, total = 0;
            List<string>? missing = null;
            bool pending = false, blocked = false, selecting = false, interrupted = false, routed = false;
            foreach (var group in groups)
            {
                var score = group.LastScore;
                if (score == ServiceBalancer.Group.MonitorLost)
                    return Show(AppText.PanelUnavailable, AppText.StepMonitorLost, true);
                total += group.Targets.Length;
                if (score < 0) pending = true;
                else
                {
                    passed += System.Numerics.BitOperations.PopCount((uint)score);
                    for (int i = 0; i < group.Targets.Length; i++)
                        if ((score & (1 << i)) == 0 && group.Targets[i].Name is { Length: > 0 } name)
                            (missing ??= []).Add(name);
                }
                blocked |= group.BlockedFallback && score == 0;
                selecting |= group.Selecting;
                interrupted |= group.Interrupted;
                routed |= group.Pinned != null || group.Observed != null;
            }
            bool manual = groups.Any(g => g.Manual);
            if (manual && pending && !groups.Any(g => g.Checking || g.Selecting))
                return Show(AppText.ChecksManual, AppText.ChecksWaiting, retry: true);
            if (pending || selecting || manual && groups.Any(g => g.Checking))
                return Show(AppText.PanelChecking, blocked ? AppText.StepLookingBlocked : AppText.StepLooking);
            if (manual) prefix += AppText.ChecksLastResult + " · ";
            if (passed == 0 && groups.All(g => g.DeferredMask == g.FullScore))
                return Show(AppText.PanelPartial, AppText.ChecksDeferred, true);
            if (passed == 0)
            {
                var detail = interrupted ? AppText.StepStalled : routed ? AppText.StepRouteNoData : AppText.StepNoData;
                var incomplete = groups.Any(g => g.Tested < g.Candidates.Length);
                var title = incomplete ? string.Format(AppText.ChecksPending, groups.Sum(g => g.Tested), groups.Sum(g => g.Candidates.Length))
                    : AppText.PanelUnavailable;
                if (incomplete) detail += " · " + AppText.ChecksIncomplete;
                return Show(title, blocked ? $"{detail}. {AppText.StepBlocked}" : detail, true, retry: true);
            }
            var coverage = string.Format(AppText.StepCoverage, passed, total);
            if (passed == total) return Show(manual ? AppText.ChecksManual : AppText.PanelOnline, coverage);
            if (missing != null) coverage += Environment.NewLine + string.Format(AppText.StepMissing, string.Join(", ", missing));
            return Show(AppText.PanelPartial, coverage, true, retry: true);
        }
        return result switch
        {
            Evidence.Data => Show(AppText.PanelOnline, AppText.StepData),
            Evidence.Reply => Show(AppText.PanelResponse, AppText.StepReply),
            Evidence.Stalled => Show(AppText.PanelUnavailable, AppText.StepStalled, true),
            Evidence.NoReply => Show(AppText.PanelUnavailable, AppText.StepNoData, true),
            _ => Show(AppText.PanelChecking, AppText.StepCheck)
        };
    }
}
