using ServiceLib.ViewModels;

namespace ServiceLib.Tests.Manager;

public class ServerQualityTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static QualityStats Stats(int successes, int usual, int high, double? speed)
    {
        int[] sample = [.. Enumerable.Repeat(usual, successes - 4), high, high, high, high,
            .. Enumerable.Repeat(0, 50 - successes)];
        return QualityStats.From([new(default, Now, sample)], speed == null ? [] : [new(default, Now, [], speed)]);
    }

    [Test]
    public async Task ScoresRealRepliesAndKeepsTheThreeGoalsSeparate()
    {
        QualityStats[] rows = [Stats(46, 21, 110, 91), Stats(50, 24, 34, 48),
            Stats(50, 34, 40, 78), Stats(49, 47, 63, 144)];
        await Assert.That(rows[0].Success).IsEqualTo(46);
        await Assert.That(rows[0].P95).IsEqualTo(110);
        await Assert.That(rows[0].Typical).IsEqualTo(21);
        await Assert.That(rows[0].Stable).IsFalse();
        await Assert.That(rows[2].Spread).IsEqualTo(6);
        await Assert.That(QualityStats.Recommend(QualityGoal.Calls, rows, Now)).IsEqualTo(2);
        await Assert.That(QualityStats.Recommend(QualityGoal.Games, rows, Now)).IsEqualTo(1);
        await Assert.That(QualityStats.Recommend(QualityGoal.Video, rows, Now)).IsEqualTo(3);
    }

    [Test]
    public async Task TiesStaleDataAndMissingDownloadsHaveNoWinner()
    {
        var a = Stats(50, 30, 40, 110);
        var b = Stats(50, 32, 43, 111);
        foreach (var goal in Enum.GetValues<QualityGoal>())
        {
            await Assert.That(QualityStats.Recommend(goal, [a], Now)).IsEqualTo(-1);
            await Assert.That(QualityStats.Recommend(goal, [a, b], Now)).IsEqualTo(-1);
            await Assert.That(QualityStats.Recommend(goal, [a, b with { Count = 19, Success = 19 }], Now)).IsEqualTo(-1);
            await Assert.That(QualityStats.Recommend(goal, [a, b with { Last = Now.AddDays(-2) }], Now)).IsEqualTo(-1);
            await Assert.That(QualityStats.Recommend(goal, [a, QualityStats.From([], [])], Now)).IsEqualTo(-1);
        }
        await Assert.That(QualityStats.Recommend(QualityGoal.Video, [a, Stats(49, 12, 14, null)], Now)).IsEqualTo(-1);
        await Assert.That(QualityStats.Recommend(QualityGoal.Video,
            [a, Stats(49, 12, 14, 240) with { Downloaded = Now.AddDays(-2) }], Now)).IsEqualTo(-1);
    }

    [Test]
    public async Task ArchiveRequiresConsentAndSeparatesNetworksProfilesAndTests()
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var profile = new ProfileItem { IndexId = "my-profile", Address = "example.invalid", Password = "private-password",
            Port = 443, Network = "tcp", ConfigType = EConfigType.VLESS, Remarks = "Berlin" };
        const string url = "https://example.invalid/secret?key=private";
        try
        {
            var h = new QualityHistory(file, false);
            var net = new QualityNetwork("lan", h.Key("wifi:private-ssid"), 2);
            var a = QualityProbe.Series(h, net, profile, ECoreType.Xray, false, url);
            var b = a with { Network = h.Key("phone") };
            var session = b with { Network = "session:" + b.Network };
            h.Record([new(a, Now, [12, 0, 25]), new(b, Now, [24]), new(session, Now, [33]), new(b, Now.AddDays(-8), [2])]);
            await Assert.That(File.Exists(file)).IsFalse();
            await Assert.That(h.Read(b, Now).Length).IsEqualTo(1);
            await Assert.That(h.SetSaving(true)).IsTrue();
            var text = await File.ReadAllTextAsync(file);
            foreach (var secret in new[] { "private", "my-profile", "example.invalid", "Berlin", "session:" })
                await Assert.That(text.Contains(secret)).IsFalse();

            h = new QualityHistory(file, true);
            await Assert.That(h.Read(session, Now).Length).IsEqualTo(0);
            await Assert.That(h.Read(a, Now).Single().Replies[1]).IsEqualTo(0);
            profile.Remarks = "New name";
            await Assert.That(QualityProbe.Series(h, net, profile, ECoreType.Xray, false, url)).IsEqualTo(a);
            await Assert.That(QualityProbe.Series(h, net, profile, ECoreType.Xray, true, url)).IsNotEqualTo(a);
            await Assert.That(QualityProbe.Series(h, net, profile, ECoreType.Xray, false, url + "2")).IsNotEqualTo(a);
            profile.Network = "ws";
            await Assert.That(h.Server(profile, ECoreType.Xray)).IsNotEqualTo(a.Server);
            profile.Network = "tcp";
            profile.Address = "new.invalid";
            await Assert.That(h.Server(profile, ECoreType.Xray)).IsNotEqualTo(a.Server);
            h.Clear(a.Network);
            h = new QualityHistory(file, true);
            await Assert.That(h.Read(a, Now).Length).IsEqualTo(0);
            await Assert.That(h.Read(b, Now).Length).IsEqualTo(1);
            h.Clear();
            await Assert.That(File.Exists(file)).IsFalse();
            await File.WriteAllTextAsync(file, "{}");
            h = new QualityHistory(file, true);
            await Assert.That(h.StorageError).IsTrue();
            await Assert.That(h.SetSaving(false)).IsTrue();
            await Assert.That(File.Exists(file)).IsFalse();
        }
        finally { File.Delete(file); }
    }

    [Test]
    public async Task ExplicitSelectionWinsOverFavoritesAndBrowsingOneProfileIsIndependent()
    {
        string[] favorites = ["s1", "s2", "s3", "s4", "s5"];
        var only = QualityViewModel.InitialSelection(true, "selected", "live", ["other", "x"], favorites);
        await Assert.That(only.Single()).IsEqualTo("selected");
        var pair = QualityViewModel.InitialSelection(false, "x", "live", ["other", "x"], favorites);
        await Assert.That(pair.SetEquals(["other", "x"])).IsTrue();
        var automatic = QualityViewModel.InitialSelection(false, "x", "live", ["x"], favorites);
        await Assert.That(automatic.SetEquals(["live", "x", "s1", "s2"])).IsTrue();
        var tooMany = QualityViewModel.InitialSelection(false, "selected", "live", favorites, []);
        await Assert.That(tooMany.Count).IsEqualTo(0);
        var filtered = QualityViewModel.InitialSelection(false, "s2", "live", ["s2"], ["s1", "s2"], true);
        await Assert.That(filtered.SetEquals(["s1", "s2"])).IsTrue();
        var manyFavorites = QualityViewModel.InitialSelection(false, "s3", "live", ["s3"], favorites, true);
        await Assert.That(manyFavorites.Single()).IsEqualTo("s3");
    }

    private sealed class Payload() : MemoryStream(new byte[QualityProbe.Bytes * 2])
    {
        public long Consumed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            if (CanRead) Consumed = Position;
            base.Dispose(disposing);
        }
    }

    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    [Test]
    public async Task ReadsOnlyTheAnnouncedPayloadAndRejectsShortOrRedirectedResponses()
    {
        var body = new Payload();
        long? end = null;
        using var client = new HttpClient(new Reply(request =>
        {
            end = request.Headers.Range?.Ranges.Single().To;
            return new(HttpStatusCode.OK) { Content = new StreamContent(body) };
        }));
        const string url = "https://example.invalid";
        await Assert.That(await QualityProbe.DownloadAsync(client, url, default)).IsGreaterThan(0d);
        await Assert.That(end).IsEqualTo(QualityProbe.Bytes - 1L);
        await Assert.That(body.CanRead).IsFalse();
        await Assert.That(body.Consumed).IsEqualTo(QualityProbe.Bytes);
        using var shortReply = new HttpClient(new Reply(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) }));
        await Assert.That(await QualityProbe.DownloadAsync(shortReply, url, default)).IsEqualTo(0d);
        await Assert.That(await QualityProbe.ReplyAsync(shortReply, Global.SpeedPingTestUrls.First(), default)).IsEqualTo(0);
        using var redirect = new HttpClient(new Reply(_ => new(HttpStatusCode.Redirect)));
        await Assert.That(await QualityProbe.ReplyAsync(redirect, url, default)).IsEqualTo(0);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.That(async () => await QualityProbe.DownloadAsync(client, url, stop.Token)).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task NeverExpandsInvalidSelectionOrStartsCoreOnAnUnverifiedNetwork()
    {
        var history = new QualityHistory("", false);
        var network = new QualityNetwork(null, "test", 0);
        ProfileItem[] all = Enumerable.Range(1, 5).Select(i => new ProfileItem
            { IndexId = i.ToString(), ConfigType = EConfigType.VLESS, Address = "example.invalid", Port = 443 }).ToArray();
        Task Run(ProfileItem[] selected) => QualityProbe.RunAsync(history, network, selected,
            "https://example.invalid", false, new Progress<int>(), default);
        await Assert.That(() => Run([all[0]])).Throws<ArgumentException>();
        await Assert.That(() => Run([all[0], all[0]])).Throws<ArgumentException>();
        await Assert.That(() => Run(all)).Throws<ArgumentException>();
        await Assert.That(() => Run(all[..2])).Throws<OperationCanceledException>();
        await Assert.That(() => Run(all[..4])).Throws<OperationCanceledException>();
    }
}
