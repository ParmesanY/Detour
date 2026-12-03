namespace ServiceLib.Tests.CoreConfig;

// A provider's full Xray config behind the sing-box TUN pre-core kept its local SOCKS ports open
// (found by "What apps see" on a live install: 10808 and every rule-server port answered "no auth").
public class CustomLocalPortLockTests
{
    private const string Provider = """
        {
          // comments are allowed in provider configs
          "inbounds": [
            { "tag": "socks", "listen": "127.0.0.1", "port": 10808, "protocol": "socks", "settings": { "auth": "noauth", "udp": true } },
            { "tag": "http", "listen": "127.0.0.1", "port": 10809, "protocol": "http", "settings": {} },
            { "tag": "lan", "listen": "0.0.0.0", "port": 20808, "protocol": "socks", "settings": { "auth": "noauth" } },
            { "tag": "api", "listen": "127.0.0.1", "port": 10085, "protocol": "dokodemo-door", "settings": { "address": "127.0.0.1" } },
            { "tag": "bare", "port": 10810, "protocol": "socks" }
          ],
          "outbounds": [ { "tag": "proxy", "protocol": "vless" } ]
        }
        """;

    [Test]
    public async Task LockCustomInbounds_LocksLocalProxiesOnly()
    {
        var root = JsonNode.Parse(LocalProxyGuard.LockCustomInbounds(Provider))!;
        var (user, pass) = LocalProxyGuard.SessionCredentials;
        JsonNode In(string tag) => root["inbounds"]!.AsArray().First(i => i!["tag"]!.ToString() == tag)!;

        await In("socks")["settings"]!["auth"]!.ToString().Should().BeEqualTo("password");
        await In("socks")["settings"]!["accounts"]![0]!["user"]!.ToString().Should().BeEqualTo(user);
        await In("socks")["settings"]!["accounts"]![0]!["pass"]!.ToString().Should().BeEqualTo(pass);
        await In("http")["settings"]!["accounts"]![0]!["user"]!.ToString().Should().BeEqualTo(user);
        // Deliberately shared with the LAN: the user's choice, left alone.
        await In("lan")["settings"]!["auth"]!.ToString().Should().BeEqualTo("noauth");
        await (In("api")["settings"]!["accounts"] is null).Should().BeTrue();
        // No "listen" means every interface in Xray: locked and kept on loopback.
        await In("bare")["listen"]!.ToString().Should().BeEqualTo("127.0.0.1");
        await In("bare")["settings"]!["auth"]!.ToString().Should().BeEqualTo("password");
    }

    [Test]
    public async Task LockCustomInbounds_RuleServerInboundsAreLockedToo()
    {
        var withServers = CustomConfigRuleServers.Apply(Provider,
            [(53283, """{ "outbounds": [ { "tag": "proxy", "protocol": "vless" } ] }""")]);
        var root = JsonNode.Parse(LocalProxyGuard.LockCustomInbounds(withServers))!;
        var srv = root["inbounds"]!.AsArray().First(i => i!["port"]!.GetValue<int>() == 53283)!;

        await srv["settings"]!["auth"]!.ToString().Should().BeEqualTo("password");
    }

    [Test]
    public async Task LockCustomInbounds_LeavesBrokenOrEmptyConfigsAsTheyAre()
    {
        const string broken = "{ not json";
        const string noInbounds = """{ "outbounds": [] }""";

        await ReferenceEquals(LocalProxyGuard.LockCustomInbounds(broken), broken).Should().BeTrue();
        await ReferenceEquals(LocalProxyGuard.LockCustomInbounds(noInbounds), noInbounds).Should().BeTrue();
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(false, false)]
    public async Task PreCore_LogsInWithSessionCredentials_OnlyWhenProtecting(bool tun, bool expectCredentials)
    {
        var config = tun ? CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, true) : CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.TunModeItem.EnableLegacyProtect = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.Xray, PreSocksPort = 10808 };

        var pre = ConfigHandler.GetPreSocksItem(config, node, ECoreType.Xray);

        await pre.Should().NotBeNull();
        await (pre!.Username.IsNotEmpty()).Should().BeEqualTo(expectCredentials);
        if (expectCredentials)
        {
            await pre.Username.Should().BeEqualTo(LocalProxyGuard.SessionCredentials.User);
            await pre.Password.Should().BeEqualTo(LocalProxyGuard.SessionCredentials.Pass);
        }
    }

    [Test]
    public async Task PreCore_ProtectionCanBeSwitchedOff()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, true);
        config.TunModeItem.EnableLegacyProtect = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        config.ProtectLocalProxy = false;
        var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.Xray, PreSocksPort = 10808 };

        await ConfigHandler.GetPreSocksItem(config, node, ECoreType.Xray)!.Username.IsNullOrEmpty().Should().BeTrue();
    }

    [Test]
    public async Task LocalProxy_CarriesTheSessionCredentials()
    {
        var proxy = LocalProxyGuard.LocalProxy(10808);
        var cred = proxy.Credentials!.GetCredential(proxy.Address!, "Basic")!;

        await proxy.Address!.ToString().Should().BeEqualTo("socks5://127.0.0.1:10808/");
        await cred.UserName.Should().BeEqualTo(LocalProxyGuard.SessionCredentials.User);
    }
}
