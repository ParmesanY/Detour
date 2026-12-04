namespace ServiceLib.Tests.Manager;

public class UsqueCoreTests
{
    [Test]
    public async Task SocksArgs_ListenOnLoopbackOnly()
    {
        var args = UsqueCore.SocksArgs(@"C:\d\usque.json", 40000, http2: false);

        // usque listens on 0.0.0.0 by default: the LAN must not get an open WARP proxy.
        await string.Join(' ', args).Should().BeEqualTo(@"socks -c C:\d\usque.json -b 127.0.0.1 -p 40000");
    }

    [Test]
    public async Task SocksArgs_Http2AddsTheTcpFallback()
    {
        var args = UsqueCore.SocksArgs("u.json", 40000, http2: true);

        await args.Last().Should().BeEqualTo("--http2");
    }

    [Test]
    public async Task Register_WritesToItsOwnConfig()
    {
        await string.Join(' ', UsqueCore.RegisterArgs("u.json")).Should().BeEqualTo("register -c u.json -n Detour");
    }

    [Test]
    public async Task Modes_WireGuardStaysTheDefault()
    {
        await new WarpItem().Mode.Should().BeEqualTo(UsqueCore.ModeWireGuard);
        await UsqueCore.UsesUsque(new WarpItem()).Should().BeFalse();
        await UsqueCore.UsesUsque(new WarpItem { Mode = UsqueCore.ModeMasque }).Should().BeTrue();
        await UsqueCore.UsesUsque(new WarpItem { Mode = UsqueCore.ModeMasqueHttp2 }).Should().BeTrue();
    }

    [Test]
    public async Task DirectRule_KeepsUsqueOutOfTheTunnel()
    {
        var rule = UsqueCore.DirectRule();

        await rule.OutboundTag.Should().BeEqualTo(Global.DirectTag);
        await rule.Process!.Should().Contain(UsqueCore.ExeName);
    }
}
