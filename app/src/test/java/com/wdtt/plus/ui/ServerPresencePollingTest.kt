package com.wdtt.plus.ui

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class ServerPresencePollingTest {
    @Test fun translatedAndUnclassifiedOperationalFailuresRecoverWithoutManualRefresh() = runBlocking {
        val waits = mutableListOf<Long>()
        var attempts = 0
        var successes = 0
        try {
            pollServerClientPresence(
                initialDelayMs = 0,
                wait = { waits += it },
                refresh = {
                    when (++attempts) {
                        1 -> throw IllegalStateException("Сервер не ответил вовремя.")
                        2 -> throw IllegalStateException("error: session is down")
                        3 -> successes++
                        else -> throw CancellationException("Screen closed")
                    }
                },
            )
            fail("Lifecycle cancellation must propagate")
        } catch (_: CancellationException) { }
        assertEquals(1, successes)
        assertEquals(listOf(0L, 60_000L, 120_000L, 30_000L), waits)
    }

    @Test fun failuresBackOffWithoutStoppingAndCancellationDoesNotRetry() = runBlocking {
        val waits = mutableListOf<Long>()
        var attempts = 0
        try {
            pollServerClientPresence(30_000L, refresh = {
                attempts++
                throw java.net.SocketTimeoutException()
            }, wait = {
                waits += it
                if (waits.size == 6) throw CancellationException()
            })
            fail("Cancellation must propagate")
        } catch (_: CancellationException) { }
        assertEquals(5, attempts)
        assertEquals(listOf(30_000L, 60_000L, 120_000L, 240_000L, 300_000L, 300_000L), waits)
    }

    @Test fun rejectedCredentialsAndInvalidDataAreNeverRetried() = runBlocking {
        for (error in listOf(
            IllegalStateException("Не удалось войти по SSH. Проверьте логин."),
            IllegalStateException("SSH-сервер отклонил приватный ключ."),
            IllegalStateException("Главный пароль администратора не совпадает с сервером."),
            IllegalStateException("host key changed", java.net.SocketException()),
            IllegalArgumentException("Invalid presence response"),
            org.json.JSONException("Invalid JSON"),
        )) {
            var attempts = 0
            pollServerClientPresence(0L, refresh = { attempts++; throw error }, wait = { })
            assertEquals(error.message, 1, attempts)
        }
    }

    @Test fun reopeningAStaleListRefreshesImmediatelyWhileFreshDataWaitsOnlyUntilDue() {
        assertEquals(0L, serverPresenceRefreshDelay(1000, 1_180_000))
        assertEquals(0L, serverPresenceRefreshDelay(0, 1_180_000))
        assertEquals(0L, serverPresenceRefreshDelay(2000, 1_180_000))
        assertEquals(20_000L, serverPresenceRefreshDelay(1000, 1_010_000))
        assertEquals(30_000L, serverPresenceRefreshDelay(1000, 1_000_000))
    }
}
