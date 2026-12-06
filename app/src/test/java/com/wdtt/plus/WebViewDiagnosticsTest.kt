package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class WebViewDiagnosticsTest {
    @Test fun oldHeadUnitExplainsTheActualProviderAndLimitedLoginWithoutDeclaringIncompatibility() {
        val item = webViewDiagnosticItem(
            WebViewCapabilities("com.android.webview", "83.0.4103.120", true, false), accountMode = true,
        )
        assertEquals(DeviceCheckSeverity.Warning, item.severity)
        assertTrue(item.details.contains("com.android.webview"))
        assertTrue(item.details.contains("83.0.4103.120"))
        assertTrue(item.details.contains("после загрузки страницы"))
        assertFalse(item.details.contains("вход недоступен"))
        assertTrue(item.recommendation.contains("не переключает компонент автоматически"))
        val text = DeviceCompatibilityReport(0, listOf(item)).toPlainText()
        assertTrue(text.contains("Итог: есть предупреждения"))
        assertFalse(text.contains("[OK] WebView"))
    }

    @Test fun modernProviderDoesNotProveLoginOrCaptchaWorks() {
        val item = webViewDiagnosticItem(
            WebViewCapabilities("com.google.android.webview", "158.0.8127.92", true, true), accountMode = true,
        )
        assertEquals(DeviceCheckSeverity.Info, item.severity)
        assertTrue(item.details.contains("этой проверкой не подтверждаются"))
        assertTrue(item.details.contains("WEB_MESSAGE_LISTENER): поддерживается"))
    }

    @Test fun capabilitiesDetermineUnavailableLoginEvenWithANewVersionNumber() {
        val item = webViewDiagnosticItem(
            WebViewCapabilities("vendor.webview", "158.0", false, true), accountMode = true,
        )
        assertEquals(DeviceCheckSeverity.Warning, item.severity)
        assertTrue(item.details.contains("встроенный вход в режиме «С аккаунтом» недоступен"))
        assertEquals(DeviceCheckAction.WebViewSettings, item.action)
    }

    @Test fun unknownCapabilitiesAreNotReportedAsUnsupported() {
        val item = webViewDiagnosticItem(WebViewCapabilities("vendor.webview"), accountMode = true)
        assertEquals(DeviceCheckSeverity.Info, item.severity)
        assertTrue(item.details.contains("не удалось проверить"))
        assertFalse(item.details.contains("недоступен"))
    }

    @Test fun providerLookupFailureIsDifferentFromMissingProvider() {
        val failed = webViewDiagnosticItem(WebViewCapabilities(null, lookupFailed = true), accountMode = true)
        val missing = webViewDiagnosticItem(WebViewCapabilities(null), accountMode = true)
        assertEquals("не удалось проверить", failed.status)
        assertEquals(DeviceCheckSeverity.Info, failed.severity)
        assertEquals("не найден", missing.status)
        assertEquals(DeviceCheckSeverity.Warning, missing.severity)
    }

    @Test fun guestModeDoesNotRequireWebViewEvenIfAnAccountModeFlagRemains() {
        val item = webViewDiagnosticItem(WebViewCapabilities(null), accountMode = true, teamsMode = true)
        assertEquals(DeviceCheckSeverity.Info, item.severity)
        assertTrue(item.details.contains("не нужен для подключения"))
        assertEquals("", item.recommendation)
        assertNull(item.action)
    }

    @Test fun anonymousModeDoesNotRequireAccountBridgeFeatures() {
        val item = webViewDiagnosticItem(
            WebViewCapabilities("com.android.webview", "83.0", false, false), accountMode = false,
        )
        assertEquals(DeviceCheckSeverity.Info, item.severity)
        assertTrue(item.details.contains("для капчи"))
        assertFalse(item.details.contains("вход недоступен"))
    }
}
