namespace ServiceLib.Resx;

public static partial class AppText
{
    public static string PanoramaView => T("Панорама", "Panorama");
    public static string PanoramaTable => T("Таблица", "Table");
    public static string PanoramaExpand => T("Развернуть панораму", "Expand panorama");
    public static string PanoramaRestore => T("Вернуться к списку", "Back to list");
    public static string PanoramaSwitch => T("Переключиться", "Switch");
    public static string PanoramaCurrent => T("Текущий сервер", "Current server");
    public static string PanoramaProtocol => T("ПРОТОКОЛ", "PROTOCOL");
    public static string PanoramaGroup => T("ГРУППА", "GROUP");
    public static string PanoramaLatency => T("ЗАДЕРЖКА", "LATENCY");
    public static string PanoramaMs => T("мс", "ms");
    public static string PanoramaTimeout => T("Нет ответа", "No response");
    public static string PanoramaPhoto => T("На фото", "Pictured");
    public static string PanoramaChoose => T("Выберите сервер из списка", "Select a server from the list");
    public static string PanoramaNoMatches => T("Серверы не найдены", "No servers found");
    public static string PanoramaFavorites => T("Избранное", "Favorites");
    public static string PanoramaAll => T("Все серверы", "All servers");
    public static string PanoramaFavorite => T("Добавить в избранное", "Add to favorites");
    public static string PanoramaUnfavorite => T("Убрать из избранного", "Remove from favorites");
    public static string PanoramaNoFavorites => T("В этой группе нет избранных серверов", "No favorite servers in this group");
    public static string PanoramaSettings => T("Параметры подключения", "Connection options");
    public static string PanoramaMore => T("Ещё", "More");
    public static string PanoramaApps => T("Приложения", "Apps");
    public static string PanoramaFind => T("Найти сервер", "Find server");

    public static (string List, string Preview) PanoramaHints(bool empty, bool favoritesOnly, string? search)
    {
        if (!empty) return (string.Empty, PanoramaChoose);
        if (!string.IsNullOrEmpty(search))
            return (PanoramaNoMatches, T("Измените запрос или очистите поле поиска.", "Try another name or clear the search box."));
        if (favoritesOnly)
            return (PanoramaNoFavorites, T("Нажмите звезду над списком, чтобы увидеть все серверы.",
                "Click the star above the list to see all servers."));
        return (PanoramaNoMatches, ConnNoServer);
    }
}
