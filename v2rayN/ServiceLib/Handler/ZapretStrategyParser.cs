namespace ServiceLib.Handler;

/// <summary>
/// Turns a Flowseal zapret-discord-youtube strategy (.bat) — both zapret 1 (winws.exe) and
/// zapret 2 (winws2.exe + Lua scripts + YouTube WS wssize profiles) — into an argument list,
/// so the client can launch the engine directly without running cmd.exe.
/// </summary>
public static class ZapretStrategyParser
{
    public const string DefaultStrategy = "general.bat";
    public const string GameFilterDisabled = "disabled";

    public const string YoutubeWsDisabled = "disabled";
    public const string YoutubeWsDefault = "ws-disorder";
    public const string YoutubeWsDisorder2 = "ws-disorder2";
    public const string YoutubeWsFake = "ws-fake";

    /// <summary>File with IPs/subnets managed by the client; added next to every ipset-all.txt usage.</summary>
    public const string UserIpsetFile = "ipset-all-user.txt";

    // Flowseal uses port 12 as a "nothing" placeholder when the game filter is off.
    private const string GameFilterOffPort = "12";
    private const string GameFilterRange = "1024-65535";

    /// <summary>Strategy files in a release directory, default strategy first, then by name.</summary>
    public static List<string> ListStrategies(string releaseDir)
    {
        if (!Directory.Exists(releaseDir))
        {
            return [];
        }
        return SortStrategies(Directory.GetFiles(releaseDir, "general*.bat")
            .Select(Path.GetFileName)
            .OfType<string>());
    }

    /// <summary>
    /// general.bat, then ALT, ALT2 … ALT14 by number, then the FAKE families, unknown ones,
    /// and the experimental EXP last.
    /// </summary>
    public static List<string> SortStrategies(IEnumerable<string> names)
    {
        return names
            .Select(n => (Name: n, Key: SortKey(n)))
            .OrderBy(x => x.Key.Group)
            .ThenBy(x => x.Key.Family, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Key.Number)
            .Select(x => x.Name)
            .ToList();

        static (int Group, string Family, int Number) SortKey(string name)
        {
            var m = Regex.Match(name, @"\((?<inner>[^)]*)\)");
            var inner = m.Success ? m.Groups["inner"].Value.Trim() : string.Empty;
            if (inner.Length == 0)
            {
                return (0, string.Empty, 0);
            }

            // "FAKE TLS AUTO ALT2" → family "FAKE TLS AUTO ALT", number 2; "ALT" → number 1.
            var num = Regex.Match(inner, @"(\d+)$");
            var family = num.Success ? inner[..^num.Value.Length].Trim() : inner;
            var number = num.Success ? int.Parse(num.Value) : 1;
            var baseFamily = family.EndsWith("ALT", StringComparison.OrdinalIgnoreCase) && family.Length > 3
                ? family[..^3].Trim()
                : family;
            var isAltVariant = !family.Equals(baseFamily, StringComparison.OrdinalIgnoreCase);

            var group = family.Equals("ALT", StringComparison.OrdinalIgnoreCase) ? 1
                : inner.Equals("EXP", StringComparison.OrdinalIgnoreCase) || family.Equals("EXP", StringComparison.OrdinalIgnoreCase) ? 9
                : inner.Contains("FAKE", StringComparison.OrdinalIgnoreCase) ? 2
                : 3;
            // Inside a FAKE family the plain one comes before its ALT variants.
            return (group, baseFamily, group == 1 || isAltVariant ? number : 0);
        }
    }

    public static (string Tcp, string Udp) GetGameFilterPorts(string? mode)
    {
        return mode?.ToLowerInvariant() switch
        {
            "all" => (GameFilterRange, GameFilterRange),
            "tcp" => (GameFilterRange, GameFilterOffPort),
            "udp" => (GameFilterOffPort, GameFilterRange),
            _ => (GameFilterOffPort, GameFilterOffPort),
        };
    }

    /// <summary>
    /// Expands Flowseal zapret 2.0.0's %YoutubeWSOptions% and %YoutubeWSProfile% variables
    /// matching service.bat (`disabled`, `ws-disorder`, `ws-disorder2`, `ws-fake`).
    /// </summary>
    public static (string Options, string Profile) GetYoutubeWsExpansion(string? mode, string luaDir)
    {
        var normalized = mode?.Trim().ToLowerInvariant();
        if (normalized == YoutubeWsDisabled)
        {
            return (string.Empty, string.Empty);
        }

        string actions;
        string extra = string.Empty;
        switch (normalized)
        {
            case YoutubeWsFake:
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = " --blob=gz:0x00000000";
                break;
            case YoutubeWsDisorder2:
                actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
                break;
            default:
                actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
                break;
        }

        var luaWithSlash = WithTrailingSlash(luaDir);
        var options = $"--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"{luaWithSlash}wssize-compensate.lua\" --lua-init=@\"{luaWithSlash}wssize-retry.lua\"{extra}";
        var profile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
        return (options, profile);
    }

    /// <summary>
    /// Parses the batch file text (backward-compatible overload defaulting luaDir next to binDir
    /// and YouTube WS to <see cref="YoutubeWsDefault" />).
    /// </summary>
    public static List<string>? Parse(string batContent, string binDir, string listsDir, string? gameFilterMode, out string error)
    {
        var parent = Directory.GetParent(binDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName ?? binDir;
        var luaDir = Path.Combine(parent, "lua");
        return Parse(batContent, binDir, listsDir, gameFilterMode, YoutubeWsDefault, luaDir, out _, out error);
    }

    /// <summary>
    /// Parses a zapret 1 (.bat targeting winws.exe) or zapret 2 (.bat targeting winws2.exe) strategy.
    /// Returns null and an error message if no engine command is found or an unknown variable remains.
    /// </summary>
    public static List<string>? Parse(
        string batContent,
        string binDir,
        string listsDir,
        string? gameFilterMode,
        string? youtubeWsMode,
        string? luaDir,
        out bool isZapret2,
        out string error)
    {
        error = string.Empty;
        var command = ExtractWinwsCommand(batContent, out isZapret2);
        if (command is null)
        {
            error = "winws.exe / winws2.exe command not found in strategy";
            return null;
        }

        var resolvedLuaDir = string.IsNullOrWhiteSpace(luaDir)
            ? Path.Combine(Directory.GetParent(binDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName ?? binDir, "lua")
            : luaDir;

        var (tcp, udp) = GetGameFilterPorts(gameFilterMode);
        var (ytWsOptions, ytWsProfile) = GetYoutubeWsExpansion(youtubeWsMode, resolvedLuaDir);

        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BIN"] = WithTrailingSlash(binDir),
            ["LISTS"] = WithTrailingSlash(listsDir),
            ["LUA"] = WithTrailingSlash(resolvedLuaDir),
            ["GameFilter"] = tcp != GameFilterOffPort ? tcp : udp,
            ["GameFilterTCP"] = tcp,
            ["GameFilterUDP"] = udp,
            ["YoutubeWSOptions"] = ytWsOptions,
            ["YoutubeWSProfile"] = ytWsProfile,
        };

        var expanded = Regex.Replace(command, "%([A-Za-z0-9_]+)%",
            m => vars.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

        var args = new List<string>();
        foreach (var token in Tokenize(expanded))
        {
            if (Regex.IsMatch(token, "%[A-Za-z0-9_~]+%?"))
            {
                error = $"unsupported variable in strategy argument: {token}";
                return null;
            }
            args.Add(token);

            // Let the client's own IP list work alongside the release's ipset-all.txt.
            if (token.StartsWith("--ipset=", StringComparison.Ordinal)
                && token.EndsWith("ipset-all.txt", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--ipset=" + Path.Combine(listsDir, UserIpsetFile));
            }
        }

        if (args.Count == 0)
        {
            error = "strategy has no winws arguments";
            return null;
        }
        return args;
    }

    internal static string? ExtractWinwsCommand(string batContent) => ExtractWinwsCommand(batContent, out _);

    /// <summary>
    /// Joins the "^"-continued lines of the winws.exe / winws2.exe command and returns the text after
    /// the executable name. Properly skips blank lines after "^", matching Windows cmd.exe behavior
    /// used in Flowseal zapret 2.0.0 strategy files.
    /// </summary>
    internal static string? ExtractWinwsCommand(string batContent, out bool isZapret2)
    {
        isZapret2 = false;
        var lines = batContent.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        var capturing = false;
        var pendingContinuation = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (!capturing)
            {
                var trimmedStart = line.TrimStart();
                if (trimmedStart.StartsWith("::") || trimmedStart.StartsWith("rem ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var idx2 = line.IndexOf("winws2.exe", StringComparison.OrdinalIgnoreCase);
                var idx1 = line.IndexOf("winws.exe", StringComparison.OrdinalIgnoreCase);
                if (idx2 >= 0)
                {
                    isZapret2 = true;
                    capturing = true;
                    line = line[(idx2 + "winws2.exe".Length)..].TrimStart('"');
                }
                else if (idx1 >= 0)
                {
                    isZapret2 = false;
                    capturing = true;
                    line = line[(idx1 + "winws.exe".Length)..].TrimStart('"');
                }
                else
                {
                    continue;
                }
            }
            else if (string.IsNullOrWhiteSpace(line))
            {
                // In cmd.exe, a blank line immediately following a line ending in "^" does not end the command.
                if (pendingContinuation)
                {
                    continue;
                }
                break;
            }

            var continues = line.EndsWith('^');
            if (continues)
            {
                line = line[..^1];
            }
            sb.Append(line).Append(' ');
            pendingContinuation = continues;
            if (!continues)
            {
                break;
            }
        }

        return capturing ? sb.ToString().Trim() : null;
    }

    /// <summary>
    /// Splits on whitespace outside double quotes and drops the quotes. Outside quotes "^" escapes
    /// the next character, as in cmd: "--dpi-desync-fake-tls=^!" reaches winws as "...=!".
    /// </summary>
    internal static List<string> Tokenize(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var escaped = false;
        foreach (var ch in text)
        {
            if (escaped)
            {
                current.Append(ch);
                escaped = false;
                continue;
            }
            if (ch == '^' && !inQuotes)
            {
                escaped = true;
                continue;
            }
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }
        return result;
    }

    private static string WithTrailingSlash(string dir)
    {
        return dir.EndsWith(Path.DirectorySeparatorChar) ? dir : dir + Path.DirectorySeparatorChar;
    }
}