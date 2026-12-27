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
    private readonly object _gate = new();
    private readonly List<ServiceDecision> _decisions = [];
    private readonly Dictionary<string, (DateTime At, EConnectionMode? Route)> _connections = [];
    private sealed record Check(DateTime At, ServiceProbeResult Result, object Batch);
    private readonly Dictionary<string, Check> _checks = [];
    private readonly Dictionary<string, object> _pending = [];

    public static List<ConnectionPreset> Pins(Config config)
    {
        var ids = (config.PinnedServiceIds ?? []).Concat(["discord", "youtube", "telegram"]);
        return ids.Distinct().Select(id => ConnectionPresets.Services.FirstOrDefault(p => p.Id == id))
            .OfType<ConnectionPreset>().Take(3).ToList();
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
                var host = string.IsNullOrEmpty(c.metadata?.host) ? c.metadata?.sniffHost : c.metadata.host;
                if (string.IsNullOrEmpty(host) || c.start == default || c.chains is not { Count: > 0 } tags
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
                foreach (var p in pins)
                {
                    if (_connections.TryGetValue(p.Id, out var previous) && previous.At >= at)
                    {
                        continue;
                    }
                    if (p.Domains.Any(d => host.Equals(d, StringComparison.OrdinalIgnoreCase)
                        || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase))
                        && !(_decisions.FirstOrDefault(d => d.ServiceId == p.Id)?.At > at))
                    {
                        _connections[p.Id] = (at, Route(tags));
                    }
                }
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

    // Never combine independent checks, or call three failed sites a confirmed VPN outage.
    public ServiceBatchHealth BatchHealth(Config config, DateTime now)
    {
        var pins = Pins(config);
        lock (_gate)
        {
            var checks = pins.Select(p => FreshCheck(p.Id, now)).OfType<Check>().ToArray();
            if (checks.Length != 3 || checks.Any(c => c.Batch != checks[0].Batch)) return ServiceBatchHealth.Unknown;
            if (checks.All(c => c.Result.Health == ServiceHealth.CoreOffline)) return ServiceBatchHealth.CoreOffline;
            if (checks.All(c => c.Result.Health == ServiceHealth.Working)) return ServiceBatchHealth.Working;
            if (checks.Any(c => c.Result.Health == ServiceHealth.Working)) return ServiceBatchHealth.Partial;
            return checks.Any(c => c.Result.StatusCode != null) ? ServiceBatchHealth.HttpErrors : ServiceBatchHealth.NoResponse;
        }
    }

    public Task CheckPinnedAsync(Config config, Func<ConnectionPreset, CancellationToken, Task<ServiceProbeResult>> probe,
        CancellationToken ct)
    {
        var batch = new object();
        return Task.WhenAll(Pins(config).Select(p => RunAsync(p, probe, ct, config, batch)));
    }

    public Task CheckAsync(ConnectionPreset preset, Func<ConnectionPreset, CancellationToken, Task<ServiceProbeResult>> probe,
        CancellationToken ct, Config config) => RunAsync(preset, probe, ct, config, new object());

    // A check can finish after a reload or switch. Only the owner of the current attempt may commit it.
    private async Task RunAsync(ConnectionPreset preset, Func<ConnectionPreset, CancellationToken, Task<ServiceProbeResult>> probe,
        CancellationToken ct, Config config, object batch)
    {
        ct.ThrowIfCancellationRequested();
        var id = preset.Id;
        var server = config.IndexId;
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
        try
        {
            var result = await probe(preset, ct);
            ct.ThrowIfCancellationRequested();
            lock (ConnectionRulesManager.RulesLock)
            lock (_gate)
            {
                if (_pending.GetValueOrDefault(id) != ticket || !ReferenceEquals(config.ConnectionRules, rules)
                    || forced != config.ConnectionRulesOverride || server != config.IndexId) return;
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
        }
    }
}
