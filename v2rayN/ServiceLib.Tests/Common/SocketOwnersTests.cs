namespace ServiceLib.Tests.Common;

public class SocketOwnersTests
{
    [Test]
    public async Task AnAmbiguousWildcardOrARecycledPortIsNotEvidence()
    {
        var local = new IPEndPoint(IPAddress.Loopback, 18214);
        var other = new IPEndPoint(IPAddress.Loopback, 18215);
        var all = new SocketOwners.SocketRow(new(IPAddress.Any, local.Port), null, 2);
        var bound = new SocketOwners.SocketRow(local, null, 3);
        await Assert.That(SocketOwners.Match([all], local, null)).IsEqualTo(2);
        await Assert.That(SocketOwners.Match([all, bound], local, null)).IsEqualTo(0);
        await Assert.That(SocketOwners.Match([bound], local, other)).IsEqualTo(0);
        await Assert.That(SocketOwners.Match([new(local, other, 17)], local, other)).IsEqualTo(17);
        await Assert.That(SocketOwners.Match([new(local, other, 17)], local, local)).IsEqualTo(0);
        await Assert.That(SocketOwners.Match([all with { Pid = 3 }, bound], local, null)).IsEqualTo(3);
        await Assert.That(SocketOwners.Parse([1,0,0,0,1,2], true, true)).IsNull();
        await Assert.That(SocketOwners.Parse([255,255,255,255], false, false)).IsNull();
    }

    [Test]
    public async Task Tcp6OwnerRequiresEstablishedStateAndExactRemoteEndpoint()
    {
        var local = new IPEndPoint(IPAddress.Parse("2001:db8:11::1"), 0x1234);
        var peer = new IPEndPoint(IPAddress.Parse("2001:db8:11::2"), 443);
        var bytes = new byte[60];
        bytes[0] = 1;
        local.Address.GetAddressBytes().CopyTo(bytes, 4);
        peer.Address.GetAddressBytes().CopyTo(bytes, 28);
        bytes[24] = 0x12; bytes[25] = 0x34;
        bytes[48] = 1; bytes[49] = 187;
        bytes[56] = 42;
        await Assert.That(SocketOwners.Parse(bytes, false, true)!.Count).IsEqualTo(0);
        bytes[52] = 5;
        var entries = SocketOwners.Parse(bytes, false, true)![local.Port];
        await Assert.That(SocketOwners.Match(entries, local, peer)).IsEqualTo(42);
        await Assert.That(SocketOwners.Match(entries, local, local)).IsEqualTo(0);
    }

    [Test]
    public async Task LocalSocketsMatchTheLiveOwnerAndRequireTheOriginalProcessStart()
    {
        if (!OperatingSystem.IsWindows()) return;
        var address = IPAddress.Loopback;
        using var listener = new TcpListener(address, 0);
        listener.Start();
        using var client = new TcpClient(address.AddressFamily);
        var server = (IPEndPoint)listener.LocalEndpoint;
        await client.ConnectAsync(address, server.Port);
        using var accepted = await listener.AcceptTcpClientAsync();
        using var udp = new UdpClient(new IPEndPoint(address, 0));
        using var udp6 = Socket.OSSupportsIPv6 ? new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, 0)) : null;
        var lookup = new SocketOwners();
        foreach (var socket in new[] { udp.Client, client.Client, udp6?.Client }.OfType<Socket>())
        {
            var item = new ConnectionItem
            {
                start = DateTime.UtcNow, metadata = new()
                {
                    network = socket == client.Client ? "tcp" : "udp", sourceIP = ((IPEndPoint)socket.LocalEndPoint!).Address.ToString(),
                    sourcePort = ((IPEndPoint)socket.LocalEndPoint!).Port.ToString(),
                    destinationIP = address.ToString(), destinationPort = server.Port.ToString()
                }
            };
            var owner = lookup.Resolve(item);
            await Assert.That(owner?.Pid).IsEqualTo(Environment.ProcessId);
            await Assert.That(owner!.Exited()).IsFalse();
            await Assert.That((owner with { Started = owner.Started - 1 }).Exited()).IsTrue();
            await Assert.That(lookup.Resolve(item with { start = DateTime.UnixEpoch })).IsNull();
            await Assert.That(lookup.Resolve(item with { metadata = item.metadata with { processPath = Path.GetFullPath("other.exe") } })).IsNull();
        }
    }
}
