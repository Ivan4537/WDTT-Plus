package com.wdtt.plus

import org.junit.Assert.*
import org.junit.Test

class ServerClientPresenceTest {
    @Test fun listCountsOnlyCurrentUniqueClientBindingsOnOlderServers() {
        val json = org.json.JSONObject("""{
            "server":{"device_count":13,"owner_device_count":4,"password_count":3},
            "passwords":[
                {"password":"fixture-one","device_id":"current","bind_history":[{"device_id":"former","status":"unbound"}]},
                {"password":"fixture-two","device_id":"current"},
                {"password":"fixture-three","device_id":""}
            ]
        }""")
        val state = ServerAdminClient.parseState(json)
        assertEquals(1, state.deviceCount)
        assertEquals(4, state.ownerDeviceCount)
        assertEquals(3, state.passwordCount)
    }

    private fun client(state: String = "", checked: Long = 0, seen: Long = 0) = ServerClientInfo(
        password = "fixture", label = "Client", vkHash = "", ports = "56000,56001,9000",
        status = "active", expiresAt = 0, downBytes = 0, upBytes = 0,
        deviceId = "device", deviceName = "Device", deviceIp = "", deviceLastSeen = 700,
        bindEventsCount = 0, traffic = ServerTrafficPeriod(), device = null, bindHistory = emptyList(),
        connectionState = state, connectionCheckedAt = checked, connectionLastSeen = seen,
    )

    @Test fun activeAccessOnAnOlderServerDoesNotImplyOnlineOrOffline() {
        val client = client()
        assertTrue(client.isActive)
        assertEquals("unknown", client.connectionStateAt(1000))
        assertEquals(700L, client.lastContactAt)
    }

    @Test fun freshSnapshotsExpireAndRejectClockSkewAndUnknownStates() {
        assertEquals("online", client("online", 1000).connectionStateAt(1000))
        assertEquals("offline", client("offline", 1000).connectionStateAt(1120))
        assertEquals("unknown", client("online", 1000).connectionStateAt(1121))
        assertEquals("unknown", client("online", 1031).connectionStateAt(1000))
        assertEquals("unknown", client("future-state", 1000).connectionStateAt(1000))
    }

    @Test fun newerDisconnectTimeTakesPrecedenceWithoutLosingStoredDeviceContact() {
        assertEquals(990L, client("offline", 1000, 990).lastContactAt)
        assertEquals(700L, client("offline", 1000, 600).lastContactAt)
    }

    @Test fun pollingUpdatesOnlyMatchingConnectionDataWithoutChangingClientOrAccessSettings() {
        val original = client().copy(label = "Saved", vkHash = "fixture_hash", expiresAt = 9999)
        val update = ServerClientPresence(original.password, original.deviceId, "online", 1000, 1000)
        val merged = mergeServerClientPresence(listOf(original), listOf(update)).single()
        assertEquals("online", merged.connectionStateAt(1000))
        assertEquals(original.label, merged.label)
        assertEquals(original.vkHash, merged.vkHash)
        assertEquals(original.expiresAt, merged.expiresAt)
        assertEquals(original.status, merged.status)
        assertEquals("unknown", mergeServerClientPresence(listOf(original), listOf(update.copy(deviceId = "other"))).single().connectionStateAt(1000))
        assertEquals("unknown", mergeServerClientPresence(listOf(merged), emptyList()).single().connectionStateAt(1000))
    }
}
