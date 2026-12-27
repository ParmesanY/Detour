namespace ServiceLib.Handler;

/// <summary>Parse into memory. Neither a failed line nor an abandoned preview can change a profile.</summary>
internal sealed class ServerBatch
{
    internal List<ProfileItem> Profiles { get; } = [];
    internal Dictionary<string, string> Files { get; } = [];
    internal int Invalid { get; private set; }
    internal int Filtered { get; private set; }
    internal int Duplicates { get; set; }
    internal bool RawConfig { get; private set; }
    private int _subscriptions;

    internal static async Task<ServerBatch> ParseAsync(Config config, string data, string id, SubItem? sub, bool isSub)
    {
        var batch = new ServerBatch();
        data = data.Trim().TrimStart('\uFEFF').TrimStart();
        if (data.Length > 0 && data.All(c => char.IsAsciiLetterOrDigit(c) || char.IsWhiteSpace(c) || c is '/' or '+' or '-' or '_' or '=')
            && Utils.Base64Decode(data).Trim().TrimStart('\uFEFF').TrimStart() is { Length: > 0 } decoded)
            data = decoded;
        if (data.Length == 0 || data.StartsWith('<') || HtmlPageFmt.IsHtmlPage(data))
        {
            batch.Invalid++;
            return batch;
        }

        List<ProfileItem> items = [];
        if (data.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) && data.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            items = WireguardFmt.ResolveConfig(data) ?? [];
            batch.Invalid += data.Split('\n').Count(s => s.Trim().Equals("[Peer]", StringComparison.OrdinalIgnoreCase)) - items.Count;
        }
        else if (data[0] is '{' or '[')
        {
            var json = JsonUtils.ParseJson(data);
            if (json is JsonArray array)
            {
                foreach (var node in array)
                    items.AddRange(batch.ReadJson(node, sub));
            }
            else
                items = batch.ReadJson(json, sub);
        }
        else if (data.Contains("://") && (!LooksLikeYaml(data) || data.Split('\n').Any(line =>
            line.TrimStart() is { } value && value.IndexOf("://", StringComparison.Ordinal) is > 0 and var end
            && Uri.CheckSchemeName(value[..end]))))
        {
            var lines = data.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => !line.StartsWith('#') && !line.StartsWith("//")).ToList();
            var unique = isSub ? lines.Distinct(StringComparer.Ordinal).ToList() : lines;
            batch.Duplicates = lines.Count - unique.Count;
            var inner = new List<string>();
            foreach (var line in unique)
            {
                if (line.StartsWith(Global.InnerUriProtocol, StringComparison.OrdinalIgnoreCase))
                    inner.Add(line);
                else if (!isSub && ProviderSubscription.ExtractSubscriptionUrl(line) is { } url)
                    batch._subscriptions += await ConfigHandler.AddSubItem(config, url) == 0 ? 1 : 0;
                else if (!isSub && (line.StartsWith(Global.HttpsProtocol) || line.StartsWith(Global.HttpProtocol)))
                    batch._subscriptions += await ConfigHandler.AddSubItem(config, line) == 0 ? 1 : 0;
                else if (FmtHandler.ResolveConfig(line, out _) is { } profile)
                    items.Add(profile);
                else
                    batch.Invalid++;
            }
            if (inner.Count > 0)
            {
                var parsed = InnerFmt.Resolve(string.Join('\n', inner), id, batch.Files) ?? [];
                batch.Invalid += inner.Count - parsed.Count;
                items.AddRange(parsed);
            }
        }
        else
        {
            var custom = sub?.CustomCoreType == null
                ? ClashFmt.ResolveFull(data, sub?.Remarks, batch.Files) ?? Hysteria2Fmt.ResolveFull2(data, sub?.Remarks, batch.Files)
                : null;
            if (custom != null)
            {
                custom.ConfigType = EConfigType.Custom;
                items.Add(custom);
            }
            else if (sub?.CustomCoreType != null && LooksLikeYaml(data))
                items.Add(batch.Raw(data, "yaml", sub));
            else
                batch.Invalid += Math.Max(1, data.Split('\n').Count(s => !string.IsNullOrWhiteSpace(s) && !s.TrimStart().StartsWith('#')));
        }

        Regex? filter = null;
        if (isSub && sub?.Filter is { Length: > 0 } pattern)
        {
            try { filter = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(2)); }
            catch (ArgumentException) { batch.Invalid++; return batch; }
        }
        var resolver = isSub && sub?.PreResolver is { Length: > 0 } dns ? EndpointResolveManager.BuildDnsClient(dns) : null;
        var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in items)
        {
            profile.Subid = id;
            profile.IsSub = isSub;
            profile.Remarks ??= string.Empty;
            if (profile.ConfigType == EConfigType.Custom) profile.PreSocksPort = sub?.PreSocksPort;
            if (await NormalizeAsync(config, profile) != 0 || isSub && !profile.IsValid())
            {
                batch.Invalid++;
                continue;
            }
            try
            {
                if (filter != null && !filter.IsMatch(profile.Remarks))
                {
                    batch.Filtered++;
                    continue;
                }
            }
            catch (RegexMatchTimeoutException) { batch.Invalid++; return batch; }
            if (resolver != null && !profile.IsComplex() && profile.ConfigType != EConfigType.Outbound
                && profile.Address.IsNotEmpty() && !Utils.IsIpAddress(profile.Address))
            {
                if (!cache.TryGetValue(profile.Address, out var address))
                {
                    var ips = await resolver.ResolveIpv46Async(profile.Address);
                    cache[profile.Address] = address = ips.FirstOrDefault()?.ToString() ?? profile.Address;
                }
                profile.Address = address;
            }
            batch.Profiles.Add(profile);
        }

        if (isSub && batch.Profiles.Any(p => p.ConfigType.IsGroupType()))
        {
            // A filtered child would leave a chain pointing to an id that will never be inserted.
            var ids = batch.Profiles.Select(p => p.IndexId).ToHashSet();
            batch.Invalid += batch.Profiles.Count(p => p.ConfigType.IsGroupType()
                && Utils.String2List(p.GetProtocolExtra().ChildItems)?.Any(id => !ids.Contains(id)) == true);
        }
        return batch;
    }

    private static bool LooksLikeYaml(string text)
        => text.StartsWith("---") || text.Split('\n').Any(line =>
            line.TrimStart() is { Length: > 0 } s && s[0] != '#' && s.IndexOf(':') is > 0 and var i
            && !s[..i].Any(char.IsWhiteSpace) && (i == s.Length - 1 || char.IsWhiteSpace(s[i + 1])));

    private List<ProfileItem> ReadJson(JsonNode? node, SubItem? sub)
    {
        if (node is JsonObject obj)
        {
            var data = obj.ToJsonString();
            if (obj["servers"] is JsonArray || obj["server_port"] != null && obj["method"] != null)
            {
                var sip = ShadowsocksFmt.ResolveSip008(obj["servers"] == null ? $"[{data}]" : data);
                if (sip is { Count: > 0 }) return sip;
            }

            var core = sub?.CustomCoreType;
            var name = sub?.Remarks;
            if (core is null or ECoreType.Xray && V2rayFmt.ResolveToCustom(data, name, Files) is { Count: > 0 } xray)
                return xray;
            if (core is null or ECoreType.sing_box && SingboxFmt.ResolveToCustom(data, name, Files) is { Count: > 0 } sing)
                return sing;
            if (core == null && Hysteria2Fmt.ResolveFull2(data, name, Files) is { } hy)
            {
                hy.ConfigType = EConfigType.Custom;
                return [hy];
            }
            if (core != null && core is not (ECoreType.Xray or ECoreType.sing_box) && obj.Count > 0)
                return [Raw(data, "json", sub!)];
        }
        Invalid++;
        return [];
    }

    private ProfileItem Raw(string data, string extension, SubItem sub)
    {
        RawConfig = true;
        var name = $"{Guid.NewGuid():D}.{extension}";
        Files.Add(name, data);
        return new ProfileItem { CoreType = sub.CustomCoreType, ConfigType = EConfigType.Custom, Address = name, Remarks = sub.Remarks };
    }

    private static Task<int> NormalizeAsync(Config config, ProfileItem profile) => profile.ConfigType switch
    {
        EConfigType.VMess => ConfigHandler.AddVMessServer(config, profile, false),
        EConfigType.Shadowsocks => ConfigHandler.AddShadowsocksServer(config, profile, false),
        EConfigType.HTTP => ConfigHandler.AddHttpServer(config, profile, false),
        EConfigType.SOCKS => ConfigHandler.AddSocksServer(config, profile, false),
        EConfigType.Trojan => ConfigHandler.AddTrojanServer(config, profile, false),
        EConfigType.VLESS => ConfigHandler.AddVlessServer(config, profile, false),
        EConfigType.Hysteria2 => ConfigHandler.AddHysteria2Server(config, profile, false),
        EConfigType.TUIC => ConfigHandler.AddTuicServer(config, profile, false),
        EConfigType.WireGuard => ConfigHandler.AddWireguardServer(config, profile, false),
        EConfigType.Anytls => ConfigHandler.AddAnytlsServer(config, profile, false),
        EConfigType.Naive => ConfigHandler.AddNaiveServer(config, profile, false),
        EConfigType.MASQUE => ConfigHandler.AddMasqueServer(config, profile, false),
        EConfigType.PolicyGroup or EConfigType.ProxyChain or EConfigType.Outbound or EConfigType.Custom
            => ConfigHandler.AddServerCommon(config, profile, false),
        _ => Task.FromResult(-1),
    };

    internal async Task<int> AppendAsync(Config config)
    {
        if (Profiles.Count > 0)
        {
            await WithNewFilesAsync(Profiles, Files, () => SQLiteHelper.Instance.InsertAllAsync(Profiles));
            AppendSort(Profiles);
        }
        var count = _subscriptions + Profiles.Count;
        if (count > 0) await ConfigHandler.SaveConfig(config);
        return count == 0 ? -1 : count;
    }

    internal static void AppendSort(IEnumerable<ProfileItem> added)
    {
        var sort = ProfileExManager.Instance.GetMaxSort();
        if (sort > 0)
            foreach (var profile in added)
                ProfileExManager.Instance.SetSort(profile.IndexId, ++sort);
    }

    internal static bool IsFile(ProfileItem profile) => profile.ConfigType is EConfigType.Custom or EConfigType.Outbound;

    internal static async Task WithNewFilesAsync(IEnumerable<ProfileItem> profiles, Dictionary<string, string> files, Func<Task> commit)
    {
        List<string> created = [];
        try
        {
            foreach (var profile in profiles.Where(IsFile).DistinctBy(p => p.Address))
            {
                var name = profile.Address;
                if (!files.TryGetValue(name, out var content) || name != Path.GetFileName(name) || string.IsNullOrWhiteSpace(content))
                    throw new InvalidDataException();
                var path = Utils.GetConfigPath(name);
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(path);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }
            await commit();
        }
        catch
        {
            foreach (var path in created)
                try { File.Delete(path); } catch (IOException) { }
            throw;
        }
    }
}
