namespace ServiceLib.Tests.Common;

public class CheckEpisodeTests
{
    [Test]
    public async Task RepeatedFailureAndRecoveryAreOneEpisodeWithoutIdentifiers()
    {
        const string privateName = "SECRET-ROUTE";
        var group = new ServiceBalancer.Group(privateName, ServiceBalancer.General, [privateName, "backup"])
        {
            Pinned = privateName, Session = new(), Early = true
        };
        bool fixedNode = false;
        Task Check() => ServiceBalancer.CheckAsync(group, (g, node, _) =>
        {
            var good = fixedNode && (node ?? g.Pinned) == "backup";
            if (node == null) g.Errors = [CheckFailure.None, good ? CheckFailure.None : CheckFailure.Timeout, CheckFailure.None];
            return Task.FromResult(good ? 7 : 5);
        }, (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Check();
        group.Early = false;
        await Check();
        await Assert.That(group.Episode!.FirstDataMs).IsNull();
        await Assert.That(group.Episode.Rounds).IsEqualTo(2);
        fixedNode = true;
        await Check();
        var episode = group.Episode!;
        await Assert.That(episode.Resolved).IsTrue();
        await Assert.That(episode.Decision).IsEqualTo(CheckEvent.Switched);
        await Assert.That(episode.Early).IsTrue();
        await Assert.That(episode.Rounds).IsEqualTo(3);
        await Assert.That(episode.FirstDataMs).IsNotNull();
        var text = CheckReport.History(group.Session);
        await Assert.That(text.Split(Environment.NewLine).Length).IsEqualTo(1);
        await Assert.That(text.Contains(privateName)).IsFalse();
        await Assert.That(text).Contains("Spotify");
        await Assert.That(text).Contains(AppText.ChecksEarly);
        await Assert.That(text).Contains(AppText.ChecksRestored);
        await Assert.That(text).Contains(AppText.CheckAction(CheckEvent.Switched));
        await Check();
        await Assert.That(group.Episode).IsNull();
        await Assert.That(CheckReport.History(group.Session).Split(Environment.NewLine).Length).IsEqualTo(2);
    }

    [Test]
    public async Task RollbackDoesNotCreditResponsesFromADiscardedRoute()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.General, ["a", "b"]) { Pinned = "a", Session = new() };
        await ServiceBalancer.CheckAsync(group, (g, node, _) => Task.FromResult(node != null ? 7 : g.Pinned == "a" ? 5 : 6),
            (_, _, _) => Task.CompletedTask, _ => { }, default);
        await Assert.That(group.Pinned).IsEqualTo("a");
        await Assert.That(group.Episode!.FirstDataMs).IsNull();
        await Assert.That(group.Episode.Resolved).IsFalse();
        await Assert.That(CheckReport.History(group.Session)).Contains(AppText.CheckAction(CheckEvent.Reverted));
        group.ResetMeasurements(true);
        await Assert.That(group.Episode).IsNull();
    }

    [Test]
    public async Task DeferredIsNotAConfirmedOutageAndTheRetryTimeIsDisplayed()
    {
        var group = new ServiceBalancer.Group("pool", ServiceBalancer.Video, ["x","y"], true)
        {
            Pinned = "x", Errors = [CheckFailure.RateLimit, CheckFailure.Challenge]
        };
        var until = DateTimeOffset.UtcNow.AddSeconds(35);
        group.Defer(0, CheckFailure.RateLimit, until);
        group.Defer(1, CheckFailure.Challenge, until.AddSeconds(5));
        await ServiceBalancer.CheckAsync(group, (_, node, _) => node == null ? Task.FromResult(0) : throw new InvalidOperationException(),
            (_, _, _) => throw new InvalidOperationException(), _ => { }, default);
        var progress = new ConnectionProgress("p") { Phase = ConnectionProgress.Stage.Checking, Groups = [group] };
        var panel = ConnectionProgress.Read(progress, "p", true, false);
        await Assert.That(panel.Title).IsEqualTo(AppText.PanelPartial);
        await Assert.That(panel.Detail).Contains(AppText.ChecksDeferred);
        await Assert.That(CheckReport.Summary(group)).IsEqualTo(AppText.ChecksDeferred);
        await Assert.That(group.Episode!.Cause).IsEqualTo(CheckFailure.None);
        await Assert.That(CheckReport.Problems(group)).Contains(until.ToLocalTime().ToString("HH:mm:ss"));
        await Assert.That(group.Pinned).IsEqualTo("x");
        using var cancel = new CancellationTokenSource();
        var wait = group.WaitForNextAsync(false, cancel.Token);
        await Assert.That(group.CanRetry).IsFalse();
        await Assert.That(group.RequestRetry(true)).IsFalse();
        await Assert.That(group.NextCheck).IsNotNull();
        await Assert.That(group.NextCheck!.Value <= until.AddSeconds(1)).IsTrue();
        cancel.Cancel();
        try { await wait; } catch (OperationCanceledException) { }
        await Assert.That(group.NextCheck).IsNull();
    }
}
