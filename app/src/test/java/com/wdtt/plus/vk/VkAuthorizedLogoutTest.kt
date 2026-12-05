package com.wdtt.plus.vk

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.yield
import org.junit.Assert.*
import org.junit.Test

class VkAuthorizedLogoutTest {
    @Test fun sessionIsNotErasedBeforeTransportShutdownCompletes() = runBlocking {
        val stopped = CompletableDeferred<Boolean>()
        val entered = CompletableDeferred<Unit>()
        val events = mutableListOf<String>()
        val result = async {
            stopBeforeVkLogout(stop = { events += "stop"; entered.complete(Unit); stopped.await() },
                erase = { events += "erase"; "" })
        }
        entered.await()
        assertEquals(listOf("stop"), events)
        assertFalse(result.isCompleted)
        stopped.complete(true)
        assertEquals("", result.await())
        assertEquals(listOf("stop", "erase"), events)
    }

    @Test fun stopFailureOrExceptionNeverErasesSession() = runBlocking {
        var erasures = 0
        assertEquals("LOGOUT_STOP_FAILED", stopBeforeVkLogout({ false }, { erasures++; "" }))
        assertEquals("LOGOUT_STOP_FAILED", stopBeforeVkLogout({ throw IllegalStateException() }, { erasures++; "" }))
        assertEquals(0, erasures)
    }

    @Test fun retriesShareOneLogoutAndCancellationOfTheWindowDoesNotCancelIt() = runBlocking {
        val acceptedScope = CoroutineScope(coroutineContext + SupervisorJob())
        try {
            val queue = VkLogoutWorkQueue()
            val completion = CompletableDeferred<Unit>()
            var runs = 0
            val operation = queue.submit(acceptedScope, 1, "owner") { runs++; completion.await(); "" }
            val duplicate = queue.submit(acceptedScope, 1, "owner") { error("duplicate logout") }
            assertSame(operation, duplicate)
            assertTrue(queue.blocks(1))
            assertFalse(queue.blocks(0))
            assertEquals("PROFILE_CHANGED", queue.submit(acceptedScope, 1, "new-owner") { error("wrong profile") }.await())
            val window = launch { operation.await() }
            yield()
            window.cancel(); window.join()
            assertTrue(operation.isActive)
            completion.complete(Unit)
            assertEquals("", duplicate.await())
            assertEquals(1, runs)
            assertFalse(queue.blocks(1))
            assertFalse(queue.anyPending())
            assertEquals("retried", queue.submit(acceptedScope, 1, "owner") { "retried" }.await())
        } finally { acceptedScope.cancel() }
    }

    @Test fun activePausedAndScheduledAccountConnectionsNeedShutdownButAnonymousAndOtherProfilesDoNot() {
        fun stop(native: Boolean = false, service: Int? = null, account: Boolean = false,
                 pending: Int? = null, desired: Int? = null, selected: Boolean = false) =
            needsVkLogoutStop(1, native, service, account, pending, desired, selected)
        assertTrue(stop(native = true)) // running or temporarily suspended native transport
        assertTrue(stop(service = 1, account = true)) // sleep / network pause
        assertTrue(stop(pending = 1, selected = true)) // before native process creation
        assertTrue(stop(desired = 1, selected = true)) // restore after process restart
        assertFalse(stop(service = 1, desired = 1)) // anonymous connection
        assertFalse(stop(service = 0, account = true, pending = 0, desired = 0, selected = true))
        assertFalse(stop())
    }
}
