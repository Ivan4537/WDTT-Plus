package com.wdtt.plus

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

internal enum class VpnPackageChange { ADDED, REMOVED, REPLACED }

internal fun shouldCheckVpnPackageChange(change: VpnPackageChange, replacing: Boolean): Boolean =
    change == VpnPackageChange.REPLACED || !replacing

internal fun vpnPackageChangesAffectRouting(
    changedPackages: Set<String>,
    configuredPackages: Set<String>,
    appliedPackageUids: Map<String, Int>,
    currentUid: (String) -> Int?,
): Boolean = changedPackages.any { name ->
    (name in configuredPackages || name in appliedPackageUids) &&
        currentUid(name) != appliedPackageUids[name]
}

// Debounce only pending events. An event arriving during an actual refresh must
// never cancel that refresh between taking down and restoring the VPN interface.
internal class VpnPackageRefreshQueue<T : Any>(
    scope: CoroutineScope,
    delayMs: Long = 500L,
    refresh: suspend (T, Set<String>) -> Unit,
) {
    private val pending = linkedMapOf<T, MutableSet<String>>()
    private val signals = Channel<Unit>(Channel.CONFLATED)

    init {
        scope.launch {
            for (signal in signals) {
                delay(delayMs)
                val batch = synchronized(pending) {
                    pending.map { (target, names) -> target to names.toSet() }
                        .also { pending.clear() }
                }
                for ((target, names) in batch) refresh(target, names)
            }
        }
    }

    fun schedule(target: T, packageName: String) {
        synchronized(pending) { pending.getOrPut(target) { linkedSetOf() }.add(packageName) }
        signals.trySend(Unit)
    }
}
