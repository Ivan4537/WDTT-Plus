package com.wdtt.plus.vk

import org.json.JSONArray
import org.json.JSONObject

/** Durable budget for technical SDK sessions only. Never creates a call or changes a call link. */
internal class VkAuthorizedSessionRecovery(private val data: JSONObject, private val save: () -> Unit) {
    private fun objects(key: String) = data.optJSONObject(key) ?: JSONObject().also { data.put(key, it) }
    private fun attempts(group: Int, now: Long): List<Long> {
        val list = data.optJSONObject("sdk_recovery")?.optJSONArray(group.toString()) ?: return emptyList()
        // A clock rollback must not refill the budget.
        return (0 until list.length()).map { list.optLong(it) }.filter { it > now - 600_000L }.takeLast(3)
    }
    fun uncertain(group: Int): Boolean = data.optJSONObject("sdk_pending")?.has(group.toString()) == true &&
        data.optJSONObject("sdk")?.optJSONObject(group.toString()) == null

    fun expired(group: Int) {
        data.optJSONObject("sdk")?.remove(group.toString())
        data.optJSONObject("sdk_pending")?.remove(group.toString())
        objects("sdk_expired").put(group.toString(), true)
        save()
    }

    fun check(group: Int, now: Long) {
        val groups = listOf("sdk", "sdk_pending", "sdk_expired").flatMap { key ->
            data.optJSONObject(key)?.keys()?.asSequence()?.toList().orEmpty()
        }.toSet()
        if (group.toString() !in groups && groups.size >= 64) throw VkAuthorizedFailure("LIMITED", localGate = true)
        if (uncertain(group)) throw VkAuthorizedFailure("SESSION_RENEW_REQUIRED", localGate = true)
        if (data.optJSONObject("sdk_expired")?.has(group.toString()) == true) {
            val recent = attempts(group, now)
            if (recent.size >= 3 || recent.lastOrNull()?.let { now - it < 60_000L } == true)
                throw VkAuthorizedFailure("SESSION_RECOVERY_WAIT", localGate = true)
        }
    }

    fun begin(group: Int, now: Long) {
        check(group, now)
        if (data.optJSONObject("sdk_expired")?.has(group.toString()) == true) {
            val recent = attempts(group, now)
            objects("sdk_recovery").put(group.toString(), JSONArray(recent + now))
        }
        objects("sdk_pending").put(group.toString(), true)
        objects("sdk_pending_at").put(group.toString(), now)
        save() // before dispatch, including cancellation/process death
    }

    fun accepted(group: Int) {
        data.optJSONObject("sdk_pending")?.remove(group.toString())
        data.optJSONObject("sdk_pending_at")?.remove(group.toString())
        data.optJSONObject("sdk_expired")?.remove(group.toString())
        save()
    }

    fun notDispatched(group: Int) {
        val at = data.optJSONObject("sdk_pending_at")?.optLong(group.toString())
        val recent = data.optJSONObject("sdk_recovery")?.optJSONArray(group.toString())
        if (at != null && recent != null && recent.length() > 0 && recent.optLong(recent.length() - 1) == at) {
            data.optJSONObject("sdk_recovery")?.put(group.toString(), JSONArray(
                (0 until recent.length() - 1).map { recent.optLong(it) }))
        }
        data.optJSONObject("sdk_pending")?.remove(group.toString())
        data.optJSONObject("sdk_pending_at")?.remove(group.toString())
        save()
    }

    fun requireRetryPause(now: Long) {
        val pending = data.optJSONObject("sdk_pending") ?: return
        if (pending.keys().asSequence().any { key ->
                data.optJSONObject("sdk_pending_at")?.optLong(key)?.takeIf { it > 0 }?.let { now - it < 30_000L } == true
            }) throw VkAuthorizedFailure("SESSION_RETRY_WAIT", localGate = true)
    }
}
