namespace ServiceLib.Manager;

/// <summary>Local explanation of the compiled connection rules, independent of the live site check.</summary>
internal static class RulePreview
{
    internal sealed record Query(string? Host, IPAddress? Ip, string Process, string Network, int Port)
    {
        internal static Query? Parse(string input, string application = "", bool udp = false)
        {
            var text = input.Trim();
            var process = application.Trim().Trim('"');
            if (process.Length == 0 && !text.Contains("://") &&
                (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || text.Contains('\\') || text.StartsWith('/')))
            {
                process = text.Trim('"');
                text = "";
            }
            if (process.Any(char.IsControl) || process.Contains("://") || text.Any(char.IsControl)) return null;
            var network = udp ? "udp" : "tcp";
            if (text.Length == 0) return process.Length == 0 ? null : new(null, null, process, network, 443);
            if (IPAddress.TryParse(text, out var address) && ConnectionRuleParser.IsIpOrCidr(text))
                return new(null, address, process, network, 443);
            if (ConnectionRuleParser.IsIpOrCidr(text) || !Uri.TryCreate(text.Contains("://") ? text : "https://" + text,
                UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Port <= 0 ||
                uri.UserInfo.Length > 0) return null;
            var host = uri.IdnHost.TrimEnd('.');
            if (IPAddress.TryParse(host, out address)) return new(null, address, process, network, uri.Port);
            if (Uri.CheckHostName(host) != UriHostNameType.Dns) return null;
            return new(host, null, process, network, uri.Port);
        }
    }

    internal sealed record Result(string? Outbound, int Number, ConnectionRule? Rule, string Pattern,
        List<int> Disabled, List<int> Shadowed, EConnectionMode? Override, bool Live, bool WarpFallback, bool Tun = false)
    {
        internal bool Direct => Outbound is Global.DirectTag or Global.RecordsTag or Global.ZapretOutboundRemarks;
        internal bool Block => Outbound == Global.BlockTag;
    }

    // null is a possible match (external lists, DNS, a missing process path). It outranks later matches.
    internal static Result Evaluate(Config config, Query query, bool live = false, bool sing = false,
        IReadOnlyList<int>? sourceLines = null, string? routingStrategy = null)
    {
        var origins = new Dictionary<RulesItem, ConnectionRule>();
        var selectors = live ? new Dictionary<string, ConnectionRule>() : null;
        var compiled = ConnectionRulesManager.Instance.Compile(config, selectors, (row, rule) => origins[row] = rule);
        var rules = config.ConnectionRules ?? [];
        int Line(int i) => sourceLines?[i] ?? i + 1;
        var disabled = rules.Select((r, i) => (r, i)).Where(t => !t.r.Enabled).Select(t => Line(t.i)).ToList();
        var later = new List<int>();
        // Legacy protection puts a sing-box inbound in front of Xray.
        sing |= config.TunModeItem is { EnableTun: true, EnableLegacyProtect: true };
        var strategy = !sing && routingStrategy.IsNotEmpty() ? routingStrategy : config.RoutingBasicItem?.DomainStrategy;
        var resolveIp = strategy == Global.IPOnDemand;
        var tun = config.TunModeItem;
        var blocked = TunBlock(tun, query, sing, resolveIp);
        Result? first = null;
        if (blocked != false)
            first = new(blocked == true ? Global.BlockTag : null, 0, null, "", disabled, later, null, false, false, Tun: true);
        else if (query.Port == 53 && (sing ? !string.Equals(tun?.DnsMode, "disabled", StringComparison.OrdinalIgnoreCase)
            : tun?.EnableTun == true))
            first = new(Global.DnsOutboundTag, 0, null, "", disabled, later, null, false, false);
        Result? fallback = null;
        foreach (var row in compiled.RoutingRules)
        {
            var afterMiss = strategy == Global.IPIfNonMatch && query.Host != null && row.Ip?.Count > 0;
            var match = Matches(row, query, resolveIp || afterMiss, out var pattern);
            if (match == false) continue;
            var origin = origins.GetValueOrDefault(row);
            var number = origin == null ? 0 : Line(rules.IndexOf(origin));
            if (afterMiss)
            {
                fallback ??= new(null, number, origin, pattern, disabled, later, config.ConnectionRulesOverride, false, false);
                continue;
            }
            if (first != null)
            {
                if (match == true && number > 0 && number != first.Number && !later.Contains(number)) later.Add(number);
                continue;
            }

            var outbound = row.OutboundTag;
            var switching = selectors?.ContainsKey(row.Id) == true;
            if (switching && origin?.FallbackActive == false) outbound = Global.DirectTag;
            var warpFallback = outbound == Global.WarpOutboundRemarks && !WarpProxyManager.Instance.IsRunning;
            if (warpFallback || config.EmergencyItem?.Active == true &&
                outbound?.StartsWith(ServiceServerResolver.TagPrefix, StringComparison.Ordinal) == true)
                outbound = Global.ProxyTag;

            first = new(match == null ? null : outbound, number, origin, pattern, disabled, later,
                config.ConnectionRulesOverride, switching, warpFallback);
        }
        return first ?? fallback ?? new("default", 0, null, "", disabled, later, config.ConnectionRulesOverride, false, false);
    }

    private static bool? TunBlock(TunModeItem? tun, Query query, bool sing, bool resolveIp)
    {
        if (tun?.EnableTun != true) return false;
        if (!sing)
        {
            var rules = JsonUtils.Deserialize<List<RulesItem>>(EmbedUtils.GetEmbedText(Global.V2raySampleTunRules))
                ?? throw new InvalidDataException();
            foreach (var row in rules)
            {
                if (row.OutboundTag != Global.BlockTag || row.Ip?.Count > 0 && query.Host == null && query.Ip == null) continue;
                var match = Matches(row, query, resolveIp, out _);
                if (match != false) return match;
            }
            return false;
        }

        // sing-box resolves names after the inbound rules. The adapter's own address is dropped, not its peer.
        var rejects = JsonUtils.Deserialize<List<Rule4Sbox>>(EmbedUtils.GetEmbedText(Global.TunSingboxRulesFileName))
            ?? throw new InvalidDataException();
        if (rejects.Any(r => r.action == "reject" && r.network?.Contains(query.Network) != false
            && r.port?.Contains(query.Port) != false
            && r.ip_cidr?.Any(ip => SiteAutoFixPolicy.MatchesIp(query.Ip, ip) == true) != false)) return true;
        bool Own(string address) => IPAddress.TryParse(address.Split('/')[0], out var ip) && ip.Equals(query.Ip);
        return Own(tun.IPv4Address.NullIfEmpty() ?? Global.TunIPv4Address.First())
            || tun.EnableIPv6Address && Own(tun.IPv6Address.NullIfEmpty() ?? Global.TunIPv6Address.First());
    }

    private static bool? Matches(RulesItem row, Query query, bool resolveIp, out string pattern)
    {
        pattern = "";
        if (!row.Enabled || row.RuleType == ERuleType.DNS) return false;
        if (row.Network.IsNotEmpty() && !row.Network.Split(',').Contains(query.Network)) return false;
        if (row.Port.IsNotEmpty())
        {
            var match = Any([.. row.Port.Split(',')], part =>
            {
                var range = part.Split('-', 2);
                if (!int.TryParse(range[0], out var start) || !int.TryParse(range[^1], out var end) || start > end)
                    return null;
                return query.Port >= start && query.Port <= end;
            }, out pattern);
            if (match != true) return match;
        }
        if (row.InboundTag?.Count > 0 || row.Protocol?.Count > 0) return null;

        var appOnly = query.Ip == null && query.Host == null;
        if (row.Domain is { Count: > 0 } domains)
            return Any(domains, name => appOnly ? null : query.Host == null ? false :
                SiteAutoFixPolicy.MatchesDomain(name, query.Host), out pattern);

        if (row.Process is { Count: > 0 } processes)
        {
            if (query.Process.Length == 0) return false;
            var path = query.Process.Replace('\\', '/');
            var meta = new MetadataItem { process = path.Split('/')[^1], processPath = path.Contains('/') ? path : null };
            var process = Any(processes, name => SiteAutoFixPolicy.MatchesProcess(meta, name.Replace('\\', '/')), out pattern);
            if (row.ProcessAndIp != true || process == false) return process;
            var both = Any(row.Ip ?? [], ip => SiteAutoFixPolicy.MatchesIp(query.Ip, ip), out _);
            return both == false ? false : process == true && both == true ? true : null;
        }

        if (row.Ip is { Count: > 0 } ips)
            return Any(ips, ip => query.Ip == null && !resolveIp && !appOnly ? false :
                SiteAutoFixPolicy.MatchesIp(query.Ip, ip), out pattern);
        return row.Port.IsNotEmpty() ? true : null;
    }

    private static bool? Any(List<string> patterns, Func<string, bool?> match, out string pattern)
    {
        pattern = "";
        foreach (var target in patterns)
        {
            var result = match(target);
            if (result == true)
            {
                pattern = target;
                return true;
            }
            if (result == null && pattern.Length == 0) pattern = target;
        }
        return pattern.Length == 0 ? false : null;
    }

    internal static async Task<string> CompareAsync(Config before, Config after, Query query, IReadOnlyList<int>? sourceLines = null)
    {
        var app = AppManager.Instance;
        var main = await app.GetProfileItem(before.IndexId);
        var core = main == null ? null : (ECoreType?)app.GetCoreType(main, main.ConfigType);
        var sing = core == ECoreType.sing_box;
        var template = await app.GetFullConfigTemplateItem(sing ? ECoreType.sing_box : ECoreType.Xray);
        var routing = await SQLiteHelper.Instance.TableAsync<RoutingItem>().FirstOrDefaultAsync(item => item.IsActive);
        var custom = main?.ConfigType == EConfigType.Custom;
        var live = Utils.IsWindows() && sing && !custom && template?.Enabled != true && before.EmergencyItem?.Active != true;
        var old = Evaluate(before, query, live, sing, routingStrategy: routing?.DomainStrategy);
        var next = Evaluate(after, query, live, sing, sourceLines, routing?.DomainStrategy);
        var (_, candidates) = await ServiceServerResolver.LoadCandidatesAsync(custom && core == ECoreType.Xray);
        var text = new StringBuilder();
        text.AppendLine($"{query.Network.ToUpperInvariant()} · {query.Port}");
        if (custom || template?.Enabled == true || core is not (ECoreType.sing_box or ECoreType.Xray))
            text.AppendLine(AppText.PreviewCustom);
        if (query.Process.Length > 0) text.AppendLine(AppText.PreviewProcessHint);
        else if ((before.ConnectionRules ?? []).Concat(after.ConnectionRules ?? []).Any(r => r.Enabled
            && ConnectionRuleParser.GetTargetKind(r.Target) == EConnectionTarget.Process))
            text.AppendLine(AppText.PreviewNoApp);
        Describe(text, AppText.PreviewBefore, old, main, candidates, sing);
        Describe(text, AppText.PreviewAfter, next, main, candidates, sing);
        if (next.Direct && !old.Direct) text.AppendLine(AppText.PreviewDirect);
        if (old.Block && !next.Block) text.AppendLine(AppText.PreviewUnblocked);
        if (SwitchPause.Instance.HasApp && old.Outbound != next.Outbound) text.AppendLine(AppText.PreviewProtected);
        return text.ToString().TrimEnd();
    }

    internal static void Describe(StringBuilder text, string heading, Result result, ProfileItem? main,
        IReadOnlyList<ServiceServerResolver.Candidate> candidates, bool sing)
    {
        var tag = result.Outbound;
        var mode = tag switch
        {
            null => AppText.PreviewUnknown,
            "default" => AppText.PreviewDefault,
            Global.DnsOutboundTag => AppText.PreviewDns,
            Global.BlockTag => AppText.ModeBlock,
            Global.DirectTag or Global.RecordsTag or Global.ZapretOutboundRemarks => AppText.ModeDirect,
            Global.WarpOutboundRemarks => "WARP",
            _ => AppText.ModeVpn
        };
        text.AppendLine().AppendLine($"{heading}  ·  {mode}");
        if (result.Rule is { } source)
        {
            text.AppendLine($"#{result.Number}  {source.Target}  ·  {(tag == null ? AppText.PreviewUnknownHint : AppText.PreviewFirst)}");
            if (result.Direct && (result.Override ?? ConnectionRuleCompiler.EffectiveMode(source)) == EConnectionMode.Zapret)
                text.AppendLine(AppText.PreviewZapret);
            if (source.Target.StartsWith('@'))
            {
                var (domains, ips, apps) = ConnectionRuleCompiler.Expand(source, []);
                text.AppendLine(string.Format(AppText.PreviewPreset, domains.Count, ips.Count, apps.Count));
            }
            if (result.Pattern.Length > 0 && result.Pattern != source.Target)
                text.AppendLine($"↳ {result.Pattern}");
            if (source.Mode == EConnectionMode.ZapretThenVpn || result.Live)
                text.AppendLine(AppText.PreviewHybrid);
        }
        else if (result.Tun) text.AppendLine(tag == null ? AppText.PreviewTunDns : AppText.PreviewTun);
        else if (tag != "default") text.AppendLine(AppText.PreviewService);
        if (result.Override is { } forced)
            text.AppendLine($"{AppText.RulesOverride} · {AppText.ModeName(forced)}");
        if (result.WarpFallback) text.AppendLine(AppText.PreviewWarpFallback);
        if (tag == Global.ProxyTag) text.AppendLine(AppText.RuleServerMain);
        if (tag?.StartsWith(ServiceServerResolver.TagPrefix, StringComparison.Ordinal) == true)
            DescribeServers(text, tag[ServiceServerResolver.TagPrefix.Length..], main, candidates, sing);
        if (result.Disabled.Count > 0)
            text.AppendLine($"{AppText.PreviewDisabled}  #{string.Join(", #", result.Disabled)}");
        if (result.Shadowed.Count > 0)
            text.AppendLine($"{AppText.PreviewLater}  #{string.Join(", #", result.Shadowed)}");
    }

    private static void DescribeServers(StringBuilder text, string value, ProfileItem? main,
        IReadOnlyList<ServiceServerResolver.Candidate> all, bool sing)
    {
        var names = ServiceServerResolver.SplitList(value);
        foreach (var name in names)
        {
            if (ConnectionRuleParser.IsAutoServer(name))
            {
                text.AppendLine(AppText.PreviewAuto);
                continue;
            }

            var match = ServiceServerResolver.Lookup(name, main?.Subid, all);
            var note = match.Count switch
            {
                0 => AppText.PreviewMissing,
                > 1 => AppText.PreviewAmbiguous,
                _ when match.Exact => AppText.PreviewExact,
                _ => $"{AppText.PreviewPartial} · {match.Server!.Remarks}"
            };
            if (match.Server?.Delay < 0) note += $" · {AppText.PreviewFailed}";
            if (match.Server != null && match.Server.IndexId == main?.IndexId) note += $" · {AppText.RuleServerMain}";
            text.AppendLine($"{name} · {note}");
        }
        if (sing && names.Count > 1)
        {
            var members = ServiceServerResolver.FindAll(names, main?.Subid, all);
            var initial = members.FirstOrDefault();
            text.AppendLine($"→ {(initial == null || initial.IndexId == main?.IndexId ? AppText.RuleServerMain : initial.Remarks)}");
            if (members.Count > 1) text.AppendLine(AppText.PreviewSelector);
            return;
        }

        var id = names.Count > 1
            ? ServiceServerResolver.PickFirstAlive(names, main?.IndexId ?? "", main?.Subid, all)
            : ServiceServerResolver.Pick(value, main?.IndexId ?? "", main?.Subid, all);
        var selected = id == null ? AppText.RuleServerMain : all.First(c => c.IndexId == id).Remarks;
        text.AppendLine($"→ {selected}");
    }
}
