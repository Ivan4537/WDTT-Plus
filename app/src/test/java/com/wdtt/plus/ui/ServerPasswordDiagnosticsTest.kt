package com.wdtt.plus.ui

import com.wdtt.plus.DeviceCheckSeverity
import com.wdtt.plus.TunnelParams
import com.wdtt.plus.buildAdminRootStdinExecPlan
import java.io.File
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.util.concurrent.TimeUnit
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ServerPasswordDiagnosticsTest {
    private val secret = "  fixture-Привет-'\"\\\n\$(never_execute)`never_execute`  "
    private val connection = TunnelParams(
        peer = "vpn.example:56000", vkHashes = "fixture_hash", workersPerHash = 1,
        port = 9000, connectionPassword = secret,
    )

    private fun database(main: String = "other-owner", entry: JSONObject? = null): String =
        JSONObject().put("main_password", main).put("bot_token", "fixture-private-token")
            .put("passwords", JSONObject().apply { if (entry != null) put(secret, entry) }).toString()

    private fun <T> fixture(block: (File) -> T): T {
        val directory = Files.createTempDirectory("wdtt-password-diagnostic-").toFile()
        return try { block(directory) } finally { directory.deleteRecursively() }
    }

    private fun writeDatabase(directory: File, content: String): File = File(directory, "passwords.json").apply {
        writeText(content)
        Files.setPosixFilePermissions(toPath(), PosixFilePermissions.fromString("rw-------"))
    }

    private fun runCheck(file: File, password: String = secret, framed: Boolean = false): String {
        val command = serverPasswordDiagnosticCommand(file.path)
        val payload = serverPasswordDiagnosticPayload(password)
        val plan = if (framed) buildAdminRootStdinExecPlan(command, "fixture-sudo-secret", payload, "sh") else null
        val actualCommand = plan?.let { "id() { printf '0\\n'; };\n${it.command}" } ?: command
        assertFalse(actualCommand.contains(password))
        assertFalse(actualCommand.contains("fixture-sudo-secret"))
        val process = ProcessBuilder("sh", "-c", actualCommand).redirectErrorStream(true).start()
        process.outputStream.bufferedWriter().use { it.write(plan?.stdinPayload ?: payload) }
        if (!process.waitFor(5, TimeUnit.SECONDS)) {
            process.destroyForcibly()
            fail("password diagnostic fixture timed out")
        }
        val output = process.inputStream.bufferedReader().use { it.readText().trim() }
        assertEquals(output, 0, process.exitValue())
        assertFalse(output.contains(secret))
        assertFalse(output.contains("fixture-private-token"))
        return output
    }

    @Test fun comparesExactOwnerPasswordOverFramedStdinWithoutChangingDatabase() = fixture { directory ->
        val file = writeDatabase(directory, database(main = secret))
        val before = file.readBytes()
        assertEquals("WDTT_PASSWORD_CHECK=match_owner", runCheck(file, framed = true))
        assertArrayEquals(before, file.readBytes())
        assertEquals("rw-------", PosixFilePermissions.toString(Files.getPosixFilePermissions(file.toPath())))
        assertEquals("WDTT_PASSWORD_CHECK=mismatch", runCheck(file, secret.trim()))
    }

    @Test fun recognizesClientAccessAndRetainedExpiredRecords() = fixture { directory ->
        val future = System.currentTimeMillis() / 1000L + 86400
        val cases = listOf(
            JSONObject() to "match_client",
            JSONObject().put("expires_at", future) to "match_client",
            JSONObject().put("is_deactivated", true) to "disabled",
            JSONObject().put("expires_at", 1) to "expired",
            JSONObject().put("expires_at", 1).put("purge_after", future) to "expired",
            JSONObject().put("expires_at", 1).put("purge_after", 2) to "purged",
            JSONObject().put("expires_at", future).put("purge_after", 1) to "match_client",
            JSONObject().put("expires_at", 0).put("purge_after", 1) to "match_client",
            JSONObject().put("expires_at", -1) to "purged",
        )
        for ((entry, expected) in cases) {
            val file = writeDatabase(directory, database(entry = entry))
            assertEquals(expected, "WDTT_PASSWORD_CHECK=$expected", runCheck(file))
        }
    }

    @Test fun unknownAndNullClientRecordsDoNotMatch() = fixture { directory ->
        val file = writeDatabase(directory, database())
        assertEquals("WDTT_PASSWORD_CHECK=mismatch", runCheck(file))
        file.writeText(JSONObject(database()).put("passwords", JSONObject().put(secret, JSONObject.NULL)).toString())
        assertEquals("WDTT_PASSWORD_CHECK=mismatch", runCheck(file))
    }

    @Test fun malformedOrUnreadableDatabaseNeverClaimsPasswordMismatch() = fixture { directory ->
        val file = File(directory, "passwords.json")
        assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(file))
        val invalid = listOf(
            "{fixture-private-token", "[]", "{}",
            "{\"main_password\":\"a\",\"main_password\":\"b\"}",
            JSONObject(database()).put("passwords", "invalid").toString(),
            database(entry = JSONObject().put("expires_at", "bad")),
            database(entry = JSONObject().put("is_deactivated", 1)),
        )
        for (content in invalid) {
            writeDatabase(directory, content)
            assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(file))
        }
        writeDatabase(directory, database(main = secret))
        Files.setPosixFilePermissions(file.toPath(), PosixFilePermissions.fromString("rw-r--r--"))
        assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(file))
    }

    @Test fun rejectsSymlinksDirectoriesAndOversizedInput() = fixture { directory ->
        val file = writeDatabase(directory, database(main = secret))
        val link = File(directory, "link.json")
        Files.createSymbolicLink(link.toPath(), file.toPath())
        assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(link))
        assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(directory))
        assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(file, "x".repeat(70000)))
        file.writeText(" ".repeat(5000001))
        assertEquals("WDTT_PASSWORD_CHECK=unavailable", runCheck(file))
    }

    @Test fun presentationNeverEchoesCommandOutputOrSecrets() {
        val cases = mapOf(
            "match_owner" to "совпадает с базой", "match_client" to "совпадает с базой",
            "mismatch" to "не совпадает с базой", "disabled" to "запись отключена",
            "expired" to "срок доступа истёк", "purged" to "срок доступа истёк",
            "unavailable" to "не проверен", "python_unavailable" to "не проверен",
        )
        for ((code, status) in cases) {
            val item = serverPasswordDiagnosticItem("WDTT_PASSWORD_CHECK=$code", connection, "vpn.example", true)
            assertEquals(status, item.status)
            assertFalse(item.toString().contains(secret))
        }
        for (output in listOf(secret, "match_owner", "WDTT_PASSWORD_CHECK=match_owner\nerror: timeout", "")) {
            val item = serverPasswordDiagnosticItem(output, connection, "vpn.example", true)
            assertEquals("не проверен", item.status)
            assertEquals(DeviceCheckSeverity.Warning, item.severity)
            assertFalse(item.toString().contains(secret))
        }
    }

    @Test fun reportsScopeAndMissingSshWithoutClaimingEndToEndSuccess() {
        val match = serverPasswordDiagnosticItem("WDTT_PASSWORD_CHECK=match_client", connection, "vpn.example", true)
        assertEquals(DeviceCheckSeverity.Ok, match.severity)
        assertTrue(match.details.contains("Состояние ключей в памяти службы"))
        assertTrue(match.details.contains("не проверяются"))
        assertTrue(serverConnectionDiagnosticSummary(listOf(match)).details.contains("Пароль подключения: совпадает с базой"))
        val mismatch = serverPasswordDiagnosticItem("WDTT_PASSWORD_CHECK=mismatch", connection, "vpn.example", true)
        assertEquals(DeviceCheckSeverity.Error, mismatch.severity)
        assertTrue(serverConnectionDiagnosticSummary(listOf(mismatch)).recommendation.contains("Сначала устраните"))
        val differentServer = serverPasswordDiagnosticItem("WDTT_PASSWORD_CHECK=mismatch", connection, "other.example", true)
        assertEquals(DeviceCheckSeverity.Warning, differentServer.severity)
        assertTrue(differentServer.details.contains("Адрес туннеля отличается"))
        val relay = serverPasswordDiagnosticItem("WDTT_PASSWORD_CHECK=match_owner", connection, "vpn.example", false)
        assertEquals("не проверен", relay.status)
        assertTrue(relay.details.contains("прямой SSH"))
        assertEquals("не проверен", serverPasswordDiagnosticItem("", null, "vpn.example", true).status)
    }
}
