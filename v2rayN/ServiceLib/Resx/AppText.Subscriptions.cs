namespace ServiceLib.Resx;

public static partial class AppText
{
    public static string SubCompare => T("Изменения подписки", "Subscription changes");
    public static string SubKeep => T("Оставить как есть", "Keep current");
    public static string SubRetry => T("Загрузить ещё раз", "Download again");
    public static string SubApply => T("Применить изменения", "Apply changes");
    public static string SubReplace => T("Выберите новый основной сервер", "Choose a new main server");
    public static string SubUndo => T("Отменить обновление выбранной подписки", "Undo refresh of selected subscription");
    public static string SubUndoConfirm => T("Вернуть предыдущие профили выбранной подписки? В ней снова будет {0} серверов.", "Restore the previous profiles of this subscription? It will have {0} servers again.");
    public static string SubUndoNone => T("В этом сеансе нет обновления для отмены.", "No refresh to undo in this session.");
    public static string SubRestored => T("Предыдущий список восстановлен.", "Previous list restored.");
    public static string SubDeferred => T("Действует защита сеанса. Detour заново загрузит подписку, когда защита закончится.", "Session protected. Detour will fetch the subscription again after the hold ends.");
    public static string SubReloadDeferred => T("Список обновлён. Переподключение отложено до снятия защиты сеанса.", "The list was updated. Reconnection is deferred until session protection ends.");
    public static string SubSame => T("Список серверов не изменился.", "Server list unchanged.");
    public static string SubNeedsReview => T("Список сохранён. Обновите подписку вручную, чтобы сравнить изменения.", "Kept current servers. Refresh manually to review the changes.");
    public static string SubNotApplied => T("Изменения не применены. Проверьте защиту сеанса и обновите данные для сравнения.", "Changes were not applied. Check session protection and refresh the comparison.");
    public static string SubAmbiguous => T("Есть повторяющиеся имена. Неоднозначные совпадения в правилах будут пропущены.", "Some names repeat. Rules will skip ambiguous matches.");
    public static string SubCount => T("Получено {0}  ·  Было {1}", "Received {0}  ·  Previously {1}");
    public static string SubDiff => T("Добавлено {0}  ·  Изменено {1}  ·  Исчезнет {2}", "Added {0}  ·  Changed {1}  ·  Removed {2}");
    public static string SubSkipped => T("Ошибок {0}  ·  Отобрано фильтром {1}  ·  Повторов {2}", "Invalid {0}  ·  Filtered out {1}  ·  Duplicates {2}");
    public static string SubOtherGroup => T("Основной сервер находится вне подписки.", "The main server is outside this subscription.");
    public static string SubMainGone => T("Основной сервер исчезнет. Выберите замену перед применением.", "The main server will be removed. Choose its replacement before applying.");
    public static string SubMainChanged => T("Параметры основного сервера изменятся.", "The main server will change.");
    public static string SubMainSame => T("Основной сервер сохранится.", "The main server will be kept.");
    public static string SubRuleMatches => T("Серверы правил до и после обновления. Числа показывают точные совпадения в подписке.", "Rule servers before and after the refresh. Counts show exact matches in this subscription.");
    public static string SubOutside => T("другая группа", "another group");
    public static string SubOtherMatches => T("Вне подписки {0}", "Outside this subscription {0}");
    public static string SubDetails => T("Изменения серверов", "Server changes");
    public static string SubUndoHint => T("До закрытия Detour последнее обновление группы можно отменить в меню подписок.", "Until Detour closes, you can undo the last refresh of the group in the subscriptions menu.");
}
