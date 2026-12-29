namespace ServiceLib.Tests.Manager;

public class ServerTrialTests
{
    private sealed class Lab
    {
        internal readonly Config Config = new() { IndexId = "A", ConnectionRules = [] };
        internal readonly ProfileItem A = Node("A"), B = Node("B");
        internal int Generation, Reloads, Probes;
        internal long Now, Guard;
        internal bool Connected = true, Protected, Missing, Uncertain, RecheckOk = true;
        internal int Reply = 25;
        internal string Link = "home", Url = "https://example.invalid";
        internal Action? Waiting;
        internal ConnectionProgress.Timing Timing = new();
        internal AppSessions.Snapshot Apps = new([], 0, []);

        private static ProfileItem Node(string id) => new()
        {
            IndexId = id, Address = id + ".invalid", Port = 443, ConfigType = EConfigType.VLESS, Remarks = id
        };

        internal ServerTrial.State Read() => new(Config.IndexId, Config.RecoveryRevision, Generation, Link, Guard,
            RuleEdit.Snapshot.Read(Config), Url, Timing, Connected, !Uncertain, Protected, Apps);

        internal ServerTrial Create() => new(Config, A, B, async change =>
        {
            if (!change.Current()) return false;
            Waiting?.Invoke();
            if (!await change.CommitAsync(Config)) return false;
            Reloads++;
            Generation++;
            Timing = new();
            return true;
        }, Read)
        {
            Now = () => Now,
            Recheck = () => Task.FromResult(RecheckOk),
            Profiles = _ => Task.FromResult((Missing ? new[] { B } : [A, B]).ToDictionary(p => p.IndexId)),
            Probe = () =>
            {
                Now += 5000;
                Probes++;
                return Task.FromResult(Reply);
            }
        };
    }

    [Test]
    public async Task SleepGapStopsTheTimerBeforeNetworkEventsCatchUp()
    {
        var lab = new Lab();
        var trial = lab.Create();
        await trial.StartAsync();
        lab.Now += 90_000;
        await trial.TickAsync();
        await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.Stopped);
        await Assert.That(lab.Reloads).IsEqualTo(1);
        await Assert.That(lab.Config.IndexId).IsEqualTo("B");
    }

    [Test]
    public async Task RejectsImplicitAddressSubstitutionAndAmbiguousPinnedServers()
    {
        var lab = new Lab { Url = "http://example.invalid" };
        var trial = lab.Create();
        await Assert.That(trial.Reason).IsEqualTo(ServerTrial.Block.Target);
        await trial.StartAsync();
        await Assert.That(lab.Probes).IsEqualTo(0);
        lab.A.Subid = "one";
        lab.B.Subid = "two";
        ServiceServerResolver.Candidate[] servers =
        [
            new("x", "Static", "one", 45), new("y", "Berlin", "one", 18), new("z", "Berlin", "two", 65),
            new("dead", "Offline", "two", -1)
        ];
        await Assert.That(ServerTrial.FixedServer("Static", lab.A, lab.B, servers)).IsEqualTo("x");
        foreach (var name in new[] { "Offline", "auto", "Berlin", "Berlin; Static", "missing" })
            await Assert.That(ServerTrial.FixedServer(name, lab.A, lab.B, servers)).IsNull();
    }

    [Test]
    public async Task PlainProfileRequiresAnObservedIncomingChangeToReportMedia()
    {
        var apps = new AppSessions(new(), new(), _ => false);
        var progress = new ConnectionProgress("test");
        var flow = new ConnectionItem
        {
            id = "stream", start = DateTime.UtcNow, upload = 40, download = 80, chains = [Global.ProxyTag],
            metadata = new() { type = "tun", network = "tcp", host = "sample.googlevideo.com" }
        };
        DateTime Observe(ConnectionItem item)
        {
            apps.Observe([item], progress, _ => new("demo.exe", 47, 1), () => true);
            return apps.Read().Rows.Single().Services[("youtube", CheckScope.None, true)];
        }
        await Assert.That(Observe(flow)).IsEqualTo(default(DateTime));
        await Assert.That(Observe(flow with { upload = 42 })).IsEqualTo(default(DateTime));
        await Assert.That(Observe(flow with { upload = 42, download = 120 })).IsEqualTo(flow.start);
        await Assert.That(Observe(flow with { chains = [Global.DirectTag], download = 200 })).IsEqualTo(default(DateTime));
    }

    [Test]
    public async Task AKeepClickAfterTheDeadlineCannotDisarmTheReturn()
    {
        var lab = new Lab();
        var trial = lab.Create();
        await trial.StartAsync();
        lab.Now += 30_001;
        await trial.FinishAsync(true);
        await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.Returned);
        await Assert.That(lab.Config.IndexId).IsEqualTo("A");
    }

    [Test]
    public async Task TimerStartsWithTheReplyAndVerifiesRollbackExactlyOnce()
    {
        var lab = new Lab();
        var trial = lab.Create();
        await trial.StartAsync();
        await Assert.That(lab.Now).IsEqualTo(10000L);
        await Assert.That(trial.Seconds).IsEqualTo(30);
        await Assert.That(lab.Config.IndexId).IsEqualTo("B");
        lab.Now += 29_999;
        await trial.TickAsync();
        await Assert.That(trial.Seconds).IsEqualTo(1);
        lab.Now++;
        await trial.TickAsync();
        await trial.TickAsync();
        await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.Returned);
        await Assert.That(lab.Reloads).IsEqualTo(2);
        await Assert.That(lab.Probes).IsEqualTo(3);
        await Assert.That(lab.Config.IndexId).IsEqualTo("A");
    }

    [Test]
    public async Task KeepAndEarlyReturnEndTheTimerAndKeepMediaSeparate()
    {
        foreach (bool keep in new[] { true, false })
        {
            var lab = new Lab();
            var trial = lab.Create();
            await trial.StartAsync();
            var app = new AppSessions.Row(7, "player.exe") { Route = new(AppPath.Main) };
            app.Owners.Add(new("player.exe", 77, 9));
            app.Services[("youtube", CheckScope.None, false)] = DateTime.UtcNow;
            app.Services[("youtube", CheckScope.None, true)] = default;
            lab.Apps = new([app], 0, []);
            await trial.TickAsync();
            await Assert.That(trial.Received.Contains("player.exe")).IsTrue();
            await Assert.That(trial.Services.Contains("youtube")).IsTrue();
            await Assert.That(trial.Media.Count).IsEqualTo(0);
            app.Services[("youtube", CheckScope.None, true)] = DateTime.UtcNow;
            await trial.FinishAsync(keep);
            await Assert.That(trial.Media.Contains("youtube")).IsTrue();
            lab.Now += 90000;
            await trial.TickAsync();
            await trial.FinishAsync(!keep);
            await Assert.That(trial.Status).IsEqualTo(keep ? ServerTrial.Phase.Kept : ServerTrial.Phase.Returned);
            await Assert.That(lab.Config.IndexId).IsEqualTo(keep ? "B" : "A");
        }
    }

    [Test]
    public async Task StaleReturnCannotChangeTheNewDecisionEvenInTheCoreQueue()
    {
        Action<Lab>[] changes =
        [
            l => l.Connected = false, l => l.Protected = true, l => l.Guard += 2, l => l.Missing = true, l => l.Uncertain = true,
            l => l.Generation++, l => l.Link = "phone", l => l.Timing = new(), l => l.Url += "/new",
            l => l.Config.ConnectionRules.Add(new()), l => l.Config.ConnectionRulesOverride = EConnectionMode.Direct,
            l => l.Config.IndexId = "C", l => { l.Config.IndexId = "C"; l.Config.IndexId = "B"; },
            l => l.A.Network = "ws", l => l.B.Address = "changed.invalid",
            l => l.Apps = new([], 1, []), l => l.Apps = new([], 0, [1, 2]), l => l.RecheckOk = false
        ];
        foreach (var change in changes)
        {
            var lab = new Lab();
            var trial = lab.Create();
            await trial.StartAsync();
            lab.Waiting = () => change(lab);
            lab.Now += 30_000;
            await trial.TickAsync();
            await Assert.That(lab.Reloads).IsEqualTo(1);
            await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.ReturnFailed);
            await Assert.That(lab.Config.IndexId).IsNotEqualTo("A");
        }
    }

    [Test]
    public async Task ProtectsBothAppsAndRejectsLateOrUnknownActivity()
    {
        var lab = new Lab { Apps = new([], 0, [1, 2]) };
        var trial = lab.Create();
        await Assert.That(trial.Reason).IsEqualTo(ServerTrial.Block.Protected);
        await trial.StartAsync();
        await Assert.That(lab.Probes).IsEqualTo(0);
        lab.Apps = new([], 0, []);
        trial = lab.Create();
        lab.Waiting = () => lab.Apps = new([], 1, []);
        await trial.StartAsync();
        await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.Stopped);
        await Assert.That(lab.Reloads).IsEqualTo(0);
        lab.Apps = new([], 0, []);
        trial = lab.Create();
        var app = new AppSessions.Row(1, "voice.exe") { Route = new(AppPath.Main) };
        app.Owners.Add(new("voice.exe", 2, 1));
        lab.Apps = new([app], 0, []);
        await trial.StartAsync();
        await Assert.That(lab.Reloads).IsEqualTo(0);
    }

    [Test]
    public async Task AnUnansweredTrialHasNoTimerAndFailedReturnIsNotReportedAsSuccess()
    {
        var lab = new Lab();
        var trial = lab.Create();
        lab.Waiting = () => lab.Reply = -1;
        await trial.StartAsync();
        await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.Unconfirmed);
        lab.Now += 60_000;
        await trial.TickAsync();
        await Assert.That(lab.Reloads).IsEqualTo(1);
        await trial.FinishAsync(false);
        await Assert.That(trial.Status).IsEqualTo(ServerTrial.Phase.ReturnFailed);
        await Assert.That(trial.Reason).IsEqualTo(ServerTrial.Block.Unanswered);
        await Assert.That(trial.Back).IsEqualTo(-1);
    }
}
