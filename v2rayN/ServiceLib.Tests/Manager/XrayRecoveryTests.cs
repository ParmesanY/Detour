namespace ServiceLib.Tests.Manager;

public class XrayRecoveryTests
{
    private static Config Connected() => new()
    {
        IndexId = "active", TunModeItem = new() { EnableTun = true }, EmergencyItem = new()
    };

    [Test]
    public async Task OnlyAnXrayBehindASingBoxTunCanBeRestarted()
    {
        var main = new CoreConfigContext { Node = new(), RunCoreType = ECoreType.Xray };
        var tun = new CoreConfigContext
        {
            Node = new() { Address = Global.Loopback, Port = 10808, ConfigType = EConfigType.SOCKS },
            IsTunEnabled = true, RunCoreType = ECoreType.sing_box
        };
        await Assert.That(XrayRecovery.Supports(main, tun)).IsTrue();
        await Assert.That(XrayRecovery.Supports(main, null)).IsFalse();
        await Assert.That(XrayRecovery.Supports(main, tun with { IsTunEnabled = false })).IsFalse();
        await Assert.That(XrayRecovery.Supports(main with { RunCoreType = ECoreType.sing_box }, tun)).IsFalse();
        await Assert.That(XrayRecovery.Supports(main with { IsTunEnabled = true }, tun)).IsFalse();
        await Assert.That(XrayRecovery.Supports(main, tun with { RunCoreType = ECoreType.Xray })).IsFalse();
        tun.Node.Address = "192.0.2.2";
        await Assert.That(XrayRecovery.Supports(main, tun)).IsFalse();
    }

    [Test]
    public async Task UserIntentAndNetworkStillMatch()
    {
        var c = Connected();
        bool Allowed() => XrayRecovery.Allowed(c, "active", 7, 7, false);
        await Assert.That(Allowed()).IsTrue();
        await Assert.That(XrayRecovery.Allowed(c, "active", 7, 8, false)).IsFalse();
        await Assert.That(XrayRecovery.Allowed(c, "active", 7, 7, true)).IsFalse();
        c.ResumeReconnect = false;
        await Assert.That(Allowed()).IsFalse();
        c.ResumeReconnect = true;
        c.TunModeItem.EnableTun = false;
        await Assert.That(Allowed()).IsFalse();
        c.TunModeItem.EnableTun = true;
        c.EmergencyItem.Active = true;
        await Assert.That(Allowed()).IsFalse();
        c.EmergencyItem.Active = false;
        c.IndexId = "manual";
        await Assert.That(Allowed()).IsFalse();
        c.IndexId = "";
        await Assert.That(XrayRecovery.Allowed(c, "", 7, 7, false)).IsFalse();
    }

    [Test]
    public async Task RefuseForeignOrMissingListeners()
    {
        int[] ports = [10808, 10901];
        (IPAddress, int, int) Main(int pid) => (IPAddress.Loopback, 10808, pid);
        var probe = (IPAddress.Loopback, 10901, 11);
        await Assert.That(XrayRecovery.Owns(ports, 11, [Main(11), probe])).IsTrue();
        await Assert.That(XrayRecovery.Owns(ports, 11, [Main(11)])).IsFalse();
        await Assert.That(XrayRecovery.Owns(ports, 11, [Main(33), probe])).IsFalse();
        await Assert.That(XrayRecovery.Owns(ports, 11, [Main(11), Main(33), probe])).IsFalse();
        await Assert.That(XrayRecovery.Owns(ports, 11, [(IPAddress.Any, 10808, 11), probe])).IsTrue();
    }
}
