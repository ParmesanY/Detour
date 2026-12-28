namespace ServiceLib.Manager;

/// <summary>One editor save. A later manual or automatic change invalidates its undo.</summary>
internal sealed class RuleEdit
{
    internal sealed record Snapshot(string Rules, EConnectionMode? Mode)
    {
        internal static Snapshot Read(Config config)
        {
            lock (ConnectionRulesManager.RulesLock)
            {
                var rules = JsonUtils.Serialize(config.ConnectionRules ?? [], false);
                if (rules.Length == 0) throw new InvalidDataException();
                return new(rules, config.ConnectionRulesOverride);
            }
        }

        internal void Restore(Config config)
        {
            config.ConnectionRules = JsonUtils.Deserialize<List<ConnectionRule>>(Rules) ?? throw new InvalidDataException();
            config.ConnectionRulesOverride = Mode;
        }
    }

    private readonly Snapshot _before;
    private readonly Snapshot _after;
    private readonly long _revision;
    private readonly string _profile;

    internal RuleEdit(Config before, Config after)
    {
        _revision = before.RecoveryRevision;
        _profile = before.IndexId;
        _before = Snapshot.Read(before);
        _after = Snapshot.Read(after);
    }

    internal bool Changed => _before != _after;

    internal bool Current(Config config, bool applied = false) =>
        config.IndexId == _profile && config.RecoveryRevision == _revision && Snapshot.Read(config) == (applied ? _after : _before);

    internal Config Prepare(Config config)
    {
        var draft = config.RuleDraft();
        _after.Restore(draft);
        return draft;
    }

    internal async Task<bool> ApplyAsync(Config config, bool undo = false, Func<Config, Task<int>>? save = null)
    {
        var (expected, next) = undo ? (_after, _before) : (_before, _after);
        List<ConnectionRule> applied;
        lock (ConnectionRulesManager.RulesLock)
        {
            if (Snapshot.Read(config) != expected) return false;
            if (!Changed) return true;
            next.Restore(config);
            applied = config.ConnectionRules;
        }

        var saved = false;
        try { saved = await (save ?? ConfigHandler.SaveConfig)(config) == 0; }
        catch (Exception ex) { Logging.SaveLog($"Save connection rules: {ex.GetType().Name}"); }
        lock (ConnectionRulesManager.RulesLock)
        {
            if (!ReferenceEquals(config.ConnectionRules, applied) || Snapshot.Read(config) != next) return false;
            if (!saved) expected.Restore(config);
            return saved;
        }
    }
}
