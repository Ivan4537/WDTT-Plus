package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class ClientTrafficStatusTest {
    @Test fun `quota recovery does not hide unrelated VPN or access errors`() {
        assertFalse(isTrafficStallIssue(ConnectionIssue("WireGuard не запустился", "Проверьте VPN-разрешение")))
        assertFalse(isTrafficStallIssue(ConnectionIssue("Срок действия пароля истёк", "", kind = ConnectionIssueKind.ACCESS)))
        assertTrue(isTrafficStallIssue(ConnectionIssue("Нет ответа на пользовательский трафик", "")))
        assertTrue(isTrafficStallIssue(ConnectionIssue("Трафик туннеля остановился", "")))
    }
    @Test fun `opening the quota notification is consumed once and never starts a connection`() {
        assertTrue(shouldHandleIncomingIntent(ACTION_SHOW_TUNNEL_STATUS, false))
        assertFalse(shouldHandleIncomingIntent(ACTION_SHOW_TUNNEL_STATUS, true))
        assertNotEquals(ACTION_TUNNEL_CONNECT, ACTION_SHOW_TUNNEL_STATUS)
    }
    @Test fun `only exact closed server events become user messages`() {
        assertEquals(ClientTrafficStatus.QUOTA_EXHAUSTED, ClientTrafficStatus.parse("TRAFFIC_STATUS_V1|quota_exhausted"))
        assertEquals(ClientTrafficStatus.PAUSED, ClientTrafficStatus.parse("TRAFFIC_STATUS_V1|paused"))
        assertEquals(ClientTrafficStatus.AVAILABLE, ClientTrafficStatus.parse("TRAFFIC_STATUS_V1|available"))
        for (line in listOf("quota_exhausted", "prefix TRAFFIC_STATUS_V1|quota_exhausted", "TRAFFIC_STATUS_V1|unknown",
            "TRAFFIC_STATUS_V1|quota_exhausted|secret", "TRAFFIC_STATUS_V1|available\nsecret")) {
            assertNull(ClientTrafficStatus.parse(line))
        }
    }

    @Test fun `quota names the cause and next step without hiding the profile or requiring a restart`() {
        val quota = ClientTrafficStatus.QUOTA_EXHAUSTED
        assertTrue(quota.blocked)
        assertEquals("Квота трафика исчерпана", quota.issue?.title)
        assertTrue(quota.message.contains("администратору"))
        assertTrue(quota.message.contains("автоматически"))
        assertFalse(ClientTrafficStatus.AVAILABLE.blocked)
        assertNull(ClientTrafficStatus.AVAILABLE.issue)
        assertFalse(ClientTrafficStatus.PAUSED.title.contains("квота", true))
    }

    @Test fun `initial availability and repeated polls never flood the log but changes are recorded`() {
        val quota = ClientTrafficStatus.QUOTA_EXHAUSTED
        val ready = ClientTrafficStatus.AVAILABLE
        assertNull(clientTrafficStatusLog(null, ready))
        assertNotNull(clientTrafficStatusLog(null, quota))
        assertNull(clientTrafficStatusLog(quota, quota))
        assertNotNull(clientTrafficStatusLog(quota, ready))
        assertNull(clientTrafficStatusLog(ready, ready))
    }
}
