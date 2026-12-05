package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test
import com.wdtt.plus.ui.TunnelPowerVisualState
import com.wdtt.plus.ui.shouldShowChannelRecoveryProgress

class ChannelRecoveryPresentationTest {
    @Test fun networkAndUnattributedNativeStatusCannotOpenSleepPresentation() {
        val state = ChannelRecoveryPresentation()
        assertFalse(state.observe(1))
        assertTrue(state.acceptsCounters(1))
        assertEquals(ChannelRecoveryCause.UNKNOWN, state.cause)
        state.networkChanged()
        assertFalse(state.observe(2))
        assertTrue(state.acceptsCounters(2))
        assertEquals(ChannelRecoveryCause.NETWORK_CHANGE, state.cause)
    }

    @Test fun finishedWakeDoesNotReopenForWorkerLossReplacementOrNetworkReturn() {
        val state = ChannelRecoveryPresentation()
        state.screenWake()
        assertTrue(state.observe(1))
        state.finish()
        assertFalse(state.observe(1))
        assertFalse(state.observe(2))
        state.networkChanged()
        assertFalse(state.observe(3))
        state.screenWake()
        assertFalse(state.observe(3))
        assertFalse(state.acceptsCounters(3))
        assertTrue(state.observe(4))
        assertTrue(state.acceptsCounters(4))
        assertFalse(state.observe(2))
        assertFalse(state.acceptsCounters(2))
        assertEquals(ChannelRecoveryCause.SCREEN_WAKE, state.cause)
    }

    @Test fun networkDuringWakeCheckChangesDescriptionWithoutChangingWorkerCheck() {
        val state = ChannelRecoveryPresentation()
        state.screenWake()
        assertTrue(state.observe(1))
        state.networkChanged()
        assertEquals(ChannelRecoveryCause.NETWORK_CHANGE, state.cause)
        assertTrue(state.observe(2))
        state.finish()
        assertFalse(state.observe(2))
    }

    @Test fun screenOffAndNewProcessDoNotInheritPreviousWakePresentation() {
        val state = ChannelRecoveryPresentation()
        state.screenWake()
        assertTrue(state.observe(10))
        state.finish() // Screen off, before any late native status.
        assertFalse(state.observe(11))
        state.reset()
        assertEquals(ChannelRecoveryCause.UNKNOWN, state.cause)
        assertFalse(state.observe(1))
        state.screenWake()
        assertTrue(state.observe(2))
    }

    @Test fun networkAndUnknownTextNeverClaimsSleepOrHolding() {
        for (cause in ChannelRecoveryCause.entries.filter { it != ChannelRecoveryCause.SCREEN_WAKE }) {
            for (ready in listOf(0, 9, 27)) {
                val text = wakeRecoveryStatusText(ready, 27, heldConnection = true, cause = cause)
                assertFalse(text.contains("сна"))
                assertFalse(text.contains("удерж", ignoreCase = true))
                val progress = channelRecoveryProgressLog(cause, ready, 27, true, complete = ready == 27)
                assertFalse(progress.contains("[СОН]"))
                assertFalse(progress.contains("пробуж", ignoreCase = true))
                assertFalse(progress.contains("удерж", ignoreCase = true))
            }
        }
        assertEquals("Проверяем 27 потоков после изменения сети…",
            wakeRecoveryStatusText(0, 27, cause = ChannelRecoveryCause.NETWORK_CHANGE))
        assertTrue(channelRecoveryProgressLog(ChannelRecoveryCause.SCREEN_WAKE, 0, 27, true).contains("удержанного"))
    }

    @Test fun networkLossReturnAndHandoverAreDistinctObservedEvents() {
        val state = ChannelRecoveryPresentation()
        state.screenWake()
        assertTrue(state.observe(1))
        state.networkChanged(ChannelRecoveryCause.NETWORK_UNAVAILABLE)
        assertEquals("Ожидание доступной связи…", wakeRecoveryStatusText(9, 27, true, state.cause))
        state.networkChanged(ChannelRecoveryCause.NETWORK_RETURNED)
        assertTrue(state.observe(2))
        assertEquals("Проверяем 27 потоков после возвращения связи…", wakeRecoveryStatusText(0, 27, true, state.cause))
        state.networkChanged()
        assertEquals("Проверяем 27 потоков после изменения сети…", wakeRecoveryStatusText(0, 27, true, state.cause))
    }

    @Test fun channelCheckCannotHideNoNetworkStoppingOrAnError() {
        for (state in TunnelPowerVisualState.entries) {
            assertFalse(shouldShowChannelRecoveryProgress(state, checking = false))
            assertEquals(state in setOf(TunnelPowerVisualState.Connecting, TunnelPowerVisualState.Connected),
                shouldShowChannelRecoveryProgress(state, checking = true))
        }
    }
}
