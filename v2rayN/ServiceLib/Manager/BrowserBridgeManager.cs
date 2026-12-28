using System.Net.Sockets;

namespace ServiceLib.Manager;

/// <summary>
/// The browser extension's way in: on any tab, "this site through VPN / zapret / direct" becomes a connection rule.
/// A tiny HTTP server on 127.0.0.1 only, off by default, behind a pairing code the user copies from Detour into the
/// extension once. Web pages can't use it: requests need the code, a Host of 127.0.0.1/localhost (DNS rebinding)
/// and no web Origin (only chrome-extension:// / moz-extension://). Rules it writes are plain domain rules at the
/// top of the list, so they win over presets; Detour's own pages see them like any other rule.
/// </summary>
public sealed class BrowserBridgeManager
{
    private static readonly Lazy<BrowserBridgeManager> _instance = new(() => new());
    public static BrowserBridgeManager Instance => _instance.Value;
    private const string _tag = "BrowserBridge";

    public const int DefaultPort = 10970;
    private const int MaxRequestBytes = 16 * 1024;
    private const int MaxChangesPerMinute = 20;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly List<DateTime> _changes = [];

    /// <summary>Raised after the extension changed a rule: the rules page reloads.</summary>
    public event Action? RulesChanged;
    public event Action<string>? ServiceRequested;

    public bool IsRunning => _listener != null;

    #region pure helpers (tests)

    public sealed record Request(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers, string Body);

    public sealed record Response(int Status, string Body, string? AllowOrigin = null);

    /// <summary>Wire names of the modes the extension can set ("remove" drops the site's own rule).</summary>
    public static readonly IReadOnlyDictionary<string, EConnectionMode> Modes = new Dictionary<string, EConnectionMode>(StringComparer.OrdinalIgnoreCase)
    {
        ["vpn"] = EConnectionMode.Vpn,
        ["zapret"] = EConnectionMode.Zapret,
        ["zapret-vpn"] = EConnectionMode.ZapretThenVpn,
        ["direct"] = EConnectionMode.Direct,
        ["block"] = EConnectionMode.Block,
        ["warp"] = EConnectionMode.Warp,
    };

    public static string WireName(EConnectionMode mode) => Modes.First(kv => kv.Value == mode).Key;

    /// <summary>Random pairing code: 20 characters, no look-alikes.</summary>
    public static string NewToken()
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Create(20, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
            }
        });
    }

    /// <summary>Parses one HTTP/1.1 request (request line, headers, body); null when it is not one.</summary>
    public static Request? Parse(string raw)
    {
        var headerEnd = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEnd < 0)
        {
            return null;
        }
        var lines = raw[..headerEnd].Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return null;
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }
        var target = first[1];
        var q = target.IndexOf('?');
        var path = q >= 0 ? target[..q] : target;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (q >= 0)
        {
            foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                var key = SafeUnescape(eq >= 0 ? pair[..eq] : pair);
                if (key == null)
                {
                    return null;
                }
                var val = eq >= 0 ? SafeUnescape(pair[(eq + 1)..].Replace('+', ' ')) : string.Empty;
                if (val == null)
                {
                    return null;
                }
                query[key] = val;
            }
        }
        return new(first[0].ToUpperInvariant(), path, query, headers, raw[(headerEnd + 4)..]);
    }

    private static string? SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>Only the extension: no Origin (some browsers), or a browser-extension origin. Web pages never.</summary>
    public static bool OriginAllowed(string? origin) =>
        origin.IsNullOrEmpty()
        || (!origin!.Contains('\r') && !origin.Contains('\n')
            && (origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
                || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)
                || origin.StartsWith("safari-web-extension://", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Host must be the loopback address itself: a rebinding domain pointing at 127.0.0.1 is refused.</summary>
    public static bool HostAllowed(string? host, int port) =>
        host is not null && (host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
                             || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase));

    public static bool TokenValid(string? authorization, string? token) =>
        token.IsNotEmpty() && authorization is not null
        && authorization.StartsWith("Bearer ", StringComparison.Ordinal)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(authorization[7..].Trim()), Encoding.UTF8.GetBytes(token!));

    /// <summary>
    /// The site's own rule is put at the top with <paramref name="mode"/> (an existing rule for exactly this domain
    /// moves up); null removes it. Rules for other targets (presets, the site's parent domain) are left alone.
    /// </summary>
    public static List<ConnectionRule> SetSiteRule(IEnumerable<ConnectionRule>? rules, string host, EConnectionMode? mode)
    {
        var list = (rules ?? []).ToList();
        var own = list.FirstOrDefault(r => r.Target.Trim().Equals(host, StringComparison.OrdinalIgnoreCase));
        if (own != null)
        {
            list.Remove(own);
        }
        if (mode is { } m)
        {
            var rule = own == null ? new ConnectionRule { Target = host } : JsonUtils.DeepCopy(own)!;
            rule.AutoAddedMode = null;
            rule.Mode = m;
            rule.Enabled = true;
            rule.Server = null;
            rule.FallbackActive = false;
            list.Insert(0, rule);
        }
        return list;
    }

    private static readonly byte[] PreviewKey = RandomNumberGenerator.GetBytes(32);

    // Bind approval to the proposed change and the exact local draft without sending either profile or server names.
    private static string Ticket(Config before, string host, string mode, long revision)
    {
        var snapshot = RuleEdit.Snapshot.Read(before);
        var data = new JsonArray(host, mode, before.IndexId, before.RecoveryRevision, revision,
            snapshot.Mode?.ToString(), snapshot.Rules);
        return Convert.ToHexString(HMACSHA256.HashData(PreviewKey, Encoding.UTF8.GetBytes(data.ToJsonString())));
    }

    private static JsonObject Describe(Config config, string host)
    {
        lock (ConnectionRulesManager.RulesLock)
        {
            var rule = SiteCheckManager.FindRule(config.ConnectionRules, host);
            var own = config.ConnectionRules?.FirstOrDefault(r => r.Target.Trim().Equals(host, StringComparison.OrdinalIgnoreCase));
            var service = ServiceJournal.Match(host);
            var status = service == null ? null : ServiceJournal.Instance.Read(service.Id, DateTime.Now);
            var effective = rule?.Mode == EConnectionMode.Block ? EConnectionMode.Block
                : config.ConnectionRulesOverride ?? (rule == null ? (EConnectionMode?)null : ConnectionRuleCompiler.EffectiveMode(rule));
            return new JsonObject
            {
                ["host"] = host,
                ["target"] = rule?.Target,
                ["mode"] = rule == null ? null : WireName(rule.Mode),
                ["effective"] = effective == null ? null : WireName(effective.Value),
                ["own"] = own != null && own == rule,
                ["hasRule"] = own != null,
                ["manual"] = own != null && !SiteAutoFixPolicy.IsAutoAdded(own),
                ["pinned"] = !string.IsNullOrEmpty(own?.Server),
                ["service"] = service?.Name,
                ["health"] = status?.Health.ToString(),
                ["checkedAt"] = status?.CheckedAt?.ToString("HH:mm:ss"),
                ["route"] = status?.Route is { } route ? WireName(route) : null,
            };
        }
    }

    internal static async Task<Response> HandleAsync(Request req, Config config, int port,
        Func<RuleEdit, Func<bool>, Task<int>> apply, Action<string>? open = null)
    {
        var origin = req.Headers.GetValueOrDefault("Origin");
        if (!HostAllowed(req.Headers.GetValueOrDefault("Host"), port) || !OriginAllowed(origin))
        {
            return new(403, """{"error":"forbidden"}""");
        }
        var allow = origin.IsNullOrEmpty() ? null : origin;
        if (req.Method == "OPTIONS")
        {
            return new(204, string.Empty, allow);
        }
        if (req.Path == "/v1/hello")
        {
            // No code needed: lets the extension tell "Detour isn't running" from "wrong code".
            return new(200, new JsonObject { ["app"] = "Detour", ["version"] = AppUpdateManager.CurrentVersion }.ToJsonString(), allow);
        }
        if (!TokenValid(req.Headers.GetValueOrDefault("Authorization"), config.BrowserBridge?.Token))
        {
            return new(401, """{"error":"pairing code"}""", allow);
        }

        if (req.Path is not ("/v1/rule" or "/v1/preview" or "/v1/service"))
            return new(404, """{"error":"not found"}""", allow);
        if (req.Method != "POST" && !(req.Method == "GET" && req.Path == "/v1/rule"))
            return new(405, """{"error":"method"}""", allow);

        var body = req.Method == "POST" ? JsonUtils.ParseJson(req.Body) as JsonObject : null;
        var host = SiteCheckManager.NormalizeHost(req.Method == "GET" ? req.Query.GetValueOrDefault("host") : body?["host"]?.ToString(), false);
        if (host == null) return new(400, """{"error":"host"}""", allow);
        if (req.Path == "/v1/service")
        {
            if (ServiceJournal.Match(host) is not { } service || open == null)
                return new(404, """{"error":"service"}""", allow);
            open(service.Id);
            return new(204, "", allow);
        }

        var before = config.RuleDraft();
        // Keep site-wide edits for www unless that would hide a more specific rule.
        if (host.StartsWith("www.", StringComparison.Ordinal) && host[4..].Contains('.')
            && !before.ConnectionRules.Any(r => r.Target.Trim().Equals(host, StringComparison.OrdinalIgnoreCase))
            && SiteCheckManager.FindRule(before.ConnectionRules, host) == SiteCheckManager.FindRule(before.ConnectionRules, host[4..]))
            host = host[4..];
        if (req.Method == "GET") return new(200, Describe(before, host).ToJsonString(), allow);

        var name = body?["mode"]?.ToString()?.ToLowerInvariant() ?? "";
        EConnectionMode? mode = null;
        if (name != "remove")
        {
            if (!Modes.TryGetValue(name, out var value)) return new(400, """{"error":"mode"}""", allow);
            mode = value;
        }
        var after = before.RuleDraft();
        after.ConnectionRules = SetSiteRule(before.ConnectionRules, host, mode);
        var edit = new RuleEdit(before, after);
        var pause = SwitchPause.Instance.Current;
        var ticket = Ticket(before, host, name, pause.Revision);
        var current = Describe(before, host);
        if (req.Path == "/v1/preview")
        {
            current["after"] = Describe(after, host);
            current["ticket"] = ticket;
            current["changed"] = edit.Changed;
            current["protected"] = pause.ProfileHeld;
            return new(200, current.ToJsonString(), allow);
        }

        // Old extensions can add a rule. Overwriting a manual choice always needs a fresh preview.
        var supplied = body?["ticket"]?.ToString();
        if (supplied != ticket && (supplied != null || current["manual"]!.GetValue<bool>()))
            return new(409, """{"error":"preview"}""", allow);
        if (edit.Changed)
        {
            bool Current() => pause == SwitchPause.Instance.Current
                && TokenValid(req.Headers.GetValueOrDefault("Authorization"), config.BrowserBridge?.Token);
            var status = await apply(edit, Current);
            if (status != 200) return new(status, """{"error":"not applied"}""", allow);
        }
        return new(200, Describe(config, host).ToJsonString(), allow);
    }
    public static string Format(Response r)
    {
        var reason = r.Status switch { 200 => "OK", 204 => "No Content", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 409 => "Conflict", 429 => "Too Many Requests", _ => "Error" };
        var body = Encoding.UTF8.GetByteCount(r.Body);
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {r.Status} {reason}\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append($"Content-Length: {body}\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        if (r.AllowOrigin is { } o)
        {
            sb.Append($"Access-Control-Allow-Origin: {o}\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Authorization, Content-Type\r\n");
            sb.Append("Vary: Origin\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");
        sb.Append(r.Body);
        return sb.ToString();
    }

    #endregion pure helpers (tests)

    /// <summary>Starts or stops the server to match the setting (port change included).</summary>
    public void Apply(Config config)
    {
        Stop();
        var bridge = config.BrowserBridge;
        if (bridge?.Enabled != true)
        {
            return;
        }
        if (bridge.Token.IsNullOrEmpty())
        {
            bridge.Token = NewToken();
        }
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, bridge.Port > 0 ? bridge.Port : DefaultPort);
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _ = LoopAsync(listener, bridge.Port > 0 ? bridge.Port : DefaultPort, _cts.Token);
            Logging.SaveLog($"{_tag}: listening on 127.0.0.1:{bridge.Port}");
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            NoticeManager.Instance.Enqueue(string.Format(AppText.BridgePortBusy, bridge.Port));
            _listener = null;
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        try
        {
            _listener?.Stop();
        }
        catch
        {
        }
        _listener = null;
    }

    private async Task LoopAsync(TcpListener listener, int port, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch
            {
                return;
            }
            _ = Task.Run(() => ServeAsync(client, port, token), token);
        }
    }

    private async Task ServeAsync(TcpClient client, int port, CancellationToken token)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var stream = client.GetStream();
                var raw = await ReadRequestAsync(stream, timeout.Token);
                var req = raw is null ? null : Parse(raw);
                var resp = req is null
                    ? new Response(400, """{"error":"request"}""")
                    : await HandleAsync(req, AppManager.Instance.Config, port, ApplyRulesAsync, ServiceRequested);
                var bytes = Encoding.UTF8.GetBytes(Format(resp));
                await stream.WriteAsync(bytes, timeout.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logging.SaveLog(_tag, ex);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static async Task<string?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequestBytes];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
            {
                break;
            }
            read += n;
            var headerEnd = buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8);
            if (headerEnd < 0)
            {
                continue;
            }
            var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
            var length = 0;
            foreach (var line in headerText.Split("\r\n"))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(line["Content-Length:".Length..].Trim(), out length)
                        || length < 0 || length > MaxRequestBytes - headerEnd - 4)
                    {
                        return null;
                    }
                }
            }
            var bodyBytes = read - (headerEnd + 4);
            if (bodyBytes >= length)
            {
                return Encoding.UTF8.GetString(buffer, 0, headerEnd + 4 + length);
            }
        }
        return null;
    }

    private async Task<int> ApplyRulesAsync(RuleEdit edit, Func<bool> current)
    {
        var now = DateTime.UtcNow;
        lock (_changes)
        {
            _changes.RemoveAll(t => now - t > TimeSpan.FromMinutes(1));
            if (_changes.Count >= MaxChangesPerMinute) return 429;
            _changes.Add(now);
        }
        var config = AppManager.Instance.Config;
        bool Ready() => IsRunning && config.BrowserBridge?.Enabled == true && current();
        if (!Ready() || !edit.Current(config)) return 409;
        if (await ConfigHandler.SaveConfig(config, edit, Ready) != 0)
            return Ready() && edit.Current(config) ? 500 : 409;
        Logging.SaveLog($"{_tag}: rules changed from the browser");
        RulesChanged?.Invoke();
        AppEvents.CoreReloadRequested.Publish();
        return 200;
    }
}
