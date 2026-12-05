package com.wdtt.plus

import org.junit.Assert.assertEquals
import org.junit.Test

class HashCheckGateTest {
    @Test fun repeatChecksWaitThirtySecondsWithoutBlockingTheFirstCheck() {
        assertEquals(0L, hashCheckRetryDelay(0, 100_000))
        assertEquals(30_000L, hashCheckRetryDelay(100_000, 100_000))
        assertEquals(29_999L, hashCheckRetryDelay(100_000, 100_001))
        assertEquals(0L, hashCheckRetryDelay(100_000, 130_000))
        assertEquals(0L, hashCheckRetryDelay(100_000, 200_000))
        assertEquals(30_000L, hashCheckRetryDelay(100_000, 90_000))
    }
}
