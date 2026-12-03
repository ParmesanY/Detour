namespace ServiceLib.Manager;

/// <summary>
/// Closes the "local proxy without a password" hole (runetfreedom, 2026): any program on the PC could
/// use 127.0.0.1:10808 to detect the VPN and learn the server address. In TUN mode every app already
/// goes through the tunnel, so the local port gets random per-session credentials. With the system
/// proxy it stays open: Windows cannot pass proxy credentials for apps.
/// </summary>
public static class LocalProxyGuard
{
    private static readonly Lazy<(string User, string Pass)> _session = new(() =>
        (RandomToken(8), RandomToken(24)));

    public static (string User, string Pass) SessionCredentials => _session.Value;

    public static bool ShouldProtect(Config config, bool isTunEnabled) =>
        isTunEnabled && config.ProtectLocalProxy != false;

    /// <summary>
    /// Detour's own way into its local SOCKS port. Always carries the session credentials: .NET then offers
    /// both "no auth" and "password", so it works whether the port is locked (TUN) or open (system proxy).
    /// Without them every internal check through a locked port (failover probes, site check, downloads)
    /// fails at the SOCKS handshake.
    /// </summary>
    public static WebProxy LocalProxy(int port)
    {
        var (user, pass) = SessionCredentials;
        return new WebProxy($"socks5://{Global.Loopback}:{port}") { Credentials = new NetworkCredential(user, pass) };
    }

    /// <summary>
    /// Locks the local SOCKS / HTTP inbounds of a full Xray config (a provider's JSON) with the session
    /// credentials. Used when the sing-box TUN pre-core sits in front of it: then nothing but the pre-core
    /// (which gets the same credentials) needs those ports, and open they let any program learn the server.
    /// Inbounds on other addresses (deliberately shared with the LAN) are left alone.
    /// </summary>
    /// <returns>The config with locked inbounds, or the input itself when there was nothing to lock.</returns>
    public static string LockCustomInbounds(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch
        {
            return json;
        }
        if (root?["inbounds"] is not JsonArray inbounds)
        {
            return json;
        }

        var (user, pass) = SessionCredentials;
        var changed = false;
        foreach (var inbound in inbounds.OfType<JsonObject>())
        {
            var protocol = inbound["protocol"]?.ToString();
            var listen = inbound["listen"]?.ToString();
            var local = listen.IsNullOrEmpty() || listen is "127.0.0.1" or "localhost" or "::1";
            if (!local || protocol is not ("socks" or "http" or "mixed"))
            {
                continue;
            }
            var settings = inbound["settings"] as JsonObject ?? new JsonObject();
            inbound["settings"] = settings;
            if (protocol == "socks" || protocol == "mixed")
            {
                settings["auth"] = "password";
            }
            settings["accounts"] = new JsonArray(new JsonObject { ["user"] = user, ["pass"] = pass });
            if (listen.IsNullOrEmpty())
            {
                // Xray listens on every interface without "listen": the pre-core only needs loopback.
                inbound["listen"] = Global.Loopback;
            }
            changed = true;
        }
        return changed ? JsonUtils.Serialize(root) : json;
    }

    private static string RandomToken(int length)
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
            }
        });
    }
}
