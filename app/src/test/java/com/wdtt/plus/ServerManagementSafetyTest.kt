package com.wdtt.plus

import com.wdtt.plus.ui.SERVER_UPDATE_TARGET_VERSION
import java.io.File
import java.nio.file.Files
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerManagementSafetyTest {
    private fun run(script: String): Pair<Int, String> {
        val process = ProcessBuilder("bash", "-c", script).redirectErrorStream(true).start()
        assertTrue("shell test timed out", process.waitFor(15, TimeUnit.SECONDS))
        return process.exitValue() to process.inputStream.bufferedReader().readText()
    }
    @Test fun `restart recognizes shared lock and pending app or manual transactions`() {
        val root = Files.createTempDirectory("wdtt-management-").toFile()
        try {
            val lock = File(root,"lock"); val app = File(root,"app"); val manual = File(root,"manual")
            val event = File(root,"restarted")
            val prefix = "systemctl() { touch '${event.path}'; }\n"
            val guard = serverManagementRestartScript(lock.path,app.path,manual.path)
            assertEquals(0,run(prefix + guard).first); assertTrue(event.delete())
            for (pending in listOf(app,manual)) {
                pending.mkdir()
                val result=run(prefix+guard)
                assertEquals(result.second,75,result.first); assertFalse(event.exists()); pending.delete()
            }
            val held=run(prefix+"exec 8<'${lock.path}'; flock -n 8\n"+guard)
            assertEquals(75,held.first); assertFalse(event.exists())
        } finally { root.deleteRecursively() }
    }
    @Test fun `outbound mutation scripts share deployment guard while inspections remain read only`() {
        val script = "echo synthetic-operation\n"
        assertEquals(script, guardServerScript(script, safeReadOnly = true))
        val guarded = guardServerScript(script, safeReadOnly = false)
        assertTrue(guarded.contains("wdtt-plus-update.lock"))
        assertTrue(guarded.contains("WDTT_ERROR=operation_in_progress"))
        assertTrue(guarded.indexOf("flock -n 9") < guarded.indexOf("synthetic-operation"))
        assertTrue(guarded.endsWith(script))
    }

    @Test fun `Android preserve update keeps service configuration keys and all files from Windows or handoff`() {
        val root=Files.createTempDirectory("wdtt-preserve-script-").toFile()
        try {
            val config=File(root,"etc/wdtt").apply { mkdirs() }
            File(root,"usr/local/bin").mkdirs(); File(root,"etc/systemd/system").mkdirs()
            val database=File(config,"passwords.json").apply { writeText("{\"main_password\":\"synthetic-owner\",\"passwords\":{},\"devices\":{},\"dns\":\"9.9.9.9\"}") }
            val keys=File(config,"wg-keys.dat").apply { writeText("synthetic-keys") }
            File(config,"operator.conf").writeText("synthetic-preserved-config")
            for(file in config.listFiles()!!) file.setReadable(false,false).also { file.setReadable(true,true); file.setWritable(false,false); file.setWritable(true,true) }
            val binary=File(root,"usr/local/bin/wdtt-server").apply { writeText("#!/bin/sh\necho 19\n"); setExecutable(true) }
            val stage=File(root,"staged-server").apply { writeText("#!/bin/sh\necho $SERVER_UPDATE_TARGET_VERSION\n"); setExecutable(true) }
            val unit=File(root,"etc/systemd/system/wdtt.service")
            val original="""
                # Managed by WDTT Plus Android deploy
                # WDTT deploy compatibility: 1
                [Service]
                ExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt -max-workers-per-access 27 -max-client-mbps 8
                # operator custom unit: wdtt0
                LimitNOFILE=12345
            """.trimIndent()+"\n"
            val expectedUnit = original.replace("/usr/local/bin",File(root,"usr/local/bin").path).replace("/etc/wdtt",config.path)
            unit.writeText(expectedUnit)
            val source=File("src/main/assets/deploy.sh").takeIf { it.exists() } ?: File("app/src/main/assets/deploy.sh")
            val script=source.readText().removeSuffix("main \"$@\"\n")
                .replace("/etc/wdtt",config.path)
                .replace("/etc/systemd/system",File(root,"etc/systemd/system").path)
                .replace("/usr/local/bin",File(root,"usr/local/bin").path)
                .replace("/var/lib/wdtt-server-installer",File(root,"manual").path)
                .replace("/var/log/wdtt-install.log",File(root,"install.log").path)
            val before=config.listFiles()!!.associate { it.name to it.readText() }
            val serviceCalls=File(root,"service-calls")
            val command="export WDTT_INSTALL_MODE=preserve WDTT_PRESERVE_DATA=1 WDTT_START_SERVICE=0 WDTT_STAGED_SERVER='${stage.path}'\n"+script+"\n"+"""
                check_root() { :; }
                detect_os() { echo 'unexpected system reconfiguration'; exit 89; }
                systemctl() {
                    printf '%s\n' "${'$'}*" >> '${serviceCalls.path}'
                    case "${'$'}1" in daemon-reload) return 0;; is-active) return 1;; *) echo 'unexpected service mutation'; exit 88;; esac
                }
                main install
            """.trimIndent()
            val result=run(command)
            assertEquals(result.second,0,result.first)
            assertTrue(result.second.contains("WDTT_INSTALL_SERVICE=inactive"))
            val migratedUnit=expectedUnit.replace(" -max-client-mbps 8\n", " -max-client-mbps 8 -manage-input\n")
            assertEquals(migratedUnit,unit.readText())
            assertEquals(listOf("daemon-reload", "is-active --quiet wdtt"),serviceCalls.readLines())
            assertEquals(before,config.listFiles()!!.associate { it.name to it.readText() })
            assertTrue(binary.readText().contains("echo $SERVER_UPDATE_TARGET_VERSION")); assertEquals("synthetic-keys",keys.readText()); assertTrue(database.exists())
        } finally { root.deleteRecursively() }
    }
}
