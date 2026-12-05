package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class TunnelAutomationPolicyTest {
    private class MemoryPersistence : TunnelAutomationPersistence {
        var state = TunnelAutomationState()
        override fun read() = state
        override fun write(state: TunnelAutomationState) { this.state = state }
    }

    @Test fun `fresh install and disabled settings never restore or restart`() {
        val state = TunnelAutomationState()
        assertFalse(state.canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 1))
        assertNull(state.restartDeadline(60))
        assertFalse(state.copy(profile = 1, bootCount = 1).canRestoreAfterBoot(BootRestoreMode.OFF, 2))
        assertEquals(0, normalizePeriodicRestartMinutes(-1))
        assertEquals(24 * 60, normalizePeriodicRestartMinutes(Int.MAX_VALUE))
    }

    @Test fun `boot restores the connected profile once without following UI selection`() {
        val persistence = MemoryPersistence()
        val journal = TunnelAutomationJournal(persistence)
        val active = journal.start(2, 10, 500_000L)
        journal.confirm(2)
        val coldJournal = TunnelAutomationJournal(persistence)
        assertTrue(coldJournal.snapshot().canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 11))
        val accepted = coldJournal.acceptBoot(active.generation, BootRestoreMode.PREVIOUS, 11, 8_000L)!!
        assertEquals(2, accepted.profile)
        assertEquals(8_000L, accepted.restartElapsedMs)
        assertNull(coldJournal.acceptBoot(active.generation, BootRestoreMode.PREVIOUS, 11, 9_000L))
        assertFalse(accepted.canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 11))
        assertFalse(accepted.canRestoreAfterBoot(BootRestoreMode.PREVIOUS, -1))
    }

    @Test fun `manual stop or VPN transfer invalidates an already queued boot request`() {
        val persistence = MemoryPersistence()
        val journal = TunnelAutomationJournal(persistence)
        val queued = journal.start(1, 3, 100L)
        journal.confirm(1)
        journal.stop()
        assertNull(journal.acceptBoot(queued.generation, BootRestoreMode.PREVIOUS, 4, 1L))
        assertNull(TunnelAutomationJournal(persistence).snapshot().profile)
        assertFalse(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 4))
    }

    @Test fun `a new explicit connection supersedes a queued boot for another profile`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        val queued = journal.start(2, 3, 100L)
        journal.confirm(2)
        journal.start(0, 4, 20L)
        assertNull(journal.acceptBoot(queued.generation, BootRestoreMode.PREVIOUS, 4, 30L))
        assertEquals(0, journal.snapshot().profile)
    }

    @Test fun `uncompleted start is never restored after reboot`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        journal.start(1, 3, 100L)
        assertFalse(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 4))
        journal.confirm(2)
        assertFalse(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 4))
        journal.confirm(1)
        assertTrue(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 4))
    }

    @Test fun `disconnect even while stopped invalidates a permission dialog and its queued start`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        val permissionGeneration = journal.snapshot().generation
        assertTrue(journal.snapshot().canAcceptControlStart(permissionGeneration))
        journal.stop()
        assertFalse(journal.snapshot().canAcceptControlStart(permissionGeneration))
        assertNull(journal.snapshot().profile)
    }

    @Test fun `sticky restore keeps timer but a new boot or new interval starts a new countdown`() {
        val persistence = MemoryPersistence()
        val journal = TunnelAutomationJournal(persistence)
        journal.start(1, 10, 1_000L)
        val state = journal.observeInterval(60, 2_000L)
        val deadline = state.restartDeadline(60)
        val recreated = TunnelAutomationJournal(persistence)
        recreated.remember(1, 10, 5_000L)
        recreated.observeInterval(60, 6_000L)
        assertEquals(deadline, recreated.snapshot().restartDeadline(60))
        recreated.remember(1, 11, 10L)
        assertEquals(3_600_010L, recreated.snapshot().restartDeadline(60))
        recreated.observeInterval(30, 100L)
        assertEquals(1_800_100L, recreated.snapshot().restartDeadline(30))
        recreated.observeInterval(0, 200L)
        assertNull(recreated.snapshot().restartDeadline(0))
        recreated.observeInterval(30, 1_000L)
        assertEquals(1_801_000L, recreated.snapshot().restartDeadline(30))
    }

    @Test fun `always starts after reboot even after manual stop but never repeats in one boot`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        journal.start(2, 10, 0L)
        journal.confirm(2)
        journal.stop()
        val stopped = journal.snapshot()
        assertFalse(stopped.canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 11))
        assertTrue(stopped.canRestoreAfterBoot(BootRestoreMode.ALWAYS, 11))
        val accepted = journal.acceptBoot(stopped.generation, BootRestoreMode.ALWAYS, 11, 5L, 0)!!
        assertEquals(2, accepted.profile)
        assertTrue(accepted.bootRestorePending)
        assertFalse(accepted.canRestoreAfterBoot(BootRestoreMode.ALWAYS, 11))
        journal.stop()
        assertFalse(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.ALWAYS, 11))
        assertTrue(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.ALWAYS, 12))
    }

    @Test fun `always uses selected profile only when no previous connection exists`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        assertNull(journal.acceptBoot(0L, BootRestoreMode.OFF, 1, 0L, 2))
        assertEquals(2, journal.acceptBoot(0L, BootRestoreMode.ALWAYS, 1, 0L, 2)!!.profile)
    }

    @Test fun `previous mode never revives a connection from an older boot after automation was off`() {
        val state = TunnelAutomationState(profile = 2, bootCount = 5, confirmed = true)
        assertTrue(state.canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 6))
        assertFalse(state.canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 7))
        assertTrue(state.canRestoreAfterBoot(BootRestoreMode.ALWAYS, 7))
        assertFalse(state.copy(bootCount = -1).canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 0))
    }

    @Test fun `sticky service recreation cannot revive an older boot or an intentionally stopped session`() {
        val state = TunnelAutomationState(profile = 2, generation = 3, bootCount = 5, confirmed = true)
        assertTrue(state.canRestoreService(5))
        assertFalse(state.canRestoreService(6))
        assertFalse(state.copy(profile = null).canRestoreService(5))
        assertTrue(TunnelAutomationState().canRestoreService(5))
        assertTrue(state.copy(bootRestorePending = true).canRestoreService(5))
    }

    @Test fun `pending boot survives process loss and disabling cancels only pending restoration`() {
        val persistence = MemoryPersistence()
        val journal = TunnelAutomationJournal(persistence)
        val started = journal.start(1, 10, 0L)
        journal.confirm(1)
        journal.acceptBoot(started.generation, BootRestoreMode.PREVIOUS, 11, 0L)
        val recreated = TunnelAutomationJournal(persistence)
        assertTrue(recreated.snapshot().bootRestorePending)
        recreated.cancelPendingBootRestore()
        assertNull(recreated.snapshot().profile)
        assertFalse(recreated.snapshot().bootRestorePending)
        recreated.start(2, 11, 10L)
        recreated.confirm(2)
        recreated.cancelPendingBootRestore()
        assertEquals(2, recreated.snapshot().profile)
    }

    @Test fun `confirmed restored connection clears pending boot without losing previous mode eligibility`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        val started = journal.start(1, 1, 0L)
        journal.confirm(1)
        journal.acceptBoot(started.generation, BootRestoreMode.PREVIOUS, 2, 0L)
        journal.confirm(1)
        assertFalse(journal.snapshot().bootRestorePending)
        assertTrue(journal.snapshot().canRestoreAfterBoot(BootRestoreMode.PREVIOUS, 3))
    }

    @Test fun `old switches migrate conservatively and disabling timer keeps its interval`() {
        assertEquals(BootRestoreMode.OFF, resolveBootRestoreMode(null, false))
        assertEquals(BootRestoreMode.PREVIOUS, resolveBootRestoreMode(null, true))
        assertEquals(BootRestoreMode.ALWAYS, resolveBootRestoreMode(2, false))
        assertEquals(BootRestoreMode.OFF, resolveBootRestoreMode(99, true))
        assertEquals(60, resolvePeriodicRestartSetting(null, 60).effectiveMinutes)
        val disabled = resolvePeriodicRestartSetting(false, 60)
        assertEquals(0, disabled.effectiveMinutes)
        assertEquals(60, disabled.minutes)
        assertEquals(60, disabled.copy(enabled = true).effectiveMinutes)
        assertFalse(resolvePeriodicRestartSetting(true, 0).enabled)
    }

    private fun decision(state: TunnelAutomationState, interval: Int = 60,
        generation: Long = state.generation, deadline: Long = state.restartDeadline(60)!!,
        now: Long = deadline, running: Boolean = true, transitioning: Boolean = false,
        paused: Boolean = false, wifi: Boolean = false, captcha: Boolean = false,
        yielded: Boolean = false, network: Boolean = true, stopped: Boolean = false,
    ) = periodicRestartDecision(state, interval, generation, deadline, now,
        running, transitioning, paused, wifi, captcha, yielded, network, stopped)

    @Test fun `changing timer invalidates queued restart even when previous interval returns`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        journal.start(1, 1, 0L)
        val queued = journal.observeInterval(60, 10L)
        assertTrue(journal.snapshot().canContinueRestart(queued))
        journal.restarted(queued.generation, 100L)
        assertTrue(journal.snapshot().canContinueRestart(queued))
        journal.observeInterval(0, 100L)
        assertFalse(journal.snapshot().canContinueRestart(queued))
        journal.observeInterval(60, 100L)
        assertFalse(journal.snapshot().canContinueRestart(queued))
        assertTrue(journal.snapshot().canAcceptControlStart(queued.generation))
        val next = journal.snapshot()
        journal.stop()
        assertFalse(journal.snapshot().canContinueRestart(next))
    }

    @Test fun `disabling timer completes an already started restart but manual stop cancels both phases`() {
        val journal = TunnelAutomationJournal(MemoryPersistence())
        journal.start(1, 1, 0L)
        val started = journal.observeInterval(60, 10L)
        journal.observeInterval(0, 100L)
        assertFalse(journal.snapshot().canContinueRestart(started))
        assertTrue(journal.snapshot().canContinueRestart(started, restartStarted = true))
        journal.stop()
        assertFalse(journal.snapshot().canContinueRestart(started))
        assertFalse(journal.snapshot().canContinueRestart(started, restartStarted = true))
    }

    @Test fun `timer ignores early stale disabled and stopped alarms`() {
        val persistence = MemoryPersistence()
        val journal = TunnelAutomationJournal(persistence)
        journal.start(1, 1, 10L)
        val due = journal.observeInterval(60, 10L)
        val deadline = due.restartDeadline(60)!!
        assertEquals(PeriodicRestartDecision.IGNORE, decision(due, now = deadline - 1))
        assertEquals(PeriodicRestartDecision.IGNORE, decision(due, generation = due.generation - 1))
        assertEquals(PeriodicRestartDecision.IGNORE, decision(due, interval = 0))
        assertEquals(PeriodicRestartDecision.IGNORE, decision(due, stopped = true))
        journal.stop()
        assertEquals(PeriodicRestartDecision.IGNORE, decision(journal.snapshot(), deadline = deadline))
    }

    @Test fun `due timer waits for sleep WiFi captcha network and ongoing recovery`() {
        val state = TunnelAutomationState(1, 2, 1, 10L, 60)
        assertEquals(PeriodicRestartDecision.RESTART, decision(state))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, running = false))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, transitioning = true))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, paused = true))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, wifi = true))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, captcha = true))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, yielded = true))
        assertEquals(PeriodicRestartDecision.DEFER, decision(state, network = false))
    }

    @Test fun `completed restart cannot reset a later connection or reuse a delivered alarm`() {
        val persistence = MemoryPersistence()
        val journal = TunnelAutomationJournal(persistence)
        val state = journal.start(1, 1, 0L)
        journal.observeInterval(60, 0L)
        val oldDeadline = journal.snapshot().restartDeadline(60)!!
        journal.restarted(state.generation, oldDeadline)
        assertEquals(PeriodicRestartDecision.IGNORE,
            decision(journal.snapshot(), deadline = oldDeadline, now = oldDeadline + 1))
        val new = journal.start(2, 1, oldDeadline + 50)
        journal.restarted(state.generation, oldDeadline + 100)
        assertEquals(new.restartElapsedMs, journal.snapshot().restartElapsedMs)
    }

    @Test fun `connect and disconnect are idempotent including pending start and trusted WiFi`() {
        fun control(command: TunnelControlCommand, running: Boolean = false,
            starting: Boolean = false, stopping: Boolean = false, waiting: Boolean = false,
            desired: Int? = null) = tunnelControlDecision(command, running, starting, stopping, waiting, desired)
        assertEquals(TunnelControlDecision.START, control(TunnelControlCommand.CONNECT))
        assertEquals(TunnelControlDecision.NO_OP, control(TunnelControlCommand.CONNECT, running = true))
        assertEquals(TunnelControlDecision.NO_OP, control(TunnelControlCommand.CONNECT, starting = true))
        assertEquals(TunnelControlDecision.NO_OP, control(TunnelControlCommand.CONNECT, waiting = true))
        assertEquals(TunnelControlDecision.WAIT_FOR_STOP, control(TunnelControlCommand.CONNECT, stopping = true))
        assertEquals(TunnelControlDecision.NO_OP, control(TunnelControlCommand.DISCONNECT))
        assertEquals(TunnelControlDecision.NO_OP, control(TunnelControlCommand.DISCONNECT, stopping = true))
        assertEquals(TunnelControlDecision.STOP, control(TunnelControlCommand.DISCONNECT, running = true))
        assertEquals(TunnelControlDecision.STOP, control(TunnelControlCommand.DISCONNECT, starting = true))
        assertEquals(TunnelControlDecision.STOP, control(TunnelControlCommand.DISCONNECT, waiting = true))
        assertEquals(TunnelControlDecision.STOP, control(TunnelControlCommand.DISCONNECT, desired = 1))
    }
}
