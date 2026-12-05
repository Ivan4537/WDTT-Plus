package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class ServerClientLifecycleTest {
    @Test fun expiryBlocksAccessExactlyAtDeadlineButKeepsAnUnscheduledRecord() {
        assertFalse(isServerClientExpired(100, 99))
        assertTrue(isServerClientExpired(100, 100))
        assertTrue(shouldKeepServerClientRecord(100, 0, 100))
        assertTrue(shouldKeepServerClientRecord(100, 0, 1_000_000))
        assertFalse(isServerClientExpired(0, 1_000_000))
    }

    @Test fun manualCleanupHonorsAnExplicitFutureDeletionDate() {
        assertFalse(isServerClientCleanable(100, 0, 99))
        assertTrue(isServerClientCleanable(100, 0, 100))
        assertFalse(isServerClientCleanable(100, 200, 199))
        assertTrue(isServerClientCleanable(100, 200, 200))
        assertFalse(isServerClientCleanable(0, 0, 1_000_000))
    }

    @Test fun backupImportKeepsDefaultExpiredAndExplicitlyRetainedClients() {
        assertTrue(shouldKeepServerClientRecord(100, 0, 150))
        assertTrue(shouldKeepServerClientRecord(100, 200, 199))
        assertFalse(shouldKeepServerClientRecord(100, 200, 200))
        assertFalse(shouldKeepServerClientRecord(100, 100, 100))
        assertTrue(shouldKeepServerClientRecord(0, 0, 1_000_000))
        assertFalse(shouldKeepServerClientRecord(-1, 0, 150))
    }
}
