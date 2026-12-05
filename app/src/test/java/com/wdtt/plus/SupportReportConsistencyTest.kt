package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class SupportReportConsistencyTest {
    private val stable = SupportCollectionState(0, 0, true, TunnelTransition.IDLE, 1)
    @Test fun detectsReturnToOriginalProfileOrNetworkWithinCollection() {
        assertEquals(DeviceCheckSeverity.Warning, supportCollectionConsistencyItem(stable, stable, 1000, 2000, 1000, 2, 0).severity)
        assertEquals(DeviceCheckSeverity.Warning, supportCollectionConsistencyItem(stable, stable, 1000, 2000, 1000, 0, 2).severity)
        assertEquals(DeviceCheckSeverity.Warning, supportCollectionConsistencyItem(stable, stable.copy(historyRevision = 2), 1000, 2000, 1000, 0, 0).severity)
    }
    @Test fun unavailableNetworkObservationIsExplicitAndDoesNotImplyStableNetwork() {
        val item = supportCollectionConsistencyItem(stable, stable, 1000, 2000, 1000, 0, null)
        assertEquals(DeviceCheckSeverity.Info, item.severity)
        assertTrue(item.details.contains("наблюдение недоступно"))
        assertTrue(item.details.contains("не одного атомарного снимка"))
    }
}
