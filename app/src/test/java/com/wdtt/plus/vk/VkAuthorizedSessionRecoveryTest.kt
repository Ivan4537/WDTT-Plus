package com.wdtt.plus.vk

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class VkAuthorizedSessionRecoveryTest {
    private val now = 1_800_000_000_000L
    private fun state() = JSONObject().put("uid", 17).put("api_token", "retained-token")
        .put("sdk", JSONObject().put("10", JSONObject().put("session", "expired"))
            .put("20", JSONObject().put("session", "healthy")))
        .put("pools", JSONObject().put("17", JSONArray().put("saved_hash")))

    @Test fun expiredSessionCanBeRenewedWithoutTouchingOtherGroupsAccountOrHashes() {
        val data = state(); var durable = ""
        val recovery = VkAuthorizedSessionRecovery(data) { durable = data.toString() }
        recovery.expired(10); recovery.begin(10, now)
        assertEquals("healthy", data.getJSONObject("sdk").getJSONObject("20").getString("session"))
        assertEquals("retained-token", data.getString("api_token"))
        assertEquals("saved_hash", data.getJSONObject("pools").getJSONArray("17").getString(0))
        assertTrue(JSONObject(durable).getJSONObject("sdk_pending").getBoolean("10"))
        data.getJSONObject("sdk").put("10", JSONObject().put("session", "replacement"))
        recovery.accepted(10)
        assertFalse(recovery.uncertain(10)); assertEquals(0, data.getJSONObject("sdk_expired").length())
        assertEquals(1, data.getJSONObject("sdk_recovery").getJSONArray("10").length())
    }

    @Test fun interruptedRequestCannotCreateAnotherSessionAfterNetworkChangeSleepOrRestart() {
        val data = JSONObject(); val before = VkAuthorizedSessionRecovery(data) {}
        before.begin(10, now)
        val restored = JSONObject(data.toString()); val recovery = VkAuthorizedSessionRecovery(restored) {}
        for (at in listOf(now, now + 60_000, now + 3_600_000)) {
            val error = assertThrows(VkAuthorizedFailure::class.java) { recovery.begin(10, at) }
            assertEquals("SESSION_RENEW_REQUIRED", error.code); assertTrue(error.localGate)
        }
        assertEquals("SESSION_RETRY_WAIT", assertThrows(VkAuthorizedFailure::class.java) { recovery.requireRetryPause(now + 29_999) }.code)
        recovery.requireRetryPause(now + 30_000)
    }

    @Test fun repeatedExpiryHasADurableBudgetAndReopensAfterTheWindow() {
        var data = state()
        for (i in 0..2) {
            val recovery = VkAuthorizedSessionRecovery(data) {}
            recovery.expired(10); recovery.begin(10, now + i * 61_000)
            data.getJSONObject("sdk").put("10", JSONObject().put("session", "replacement"))
            recovery.accepted(10)
            data = JSONObject(data.toString())
        }
        val recovery = VkAuthorizedSessionRecovery(data) {}; recovery.expired(10)
        assertEquals("SESSION_RECOVERY_WAIT", assertThrows(VkAuthorizedFailure::class.java) { recovery.begin(10, now + 183_000) }.code)
        recovery.begin(10, now + 800_000)
        assertEquals(1, data.getJSONObject("sdk_recovery").getJSONArray("10").length())
    }

    @Test fun budgetIsCheckedBeforeAnyNewLoginAndClockRollbackCannotRefillIt() {
        val data = state(); val recovery = VkAuthorizedSessionRecovery(data) {}
        recovery.expired(10); recovery.begin(10, now)
        data.getJSONObject("sdk").put("10", JSONObject().put("session", "replacement")); recovery.accepted(10); recovery.expired(10)
        for (at in listOf(now - 1000, now + 59_999))
            assertEquals("SESSION_RECOVERY_WAIT", assertThrows(VkAuthorizedFailure::class.java) { recovery.check(10, at) }.code)
        recovery.check(10, now + 60_000)
    }

    @Test fun oldPendingFlagWithAStoredSessionCanBeProbedWithoutNewLogin() {
        val data = state().put("sdk_pending", JSONObject().put("10", true))
        val recovery = VkAuthorizedSessionRecovery(data) {}
        assertFalse(recovery.uncertain(10))
        recovery.accepted(10)
        assertEquals("expired", data.getJSONObject("sdk").getJSONObject("10").getString("session"))
    }

    @Test fun signatureFailureIsDifferentFromExpiredOrInvalidSessionKey() {
        assertEquals("SESSION_EXPIRED", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", 102), sdk = true).code)
        assertEquals("SESSION_EXPIRED", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", 103), sdk = true).code)
        assertEquals("SDK_104", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", 104), sdk = true).code)
        assertEquals("VK_104", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", 104)).code)
        assertEquals("SDK_5", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", 5), sdk = true).code)
    }

    @Test fun validationAndRequestPermissionsNeverBecomePermanentAccountBans() {
        assertEquals("WEB_LOGIN_REQUIRED", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", 17)).code)
        assertTrue(VkAuthorizedProtocol.definitiveCreationRejection("WEB_LOGIN_REQUIRED"))
        for (code in listOf("VK_7", "VK_15", "VK_1051")) {
            val data = state().put("status", code).put("pause_until", now + 15_000)
            val retained = data.toString()
            assertNull(VkAuthorizedProtocol.accountIssue(data, now, includePause = false))
            assertEquals(code, VkAuthorizedProtocol.accountIssue(data, now))
            assertNull(VkAuthorizedProtocol.accountIssue(data, now + 15_001))
            assertTrue(VkAuthorizedProtocol.accountRecoveryRequired(code))
            assertEquals(retained, data.toString())
        }
    }

    @Test fun sdkAndVkRateLimitsAndAccountCodesUseSeparateNamespaces() {
        for (n in listOf(17, 18, 37, 6, 29))
            assertEquals("SDK_$n", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", n), sdk = true).code)
        for (n in listOf(18, 37))
            assertEquals("ACCOUNT_RESTRICTED", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", n)).code)
        for (n in listOf(8, 11)) {
            assertEquals("LIMITED", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", n), sdk = true).code)
            assertEquals("VK_$n", VkAuthorizedProtocol.providerError(JSONObject().put("error_code", n)).code)
        }
    }

    @Test fun verifyingLoginCannotEraseARealRestrictionOrBypassRateLimits() {
        for (code in listOf("ACCOUNT_RESTRICTED", "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "ACCOUNT_CHANGED")) {
            assertEquals(code, VkAuthorizedProtocol.retainedLoginStatus(code, "NETWORK"))
            assertEquals(code, VkAuthorizedProtocol.retainedLoginStatus(code, "TIMEOUT"))
            assertEquals("LOGOUT_PENDING", VkAuthorizedProtocol.retainedLoginStatus(code, "LOGOUT_PENDING"))
        }
        val data = state().put("status", "LIMITED").put("pause_until", now + 60_000)
        assertEquals("LIMITED", VkAuthorizedProtocol.loginRetryIssue(data, now))
        assertNull(VkAuthorizedProtocol.loginRetryIssue(data, now + 60_001))
        data.put("logout_pending", true)
        assertEquals("LOGOUT_PENDING", VkAuthorizedProtocol.loginRetryIssue(data, now + 60_001))
    }

    @Test fun joinRefusalDoesNotClaimThatVkClosedTheCallOrInvalidateNetworkErrors() {
        assertFalse(VkAuthorizedProtocol.message("CALL_UNAVAILABLE").contains("закрыт", ignoreCase = true))
        assertFalse(VkAuthorizedProtocol.message("SDK_1107").contains("Звонок закрыт"))
        for (code in listOf("NETWORK_CHANGED", "API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED", "SESSION_EXPIRED", "LIMITED"))
            assertNotEquals("dead", VkAuthorizedProtocol.previewStatus(code))
    }

    @Test fun logoutRemovesRecoveryStateAlongWithTheAccount() {
        val data = state(); val recovery = VkAuthorizedSessionRecovery(data) {}
        recovery.expired(10); recovery.begin(10, now)
        VkAuthorizedProtocol.eraseSession(data)
        assertFalse(data.has("sdk_recovery")); assertFalse(data.has("sdk_expired")); assertFalse(data.has("sdk_pending_at"))
        assertFalse(data.has("sdk")); assertFalse(data.has("sdk_pending"))
    }

    @Test fun expiredAndPendingGroupsCountTowardsTheExistingSessionLimit() {
        val data = JSONObject().put("sdk_expired", JSONObject().also { out -> (0 until 64).forEach { out.put(it.toString(), true) } })
        val recovery = VkAuthorizedSessionRecovery(data) {}
        assertEquals("LIMITED", assertThrows(VkAuthorizedFailure::class.java) { recovery.check(100, now) }.code)
        recovery.check(1, now)
    }

    @Test fun losingNetworkBeforeDispatchDoesNotConsumeBudgetOrRequireConsent() {
        val data = state(); val recovery = VkAuthorizedSessionRecovery(data) {}
        recovery.expired(10); recovery.begin(10, now); recovery.notDispatched(10)
        assertFalse(recovery.uncertain(10))
        assertEquals(0, data.getJSONObject("sdk_recovery").getJSONArray("10").length())
        recovery.begin(10, now + 1)
        assertEquals(1, data.getJSONObject("sdk_recovery").getJSONArray("10").length())
        assertTrue(recovery.uncertain(10))
    }
}
