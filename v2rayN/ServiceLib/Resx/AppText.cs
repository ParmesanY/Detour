namespace ServiceLib.Resx;

/// <summary>
/// UI strings of the features added in this fork (connection rules, zapret).
/// Russian for ru-* UI culture, English otherwise. Kept apart from the generated ResUI so the
/// upstream resource files stay mergeable.
/// </summary>
public static partial class AppText
{
    private static bool Ru => Thread.CurrentThread.CurrentUICulture.TwoLetterISOLanguageName == "ru"
                              || AppManager.Instance.Config?.UiItem?.CurrentLanguage?.StartsWith("ru", StringComparison.OrdinalIgnoreCase) == true;

    private static string T(string ru, string en) => Ru ? ru : en;

    public static bool IsRussian => Ru;

    public static string ServicesTitle => T("Сервисы", "Services");
    public static string ServicesHint => T(
        "Проверка через Detour читает до 24 КиБ без перехода по ссылкам. Время до TLS включает подключение к прокси. Данные актуальны пять минут.",
        "Detour reads up to 24 KiB without following redirects. Time to TLS includes the proxy connection. Results stay current for five minutes.");
    public static string ServiceBatch(ServiceBatchHealth status) => status switch
    {
        ServiceBatchHealth.Working => T("Все три проверки прошли", "All three checks passed"),
        ServiceBatchHealth.Partial => T("Часть сервисов недоступна. Другие проверки прошли.", "Some services failed while others passed."),
        ServiceBatchHealth.CoreOffline => T("Все три проверки остановились на локальном прокси.", "All three checks stopped at the local proxy."),
        ServiceBatchHealth.NoResponse => T("Ни один из трёх сервисов не прислал заголовки HTTP.", "None of the three services returned HTTP headers."),
        ServiceBatchHealth.HttpErrors => T("Все три проверки завершились с ошибкой. Получен хотя бы один ответ HTTP.", "All checks failed. At least one HTTP response was received."),
        _ => string.Empty,
    };

    public static string ServiceProbeDetails(ServiceProbeResult? probe)
    {
        if (probe == null) return string.Empty;
        var parts = new List<string>();
        string Ms(TimeSpan t) => $"{Math.Ceiling(t.TotalMilliseconds)} {T("мс", "ms")}";
        var stage = probe.Stage switch
        {
            ProbeStage.LocalProxy => T("Подключение к прокси", "Connecting to proxy"),
            ProbeStage.Tunnel => T("До завершения TLS", "Before TLS completed"),
            ProbeStage.Headers => T("Ожидание заголовков", "Waiting for headers"),
            ProbeStage.Body => T("Загрузка ответа", "Reading response"),
            _ => null,
        };
        if (stage != null)
            parts.Add($"{stage} — {(probe.TimedOut ? T("тайм-аут", "timed out") : T("сбой", "failed"))}");
        if (probe.Stage != ProbeStage.Complete) parts.Add(Ms(probe.Total));
        if (probe.ExitNumber is { } exit) parts.Add(T($"Выход №{exit}", $"Exit #{exit}"));
        if (probe.ProxyReady is { } proxy) parts.Add($"{T("Прокси", "Proxy")} {Ms(proxy)}");
        if (probe.TlsReady is { } tls) parts.Add($"{T("До TLS", "Time to TLS")} {Ms(tls)}");
        if (probe.HeadersReady is { } ready) parts.Add($"{T("До заголовков", "Time to headers")} {Ms(ready)}");
        if (probe.StatusCode is { } code)
            parts.Add($"HTTP {code}" + (code is >= 300 and < 400 ? T(" (без перехода)", " (not followed)") : ""));
        if (probe.Stage is ProbeStage.Body or ProbeStage.Complete)
        {
            var bytes = $"{probe.BytesRead} {T("Б", "B")}";
            if (probe.HeadersReady is { } headers) bytes += $" {T("за", "in")} {Ms(probe.Total - headers)}";
            parts.Add(bytes);
        }
        return string.Join("  ·  ", parts);
    }
    public static string ServiceCheckTime => T("HTTPS · {0} мс", "HTTPS · {0} ms");
    public static string ServiceCheck => T("Проверить", "Check");
    public static string ServicesCheckAll => T("Проверить все три", "Check all three");
    public static string ServiceRule => T("Правило сайта", "Site rule");
    public static string ServiceDefault => T("По умолчанию", "Default");
    public static string ServiceOverride => T("Общий режим", "Override");
    public static string ServiceConnection => T("Последнее соединение", "Last connection");
    public static string ServiceUnknown => T("Нет свежих данных", "No recent data");
    public static string ServiceHistory => T("Переключения за сеанс", "Switches this session");
    public static string ServiceEmpty => T("Автоматических переключений между zapret и VPN пока не было.",
        "No automatic switches between zapret and VPN yet.");
    public static string ServiceFailed => T("Повторные сбои проверки zapret", "Repeated zapret check failures");
    public static string ServiceRecovered => T("Все адреса снова прошли проверку zapret", "All endpoints passed the zapret checks");
    public static string ServicePending => T("Новый маршрут ещё не проверен", "New route not checked yet");
    public static string ServiceAuto => T("Правила, добавленные автоматически", "Automatically added rules");
    public static string ServiceUndo => T("Отменить", "Undo");
    public static string ServiceKeep => T("Больше не менять автоматически", "Keep as manual rule");
    public static string ServiceKeepHint => T("Оставить это правило как ручное. Пока оно включено, Detour пропустит сайт при автоисправлении.",
        "Keep this rule as a manual one. While enabled it excludes the site from automatic fixes.");
    public static string ServiceSaveError => T("Не удалось сохранить изменения. Проверьте текущие правила.", "Could not save changes. Check the current rules.");
    public static string ServiceCheckError => T("Не удалось выполнить проверку.", "Could not run the check.");
    public static string ServiceHealthName(ServiceHealth health) => health switch
    {
        ServiceHealth.Checking => T("Проверяем…", "Checking…"),
        ServiceHealth.Working => T("Работает", "Working"),
        ServiceHealth.Unavailable => T("Недоступен", "Unavailable"),
        ServiceHealth.CoreOffline => T("Локальный прокси недоступен", "Local proxy unavailable"),
        _ => ServiceUnknown,
    };

    // Navigation
    public static string NavServers => T("Серверы", "Servers");
    public static string NavRules => T("Правила", "Rules");
    public static string NavZapret => "zapret";
    public static string NavConnections => T("Соединения", "Connections");
    public static string NavGroups => T("Группы", "Groups");
    public static string NavLog => T("Журнал", "Log");
    public static string NavSettings => T("Настройки", "Settings");
    public static string NavAppearance => T("Оформление", "Appearance");
    public static string NavHelp => T("Справка", "Help");
    public static string FontFamily => T("Шрифт", "Font");

    // Connection panel
    public static string ConnConnected => T("Подключено", "Connected");
    public static string ConnDisconnected => T("Не подключено", "Not connected");
    public static string ConnConnect => T("Подключить", "Connect");
    public static string ConnDisconnect => T("Отключить", "Disconnect");
    public static string ConnSelected => T("Сервер: {0}", "Server: {0}");
    public static string ConnViaTun => T("Весь компьютер через {0}", "Whole computer via {0}");
    public static string ConnViaProxy => T("Программы с системным прокси через {0}", "System-proxy apps via {0}");
    public static string ConnNoServer => T("Сначала добавьте сервер или подписку (Ctrl+V со ссылкой).",
        "Add a server or a subscription first (Ctrl+V with a link).");
    public static string ConnModeTun => T("Весь компьютер (TUN)", "Whole computer (TUN)");
    public static string ConnModeProxy => T("Системный прокси", "System proxy");
    public static string ConnModeHint => T(
        "TUN пропускает через клиент все программы и нужен для правил по приложениям. Системный прокси работает только с браузерами и программами, которые его поддерживают.",
        "TUN routes every app through the client and is needed for per-app rules. System proxy only covers browsers and apps that support it.");

    public static string WatchdogToVpn => T("{0}: напрямую через zapret не открывается, теперь через VPN.",
        "{0}: doesn't open directly through zapret, now via VPN.");
    public static string WatchdogToZapret => T("{0}: zapret работает, теперь напрямую без VPN.",
        "{0}: zapret works, now direct without VPN.");

    public static string ConflictTunAdapter => T("сетевой туннель", "tunnel adapter");
    public static string ConflictWarning => T(
        "Запущен другой VPN или обход блокировок: {0}. Два таких приложения мешают друг другу, и сайты могут перестать открываться. Закройте лишнее перед подключением.",
        "Another VPN or bypass tool is running: {0}. Two of them get in each other's way and sites may stop loading. Close the extra one before connecting.");
    public static string AutoRunWindows => T("Запускать вместе с Windows", "Start with Windows");
    public static string AutoRunWindowsHint => T(
        "Лучше включать, когда клиент запущен от имени администратора: тогда он стартует с правами для TUN и zapret без запроса UAC.",
        "Best turned on while the client runs as administrator: it then starts with rights for TUN and zapret without a UAC prompt.");
    public static string ConnectOnStartup => T("Подключаться при запуске", "Connect on startup");
    public static string ConnectOnStartupHint => T("Восстанавливает последнее подключение: тот же сервер и тот же режим.",
        "Restores the last connection: the same server and mode.");
    public static string ZapretNeedsAdminRestart => T("zapret включён: перезапускаю клиент с правами администратора.",
        "zapret is on: restarting the client as administrator.");

    public static string IpCheck => T("Проверить IP", "Check IP");
    public static string IpChecking => T("Проверяю…", "Checking…");
    public static string IpCheckResult => T("Сайты видят вас как {0} ({1}, {2}).", "Sites see you as {0} ({1}, {2}).");
    public static string IpCheckRussian => T("Сайты видят российский адрес {0} ({1}, {2}): трафик идёт мимо VPN или выбран сервер с выходом в России.",
        "Sites see a Russian address {0} ({1}, {2}): traffic bypasses the VPN or the server exits in Russia.");
    public static string IpCheckFailed => T("Не удалось проверить: сервис проверки IP недоступен.", "Check failed: the IP service is unreachable.");

    public static string KillSwitch => T("Kill switch", "Kill switch");
    public static string KillSwitchHint => T(
        "Если соединение с VPN оборвётся, интернет блокируется, пока клиент не переподключится. Так ничего не уйдёт в обход VPN. Нужны права администратора.",
        "If the VPN connection drops, internet is blocked until the client reconnects, so nothing leaks outside the VPN. Needs administrator rights.");
    public static string KillSwitchEngaged => T("VPN отключился — интернет заблокирован до переподключения (kill switch).",
        "VPN dropped — internet is blocked until it reconnects (kill switch).");
    public static string KillSwitchReleased => T("Kill switch снят, интернет снова доступен.", "Kill switch released, internet is available again.");
    public static string KillSwitchNeedsAdmin => T("Kill switch не сработал: клиент запущен без прав администратора.",
        "Kill switch could not engage: the client isn't running as administrator.");
    public static string KillSwitchFailed => T("Kill switch не сработал:", "Kill switch failed:");
    public static string KillSwitchUnblock => T("Разблокировать интернет", "Unblock internet");

    // Server table
    public static string ColServer => T("Сервер", "Server");
    public static string ColType => T("Тип", "Type");
    public static string FilterServers => T("Поиск по названию (Enter)", "Search by name (Enter)");
    public static string CtxConnect => T("Подключиться", "Connect");
    public static string CtxProperties => T("Свойства сервера…", "Server properties…");
    public static string CtxUrlTest => T("URL-тест выделенных", "URL test selected");
    public static string CtxPickCore => T("Подобрать ядро (Xray / sing-box)", "Pick core (Xray / sing-box)");
    public static string PickCoreSelectedOrAll => T(
        "Подобрать ядро: проверить ключи на Xray и sing-box и оставить у каждого то, где он работает быстрее. Выделенные ключи или весь список.",
        "Pick core: test keys on Xray and sing-box and keep the faster one for each. Selected keys or the whole list.");
    public static string PickCoreTesting => T("Проверяю ключи на ядре {0}…", "Testing keys on {0}…");
    public static string PickCoreDone => T("Подбор ядра завершён, изменено ключей: {0}", "Core picking done, keys changed: {0}");
    public static string CtxSpeedTest => T("Тест скорости выделенных", "Speed test selected");
    public static string CtxTcping => T("TCP-пинг выделенных", "TCP ping selected");
    public static string CtxUdpTest => T("UDP-тест выделенных", "UDP test selected");
    public static string CtxClone => T("Клонировать", "Clone");
    public static string CtxDelete => T("Удалить", "Delete");
    public static string CtxOrder => T("Порядок", "Order");
    public static string CtxShare => T("Поделиться (QR-код)", "Share (QR code)");
    public static string TestSelectedOrAll => T("Тест задержки: выделенные серверы, а если выделен один — вся группа",
        "Latency test: selected servers, or the whole group if only one is selected");
    public static string MixedTestSelectedOrAll => T("Полный тест: выделенные серверы, а если выделен один — вся группа",
        "Full test: selected servers, or the whole group if only one is selected");

    // Servers page
    public static string Groups => T("Группы", "Groups");
    public static string GroupNew => T("Новая группа…", "New group…");
    public static string GroupRename => T("Переименовать текущую…", "Rename current…");
    public static string GroupDelete => T("Удалить текущую…", "Delete current…");
    public static string GroupMoveHint => T("Перенести серверы: выделите их → правая кнопка → «Переместить в группу»",
        "Move servers: select them → right click → Move to group");
    public static string GroupNewPrompt => T("Название новой группы", "New group name");
    public static string GroupRenamePrompt => T("Новое название группы", "New group name");
    public static string GroupDeleteConfirm => T("Удалить группу «{0}» вместе с её серверами ({1})?", "Delete group \"{0}\" with its {1} servers?");
    public static string GroupSelectFirst => T("Сначала выберите группу над списком серверов (не «Все»).", "Select a group above the server list first (not \"All\").");
    public static string Ok => "OK";
    public static string Cancel => T("Отмена", "Cancel");
    public static string ServersAdd => T("Добавить", "Add");
    public static string ServersSubscriptions => T("Подписки", "Subscriptions");
    public static string Reload => T("Перезапустить", "Restart");

    // Rules page
    public static string RulesTitle => T("Правила подключений", "Connection rules");
    public static string RulesSubtitle => T(
        "Что идёт через VPN, что через zapret, а что напрямую. Правила проверяются сверху вниз, срабатывает первое подходящее.",
        "What goes through VPN, through zapret or directly. Rules are checked top to bottom, the first match wins.");
    public static string RulesSyntaxTitle => T("Как писать", "Syntax");
    public static string RulesSyntax => T(
        "Discord.exe +zapret+vpn   — приложение: сначала zapret, если не работает — VPN\n" +
        "youtube.com +zapret       — домен и все поддомены через zapret\n" +
        "chatgpt.com +vpn          — через VPN\n" +
        "1.2.3.0/24 +direct        — напрямую\n" +
        "ads.example.com +block    — заблокировать\n" +
        "spotify.com +warp         — через Cloudflare WARP (страница WARP)\n" +
        "@telegram +vpn            — готовый набор\n" +
        "@youtube +vpn = Германия 1 — через свой сервер (= авто — лучший по пингу)\n" +
        "@google +vpn = !Канада | ca.example.org — один узел профиля Xray в TUN, без резерва\n" +
        "# строка                  — выключенное правило или комментарий",
        "Discord.exe +zapret+vpn   — app: zapret first, VPN if it doesn't work\n" +
        "youtube.com +zapret       — domain and subdomains through zapret\n" +
        "chatgpt.com +vpn          — through VPN\n" +
        "1.2.3.0/24 +direct        — directly\n" +
        "ads.example.com +block    — block\n" +
        "spotify.com +warp         — through Cloudflare WARP (WARP page)\n" +
        "@telegram +vpn            — preset\n" +
        "@youtube +vpn = Germany 1 — through its own server (= auto — best ping)\n" +
        "@google +vpn = !Canada | ca.example.org — one Xray profile endpoint in TUN, no fallback\n" +
        "# line                    — switched-off rule or comment");
    public static string RulesPresets => T("Готовые наборы", "Presets");
    public static string RulesPresetsHint => T("Рекомендованный режим уже подставлен, его можно поменять в тексте.",
        "The recommended mode is filled in, change it in the text if needed.");
    public static string RulesAddPreset => T("Добавить", "Add");
    public static string RulesSave => T("Сохранить и применить", "Save and apply");
    public static string RulesRevert => T("Отменить изменения", "Discard changes");
    public static string RulesSaved => T("Правила сохранены и применены.", "Rules saved and applied.");
    public static string RulesErrors => T("Есть ошибки, правила не сохранены:", "Rules not saved, fix these lines:");
    public static string RulesLearnTitle => T("Режим обучения", "Learning mode");
    public static string RulesLearnHint => T(
        "zapret не видит программы, только домены. Запустите приложение и нажмите «Слушать»: клиент запишет, к каким доменам оно обращается. Нужен режим TUN.",
        "zapret doesn't see apps, only domains. Start the app and press Listen: the client records the domains it connects to. Needs TUN mode.");
    public static string RulesLearnStart => T("Слушать 60 секунд", "Listen for 60 seconds");
    public static string RulesLearnNoProcess => T("В правилах нет приложений (*.exe).", "There are no app (*.exe) rules.");
    public static string RulesLearnDone => T("{0}: найдено доменов {1}, IP {2}.", "{0}: found {1} domains, {2} IPs.");
    // Detour Map (block map window)
    public static string BlockMapButton => T("Карта блокировок", "Block map");
    public static string ToolsTitle => T("ИНСТРУМЕНТЫ", "TOOLS");
    public static string ToolsDiagnostics => T("Диагностика и проверка сети", "Diagnostics and network check");
    public static string BlockMapTitle => T("Карта блокировок", "Block map");
    public static string BlockMapIntro => T(
        "Detour Map — общая карта блокировок в России: что заблокировано, у какого провайдера, в каком регионе и каким способом. "
        + "Замеры присылают сами пользователи.\n\n"
        + "Что отправляется: результаты проверки ~40 сайтов (DNS, TCP, TLS, загрузка, QUIC), час замера, тип подключения и версия Detour. "
        + "Раз в час, если VPN включён, — как он работал по типу протокола: например, «VLESS REALITY: 11 проверок прошли, 1 заморозилась». "
        + "Не отправляются: IP-адрес, имя компьютера, ваши сайты, серверы и подписки. Сервер по адресу соединения узнаёт только "
        + "провайдера и регион и сам адрес не хранит. Отчёт целиком виден ниже до и после отправки.",
        "Detour Map is a shared map of blocks in Russia: what is blocked, by which ISP, in which region and how. "
        + "Users send the measurements.\n\n"
        + "Sent: the results of checking ~40 sites (DNS, TCP, TLS, download, QUIC), the hour, the connection type and the Detour version. "
        + "Once an hour while the VPN is on: how it did per protocol kind, e.g. \"VLESS REALITY: 11 checks passed, 1 froze\". "
        + "Not sent: your IP address, computer name, your sites, servers or subscriptions. From the connection the server learns only "
        + "the ISP and region, and does not store the address. The whole report is shown below before and after sending.");
    public static string BlockMapEnable => T("Помогать карте: замер раз в 6 часов", "Help the map: measure every 6 hours");
    public static string BlockMapEnableHint => T(
        "В фоне, когда zapret выключен (с ним заблокированные сайты выглядят открытыми). Замер идёт мимо VPN, 1–2 минуты.",
        "In the background while zapret is off (with it blocked sites look open). Goes past the VPN, 1–2 minutes.");
    public static string BlockMapNetLabel => T("Подключение:", "Connection:");
    public static string BlockMapNetHome => T("домашний интернет", "home internet");
    public static string BlockMapNetMobile => T("мобильный / раздача с телефона", "mobile / phone hotspot");
    public static string BlockMapRunSend => T("Замерить и отправить", "Measure and send");
    public static string BlockMapRunOnly => T("Только замерить", "Measure only");
    public static string BlockMapOpenSite => T("Открыть карту", "Open the map");
    public static string BlockMapLastSent => T("Последняя отправка: {0}", "Last sent: {0}");
    public static string BlockMapNeverSent => T("Ещё не отправлялось.", "Nothing sent yet.");
    public static string BlockMapPauseZapretConfirm => T(
        "zapret сейчас работает и сделает заблокированные сайты «открытыми» для замера.\n\n"
        + "Остановить zapret на время замера (1–2 минуты) и запустить снова после? Сайты, которые идут через zapret, это время будут недоступны.",
        "zapret is running and would make blocked sites look open.\n\n"
        + "Stop zapret for the measurement (1–2 minutes) and start it again afterwards? Sites that go through zapret will be unavailable meanwhile.");
    public static string BlockMapBusy => T("Замер уже идёт.", "A measurement is already running.");
    public static string BlockMapZapretRunning => T("zapret запущен: замер отложен (с ним заблокированные сайты выглядят открытыми).", "zapret is running: measurement skipped (blocked sites would look open).");
    public static string BlockMapOtherBypass => T("Запущен другой обход DPI (GoodbyeDPI, ByeDPI…): замер был бы неверным. Остановите его и повторите.", "Another DPI bypass is running (GoodbyeDPI, ByeDPI…): the results would be wrong. Stop it and try again.");
    public static string BlockMapPausingZapret => T("Останавливаю zapret на время замера…", "Stopping zapret for the measurement…");
    public static string BlockMapResumingZapret => T("Запускаю zapret обратно…", "Starting zapret again…");
    public static string BlockMapProgress => T("Замер {0}/{1}: {2}", "Measuring {0}/{1}: {2}");
    public static string BlockMapBypassDuringRun => T("Во время замера запустился обход DPI: результат не отправлен.", "A DPI bypass started during the measurement: the result was not sent.");
    public static string BlockMapMeasured => T("Замер готов, ничего не отправлено.", "Measured, nothing sent.");
    public static string BlockMapSending => T("Отправляю на карту…", "Sending to the map…");
    public static string BlockMapSent => T("Отправлено на карту. Спасибо!", "Sent to the map. Thank you!");
    public static string BlockMapRefused => T("Сервер карты не принял отчёт (HTTP {0}): {1}", "The map server refused the report (HTTP {0}): {1}");
    public static string BlockMapSendFailed => T("Не удалось связаться с сервером карты: {0}", "Couldn't reach the map server: {0}");
    public static string BlockMapColTarget => T("Сайт", "Site");
    public static string BlockMapColVerdict => T("Вердикт", "Verdict");
    public static string BlockMapJsonHeader => T("--- Отчёт, который отправляется (JSON) ---", "--- The report that is sent (JSON) ---");

    // Network check (diagnostics window)
    public static string NetCheckRun => T("Проверить сеть", "Check network");
    public static string NetCheckRunning => T("Проверяю сеть провайдера, 1–2 минуты…", "Checking the ISP network, 1–2 minutes…");
    public static string NetCheckTitle => T("Проверка сети", "Network check");
    public static string NetCheckViaNic => T("Проверка идёт напрямую через сетевую карту, мимо VPN: видно провайдера.", "Checks go directly via the network card, past the VPN: this shows the ISP.");
    public static string NetCheckNoNic => T("Сетевая карта не найдена: проверка может пойти через VPN.", "Network card not found: checks may go through the VPN.");
    public static string NetCheckZapretOn => T("zapret запущен: сайты из его списков проверяются вместе с ним.", "zapret is running: sites from its lists are checked with it.");
    public static string NetCheckSites => T("--- 1. Сайты и хостинги (DNS провайдера; загрузка 64 КБ) ---", "--- 1. Sites and hosting (ISP DNS; 64 KB download) ---");
    public static string NetCheckSni => T("--- 2. Фильтр по имени сайта (SNI) на одном сервере ---", "--- 2. Site name (SNI) filter on one server ---");
    public static string NetCheckSniOwn => T("своё имя", "own name");
    public static string NetCheckIps => T("--- 3. Блокировки по IP ---", "--- 3. IP blocks ---");
    public static string NetCheckAdvice => T("--- Что это значит ---", "--- What it means ---");
    public static string NetCheckDnsOk => T("DNS ок", "DNS OK");
    public static string NetCheckDnsNone => T("DNS провайдера не отвечает", "ISP DNS doesn't answer");
    public static string NetCheckDnsStub => T("DNS провайдера подменяет ({0})", "ISP DNS substitutes ({0})");
    public static string NetCheckNoIp => T("адрес не найден", "address not found");
    public static string NetCheckOk => T("ок", "OK");
    public static string NetCheckNoAnswer => T("НЕТ ОТВЕТА", "NO ANSWER");
    public static string NetCheckIpDead => T("IP НЕ ОТВЕЧАЕТ ({0})", "IP DOESN'T ANSWER ({0})");
    public static string NetCheckTlsFail => T("TCP есть, TLS: {0}", "TCP OK, TLS: {0}");
    public static string NetCheckFreeze => T("ЗАВИС после {0} КБ ({1} мс): блокировка «16 КБ»", "FROZE after {0} KB ({1} ms): the \"16 KB\" block");
    public static string NetCheckCut => T("оборвалось на {0} КБ: {1}", "cut at {0} KB: {1}");
    public static string NetCheckNoReply => T("TLS есть, но сервер ничего не ответил", "TLS OK, but the server sent nothing");
    public static string NetCheckWorks => T("ок, {0} КБ за {1} мс [{2}]", "OK, {0} KB in {1} ms [{2}]");
    public static string NetCheckTimeout => T("таймаут", "timeout");
    public static string NetCheckStalled => T("данные перестали приходить", "data stopped coming");
    public static string NetCheckTlsSilence => T("ТИШИНА (похоже на DPI)", "SILENCE (looks like DPI)");
    public static string NetCheckTlsReset => T("СБРОС (похоже на DPI)", "RESET (looks like DPI)");
    public static string NetCheckTlsAlert => T("сервер отказал (это не DPI)", "the server refused (not DPI)");
    public static string NetCheckAdviceDns => T("Провайдер подменяет DNS-ответы. Detour уже обходит это через DoH, в браузере включите «Безопасный DNS».",
        "The ISP substitutes DNS answers. Detour already avoids it with DoH; turn on \"Secure DNS\" in the browser.");
    public static string NetCheckAdviceFreeze => T("Соединения с хостингами ({0}) замирают после ~16 КБ. Если VPN-сервер там же, включите «Дробление VPN-трафика» → «Подобрать для сервера».",
        "Connections to hosting ({0}) freeze after ~16 KB. If your VPN server is there, use \"VPN traffic fragmentation\" → \"Pick for this server\".");
    public static string NetCheckPacketsProgress => T("{0} (пакеты)", "{0} (packets)");
    public static string NetCheckPacketsFreeze => T(
        "  мелкие пакеты: ЗАВИС после ~{0} пакетов ({1} КБ) — заморозка по числу пакетов",
        "  small packets: FROZE after ~{0} packets ({1} KB) — packet-count freeze");
    public static string NetCheckPacketsPassed => T(
        "  мелкие пакеты: прошло ~{0} пакетов ({1} КБ) — заморозка по объёму (16 КБ)",
        "  small packets: ~{0} packets passed ({1} KB) — 16 KB volume freeze");
    public static string NetCheckPacketsBytes => T(
        "  мелкие пакеты: завис после ~{0} пакетов ({1} КБ входящих) — похоже на 16 КБ",
        "  small packets: froze after ~{0} packets ({1} KB received) — looks like 16 KB");
    public static string NetCheckPacketsClosed => T(
        "  мелкие пакеты: сервер закрыл соединение после ~{0} пакетов (не удалось отличить)",
        "  small packets: server closed keep-alive after ~{0} packets (inconclusive)");
    public static string NetCheckPacketsFail => T(
        "  мелкие пакеты: не удалось проверить ({0})",
        "  small packets: check failed ({0})");
    public static string NetCheckAdvicePacketFreeze => T(
        "Соединения с хостингами ({0}) замирают по числу пакетов (~{1} пакетов), а не по 16 КБ. Дробление и разрез на записи тратят лимит пакетов и здесь мешают: включите xmux / меньше соединений (≤2), попробуйте UDP-протокол (AmneziaWG, Hysteria2) или сервер у другого хостинга.",
        "Connections to hosting ({0}) freeze by packet count (~{1} packets), not at 16 KB. Fragmentation and record splitting burn the packet budget here and make it worse: use xmux / fewer connections (≤2), try a UDP protocol (AmneziaWG, Hysteria2), or a server at another hosting.");
    public static string NetCheckAdviceSni => T("Провайдер режет сайты по имени (DPI): {0}. Для них поможет zapret (правило +zapret или +zapret+vpn).",
        "The ISP blocks sites by name (DPI): {0}. zapret helps with them (+zapret or +zapret+vpn rule).");
    public static string NetCheckAdviceIp => T("Заблокированы по IP: {0}. zapret тут не поможет, нужен VPN или WARP.",
        "Blocked by IP: {0}. zapret won't help, use VPN or WARP.");
    public static string NetCheckAdviceHostingDead => T(
        "Хостинги {0} не отвечают ещё до данных (тишина или нет ответа). Похоже, провайдер режет их сети целиком: VPN-сервер там, скорее всего, не заработает. Проверьте свой сервер: «Дробление VPN-трафика» → «Подобрать для сервера»; не помогло — берите сервер у другого хостинга (у провайдера VPN — другой город или страну).",
        "Hosting networks {0} don't answer before any data (silence or no answer). The ISP seems to cut their networks entirely: a VPN server there most likely won't work. Check yours: \"VPN traffic splitting\" → \"Pick for this server\"; if that fails, take a server at another hosting (another city or country at your VPN provider).");
    public static string NetCheckAdviceIpNoWarp => T("Заблокированы по IP: {0}. zapret тут не поможет, а все точки входа WARP закрыты — нужен VPN.",
        "Blocked by IP: {0}. zapret won't help, and every WARP entry is closed: you need the VPN.");
    public static string NetCheckWarpAlt => T("  WARP: основная точка закрыта, но открыта {0} (по TCP)", "  WARP: the default entry is closed, but {0} is open (TCP)");
    public static string NetCheckWarpNone => T("  WARP: закрыты все известные точки входа (по TCP)", "  WARP: every known entry is closed (TCP)");
    public static string NetCheckMasqueOpen => T("  WARP MASQUE: {0}:443 открыт (TCP)", "  WARP MASQUE: {0}:443 is open (TCP)");
    public static string NetCheckMasqueClosed => T("  WARP MASQUE: {0}:443 закрыт (TCP)", "  WARP MASQUE: {0}:443 is closed (TCP)");
    public static string NetCheckAdviceMasque => T(
        "WireGuard-WARP закрыт, но точка MASQUE отвечает: на странице WARP выберите протокол «MASQUE (HTTP/2, TCP 443)».",
        "WireGuard WARP is closed, but the MASQUE entry answers: on the WARP page pick the protocol \"MASQUE (HTTP/2, TCP 443)\".");
    public static string NetCheckAdviceWarp =>T(
        "Для WARP выберите точку входа {0} на странице WARP: основная у вашего провайдера закрыта.",
        "For WARP pick the entry {0} on the WARP page: your ISP closes the default one.");
    public static string NetCheckAdviceNone => T("Явных блокировок не найдено.", "No obvious blocks found.");

    // VPN strategies (zapret page): fragmentation of the VPN connection itself + server diagnosis
    public static string VpnStrategyTitle => T("Дробление VPN-трафика", "VPN traffic fragmentation");
    public static string VpnStrategyHint => T(
        "Как zapret, только для самого VPN: начало соединения с сервером уходит мелкими кусками, и DPI провайдера не узнаёт протокол. " +
        "«Подобрать» по очереди пробует стратегии на текущем сервере и объясняет, почему он не работает.",
        "Like zapret, but for the VPN itself: the start of the connection to the server goes out in small pieces, so the ISP's DPI can't recognise the protocol. " +
        "\"Pick\" tries the strategies one by one on the current server and explains why it doesn't work.");
    public static string VpnStrategyOff => T("без дробления", "off");
    public static string VpnStrategyPick => T("Подобрать для сервера", "Pick for this server");
    public static string VpnStrategyApplied => T("Стратегия «{0}» включена.", "Strategy \"{0}\" is on.");
    public static string VpnStrategyResultLine => T("{0}: {1}", "{0}: {1}");
    public static string VpnStrategyOk => T("работает, {0} мс", "works, {0} ms");
    public static string VpnStrategyFreeze => T("рукопожатие есть, большие данные зависают", "handshake OK, big transfers freeze");
    public static string VpnStrategyFreezeAt => T("рукопожатие есть, загрузка встала на {0} КБ", "handshake OK, the download froze at {0} KB");
    public static string VpnStrategyFail => T("не работает", "doesn't work");
    public static string VpnDiagReach => T("Проверяю, отвечает ли адрес сервера…", "Checking whether the server address answers…");
    public static string VpnDiagTrying => T("Пробую стратегию: {0}…", "Trying strategy: {0}…");
    public static string VpnDiagNotTestable => T("Не выбран сервер, или это готовый конфиг sing-box / Clash: такой проверить нельзя.",
        "No server selected, or it's a full sing-box / Clash config, which can't be tested.");
    public static string VpnDiagWorks => T("Сервер работает и без дробления. Если бывают обрывы, можно оставить «general» для подстраховки.",
        "The server works without fragmentation. If it drops sometimes, keep \"general\" as a safeguard.");
    public static string VpnDiagNeedsStrategy => T("DPI узнаёт рукопожатие и рвёт соединение. С дроблением «{0}» сервер работает: включена.",
        "DPI recognises the handshake and drops the connection. With \"{0}\" fragmentation the server works: turned on.");
    public static string VpnDiagFreezeFixed => T("Соединение замирает после первых ~16 КБ (DPI-блокировка «16 КБ»). С дроблением «{0}» проходит: включена.",
        "The connection freezes after the first ~16 KB (the \"16 KB\" DPI block). With \"{0}\" fragmentation it gets through: turned on.");
    public static string VpnDiagFreeze => T("Соединение замирает после первых ~16 КБ, и дробление не помогает. Попросите у провайдера VPN другой транспорт (XHTTP, gRPC) или сервер.",
        "The connection freezes after the first ~16 KB and fragmentation doesn't help. Ask your VPN provider for another transport (XHTTP, gRPC) or server.");
    public static string VpnDiagUnreachable => T("Адрес сервера не отвечает даже на простое подключение: IP заблокирован или сервер выключен. Дробление тут не поможет, нужен другой сервер.",
        "The server address doesn't answer even a plain connection: the IP is blocked or the server is down. Fragmentation won't help, use another server.");
    public static string VpnDiagIpBlocked => T("Сервер отвечает на ping, но TCP-подключения до него не проходят: похоже, провайдер заблокировал IP этого сервера (соседние адреса обычно живы). Дробление не поможет: нужен другой адрес — попросите у провайдера VPN новый IP или возьмите другой сервер.",
        "The server answers ping, but TCP connections to it don't get through: your ISP seems to have blocked this server's IP (neighbouring addresses usually work). Fragmentation won't help: you need another address — ask your VPN provider for a new IP or use another server.");
    public static string VpnDiagFrozenNetwork => T("Сервер в сети {0} (AS{1}). По замерам ноября 2026 российские провайдеры замораживают TCP ко всей этой сети через несколько пакетов (на мобильном — ещё до конца рукопожатия), порт и протокол не важны. Обычно помогают UDP-протоколы (Hysteria2, TUIC, AmneziaWG) или сервер в другой сети; дробление здесь только тратит пакеты.",
        "The server is in the {0} network (AS{1}). Measured in November 2026, Russian ISPs freeze TCP to this whole network after a few packets (on mobile, before the handshake even ends), whatever the port or protocol. UDP protocols (Hysteria2, TUIC, AmneziaWG) or a server in another network usually help; fragmentation only spends packets here.");
    public static string VpnDiagNetwork => T("Проверяю сеть сервера (ping, хостинг)…", "Checking the server's network (ping, hosting)…");
    public static string VpnDiagBlocked => T("Сервер отвечает, но через него ничего не проходит ни с одной стратегией. Возможно, истекла подписка или сервер заблокирован по протоколу.",
        "The server answers, but nothing gets through with any strategy. The subscription may have expired, or the protocol is blocked.");

    // Standalone Xray Finalmask & zapret conflict guard
    public static string FinalmaskTitle => T("Фрагментация Xray (Finalmask)", "Xray Fragmentation (Finalmask)");
    public static string FinalmaskHint => T(
        "Встроенное дробление пакетов Xray (работает без прав администратора и подходит для TLS/REALITY и WireGuard). " +
        "В режиме «Авто» Detour сам исправляет частые ошибки подписок (tlshello на REALITY → 1-3, interval → delay).",
        "Built-in Xray packet masking (no admin rights needed; supports TLS/REALITY fragmentation and WireGuard UDP noise). " +
        "In Auto mode Detour automatically fixes common provider mistakes (tlshello on REALITY -> 1-3, interval -> delay).");
    public static string FinalmaskModeLabel => T("Режим Finalmask", "Finalmask mode");
    public static string FinalmaskPresetLabel => T("Пресет Finalmask", "Finalmask preset");
    public static string FinalmaskModeAuto => T("Авто (сохранять маску сервера + автоисправление)", "Auto (keep server mask + auto-fix)");
    public static string FinalmaskModeOverride => T("Перезаписать маску сервера пресетом Detour", "Override server mask with Detour preset");
    public static string FinalmaskModeStrip => T("Отключить (снять finalmask с сервера)", "Disable (strip finalmask from server)");
    public static string FinalmaskPresetOff => T("выкл", "off");
    public static string FinalmaskPresetTlsMild => T("TLS / REALITY 1-3 · 50–100 байт (мягкий)", "TLS / REALITY 1-3 · 50–100 B (mild)");
    public static string FinalmaskPresetTlsFine => T("TLS / REALITY 1-3 · 10–20 байт (как Happ/Proxen)", "TLS / REALITY 1-3 · 10–20 B (Happ/Proxen style)");
    public static string FinalmaskPresetTlsTiny => T("TLS / REALITY 1-3 · 3–8 байт (жёсткий ТСПУ)", "TLS / REALITY 1-3 · 3–8 B (aggressive DPI)");
    public static string FinalmaskPresetWgNoise => T("WireGuard UDP-шум (для Proton VPN / WG)", "WireGuard UDP noise (Proton VPN / WG)");
    public static string FinalmaskAutoDisableZapret => T("Автоотключать zapret для VPN при наличии finalmask", "Auto-skip zapret VPN desync on finalmask servers");
    public static string FinalmaskAutoDisableZapretHint => T(
        "Если сервер уже дробит рукопожатие через finalmask, обход VPN в zapret отключается для него автоматически (сайты YouTube/Discord в zapret продолжат работать).",
        "When the server already fragments handshakes via finalmask, zapret's VPN desync is skipped for it automatically (zapret for direct sites keeps running).");
    public static string FinalmaskZapretAutoSkippedNotice => T(
        "Сервер «{0}» уже использует finalmask: обход VPN в zapret отключён автоматически, чтобы избежать двойной фрагментации.",
        "Server \"{0}\" already uses finalmask: zapret VPN desync was auto-skipped to avoid double fragmentation.");
    public static string FinalmaskZapretActiveConflictWarning => T(
        "Внимание: сервер «{0}» уже использует finalmask, но автоотключение zapret выключено — двойная фрагментация может ломать рукопожатие.",
        "Warning: server \"{0}\" already uses finalmask while zapret auto-skip is off — double fragmentation may break handshakes.");
    public static string FinalmaskProviderDetectedInfo => T(
        "На текущем сервере «{0}» обнаружен finalmask из подписки — ошибки REALITY/interval исправляются автоматически.",
        "Active server \"{0}\" carries a provider finalmask — REALITY/interval mistakes are auto-fixed.");
    public static string SubUserAgentPresetsHint => T("Быстрый выбор:", "Presets:");
    public static string SubUserAgentDefault => T("По умолчанию", "Default");

    // Block check and list updates (rules page)
    public static string CheckTitle => T("Проверка блокировок", "Block check");
    public static string CheckHint => T(
        "Проверяет популярные сервисы напрямую, мимо VPN: работает ли без VPN, с zapret или только через VPN, и предлагает правила. Около минуты.",
        "Checks popular services directly, bypassing the VPN: whether they work without VPN, with zapret or only via VPN, and suggests rules. About a minute.");
    public static string CheckRun => T("Проверить", "Check");
    public static string CheckRunning => T("Проверяю… {0}%", "Checking… {0}%");
    public static string CheckApply => T("Перенести в правила", "Put into rules");
    public static string CheckApplied => T("Предложения перенесены в редактор. Проверьте и нажмите «Сохранить».",
        "Suggestions are in the editor. Review them and press Save.");
    public static string CheckNoChanges => T("Ваши правила уже подходят, менять нечего.", "Your rules already fit, nothing to change.");
    public static string CheckDirect => T("напрямую", "direct");
    public static string CheckZapret => T("zapret", "zapret");
    public static string CheckYes => T("работает", "works");
    public static string CheckNo => T("заблокирован", "blocked");
    public static string CheckSuggest => T("Совет: {0}", "Suggested: {0}");
    public static string CheckCurrent => T("сейчас: {0}", "now: {0}");
    public static string CheckNoRule => T("правила нет", "no rule");
    public static string CheckWorksDirect => T("Работает без VPN.", "Works without VPN.");
    public static string CheckWorksZapret => T("Напрямую заблокирован, с zapret работает.", "Blocked directly, works with zapret.");
    public static string CheckBlocked => T("Заблокирован и напрямую, и с zapret: нужен VPN.", "Blocked both directly and with zapret: needs VPN.");
    public static string CheckBlockedNoZapret => T("Напрямую заблокирован. zapret не запущен: включите его и проверьте ещё раз, иначе только VPN.",
        "Blocked directly. zapret isn't running: turn it on and check again, otherwise VPN only.");
    public static string CheckRefusesRussia => T("Сервис сам не пускает пользователей из России: только VPN.", "The service refuses Russian users itself: VPN only.");
    public static string CheckNotChecked => T("Не проверялся.", "Not checked.");
    public static string ListsTitle => T("Списки доменов", "Domain lists");
    public static string ListsInfo => T("Обновлены {0}, доменов из списков: {1}. Источник: itdoginfo/allow-domains, обновляются раз в неделю.",
        "Updated {0}, domains from lists: {1}. Source: itdoginfo/allow-domains, updated weekly.");
    public static string ListsNever => T("Списки ещё не скачивались: используются встроенные. Источник: itdoginfo/allow-domains.",
        "Lists haven't been downloaded yet: built-in ones are used. Source: itdoginfo/allow-domains.");
    public static string ListsUpdate => T("Обновить сейчас", "Update now");
    public static string ListsUpdated => T("Списки обновлены и применены.", "Lists updated and applied.");
    public static string ListsFailed => T("Списки не обновились: {0}", "Lists not updated: {0}");

    public static string RulesFallbackActive => T("сейчас через VPN: zapret не сработал", "now via VPN: zapret didn't work");

    public static string RulesProfile => T("Профиль", "Profile");
    public static string RulesProfileHint => T("Сохраните текущие правила под именем, чтобы быстро к ним вернуться.",
        "Save the current rules under a name to switch back quickly.");
    public static string RulesProfileNamePlaceholder => T("Название профиля", "Profile name");
    public static string RulesProfileSave => T("Сохранить профиль", "Save profile");
    public static string RulesProfileLoad => T("Загрузить", "Load");
    public static string RulesProfileDelete => T("Удалить", "Delete");
    public static string RulesProfileLoaded => T("Профиль «{0}» загружен и применён.", "Profile \"{0}\" loaded and applied.");
    public static string RulesProfileSaved => T("Профиль «{0}» сохранён.", "Profile \"{0}\" saved.");
    public static string RulesOverride => T("Режим для всех правил", "Mode for all rules");
    public static string RulesOverrideHint => T(
        "Применится при сохранении. Запреты останутся в силе.",
        "Takes effect when saved. Blocks stay in place.");
    public static string RulesOverrideNone => T("Как в правилах", "As in rules");
    public static string RulesOverrideVpn => T("Всё через VPN", "All via VPN");
    public static string RulesOverrideZapret => T("Всё через zapret", "All via zapret");
    public static string RulesOverrideDirect => T("Всё напрямую", "All direct");

    public static string ModeVpn => "VPN";
    public static string ModeZapret => "zapret";
    public static string ModeZapretThenVpn => T("zapret → VPN", "zapret → VPN");
    public static string ModeDirect => T("Напрямую", "Direct");
    public static string ModeBlock => T("Блок", "Block");

    public static string ModeName(EConnectionMode mode) => mode switch
    {
        EConnectionMode.Vpn => ModeVpn,
        EConnectionMode.Zapret => ModeZapret,
        EConnectionMode.ZapretThenVpn => ModeZapretThenVpn,
        EConnectionMode.Direct => ModeDirect,
        EConnectionMode.Block => ModeBlock,
        EConnectionMode.Warp => "WARP",
        _ => mode.ToString(),
    };

    // zapret page
    public static string ZapretTitle => "zapret";
    public static string ZapretSubtitle => T(
        "Обход DPI без сервера: трафик идёт напрямую, а zapret мешает провайдеру его распознать. Сборка Flowseal zapret-discord-youtube.",
        "DPI bypass without a server: traffic goes directly and zapret keeps the ISP from recognising it. Flowseal zapret-discord-youtube build.");
    public static string ZapretNotInstalled => T("Не установлен", "Not installed");
    public static string ZapretInstalled => T("Установлена версия {0}", "Version {0} installed");
    public static string ZapretRunning => T("Работает", "Running");
    public static string ZapretStopped => T("Остановлен", "Stopped");
    public static string ZapretInstall => T("Скачать и установить", "Download and install");
    public static string ZapretUpdate => T("Проверить обновление", "Check for update");
    public static string ZapretEnabled => T("Включать вместе с клиентом", "Run together with the client");
    public static string ZapretStart => T("Запустить", "Start");
    public static string ZapretStop => T("Остановить", "Stop");
    public static string ZapretStrategy => T("Стратегия", "Strategy");
    public static string ZapretStrategyHint => T(
        "Способ обмана DPI. Разные провайдеры требуют разные стратегии. «Подобрать» перепробует их и оставит лучшую.",
        "How DPI is tricked. Different ISPs need different strategies. Auto-select tries them and keeps the best.");
    public static string ZapretAutoSelect => T("Подобрать автоматически", "Auto-select");
    public static string ZapretGameFilter => T("Игровой фильтр", "Game filter");
    public static string ZapretGameFilterHint => T(
        "Обрабатывать и порты игр (1024–65535). Включайте, только если игры без этого не работают.",
        "Also process game ports (1024–65535). Turn on only if games don't work without it.");
    public static string ZapretGameOff => T("Выключен", "Off");
    public static string ZapretGameAll => "TCP + UDP";
    public static string ZapretYoutubeWs => T("YouTube WS (zapret2)", "YouTube WS (zapret2)");
    public static string ZapretYoutubeWsHint => T(
        "Отдельный wssize-профиль zapret2 для googlevideo.com — помогает починить загрузку видео YouTube (может снижать пиковую скорость).",
        "Dedicated zapret2 wssize profile for googlevideo.com — helps fix YouTube video loading (may reduce peak throughput).");
    public static string ZapretYoutubeWsDisorder => T("ws-disorder (рекомендуется)", "ws-disorder (recommended)");
    public static string ZapretYoutubeWsDisorder2 => "ws-disorder2";
    public static string ZapretYoutubeWsFake => "ws-fake";
    public static string ZapretNeedsAdmin => T(
        "Для zapret нужны права администратора (драйвер WinDivert). Перезапустите клиент от имени администратора.",
        "zapret needs administrator rights (WinDivert driver). Restart the client as administrator.");
    public static string ZapretRegistryAsking => T("Спрашиваю Detour Map, что работает у вашего провайдера…", "Asking Detour Map what works on your ISP…");
    public static string ZapretRegistryNote => T("Detour Map, сеть {2}. Успешных результатов {0} из {1}", "Detour Map, {2}. Successful results: {0} of {1}");
    public static string ZapretExperimentalNote => T(
        "экспериментальная: поддельный пакет с адресом из белого списка (vk.com, yandex.ru, onetrust.com). Если вы участвуете в Detour Map, результат поможет понять, у каких провайдеров она работает",
        "experimental: a fake packet with a whitelisted name (vk.com, yandex.ru, onetrust.com). With Detour Map on, the result shows which ISPs it works for");
    public static string ZapretWithRegistry => T("{0} + стратегия из реестра", "{0} + registry strategy");
    public static string ZapretRegistryHints => T("Подсказки Detour Map", "Detour Map hints");
    public static string ZapretRegistryHintsHint => T(
        "При подборе стратегии сначала пробовать те, что сработали у других людей с тем же провайдером. Каждая проверяется у вас перед включением. Запрос показывает серверу карты только ваш провайдер; результаты отправляются, только если включена помощь карте блокировок.",
        "When picking a strategy, first try the ones that worked for other people on the same ISP. Each is checked here before it is used. The request only shows the map server your ISP; results are sent only with the block map opt-in on.");
    public static string ZapretAutoResult =>T("Лучшая стратегия: {0} ({1} из {2} сайтов открылись).", "Best strategy: {0} ({1} of {2} sites opened).");
    public static string ZapretAutoNothing => T("Ни одна стратегия не помогла. Возможно, сайты заблокированы по IP — тогда нужен VPN.",
        "No strategy helped. The sites may be blocked by IP, then only VPN helps.");
    public static string ZapretSelectBusy => T("Стратегия уже подбирается (возможно, в фоне). Подождите пару минут.",
        "A strategy is already being picked (maybe in the background). Wait a couple of minutes.");

    // Self-healing zapret (ZapretHealer)
    public static string HealTitle => T("Чинить zapret самостоятельно", "Fix zapret on its own");
    public static string HealHint => T("Если сайты из правил «zapret→VPN» больше 10 минут идут через VPN, Detour в фоне подберёт новую стратегию, а если не поможет — поставит свежий Flowseal. Не чаще раза в 6 часов.",
        "If \"zapret→VPN\" sites have been on the VPN for over 10 minutes, Detour picks a new strategy in the background and, if that doesn't help, installs a fresh Flowseal. At most once per 6 hours.");
    public static string HealPicked => T("zapret перестал справляться — подобрана стратегия «{0}» ({1}/{2} сайтов). Сайты вернутся с VPN на zapret через минуту.",
        "zapret stopped working: picked strategy \"{0}\" ({1}/{2} sites). Sites go back from VPN to zapret in a minute.");
    public static string HealKept => T("zapret: текущая стратегия «{0}» снова лучшая ({1}/{2} сайтов).",
        "zapret: the current strategy \"{0}\" is still the best ({1}/{2} sites).");
    public static string HealNothing => T("zapret перестал справляться, и ни одна стратегия не помогла: сайты остаются на VPN.",
        "zapret stopped working and no strategy helped: the sites stay on the VPN.");
    public static string HealUpdated => T("zapret обновлён до {0}.", "zapret updated to {0}.");

    // "A site doesn't open" (SiteCheckManager)
    public static string SiteTitle => T("Не открывается сайт?", "A site doesn't open?");
    public static string SiteHint => T("Вставьте адрес: Detour проверит его напрямую, через zapret и через VPN и предложит правило.",
        "Paste the address: Detour checks it directly, through zapret and through the VPN and suggests a rule.");
    public static string SiteRun => T("Проверить", "Check");
    public static string SiteBadInput => T("Это не похоже на адрес сайта. Пример: rutracker.org", "That doesn't look like a site address. Example: rutracker.org");
    public static string SiteChecking => T("Проверяю напрямую…", "Checking directly…");
    public static string SiteCheckingZapret => T("Проверяю через zapret (он перезапустится)…", "Checking through zapret (it restarts)…");
    public static string SiteCheckingVpn => T("Проверяю через VPN…", "Checking through the VPN…");
    public static string SiteVpnOnly => T("Открывается только через VPN.", "Opens only through the VPN.");
    public static string SiteDown => T("Не открывается даже через VPN: сайт лежит или не пускает этот VPN-сервер. Правило не поможет.",
        "Doesn't open even through the VPN: the site is down or refuses this VPN server. A rule won't help.");
    public static string SiteApply => T("Добавить правило: {0}", "Add rule: {0}");

    // Traffic past the VPN (TrafficSplitManager)
    public static string SavingsToday => T("мимо VPN сегодня: {0} из {1} ({2} %)", "past VPN today: {0} of {1} ({2}%)");
    public static string SavingsDetail => T("Сегодня: zapret {0} · напрямую {1} · через VPN {2}\nС {3}: мимо VPN {4} ({5} %) — этот трафик не тратит VPN-подписку",
        "Today: zapret {0} · direct {1} · via VPN {2}\nSince {3}: past VPN {4} ({5}%), traffic that doesn't use the VPN subscription");
    public static string ZapretSource => T("Источник", "Source");

    // Connection panel readouts and sidebar sections (mono, uppercase)
    public static string PanelStatus => T("СТАТУС", "STATUS");
    public static string PanelServer => T("СЕРВЕР", "SERVER");
    public static string PanelMode => T("РЕЖИМ", "MODE");
    public static string PanelUptime => T("В СЕТИ", "UPTIME");
    public static string PanelDown => T("↓ ПРИЁМ", "↓ DOWN");
    public static string PanelUp => T("↑ ОТДАЧА", "↑ UP");
    public static string PanelDirect => T("НАПРЯМУЮ", "DIRECT");
    public static string PanelTraffic => T("ТРАФИК, 90 С", "TRAFFIC, 90 S");
    public static string PanelOnline => T("ПОДКЛЮЧЕНО", "ONLINE");
    public static string PanelOffline => T("ОТКЛЮЧЕНО", "OFFLINE");
    public static string PanelConnecting => T("ПОДКЛЮЧЕНИЕ", "CONNECTING");
    public static string PanelChecking => T("ПРОВЕРКА", "CHECKING");
    public static string PanelResponse => T("ЕСТЬ ОТВЕТ", "RESPONSE RECEIVED");
    public static string PanelPartial => T("ЧАСТИЧНО", "PARTIAL");
    public static string PanelUnavailable => T("НЕТ ДАННЫХ", "NO DATA");
    public static string PanelRecovering => T("ВОССТАНОВЛЕНИЕ", "RECOVERING");
    public static string PanelBlocked => T("БЛОКИРОВКА", "BLOCKED");
    public static string StepKillSwitch => T("Kill Switch удерживает блокировку трафика", "Kill Switch is blocking traffic");
    public static string StepProfile => T("Подготовка профиля", "Preparing profile");
    public static string StepDns => T("Проверка DNS для ядра", "Checking core DNS");
    public static string StepDnsReady => T("DNS ядра отвечает", "Core DNS replied");
    public static string StepDnsMissing => T("DNS ядра не ответил", "No core DNS reply");
    public static string StepProfileDns => T("DNS из профиля", "Profile DNS");
    public static string StepPort => T("Запуск локального прокси", "Starting local proxy");
    public static string StepPortReady => T("Порт отвечает", "Port responded");
    public static string StepProcess => T("Ядро запущено", "Core started");
    public static string StepTun => T("Запуск TUN", "Starting TUN");
    public static string StepLooking => T("Проверка узлов", "Checking nodes");
    public static string StepLookingBlocked => T("Ищем рабочий узел. Прямой резерв заблокирован", "Checking nodes. Direct fallback is blocked");
    public static string StepEmpty => T("В группе нет узлов. Прямой резерв заблокирован", "No nodes in this group. Direct fallback is blocked");
    public static string StepBlocked => T("Прямой резерв заблокирован", "Direct fallback is blocked");
    public static string StepCoverage => T("Узел выбран · Данные получены в {0} из {1} проверок", "Route selected · Payload received in {0} of {1} checks");
    public static string StepMissing => T("Без данных — {0}", "No data from {0}");
    public static string RetryServices => T("Проверить ещё раз", "Check again");
    public static string RetryServicesHint => T("Повторить проверку проблемных групп без перезапуска VPN", "Recheck affected groups without restarting the VPN");
    public static string StepData => T("Данные получены", "Payload received");
    public static string StepCheck => T("Проверка передачи данных", "Checking data transfer");
    public static string StepReply => T("Сервер ответил. Передача данных не подтверждена", "Server replied. Data transfer is unconfirmed");
    public static string StepNoData => T("Проверка не получила данные", "No data received during the check");
    public static string StepStalled => T("Сервер ответил, но загрузка прервалась", "Server replied but the transfer stalled");
    public static string StepRouteNoData => T("Узел выбран, но данные не получены", "Route selected, no data received");
    public static string StepMonitorLost => T("Проверка узлов остановилась. Переподключитесь", "Node checks stopped. Please reconnect");
    public static string ChecksTitle => T("Проверки групп", "Group checks");
    public static string NetworkTitle => T("Сеть и приложения", "Network and apps");
    public static string SessionsTitle => T("Сеансы приложений", "App sessions");
    public static string SessionsTun => T("Для наблюдения за приложениями нужен TUN. Можно включить общую паузу ниже.",
        "App monitoring requires TUN. You can pause all switching below.");
    public static string SessionsWaiting => T("Ждём активные соединения TUN. Список обновляется примерно раз в 5 секунд.",
        "Waiting for TUN connections. The list refreshes about every 5 seconds.");
    public static string SessionsUnknown => T("Потоки с неизвестным приложением · {0}. Доступна общая пауза.",
        "Unidentified flows · {0}. You can pause all switching.");
    public static string SessionsPathOnly => T("Ядро передало только путь к программе. Используйте общую паузу.",
        "The core only supplied an executable path. Use the general pause.");
    public static string SessionsHint => T("Показано движение данных с прошлого замера. По счётчикам нельзя оценить потери пакетов или качество звонка.",
        "Traffic since the last sample. Counters alone cannot measure packet loss or call quality.");
    public static string Protect => T("Не прерывать", "Keep connected");
    public static string Protected => T("Под защитой", "Protected");
    public static string ReleaseApp => T("Снять защиту", "End protection");
    public static string ProtectHint => T("Detour удержит профиль и затронутые маршруты до выхода из программы или отключения VPN. Сеть и внешний IP могут измениться.",
        "Detour holds the profile and affected routes until the app exits or VPN disconnects. The network and public IP may still change.");
    public static string ProtectUnknown => T("Маршрут не подтверждён. Удерживаем все группы и правила.",
        "Route unconfirmed. All groups and rules are held.");
    public static string SessionRule => T("Правило", "Rule");
    public static string RuleUnavailable => T("нет данных о правиле", "rule unavailable");
    public static string RouteUnavailable => T("маршрут неизвестен", "route unknown");
    public static string SharedRoute => T("общий путь или группа не определена", "shared path or group unknown");
    public static string RouteImpact => T("Смена узла может затронуть", "A node change may affect");
    public static string ImpactUnclear => T("Часть приложений не определена", "Some apps are unidentified");
    public static string NoObservedApps => T("Связанных приложений пока не видно", "No affected apps observed yet");
    public static string ChecksVideo => T("Восстановить видео", "Restore video");
    public static string RouteProtected => T("Под защитой {0}. Доступна только проверка текущего узла.",
        "Protected sessions {0}. Only the current node can be checked.");
    public static string TimingPort => T("Локальный порт", "Local port");
    public static string TimingRoute => T("Контрольный ответ", "Probe reply");
    public static string TimingApp => T("Обмен приложения", "App exchange");
    public static string TimingPending => T("ожидание", "waiting");
    public static string NetworkWaiting => T("Ждём сеть и проверяем маршрут заново", "Waiting for the network and rechecking the route");
    public static string PossibleGroup => T("Возможная группа", "Possible group");
    public static string TimingMs => T("{0} мс", "{0} ms");
    public static string TimingHint => T("Время от запуска или смены сети. Обмен приложения фиксируется при опросе TUN.",
        "Time from startup or a network change. App exchange is detected when TUN is sampled.");

    internal static string TrafficDirection(AppSessions.Direction direction) => direction switch
    {
        AppSessions.Direction.Both => T("в обе стороны", "both ways"),
        AppSessions.Direction.Out => T("только отправка", "sending only"),
        AppSessions.Direction.In => T("только приём", "receiving only"),
        AppSessions.Direction.Idle => T("простой", "idle"),
        _ => T("первый замер", "first sample")
    };
    public static string ChecksMode => T("Режим проверок", "Check mode");
    public static string ChecksManual => T("ВРУЧНУЮ", "MANUAL");
    public static string ChecksPending => T("ПРОВЕРЕНО {0}/{1}", "CHECKED {0}/{1}");
    public static string ChecksIncomplete => T("Проверены не все узлы", "Some nodes are still untested");
    public static string ChecksWaiting => T("Запустите проверку, чтобы узнать состояние групп", "Run a check to see group status");
    public static string ChecksNotRun => T("Нет результатов", "Not checked yet");
    public static string ChecksLast => T("Последние данные", "Last payload");
    public static string ChecksLastResult => T("Последняя проверка", "Last check");
    public static string ChecksNodes => T("Проверено узлов {0}/{1}", "Nodes checked {0}/{1}");
    public static string ChecksUnknownNode => T("Узел не определён · в группе {0}", "Node unknown · {0} in group");
    public static string ChecksPassed => T("Успешных проверок {0} из {1}", "{0} of {1} checks passed");
    public static string ChecksRun => T("Проверить и восстановить", "Check and restore");
    public static string ChecksOnly => T("Только проверить", "Check only");
    public static string PauseSwitches => T("Пауза автосмены на 30 мин", "Pause switching for 30 min");
    public static string ResumeSwitches => T("Снять паузу (до {0})", "End pause (until {0})");
    public static string PauseSwitchHint => T(
        "Detour продолжит проверки без автоматической смены профиля, узла группы и сервера в правиле. Ядро и провайдер могут изменить внешний IP.",
        "Detour keeps checking without changing the profile, group node or server in a rule automatically. The core or provider can still change your public IP.");
    public static string ChecksHeld => T("Автосмена на паузе", "Automatic switching paused");
    public static string ChecksGame => T("Игровой режим удерживает сервер", "Game mode is holding the server");
    public static string ChecksDeferred => T("Проверки отложены по запросу сайта", "Checks deferred at the site's request");
    public static string ChecksAfter => T("повтор не раньше {0}", "retry after {0}");
    public static string ChecksNext => T("Следующая проверка в {0}", "Next check at {0}");
    public static string ChecksEarly => T("Зависли загрузки", "Downloads stalled");
    public static string ChecksKept => T("Маршрут сохранён", "Route kept");
    public static string ChecksRestored => T("Все проверки прошли", "All checks passed");
    public static string ChecksFirstData => T("ответ пробы через {0} с", "probe reply after {0} s");
    public static string ChecksRounds => T("проверок группы — {0}", "group checks — {0}");
    public static string ChecksGroups => T("Группы маршрутов", "Route groups");
    public static string ChecksNone => T("В этом профиле нет поддерживаемых групп Xray.", "This profile has no supported Xray groups.");
    public static string ChecksOffline => T("Подключитесь, чтобы увидеть группы маршрутов.", "Connect to see route groups.");
    public static string ChecksPaused => T("Проверки приостановлены до восстановления подключения.", "Checks are paused until the connection recovers.");
    public static string ChecksUsage => T("Прочитано за сеанс", "Read this session");
    public static string ChecksSkipped => T("Пропущено запросов к пятой цели резерва после четырёх отказов · {0}", "Final reserve requests skipped after four failures · {0}");
    public static string ChecksScope => T("Счётчик учитывает содержимое ответов, включая пробы запасных узлов. У ядра свои проверки.",
        "The counter includes response bodies from group checks and candidate probes. The core runs its own checks separately.");
    public static string ChecksHistory => T("События за сеанс", "Session events");
    public static string ChecksNoHistory => T("Пока нет событий", "No events yet");
    public static string ChecksPreview => T("Предпросмотр отчёта", "Preview report");
    public static string ChecksPrivacy => T("В отчёте только режим, время, события, результаты и объём данных. Его можно скопировать или сохранить на этом устройстве.",
        "The report only includes the mode, times, events, results and usage. Copy it or save it on this device.");
    public static string ChecksSaveError => T("Не удалось сохранить файл. Проверьте права на запись.", "Could not save the file. Check write permissions.");
    public static string ChecksModeError => T("Режим изменён только до перезапуска. Не удалось сохранить настройки.", "The mode changed for this session only. Could not save settings.");

    internal static string CheckMode(ServiceCheckMode mode) => mode switch
    {
        ServiceCheckMode.Economy => T("Экономный", "Economy"),
        ServiceCheckMode.Manual => T("Вручную", "Manual"),
        _ => T("Обычный", "Standard")
    };

    internal static string CheckModeHint(ServiceCheckMode mode) => mode switch
    {
        ServiceCheckMode.Economy => T("После трёх успехов интервал растёт с 2 до 4 минут. При сбое или зависании загрузок в TUN проверка пройдёт раньше.",
            "After three successful checks the interval grows from 2 to 4 minutes. Checks run sooner after a failure or if downloads stall in TUN mode."),
        ServiceCheckMode.Manual => T("Detour проверяет группы и подбирает узлы только по вашей команде.",
            "Detour checks groups and selects alternatives only when you ask."),
        _ => T("Detour проверяет группы каждые 2 минуты и при повторном зависании загрузок в TUN.",
            "Detour checks groups every 2 minutes and when multiple downloads stall in TUN mode.")
    };

    internal static string CheckName(CheckScope scope) => scope switch
    {
        CheckScope.Web => T("Сайты", "Web"),
        CheckScope.Video => T("Видео", "Video"),
        CheckScope.Combined => T("Сайты и видео", "Web and video"),
        _ => ""
    };

    internal static string CheckReason(CheckFailure failure) => failure switch
    {
        CheckFailure.RateLimit => T("сайт ограничил частоту запросов", "site rate limit"),
        CheckFailure.RetryLater => T("сайт просит повторить позже", "site asked to retry later"),
        CheckFailure.Challenge => T("сайт требует подтверждения", "site requires verification"),
        CheckFailure.Timeout => T("истекло время ожидания", "timed out"),
        CheckFailure.Dns => T("ошибка DNS", "DNS resolution failed"),
        CheckFailure.Http => T("ошибка статуса HTTP", "unexpected HTTP status"),
        CheckFailure.Content => T("неожиданный тип ответа", "unexpected content type"),
        CheckFailure.Incomplete => T("получена только часть ответа", "incomplete response"),
        CheckFailure.Transport => T("ошибка соединения", "connection failed"),
        _ => ""
    };

    internal static string CheckAction(CheckEvent action) => action switch
    {
        CheckEvent.Started => StepProcess,
        CheckEvent.Disconnected => T("Отключение", "Disconnected"),
        CheckEvent.Sleep => T("Выход из сна", "Woke from sleep"),
        CheckEvent.NetworkChanged => T("Смена сети", "Network changed"),
        CheckEvent.RouteLost => T("Пропал маршрут", "Route lost"),
        CheckEvent.NoInterface => T("Нет активного сетевого адаптера", "No active network interface"),
        CheckEvent.WaitingAddress => T("Ожидаем адрес сети", "Waiting for a network address"),
        CheckEvent.ProbeUnavailable => T("Контрольный сервис не ответил. Состояние сети пока неизвестно.", "The check service did not reply. Network status is unclear."),
        CheckEvent.RecheckPending => T("Проверим последнюю сеть после паузы между перезапусками", "Will recheck the latest network after the restart cooldown"),
        CheckEvent.RouteWorking => T("Приложение получает данные. Перезапуск не нужен.", "The app is receiving data. No restart needed."),
        CheckEvent.RecoveryHeld => T("Восстановление отложено до снятия защиты", "Waiting for session protection to end"),
        CheckEvent.RecoveryRequested => T("Сеть подтверждена, запрошено переподключение", "Network confirmed, reconnect requested"),
        CheckEvent.Restarting => StepRestart,
        CheckEvent.Restarted => StepRestarted,
        CheckEvent.RestartFailed => T("Не удалось перезапустить Xray", "Xray restart failed"),
        CheckEvent.Checked => T("Проверка", "Check"),
        CheckEvent.Held => ChecksHeld,
        CheckEvent.Protected => T("Включено «Не прерывать»", "Protection enabled"),
        CheckEvent.Released => T("Защита снята", "Protection off"),
        CheckEvent.AppExited => T("Приложение завершено, защита снята", "Application exited, protection off"),
        CheckEvent.AppReceived => T("Новые входящие данные приложения", "New incoming app data"),
        CheckEvent.PathReceived => T("Входящие данные по этому пути в прежнем соединении", "Data received on this path over an existing connection"),
        CheckEvent.NewFlowReceived => T("Входящие данные по этому пути в новом соединении", "Data received on this path over a new connection"),
        CheckEvent.AppCheckOnly => T("Запрошена проверка без смены узла", "Check requested without switching nodes"),
        CheckEvent.AppRecovery => T("Запрошено восстановление маршрута", "Route recovery requested"),
        CheckEvent.AppProbeRetry => T("Повтор прерванной проверки резерва", "Retrying an interrupted backup probe"),
        CheckEvent.AppRecheckFailed => T("Не удалось подтвердить отдельный маршрут. Узел оставлен", "Could not confirm an independent path. Node kept"),
        CheckEvent.CheckFailed => T("Сбой проверки", "Check failed"),
        CheckEvent.Switched => T("Выбран другой узел", "Switched node"),
        CheckEvent.Native => T("Выбор узла возвращён ядру", "Node selection returned to core"),
        CheckEvent.Reverted => T("Возврат к предыдущему маршруту", "Route rolled back"),
        CheckEvent.Empty => StepEmpty,
        CheckEvent.Manual => CheckMode(ServiceCheckMode.Manual),
        CheckEvent.Economy => CheckMode(ServiceCheckMode.Economy),
        _ => CheckMode(ServiceCheckMode.Standard)
    };
    public static string StepBusy => T("Локальный порт занят другим процессом", "Local port is in use by another process");
    public static string StepPortFailed => T("Локальный прокси не ответил", "Local proxy did not respond");
    public static string StepFailed => T("Не удалось запустить профиль. Проверьте журнал", "Profile startup failed. Check the log");
    public static string StepRestart => T("Перезапускаем Xray с текущим профилем", "Restarting Xray with the current profile");
    public static string StepRestarted => T("Xray перезапущен", "Xray restarted");
    public static string StepStopped => T("Ядро остановилось. Подключитесь заново", "Core stopped. Reconnect to try again");
    public static string ConnModeOff => T("ВЫКЛ", "OFF");
    public static string NavSectionNetwork => T("СЕТЬ", "NETWORK");
    public static string NavSectionMonitor => T("НАБЛЮДЕНИЕ", "MONITOR");
    public static string NavSectionSystem => T("СИСТЕМА", "SYSTEM");

    // Import servers from files
    public static string ImportFromFile => T("Из файла (.conf, .json)…", "From file (.conf, .json)…");
    public static string ImportFileFilter => T(
        "Конфигурации серверов (*.conf;*.json;*.txt)|*.conf;*.json;*.txt|Все файлы (*.*)|*.*",
        "Server configs (*.conf;*.json;*.txt)|*.conf;*.json;*.txt|All files (*.*)|*.*");
    public static string ImportAdded => T("Добавлено серверов: {0} ({1})", "Servers added: {0} ({1})");
    public static string ImportFailed => T("Не удалось разобрать {0}", "Could not read {0}");
    public static string ImportUnknown => T(
        "{0}: формат не распознан. Поддерживаются WireGuard .conf, полный JSON-конфиг Xray или sing-box и файл со ссылками.",
        "{0}: unknown format. Supported: WireGuard .conf, full Xray or sing-box JSON config, a file with links.");
    public static string ImportOpenVpn => T(
        "{0}: это OpenVPN, его ядра не поддерживают. У Proton VPN и многих других сервисов можно скачать WireGuard-конфиг (.conf) — он подойдёт.",
        "{0}: OpenVPN is not supported by the cores. Proton VPN and many others offer a WireGuard config (.conf) instead.");
    public static string ImportWireGuardNote => T(
        "Обычный WireGuard в России блокируется: пустите его через свой сервер (правый клик → «Подключаться через сервер…»).",
        "Plain WireGuard is blocked in Russia: send it through your own server (right click → \"Connect through a server…\").");
    public static string ImportAmneziaNote => T(
        "Это сервер AmneziaWG: при первом подключении Detour скачает для него отдельное ядро (sing-box-extended, ~36 МБ).",
        "This is an AmneziaWG server: on the first connect Detour downloads a separate core for it (sing-box-extended, ~36 MB).");
    public static string AmneziaDownloading => T("Скачиваю ядро для AmneziaWG (sing-box-extended)…", "Downloading the AmneziaWG core (sing-box-extended)…");
    public static string AmneziaDownloadFailed => T("Не удалось скачать ядро для AmneziaWG: {0}", "Could not download the AmneziaWG core: {0}");
    public static string AmneziaHashMismatch => T(
        "Скачанное ядро AmneziaWG не совпало с ожидаемой контрольной суммой: файл не запущен. Попробуйте позже или обновите Detour.",
        "The downloaded AmneziaWG core doesn't match the expected checksum: it was not started. Try later or update Detour.");
    public static string AmneziaUnsupported => T("AmneziaWG пока работает только в Windows x64.", "AmneziaWG works only on Windows x64 for now.");
    public static string UpdateAvailableNotice => T("Доступна новая версия Detour {0}: Справка → Обновить", "Detour {0} is available: Help → Update");
    public static string UpdateHeader => T("ВЕРСИЯ", "VERSION");
    public static string UpdateCheck => T("Проверить обновления", "Check for updates");
    public static string UpdateInstall => T("Обновить до {0}", "Update to {0}");
    public static string UpdateChecking => T("Проверяю…", "Checking…");
    public static string UpdateLatest => T("Установлена последняя версия", "You have the latest version");
    public static string UpdateUnreachable => T("GitHub недоступен или релизов нет. Попробуйте при включённом VPN.", "GitHub unreachable or no releases. Try with the VPN on.");
    public static string UpdateNotConfigured => T("Локальная сборка: самообновление отключено", "Local build: self-update is off");
    public static string UpdateConfirm => T("Скачать {0} и перезапустить Detour? Серверы, правила и настройки сохранятся.",
        "Download {0} and restart Detour? Servers, rules and settings are kept.");
    public static string UpdateFailed => T("Не удалось обновить: {0}", "Update failed: {0}");
    public static string UpdateNotSigned => T("релиз ещё не подписан. Попробуйте позже или скачайте архив со страницы релиза.",
        "the release isn't signed yet. Try later or download the archive from the release page.");
    public static string UpdateBadSignature => T("подпись архива не совпала, обновление не установлено. Возможно, файл подменили: скачайте релиз вручную и сверьте SHA256SUMS.txt.",
        "the archive's signature didn't match, nothing was installed. The file may have been replaced: download the release by hand and check SHA256SUMS.txt.");
    public static string IntegrityTitle => T("Антивирус удалил файлы Detour", "The antivirus removed Detour files");
    public static string IntegrityText => T(
        "Пропали файлы, которые были на месте:\n{0}\n\n" +
        "Почти всегда это антивирус (Защитник Windows): WinDivert — подписанный драйвер перехвата пакетов, на нём работает zapret, это ложное срабатывание.\n\n" +
        "Да — добавить папку bin в исключения Защитника (спросит права администратора) и скачать файлы заново.\n" +
        "Нет — только скачать заново (антивирус может удалить их снова).\n" +
        "Отмена — позже.",
        "Files that were in place are gone:\n{0}\n\n" +
        "Almost always this is the antivirus (Windows Defender): WinDivert is a signed packet driver zapret runs on, a false positive.\n\n" +
        "Yes: add the bin folder to Defender's exclusions (asks for admin rights) and download the files again.\n" +
        "No: only download them again (the antivirus may remove them again).\n" +
        "Cancel: later.");
    public static string IntegrityNoDefender => T(
        "Защитник Windows не найден (стоит другой антивирус): добавьте папку bin Detour в его исключения вручную.",
        "Windows Defender isn't there (another antivirus is): add Detour's bin folder to its exclusions by hand.");
    public static string IntegrityExclusionFailed => T("Не удалось добавить исключение в Защитник Windows.", "Couldn't add the exclusion to Windows Defender.");
    public static string IntegrityExclusionDeclined => T("Исключение не добавлено: запрос прав администратора отклонён.", "No exclusion added: the admin rights prompt was declined.");
    public static string IntegrityExclusionAdded => T("Папка bin добавлена в исключения Защитника Windows.", "The bin folder was added to Windows Defender's exclusions.");
    public static string IntegrityZapretRestored => T("zapret скачан заново.", "zapret was downloaded again.");
    public static string IntegrityCoresHint => T(
        "Ядро скачайте заново: Настройки → Проверить обновления → обновить ядро.",
        "Download the core again: Settings → Check updates → update the core.");
    public static string TrustedListUnavailable => T(
        "не удалось получить подписанный список проверенных версий Detour (GitHub недоступен?). Без проверки программа не ставится; попробуйте с включённым VPN.",
        "couldn't get Detour's signed list of checked versions (GitHub unreachable?). Nothing is installed unchecked; try with the VPN on.");
    public static string TrustedNotListed => T(
        "версию {0} Detour ещё не проверил. Она станет доступна, когда попадёт в список проверенных; пока работает текущая.",
        "Detour hasn't checked {0} yet. It becomes available once it's on the checked list; the current one keeps working.");
    public static string TrustedMismatch => T(
        "файл не совпал с проверенной версией (подменён или повреждён), не установлен.",
        "the file doesn't match the checked version (replaced or damaged), not installed.");
    public static string AutoRunNotElevated => T(
        "Автозапуск без тихих прав администратора: в папку Detour может писать любая программа, и подменённый файл получил бы права. При входе Windows спросит разрешение (UAC). Чтобы без вопроса — положите Detour в C:\\Program Files.",
        "Autorun without silent admin rights: any program can write to Detour's folder, and a swapped file would get them. At logon Windows asks (UAC). To skip the prompt, put Detour in C:\\Program Files.");
    public static string UpdateNoKey => T("в этой сборке нет ключа подписи релизов, обновите вручную со страницы релиза.",
        "this build has no release signing key; update by hand from the release page.");

    public static string AutoPickCoreSwitched => T("«{0}» лучше работает на ядре {1}: переподключаюсь", "\"{0}\" works better on {1}: reconnecting");
    public static string AutoFailover => T("Авто-смена сервера", "Auto failover");
    public static string AutoFailoverHint => T(
        "После трёх сбоев подряд при рабочем интернете Detour ищет другой сервер той же подписки, отдавая предпочтение той же стране. Если не отвечает основной адрес проверки, Detour по возможности загрузит 64 КиБ с другого адреса. При успехе текущий сервер останется выбранным.",
        "After three consecutive failures with internet access, Detour looks for another server in the same subscription, preferring the same country. If the primary test site is unreachable, Detour tries a 64 KiB download from a second site when possible. A successful download keeps the current server.");
    public static string GameMode => T("Игровой режим", "Game mode");
    public static string GameModeHint => T(
        "Когда Detour замечает игру, он приостанавливает автосмену профиля, узла группы и сервера в правиле. Правила игры сохраняются. Ядро или провайдер могут изменить внешний IP.",
        "When Detour detects a game, it pauses automatic changes to the profile, group node and server in a rule. The game keeps its rules. The core or provider can still change your public IP.");
    public static string BrowserBridge => T("Расширение для браузера", "Browser extension");
    public static string BrowserBridgeHint => T(
        "Расширение Detour для Chrome, Edge, Яндекс Браузера и Firefox: на любой вкладке — «этот сайт через VPN / zapret / напрямую», правило появляется сразу. Расширение лежит в папке extension рядом с Detour. Detour слушает только 127.0.0.1 и отвечает только расширению с кодом ниже.",
        "Detour's extension for Chrome, Edge, Yandex Browser and Firefox: on any tab, \"this site through VPN / zapret / direct\", the rule appears at once. The extension is in the extension folder next to Detour. Detour listens on 127.0.0.1 only and answers only the extension with the code below.");
    public static string BridgeCode => T("Код для расширения: {0}  (порт {1})", "Code for the extension: {0}  (port {1})");
    public static string BridgeNewCode => T("Новый код", "New code");
    public static string BridgePortBusy => T("Расширение для браузера: порт {0} занят другой программой.", "Browser extension: port {0} is used by another program.");
    public static string AntiCheatPause =>T("zapret и античиты", "zapret and anti-cheats");
    public static string AntiCheatPauseHint => T(
        "FACEIT, Riot Vanguard (VALORANT, League of Legends) и Easy Anti-Cheat не любят драйвер WinDivert, на котором работает zapret: игра отказывается запускаться или античит ругается. Пока такая игра или клиент запущены, Detour ставит zapret на паузу и выгружает драйвер, а сайты из правил zapret (Discord, YouTube) идут через ByeDPI — обход без драйвера (если он не запустился — через VPN). Игра закрылась — zapret снова работает.",
        "FACEIT, Riot Vanguard (VALORANT, League of Legends) and Easy Anti-Cheat dislike WinDivert, the driver zapret runs on: the game won't start or the anti-cheat complains. While such a game or client runs, Detour pauses zapret and unloads the driver, and the zapret rules' sites (Discord, YouTube) go through ByeDPI, a bypass without a driver (through the VPN if it can't start). Once the game closes, zapret is back.");
    public static string AntiCheatPaused => T(
        "{0}: zapret на паузе, драйвер WinDivert выгружен, сайты zapret идут через VPN. Если {0} уже успел пожаловаться на драйвер, перезапустите его.",
        "{0}: zapret paused, the WinDivert driver unloaded, zapret sites go through the VPN. If {0} already complained about the driver, restart it.");
    public static string AntiCheatPausedByeDpi => T(
        "{0}: zapret на паузе, драйвер WinDivert выгружен. Сайты zapret идут через ByeDPI — обход без драйвера. Если {0} уже успел пожаловаться на драйвер, перезапустите его.",
        "{0}: zapret paused, the WinDivert driver unloaded. zapret sites go through ByeDPI, a bypass without a driver. If {0} already complained about the driver, restart it.");
    public static string AntiCheatResumed => T("{0} закрыт: zapret снова работает.", "{0} closed: zapret is back.");
    public static string AntiCheatActive => T("zapret на паузе: {0}", "zapret paused: {0}");
    public static string RuleServerMain =>T("основной сервер", "main server");
    public static string RuleServerSwitched => T("{0}: {1} не отвечает, переключено на {2}", "{0}: {1} is down, switched to {2}");
    public static string RuleServerLine => T("{0} → {1}", "{0} → {1}");
    public static string RuleServerLineDown => T("{0} → {1} ({2} не отвечал)", "{0} → {1} ({2} was down)");
    public static string FailoverFrozen => T(
        "Сервер отвечает, но данные встают после {0} КБ — похоже на заморозку провайдером.",
        "The server answers but data stops after {0} KB: looks like the ISP freezes it.");
    // Emergency mode (Tor)
    public static string EmergencyTitle => T("Аварийный режим (Tor)", "Emergency mode (Tor)");
    public static string EmergencyHint => T(
        "Когда все ваши VPN-серверы заблокированы: то, что шло через VPN, пойдёт через сеть Tor. Медленно (1–5 Мбит/с), но хватит, чтобы оплатить новый сервер, обновить подписку и остаться в мессенджерах. zapret и «напрямую» работают как обычно; торренты и обновления Windows на это время блокируются.",
        "When all your VPN servers are blocked: what went through the VPN goes through Tor. Slow (1–5 Mbit/s), but enough to pay for a new server, refresh a subscription and stay in messengers. zapret and direct work as usual; torrents and Windows updates are blocked meanwhile.");
    public static string EmergencyOn => T("Включить аварийный режим", "Turn on emergency mode");
    public static string EmergencyOff => T("Выключить аварийный режим", "Turn off emergency mode");
    public static string EmergencyActive => T("Аварийный режим: трафик VPN идёт через Tor ({0})", "Emergency mode: VPN traffic goes through Tor ({0})");
    public static string EmergencyConnecting => T("Подключаюсь к Tor… {0}%", "Connecting to Tor… {0}%");
    public static string EmergencyOffer => T(
        "Ни один сервер не отвечает. Включить аварийный режим? Трафик пойдёт через Tor: медленно, но связь будет.",
        "No server answers. Turn on emergency mode? Traffic will go through Tor: slow, but connected.");
    public static string EmergencyServerBack => T(
        "Выбранный сервер снова работает — можно выключить аварийный режим.",
        "The selected server works again: you can turn emergency mode off.");
    public static string EmergencyBridgesLabel => T("Свои мосты (необязательно)", "Your own bridges (optional)");
    public static string EmergencyBridgesHint => T(
        "Пусто — Snowflake, работает без настройки. Если Snowflake не подключается, получите мосты WebTunnel у бота @GetBridgesBot в Telegram (команда /bridges) и вставьте сюда строки целиком.",
        "Empty = Snowflake, works without setup. If Snowflake doesn't connect, get WebTunnel bridges from @GetBridgesBot in Telegram (/bridges) and paste the lines here.");
    public static string EmergencyBridgesSaved => T("Мосты сохранены: {0}. Действуют со следующего включения.", "Bridges saved: {0}. They apply from the next start.");
    public static string EmergencyKindSnowflake => "Snowflake";
    public static string EmergencyKindUser => T("ваши мосты", "your bridges");
    public static string TorNotInstalled => T(
        "Tor не найден в папке bin\\tor: возможно, его удалил антивирус. Скачайте архив Detour заново.",
        "Tor not found in bin\\tor: an antivirus may have removed it. Download the Detour archive again.");
    public static string TorConnected => T("Подключено к сети Tor", "Connected to the Tor network");
    public static string TorConnecting => T("Подключение к Tor уже идёт", "Already connecting to Tor");
    public static string TorFailed => T(
        "Не удалось подключиться к Tor (остановилось на {0}%). Попробуйте свои мосты WebTunnel от @GetBridgesBot.",
        "Couldn't connect to Tor (stuck at {0}%). Try your own WebTunnel bridges from @GetBridgesBot.");
    public static string VpnDiagPause => T(
        "Пауза {0} с: частые подключения к одному серверу провайдер замораживает на 2 минуты",
        "Waiting {0} s: the ISP freezes a server for 2 minutes after frequent connections to it");
    public static string AutoFixSites => T("Чинить сайты сами", "Fix sites by itself");
    public static string AutoFixSitesHint => T(
        "В режиме «весь компьютер» Detour проверяет проблемные сайты без правила и добавляет подходящий маршрут в конец списка. Если прямая проверка может нарушить ваши правила, Detour её пропустит.",
        "In whole-computer mode, Detour checks failing sites without a rule and adds a route at the end of the list. It skips direct checks that could conflict with your rules.");
    public static string AutoFixApplied => T(
        "{0} не открывался. В конец списка «Правила» добавлено правило «{1}». Там же его можно убрать.",
        "{0} didn't open. Added \"{1}\" at the end of the Rules list. You can remove it there.");
    public static string AutoFixSkipped => T(
        "{0} не открывается. Прямая проверка пропущена, чтобы сохранить ваши настройки. Проверьте маршрут на странице «Правила».",
        "{0} failed to load. Skipped the direct check to respect your settings. Review the route on the Rules page.");
    public static string AutoFixSuggest => T(
        "{0} не открывается по вашему правилу «{1}». Проверка показала, что подойдёт «{2}» — поменяйте правило на странице «Правила».",
        "{0} doesn't open with your rule ({1}). The check suggests: {2}; change the rule on the Rules page.");
    public static string StallWatchClosed => T(
        "Зависло соединение {0}: данные перестали приходить, пересоздаю его.",
        "Connection {0} stalled (no data coming back): recreating it.");
    public static string GameModeActive => T("Игра: {0} — сервер закреплён", "Game: {0} — server pinned");
    public static string SwitchPausedOffline => T("Сервер не отвечает. Автосмена на паузе, можно выбрать сервер вручную.",
        "Server not responding. Automatic switching is paused. You can choose a server manually.");
    public static string GameModeHeldServer => T(
        "Сервер не отвечает, но запущена {0}: не переключаю, чтобы не сменить IP посреди игры. Смените сервер вручную, если нужно.",
        "The server isn't answering, but {0} is running: not switching, so the IP doesn't change mid-game. Switch manually if needed.");
    public static string ResumeReconnect => T("Автовосстановление", "Auto reconnect");
    public static string ResumeReconnectHint => T(
        "После сна или смены сети Detour дождётся интернета и переподключится. В Windows при сбое Xray клиент один раз попробует запустить его заново, сохранив работающий TUN sing-box и текущий профиль.",
        "After sleep or a network change, Detour waits for the internet and reconnects. On Windows, if Xray exits, Detour tries once to restart it while keeping the running sing-box TUN and the current profile.");
    public static string FailoverWhitelist => T(
        "Похоже на белые списки: российские сайты открываются, а зарубежные нет даже напрямую. Смена сервера тут не поможет — пробиться может только сервер через российский узел (в названии сначала флаг 🇷🇺). Автосмена на паузе 10 минут.",
        "Looks like a white list: Russian sites open, foreign ones don't even directly. Switching servers won't help; only a server through a Russian relay (🇷🇺 flag first in the name) can get through. Auto switching paused for 10 minutes.");
    public static string NetworkProfileApplied => T("Сеть «{0}»: вернул её стратегию zapret — {1}", "Network \"{0}\": its zapret strategy is back: {1}");
    public static string NetworkProfileNew => T(
        "Новая сеть «{0}». Если сайты через zapret не открываются, подберите стратегию на странице zapret: выбор запомнится для этой сети.",
        "New network \"{0}\". If zapret sites don't open, pick a strategy on the zapret page: the choice is remembered for this network.");
    public static string ResumeReconnecting => T("Сеть поменялась или компьютер проснулся — переподключаюсь", "Network changed or the PC woke up — reconnecting");
    public static string AutoFailoverSwitched => T("Сервер не отвечал, переключаюсь на «{0}»", "Server stopped responding, switching to \"{0}\"");

    public static string ZapretTpwsNote => T(
        "На macOS и Linux zapret работает через tpws от автора zapret: локальный прокси без прав администратора. " +
        "Он обрабатывает только TCP (сайты, чат Discord). Голос Discord и другой UDP по правилам «zapret → VPN» идут через VPN.",
        "On macOS and Linux zapret runs as tpws by the zapret author: a local proxy, no admin rights. " +
        "It handles TCP only (sites, Discord chat). Discord voice and other UDP go through the VPN with \"zapret → VPN\" rules.");

    // First-run wizard
    public static string WizTitle => T("Добро пожаловать в Detour", "Welcome to Detour");
    public static string WizIntro => T(
        "Два шага, и всё заработает. Любой шаг можно пропустить и сделать позже.",
        "Two steps and you're set. Any step can be skipped and done later.");
    public static string WizStep1 => T("1. Подписка или сервер", "1. Subscription or server");
    public static string WizStep1Hint => T(
        "Вставьте ссылку на подписку от вашего VPN-провайдера (https://…) или ссылку на сервер (vless://, vmess://, trojan://…).",
        "Paste the subscription link from your VPN provider (https://…) or a server link (vless://, vmess://, trojan://…).");
    public static string WizPaste => T("Вставить", "Paste");
    public static string WizAdd => T("Добавить", "Add");
    public static string WizAdding => T("Загружаю серверы…", "Loading servers…");
    public static string WizAdded => T("Готово: серверов — {0}", "Done: {0} servers");
    public static string WizAddFailed => T("Серверы не добавились. Проверьте ссылку или включите другой VPN на время загрузки.",
        "No servers were added. Check the link, or turn on another VPN while it loads.");
    public static string WizStep2 => T("2. zapret для YouTube и Discord", "2. zapret for YouTube and Discord");
    public static string WizStep2Hint => T(
        "zapret открывает YouTube и Discord без VPN: быстрее и без нагрузки на сервер. Detour сам переберёт стратегии и оставит ту, что работает у вашего провайдера (1–3 минуты).",
        "zapret opens YouTube and Discord without the VPN: faster and with no load on the server. Detour tries the strategies and keeps the one that works with your ISP (1–3 minutes).");
    public static string WizZapretAdmin => T("Нужны права администратора: Detour перезапустится и продолжит с этого шага.",
        "Administrator rights are needed: Detour restarts and continues from this step.");
    public static string WizZapretRestart => T("Перезапустить от администратора", "Restart as administrator");
    public static string WizZapretPick => T("Подобрать стратегию", "Find a strategy");
    public static string WizZapretNotInstalled => T("zapret не установлен: его можно скачать позже на странице zapret.",
        "zapret is not installed: download it later on the zapret page.");
    public static string WizDone => T("Готово", "Done");
    public static string WizSkip => T("Пропустить", "Skip");
    public static string WizFinishHint => T(
        "Дальше: выберите сервер в списке и нажмите «Подключить». Что идёт через VPN, а что напрямую, настраивается на странице «Правила».",
        "Next: pick a server in the list and press Connect. What goes through the VPN and what goes direct is set on the Rules page.");

    // WARP page
    public static string NavWarp => "WARP";
    public static string WarpTitle => "Cloudflare WARP";
    public static string WarpSubtitle => T(
        "Бесплатный WARP от Cloudflare как отдельный канал. Detour запускает свой локальный прокси (на встроенном Xray), " +
        "а что через него пойдёт, решают правила с +warp. Выход в ближайшем городе Cloudflare: от провайдера трафик скрыт, " +
        "но сайты, закрытые для России, могут остаться закрытыми.",
        "Free Cloudflare WARP as a separate route. Detour runs its own local proxy (on the bundled Xray), " +
        "and rules with +warp decide what goes through it. Exits in a nearby Cloudflare city: hidden from the ISP, " +
        "but sites closed to Russia may stay closed.");
    public static string WarpRegister => T("Зарегистрировать", "Register");
    public static string WarpReRegister => T("Новая регистрация", "Register again");
    public static string WarpRegisterHint => T(
        "Создаёт бесплатное устройство WARP. Делается один раз, ключи хранятся в настройках.",
        "Creates a free WARP device. Needed once; the keys are kept in the settings.");
    public static string WarpRegistering => T("Регистрирую устройство в Cloudflare…", "Registering a device with Cloudflare…");
    public static string WarpRegistered => T("Устройство WARP зарегистрировано", "WARP device registered");
    public static string WarpNotRegistered => T("Устройство не зарегистрировано", "No device registered");
    public static string WarpRegisterFailed => T(
        "Cloudflare не ответил на регистрацию. Попробуйте ещё раз при подключённом VPN.",
        "Cloudflare did not answer the registration. Try again with the VPN connected.");
    public static string WarpNoSingbox => T("Для ключей WireGuard нужен sing-box: скачайте ядра.", "sing-box is needed for WireGuard keys: download the cores.");
    public static string WarpNoXray => T("Не найден Xray: скачайте ядра.", "Xray not found: download the cores.");
    public static string WarpNoUsque => T("Нет usque (bin\\usque\\usque.exe): он входит в архив Detour для Windows.", "usque is missing (bin\\usque\\usque.exe): it ships in Detour's Windows archive.");
    public static string WarpMode => T("Протокол", "Protocol");
    public static string WarpModeHint => T(
        "WireGuard — обычный WARP (у многих провайдеров в России закрыт). MASQUE — новый протокол Cloudflare: HTTP/3 по UDP 443 или HTTP/2 по TCP 443, для провайдера похож на обычный HTTPS. Регистрация MASQUE отдельная и делается сама при первом запуске; если Detour подключён, она идёт через VPN.",
        "WireGuard is the usual WARP (closed by many Russian ISPs). MASQUE is Cloudflare's newer protocol: HTTP/3 on UDP 443 or HTTP/2 on TCP 443, which looks like ordinary HTTPS to the ISP. MASQUE has its own registration, made by itself on the first start; with Detour connected it goes through the VPN.");
    public static string WarpModeWireGuard => "WireGuard";
    public static string WarpModeMasque => T("MASQUE (HTTP/3, UDP 443)", "MASQUE (HTTP/3, UDP 443)");
    public static string WarpModeMasqueH2 => T("MASQUE (HTTP/2, TCP 443)", "MASQUE (HTTP/2, TCP 443)");
    public static string WarpPortBusy => T("Порт {0} занят другой программой. Укажите другой порт.",
        "Port {0} is used by another program. Choose another port.");
    public static string WarpExited => T("Прокси WARP завершился с кодом {0}. Смотрите журнал.", "The WARP proxy exited with code {0}. See the log.");
    public static string WarpRunning => T("Работает", "Running");
    public static string WarpStopped => T("Остановлен", "Stopped");
    public static string WarpDevice => T("Устройство {0}", "Device {0}");
    public static string WarpEnabled => T("Запускать вместе с клиентом", "Start with the client");
    public static string WarpNoise => T("Шум перед рукопожатием", "Noise before the handshake");
    public static string WarpNoiseHint => T(
        "Случайные UDP-пакеты перед WireGuard: помогают пройти DPI, который режет обычный WireGuard.",
        "Random UDP packets before WireGuard: help get past DPI that drops plain WireGuard.");
    public static string WarpEndpoint => T("Адрес Cloudflare", "Cloudflare endpoint");
    public static string WarpEndpointHint => T(
        "Если WARP не подключается, попробуйте другой адрес или порт. Формат ip:порт.",
        "If WARP doesn't connect, try another address or port. Format ip:port.");
    public static string WarpEndpointInvalid => T("Нужен адрес вида 162.159.192.1:2408", "Expected an address like 162.159.192.1:2408");
    public static string WarpPortHint => T("Локальный SOCKS-порт на 127.0.0.1. Им можно пользоваться и в других программах.",
        "Local SOCKS port on 127.0.0.1. Other programs can use it too.");
    public static string WarpTest => T("Проверить", "Test");
    public static string WarpTesting => T("Проверяю через WARP…", "Testing through WARP…");
    public static string WarpTestOk => T("WARP работает: {0}, {1}, {2} мс", "WARP works: {0}, {1}, {2} ms");
    public static string WarpTestNotWarp => T("Ответ получен, но не через WARP", "Got an answer, but not through WARP");
    public static string WarpTestFailed => T("Не удалось: {0}", "Failed: {0}");
    public static string WarpTrayItem => "Cloudflare WARP";
    public static string WarpRegisterFirst => T("Сначала зарегистрируйте устройство на странице WARP", "Register a device on the WARP page first");
    public static string WarpNoRulesHint => T(
        "WARP запущен, но через него сейчас ничего не идёт: нет ни одного правила с +warp. " +
        "Добавьте на странице «Правила» набор @warp или своё правило, например example.com +warp.",
        "WARP is running, but nothing goes through it: there is no +warp rule. " +
        "Add the @warp preset on the Rules page or a rule of your own, e.g. example.com +warp.");
    public static string WarpRulesNote => T(
        "Пока WARP выключен, правила с +warp идут через VPN. Пример правила: spotify.com +warp",
        "While WARP is off, +warp rules go through the VPN. Example rule: spotify.com +warp");

    public static string DiagButton =>T("Диагностика", "Diagnostics");
    public static string DiagTitle => T("Диагностика Detour", "Detour diagnostics");
    public static string DiagRunning => T("Проверяю процессы, порты, DNS и доступ к сайтам (до минуты)…",
        "Checking processes, ports, DNS and site access (up to a minute)…");
    public static string DiagHint => T("Адреса серверов, IP и имя пользователя скрыты. Отчёт можно приложить к issue на GitHub.",
        "Server addresses, IPs and the user name are masked. Attach the report to a GitHub issue.");
    public static string DiagCopy => T("Копировать", "Copy");
    public static string DiagSave => T("Сохранить…", "Save…");
    public static string DiagRerun => T("Повторить", "Run again");
    public static string DiagCopied => T("Отчёт скопирован", "Report copied");

    public static string CtxChainVia => T("Подключаться через сервер…", "Connect through a server…");
    public static string CtxChainViaHint => T(
        "Цепочка: сначала ваш сервер, который не блокируют, внутри него — этот сервер (например, WireGuard от Proton VPN). Провайдер видит только первый сервер.",
        "A chain: your unblocked server first, this server inside it (e.g. a Proton VPN WireGuard config). The ISP sees only the first server.");
    public static string ChainPickEntry => T("Через какой сервер подключаться к «{0}»?", "Which server should carry «{0}»?");
    public static string ChainRemarks => T("{0} через {1}", "{0} via {1}");
    public static string ChainAdded => T("Добавлена цепочка «{0}». Выберите её в списке, чтобы подключиться.", "Chain «{0}» added. Select it in the list to connect.");
    public static string ChainAddedAll => T("Добавлена цепочка «{0}». Она в группе «Все» (обновление подписки её не удалит): выберите её там, чтобы подключиться.",
        "Chain «{0}» added. It's in the \"All\" group (a subscription update won't remove it): select it there to connect.");
    public static string ChainNoCustom => T("Полный JSON-конфиг нельзя поставить в цепочку: выберите обычный сервер.", "A full JSON config can't be part of a chain: pick an ordinary server.");
    public static string ChainNoGroup => T("Группу или цепочку нельзя пустить через другой сервер.", "A group or a chain can't go through another server.");
    public static string ChainNoAmnezia => T("AmneziaWG в цепочке пока не поддерживается. Внутри вашего сервера маскировка не нужна: возьмите у сервиса обычный WireGuard-конфиг.",
        "AmneziaWG isn't supported in a chain yet. Inside your server no disguise is needed: get a plain WireGuard config from the service.");
    public static string ChainSameServer => T("Сервер не может идти через самого себя.", "A server can't go through itself.");
    public static string ChainBadEntry => T("«{0}» не подходит как первый сервер: нужен сервер, который передаёт UDP (VLESS, Trojan, Shadowsocks, Hysteria2 и т. п.).",
        "«{0}» can't be the first server: it must carry UDP (VLESS, Trojan, Shadowsocks, Hysteria2 and the like).");

    public static string VisRun =>T("Что видят приложения", "What apps see");
    public static string VisRunHint => T(
        "Проверить, по каким признакам программы на этом ПК (банки, маркетплейсы, MAX) могут заметить VPN. Только читает, ничего не меняет.",
        "Check which signs programs on this PC (banks, marketplaces, MAX) can use to spot the VPN. Read-only, changes nothing.");
    public static string VisRunning => T("Смотрю процессы, адаптеры, локальные порты и IP выхода…", "Looking at processes, adapters, local ports and the exit IP…");
    public static string VisTitle => T("Что видят приложения на этом ПК", "What apps on this PC can see");
    public static string VisIntro => T(
        "Российские сервисы обязаны выявлять VPN. Ниже — то, что может проверить любая программа без прав администратора.",
        "Russian services must look for VPNs. Below is what any program can check without admin rights.");
    public static string VisProcessesNone => T("Процессов VPN не видно.", "No VPN processes visible.");
    public static string VisProcesses => T("Видны процессы VPN: {0}.", "VPN processes visible: {0}.");
    public static string VisProcessesFix => T(
        "Список процессов открыт любой программе, спрятать его нельзя. Защита — пускать российские сервисы напрямую (см. ниже).",
        "The process list is open to any program and can't be hidden. Protection: let Russian services go direct (see below).");
    public static string VisAdaptersNone => T("VPN-адаптеров нет.", "No VPN adapters.");
    public static string VisAdapters => T("Виден сетевой туннель: {0}.", "Tunnel adapter visible: {0}.");
    public static string VisRoute => T("Интернет по умолчанию идёт через «{0}».", "Internet traffic goes through «{0}» by default.");
    public static string VisAdaptersFix => T(
        "Адаптер видят все программы, пока включён режим TUN. Имя «singbox_tun» можно заменить обычным: Настройки → TUN → «Обычное имя адаптера» (описание драйвера останется видно). Российские сервисы по правилу «напрямую» всё равно идут мимо него.",
        "Every program sees the adapter while TUN is on. The name \"singbox_tun\" can become an ordinary one: Settings → TUN → \"Ordinary adapter name\" (the driver description stays visible). Russian services under a \"direct\" rule still go past it.");
    public static string TunNeutralName => T("Обычное имя адаптера", "Ordinary adapter name");
    public static string TunNeutralNameHint => T(
        "Вместо «singbox_tun» адаптер TUN будет называться «Local Area Connection 7»: имя не выдаёт VPN программам, которые смотрят список сетей. Описание драйвера (sing-tun) остаётся. Применяется при следующем подключении.",
        "Instead of \"singbox_tun\" the TUN adapter is called \"Local Area Connection 7\": the name no longer gives the VPN away to programs that list networks. The driver description (sing-tun) stays. Applies on the next connect.");
    public static string VisProxyOpen => T("Порт 127.0.0.1:{0} ({1}) — прокси без пароля: любая программа может пустить через него запрос и узнать адрес сервера.",
        "Port 127.0.0.1:{0} ({1}) is a proxy without a password: any program can send a request through it and learn the server's address.");
    public static string VisProxyOpenLan => T("Порт {0} ({1}) — прокси без пароля, открытый всей локальной сети.",
        "Port {0} ({1}) is a proxy without a password, open to the whole local network.");
    public static string VisProxyOpenFix => T(
        "В режиме TUN Detour закрывает свой порт паролем. В режиме системного прокси пароль невозможен: Windows не передаёт его программам. Выключите «Разрешить подключения из локальной сети», если это не нужно.",
        "In TUN mode Detour locks its port with a password. With the system proxy a password is impossible: Windows can't pass it to apps. Turn off \"Allow LAN\" if you don't need it.");
    public static string VisProxyLocked => T("Порт {0} ({1}) — прокси под паролем.", "Port {0} ({1}) is a password-protected proxy.");
    public static string VisPortOther => T("Порт {0} ({1}) открыт, но это не прокси без пароля.", "Port {0} ({1}) is open, but it is not an open proxy.");
    public static string VisRuDirect => T("{0} идёт напрямую: видит ваш российский IP.", "{0} goes direct: it sees your Russian IP.");
    public static string VisRuVpn => T("{0} идёт через VPN: видит зарубежный IP и может отказать.", "{0} goes through the VPN: it sees a foreign IP and may refuse.");
    public static string VisRuVpnFix => T("Добавьте правило «@russia напрямую» (есть в наборе по умолчанию).",
        "Add the rule \"@russia direct\" (it is in the default set).");
    public static string VisTimeZoneOk => T("Часовой пояс ({0}) не спорит с IP выхода ({1}).", "Time zone ({0}) matches the exit IP ({1}).");
    public static string VisTimeZoneMismatch => T("Часовой пояс российский ({0}), а сайты через VPN видят IP из страны «{1}».",
        "The time zone is Russian ({0}), but sites through the VPN see an IP from {1}.");
    public static string VisTimeZoneFix => T(
        "Так видят только сайты, идущие через VPN; российским это не важно, если они идут напрямую. Менять часовой пояс Windows не нужно.",
        "Only sites going through the VPN see this; it doesn't matter for Russian ones if they go direct. No need to change the Windows time zone.");
    public static string VisExitUnknown => T("IP выхода узнать не удалось: часовой пояс не сравнивал.", "Couldn't get the exit IP: time zone not compared.");
    public static string VisSummaryOk => T("Итог: явных утечек нет. Сам факт VPN на ПК скрыть нельзя, но российские сервисы видят обычное подключение.",
        "Summary: no obvious leaks. The VPN itself can't be hidden on a PC, but Russian services see an ordinary connection.");
    public static string VisSummaryWarn => T("Итог: стоит исправить пунктов: {0} (помечены [!]).", "Summary: {0} item(s) worth fixing (marked [!]).");
    public static string SubInfoTitle => T("Подписка: ", "Subscription: ");
    public static string SubInfoTraffic => T("осталось {0} из {1}", "{0} of {1} left");
    public static string SubInfoExpired => T("истекла {0}", "expired {0}");
    public static string SubscriptionIncomplete => T("Не удалось загрузить все данные подписки. Список серверов сохранён без изменений.",
        "Could not download all subscription data. The server list is unchanged.");
    public static string SubInfoUsed => T("израсходовано {0}", "{0} used");
    public static string SubInfoExpire => T("до {0}", "until {0}");
    public static string SubSendHwid => T("Провайдер требует привязку устройства (HWID)", "Provider requires device binding (HWID)");
    public static string SubSendHwidHint => T(
        "Отправлять провайдеру заголовки X-HWID и X-Device-* (как Happ и INCY). Вместо ID железа — случайный номер этой установки Detour. Включайте, только если без этого подписка не обновляется или провайдер так просит.",
        "Send X-HWID and X-Device-* headers to the provider (as Happ and INCY do). Instead of a hardware id it is a random id of this Detour install. Turn on only if the subscription won't update without it or the provider asks for it.");
    public static string DiagExport => T("Архив для помощи", "Help archive");
    public static string DiagExportHint => T(
        "Один zip, который можно отправить тому, кто помогает: этот отчёт, логи за 3 дня и конфиги ядер. Ключи, пароли, ссылки подписок, адреса ваших VPN-серверов и имя пользователя Windows удаляются. Сайты, которые вы открывали, в логах остаются: по ним видно, что сломалось.",
        "One zip to send to whoever helps you: this report, 3 days of logs and the core configs. Keys, passwords, subscription links, your VPN servers' addresses and the Windows user name are removed. Sites you opened stay in the logs: they show what broke.");
    public static string DiagExported => T("Архив сохранён: {0}", "Archive saved: {0}");

    public static string ImportDropHint => T("Отпустите, чтобы добавить серверы из файлов", "Drop to add servers from files");

    public static string CorePortBusy => T(
        "Не подключаюсь: порт {0} занят другой программой — {1}. Скорее всего, это второй VPN-клиент или старая копия программы. Закройте её и подключитесь снова.",
        "Not connecting: port {0} is used by another program, {1}. Most likely another VPN client or an old copy of this app. Close it and connect again.");

    // TG WS Proxy
    public static string NavTelegram => "Telegram";
    public static string TgTitle => "TG WS Proxy";
    public static string TgSubtitle => T(
        "Локальный прокси для Telegram Desktop. Трафик Telegram идёт к серверам Telegram через WebSocket по TLS, " +
        "без VPN и сторонних серверов. Работает только для приложения Telegram на этом компьютере.",
        "Local proxy for Telegram Desktop. Telegram traffic goes to Telegram's own servers over WebSocket/TLS, " +
        "no VPN or third-party servers. Works only for the Telegram app on this computer.");
    public static string TgInstall => T("Скачать", "Download");
    public static string TgUpdate => T("Обновить", "Update");
    public static string TgStart => T("Запустить", "Start");
    public static string TgStop => T("Остановить", "Stop");
    public static string TgEnabled => T("Запускать вместе с клиентом", "Start with the client");
    public static string TgInstalled => T("Установлена версия {0}", "Installed version {0}");
    public static string TgNotInstalled => T("Не установлен", "Not installed");
    public static string TgRunning => T("Работает", "Running");
    public static string TgStopped => T("Остановлен", "Stopped");
    public static string TgStartedNoPort => T("Запущен, но порт пока не открылся. Подождите несколько секунд.",
        "Started, but the port is not open yet. Wait a few seconds.");
    public static string TgExited => T("Прокси завершился с кодом {0}. Журнал: {1}", "The proxy exited with code {0}. Log: {1}");
    public static string TgForeignRunning => T("Уже запущен другой TG WS Proxy ({0}). Закройте его в трее и попробуйте снова.",
        "Another TG WS Proxy is running ({0}). Close it from the tray and try again.");
    public static string TgPortBusy => T("Порт {0} занят другой программой. Укажите другой порт.",
        "Port {0} is used by another program. Choose another port.");
    public static string TgConnect => T("Подключить Telegram", "Connect Telegram");
    public static string TgConnectHint => T(
        "Откроет Telegram Desktop с предложением добавить прокси. Нажмите «Подключить» в Telegram. Делается один раз.",
        "Opens Telegram Desktop offering to add the proxy. Press \"Connect\" in Telegram. Needed once.");
    public static string TgCopyLink => T("Скопировать ссылку", "Copy link");
    public static string TgLinkCopied => T("Ссылка скопирована", "Link copied");
    public static string TgPort => T("Порт", "Port");
    public static string TgPortHint => T("Локальный порт на 127.0.0.1. После смены подключите Telegram заново.",
        "Local port on 127.0.0.1. Connect Telegram again after changing it.");
    public static string TgNewSecret => T("Новый секрет", "New secret");
    public static string TgNewSecretHint => T(
        "Секрет защищает прокси от чужих программ на компьютере. После смены подключите Telegram заново.",
        "The secret keeps other programs on this computer off the proxy. Connect Telegram again after changing it.");
    public static string TgStandaloneDiffers => T(
        "У отдельно установленного TG WS Proxy другой секрет. Telegram-клиенты, добавленные к нему (AyuGram, Kotato и другие), получат от Detour «неверный секрет» и не подключатся. Возьмите его секрет, тогда они заработают; клиенты, подключённые через Detour, нужно будет подключить заново. Или добавьте в них ссылку из Detour.",
        "Your separately installed TG WS Proxy uses another secret. Telegram clients added to it (AyuGram, Kotato and others) get \"wrong secret\" from Detour and don't connect. Take its secret and they work again; clients connected through Detour then need connecting again. Or add the Detour link to them.");
    public static string TgUseStandaloneSecret => T("Взять его секрет", "Use its secret");
    public static string TgOpenLog => T("Журнал", "Log");
    public static string TgRoutingNote => T(
        "Пока прокси включён, его соединения с серверами Telegram идут напрямую, мимо VPN, даже с kill switch. " +
        "Запасной путь через Cloudflare (для DC1 и DC5, у них нет WebSocket) идёт по общим правилам, обычно через VPN: напрямую Cloudflare в России режется. " +
        "Правило @telegram на сам Telegram Desktop больше не влияет: он ходит в локальный прокси. " +
        "Звонки и веб-версия Telegram по-прежнему идут по правилу @telegram.",
        "While the proxy is on, its connections to Telegram's servers go direct, bypassing the VPN, even with the kill switch. " +
        "The fallback through Cloudflare (for DC1 and DC5, which have no WebSocket) follows the general rules, usually the VPN: Cloudflare is throttled when dialled directly in Russia. " +
        "The @telegram rule no longer affects Telegram Desktop itself: it talks to the local proxy. " +
        "Calls and Telegram Web still follow the @telegram rule.");

    // Program Files installation (folder permissions)
    public static string InstallPfTitle => T("БЕЗОПАСНОСТЬ ПАПКИ", "FOLDER SECURITY");
    public static string InstallPfDesc => T(
        "Detour запущен из папки, в которую могут писать обычные программы. Установка в Program Files защищает файлы от подмены и включает автозапуск без окна UAC.",
        "Detour runs from a folder regular programs can write to. Installing into Program Files protects its files from tampering and enables autorun without a UAC prompt.");
    public static string InstallPfButton => T("Установить в Program Files", "Install to Program Files");
    public static string InstallPfConfirm => T(
        "Установить Detour в {0}?\n\nПрограмма скопирует файлы, закроет права записи для обычных программ, перенесёт текущие настройки (если там их ещё нет) и создаст ярлык в меню «Пуск». Понадобятся права администратора.",
        "Install Detour into {0}?\n\nFiles will be copied, write access locked to administrators, current settings migrated (if none are there yet), and a Start Menu shortcut created. Administrator rights are required.");
    public static string InstallPfDone => T(
        "Detour установлен в {0}. Права папки защищены, ярлык добавлен в меню «Пуск». Сейчас запустится установленная копия.",
        "Detour is installed in {0}. Folder permissions are locked and a Start Menu shortcut was added. The installed copy will start now.");
    public static string InstallPfFailed => T("Не удалось установить Detour: {0}", "Couldn't install Detour: {0}");
    public static string UninstallPfConfirm => T(
        "Удалить Detour из {0} вместе с настройками в этой папке?",
        "Uninstall Detour from {0} including the settings stored in that folder?");
    public static string UninstallPfDone => T(
        "Detour удалён из {0}.",
        "Detour was removed from {0}.");
    public static string UninstallPfFailed => T("Не удалось удалить Detour: {0}", "Couldn't uninstall Detour: {0}");
}
