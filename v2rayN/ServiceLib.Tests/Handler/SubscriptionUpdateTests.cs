using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class SubscriptionUpdateTests
{
    private readonly Config _config = CoreConfigTestFactory.CreateConfig();
    private readonly SubItem _sub = new() { Id = Guid.NewGuid().ToString("N"), Url = "https://provider.invalid/private", Remarks = "Lab" };
    private static readonly string[] Full = Enumerable.Range(1, 26).Select(n => Link(n)).ToArray();
    private static string Link(int n, int? label = null) =>
        $"vless://00000000-0000-0000-0000-{n:D12}@server{n}.invalid:443?security=tls&type=ws#node{label ?? n}";

    private async Task Setup()
    {
        CoreConfigTestFactory.BindAppManagerConfig(_config);
        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        await SQLiteHelper.Instance.InsertAsync(_sub);
        var count = await ConfigHandler.AddBatchServers(_config, string.Join('\n', Full), _sub.Id, true);
        await Assert.That(count).IsEqualTo(26);
        _config.IndexId = (await Rows()).Single(p => p.Remarks == "node26").IndexId;
        _config.ConnectionRules = [new() { Target = "video.invalid", Server = "node26; NODE20" }];
    }

    private async Task<List<ProfileItem>> Rows() => (await AppManager.Instance.ProfileItems(_sub.Id))!;
    private async Task<string> Snapshot() => JsonUtils.Serialize((await Rows()).OrderBy(p => p.IndexId).ToList());
    private async Task<SubscriptionUpdate> Preview(IEnumerable<string> lines, Func<bool>? guard = null)
    {
        var change = await SubscriptionUpdate.CaptureAsync(_config, _sub, guard);
        await change.ParseAsync(string.Join('\n', lines));
        return change;
    }

    [Test]
    public async Task BrokenOrShortBodyCannotReplaceWorkingList()
    {
        await Setup();
        var before = await Snapshot();
        var invalid = await Preview([Full[0], .. Enumerable.Range(1, 25).Select(n => $"malformed {n}")]);
        await Assert.That(invalid.Invalid).IsEqualTo(25);
        await Assert.That(invalid.Removed.Count).IsEqualTo(25);
        await Assert.That(invalid.ActiveRemoved).IsTrue();
        await Assert.That(invalid.References.Count(r => r.NewCount == 0)).IsEqualTo(2);
        await Assert.That(await invalid.ApplyAsync(true, invalid.After[0].IndexId)).IsFalse();
        foreach (var data in new[] { Full[0], string.Join('\n', Full.Take(25)), $"{Full[0]}\nbad", "<html>error", "[]" })
        {
            foreach (var body in new[] { data, Convert.ToBase64String(Encoding.UTF8.GetBytes(data)) })
                await Assert.That(await ConfigHandler.AddBatchServers(_config, body, _sub.Id, true)).IsLessThan(1);
            await Assert.That(await Snapshot()).IsEqualTo(before);
        }
    }

    [Test]
    public async Task OrderDuplicatesAndFilterLeaveIdsAndHistoryAlone()
    {
        await Setup();
        var before = await Snapshot();
        _sub.Filter = "^node([1-9]|1[0-9]|2[0-6])$";
        await SQLiteHelper.Instance.UpdateAsync(_sub);
        var previous = SubscriptionUpdate.Last(_sub.Id);
        var same = await Preview([.. Full.Reverse(), Link(1), Link(27), "# provider comment"]);
        await Assert.That(same.Duplicates).IsEqualTo(1);
        await Assert.That(same.Filtered).IsEqualTo(1);
        await Assert.That(same.Unchanged).IsTrue();
        await Assert.That(await same.ApplyAsync()).IsTrue();
        await Assert.That(SubscriptionUpdate.Last(_sub.Id) == previous).IsTrue();
        await Assert.That(await Snapshot()).IsEqualTo(before);
        await Assert.That((await Rows()).Single(p => p.IndexId == _config.IndexId).Remarks).IsEqualTo("node26");
    }

    [Test]
    public async Task ChangedTransportAndRenamedNodeAreReviewed()
    {
        await Setup();
        var change = await Preview([.. Full.Take(24), Link(25).Replace("type=ws", "type=grpc"), Link(26, 44)]);
        await Assert.That(change.Changed.Count).IsEqualTo(2);
        await Assert.That(change.ActiveChanged).IsTrue();
        await Assert.That(change.References.Any(r => r.Name == "node26" && r.NewCount == 0)).IsTrue();
        await Assert.That(await change.ApplyAsync()).IsFalse();
        await Assert.That(await change.ApplyAsync(true)).IsTrue();
        await Assert.That((await Rows()).Single(p => p.IndexId == _config.IndexId).Remarks).IsEqualTo("node44");
        await Assert.That(await change.UndoAsync()).IsTrue();
    }

    [Test]
    public async Task AmbiguousReplacementRequiresExplicitChoiceAndRestoresSelection()
    {
        await Setup();
        var original = _config.IndexId;
        var before = await Snapshot();
        foreach (var lines in new[] { new[] { Link(27, 26), Link(28, 26) }, new[] { Link(28, 26), Link(27, 26) } })
        {
            var change = await Preview([.. Full.Take(25), .. lines]);
            await Assert.That(change.Ambiguous).IsTrue();
            await Assert.That(change.ActiveRemoved).IsTrue();
            await Assert.That(await change.ApplyAsync(true)).IsFalse();
            var chosen = change.After.Single(p => p.Address == "server28.invalid");
            await Assert.That(await change.ApplyAsync(true, chosen.IndexId)).IsTrue();
            await Assert.That(_config.IndexId).IsEqualTo(chosen.IndexId);
            var recovered = new Config { IndexId = original };
            SQLiteHelper.Instance.RecoverSubscriptionSelection(recovered);
            await Assert.That(recovered.IndexId).IsEqualTo(chosen.IndexId);
            await Assert.That(await change.UndoAsync()).IsTrue();
            await Assert.That(_config.IndexId).IsEqualTo(original);
            await Assert.That(await Snapshot()).IsEqualTo(before);
        }
    }

    [Test]
    public async Task UndoCannotOverwriteEditsOrOtherGroups()
    {
        await Setup();
        var own = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, Guid.NewGuid().ToString("N"), "manual");
        own.Subid = _sub.Id;
        own.IsSub = false;
        var other = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, Guid.NewGuid().ToString("N"), "other");
        other.Subid = Guid.NewGuid().ToString("N");
        await SQLiteHelper.Instance.InsertAllAsync(new[] { own, other });
        var before = await Snapshot();
        var update = await Preview([.. Full, Link(27)]);
        await Assert.That(await update.ApplyAsync()).IsTrue();
        await Assert.That(await update.UndoAsync()).IsTrue();
        await Assert.That(await Snapshot()).IsEqualTo(before);
        await Assert.That(await update.UndoAsync()).IsFalse();
        var fresh = await Preview([.. Full, Link(28)]);
        await Assert.That(await fresh.ApplyAsync()).IsTrue();
        var stale = await Preview([.. Full, Link(28), Link(29)]);
        var current = (await Rows()).First(p => p.IsSub);
        current.Remarks = "manual edit";
        await SQLiteHelper.Instance.UpdateAsync(current);
        await Assert.That(await stale.ApplyAsync()).IsFalse();
        await Assert.That(await fresh.UndoAsync()).IsFalse();
        await Assert.That((await Rows()).Any(p => p.Remarks == "manual edit")).IsTrue();
        await Assert.That(await AppManager.Instance.GetProfileItem(other.IndexId)).IsNotNull();
    }

    [Test]
    public async Task AddedNodeTurningAPartialMatchAmbiguousNeedsReview()
    {
        await Setup();
        _config.ConnectionRules = [new() { Target = "video.invalid", Server = "ode26; node2" },
            new() { Target = "stream.invalid", Server = "auto" }];
        var update = await Preview([.. Full, Link(265)]);
        var choice = update.References.First(r => r.Name == "ode26");
        await Assert.That(choice.Old.Server?.Remarks).IsEqualTo("node26");
        await Assert.That(choice.Old.Exact).IsFalse();
        await Assert.That(choice.New.Server).IsNull();
        await Assert.That(choice.New.Count).IsEqualTo(2);
        await Assert.That(update.References.Count).IsEqualTo(3);
        await Assert.That(update.Ambiguous).IsFalse();
        await Assert.That(await update.ApplyAsync()).IsFalse();
        await Assert.That(await update.ApplyAsync(true)).IsTrue();
        await Assert.That(await update.UndoAsync()).IsTrue();
    }

    [Test]
    public async Task SupersededComparisonCannotBeReplayedOrResurrectDeletedServers()
    {
        await Setup();
        var old = await Preview([.. Full, Link(27)]);
        var active = _config.IndexId;
        _config.IndexId = "other";
        _config.IndexId = active;
        await Assert.That(await old.ApplyAsync(true)).IsFalse();
        var update = await Preview([.. Full, Link(27)]);
        var results = await Task.WhenAll(update.ApplyAsync(), update.ApplyAsync());
        await Assert.That(results.Count(done => done)).IsEqualTo(1);
        await Assert.That(await update.UndoAsync()).IsTrue();
        await Assert.That(await update.ApplyAsync(true)).IsFalse();
        var last = await Preview([.. Full, Link(28)]);
        await Assert.That(await last.ApplyAsync()).IsTrue();
        await ConfigHandler.RemoveServersViaSubid(_config, _sub.Id, true);
        await Assert.That(SubscriptionUpdate.Last(_sub.Id)).IsNull();
        await Assert.That(await last.UndoAsync()).IsFalse();
    }

    [Test]
    public async Task CountsEquivalentLinksAndBadLinesWithoutAcceptingPartialResults()
    {
        await Setup();
        var same = await Preview([.. Full, Full[0].Replace("security=tls&type=ws", "type=ws&security=tls")]);
        await Assert.That(same.Unchanged).IsTrue();
        await Assert.That(same.Duplicates).IsEqualTo(1);
        var damaged = await Preview(["error: gateway timeout", .. Full, "bad line"]);
        await Assert.That(damaged.Invalid).IsEqualTo(2);
        await Assert.That(damaged.After.Count).IsEqualTo(26);
        await Assert.That(await damaged.ApplyAsync(true)).IsFalse();
        _sub.Filter = "(";
        var invalidFilter = await Preview(Full);
        await Assert.That(invalidFilter.Complete).IsFalse();
    }

    [Test]
    public async Task ClipboardAppendsAndSubscriptionSupportsNumericAndStringSipPorts()
    {
        await Setup();
        var before = _config.IndexId;
        const string sip = """
            {"version":1,"servers":[
            {"remarks":"one","server":"one.invalid","server_port":443,"method":"aes-256-gcm","password":"demo"},
            {"remarks":"two","server":"two.invalid","server_port":"8443","method":"aes-128-gcm","password":"demo"}]}
            """;
        var change = await Preview([sip]);
        await Assert.That(change.Complete).IsTrue();
        await Assert.That(change.After.Select(p => p.Port).SequenceEqual([443, 8443])).IsTrue();
        await Assert.That(await ConfigHandler.AddBatchServers(_config, sip, _sub.Id, false)).IsEqualTo(2);
        await Assert.That((await Rows()).Count(p => !p.IsSub)).IsEqualTo(2);
        await Assert.That((await Rows()).Count(p => p.IsSub)).IsEqualTo(26);
        await Assert.That(_config.IndexId).IsEqualTo(before);
    }

    [Test]
    public async Task ImportedGroupKeepsItsChildrenAndRejectsBrokenChains()
    {
        await Setup();
        var a = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "one", "one");
        var b = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "two", "two");
        var group = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, "group", "group", [a.IndexId, b.IndexId]);
        var links = InnerFmt.ToUri([group, a, b])!;
        var proposal = await Preview([links]);
        await Assert.That(proposal.Complete).IsTrue();
        var first = proposal.After.Single(p => p.Remarks == "one");
        await Assert.That(await proposal.ApplyAsync(true, first.IndexId)).IsTrue();
        var repeat = await Preview([links]);
        await Assert.That(repeat.Unchanged).IsTrue();
        _sub.Filter = "^(one|group)$";
        var filtered = await Preview([links]);
        await Assert.That(filtered.Filtered).IsEqualTo(1);
        await Assert.That(filtered.Complete).IsFalse();
    }

    [Test]
    public async Task FailedInsertOrProtectionDuringCommitRollsBackDeletes()
    {
        await Setup();
        var before = await Snapshot();
        var proposal = Full.Skip(3).Concat([Link(27), Link(28)]).ToList();
        var update = await Preview(proposal);
        var db = SQLiteHelper.Instance;
        var trigger = $"fail_{_sub.Id}";
        await db.ExecuteAsync($"CREATE TRIGGER {trigger} BEFORE INSERT ON ProfileItem WHEN NEW.Subid='{_sub.Id}' AND NEW.Remarks='node28' BEGIN SELECT RAISE(ABORT, 'test write failure'); END");
        try
        {
            await Assert.That(await update.ApplyAsync(true)).IsFalse();
            await Assert.That(await Snapshot()).IsEqualTo(before);
        }
        finally { await db.ExecuteAsync($"DROP TRIGGER {trigger}"); }

        var calls = 0;
        var interrupted = await Preview(proposal, () => ++calls < 4);
        await Assert.That(await interrupted.ApplyAsync(true)).IsFalse();
        await Assert.That(calls).IsEqualTo(4);
        await Assert.That(await Snapshot()).IsEqualTo(before);

        var stale = await Preview(proposal);
        _sub.Filter = "node2";
        await db.UpdateAsync(_sub);
        await Assert.That(await stale.ApplyAsync(true)).IsFalse();
        await Assert.That(await Snapshot()).IsEqualTo(before);
    }
}
