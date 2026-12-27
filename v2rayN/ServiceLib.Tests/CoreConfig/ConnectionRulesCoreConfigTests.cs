namespace ServiceLib.Tests.CoreConfig;

/// <summary>Connection rules end up in the generated sing-box and Xray configs, before the regular routing.</summary>
public class ConnectionRulesCoreConfigTests
{
    private static List<ConnectionRule> Rules() =>
    [
        new() { Target = "Discord.exe", Mode = EConnectionMode.Zapret },
        new() { Target = "youtube.com", Mode = EConnectionMode.Zapret },
        new() { Target = "chatgpt.com", Mode = EConnectionMode.Vpn },
        new() { Target = "ads.example.com", Mode = EConnectionMode.Block },
    ];

    private static CoreConfigContext Context(ECoreType coreType, bool tgWsProxy = false)
    {
        var config = CoreConfigTestFactory.CreateConfig(coreType);
        config.ConnectionRules = Rules();
        config.TgWsProxyItem = new() { Enabled = tgWsProxy };
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(coreType, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, coreType);
        var regular = new RoutingItem
        {
            Id = "r1",
            Remarks = "regular",
            RuleSet = JsonUtils.Serialize(new List<RulesItem>
            {
                new() { Enabled = true, RuleType = ERuleType.Routing, OutboundTag = Global.ProxyTag, Domain = ["full:youtube.com"] },
            }),
            DomainStrategy = Global.AsIs,
            DomainStrategy4Singbox = string.Empty,
        };
        return context with { RoutingItem = ConnectionRulesManager.Instance.ApplyToRouting(config, regular) };
    }

    [Test]
    public async Task Singbox_HybridRuleSharesOneSelectorAcrossProcessDomainAndIp()
    {
        var context = Context(ECoreType.sing_box);
        context.AppConfig.RoutingBasicItem.DomainStrategy = Global.IPIfNonMatch;
        var hybrid = new ConnectionRule { Target = "@telegram", Mode = EConnectionMode.ZapretThenVpn, FallbackActive = true };
        var named = new ConnectionRule { Target = "example.org", Mode = EConnectionMode.ZapretThenVpn, Server = "second" };
        context.AllProxiesMap["remark:server:second"] = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n2", "second");
        var compiled = ConnectionRuleCompiler.Compile([hybrid, named], zapretRoutes: context.ZapretRoutes);
        context = context with { RoutingItem = ConnectionRuleCompiler.ApplyToRouting(context.RoutingItem, compiled) };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();
        await result.Success.Should().BeTrue().Because(result.Msg);
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var tag = context.ZapretSelectors[hybrid.Id].Tag;
        var group = cfg.outbounds.Single(o => o.tag == tag);
        await Assert.That(group.type).IsEqualTo("selector");
        await Assert.That(group.outbounds![0]).IsEqualTo(Global.ProxyTag);
        await Assert.That(group.outbounds[1]).IsEqualTo(Global.DirectTag);
        await Assert.That(context.RuleServerSelectors).IsEmpty();
        var routes = cfg.route.rules.Where(r => r.outbound == tag).ToList();
        await Assert.That(routes.Any(r => r.process_name?.Contains("AyuGram.exe") == true)).IsTrue();
        await Assert.That(routes.Any(r => r.domain_suffix?.Contains("t.me") == true)).IsTrue();
        await Assert.That(routes.Count(r => r.ip_cidr?.Contains("149.154.160.0/20") == true)).IsEqualTo(2);
        await Assert.That(cfg.route.rules.Any(r => r.action == "reject" && r.network?.Contains("udp") == true
            && r.port?.Contains(443) == true && r.domain_suffix?.Contains("t.me") == true)).IsTrue();
        await Assert.That(cfg.dns.rules.Any(r => r.rcode == "NXDOMAIN" && r.domain_suffix?.Contains("t.me") == true)).IsFalse();
        var (namedTag, vpn) = context.ZapretSelectors[named.Id];
        await Assert.That(vpn).IsEqualTo("n2-proxy-second");
        await Assert.That(cfg.outbounds.Single(o => o.tag == namedTag).outbounds![0]).IsEqualTo(Global.DirectTag);
        await Assert.That(cfg.route.rules.Any(r => r.outbound == Global.ProxyTag && r.domain_suffix?.Contains("chatgpt.com") == true)).IsTrue();

        var next = new CoreConfigSingboxService(context).GenerateClientConfigContent();
        await next.Success.Should().BeTrue().Because(next.Msg);
        await Assert.That(context.ZapretSelectors[hybrid.Id].Tag).IsNotEqualTo(tag);
    }

    [Test]
    public async Task HybridSelectorsRespectOverridesAndOtherZapretTransports()
    {
        var item = new ConnectionRule { Target = "example.org", Mode = EConnectionMode.ZapretThenVpn };
        var routes = new Dictionary<string, ConnectionRule>();
        ConnectionRuleCompiler.Compile([item], EConnectionMode.Vpn, zapretRoutes: routes);
        ConnectionRuleCompiler.Compile([item], zapretAvailable: false, zapretRoutes: routes);
        ConnectionRuleCompiler.Compile([item], zapretToVpn: true, zapretRoutes: routes);
        ConnectionRuleCompiler.Compile([item], zapretOutbound: Global.RecordsTag, zapretRoutes: routes);
        ConnectionRuleCompiler.Compile([item], zapretOutbound: Global.ZapretOutboundRemarks, zapretRoutes: routes);
        await Assert.That(routes).IsEmpty();
    }

    [Test]
    public async Task Singbox_ContainsConnectionRulesFirst()
    {
        var result = new CoreConfigSingboxService(Context(ECoreType.sing_box)).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because(result.Msg);
        var rules = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!.route.rules;

        var processIdx = rules.FindIndex(r => r.process_name?.Contains("Discord.exe") == true && r.outbound == Global.DirectTag);
        var zapretIdx = rules.FindIndex(r => r.domain_suffix?.Contains("youtube.com") == true && r.outbound == Global.DirectTag);
        var vpnIdx = rules.FindIndex(r => r.domain_suffix?.Contains("chatgpt.com") == true && r.outbound == Global.ProxyTag);
        var blockIdx = rules.FindIndex(r => r.domain_suffix?.Contains("ads.example.com") == true && r.action == "reject");
        var regularIdx = rules.FindIndex(r => r.domain?.Contains("youtube.com") == true && r.outbound == Global.ProxyTag);

        await processIdx.Should().BeGreaterThanOrEqualTo(0);
        await zapretIdx.Should().BeGreaterThanOrEqualTo(0);
        await vpnIdx.Should().BeGreaterThanOrEqualTo(0);
        await blockIdx.Should().BeGreaterThanOrEqualTo(0);
        await regularIdx.Should().BeGreaterThanOrEqualTo(0);
        // Our zapret rule must win over the regular rule that sends youtube.com to the proxy.
        await (zapretIdx < regularIdx).Should().BeTrue();
    }

    [Test]
    public async Task Xray_ContainsConnectionRulesFirst()
    {
        var result = new CoreConfigV2rayService(Context(ECoreType.Xray)).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because(result.Msg);
        var json = result.Data!.ToString()!;
        var rules = JsonUtils.Deserialize<V2rayConfig>(json)!.routing.rules;

        var zapretIdx = rules.FindIndex(r => r.domain?.Contains("domain:youtube.com") == true && r.outboundTag == Global.DirectTag);
        var vpnIdx = rules.FindIndex(r => r.domain?.Contains("domain:chatgpt.com") == true && r.outboundTag == Global.ProxyTag);
        var regularIdx = rules.FindIndex(r => r.domain?.Contains("full:youtube.com") == true);

        await zapretIdx.Should().BeGreaterThanOrEqualTo(0);
        await vpnIdx.Should().BeGreaterThanOrEqualTo(0);
        await (zapretIdx < regularIdx).Should().BeTrue();
    }

    // TG WS Proxy goes direct only to Telegram: DC1/DC5 go through Cloudflare, which is throttled when dialled
    // directly from Russia (AyuGram on a DC1 account never connected). Process AND address in one rule.
    [Test]
    public async Task Singbox_TgWsProxyDirectOnlyToTelegram()
    {
        var result = new CoreConfigSingboxService(Context(ECoreType.sing_box, tgWsProxy: true)).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because(result.Msg);
        var rules = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!.route.rules;
        var tg = rules.Where(r => r.process_name?.Contains(TgWsProxyManager.ExeName) == true).ToList();

        await tg.Count.Should().BeEqualTo(1);
        await tg[0].outbound.Should().BeEqualTo(Global.DirectTag);
        await (tg[0].ip_cidr?.Contains("149.154.160.0/20") == true).Should().BeTrue();
    }

    [Test]
    public async Task Xray_TgWsProxyDirectOnlyToTelegram()
    {
        var result = new CoreConfigV2rayService(Context(ECoreType.Xray, tgWsProxy: true)).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because(result.Msg);
        var rules = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString()!)!.routing.rules;
        var tg = rules.Where(r => r.process?.Contains(TgWsProxyManager.ExeName) == true).ToList();

        await tg.Count.Should().BeEqualTo(1);
        await tg[0].outboundTag.Should().BeEqualTo(Global.DirectTag);
        await (tg[0].ip?.Contains("149.154.160.0/20") == true).Should().BeTrue();
    }
}
