package com.wdtt.plus.ui

import java.io.File
import java.nio.file.Files
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class DeployInstallSettingsTest {
    private fun database() = JSONObject()
        .put("main_password", "owner-password")
        .put("admin_id", "123456789").put("bot_token", "123456789:old_fixture_token")
        .put("dns", "9.9.9.9").put("default_ports", "56100,56101,9100")
        .put("passwords", JSONObject()).put("devices", JSONObject())
        .put("future_field", JSONObject().put("keep", true))

    @Test fun `preserving update replaces selected bot settings without dropping database fields`() {
        val before = database()
        val updated = mergeDeployInstallSettings(before.toString(), "owner-password", "987654321", "987654321:new_fixture_token", "1.1.1.1", "56200,56201,9200")
        val after = JSONObject(updated)
        assertEquals("987654321", after.getString("admin_id"))
        assertEquals("987654321:new_fixture_token", after.getString("bot_token"))
        assertTrue(after.getJSONObject("future_field").getBoolean("keep"))
        assertEquals(before.getString("main_password"), after.getString("main_password"))
        validatePreservedServerState(before.toString(), updated)
        validateAppliedDeployInstallSettings(updated, updated)
    }

    @Test fun `empty local values never erase existing server settings`() {
        val before = database()
        val after = JSONObject(mergeDeployInstallSettings(before.toString(), "", "", "", "", ""))
        listOf("main_password", "admin_id", "bot_token", "dns", "default_ports").forEach {
            assertEquals(it, before.getString(it), after.getString(it))
        }
    }

    @Test fun `fresh install writes optional bot and both empty collections`() {
        val after = JSONObject(mergeDeployInstallSettings(null, "owner-password", "123456789", "123456789:fixture_token", "1.1.1.1", "56000,56001,9000"))
        assertEquals("123456789:fixture_token", after.getString("bot_token"))
        assertEquals(0, after.getJSONObject("passwords").length())
        assertEquals(0, after.getJSONObject("devices").length())
    }

    @Test fun `only explicit disable clears bot and preserves all other server data`() {
        val before = database()
            .put("passwords", JSONObject().put("client", JSONObject().put("down_bytes", 123).put("expires_at", 123456)))
            .put("devices", JSONObject().put("device", JSONObject().put("ip", "10.66.66.2")))
        val disabled = mergeDeployInstallSettings(before.toString(), "", "", "", "", "", disableBot = true)
        val after = JSONObject(disabled)
        assertEquals("", after.getString("admin_id"))
        assertEquals("", after.getString("bot_token"))
        before.keys().forEach { field ->
            if (field !in setOf("admin_id", "bot_token")) assertEquals(field, before.get(field).toString(), after.get(field).toString())
        }
        validatePreservedServerState(before.toString(), disabled)
        validateAppliedDeployInstallSettings(disabled, disabled)
        val reenabled = JSONObject(mergeDeployInstallSettings(disabled, "", "987", "987:new_fixture", "", ""))
        assertEquals("987:new_fixture", reenabled.getString("bot_token"))
        assertNotNull(deployBotSettingsIssue("987", "987:fixture", disableBot = true))
    }

    @Test fun `partial or malformed bot settings fail without revealing the token`() {
        for ((admin, token) in listOf("" to "123:fixture", "1" to "", "0" to "123:fixture", "abc" to "123:fixture", "1" to "invalid_secret_fixture")) {
            val error = runCatching { mergeDeployInstallSettings(database().toString(), "owner-password", admin, token, "1.1.1.1", "56000,56001,9000") }.exceptionOrNull()
            assertNotNull(error)
            if (token.isNotEmpty()) assertFalse(error!!.message.orEmpty().contains(token))
        }
    }

    @Test fun `verification rejects a bot setting silently ignored by the server`() {
        val expected = database()
        val stale = JSONObject(expected.toString()).put("bot_token", "123456789:different_fixture")
        val error = runCatching { validateAppliedDeployInstallSettings(expected.toString(), stale.toString()) }.exceptionOrNull()
        assertNotNull(error)
        assertFalse(error!!.message.orEmpty().contains("different_fixture"))
    }

    @Test fun `empty bot overrides during merge import retain configured server values`() {
        val source = database().put("admin_id", "").put("bot_token", "")
        val target = database()
        val after = JSONObject(prepareServerDatabaseForTarget(source.toString(), target.toString(), true,
            "56100,56101,9100", "9.9.9.9", "server.example", "", "", ""))
        assertEquals(target.getString("admin_id"), after.getString("admin_id"))
        assertEquals(target.getString("bot_token"), after.getString("bot_token"))
    }

    @Test fun `update does not silently rotate an existing owner password`() {
        assertTrue(runCatching {
            mergeDeployInstallSettings(database().toString(), "different-owner-password", "", "", "", "")
        }.isFailure)
    }

    @Test fun `preserved service changes only requested ports and keeps administrator settings`() {
        val script = sequenceOf(File("app/src/main/assets/deploy.sh"), File("src/main/assets/deploy.sh")).first(File::isFile).readText()
        val python = script.substringAfter("<<'WDTT_SAFE_UNIT'\n").substringBefore("\nWDTT_SAFE_UNIT")
        val folder = Files.createTempDirectory("wdtt-unit-settings-").toFile()
        try {
            val original = "# Managed by WDTT Plus Android deploy\n[Service]\nExecStart=/usr/local/bin/wdtt-server -listen 127.0.0.1:56000 -wg-port 56001 -config-dir /etc/wdtt -max-handshakes 17 -manage-input\nRestartSec=9\nEnvironment=OPERATOR_SETTING=retained\n"
            val unit = File(folder, "unit").apply { writeText(original) }
            val output = File(folder, "new")
            fun transform(apply: String): Int {
                val process = ProcessBuilder("python3", "-", unit.path, output.path, "", "", apply, "56200", "56201")
                    .redirectErrorStream(true).start()
                process.outputStream.bufferedWriter().use { it.write(python) }
                val log = process.inputStream.bufferedReader().readText()
                val code = process.waitFor()
                assertEquals(log, 0, code)
                return code
            }
            transform("0")
            assertEquals(original, output.readText())
            transform("1")
            assertEquals(original.replace("127.0.0.1:56000", "127.0.0.1:56200").replace("-wg-port 56001", "-wg-port 56201"), output.readText())
        } finally { folder.deleteRecursively() }
    }
}
