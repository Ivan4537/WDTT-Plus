package com.wdtt.plus.vk

/** Main-thread startup barrier: late service/lifecycle events cannot repeat login work. */
internal class NativeVkStartupGate {
    private var sessionReady = false
    private var brokerReady = false
    private var started = false
    private var closed = false

    val active: Boolean get() = !closed
    val waitingForBroker: Boolean get() = !closed && sessionReady && !brokerReady && !started

    fun sessionPrepared() { if (!closed) sessionReady = true }
    fun brokerConnected() { if (!closed) brokerReady = true }

    fun takeStart(foreground: Boolean): Boolean {
        if (closed || started || !sessionReady || !brokerReady || !foreground) return false
        started = true
        return true
    }

    fun close() { closed = true }

    companion object {
        fun mayFallback(ledgerRestored: Boolean, journalSize: Int): Boolean =
            ledgerRestored && journalSize == 0
    }
}
