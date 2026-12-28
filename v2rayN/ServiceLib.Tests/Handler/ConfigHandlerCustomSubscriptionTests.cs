using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class ConfigHandlerCustomSubscriptionTests
{
    private const string FullXrayConfigs = """
        [
          {"remarks":"custom-1","inbounds":[{"tag":"socks","listen":"127.0.0.1","port":10808,"protocol":"socks","settings":{"auth":"noauth","udp":true}}],"outbounds":[{"tag":"proxy","protocol":"vless","settings":{"vnext":[{"address":"127.0.0.1","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001","encryption":"none"}]}]},"streamSettings":{"network":"tcp"}}],"routing":{"domainStrategy":"AsIs","rules":[]}},
          {"remarks":"custom-2","inbounds":[{"tag":"socks","listen":"127.0.0.1","port":10808,"protocol":"socks","settings":{"auth":"noauth","udp":true}}],"outbounds":[{"tag":"proxy","protocol":"vless","settings":{"vnext":[{"address":"127.0.0.1","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001","encryption":"none"}]}]},"streamSettings":{"network":"tcp"}}],"routing":{"domainStrategy":"AsIs","rules":[]}}
        ]
        """;

    [Test]
    public async Task AddBatchServers_FullConfigsFromSubscription_InheritSubscriptionPreSocksPort()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();

        var subId = $"sub-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
            PreSocksPort = 10808,
        });
        var oldProfile = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "old");
        oldProfile.Subid = subId;
        oldProfile.IsSub = true;
        await SQLiteHelper.Instance.InsertAsync(oldProfile);

        // The provider removed the previous node. An unattended refresh cannot authorize that loss.
        await Assert.That(await ConfigHandler.AddBatchServers(config, FullXrayConfigs, subId, true)).IsLessThan(1);
        await Assert.That(await AppManager.Instance.GetProfileItem(oldProfile.IndexId)).IsNotNull();
        var update = await SubscriptionUpdate.CaptureAsync(config, (await AppManager.Instance.GetSubItem(subId))!);
        await update.ParseAsync(FullXrayConfigs);
        foreach (var profile in update.After)
            await Assert.That(File.Exists(Utils.GetConfigPath(profile.Address))).IsFalse();
        await Assert.That(await update.ApplyAsync(approved: true)).IsTrue();
        var profiles = await AppManager.Instance.ProfileItems(subId) ?? [];

        await update.After.Count.Should().BeEqualTo(2);
        await profiles.Should().HaveCount(2);
        await profiles.Any(profile => profile.IndexId == oldProfile.IndexId).Should().BeFalse();
        foreach (var profile in profiles)
        {
            await profile.ConfigType.Should().BeEqualTo(EConfigType.Custom);
            await profile.PreSocksPort.Should().BeEqualTo(10808);
            await Assert.That(File.Exists(Utils.GetConfigPath(profile.Address))).IsTrue();
        }
        var repeat = await SubscriptionUpdate.CaptureAsync(config, (await AppManager.Instance.GetSubItem(subId))!);
        await repeat.ParseAsync(FullXrayConfigs);
        await Assert.That(repeat.Unchanged).IsTrue();
        await Assert.That(await update.UndoAsync()).IsTrue();
        foreach (var profile in profiles)
            await Assert.That(File.Exists(Utils.GetConfigPath(profile.Address))).IsFalse();
        await Assert.That(await AppManager.Instance.GetProfileItem(oldProfile.IndexId)).IsNotNull();
    }

    [Test]
    public async Task StartingProtectionBeforeImportDropsOnlyTheScheduledResult()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        var id = $"held-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem { Id = id, Url = "http://127.0.0.1/sub", Remarks = "held" });
        var pause = new SwitchPause();
        var scheduled = new SubscriptionHandler(config, false, (_, _) =>
        {
            pause.SetApps([new(1, AppRoute.Unknown)]);
            return Task.CompletedTask;
        }) { CanApply = pause.CaptureProfileGuard() };

        await Assert.That(await scheduled.ProcessDownloadResult(id, FullXrayConfigs)).IsFalse();
        await Assert.That((await AppManager.Instance.ProfileItems(id) ?? []).Count).IsEqualTo(0);
        var manual = new SubscriptionHandler(config, false, (_, _) => Task.CompletedTask);
        await Assert.That(await manual.ProcessDownloadResult(id, FullXrayConfigs)).IsTrue();
        await Assert.That((await AppManager.Instance.ProfileItems(id) ?? []).Count).IsEqualTo(2);
    }

    [Test]
    public async Task MissingSourceNeverProducesPartialSubscription()
    {
        const string extra = "https://example.org/a, https://example.org/b";
        const string first = "vless://first";
        const string second = "vless://second";
        var noMain = await SubscriptionHandler.CombineSourcesAsync("", extra, _ => throw new InvalidOperationException());
        await Assert.That(noMain).IsEmpty();
        foreach (var broken in new[] { "", "  ", "<html>service unavailable</html>", Convert.ToBase64String(Encoding.UTF8.GetBytes("<html>login</html>")) })
        {
            var partial = await SubscriptionHandler.CombineSourcesAsync(first, extra,
                url => Task.FromResult(url.EndsWith("/a") ? second : broken));
            await Assert.That(partial).IsEmpty();
        }
        var valid = await SubscriptionHandler.CombineSourcesAsync(first, "https://example.org/a, ",
            _ => Task.FromResult(Convert.ToBase64String(Encoding.UTF8.GetBytes(second))));
        await Assert.That(valid).IsEqualTo(first + Environment.NewLine + second);
    }

    [Test]
    public async Task AddBatchServers_UnsuccessfulSubscriptionUpdate_PreservesExistingProfiles()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();

        var subId = $"sub-failed-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
        });

        var existing = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "existing");
        existing.Subid = subId;
        existing.IsSub = true;
        await SQLiteHelper.Instance.InsertAsync(existing);

        var invalidSubscription = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("not a valid profile"));
        var count = await ConfigHandler.AddBatchServers(config, invalidSubscription, subId, true);
        var profiles = await AppManager.Instance.ProfileItems(subId) ?? [];

        await (count < 1).Should().BeTrue();
        await profiles.Should().HaveCount(1);
        await profiles[0].IndexId.Should().BeEqualTo(existing.IndexId);
    }
}
