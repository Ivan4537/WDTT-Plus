package com.wdtt.plus

import com.wdtt.plus.ui.ImmediateSetting
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class ImmediateSettingTest {
    @Test fun updatesBeforeStorageFinishesAndIgnoresDelayedOldValues() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(false, 0))
        val started = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        state.change(true, this, {
            started.complete(Unit)
            release.await()
            SavedUiSetting(it, 1)
        }, { fail("unexpected save failure") })
        assertTrue(state.value)
        started.await()
        state.observe(SavedUiSetting(false, 0))
        assertTrue(state.value)
        release.complete(Unit)
        state.awaitSaved()
        state.observe(SavedUiSetting(false, 0))
        assertTrue(state.value)
        state.observe(SavedUiSetting(true, 1))
        state.observe(SavedUiSetting(false, 2))
        assertFalse(state.value) // A later external change must still be visible.
    }

    @Test fun rapidOnOffWritesKeepClickOrderAndDoNotBounceToIntermediateOn() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(false, 0))
        val started = CompletableDeferred<Unit>()
        val firstRelease = CompletableDeferred<Unit>()
        val secondRelease = CompletableDeferred<Unit>()
        val writes = mutableListOf<Boolean>()
        state.change(true, this, {
            writes += it
            started.complete(Unit)
            firstRelease.await()
            SavedUiSetting(it, 1)
        }, { fail("unexpected first save failure") })
        started.await()
        state.change(false, this, {
            writes += it
            secondRelease.await()
            SavedUiSetting(it, 2)
        }, { fail("unexpected second save failure") })
        assertFalse(state.value)
        firstRelease.complete(Unit)
        state.observe(SavedUiSetting(true, 1))
        assertFalse(state.value)
        secondRelease.complete(Unit)
        state.awaitSaved()
        assertEquals(listOf(true, false), writes)
        state.observe(SavedUiSetting(true, 1))
        assertFalse(state.value)
        state.observe(SavedUiSetting(false, 2))
        assertFalse(state.value)
    }

    @Test fun failedSaveRollsBackAndBlocksStartingWithAnUnsavedSetting() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(false, 4))
        var failures = 0
        state.change(true, this, { throw java.io.IOException("fixture-private-detail") }, { failures++ })
        val failed = runCatching { state.awaitSaved() }
        assertTrue(failed.isFailure)
        assertFalse(state.value)
        assertEquals(1, failures)
        assertFalse(failed.exceptionOrNull()?.message.orEmpty().contains("fixture-private-detail"))
        state.change(true, this, { SavedUiSetting(it, 5) }, { failures++ })
        state.awaitSaved()
        assertTrue(state.value)
        assertEquals(1, failures)
    }

    @Test fun validationCanRejectTheRequestedValueWithoutPretendingItWasSaved() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(false, 0))
        state.change(true, this, { SavedUiSetting(false, 1) }, { fail("unexpected save failure") })
        state.awaitSaved()
        assertFalse(state.value)
        state.observe(SavedUiSetting(false, 1))
        assertFalse(state.value)
    }

    @Test fun failureOfOlderRequestDoesNotUndoNewerChoice() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(true, 0))
        val started = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        var failures = 0
        state.change(false, this, {
            started.complete(Unit)
            release.await()
            throw java.io.IOException("fixture-error")
        }, { failures++ })
        started.await()
        state.change(true, this, { SavedUiSetting(it, 1) }, { failures++ })
        release.complete(Unit)
        state.awaitSaved()
        assertTrue(state.value)
        assertEquals(1, failures)
    }

    @Test fun failedSecondWriteRollsBackToCommittedFirstWriteDespiteAnOldUiSnapshot() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(false, 0))
        val started = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        state.change(true, this, {
            started.complete(Unit)
            release.await()
            SavedUiSetting(it, 1)
        }, {})
        started.await()
        state.change(false, this, { throw java.io.IOException("fixture-error") }, {})
        release.complete(Unit)
        assertTrue(runCatching { state.awaitSaved() }.isFailure)
        assertTrue(state.value)
        state.observe(SavedUiSetting(false, 0))
        assertTrue(state.value)
        state.observe(SavedUiSetting(true, 1))
        assertTrue(state.value)
    }

    @Test fun failedWriteRollsBackToAnExternalSavedChangeRatherThanTheInitialValue() = runBlocking {
        val state = ImmediateSetting(SavedUiSetting(false, 0))
        state.observe(SavedUiSetting(true, 3))
        state.change(false, this, { throw java.io.IOException("fixture-error") }, {})
        assertTrue(runCatching { state.awaitSaved() }.isFailure)
        assertTrue(state.value)
    }
}
