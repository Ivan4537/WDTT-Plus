package com.wdtt.plus

internal const val MAX_PERIODIC_RESTART_MINUTES = 24 * 60

internal enum class BootRestoreMode(val storedValue: Int) {
    OFF(0), PREVIOUS(1), ALWAYS(2);
}

internal fun resolveBootRestoreMode(value: Int?, legacyEnabled: Boolean): BootRestoreMode =
    if (value == null) {
        if (legacyEnabled) BootRestoreMode.PREVIOUS else BootRestoreMode.OFF
    } else BootRestoreMode.entries.firstOrNull { it.storedValue == value } ?: BootRestoreMode.OFF

internal fun normalizePeriodicRestartMinutes(minutes: Int): Int =
    minutes.coerceIn(0, MAX_PERIODIC_RESTART_MINUTES)

internal data class PeriodicRestartSetting(val enabled: Boolean = false, val minutes: Int = 0) {
    val effectiveMinutes: Int get() = if (enabled) normalizePeriodicRestartMinutes(minutes) else 0
}

internal fun resolvePeriodicRestartSetting(enabled: Boolean?, minutes: Int): PeriodicRestartSetting {
    val normalized = normalizePeriodicRestartMinutes(minutes)
    return PeriodicRestartSetting(enabled = normalized > 0 && (enabled ?: true), minutes = normalized)
}

/** Contains only local lifecycle metadata, never connection credentials. */
internal data class TunnelAutomationState(
    val profile: Int? = null,
    val generation: Long = 0L,
    val bootCount: Int = -1,
    val restartElapsedMs: Long = 0L,
    val intervalMinutes: Int = 0,
    val confirmed: Boolean = false,
    val lastProfile: Int? = profile,
    val bootRestorePending: Boolean = false,
    val restartRevision: Long = 0L,
) {
    fun canAcceptControlStart(expectedGeneration: Long): Boolean = generation == expectedGeneration

    fun canRestoreService(currentBootCount: Int): Boolean =
        generation == 0L || (profile != null && bootCount == currentBootCount)

    fun canContinueRestart(expected: TunnelAutomationState, restartStarted: Boolean = false): Boolean =
        profile != null && profile == expected.profile && generation == expected.generation &&
            (restartStarted || (intervalMinutes > 0 && intervalMinutes == expected.intervalMinutes &&
                restartRevision == expected.restartRevision))

    fun canRestoreAfterBoot(mode: BootRestoreMode, currentBootCount: Int): Boolean =
        currentBootCount >= 0 && bootCount != currentBootCount && when (mode) {
            BootRestoreMode.OFF -> false
            BootRestoreMode.PREVIOUS -> confirmed && profile != null &&
                bootCount >= 0 && bootCount == currentBootCount - 1
            BootRestoreMode.ALWAYS -> true
        }

    fun restartDeadline(interval: Int): Long? =
        if (profile == null || interval <= 0 || interval != intervalMinutes) null
        else restartElapsedMs + normalizePeriodicRestartMinutes(interval) * 60_000L
}

internal interface TunnelAutomationPersistence {
    fun read(): TunnelAutomationState
    fun write(state: TunnelAutomationState)
}

/** Serialize durable intent changes before asynchronous start/stop work. */
internal class TunnelAutomationJournal(private val persistence: TunnelAutomationPersistence) {
    @Synchronized
    fun snapshot(): TunnelAutomationState = persistence.read()

    @Synchronized
    fun start(profile: Int, bootCount: Int, elapsedMs: Long): TunnelAutomationState {
        require(profile in 0 until VPN_PROFILE_COUNT)
        val old = persistence.read()
        return old.copy(profile = profile, generation = old.generation + 1L,
            bootCount = bootCount, restartElapsedMs = elapsedMs, confirmed = false,
            lastProfile = profile, bootRestorePending = false).also(persistence::write)
    }

    @Synchronized
    fun remember(profile: Int, bootCount: Int, elapsedMs: Long) {
        val old = persistence.read()
        if (old.profile != profile || old.bootCount != bootCount) start(profile, bootCount, elapsedMs)
    }

    @Synchronized
    fun stop() {
        val old = persistence.read()
        persistence.write(old.copy(profile = null, generation = old.generation + 1L,
            restartElapsedMs = 0L, confirmed = false, bootRestorePending = false))
    }

    @Synchronized
    fun acceptBoot(generation: Long, mode: BootRestoreMode, bootCount: Int, elapsedMs: Long,
        fallbackProfile: Int = 0): TunnelAutomationState? {
        val old = persistence.read()
        if (old.generation != generation || !old.canRestoreAfterBoot(mode, bootCount)) return null
        val profile = old.profile ?: old.lastProfile ?: fallbackProfile
        require(profile in 0 until VPN_PROFILE_COUNT)
        return old.copy(profile = profile, lastProfile = profile,
            generation = old.generation + 1L, bootCount = bootCount,
            restartElapsedMs = elapsedMs, bootRestorePending = true).also(persistence::write)
    }

    @Synchronized
    fun confirm(profile: Int) {
        val old = persistence.read()
        if (old.profile == profile && (!old.confirmed || old.bootRestorePending)) {
            persistence.write(old.copy(confirmed = true, bootRestorePending = false))
        }
    }

    @Synchronized
    fun cancelPendingBootRestore() {
        if (persistence.read().bootRestorePending) stop()
    }

    @Synchronized
    fun observeInterval(minutes: Int, elapsedMs: Long): TunnelAutomationState {
        val old = persistence.read()
        val interval = normalizePeriodicRestartMinutes(minutes)
        if (old.intervalMinutes == interval) return old
        return old.copy(intervalMinutes = interval, restartElapsedMs = elapsedMs,
            restartRevision = old.restartRevision + 1L).also(persistence::write)
    }

    @Synchronized
    fun restarted(generation: Long, elapsedMs: Long) {
        val old = persistence.read()
        if (old.profile != null && old.generation == generation) {
            persistence.write(old.copy(restartElapsedMs = elapsedMs))
        }
    }
}

internal enum class PeriodicRestartDecision { IGNORE, DEFER, RESTART }

internal fun periodicRestartDecision(
    state: TunnelAutomationState,
    intervalMinutes: Int,
    generation: Long,
    deadlineElapsedMs: Long,
    nowElapsedMs: Long,
    running: Boolean,
    transitioning: Boolean,
    paused: Boolean,
    trustedWifiWaiting: Boolean,
    captchaActive: Boolean,
    vpnSlotYieldRequested: Boolean,
    networkAvailable: Boolean,
    stopRequested: Boolean,
): PeriodicRestartDecision {
    val deadline = state.restartDeadline(intervalMinutes)
    if (stopRequested || deadline == null || state.generation != generation ||
        deadlineElapsedMs != deadline || nowElapsedMs < deadline) return PeriodicRestartDecision.IGNORE
    if (!running || transitioning || paused || trustedWifiWaiting || captchaActive ||
        vpnSlotYieldRequested || !networkAvailable) return PeriodicRestartDecision.DEFER
    return PeriodicRestartDecision.RESTART
}

internal enum class TunnelControlCommand { CONNECT, DISCONNECT }
internal enum class TunnelControlDecision { START, STOP, NO_OP, WAIT_FOR_STOP }

internal fun tunnelControlDecision(
    command: TunnelControlCommand,
    running: Boolean,
    starting: Boolean,
    stopping: Boolean,
    waiting: Boolean,
    desiredProfile: Int?,
): TunnelControlDecision = when (command) {
    TunnelControlCommand.CONNECT -> when {
        stopping -> TunnelControlDecision.WAIT_FOR_STOP
        running || starting || waiting -> TunnelControlDecision.NO_OP
        else -> TunnelControlDecision.START
    }
    TunnelControlCommand.DISCONNECT ->
        if (stopping || !(running || starting || waiting || desiredProfile != null)) {
            TunnelControlDecision.NO_OP
        } else TunnelControlDecision.STOP
}
