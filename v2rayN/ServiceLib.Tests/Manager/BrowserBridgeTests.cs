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
        var r = await BrowserBridgeManager.HandleAsync(req, config, Port, rules =>
        {
            applied = rules;
            config.ConnectionRules = rules;
            return Task.FromResult(true);
        });
        return (r, applied);
    }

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

        var (again, _) = await Run(config, Raw("POST", "/v1/rule", """{"host":"youtube.com","mode":"direct"}"""));
        await config.ConnectionRules.Count.Should().BeEqualTo(2);
        await config.ConnectionRules[0].Mode.Should().BeEqualTo(EConnectionMode.Direct);

        var (removed, _) = await Run(config, Raw("POST", "/v1/rule", """{"host":"youtube.com","mode":"remove"}"""));
        await config.ConnectionRules.Count.Should().BeEqualTo(1);
        await config.ConnectionRules[0].Target.Should().BeEqualTo("@youtube");
        await JsonUtils.ParseJson(removed.Body)!["mode"]!.ToString().Should().BeEqualTo("zapret-vpn");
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
