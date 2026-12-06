package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class TeamsDiagnosticsTest {
    @Test fun guestRecoveryChecksItsOwnServicesAndKeepsUnknownReachabilityInconclusive() {
        assertEquals("u.myteam.vmailru.net" to "calls.okcdn.ru", connectionReachabilityHosts(true))
        assertEquals("vk.com" to "max.ru", connectionReachabilityHosts(false))
        val unknown = ConnectionReachability()
        repeat(5) { assertFalse(unknown.observe(false, false)) }
        val previouslyReachable = ConnectionReachability()
        assertFalse(previouslyReachable.observe(true, true))
        repeat(2) { assertFalse(previouslyReachable.observe(false, false)) }
        assertTrue(previouslyReachable.observe(false, false))
        assertFalse(previouslyReachable.observe(true, false))
    }
    @Test fun stagesAndCodesAreSafeAndActionable() {
        val failure = parseTeamsCredentialFailure("TEAMS_ERROR|API_1107|call")!!
        assertEquals("call", failure.stage)
        assertTrue(failure.log.contains("подготовка звонка"))
        assertTrue(failure.log.contains("API_1107"))
        assertTrue(failure.message.contains("другой режим"))
        assertTrue(parseTeamsCredentialFailure("TEAMS_ERROR|RETRY_REQUIRED|guest")!!.message.contains("Подождите минуту"))
        for (invalid in listOf("TEAMS_ERROR|secret|guest", "TEAMS_ERROR|NETWORK|token=secret",
            "TEAMS_ERROR|HTTP_999|call", "TEAMS_ERROR|NETWORK|guest|secret")) assertNull(parseTeamsCredentialFailure(invalid))
    }

    @Test fun retryIsAWarningAndKeepsGroupIdentityForRecovery() {
        val retry = parseTeamsCredentialFailure("TEAMS_RETRY|HTTP_503|token|2")!!
        assertTrue(retry.retrying)
        assertEquals(2, retry.group)
        assertTrue(retry.message.contains("автоматически"))
        assertTrue(retry.message.contains("Работающие каналы сохраняются"))
        val uncertain = parseTeamsCredentialFailure("TEAMS_ERROR|HTTP_503|call|1")!!
        assertFalse(uncertain.retrying)
        assertTrue(uncertain.message.contains("не запускалось автоматически"))
        assertEquals(2, parseTeamsReadyGroup("TEAMS_READY|2"))
        for (invalid in listOf("TEAMS_READY|secret", "TEAMS_READY|16", "TEAMS_READY|1|secret")) assertNull(parseTeamsReadyGroup(invalid))
        for (invalid in listOf("TEAMS_RETRY|NETWORK|token|secret", "TEAMS_ERROR|API_401|call|-1", "TEAMS_ERROR|NETWORK|guest|16")) assertNull(parseTeamsCredentialFailure(invalid))
    }
}
