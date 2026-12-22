package com.wdtt.plus.ui

import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions

class FreeWarpCompatibilityTest {
    private val privateKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
    private val publicKey = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB="
    private val profile = """
        [Interface]
        PrivateKey = $privateKey
        Address = 172.16.0.2/32
        Address = 2606:4700:110:844e::1234/128
        DNS = 1.1.1.1, 2606:4700:4700::1111
        Table = auto
        MTU = 1420

        [Peer]
        PublicKey = $publicKey
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = engage.cloudflareclient.com:2408
        PersistentKeepalive = 25
    """.trimIndent() + "\n"

    private data class ShellResult(val code: Int, val output: String)

    private fun shell(root: File, script: String, variables: Map<String, String> = emptyMap()): ShellResult {
        val process = ProcessBuilder("sh", "-c", script).apply {
            environment()["PATH"] = root.absolutePath + File.pathSeparator + System.getenv("PATH")
            environment().putAll(variables)
        }.redirectErrorStream(true).start()
        val output = process.inputStream.bufferedReader().use { it.readText() }
        return ShellResult(process.waitFor(), output)
    }

    private fun mock(root: File, name: String, script: String) {
        File(root, name).apply {
            writeText("#!/bin/sh\n" + script.trimIndent() + "\n")
            assertTrue(setExecutable(true))
        }
    }

    @Test
    fun automaticProfile_preservesIdentityAndAdaptsBothAddressFormatsToIpv6Defaults() {
        val root = Files.createTempDirectory("wdtt-warp-ipv4-").toFile()
        try {
            val raw = File(root, "raw.conf")
            val output = File(root, "ipv4.conf")
            mock(root, "sysctl", """
                case "${'$'}MOCK_IPV6_DISABLED" in 0|1) echo "${'$'}MOCK_IPV6_DISABLED";; *) exit 1;; esac
            """)
            val variants = listOf(
                profile,
                profile.replace("Address = 172.16.0.2/32\nAddress = ", "Address = 172.16.0.2/32, ")
                    .replace("\n", "\r\n"),
                profile.replace("Address", "address").replace("AllowedIPs", "allowedips"),
            )
            for (source in variants) for (disabled in listOf("0", "1", "unknown")) {
                raw.writeText(source)
                output.delete()
                val result = shell(root, freeWarpProfileFunctions() + "\n" +
                    "wdtt_warp_render_profile \"${raw.absolutePath}\" \"${output.absolutePath}\" 1280 162.159.192.1:500",
                    mapOf("MOCK_IPV6_DISABLED" to disabled))
                assertEquals(result.output, 0, result.code)
                val normalized = output.readText()
                assertEquals(source, raw.readText())
                assertTrue("PrivateKey = $privateKey" in normalized)
                assertTrue("PublicKey = $publicKey" in normalized)
                assertTrue("Address = 172.16.0.2/32" in normalized)
                assertTrue("AllowedIPs = 0.0.0.0/0" in normalized)
                assertTrue("Endpoint = 162.159.192.1:500" in normalized)
                assertTrue("Table = off" in normalized)
                assertTrue("MTU = 1280" in normalized)
                assertEquals(disabled != "1", "2606:" in normalized)
                assertEquals(disabled != "1", "::/0" in normalized)
                assertFalse("DNS =" in normalized)
                assertEquals(PosixFilePermissions.fromString("rw-------"), Files.getPosixFilePermissions(output.toPath()))
            }
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun automaticProfile_rejectsIpv6OnlyAndPreservesEndpointForRollback() {
        val root = Files.createTempDirectory("wdtt-warp-rollback-").toFile()
        try {
            val raw = File(root, "raw.conf").apply { writeText(profile) }
            val output = File(root, "ipv4.conf")
            mock(root, "sysctl", "echo 1")
            val render = freeWarpProfileFunctions() + "\n" +
                "wdtt_warp_render_profile \"${raw.absolutePath}\" \"${output.absolutePath}\" 1392"
            assertEquals(0, shell(root, render).code)
            assertTrue("Endpoint = engage.cloudflareclient.com:2408" in output.readText())
            raw.writeText(profile.replace("Address = 172.16.0.2/32\n", ""))
            assertEquals(2, shell(root, render).code)
            assertFalse(output.exists())
            raw.writeText(profile.replace("0.0.0.0/0, ", ""))
            assertEquals(2, shell(root, render).code)
            assertFalse(output.exists())
            raw.writeText(profile.replace("172.16.0.2/32", "172.999.0.2/32"))
            assertEquals(2, shell(root, render).code)
            assertFalse(output.exists())
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun autotune_startsWithIpv6EnabledOrDisabledAndRetainsNormalizedProfileForRestart() {
        val root = Files.createTempDirectory("wdtt-warp-autotune-").toFile()
        try {
            val raw = File(root, "raw.conf").apply { writeText(profile) }
            val active = File(root, "active.conf")
            val saved = File(root, "saved.conf")
            val safe = File(root, "safe.conf")
            val calls = File(root, "calls")
            mock(root, "sleep", "exit 0")
            mock(root, "sysctl", "echo \"${'$'}MOCK_IPV6_DISABLED\"")
            mock(root, "getent", "echo '162.159.192.1 STREAM engage.cloudflareclient.com'")
            mock(root, "systemctl", """
                printf '%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
                if [ "${'$'}1" = restart ] && [ "${'$'}MOCK_IPV6_DISABLED" = 1 ] &&
                   grep -E '^Address[[:space:]]*=.*:' "${'$'}MOCK_PROFILE"; then
                  echo 'Error: ipv6: IPv6 is disabled on this device.'
                  exit 2
                fi
                exit 0
            """)
            mock(root, "wg", """
                case "${'$'}*" in *latest-handshakes*) printf 'peer\t1800000000\n';; esac
                exit 0
            """)
            val functions = freeWarpAutoTuneScript()
                .replace("/etc/wireguard/wg-wdtt-exit.conf", active.absolutePath)
                .replace("/etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf", saved.absolutePath)
            active.writeText(profile)
            val regression = shell(root, "systemctl restart wdtt-wg-exit.service", mapOf(
                "MOCK_IPV6_DISABLED" to "1",
                "MOCK_PROFILE" to active.absolutePath,
                "MOCK_CALLS" to calls.absolutePath,
            ))
            assertEquals(2, regression.code)
            assertTrue("IPv6 is disabled on this device" in regression.output)
            for (disabled in listOf("0", "1")) {
                calls.writeText("")
                val result = shell(root, """
                    set -e
                    RAW_PROFILE='${raw.absolutePath}'
                    SAFE_PROFILE='${safe.absolutePath}'
                    WARP_DIR='${root.absolutePath}'
                    WARP_MTU=1280
                    WDTT_WG_IFACE=wg-wdtt-exit
                    $functions
                    wdtt_test_source() { echo 10.66.66.1; }
                    wdtt_routed_https() { printf 'warp=on\nip=203.0.113.12\n'; }
                    wdtt_routed_public_ip() { echo 203.0.113.12; }
                    wdtt_warp_autotune
                    systemctl restart wdtt-wg-exit.service
                """.trimIndent(), mapOf(
                    "MOCK_IPV6_DISABLED" to disabled,
                    "MOCK_PROFILE" to active.absolutePath,
                    "MOCK_CALLS" to calls.absolutePath,
                ))
                assertEquals(result.output, 0, result.code)
                assertEquals(profile, raw.readText())
                assertEquals(active.readText(), saved.readText())
                assertEquals(active.readText(), safe.readText())
                assertEquals(disabled == "0", "2606:" in active.readText())
                assertEquals(disabled == "0", "::/0" in active.readText())
                assertEquals(2, calls.readLines().count { it == "restart wdtt-wg-exit.service" })
                assertTrue("WARP_STATE=on" in File(root, "selected.env").readText())
                assertTrue("STATUS=healthy" in File(root, "health.env").readText())
            }
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun importedProfile_preservesExplicitIpv6Configuration() {
        val sanitized = sanitizeWireGuardConfigForWdttExit(profile)
        assertTrue("Address = 2606:4700:110:844e::1234/128" in sanitized)
        assertTrue("AllowedIPs = 0.0.0.0/0, ::/0" in sanitized)
        assertFalse("wdtt_warp_start()" in wireGuardPolicyScript("imported_wg", "test"))
    }

    @Test
    fun autotune_preservesRecognizedServiceErrorInsteadOfRetryingMtuOrBlamingTrace() {
        val root = Files.createTempDirectory("wdtt-warp-start-failure-").toFile()
        try {
            val raw = File(root, "raw.conf").apply { writeText(profile) }
            val calls = File(root, "calls")
            mock(root, "getent", "echo '162.159.192.1 STREAM engage.cloudflareclient.com'")
            mock(root, "systemctl", """
                printf '%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
                case "${'$'}1" in
                  restart) exit 2;;
                  show) echo 0123456789abcdef0123456789abcdef;;
                esac
            """)
            mock(root, "journalctl", "echo 'Error: ipv6: IPv6 is disabled on this device.'")
            mock(root, "sysctl", "echo 1")
            val functions = freeWarpAutoTuneScript()
                .replace("/etc/wireguard/wg-wdtt-exit.conf", File(root, "active.conf").absolutePath)
                .replace("/etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf", File(root, "saved.conf").absolutePath)
            val result = shell(root, """
                RAW_PROFILE='${raw.absolutePath}'
                SAFE_PROFILE='${File(root, "safe.conf").absolutePath}'
                WARP_DIR='${root.absolutePath}'
                WARP_MTU=1280
                $functions
                wdtt_test_source() { echo 10.66.66.1; }
                if ! wdtt_warp_autotune; then
                  echo "WDTT_ERROR=${'$'}WARP_LAST_ERROR"
                  printf '%s\n' "${'$'}WARP_LAST_SERVICE_DIAGNOSTICS"
                  exit 3
                fi
            """.trimIndent(), mapOf("MOCK_CALLS" to calls.absolutePath))
            assertEquals(result.output, 3, result.code)
            assertEquals(1, calls.readLines().count { it == "restart wdtt-wg-exit.service" })
            assertTrue("WDTT_ERROR=wireguard_exit_ipv6_disabled" in result.output)
            assertTrue("IPv6 is disabled on this device" in rootScriptErrorExcerpt(result.output))
            assertFalse("warp_trace_check_failed" in result.output)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun startFailure_usesCurrentInvocationRedactsSecretsAndSurvivesUiExcerpt() {
        val root = Files.createTempDirectory("wdtt-wg-diagnostics-").toFile()
        try {
            val log = File(root, "journal").apply { writeText("""
                [#] ip -6 address add 2606:4700::1234/128 dev wg-wdtt-exit
                Error: ipv6: IPv6 is disabled on this device.
                PrivateKey = $privateKey
                PresharedKey = hidden-preshared-value
                Authorization: Bearer hidden-authorization
                password=hidden-password
                token=hidden-token
                public peer $publicKey
            """.trimIndent()) }
            mock(root, "systemctl", "echo 0123456789abcdef0123456789abcdef")
            mock(root, "sysctl", """
                case "${'$'}*" in *wg-wdtt-exit*) exit 1;; *) echo 1;; esac
            """)
            mock(root, "journalctl", """
                case " ${'$'}* " in
                  *" _SYSTEMD_INVOCATION_ID=0123456789abcdef0123456789abcdef "*) cat "${'$'}MOCK_LOG";;
                  *) echo 'Line unrecognized: stale config error'; exit 0;;
                esac
            """)
            val result = shell(root, wireGuardExitDiagnosticFunctions() + "\n" + """

                wdtt_wg_capture_start_failure '2026-12-08 18:44:49 UTC'
                echo "WDTT_ERROR=${'$'}WDTT_WG_FAILURE_CODE"
                wdtt_wg_print_start_failure
            """.trimIndent(), mapOf("MOCK_LOG" to log.absolutePath))
            assertEquals(result.output, 0, result.code)
            val excerpt = rootScriptErrorExcerpt("WDTT_PROGRESS|install\n".repeat(200) + result.output)
            assertTrue(excerpt.startsWith("WDTT_ERROR=wireguard_exit_ipv6_disabled\n"))
            assertTrue("IPv6 is disabled on this device" in excerpt)
            assertTrue("default.disable_ipv6=1" in excerpt)
            assertTrue("wg-wdtt-exit.disable_ipv6=недоступно" in excerpt)
            for (secret in listOf(privateKey, publicKey, "hidden-preshared-value", "hidden-authorization", "hidden-password", "hidden-token")) {
                assertFalse(secret, secret in result.output)
            }
            val message = friendlyDeployError(IllegalStateException(excerpt), "включение WARP")
            assertTrue("IPv6" in message)
            assertTrue("IPv4" in message)
            assertFalse("служба WireGuard-выхода не запустилась" in message)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun failureClassifier_doesNotBlameDisabledIpv6WithoutJournalEvidence() {
        val root = Files.createTempDirectory("wdtt-wg-classifier-").toFile()
        try {
            val cases = mapOf(
                "RTNETLINK answers: Permission denied" to "wireguard_exit_service_inactive",
                "Error: Unknown device type." to "wireguard_exit_not_supported",
                "Line unrecognized: bad configuration" to "wireguard_exit_config_invalid",
                "Key is not the correct length or format: short-secret" to "wireguard_exit_config_invalid",
                "[#] ip -6 address add 2606:4700::1234/128 dev wg-wdtt-exit\nRTNETLINK answers: Address family not supported by protocol" to "wireguard_exit_ipv6_unavailable",
                "[#] ip -6 address add 2606:4700::1234/128 dev wg-wdtt-exit\n[#] ip link set mtu 1280 up dev wg-wdtt-exit\nRTNETLINK answers: Operation not supported" to "wireguard_exit_service_inactive",
                "Error: ipv6: IPv6 is disabled on this device.\nWDTT_WARP_INTERFACE_READY=1" to "wireguard_exit_service_inactive",
            )
            for ((log, expected) in cases) {
                val result = shell(root, wireGuardExitDiagnosticFunctions() + "\n" +
                    "safe=\"${'$'}(printf '%s' \"${'$'}MOCK_LOG\" | wdtt_wg_sanitize_log)\"\n" +
                    "wdtt_wg_failure_code \"${'$'}safe\"", mapOf("MOCK_LOG" to log))
                assertEquals(result.output, 0, result.code)
                assertEquals(expected, result.output.trim())
                assertFalse("short-secret" in result.output)
            }
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun unavailableJournal_reportsMissingEvidenceInsteadOfGuessingFromSysctl() {
        val root = Files.createTempDirectory("wdtt-wg-missing-journal-").toFile()
        try {
            mock(root, "systemctl", "exit 1")
            mock(root, "journalctl", "exit 1")
            mock(root, "sysctl", "echo 1")
            val result = shell(root, wireGuardExitDiagnosticFunctions() + "\n" + """
                wdtt_wg_capture_start_failure '2026-12-08 18:44:49 UTC'
                echo "WDTT_ERROR=${'$'}WDTT_WG_FAILURE_CODE"
                wdtt_wg_print_start_failure
            """.trimIndent())
            assertEquals(result.output, 0, result.code)
            assertTrue("WDTT_ERROR=wireguard_exit_service_inactive" in result.output)
            assertTrue("Журнал запуска WireGuard недоступен" in result.output)
            assertFalse("WDTT_ERROR=wireguard_exit_ipv6_disabled" in result.output)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun singleRepairInvocation_automaticallyRetriesIpv4WithLegacyServerHelper() {
        val root = Files.createTempDirectory("wdtt-warp-legacy-single-repair-").toFile()
        try {
            val raw = File(root, "raw.conf").apply { writeText(profile) }
            val active = File(root, "active.conf")
            val saved = File(root, "saved.conf")
            val safe = File(root, "safe.conf")
            val calls = File(root, "calls")
            mock(root, "sysctl", "echo 0")
            mock(root, "sleep", "exit 0")
            mock(root, "getent", "echo '162.159.192.1 STREAM engage.cloudflareclient.com'")
            mock(root, "systemctl", """
                printf '%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
                case "${'$'}1" in
                  restart)
                    # A deployed older helper cannot perform its own IPv4 fallback.
                    if [ "${'$'}MOCK_INTERFACE_DISABLED" = 1 ] &&
                       grep -Eq '^Address[[:space:]]*=.*:' "${'$'}MOCK_PROFILE"; then exit 2; fi
                    ;;
                  show) echo 0123456789abcdef0123456789abcdef;;
                esac
                exit 0
            """)
            mock(root, "journalctl", "echo 'Error: ipv6: IPv6 is disabled on this device.'")
            mock(root, "wg", """
                case "${'$'}*" in *latest-handshakes*) printf 'peer\t1800000000\n';; esac
                exit 0
            """)
            val functions = freeWarpAutoTuneScript()
                .replace("/etc/wireguard/wg-wdtt-exit.conf", active.absolutePath)
                .replace("/etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf", saved.absolutePath)
            val operation = """
                set -e
                RAW_PROFILE='${raw.absolutePath}'
                SAFE_PROFILE='${safe.absolutePath}'
                WARP_DIR='${root.absolutePath}'
                WARP_MTU=1280
                WDTT_WG_IFACE=wg-wdtt-exit
                $functions
                wdtt_test_source() { echo 10.66.66.1; }
                wdtt_routed_https() { echo warp=on; }
                wdtt_routed_public_ip() { echo 203.0.113.12; }
                wdtt_warp_autotune
            """.trimIndent()
            val variables = mapOf("MOCK_PROFILE" to active.absolutePath, "MOCK_CALLS" to calls.absolutePath)
            val result = shell(root, operation, variables + ("MOCK_INTERFACE_DISABLED" to "1"))
            assertEquals(result.output, 0, result.code)
            assertEquals(2, calls.readLines().count { it == "restart wdtt-wg-exit.service" })
            assertEquals(profile, raw.readText())
            assertEquals(active.readText(), saved.readText())
            assertEquals(active.readText(), safe.readText())
            assertFalse("2606:" in active.readText())
            assertTrue("WARP_IP_FAMILY=ipv4" in File(root, "ip-family.env").readText())
            assertTrue("STATUS=healthy" in File(root, "health.env").readText())
            assertTrue("Автоматически продолжаю включение WARP с IPv4" in result.output)
            assertFalse("WDTT_ERROR=" in result.output)
            val restored = shell(root, operation, variables + ("MOCK_INTERFACE_DISABLED" to "0"))
            assertEquals(restored.output, 0, restored.code)
            assertEquals(3, calls.readLines().count { it == "restart wdtt-wg-exit.service" })
            assertTrue("2606:" in active.readText())
            assertTrue("WARP_IP_FAMILY=dual" in File(root, "ip-family.env").readText())
            assertFalse("WDTT_ERROR=" in restored.output)
        } finally {
            root.deleteRecursively()
        }
    }
}
