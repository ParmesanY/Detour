namespace ServiceLib.Manager;

/// <summary>
/// Game mode for strict anti-cheats (FACEIT, Riot Vanguard, Easy Anti-Cheat). They look at loaded drivers,
/// and WinDivert (the packet driver zapret runs on) gets the game refused or flagged. While such a game or
/// client runs: winws stops, the WinDivert driver is unloaded, and the zapret rules (Discord, YouTube...)
/// go through the VPN instead, so nothing breaks mid-game. When it closes, zapret comes back.
/// The VPN core itself (TUN, Xray, sing-box) doesn't capture packets the way WinDivert does.
/// </summary>
public sealed class AntiCheatGuard
{
    private static readonly Lazy<AntiCheatGuard> _instance = new(() => new());
    public static AntiCheatGuard Instance => _instance.Value;
    private const string _tag = "AntiCheatGuard";

    // Short: a client that finds WinDivert at its start refuses right away.
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    // Checks in a row without the trigger before zapret comes back (launchers restart the game exe).
    private const int ClosedChecks = 3;

    /// <summary>
    /// Exe → anti-cheat. Games and clients, not always-on services: Vanguard's vgc runs from boot and would
    /// keep zapret off for good.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KnownTriggers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["faceit"] = "FACEIT",
        ["faceitclient"] = "FACEIT",
        ["FACEITService"] = "FACEIT",
        ["VALORANT-Win64-Shipping"] = "Riot Vanguard (VALORANT)",
        ["League of Legends"] = "Riot Vanguard (League of Legends)",
        ["EasyAntiCheat"] = "Easy Anti-Cheat",
        ["EasyAntiCheat_EOS"] = "Easy Anti-Cheat",
        ["start_protected_game"] = "Easy Anti-Cheat",
    };

    private CancellationTokenSource? _cts;
    private int _missing;

    /// <summary>The anti-cheat zapret is paused for, or null.</summary>
    public string? Active => ZapretManager.Instance.PausedFor;

    /// <summary>Raised (any thread) when zapret is paused (the anti-cheat's name) or comes back (null).</summary>
    public event Action<string?>? StateChanged;

    /// <summary>Anti-cheat name of the first trigger among running processes (with or without ".exe"), or null.</summary>
    public static string? Find(IEnumerable<string> running, IEnumerable<string>? userExes)
    {
        var user = new HashSet<string>((userExes ?? []).Select(Normalize).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
        foreach (var name in running.Select(Normalize))
        {
            if (KnownTriggers.TryGetValue(name, out var ac))
            {
                return ac;
            }
            if (user.Contains(name))
            {
                return name + ".exe";
            }
        }
        return null;
    }

    /// <summary>Whether this pause makes sense: winws on Windows, zapret on, the guard not switched off.</summary>
    public static bool Applies(Config config) =>
        Utils.IsWindows() && !ZapretManager.UsesTpws && config.AntiCheatPause != false && config.ZapretItem?.Enabled == true;

    public void Start()
    {
        if (_cts != null)
        {
            return;
        }
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => LoopAsync(token), token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await CheckOnceAsync();
                await Task.Delay(Interval, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
                await Task.Delay(Interval, token);
            }
        }
    }

    private async Task CheckOnceAsync()
    {
        var config = AppManager.Instance.Config;
        var zapret = ZapretManager.Instance;
        var found = Applies(config) ? Find(RunningProcessNames(), config.AntiCheatProcesses) : null;

        if (found != null && zapret.PausedFor == null)
        {
            _missing = 0;
            await zapret.PauseAsync(found);
            // ByeDPI keeps the zapret sites off the VPN without a driver; failing that, the VPN carries them.
            var viaByeDpi = false;
            if (config.AntiCheatByeDpi != false && ByeDpiManager.IsInstalled)
            {
                var (ok, message) = await ByeDpiManager.Instance.StartAsync(config);
                viaByeDpi = ok;
                Logging.SaveLog($"{_tag}: {message}");
            }
            Logging.SaveLog($"{_tag}: {found} started, zapret paused, its sites go through {(viaByeDpi ? "ByeDPI" : "the VPN")}");
            AppEvents.CoreReloadRequested.Publish();
            NoticeManager.Instance.Enqueue(string.Format(viaByeDpi ? AppText.AntiCheatPausedByeDpi : AppText.AntiCheatPaused, found));
            StateChanged?.Invoke(found);
            return;
        }
        if (zapret.PausedFor is not { } pausedFor)
        {
            return;
        }
        if (found != null)
        {
            _missing = 0;
            return;
        }
        if (++_missing < ClosedChecks)
        {
            return;
        }

        _missing = 0;
        Logging.SaveLog($"{_tag}: {pausedFor} closed, zapret back");
        ByeDpiManager.Instance.Stop();
        zapret.Resume();
        await ConnectionRulesManager.Instance.SyncZapretAsync(config);
        AppEvents.CoreReloadRequested.Publish();
        NoticeManager.Instance.Enqueue(string.Format(AppText.AntiCheatResumed, pausedFor));
        StateChanged?.Invoke(null);
    }

    private static string Normalize(string name)
    {
        var n = Path.GetFileName(name.Trim());
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }

    private static List<string> RunningProcessNames()
    {
        var names = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                names.Add(p.ProcessName);
            }
            catch
            {
                // exited meanwhile
            }
            finally
            {
                p.Dispose();
            }
        }
        return names;
    }
}
