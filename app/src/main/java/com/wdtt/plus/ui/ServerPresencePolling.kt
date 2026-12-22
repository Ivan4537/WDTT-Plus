package com.wdtt.plus.ui

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive

internal fun isTransientServerPresenceFailure(error: Throwable): Boolean {
    val causes = generateSequence(error) { it.cause }.take(8).toList()
    // A read-only poll can recover from operational errors, including translated SSH
    // timeouts. Never repeat rejected credentials, a changed host key or invalid data.
    if (causes.any { cause -> listOf(
        "auth fail", "authentication", "permission denied", "host key", "hostkey",
        "algorithm negotiation", "invalid privatekey", "passphrase", "главный пароль",
        "не совпадает", "отклонил пароль", "отклонил приватный ключ", "приватный ssh",
        "не удалось войти по ssh", "root-права", "sudo not found",
        "сервер ещё не поддерживает", "старый wdtt-server", "не найдена база",
    ).any { cause.message.orEmpty().contains(it, ignoreCase = true) } }) return false
    return causes.none { it is IllegalArgumentException || it is org.json.JSONException }
}

internal fun serverPresenceRefreshDelay(checkedAtSeconds: Long, nowMillis: Long): Long {
    if (checkedAtSeconds <= 0 || checkedAtSeconds > nowMillis / 1000 + 30) return 0
    return (30_000L - (nowMillis - checkedAtSeconds * 1000)).coerceIn(0, 30_000L)
}

/** Returns only for a permanent error. Lifecycle cancellation always propagates. */
internal suspend fun pollServerClientPresence(
    initialDelayMs: Long,
    refresh: suspend () -> Unit,
    wait: suspend (Long) -> Unit = { delay(it) },
) {
    var interval = initialDelayMs
    while (true) {
        currentCoroutineContext().ensureActive()
        wait(interval)
        try {
            refresh()
            currentCoroutineContext().ensureActive()
            interval = 30_000L
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            if (!isTransientServerPresenceFailure(error)) return
            interval = (interval.coerceAtLeast(30_000L) * 2).coerceAtMost(300_000L)
        }
    }
}
