namespace ServiceLib.Tests.Common;

public class TunNamesTests
{
    [Test]
    [Arguments("wintunsingbox_tun", "{B738A021-9842-444C-10B0-A4E3F65AB5B6}")]
    [Arguments("xray_tun", "{7d7d9015-6c82-d838-2430-f41b93b28148}")]
    [Arguments("wintunLocal Area Connection 7", "{77877c1f-97ae-6653-163c-70feb8f1a913}")]
    public async Task CleanupSkipsAbsentDevicesButKeepsBothCoreFormats(string seed, string key)
    {
        await Assert.That(TunNames.InstalledId(seed, [key])).IsEqualTo(Guid.Parse(key));
        await Assert.That(TunNames.InstalledId(seed, null)).IsEqualTo(Guid.Parse(key));
        await Assert.That(TunNames.InstalledId(seed, ["{51c2050a-ef1b-9012-b10b-cd4c56146ecb}"])).IsNull();
        await Assert.That(TunNames.InstalledId(seed, [])).IsNull();
    }

    [Test]
    public async Task NeutralNames_NeverLookLikeAPhysicalCard()
    {
        // Detour finds the real network card by these words: a tunnel carrying one would be taken for it.
        foreach (var name in TunNames.NeutralCandidates)
        {
            await TunNames.LooksPhysical(name).Should().BeFalse().Because(name);
        }
        await TunNames.LooksPhysical("Ethernet 2").Should().BeTrue();
        await TunNames.LooksPhysical("Wi-Fi").Should().BeTrue();
    }

    [Test]
    public async Task FreeNeutral_SkipsNamesOtherAdaptersHave()
    {
        await TunNames.FreeNeutral(["Ethernet", "Wi-Fi"]).Should().BeEqualTo("Local Area Connection 7");
        await TunNames.FreeNeutral(["local area connection 7", "Local Area Connection 8"]).Should().BeEqualTo("Local Area Connection 9");
        await (TunNames.FreeNeutral(TunNames.NeutralCandidates) is null).Should().BeTrue();
    }

    [Test]
    public async Task IsOwn_NeedsOurNameAndATunDriver()
    {
        await TunNames.IsOwn("singbox_tun", "sing-tun Tunnel").Should().BeTrue();
        await TunNames.IsOwn("xray_tun", "Wintun Userspace Tunnel").Should().BeTrue();
        await TunNames.IsOwn("Local Area Connection 7", "sing-tun Tunnel").Should().BeTrue();
        // A real card that happens to carry a candidate name is not ours.
        await TunNames.IsOwn("Local Area Connection 7", "Realtek PCIe GbE Family Controller").Should().BeFalse();
        await TunNames.IsOwn("Ethernet", "Intel(R) Ethernet Connection I219-V").Should().BeFalse();
    }

    [Test]
    public async Task Default_KeepsTheOldNames()
    {
        var config = new Config { TunModeItem = new() };

        await TunNames.Singbox(config).Should().BeEqualTo(TunNames.SingboxDefault);
        await TunNames.Xray(config).Should().BeEqualTo(TunNames.XrayDefault);
        await TunNames.AllOwn().Should().Contain(TunNames.SingboxDefault);
    }
}
