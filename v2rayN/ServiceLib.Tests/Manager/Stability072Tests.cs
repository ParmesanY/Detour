using System.Net;
using System.Net.Sockets;
using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Manager;

public class Stability072Tests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 6, 0, 0);

    private static StallWatchManager.Sample StallSample(string id, long up, long down, bool vpn = true, string? host = null, string? proc = null)
        => new(id, up, down, vpn, host, proc);

    [Test]
    public async Task StallWatch_IdlePooledHttp2Connection_NotKilledImmediatelyOnNewRequest()
    {
        var d = new StallWatchManager.Detector();
        // Initial completed traffic on pooled HTTP/2 socket
        await Assert.That(d.Observe(T0, [StallSample("h2", 1000, 50_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();
        // Socket sits idle in pool for 60 seconds (no upload, no download)
        await Assert.That(d.Observe(T0.AddSeconds(30), [StallSample("h2", 1000, 50_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();
        await Assert.That(d.Observe(T0.AddSeconds(60), [StallSample("h2", 1000, 50_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();

        // App reuses the pooled connection for a new request at T0+65s: must NOT be killed immediately
        await Assert.That(d.Observe(T0.AddSeconds(65), [StallSample("h2", 1500, 50_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();
        await Assert.That(d.Observe(T0.AddSeconds(75), [StallSample("h2", 1700, 50_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();

        // If the server replies at T0+80s, stall timer resets cleanly
        await Assert.That(d.Observe(T0.AddSeconds(80), [StallSample("h2", 1700, 55_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();

        // Only if it actually hangs for StallAfter (20s) AFTER the new upload should it close
        await Assert.That(d.Observe(T0.AddSeconds(120), [StallSample("h2", 2000, 55_000, host: "www.google.com", proc: "firefox.exe")])).IsEmpty();
        var closed = d.Observe(T0.AddSeconds(140), [StallSample("h2", 2200, 55_000, host: "www.google.com", proc: "firefox.exe")]);
        await Assert.That(closed.Select(c => c.Id)).IsEquivalentTo(new[] { "h2" });
    }

    [Test]
    public async Task StallWatch_LongWaitAiAndPushTargets_UseExtendedGrace()
    {
        var d = new StallWatchManager.Detector();
        var samples = (long up) => new[]
        {
            StallSample("ai", up, 50_000, host: "daily-cloudcode-pa.googleapis.com", proc: "language_server_windows_x64.exe"),
            StallSample("push", up, 50_000, host: "push.services.mozilla.com", proc: "firefox.exe"),
            StallSample("tg", up, 50_000, host: "kws1.example.co.uk", proc: "TgWsProxy.exe"),
        };

        await Assert.That(d.Observe(T0, samples(1000))).IsEmpty();
        await Assert.That(d.Observe(T0.AddSeconds(5), samples(1200))).IsEmpty();
        // After 25s and even 120s (reasoning model thinking / keepalive), none of these should be killed
        await Assert.That(d.Observe(T0.AddSeconds(30), samples(1400))).IsEmpty();
        await Assert.That(d.Observe(T0.AddSeconds(120), samples(1600))).IsEmpty();

        // After LongWaitStallAfter (3 min since first upload at T0+5s), truly dead sockets still get closed
        var closed = d.Observe(T0.AddSeconds(185), samples(1800));
        await Assert.That(closed.Select(c => c.Id)).IsEquivalentTo(new[] { "ai", "push", "tg" });
    }

    [Test]
    public async Task ZapretWatchdog_ResetToVpn_ClearsStaleFallbackSince()
    {
        var yesterday = T0.AddDays(-1);
        var rules = new List<ConnectionRule>
        {
            new() { Target = "@youtube", Mode = EConnectionMode.ZapretThenVpn, FallbackActive = true, FallbackSince = yesterday },
        };

        ZapretWatchdog.ResetToVpn(rules);

        await Assert.That(rules[0].FallbackActive).IsTrue();
        await Assert.That(rules[0].FallbackSince).IsNull();
        // ShouldHeal must NOT trigger 1 minute after boot using yesterday's timestamp
        await Assert.That(ZapretHealer.ShouldHeal(rules, T0.AddMinutes(1), T0, lastHeal: null)).IsFalse();
    }

    [Test]
    public async Task ZapretWatchdog_RuntimeFallback_RespectsExponentialCooldown()
    {
        var now = T0;
        var works = false;
        var probes = 0;
        var wd = new ZapretWatchdog((_, _) =>
        {
            probes++;
            return Task.FromResult(works);
        }, () => now);

        var rules = new List<ConnectionRule>
        {
            new() { Target = "@discord", Mode = EConnectionMode.ZapretThenVpn, FallbackActive = false },
        };

        // Trigger runtime fallback to VPN
        for (var i = 0; i < ZapretWatchdog.FailuresToFallback; i++)
        {
            await wd.CheckOnceAsync(rules);
        }
        await Assert.That(rules[0].FallbackActive).IsTrue();
        await Assert.That(rules[0].FallbackSince).IsEqualTo(T0);
        await Assert.That(rules[0].FallbackCount).IsEqualTo(1);

        // Now zapret works again, but we are inside the 3-minute cooldown: must not probe or flip back
        works = true;
        var probesBefore = probes;
        now = T0.AddMinutes(2);
        await wd.CheckOnceAsync(rules);
        await wd.CheckOnceAsync(rules);
        await Assert.That(probes).IsEqualTo(probesBefore);
        await Assert.That(rules[0].FallbackActive).IsTrue();

        // Once 3 minutes elapse, it probes and returns to zapret after SuccessesToUseZapret rounds
        now = T0.AddMinutes(3);
        for (var i = 0; i < ZapretWatchdog.SuccessesToUseZapret; i++)
        {
            await wd.CheckOnceAsync(rules);
        }
        await Assert.That(rules[0].FallbackActive).IsFalse();
        await Assert.That(ZapretWatchdog.VpnStayDuration(1)).IsEqualTo(TimeSpan.FromMinutes(3));
        await Assert.That(ZapretWatchdog.VpnStayDuration(2)).IsEqualTo(TimeSpan.FromMinutes(6));
        await Assert.That(ZapretWatchdog.VpnStayDuration(3)).IsEqualTo(TimeSpan.FromMinutes(12));
        await Assert.That(ZapretWatchdog.VpnStayDuration(5)).IsEqualTo(TimeSpan.FromMinutes(15));
    }

    [Test]
    public async Task ZapretWatchdog_ConcurrentRuleMutation_DoesNotThrow()
    {
        var rules = new List<ConnectionRule>
        {
            new() { Target = "@youtube", Mode = EConnectionMode.ZapretThenVpn, FallbackActive = true },
        };
        var wd = new ZapretWatchdog(async (_, _) =>
        {
            await Task.Delay(5);
            lock (ConnectionRulesManager.RulesLock)
            {
                rules.Insert(0, new ConnectionRule { Target = $"extra-{Guid.NewGuid():N}.com", Mode = EConnectionMode.Direct });
            }
            return true;
        }, () => T0);

        // Previously threw InvalidOperationException: Collection was modified
        var msgs = await wd.CheckOnceAsync(rules);
        await Assert.That(msgs).IsEmpty();
    }

    [Test]
    public async Task DirectDns_StickySelector_IgnoresSingleBlips_SwitchesAfterConsecutiveMisses()
    {
        var google = DirectDns.Endpoints[0];
        var cloudflare = DirectDns.Endpoints[1];
        var sel = new DirectDns.StickySelector(failuresToSwitch: 3);

        sel.SetPreferred(google);
        await Assert.That(sel.Current).IsEqualTo(google);

        // Two transient misses answered by Cloudflare must NOT flip the preferred endpoint
        await Assert.That(sel.RecordSuccess(cloudflare, preferredFailed: true)).IsFalse();
        await Assert.That(sel.Current).IsEqualTo(google);
        await Assert.That(sel.RecordSuccess(cloudflare, preferredFailed: true)).IsFalse();
        await Assert.That(sel.Current).IsEqualTo(google);

        // A single success on Google resets the failure streak
        await Assert.That(sel.RecordSuccess(google, preferredFailed: false)).IsFalse();
        await Assert.That(sel.RecordSuccess(cloudflare, preferredFailed: true)).IsFalse();
        await Assert.That(sel.RecordSuccess(cloudflare, preferredFailed: true)).IsFalse();
        await Assert.That(sel.Current).IsEqualTo(google);

        // Third consecutive failure switches cleanly to Cloudflare
        await Assert.That(sel.RecordSuccess(cloudflare, preferredFailed: true)).IsTrue();
        await Assert.That(sel.Current).IsEqualTo(cloudflare);
    }

    [Test]
    public async Task SiteAutoFix_BackgroundNoiseHosts_AreIgnored()
    {
        var d = new SiteAutoFixManager.Detector();
        SiteAutoFixManager.Detector.Sample S(string id, string host, long up, long down) => new(id, host, up, down, false);

        var healthy = new[]
        {
            S("h1", "ok1.com", 500, 9000),
            S("h2", "ok2.com", 500, 9000),
            S("h3", "ok3.com", 500, 9000),
        };
        var noise = new[]
        {
            S("n1", "firefox-portal-detection.com", 500, 0),
            S("n2", "firefox-portal-detection.com", 500, 0),
            S("n3", "firefox-portal-detection.com", 500, 0),
            S("a1", "ep1.adtrafficquality.google", 500, 0),
            S("a2", "ep1.adtrafficquality.google", 500, 0),
            S("a3", "ep1.adtrafficquality.google", 500, 0),
            S("t1", "incoming.telemetry.mozilla.org", 500, 0),
            S("t2", "incoming.telemetry.mozilla.org", 500, 0),
            S("t3", "incoming.telemetry.mozilla.org", 500, 0),
        };

        d.Observe(T0, [.. healthy, .. noise]);
        var reported = d.Observe(T0.AddSeconds(5), []);
        await Assert.That(reported).IsEmpty();
        await Assert.That(SiteAutoFixManager.IsIgnoredHost("ep1.adtrafficquality.google")).IsTrue();
        await Assert.That(SiteAutoFixManager.IsIgnoredHost("firefox-portal-detection.com")).IsTrue();
        await Assert.That(SiteAutoFixManager.IsIgnoredHost("bank.ru")).IsFalse();
    }

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task SocksPortWaitRejectsUnofferedMethodAndReadsSplitReply(int selected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var ready = CoreManager.WaitForSocksPortAsync(port, token);

        foreach (var method in new byte[] { 1, (byte)selected })
        {
            var accept = listener.AcceptTcpClientAsync(token).AsTask();
            if (await Task.WhenAny(ready, accept) == ready) Assert.Fail("Unadvertised SOCKS method accepted");
            using var client = await accept;
            client.NoDelay = true;
            using var stream = client.GetStream();
            var greeting = new byte[4];
            await stream.ReadExactlyAsync(greeting, token);
            await Assert.That(greeting.SequenceEqual(new byte[] { 5, 2, 0, 2 })).IsTrue();
            if (method == 1)
            {
                await stream.WriteAsync(new byte[] { 5, 1 }, token);
                continue;
            }
            await stream.WriteAsync(new byte[] { 5 }, token);
            await Task.Delay(15, token);
            await stream.WriteAsync(new byte[] { method }, token);
        }
        await Assert.That(await ready).IsTrue();
    }

    [Test]
    public async Task CoreManager_CoreRouteWatch_TriggersOnMissingInterfaceOrNoRouteBurst_WithCooldown()
    {
        var watch = new CoreManager.CoreRouteWatch();

        // Four no-route lines are below burst threshold (5)
        for (var i = 0; i < CoreManager.CoreRouteWatch.NoRouteThreshold - 1; i++)
        {
            await Assert.That(watch.Observe(T0.AddSeconds(i), "ERROR dial tcp 1.2.3.4:443: no route to internet")).IsFalse();
        }
        // Fifth within 10s triggers recovery
        await Assert.That(watch.Observe(T0.AddSeconds(5), "ERROR dial tcp 1.2.3.4:443: no route to internet")).IsTrue();
        // Within 60s cooldown even missing default interface does not re-trigger
        await Assert.That(watch.Observe(T0.AddSeconds(30), "ERROR missing default interface")).IsFalse();
        // After cooldown missing default interface triggers immediately
        await Assert.That(watch.Observe(T0.AddSeconds(70), "ERROR missing default interface")).IsTrue();
    }

    [Test]
    public async Task IncompleteVpnDnsRefreshKeepsIndividualAddressesUntilRecovery()
    {
        string[] old = ["# managed", "192.0.2.1/32", "2001:db8::1/128", "203.0.113.113/32", "0.0.0.0/0", "198.18.0.2/32", "bad"];
        string[] hosts = ["node.test", "198.51.100.1"];
        foreach (var response in new[]
        {
            Task.FromException<IPAddress[]>(new OperationCanceledException()),
            Task.FromResult(Array.Empty<IPAddress>()),
            Task.FromResult(new[] { IPAddress.Parse("198.19.1.1") })
        })
        {
            var partial = await ZapretManager.ResolveVpnServerIpsAsync(hosts, _ => response, old);
            await Assert.That(partial.SequenceEqual(["192.0.2.1/32", "198.51.100.1/32", "2001:db8::1/128"])).IsTrue();
        }
        var complete = await ZapretManager.ResolveVpnServerIpsAsync(hosts,
            _ => Task.FromResult(new[] { IPAddress.Parse("192.0.2.2") }), old);
        await Assert.That(complete.SequenceEqual(["192.0.2.2/32", "198.51.100.1/32"])).IsTrue();
    }

    [Test]
    public async Task RestartRespectsCooldownOnlyForMatchingRecentStrategy()
    {
        var item = new ZapretItem { Strategy = "general.bat" };
        var saved = NetworkProfiles.From(item, "test");
        saved.Updated = T0;
        await Assert.That(ZapretHealer.RecentlyPicked(saved, item, T0.AddMinutes(40))).IsTrue();
        await Assert.That(ZapretHealer.RecentlyPicked(saved, item, T0 + ZapretHealer.Cooldown)).IsFalse();
        await Assert.That(ZapretHealer.RecentlyPicked(saved, item, T0.AddMinutes(-1))).IsFalse();
        item.Strategy = "other.bat";
        await Assert.That(ZapretHealer.RecentlyPicked(saved, item, T0.AddMinutes(40))).IsFalse();
    }

    [Test]
    public async Task ZapretManager_CollectServerHosts_IncludesMainAndServiceServerCustomProfiles()
    {
        const string mainJson = """
            {
              "outbounds": [
                { "tag": "proxy-1", "protocol": "vless", "settings": { "vnext": [{ "address": "main-node.example.com", "port": 443 }] } },
                { "tag": "bridge", "protocol": "vless", "settings": { "vnext": [{ "address": "203.0.113.10", "port": 6447 }] } }
              ]
            }
            """;
        const string canadaJson = """
            {
              "outbounds": [
                { "tag": "proxy", "protocol": "vless", "settings": { "vnext": [{ "address": "ca-node.example.com", "port": 443 }] } }
              ]
            }
            """;
        const string unusedJson = """
            {
              "outbounds": [
                { "tag": "proxy", "protocol": "vless", "settings": { "vnext": [{ "address": "unused.example.com", "port": 443 }] } }
              ]
            }
            """;

        var files = new Dictionary<string, string>
        {
            ["main.json"] = mainJson,
            ["ca.json"] = canadaJson,
            ["unused.json"] = unusedJson,
        };

        var profiles = new List<ProfileItem>
        {
            new() { IndexId = "main", Remarks = "AutoSelect", ConfigType = EConfigType.Custom, Address = "main.json" },
            new() { IndexId = "ca", Remarks = "Canada AI", ConfigType = EConfigType.Custom, Address = "ca.json" },
            new() { IndexId = "unused", Remarks = "Unused", ConfigType = EConfigType.Custom, Address = "unused.json" },
            new() { IndexId = "std", Remarks = "Standard", ConfigType = EConfigType.VLESS, Address = "std.example.com" },
        };

        var config = new Config
        {
            IndexId = "main",
            ConnectionRules =
            [
                new() { Target = "@gemini", Mode = EConnectionMode.Vpn, Server = "Canada; Missing", Enabled = true },
            ],
        };

        var hosts = ZapretManager.CollectServerHosts(profiles, config, p => files.GetValueOrDefault(p));

        await Assert.That(hosts).Contains("main-node.example.com");
        await Assert.That(hosts).Contains("203.0.113.10");
        await Assert.That(hosts).Contains("ca-node.example.com");
        await Assert.That(hosts).Contains("std.example.com");
        await Assert.That(hosts).DoesNotContain("unused.example.com");
    }

    [Test, NotInParallel]
    public async Task SingboxRouting_TunMode_SetsDefaultInterfaceWhenExplicitlyBound()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.CoreBasicItem.BindInterface = "eth0";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "s1", "socks-1");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();
        await Assert.That(result.Success).IsTrue();

        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        await Assert.That(cfg.route.default_interface).IsEqualTo("eth0");
        await Assert.That(cfg.route.auto_detect_interface).IsNull();
    }

    [Test, NotInParallel]
    public async Task ConfigHandler_ConcurrentSaveConfig_DoesNotFailOrCorrupt()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        config.ConnectionRules = [new() { Target = "@gemini", Mode = EConnectionMode.Vpn }];

        var tasks = Enumerable.Range(0, 16).Select(i => Task.Run(async () =>
        {
            lock (ConnectionRulesManager.RulesLock)
            {
                config.ConnectionRules.Add(new ConnectionRule { Target = $"site{i}.example.com", Mode = EConnectionMode.Direct });
            }
            return await ConfigHandler.SaveConfig(config);
        })).ToArray();

        var results = await Task.WhenAll(tasks);
        await Assert.That(results.All(r => r == 0)).IsTrue();
    }
}
