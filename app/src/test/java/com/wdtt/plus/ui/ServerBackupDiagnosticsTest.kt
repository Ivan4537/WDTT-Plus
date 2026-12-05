package com.wdtt.plus.ui

import java.nio.file.Files
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerBackupDiagnosticsTest {
    @Test fun sshMetadataProbeDoesNotCreateLayoutOrEmitRawError() {
        val root = Files.createTempDirectory("wdtt-backup-diagnostic").toFile()
        try {
            val config = root.resolve("etc/wdtt").apply { mkdirs() }
            val backups = root.resolve("var/lib/wdtt-server-installer/backups/user")
            val script = "wdtt_diag_cmd() { command -v \"${'$'}1\" >/dev/null 2>&1; }\n" +
                "wdtt_diag_emit() { printf '%s|%s|%s|%s\\n' \"${'$'}1\" \"${'$'}2\" \"${'$'}3\" \"${'$'}4\"; }\n" +
                serverBackupMetadataDiagnosticsScript(root.path)
            fun inspect(): String {
                val process = ProcessBuilder("sh", "-c", script).redirectErrorStream(true).start()
                assertTrue(process.waitFor(5, TimeUnit.SECONDS))
                val output = process.inputStream.bufferedReader().readText()
                assertEquals(output, 0, process.exitValue())
                return output
            }
            assertTrue(inspect().contains("Каталог копий отсутствует"))
            assertFalse(backups.exists())
            config.resolve("backup-policy.json").writeText("""{"enabled":true,"interval_hours":24,"retention_count":14}""")
            backups.resolve("snapshots").mkdirs()
            backups.resolve("state.json").writeText("""{"last_success_at":1700000000,"last_error":"password=fixture-secret"}""")
            backups.resolve("snapshots/20261006T120000Z-123456abcdef.wdtt-snapshot").writeText("fixture-key")
            val output = inspect()
            assertTrue(output.contains("найдено файлов=1"))
            assertTrue(output.contains("число исправных копий не проверяются"))
            assertFalse(output.contains("fixture-"))
        } finally { root.deleteRecursively() }
    }
}
