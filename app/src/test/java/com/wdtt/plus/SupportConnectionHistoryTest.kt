package com.wdtt.plus

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.nio.file.Files
import org.junit.Assert.*
import org.junit.Test

class SupportConnectionHistoryTest {
    @Test fun restartKeepsClosedAttemptAndLastServerResponse() {
        var now = 1000L
        val original = SupportHistoryRecorder(processSession = "first", clock = { now })
        val id = original.begin(2, true, true)
        original.nativeEvent(id, "READY 7 h2", 7)
        original.channels(id, 8)
        now = 2000
        original.end(id, SupportAttemptReason.USER)
        val directory = Files.createTempDirectory("wdtt-support-history").toFile()
        try {
            val file = SupportHistoryFile(directory.resolve("history.bin"))
            file.write(original.snapshot())
            val restored = SupportHistoryRecorder(file.read(), "second", clock = { now })
            restored.processStarted()
            assertEquals(original.snapshot(), restored.snapshot())
            val next = restored.begin(1, false, false)
            assertTrue(next > id)
            assertEquals("h2", restored.snapshot().lastResponse?.path)
            assertEquals(2, restored.snapshot().lastResponse?.profile)
            assertEquals(8, original.snapshot().attempt?.maxChannels)
            assertTrue(directory.resolve("history.bin").length() < 64 * 1024)
        } finally { directory.deleteRecursively() }
    }

    @Test fun missingTerminalRecordDoesNotInventTimeOrKillReason() {
        val original = SupportHistoryRecorder(processSession = "first", clock = { 1000 })
        original.begin(0, false, false)
        val restored = SupportHistoryRecorder(original.snapshot(), "second", clock = { 9000 })
        restored.processStarted()
        assertEquals(SupportAttemptResult.END_NOT_RECORDED, restored.snapshot().attempt?.result)
        assertEquals(0L, restored.snapshot().attempt?.endedAt)
        assertEquals(SupportAttemptReason.NONE, restored.snapshot().attempt?.endReason)
        assertEquals(SupportHistoryEvent.PREVIOUS_PROCESS_END_UNKNOWN, restored.snapshot().entries.last().kind)
    }

    @Test fun oldAttemptOldEpochAndUntrustedPayloadCannotChangeNewAttempt() {
        val recorder = SupportHistoryRecorder(processSession = "process", clock = { 1000 })
        val old = recorder.begin(0, false, false)
        val current = recorder.begin(1, true, false)
        val baseline = recorder.snapshot()
        recorder.nativeEvent(old, "READY 9 udp", 9)
        recorder.channels(old, 100)
        recorder.end(old, SupportAttemptReason.CRITICAL, true)
        recorder.event(SupportHistoryEvent.NATIVE_EXIT, old)
        recorder.nativeEvent(current, "FAILED 8 h2 turn timeout 1000", 9)
        recorder.nativeEvent(current, "FAILED 9 https://fixture-secret turn timeout 1000", 9)
        recorder.nativeEvent(current, "FAILED 9 h2 turn password=fixture-secret 1000", 9)
        assertEquals(baseline, recorder.snapshot())
        recorder.nativeEvent(current, "FAILED 9 h2 turn network 1000", 9)
        assertEquals("network", recorder.snapshot().attempt?.failure)
        assertEquals(SupportAttemptResult.CONNECTING, recorder.snapshot().attempt?.result)
    }

    @Test fun recordsAreBoundedAndStatsOnlyPersistNewHighWaterMark() {
        var now = 0L
        var writes = 0
        val recorder = SupportHistoryRecorder(processSession = "process", clock = { ++now }, changed = { writes++ })
        val id = recorder.begin(0, false, false)
        recorder.channels(id, 1)
        val afterFirst = writes
        repeat(100) { recorder.channels(id, 1) }
        assertEquals(afterFirst, writes)
        recorder.channels(id, 36)
        assertEquals(36, recorder.snapshot().attempt?.maxChannels)
        assertTrue(writes > afterFirst)
        repeat(100) { recorder.event(if (it % 2 == 0) SupportHistoryEvent.SCREEN_ON else SupportHistoryEvent.SCREEN_OFF) }
        assertEquals(50, recorder.snapshot().entries.size)
        assertTrue(recorder.snapshot().entries.zipWithNext().all { it.first.time <= it.second.time })
    }

    @Test fun truncatedAndUnknownStorageFormatsAreRejected() {
        for (bytes in listOf(byteArrayOf(1, 2), ByteArrayOutputStream().also {
            DataOutputStream(it).writeInt(999)
        }.toByteArray())) {
            assertTrue(runCatching { SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(bytes))) }.isFailure)
        }
    }

    @Test fun problemSnapshotRoundTripsAndStaleSnapshotDoesNotOverwriteIt() {
        val recorder = SupportHistoryRecorder(processSession = "process", clock = { 1000 })
        val id = recorder.begin(0, false, false)
        val problem = SupportProblemSnapshot(1001, id, 0, SupportAttemptReason.TRAFFIC_FAILURE,
            false, true, false, false, 50, true, false, "cellular", true, true,
            "25001", 4, "udp", true, true, false, "hold_connection")
        recorder.problem(problem)
        recorder.problem(problem.copy(time = 2000, activeChannels = 0))
        assertEquals(problem, recorder.snapshot().problem)
        val bytes = ByteArrayOutputStream()
        SupportHistoryCodec.write(DataOutputStream(bytes), recorder.snapshot())
        assertEquals(recorder.snapshot(), SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(bytes.toByteArray()))))
        recorder.begin(1, true, true)
        recorder.problem(problem.copy(time = 9000))
        assertEquals(problem, recorder.snapshot().problem)
    }

    @Test fun olderSnapshotHasUnknownScreenModeAndArbitraryModeIsRejected() {
        val problem = SupportProblemSnapshot(1001, 1, 0, SupportAttemptReason.TRAFFIC_FAILURE,
            false, true, false, false, 50, true, false, "cellular", true, true,
            "25001", 4, "udp", true, true, false, "hold_connection")
        fun encode(value: SupportProblemSnapshot) = ByteArrayOutputStream().also {
            SupportHistoryCodec.write(DataOutputStream(it), SupportHistorySnapshot(problem = value))
        }.toByteArray()
        // Version 2 lacks screen mode, the version 4 account flag and version 5 Teams flag.
        val legacy = encode(problem).dropLast(4 + problem.screenOffMode.length).toByteArray()
        legacy[3] = 2
        val restored = SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(legacy)))
        assertEquals("unknown", restored.problem?.screenOffMode)
        assertTrue(runCatching {
            SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(encode(problem.copy(screenOffMode = "fixture-secret")))))
        }.isFailure)
    }

    @Test fun vkModeSurvivesProcessRestartAndStaysWithTheFailedAttempt() {
        for (authorized in listOf(true, false)) {
            val recorder = SupportHistoryRecorder(processSession = "first", clock = { 1000 })
            val id = recorder.begin(2, false, false, vkAuthorized = authorized)
            val problem = SupportProblemSnapshot(1001, id, 2, SupportAttemptReason.START_ERROR,
                true, false, false, false, 50, true, false, "wifi", true, false,
                "", 0, "", false, false, false, vkAuthorized = authorized)
            recorder.problem(problem)
            val bytes = ByteArrayOutputStream().also {
                SupportHistoryCodec.write(DataOutputStream(it), recorder.snapshot())
            }.toByteArray()
            val restored = SupportHistoryRecorder(
                SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(bytes))), "second", clock = { 2000 })
            restored.processStarted()
            assertEquals(authorized, restored.snapshot().attempt?.vkAuthorized)
            assertEquals(authorized, restored.snapshot().problem?.vkAuthorized)
            restored.begin(0, true, false, vkAuthorized = !authorized)
            assertEquals(!authorized, restored.snapshot().attempt?.vkAuthorized)
            assertEquals(authorized, restored.snapshot().problem?.vkAuthorized)
            assertEquals(2, restored.snapshot().problem?.profile)
        }
    }

    @Test fun legacyAttemptsKeepUnknownVkModeInsteadOfInventingAnonymous() {
        for (version in 1..3) {
            val bytes = ByteArrayOutputStream().also { raw ->
                DataOutputStream(raw).apply {
                    writeInt(version); writeLong(1); writeBoolean(true)
                    writeLong(1); writeUTF("old-process"); writeInt(1)
                    writeBoolean(false); writeBoolean(false); writeLong(1000); writeLong(0)
                    writeUTF("CONNECTING"); writeUTF("NONE")
                    writeUTF(""); writeUTF(""); writeUTF(""); writeInt(0)
                    writeBoolean(false); writeInt(0)
                    if (version >= 2) writeBoolean(false)
                }
            }.toByteArray()
            val snapshot = SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(bytes)))
            assertNull(snapshot.attempt?.vkAuthorized)
            assertEquals("не зафиксирован", vkCallModeTitle(snapshot.attempt?.vkAuthorized))
        }
    }

    @Test fun teamsFailureRemainsDistinctAfterRestartAndAnotherProfile() {
        val recorder = SupportHistoryRecorder(processSession = "first", clock = { 1000 })
        val id = recorder.begin(1, false, false, vkAuthorized = false, vkTeams = true)
        recorder.teamsFailure(id, "call", "API_1107")
        recorder.teamsFailure(id, "fixture-secret", "NETWORK")
        recorder.teamsFailure(id, "call", "token=fixture-secret")
        val bytes = ByteArrayOutputStream().also { SupportHistoryCodec.write(DataOutputStream(it), recorder.snapshot()) }.toByteArray()
        val loaded = SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(bytes)))
        assertTrue(loaded.attempt!!.vkTeams)
        assertEquals("teams_call", loaded.attempt.stage)
        assertEquals("API_1107", loaded.attempt.failure)
        val second = SupportHistoryRecorder(loaded, "second", clock = { 2000 })
        second.processStarted()
        second.begin(0, false, false, vkAuthorized = true)
        assertFalse(second.snapshot().attempt!!.vkTeams)
        assertEquals("API_1107", second.snapshot().entries.first { it.stage == "teams_call" }.failure)
    }

    @Test fun versionFourKeepsAccountModeAndDoesNotInventTeams() {
        val bytes = ByteArrayOutputStream().also { raw ->
            DataOutputStream(raw).apply {
                writeInt(4); writeLong(1); writeBoolean(true)
                writeLong(1); writeUTF("old-process"); writeInt(0)
                writeBoolean(false); writeBoolean(false); writeLong(1000); writeLong(0)
                writeUTF("CONNECTING"); writeUTF("NONE")
                writeUTF(""); writeUTF(""); writeUTF(""); writeInt(0)
                writeByte(1)
                writeBoolean(false); writeInt(0); writeBoolean(false)
            }
        }.toByteArray()
        val loaded = SupportHistoryCodec.read(DataInputStream(ByteArrayInputStream(bytes)))
        assertEquals(true, loaded.attempt?.vkAuthorized)
        assertEquals(false, loaded.attempt?.vkTeams)
    }
}
