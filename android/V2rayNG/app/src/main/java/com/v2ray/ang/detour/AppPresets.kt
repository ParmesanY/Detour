package com.v2ray.ang.detour

enum class AppPresetCategory(val id: String) {
    BANKS("banks"),
    GOVERNMENT("government"),
    MARKETPLACES("marketplaces"),
    RU_SERVICES("ru_services"),
    BLOCKED_FOREIGN("blocked_foreign"),
}

/**
 * Curated package-name presets for Russian users: one-tap selection in Per-App Proxy and VPN Pause.
 * Pure Kotlin (no Android framework calls) so all set operations are directly unit-testable.
 */
object AppPresets {

    val BANKS: Set<String> = setOf(
        "ru.sberbankmobile",                          // СберБанк Онлайн
        "ru.sberbank.investor",                       // СберИнвестор
        "com.idamob.tinkoff.android",                 // Т-Банк
        "ru.vtb24.mobilebanking.android",             // ВТБ Онлайн
        "ru.alfabank.mobile.android",                 // Альфа-Банк
        "ru.alfadirect.app",                          // Альфа-Инвестиции
        "ru.gazprombank.android.mobilebank.app",      // Газпромбанк
        "ru.raiffeisen.rmobile",                      // Райффайзен
        "ru.rosbank.android",                         // Росбанк
        "ru.sovcomcard.halva.v1",                     // Совкомбанк / Халва
        "logo.com.mbanking",                          // ПСБ
        "ru.mkb.mobile",                              // МКБ
        "ru.mts.money",                               // МТС Банк
        "com.yandex.bank",                            // Яндекс Пэй / Банк
        "ru.pochtabank.dbo",                          // Почта Банк
        "ru.ozon.fintech.finance",                    // Ozon Банк
        "ru.rshb.dbo",                                // Россельхозбанк
        "ru.uralsib.mobile",                          // Уралсиб
        "ru.akbars.mobile",                           // Ак Барс
        "ru.domrf.bank",                              // Банк ДОМ.РФ
        "ru.yoo.money",                               // ЮMoney
        "ru.nspk.mirpay",                             // Mir Pay
        "ru.nspk.sbpay",                              // СБПэй
    )

    val GOVERNMENT: Set<String> = setOf(
        "ru.rostel",                                  // Госуслуги
        "ru.gosuslugi.auto",                          // Госуслуги Авто
        "ru.gosuslugi.goskey",                        // Госключ
        "ru.gosuslugi.dom",                           // Госуслуги Дом
        "ru.gosuslugi.school",                        // Госуслуги Моя школа
        "ru.gosuslugi.culture",                       // Госуслуги Культура
        "ru.fns.lkfl",                                // Налоги ФЛ
        "com.gnivts.selfemployed",                    // Мой налог
        "ru.mos.app",                                 // Моя Москва
        "com.octopod.russianpost.client.android",     // Почта России
        "ru.oneme.app",                               // MAX
    )

    val MARKETPLACES: Set<String> = setOf(
        "ru.ozon.app.android",                        // Ozon
        "com.wildberries.ru",                         // Wildberries
        "ru.beru.android",                            // Яндекс Маркет
        "ru.yandex.taxi",                             // Яндекс Go
        "ru.foodfox.client",                          // Яндекс Еда
        "com.avito.android",                          // Авито
        "com.logistic.sdek",                          // СДЭК
        "com.cdek.app",                               // СДЭК (старый ID)
        "ru.dodopizza.app",                           // Додо Пицца
        "ru.samokat.android",                         // Самокат
        "ru.instamart",                               // Купер (СберМаркет)
        "ru.tander.magnit",                           // Магнит
        "ru.pyaterochka.app.browser",                 // Пятёрочка
        "ru.goods.marketplace",                       // Мегамаркет
        "ru.dns.shop.android",                        // DNS
    )

    val RU_SERVICES: Set<String> = setOf(
        "com.vkontakte.android",                      // VK
        "ru.vk.store",                                // RuStore
        "ru.ok.android",                              // Одноклассники
        "ru.dublgis.dgismobile",                      // 2ГИС
        "ru.yandex.yandexmaps",                       // Яндекс Карты
        "ru.yandex.yandexnavi",                       // Яндекс Навигатор
        "ru.yandex.music",                            // Яндекс Музыка
        "ru.yandex.disk",                             // Яндекс Диск
        "ru.yandex.mail",                             // Яндекс Почта
        "ru.yandex.rasp",                             // Яндекс Расписания
        "ru.yandex.telemost",                         // Яндекс Телемост
        "ru.yandex.translate",                        // Яндекс Переводчик
        "ru.kinopoisk",                               // Кинопоиск
        "ru.rutube.app",                              // Rutube
        "ru.more.play",                               // Wink / More
        "ru.ivi.client",                              // Иви
        "ru.mts.mymts",                               // Мой МТС
        "ru.megafon.mlk",                             // МегаФон
        "ru.beeline.services",                        // Билайн
        "ru.tele2.mytele2",                           // T2
    )

    val BLOCKED_FOREIGN: Set<String> = setOf(
        "com.google.android.youtube",                 // YouTube
        "com.google.android.apps.youtube.music",      // YouTube Music
        "com.discord",                                // Discord
        "com.instagram.android",                      // Instagram
        "com.facebook.katana",                        // Facebook
        "com.facebook.orca",                          // Messenger
        "com.twitter.android",                        // X (Twitter)
        "com.spotify.music",                          // Spotify
        "com.soundcloud.android",                     // SoundCloud
        "com.zhiliaoapp.musically",                   // TikTok
        "com.linkedin.android",                       // LinkedIn
        "com.medium.reader",                          // Medium
        "notion.id",                                  // Notion
        "com.patreon.android",                        // Patreon
        "com.reddit.frontpage",                       // Reddit
        "com.netflix.mediaclient",                    // Netflix
        "tv.twitch.android.app",                      // Twitch
        "com.supercell.brawlstars",                   // Brawl Stars
    )

    /** Default set covered by VPN Pause on first launch (banks + gov + key marketplaces). */
    val SENSITIVE_DEFAULT_PACKAGES: Set<String> =
        BANKS + GOVERNMENT + setOf("ru.ozon.app.android", "com.wildberries.ru")

    /** Categories offered in the VPN Pause screen (only apps sensitive to VPN detection). */
    val PAUSE_CATEGORIES: List<AppPresetCategory> = listOf(
        AppPresetCategory.BANKS,
        AppPresetCategory.GOVERNMENT,
        AppPresetCategory.MARKETPLACES,
    )

    fun packagesFor(category: AppPresetCategory): Set<String> = when (category) {
        AppPresetCategory.BANKS -> BANKS
        AppPresetCategory.GOVERNMENT -> GOVERNMENT
        AppPresetCategory.MARKETPLACES -> MARKETPLACES
        AppPresetCategory.RU_SERVICES -> RU_SERVICES
        AppPresetCategory.BLOCKED_FOREIGN -> BLOCKED_FOREIGN
    }

    fun installedInCategory(category: AppPresetCategory, installedPackages: Set<String>): Set<String> =
        packagesFor(category).intersect(installedPackages)

    fun isCategoryFullySelected(
        currentSelected: Set<String>,
        category: AppPresetCategory,
        installedPackages: Set<String>,
    ): Boolean {
        val installed = installedInCategory(category, installedPackages)
        return installed.isNotEmpty() && installed.all { it in currentSelected }
    }

    /**
     * Toggles all installed packages of [category] in [currentSelected]:
     * removes them if every installed package in the category is already selected,
     * otherwise adds all installed packages of that category.
     */
    fun toggleCategory(
        currentSelected: Set<String>,
        category: AppPresetCategory,
        installedPackages: Set<String>,
    ): Set<String> {
        val installed = installedInCategory(category, installedPackages)
        if (installed.isEmpty()) return currentSelected
        return if (installed.all { it in currentSelected }) {
            currentSelected - installed
        } else {
            currentSelected + installed
        }
    }
}