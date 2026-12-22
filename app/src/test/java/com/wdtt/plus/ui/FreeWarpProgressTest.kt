package com.wdtt.plus.ui

import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class FreeWarpProgressTest {
    private val profile = """
        [Interface]
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Address = 172.16.0.2/32, 2606:4700::1234/128
        [Peer]
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = 162.159.192.1:2408
    """.trimIndent() + "\n"

    private fun mock(root: File, name: String, body: String) = File(root, name).apply {
        parentFile?.mkdirs()
        writeText("#!/bin/sh\n" + body.trimIndent() + "\n")
        assertTrue(setExecutable(true))
    }

    /** Execute the complete generated installer with managed paths and all networking isolated. */
    private fun installer(root: File, disabled: String, rejected: String, failure: Boolean = false, extra: Map<String, String> = emptyMap(), check: Boolean? = null): Pair<Int, String> {
        File(root, "net/wdtt0").mkdirs()
        val source = File(root, "source.conf").apply { writeText(profile) }
        val prelude = """
            set -eu
            umask 077
            WDTT_IFACE=wdtt0
            WDTT_WG_IFACE=wg-wdtt-exit
            WDTT_SUBNET=10.66.66.0/24
            WDTT_TABLE=100
            WDTT_WG_OWNER_FILE=/etc/wdtt-plus/wg-exit/owner
            WDTT_WG_CONFIG_OWNER_FILE=/etc/wdtt-plus/wg-exit/config-owner
            wdtt_install_wireguard_tools() { :; }
            wdtt_clear_external_out() { echo clear-external >>"${'$'}MOCK_CALLS"; }
            wdtt_clear_wireguard_out() { echo clear-wireguard >>"${'$'}MOCK_CALLS"; }
            wdtt_write_mode() {
              printf '%s\n' "${'$'}1" >"${'$'}MOCK_MODE"
              printf '{"outboundMode":"%s"}\n' "${'$'}1" >"${'$'}MOCK_OUTBOUND"
            }
            wdtt_test_source() { echo 10.66.66.1; }
            wdtt_routed_https() { echo "warp=${'$'}{MOCK_WARP_STATE:-on}"; }
            wdtt_routed_public_ip() { echo 203.0.113.12; }
        """.trimIndent()
        val sourceScript = (check?.let(::buildFreeWarpCheckScript) ?: buildFreeWarpInstallScript()).let {
            if (extra["MOCK_FORCE_TUNE_FAILURE"] == "1") it.replace(
                freeWarpAutoTuneScript(), freeWarpAutoTuneScript() + "\nwdtt_warp_autotune() { WARP_LAST_REASON=trace_empty; return 1; }\n"
            ) else it
        }
        val script = sourceScript.replace(outboundShellPrelude(), prelude)
            .replace("/tmp/wdtt-", "${root.absolutePath}/log-")
            .replace("/etc/", "${root.absolutePath}/etc/")
            .replace("/usr/local/", "${root.absolutePath}/usr/local/")
            .replace("/sys/class/net/", "${root.absolutePath}/net/")
        assertFalse("The real host prelude must never run in this fixture", "apt-get" in script)
        File(root, "etc/wdtt-plus/wg-exit").mkdirs()
        File(root, "etc/wdtt").mkdirs()
        File(root, "etc/systemd/system").mkdirs()
        mock(root, "usr/local/bin/wgcf", """
            printf 'wgcf:%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
            case "${'$'}1" in
              register) echo '--accept-tos --name --model'; exit 0;;
              generate) echo '--profile --keepalive'; exit 0;;
              status) exit 0;;
            esac
            [ "${'$'}1" = --config ] || exit 99
            account="${'$'}2"; shift 2
            case "${'$'}1" in
              register)
                echo mock-account >"${'$'}account"
                [ "${'$'}{MOCK_REGISTER_PARTIAL:-0}" != 1 ] || exit 2;;
              generate)
                [ "${'$'}{MOCK_GENERATE_FAILURE:-0}" != 1 ] || {
                  echo 'i/o timeout; PrivateKey = never-print-secret'; exit 2;
                }
                cp "${'$'}MOCK_SOURCE" "${'$'}3"
                [ "${'$'}{MOCK_INVALID_PROFILE:-0}" != 1 ] || echo 'PostUp = unsafe' >>"${'$'}3";;
              status) echo '403 Forbidden'; exit 2;;
              *) exit 99;;
            esac
        """)
        mock(root, "curl", "exit 1")
        mock(root, "getent", "exit 1")
        mock(root, "sleep", "exit 0")
        mock(root, "sysctl", "echo \"${'$'}MOCK_DISABLED\"")
        mock(root, "ip", """
            case "${'$'}*" in
              '-4 route show dev wdtt0 scope link') echo 10.66.66.0/24;;
              'rule del '*) exit 1;;
            esac
        """)
        mock(root, "iptables", """
            case " ${'$'}* " in *' -D '*|*' -C '*) exit 1;; esac
            exit 0
        """)
        mock(root, "wg", """
            case "${'$'}*" in *latest-handshakes*) printf 'peer\t1800000000\n';; esac
            exit 0
        """)
        mock(root, "wg-quick", """
            [ "${'$'}1" = up ] || exit 0
            [ "${'$'}MOCK_FAILURE" != 1 ] || { echo 'RTNETLINK answers: Permission denied'; exit 2; }
            if [ "${'$'}MOCK_REJECTED" = 1 ] && grep -Eq '^Address[[:space:]]*=.*:' "${'$'}MOCK_PROFILE"; then
              echo 'Error: ipv6: IPv6 is disabled on this device.'
              exit 2
            fi
        """)
        mock(root, "journalctl", "echo 'RTNETLINK answers: Permission denied'")
        mock(root, "systemctl", """
            printf 'systemctl:%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
            case "${'$'}*" in
              'enable --now wdtt-wg-exit.service'|'restart wdtt-wg-exit.service') sh "${'$'}MOCK_UP";;
              'enable --now wdtt-warp-watchdog.timer') [ "${'$'}{MOCK_TIMER_FAILURE:-0}" != 1 ];;
              'is-active --quiet wdtt-warp-watchdog.timer') [ "${'$'}{MOCK_TIMER_ACTIVE:-1}" = 1 ];;
              'show '*) echo 0123456789abcdef0123456789abcdef;;
              *) exit 0;;
            esac
        """)
        val process = ProcessBuilder("bash", "-c", script).apply {
            environment().putAll(mapOf(
                "PATH" to root.absolutePath + File.pathSeparator + System.getenv("PATH"),
                "MOCK_SOURCE" to source.absolutePath,
                "MOCK_CALLS" to File(root, "calls").absolutePath,
                "MOCK_DISABLED" to disabled,
                "MOCK_REJECTED" to rejected,
                "MOCK_FAILURE" to if (failure) "1" else "0",
                "MOCK_MODE" to File(root, "mode").absolutePath,
                "MOCK_OUTBOUND" to File(root, "etc/wdtt/outbound.json").absolutePath,
                "MOCK_PROFILE" to File(root, "etc/wireguard/wg-wdtt-exit.conf").absolutePath,
                "MOCK_UP" to File(root, "usr/local/lib/wdtt/wg-exit-up").absolutePath,
            ) + extra)
        }.redirectErrorStream(true).start()
        val output = process.inputStream.bufferedReader().use { it.readText() }
        return process.waitFor() to output
    }

    @Test
    fun completeActivation_reportsChosenFamilyAndFallbackWithoutPrematureSuccessOrBackwardsProgress() {
        for ((disabled, rejected) in listOf("0" to "0", "1" to "1", "0" to "1", "unknown" to "0")) {
            val root = Files.createTempDirectory("warp-progress-install-").toFile()
            try {
                if (disabled == "0" && rejected == "0") {
                    File(root, "etc/wireguard/wg-wdtt-exit.conf").apply {
                        parentFile?.mkdirs()
                        writeText(profile.replace(", 2606:4700::1234/128", "").replace(", ::/0", ""))
                    }
                }
                val (status, output) = installer(root, disabled, rejected)
                assertEquals(output, 0, status)
                val progress = output.lines().filter { it.startsWith("WDTT_PROGRESS|") }
                val values = progress.map { it.split('|')[1].toFloat() }
                assertTrue(output, values.zipWithNext().all { (before, after) -> after >= before })
                assertEquals(output, 1, values.count { it == 1f })
                assertTrue(progress.last().contains("Выход через Cloudflare подтверждён"))
                assertTrue(output.indexOf("Проверяю HTTPS через WARP") < output.indexOf("WDTT_PROGRESS|1.0|"))
                assertTrue("Определяю доступность IPv6" in output)
                val summary = outboundResultSummary(output)
                assertTrue(summary, "Бесплатный WARP включён" in summary)
                assertTrue(summary, if (rejected == "1") "Профиль WARP: IPv4;" in summary else "Профиль WARP: IPv4 + IPv6" in summary)
                if (disabled == "1") assertTrue("IPv6 отключён для новых интерфейсов VPS. Запускаю WARP с IPv4" in output)
                if (disabled == "unknown") assertTrue("Доступность IPv6 заранее не определена" in output)
                if (disabled == "0" && rejected == "0") assertTrue("Восстанавливаю профиль WARP с IPv4 и IPv6" in output)
                if (disabled == "0" && rejected == "1") assertTrue("Автоматически продолжаю включение WARP с IPv4" in output)
                assertFalse(output, "WDTT_ERROR=" in output)
            } finally {
                root.deleteRecursively()
            }
        }
    }

    @Test
    fun failedActivation_reportsCleanupAndDiagnosticsWithoutSuccessfulCompletion() {
        val root = Files.createTempDirectory("warp-progress-failed-").toFile()
        try {
            val (status, output) = installer(root, "0", "0", failure = true)
            assertEquals(output, 3, status)
            assertTrue("Разбираю причину и очищаю частичные настройки" in output)
            assertTrue("WDTT_ERROR=wireguard_exit_service_inactive" in output)
            assertFalse(output, "WDTT_PROGRESS|1.0|" in output)
            assertFalse(output, "Бесплатный WARP включён" in output)
            assertEquals("direct", File(root, "mode").readText().trim())
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun repair_reusesSavedRegistrationDespiteUnavailableStatusEndpoint() {
        val root = Files.createTempDirectory("warp-repair-account-").toFile()
        try {
            val account = File(root, "etc/wdtt-plus/warp/wgcf-account.toml").apply {
                parentFile?.mkdirs(); writeText("existing-account\n")
            }
            val (status, output) = installer(root, "0", "0")
            assertEquals(output, 0, status)
            assertEquals("existing-account\n", account.readText())
            val calls = File(root, "calls").readLines()
            assertFalse(calls.any { it.startsWith("wgcf:--config") && (" register " in it || it.endsWith(" status")) })
            assertTrue(calls.any { it.startsWith("wgcf:--config") && "generate --profile" in it && "--keepalive=25" in it })
            assertFalse(account.parentFile!!.listFiles().orEmpty().any { ".invalid-" in it.name || it.name.startsWith("install.") })
        } finally { root.deleteRecursively() }
    }

    @Test
    fun generationFailureOrUnsafeProfile_preservesPreviousAccountAndAllProfiles() {
        for (error in listOf("MOCK_GENERATE_FAILURE", "MOCK_INVALID_PROFILE")) {
            val root = Files.createTempDirectory("warp-generate-failure-").toFile()
            try {
                val paths = listOf("etc/wdtt-plus/warp/wgcf-account.toml", "etc/wdtt-plus/warp/wgcf-profile.raw.conf",
                    "etc/wdtt-plus/warp/wgcf-profile.conf", "etc/wireguard/wg-wdtt-exit.conf", "etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf")
                paths.forEach { File(root, it).apply { parentFile?.mkdirs(); writeText("preserved:$it\n") } }
                val (status, output) = installer(root, "0", "0", extra = mapOf(error to "1"))
                assertEquals(output, 3, status)
                paths.forEach { assertEquals("preserved:$it\n", File(root, it).readText()) }
                assertFalse(File(root, "calls").readLines().any { it.startsWith("clear-") })
                assertFalse("never-print-secret" in output)
                assertFalse("WDTT_PROGRESS|1.0|" in output)
                assertTrue("WDTT_ERROR=warp_profile_" in output)
                assertFalse(File(root, "etc/wdtt-plus/warp").listFiles().orEmpty().any { it.name.startsWith("install.") })
            } finally { root.deleteRecursively() }
        }
    }

    @Test
    fun partiallySuccessfulRegistration_isNotRepeatedAndCompletesTheSameInstall() {
        val root = Files.createTempDirectory("warp-register-partial-").toFile()
        try {
            val (status, output) = installer(root, "0", "0", extra = mapOf("MOCK_REGISTER_PARTIAL" to "1"))
            assertEquals(output, 0, status)
            val calls = File(root, "calls").readLines()
            assertEquals(1, calls.count { it.startsWith("wgcf:--config") && " register " in it })
            assertFalse(calls.any { it.startsWith("wgcf:--config") && it.endsWith(" status") })
            assertTrue("без повторной регистрации" in output)
        } finally { root.deleteRecursively() }
    }

    @Test
    fun failedTrafficCheckOrWatchdogEnable_rollsBackWithoutReportingSuccess() {
        for (extra in listOf(mapOf("MOCK_WARP_STATE" to "off"), mapOf("MOCK_TIMER_FAILURE" to "1"))) {
            val root = Files.createTempDirectory("warp-rollback-").toFile()
            try {
                val (status, output) = installer(root, "0", "0", extra = extra)
                assertEquals(output, 3, status)
                assertEquals("direct", File(root, "mode").readText().trim())
                assertTrue(File(root, "calls").readLines().any { it == "clear-wireguard" })
                assertFalse("WDTT_PROGRESS|1.0|" in output)
                assertTrue(File(root, "etc/wdtt-plus/warp/wgcf-account.toml").isFile)
                assertFalse(File(root, "etc/wdtt-plus/warp").listFiles().orEmpty().any { it.name.startsWith("install.") })
            } finally { root.deleteRecursively() }
        }
    }

    @Test
    fun check_doesNotDownloadUpdateRegisterOrRewriteProfiles() {
        val root = Files.createTempDirectory("warp-check-existing-").toFile()
        try {
            assertEquals(0, installer(root, "0", "0").first)
            val paths = listOf("etc/wdtt-plus/warp/wgcf-account.toml", "etc/wdtt-plus/warp/wgcf-profile.raw.conf", "etc/wireguard/wg-wdtt-exit.conf")
            val before = paths.associateWith { File(root, it).readText() }
            File(root, "calls").writeText("")
            val (status, output) = installer(root, "0", "0", check = false)
            assertEquals(output, 0, status)
            before.forEach { (path, text) -> assertEquals(text, File(root, path).readText()) }
            assertFalse(File(root, "calls").readLines().any { it.startsWith("wgcf:") || it.contains("systemctl:restart") })
            assertTrue("Проверка успешна" in output)
        } finally { root.deleteRecursively() }
    }

    @Test
    fun restart_pausesWatchdogAdaptsToIpv6ChangesAndRestoresItsPreviousState() {
        val root = Files.createTempDirectory("warp-restart-existing-").toFile()
        try {
            assertEquals(0, installer(root, "0", "0").first)
            val account = File(root, "etc/wdtt-plus/warp/wgcf-account.toml").readText()
            for (disabled in listOf("1", "0")) {
                File(root, "calls").writeText("")
                val (status, output) = installer(root, disabled, disabled, check = true)
                assertEquals(output, 0, status)
                assertEquals(disabled == "0", "2606:" in File(root, "etc/wireguard/wg-wdtt-exit.conf").readText())
                assertEquals(account, File(root, "etc/wdtt-plus/warp/wgcf-account.toml").readText())
                val calls = File(root, "calls").readLines()
                val pause = calls.indexOf("systemctl:stop wdtt-warp-watchdog.timer wdtt-warp-watchdog.service")
                val restart = calls.indexOf("systemctl:restart wdtt-wg-exit.service")
                val resume = calls.indexOf("systemctl:start wdtt-warp-watchdog.timer")
                assertTrue(calls.toString(), pause >= 0 && pause < restart && restart < resume)
                assertFalse(calls.any { it.startsWith("wgcf:") })
            }
            File(root, "calls").writeText("")
            assertEquals(0, installer(root, "0", "0", extra = mapOf("MOCK_TIMER_ACTIVE" to "0"), check = true).first)
            assertFalse(File(root, "calls").readText().contains("systemctl:start wdtt-warp-watchdog.timer"))
        } finally { root.deleteRecursively() }
    }

    @Test
    fun failedRestart_checksRollbackAndReturnsDirectWhenPreviousProfileAlsoFails() {
        val root = Files.createTempDirectory("warp-restart-rollback-").toFile()
        try {
            assertEquals(0, installer(root, "0", "0").first)
            File(root, "calls").writeText("")
            val (status, output) = installer(root, "0", "0", failure = true, check = true)
            assertEquals(output, 3, status)
            assertEquals("direct", File(root, "mode").readText().trim())
            assertTrue("восстановлен прямой выход TARVIS" in output)
            assertFalse("WDTT_PROGRESS|1.0|" in output)
            assertFalse(File(root, "calls").readText().contains("systemctl:start wdtt-warp-watchdog.timer"))
            assertTrue(File(root, "etc/wdtt-plus/warp/wgcf-account.toml").isFile)
        } finally { root.deleteRecursively() }
    }

    @Test
    fun failedTuning_restoresAndVerifiesWorkingProfileBeforeResumingWatchdog() {
        val root = Files.createTempDirectory("warp-restart-restored-").toFile()
        try {
            assertEquals(0, installer(root, "0", "0").first)
            val before = File(root, "etc/wireguard/wg-wdtt-exit.conf").readText()
            File(root, "calls").writeText("")
            val (status, output) = installer(root, "0", "0", extra = mapOf("MOCK_FORCE_TUNE_FAILURE" to "1"), check = true)
            assertEquals(output, 3, status)
            assertEquals("warp_free", File(root, "mode").readText().trim())
            assertEquals(before, File(root, "etc/wireguard/wg-wdtt-exit.conf").readText())
            assertTrue("Предыдущий профиль WARP восстановлен и прошёл проверку HTTPS" in output)
            assertTrue(File(root, "calls").readText().contains("systemctl:start wdtt-warp-watchdog.timer"))
            assertFalse("WDTT_PROGRESS|1.0|" in output)
        } finally { root.deleteRecursively() }
    }

    @Test
    fun serviceFallbackProgress_isVisibleWhileTheSameActivationIsStillRunning() {
        val root = Files.createTempDirectory("warp-progress-live-").toFile()
        val executor = Executors.newSingleThreadExecutor()
        val release = File(root, "release")
        var process: Process? = null
        try {
            mock(root, "systemctl", """
                printf 'detecting\ndual\nipv4_fallback\nunknown-secret-phase\n' >"${'$'}WARP_DIR/start-progress"
                for i in ${'$'}(seq 1 200); do
                  [ ! -f "${'$'}WARP_DIR/release" ] || exit 0
                  sleep 0.05
                done
                exit 99
            """)
            val driver = freeWarpProgressFunctions() + "\n" + """
                set -e
                wdtt_warp_service_action 0.84 /dev/null restart wdtt-wg-exit.service
                echo SERVICE_FINISHED
            """.trimIndent()
            val running = ProcessBuilder("sh", "-c", driver).apply {
                environment()["PATH"] = root.absolutePath + File.pathSeparator + System.getenv("PATH")
                environment()["WARP_DIR"] = root.absolutePath
            }.redirectErrorStream(true).start()
            process = running
            val reader = running.inputStream.bufferedReader()
            val observed = executor.submit<String> {
                buildString {
                    while (true) {
                        val line = reader.readLine() ?: break
                        appendLine(line)
                        if ("Автоматически продолжаю" in line) break
                    }
                }
            }.get(8, TimeUnit.SECONDS)
            assertTrue(observed, "Автоматически продолжаю включение WARP с IPv4" in observed)
            assertTrue("The user must see fallback while the service is still running", running.isAlive)
            release.writeText("")
            val output = observed + reader.readText()
            assertEquals(output, 0, running.waitFor())
            assertTrue(output, output.endsWith("SERVICE_FINISHED\n"))
            assertEquals(output, 3, output.lines().count { it.startsWith("WDTT_PROGRESS|") })
            assertFalse(output, "unknown-secret-phase" in output)
            assertFalse(output, "WDTT_PROGRESS|1.0|" in output)
        } finally {
            release.writeText("")
            process?.destroy()
            executor.shutdownNow()
            root.deleteRecursively()
        }
    }
}
