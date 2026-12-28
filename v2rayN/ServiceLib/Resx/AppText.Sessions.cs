namespace ServiceLib.Resx;

public static partial class AppText
{
    public static string ReleaseAll => T("Снять защиту со всех", "End all protection");
    public static string ProtectedCount => T("Под защитой {0}", "{0} protected");
    public static string RecoverPath => T("Восстановить", "Restore");
    public static string PathIndependent => T("Проверим резерв для этой группы. Остальные группы сохранят свои узлы.",
        "Check a backup for this group. Other groups keep their nodes.");
    public static string PathShared => T("Путь общий. Смена узла затронула бы другие соединения.",
        "Shared path. Switching nodes could affect other connections.");
    public static string PathUncertain => T("Связь приложения с отдельной группой не подтверждена.",
        "Could not match this app to a separate group.");
    public static string PathWaiting => T("Пока нет новых входящих данных по этому пути", "No new incoming data on this path yet");
    public static string ProbeReply => T("Контрольные ответы {0} из {1}", "Probe replies {0} of {1}");
    public static string PathDelay => T("через {0} мс после проверки", "{0} ms after the check");
    public static string PathHint => T("Счётчики TUN обновляются примерно раз в 5 секунд. Вкладки одного приложения на общем пути неразличимы.",
        "TUN counters refresh about every 5 seconds. Tabs sharing an app and path cannot be distinguished.");
}
