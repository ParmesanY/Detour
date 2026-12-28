namespace ServiceLib.Resx;

public static partial class AppText
{
    public static string PreviewTitle => T("Маршрут до сохранения", "Preview route");
    public static string PreviewHint => T("Домен, IP или приложение. Сравнение работает локально без DNS и сетевых запросов. По умолчанию используется TCP 443.", "Enter a domain, IP or app. Local only, with no DNS or network requests. Defaults to TCP 443.");
    public static string PreviewAddress => T("Домен, URL или IP", "Domain, URL or IP");
    public static string PreviewApp => T("Приложение или путь", "App or path");
    public static string PreviewRun => T("Сравнить", "Compare");
    public static string PreviewBefore => T("Сейчас", "Current");
    public static string PreviewAfter => T("После сохранения", "After saving");
    public static string PreviewFirst => T("первое совпадение", "first match");
    public static string PreviewUnknown => T("Маршрут не определён", "Route uncertain");
    public static string PreviewUnknownHint => T("Более раннее условие зависит от данных ядра, DNS или сведений о приложении.", "An earlier condition depends on core data, DNS or process details.");
    public static string PreviewDefault => T("Нет совпадения. Дальше действуют правила ядра.", "No match. Core routing takes over.");
    public static string PreviewInvalid => T("Укажите один адрес или приложение. Для IP используйте отдельный адрес без маски.", "Enter an address or app. Use a single IP without a subnet mask.");
    public static string PreviewUnavailable => T("Сравнение недоступно. Проверьте список серверов и введите данные ещё раз.", "Preview unavailable. Check your server list and try again.");
    public static string PreviewService => T("Служебное правило выше пользовательских.", "An internal rule precedes user rules.");
    public static string PreviewTun => T("Встроенное правило TUN блокирует трафик до проверки вашего списка.", "A built-in TUN rule blocks traffic before your rules apply.");
    public static string PreviewTunDns => T("Решение встроенного правила TUN зависит от IP, который вернёт DNS.", "The built-in TUN rule depends on the IP address returned by DNS.");
    public static string PreviewDns => T("Запрос на порту 53 обрабатывает DNS-служба ядра.", "The core's DNS service handles traffic on port 53.");
    public static string PreviewPreset => T("В наборе {0} доменов, {1} IP и сетей, {2} приложений", "Preset contains {0} domains, {1} IPs or ranges and {2} apps");
    public static string PreviewDisabled => T("Отключены и пропущены", "Disabled and skipped");
    public static string PreviewLater => T("Тоже подходят, но ниже", "Also match lower down");
    public static string PreviewDirect => T("Возможен прямой выход без VPN.", "Traffic may go directly without VPN.");
    public static string PreviewUnblocked => T("Прежний запрет может перестать действовать.", "The existing block may no longer apply.");
    public static string PreviewProtected => T("Применение сейчас перезапустит ядро и может прервать защищённые сеансы.",
        "Applying now will restart the core and may interrupt protected sessions.");
    public static string RulesAfterSession => T("Применить после сеанса", "Apply after session");
    public static string RulesApplyNow => T("Применить сейчас", "Apply now");
    public static string RulesCancelWait => T("Отменить ожидание", "Cancel pending change");
    public static string RulesWaiting => T("До снятия защиты действуют прежние правила. Правка или выход отменит ожидание. Применение сейчас может прервать связь.",
        "Current rules stay active until protection ends. Editing or quitting cancels the request. Applying now may interrupt connections.");
    public static string RulesWaitCancelled => T("Ожидание отменено. Черновик остался в редакторе.",
        "Pending change cancelled. The draft is still in the editor.");
    public static string RulesStored => T("Правила сохранены. Применение при перезапуске ядра.",
        "Rules saved. They take effect when the core restarts.");
    public static string RulesPresetDraft => T("Правка в редакторе. Выберите, когда её применить.",
        "Draft loaded in the editor. Choose when to apply it.");
    public static string RulesConflict => T("Условия подключения или правила изменились. Черновик сохранён в редакторе. Проверьте сравнение перед применением.",
        "Connection state or rules changed. The draft is still in the editor. Review the comparison before applying.");
    public static string RulesComparison => T("Правил сейчас {0}, в черновике {1}. Укажите адрес или программу для сравнения маршрутов.",
        "Current rules {0}, draft rules {1}. Enter an address or app to compare routes.");
    public static string PreviewProcessHint => T("Для совпадения ядро должно распознать процесс.", "Matching depends on the core identifying the process.");
    public static string PreviewNoApp => T("Приложение не указано. Сопоставление по имени процесса пропущено.", "No app specified. Process name matches are skipped.");
    public static string PreviewZapret => T("Выбран режим zapret. Маршрут идёт без VPN.", "Zapret mode uses a direct route without VPN.");
    public static string PreviewCustom => T("Показан выбор правил Detour. Итог зависит от профиля и шаблона ядра.", "This shows Detour rules. The final route depends on the profile and core template.");
    public static string PreviewHybrid => T("Резервный режим может сменить маршрут.", "Failover can change this route.");
    public static string PreviewWarpFallback => T("WARP выключен. Выбран VPN.", "WARP is off. Using VPN.");
    public static string PreviewAuto => T("Автовыбор по последней задержке", "Auto by last latency");
    public static string PreviewExact => T("точное имя", "exact name");
    public static string PreviewPartial => T("частичное совпадение", "partial match");
    public static string PreviewAmbiguous => T("неоднозначное имя", "ambiguous name");
    public static string PreviewMissing => T("сервер не найден", "server missing");
    public static string PreviewPinned => T("Только этот узел. Если он недоступен, подключение не переключится на другой сервер.", "Only this endpoint is allowed. Connections will not switch servers if it is unavailable.");
    public static string PreviewPinBlocked => T("Закреплённый профиль не найден однозначно. Подключение заблокировано.", "No unique match for the pinned profile. Connection blocked.");
    public static string PreviewFailed => T("не прошёл последнюю проверку", "last check failed");
    public static string PreviewSelector => T("Указан первый сервер при запуске. Во время работы возможен переход на резерв.", "Shows the initial server. Failover can switch to a reserve at runtime.");
    public static string RulesUndo => T("Вернуть предыдущие правила", "Restore previous rules");
    public static string RulesUndone => T("Предыдущие правила восстановлены.", "Previous rules restored.");
    public static string RulesStale => T("Правила изменились или не сохранились. Скопируйте нужные правки и перечитайте список.", "Rules changed or could not be saved. Copy your edits and reload the list.");
}
