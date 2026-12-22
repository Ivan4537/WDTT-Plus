package com.wdtt.plus.vk

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.Process
import androidx.core.app.NotificationCompat
import com.wdtt.plus.LocalContinuationProfile
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.TunnelManager
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.util.UUID

/** Same-UID IPC. Tokens and cookie jars never leave the dedicated account process. */
object VkAuthorizedGateway {
    private const val OPTIONS = "vk-authorized-options-v1"
    private val checkEpoch = UUID.randomUUID().toString()
    private val checkContexts = mutableMapOf<String, Pair<String, String>>()
    private val profileStateLocks = List(3) { Mutex() }
    private val lastDiagnostics = mutableMapOf<String, String>()

    internal fun observeHashSet(profile: LocalContinuationProfile, hashes: List<String>) {
        val signature = VkAuthorizedProtocol.hashKey(hashes.filter(com.wdtt.plus.VkJoinLink::isValidHash).distinct().sorted().joinToString(","))
        synchronized(checkContexts) {
            if (checkContexts[profile.identity]?.first != signature) checkContexts[profile.identity] = signature to UUID.randomUUID().toString()
        }
    }
    private fun checksFor(profile: LocalContinuationProfile): String = synchronized(checkContexts) { checkContexts[profile.identity]?.second ?: checkEpoch }

    internal fun activity(index: Int): Class<*> = Class.forName("com.wdtt.plus.vk.VkAuthorizedProfile${index}Activity")
    private fun service(index: Int): Class<*> = Class.forName("com.wdtt.plus.vk.VkAuthorizedProfile${index}Service")

    internal fun enabled(context: Context, profile: LocalContinuationProfile): Boolean {
        val p = context.getSharedPreferences(OPTIONS, Context.MODE_PRIVATE)
        return p.getString("owner_${profile.index}", "") == profile.identity && p.getBoolean("enabled_${profile.index}", false)
    }

    internal fun enabledChanges(context: Context, profile: LocalContinuationProfile) = callbackFlow {
        val options = context.getSharedPreferences(OPTIONS, Context.MODE_PRIVATE)
        val listener = android.content.SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
            if (key == null || key == "owner_${profile.index}" || key == "enabled_${profile.index}")
                trySend(enabled(context, profile))
        }
        options.registerOnSharedPreferenceChangeListener(listener)
        trySend(enabled(context, profile))
        awaitClose { options.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    internal fun setEnabled(context: Context, profile: LocalContinuationProfile, enabled: Boolean) {
        check(context.getSharedPreferences(OPTIONS, Context.MODE_PRIVATE).edit()
            .putString("owner_${profile.index}", profile.identity).putBoolean("enabled_${profile.index}", enabled).commit())
        synchronized(checkContexts) { checkContexts.remove(profile.identity) }
    }

    internal fun open(context: Context, profile: LocalContinuationProfile, configuredHashes: List<String>, launch: ((Intent) -> Unit)? = null) {
        observeHashSet(profile, configuredHashes)
        val target = Intent(context, activity(profile.index)).putExtra("owner", profile.identity)
            .putExtra("profile", profile.index).putStringArrayListExtra("configured_hashes", ArrayList(configuredHashes.filter(com.wdtt.plus.VkJoinLink::isValidHash).distinct().take(4)))
            .putExtra("account_mode", enabled(context, profile))
            .putExtra("check_epoch", checksFor(profile))
        if (launch != null) launch(target) else context.startActivity(target)
    }

    internal suspend fun request(
        context: Context, profile: LocalContinuationProfile, operation: String, args: JSONObject = JSONObject(),
        onProgress: (JSONObject) -> Unit = {},
    ): JSONObject = withContext(Dispatchers.Main.immediate) {
        require(profile.index in 0..2 && profile.identity.matches(Regex("[a-f0-9]{64}")))
        require(operation in setOf("state", "login_diagnostic", "preview", "check_batch", "credentials", "logout"))
        if (operation in setOf("preview", "check_batch") && (!enabled(context, profile) ||
                SettingsStore(context).localContinuationProfile(profile.index).identity != profile.identity)) {
            return@withContext JSONObject().put("code", "DISABLED")
        }
        val result = CompletableDeferred<JSONObject>()
        var remote: Messenger? = null
        var completed = false
        val nonce = UUID.randomUUID().toString()
        val receiver = Messenger(object : Handler(Looper.getMainLooper()) {
            override fun handleMessage(msg: Message) {
                if (msg.sendingUid != Process.myUid() || msg.data.getString("nonce") != nonce) return
                val raw = msg.data.getString("result").orEmpty()
                if (raw.length > 65_536) return
                if (!result.isActive) return
                runCatching { JSONObject(raw) }.onSuccess { value ->
                    if (value.optBoolean("progress")) onProgress(value) else result.complete(value)
                }
            }
        })
        val connection = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName, binder: IBinder) {
                try {
                    remote = Messenger(binder)
                    remote!!.send(Message.obtain().apply {
                        what = 1; replyTo = receiver
                        data = Bundle().apply {
                            putString("nonce", nonce); putString("owner", profile.identity)
                            putString("operation", operation); putString("args", args.toString()); putString("check_epoch", checksFor(profile))
                        }
                    })
                } catch (_: Exception) { result.completeExceptionally(VkAuthorizedFailure("IPC")) }
            }
            override fun onServiceDisconnected(name: ComponentName) { result.completeExceptionally(VkAuthorizedFailure("IPC")) }
            override fun onNullBinding(name: ComponentName) = onServiceDisconnected(name)
            override fun onBindingDied(name: ComponentName) = onServiceDisconnected(name)
        }
        val bound = context.bindService(Intent(context, service(profile.index)), connection, Context.BIND_AUTO_CREATE)
        if (!bound) throw VkAuthorizedFailure("IPC")
        try { withTimeout(if (operation == "check_batch") 350_000L else 85_000L) { result.await() }.also { reply ->
            completed = true
            (reply.remove("sdk_diagnostic") as? JSONObject)?.let(VkAuthorizedProtocol::sdkDiagnosticSummary)?.let {
                TunnelManager.noteSystemLifecycleEvent("vk_sdk_error_${profile.index}", it)
            }
            if (reply.optBoolean("session_recovered") && !reply.optBoolean("cached"))
                TunnelManager.noteSystemLifecycleEvent("vk_session_recovered_${profile.index}",
                    "[ВК] Сессия звонков восстановлена автоматически. Вход и ВК-хеши сохранены.")
        } }
        finally {
            result.cancel()
            if (!completed) runCatching { remote?.send(Message.obtain().apply {
                what = 2
                data = Bundle().apply { putString("nonce", nonce); putString("owner", profile.identity) }
            }) }
            runCatching { context.unbindService(connection) }
        }
    }

    /** Never applies profile values, observes connection checks or contacts VK. */
    internal suspend fun loginDiagnostic(context: Context, profile: LocalContinuationProfile): JSONObject? =
        withTimeoutOrNull(5_000L) { request(context, profile, "login_diagnostic") }
            ?.takeUnless { it.has("code") }

    internal suspend fun state(context: Context, profile: LocalContinuationProfile): JSONObject = profileStateLocks[profile.index].withLock {
        val result = request(context, profile, "state")
        val revision = result.optLong("revision")
        val options = context.getSharedPreferences(OPTIONS, Context.MODE_PRIVATE)
        val applied = options.getLong("applied_${profile.identity}", 0L)
        val links = VkAuthorizedProtocol.links(result.optJSONArray("profile_links"))
        if (result.optString("owner") == profile.identity) {
            // Only bounded timings/codes enter the ordinary diagnostic log. No
            // account identity, token, cookie, hash or provider response is copied.
            val timing = result.optJSONObject("login_timing") ?: JSONObject()
            val loginSummary = VkAuthorizedProtocol.loginTimingSummary(timing)
            val creation = result.optJSONObject("last_creation") ?: JSONObject()
            val signature = "${timing.optLong("at")}:$loginSummary:${creation.optLong("at")}:${creation.optInt("error") }"
            if (lastDiagnostics[profile.identity] != signature) {
                lastDiagnostics[profile.identity] = signature
                loginSummary?.let {
                    TunnelManager.noteSystemLifecycleEvent("vk_login_timing_${profile.index}", it)
                }
                val oldCode = creation.optInt("error").takeIf { it > 0 }?.let { "VK_$it" }.orEmpty()
                val code = creation.optString("code", oldCode).takeIf { it.matches(Regex("[A-Z_0-9]{0,40}")) }.orEmpty()
                if (creation.has("at")) TunnelManager.noteSystemLifecycleEvent("vk_create_timing_${profile.index}",
                    "[ВК] Создание хеша ${creation.optInt("index")}/4: ${creation.optLong("elapsed_ms")} мс, " +
                        if (code.isBlank()) "успешно." else "код $code.")
            }
        }
        if (result.optString("owner") == profile.identity && revision > applied && links.isNotEmpty()) {
            // Only explicit foreground application publishes this revision/set.
            val settings = SettingsStore(context)
            if (!settings.saveVkHashesForProfile(profile.index, links, expectedProfile = profile)) {
                return@withLock JSONObject().put("code", "PROFILE_CHANGED")
            }
            // Return to the visible UI only after its preferences source observes
            // this exact set. No provider request or extra creation is involved.
            withTimeout(5_000) { settings.vkHashesForProfile(profile.index).first { it.toSet() == links.toSet() } }
            check(options.edit().putLong("applied_${profile.identity}", revision).commit())
            TunnelManager.noteAuthorizedVkEvent("LINKS_SAVED")
            result.put("applied_now", true)
        }
        result
    }

    /** Recover only a selection already published by the user's Apply action. */
    internal suspend fun recoverPublishedLinks(context: Context) {
        val settings = SettingsStore(context)
        val index = settings.activeProfile.first()
        val options = context.getSharedPreferences(OPTIONS, Context.MODE_PRIVATE)
        val owner = options.getString("owner_$index", "").orEmpty()
        if (owner.isBlank()) return
        val profile = settings.localContinuationProfile(index)
        if (profile.identity == owner) state(context, profile)
    }

    /** Local deletion only, before a VPN slot loses its identity. Never contacts VK. */
    internal suspend fun eraseProfileAccount(context: Context, profile: LocalContinuationProfile) {
        val options = context.getSharedPreferences(OPTIONS, Context.MODE_PRIVATE)
        if (options.getString("owner_${profile.index}", "") != profile.identity) return
        val code = VkAuthorizedLogout.perform(context, profile)
        check(code.isBlank()) { VkAuthorizedProtocol.message(code) }
        check(options.edit().remove("owner_${profile.index}").remove("enabled_${profile.index}")
            .remove("applied_${profile.identity}").commit())
    }

    internal suspend fun handleNativeRequest(
        context: Context, profileIndex: Int, hashes: List<String>, line: String,
        isCurrent: () -> Boolean = { true },
    ): String? {
        if (!line.startsWith("VK_AUTH_REQUEST|")) return null
        val fields = line.split('|')
        if (fields.size != 5 || !fields[1].matches(Regex("[a-f0-9]{32}")) ||
            !fields[2].matches(Regex("[a-f0-9]{64}"))) return null
        val group = fields[3].toIntOrNull()?.takeIf { it in 0..4096 } ?: return null
        val checkOnly = when (fields[4]) { "check" -> true; "turn" -> false; else -> return null }
        val requestId = fields[1]
        val result = try {
            val profile = SettingsStore(context).localContinuationProfile(profileIndex)
            if (!enabled(context, profile)) throw VkAuthorizedFailure("DISABLED")
            val hash = hashes.firstOrNull { VkAuthorizedProtocol.hashKey(it) == fields[2] }
                ?: throw VkAuthorizedFailure("CALL_UNAVAILABLE")
            request(context, profile, if (checkOnly) "preview" else "credentials",
                JSONObject().put("hash", hash).put("group", group))
        } catch (_: kotlinx.coroutines.TimeoutCancellationException) {
            JSONObject().put("code", "TIMEOUT")
        } catch (e: kotlinx.coroutines.CancellationException) { throw e }
        catch (e: Exception) { JSONObject().put("code", (e as? VkAuthorizedFailure)?.code ?: "IPC") }
        if (!isCurrent()) return null
        result.optString("code").takeIf(String::isNotEmpty)?.let {
            if (it == "SESSION_RECOVERY_WAIT") TunnelManager.noteSystemLifecycleEvent(
                "vk_session_recovery_wait_$profileIndex", "[ВК] ${VkAuthorizedProtocol.message(it)}")
            else TunnelManager.noteAuthorizedVkEvent(it)
            attention(context, profileIndex, it)
        }
        if (result.optBoolean("ok") && !result.optBoolean("cached") && !result.optBoolean("session_retry_pending")) {
            val resolved = synchronized(lastNotifications) {
                if (lastNotifications[profileIndex]?.first == "SESSION_RENEW_REQUIRED") {
                    lastNotifications.remove(profileIndex); true
                } else false
            }
            if (resolved) context.getSystemService(NotificationManager::class.java).cancel(8300 + profileIndex)
        }
        val encoded = android.util.Base64.encodeToString(result.toString().toByteArray(),
            android.util.Base64.URL_SAFE or android.util.Base64.NO_WRAP or android.util.Base64.NO_PADDING)
        return "VK_AUTH_RESULT|$requestId|$encoded"
    }

    private val lastNotifications = mutableMapOf<Int, Pair<String, Long>>()
    private fun attention(context: Context, index: Int, code: String) {
        if (code !in setOf("LOGIN_REQUIRED", "SESSION_EXPIRED", "API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED", "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "SESSION_RENEW_REQUIRED", "LIMITED", "ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED")) return
        synchronized(lastNotifications) {
            val last = lastNotifications[index]
            if (last?.first == code && System.currentTimeMillis() - last.second < 86_400_000) return
            lastNotifications[index] = code to System.currentTimeMillis()
        }
        runCatching {
            val manager = context.getSystemService(NotificationManager::class.java)
            manager.createNotificationChannel(NotificationChannel("vk_authorized", "Требуется действие в ВК", NotificationManager.IMPORTANCE_DEFAULT))
            val intent = Intent(context, com.wdtt.plus.MainActivity::class.java)
                .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            val pending = PendingIntent.getActivity(context, 8300 + index, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
            manager.notify(8300 + index, NotificationCompat.Builder(context, "vk_authorized")
                .setSmallIcon(com.wdtt.plus.R.drawable.ic_notification_icon).setContentTitle("ВК: требуется действие")
                .setContentText(VkAuthorizedProtocol.message(code)).setStyle(NotificationCompat.BigTextStyle().bigText(VkAuthorizedProtocol.message(code)))
                .setContentIntent(pending).setAutoCancel(true).build())
        }
    }
}
