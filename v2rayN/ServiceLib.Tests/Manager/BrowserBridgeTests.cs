namespace ServiceLib.Tests.Manager;

public class BrowserBridgeTests
{
    private const int Port = 10970;
    private const string Code = "abcDEF2345ghjkMNPQrs";

    private static string Raw(string method, string target, string? body = null, string host = "127.0.0.1:10970",
        string? origin = "chrome-extension://abcdefghijklmnop", string? auth = "Bearer " + Code)
    {
        var sb = new StringBuilder($"{method} {target} HTTP/1.1\r\nHost: {host}\r\n");
        if (origin != null)
        {
            sb.Append($"Origin: {origin}\r\n");
        }
        if (auth != null)
        {
            sb.Append($"Authorization: {auth}\r\n");
        }
        sb.Append($"Content-Length: {Encoding.UTF8.GetByteCount(body ?? "")}\r\n\r\n{body}");
        return sb.ToString();
    }

    private static Config NewConfig() => new()
    {
        BrowserBridge = new() { Enabled = true, Port = Port, Token = Code },
        ConnectionRules = [new() { Target = "@youtube", Mode = EConnectionMode.ZapretThenVpn }],
    };

    private static async Task<(BrowserBridgeManager.Response R, List<ConnectionRule>? Applied)> Run(Config config, string raw)
    {
        List<ConnectionRule>? applied = null;
        var req = BrowserBridgeManager.Parse(raw)!;
        var r = await BrowserBridgeManager.HandleAsync(req, config, Port, (edit, current) =>
        {
            if (!current() || !edit.Current(config)) return Task.FromResult(409);
            applied = edit.Prepare(config).ConnectionRules;
            config.ConnectionRules = applied;
            return Task.FromResult(200);
        });
        return (r, applied);
    }

    private static async Task<string> Preview(Config config, string mode)
    {
        var (response, applied) = await Run(config, Raw("POST", "/v1/preview", $$"""{"host":"youtube.com","mode":"{{mode}}"}"""));
        await Assert.That(response.Status).IsEqualTo(200);
        await Assert.That(applied).IsNull();
        return JsonUtils.ParseJson(response.Body)!["ticket"]!.ToString();
    }

    private static string Confirm(string mode, string ticket)
        => Raw("POST", "/v1/rule", $$"""{"host":"youtube.com","mode":"{{mode}}","ticket":"{{ticket}}"}""");

    [Test]
    public async Task Parse_ReadsLineHeadersQueryAndBody()
    {
        var req = BrowserBridgeManager.Parse(Raw("POST", "/v1/rule?x=a%20b", """{"host":"a.ru"}"""))!;

        await req.Method.Should().BeEqualTo("POST");
        await req.Path.Should().BeEqualTo("/v1/rule");
        await req.Query["x"].Should().BeEqualTo("a b");
        await req.Headers["host"].Should().BeEqualTo("127.0.0.1:10970");
        await req.Body.Should().BeEqualTo("""{"host":"a.ru"}""");
        await (BrowserBridgeManager.Parse("garbage") is null).Should().BeTrue();
    }

    [Test]
    public async Task WebPagesAndRebindingAreRefused()
    {
        var config = NewConfig();

        var (web, _) = await Run(config, Raw("GET", "/v1/rule?host=a.ru", origin: "https://evil.example"));
        var (rebind, _) = await Run(config, Raw("GET", "/v1/rule?host=a.ru", host: "evil.example:10970"));
        var (noCode, _) = await Run(config, Raw("GET", "/v1/rule?host=a.ru", auth: null));
        var (badCode, _) = await Run(config, Raw("GET", "/v1/rule?host=a.ru", auth: "Bearer nope"));

        await web.Status.Should().BeEqualTo(403);
        await rebind.Status.Should().BeEqualTo(403);
        await noCode.Status.Should().BeEqualTo(401);
        await badCode.Status.Should().BeEqualTo(401);
    }

    [Test]
    public async Task Get_ShowsThePresetThatCoversTheSite()
    {
        var (r, _) = await Run(NewConfig(), Raw("GET", "/v1/rule?host=" + Uri.EscapeDataString("https://www.youtube.com/watch")));
        var json = JsonUtils.ParseJson(r.Body)!;

        await r.Status.Should().BeEqualTo(200);
        await json["host"]!.ToString().Should().BeEqualTo("youtube.com");
        await json["mode"]!.ToString().Should().BeEqualTo("zapret-vpn");
        await json["own"]!.GetValue<bool>().Should().BeFalse();
        await r.AllowOrigin.Should().BeEqualTo("chrome-extension://abcdefghijklmnop");
    }

    [Test]
    public async Task Post_PutsTheSiteRuleFirstAndRemoveDropsIt()
    {
        var config = NewConfig();

        var (set, applied) = await Run(config, Raw("POST", "/v1/rule", """{"host":"youtube.com","mode":"vpn"}"""));
        await set.Status.Should().BeEqualTo(200);
        await applied![0].Target.Should().BeEqualTo("youtube.com");
        await applied[0].Mode.Should().BeEqualTo(EConnectionMode.Vpn);
        await applied.Count.Should().BeEqualTo(2);
        await JsonUtils.ParseJson(set.Body)!["own"]!.GetValue<bool>().Should().BeTrue();

        var (again, _) = await Run(config, Confirm("direct", await Preview(config, "direct")));
        await again.Status.Should().BeEqualTo(200);
        await config.ConnectionRules.Count.Should().BeEqualTo(2);
        await config.ConnectionRules[0].Mode.Should().BeEqualTo(EConnectionMode.Direct);

        var (removed, _) = await Run(config, Confirm("remove", await Preview(config, "remove")));
        await config.ConnectionRules.Count.Should().BeEqualTo(1);
        await config.ConnectionRules[0].Target.Should().BeEqualTo("@youtube");
        await JsonUtils.ParseJson(removed.Body)!["mode"]!.ToString().Should().BeEqualTo("zapret-vpn");
    }

    [Test]
    public async Task PreviewExplainsManualReplacementAndRemovalWithoutExposingProfileData()
    {
        var config = NewConfig();
        config.IndexId = "PRIVATE-profile";
        config.ConnectionRules.Insert(0, new() { Target = "youtube.com", Mode = EConnectionMode.Direct, Server = "PRIVATE-node", Remarks = "PRIVATE-remarks" });
        var initial = RuleEdit.Snapshot.Read(config);
        var (response, applied) = await Run(config, Raw("POST", "/v1/preview", """{"host":"youtube.com","mode":"remove"}"""));
        var json = JsonUtils.ParseJson(response.Body)!;
        await Assert.That(applied).IsNull();
        await Assert.That(RuleEdit.Snapshot.Read(config)).IsEqualTo(initial);
        await Assert.That(json["manual"]!.GetValue<bool>()).IsTrue();
        await Assert.That(json["pinned"]!.GetValue<bool>()).IsTrue();
        await Assert.That(json["service"]!.ToString()).IsEqualTo("YouTube");
        await Assert.That(json["mode"]!.ToString()).IsEqualTo("direct");
        await Assert.That(json["after"]!["target"]!.ToString()).IsEqualTo("@youtube");
        await Assert.That(response.Body.Contains("PRIVATE") || response.Body.Contains(Code)).IsFalse();
    }

    [Test]
    public async Task PreviewPreservesSeparateWwwAndParentRules()
    {
        var config = NewConfig();
        config.ConnectionRules.Insert(0, new() { Target = "youtube.com", Mode = EConnectionMode.Direct });
        config.ConnectionRules.Insert(0, new() { Target = "www.youtube.com", Mode = EConnectionMode.Vpn });
        var (response, _) = await Run(config, Raw("POST", "/v1/preview", """{"host":"www.youtube.com","mode":"remove"}"""));
        var json = JsonUtils.ParseJson(response.Body)!;
        await Assert.That(json["host"]!.ToString()).IsEqualTo("www.youtube.com");
        await Assert.That(json["mode"]!.ToString()).IsEqualTo("vpn");
        await Assert.That(json["after"]!["target"]!.ToString()).IsEqualTo("youtube.com");
        await Assert.That((await Run(config, Confirm("remove", json["ticket"]!.ToString()))).R.Status).IsEqualTo(409);
        await Assert.That(config.ConnectionRules.Count).IsEqualTo(3);
    }

    [Test]
    public async Task EditedAutomaticRuleAlsoRequiresConfirmation()
    {
        var config = NewConfig();
        config.ConnectionRules.Insert(0, new() { Target = "youtube.com", Mode = EConnectionMode.Direct,
            AutoAddedMode = EConnectionMode.Direct, Remarks = "manual edit" });
        var (response, applied) = await Run(config, Raw("POST", "/v1/rule", """{"host":"youtube.com","mode":"remove"}"""));
        await Assert.That(response.Status).IsEqualTo(409);
        await Assert.That(applied).IsNull();
    }

    [Test]
    public async Task StaleOrMissingPreviewCannotReplaceAManualRule()
    {
        var config = NewConfig();
        config.ConnectionRules.Insert(0, new() { Target = "youtube.com", Mode = EConnectionMode.Direct });
        var ticket = await Preview(config, "vpn");
        var raw = Raw("POST", "/v1/rule", """{"host":"youtube.com","mode":"vpn"}""");
        await Assert.That((await Run(config, raw)).R.Status).IsEqualTo(409);
        await Assert.That((await Run(config, Confirm("remove", ticket))).R.Status).IsEqualTo(409);
        config.ConnectionRules[0].Remarks = "new choice";
        await Assert.That((await Run(config, Confirm("vpn", ticket))).R.Status).IsEqualTo(409);
        var newer = await Preview(config, "vpn");
        var id = config.IndexId;
        config.IndexId = "changed";
        config.IndexId = id;
        await Assert.That((await Run(config, Confirm("vpn", newer))).R.Status).IsEqualTo(409);
        await Assert.That(config.ConnectionRules[0].Mode).IsEqualTo(EConnectionMode.Direct);
        await Assert.That(config.ConnectionRules[0].Remarks).IsEqualTo("new choice");
    }

    [Test]
    public async Task OpeningAServiceRequiresPairingAndOnlyPassesABuiltInId()
    {
        string? selected = null;
        Task<BrowserBridgeManager.Response> Open(string host, string? auth) => BrowserBridgeManager.HandleAsync(
            BrowserBridgeManager.Parse(Raw("POST", "/v1/service", $$"""{"host":"{{host}}"}""", auth: auth))!,
            NewConfig(), Port, (_, _) => throw new InvalidOperationException(), id => selected = id);
        await Assert.That((await Open("i.ytimg.com", null)).Status).IsEqualTo(401);
        await Assert.That((await Open("fakediscord.com", "Bearer " + Code)).Status).IsEqualTo(404);
        await Assert.That(selected).IsNull();
        await Assert.That((await Open("i.ytimg.com", "Bearer " + Code)).Status).IsEqualTo(204);
        await Assert.That(selected).IsEqualTo("youtube");
    }

    [Test]
    public async Task Post_RejectsUnknownModesAndHosts()
    {
        var (mode, _) = await Run(NewConfig(), Raw("POST", "/v1/rule", """{"host":"a.ru","mode":"teleport"}"""));
        var (host, _) = await Run(NewConfig(), Raw("POST", "/v1/rule", """{"host":"192.168.0.1","mode":"vpn"}"""));

        await mode.Status.Should().BeEqualTo(400);
        await host.Status.Should().BeEqualTo(400);
    }

    [Test]
    public async Task Hello_AnswersWithoutTheCode()
    {
        var (r, _) = await Run(NewConfig(), Raw("GET", "/v1/hello", auth: null));

        await r.Status.Should().BeEqualTo(200);
        await JsonUtils.ParseJson(r.Body)!["app"]!.ToString().Should().BeEqualTo("Detour");
    }

    [Test]
    public async Task Server_AnswersOverLoopback()
    {
        var port = Utils.GetFreePort(20000);
        var config = NewConfig();
        config.BrowserBridge.Port = port;
        ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.BindAppManagerConfig(config);
        BrowserBridgeManager.Instance.Apply(config);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var hello = await http.GetStringAsync($"http://127.0.0.1:{port}/v1/hello");
            await JsonUtils.ParseJson(hello)!["app"]!.ToString().Should().BeEqualTo("Detour");

            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/v1/rule?host=youtube.com");
            req.Headers.Authorization = new("Bearer", Code);
            using var resp = await http.SendAsync(req);
            await ((int)resp.StatusCode).Should().BeEqualTo(200);
            await JsonUtils.ParseJson(await resp.Content.ReadAsStringAsync())!["mode"]!.ToString().Should().BeEqualTo("zapret-vpn");

            using var noCode = await http.GetAsync($"http://127.0.0.1:{port}/v1/rule?host=youtube.com");
            await ((int)noCode.StatusCode).Should().BeEqualTo(401);
        }
        finally
        {
            BrowserBridgeManager.Instance.Stop();
        }
    }

    [Test]
    public async Task Warp_RegistersThroughTheFallbackApiToo()
    {
        // api.cloudflareclient.com is cut by DPI on some Russian ISPs; the same API on api.devices.cloudflare.com isn't.
        await WarpManager.RegUrls.Length.Should().BeEqualTo(2);
        await WarpManager.RegUrls[1].StartsWith("https://api.devices.cloudflare.com/", StringComparison.Ordinal).Should().BeTrue();
        await WarpManager.Endpoints.Should().Contain("engage.cloudflareclient.com:2408");
        await WarpManager.IsValidEndpoint("engage.cloudflareclient.com:2408").Should().BeTrue();
    }

    [Test]
    public async Task Token_IsLongAndRandom()
    {
        var a = BrowserBridgeManager.NewToken();
        var b = BrowserBridgeManager.NewToken();

        await a.Length.Should().BeEqualTo(20);
        await (a != b).Should().BeTrue();
    }
}
