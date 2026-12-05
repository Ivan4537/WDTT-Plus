package com.wdtt.plus.ui

import com.wdtt.plus.DeviceCheckItem
import java.io.File
import java.nio.file.Files
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerInstallationDiagnosticsTest {
    private fun inspect(android: Boolean = false, standalone: Boolean = false, version: String = "20", invalidExit: Boolean = false): String {
        val root = Files.createTempDirectory("wdtt-diagnostic-").toFile()
        try {
            val unit = File(root, "etc/systemd/system/wdtt.service").apply { parentFile?.mkdirs() }
            unit.writeText(buildString {
                if (android) appendLine("# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1")
                if (standalone) appendLine("# Managed by WDTT Plus standalone server installer")
                appendLine("ExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt -interface wdtt0")
            })
            if (standalone) File(root, "var/lib/wdtt-server-installer/ownership").apply {
                parentFile?.mkdirs(); writeText("Managed by WDTT Plus standalone server installer\ninstaller_version=0.20.3\n")
            }
            File(root, "etc/wdtt").mkdirs()
            File(root, "etc/wdtt/passwords.json").writeText("fixture")
            File(root, "etc/wdtt/wg-keys.dat").writeText("fixture")
            File(root, "usr/local/bin/wdtt-server").apply {
                parentFile?.mkdirs()
                writeText("#!/bin/sh\nprintf '%s\\n' ${shellQuote(version)}\nexit ${if (invalidExit) 1 else 0}\n")
                setExecutable(true)
            }
            val script = "wdtt_diag_emit() { printf '%s|%s|%s\\n' \"${'$'}1\" \"${'$'}2\" \"${'$'}3\"; }\n" + serverInstallationDiagnosticsScript(root.path)
            val process = ProcessBuilder("sh", "-c", script).redirectErrorStream(true).start()
            assertTrue("inspection timed out", process.waitFor(8, TimeUnit.SECONDS))
            val output = process.inputStream.bufferedReader().readText()
            assertEquals(output, 0, process.exitValue())
            return output
        } finally { root.deleteRecursively() }
    }

    @Test fun readsBinaryVersionForBothRecognizedInstallationTypes() {
        assertTrue(inspect(android = true).contains("Тип установки|Android Deploy"))
        val standalone = inspect(standalone = true, version = "19")
        assertTrue(standalone.contains("Тип установки|server-installer"))
        assertTrue(standalone.contains("Версия wdtt-server|19"))
        assertTrue(standalone.contains("Версия server-installer|0.20.3"))
    }

    @Test fun unknownAndConflictingOwnersDoNotExecuteUnconfirmedBinary() {
        for (output in listOf(inspect(version = "99"), inspect(android = true, standalone = true, version = "99"))) {
            assertTrue(output.contains("Тип установки|не определён"))
            assertTrue(output.contains("Версия wdtt-server|не определена"))
            assertFalse(output.contains("99"))
        }
    }

    @Test fun failedOrMalformedVersionIsNotReportedAsKnown() {
        for (version in listOf("20\nprivate-value", "20|private-value", "private-value")) {
            val output = inspect(standalone = true, version = version)
            assertTrue(output.contains("Версия wdtt-server|не определена"))
            assertFalse(output.contains("private-value"))
        }
        assertTrue(inspect(standalone = true, invalidExit = true).contains("Версия wdtt-server|не определена"))
    }

    @Test fun legacyRelayReportExplicitlyMarksUnavailableIdentity() {
        val item = DeviceCheckItem("WDTT сервер", "активен", "fixture")
        val expanded = withServerIdentityDiagnostics(listOf(item))
        assertEquals(3, expanded.size)
        assertEquals("не определена", expanded.single { it.title == "Версия wdtt-server" }.status)
        assertEquals(expanded, withServerIdentityDiagnostics(expanded))
    }

    @Test fun expandedDiagnosticScriptRemainsValidForPosixShell() {
        val process = ProcessBuilder("sh", "-n").redirectErrorStream(true).start()
        process.outputStream.bufferedWriter().use { it.write(serverDiagnosticsScript()) }
        assertTrue(process.waitFor(5, TimeUnit.SECONDS))
        val output = process.inputStream.bufferedReader().readText()
        assertEquals(output, 0, process.exitValue())
    }
}
