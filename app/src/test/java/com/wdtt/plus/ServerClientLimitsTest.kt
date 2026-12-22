package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class ServerClientLimitsTest {
    @Test fun `removed restrictions hide the summary without discarding usage or inactive policy`() {
        val limits = ServerClientLimits(
            downloadQuotaBytes = 5000, uploadQuotaBytes = 6000,
            usedBytes = 3000, downloadUsedBytes = 2000, uploadUsedBytes = 1000,
        )
        assertFalse(limits.hasActiveRestrictions)
        assertFalse(ServerClientLimits(quotaMode = "split", quotaBytes = 7000).hasActiveRestrictions)
        val payload = ClientTransferPayload("ABCDEFGHJKLMNPQR", "Test", "", 0, false, limits = limits)
        assertEquals(limits, ClientTransferCodec.decode(ClientTransferCodec.encode(payload)).limits)
        assertTrue(limits.copy(quotaBytes = 1).hasActiveRestrictions)
        assertTrue(limits.copy(quotaMode = "split").hasActiveRestrictions)
        assertTrue(limits.copy(downloadKbps = 1).hasActiveRestrictions)
        assertTrue(limits.copy(uploadKbps = 1).hasActiveRestrictions)
    }

    @Test fun `mode switching validates visible inputs and preserves stored inactive limits`() {
        val previous = ServerClientLimits(quotaBytes = 5_000_000_000, downloadQuotaBytes = 3_000_000_000, uploadQuotaBytes = 2_000_000_000)
        val split = com.wdtt.plus.ui.limitsFromInputs("bad", "0", "0", true, "4", "1,5", previous)!!
        assertEquals(previous.quotaBytes, split.quotaBytes)
        assertEquals(4_000_000_000L, split.downloadQuotaBytes)
        assertEquals(1_500_000_000L, split.uploadQuotaBytes)
        val total = com.wdtt.plus.ui.limitsFromInputs("6", "0", "0", false, "bad", "-1", previous)!!
        assertEquals(6_000_000_000L, total.quotaBytes)
        assertEquals(previous.downloadQuotaBytes, total.downloadQuotaBytes)
        assertEquals(previous.uploadQuotaBytes, total.uploadQuotaBytes)
        assertNull(com.wdtt.plus.ui.limitsFromInputs("5", "0", "0", true, "bad", "2", previous))
    }
    @Test fun `zero remains unlimited and decimal input preserves exact units`() {
        assertFalse(ServerClientLimits().restricted)
        assertFalse(ServerClientLimits().exhausted)
        assertEquals(800L, parseLimitValue("0,8", 1000, 10_000_000))
        assertEquals(50_000_000_000L, parseLimitValue("50", 1_000_000_000, 1_000_000_000_000_000))
        for (input in listOf("-1", "NaN", "1e6", "10001", "0.0001", "", "999999999999999999999")) {
            assertNull(input, parseLimitValue(input, 1000, 10_000_000))
        }
    }

    @Test fun `administrator transfer preserves policy and spent quota using a new version`() {
        val payload = ClientTransferPayload(
            password = "ABCDEFGHJKLMNPQR", label = "Test", vkHash = "", expiresAt = 0, deactivated = false,
            limits = ServerClientLimits(quotaBytes = 10_000_000_000, downloadKbps = 800, uploadKbps = 5000, usedBytes = 2345),
        )
        val encoded = ClientTransferCodec.encode(payload)
        assertTrue(encoded.contains("\"version\":2"))
        assertEquals(payload.limits, ClientTransferCodec.decode(encoded).limits)
        val old = ClientTransferCodec.encode(payload.copy(limits = ServerClientLimits()))
        assertTrue(old.contains("\"version\":1"))
        assertFalse(old.contains("limits"))
        assertEquals(ServerClientLimits(), ClientTransferCodec.decode(old).limits)
    }

    @Test fun `invalid imported limits cannot turn into an unrestricted access`() {
        val invalid = """{"format":"wdtt-plus-client","version":2,"password":"ABCDEFGHJKLMNPQR","expires_at":0,"limits":{"quota_bytes":-1}}"""
        assertThrows(IllegalArgumentException::class.java) { ClientTransferCodec.decode(invalid) }
        for (value in listOf("\"broken\"", "null", "1.5", "true", "100000000000000000000000")) {
            val transfer = """{"format":"wdtt-plus-client","version":2,"password":"ABCDEFGHJKLMNPQR","expires_at":0,"limits":{"quota_bytes":$value,"used_bytes":0,"download_kbps":0,"upload_kbps":0}}"""
            assertThrows(IllegalArgumentException::class.java) { ClientTransferCodec.decode(transfer) }
        }
    }
    @Test fun `split transfer retains mode directional usage and legacy debt`() {
        val limits = ServerClientLimits(quotaMode = "split", downloadQuotaBytes = 5000, uploadQuotaBytes = 6000, usedBytes = 5000, downloadUsedBytes = 1000)
        assertTrue(limits.exhausted)
        assertEquals(4000L, limits.unattributed)
        val payload = ClientTransferPayload("ABCDEFGHJKLMNPQR", "Test", "", 0, false, limits = limits)
        val encoded = ClientTransferCodec.encode(payload)
        assertTrue(encoded.contains("\"version\":3"))
        assertEquals(limits, ClientTransferCodec.decode(encoded).limits)
        assertThrows(IllegalArgumentException::class.java) { ClientTransferCodec.decode(encoded.replace("\"version\":3", "\"version\":2")) }
        assertTrue(limits.args().contains("--download-quota-bytes"))
        assertFalse(limits.args().contains("--reset-quota"))
    }
}
