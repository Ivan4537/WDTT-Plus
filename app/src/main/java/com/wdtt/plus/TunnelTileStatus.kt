package com.wdtt.plus

/** Service lifetime alone does not confirm a working VPN/proxy connection. */
internal data class TunnelTileStatus(val connected: Boolean, val subtitle: String)

internal fun tunnelTileStatus(
    running: Boolean,
    waiting: Boolean,
    transition: TunnelTransition,
    issue: ConnectionIssue?,
    trafficStatus: ClientTrafficStatus?,
    activeWorkers: Int,
    tunnelMode: String,
    vpnInterfaceUp: Boolean,
    proxyReady: Boolean,
    recovering: Boolean,
): TunnelTileStatus = when {
    transition == TunnelTransition.STOPPING -> TunnelTileStatus(false, "Отключение…")
    waiting -> TunnelTileStatus(false, "Ожидание")
    !running -> TunnelTileStatus(false, "Отключено")
    trafficStatus?.blocked == true -> TunnelTileStatus(false, trafficStatus.title)
    issue?.isError == true -> TunnelTileStatus(false, issue.title)
    transition == TunnelTransition.STARTING -> TunnelTileStatus(false, "Подключение…")
    activeWorkers <= 0 -> TunnelTileStatus(false, if (recovering) "Восстановление…" else "Подключение…")
    tunnelModeNeedsVpnPermission(tunnelMode) && !vpnInterfaceUp -> TunnelTileStatus(false, "Восстановление…")
    tunnelModeUsesLocalProxy(tunnelMode) && !proxyReady -> TunnelTileStatus(false, "Запуск прокси…")
    else -> TunnelTileStatus(true, tunnelModeStatusLabel(tunnelMode))
}
