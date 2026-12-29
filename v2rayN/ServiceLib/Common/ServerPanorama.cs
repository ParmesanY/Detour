namespace ServiceLib.Common;

/// <summary>Local artwork, never a lookup of a server's address or reported IP.</summary>
public sealed partial record ServerPanorama(string Id, string CityRu, string CityEn, string CountryRu, string CountryEn, string Aliases = "")
{
    public string Code => Id[..2];
    public string City => AppText.IsRussian ? CityRu : CityEn;
    public string Country => AppText.IsRussian ? CountryRu : CountryEn;
    public string ResourceName => $"Detour.Panoramas.{Id}.jpg";

    internal static readonly ServerPanorama[] Pictures =
    [
        new("AT", "Вена", "Vienna", "Австрия", "Austria", "wien österreich"),
        new("CA", "Торонто", "Toronto", "Канада", "Canada"),
        new("CH", "Цюрих", "Zurich", "Швейцария", "Switzerland", "zürich schweiz"),
        new("CZ", "Прага", "Prague", "Чехия", "Czechia", "praha czech"),
        new("DE", "Берлин", "Berlin", "Германия", "Germany", "deutschland"),
        new("DE-frankfurt", "Франкфурт", "Frankfurt", "Германия", "Germany"),
        new("EE", "Таллин", "Tallinn", "Эстония", "Estonia", "таллинн eesti"),
        new("ES", "Мадрид", "Madrid", "Испания", "Spain", "españa"),
        new("FI", "Хельсинки", "Helsinki", "Финляндия", "Finland", "suomi фин"),
        new("FR", "Париж", "Paris", "Франция", "France"),
        new("GB", "Лондон", "London", "Великобритания", "United Kingdom", "uk britain англия британия england"),
        new("IT", "Милан", "Milan", "Италия", "Italy", "milano italia"),
        new("JP", "Токио", "Tokyo", "Япония", "Japan"),
        new("KR", "Сеул", "Seoul", "Южная Корея", "South Korea", "korea корея"),
        new("KZ", "Астана", "Astana", "Казахстан", "Kazakhstan"),
        new("LT", "Вильнюс", "Vilnius", "Литва", "Lithuania"),
        new("LV", "Рига", "Riga", "Латвия", "Latvia", "rīga"),
        new("NL", "Амстердам", "Amsterdam", "Нидерланды", "Netherlands", "holland голландия nederland нид ams"),
        new("PL", "Варшава", "Warsaw", "Польша", "Poland", "warszawa polska"),
        new("RU", "Москва", "Moscow", "Россия", "Russia", "мск msk"),
        new("SE", "Стокгольм", "Stockholm", "Швеция", "Sweden", "sverige шве"),
        new("SG", "Сингапур", "Singapore", "Сингапур", "Singapore"),
        new("TR", "Стамбул", "Istanbul", "Турция", "Türkiye", "turkey"),
        new("US", "Нью-Йорк", "New York", "США", "United States", "usa nyc америка newyork ньюйорк"),
    ];

    private static readonly Dictionary<string, ServerPanorama> ById = Pictures.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ServerPanorama> ByName = BuildIndex();

    private static Dictionary<string, ServerPanorama> BuildIndex()
    {
        var index = new Dictionary<string, ServerPanorama>(StringComparer.OrdinalIgnoreCase);
        foreach (var picture in Pictures)
        {
            index[picture.CityEn] = index[picture.CityRu] = picture;
            if (picture.Id == picture.Code)
            {
                index[picture.CountryEn] = index[picture.CountryRu] = picture;
            }
            foreach (var alias in picture.Aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                index[alias] = picture;
            }
        }
        return index;
    }

    // A traffic allowance such as "100 GB" is not a country code.
    [GeneratedRegex(@"\b\d+\s*GB\b|[\p{L}\p{M}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    public static ServerPanorama? Find(string? remarks)
    {
        if (string.IsNullOrWhiteSpace(remarks)) return null;

        // A relay's last flag wins, even when there is no artwork for its destination.
        var exit = ServerNameFormatter.ExitCountry(remarks);
        var country = exit == null ? null : ById.GetValueOrDefault(exit);
        if (exit != null && country == null) return null;

        ServerPanorama? named = null;
        string? previous = null;
        foreach (Match token in Words().Matches(remarks))
        {
            var word = token.Value;
            var picture = ByName.GetValueOrDefault(word);
            if (previous != null && picture == null)
            {
                picture = ByName.GetValueOrDefault($"{previous} {word}") ?? ByName.GetValueOrDefault($"{previous}-{word}");
            }
            previous = word;
            if (picture != null && (exit == null || exit == picture.Code))
            {
                // A specific city beats the default country photo, in either word order.
                if (named?.Code != picture.Code || named.Id == named.Code) named = picture;
            }
            else if (exit == null && word.Length == 2 && word.All(char.IsUpper) && ById.TryGetValue(word, out var iso))
            {
                country = iso;
            }
        }
        return named ?? country;
    }

    public static string DisplayName(string? remarks, EConfigType type)
    {
        var (code, name) = ServerNameFormatter.Split(remarks);
        if (code != null)
        {
            // Relay names often start with two flags separated by an arrow.
            var (last, rest) = ServerNameFormatter.Split(name);
            if (last != null)
            {
                code = last;
                name = rest.TrimStart(' ', '→', '⇢', '➜', '>', '-');
            }
        }
        return string.IsNullOrWhiteSpace(name) ? code ?? type.ToString() : name.TrimEnd();
    }

    public static string Protocol(ProfileItemModel profile)
    {
        var security = profile.StreamSecurity?.Trim().ToLowerInvariant() switch
        {
            "tls" => "TLS",
            "reality" => "Reality",
            _ => null,
        };
        return security == null ? profile.ConfigType.ToString() : $"{profile.ConfigType} · {security}";
    }

    public static string Latency(int delay) => delay switch
    {
        > 0 => $"{delay} {AppText.PanoramaMs}",
        < 0 => AppText.PanoramaTimeout,
        _ => "—",
    };
}
