package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class ServerClockDiagnosticsTest {
    @Test fun accountsForRequestDelayRatherThanWarningOnDelayedResponse() {
        val item = serverClockDiagnosticItem("WDTT_DIAG_CLOCK_MS=105000", 100000, 110000, 10000)
        assertEquals(DeviceCheckSeverity.Info, item.severity)
        assertTrue(item.status.contains("±5.5"))
    }
    @Test fun warnsOnlyWhenEntireIntervalShowsLargeSkew() {
        assertEquals(DeviceCheckSeverity.Warning, serverClockDiagnosticItem("WDTT_DIAG_CLOCK_MS=130000", 100000, 100200, 200).severity)
        assertEquals(DeviceCheckSeverity.Warning, serverClockDiagnosticItem("WDTT_DIAG_CLOCK_MS=80000", 100000, 100200, 200).severity)
    }
    @Test fun rejectsAmbiguousTimestampAndPhoneClockJump() {
        for (output in listOf("", "WDTT_DIAG_CLOCK_MS=fixture-secret", "WDTT_DIAG_CLOCK_MS=100000\nWDTT_DIAG_CLOCK_MS=100001")) {
            assertEquals("не определена", serverClockDiagnosticItem(output, 100000, 100200, 200).status)
        }
        assertEquals("не определена", serverClockDiagnosticItem("WDTT_DIAG_CLOCK_MS=100000", 100000, 110200, 200).status)
    }
}
