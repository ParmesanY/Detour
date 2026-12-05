using System.Text.Json.Nodes;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Entities;

namespace ServiceLib.Tests.Common;

public class FinalmaskHelperTests
{
    [Test]
    public async Task Sanitize_FixesRealityTlsHelloAndLegacyInterval()
    {
        var fm = JsonNode.Parse("""
        {
          "tcp": [
            {
              "type": "fragment",
              "settings": { "length": "10-20", "packets": "tlshello", "interval": "10-20" }
            }
          ]
        }
        """)!.AsObject();

        var updated = FinalmaskHelper.ApplyPolicy(fm, "reality", isWireGuard: false, FinalmaskHelper.ModeAuto, FinalmaskHelper.PresetOff, out var changed);

        await Assert.That(changed).IsTrue();
        await Assert.That(updated).IsNotNull();
        await Assert.That(FinalmaskHelper.HasTcpFragment(updated)).IsTrue();
        var settings = updated!["tcp"]![0]!["settings"]!.AsObject();
        await Assert.That(settings["packets"]!.GetValue<string>()).IsEqualTo("1-3");
        await Assert.That(settings["delay"]!.GetValue<string>()).IsEqualTo("10-20");
        await Assert.That(settings["interval"]).IsNull();
    }

    [Test]
    public async Task Sanitize_KeepsTlsHelloOnPlainTlsWhileMigratingInterval()
    {
        var fm = JsonNode.Parse("""
        {
          "tcp": [
            {
              "type": "fragment",
              "settings": { "length": "10-20", "packets": "tlshello", "interval": "5-10" }
            }
          ]
        }
        """)!.AsObject();

        var updated = FinalmaskHelper.ApplyPolicy(fm, "tls", isWireGuard: false, FinalmaskHelper.ModeAuto, FinalmaskHelper.PresetOff, out var changed);

        await Assert.That(changed).IsTrue();
        var settings = updated!["tcp"]![0]!["settings"]!.AsObject();
        await Assert.That(settings["packets"]!.GetValue<string>()).IsEqualTo("tlshello");
        await Assert.That(settings["delay"]!.GetValue<string>()).IsEqualTo("5-10");
        await Assert.That(settings["interval"]).IsNull();
    }

    [Test]
    public async Task ApplyPolicy_StripRemovesTcpFragmentButKeepsQuicParams()
    {
        var fm = JsonNode.Parse("""
        {
          "quicParams": { "congestion": "bbr" },
          "tcp": [
            { "type": "fragment", "settings": { "packets": "1-3", "length": "10-20", "delay": "10-20" } }
          ]
        }
        """)!.AsObject();

        var updated = FinalmaskHelper.ApplyPolicy(fm, "tls", isWireGuard: false, FinalmaskHelper.ModeStrip, FinalmaskHelper.PresetTlsFine, out var changed);

        await Assert.That(changed).IsTrue();
        await Assert.That(updated).IsNotNull();
        await Assert.That(FinalmaskHelper.HasTcpFragment(updated)).IsFalse();
        await Assert.That(updated!["quicParams"]).IsNotNull();
    }

    [Test]
    public async Task ApplyPolicy_OverrideReplacesProviderFragmentWithChosenPreset()
    {
        var fm = JsonNode.Parse("""
        {
          "tcp": [
            { "type": "fragment", "settings": { "packets": "tlshello", "length": "10-20", "interval": "10-20" } }
          ]
        }
        """)!.AsObject();

        var updated = FinalmaskHelper.ApplyPolicy(fm, "reality", isWireGuard: false, FinalmaskHelper.ModeOverride, FinalmaskHelper.PresetTlsMild, out var changed);

        await Assert.That(changed).IsTrue();
        var tcp = updated!["tcp"]!.AsArray();
        await Assert.That(tcp.Count).IsEqualTo(1);
        var settings = tcp[0]!["settings"]!.AsObject();
        await Assert.That(settings["packets"]!.GetValue<string>()).IsEqualTo("1-3");
        await Assert.That(settings["length"]!.GetValue<string>()).IsEqualTo("50-100");
        await Assert.That(settings["delay"]!.GetValue<string>()).IsEqualTo("10-20");
    }

    [Test]
    public async Task ApplyPolicy_AddsWireGuardUdpNoiseWhenSelected()
    {
        var updated = FinalmaskHelper.ApplyPolicy(null, null, isWireGuard: true, FinalmaskHelper.ModeAuto, FinalmaskHelper.PresetWgNoise, out var changed);

        await Assert.That(changed).IsTrue();
        await Assert.That(updated).IsNotNull();
        await Assert.That(FinalmaskHelper.HasUdpNoise(updated)).IsTrue();
        var noiseArr = updated!["udp"]![0]!["settings"]!["noise"]!.AsArray();
        await Assert.That(noiseArr.Count).IsEqualTo(4);
    }

    [Test]
    public async Task CustomConfigFragment_DetectsSanitizesAndListsAllBalancerServers()
    {
        const string json = """
        {
          "outbounds": [
            {
              "tag": "proxy-1",
              "protocol": "vless",
              "settings": { "vnext": [ { "address": "node1.example.com", "port": 443 } ] },
              "streamSettings": {
                "network": "tcp",
                "security": "reality",
                "finalmask": {
                  "tcp": [ { "type": "fragment", "settings": { "length": "10-20", "packets": "tlshello", "interval": "10-20" } } ]
                }
              }
            },
            {
              "tag": "proxy-2",
              "protocol": "vless",
              "settings": { "vnext": [ { "address": "node2.example.com", "port": 8443 } ] },
              "streamSettings": { "network": "tcp", "security": "reality" }
            },
            { "tag": "direct", "protocol": "freedom" }
          ]
        }
        """;

        await Assert.That(CustomConfigFragment.HasTcpFragment(json)).IsTrue();
        var servers = CustomConfigFragment.AllServers(json);
        await Assert.That(servers.Count).IsEqualTo(2);
        await Assert.That(servers.Contains(("node1.example.com", 443))).IsTrue();
        await Assert.That(servers.Contains(("node2.example.com", 8443))).IsTrue();

        var fixedJson = CustomConfigFragment.ApplyPolicy(json, FinalmaskHelper.ModeAuto, FinalmaskHelper.PresetOff);
        var root = JsonNode.Parse(fixedJson)!.AsObject();
        var s0 = root["outbounds"]![0]!["streamSettings"]!["finalmask"]!["tcp"]![0]!["settings"]!.AsObject();
        await Assert.That(s0["packets"]!.GetValue<string>()).IsEqualTo("1-3");
        await Assert.That(s0["delay"]!.GetValue<string>()).IsEqualTo("10-20");
        await Assert.That(s0["interval"]).IsNull();
    }

    [Test]
    public async Task VpnStrategyManager_HasEffectiveTcpFragment_RespectsProviderCustomPresetAndStrip()
    {
        var zapret = new ZapretItem { FinalmaskMode = FinalmaskHelper.ModeAuto, FinalmaskPreset = FinalmaskHelper.PresetOff };
        var profileWithFm = new ProfileItem
        {
            ConfigType = EConfigType.VLESS,
            Finalmask = """{"tcp":[{"type":"fragment","settings":{"packets":"1-3"}}]}""",
        };
        var plainProfile = new ProfileItem { ConfigType = EConfigType.VLESS };

        await Assert.That(VpnStrategyManager.HasEffectiveTcpFragment(profileWithFm, null, zapret)).IsTrue();
        await Assert.That(VpnStrategyManager.HasEffectiveTcpFragment(plainProfile, null, zapret)).IsFalse();

        // Standalone preset enables TCP fragment on plain servers too
        zapret.FinalmaskPreset = FinalmaskHelper.PresetTlsMild;
        await Assert.That(VpnStrategyManager.HasEffectiveTcpFragment(plainProfile, null, zapret)).IsTrue();

        // Strip disables effective TCP fragment even if provider supplied fm=
        zapret.FinalmaskMode = FinalmaskHelper.ModeStrip;
        await Assert.That(VpnStrategyManager.HasEffectiveTcpFragment(profileWithFm, null, zapret)).IsFalse();
    }
}
