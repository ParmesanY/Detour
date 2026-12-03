namespace ServiceLib.Tests.Fmt;

// Providers already hand out these settings (Gemini Deep Research #2, 11.2026): asymmetric XHTTP
// (downloadSettings inside "extra"), VLESS Encryption (ML-KEM) and the TLS options that replace
// allowInsecure (pcs = pinnedPeerCertSha256, vcn = verifyPeerCertByName). An import that drops
// any of them gives a profile that silently fails to connect.
public class VlessModernFieldsFmtTests
{
    private const string Encryption = "mlkem768x25519plus.native.0rtt.AAAAbbbbCCCCdddd";
    private const string Pcs = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private static string Extra => """{"downloadSettings":{"address":"dl.example.net","port":443,"network":"xhttp","security":"tls","xhttpSettings":{"path":"/dl"}},"xmux":{"maxConnections":2}}""";

    private static string ShareUri =>
        "vless://11111111-2222-3333-4444-555555555555@up.example.net:443"
        + "?encryption=" + Uri.EscapeDataString(Encryption)
        + "&security=tls&sni=up.example.net&fp=firefox"
        + "&pcs=" + Pcs
        + "&vcn=" + Uri.EscapeDataString("cdn.example.net")
        + "&type=xhttp&path=%2Fup&mode=packet-up"
        + "&extra=" + Uri.EscapeDataString(Extra)
        + "#modern";

    [Test]
    public async Task ResolveConfig_KeepsEncryptionTlsPinsAndDownloadSettings()
    {
        var item = FmtHandler.ResolveConfig(ShareUri, out var msg);

        await item.Should().NotBeNull().Because(msg);
        await item!.GetProtocolExtra().VlessEncryption.Should().BeEqualTo(Encryption);
        await item.CertSha.Should().BeEqualTo(Pcs);
        await item.VerifyPeerCertByName.Should().BeEqualTo("cdn.example.net");

        var transport = item.GetTransportExtra();
        await transport.XhttpMode.Should().BeEqualTo("packet-up");
        var extra = JsonUtils.ParseJson(transport.XhttpExtra!);
        await (extra?["downloadSettings"]?["address"]?.GetValue<string>()).Should().BeEqualTo("dl.example.net");
        await (extra?["xmux"]?["maxConnections"]?.GetValue<int>()).Should().BeEqualTo(2);
    }

    [Test]
    public async Task ShareUri_RoundTrip_KeepsTheSameFields()
    {
        var item = FmtHandler.ResolveConfig(ShareUri, out _);
        var again = FmtHandler.ResolveConfig(FmtHandler.GetShareUri(item!)!, out var msg);

        await again.Should().NotBeNull().Because(msg);
        await again!.GetProtocolExtra().VlessEncryption.Should().BeEqualTo(Encryption);
        await again.CertSha.Should().BeEqualTo(Pcs);
        await again.VerifyPeerCertByName.Should().BeEqualTo("cdn.example.net");
        var extra = JsonUtils.ParseJson(again.GetTransportExtra().XhttpExtra!);
        await (extra?["downloadSettings"]?["address"]?.GetValue<string>()).Should().BeEqualTo("dl.example.net");
    }
}
