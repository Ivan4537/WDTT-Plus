package com.wdtt.plus

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.SystemClock
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

internal data class SupportCollectionState(
    val selectedProfile: Int, val runningProfile: Int?, val running: Boolean,
    val transition: TunnelTransition, val historyRevision: Long,
)

internal fun supportCollectionConsistencyItem(
    start: SupportCollectionState, end: SupportCollectionState,
    startedAt: Long, endedAt: Long, durationMs: Long,
    profileChanges: Int, networkChanges: Int?,
): DeviceCheckItem {
    val changed = start != end || profileChanges > 0 || (networkChanges ?: 0) > 0
    val formatter = SimpleDateFormat("dd.MM.yyyy HH:mm:ss.SSS Z", Locale.ROOT)
    return DeviceCheckItem(
        "Согласованность диагностического отчёта",
        if (changed) "состояние менялось во время сбора" else "изменений не обнаружено",
        "Начало=${formatter.format(Date(startedAt))}; окончание=${formatter.format(Date(endedAt))}; длительность по монотонным часам=$durationMs мс. " +
            "Выбранный профиль: ${start.selectedProfile + 1} → ${end.selectedProfile + 1}; изменений выбора=$profileChanges. " +
            "Работающий профиль: ${start.runningProfile?.plus(1) ?: "нет"} → ${end.runningProfile?.plus(1) ?: "нет"}; " +
            "туннель=${start.running}/${start.transition} → ${end.running}/${end.transition}; " +
            "версия истории=${start.historyRevision} → ${end.historyRevision}; изменений физической сети=${networkChanges ?: "наблюдение недоступно"}. " +
            "Отчёт состоит из последовательных проверок, а не одного атомарного снимка. Доступность узлов относится ко времени конкретных проб.",
        recommendation = if (changed) "Если результаты противоречат друг другу, повторите проверку после стабилизации сети и соединения." else "",
        severity = if (changed) DeviceCheckSeverity.Warning else DeviceCheckSeverity.Info,
    )
}

internal suspend fun withSupportReportConsistency(
    context: Context, selectedProfiles: Flow<Int>, block: suspend () -> DeviceCompatibilityReport,
): DeviceCompatibilityReport = coroutineScope {
    val startedAt = System.currentTimeMillis()
    val startedElapsed = SystemClock.elapsedRealtime()
    SupportConnectionHistory.initialize(context)
    val selectedAtStart = selectedProfiles.first()
    fun state(profile: Int) = SupportCollectionState(profile, TunnelManager.activeTunnelProfile.value,
        TunnelManager.running.value, TunnelManager.transition.value, SupportConnectionHistory.revision)
    val start = state(selectedAtStart)
    val profileChanges = AtomicInteger()
    val watcher = launch(start = CoroutineStart.UNDISPATCHED) {
        var last = selectedAtStart
        selectedProfiles.collect { current ->
            if (current != last) { profileChanges.incrementAndGet(); last = current }
        }
    }
    val manager = context.getSystemService(ConnectivityManager::class.java)
    val networks = mutableMapOf<Network, Int>()
    val networkChanges = AtomicInteger()
    fun signature(capabilities: NetworkCapabilities): Int =
        (if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)) 1 else 0) or
            (if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_SUSPENDED)) 2 else 0) or
            (if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) 4 else 0) or
            (if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) 8 else 0) or
            (if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) 16 else 0)
    val callback = object : ConnectivityManager.NetworkCallback() {
        override fun onCapabilitiesChanged(network: Network, capabilities: NetworkCapabilities) {
            synchronized(networks) {
                val value = signature(capabilities)
                if (networks.put(network, value) != value) networkChanges.incrementAndGet()
            }
        }
        override fun onLost(network: Network) {
            synchronized(networks) { if (networks.remove(network) != null) networkChanges.incrementAndGet() }
        }
    }
    val observingNetwork = runCatching {
        requireNotNull(manager)
        @Suppress("DEPRECATION")
        manager.allNetworks.forEach { network ->
            manager.getNetworkCapabilities(network)?.takeIf {
                it.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                    it.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            }?.let { synchronized(networks) { networks[network] = signature(it) } }
        }
        manager.registerNetworkCallback(NetworkRequest.Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), callback)
    }.isSuccess
    val report: DeviceCompatibilityReport
    val end: SupportCollectionState
    try {
        report = block()
        end = state(selectedProfiles.first())
    } finally {
        if (observingNetwork) runCatching { manager?.unregisterNetworkCallback(callback) }
        watcher.cancelAndJoin()
    }
    report.copy(items = report.items + supportCollectionConsistencyItem(start, end,
        startedAt, System.currentTimeMillis(), SystemClock.elapsedRealtime() - startedElapsed,
        profileChanges.get(), if (observingNetwork) networkChanges.get() else null))
}
