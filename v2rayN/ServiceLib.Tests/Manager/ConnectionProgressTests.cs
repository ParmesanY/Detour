namespace ServiceLib.Tests.Manager;

public class ConnectionProgressTests
{
    private static ConnectionProgress.Display Read(ConnectionProgress p, bool died = false)
        => ConnectionProgress.Read(p, "current", true, died);

    [Test]
    public async Task NeverReportConnectedForPortOrHeadersAlone()
    {
        var p = new ConnectionProgress("current") { Phase = ConnectionProgress.Stage.Dns };
        await Assert.That(Read(p).Detail).IsEqualTo(AppText.StepDns);
        p.CoreDns = true;
        p.Phase = ConnectionProgress.Stage.Port;
        await Assert.That(Read(p).Detail).Contains(AppText.StepDnsReady);
        p.PortReady = true;
        p.Phase = ConnectionProgress.Stage.Checking;
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelChecking);
        await Assert.That(Read(p).Detail).Contains(AppText.StepPortReady);
        p.Availability(new(35, Global.None));
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelResponse);
        p.Availability(new(35, "(unknown) "));
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelResponse);
        p.Result = ConnectionProgress.Evidence.Stalled;
        await Assert.That(Read(p).Detail).Contains(AppText.StepStalled);
        await Assert.That(Read(p).Warning).IsTrue();
        p.Availability(new(45, "(TEST) 192.0.2.2"));
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelOnline);
        await Assert.That(Read(p, true).Title).IsEqualTo(AppText.PanelUnavailable);
        p.Phase = ConnectionProgress.Stage.Recovering;
        await Assert.That(Read(p, true).Title).IsEqualTo(AppText.PanelRecovering);
    }

    [Test]
    public async Task LateResponseDoesNotReviveADisconnectedOrChangedProfile()
    {
        var old = new ConnectionProgress("old") { Phase = ConnectionProgress.Stage.Checking };
        var current = new ConnectionProgress("current") { Phase = ConnectionProgress.Stage.Checking };
        old.Availability(new(20, "(TEST) 192.0.2.1"));
        await Assert.That(Read(old).Title).IsEqualTo(AppText.PanelConnecting);
        await Assert.That(Read(current).Title).IsEqualTo(AppText.PanelChecking);
        var off = ConnectionProgress.Read(old, "old", false, true);
        await Assert.That(off.Title).IsEqualTo(AppText.PanelOffline);
        await Assert.That(off.Detail).IsEqualTo("");
    }

    [Test]
    public async Task ABlockedGroupIsNotOverruledByAnUnrelatedIpCheck()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.General, ["a", "b"], true);
        var p = new ConnectionProgress("current")
        {
            Phase = ConnectionProgress.Stage.Checking, CoreDns = true, PortReady = true, Groups = [group]
        };
        await Assert.That(Read(p).Detail).Contains(AppText.StepLooking);
        group.LastScore = 0;
        group.Selecting = true;
        await Assert.That(Read(p).Detail).Contains(AppText.StepLookingBlocked);
        group.Selecting = false;
        p.Availability(new(30, "(TEST) 192.0.2.2"));
        group.TestedNode("a");
        await Assert.That(Read(p).Title).IsEqualTo(string.Format(AppText.ChecksPending, 1, 2));
        await Assert.That(Read(p).Detail).Contains(AppText.ChecksIncomplete);
        group.TestedNode("b");
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelUnavailable);
        await Assert.That(Read(p).Detail).Contains(AppText.StepBlocked);
        group.Observed = "b";
        await Assert.That(Read(p).Detail).Contains(AppText.StepRouteNoData);
        await Assert.That(Read(p).Detail).Contains(AppText.StepBlocked);
        group.Interrupted = true;
        await Assert.That(Read(p).Detail).Contains(AppText.StepStalled);
        await Assert.That(Read(p).Detail).Contains(AppText.StepBlocked);
        group.Interrupted = false;
        group.LastScore = 3;
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelPartial);
        await Assert.That(Read(p).Detail).Contains(string.Format(AppText.StepCoverage, 2, 3));
        group.LastScore = 7;
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelOnline);
        await Assert.That(Read(p).Warning).IsFalse();
    }

    [Test]
    public async Task HeldTrafficAndLostMonitorOverrideEarlierSuccess()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.General, ["a", "b"]) { LastScore = 7 };
        var p = new ConnectionProgress("current")
        {
            Phase = ConnectionProgress.Stage.Checking, PortReady = true, Restarted = true, Groups = [group]
        };
        var held = ConnectionProgress.Read(p, "current", true, false, killSwitch: true);
        await Assert.That(held.Title).IsEqualTo(AppText.PanelBlocked);
        await Assert.That(held.Warning).IsTrue();
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelOnline);
        await Assert.That(Read(p).Detail).Contains(AppText.StepRestarted);
        group.LastScore = ServiceBalancer.Group.MonitorLost;
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelUnavailable);
        await Assert.That(Read(p).Detail).Contains(AppText.StepMonitorLost);
        p.Phase = ConnectionProgress.Stage.Busy;
        await Assert.That(Read(p, true).Detail).IsEqualTo(AppText.StepBusy);
    }

    [Test]
    public async Task OnlyIncompleteActiveGroupsCanBeRetriedAndChecksAreNamed()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.General, ["a", "b"]) { LastScore = 5 };
        var p = new ConnectionProgress("current") { Phase = ConnectionProgress.Stage.Checking, Groups = [group] };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var wait = group.WaitForNextAsync(false, limit.Token);
        var display = Read(p);
        await Assert.That(display.CanRetry).IsTrue();
        await Assert.That(display.Detail).Contains("Spotify");
        await Assert.That(display.Detail.Contains("ChatGPT")).IsFalse();
        await Assert.That(display.Detail.Contains("Cloudflare")).IsFalse();
        await Assert.That(ConnectionProgress.Read(p, "other", true, false).CanRetry).IsFalse();
        await Assert.That(ConnectionProgress.Read(p, "current", true, false, killSwitch: true).CanRetry).IsFalse();
        await Assert.That(Read(p, true).CanRetry).IsFalse();
        await Assert.That(group.RequestRetry()).IsTrue();
        await wait;
        await Assert.That(Read(p).CanRetry).IsFalse();
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelChecking);
    }

    [Test]
    public async Task ShowSeparateGroupsAndUnverifiedDns()
    {
        var web = new ServiceBalancer.Group("web", ServiceBalancer.General, ["a", "b"]) { LastScore = 7 };
        var video = new ServiceBalancer.Group("video", ServiceBalancer.Video, ["x", "y"]) { LastScore = 0 };
        var p = new ConnectionProgress("current")
        {
            Phase = ConnectionProgress.Stage.Checking, CoreDns = false, Groups = [web, video]
        };
        await Assert.That(Read(p).Title).IsEqualTo(AppText.PanelPartial);
        await Assert.That(Read(p).Detail).Contains(string.Format(AppText.StepCoverage, 3, 5));
        await Assert.That(Read(p).Detail).Contains(AppText.StepDnsMissing);
        web.LastScore = 0;
        await Assert.That(Read(p).Detail).Contains(AppText.StepNoData);
        await Assert.That(Read(p).Detail.Contains(AppText.StepBlocked)).IsFalse();
        p.Groups = [];
        p.EmptyBlockedPool = true;
        await Assert.That(Read(p).Detail).Contains(AppText.StepEmpty);
    }
}
