using System.Buffers.Binary;

namespace ServiceLib.Common;

internal sealed record AppOwner(string Path, int Pid, long Started)
{
    // Only a missing process or a different start time proves exit. Access denied is inconclusive.
    internal bool Exited()
    {
        if (Pid == 0) return false;
        try
        {
            using var process = Process.GetProcessById(Pid);
            return process.HasExited || process.StartTime.ToUniversalTime().Ticks != Started;
        }
        catch (ArgumentException) { return true; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { return false; }
    }
}

/// <summary>One snapshot per TUN poll. A port, a domain or a bare process name cannot identify an app.</summary>
internal sealed class SocketOwners
{
    private readonly Dictionary<(bool Udp, bool V6), ILookup<int, SocketRow>?> _tables = [];
    private readonly Dictionary<int, AppOwner?> _processes = [];
    private readonly Dictionary<string, AppOwner> _paths = [];
    internal readonly record struct SocketRow(IPEndPoint Local, IPEndPoint? Remote, int Pid);

    internal AppOwner? Resolve(ConnectionItem item)
    {
        var m = item.metadata;
        if (m?.network is not ("tcp" or "udp") || item.start == default) return null;
        var path = m.processPath;
        if (!OperatingSystem.IsWindows())
        {
            // Some TUN cores only expose the executable path, without a process ID.
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || string.IsNullOrEmpty(Path.GetFileName(path))) return null;
            if (!_paths.TryGetValue(path, out var match)) _paths[path] = match = ByPath(path);
            return match.Started <= item.start.ToUniversalTime().Ticks ? match : null;
        }
        if (!IPAddress.TryParse(m.sourceIP, out var address) || !ushort.TryParse(m.sourcePort, out var port) || port == 0)
            return null;
        bool udp = m.network == "udp", v6 = address.AddressFamily == AddressFamily.InterNetworkV6;
        IPEndPoint? remote = null;
        if (!udp)
        {
            if (!IPAddress.TryParse(m.destinationIP, out var ip) || !ushort.TryParse(m.destinationPort, out var dest) || dest == 0)
                return null;
            remote = new(ip, dest);
        }
        if (!_tables.TryGetValue((udp, v6), out var table))
            _tables[(udp, v6)] = table = Parse(PortOwner.Connections(udp, v6), udp, v6);
        if (table == null) return null;
        var pid = Match(table[port], new(address, port), remote);
        if (pid <= 0) return null;
        if (!_processes.TryGetValue(pid, out var owner))
            _processes[pid] = owner = Read(pid);
        if (owner == null || owner.Started > item.start.ToUniversalTime().Ticks) return null;
        if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)
            && !string.Equals(path, owner.Path, StringComparison.OrdinalIgnoreCase)) return null;
        return owner;
    }

    // On Unix a reported full path identifies the app. A unique matching process is also needed to follow its lifetime.
    private static AppOwner ByPath(string path)
    {
        AppOwner? match = null;
        try
        {
            var processes = Process.GetProcessesByName(Path.GetFileName(path));
            try
            {
                foreach (var process in processes)
                {
                    if (Read(process.Id) is not { } found || found.Path != path) continue;
                    if (match != null) return new(path, 0, 0);
                    match = found;
                }
            }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return new(path, 0, 0);
        }
        return match ?? new(path, 0, 0);
    }

    private static AppOwner? Read(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var started = p.StartTime.ToUniversalTime().Ticks;
            return p.MainModule?.FileName is { Length: > 0 } path && !p.HasExited && Path.IsPathFullyQualified(path)
                ? new(path, pid, started) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    internal static int Match(IEnumerable<SocketRow> rows, IPEndPoint source, IPEndPoint? destination)
    {
        int pid = 0;
        foreach (var row in rows)
        {
            if (row.Local.Port != source.Port || !Equals(row.Remote, destination)) continue;
            var local = row.Local.Address;
            if (!local.Equals(source.Address) && !(destination == null &&
                (local.Equals(IPAddress.Any) || local.Equals(IPAddress.IPv6Any)))) continue;
            if (row.Pid <= 0 || pid != 0 && pid != row.Pid) return 0;
            pid = row.Pid;
        }
        return pid;
    }

    internal static ILookup<int, SocketRow>? Parse(byte[]? data, bool udp, bool ipv6)
    {
        // MIB_{TCP,UDP}[6]ROW_OWNER_PID. TCP state precedes IPv4 endpoints and follows IPv6 endpoints.
        int size = (udp, ipv6) switch { (false, false) => 24, (false, true) => 56, (true, false) => 12, _ => 28 };
        if (data is not { Length: >= 4 }) return null;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || count > (data.Length - 4) / size) return null;
        IPEndPoint Endpoint(int offset)
        {
            var ip = new IPAddress(data.AsSpan(offset, ipv6 ? 16 : 4));
            if (ipv6 && ip.IsIPv6LinkLocal) ip.ScopeId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 16));
            var port = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + (ipv6 ? 20 : 4)));
            return new(ip, port);
        }
        var rows = new List<SocketRow>(count);
        for (int i = 0; i < count; i++)
        {
            int row = 4 + i * size;
            if (!udp && BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(row + (ipv6 ? 48 : 0))) != 5) continue;
            int pos = row + (udp || ipv6 ? 0 : 4);
            int pid = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(row + size - 4));
            rows.Add(new(Endpoint(pos), udp ? null : Endpoint(pos + (ipv6 ? 24 : 8)), pid));
        }
        return rows.ToLookup(r => r.Local.Port);
    }
}
