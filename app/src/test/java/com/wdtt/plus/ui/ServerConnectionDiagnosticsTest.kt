package com.wdtt.plus.ui

import com.wdtt.plus.DeviceCheckItem
import com.wdtt.plus.DeviceCheckSeverity
import java.io.File
import java.nio.file.Files
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class ServerConnectionDiagnosticsTest {
    private fun run(script: String, variables: Map<String, String> = emptyMap()): String {
        // Every external inspection in these snippets is replaced. No real host,
        // journal, firewall, network interface or remote service is inspected.
        val stubs = """
            wdtt_diag_cmd() {
              case " ${'$'}FAKE_TOOLS " in *" ${'$'}1 "*) return 0 ;; esac
              return 1
            }
            wdtt_diag_emit() { printf '%s|%s|%s|%s|%s\n' "${'$'}1" "${'$'}2" "${'$'}3" "${'$'}4" "${'$'}5"; }
            wdtt_diag_file_state() { printf 'нет'; }
            iptables() { printf '%s\n' "${'$'}FAKE_NAT"; return "${'$'}FAKE_NAT_EXIT"; }
            ip() { printf '%s\n' "${'$'}FAKE_RULES"; return "${'$'}FAKE_RULES_EXIT"; }
            journalctl() { printf '%s\n' "${'$'}FAKE_JOURNAL"; return "${'$'}FAKE_JOURNAL_EXIT"; }
            timeout() { shift; "${'$'}@"; }
            curl() { echo unexpected_network_probe; return 1; }
            wdtt_diag_http_probe() { echo unexpected_network_probe; return 1; }
            wdtt_diag_resolve_host() { echo unexpected_network_probe; return 1; }
            wdtt_diag_udp_probe() { echo unexpected_network_probe; return 1; }
            wdtt_diag_wireguard_kernel() { echo fixture; return 1; }
        """.trimIndent()
        val process = ProcessBuilder("sh", "-c", "$stubs\n$script").apply {
            environment().putAll(mapOf(
                "FAKE_TOOLS" to "iptables ip journalctl timeout",
                "FAKE_NAT" to "",
                "FAKE_RULES" to "",
                "FAKE_JOURNAL" to "",
                "FAKE_NAT_EXIT" to "0",
                "FAKE_RULES_EXIT" to "0",
                "FAKE_JOURNAL_EXIT" to "0",
                "OUT_MODE" to "direct",
                "WG_KERNEL_CODE" to "1",
                "WG_KERNEL" to "поддержка wireguard в ядре не подтверждена",
                "WG_TOOLS" to "wg: нет, wg-quick: нет",
            ) + variables)
            redirectErrorStream(true)
        }.start()
        if (!process.waitFor(5, TimeUnit.SECONDS)) {
            process.destroyForcibly()
            fail("diagnostic fixture timed out")
        }
        val output = process.inputStream.bufferedReader().use { it.readText() }
        assertEquals(output, 0, process.exitValue())
        return output.trim()
    }

    private fun routing(variables: Map<String, String> = emptyMap()): List<String> = run(
        serverRoutingSnapshotScript() + """

            printf '%s|%s|%s|%s|%s|%s\n' "${'$'}NAT_RULES" "${'$'}DIRECT_NAT_ACTIVE" "${'$'}WG_NAT_ACTIVE" "${'$'}RULES" "${'$'}WG_POLICY_RULE_ACTIVE" "${'$'}TUN_POLICY_RULE_ACTIVE"
        """.trimIndent(), variables,
    ).split('|')

    @Test fun countsExistingRulesAndUsesExactTableNumbers() {
        val result = routing(mapOf(
            "FAKE_NAT" to """
                -N WDTT_PROXY_OUT
                -A POSTROUTING -s 10.66.66.0/24 -o ens3 -m comment --comment WDTT_MANAGED -j MASQUERADE
                -A POSTROUTING -o wg-wdtt-exit -m comment --comment "WDTT_EXIT" -j MASQUERADE
            """.trimIndent(),
            "FAKE_RULES" to """
                32760: from 10.66.66.0/24 lookup 100
                32761: from 10.66.66.0/24 table wdtt-exit
                32762: from all lookup 1000
                32763: from 10.66.66.0/24 lookup 110
            """.trimIndent(),
        ))
        assertEquals(listOf("2", "1", "1", "2", "1", "1"), result)
    }

    @Test fun successfulEmptyInspectionIsZero() {
        assertEquals(listOf("0", "0", "0", "0", "0", "0"), routing())
    }

    @Test fun failedOrUnavailableInspectionDoesNotBecomeZero() {
        val failed = mapOf("FAKE_NAT_EXIT" to "1", "FAKE_RULES_EXIT" to "1",
            "FAKE_NAT" to "MASQUERADE", "FAKE_RULES" to "from all lookup 100")
        for (variables in listOf(failed, mapOf("FAKE_TOOLS" to ""))) {
            assertEquals(listOf("не проверено", "unknown", "unknown", "не проверено", "unknown", "unknown"), routing(variables))
        }
    }

    @Test fun directExitDistinguishesMissingNatFromFailedInspection() {
        val script = serverDiagnosticsScript()
        val branch = script.substringAfter("WDTT_SERVICE_FOR_ROUTING=").substringAfter("direct|\"\")").substringBefore(";;")
        assertTrue(branch.contains("NAT прямого выхода отсутствует"))
        fun status(variables: Map<String, String>): String = run(
            serverRoutingSnapshotScript() + "\nWDTT_SERVICE_FOR_ROUTING=active\n" + branch + """

                printf '%s|%s' "${'$'}FIREWALL_SEVERITY" "${'$'}FIREWALL_STATUS"
            """.trimIndent(), variables,
        )
        assertEquals("ERROR|NAT прямого выхода отсутствует", status(emptyMap()))
        assertEquals("WARNING|NAT прямого выхода не проверен", status(mapOf("FAKE_NAT_EXIT" to "1")))
        assertEquals("OK|прямой выход настроен", status(mapOf(
            "FAKE_NAT" to "-A POSTROUTING -m comment --comment WDTT_MANAGED -j MASQUERADE",
        )))
    }

    @Test fun wireGuardExitRetainsKnownFailureButMarksUnknownRulesAsPartial() {
        val script = serverDiagnosticsScript()
        val start = script.indexOf("FIREWALL_DETAILS=\"${'$'}FIREWALL_DETAILS WireGuard-выход:")
        assertTrue(start >= 0)
        val branch = script.substring(start).substringBefore(";;")
        val fixture = "wdtt_diag_wg_exit_probe() { printf 'fixture'; return 0; }\n" + branch + """

            printf '%s|%s' "${'$'}FIREWALL_SEVERITY" "${'$'}FIREWALL_STATUS"
        """.trimIndent()
        val state = mapOf("WG_INTERFACE_ACTIVE" to "1", "WG_SERVICE_ACTIVE" to "1",
            "WG_POLICY_RULE_ACTIVE" to "1", "WG_DEFAULT_ROUTE_ACTIVE" to "1", "WG_NAT_ACTIVE" to "unknown")
        assertEquals("WARNING|WireGuard-выход проверен частично", run(fixture, state))
        assertEquals("ERROR|WireGuard-выход запущен не полностью", run(fixture, state + ("WG_SERVICE_ACTIVE" to "0")))
    }

    @Test fun eachRuleSetIsReadOnceForCountersAndFlags() {
        val root = Files.createTempDirectory("wdtt-routing-fixture-").toFile()
        try {
            // A second read returns an empty rule set, simulating a concurrent change.
            val script = """
                iptables() {
                  [ -e "${'$'}FAKE_NAT_CALLS" ] || printf '%s\n' '-A POSTROUTING -m comment --comment WDTT_MANAGED -j MASQUERADE'
                  printf 'read\n' >>"${'$'}FAKE_NAT_CALLS"
                }
                ip() {
                  [ -e "${'$'}FAKE_RULE_CALLS" ] || printf '%s\n' 'from all lookup 100'
                  printf 'read\n' >>"${'$'}FAKE_RULE_CALLS"
                }
            """.trimIndent() + "\n" + serverRoutingSnapshotScript() + """

                printf '%s|%s|%s|%s' "${'$'}NAT_RULES" "${'$'}DIRECT_NAT_ACTIVE" "${'$'}RULES" "${'$'}WG_POLICY_RULE_ACTIVE"
            """.trimIndent()
            val natCalls = File(root, "nat-calls")
            val ruleCalls = File(root, "rule-calls")
            assertEquals("1|1|1|1", run(script, mapOf("FAKE_NAT_CALLS" to natCalls.path, "FAKE_RULE_CALLS" to ruleCalls.path)))
            assertEquals(1, natCalls.readLines().size)
            assertEquals(1, ruleCalls.readLines().size)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test fun unselectedWarpSkipsExternalProbesAndDoesNotWarn() {
        val script = serverDiagnosticsScript()
        val start = script.indexOf("if [ \"${'$'}OUT_MODE\" = \"warp_free\" ]; then")
        val end = script.indexOf("printf '%s\\n' 'WDTT_SERVER_DIAG_COMPLETE=1'", start)
        assertTrue(start >= 0 && end > start)
        val warp = script.substring(start, end)
        val unused = run(warp)
        assertTrue(unused, unused.startsWith("INFO|Бесплатный WARP|не используется"))
        assertFalse(unused.contains("unexpected_network_probe"))
        assertTrue(run(warp, mapOf("OUT_MODE" to "warp_free")).startsWith("WARNING|Бесплатный WARP|"))
    }

    @Test fun missingWireGuardToolsOnlyWarnForSelectedWireGuardExit() {
        for (mode in listOf("direct", "external_proxy", "tun_interface", "")) {
            val output = run(serverWireGuardToolsDiagnosticScript(), mapOf("OUT_MODE" to mode))
            assertTrue(output, output.startsWith("INFO|WireGuard|"))
            assertTrue(output.contains("встроенную реализацию WireGuard"))
        }
        for (mode in listOf("warp_free", "wireguard_vps", "imported_wg")) {
            assertTrue(run(serverWireGuardToolsDiagnosticScript(), mapOf("OUT_MODE" to mode)).startsWith("WARNING|"))
        }
        assertTrue(run(serverWireGuardToolsDiagnosticScript(), mapOf(
            "OUT_MODE" to "imported_wg", "FAKE_TOOLS" to "wg wg-quick", "WG_KERNEL_CODE" to "0",
        )).startsWith("INFO|"))
    }

    @Test fun journalExportsOnlyBoundedEventNamesAndTimestamps() {
        val journal = listOf(
            "2026-12-06T15:00:00+0300 private-host wdtt[1]: password=private-value access_token=private-token",
            "2026-12-06T15:00:01+0300 private-host wdtt[1]: [WRAP] Отказ: RTP AEAD auth failed from 192.0.2.1:1234 (keys=2)",
        ) + List(10) { i -> "2026-12-06T15:01:${i.toString().padStart(2, '0')}+0300 private-host wdtt[1]: [WRAP] OK: ключ выбран для 192.0.2.2:2345 (keys=2)" } +
            "2026-12-06T15:02:00+0300 private-host wdtt[1]: [DTLS] Рукопожатие от 192.0.2.2:2345 не завершено: private-error password=private-value"
        val output = run(serverHandshakeDiagnosticsScript(), mapOf("FAKE_JOURNAL" to journal.joinToString("\n")))
        assertTrue(output.contains("2026-12-06T15:02:00+0300 DTLS: рукопожатие не завершено"))
        assertEquals(5, Regex("2026-12-06T").findAll(output).count())
        for (secret in listOf("private-host", "private-value", "private-token", "private-error", "192.0.2.", "keys=")) {
            assertFalse(secret, output.contains(secret))
        }
        assertTrue(output.contains("без привязки к выбранному профилю"))
    }

    @Test fun journalFailureAndMissingEventsDoNotClaimNoPacketsArrived() {
        assertTrue(run(serverHandshakeDiagnosticsScript()).contains("среди последних 200 записей за 5 минут не найдено"))
        val rejected = run(serverHandshakeDiagnosticsScript(), mapOf(
            "FAKE_JOURNAL" to "2026-12-06T15:00:01+0300 host wdtt[1]: [WRAP] Отказ: RTP AEAD auth failed from 192.0.2.1:1234 (keys=2)",
        ))
        assertTrue(rejected.contains("WRAP: ключ отклонён"))
        assertFalse(rejected.contains("192.0.2.1"))
        val failed = run(serverHandshakeDiagnosticsScript(), mapOf(
            "FAKE_JOURNAL_EXIT" to "1", "FAKE_JOURNAL" to "password=private-value",
        ))
        assertTrue(failed.contains("Журнал не прочитан"))
        assertFalse(failed.contains("private-value"))
        assertTrue(run(serverHandshakeDiagnosticsScript(), mapOf("FAKE_TOOLS" to "")).contains("Журнал недоступен"))
    }

    @Test fun summarySeparatesServerStateFromEndToEndConnectivity() {
        val summary = serverConnectionDiagnosticSummary(listOf(
            DeviceCheckItem("TARVIS сервер", "служба активна", "fixture"),
            DeviceCheckItem("Порты активного профиля", "UDP-порты слушаются", "fixture"),
        ))
        assertEquals(DeviceCheckSeverity.Info, summary.severity)
        assertTrue(summary.details.contains("служба активна"))
        assertTrue(summary.details.contains("UDP-порты слушаются"))
        assertTrue(summary.details.contains("не выполняла подключение"))
        val unknown = serverConnectionDiagnosticSummary(emptyList())
        assertTrue(unknown.details.contains("не проверена"))
        assertTrue(unknown.details.contains("не проверены"))
    }
}
