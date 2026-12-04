namespace ServiceLib.Manager;

/// <summary>
/// ByeDPI (hufrea/byedpi, MIT): a local SOCKS proxy that splits / disorders the TLS ClientHello itself, without
/// a packet driver. Windows only, and only while zapret is paused for an anti-cheat (<see cref="AntiCheatGuard" />):
/// then the zapret rules go to it (the same "Detour zapret" outbound tpws uses on macOS/Linux) instead of the
/// VPN, so Discord and YouTube keep working without a server, and nothing a driver check could flag is loaded.
/// Shipped in the release archive (bin/byedpi/ciadpi.exe), pinned in tools/cores.lock.json.
/// </summary>
public sealed class ByeDpiManager
{
    private static readonly Lazy<ByeDpiManager> _instance = new(() => new());
    public static ByeDpiManager Instance => _instance.Value;
    private const string _tag = "ByeDPI";

    public const string ExeName = "ciadpi.exe";

    /// <summary>The author's own launch arguments (byedpi.bat of the release).</summary>
    public const string DefaultArgs = "--split 1 --disorder 3+s --mod-http=h,d --auto=torst --tlsrec 1+s";

    private Process? _process;
    private WindowsJobService? _job;

    // Not Utils.GetBinPath: that creates the folder, and a check must not.
    public static string ExePath => Path.Combine(Utils.StartupPath(), "bin", "byedpi", ExeName);

    public static bool IsInstalled => Utils.IsWindows() && File.Exists(ExePath);

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Command line: listen on loopback only, then the bypass arguments (the user's, or the default).</summary>
    public static List<string> BuildArgs(int port, string? userArgs)
    {
        var tokens = (userArgs.IsNullOrEmpty() ? DefaultArgs : userArgs!).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var bypass = new List<string>();
        for (var i = 0; i < tokens.Length; i++)
        {
            // Where it listens is Detour's business (never on the LAN): drop --ip / --port with their values.
            if (tokens[i] is "-i" or "--ip" or "-p" or "--port")
            {
                i++;
                continue;
            }
            if (tokens[i].StartsWith("--ip=", StringComparison.Ordinal)
                || tokens[i].StartsWith("--port=", StringComparison.Ordinal)
                || (tokens[i].Length > 2 && !tokens[i].StartsWith("--", StringComparison.Ordinal)
                    && (tokens[i].StartsWith("-i", StringComparison.Ordinal) || tokens[i].StartsWith("-p", StringComparison.Ordinal))))
            {
                continue;
            }
            bypass.Add(tokens[i]);
        }
        return ["--ip", Global.Loopback, "--port", port.ToString(), .. bypass];
    }

    public async Task<(bool Success, string Message)> StartAsync(Config config)
    {
        if (!IsInstalled)
        {
            return (false, "ByeDPI is not in this build");
        }
        Stop();
        var port = config.ZapretItem.SocksPort;
        if (TgWsProxyManager.IsPortBusy(port))
        {
            return (false, $"port {port} is used by another program");
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ExePath,
                WorkingDirectory = Path.GetDirectoryName(ExePath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in BuildArgs(port, config.ZapretItem.ByeDpiArgs))
            {
                psi.ArgumentList.Add(a);
            }
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => Log(e.Data);
            proc.ErrorDataReceived += (_, e) => Log(e.Data);
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            // Dies with Detour, even on a crash.
            _job ??= new WindowsJobService();
            _job.AddProcess(proc.Handle);
            _process = proc;

            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(200);
                if (proc.HasExited)
                {
                    return (false, $"ciadpi exited with code {proc.ExitCode}, see log");
                }
                if (TgWsProxyManager.IsPortBusy(port))
                {
                    break;
                }
            }
            return (true, $"ByeDPI on 127.0.0.1:{port}");
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// ciadpi's own connections go direct: under TUN they would come back to the core, match the zapret rule
    /// and loop into ByeDPI again.
    /// </summary>
    public static RulesItem DirectRule() => new()
    {
        Id = Utils.GetGuid(false),
        Remarks = ConnectionRuleCompiler.RemarksPrefix + "ByeDPI",
        OutboundTag = Global.DirectTag,
        Process = [ExeName],
        Enabled = true,
        RuleType = ERuleType.Routing,
    };

    public void Stop()
    {
        if (_process is { HasExited: false } p)
        {
            try
            {
                p.Kill(true);
                p.WaitForExit(5000);
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }
        _process?.Dispose();
        _process = null;
    }

    private static void Log(string? line)
    {
        if (!line.IsNullOrEmpty())
        {
            Logging.SaveLog($"{_tag}: {line}");
        }
    }
}
