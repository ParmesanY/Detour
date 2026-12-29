namespace ServiceLib.Manager;

public enum ServiceHealth { Unknown, Checking, Working, Unavailable, CoreOffline }
public enum ServiceBatchHealth { Unknown, Working, Partial, CoreOffline, NoResponse, HttpErrors }

public sealed record ServiceDecision(string ServiceId, DateTime At, EConnectionMode From, EConnectionMode To,
    ServiceHealth Result = ServiceHealth.Unknown, DateTime? CheckedAt = null);

public sealed record ServiceStatus(ServiceHealth Health, DateTime? CheckedAt, EConnectionMode? Route,
    DateTime? ConnectedAt, ServiceDecision? Decision, ServiceProbeResult? Probe)
{
    public TimeSpan? CheckDuration => Health == ServiceHealth.Working ? Probe?.Total : null;
}

/// <summary>Session only. Keep preset IDs and route categories, never connection metadata or server names.</summary>
public sealed class ServiceJournal
{
    public static ServiceJournal Instance { get; } = new();
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(5);
    public const int Limit = 50;
    internal volatile ServerTrial.Review? LastTrial;
    private readonly object _gate = new();
    private readonly List<ServiceDecision> _decisions = [];
    private readonly Dictionary<string, (DateTime At, EConnectionMode? Route)> _connections = [];
    private sealed record Check(DateTime At, ServiceProbeResult Result, object Batch);
    private readonly Dictionary<string, Check> _checks = [];
    private readonly Dictionary<string, object> _pending = [];
    private static readonly string[] Defaults = ["discord", "youtube", "telegram"];
    private static readonly Dictionary<string, ConnectionPreset?> Domains = ConnectionPresets.Services
        .SelectMany(p => p.Domains.Select(d => (Host: d, Preset: p)))
        .GroupBy(pair => pair.Host, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First().Preset : null, StringComparer.OrdinalIgnoreCase);

    internal static ConnectionPreset? Match(string? host)
    {
        var name = host.AsSpan();
        if (name.EndsWith(".")) name = name[..^1];
        if (name.Length is 0 or > 253) return null;
        var lookup = Domains.GetAlternateLookup<ReadOnlySpan<char>>();
        while (true)
        {
            if (lookup.TryGetValue(name, out var preset)) return preset;
            var dot = name.IndexOf('.');
            if (dot is <= 0 or > 63 || name[0] == '-' || name[dot - 1] == '-') return null;
            foreach (var c in name[..dot])
                if (!char.IsAsciiLetterOrDigit(c) && c != '-') return null;
            name = name[(dot + 1)..];
        }
    }

    internal static ConnectionPreset? Identify(MetadataItem metadata, out bool media)
    {
        static bool Video(string host)
        {
            var name = host.AsSpan().TrimEnd('.');
            return name.Equals("googlevideo.com", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase);
        }

        media = false;
        var host = string.IsNullOrEmpty(metadata.host) ? metadata.sniffHost : metadata.host;
        if (host == null || Match(host) is not { } service) return null;
        var video = service.Id == "youtube" && Video(host);
        if (metadata.sniffHost is { Length: > 0 } sniff && !host.Equals(sniff, StringComparison.OrdinalIgnoreCase)
            && (Match(sniff) != service || Video(sniff) != video)) return null;
        media = video;
        return service;
    }

    public static List<ConnectionPreset> Pins(Config config)
    {
        var ids = config.PinnedServiceIds;
        var pins = (ids ?? []).Distinct().Select(id => ConnectionPresets.Services.FirstOrDefault(p => p.Id == id))
            .OfType<ConnectionPreset>().ToList();
        if (ids == null || pins.Count != ids.Count)
            foreach (var id in Defaults)
                if (pins.Count < Defaults.Length && pins.All(p => p.Id != id))
                    pins.Add(ConnectionPresets.Services.First(p => p.Id == id));
        return pins;
    }

    public IReadOnlyList<ServiceDecision> Decisions()
    {
        lock (_gate)
        {
            return _decisions.ToArray();
        }
    }

    public void Switched(ConnectionRule rule, DateTime now)
    {
        var preset = ConnectionPresets.Services.FirstOrDefault(p =>
            p.Target.Equals(rule.Target, StringComparison.OrdinalIgnoreCase));
        if (preset == null || rule.Mode != EConnectionMode.ZapretThenVpn)
        {
            return;
        }
        var to = ConnectionRuleCompiler.EffectiveMode(rule);
        var from = to == EConnectionMode.Vpn ? EConnectionMode.Zapret : EConnectionMode.Vpn;
        lock (_gate)
        {
            _checks.Remove(preset.Id);
            _pending.Remove(preset.Id);
            _connections.Remove(preset.Id);
            _decisions.Insert(0, new(preset.Id, now, from, to));
            if (_decisions.Count > Limit)
            {
                _decisions.RemoveAt(Limit);
            }
        }
    }

    public void CoreReloaded()
    {
        lock (_gate)
        {
            _pending.Clear();
            _checks.Clear();
            _connections.Clear();
        }
    }

    public void Observe(Config config, DateTime now, IReadOnlyList<ConnectionItem> connections)
    {
        var pins = Pins(config);
        lock (_gate)
        {
            foreach (var c in connections)
            {
                if (c.metadata == null || c.start == default || c.chains is not { Count: > 0 } tags
                    || tags.Any(t => t.StartsWith("dns", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                var at = c.start.ToLocalTime();
                if (at > now || now - at > FreshFor)
                {
                    continue;
                }
                ServiceProbe.ObserveConnection(c);
                if (Identify(c.metadata, out _) is not { } p || !pins.Contains(p)
                    || _connections.TryGetValue(p.Id, out var previous) && previous.At >= at
                    || _decisions.FirstOrDefault(d => d.ServiceId == p.Id)?.At > at) continue;
                _connections[p.Id] = (at, Route(tags));
            }
        }
    }

    private static EConnectionMode? Route(List<string> tags)
    {
        if (tags.Contains(Global.BlockTag)) return EConnectionMode.Block;
        if (tags.Contains(Global.WarpOutboundRemarks)) return EConnectionMode.Warp;
        if (tags.Contains(Global.ZapretOutboundRemarks)) return EConnectionMode.Zapret;
        if (tags.Any(t => t.StartsWith(ZapretWatchdog.SelectorPrefix, StringComparison.Ordinal)))
            return tags.Contains(Global.DirectTag) ? EConnectionMode.Zapret : EConnectionMode.Vpn;
        if (tags.Any(t => t == Global.ProxyTag || t.StartsWith(Global.ProxyTag + "-", StringComparison.Ordinal)
            || t.StartsWith(ServiceServerResolver.TagPrefix, StringComparison.Ordinal))) return EConnectionMode.Vpn;
        if (tags.Contains(Global.DirectTag) || tags.Contains(Global.RecordsTag)) return EConnectionMode.Direct;
        return null;
    }

    public ServiceStatus Read(string id, DateTime now)
    {
        lock (_gate)
        {
            var fresh = _connections.TryGetValue(id, out var c) && now - c.At >= TimeSpan.Zero && now - c.At <= FreshFor;
            var check = FreshCheck(id, now);
            var health = _pending.ContainsKey(id) ? ServiceHealth.Checking : check?.Result.Health ?? ServiceHealth.Unknown;
            return new(health, check?.At, fresh ? c.Route : null, fresh ? c.At : null,
                _decisions.FirstOrDefault(d => d.ServiceId == id), check?.Result);
        }
    }

    private Check? FreshCheck(string id, DateTime now)
        => !_pending.ContainsKey(id) && _checks.TryGetValue(id, out var check)
            && now >= check.At && now - check.At <= FreshFor ? check : null;

    // Never combine independent checks or infer a VPN outage from failed sites.
    public ServiceBatchHealth BatchHealth(Config config, DateTime now)
    {
        var pins = Pins(config);
        lock (_gate)
        {
            var checks = pins.Select(p => FreshCheck(p.Id, now)).OfType<Check>().ToArray();
            if (checks.Length == 0 || checks.Length != pins.Count || checks.Any(c => c.Batch != checks[0].Batch))
                return ServiceBatchHealth.Unknown;
            if (checks.All(c => c.Result.Health == ServiceHealth.CoreOffline)) return ServiceBatchHealth.CoreOffline;
            if (checks.All(c => c.Result.Health == ServiceHealth.Working)) return ServiceBatchHealth.Working;
            if (checks.Any(c => c.Result.Health == ServiceHealth.Working)) return ServiceBatchHealth.Partial;
            return checks.Any(c => c.Result.StatusCode != null) ? ServiceBatchHealth.HttpErrors : ServiceBatchHealth.NoResponse;
        }
    }

    public async Task CheckPinnedAsync(Config config, Func<ConnectionPreset, CancellationToken, Task<ServiceProbeResult>> probe,
        CancellationToken ct)
    {
        var batch = new object();
        using var slots = new SemaphoreSlim(3);
        await Task.WhenAll(Pins(config).Select(p => RunAsync(p, probe, ct, config, batch, slots)));
    }

    public Task CheckAsync(ConnectionPreset preset, Func<ConnectionPreset, CancellationToken, Task<ServiceProbeResult>> probe,
        CancellationToken ct, Config config) => RunAsync(preset, probe, ct, config, new object());

    // A check can finish after a reload or switch. Only the owner of the current attempt may commit it.
    private async Task RunAsync(ConnectionPreset preset, Func<ConnectionPreset, CancellationToken, Task<ServiceProbeResult>> probe,
        CancellationToken ct, Config config, object batch, SemaphoreSlim? slots = null)
    {
        ct.ThrowIfCancellationRequested();
        var id = preset.Id;
        var server = config.IndexId;
        var revision = config.RecoveryRevision;
        var network = NetworkResumeManager.Instance.NetworkGeneration;
        var ticket = new object();
        List<ConnectionRule>? rules;
        EConnectionMode? forced;
        lock (ConnectionRulesManager.RulesLock)
        {
            rules = config.ConnectionRules;
            forced = config.ConnectionRulesOverride;
        }
        lock (_gate)
        {
            if (!_pending.TryAdd(id, ticket)) return;
            _checks.Remove(id);
        }
        bool IsCurrent() => _pending.GetValueOrDefault(id) == ticket && ReferenceEquals(config.ConnectionRules, rules)
            && forced == config.ConnectionRulesOverride && server == config.IndexId && revision == config.RecoveryRevision
            && network == NetworkResumeManager.Instance.NetworkGeneration;
        var entered = false;
        try
        {
            if (slots != null)
            {
                await slots.WaitAsync(ct);
                entered = true;
                lock (ConnectionRulesManager.RulesLock)
                lock (_gate)
                    if (!IsCurrent()) return;
            }
            var result = await probe(preset, ct);
            ct.ThrowIfCancellationRequested();
            lock (ConnectionRulesManager.RulesLock)
            lock (_gate)
            {
                if (!IsCurrent()) return;
                var now = DateTime.Now;
                _checks[id] = new(now, result, batch);
                var index = _decisions.FindIndex(d => d.ServiceId == id);
                var rule = SiteCheckManager.FindRule(rules, SiteCheckManager.ServiceProbeHost(preset));
                if (index >= 0 && forced == null && rule?.Mode == EConnectionMode.ZapretThenVpn
                    && rule.Target.Equals(preset.Target, StringComparison.OrdinalIgnoreCase)
                    && ConnectionRuleCompiler.EffectiveMode(rule) == _decisions[index].To)
                {
                    _decisions[index] = _decisions[index] with { Result = result.Health, CheckedAt = now };
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (_pending.GetValueOrDefault(id) == ticket) _pending.Remove(id);
            }
            if (entered) slots!.Release();
        }
    }
}
