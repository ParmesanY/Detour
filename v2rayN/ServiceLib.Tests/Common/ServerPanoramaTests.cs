namespace ServiceLib.Tests.Common;

public class ServerPanoramaTests
{
    [Test]
    public async Task EmptyListsOfferTheRightNextStep()
    {
        var favorites = AppText.PanoramaHints(true, true, "");
        var filtered = AppText.PanoramaHints(true, true, "Tokyo");
        await Assert.That(favorites.List).IsEqualTo(AppText.PanoramaNoFavorites);
        await Assert.That(favorites.Preview).IsNotEqualTo(AppText.PanoramaChoose);
        await Assert.That(filtered.List).IsEqualTo(AppText.PanoramaNoMatches);
        await Assert.That(filtered.Preview).IsNotEqualTo(favorites.Preview);
        await Assert.That(AppText.PanoramaHints(true, false, null).Preview).IsEqualTo(AppText.ConnNoServer);
        await Assert.That(AppText.PanoramaHints(false, false, null).Preview).IsEqualTo(AppText.PanoramaChoose);
    }

    [Test]
    [Arguments("🇳🇱 Amsterdam · 02", "NL")]
    [Arguments("🇷🇺 → 🇸🇪 КВН 3", "SE")]
    [Arguments("🇷🇺 🇩🇪 Frankfurt-05", "DE-frankfurt")]
    [Arguments("Германия / Франкфурт 05", "DE-frankfurt")]
    [Arguments("Нидерланды 03", "NL")]
    [Arguments("NL-02", "NL")]
    [Arguments("NL · 100 GB", "NL")]
    [Arguments("GB-01", "GB")]
    [Arguments("Швеция | Stockholm", "SE")]
    [Arguments("Москва → Helsinki", "FI")]
    [Arguments("TOKYO#2", "JP")]
    [Arguments("Seoul_1", "KR")]
    [Arguments("Нью-Йорк 07", "US")]
    [Arguments("New York", "US")]
    [Arguments("🇵🇱 Frankfurt", "PL")]
    public async Task UsesOnlyTheNameAndPrefersTheExitFlag(string name, string expected)
    {
        await Assert.That(ServerPanorama.Find(name)?.Id).IsEqualTo(expected);
    }

    [Test]
    public async Task NeverUsesUntrustedNamesAsImagePaths()
    {
        foreach (var name in new[] { null, "", "   ", "my-profile", "Остаток 50 GB", "Traffic 50GB", "cdn.example.invalid", "Test 22", "🇷🇺→🇧🇷 Moscow", "🇦🇺", "file:///C:/test.jpg" })
        {
            await Assert.That(ServerPanorama.Find(name)).IsNull();
        }

        foreach (var picture in ServerPanorama.Pictures)
        {
            await Assert.That(ServerPanorama.Find(picture.CityRu)).IsEqualTo(picture);
            await Assert.That(ServerPanorama.Find(picture.CityEn)).IsEqualTo(picture);
            await Assert.That(picture.ResourceName).IsEqualTo($"Detour.Panoramas.{picture.Id}.jpg");
        }
    }

    [Test]
    public async Task LabelsKeepOriginalSuffixesAndDoNotChangeTheProfile()
    {
        const string remarks = "🇷🇺 → 🇳🇱 Амстердам · 02";
        var profile = new ProfileItemModel { ConfigType = EConfigType.VLESS, StreamSecurity = "reality", Remarks = remarks };
        await Assert.That(profile.DisplayName).IsEqualTo("Амстердам · 02");
        await Assert.That(profile.Remarks).IsEqualTo(remarks);
        await Assert.That(ServerPanorama.Protocol(profile)).IsEqualTo("VLESS · Reality");
        await Assert.That(ServerPanorama.Latency(0)).IsEqualTo("—");
        await Assert.That(ServerPanorama.DisplayName("🇫🇮", EConfigType.VLESS)).IsEqualTo("FI");
        await Assert.That(ServerPanorama.DisplayName("", EConfigType.VLESS)).IsEqualTo("VLESS");
        await Assert.That(JsonUtils.Serialize(profile).Contains("DisplayName")).IsFalse();
    }

    [Test]
    public async Task ExistingLayoutsStartWithNamesAndRetainTheTableSettings()
    {
        var config = JsonUtils.Deserialize<Config>("""{"IndexId":"active","UiItem":{"MainColumnItem":[{"Name":"Remarks","Width":345}]}}""")!;
        await Assert.That(config.UiItem.ShowServerTable).IsFalse();
        config.UiItem.FavoriteProfileIds = ["another"];
        config.UiItem.ShowServerTable = true;
        var saved = JsonUtils.Deserialize<Config>(JsonUtils.Serialize(config, true, true))!;
        await Assert.That(saved.IndexId).IsEqualTo("active");
        await Assert.That(saved.UiItem.ShowServerTable).IsTrue();
        await Assert.That(saved.UiItem.FavoriteProfileIds!.Single()).IsEqualTo("another");
        await Assert.That(saved.UiItem.MainColumnItem.Single().Width).IsEqualTo(345);
    }
}
