package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class TunnelTileStatusTest {
    private fun status(
        running: Boolean = true,
        transition: TunnelTransition = TunnelTransition.IDLE,
        issue: ConnectionIssue? = null,
        workers: Int = 9,
        mode: String = TUNNEL_MODE_VPN,
        vpnUp: Boolean = true,
        proxyReady: Boolean = false,
        recovering: Boolean = false,
        traffic: ClientTrafficStatus? = null,
    ) = tunnelTileStatus(running, false, transition, issue, traffic, workers, mode, vpnUp, proxyReady, recovering)

    @Test fun failedStartupNeverLooksConnectedEvenWhenTheServiceAndVpnInterfaceRemainUp() {
        val issue = ConnectionIssue("ВК: требуется действие", "Сервис отклонил запрос")
        assertFalse(status(issue = issue, workers = 0).connected)
        assertFalse(status(issue = issue, workers = 9).connected)
        assertEquals(issue.title, status(issue = issue).subtitle)
        assertFalse(status(transition = TunnelTransition.STARTING).connected)
        assertFalse(status(workers = 0).connected)
    }

    @Test fun recoveryAndActualStopUpdatePresentationWithoutChangingTheToggleAction() {
        assertEquals("Восстановление…", status(workers = 0, recovering = true).subtitle)
        assertTrue(status().connected)
        assertFalse(status(transition = TunnelTransition.STOPPING).connected)
        assertEquals("Отключение…", status(transition = TunnelTransition.STOPPING).subtitle)
        assertEquals("Отключено", status(running = false).subtitle)
        assertEquals(TunnelToggleAction.STOP, tunnelToggleAction(true, false, false))
    }

    @Test fun vpnRevocationAndProxyStartupCannotLeaveAnActiveTile() {
        assertFalse(status(vpnUp = false).connected)
        assertFalse(status(mode = TUNNEL_MODE_SOCKS5).connected)
        assertTrue(status(mode = TUNNEL_MODE_SOCKS5, vpnUp = false, proxyReady = true).connected)
        assertFalse(status(traffic = ClientTrafficStatus.QUOTA_EXHAUSTED).connected)
        assertFalse(tunnelTileStatus(false, true, TunnelTransition.IDLE, null, null,
            0, TUNNEL_MODE_VPN, false, false, false).connected)
    }
}
