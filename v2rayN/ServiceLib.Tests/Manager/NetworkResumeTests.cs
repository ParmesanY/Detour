namespace ServiceLib.Tests.Manager;

public class NetworkResumeTests
{
    private sealed class Scenario
    {
        internal readonly Config Config = new() { IndexId = "active", ResumeReconnect = false };
        internal readonly List<bool> Requests = [];
        internal readonly List<CheckEvent> History = [];
        internal readonly NetworkResumeManager Network;
        internal long Time;
        internal bool Held, Blocked, Disconnected, Receiving;
        internal string? Link = "wifi|1|2";
        internal int Probes;

        internal Scenario()
        {
            Network = new NetworkResumeManager
            {
                Now = () => Time,
                Held = () => Held,
                Blocked = () => Blocked,
                Connected = () => !Disconnected,
                Receiving = () => Receiving,
                Record = History.Add
            };
            Network.ReconnectRequested += Requests.Add;
        }

        internal Task Handle(bool sleep = false, bool lost = false, bool online = true)
            => Network.HandleChangeAsync(Config, sleep, lost, _ => Task.CompletedTask, () => Link,
                _ => { Probes++; return Task.FromResult(online); });

        internal async Task ReturnToWifi()
        {
            await Handle();
            Config.ResumeReconnect = true;
            Link = "ethernet|3|4";
            await Handle();
            Time = 4000;
            Link = "wifi|1|2";
            await Handle();
        }
    }

    [Test]
    public async Task RapidReturnCoalescesAndRetriesOnlyLatestAfterCooldown()
    {
        var lab = new Scenario();
        await lab.ReturnToWifi();
        for (var i = 0; i < 10; i++) await lab.Handle();
        await Assert.That(lab.Network.HasPending).IsTrue();
        await Assert.That(lab.Requests.Count).IsEqualTo(1);
        lab.Time = 59_999;
        await Assert.That(lab.Network.RecheckDue(lab.Config)).IsFalse();
        lab.Time++;
        await Assert.That(lab.Network.RecheckDue(lab.Config)).IsTrue();
        await lab.Handle();
        await lab.Handle();
        await Assert.That(lab.Requests.Count).IsEqualTo(2);
        await Assert.That(lab.Requests.All(changed => changed)).IsTrue();
        await Assert.That(lab.Network.HasPending).IsFalse();
        await Assert.That(lab.Probes).IsEqualTo(2);
        await Assert.That(lab.History.Count(e => e == CheckEvent.RecheckPending)).IsEqualTo(1);
    }

    [Test]
    [Arguments(0, 2)]
    [Arguments(1, 4)]
    [Arguments(4, 8)]
    public async Task SettlesAfterStablePairWithUpperBound(int changes, int expectedSeconds)
    {
        int elapsed = 0, current = 0;
        var network = new NetworkResumeManager();
        await network.SettleAsync(() => current.ToString(), (step, _) =>
        {
            elapsed += (int)step.TotalSeconds;
            if (current < changes) current++;
            return Task.CompletedTask;
        }, CancellationToken.None);
        await Assert.That(elapsed).IsEqualTo(expectedSeconds);
    }

    [Test]
    public async Task NewAddressOnThePendingCardKeepsTheOriginalAdapterComparison()
    {
        var lab = new Scenario();
        await lab.ReturnToWifi();
        lab.Link = "wifi|1|renewed";
        await lab.Handle();
        lab.Time = 60_000;
        await lab.Handle();
        await Assert.That(lab.Requests.Count).IsEqualTo(2);
        await Assert.That(lab.Requests.Last()).IsTrue();
    }

    [Test]
    public async Task RouteLostInTheQueueCancelsOldDecisionAndKeepsOneRecheck()
    {
        var lab = new Scenario();
        await lab.Handle();
        lab.Config.ResumeReconnect = true;
        await lab.Handle(sleep: true);
        var guard = lab.Network.CaptureGuard(lab.Config, () => lab.Link);
        lab.Network.NotifyRouteLost();
        await Assert.That(guard()).IsFalse();
        await lab.Handle(lost: true);
        await lab.Handle(lost: true);
        await Assert.That(lab.Network.HasPending).IsTrue();
        await Assert.That(lab.Probes).IsEqualTo(1);
        await Assert.That(lab.Requests.Count).IsEqualTo(1);
    }

    [Test]
    public async Task SwitchWhileWaitingForTheCoreGateCancelsTheQueuedReload()
    {
        var lab = new Scenario();
        await lab.Handle();
        lab.Config.ResumeReconnect = true;
        await lab.Handle(sleep: true);
        var guard = lab.Network.CaptureGuard(lab.Config, () => lab.Link);
        var core = new CoreManager();
        var gate = (SemaphoreSlim)typeof(CoreManager).GetField("_coreGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(core)!;
        await gate.WaitAsync();
        Task<bool> waiting;
        try
        {
            waiting = core.TryLoadCore(null, null, guard, networkRecovery: true);
            await Assert.That(waiting.IsCompleted).IsFalse();
            lab.Config.IndexId = "manually-selected";
        }
        finally { gate.Release(); }
        await Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(5))).IsFalse();
        await Assert.That(core.Progress).IsNull();
    }

    [Test]
    public async Task FreshTrafficEndsCooldownWithoutReload()
    {
        var lab = new Scenario();
        await lab.ReturnToWifi();
        lab.Receiving = true;
        lab.Time = 60_000;
        await lab.Handle();
        await Assert.That(lab.Network.HasPending).IsFalse();
        await Assert.That(lab.Probes).IsEqualTo(1);
        await Assert.That(lab.Requests.Count).IsEqualTo(1);
        await Assert.That(lab.History.Last()).IsEqualTo(CheckEvent.RouteWorking);
        await Assert.That(lab.Network.Detail.Length > 0).IsTrue();
        lab.Receiving = false;
        await Assert.That(lab.Network.Detail).IsEqualTo("");
    }

    [Test]
    public async Task ArrivalOfAnotherNetworkInvalidatesQueuedDecision()
    {
        var lab = new Scenario();
        await lab.Handle();
        lab.Config.ResumeReconnect = true;
        await lab.Handle(sleep: true);
        var guard = lab.Network.CaptureGuard(lab.Config, () => lab.Link);
        await Assert.That(guard()).IsTrue();
        lab.Link = "ethernet|3|4";
        await Assert.That(guard()).IsFalse();
        await lab.Handle();
        lab.Link = "wifi|1|2";
        await lab.Handle();
        await Assert.That(guard()).IsFalse();
        lab.Time = 60_000;
        lab.Link = "usb|5|6";
        await lab.Handle();
        await Assert.That(lab.Requests.Count).IsEqualTo(2);
        await Assert.That(lab.Requests.Last()).IsTrue();
        await Assert.That(lab.Network.HasPending).IsFalse();
    }

    [Test]
    [Arguments("switch")]
    [Arguments("off")]
    [Arguments("disconnected")]
    [Arguments("manual")]
    [Arguments("kill")]
    [Arguments("stop")]
    public async Task ManualDecisionsCancelEvenAfterReturningToTheSameProfile(string reason)
    {
        var lab = new Scenario();
        await lab.ReturnToWifi();
        var action = lab.Network.CaptureGuard(lab.Config, () => lab.Link);
        switch (reason)
        {
            case "switch": lab.Config.IndexId = "other"; lab.Config.IndexId = "active"; break;
            case "off": lab.Config.ResumeReconnect = false; lab.Config.ResumeReconnect = true; break;
            case "disconnected": lab.Disconnected = true; break;
            case "manual": lab.Config.ServiceChecks = ServiceCheckMode.Manual; break;
            case "kill": lab.Blocked = true; break;
            case "stop": lab.Network.Stop(); break;
        }
        lab.Time = 75_000;
        await Assert.That(action()).IsFalse();
        await Assert.That(lab.Network.RecheckDue(lab.Config)).IsFalse();
        await Assert.That(lab.Network.HasPending).IsFalse();
        await lab.Handle();
        await Assert.That(lab.Requests.Count).IsEqualTo(1);
    }

    [Test]
    public async Task HeldAndDisconnectedDoNotProbeOrRestart()
    {
        var lab = new Scenario();
        await lab.Handle();
        lab.Config.ResumeReconnect = true;
        lab.Held = true;
        await lab.Handle(sleep: true);
        await Assert.That(lab.Probes).IsEqualTo(0);
        await Assert.That(lab.Network.HasPending).IsTrue();
        await Assert.That(lab.History.Last()).IsEqualTo(CheckEvent.RecoveryHeld);
        lab.Held = false;
        await lab.Handle();
        await Assert.That(lab.Probes).IsEqualTo(1);
        await Assert.That(lab.Requests.Count).IsEqualTo(1);
        lab.Disconnected = true;
        lab.Link = "ethernet|3|4";
        await lab.Handle();
        await Assert.That(lab.Network.HasPending).IsFalse();
        await Assert.That(lab.Requests.Count).IsEqualTo(1);
        await Assert.That(lab.Probes).IsEqualTo(1);
    }

    [Test]
    public async Task AddressOrderAndLocalOnlyAddressesAreIgnoredButIpv6ChangesCount()
    {
        var ipv4 = IPAddress.Parse("192.0.2.1");
        var ipv6 = IPAddress.Parse("2001:db8::1");
        var local = IPAddress.Parse("fe80::1");
        var original = NetworkResumeManager.Link("card", [local], [ipv4, ipv6]);
        await Assert.That(NetworkResumeManager.Link("card", [local], [local, ipv6, ipv4, ipv4])).IsEqualTo(original);
        await Assert.That(NetworkResumeManager.Link("card", [local], [ipv4, IPAddress.Parse("2001:db8::2")]) == original).IsFalse();
        await Assert.That(NetworkResumeManager.Link("card", [], [local, IPAddress.Parse("169.254.1.1")])).IsNull();
        await Assert.That(NetworkResumeManager.Link("card", [local], [ipv6])).IsNotNull();
    }

    [Test]
    public async Task NoLinkAndSingleTargetFailureHaveDifferentEvidence()
    {
        var lab = new Scenario();
        await lab.Handle();
        lab.Config.ResumeReconnect = true;
        lab.Link = null;
        await lab.Handle(online: false);
        await Assert.That(lab.History.Last()).IsEqualTo(CheckEvent.NoInterface);
        await Assert.That(lab.Network.MissingLink).IsTrue();
        lab.Link = "wifi|1|2";
        await lab.Handle(online: false);
        await Assert.That(lab.Network.MissingLink).IsFalse();
        await Assert.That(lab.History.Last()).IsEqualTo(CheckEvent.ProbeUnavailable);
        await Assert.That(lab.Network.IsRecovering).IsFalse();
        await Assert.That(lab.Requests.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ExistingRestrictionsNeverGrantDirectProbePermission()
    {
        var lab = new Scenario();
        lab.Config.ResumeReconnect = true;
        await Assert.That(NetworkResumeManager.MayProbe(lab.Config)).IsTrue();
        lab.Config.KillSwitchEnabled = true;
        await Assert.That(NetworkResumeManager.MayProbe(lab.Config)).IsFalse();
        lab.Config.KillSwitchEnabled = false;
        lab.Config.ServiceChecks = ServiceCheckMode.Manual;
        await Assert.That(NetworkResumeManager.MayProbe(lab.Config)).IsFalse();
        lab.Config.ServiceChecks = ServiceCheckMode.Standard;
        foreach (var target in new[] { "ya.ru", "geosite:unknown", "geoip:private", "192.0.2.0/24" })
        {
            lab.Config.ConnectionRules = [new() { Target = target, Mode = EConnectionMode.Block }];
            await Assert.That(NetworkResumeManager.MayProbe(lab.Config)).IsFalse();
        }
    }
}
