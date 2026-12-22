package com.wdtt.plus.vk

import com.wdtt.plus.VkJoinLink
import com.wdtt.plus.DeviceCheckItem
import com.wdtt.plus.DeviceCheckSeverity
import java.net.URI
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import org.json.JSONArray
import org.json.JSONObject

/** Generic VK Calls support. Contains no managed-profile or backend policy. */
internal object VkAuthorizedProtocol {
    const val HOME = "https://calls.vk.ru/"
    const val LOGIN = "https://calls.vk.ru/call.php?act=standalone_login"
    const val API = "https://api.vk.ru/method/"
    const val SDK = "https://calls.okcdn.ru/fb.do"
    const val API_VERSION = "5.231"
    // Keep creation on the published contract already used by the device adapter.
    // Do not probe a second API/version after a mutating request has been sent.
    const val CREATE_API_VERSION = "5.199"
    const val MAX_CALLS = 4
    const val CREATE_SPACING_MS = 1_500L
    const val CREATE_WINDOW_MS = 3_600_000L
    const val CREATE_WINDOW_LIMIT = 8
    // The ordinary official web flow uses 5 for both start and join. Version 6
    // is a separate joinFromMultipleDevices mode, which this client does not implement.
    const val CALL_PROTOCOL_VERSION = "5"
    val methods = setOf("users.get", "calls.start", "calls.getSettings", "messages.getCallPreview", "messages.getCallToken")
    val sdkMethods = setOf("auth.anonymLogin", "vchat.joinConversationByLink")
    private val conversationIdPattern = Regex("[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}")
    // Historical SDK attempts keep their identity and exit state in the ledger.
    // They are never recreated or resumed by the API creation path.
    fun requireConversationId(value: String) { require(conversationIdPattern.matches(value)) }
    fun webJoinFields(hash: String): Map<String, String> {
        require(VkJoinLink.isValidHash(hash))
        return mapOf("method" to "vchat.joinConversationByLink", "format" to "JSON",
            "joinLink" to hash, "isVideo" to "false", "protocolVersion" to CALL_PROTOCOL_VERSION,
            "capabilities" to "0")
    }

    /** Local contract migration only; never discard sessions or dispatch provider requests. */
    fun upgradeJoinContract(state: JSONObject): Boolean {
        if (state.optString("join_contract") == CALL_PROTOCOL_VERSION) return false
        state.put("join_contract", CALL_PROTOCOL_VERSION)
        if (state.optString("status") == "SDK_1107") {
            // Let the user's next attempt use the corrected request instead of
            // replaying an old persisted backoff result without reaching the SDK.
            state.put("status", "").put("pause_until", 0L).put("failures", 0)
        }
        return true
    }

    // Reason identifiers recognized by the official Calls web client. Never
    // forward a raw message: an SDK response can also include account values.
    private val sdkReasons = setOf("error.webrtc.auth.required", "error.webrtc.auth.banned",
        "error.webrtc.participant.check.blacklisted_by_caller", "error.webrtc.participant.check.privacy",
        "error.webrtc.participant.check.killed_call", "not.found.webrtc.conversation",
        "error.participants.limit.exceeded")
    private val sdkReasonWords = setOf("api", "external", "webrtc", "vchat", "error", "auth", "required",
        "banned", "participant", "participants", "check", "privacy", "blacklisted", "caller", "callee",
        "killed", "call", "conversation", "not", "found", "limit", "exceeded", "session", "expired",
        "invalid", "missing", "malformed", "wrong", "bad", "link", "joinlink", "join", "joined",
        "already", "active", "concurrent", "multiple", "device", "devices", "unsupported", "supported",
        "protocol", "version", "client", "obsolete", "disabled", "anonymous", "anonym", "login", "user",
        "access", "permission", "permissions", "denied", "forbidden", "restricted", "closed", "removed",
        "blocked", "request", "failed", "failure", "internal", "busy", "unavailable", "format",
        "incorrect", "empty", "state", "conflict", "allowed", "owner", "member", "membership")

    /** Fixed diagnostic fields only. Unknown words and arbitrary nested values are discarded. */
    fun sdkDiagnostic(fields: Map<String, String>, error: JSONObject): JSONObject = JSONObject()
        .put("method", fields["method"].takeIf { it in sdkMethods }.orEmpty())
        .put("protocol", fields["protocolVersion"].takeIf { it in setOf("5", "6") }.orEmpty())
        .put("error", error.optInt("error_code", -1).takeIf { it in 0..1_000_000 } ?: -1)
        .apply {
            val custom = error.optJSONObject("custom_error")
            val detail = custom?.optJSONObject("vchat_detailed_api_error")?.optString("code").orEmpty().take(4096)
            val message = error.optString("error_msg").take(4096).lowercase(java.util.Locale.ROOT)
            sdkReasons.firstOrNull { it in message || it == detail }?.let { put("reason", it) }
            val words = Regex("[a-z]+", RegexOption.IGNORE_CASE).findAll("$message $detail")
                .map { it.value.lowercase(java.util.Locale.ROOT) }.filter { it in sdkReasonWords }.distinct().take(12).toList()
            if (words.isNotEmpty()) put("reason_words", JSONArray(words))
            val external = custom?.optJSONObject("vchat_external_api_error")
            val nested = external?.opt("code")?.toString()?.takeIf { it.matches(Regex("[0-9]{1,6}")) }?.toIntOrNull()
                ?: external?.optString("extended_code")?.take(4096)?.let {
                    Regex("^([0-9]{1,6})(?=:|$)").find(it)?.groupValues?.get(1)?.toIntOrNull()
                }
            nested?.let { put("external_code", it) }
        }

    fun sdkDiagnosticSummary(value: JSONObject): String? {
        val method = value.optString("method").takeIf { it in sdkMethods } ?: return null
        val error = value.optInt("error", -1).takeIf { it in 0..1_000_000 } ?: return null
        val protocol = value.optString("protocol").takeIf { it in setOf("5", "6") }
        val reason = value.optString("reason").takeIf { it in sdkReasons }
        val words = value.optJSONArray("reason_words")?.let { array ->
            (0 until minOf(array.length(), 12)).mapNotNull { array.optString(it).takeIf { word -> word in sdkReasonWords } }.distinct()
        }.orEmpty()
        val external = value.optInt("external_code", -1).takeIf { it in 0..999_999 }
        val session = value.optString("session_state").takeIf { it in setOf("saved", "new") }
        return "[ВК] Сервис звонков: метод $method" + (protocol?.let { ", протокол $it" } ?: "") + ", код $error." +
            (reason?.let { " Причина: $it." } ?: if (words.isNotEmpty()) " Признаки ответа: ${words.joinToString(", ")}." else "") +
            (external?.let { " Вложенный код: $it." } ?: "") +
            (session?.let { " Сессия: ${if (it == "saved") "сохранённая" else "новая"}." } ?: "")
    }
    fun apiRequest(method: String, fields: Map<String, String>): Pair<String, Map<String, String>> {
        require(method in methods)
        return if (method == "calls.start") VkApiProtocol.START_ENDPOINT to (fields + ("v" to CREATE_API_VERSION))
        else (API + method + "?client_id=51542479") to (fields + ("v" to API_VERSION))
    }
    fun loginTimingSummary(timing: JSONObject): String? {
        if (!timing.has("session_saved")) {
            if (!timing.has("failed_at")) return null
            val stage = loginStages.lastOrNull { timing.has(it.first) }
            val waiting = (timing.optLong("failed_at") - (stage?.let { timing.optLong(it.first) } ?: 0L))
                .coerceIn(0L, 600_000L)
            val code = loginFailureCode(timing.optString("failure"))
            return "[ВК] ${if (code == "CANCELLED") "Вход отменён" else "Вход не завершён"}: $code; " +
                "последний этап: ${stage?.second ?: "подготовка входа"}; после этапа: $waiting мс."
        }
        val start = timing.optLong("return_started", timing.optLong("capture_started"))
        fun elapsed(end: String, from: Long) = (timing.optLong(end) - from).coerceIn(0L, 600_000L)
        return "[ВК] Завершение входа: ${elapsed("session_saved", start)} мс; " +
            "страница: ${elapsed("site_ready", start)} мс; " +
            "токен: ${elapsed("session_reply", timing.optLong("site_ready"))} мс; " +
            "проверка профиля: ${elapsed("identity_verified", timing.optLong("session_reply"))} мс."
    }

    private val loginStages = listOf(
        "network_ready" to "сеть подготовлена",
        "navigation_started" to "страница открывается",
        "return_started" to "возврат после входа",
        "return_ready" to "страница возврата готова",
        "script_injected" to "скрипт передан в WebView",
        "capture_started" to "скрипт на странице запущен",
        "site_ready" to "страница готова к получению сессии",
        "session_reply" to "ответ страницы получен",
        "identity_verified" to "профиль проверен",
        "session_saved" to "сессия сохранена",
    )

    /** Read-only, profile-bound projection; account state never becomes report data. */
    fun loginDiagnosticForOwner(state: JSONObject, owner: String): JSONObject {
        if (!owner.matches(Regex("[a-f0-9]{64}")) || state.optString("owner") != owner) return JSONObject()
        return cleanLoginTiming(state.optJSONObject("login_timing"))
    }

    private fun cleanLoginTiming(timing: JSONObject?): JSONObject {
        if (timing == null) return JSONObject()
        val started = (timing.opt("at") as? Number)?.toLong()?.takeIf { it > 0 } ?: return JSONObject()
        return JSONObject().put("at", started).apply {
            for (key in loginStages.map { it.first } + "failed_at") {
                (timing.opt(key) as? Number)?.toLong()?.takeIf { it >= 0 }?.let {
                    put(key, it.coerceAtMost(600_000L))
                }
            }
            if (has("failed_at")) put("failure", loginFailureCode(timing.optString("failure")))
        }
    }

    fun loginDiagnosticItem(raw: JSONObject?, profileIndex: Int): DeviceCheckItem {
        require(profileIndex in 0..2)
        val title = "Последняя попытка входа ВК"
        if (raw == null) return DeviceCheckItem(title, "не удалось прочитать",
            "Профиль: ${profileIndex + 1}. Сохранённая диагностика входа сейчас недоступна.",
            severity = DeviceCheckSeverity.Info)
        val timing = cleanLoginTiming(raw)
        if (!timing.has("at")) return DeviceCheckItem(title, "нет записи",
            "Профиль: ${profileIndex + 1}. Для этого профиля нет сохранённой попытки входа ВК.",
            severity = DeviceCheckSeverity.Info)
        val successful = timing.has("session_saved")
        val failed = !successful && timing.has("failed_at")
        val code = if (failed) timing.getString("failure") else "нет"
        val status = when {
            successful -> "успешно"
            failed && code == "CANCELLED" -> "отменена"
            failed -> "ошибка"
            else -> "завершение не зафиксировано"
        }
        val stage = loginStages.lastOrNull { timing.has(it.first) }
        val date = SimpleDateFormat("dd.MM.yyyy HH:mm:ss Z", Locale.ROOT).format(Date(timing.getLong("at")))
        return DeviceCheckItem(title, status, buildString {
            appendLine("Профиль: ${profileIndex + 1}; начало: $date.")
            appendLine("Результат: $status.")
            appendLine("Последний записанный этап: ${stage?.second ?: "подготовка входа"}.")
            append("Код ошибки: $code.")
            if (failed) {
                val waiting = (timing.getLong("failed_at") - (stage?.let { timing.getLong(it.first) } ?: 0L))
                    .coerceIn(0L, 600_000L)
                append(" После этапа: $waiting мс.")
            }
        }, severity = DeviceCheckSeverity.Info)
    }

    fun recordLoginFailure(timing: JSONObject, code: String, elapsedMs: Long) {
        timing.put("failure", loginFailureCode(code)).put("failed_at", elapsedMs.coerceIn(0L, 600_000L))
    }

    private fun loginFailureCode(code: String): String = code.takeIf {
        it in setOf("CANCELLED", "WEBVIEW_REQUIRED", "LOGIN_REQUIRED", "WEB_LOGIN_REQUIRED", "WEB_PROTOCOL",
            "WEB_SESSION_TIMEOUT", "WEB_NETWORK", "WEB_HTTP", "WEB_RENDER", "WEB_RENDER_KILLED", "WEB_RENDER_CRASH",
            "NETWORK_REQUIRED", "NETWORK_BLOCKED", "NETWORK_DNS", "NETWORK_CHANGED", "NETWORK", "TIMEOUT", "TLS",
            "SESSION_EXPIRED", "API_REFRESH_REQUIRED", "ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED", "CAPTCHA_REQUIRED",
            "CAPTCHA_UNAVAILABLE", "LIMITED", "LOGOUT_PENDING", "VK_RESPONSE") ||
            it.matches(Regex("(?:VK|HTTP)_[0-9]{1,6}"))
    } ?: "VK_RESPONSE"
    fun definitiveCreationRejection(code: String): Boolean = (code.matches(Regex("VK_[0-9]+")) &&
        code !in setOf("VK_1", "VK_10", "VK_13", "VK_36")) ||
        code in setOf("SDK_10", "CAPTCHA_REQUIRED", "LIMITED", "SESSION_EXPIRED", "API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED", "ACCOUNT_RESTRICTED", "CALL_UNAVAILABLE")

    fun requireCreationOwner(state: JSONObject, owner: Long, foreground: Boolean) {
        if (state.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
        if (!foreground || state.optLong("uid") != owner || owner <= 0) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
    }

    fun requestLogout(state: JSONObject, persist: () -> Unit) {
        state.put("logout_pending", true)
        persist()
    }

    fun eraseSession(state: JSONObject) {
        listOf("sdk_expired", "sdk_pending_at", "sdk_recovery", "sdk_recovered_at").forEach(state::remove)
        listOf("api_token", "api_expires", "api_invalid", "web_login_required", "connection_access_issue", "check_access_issue", "sdk", "sdk_pending", "creation_sdk", "creation_sdk_pending", "turn", "uid", "name", "avatar", "avatar_source", "captcha_url", "captcha", "login_timing", "last_creation").forEach(state::remove)
    }

    val accountBlocks = setOf("CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED", "LOGOUT_PENDING")

    fun accountRecoveryRequired(code: String): Boolean = code in setOf(
        "ACCOUNT_RESTRICTED", "CAPTCHA_UNAVAILABLE", "VK_7", "VK_15", "VK_1051")

    fun loginRetryIssue(state: JSONObject, now: Long): String? = when {
        state.optBoolean("logout_pending") -> "LOGOUT_PENDING"
        state.optLong("pause_until") > now && state.optString("status") in setOf("LIMITED", "ACCOUNT_RESTRICTED") -> state.optString("status")
        else -> null
    }

    // A failed/cancelled verification cannot lift an existing provider challenge.
    fun retainedLoginStatus(before: String, after: String): String =
        if (before in accountBlocks && after !in accountBlocks) before else after

    /** Account/Calls sessions outlive the short-lived web API token. Never conflate them. */
    fun accountIssue(state: JSONObject, now: Long, includePause: Boolean = true): String? {
        if (state.optBoolean("logout_pending")) return "LOGOUT_PENDING"
        if (state.optLong("uid") <= 0) return "LOGIN_REQUIRED"
        val code = state.optString("status")
        if (code in accountBlocks) return code
        if (includePause && state.optLong("pause_until") > now && code !in accessCodes) return code.ifEmpty { "LIMITED" }
        return null
    }

    fun requireAccount(state: JSONObject, now: Long, includePause: Boolean = true) {
        accountIssue(state, now, includePause)?.let { throw VkAuthorizedFailure(it, localGate = true) }
    }

    val accessCodes = setOf("LOGIN_REQUIRED", "SESSION_EXPIRED", "API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED")

    fun accessIssue(state: JSONObject, now: Long): String? {
        if (state.optLong("uid") <= 0) return "LOGIN_REQUIRED"
        if (state.optBoolean("web_login_required")) return "WEB_LOGIN_REQUIRED"
        val expires = state.optLong("api_expires")
        if (state.optBoolean("api_invalid") || state.optString("api_token").isBlank() ||
            state.optString("status") in accessCodes || (expires > 0 && expires <= now + 30_000)) return "API_REFRESH_REQUIRED"
        return null
    }

    fun sessionIssue(state: JSONObject, now: Long): String? = accountIssue(state, now) ?: accessIssue(state, now)

    fun connectionAccessIssue(state: JSONObject, now: Long): String? =
        state.optString("connection_access_issue").takeIf { it in accessCodes && accessIssue(state, now) != null }

    fun recordAccessIssue(state: JSONObject, code: String, connection: Boolean = false): Boolean {
        if (code !in accessCodes) return false
        if (code == "WEB_LOGIN_REQUIRED") state.put("web_login_required", true)
        else if (code != "LOGIN_REQUIRED") state.put("api_invalid", true)
        if (connection) state.put("connection_access_issue", code)
        return true
    }

    /** Local preflight: an unusable web token must not consume a hash retry slot. */
    fun checkPreflightIssue(state: JSONObject, hash: String, group: Int, now: Long): String? {
        accountIssue(state, now, includePause = false)?.let { return it }
        val turn = state.optJSONObject("turn")?.optJSONObject("${hashKey(hash)}:$group")
        if ((turn?.optLong("until") ?: 0L) > now + 60_000) return null
        accountIssue(state, now)?.let { return if (it == "LIMITED") it else "CHECK_PAUSED" }
        if (state.optJSONObject("sdk_pending")?.has(group.toString()) == true &&
            state.optJSONObject("sdk")?.optJSONObject(group.toString()) == null) return "SESSION_RENEW_REQUIRED"
        if (state.optJSONObject("sdk")?.optJSONObject(group.toString()) == null) return accessIssue(state, now)
        return null
    }

    fun previewStatus(code: String): String = when (code) {
        "" -> "ok"
        "LOGIN_REQUIRED", "WEB_LOGIN_REQUIRED", "ACCOUNT_CHANGED" -> "auth_required"
        "SESSION_EXPIRED", "API_REFRESH_REQUIRED" -> "access_required"
        "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE" -> "captcha"
        "LIMITED" -> "limited"
        "CALL_UNAVAILABLE" -> "dead"
        "TURN_AUTH", "TURN_RESPONSE", "TURN_UNREACHABLE" -> "network"
        "TURN_LIMIT" -> "limited"
        "CHECK_COOLDOWN", "CHECK_PAUSED", "BUSY" -> "cooldown"
        else -> "not_checked"
    }

    fun checkLabel(code: String): String = when (code) {
        "" -> "соединение подтверждено"
        "CALL_UNAVAILABLE" -> "звонок недоступен"
        "LOGIN_REQUIRED", "WEB_LOGIN_REQUIRED" -> "нужно подтвердить вход"
        "API_REFRESH_REQUIRED", "SESSION_EXPIRED" -> "нужно обновить доступ"
        "CHECK_COOLDOWN", "CHECK_PAUSED", "BUSY" -> "пауза проверки"
        "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE" -> "нужна проверка ВК"
        else -> "не удалось проверить"
    }

    fun sharedCheckFailure(code: String): Boolean = code.isNotBlank() && code !in setOf(
        "CALL_UNAVAILABLE", "TURN_AUTH", "TURN_RESPONSE", "TURN_UNREACHABLE", "CHECK_COOLDOWN", "CHECK_CANCELLED")

    /** Reuse a transport group's session instead of making a check-only identity. */
    fun checkGroup(state: JSONObject, hash: String, now: Long): Int {
        val prefix = hashKey(hash) + ":"
        val turns = state.optJSONObject("turn")
        turns?.keys()?.asSequence()?.filter { it.startsWith(prefix) && (turns.optJSONObject(it)?.optLong("until") ?: 0L) > now + 60_000 }
            ?.mapNotNull { it.substringAfterLast(':').toIntOrNull()?.takeIf { group -> group in 0..4096 } }
            ?.firstOrNull()?.let { return it } // A working credential needs no session renewal.
        state.optJSONObject("check_groups")?.optInt(hashKey(hash), -1)?.takeIf { it in 0..4096 }?.let { return it }
        // Even an expired relay credential identifies the existing session for
        // THIS call. Do not borrow a session currently used by another call.
        turns?.keys()?.asSequence()?.filter { it.startsWith(prefix) }
            ?.sortedByDescending { turns.optJSONObject(it)?.optLong("until") ?: 0L }
            ?.mapNotNull { it.substringAfterLast(':').toIntOrNull()?.takeIf { group -> group in 0..4096 } }
            ?.firstOrNull()?.let { return it }
        val pending = state.optJSONObject("sdk_pending")
        pending?.keys()?.asSequence()?.mapNotNull { it.toIntOrNull()?.takeIf { group -> group in 0..4096 } }
            ?.minOrNull()?.let { return it } // An uncertain/rejected session needs consent, not another identity.
        val sessions = state.optJSONObject("sdk")
        return (10..650 step 10).first { sessions?.has(it.toString()) != true }
    }

    fun sdkEndpoint(base: String): String {
        if (base.isBlank()) return SDK
        val u = URI(base)
        require(u.scheme == "https" && u.userInfo == null && u.port in setOf(-1, 443) &&
            (u.host == "calls.okcdn.ru" || u.host.orEmpty().endsWith(".calls.okcdn.ru") || u.host in setOf("api.mycdn.me", "api.ok.ru")) && u.path in setOf("", "/", "/fb.do") && u.rawQuery == null && u.rawFragment == null)
        return "https://${u.host}/fb.do"
    }

    fun turnAddress(raw: String): String? = runCatching {
        if (raw.length > 512 || (!raw.startsWith("turn:") && !raw.startsWith("turns:"))) return null
        val u = URI("https://" + raw.substringAfter(':').removePrefix("//"))
        val host = u.host?.removePrefix("[")?.removeSuffix("]") ?: return null
        if (u.userInfo != null || u.rawFragment != null || u.path !in setOf("", "/") ||
            u.rawQuery !in setOf(null, "transport=udp", "transport=tcp")) return null
        val port = if (u.port == -1) { if (raw.startsWith("turns:")) 5349 else 3478 } else u.port
        if (port !in 1..65535 || host.length > 253) return null
        raw.substringBefore(':') + ":" + "${if (':' in host) "[$host]" else host}:$port" +
            (u.rawQuery?.let { "?$it" } ?: "")
    }.getOrNull()

    fun hashKey(hash: String): String = MessageDigest.getInstance("SHA-256")
        .digest(hash.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }

    fun trustedPage(raw: String): Boolean = runCatching {
        val u = URI(raw)
        val h = u.host?.lowercase() ?: return false
        raw.length <= 16_384 && u.scheme == "https" && u.userInfo == null && u.port in setOf(-1, 443) &&
            (h == "vk.ru" || h.endsWith(".vk.ru") || h == "vk.com" || h.endsWith(".vk.com"))
    }.getOrDefault(false)

    fun sessionPage(raw: String): Boolean = runCatching {
        val u = URI(raw)
        trustedPage(raw) && u.host == "calls.vk.ru" && u.path in setOf("", "/", "/index.php") &&
            u.rawQuery == null && u.rawFragment == null
    }.getOrDefault(false)

    fun loginReturnPage(raw: String): Boolean = runCatching {
        val u = URI(raw)
        trustedPage(raw) && u.host == "calls.vk.ru" && u.path in setOf("", "/", "/index.php")
    }.getOrDefault(false)

    fun sessionScript(nonce: String, forceRefresh: Boolean = false): String = """(async()=>{const attempt=${JSONObject.quote(nonce)};
        if(window.top!==window)return;
        const officialReturn=()=>location.origin==='https://calls.vk.ru'&&/^\/(index\.php)?$/.test(location.pathname);
        const canonical=()=>officialReturn()&&!location.search&&!location.hash;
        if(!officialReturn()||typeof WdttAuthorizedSession==='undefined'||typeof WdttAuthorizedSession.postMessage!=='function')return;
        if(window.__wdttAuthorizedAttempt===attempt)return;
        window.__wdttAuthorizedAttempt=attempt;
        const active=()=>window.__wdttAuthorizedAttempt===attempt&&officialReturn();
        const send=x=>{if(active())WdttAuthorizedSession.postMessage(JSON.stringify({nonce:attempt,...x}));};try{
        if(!active())return;
        send({stage:'capture_started'});
        for(let i=0;i<120&&active()&&(typeof window.vkApi?.login!=='function'||!(Number(window.vk?.id)>0));i++)await new Promise(r=>setTimeout(r,250));
        if(!active())return;
        if(typeof window.vkApi?.login!=='function'){send({error:'WEB_PROTOCOL'});return;}
        if(!(Number(window.vk?.id)>0)){send({error:'LOGIN_REQUIRED'});return;}
        if(!canonical()){send({stage:'return_ready'});return;}
        send({stage:'site_ready'});
        let timer;const timeout=new Promise(resolve=>{timer=setTimeout(()=>resolve({error:'WEB_SESSION_TIMEOUT'}),15000);});
        let r;try{r=await Promise.race([window.vkApi.login('web_token',{}, {},$forceRefresh),timeout]);}finally{clearTimeout(timer);}
        if(!active())return;
        if(!canonical())return;
        if(r?.error==='WEB_SESSION_TIMEOUT'){send({error:r.error});return;}
        if(typeof r?.access_token!=='string'){send({error:'SESSION_EXPIRED'});return;}
        send({token:r.access_token,uid:String(window.vk.id),expires:Number(r.expires)||0});
        }catch(e){send({error:'SESSION_EXPIRED'});}})();""".trimIndent()

    fun links(a: JSONArray?): List<String> = (0 until (a?.length() ?: 0)).mapNotNull { i ->
        a?.optString(i)?.let(VkJoinLink::extractHash)?.takeIf(VkJoinLink::isValidHash)
    }.distinct().take(MAX_CALLS)

    fun hasUnappliedLinks(saved: List<String>, configured: List<String>): Boolean {
        fun normalized(values: List<String>) = values.map(VkJoinLink::extractHash)
            .filter(VkJoinLink::isValidHash).toSet()
        val available = normalized(saved)
        // Order and duplicates do not make an already configured set a new set.
        return available.isNotEmpty() && available != normalized(configured)
    }

    fun callLink(response: JSONObject): String {
        if (response.has("error") || response.has("error_code")) throw VkAuthorizedFailure("CREATE_UNKNOWN")
        val body = response.optJSONObject("response") ?: throw VkAuthorizedFailure("CREATE_UNKNOWN")
        if (!conversationIdPattern.matches(body.optString("call_id"))) throw VkAuthorizedFailure("CREATE_UNKNOWN")
        val candidates = listOf("join_link", "vk_join_link").map { body.optString(it) }
        return candidates.map(VkJoinLink::extractHash).firstOrNull(VkJoinLink::isValidHash)
            ?: throw VkAuthorizedFailure("CREATE_UNKNOWN")
    }

    fun networkFailure(error: Throwable): String {
        val causes = generateSequence(error) { it.cause }.take(8).toList()
        if (causes.any { it is SecurityException || it is android.system.ErrnoException &&
                it.errno in setOf(android.system.OsConstants.EACCES, android.system.OsConstants.EPERM) }) return "NETWORK_BLOCKED"
        if (causes.any { it is java.net.UnknownHostException }) return "NETWORK_DNS"
        if (causes.any { it is java.net.SocketTimeoutException }) return "TIMEOUT"
        return "NETWORK"
    }

    fun networkProblem(code: String): Boolean = code in setOf("NETWORK_REQUIRED", "NETWORK_BLOCKED",
        "NETWORK_DNS", "NETWORK_CHANGED", "NETWORK", "WEB_NETWORK", "TIMEOUT", "TLS", "WEB_HTTP") ||
        code.matches(Regex("HTTP_5[0-9]{2}"))

    fun transientProblem(code: String): Boolean = networkProblem(code) ||
        code in setOf("WEB_RENDER", "WEB_RENDER_KILLED", "WEB_RENDER_CRASH", "WEB_PROTOCOL", "WEB_SESSION_TIMEOUT")

    fun localProblem(code: String, recordedAt: Long, revision: Long): String =
        code.takeUnless { transientProblem(it) && recordedAt != revision }.orEmpty()

    fun rendererFailure(current: Boolean, active: Boolean, crashed: Boolean): String? =
        if (!current || !active) null else if (crashed) "WEB_RENDER_CRASH" else "WEB_RENDER_KILLED"

    fun problemTitle(code: String): String = when {
        code in setOf("WEB_RENDER", "WEB_RENDER_KILLED", "WEB_RENDER_CRASH") -> "Окно входа закрылось"
        transientProblem(code) -> "Последняя попытка не удалась"
        else -> "Не удалось продолжить"
    }

    fun message(code: String): String = when (code) {
        "TURN_AUTH" -> "Сервер звонков не принял данные подключения. Повторите проверку позже; хеш не помечен закрытым."
        "TURN_LIMIT" -> "Сервер звонков временно ограничил подключения. Подождите и повторите проверку."
        "TURN_RESPONSE", "TURN_UNREACHABLE" -> "Не удалось подтвердить соединение с сервером звонков ВК. Проверьте сеть и повторите позже. Это не означает, что хеш закрыт."
        "CHECK_PAUSED" -> "Запросы временно приостановлены после предыдущей попытки. Подождите и повторите проверку. Вход и хеши сохранены."
        "CHECK_COOLDOWN" -> "Этот хеш уже проверялся недавно. Подождите до 30 секунд перед повторной проверкой."
        "LOGIN_REQUIRED" -> "Подключите аккаунт в настройках ВК. Сохранённые ссылки не удалены."
        "SESSION_EXPIRED", "API_REFRESH_REQUIRED" -> "Для этого действия нужен свежий доступ ВК. Откройте «Аккаунт и хеши». Вход и ВК-хеши сохранены."
        "WEB_LOGIN_REQUIRED" -> "ВК требует подтвердить вход на официальной странице. Сохранённые сессии звонков и ссылки не удалены."
        "ACCESS_UPDATED" -> "Доступ ВК обновлён через сохранённый вход. Новые звонки не создавались."
        "ACCOUNT_CONNECTED" -> "Аккаунт ВК подключён. Вход сохранён на телефоне."
        "CHECK_CANCELLED" -> "Контекст проверки изменился. Повторите проверку текущих хешей."
        "SESSION_RENEW_REQUIRED" -> "Ответ на получение сессии звонков не сохранился. Откройте «Аккаунт и хеши» и разрешите повторное подключение. Вход и хеши сохранены."
        "SESSION_RECOVERY_WAIT" -> "Сессия звонков ещё не восстановлена. Приложение выдержит паузу и повторит попытку автоматически. Вход и хеши сохранены."
        "SESSION_RETRY_WAIT" -> "После обрыва запроса подождите до 30 секунд перед повторным подключением. Вход и хеши сохранены."
        "ACCOUNT_CHANGED" -> "ВК открыл другой аккаунт. Подтвердите показанный профиль перед продолжением."
        "ACCOUNT_RESTRICTED" -> "ВК ограничил аккаунт. Запросы остановлены; проверьте аккаунт на официальной странице ВК."
        "CAPTCHA_REQUIRED" -> "ВК запросил проверку. Откройте настройки ВК и пройдите её; повторные запросы приостановлены."
        "LIMITED" -> "ВК временно ограничил запросы. Автоматическое создание звонков не выполняется; повторите позже."
        "CREATE_UNKNOWN" -> "Ответ на создание звонка не получен. Уже полученные хеши сохранены. Можно продолжить получение; скрытых повторов нет."
        "CREATE_BLOCKED" -> "Результат прошлого создания неизвестен. Можно применить полученные хеши или продолжить получение отдельной кнопкой."
        "CREATE_BUDGET" -> "За последний час уже отправлено 8 запросов создания. Сохранённые хеши доступны; получение новых временно приостановлено."
        "STORAGE_LOCKED" -> "Защищённое хранилище ВК недоступно. Новые звонки не создаются: журнал прошлых запросов нельзя безопасно прочитать."
        "CAPTCHA_UNAVAILABLE" -> "ВК не предоставил совместимую страницу проверки. Откройте официальный сайт ВК и проверьте аккаунт; запросы приостановлены."
        "CALL_UNAVAILABLE" -> "ВК не разрешил присоединиться к этому звонку. Попробуйте позже или выберите другую сохранённую ссылку. Вход и хеши сохранены."
        "VK_7", "VK_15", "VK_1051" -> "ВК не разрешил это действие. Это не подтверждает блокировку всего аккаунта. Повторите позже или проверьте вход ВК; хеши сохранены."
        "WEBVIEW_REQUIRED" -> "Обновите Android System WebView: безопасный канал официального входа недоступен."
        "NETWORK_REQUIRED" -> "Прямая сеть телефона недоступна для ВК. Если включён другой VPN, добавьте TARVIS в его исключения или отключите его на время входа. Сохранённые данные не удалены."
        "NETWORK_BLOCKED" -> "Android не разрешил прямое соединение с ВК. Причиной может быть другой VPN: добавьте TARVIS в его исключения или отключите его на время входа. Сохранённые данные не удалены."
        "NETWORK_DNS" -> "Не удалось определить адрес ВК в прямой сети телефона. Проверьте соединение и настройки DNS. Сохранённые данные не удалены."
        "NETWORK_CHANGED" -> "Сеть телефона изменилась во время запроса ВК. Повторите нужное действие; сессия и ссылки сохранены."
        "NETWORK", "WEB_NETWORK" -> "Не удалось связаться с ВК. Проверьте сеть и повторите нужное действие. Сохранённые данные не удалены."
        "WEB_HTTP" -> "ВК не загрузил страницу входа. Попробуйте позже; сохранённые данные не удалены."
        "WEB_RENDER", "WEB_RENDER_KILLED" -> "Android закрыл страницу входа. Откройте её снова. Сохранённые данные не удалены."
        "WEB_RENDER_CRASH" -> "При отображении страницы входа произошёл сбой. Откройте её снова. Сохранённые данные не удалены."
        "WEB_PROTOCOL" -> "Страница ВК не подготовила доступ. Повторите действие; сохранённые данные не удалены."
        "WEB_SESSION_TIMEOUT" -> "Не удалось завершить вход: страница ВК не ответила вовремя. Повторите вход; сохранённые данные не удалены."
        "TLS" -> "Не удалось проверить защищённое соединение с ВК. Страница входа остановлена; сохранённые данные не удалены."
        "LOGOUT_PENDING" -> "Не удалось завершить локальный выход. Повторите выход перед новым входом."
        "LOGOUT_STOP_FAILED" -> "Не удалось подтвердить остановку подключения. Вход ВК сохранён. Отключите туннель и повторите выход."
        "LOGOUT_WAIT_TIMEOUT" -> "Не удалось дождаться результата выхода. Откройте аккаунт ВК и проверьте его состояние перед повторной попыткой."
        "PROFILE_CHANGED" -> "Профиль изменился. Откройте его настройки заново."
        "DISABLED" -> "Авторизованные звонки выключены для этого профиля."
        "BUSY" -> "Другая операция ВК ещё выполняется. Дождитесь её завершения."
        "MODE_ON" -> "Авторизованные звонки включены для профиля."
        "MODE_OFF" -> "Авторизованные звонки выключены для профиля."
        "FOREGROUND_REQUIRED" -> "Откройте окно аккаунта ВК и повторите действие."
        "TIMEOUT" -> "ВК не ответил вовремя. Сессия и уже сохранённые ссылки не удалены."
        "CALL_EXIT_UNKNOWN" -> "ВК-хеш сохранён, но ВК не подтвердил выход из созданного звонка. Получение остановлено: проверьте звонки в ВК перед продолжением."
        "VK_10" -> "ВК сообщил внутреннюю ошибку (код 10). Это не означает потерю входа. Полученные ВК-хеши сохранены."
        "SDK_10" -> "Сервис звонков не разрешил запрос (код 10). Сохранённый вход и ВК-хеши не удалены."
        "SDK_1107" -> "Сервис звонков ВК отклонил запрос (код 1107). Это не подтверждает потерю входа или неисправность хешей. Вход и хеши сохранены."
        "SDK_104" -> "Сервис звонков отклонил подпись запроса (код 104). Это не подтверждает истечение сессии. Вход и хеши сохранены."
        "VK_104" -> "ВК не нашёл запрошенные данные. Это не подтверждает потерю входа или закрытие всех звонков."
        else -> "ВК не выполнил запрос ($code). Сессия и сохранённые ссылки не удалены."
    }

    fun providerError(error: JSONObject, sdk: Boolean = false): VkAuthorizedFailure {
        val n = error.optInt("error_code", -1)
        val text = error.optString("error_msg").lowercase()
        val code = when {
            n == 14 -> "CAPTCHA_REQUIRED"
            !sdk && n == 17 -> "WEB_LOGIN_REQUIRED"
            !sdk && n in setOf(18, 37) || "frozen" in text || "account is blocked" in text || "user is blocked" in text -> "ACCOUNT_RESTRICTED"
            !sdk && n in setOf(6, 9, 29, 103) || sdk && n in setOf(8, 9, 11) || "flood" in text || "rate limit" in text -> "LIMITED"
            !sdk && n == 5 || sdk && n in setOf(102, 103) -> "SESSION_EXPIRED"
            n in setOf(951, 954, 9000, 9008) -> "CALL_UNAVAILABLE"
            else -> if (n in 0..1_000_000) (if (sdk) "SDK_$n" else "VK_$n") else "VK_RESPONSE"
        }
        return VkAuthorizedFailure(code)
    }
}

internal class VkAuthorizedFailure(val code: String, val sdkDiagnostic: JSONObject? = null,
    val localGate: Boolean = false) : Exception(code)

/** UI acknowledgement never changes account restrictions or persisted request backoff. */
internal class VkAuthorizedProblems(initialStatus: String) {
    var revision = 0L
        private set
    var pageFailure = ""
        private set
    private var dismissed = initialStatus.takeIf(VkAuthorizedProtocol::transientProblem)
    fun visible(status: String): String = status.takeUnless { it == dismissed }.orEmpty()
    fun reset(status: String, networkOnly: Boolean = false) {
        // A fresh Activity/retry also invalidates its old local exception.
        revision++
        if (if (networkOnly) VkAuthorizedProtocol.networkProblem(status) else VkAuthorizedProtocol.transientProblem(status)) {
            dismissed = status
        }
        if (!networkOnly || VkAuthorizedProtocol.networkProblem(pageFailure)) pageFailure = ""
    }
    fun recorded() { revision++; dismissed = null; pageFailure = "" }
    fun documentFailed(code: String) { recorded(); pageFailure = code }
}

/** Ordered callback snapshots; their initial delivery is not a network change. */
internal class VkAuthorizedNetworkChanges<N>(initial: Set<N>) {
    private val known = initial.toMutableSet()
    private val capabilities = mutableMapOf<N, Any>()
    private val links = mutableMapOf<N, Any>()
    private val blocked = mutableMapOf<N, Boolean>()
    fun available(value: N): Boolean = known.add(value)
    fun capabilities(value: N, snapshot: Any): Boolean =
        capabilities.put(value, snapshot)?.let { it != snapshot } == true
    fun links(value: N, snapshot: Any): Boolean = links.put(value, snapshot)?.let { it != snapshot } == true
    fun blocked(value: N, snapshot: Boolean): Boolean = blocked.put(value, snapshot)?.let { it != snapshot } == true
    fun lost(value: N): Boolean {
        capabilities.remove(value); links.remove(value); blocked.remove(value)
        return known.remove(value)
    }
}

/** Observations only, never persisted. A TURN allocation is not a VPN traffic test. */
internal class VkAuthorizedChecks {
    private var epoch = ""
    private var owner = 0L
    private val results = linkedMapOf<String, JSONObject>()
    fun scope(value: String, uid: Long) {
        require(value.length in 1..64)
        if (epoch != value || owner != uid) { clear(); epoch = value; owner = uid }
    }
    private var report = JSONObject()
    fun clear() { results.clear(); report = JSONObject() }
    fun begin(hashes: List<String>, now: Long) {
        report = JSONObject().put("running", true).put("at", now).put("current", 0)
            .put("total", hashes.size).put("processed", 0).put("items", JSONObject())
    }
    fun checking(index: Int) { report.put("current", index) }
    fun completed(hash: String, code: String, now: Long, checked: Boolean, cached: Boolean = false) {
        report.getJSONObject("items").put(VkAuthorizedProtocol.hashKey(hash), JSONObject()
            .put("code", code).put("at", now).put("checked", checked).put("cached", cached))
        if (checked) report.put("processed", report.optInt("processed") + 1)
    }
    fun finish(now: Long) { report.put("running", false).put("current", 0).put("at", now) }
    fun batch(now: Long): JSONObject = if (report.optBoolean("running") || now - report.optLong("at") in 0..120_000L)
        JSONObject(report.toString()) else JSONObject()
    fun cached(hash: String, now: Long): JSONObject? = results[VkAuthorizedProtocol.hashKey(hash)]
        ?.takeIf { now - it.optLong("at") in 0..120_000L }?.let { JSONObject(it.toString()) }
    fun matches(value: String, uid: Long): Boolean = epoch == value && owner == uid
    fun record(hash: String, code: String, now: Long, value: String, uid: Long) {
        if (!matches(value, uid)) return // A late reply cannot revive another UI/account's results.
        // Keep independent observations; a batch marks unattempted hashes explicitly.
        val key = VkAuthorizedProtocol.hashKey(hash)
        results.remove(key)
        while (results.size >= 4) results.remove(results.keys.first())
        results[key] = JSONObject().put("code", code).put("at", now)
    }
    fun snapshot(now: Long): JSONObject = JSONObject().also { out ->
        val batch = batch(now).optJSONObject("items")
        if (batch != null) batch.keys().forEach { key ->
            val result = batch.getJSONObject(key)
            if (now - result.optLong("at") in 0..120_000L) out.put(key, JSONObject(result.toString()))
        } else results.forEach { (key, result) ->
            if (now - result.optLong("at") in 0..120_000L) out.put(key, JSONObject(result.toString()))
        }
    }
}

/** Persist BEFORE sending a mutation. A missing response is never permission to send it again. */
internal class VkAuthorizedLedger(private val state: JSONObject, private val persist: () -> Unit) {
    private val entries get() = state.optJSONArray("attempts") ?: JSONArray().also { state.put("attempts", it) }

    fun recoverServerFailures() {
        val latest = (0 until entries.length()).map(entries::getJSONObject).associateBy { it.optLong("owner") }
        var changed = false
        latest.values.forEach {
            if (it.optString("phase") == "rejected" && it.optString("code") in setOf("VK_1", "VK_10", "VK_13", "VK_36")) {
                it.put("phase", "unknown"); changed = true
            }
        }
        if (changed) persist()
    }

    fun blocked(ownerId: Long? = null): Boolean = (0 until entries.length()).any {
        val item = entries.getJSONObject(it)
        (ownerId == null || item.optLong("owner") == ownerId) &&
            (item.optString("phase") in setOf("sent", "unknown") ||
                item.optString("leave_state") in setOf("pending", "sent", "unknown"))
    }

    fun begin(ownerId: Long, now: Long, conversationId: String? = null): Int {
        check(ownerId > 0)
        if (conversationId != null) VkAuthorizedProtocol.requireConversationId(conversationId)
        if (blocked(ownerId)) throw VkAuthorizedFailure("CREATE_BLOCKED")
        for (i in entries.length() - 1 downTo 0) {
            val item = entries.getJSONObject(i)
            if (item.optString("phase") !in setOf("sent", "unknown", "received") && now - item.optLong("sent_at") >= 86_400_000L) entries.remove(i)
        }
        val ownerAttempts = (0 until entries.length()).map(entries::getJSONObject).filter { it.optLong("owner") == ownerId }
        if (ownerAttempts.count { now - it.optLong("sent_at") < VkAuthorizedProtocol.CREATE_WINDOW_MS } >= VkAuthorizedProtocol.CREATE_WINDOW_LIMIT) {
            throw VkAuthorizedFailure("CREATE_BUDGET")
        }
        val last = ownerAttempts.maxOfOrNull { it.optLong("sent_at") } ?: 0L
        if (now < last || now - last < VkAuthorizedProtocol.CREATE_SPACING_MS) throw VkAuthorizedFailure("BUSY")
        val index = entries.length()
        val entry = JSONObject().put("owner", ownerId).put("sent_at", now).put("phase", "sent")
        if (conversationId != null) entry.put("conversation_id", conversationId)
        entries.put(entry)
        persist()
        return index
    }

    fun received(index: Int, hash: String) {
        require(VkJoinLink.isValidHash(hash))
        val item = entries.getJSONObject(index)
        check(item.optString("phase") == "sent")
        item.put("hash", hash).put("phase", "received")
        if (item.has("conversation_id")) item.put("leave_state", "pending")
        persist()
    }

    fun hangupSent(index: Int) {
        val item = entries.getJSONObject(index)
        check(item.optString("phase") == "received" && item.optString("leave_state") == "pending")
        item.put("leave_state", "sent"); persist()
    }

    fun hangupCompleted(index: Int) {
        val item = entries.getJSONObject(index)
        check(item.optString("phase") == "received" && item.optString("leave_state") == "sent")
        item.put("leave_state", "done"); persist()
    }

    fun hangupUnknown(index: Int) {
        entries.getJSONObject(index).put("leave_state", "unknown"); persist()
    }

    fun rejected(index: Int, code: String) {
        val item = entries.getJSONObject(index)
        check(item.optString("phase") == "sent")
        item.put("phase", "rejected").put("code", code)
        persist()
    }

    fun unknown(index: Int) {
        entries.getJSONObject(index).put("phase", "unknown")
        persist()
    }

    fun acknowledgeUnknown(ownerId: Long) {
        // Only a separate, explicit foreground confirmation may clear this gate.
        // Keep the attempt in the hourly budget even if the user could not find its result.
        (0 until entries.length()).map(entries::getJSONObject).filter {
            it.optLong("owner") == ownerId && it.optString("phase") in setOf("sent", "unknown")
        }.forEach { it.put("phase", "acknowledged") }
        (0 until entries.length()).map(entries::getJSONObject).filter {
            it.optLong("owner") == ownerId && it.optString("leave_state") in setOf("pending", "sent", "unknown")
        }.forEach { it.put("leave_state", "acknowledged") }
        persist()
    }

    fun archiveReceived(ownerId: Long) {
        check(!blocked(ownerId))
        (0 until entries.length()).map(entries::getJSONObject).filter {
            it.optLong("owner") == ownerId && it.optString("phase") == "received"
        }.forEach { it.put("phase", "archived") }
        persist()
    }
}
