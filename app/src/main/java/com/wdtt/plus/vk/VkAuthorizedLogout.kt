package com.wdtt.plus.vk

import android.app.Application
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.ResultReceiver
import androidx.core.content.IntentCompat
import com.wdtt.plus.LocalContinuationProfile
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.TunnelManager
import com.wdtt.plus.TunnelService
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.util.concurrent.ConcurrentHashMap

/** Main-process single flight; a disappearing Activity cannot cancel an accepted logout. */
internal class VkLogoutWorkQueue {
    private val work = ConcurrentHashMap<Int, Pair<String, Deferred<String>>>()
    fun blocks(profile: Int): Boolean = work.containsKey(profile)
    fun anyPending(): Boolean = work.isNotEmpty()

    fun submit(scope: CoroutineScope, profile: Int, owner: String, action: suspend () -> String): Deferred<String> =
        synchronized(work) {
            work[profile]?.let { return if (it.first == owner) it.second else CompletableDeferred("PROFILE_CHANGED") }
            val task = scope.async(start = CoroutineStart.LAZY) { action() }
            val entry = owner to task
            work[profile] = entry
            task.invokeOnCompletion { synchronized(work) { work.remove(profile, entry) } }
            task.start()
            task
        }
}

internal suspend fun stopBeforeVkLogout(stop: suspend () -> Boolean, erase: suspend () -> String): String {
    val stopped = try { stop() }
    catch (cancelled: CancellationException) { throw cancelled }
    catch (_: Exception) { false }
    return if (stopped) erase() else "LOGOUT_STOP_FAILED"
}

internal fun needsVkLogoutStop(
    target: Int,
    nativeUsesAccount: Boolean,
    serviceProfile: Int?,
    serviceUsesAccount: Boolean,
    pendingProfile: Int?,
    desiredProfile: Int?,
    selectedAccount: Boolean,
): Boolean = nativeUsesAccount || (serviceProfile == target && serviceUsesAccount) ||
    (selectedAccount && (pendingProfile == target || desiredProfile == target))

internal object VkAuthorizedLogout {
    const val ACTION = "VK_AUTH_LOGOUT"
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val queue = VkLogoutWorkQueue()
    private val stoppedProfiles = ConcurrentHashMap.newKeySet<Int>()
    fun blocks(profile: Int): Boolean = stoppedProfiles.contains(profile)
    fun blockTransport(profile: Int) { stoppedProfiles.add(profile) }
    fun anyPending(): Boolean = queue.anyPending()

    /** Local IPC only. No provider logout, token renewal, calls or link creation. */
    suspend fun perform(context: Context, profile: LocalContinuationProfile): String = withContext(Dispatchers.Main.immediate) {
        check(Application.getProcessName() == context.packageName)
        val app = context.applicationContext
        queue.submit(scope, profile.index, profile.identity) {
            try {
                if (SettingsStore(app).localContinuationProfile(profile.index) != profile) return@submit "PROFILE_CHANGED"
                stopBeforeVkLogout(
                    stop = { TunnelService.stopAuthorizedProfileForLogout(app, profile) },
                    erase = {
                        if (SettingsStore(app).localContinuationProfile(profile.index) != profile) "PROFILE_CHANGED"
                        else {
                            val reply = VkAuthorizedGateway.request(app, profile, "logout")
                            when {
                                reply.optString("code").isNotBlank() -> reply.optString("code")
                                reply.optLong("uid") != 0L || reply.optString("status") == "LOGOUT_PENDING" -> "LOGOUT_PENDING"
                                else -> {
                                    TunnelManager.noteSystemLifecycleEvent("vk_account_logout", "Локальный выход из ВК завершён. ВК-хеши профиля сохранены.")
                                    ""
                                }
                            }
                        }
                    },
                )
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { "LOGOUT_PENDING" }
            finally { stoppedProfiles.remove(profile.index) }
        }.await()
    }

    fun handle(context: Context, intent: Intent, onFinished: () -> Unit) {
        val receiver = IntentCompat.getParcelableExtra(intent, "reply", ResultReceiver::class.java)
        val index = intent.getIntExtra("profile", -1)
        val owner = intent.getStringExtra("owner").orEmpty()
        if (index !in 0..2 || !owner.matches(Regex("[a-f0-9]{64}"))) {
            receiver?.send(0, Bundle().apply { putString("code", "PROFILE_CHANGED") })
            onFinished()
            return
        }
        scope.launch {
            val code = perform(context, LocalContinuationProfile(index, owner))
            receiver?.send(0, Bundle().apply { putString("code", code) })
            onFinished()
        }
    }

    suspend fun request(context: Context, profile: LocalContinuationProfile) = withContext(Dispatchers.Main.immediate) {
        val result = CompletableDeferred<String>()
        val receiver = object : ResultReceiver(Handler(Looper.getMainLooper())) {
            override fun onReceiveResult(resultCode: Int, resultData: Bundle?) {
                result.complete(resultData?.getString("code") ?: "LOGOUT_PENDING")
            }
        }
        try {
            context.startService(Intent(context, TunnelService::class.java).setAction(ACTION)
                .putExtra("profile", profile.index).putExtra("owner", profile.identity).putExtra("reply", receiver))
        } catch (_: Exception) { throw VkAuthorizedFailure("LOGOUT_STOP_FAILED") }
        val code = try { withTimeout(110_000L) { result.await() } }
        catch (_: TimeoutCancellationException) { throw VkAuthorizedFailure("LOGOUT_WAIT_TIMEOUT") }
        if (code.isNotBlank()) throw VkAuthorizedFailure(code)
    }
}
