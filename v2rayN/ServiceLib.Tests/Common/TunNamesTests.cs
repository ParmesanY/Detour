namespace ServiceLib.Tests.Common;

public class TunNamesTests
{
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
