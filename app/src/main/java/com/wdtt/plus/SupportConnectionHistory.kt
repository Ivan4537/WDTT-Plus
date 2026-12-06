package com.wdtt.plus

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.FileOutputStream
import java.nio.file.Files
import java.nio.file.StandardCopyOption

internal enum class SupportAttemptResult { CONNECTING, CHANNELS_ACTIVE, STOPPED, FAILED, END_NOT_RECORDED }
internal enum class SupportHistoryEvent {
    ATTEMPT_STARTED, PATH_TRY, SERVER_RESPONSE, CHANNEL_FAILURE, CHANNELS_ACTIVE,
    ATTEMPT_ENDED, PREVIOUS_PROCESS_END_UNKNOWN, SCREEN_OFF, SCREEN_ON,
    NETWORK_LOST_OR_SUSPENDED, NETWORK_RETURNED, NETWORK_CHANGED,
    VPN_INTERFACE_LOST, VPN_SLOT_TRANSFERRED, VPN_INTERFACE_UP, VPN_INTERFACE_DOWN,
    RECOVERY_STARTED, RECOVERY_CONFIRMED, RECOVERY_PARTIAL, RECOVERY_FAILED,
    TRANSPORT_PAUSED, NATIVE_EXIT,
    PROBLEM_OBSERVED,
    NETWORK_CONFIRMED,
}
internal enum class SupportAttemptReason {
    NONE, USER, SHORTCUT, RESTART, SETTINGS, START_ERROR, NATIVE_EXIT,
    CRITICAL, CAPTCHA, TRUSTED_WIFI, RESTORE_FAILED, SERVICE_DESTROYED, ACCESS_EXPIRED, VPN_EXTERNAL,
    TRAFFIC_FAILURE,
}
internal data class SupportProblemSnapshot(
    val time: Long, val attemptId: Long, val profile: Int, val reason: SupportAttemptReason,
    val interactive: Boolean?, val doze: Boolean?, val savingPower: Boolean?,
    val charging: Boolean?, val batteryPercent: Int, val batteryUnrestricted: Boolean?, val backgroundRestricted: Boolean?,
    val networkType: String, val networkValidated: Boolean?, val networkSuspended: Boolean?, val operatorCode: String,
    val activeChannels: Int, val path: String, val recovering: Boolean, val offline: Boolean, val paused: Boolean,
    val screenOffMode: String = "unknown",
    val vkAuthorized: Boolean? = null,
    val vkTeams: Boolean = false,
)
internal data class SupportConnectionAttempt(
    val id: Long, val processSession: String, val profile: Int, val streamOnly: Boolean,
    val masque: Boolean, val startedAt: Long, val endedAt: Long = 0,
    val result: SupportAttemptResult = SupportAttemptResult.CONNECTING,
    val endReason: SupportAttemptReason = SupportAttemptReason.NONE,
    val path: String = "", val stage: String = "", val failure: String = "",
    val maxChannels: Int = 0,
    val vkAuthorized: Boolean? = null,
    val vkTeams: Boolean = false,
)
internal data class SupportHistoryEntry(
    val time: Long, val attemptId: Long, val profile: Int, val kind: SupportHistoryEvent,
    val path: String = "", val stage: String = "", val failure: String = "",
)
internal data class SupportServerResponse(val time: Long, val profile: Int, val path: String)
internal data class SupportHistorySnapshot(
    val revision: Long = 0, val attempt: SupportConnectionAttempt? = null,
    val lastResponse: SupportServerResponse? = null, val entries: List<SupportHistoryEntry> = emptyList(),
    val problem: SupportProblemSnapshot? = null,
)

// Closed fields only: raw native lines, profile names, URLs and credentials are never retained.
internal class SupportHistoryRecorder(
    initial: SupportHistorySnapshot = SupportHistorySnapshot(),
    private val processSession: String,
    private val clock: () -> Long = System::currentTimeMillis,
    private val changed: () -> Unit = {},
) {
    private var state = initial
    @Synchronized fun snapshot(): SupportHistorySnapshot = state

    @Synchronized fun processStarted() {
        val old = state.attempt ?: return
        if (old.endedAt == 0L && old.processSession != processSession && old.result != SupportAttemptResult.END_NOT_RECORDED) {
            state = state.copy(attempt = old.copy(result = SupportAttemptResult.END_NOT_RECORDED))
            append(SupportHistoryEvent.PREVIOUS_PROCESS_END_UNKNOWN)
        }
    }

    @Synchronized fun begin(profile: Int, streamOnly: Boolean, masque: Boolean, vkAuthorized: Boolean? = null, vkTeams: Boolean = false): Long {
        val old = state.attempt
        if (old != null && old.processSession == processSession && old.endedAt == 0L) {
            end(old.id, SupportAttemptReason.RESTART)
        }
        val id = (old?.id ?: 0L) + 1L
        state = state.copy(attempt = SupportConnectionAttempt(id, processSession, profile, streamOnly, masque, clock(), vkAuthorized = vkAuthorized, vkTeams = vkTeams))
        append(SupportHistoryEvent.ATTEMPT_STARTED)
        return id
    }

    @Synchronized fun nativeEvent(id: Long, event: String, epoch: Long) {
        val attempt = current(id) ?: return
        // Shares the UI parser's strict path/stage/reason and network epoch validation.
        if (connectionEventLog(event, epoch) == null) return
        val parts = event.trim().split(' ')
        when (parts[0]) {
            "TRY" -> {
                if (attempt.path == parts[1] && attempt.stage == "turn" && attempt.failure.isEmpty()) return
                state = state.copy(attempt = attempt.copy(path = parts[1], stage = "turn", failure = ""))
                append(SupportHistoryEvent.PATH_TRY, parts[1])
            }
            "READY" -> {
                // A server response proves a path response, not usable application traffic.
                if (attempt.path == parts[2] && attempt.stage == "confirmation" && attempt.failure.isEmpty()) return
                state = state.copy(attempt = attempt.copy(path = parts[2], stage = "confirmation", failure = ""),
                    lastResponse = SupportServerResponse(clock(), attempt.profile, parts[2]))
                append(SupportHistoryEvent.SERVER_RESPONSE, parts[2])
            }
            "FAILED" -> {
                if (attempt.path == parts[2] && attempt.stage == parts[3] && attempt.failure == parts[4]) return
                state = state.copy(attempt = attempt.copy(path = parts[2], stage = parts[3], failure = parts[4]))
                append(SupportHistoryEvent.CHANNEL_FAILURE, parts[2], parts[3], parts[4])
            }
        }
    }

    @Synchronized fun channels(id: Long, count: Int) {
        val attempt = current(id) ?: return
        val bounded = count.coerceIn(0, 500)
        if (bounded <= attempt.maxChannels) return
        state = state.copy(attempt = attempt.copy(maxChannels = bounded, result = SupportAttemptResult.CHANNELS_ACTIVE))
        append(SupportHistoryEvent.CHANNELS_ACTIVE)
    }

    @Synchronized fun teamsFailure(id: Long, stage: String, code: String) {
        val attempt = current(id) ?: return
        if (!attempt.vkTeams || stage !in teamsCredentialStages || !validTeamsFailureCode(code)) return
        state = state.copy(attempt = attempt.copy(stage = "teams_$stage", failure = code))
        append(SupportHistoryEvent.CHANNEL_FAILURE, stage = "teams_$stage", failure = code)
    }

    @Synchronized fun end(id: Long, reason: SupportAttemptReason, failed: Boolean = false) {
        val attempt = current(id) ?: return
        state = state.copy(attempt = attempt.copy(endedAt = clock(), endReason = reason,
            result = if (failed) SupportAttemptResult.FAILED else SupportAttemptResult.STOPPED))
        append(SupportHistoryEvent.ATTEMPT_ENDED)
    }

    @Synchronized fun event(kind: SupportHistoryEvent, attemptId: Long? = null) {
        if (attemptId != null && state.attempt?.id != attemptId) return
        append(kind, trackMutation = false)
    }

    @Synchronized fun problem(value: SupportProblemSnapshot) {
        if (value.attemptId > 0 && state.attempt?.id != value.attemptId) return
        // Preserve the first observed failure of this attempt, before delayed
        // recovery/stop changes screen, network and channel counters.
        if (state.problem?.attemptId == value.attemptId) return
        state = state.copy(problem = value)
        append(SupportHistoryEvent.PROBLEM_OBSERVED)
    }

    private fun current(id: Long): SupportConnectionAttempt? = state.attempt?.takeIf {
        it.id == id && it.processSession == processSession && it.endedAt == 0L &&
            it.result != SupportAttemptResult.END_NOT_RECORDED
    }

    private fun append(kind: SupportHistoryEvent, path: String = "", stage: String = "", failure: String = "", trackMutation: Boolean = true) {
        val attempt = state.attempt
        val entry = SupportHistoryEntry(clock(), attempt?.id ?: 0L, attempt?.profile ?: -1, kind, path, stage, failure)
        val previous = state.entries.lastOrNull()
        if (previous != null && entry.copy(time = previous.time) == previous &&
            entry.time - previous.time in 0..2_000) {
            if (trackMutation) { state = state.copy(revision = state.revision + 1); changed() }
            return
        }
        state = state.copy(revision = state.revision + 1L, entries = (state.entries + entry).takeLast(50))
        changed()
    }
}

internal object SupportHistoryCodec {
    private val paths = setOf("", "udp", "tcp", "tls", "tls-front", "h2", "h3")
    private val stages = setOf("", "turn", "dtls", "registration", "protocol", "confirmation", "active") + teamsCredentialStages.keys.map { "teams_$it" }
    private val failures = setOf("", "timeout", "network", "closed", "limit", "capacity", "auth", "protocol", "interrupted")
    fun write(out: DataOutputStream, value: SupportHistorySnapshot) {
        out.writeInt(5)
        out.writeLong(value.revision)
        out.writeBoolean(value.attempt != null)
        value.attempt?.let { a ->
            out.writeLong(a.id); out.writeUTF(a.processSession); out.writeInt(a.profile)
            out.writeBoolean(a.streamOnly); out.writeBoolean(a.masque); out.writeLong(a.startedAt); out.writeLong(a.endedAt)
            out.writeUTF(a.result.name); out.writeUTF(a.endReason.name)
            out.writeUTF(a.path); out.writeUTF(a.stage); out.writeUTF(a.failure); out.writeInt(a.maxChannels)
            out.writeByte(if (a.vkAuthorized == null) -1 else if (a.vkAuthorized) 1 else 0)
            out.writeBoolean(a.vkTeams)
        }
        out.writeBoolean(value.lastResponse != null)
        value.lastResponse?.let { out.writeLong(it.time); out.writeInt(it.profile); out.writeUTF(it.path) }
        out.writeInt(value.entries.size)
        value.entries.forEach {
            out.writeLong(it.time); out.writeLong(it.attemptId); out.writeInt(it.profile); out.writeUTF(it.kind.name)
            out.writeUTF(it.path); out.writeUTF(it.stage); out.writeUTF(it.failure)
        }
        out.writeBoolean(value.problem != null)
        value.problem?.let { p ->
            fun flag(value: Boolean?) = out.writeByte(if (value == null) -1 else if (value) 1 else 0)
            out.writeLong(p.time); out.writeLong(p.attemptId); out.writeInt(p.profile); out.writeUTF(p.reason.name)
            flag(p.interactive); flag(p.doze); flag(p.savingPower); flag(p.charging); out.writeInt(p.batteryPercent)
            flag(p.batteryUnrestricted); flag(p.backgroundRestricted)
            out.writeUTF(p.networkType); flag(p.networkValidated); flag(p.networkSuspended); out.writeUTF(p.operatorCode)
            out.writeInt(p.activeChannels); out.writeUTF(p.path); out.writeBoolean(p.recovering); out.writeBoolean(p.offline); out.writeBoolean(p.paused)
            out.writeUTF(p.screenOffMode)
            out.writeByte(if (p.vkAuthorized == null) -1 else if (p.vkAuthorized) 1 else 0)
            out.writeBoolean(p.vkTeams)
        }
    }
    fun read(input: DataInputStream): SupportHistorySnapshot {
        val version = input.readInt().also { require(it in 1..5) }
        val revision = input.readLong().also { require(it >= 0) }
        fun path() = input.readUTF().also { require(it in paths) }
        fun stage() = input.readUTF().also { require(it in stages) }
        fun failure() = input.readUTF().also { require(it in failures || validTeamsFailureCode(it)) }
        fun flag(): Boolean? = when (input.readByte().toInt()) { -1 -> null; 0 -> false; 1 -> true; else -> error("invalid flag") }
        val attempt = if (input.readBoolean()) SupportConnectionAttempt(
            input.readLong().also { require(it > 0) }, input.readUTF().also { require(it.matches(Regex("[A-Za-z0-9-]{1,64}"))) },
            input.readInt().also { require(it in 0..99) }, input.readBoolean(), input.readBoolean(),
            input.readLong(), input.readLong(), SupportAttemptResult.valueOf(input.readUTF()),
            SupportAttemptReason.valueOf(input.readUTF()), path(), stage(), failure(),
            input.readInt().also { require(it in 0..500) },
            if (version >= 4) flag() else null,
            if (version >= 5) input.readBoolean() else false,
        ) else null
        val response = if (input.readBoolean()) SupportServerResponse(input.readLong(), input.readInt(), path()) else null
        val count = input.readInt().also { require(it in 0..50) }
        val entries = List(count) { SupportHistoryEntry(input.readLong(), input.readLong(), input.readInt(),
            SupportHistoryEvent.valueOf(input.readUTF()), path(), stage(), failure()) }
        val problem = if (version >= 2 && input.readBoolean()) SupportProblemSnapshot(
            input.readLong(), input.readLong(), input.readInt(), SupportAttemptReason.valueOf(input.readUTF()),
            flag(), flag(), flag(), flag(), input.readInt().also { require(it in -1..100) }, flag(), flag(),
            input.readUTF().also { require(it in setOf("none", "wifi", "cellular", "ethernet", "other", "unknown")) },
            flag(), flag(), input.readUTF().also { require(it.isEmpty() || it.matches(Regex("[0-9]{5,6}"))) },
            input.readInt().also { require(it in 0..500) }, path(), input.readBoolean(), input.readBoolean(), input.readBoolean(),
            if (version >= 3) input.readUTF().also { require(it in setOf("unknown", "balanced", "hold_connection", "save_battery")) } else "unknown",
            if (version >= 4) flag() else null,
            if (version >= 5) input.readBoolean() else false,
        ) else null
        require(input.read() == -1)
        return SupportHistorySnapshot(revision, attempt, response, entries, problem)
    }
}

internal class SupportHistoryFile(private val file: File) {
    fun read(): SupportHistorySnapshot {
        if (!file.exists()) return SupportHistorySnapshot()
        require(!Files.isSymbolicLink(file.toPath()) && file.isFile && file.length() <= 64 * 1024)
        return file.inputStream().use { SupportHistoryCodec.read(DataInputStream(it)) }
    }
    fun write(snapshot: SupportHistorySnapshot) {
        val temporary = File.createTempFile("support-history-", ".tmp", file.parentFile)
        try {
            check(temporary.setReadable(false, false) && temporary.setWritable(false, false))
            check(temporary.setReadable(true, true) && temporary.setWritable(true, true))
            FileOutputStream(temporary).use { stream ->
                val out = DataOutputStream(stream)
                SupportHistoryCodec.write(out, snapshot)
                out.flush(); stream.fd.sync()
            }
            Files.move(temporary.toPath(), file.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
        } finally { temporary.delete() }
    }
}
