package com.wdtt.plus

import org.junit.Assert.assertEquals
import org.junit.Test
import com.wdtt.plus.ui.localizeVkUiText

class AppBrandingTest {
    @Test
    fun cachedUiMessageUsesCurrentBrandWithoutChangingItsDestination() {
        assertEquals(
            "Откройте TARVIS: https://example.org/c/WDTT-Plus",
            localizeVkUiText("Откройте WDTT Plus: https://example.org/c/WDTT-Plus"),
        )
    }

    @Test
    fun cachedRemotePresentationUsesCurrentNameWithoutChangingLinksOrIdentifiers() {
        val source = "WDTT Plus: WDTT-Plus — https://github.com/Ivan4537/WDTT-Plus/releases " +
            "https://example.org/c/WDTT-Plus?label=WDTT-Plus wdtt://connect/WDTT-Plus " +
            "com.wdtt.plus wdtt-plus-transfer WDTT_MANAGED"

        assertEquals(
            "TARVIS: TARVIS — https://github.com/Ivan4537/WDTT-Plus/releases " +
                "https://example.org/c/WDTT-Plus?label=WDTT-Plus wdtt://connect/WDTT-Plus " +
                "com.wdtt.plus wdtt-plus-transfer WDTT_MANAGED",
            AppBranding.display(source),
        )
    }

    @Test
    fun displayFormattingDoesNotRepeatOrChangeAnExistingCurrentName() {
        val text = "TARVIS · профиль 2 · 192.168.1.1 · wdtt-server"
        assertEquals(text, AppBranding.display(AppBranding.display(text)))
    }

    @Test
    fun nativeTransportErrorUsesCurrentDisplayName() {
        assertEquals("Рабочий канал TARVIS ещё не готов.", AppBranding.display("Рабочий канал WDTT ещё не готов."))
        assertEquals("Подключение TARVIS остановлено.", AppBranding.display("Подключение WDTT остановлено."))
        assertEquals("Откройте TARVIS.", AppBranding.display("Откройте WDTT Plus."))
    }

    @Test
    fun displayFormattingPreservesTechnicalTokensAndNonHttpLinks() {
        val text = "WDTT_MANAGED WDTT-Plus-admin X-WDTT-Access-Code WDTT.log " +
            "com.wdtt.plus /etc/WDTT-Plus C:\\WDTT-Plus " +
            "socks://WDTT-Plus@example.org:1080 custom+scheme://host/WDTT-Plus"
        assertEquals(text, AppBranding.display(text))
    }
}
