package com.wdtt.plus.vk

import android.app.Service
import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.Process
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import org.json.JSONObject

open class VkAuthorizedService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val profile get() = android.app.Application.getProcessName().substringAfterLast("_p").toInt()
    private val requests = mutableMapOf<String, Pair<String, Job>>()
    private val messenger = Messenger(object : Handler(Looper.getMainLooper()) {
        override fun handleMessage(msg: Message) {
            if (msg.sendingUid != Process.myUid()) return
            if (msg.what == 2) {
                val nonce = msg.data.getString("nonce").orEmpty()
                requests[nonce]?.takeIf { it.first == msg.data.getString("owner") }?.second?.cancel()
                return
            }
            if (msg.what != 1) return
            val reply = msg.replyTo ?: return
            val nonce = msg.data.getString("nonce").orEmpty()
            val owner = msg.data.getString("owner").orEmpty()
            val operation = msg.data.getString("operation").orEmpty()
            val raw = msg.data.getString("args").orEmpty()
            if (!owner.matches(Regex("[a-f0-9]{64}")) || raw.length > 8192 || nonce.length > 64) return
            if (requests.containsKey(nonce) || requests.size >= 16) return
            val task = scope.launch(start = CoroutineStart.LAZY) {
                try {
                val result = try {
                    if (operation == "login_diagnostic") {
                        VkAuthorizedRuntime.readLoginDiagnostic(this@VkAuthorizedService, profile, owner)
                    } else {
                        val runtime = VkAuthorizedRuntime.get(this@VkAuthorizedService, profile)
                        val sameOwner = runtime.snapshot().optString("owner") == owner
                        if (!sameOwner) {
                            if (operation == "state") JSONObject().put("owner", owner).put("uid", 0)
                                .put("name", "").put("status", "LOGIN_REQUIRED")
                            else throw VkAuthorizedFailure("LOGIN_REQUIRED")
                        } else {
                            if (operation in setOf("state", "preview", "check_batch")) runtime.observeCheckEpoch(msg.data.getString("check_epoch").orEmpty())
                            val args = JSONObject(raw)
                            when (operation) {
                                "state" -> runtime.snapshot()
                                "preview" -> runtime.preview(args.getString("hash"), msg.data.getString("check_epoch").orEmpty())
                                "check_batch" -> runtime.checkHashes(VkAuthorizedProtocol.links(args.getJSONArray("hashes")), msg.data.getString("check_epoch").orEmpty()) { progress ->
                                    runCatching { reply.send(Message.obtain().apply {
                                        data = Bundle().apply { putString("nonce", nonce); putString("result", JSONObject(progress.toString()).put("progress", true).toString()) }
                                    }) }
                                }
                                "credentials" -> runtime.credentials(args.getString("hash"), args.getInt("group"))
                                "logout" -> { runtime.logout(); runtime.snapshot() }
                                else -> throw VkAuthorizedFailure("IPC")
                            }
                        }
                    }
                } catch (e: kotlinx.coroutines.CancellationException) { throw e }
                catch (e: Exception) {
                    JSONObject().put("code", (e as? VkAuthorizedFailure)?.code ?: "VK_RESPONSE").apply {
                        (e as? VkAuthorizedFailure)?.sdkDiagnostic?.let { put("sdk_diagnostic", it) }
                    }
                }
                runCatching { reply.send(Message.obtain().apply {
                    data = Bundle().apply { putString("nonce", nonce); putString("result", result.toString()) }
                }) }
                } finally { requests.remove(nonce) }
            }
            requests[nonce] = owner to task
            task.start()
        }
    })
    override fun onBind(intent: Intent?): IBinder = messenger.binder
    override fun onDestroy() { scope.cancel(); super.onDestroy() }
}

class VkAuthorizedProfile0Service : VkAuthorizedService()
class VkAuthorizedProfile1Service : VkAuthorizedService()
class VkAuthorizedProfile2Service : VkAuthorizedService()
