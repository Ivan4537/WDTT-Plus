package com.wdtt.plus.ui

import org.junit.Assert.*
import org.junit.Test

class VkAccountPowerWarningTest {
    @Test fun warningIsRearmedByLoweringPowerAndOnlyShownOnRelease() {
        val warning = VkAccountPowerWarning()
        warning.change(9f)
        warning.change(18f)
        warning.change(27f)
        assertTrue(warning.finish(27f))
        // Continuing upward while already above 18 does not warn again.
        warning.change(27f)
        assertFalse(warning.finish(36f))
        warning.change(36f)
        assertFalse(warning.finish(18f))
        warning.change(18f)
        assertTrue(warning.finish(27f))
    }

    @Test fun touchingThresholdThenReturningBelowItDoesNotWarn() {
        val warning = VkAccountPowerWarning()
        warning.change(9f)
        warning.change(27f)
        assertFalse(warning.finish(18f))
        warning.change(18f)
        assertTrue(warning.finish(36f))
        assertFalse(warning.finish(36f)) // A repeated finish callback is harmless.
    }

    @Test fun aDragStartingAboveThresholdDoesNotWarnForMerelyCrossingBackAndForth() {
        val warning = VkAccountPowerWarning()
        warning.change(27f)
        warning.change(9f)
        assertFalse(warning.finish(36f))
        // New screen/profile/mode uses its current starting value, without a stored seen flag.
        val reopened = VkAccountPowerWarning()
        reopened.change(9f)
        assertTrue(reopened.finish(27f))
    }
}
