namespace ServiceLib.Resx;

public static partial class AppText
{
    public static string CenterTitle => T("Центр сервисов", "Service center");
    public static string CenterPins => T("Мои сервисы", "Pinned services");
    public static string CenterPin => T("Закрепить", "Pin");
    public static string CenterUnpin => T("Открепить", "Unpin");
    public static string CenterChoose => T("Все сервисы", "All services");
    public static string CenterPage => T("Главная страница", "Homepage");
    public static string CenterDetails => T("Этапы проверки", "Check details");
    public static string CenterBatchHint => T("Проверить главные страницы всех закреплённых сервисов", "Check homepages of all pinned services");
    public static string CenterPageOk => T("Страница ответила", "Page responded");
    public static string CenterPartial => T("Проверьте узлы", "Check endpoints");
    public static string CenterCheck => T("Время проверки", "Checked at");
    public static string CenterOpenRule => T("К правилу", "View rule");
    public static string CenterOpenApp => T("К приложению", "View app");
    public static string CenterUnlinked => T("Соединение этого сервиса в TUN пока не определено.", "No matching TUN connection yet.");
    public static string CenterManyApps => T("Несколько приложений используют этот сервис.", "Several apps use this service.");
    public static string CenterNoReserve => T("Для этой группы нет отдельного резерва.", "No separate backup for this group.");
    public static string CenterReceived => T("Есть новые данные", "New data received");
    public static string CenterWaiting => T("Новых данных пока нет", "No new data yet");
    public static string CenterMedia => T("Видеосоединение", "Video connection");
    public static string CenterEndpointHint => T("Ответ узла по HTTPS не подтверждает воспроизведение видео или качество звонка.",
        "An HTTPS reply does not confirm video playback or call quality.");
    public static string CenterStale => T("Данные изменились. Повторите проверку.", "Connection changed. Please check again.");
    public static string CenterApps => T("Соединения приложений", "App connections");
    public static string CenterPath => T("Замеченный маршрут", "Observed route");
    public static string CenterPending => T("Результат не получен", "No result yet");
    internal static string CenterEndpoint(ServiceEndpoint endpoint) => endpoint switch
    {
        ServiceEndpoint.Thumbnails => T("Узел миниатюр", "Thumbnail endpoint"),
        ServiceEndpoint.Video => T("Узел видео", "Video endpoint"),
        ServiceEndpoint.Gateway => T("Шлюз", "Gateway"),
        ServiceEndpoint.Attachments => T("Вложения", "Attachments"),
        _ => T("Медиа", "Media"),
    };
}
