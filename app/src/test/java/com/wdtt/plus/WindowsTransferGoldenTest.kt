package com.wdtt.plus

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.io.File

/** Синтетический общий корпус: файлы созданы настоящими кодеками Kotlin и C#. */
class WindowsTransferGoldenTest {
    @Test fun androidReadsCompleteServerBackupExportedByWindows() {
        val item = corpus().getJSONObject("storedBackupWindows")
        val password = item.getString("password").toCharArray()
        try {
            val plain = WdttTransferCodec.decryptServerBackup(item.getJSONObject("envelope").toString(), password)
            assertEquals(item.getString("plaintext"), plain)
            val backup = com.wdtt.plus.ui.parseBackupFile(plain)
            assertEquals(4, backup.formatVersion)
            assertTrue(backup.integrityVerified)
            assertTrue(backup.hasWgKeys)
            assertEquals(1, backup.passwordCount)
            assertEquals(2, backup.deviceCount)
            assertEquals("vpn.example.org", backup.sourceHost)
            assertEquals("synthetic-owner-value", backup.mainPassword)
            assertEquals("WDTT_OUTBOUND_MODE=direct\n", backup.outboundProfileEnv)
            assertEquals(24, JSONObject(requireNotNull(backup.backupPolicyJson)).getInt("interval_hours"))
        } finally { password.fill('\u0000') }
    }

    private fun corpus(): JSONObject {
        val source = generateSequence(File(requireNotNull(System.getProperty("user.dir")))) { it.parentFile }
            .map { File(it, "windows/contracts/transfers-v1.json") }.firstOrNull { it.isFile }
            ?: error("Shared Android/Windows transfer corpus missing")
        return JSONObject(source.readText())
    }

    @Test fun androidDecryptsAndroidAndWindowsFiles() {
        val cases = corpus().getJSONArray("encrypted")
        assertEquals(4, cases.length())
        repeat(cases.length()) { index ->
            val item = cases.getJSONObject(index)
            val envelope = item.getJSONObject("envelope").toString()
            val password = item.getString("password").toCharArray()
            val plain = if (item.getString("kind") == "admin-settings") WdttTransferCodec.decryptAdminSettings(envelope, password)
                else WdttTransferCodec.decryptServerBackup(envelope, password)
            assertEquals(item.getString("origin"), item.getString("plaintext"), plain)
            password.fill('\u0000')
        }
    }

    @Test fun androidReadsClientRecordsFromBothPlatforms() {
        val cases = corpus().getJSONArray("clients")
        assertEquals(2, cases.length())
        repeat(cases.length()) { index ->
            val document = cases.getJSONObject(index).getJSONObject("document")
            val value = ClientTransferCodec.decode(document.toString())
            assertEquals(document.getString("password"), value.password)
            assertEquals(document.getString("label"), value.label)
            assertEquals(document.getString("vk_hash"), value.vkHash)
            assertEquals(document.getLong("expires_at"), value.expiresAt)
            assertEquals(document.getLong("created_at"), value.createdAt)
            assertEquals(document.getBoolean("deactivated"), value.deactivated)
        }
    }

    @Test fun androidParsesWindowsExportWithEscapedPasswordAndName() {
        val item = corpus().getJSONObject("exportedLink")
        val parsed = requireNotNull(WdttDeepLink.parse(item.getString("input")))
        assertEquals(item.getString("host"), parsed.host)
        assertEquals(item.getString("password"), parsed.password)
        assertEquals(item.getString("hashes"), parsed.hashes)
        assertEquals(item.getString("name"), parsed.profileName)
        assertEquals(item.getInt("dtls"), parsed.dtlsPort)
        assertEquals(item.getInt("wg"), parsed.wgPort)
        assertEquals(item.getInt("local"), parsed.localPort)
        assertEquals(item.getInt("maxWorkers"), parsed.maxWorkers)
    }
}
