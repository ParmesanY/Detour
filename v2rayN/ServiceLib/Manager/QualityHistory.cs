namespace ServiceLib.Manager;

internal readonly record struct QualitySeries(string Network, string Server, string Target);
internal sealed record QualityBatch(QualitySeries Series, DateTimeOffset At, int[] Replies, double? Mbps = null);

/// <summary>One entry per completed run. Names and raw endpoints never enter the archive.</summary>
internal sealed class QualityHistory
{
    internal sealed record Archive(string Salt, List<QualityBatch> Runs);
    // guiConfigs is copied into WebDAV backups. Measurement history stays on this device.
    private static readonly Lazy<QualityHistory> Current = new(() => new(
        Utils.GetPath("quality-v1.json"), AppManager.Instance.Config.UiItem.SaveQualityHistory));
    internal static QualityHistory Instance => Current.Value;
    private readonly string _file;
    private readonly string _salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private readonly List<QualityBatch> _runs = [];
    private readonly Lock _gate = new();
    private const int MaxRuns = 4096;
    internal bool Saving { get; private set; }
    internal bool StorageError { get; private set; }

    internal QualityHistory(string file, bool saving)
    {
        _file = file;
        Saving = saving;
        if (!File.Exists(file)) return;
        try
        {
            if (!saving) { File.Delete(file); return; }
            if (new FileInfo(file).Length > 4_000_000
                || JsonSerializer.Deserialize(File.ReadAllText(file), AppJsonContext.Default.Archive)
                    is not { Runs: not null } data || !ValidId(data.Salt)) throw new InvalidDataException();
            _salt = data.Salt;
            var now = DateTimeOffset.UtcNow;
            _runs.AddRange(data.Runs.Where(r => r is { Replies.Length: <= QualityStats.Attempts }
                && ValidId(r.Series.Server) && ValidId(r.Series.Network) && ValidId(r.Series.Target)
                && r.At >= Cutoff(now) && r.At <= now
                && r.Replies.All(ms => ms is >= 0 and <= 60_000)
                && (r.Mbps == null ? r.Replies.Length > 0 : r.Mbps >= 0 && r.Replies.Length == 0))
                .OrderBy(r => r.At).TakeLast(MaxRuns));
            if (data.Runs.Count != _runs.Count) Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            StorageError = true;
        }
    }

    private static bool ValidId(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);

    internal string Key(params string?[] fields)
    {
        var input = _salt + JsonSerializer.Serialize(fields, AppJsonContext.Default.StringArray);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)).AsSpan(0, 16));
    }

    internal string Server(ProfileItem p, ECoreType core) => Key(p.IndexId, p.Subid, p.ConfigType.ToString(),
        p.Address?.ToLowerInvariant(), p.Port.ToString(), p.GetProtocolExtra().Ports, p.Network,
        p.StreamSecurity, p.Sni, p.Alpn, p.TransportExtra, core.ToString());

    internal QualityBatch[] Read(QualitySeries series, DateTimeOffset now)
    {
        lock (_gate)
        {
            var count = _runs.Count;
            Prune(now);
            if (Saving && count != _runs.Count) Save();
            return _runs.Where(r => r.Series == series).ToArray();
        }
    }

    internal void Record(IEnumerable<QualityBatch> runs)
    {
        lock (_gate)
        {
            _runs.AddRange(runs);
            Prune(DateTimeOffset.UtcNow);
            if (Saving) Save();
        }
    }

    internal bool SetSaving(bool saving)
    {
        lock (_gate)
        {
            Saving = saving;
            Save();
            if (StorageError && saving) Saving = false;
            return !StorageError;
        }
    }

    internal void Clear(string? network = null)
    {
        lock (_gate)
        {
            _runs.RemoveAll(x => network == null || x.Series.Network == network);
            Save();
        }
    }

    private static DateTimeOffset Cutoff(DateTimeOffset now) => new(now.LocalDateTime.Date.AddDays(-6));

    private void Prune(DateTimeOffset now)
    {
        var cutoff = Cutoff(now);
        _runs.RemoveAll(r => r.At <= cutoff || r.At > now.AddMinutes(1));
        if (_runs.Count > MaxRuns) _runs.RemoveRange(0, _runs.Count - MaxRuns);
    }

    private void Save()
    {
        try
        {
            StorageError = false;
            if (!Saving || _runs.Count == 0)
            {
                File.Delete(_file);
                return;
            }
            // Unidentified networks have a process-local key and must stay in memory.
            var archive = new Archive(_salt, _runs.Where(r => ValidId(r.Series.Network)).ToList());
            var temp = _file + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(archive, AppJsonContext.Default.Archive));
                File.Move(temp, _file, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StorageError = true;
        }
    }
}

internal enum QualityGoal { Calls, Games, Video }

internal sealed record QualityStats(int Count, int Success, int Typical, int P95, DateTimeOffset? Last,
    double? Mbps, DateTimeOffset? Downloaded)
{
    internal const int Attempts = 24;
    internal static readonly TimeSpan Fresh = TimeSpan.FromHours(24);
    internal int Spread => P95 - Typical;
    internal bool Stable => Success >= 20 && Success * 100 >= 95 * Count;

    internal static QualityStats From(IEnumerable<QualityBatch> delays, IEnumerable<QualityBatch> speeds)
    {
        var runs = delays.ToArray();
        var values = runs.SelectMany(r => r.Replies).ToArray();
        var ok = values.Where(t => t > 0).Order().ToArray();
        var speed = speeds.LastOrDefault();
        return new(values.Length, ok.Length, ok.Length == 0 ? 0 : (ok[(ok.Length - 1) / 2] + ok[ok.Length / 2] + 1) / 2,
            ok.Length == 0 ? 0 : ok[(95 * ok.Length - 1) / 100], runs.LastOrDefault()?.At, speed?.Mbps, speed?.At);
    }

    // Negative results deliberately leave the current connection alone.
    internal static int Recommend(QualityGoal goal, IReadOnlyList<QualityStats> rows, DateTimeOffset now)
    {
        bool Recent(DateTimeOffset? at) => at <= now && now - at <= Fresh;
        if (rows.Count is < 2 or > 4 || rows.Any(r => r.Count < 20 || !Recent(r.Last))) return -1;
        var eligible = Enumerable.Range(0, rows.Count).Where(i => rows[i].Stable).ToArray();
        if (eligible.Length == 0 || goal == QualityGoal.Video && eligible.Any(i =>
                !Recent(rows[i].Downloaded) || rows[i].Mbps is not > 0)) return -1;
        double Score(QualityStats row) => goal switch
        {
            QualityGoal.Games => row.P95,
            QualityGoal.Video => -row.Mbps!.Value,
            _ => row.Spread
        };
        var order = eligible.OrderBy(i => Score(rows[i])).ToArray();
        if (order.Length == 1) return order[0];
        var best = Score(rows[order[0]]);
        var gap = Score(rows[order[1]]) - best;
        return gap >= (goal == QualityGoal.Video ? Math.Abs(best) * 0.1 : Math.Max(goal == QualityGoal.Calls ? 3 : 5, best * 0.1)) ? order[0] : -1;
    }
}
