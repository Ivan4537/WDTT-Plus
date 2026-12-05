package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class SupportDiagnosticSanitizerTest {
    @Test fun fullReportKeepsRowsAndRedactsMultilineKeys() {
        val prefix = "Диагностика строки\n".repeat(100)
        val report = sanitizeSupportReportText(prefix + "-----BEGIN PRIVATE KEY-----\nfixture-key\n-----END PRIVATE KEY-----\n[OK] Последняя строка\nsocks5://user:fixture-pass@host:1080")
        assertTrue(report.startsWith(prefix))
        assertTrue(report.contains("[OK] Последняя строка"))
        assertFalse(report.contains("fixture-key"))
        assertFalse(report.contains("fixture-pass"))
    }
    @Test fun hidesUrlCredentialsPathsAndOpaqueParameters() {
        val text = sanitizeSupportDiagnosticText("https://user:pass@example.org/private-token/path?access_token=value wdtt://private-document")
        assertTrue(text.contains("example.org"))
        for (secret in listOf("user", "pass", "private-token", "private-document", "access_token=value")) assertFalse(text.contains(secret))
    }

    @Test fun hidesQuotedSecretsAuthorizationAndKeyBlocks() {
        val text = sanitizeSupportDiagnosticText("\"password\":\"two word secret\" token=value Authorization: Bearer abc.def \n-----BEGIN PRIVATE KEY-----\nkeymaterial\n-----END PRIVATE KEY-----")
        for (secret in listOf("two word secret", "value", "abc.def", "keymaterial")) assertFalse(text.contains(secret))
    }

    @Test fun retainsUsefulConnectionFailureAndTime() {
        val text = "[СОН] Экран включён в 22:24:01; TCP: истекло время ожидания (8 с)."
        assertEquals(text, sanitizeSupportDiagnosticText(text))
    }

    @Test fun hidesEncodedManagementFieldsFromLegacyServerReports() {
        val text = sanitizeSupportDiagnosticText("WDTT_LOCAL_PROXY_PASSWORD_B64=fixture-secret; WDTT_IMPORTED_WG_CONFIG_B64=fixture-key; WDTT_LOCAL_PROXY_ACTIVE=1")
        assertFalse(text.contains("fixture-secret"))
        assertFalse(text.contains("fixture-key"))
        assertTrue(text.contains("WDTT_LOCAL_PROXY_ACTIVE=1"))
    }

    @Test fun reportJournalIncludesAllSeveritiesAndCountersWithoutSecrets() {
        val report = supportJournalForReport(listOf(
            LogEntry("ready", "[VPN] готов", count = 4),
            LogEntry("retry", "token=fixture-token; повтор", severity = LogSeverity.Warning),
            LogEntry("error", "https://user:fixture-pass@example.org/private?key=value wdtt://private-profile", severity = LogSeverity.Error),
        ), loggingEnabled = true)
        assertTrue(report.contains("[Info] [VPN] готов (×4)"))
        assertTrue(report.contains("[Warning]"))
        assertTrue(report.contains("[Error]"))
        assertTrue(report.contains("порядок строк не является хронологией"))
        for (secret in listOf("fixture-token", "fixture-pass", "private-profile", "?key=value")) assertFalse(report.contains(secret))
    }

    @Test fun emptyOrDisabledJournalDoesNotClaimThereWasNoFailure() {
        val empty = supportJournalForReport(emptyList(), loggingEnabled = false)
        assertTrue(empty.contains("выключена"))
        assertTrue(empty.contains("Отсутствие записей не исключает сбой"))
        val retained = supportJournalForReport(listOf(LogEntry("error", "старое событие")), loggingEnabled = false)
        assertTrue(retained.contains("старое событие"))
    }

    @Test fun journalIsBoundedAfterRedactingWholeMultilineKey() {
        val key = "-----BEGIN PRIVATE KEY-----\n" + "fixture-key\n".repeat(4_000) + "-----END PRIVATE KEY-----"
        val report = supportJournalForReport(listOf(LogEntry("key", key)) +
            List(100) { LogEntry("row$it", "row$it " + "x".repeat(1_000)) }, true)
        assertFalse(report.contains("fixture-key"))
        assertTrue(report.contains("Журнал сокращён по размеру"))
        assertTrue(report.length < 33_000)
    }

    @Test fun diagnosticExportIncludesJournalButFirstLaunchDoesNot() {
        val report = DeviceCompatibilityReport(0L, emptyList(), supportJournal = "[Error] пример события", networkChecks = true)
        assertTrue(report.toPlainText().startsWith("Диагностика подключения TARVIS"))
        assertTrue(report.toPlainText().contains("Платформа: Android"))
        assertTrue(report.toPlainText().contains("[Error] пример события"))
        assertFalse(report.firstLaunchReport().toPlainText().contains("пример события"))
        val appReport = DeviceCompatibilityReport(0L, emptyList()).toPlainText()
        assertTrue(appReport.startsWith("Проверка устройства TARVIS"))
        assertFalse(appReport.contains("Журнал приложения"))
    }
}
