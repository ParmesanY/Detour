using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

// "Connect through a server": a Proton VPN WireGuard config inside the user's own VLESS server.
public class ServerChainTests
{
    // What account.protonvpn.com hands out (keys are fake).
    private const string ProtonConf = """
        [Interface]
        # Key for detour
        # Bouncing = 1
        # NetShield = 0
        # Moderate NAT = off
        # NAT-PMP (Port Forwarding) = off
        # VPN Accelerator = on
        PrivateKey = yAnz5TF+lXXJte14tji3zlMNq+hd2rYUIgJBgB3fBmk=
        Address = 10.2.0.2/32
        DNS = 10.2.0.1

        [Peer]
        # NL-FREE#12
        PublicKey = HIgo9xNzJMWLKASShiTqIybxZ0U3wGLiUeJ1PKf8ykw=
        AllowedIPs = 0.0.0.0/0
        Endpoint = 185.107.56.1:51820
        """;

    private static ProfileItem Proton()
    {
        var wg = WireguardFmt.ResolveConfig(ProtonConf)!.Single();
        wg.IndexId = "proton";
        wg.Remarks = "Proton NL#12";
        return wg;
    }

    private static ProfileItem Vless(ECoreType core)
    {
        var node = CoreConfigTestFactory.CreateVmessNode(core, "own", "My server");
        node.ConfigType = EConfigType.VLESS;
        node.SetProtocolExtra(node.GetProtocolExtra() with { VlessEncryption = Global.None });
        return node;
    }

    [Test]
    public async Task ProtonConf_ImportsAsWireGuard()
    {
        var wg = Proton();

        await wg.ConfigType.Should().BeEqualTo(EConfigType.WireGuard);
        await wg.Address.Should().BeEqualTo("185.107.56.1");
        await wg.Port.Should().BeEqualTo(51820);
        await wg.GetProtocolExtra().WgPublicKey.Should().BeEqualTo("HIgo9xNzJMWLKASShiTqIybxZ0U3wGLiUeJ1PKf8ykw=");
        await wg.GetProtocolExtra().WgInterfaceAddress.Should().BeEqualTo("10.2.0.2/32");
        await AmneziaCore.IsAmnezia(wg).Should().BeFalse();
    }

    [Test]
    public async Task Create_PutsEntryFirstAndExitLast()
    {
        var chain = ServerChain.Create(Vless(ECoreType.Xray), Proton(), "local");

        await chain.ConfigType.Should().BeEqualTo(EConfigType.ProxyChain);
        await chain.GetProtocolExtra().ChildItems.Should().BeEqualTo("own,proton");
        await chain.GetProtocolExtra().GroupType.Should().BeEqualTo(nameof(EConfigType.ProxyChain));
        await chain.Remarks.Should().BeEqualTo(string.Format(AppText.ChainRemarks, "Proton NL#12", "My server"));
        await chain.Subid.Should().BeEqualTo("local");
    }

    [Test]
    public async Task Refuses_ChainsThatCantWork()
    {
        var proton = Proton();
        var http = new ProfileItem { IndexId = "h", ConfigType = EConfigType.HTTP, Remarks = "http" };
        var custom = new ProfileItem { IndexId = "c", ConfigType = EConfigType.Custom };
        var awg = Proton();
        awg.SetProtocolExtra(awg.GetProtocolExtra() with { WgAmnezia = """{"jc":4}""" });

        await ServerChain.WhyNotEntry(Vless(ECoreType.Xray), proton).Should().BeNull();
        await ServerChain.WhyNotExit(proton).Should().BeNull();
        await ServerChain.WhyNotEntry(http, proton).Should().NotBeNull();      // no UDP for WireGuard
        await ServerChain.WhyNotEntry(proton, proton).Should().NotBeNull();    // itself
        await ServerChain.WhyNotExit(custom).Should().NotBeNull();
        await ServerChain.WhyNotExit(awg).Should().NotBeNull();
    }

    [Test]
    public async Task Xray_WireGuardExitDialsThroughTheEntry()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var entry = Vless(ECoreType.Xray);
        var exit = Proton();
        var chain = ServerChain.Create(entry, exit, null);
        chain.IndexId = "chain";

        var context = CoreConfigTestFactory.CreateContext(config, chain, ECoreType.Xray);
        context.AllProxiesMap[entry.IndexId] = entry;
        context.AllProxiesMap[exit.IndexId] = exit;
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because(result.Msg);
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var wg = cfg.outbounds.Single(o => o.tag == Global.ProxyTag);
        await wg.protocol.Should().BeEqualTo("wireguard");
        var via = wg.streamSettings?.sockopt?.dialerProxy;
        await via.Should().NotBeNull();
        await cfg.outbounds.Single(o => o.tag == via).protocol.Should().BeEqualTo("vless");
    }

    [Test]
    public async Task Singbox_WireGuardEndpointDetoursThroughTheEntry()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var entry = Vless(ECoreType.sing_box);
        var exit = Proton();
        var chain = ServerChain.Create(entry, exit, null);
        chain.IndexId = "chain";
        chain.CoreType = ECoreType.sing_box;

        var context = CoreConfigTestFactory.CreateContext(config, chain, ECoreType.sing_box);
        context.AllProxiesMap[entry.IndexId] = entry;
        context.AllProxiesMap[exit.IndexId] = exit;
        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because(result.Msg);
        var root = JsonNode.Parse(result.Data!.ToString()!)!;
        var wg = root["endpoints"]!.AsArray().Single(e => e!["tag"]!.ToString() == Global.ProxyTag)!;
        await wg["type"]!.ToString().Should().BeEqualTo("wireguard");
        var via = wg["detour"]!.ToString();
        var vless = root["outbounds"]!.AsArray().Single(o => o!["tag"]!.ToString() == via)!;
        await vless["type"]!.ToString().Should().BeEqualTo("vless");
    }
}
