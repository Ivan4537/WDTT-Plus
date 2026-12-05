package com.wdtt.plus

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Test

class VpnPackageChangesTest {
    private val selected = setOf("app.excluded")
    private val applied = mapOf("com.wdtt.plus" to 1000, "app.excluded" to 1001)

    @Test fun ordinaryUpdateOfExcludedAppNeverRefreshesVpnDuringOrAfterReplacement() {
        var queries = 0
        val events = listOf(
            Triple(VpnPackageChange.REMOVED, true, null),
            Triple(VpnPackageChange.ADDED, true, 1001),
            Triple(VpnPackageChange.REPLACED, false, 1001),
        )
        for ((change, replacing, uid) in events) {
            if (shouldCheckVpnPackageChange(change, replacing)) {
                assertFalse(vpnPackageChangesAffectRouting(selected, selected, applied) {
                    queries++
                    uid
                })
            }
        }
        assertEquals(1, queries)
    }

    @Test fun unrelatedInstallDoesNotEvenQueryThePackageOrRecomputeDns() {
        assertFalse(vpnPackageChangesAffectRouting(setOf("app.other"), selected, applied) {
            fail("Unrelated installations must not trigger routing work")
            null
        })
    }

    @Test fun removalOfSelectedApplicationRefreshesAppliedRouting() {
        assertTrue(shouldCheckVpnPackageChange(VpnPackageChange.REMOVED, false))
        assertTrue(vpnPackageChangesAffectRouting(selected, selected, applied) { null })
    }

    @Test fun installationOfPreviouslyMissingSelectedApplicationRefreshesRouting() {
        assertTrue(shouldCheckVpnPackageChange(VpnPackageChange.ADDED, false))
        assertTrue(vpnPackageChangesAffectRouting(selected, selected, emptyMap()) { 1001 })
    }

    @Test fun replacementWithNewUidRefreshesEvenWhenPackageNameIsUnchanged() {
        assertTrue(vpnPackageChangesAffectRouting(selected, selected, applied) { 2001 })
    }

    @Test fun repeatedMissingPackageEventDoesNotRefreshAnAlreadyUpdatedVpn() {
        assertFalse(vpnPackageChangesAffectRouting(selected, selected, emptyMap()) { null })
    }

    @Test fun previouslyAppliedPackageIsCheckedEvenAfterSettingsHaveChanged() {
        assertTrue(vpnPackageChangesAffectRouting(selected, emptySet(), applied) { null })
    }

    @Test fun whitelistLosesRoutesOnActualRemovalAndRecoversOnInstallation() {
        val missing = resolveVpnAppRouting(true, selected, setOf("com.wdtt.plus"), "com.wdtt.plus")
        assertTrue(missing.blocksAllApps)
        assertTrue(applyVpnAppRoutingToAllowedIps(missing, listOf("0.0.0.0/0")).isEmpty())
        assertTrue(vpnPackageChangesAffectRouting(selected, selected, emptyMap()) { 2001 })
        val restored = resolveVpnAppRouting(true, selected, selected + "com.wdtt.plus", "com.wdtt.plus")
        assertFalse(restored.blocksAllApps)
        assertEquals(selected, restored.included)
    }

    @Test fun missingWhitelistAppDoesNotCauseRefreshOnUnrelatedInstallation() {
        assertFalse(vpnPackageChangesAffectRouting(setOf("app.other"), selected, emptyMap()) {
            fail("A closed whitelist must remain closed")
            null
        })
    }

    @Test fun rapidEventsAreCollectedForEachConnectionSeparately() = runBlocking {
        val worker = Job()
        val batches = mutableListOf<Pair<String, Set<String>>>()
        val done = CompletableDeferred<Unit>()
        try {
            val queue = VpnPackageRefreshQueue<String>(CoroutineScope(coroutineContext + worker), delayMs = 0L) { target, names ->
                batches += target to names
                if (batches.size == 2) done.complete(Unit)
            }
            queue.schedule("old-session", "app.one")
            queue.schedule("old-session", "app.two")
            queue.schedule("old-session", "app.one")
            queue.schedule("new-session", "app.three")
            withTimeout(5_000) { done.await() }
            assertEquals(listOf("old-session" to setOf("app.one", "app.two"), "new-session" to setOf("app.three")), batches)
        } finally {
            worker.cancelAndJoin()
        }
    }

    @Test fun eventDuringRefreshDoesNotCancelInterfaceRestoration() = runBlocking {
        val worker = Job()
        val entered = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        val done = CompletableDeferred<Unit>()
        val completed = mutableListOf<Set<String>>()
        try {
            val queue = VpnPackageRefreshQueue<String>(CoroutineScope(coroutineContext + worker), delayMs = 0L) { _, names ->
                if (names == setOf("app.one")) {
                    entered.complete(Unit)
                    release.await()
                }
                completed += names
                if (completed.size == 2) done.complete(Unit)
            }
            queue.schedule("session", "app.one")
            withTimeout(5_000) { entered.await() }
            queue.schedule("session", "app.two")
            release.complete(Unit)
            withTimeout(5_000) { done.await() }
            assertEquals(listOf(setOf("app.one"), setOf("app.two")), completed)
        } finally {
            worker.cancelAndJoin()
        }
    }
}
