namespace ServiceLib.Manager;

/// <summary>
/// WARP over MASQUE through usque (Diniboy1123/usque, MIT): Cloudflare's newer WARP transport, HTTP/3 on UDP 443
/// (or HTTP/2 on TCP 443 with --http2). Where an ISP closes WireGuard WARP entirely (every endpoint of
/// <see cref="WarpManager.Endpoints" /> dead), MASQUE looks like ordinary HTTPS to Cloudflare. usque has its own
/// registration (config file), made on the first start; it runs as the same local SOCKS proxy on
/// <see cref="WarpItem.Port" /> the WireGuard variant uses, so "+warp" rules don't change.
/// Shipped in the release archive (bin/usque/usque.exe), pinned in tools/cores.lock.json.
/// </summary>
public static class UsqueCore
{
    public const string ModeWireGuard = "wireguard";
    public const string ModeMasque = "masque";
    public const string ModeMasqueHttp2 = "masque-h2";

    public static readonly IReadOnlyList<string> Modes = [ModeWireGuard, ModeMasque, ModeMasqueHttp2];

    public const string ExeName = "usque.exe";

    // Not Utils.GetBinPath: that creates the folder, and a check must not.
    public static string ExePath => Path.Combine(Utils.StartupPath(), "bin", "usque", ExeName);

    /// <summary>usque's own registration; kept next to the WireGuard config of the WARP page.</summary>
    public static string ConfigPath => Path.Combine(WarpProxyManager.RootDir, "usque.json");

    public static bool IsInstalled => Utils.IsWindows() && File.Exists(ExePath);

    public static bool UsesUsque(WarpItem? item) => item?.Mode is ModeMasque or ModeMasqueHttp2;

    public static bool IsRegistered => File.Exists(ConfigPath);

    public static List<string> RegisterArgs(string configPath) => ["register", "-c", configPath, "-n", "Detour"];

    /// <summary>SOCKS on loopback only (usque's default is 0.0.0.0), HTTP/2 over TCP when asked.</summary>
    public static List<string> SocksArgs(string configPath, int port, bool http2)
    {
        List<string> args = ["socks", "-c", configPath, "-b", Global.Loopback, "-p", port.ToString()];
        if (http2)
        {
            args.Add("--http2");
        }
        return args;
    }

    /// <summary>usque's own connections go direct: under TUN they would loop back into the core.</summary>
    public static RulesItem DirectRule() => new()
    {
        Id = Utils.GetGuid(false),
        Remarks = ConnectionRuleCompiler.RemarksPrefix + "WARP (MASQUE)",
        OutboundTag = Global.DirectTag,
        Process = [ExeName],
        Enabled = true,
        RuleType = ERuleType.Routing,
    };

    /// <summary>
    /// Creates usque's registration. Run while usque has no direct rule yet, so under TUN the request goes through
    /// the VPN: Cloudflare's registration API is cut by DPI on some Russian ISPs.
    /// </summary>
    public static async Task<(bool Success, string Message)> RegisterAsync(CancellationToken ct = default)
    {
        if (!IsInstalled)
        {
            return (false, AppText.WarpNoUsque);
        }
        Directory.CreateDirectory(WarpProxyManager.RootDir);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ExePath,
                WorkingDirectory = WarpProxyManager.RootDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in RegisterArgs(ConfigPath))
            {
                psi.ArgumentList.Add(a);
            }
            using var proc = Process.Start(psi)!;
            var output = new StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            // Accept the terms if it asks; harmless if it doesn't.
            await proc.StandardInput.WriteLineAsync("y");
            proc.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                await proc.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                proc.Kill(true);
                return (false, AppText.WarpRegisterFailed);
            }
            string text;
            lock (output)
            {
                text = output.ToString().Trim();
            }
            Logging.SaveLog($"WARP (MASQUE) register: exit {proc.ExitCode}: {text}");
            return proc.ExitCode == 0 && IsRegistered ? (true, AppText.WarpRegistered) : (false, AppText.WarpRegisterFailed);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("WARP (MASQUE)", ex);
            return (false, ex.Message);
        }
    }
}
