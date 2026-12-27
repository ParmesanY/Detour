namespace ServiceLib.Manager;

/// <summary>One attempt per full launch. The replacement is deliberately not watched for another restart.</summary>
internal sealed class XrayRecovery(string profileId, int network, string tunName, int port, int[] ports)
{
    internal bool PortBusy { get; private set; }

    internal static bool Supports(CoreConfigContext main, CoreConfigContext? pre)
        => main is { RunCoreType: ECoreType.Xray, IsTunEnabled: false }
            && pre is { RunCoreType: ECoreType.sing_box, IsTunEnabled: true,
                Node: { ConfigType: EConfigType.SOCKS, Address: Global.Loopback, Port: > 0 and <= 65535 } };

    internal static bool Allowed(Config config, string profileId, int network, int currentNetwork, bool recovering)
        => !string.IsNullOrEmpty(profileId) && config.IndexId == profileId && config.TunModeItem.EnableTun
            && config.ResumeReconnect != false && config.EmergencyItem?.Active != true
            && !recovering && currentNetwork == network;

    internal static bool Owns(int[] ports, int pid, List<(IPAddress Address, int Port, int Pid)> listeners)
        => ports.All(p => listeners.Any(l => l.Port == p && l.Pid == pid &&
                (l.Address.Equals(IPAddress.Loopback) || l.Address.Equals(IPAddress.Any)))
            && !listeners.Any(l => l.Port == p && l.Pid != pid));

    internal async Task<ProcessService?> WatchAsync(Config config, ProcessService main, ProcessService tun,
        Func<Task> onCrash, Func<Task<ProcessService?>> start, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && !tun.HasExited
            && Allowed(config, profileId, network, NetworkResumeManager.Instance.NetworkGeneration,
                NetworkResumeManager.Instance.IsRecovering)
            && NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == tunName
                && n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().UnicastAddresses.Count > 0);

        await main.WaitForExitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await onCrash().ConfigureAwait(false);
        if (!Current()) return null;

        // A listener from another process must never stand in for our local SOCKS or control port.
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => ports.Contains(e.Port)))
        {
            PortBusy = true;
            Logging.SaveLog("Xray recovery skipped: a local port is in use");
            return null;
        }
        token.ThrowIfCancellationRequested();
        var replacement = await start().ConfigureAwait(false);
        if (replacement == null) return null;
        var ready = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(Global.LocalFetch);
            ready = await CoreManager.WaitForSocksPortAsync(port, timeout.Token).ConfigureAwait(false)
                && !replacement.HasExited && Owns(ports, replacement.Id, PortOwner.Listeners()) && Current();
            return ready ? replacement : null;
        }
        finally
        {
            if (!ready) replacement.Dispose();
        }
    }
}
