namespace ServiceLib.Handler;

/// <summary>A one-use comparison with a session-only undo per subscription.</summary>
internal sealed class SubscriptionUpdate
{
    private static readonly ConcurrentDictionary<string, SubscriptionUpdate> History = new();
    // Keep the published undo in the same order as the database commits.
    private static readonly SemaphoreSlim Writes = new(1, 1);
    private readonly Config _config;
    private readonly Func<bool> _guard;
    private readonly string _active;
    private readonly long _revision;
    private readonly string _source;
    private readonly List<ProfileItem> _original;
    private readonly Dictionary<string, string> _oldFiles = [];
    private readonly List<(string Target, string Name)> _references;
    private ServerBatch _batch = new();
    private bool _parsed;
    private string? _selected;

    internal string Id { get; }
    internal string Title { get; }
    internal List<ProfileItem> Before { get; }
    internal List<ProfileItem> After => _batch.Profiles;
    internal List<ProfileItem> Added { get; private set; } = [];
    internal List<ProfileItem> Removed { get; private set; } = [];
    internal List<ProfileItem> Changed { get; private set; } = [];
    internal sealed record RuleImpact(string Target, string Name, int OldCount, int NewCount, int Elsewhere,
        ServiceServerResolver.Match Old, ServiceServerResolver.Match New);
    internal List<RuleImpact> References { get; private set; } = [];
    internal int Invalid => _batch.Invalid;
    internal int Filtered => _batch.Filtered;
    internal int Duplicates => _batch.Duplicates;
    internal bool Ambiguous { get; private set; }
    internal bool ActiveRemoved => Removed.Any(p => p.IndexId == _active);
    internal bool ActiveChanged => Changed.Any(p => p.IndexId == _active);
    internal bool ActiveHere => Before.Any(p => p.IndexId == _active);
    internal bool Complete => Invalid == 0 && After.Count > 0;
    internal bool Unchanged => Complete && Added.Count + Removed.Count + Changed.Count == 0;
    internal bool Safe => Complete && (Unchanged || Removed.Count + Changed.Count == 0 && !Ambiguous && !_batch.RawConfig
        && !References.Any(r => r.Old != r.New || r.OldCount != r.NewCount && r.NewCount > 1));

    private readonly SubItem _sub;

    private SubscriptionUpdate(Config config, SubItem sub, Func<bool> guard, List<ProfileItem> original)
    {
        _config = config;
        _sub = sub;
        Id = sub.Id;
        Title = sub.Remarks;
        _source = Source(sub);
        _revision = config.RecoveryRevision;
        _active = config.IndexId ?? "";
        _guard = guard;
        _original = original;
        Before = original.Where(p => p.IsSub).ToList();
        _references = RuleReferences();
        foreach (var profile in Before.Where(ServerBatch.IsFile))
            _oldFiles[profile.Address] = ReadFile(profile.Address);
    }

    private static string ReadFile(string name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.Contains(':'))
            throw new InvalidDataException();
        return File.ReadAllText(Utils.GetConfigPath(name));
    }

    // Counters can change independently of the subscription's content and import settings.
    private static string Source(SubItem item)
    {
        var copy = JsonUtils.DeepCopy(item) ?? throw new InvalidDataException();
        copy.InfoUsed = copy.InfoExpire = copy.InfoTotal = copy.UpdateTime = 0;
        return JsonUtils.Serialize(copy, false);
    }

    private List<(string Target, string Name)> RuleReferences()
    {
        lock (ConnectionRulesManager.RulesLock)
            return (_config.ConnectionRules ?? []).Concat((_config.ConnectionRuleProfiles ?? []).SelectMany(profile => profile.Rules))
                .SelectMany(rule => ServiceServerResolver.SplitList(rule.Server)
                    .Select(name => (rule.Target, name)))
                .Distinct().ToList();
    }

    internal static async Task<SubscriptionUpdate> CaptureAsync(Config config, SubItem sub, Func<bool>? guard = null)
    {
        if (string.IsNullOrWhiteSpace(sub.Id)) throw new ArgumentException(nameof(sub));
        guard ??= SwitchPause.Instance.CaptureProfileGuard();
        return new(config, sub, guard, await AppManager.Instance.ProfileItems(sub.Id) ?? []);
    }

    internal async Task ParseAsync(string data)
    {
        if (_parsed) throw new InvalidOperationException();
        _parsed = true;
        _batch = await ServerBatch.ParseAsync(_config, data, Id, _sub, true);
        MatchProfiles();

        if (_references.Count == 0) return;
        References = CompareReferences(await AppManager.Instance.ProfileItems("") ?? []);
    }

    private List<RuleImpact> CompareReferences(IEnumerable<ProfileItem> profiles)
    {
        var others = profiles.Where(p => p.Subid != Id || !p.IsSub).ToList();
        var main = Before.Concat(others).FirstOrDefault(p => p.IndexId == _active);
        var custom = main?.ConfigType == EConfigType.Custom && AppManager.Instance.GetCoreType(main, main.ConfigType) == ECoreType.Xray;
        var previous = ServiceServerResolver.Candidates(Before.Concat(others), custom);
        var next = ServiceServerResolver.Candidates(After.Concat(others), custom);
        return _references.Select(reference =>
        {
            var (target, name) = reference;
            int Count(IEnumerable<ProfileItem> list) => list.Count(p => name.Equals(p.Remarks, StringComparison.OrdinalIgnoreCase));
            if (ConnectionRuleParser.IsAutoServer(name)) return new RuleImpact(target, name, 0, 0, 0, default, default);
            return new RuleImpact(target, name, Count(Before), Count(After), Count(others),
                ServiceServerResolver.Lookup(name, main?.Subid, previous), ServiceServerResolver.Lookup(name, main?.Subid, next));
        }).ToList();
    }

    private static string Identity(ProfileItem profile, Dictionary<string, string> files)
    {
        var copy = JsonUtils.DeepCopy(profile) ?? throw new InvalidDataException();
        copy.IndexId = copy.Remarks = "";
        if (ServerBatch.IsFile(copy))
            copy.Address = Path.GetExtension(profile.Address) + files[profile.Address];
        return JsonUtils.Serialize(copy, false);
    }

    private void MatchProfiles()
    {
        var old = Before.ToDictionary(p => p, p => Identity(p, _oldFiles));
        var incoming = After.ToDictionary(p => p, p => Identity(p, _batch.Files));
        if (!After.Any(p => p.ConfigType.IsGroupType()))
        {
            var seen = new HashSet<(string Identity, string Name)>();
            _batch.Duplicates += After.RemoveAll(p => !seen.Add((incoming[p], p.Remarks)));
        }
        var ids = new Dictionary<string, string>();
        var matches = new Dictionary<ProfileItem, ProfileItem>();
        var matched = new HashSet<ProfileItem>();

        // Only a unique match on BOTH sides can inherit an id, a selection or traffic counters.
        void Pair<TKey>(Func<ProfileItem, TKey> key) where TKey : notnull
        {
            var left = Before.GroupBy(key).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            foreach (var group in After.GroupBy(key))
            {
                if (group.Count() != 1 || !left.TryGetValue(group.Key, out var previous)) continue;
                var profile = group.Single();
                if (matches.ContainsKey(profile) || matched.Contains(previous)) continue;
                matched.Add(previous);
                matches.Add(profile, previous);
                ids[profile.IndexId] = previous.IndexId;
                profile.IndexId = previous.IndexId;
                if (ServerBatch.IsFile(profile) && old[previous] == incoming[profile])
                    profile.Address = previous.Address;
            }
        }

        string Key(ProfileItem p) => old.TryGetValue(p, out var value) ? value : incoming[p];
        Pair(p => (Key(p), p.Remarks));
        Pair(Key);
        Pair(p => (p.ConfigType, p.Remarks?.ToUpperInvariant() ?? ""));
        foreach (var group in After.Where(p => p.ConfigType.IsGroupType()))
        {
            var extra = group.GetProtocolExtra();
            if (Utils.String2List(extra.ChildItems) is not { Count: > 0 } children) continue;
            group.SetProtocolExtra(extra with { ChildItems = Utils.List2String(children.Select(id => ids.GetValueOrDefault(id, id)).ToList()) });
        }

        Added = After.Where(p => !matches.ContainsKey(p)).ToList();
        Removed = Before.Where(p => !matched.Contains(p)).ToList();
        Changed = After.Where(p => matches.TryGetValue(p, out var previous)
            && JsonUtils.Serialize(previous, false) != JsonUtils.Serialize(p, false)).ToList();
        Ambiguous = After.Where(p => p.Remarks.IsNotEmpty()).GroupBy(p => p.Remarks, StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Count() > 1);
    }

    internal static SubscriptionUpdate? Last(string id) => History.GetValueOrDefault(id);
    internal static void Forget(string id) => History.TryRemove(id, out _);

    internal async Task<bool> ApplyAsync(bool approved = false, string? replacement = null)
    {
        if (!Complete || !Safe && !approved || !_guard()) return false;
        if (Unchanged) return true;
        if (ActiveRemoved && !After.Any(p => p.IndexId == replacement)) return false;
        var selected = ActiveRemoved ? replacement! : _active;
        await Writes.WaitAsync();
        try
        {
            if (_selected != null || !await CommitAsync(undo: false, _active, selected, _revision, _guard)) return false;
            _selected = selected;
            History[Id] = this;
            return true;
        }
        finally { Writes.Release(); }
    }

    internal async Task<bool> UndoAsync()
    {
        if (_selected == null || Last(Id) != this) return false;
        var revision = _config.RecoveryRevision;
        var active = _config.IndexId ?? "";
        if (active != _selected && (ActiveRemoved || Added.Any(p => p.IndexId == active))) return false;
        var guard = SwitchPause.Instance.CaptureProfileGuard();
        await Writes.WaitAsync();
        try
        {
            if (!await CommitAsync(undo: true, active, ActiveRemoved ? _active : active, revision,
                    () => Last(Id) == this && guard())) return false;
            Forget(Id);
            return true;
        }
        finally { Writes.Release(); }
    }

    private async Task<bool> CommitAsync(bool undo, string active, string selected, long revision, Func<bool> guard)
    {
        bool Current() => guard() && revision == _config.RecoveryRevision && (_config.IndexId ?? "") == active
            && _references.SequenceEqual(RuleReferences());
        if (!Current()) return false;
        var from = undo ? After : Before;
        var to = undo ? Before : After;
        var expected = from.Concat(_original.Where(p => !p.IsSub)).ToList();
        string Snapshot(IEnumerable<ProfileItem> rows) =>
            JsonUtils.Serialize(rows.OrderBy(p => p.IndexId, StringComparer.Ordinal).ToList(), false);
        var snapshot = Snapshot(expected);
        var insert = undo ? Removed : Added;
        var delete = undo ? Added : Removed;
        var update = Changed.Select(p => p.IndexId).ToHashSet();
        var sourceFiles = from.Where(ServerBatch.IsFile).Select(p => p.Address).ToHashSet();
        var targetFiles = to.Where(ServerBatch.IsFile).Select(p => p.Address).ToHashSet();
        var create = to.Where(p => ServerBatch.IsFile(p) && !sourceFiles.Contains(p.Address));
        var retire = sourceFiles.Except(targetFiles).Where(name => Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "D", out _)).ToList();
        var db = SQLiteHelper.Instance;
        try
        {
            await ServerBatch.WithNewFilesAsync(create, undo ? _oldFiles : _batch.Files, () => db.RunInTransactionAsync(connection =>
            {
                var id = Id;
                if (connection.Find<SubItem>(id) is not { } sub || Source(sub) != _source ||
                    snapshot != Snapshot(connection.Table<ProfileItem>().Where(p => p.Subid == id).ToList()) || !Current())
                    throw new OperationCanceledException();
                if (!undo && References.Count > 0 && !References.SequenceEqual(CompareReferences(connection.Table<ProfileItem>().ToList())))
                    throw new OperationCanceledException();

                foreach (var name in sourceFiles)
                {
                    var content = undo && _batch.Files.TryGetValue(name, out var newer) ? newer : _oldFiles[name];
                    if (ReadFile(name) != content) throw new OperationCanceledException();
                }
                foreach (var p in delete)
                    if (connection.Delete<ProfileItem>(p.IndexId) != 1) throw new InvalidDataException();
                foreach (var p in to.Where(p => update.Contains(p.IndexId)))
                    if (connection.Update(p) != 1) throw new InvalidDataException();
                foreach (var p in insert)
                    if (connection.Insert(p) != 1) throw new InvalidDataException();

                retire.RemoveAll(name => connection.Table<ProfileItem>().Where(p => p.Address == name).Count() != 0);
                if (active != selected)
                {
                    // The JSON settings are saved separately. Record the choice in the same commit as the rows.
                    connection.Execute("CREATE TABLE IF NOT EXISTS SubscriptionSelection (Previous TEXT PRIMARY KEY, Chosen TEXT NOT NULL)");
                    connection.Execute("DELETE FROM SubscriptionSelection");
                    connection.Execute("INSERT INTO SubscriptionSelection VALUES (?, ?)", active, selected);
                }
                if (!Current()) throw new OperationCanceledException();
            }));
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            Logging.SaveLog($"Subscription commit failed: {ex.GetType().Name}");
            return false;
        }

        if (active != selected && _config.IndexId == active)
            await ConfigHandler.SetDefaultServerIndex(_config, selected);
        foreach (var name in retire)
        {
            try { File.Delete(Utils.GetConfigPath(name)); }
            catch (Exception ex) { Logging.SaveLog($"Subscription file cleanup: {ex.GetType().Name}"); }
        }
        if (!undo) ServerBatch.AppendSort(insert);
        return true;
    }
}
