package com.wdtt.plus.ui

import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions

class FreeWarpStartupTest {
    private val profile = """
        [Interface]
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Address = 172.16.0.2/32, 2606:4700:110:844e::1234/128
        MTU = 1392
        Table = off

        [Peer]
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = 162.159.192.1:500
        PersistentKeepalive = 25
    """.trimIndent() + "\n"

    private data class Fixture(val root: File) {
        val config = File(root, "active.conf")
        val saved = File(root, "saved.conf")
        val state = File(root, "state").apply { mkdir() }
        val raw = File(state, "wgcf-profile.raw.conf")
        val calls = File(root, "calls")
        val family = File(state, "ip-family.env")
    }

    private data class Result(val status: Int, val output: String)

    private fun mock(root: File, name: String, script: String) {
        File(root, name).apply {
            writeText("#!/bin/sh\n" + script.trimIndent() + "\n")
            assertTrue(setExecutable(true))
        }
    }

    private fun fixture(root: File): Fixture = Fixture(root).also { fixture ->
        fixture.config.writeText(profile)
        fixture.raw.writeText(profile)
        mock(root, "sysctl", """
            printf 'sysctl:%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
            [ "${'$'}1" = -n ] || exit 99
            case "${'$'}2" in
              net.ipv6.conf.default.disable_ipv6)
                case "${'$'}MOCK_DEFAULT_DISABLED" in 0|1) echo "${'$'}MOCK_DEFAULT_DISABLED";; *) exit 1;; esac
                ;;
              net.ipv6.conf.all.disable_ipv6) echo 1;;
              *) echo "${'$'}MOCK_INTERFACE_DISABLED";;
            esac
        """)
        mock(root, "wg-quick", """
            if [ "${'$'}1" = down ]; then echo down >>"${'$'}MOCK_CALLS"; exit 0; fi
            family=ipv4
            if grep -Eq '^Address[[:space:]]*=.*:' "${'$'}MOCK_CONFIG"; then family=dual; fi
            printf 'up:%s\n' "${'$'}family" >>"${'$'}MOCK_CALLS"
            if [ "${'$'}{MOCK_GENERIC_FAILURE:-0}" = 1 ]; then
              echo 'RTNETLINK answers: Permission denied'
              exit 2
            fi
            if [ "${'$'}family" = dual ] && [ "${'$'}MOCK_INTERFACE_DISABLED" = 1 ]; then
              echo '[#] ip -6 address add 2606:4700:110:844e::1234/128 dev wg-wdtt-exit'
              echo "${'$'}{MOCK_IPV6_ERROR:-Error: ipv6: IPv6 is disabled on this device.}"
              exit 2
            fi
            if [ "${'$'}family" = ipv4 ] && [ "${'$'}{MOCK_RETRY_FAILURE:-0}" = 1 ]; then
              echo 'RTNETLINK answers: Permission denied'
              exit 2
            fi
            exit 0
        """)
    }

    private fun start(fixture: Fixture, defaults: String, actual: String, extra: Map<String, String> = emptyMap(), script: String? = null): Result {
        val command = script ?: ("set -eu\n" + freeWarpStartupFunctions() + "\n" +
            "WDTT_WG_IFACE=wg-wdtt-exit\nwdtt_warp_start \"${'$'}1\" \"${'$'}2\" \"${'$'}3\"")
        val process = ProcessBuilder("sh", "-c", command,
            "warp-start", fixture.config.absolutePath, fixture.state.absolutePath, fixture.saved.absolutePath).apply {
            environment()["PATH"] = fixture.root.absolutePath + File.pathSeparator + System.getenv("PATH")
            environment()["MOCK_CONFIG"] = fixture.config.absolutePath
            environment()["MOCK_CALLS"] = fixture.calls.absolutePath
            environment()["MOCK_DEFAULT_DISABLED"] = defaults
            environment()["MOCK_INTERFACE_DISABLED"] = actual
            environment().putAll(extra)
        }.redirectErrorStream(true).start()
        val output = process.inputStream.bufferedReader().use { it.readText() }
        return Result(process.waitFor(), output)
    }

    private fun verifySuccessfulProfile(fixture: Fixture, family: String) {
        assertEquals(profile, fixture.raw.readText())
        assertEquals(fixture.config.readText(), fixture.saved.readText())
        assertEquals(fixture.config.readText(), File(fixture.state, "wgcf-profile.conf").readText())
        assertEquals(family == "dual", "2606:" in fixture.config.readText())
        assertEquals(family == "dual", "::/0" in fixture.config.readText())
        assertTrue("MTU = 1392" in fixture.config.readText())
        assertTrue("Endpoint = 162.159.192.1:500" in fixture.config.readText())
        assertTrue("PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=" in fixture.config.readText())
        assertTrue("WARP_IP_FAMILY=$family\n" in fixture.family.readText())
        for (file in listOf(fixture.config, fixture.saved, fixture.family)) {
            assertEquals(PosixFilePermissions.fromString("rw-------"), Files.getPosixFilePermissions(file.toPath()))
        }
        assertTrue(fixture.calls.readLines().filter { it.startsWith("sysctl:") }.all { it.startsWith("sysctl:-n ") })
        assertTrue(fixture.state.listFiles().orEmpty().none { it.name.startsWith("wgcf-start") })
    }

    @Test
    fun restart_adaptsToChangedDefaultsAndRestoresIpv6FromOriginalProfile() {
        val root = Files.createTempDirectory("wdtt-warp-restart-").toFile()
        try {
            val fixture = fixture(root)
            for ((index, disabled) in listOf("0", "1", "0").withIndex()) {
                val result = start(fixture, disabled, disabled)
                assertEquals(result.output, 0, result.status)
                verifySuccessfulProfile(fixture, if (disabled == "0") "dual" else "ipv4")
                assertTrue(if (disabled == "0") "IPv4 + IPv6" in result.output else "IPv6 отключён" in result.output)
                val phases = File(fixture.state, "start-progress").readLines()
                assertEquals("detecting", phases.first())
                assertTrue(if (disabled == "1") "ipv4_disabled" in phases else if (index == 2) "restoring_dual" in phases else "dual" in phases)
                assertEquals(if (disabled == "1") "ready_ipv4" else "ready_dual", phases.last())
            }
            // all.disable_ipv6=1 in this fixture must not discard working IPv6 when default=0.
            assertEquals(listOf("up:dual", "up:ipv4", "up:dual"), fixture.calls.readLines().filter { it.startsWith("up:") })
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun unknownDefaults_keepIpv6AndRecognizedInterfaceRejectionFallsBackOnce() {
        for ((defaults, actual) in listOf("unknown" to "0", "unknown" to "1", "0" to "1")) {
            val root = Files.createTempDirectory("wdtt-warp-detect-").toFile()
            try {
                val fixture = fixture(root)
                val result = start(fixture, defaults, actual)
                assertEquals(result.output, 0, result.status)
                verifySuccessfulProfile(fixture, if (actual == "0") "dual" else "ipv4")
                val attempts = fixture.calls.readLines().filter { it.startsWith("up:") }
                assertEquals(if (actual == "0") listOf("up:dual") else listOf("up:dual", "up:ipv4"), attempts)
                assertEquals(actual == "1", "повторяю запуск с IPv4" in result.output)
                if (actual == "1") assertTrue("WARP_IP_FAMILY_REASON=ipv6_start_failed" in fixture.family.readText())
            } finally {
                root.deleteRecursively()
            }
        }
    }

    @Test
    fun kernelWithoutIpv6AddressSupport_usesIpv4AfterConfirmedAddressCommandFailure() {
        val root = Files.createTempDirectory("wdtt-warp-no-ipv6-").toFile()
        try {
            val fixture = fixture(root)
            val result = start(fixture, "unknown", "1", mapOf(
                "MOCK_IPV6_ERROR" to "RTNETLINK answers: Address family not supported by protocol",
            ))
            assertEquals(result.output, 0, result.status)
            verifySuccessfulProfile(fixture, "ipv4")
            assertEquals(listOf("up:dual", "up:ipv4"), fixture.calls.readLines().filter { it.startsWith("up:") })
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun unrelatedStartupFailure_preservesIpv6AndDoesNotTriggerFallback() {
        val root = Files.createTempDirectory("wdtt-warp-unrelated-").toFile()
        try {
            val fixture = fixture(root)
            val result = start(fixture, "0", "0", mapOf("MOCK_GENERIC_FAILURE" to "1"))
            assertEquals(2, result.status)
            assertTrue("2606:" in fixture.config.readText())
            assertEquals(listOf("up:dual"), fixture.calls.readLines().filter { it.startsWith("up:") })
            assertFalse("повторяю запуск с IPv4" in result.output)
            assertFalse(fixture.family.exists())
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun failedIpv4Retry_keepsFinalErrorInsteadOfBlamingEarlierIpv6Failure() {
        val root = Files.createTempDirectory("wdtt-warp-retry-error-").toFile()
        try {
            val fixture = fixture(root)
            val result = start(fixture, "0", "1", mapOf("MOCK_RETRY_FAILURE" to "1"))
            assertEquals(2, result.status)
            assertEquals(listOf("up:dual", "up:ipv4"), fixture.calls.readLines().filter { it.startsWith("up:") })
            val process = ProcessBuilder("sh", "-c", wireGuardExitDiagnosticFunctions() + "\n" +
                "wdtt_wg_failure_code \"${'$'}MOCK_LOG\"").apply {
                environment()["MOCK_LOG"] = result.output
            }.redirectErrorStream(true).start()
            val code = process.inputStream.bufferedReader().readText().trim()
            assertEquals(0, process.waitFor())
            assertEquals("wireguard_exit_service_inactive", code)
            assertFalse(fixture.family.exists())
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun legacyProfileWithoutRawCopy_isPreservedBeforeFirstIpv4Adaptation() {
        val root = Files.createTempDirectory("wdtt-warp-legacy-").toFile()
        try {
            val fixture = fixture(root)
            assertTrue(fixture.raw.delete())
            assertEquals(0, start(fixture, "1", "1").status)
            verifySuccessfulProfile(fixture, "ipv4")
            assertEquals(0, start(fixture, "0", "0").status)
            verifySuccessfulProfile(fixture, "dual")
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun singleInstalledServiceInvocation_fallsBackAndFinishesRoutesWithoutCallerRetry() {
        val root = Files.createTempDirectory("wdtt-warp-single-activation-").toFile()
        try {
            val fixture = fixture(root)
            mock(root, "ip", """
                printf 'ip:%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
                case "${'$'}*" in
                  '-4 route show dev wdtt0 scope link') echo '10.66.66.0/24';;
                  'rule del '*) exit 1;;
                esac
                exit 0
            """)
            mock(root, "iptables", """
                printf 'iptables:%s\n' "${'$'}*" >>"${'$'}MOCK_CALLS"
                case " ${'$'}* " in *' -D '*|*' -C '*) exit 1;; esac
                exit 0
            """)
            val installed = wireGuardPolicyScript("warp_free", "test")
                .substringAfter("cat >/usr/local/lib/wdtt/wg-exit-up <<'WDTT_WG_UP'\n", "")
                .substringBefore("\nWDTT_WG_UP", "")
            assertTrue("Only execute the generated helper, never the outer installation script", installed.startsWith("#!/bin/sh\n"))
            val helper = installed
                .replace("/etc/wireguard/wg-wdtt-exit.conf", fixture.config.absolutePath)
                .replace("/etc/wdtt-plus/warp", fixture.state.absolutePath)
                .replace("/etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf", fixture.saved.absolutePath)
            val result = start(fixture, "0", "1", script = helper)
            assertEquals(result.output, 0, result.status)
            verifySuccessfulProfile(fixture, "ipv4")
            val calls = fixture.calls.readLines()
            assertEquals(listOf("up:dual", "up:ipv4"), calls.filter { it.startsWith("up:") })
            assertTrue(calls.indexOf("ip:rule add from 10.66.66.0/24 table 100 priority 100") > calls.indexOf("up:ipv4"))
            assertTrue(calls.any { it.startsWith("iptables:-t nat -A POSTROUTING") })
            assertTrue("WDTT_WARP_INTERFACE_READY=1" in result.output)
            assertFalse("WDTT_ERROR=" in result.output)
        } finally {
            root.deleteRecursively()
        }
    }
}
