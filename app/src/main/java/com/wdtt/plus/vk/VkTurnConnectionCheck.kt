package com.wdtt.plus.vk

import android.content.Context
import android.os.SystemClock
import com.wdtt.plus.SettingsStore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import org.json.JSONObject

/** One native TURN allocation; account cookies/tokens never enter this process. */
internal object VkTurnConnectionCheck {
    suspend fun run(context: Context, profile: Int, credentials: JSONObject): String {
        val settings = SettingsStore(context).tunnelProfileSnapshot(profile)
        val input = JSONObject().put("username", credentials.getString("username"))
            .put("password", credentials.getString("password"))
            .put("addresses", credentials.getJSONArray("addresses"))
            .put("stream_first", settings.rtNetwork).put("sni", settings.rtTurnSni)
        return withContext(Dispatchers.IO) {
            val process = ProcessBuilder(context.applicationInfo.nativeLibraryDir + "/libclient.so", "-turn-check-stdin")
                .redirectErrorStream(true).apply {
                    environment()["LD_LIBRARY_PATH"] = context.applicationInfo.nativeLibraryDir
                }.start()
            try {
                process.outputStream.bufferedWriter().use { it.write(input.toString()); it.newLine() }
                val until = SystemClock.elapsedRealtime() + 35_000
                while (process.isAlive) {
                    currentCoroutineContext().ensureActive()
                    if (SystemClock.elapsedRealtime() >= until) throw VkAuthorizedFailure("TURN_UNREACHABLE")
                    Thread.sleep(100)
                }
                val reply = process.inputStream.bufferedReader().useLines { lines ->
                    lines.take(64).firstOrNull { it.startsWith("TURN_CHECK_RESULT_V1|") }
                } ?: throw VkAuthorizedFailure("TURN_UNREACHABLE")
                val parts = reply.split('|')
                if (parts.size != 3) throw VkAuthorizedFailure("TURN_RESPONSE")
                val code = parts[1]
                if (code.isNotBlank()) throw VkAuthorizedFailure(code.takeIf {
                    it in setOf("TURN_AUTH", "TURN_LIMIT", "TURN_RESPONSE", "TURN_UNREACHABLE", "CHECK_CANCELLED")
                } ?: "TURN_RESPONSE")
                parts[2].takeIf { it in setOf("UDP", "TCP", "TLS") } ?: throw VkAuthorizedFailure("TURN_RESPONSE")
            } finally {
                withContext(NonCancellable + Dispatchers.IO) {
                    if (process.isAlive) {
                        process.destroy()
                        val until = SystemClock.elapsedRealtime() + 1_500
                        while (process.isAlive && SystemClock.elapsedRealtime() < until) Thread.sleep(50)
                        if (process.isAlive) process.destroyForcibly()
                    }
                    runCatching { process.inputStream.close() }
                    runCatching { process.outputStream.close() }
                }
            }
        }
    }
}
