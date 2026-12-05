package com.wdtt.plus

internal enum class ChannelRecoveryCause { UNKNOWN, SCREEN_WAKE, NETWORK_CHANGE, NETWORK_RETURNED, NETWORK_UNAVAILABLE }

// WAKE_STATUS also arrives for CONNECTION_ONLINE/RECOVERED and worker replacement.
// Only an observed screen transition opens the sleep presentation. Native counters
// remain usable outside it, but cannot reopen a completed presentation.
internal class ChannelRecoveryPresentation {
    private var latestGeneration = 0L
    private var minimumGeneration = 1L
    private var open = false
    @Volatile var cause: ChannelRecoveryCause = ChannelRecoveryCause.UNKNOWN
        private set

    @Synchronized fun reset() {
        latestGeneration = 0L
        minimumGeneration = 1L
        open = false
        cause = ChannelRecoveryCause.UNKNOWN
    }

    @Synchronized fun screenWake() {
        minimumGeneration = latestGeneration + 1
        open = true
        cause = ChannelRecoveryCause.SCREEN_WAKE
    }

    @Synchronized fun networkChanged(event: ChannelRecoveryCause = ChannelRecoveryCause.NETWORK_CHANGE) {
        // The check can span both events. Describe the newly observed network
        // event instead of claiming the failure was caused by sleep.
        require(event in setOf(ChannelRecoveryCause.NETWORK_CHANGE, ChannelRecoveryCause.NETWORK_RETURNED,
            ChannelRecoveryCause.NETWORK_UNAVAILABLE))
        cause = event
    }

    @Synchronized fun observe(generation: Long): Boolean {
        if (generation < latestGeneration) return false
        latestGeneration = generation
        return open && generation >= minimumGeneration
    }

    @Synchronized fun acceptsCounters(generation: Long): Boolean =
        generation == latestGeneration && (!open || generation >= minimumGeneration)

    @Synchronized fun finish() { open = false }
}

internal fun channelRecoveryLogPrefix(cause: ChannelRecoveryCause): String = when (cause) {
    ChannelRecoveryCause.SCREEN_WAKE -> "[СОН]"
    ChannelRecoveryCause.NETWORK_CHANGE, ChannelRecoveryCause.NETWORK_RETURNED,
    ChannelRecoveryCause.NETWORK_UNAVAILABLE -> "[СЕТЬ]"
    ChannelRecoveryCause.UNKNOWN -> "[СВЯЗЬ]"
}

internal fun channelRecoveryContext(cause: ChannelRecoveryCause): String = when (cause) {
    ChannelRecoveryCause.SCREEN_WAKE -> "после включения экрана"
    ChannelRecoveryCause.NETWORK_CHANGE -> "после изменения сети"
    ChannelRecoveryCause.NETWORK_RETURNED -> "после возвращения связи"
    ChannelRecoveryCause.NETWORK_UNAVAILABLE -> "при потере доступной связи"
    ChannelRecoveryCause.UNKNOWN -> "при проверке соединения"
}

internal fun channelRecoveryProgressLog(
    cause: ChannelRecoveryCause, ready: Int, target: Int, heldConnection: Boolean, complete: Boolean = false,
): String {
    val held = heldConnection && cause == ChannelRecoveryCause.SCREEN_WAKE
    val prefix = channelRecoveryLogPrefix(cause)
    return when {
        complete -> if (held) "$prefix Удержание соединения подтверждено: доступны все $ready/$target каналов."
            else "$prefix Проверка каналов ${channelRecoveryContext(cause)} завершена: доступно $ready/$target каналов."
        ready > 0 -> if (held) "$prefix Проверка удержанного соединения: подтверждено $ready/$target каналов; остальные проверяются отдельно."
            else "$prefix Проверка каналов ${channelRecoveryContext(cause)}: доступно $ready/$target каналов."
        else -> if (held) "$prefix Проверяем $target каналов удержанного соединения; ответы ещё ожидаются."
            else "$prefix Проверяем $target каналов ${channelRecoveryContext(cause)}; ответы ещё ожидаются."
    }
}
