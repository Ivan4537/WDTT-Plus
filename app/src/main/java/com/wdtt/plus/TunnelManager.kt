package com.wdtt.plus

import android.content.Context
import android.os.Build
import android.util.Base64
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.io.File
import java.net.InetAddress
import java.text.SimpleDateFormat
import java.security.MessageDigest
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong

import androidx.compose.runtime.Stable

@Stable
enum class LogSeverity {
    Info,
    Warning,
    Error
}

@Stable
data class LogEntry(
    val key: String,
    val message: String,
    val count: Int = 1,
    val priority: Int = 99, // 0 - Creds, 1 - DTLS, 2 - Ready, 3 - Stats, 99 - Errors/Other
    val severity: LogSeverity = LogSeverity.Info
) {
    val isError: Boolean get() = severity == LogSeverity.Error
}

@Stable
data class ConnectionHoldDiagnostics(
    val modeSelected: Boolean = false,
    val active: Boolean = false,
    val cpuWakeLockHeld: Boolean = false,
    val wifiLockHeld: Boolean = false,
    val wifiTransportAvailable: Boolean = false,
    val deviceInteractive: Boolean = true,
)

internal fun addPhoneTimeToSleepLog(
    message: String,
    nowMs: Long = System.currentTimeMillis(),
    timeZone: TimeZone = TimeZone.getDefault(),
): String {
    val prefix = "[СОН] "
    if (!message.startsWith(prefix)) return message
    val body = message.removePrefix(prefix)
    if (body.isBlank()) return message

    val formatter = SimpleDateFormat("HH:mm:ss", Locale.ROOT).apply {
        this.timeZone = timeZone
    }
    val phoneTime = formatter.format(Date(nowMs))
    val boundary = body.indexOfAny(charArrayOf(';', '.', ':', '!', '?'))
    return if (boundary > 0) {
        "$prefix${body.substring(0, boundary)} в $phoneTime${body.substring(boundary)}"
    } else {
        "$prefix$body в $phoneTime"
    }
}

internal fun accessLifecycleLogKey(sourceKey: String, message: String, warning: Boolean): String {
    val normalizedMessage = message.trim().replace(Regex("\\s+"), " ")
    val severity = if (warning) "warning" else "info"
    return "access_${severity}_${normalizedMessage.ifBlank { sourceKey.trim() }}"
}

internal fun shouldLogWakeWorkerCompletion(
    progressChanged: Boolean,
    readyWorkers: Int,
    targetWorkers: Int,
    generation: Long,
    completedGeneration: Long,
): Boolean = progressChanged &&
    targetWorkers > 0 &&
    readyWorkers >= targetWorkers &&
    generation != completedGeneration

internal fun shouldUseVkCallsPreflight(
    enabledByUser: Boolean,
    cooldownUntilMs: Long,
    nowMs: Long = System.currentTimeMillis(),
): Boolean = enabledByUser && nowMs >= cooldownUntilMs

private val vkCallsMarker = Regex("""\[(?:VK|ВК)Calls]""", RegexOption.IGNORE_CASE)
private val vkCallsFloodLog = Regex(
    """\[(?:VK|ВК)Calls]\s+(?:VK|ВК) временно ограничил анонимный вход""",
    RegexOption.IGNORE_CASE,
)

internal fun vkCallsPreflightCooldownForLog(line: String): Long = when {
    vkCallsFloodLog.containsMatchIn(line) -> 60_000L
    // CAPTCHA and ordinary network failures are scoped to one join link in
    // the native client. Persisting either as an Android-wide cooldown made a
    // later native restart skip modern VKCalls for every independent hash and
    // created a cascade of legacy CAPTCHA requests. Only a confirmed flood is
    // shared by the public IP and must survive a quick process restart.
    else -> 0L
}

internal fun isVkDnsUnavailableLog(line: String): Boolean =
    line.contains("DNS до VK недоступен", ignoreCase = true) ||
        line.contains("DNS до ВК недоступен", ignoreCase = true)

internal fun isVkSmartCaptchaStartLog(line: String): Boolean =
    line.contains("Решаю VK Smart Captcha", ignoreCase = true) ||
        line.contains("Решаю ВК Smart Captcha", ignoreCase = true)

internal data class VkCallsLogPresentation(
    val key: String,
    val message: String,
    val warning: Boolean = false,
)

private data class UpdateApkDownloadWaiter(
    val result: CompletableDeferred<Boolean>,
    val onProgress: suspend (Long, Long) -> Unit,
)

internal sealed interface DeploySafeRelayResult {
    data class Success(val payload: String) : DeploySafeRelayResult
    data class Unavailable(val reason: String) : DeploySafeRelayResult
}

internal sealed interface OpaqueHttpsRelayResult {
    data class Success(
        val status: Int,
        val body: String,
        val codeHint: String,
    ) : OpaqueHttpsRelayResult

    data class Unavailable(val reason: String) : OpaqueHttpsRelayResult
}

private data class DeploySafeRelayWaiter(
    val result: CompletableDeferred<DeploySafeRelayResult>,
    val outputFile: File,
)

internal fun deployTargetMatchesActivePeer(targetHost: String, peer: String): Boolean {
    val target = normalizedDeployHost(targetHost)
    val active = normalizedDeployHost(peer)
    return target.isNotBlank() && target == active
}

private fun normalizedDeployHost(value: String): String {
    val trimmed = value.trim()
    if (trimmed.isBlank()) return ""
    val host = when {
        trimmed.startsWith("[") && trimmed.contains(']') -> trimmed.substring(1, trimmed.indexOf(']'))
        trimmed.count { it == ':' } == 1 && trimmed.substringAfterLast(':').toIntOrNull() != null ->
            trimmed.substringBeforeLast(':')
        else -> trimmed
    }
    return host.trimEnd('.').lowercase()
}

private fun isDeployIpLiteral(host: String): Boolean {
    if (host.contains(':')) return true // После нормализации двоеточие остаётся только у IPv6.
    val parts = host.split('.')
    return parts.size == 4 && parts.all { part ->
        part.isNotEmpty() && part.all(Char::isDigit) && part.toIntOrNull() in 0..255
    }
}

internal fun deployResolvedHostsMatch(
    targetHost: String,
    peer: String,
    resolve: (String) -> Set<String>,
): Boolean = classifyDeployTargetMatch(targetHost, peer, resolve).isSameServer

internal fun classifyDeployTargetMatch(
    targetHost: String,
    peer: String,
    resolve: (String) -> Set<String>,
): DeploySafeRelayTargetMatch {
    val target = normalizedDeployHost(targetHost)
    val active = normalizedDeployHost(peer)
    if (target.isBlank() || active.isBlank()) return DeploySafeRelayTargetMatch.Unresolved
    if (target == active) return DeploySafeRelayTargetMatch.Exact
    // Разные домены могут делить один IP (CDN, reverse proxy), поэтому одного
    // совпавшего DNS-ответа недостаточно, чтобы передавать пароль администратора.
    // Автосопоставление предназначено только для безопасной пары «домен ↔ IP».
    if (!isDeployIpLiteral(target) && !isDeployIpLiteral(active)) {
        return DeploySafeRelayTargetMatch.Unresolved
    }
    val targetAddresses = resolve(target)
    if (targetAddresses.isEmpty()) return DeploySafeRelayTargetMatch.Unresolved
    val activeAddresses = resolve(active)
    return when {
        activeAddresses.isEmpty() -> DeploySafeRelayTargetMatch.Unresolved
        targetAddresses.any(activeAddresses::contains) -> DeploySafeRelayTargetMatch.Resolved
        else -> DeploySafeRelayTargetMatch.Different
    }
}

internal enum class DeploySafeRelayTargetMatch {
    Exact,
    Resolved,
    Different,
    Unresolved,

    ;

    val isSameServer: Boolean
        get() = this == Exact || this == Resolved
}

internal data class DeploySafeRelayAvailability(
    val transportAvailable: Boolean,
    val targetMatch: DeploySafeRelayTargetMatch,
) {
    val available: Boolean
        get() = transportAvailable && targetMatch.isSameServer

    fun unavailableMessage(): String = when {
        !transportAvailable -> "рабочий канал TARVIS ещё не готов"
        targetMatch == DeploySafeRelayTargetMatch.Different ->
            "Адрес в «Деплое» ведёт к другому серверу, чем активный профиль TARVIS. " +
                "Безопасный канал сейчас читает состояние только активного сервера. " +
                "Если это один VPS, укажите в «Туннеле» и «Деплое» один и тот же IP-адрес или домен. " +
                "Управление другим сервером через отдельный активный профиль пока не поддерживается."
        else ->
            "Не удалось подтвердить, что адрес в «Деплое» и адрес активного профиля TARVIS относятся к одному серверу. " +
                "Укажите в «Туннеле» и «Деплое» один и тот же IP-адрес или домен."
    }
}

private fun resolveDeployHostAddresses(host: String): Set<String> = runCatching {
    InetAddress.getAllByName(host).mapTo(linkedSetOf()) { address ->
        address.address.joinToString(":") { byte -> "%02x".format(byte.toInt() and 0xff) }
    }
}.getOrDefault(emptySet())

internal fun transportControlRelayAvailable(
    running: Boolean,
    activeWorkers: Int,
    activeMode: String,
    vpnSlotYieldRequested: Boolean,
): Boolean = running &&
    activeWorkers > 0 &&
    (activeMode != TUNNEL_MODE_VPN || !vpnSlotYieldRequested)

internal fun classifyVkCallsLog(line: String, isError: Boolean = false): VkCallsLogPresentation? {
    val marker = vkCallsMarker.find(line) ?: return null
    val text = line.substring(marker.range.last + 1).trim()
    return when {
        text.contains("TURN credentials получены", true) ->
            VkCallsLogPresentation("vkcalls_ok", "[ВКCalls] Основной бескапчевый провайдер сработал ✓")
        (text.contains("запросил", true) && text.contains("CAPTCHA", true)) ||
            text.contains("captcha required", true) ->
            VkCallsLogPresentation(
                "vkcalls_captcha_fallback",
                "[ВКCalls] Основной провайдер запросил CAPTCHA — используем автоматический резерв",
            )
        text.contains("временно ограничил", true) || text.contains("flood", true) || text.contains("rate limit", true) ->
            VkCallsLogPresentation(
                "vkcalls_limit_fallback",
                "[ВКCalls] ВК временно ограничил анонимные запросы — используем резерв",
            )
        text.contains("временно пропущен", true) ->
            VkCallsLogPresentation(
                "vkcalls_paused_fallback",
                "[ВКCalls] Основной провайдер временно пропущен после недавнего сбоя — используем резерв",
            )
        text.contains("preflight не сработал", true) && isVkCallsNetworkFailure(text) ->
            VkCallsLogPresentation(
                "vkcalls_network_fallback",
                "[ВКCalls] Основной провайдер не ответил по сети — используем резерв",
            )
        text.contains("preflight не сработал", true) && isVkCallsResponseDrift(text) ->
            VkCallsLogPresentation(
                "vkcalls_response_fallback",
                "[ВКCalls] Ответ основного провайдера изменился — используем резерв",
            )
        text.contains("preflight не сработал", true) ||
            text.contains("продолжаем резервную legacy-цепочку", true) ->
            VkCallsLogPresentation(
                "vkcalls_rejected_fallback",
                "[ВКCalls] Основной провайдер не принял анонимную сессию — используем резерв",
            )
        text.contains("пробуем совместимый резерв", true) ->
            VkCallsLogPresentation(
                "vkcalls_api_fallback",
                "[ВКCalls] Основной API-домен не ответил — пробуем совместимый резерв",
            )
        text.contains(Regex("""preflight\s+\d+/\d+""")) ||
            text.equals("preflight", ignoreCase = true) ->
            VkCallsLogPresentation("vkcalls_start", "[ВКCalls] Пробуем основной бескапчевый провайдер...")
        text.contains("первая анонимная сессия не принята", true) ->
            VkCallsLogPresentation(
                "vkcalls_retry",
                "[ВКCalls] Повторяем проверку с новой анонимной сессией...",
            )
        isError ->
            VkCallsLogPresentation("vkcalls_status", "[VKCalls] $text", warning = true)
        else ->
            VkCallsLogPresentation("vkcalls_status", "[VKCalls] $text")
    }
}

private fun isVkCallsNetworkFailure(text: String): Boolean {
    val value = text.lowercase()
    return listOf(
        "timeout",
        "deadline exceeded",
        "no such host",
        "network is unreachable",
        "connection refused",
        "connection reset",
        "broken pipe",
        "unexpected eof",
        "can't assign requested address",
        "vk https",
        "read response",
    ).any(value::contains)
}

private fun isVkCallsResponseDrift(text: String): Boolean {
    val value = text.lowercase()
    return listOf(
        " decode ",
        " parse",
        "expected object",
        "expected non-empty",
        "expected number",
        "invalid response",
    ).any(value::contains)
}

internal fun boundedVkCallsPreflightCooldownUntil(
    untilMs: Long,
    nowMs: Long = System.currentTimeMillis(),
    maxDurationMs: Long = 2 * 60_000L,
): Long = if (untilMs > nowMs && untilMs - nowMs <= maxDurationMs) untilMs else 0L

@Stable
enum class ConnectionIssueKind {
    GENERAL,
    CONNECTION_RECOVERY,
    ACCESS,
    PROXY_PORT_IN_USE,
    VK_GUEST_AUTH_REQUIRED,
    VK_MODE_SETTINGS,
}

@Stable
data class ConnectionIssue(
    val title: String,
    val action: String,
    val isError: Boolean = true,
    val kind: ConnectionIssueKind = ConnectionIssueKind.GENERAL,
)

internal data class ProxyErrorPresentation(
    val issue: ConnectionIssue,
    val logMessage: String,
    val readyAddress: String? = null,
    val readyAddresses: List<String> = emptyList(),
)

internal fun proxyErrorPresentation(payload: String): ProxyErrorPresentation {
    val parts = payload.split('|', limit = 3)
    if (parts.firstOrNull() == "port_in_use") {
        val address = parts.getOrNull(1).orEmpty().trim()
        val port = address.substringAfterLast(':', "").toIntOrNull()?.takeIf { it in 1..65535 }
        val safeAddress = address.takeIf {
            port != null && Regex("^(?:[0-9]{1,3}\\.){3}[0-9]{1,3}:[0-9]{1,5}$").matches(it)
        }
        val endpointText = safeAddress?.let { "$it уже занят. " }.orEmpty()
        return ProxyErrorPresentation(
            issue = ConnectionIssue(
                title = "Порт прокси уже занят",
                action = endpointText +
                    "Порт ${port ?: "прокси"} уже используется другим приложением или предыдущим процессом TARVIS. " +
                    "Выберите другой порт в настройках прокси.",
                kind = ConnectionIssueKind.PROXY_PORT_IN_USE,
            ),
            logMessage = "[ПРОКСИ] Порт занят: ${safeAddress ?: "адрес не определён"}",
        )
    }
    val reason = when (parts.firstOrNull()) {
        "startup" -> parts.drop(1).joinToString("|")
        else -> payload
    }.ifBlank { "неизвестная ошибка" }
    return ProxyErrorPresentation(
        issue = ConnectionIssue(
            title = "Прокси не запустился",
            action = "Проверьте порт, сеть и настройки аутентификации. Причина: $reason",
        ),
        logMessage = "[ПРОКСИ] $reason",
    )
}

internal val ConnectionIssue.isStandaloneUiIssue: Boolean
    get() = kind != ConnectionIssueKind.ACCESS

enum class NetworkRecoveryAction {
    SoftRestart,
    StopVpn
}

internal fun shouldDeferRepeatedTransportErrorStop(
    line: String,
    refusedCount: Int,
    threshold: Int = 400,
): Boolean {
    if (refusedCount < threshold) return false
    val lower = line.lowercase(Locale.ROOT)
    return "connection refused" in lower ||
        "timeout" in lower ||
        "timed out" in lower ||
        "таймаут" in lower ||
        "тайм-аут" in lower ||
        "network is unreachable" in lower ||
        "network unreachable" in lower ||
        "no route to host" in lower ||
        "enetunreach" in lower
}

internal fun stableNetworkRecoveryAction(@Suppress("UNUSED_PARAMETER") completedAttempts: Int): NetworkRecoveryAction =
    NetworkRecoveryAction.SoftRestart

internal fun shouldBlockVpnStart(vpnSlotYieldRequested: Boolean): Boolean =
    vpnSlotYieldRequested

internal fun confirmedFailureRecoveryAction(
    hardFailure: Boolean,
    completedAttempts: Int,
): NetworkRecoveryAction = if (hardFailure) {
    if (completedAttempts == 0) {
        NetworkRecoveryAction.SoftRestart
    } else {
        NetworkRecoveryAction.StopVpn
    }
} else {
    stableNetworkRecoveryAction(completedAttempts)
}

internal fun hasConfirmedNetworkFailureAtOrAfter(
    running: Boolean,
    hardNetworkErrorAtMs: Long,
    sinceMs: Long,
): Boolean = running && hardNetworkErrorAtMs > 0L && hardNetworkErrorAtMs >= sinceMs

internal fun shouldResetNetworkRecoveryFromStats(
    downstreamChanged: Boolean,
    hardNetworkFailure: Boolean,
    trafficChanged: Boolean,
    statsTrafficStagnant: Boolean,
): Boolean {
    if (downstreamChanged) return true
    return !hardNetworkFailure &&
        (trafficChanged || !statsTrafficStagnant)
}

internal data class TrafficSignatureDelta(
    val initializeBaseline: Boolean,
    val downstreamChanged: Boolean,
    val upstreamChanged: Boolean,
) {
    val trafficChanged: Boolean
        get() = downstreamChanged || upstreamChanged
}

internal fun classifyTrafficSignatureDelta(
    previousDownstream: String,
    previousUpstream: String,
    currentDownstream: String,
    currentUpstream: String,
): TrafficSignatureDelta {
    val currentKnown = currentDownstream.isNotBlank() && currentUpstream.isNotBlank()
    if (!currentKnown) return TrafficSignatureDelta(false, false, false)

    val baselineKnown = previousDownstream.isNotBlank() && previousUpstream.isNotBlank()
    if (!baselineKnown) return TrafficSignatureDelta(true, false, false)

    return TrafficSignatureDelta(
        initializeBaseline = false,
        downstreamChanged = currentDownstream != previousDownstream,
        upstreamChanged = currentUpstream != previousUpstream,
    )
}

internal fun hasFreshTransportHeartbeat(
    running: Boolean,
    activeWorkers: Int,
    lastInboundTrafficAtMs: Long,
    sinceMs: Long,
    nowMs: Long,
    freshnessMs: Long = 90_000L,
): Boolean {
    if (!running || activeWorkers <= 0) return false
    return lastInboundTrafficAtMs >= sinceMs && nowMs - lastInboundTrafficAtMs < freshnessMs
}

internal fun hasFreshTransportPath(
    running: Boolean,
    activeWorkers: Int,
    lastInboundTrafficAtMs: Long,
    lastKeepaliveResponseAtMs: Long,
    sinceMs: Long,
    nowMs: Long,
    freshnessMs: Long = 90_000L,
    lastServerResponseAtMs: Long = 0L,
): Boolean {
    if (!running || activeWorkers <= 0) return false
    val lastResponseAtMs = maxOf(lastInboundTrafficAtMs, lastKeepaliveResponseAtMs, lastServerResponseAtMs)
    return lastResponseAtMs >= sinceMs && nowMs - lastResponseAtMs < freshnessMs
}

internal fun stableRecoveryGraceMs(hardFailure: Boolean): Long =
    if (hardFailure) 30_000L else 10 * 60_000L

internal fun stableRecoveryRetryMs(hardFailure: Boolean): Long =
    if (hardFailure) 2 * 60_000L else 10 * 60_000L

internal fun shouldDeferRecoveryForPeerDns(
    waitStartedAtMs: Long,
    nowMs: Long,
    graceMs: Long = 5 * 60_000L,
): Boolean = waitStartedAtMs > 0L && nowMs - waitStartedAtMs < graceMs

internal fun isConfirmedUserTrafficFailure(userTrafficStalled: Boolean): Boolean =
    userTrafficStalled

internal fun shouldEscalateUserTrafficStall(tunnelMode: String): Boolean =
    !tunnelModeUsesLocalProxy(tunnelMode)

internal fun shouldDeferConnectionIssueNotification(
    confirmedUserTrafficFailure: Boolean,
    recoverableNetworkErrorAtMs: Long,
    recoveryAttempts: Int,
    nowMs: Long,
    firstGraceMs: Long,
): Boolean = !confirmedUserTrafficFailure &&
    recoverableNetworkErrorAtMs > 0L &&
    recoveryAttempts == 0 &&
    nowMs - recoverableNetworkErrorAtMs < firstGraceMs

internal fun isTransportHealthRecovery(message: String): Boolean =
    message.contains("снова получает ответы", ignoreCase = true)

internal fun shouldReconnectTunnelAfterWake(
    activeWorkers: Int,
    confirmedNetworkFailure: Boolean,
): Boolean = activeWorkers <= 0 || confirmedNetworkFailure

internal enum class WakeRescueAction {
    HEALTHY,
    PARTIALLY_AVAILABLE,
    RECONNECT,
}

internal fun decideWakeRescueAction(
    freshTransportPath: Boolean,
    readyWorkers: Int,
    targetWorkers: Int,
    confirmedNetworkFailure: Boolean,
): WakeRescueAction = when {
    freshTransportPath && targetWorkers > 0 && readyWorkers >= targetWorkers -> WakeRescueAction.HEALTHY
    freshTransportPath && readyWorkers > 0 -> WakeRescueAction.PARTIALLY_AVAILABLE
    confirmedNetworkFailure || readyWorkers <= 0 ->
        WakeRescueAction.RECONNECT
    else -> WakeRescueAction.RECONNECT
}

internal data class WakeWorkerStatus(
    val generation: Long,
    val ready: Int,
    val total: Int,
)

private val wakeWorkerStatusRegex = Regex(
    "\\[WAKE_STATUS]\\s+generation=(\\d+)\\s+ready=(\\d+)\\s+total=(\\d+)",
)

internal fun parseWakeWorkerStatus(line: String): WakeWorkerStatus? {
    val match = wakeWorkerStatusRegex.find(line) ?: return null
    val generation = match.groupValues[1].toLongOrNull() ?: return null
    val ready = match.groupValues[2].toIntOrNull() ?: return null
    val total = match.groupValues[3].toIntOrNull() ?: return null
    if (generation <= 0L || ready < 0 || total < 0 || ready > total) return null
    return WakeWorkerStatus(generation, ready, total)
}

internal fun shouldReportProcessReaderFailure(
    readerJobActive: Boolean,
    observedProcessIsCurrent: Boolean,
): Boolean = readerJobActive && observedProcessIsCurrent

internal fun shouldStopAfterUnexpectedNativeExit(
    readerJobActive: Boolean,
    observedProcessIsCurrent: Boolean,
    expectedExit: Boolean,
    hasConnectionParams: Boolean,
    guestRejectionBeforeConnect: Boolean,
): Boolean = readerJobActive && observedProcessIsCurrent && !expectedExit &&
    hasConnectionParams && guestRejectionBeforeConnect

internal fun localizedProcessReaderFailure(message: String): String = when {
    message.contains("stream closed", ignoreCase = true) -> "поток чтения неожиданно закрыт"
    message.contains("read interrupted by close", ignoreCase = true) ->
        "чтение транспорта неожиданно прервано закрытием"
    else -> message
}

internal fun wakeRecoveryReferenceAt(
    lastDeviceWakeAtMs: Long,
    nowMs: Long,
    maxAgeMs: Long = 60_000L,
): Long = if (
    lastDeviceWakeAtMs > 0L &&
    nowMs >= lastDeviceWakeAtMs &&
    nowMs - lastDeviceWakeAtMs <= maxAgeMs
) {
    lastDeviceWakeAtMs
} else {
    nowMs
}

internal fun shouldObserveTunnelHealth(
    deviceInteractive: Boolean,
    wakeRecoveryGraceActive: Boolean,
    holdConnection: Boolean = false,
): Boolean = (deviceInteractive || holdConnection) && !wakeRecoveryGraceActive

internal fun deviceSleepTransportCommand(holdConnection: Boolean, startupRecovery: Boolean = false): String =
    when {
        holdConnection -> "DEVICE_SLEEP_HOLD"
        startupRecovery -> "DEVICE_SLEEP_STARTUP"
        else -> "DEVICE_SLEEP"
    }

internal fun screenOffStartupRecoveryActive(untilMs: Long, nowMs: Long): Boolean =
    untilMs > 0L && nowMs < untilMs

internal fun transportRestartCooldownMs(
    minIntervalMs: Long,
    completedAttempts: Int,
    force: Boolean,
): Long = when {
    completedAttempts > 0 ->
        (minIntervalMs.coerceAtLeast(0L) + completedAttempts.coerceAtMost(4) * 30_000L)
            .coerceIn(60_000L, 5 * 60_000L)
    force -> 15_000L
    else -> minIntervalMs.coerceIn(0L, 5 * 60_000L)
}

internal class TransportRestartBudget<T> {
    private var attempts = 0
    private var lastRestartAtMs = 0L
    private var replacedProcess: T? = null

    @Synchronized fun reset() {
        attempts = 0
        lastRestartAtMs = 0L
        replacedProcess = null
    }

    @Synchronized fun noteReady(process: T) {
        // Buffered READY from the process being replaced is not recovery.
        if (process !== replacedProcess) attempts = 0
    }

    @Synchronized fun canRestart(nowMs: Long, minIntervalMs: Long, force: Boolean): Boolean =
        lastRestartAtMs == 0L ||
            nowMs - lastRestartAtMs >= transportRestartCooldownMs(minIntervalMs, attempts, force)

    @Synchronized fun noteRestart(nowMs: Long, process: T?) {
        attempts = (attempts + 1).coerceAtMost(4)
        lastRestartAtMs = nowMs
        replacedProcess = process
    }
}

internal fun shouldReloadWireGuardRouting(
    tunnelRunning: Boolean,
    activeTunnelProfile: Int?,
    changedProfile: Int,
): Boolean =
    tunnelRunning &&
        changedProfile in 0..2 &&
        activeTunnelProfile == changedProfile

enum class TunnelStopReason(val displayText: String) {
    User("отключено пользователем"),
    Shortcut("отключено ярлыком"),
    ProxyCapturedByVpn("внешний VPN перехватил транспорт прокси"),
    VpnSlotTransferred("VPN-слот передан другому приложению"),
    VpnStoppedExternally("Android отключил VPN или передал слот другому приложению"),
    VpnSlotUnavailable("Android не предоставил VPN-слот"),
    VpnInterfaceLost("системный VPN-интерфейс потерян"),
    NetworkRecoveryFailed("связь не восстановилась после ошибки сети"),
    WakeRecoveryFailed("VPN не восстановился после пробуждения"),
    CriticalError("критическая ошибка подключения"),
    CaptchaCancelled("проверка отменена пользователем"),
    TrustedWifi("подключена доверенная сеть Wi-Fi"),
    RestoreFailed("не удалось восстановить соединение"),
    ServiceDestroyed("служба соединения остановлена системой"),
    AccessExpired("срок доступа закончился");

    val isUserInitiated: Boolean get() = this == User || this == Shortcut
}

enum class TunnelTransition {
    IDLE,
    STARTING,
    STOPPING,
}

private val stoppedStatsTrafficPairRegex = Regex(
    "↓\\s*[0-9]+(?:[.,][0-9]+)?\\s*МБ\\s*/\\s*↑\\s*[0-9]+(?:[.,][0-9]+)?\\s*МБ"
)

internal fun buildStoppedSessionStats(
    previousStats: String,
    reason: TunnelStopReason,
    tunnelMode: String = TUNNEL_MODE_VPN,
): String {
    val traffic = stoppedStatsTrafficPairRegex.find(previousStats)?.value
    return buildString {
        append(
            if (reason == TunnelStopReason.TrustedWifi) {
                "VPN в ожидании · Причина: "
            } else if (tunnelModeUsesLocalProxy(tunnelMode)) {
                "${tunnelModeStatusLabel(tunnelMode)} отключён · Причина: "
            } else {
                "VPN отключён · Причина: "
            }
        )
        append(reason.displayText)
        append(" · Активных: 0")
        if (!traffic.isNullOrBlank()) {
            append(" · ")
            append(traffic)
        }
    }
}

internal fun classifyRecoverableWorkerRetry(
    line: String,
    activeWorkerCount: Int = 0
): Pair<String, String>? {
    if (!line.contains("[ВОРКЕР #", true) || !line.contains("Ошибка (попытка", true)) return null
    if (line.contains("фаталь", true) || line.contains("невосстановим", true) || line.contains("FATAL_AUTH", true)) {
        return null
    }
    val activeSuffix = activeWorkerCount
        .takeIf { it > 0 }
        ?.let { "; активных=$it" }
        .orEmpty()
    return when {
        line.contains("TURN Allocate", true) && line.contains("all retransmissions failed", true) ->
            "worker_turn_allocate_retry" to
                "[TURN] Отдельные каналы не получили ответ на Allocate; выполняются повторы$activeSuffix"
        line.contains("TURN Allocate", true) ->
            "worker_turn_allocate_retry" to
                "[TURN] Отдельные каналы не прошли Allocate; выполняются повторы$activeSuffix"
        line.contains("DTLS", true) ->
            "worker_dtls_retry" to
                "[DTLS] Отдельные каналы не прошли рукопожатие; выполняются повторы$activeSuffix"
        line.contains("timeout", true) || line.contains("deadline", true) ->
            "worker_timeout_retry" to
                "[ПОТОК] Отдельные каналы не ответили вовремя; выполняются повторы$activeSuffix"
        else ->
            "worker_retry" to
                "[ПОТОК] Отдельные каналы пока не подключились; выполняются повторы$activeSuffix"
    }
}

internal fun isExpiredAccessAuthFailure(line: String): Boolean =
    line.contains("DENIED:expired", ignoreCase = true) ||
        line.contains("срок действия пароля истёк", ignoreCase = true)

internal const val WRAP_HANDSHAKE_RETRY_MESSAGE =
    "[WRAP] Отдельные каналы не ответили, выполняется повтор"

internal fun wrapHandshakeTerminalMessage(rtNetwork: Boolean): String =
    if (rtNetwork) {
        "\uD83C\uDF10 Сервер не ответил на WRAP через выбранный способ подключения. Возможны ограничения сети, недоступность сервера, неверный пароль или несовместимость WRAP. Каналы остановлены."
    } else {
        "\uD83D\uDD0C Сервер не ответил на WRAP. Возможны проблемы с сервером или маршрутом, блокировка UDP/TURN, неверный пароль либо несовместимость WRAP. Воркеры остановлены."
    }

internal const val RT_MASQUE_CONFIG_FILE_NAME = "rt-masque-v1.json"

internal fun shouldUseRtMasque(rtMasque: Boolean): Boolean = rtMasque

internal fun shouldUseRtMasqueServerBootstrap(
    rtMasque: Boolean,
    serverBootstrap: Boolean,
): Boolean = rtMasque && serverBootstrap

internal data class MasqueLogPresentation(
    val key: String,
    val message: String,
    val warning: Boolean = false,
    val startsDtls: Boolean = false,
)

internal fun classifyMasqueLog(line: String): MasqueLogPresentation? {
    val hasTag = line.contains("[MASQUE]", ignoreCase = true)
    val mentionsSelectedPath = line.contains("внутри MASQUE", ignoreCase = true)
    val mentionsUdpFallback = line.contains("после MASQUE", ignoreCase = true)
    if (!hasTag && !mentionsSelectedPath && !mentionsUdpFallback) return null
    val text = if (hasTag) line.substringAfter("[MASQUE]", line).trim() else line.trim()
    val h2 = text.contains("HTTP/2", ignoreCase = true)
    val h3 = text.contains("HTTP/3", ignoreCase = true)
    val registrationProblem =
        text.contains("конфигурация WARP повреждена", ignoreCase = true) ||
            text.contains("публичный ключ WARP endpoint не совпал", ignoreCase = true) ||
            text.contains("access denied", ignoreCase = true)
    val httpStatus = Regex("HTTP\\s+(\\d{3})", RegexOption.IGNORE_CASE)
        .find(text)
        ?.groupValues
        ?.getOrNull(1)
        ?.toIntOrNull()
    val apiCode = Regex("code=(\\d+)", RegexOption.IGNORE_CASE)
        .find(text)
        ?.groupValues
        ?.getOrNull(1)
    val enrollmentStage = when {
        text.contains("этап 1/4", ignoreCase = true) ||
            text.contains("регистрация WARP:", ignoreCase = true) ->
            "создания устройства WARP (этап 1/4)"
        text.contains("этап 2/4", ignoreCase = true) ||
            text.contains("enrollment WARP", ignoreCase = true) ->
            "включения MASQUE в Cloudflare (этап 2/4)"
        text.contains("этап 3/4", ignoreCase = true) ||
            text.contains("неполную конфигурацию", ignoreCase = true) ->
            "проверки конфигурации MASQUE (этап 3/4)"
        text.contains("этап 4/4", ignoreCase = true) ||
            text.contains("сохранение регистрации", ignoreCase = true) ->
            "сохранения регистрации на устройстве (этап 4/4)"
        else -> "подготовки WARP"
    }
    val pathFailureReason = when {
        text.contains("timeout", ignoreCase = true) ||
            text.contains("deadline exceeded", ignoreCase = true) ||
            text.contains("тайм-аут", ignoreCase = true) -> "таймаут"
        text.contains("refused", ignoreCase = true) -> "соединение отклонено"
        text.contains("unreachable", ignoreCase = true) ||
            text.contains("no route", ignoreCase = true) -> "маршрут недоступен"
        text.contains("lookup", ignoreCase = true) ||
            text.contains("DNS", ignoreCase = true) -> "ошибка DNS внутри WARP"
        text.contains("handshake", ignoreCase = true) -> "ошибка рукопожатия"
        else -> "CONNECT-IP или TURN не ответил"
    }
    val enrollmentFailureReason = when {
        httpStatus == 429 -> "Cloudflare ограничил частоту регистраций (HTTP 429)"
        httpStatus == 403 -> "Cloudflare отклонил запрос (HTTP 403)"
        httpStatus != null && httpStatus >= 500 -> "временная ошибка Cloudflare (HTTP $httpStatus)"
        text.contains("тайм-аут TLS-рукопожатия", ignoreCase = true) ->
            "TLS-рукопожатие с API Cloudflare не завершилось после успешного TCP/443"
        text.contains("не прислал заголовки ответа", ignoreCase = true) ||
            text.contains("не прислал ответ", ignoreCase = true) ->
            "Cloudflare не ответил на уже отправленный HTTPS-запрос"
        text.contains("тайм-аут подключения TCP/443", ignoreCase = true) ->
            "не установилось TCP/443-соединение с API Cloudflare"
        text.contains("тайм-аут системного DNS", ignoreCase = true) ->
            "системный DNS Android не ответил для API Cloudflare"
        text.contains("пустой ответ", ignoreCase = true) -> "Cloudflare вернул пустой ответ"
        text.contains("не в формате JSON", ignoreCase = true) -> "Cloudflare вернул ответ не в формате JSON"
        text.contains("структура JSON-ответа", ignoreCase = true) -> "формат ответа Cloudflare изменился"
        text.contains("чтение ответа", ignoreCase = true) -> "ответ Cloudflare оборвался при чтении"
        httpStatus != null -> "Cloudflare вернул HTTP $httpStatus"
        text.contains("lookup", ignoreCase = true) ||
            text.contains("DNS", ignoreCase = true) -> "не разрешился адрес API Cloudflare"
        text.contains("timeout", ignoreCase = true) ||
            text.contains("deadline exceeded", ignoreCase = true) ||
            text.contains("тайм-аут", ignoreCase = true) -> "таймаут обращения к API Cloudflare"
        text.contains("certificate", ignoreCase = true) ||
            text.contains("x509", ignoreCase = true) -> "ошибка проверки TLS-сертификата API Cloudflare"
        text.contains("connection refused", ignoreCase = true) -> "соединение с API Cloudflare отклонено"
        text.contains("не вернула", ignoreCase = true) ||
            text.contains("не вернул", ignoreCase = true) -> "Cloudflare вернул неполную конфигурацию"
        else -> "запрос к API Cloudflare завершился ошибкой"
    }
    val rawEnrollmentFailure = text
        .substringAfter("фоновая подготовка WARP пока не выполнена:", "")
        .trim()
        .replaceFirst(Regex("^этап\\s+\\d/4,[^:]{0,160}:\\s*", RegexOption.IGNORE_CASE), "")
        .replace(Regex("(?i)Bearer\\s+\\S+"), "Bearer [скрыт]")
        .replace(Regex("https?://\\S+", RegexOption.IGNORE_CASE), "[URL скрыт]")
        .replace(Regex("[\\r\\n\\t]+"), " ")
        .trim()
        .take(260)
    val enrollmentTechnicalDetail = buildList {
        if (apiCode != null) add("код API $apiCode")
        when {
            text.contains("ошибка DNS для", ignoreCase = true) ->
                add(text.substringAfter("ошибка DNS для", "").trim().take(180).let { "DNS: $it" })
            text.contains("сетевая ошибка:", ignoreCase = true) ->
                add(text.substringAfter("сетевая ошибка:", "").trim().take(180))
            text.contains("не вернул ID или токен", ignoreCase = true) ->
                add("в ответе отсутствует ID или токен")
            text.contains("не вернул адрес MASQUE", ignoreCase = true) ->
                add("в ответе отсутствует адрес MASQUE")
            text.contains("неполная конфигурация", ignoreCase = true) ->
                add("в ответе отсутствует обязательное поле")
        }
        if (rawEnrollmentFailure.isNotBlank()) add(rawEnrollmentFailure)
    }.filter { it.isNotBlank() }.distinct().joinToString(", ")
        .let { if (it.isBlank()) "" else "; подробность: $it" }

    return when {
        registrationProblem -> MasqueLogPresentation(
            key = "masque_registration_invalid",
            message = "[MASQUE] Регистрация WARP повреждена или отклонена. Остановите VPN и используйте «Сбросить регистрацию WARP» в справке MASQUE.",
            warning = true,
        )
        text.contains("фоновая подготовка WARP пока не выполнена", ignoreCase = true) ->
            MasqueLogPresentation(
                key = "masque_enrollment_pending",
                message = "[MASQUE] Ошибка на этапе $enrollmentStage: $enrollmentFailureReason$enrollmentTechnicalDetail. " +
                    "Регистрация не сохранена; прямые пути продолжают работу. Для новой попытки остановите и снова запустите VPN.",
                warning = true,
            )
        text.contains("повторяем через TLS 1.2/HTTP 1.1", ignoreCase = true) &&
            text.contains("разделённым ClientHello", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_tls_fallback",
                "[MASQUE] API Cloudflare: обычный TLS не ответил; пробуем TLS 1.2/HTTP 1.1 с разделённым ClientHello...",
                warning = true,
            )
        text.contains("данные устройства ещё не отправлялись", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_retry",
                "[MASQUE] API Cloudflare не завершил соединение до отправки данных. Выполняем одну безопасную повторную попытку через системную сеть Android...",
                warning = true,
            )
        text.contains("прямые HTTPS-пути недоступны", ignoreCase = true) &&
            text.contains("выход через сервер профиля", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_server_retry",
                "[MASQUE] Прямой API Cloudflare не ответил; пробуем регистрацию через сервер профиля...",
                warning = true,
            )
        text.contains("выход через сервер профиля доступен", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_server_connected",
                "[MASQUE] Защищённый выход через сервер профиля установлен ✓",
            )
        text.contains("выход через сервер профиля сработал", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_server_ok",
                "[MASQUE] API Cloudflare доступен через сервер профиля ✓",
            )
        text.contains("локальный выход для регистрации WARP отклонён", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_server_invalid",
                "[MASQUE] Локальный выход регистрации отклонён как небезопасный; продолжаем прямые попытки",
                warning = true,
            )
        text.contains("системный DNS Android разрешил адрес", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_dns",
                "[MASQUE] API Cloudflare: системный DNS Android разрешил адрес ✓",
            )
        text.contains("TCP/443 через системную сеть Android установлен", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_tcp",
                "[MASQUE] API Cloudflare: TCP/443 через системную сеть Android установлен ✓",
            )
        text.contains("TLS-рукопожатие завершено", ignoreCase = true) &&
            text.contains("HTTP/1.1", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_tls_fallback_ok",
                "[MASQUE] API Cloudflare: резерв TLS 1.2/HTTP 1.1 установлен ✓",
            )
        text.contains("TLS-рукопожатие завершено", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_tls",
                "[MASQUE] API Cloudflare: защищённое TLS-соединение установлено ✓",
            )
        text.contains("HTTP-запрос отправлен", ignoreCase = true) &&
            text.contains("ожидаем ответ", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_request",
                "[MASQUE] API Cloudflare: HTTPS-запрос отправлен, ожидаем ответ...",
            )
        text.contains("получен первый байт HTTP-ответа", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_api_response",
                "[MASQUE] API Cloudflare: получен HTTP-ответ ✓",
            )
        text.contains("регистрация начата:", ignoreCase = true) ||
            text.contains("первый запуск: регистрируем", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_enrollment_start",
                "[MASQUE] Этап 1/4: создаём отдельное устройство WARP в Cloudflare...",
            )
        text.contains("этап 1/4 завершён", ignoreCase = true) ||
            text.contains("базовая регистрация WARP создана", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_account_created",
                "[MASQUE] Этап 1/4 завершён: устройство WARP создано. Этап 2/4: включаем для него MASQUE...",
            )
        text.contains("этап 2/4 завершён", ignoreCase = true) ||
            text.contains("Cloudflare принял ключ MASQUE", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_key_accepted",
                "[MASQUE] Этап 2/4 завершён: Cloudflare принял ключ MASQUE. Этап 3/4: проверяем адреса и ключ сервера...",
            )
        text.contains("этап 3/4 завершён", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_config_valid",
                "[MASQUE] Этап 3/4 завершён: конфигурация MASQUE корректна ✓",
            )
        text.contains("этап 4/4 — сохраняем", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_enrollment_saving",
                "[MASQUE] Этап 4/4: сохраняем регистрацию только в приватном хранилище приложения...",
            )
        text.contains("этап 4/4 завершён", ignoreCase = true) ||
            text.contains("enrollment WARP сохранён", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_enrollment_saved",
                "[MASQUE] Этап 4/4 завершён: регистрация WARP сохранена в приватном хранилище ✓",
            )
        text.contains("конфигурация WARP подготовлена", ignoreCase = true) ->
            MasqueLogPresentation("masque_config_ready", "[MASQUE] Сохранённая регистрация WARP готова ✓")
        text.contains("Включён резерв", ignoreCase = true) ->
            MasqueLogPresentation("masque_enabled", if (text.contains("только HTTP/2"))
                "[MASQUE] Резерв включён: HTTP/2 (TCP/443); HTTP/3 отключён режимом TCP/TLS"
                else "[MASQUE] Резерв включён: доступны HTTP/2 и HTTP/3")
        text.contains("Прямые TCP/TLS-пути", ignoreCase = true) ->
            MasqueLogPresentation("masque_fallback_start", "[MASQUE] Прямые TLS/TCP-подключения не удались — пробуем резерв через Cloudflare")
        text.contains("Последний резерв после MASQUE", ignoreCase = true) ->
            MasqueLogPresentation(
                "masque_udp_fallback",
                "[MASQUE] MASQUE не дал рабочего подключения — пробуем разрешённый резерв UDP",
                warning = true,
            )
        text.contains("Relay:", ignoreCase = true) && h2 ->
            MasqueLogPresentation("masque_selected", "[MASQUE] Выбран HTTP/2 через TCP/443 ✓", startsDtls = true)
        text.contains("Relay:", ignoreCase = true) && h3 ->
            MasqueLogPresentation("masque_selected", "[MASQUE] Выбран HTTP/3 через QUIC/443 ✓", startsDtls = true)
        text.contains("CONNECT-IP HTTP/2 установлен", ignoreCase = true) ->
            MasqueLogPresentation("masque_h2_connected", "[MASQUE] CONNECT-IP HTTP/2 через TCP/443 установлен ✓")
        text.contains("CONNECT-IP HTTP/3 установлен", ignoreCase = true) ->
            MasqueLogPresentation("masque_h3_connected", "[MASQUE] CONNECT-IP HTTP/3 через QUIC/443 установлен ✓")
        text.contains("устанавливаем CONNECT-IP", ignoreCase = true) && h2 ->
            MasqueLogPresentation("masque_h2_connecting", "[MASQUE] Подключаем CONNECT-IP HTTP/2 через TCP/443...")
        text.contains("устанавливаем CONNECT-IP", ignoreCase = true) && h3 ->
            MasqueLogPresentation("masque_h3_connecting", "[MASQUE] Подключаем CONNECT-IP HTTP/3 через QUIC/443...")
        text.contains("Пробуем TURN", ignoreCase = true) && h2 ->
            MasqueLogPresentation("masque_h2_turn", "[MASQUE] Проверяем TURN внутри HTTP/2...")
        text.contains("Пробуем TURN", ignoreCase = true) && h3 ->
            MasqueLogPresentation("masque_h3_turn", "[MASQUE] Проверяем TURN внутри HTTP/3...")
        (text.contains("не сработал", ignoreCase = true) || text.contains("потерян", ignoreCase = true)) && h2 ->
            MasqueLogPresentation(
                "masque_h2_failed",
                "[MASQUE] Путь HTTP/2/TCP/443 не сработал ($pathFailureReason); остаются другие разрешённые варианты подключения",
                warning = true,
            )
        (text.contains("не сработал", ignoreCase = true) || text.contains("потерян", ignoreCase = true)) && h3 ->
            MasqueLogPresentation(
                "masque_h3_failed",
                "[MASQUE] Путь HTTP/3/QUIC/443 не сработал ($pathFailureReason); остаются другие разрешённые варианты подключения",
                warning = true,
            )
        else -> MasqueLogPresentation("masque_status", "[MASQUE] $text")
    }
}

const val AMNEZIA_STYLE_RECOVERY = true
private const val RECOVERABLE_NETWORK_GRACE_MS = 90_000L
private const val HARD_NETWORK_GRACE_MS = 30_000L
private const val HARD_NETWORK_STOP_DELAY_MS = 60_000L
private const val STABLE_RECOVERY_GRACE_MS = 10 * 60_000L
private const val STABLE_RECOVERY_RETRY_MS = 10 * 60_000L
private const val STABLE_ZERO_WORKERS_GRACE_MS = 15 * 60_000L
private const val STAGNANT_ACTIVE_TRAFFIC_MS = 20 * 60_000L
private const val WAKE_RECOVERY_GRACE_MS = 60_000L
private const val PEER_DNS_RECOVERY_GRACE_MS = 5 * 60_000L

object TunnelManager {
    private const val VK_CALLS_RUNTIME_PREFERENCES = "tunnel_runtime"
    private const val VK_CALLS_PREFLIGHT_COOLDOWN_UNTIL = "vkcalls_preflight_cooldown_until"
    private const val VK_CALLS_PREFLIGHT_MAX_COOLDOWN_MS = 2 * 60_000L
    // 100% защита от утечек: единый управляемый глобальный Scope
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    @Volatile
    private var process: Process? = null
    private val processInputLock = Any()
    private val processLifecycleLock = Any()
    @Volatile private var connectionRecoveryNetwork: Pair<Long, String?> = 0L to null
    @Volatile private var recoveryNetworkKey: String? = null
    private val connectionRecoveryBudget = TransportRestartBudget<Process>()
    @Volatile private var connectionRecoveryPaused = false
    @Volatile private var connectionRecoveryOffline = false
    @Volatile private var underlyingNetworkAvailabilityGeneration = 0L
    private var connectionRecoveryJob: Job? = null
    private var readerJob: Job? = null
    private var watchdogJob: Job? = null
    private var wireGuardReloadJob: Job? = null
    private var wgHelper: WireGuardHelper? = null
    private data class PackageRefreshTarget(val profile: Int, val helper: WireGuardHelper)
    private val packageRefreshQueue by lazy {
        VpnPackageRefreshQueue<PackageRefreshTarget>(scope) { target, packages ->
            fun isCurrent() = wgHelper === target.helper &&
                activeMode.value == TUNNEL_MODE_VPN && !vpnSlotYieldRequested.value &&
                shouldReloadWireGuardRouting(running.value, activeTunnelProfile.value, target.profile)
            if (isCurrent()) {
                target.helper.reloadTunnelAfterPackageChanges(target.profile, packages, ::isCurrent)
            }
        }
    }
    private var warpApiSshRelay: WarpApiSshRelay? = null
    
    private val startStopMutex = kotlinx.coroutines.sync.Mutex()

    // Error counters for circuit breaker
    private var floodCount = 0
    private var mismatchCount = 0
    private var refusedCount = 0
    private var currentHashErrorCount = 0
    private var wrapAuthTimeoutCount = 0
    var processStartedAtMs = 0L
    private var lastActiveAtMs = 0L
    private var lastStatsAtMs = 0L
    private var lastStatsDownTrafficSignature = ""
    private var lastStatsUpTrafficSignature = ""
    private var lastDownstreamTrafficChangedAtMs = 0L
    private var lastUpstreamTrafficChangedAtMs = 0L
    private var lastKeepaliveResponseAtMs = 0L
    private var lastServerResponseAtMs = 0L
    private var lastConfigResponseAtMs = 0L
    private var lastStagnantTrafficIssueAtMs = 0L
    private var activeHashIndex = 0 // 0: primary, 1: secondary
    // Нативный процесс создаётся заново при выключении/включении туннеля. Эта
    // пауза остаётся в Android-процессе, чтобы быстрые нажатия не обходили
    // защиту VKCalls от flood control.
    @Volatile
    private var vkCallsPreflightCooldownUntilMs = 0L
    @Volatile private var currentParams: TunnelParams? = null
    private var lastContext: Context? = null
    private var forceRegenerateUA = false // принудительная перегенерация UA при ошибках
    private var currentCaptchaMode = "wv" // режим обхода капчи: "wv" или "rjs"
    private var currentCaptchaSolveMethod = "auto" // "manual" или "auto"
    private var recoverableNetworkErrorAtMs = 0L
    private var hardNetworkErrorAtMs = 0L
    private var hardNetworkErrorCount = 0
    private var confirmedUserTrafficFailureAtMs = 0L
    private var lastRecoveryAtMs = 0L
    private var recoveryAttempts = 0
    private var softRestartCount = 0
    @Volatile private var supportAttemptId = 0L
    @Volatile private var supportExpectedNativeExit: Process? = null
    private var lastSoftRestartAtMs = 0L
    private var lastUnderlyingNetworkChangeAtMs = 0L
    private var networkTransitionGraceUntilMs = 0L
    private var wakeRecoveryGraceUntilMs = 0L
    @Volatile
    private var lastDeviceWakeStartedAtMs = 0L
    private var lastNetworkSettleRestartAtMs = 0L
    private var lastStableNetworkIssueLogAtMs = 0L
    private var peerDnsWaitStartedAtMs = 0L
    private val sessionTraffic = TunnelSessionTrafficAccumulator()
    private var sessionTrafficStore: TunnelSessionTrafficStore? = null
    private val captchaSolveRequestId = AtomicLong(0)
    private val activeCaptchaSolveRequests = ConcurrentHashMap.newKeySet<Long>()
    private val updateMetadataRequests = ConcurrentHashMap<String, CompletableDeferred<String?>>()
    private val opaqueHttpsRequests =
        ConcurrentHashMap<String, CompletableDeferred<OpaqueHttpsRelayResult>>()
    private val updateApkDownloadRequests = ConcurrentHashMap<String, UpdateApkDownloadWaiter>()
    private val deploySafeRequests = ConcurrentHashMap<String, DeploySafeRelayWaiter>()

    @Volatile
    var isLoggingEnabled = true

    val connectionPath = MutableStateFlow("")
    val running = MutableStateFlow(false)
    val transition = MutableStateFlow(TunnelTransition.IDLE)
    val activeTunnelProfile = MutableStateFlow<Int?>(null)
    val logs = MutableStateFlow<List<LogEntry>>(emptyList())
    val unreadErrorCount = MutableStateFlow(0)
    val config = MutableStateFlow<String?>(null)
    val stats = MutableStateFlow("Ожидание данных...")
    val activeWorkers = MutableStateFlow(0)
    val wakeRecoveryInProgress = MutableStateFlow(false)
    val wakeRecoveryReadyWorkers = MutableStateFlow(0)
    val wakeRecoveryTargetWorkers = MutableStateFlow(0)
    val wakeRecoveryHeldConnection = MutableStateFlow(false)
    internal val channelRecoveryCause = MutableStateFlow(ChannelRecoveryCause.UNKNOWN)
    private val channelRecoveryPresentation = ChannelRecoveryPresentation()
    val vpnInterfaceUp = MutableStateFlow(false)
    val activeMode = MutableStateFlow(TUNNEL_MODE_VPN)
    val proxyReadyAddress = MutableStateFlow<String?>(null)
    val proxyReadyAddresses = MutableStateFlow<List<String>>(emptyList())
    val connectionIssue = MutableStateFlow<ConnectionIssue?>(null)
    val trafficStatus = MutableStateFlow<ClientTrafficStatus?>(null)
    val vpnSlotYieldRequested = MutableStateFlow(false)
    @Volatile
    internal var vpnSlotYieldStopReason = TunnelStopReason.VpnStoppedExternally
        private set
    val lastStopReason = MutableStateFlow<TunnelStopReason?>(null)
    val connectionHoldDiagnostics = MutableStateFlow(ConnectionHoldDiagnostics())
    
    val cooldownActive = MutableStateFlow(false)
    private var cooldownJob: Job? = null
    private val statsDownTrafficRegex = Regex("↓\\s*([0-9]+(?:[.,][0-9]+)?)\\s*МБ")
    private val statsUpTrafficRegex = Regex("↑\\s*([0-9]+(?:[.,][0-9]+)?)\\s*МБ")
    private var wakeRecoveryGeneration = 0L
    private var completedWakeRecoveryGeneration = 0L
    @Volatile
    private var deviceSleeping = false
    @Volatile
    private var holdConnectionDuringSleep = false
    @Volatile private var screenOffStartupRecoveryUntilMs = 0L
    private var lastSleepTransportCommand: String? = null

    fun clearUnreadErrors() {
        unreadErrorCount.value = 0
    }

    fun proxyBindingsNeedRefresh(): Boolean {
        val params = currentParams ?: return false
        val mode = normalizeTunnelMode(params.mode)
        if (!running.value || !tunnelModeUsesLocalProxy(mode)) return false
        val access = normalizeProxyAccess(params.proxyAccess)
        if (!proxyAccessIncludesLan(access)) return false
        val actual = proxyReadyAddresses.value
        // До PROXY_READY текущий запуск сам выбирает адреса. Не создаём
        // второй нативный процесс поверх ещё запускающегося первого.
        if (actual.isEmpty()) return false
        val expected = expectedProxyReadyAddresses(
            access = access,
            port = normalizeProxyPort(params.socksPort, mode),
            lanHost = findProxyLanBinding()?.host,
        )
        return actual.toSet() != expected.toSet()
    }

    private fun restoreVkCallsPreflightCooldown(context: Context, now: Long = System.currentTimeMillis()): Long {
        val storedUntil = context
            .getSharedPreferences(VK_CALLS_RUNTIME_PREFERENCES, Context.MODE_PRIVATE)
            .getLong(VK_CALLS_PREFLIGHT_COOLDOWN_UNTIL, 0L)
        val validUntil = boundedVkCallsPreflightCooldownUntil(
            untilMs = storedUntil,
            nowMs = now,
            maxDurationMs = VK_CALLS_PREFLIGHT_MAX_COOLDOWN_MS,
        )
        if (validUntil == 0L && storedUntil != 0L) {
            context.getSharedPreferences(VK_CALLS_RUNTIME_PREFERENCES, Context.MODE_PRIVATE)
                .edit()
                .remove(VK_CALLS_PREFLIGHT_COOLDOWN_UNTIL)
                .apply()
        }
        return validUntil
    }

    private fun extendVkCallsPreflightCooldown(context: Context, durationMs: Long, now: Long) {
        if (durationMs <= 0L) return
        val currentUntil = maxOf(
            vkCallsPreflightCooldownUntilMs,
            restoreVkCallsPreflightCooldown(context, now),
        )
        val proposedUntil = now + durationMs.coerceAtMost(VK_CALLS_PREFLIGHT_MAX_COOLDOWN_MS)
        val nextUntil = maxOf(currentUntil, proposedUntil)
        vkCallsPreflightCooldownUntilMs = nextUntil
        context.getSharedPreferences(VK_CALLS_RUNTIME_PREFERENCES, Context.MODE_PRIVATE)
            .edit()
            .putLong(VK_CALLS_PREFLIGHT_COOLDOWN_UNTIL, nextUntil)
            .apply()
    }

    private fun persistSessionTraffic() {
        sessionTrafficStore?.save(sessionTraffic.snapshot())
    }

    private fun noteSessionTransportRestart() {
        sessionTraffic.noteTransportRestart()
        persistSessionTraffic()
    }

    fun noteStartRequested() {
        transition.value = TunnelTransition.STARTING
        lastStopReason.value = null
    }

    fun allowVpnSlotAcquisition() {
        vpnSlotYieldStopReason = TunnelStopReason.VpnStoppedExternally
        vpnSlotYieldRequested.value = false
    }

    fun noteStopRequested() {
        transition.value = TunnelTransition.STOPPING
    }

    fun clearTransition() {
        transition.value = TunnelTransition.IDLE
    }

    fun clearConnectionIssue(kind: ConnectionIssueKind? = null) {
        if (kind == null || connectionIssue.value?.kind == kind) {
            connectionIssue.value = null
        }
    }

    private fun noteSupportProblem(reason: SupportAttemptReason, attemptId: Long = supportAttemptId, context: Context? = lastContext) {
        context ?: return
        runCatching {
            SupportConnectionHistory.problem(context, attemptId, reason, activeWorkers.value,
                wakeRecoveryInProgress.value || recoveryAttempts > 0, connectionRecoveryOffline, connectionRecoveryPaused)
        }
    }

    private fun setConnectionIssue(
        title: String,
        action: String,
        isError: Boolean = true,
        kind: ConnectionIssueKind = ConnectionIssueKind.GENERAL,
    ) {
        connectionIssue.value = ConnectionIssue(
            title = title,
            action = action,
            isError = isError,
            kind = kind,
        )
    }

    fun reportConnectionIssue(
        title: String,
        action: String,
        isError: Boolean = true,
        kind: ConnectionIssueKind = ConnectionIssueKind.GENERAL,
    ) {
        setConnectionIssue(title, action, isError, kind)
    }

    fun noteProxyCapturedByVpn() {
        setConnectionIssue(
            title = "Внешний VPN перехватил TARVIS",
            action = "Чтобы не возникала петля и лишний трафик, прокси остановлен. " +
                "В настройках внешнего VPN исключите TARVIS (com.wdtt.plus) " +
                "из VPN-маршрутизации, затем запустите TARVIS и внешний VPN снова.",
        )
        updateWarningLog(
            "proxy_captured_by_vpn",
            "[ПРОКСИ] Внешний VPN направил транспорт TARVIS обратно в локальный прокси. " +
                "Соединение остановлено до образования петли; исключите com.wdtt.plus " +
                "из маршрутизации внешнего VPN.",
            2,
        )
    }

    fun isCaptchaInProgress(): Boolean =
        activeCaptchaSolveRequests.isNotEmpty() || ManlCaptchaWebViewManager.isCaptchaPending

    private fun beginCaptchaSolve(): Long {
        val requestId = captchaSolveRequestId.incrementAndGet()
        activeCaptchaSolveRequests.add(requestId)
        return requestId
    }

    private fun endCaptchaSolve(requestId: Long) {
        activeCaptchaSolveRequests.remove(requestId)
    }

    private fun isHardNetworkFailure(line: String): Boolean {
        val lower = line.lowercase(Locale.ROOT)
        return "network is unreachable" in lower ||
            "network unreachable" in lower ||
            "no route to host" in lower ||
            "enetunreach" in lower
    }

    private fun isLocalDnsRefused(line: String): Boolean {
        val lower = line.lowercase(Locale.ROOT)
        val localDns = "[::1]:53" in lower ||
            "127.0.0.1:53" in lower ||
            "localhost:53" in lower
        return "lookup " in lower &&
            localDns &&
            ("connection refused" in lower || "read: connection refused" in lower)
    }

    private fun trailingSeconds(line: String): Int? =
        Regex("(\\d+)\\s*сек").find(line)?.groupValues?.getOrNull(1)?.toIntOrNull()

    private fun resetNetworkRecoveryState() {
        recoverableNetworkErrorAtMs = 0L
        hardNetworkErrorAtMs = 0L
        hardNetworkErrorCount = 0
        confirmedUserTrafficFailureAtMs = 0L
        lastRecoveryAtMs = 0L
        recoveryAttempts = 0
        softRestartCount = 0
        lastSoftRestartAtMs = 0L
        lastStableNetworkIssueLogAtMs = 0L
    }

    private fun resetStatsLivenessState() {
        lastActiveAtMs = 0L
        lastStatsAtMs = 0L
        lastStatsDownTrafficSignature = ""
        lastStatsUpTrafficSignature = ""
        lastDownstreamTrafficChangedAtMs = 0L
        lastUpstreamTrafficChangedAtMs = 0L
        lastKeepaliveResponseAtMs = 0L
        lastServerResponseAtMs = 0L
        lastConfigResponseAtMs = 0L
        lastStagnantTrafficIssueAtMs = 0L
    }

    private fun resetWakeRecoveryState() {
        channelRecoveryPresentation.reset()
        channelRecoveryCause.value = ChannelRecoveryCause.UNKNOWN
        wakeRecoveryGeneration = 0L
        completedWakeRecoveryGeneration = 0L
        wakeRecoveryInProgress.value = false
        wakeRecoveryReadyWorkers.value = 0
        wakeRecoveryTargetWorkers.value = 0
        wakeRecoveryHeldConnection.value = false
    }

    private fun trafficSignature(regex: Regex, message: String): String =
        regex.find(message)?.groupValues?.getOrNull(1)?.replace(',', '.').orEmpty()

    private fun isStatsTrafficStagnant(now: Long = System.currentTimeMillis()): Boolean {
        val startupGrace = processStartedAtMs == 0L || now - processStartedAtMs < 90_000L
        return activeWorkers.value > 0 &&
            lastUpstreamTrafficChangedAtMs > lastDownstreamTrafficChangedAtMs &&
            lastDownstreamTrafficChangedAtMs > 0L &&
            now - lastDownstreamTrafficChangedAtMs > STAGNANT_ACTIVE_TRAFFIC_MS &&
            !startupGrace &&
            !isCaptchaInProgress()
    }

    private fun noteRecoverableNetworkIssue(
        title: String,
        action: String,
        hardFailure: Boolean = false,
        confirmedUserTrafficFailure: Boolean = false,
    ) {
        if (confirmedUserTrafficFailure && trafficStatus.value?.blocked == true) return
        val now = System.currentTimeMillis()
        if (!hardFailure && now < networkTransitionGraceUntilMs && recoverableNetworkErrorAtMs == 0L) {
            updateLog(
                "network_transition_wait",
                "[СЕТЬ] Во время смены сети был краткий сбой. Ждём стабилизации, без нового запроса к ВК.",
                50,
                false
            )
            return
        }
        if (AMNEZIA_STYLE_RECOVERY) {
            if (recoverableNetworkErrorAtMs == 0L) {
                recoverableNetworkErrorAtMs = now
            }
            if (hardFailure) {
                if (hardNetworkErrorAtMs == 0L) {
                    hardNetworkErrorAtMs = now
                }
                hardNetworkErrorCount++
            }
            if (confirmedUserTrafficFailure) {
                if (confirmedUserTrafficFailureAtMs == 0L) {
                    noteSupportProblem(SupportAttemptReason.TRAFFIC_FAILURE)
                    confirmedUserTrafficFailureAtMs = now
                }
                networkTransitionGraceUntilMs = 0L
                setConnectionIssue(title, action)
            }
            if (now - lastStableNetworkIssueLogAtMs > 60_000L) {
                lastStableNetworkIssueLogAtMs = now
                val observation = if (confirmedUserTrafficFailure) {
                    "Подтверждаем сбой перед мягким восстановлением транспорта."
                } else {
                    "Наблюдаем без немедленного перезапуска; восстановление будет только после долгой тишины или смены сети."
                }
                updateLog(
                    "network_stable_observe",
                    "[СЕТЬ] $title. $observation",
                    50,
                    false
                )
            }
            return
        }
        if (recoverableNetworkErrorAtMs == 0L) {
            recoverableNetworkErrorAtMs = now
        }
        if (hardFailure) {
            if (hardNetworkErrorAtMs == 0L) {
                hardNetworkErrorAtMs = now
            }
            hardNetworkErrorCount++
            networkTransitionGraceUntilMs = 0L
        }
        setConnectionIssue(title, action)
    }

    fun pollNetworkRecoveryAction(now: Long = System.currentTimeMillis()): NetworkRecoveryAction? {
        if (!running.value) return null
        if (process?.isAlive == true) return null
        if (isWakeRecoveryGraceActive(now)) return null
        if (AMNEZIA_STYLE_RECOVERY) {
            return pollStableNetworkRecoveryAction(now)
        }
        val hardNetworkOutage = hardNetworkErrorAtMs > 0L && hardNetworkErrorCount >= 3
        if (!hardNetworkOutage && now < networkTransitionGraceUntilMs) return null
        if (isCaptchaInProgress()) {
            setConnectionIssue(
                "Ожидается решение капчи",
                "TARVIS не будет перезапускать транспорт, пока открыта ВК Captcha, чтобы не плодить новые проверки ВК."
            )
            return null
        }
        val startupGrace = processStartedAtMs == 0L || now - processStartedAtMs < 90_000L
        val noFreshStats = lastStatsAtMs > 0L && now - lastStatsAtMs > 4 * 60_000L
        val stalePositiveWorkers = activeWorkers.value > 0 &&
            noFreshStats &&
            !startupGrace &&
            !isCaptchaInProgress()
        val stagnantActiveTraffic = isStatsTrafficStagnant(now)
        if (recoverableNetworkErrorAtMs == 0L && stalePositiveWorkers) {
            noteRecoverableNetworkIssue(
                "Соединение не подаёт признаков жизни",
                "Давно нет свежей статистики от рабочих потоков. TARVIS попробует восстановить транспорт автоматически."
            )
        }
        if (recoverableNetworkErrorAtMs == 0L) return null

        val hasFreshActiveWorkers = activeWorkers.value > 0 &&
            lastActiveAtMs > recoverableNetworkErrorAtMs &&
            now - lastActiveAtMs < 45_000L
        if (hasFreshActiveWorkers && !hardNetworkOutage && !stagnantActiveTraffic) return null

        val firstGraceMs = if (hardNetworkOutage) HARD_NETWORK_GRACE_MS else RECOVERABLE_NETWORK_GRACE_MS
        if (recoveryAttempts == 0 && now - recoverableNetworkErrorAtMs < firstGraceMs) {
            return null
        }

        val maxSoftRestarts = if (hardNetworkOutage) 1 else 3
        if (recoveryAttempts >= maxSoftRestarts) {
            val stopDelayMs = if (hardNetworkOutage) HARD_NETWORK_STOP_DELAY_MS else 5 * 60_000L
            if (now - lastRecoveryAtMs < stopDelayMs) return null
            setConnectionIssue(
                "Соединение остановлено после сбоя",
                "TARVIS несколько раз не смог восстановить связь и остановил соединение безопасно."
            )
            return NetworkRecoveryAction.StopVpn
        }
        val recoveryDelayMs = if (hardNetworkOutage) {
            0L
        } else {
            when (recoveryAttempts) {
                0 -> 0L
                1 -> 2 * 60_000L
                2 -> 3 * 60_000L
                else -> 5 * 60_000L
            }
        }
        if (now - lastRecoveryAtMs < recoveryDelayMs) return null
        lastRecoveryAtMs = now
        recoveryAttempts++
        return if (recoveryAttempts <= maxSoftRestarts) {
            val attemptsText = if (hardNetworkOutage) {
                "жёсткая попытка восстановления перед остановкой соединения"
            } else {
                "мягкая попытка $recoveryAttempts из $maxSoftRestarts без полного перезапуска"
            }
            setConnectionIssue(
                "Восстанавливаю транспорт",
                "Сеть или DNS до ВК долго не отвечают. Выполняется $attemptsText."
            )
            NetworkRecoveryAction.SoftRestart
        } else {
            setConnectionIssue(
                "Соединение остановлено после сбоя",
                "Мягкие попытки не восстановили связь. TARVIS безопасно остановит соединение."
            )
            NetworkRecoveryAction.StopVpn
        }
    }

    private fun pollStableNetworkRecoveryAction(now: Long): NetworkRecoveryAction? {
        if (!running.value || isCaptchaInProgress()) return null
        if (now < networkTransitionGraceUntilMs) return null
        if (
            shouldDeferRecoveryForPeerDns(
                waitStartedAtMs = peerDnsWaitStartedAtMs,
                nowMs = now,
                graceMs = PEER_DNS_RECOVERY_GRACE_MS,
            )
        ) return null

        val startupGrace = processStartedAtMs == 0L || now - processStartedAtMs < 90_000L
        val noFreshStats = lastStatsAtMs > 0L && now - lastStatsAtMs > STABLE_RECOVERY_GRACE_MS
        val stalePositiveWorkers = activeWorkers.value > 0 && noFreshStats && !startupGrace
        if (recoverableNetworkErrorAtMs == 0L && stalePositiveWorkers) {
            recoverableNetworkErrorAtMs = now
            updateLog(
                "network_stable_stats_quiet",
                "[СЕТЬ] Долго нет свежей статистики. Подождём перед одной мягкой попыткой без полного перезапуска.",
                50,
                false
            )
        }
        if (recoverableNetworkErrorAtMs == 0L) return null

        val hardFailure = confirmedUserTrafficFailureAtMs > 0L
        val hasFreshActiveWorkers = activeWorkers.value > 0 &&
            lastActiveAtMs > recoverableNetworkErrorAtMs &&
            now - lastActiveAtMs < 2 * 60_000L
        val statsTrafficStagnant = isStatsTrafficStagnant(now)
        if (!hardFailure && hasFreshActiveWorkers && !statsTrafficStagnant) return null

        if (now - recoverableNetworkErrorAtMs < stableRecoveryGraceMs(hardFailure)) return null
        if (now - lastRecoveryAtMs < stableRecoveryRetryMs(hardFailure)) return null

        lastRecoveryAtMs = now
        val action = confirmedFailureRecoveryAction(hardFailure, recoveryAttempts)
        recoveryAttempts++
        when (action) {
            NetworkRecoveryAction.SoftRestart -> setConnectionIssue(
                "Восстанавливаю транспорт",
                "Сеть долго не подаёт признаков жизни. Выполняется тихая попытка без полного перезапуска."
            )
            NetworkRecoveryAction.StopVpn -> setConnectionIssue(
                "Соединение остановлено после сбоя",
                "Повторные попытки не восстановили связь. TARVIS безопасно остановит соединение."
            )
        }
        return action
    }

    private fun buildDeviceInfoJson(context: Context): String {
        val locale = Locale.getDefault()
        val deviceName = runCatching {
            android.provider.Settings.Global.getString(context.contentResolver, "device_name")
        }.getOrNull().orEmpty().ifBlank {
            listOf(Build.MANUFACTURER, Build.MODEL)
                .joinToString(" ")
                .trim()
                .ifBlank { "Android device" }
        }
        return JSONObject()
            .put("name", deviceName)
            .put("manufacturer", Build.MANUFACTURER.orEmpty())
            .put("brand", Build.BRAND.orEmpty())
            .put("model", Build.MODEL.orEmpty())
            .put("android_version", Build.VERSION.RELEASE.orEmpty())
            .put("sdk", Build.VERSION.SDK_INT)
            .put("abi", Build.SUPPORTED_ABIS.firstOrNull().orEmpty())
            .put("app_version", BuildConfig.VERSION_NAME)
            .put("locale", locale.toLanguageTag())
            .put("country", locale.country.orEmpty())
            .put("time_zone", TimeZone.getDefault().id)
            .toString()
    }

    private var observersInitialized = false
    private var accessRefreshRequestedForProcess = false

    fun initObservers(context: Context) {
        if (observersInitialized) return
        observersInitialized = true
        val appContext = context.applicationContext
        scope.launch { SupportConnectionHistory.initialize(appContext) }
        scope.launch {
            running.collect { running ->
                try {
                    VpnWidgetProvider.updateAllWidgets(appContext)
                    if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.N) {
                        android.service.quicksettings.TileService.requestListeningState(
                            appContext,
                            android.content.ComponentName(appContext, QuickToggleTileService::class.java)
                        )
                    }
                } catch (e: Exception) {
                    // Ignore
                }
            }
        }
    }

    // Добавляем лог с Деплоя
    fun addDeployErrorLog(message: String) {
        val hash = message.hashCode().toString()
        updateLog("deploy_err_$hash", "[ДЕПЛОЙ] $message", 99, true)
    }

    fun addDeployMessageLog(message: String, warning: Boolean = false) {
        val key = "deploy_${if (warning) "warning" else "info"}_${message.hashCode()}"
        val text = "[ДЕПЛОЙ] $message"
        if (warning) updateWarningLog(key, text, 20) else updateLog(key, text, 20, false)
    }

    fun addDeploySuccessLog(message: String) {
        val hash = message.hashCode().toString() + System.currentTimeMillis()
        updateLog("deploy_ok_$hash", message, 2, false)
    }

    fun noteDeployNetworkRoute(key: String, message: String, warning: Boolean = false) {
        val text = "[ДЕПЛОЙ] $message"
        if (warning) {
            updateWarningLog("deploy_route_$key", text, 20)
        } else {
            updateLog("deploy_route_$key", text, 20, false)
        }
    }

    fun noteTrustedWifiEvent(key: String, message: String, warning: Boolean = false) {
        val logKey = "trusted_wifi_$key"
        val text = "[ДОВЕРЕННЫЙ WI-FI] $message"
        if (warning) {
            updateWarningLog(logKey, text, 2)
        } else {
            updateLog(logKey, text, 2, false)
        }
    }

    fun noteAccessLifecycleEvent(key: String, message: String, warning: Boolean = false) {
        // Один и тот же пользовательский результат может прийти из фонового
        // обновления, карточки профиля и проверки перед запуском. В журнале это
        // одно событие, даже если внутренние причины вызова различаются.
        val logKey = accessLifecycleLogKey(key, message, warning)
        val text = "[ДОСТУП] $message"
        if (warning) {
            updateWarningLog(logKey, text, 20)
        } else {
            updateLog(logKey, text, 20, false)
        }
    }

    fun noteSleepBatteryEvent(key: String, message: String, warning: Boolean = false) {
        val logKey = "sleep_battery_$key"
        val text = "[СОН] $message"
        if (warning) {
            updateWarningLog(logKey, text, 20)
        } else {
            updateLog(logKey, text, 20, false)
        }
    }

    fun noteSystemLifecycleEvent(key: String, message: String) {
        updateWarningLog(
            key = "system_lifecycle_$key",
            message = "[СИСТЕМА] $message",
            priority = 10,
        )
    }

    fun noteAddressRoutingWarning(key: String, message: String) {
        updateWarningLog(
            key = "address_routing_$key",
            message = "[МАРШРУТИЗАЦИЯ] $message",
            priority = 10,
        )
    }

    fun noteVpnRoutingEvent(key: String, message: String) {
        updateLog(
            key = "vpn_routing_$key",
            message = "[МАРШРУТИЗАЦИЯ] $message",
            priority = 10,
            isError = false,
        )
    }

    fun noteVpnDnsEvent(key: String, message: String, warning: Boolean = false) {
        val logKey = "vpn_dns_$key"
        val text = "[DNS VPN] $message"
        if (warning) {
            updateWarningLog(logKey, text, 10)
        } else {
            updateLog(logKey, text, 10, false)
        }
    }

    fun noteVpnInterfaceReloadWarning(message: String) {
        updateWarningLog(
            key = "vpn_interface_reload_failed",
            message = "[VPN] $message",
            priority = 10,
        )
    }

    internal fun noteVpnInterfaceLifecycle(key: String, message: String, warning: Boolean = false) {
        if (warning) {
            updateWarningLog("vpn_interface_$key", "[VPN] $message", 10)
        } else {
            updateLog("vpn_interface_$key", "[VPN] $message", 10)
        }
    }

    private fun updateLog(key: String, message: String, priority: Int, isError: Boolean = false) {
        if (!isLoggingEnabled) return
        val displayedMessage = AppBranding.display(addPhoneTimeToSleepLog(message))
        val severity = if (isError) LogSeverity.Error else LogSeverity.Info
        if (severity == LogSeverity.Error) {
            val list = logs.value
            if (list.none { it.key == key }) {
                unreadErrorCount.value++
            }
        }
        logs.update { currentList ->
            val current = currentList.toMutableList()
            val index = current.indexOfFirst { it.key == key }

            if (index != -1) {
                // Обновляем текст и счётчик НА МЕСТЕ
                val entry = current[index]
                current[index] = entry.copy(count = entry.count + 1, message = displayedMessage, priority = priority, severity = severity)
            } else {
                // Новая запись
                current.add(LogEntry(key, displayedMessage, 1, priority, severity))
            }

            // Сортировка: по приоритету (наименьший сверху), затем ошибки
            // Приоритеты: Основной=1, Капча=5, Готов=10, Статы=100, Ошибки=200
            val sorted = current.sortedWith(compareBy({ it.priority }, { if (it.isError) 1 else 0 }, { it.key }))

            // Лимит 100 записей
            if (sorted.size > 100) sorted.takeLast(100) else sorted
        }
    }

    private fun updateWarningLog(key: String, message: String, priority: Int) {
        if (!isLoggingEnabled) return
        val displayedMessage = AppBranding.display(addPhoneTimeToSleepLog(message))
        logs.update { currentList ->
            val current = currentList.toMutableList()
            val index = current.indexOfFirst { it.key == key }
            if (index != -1) {
                val entry = current[index]
                current[index] = entry.copy(
                    count = entry.count + 1,
                    message = displayedMessage,
                    priority = priority,
                    severity = LogSeverity.Warning
                )
            } else {
                current.add(LogEntry(key, displayedMessage, 1, priority, LogSeverity.Warning))
            }
            val sorted = current.sortedWith(compareBy({ it.priority }, { it.severity.ordinal }, { it.key }))
            if (sorted.size > 100) sorted.takeLast(100) else sorted
        }
    }

    fun start(
        context: Context,
        params: TunnelParams,
        isSwitching: Boolean = false,
        preserveLogs: Boolean = false,
        restoreSessionTraffic: Boolean = false,
        allowTeamsPendingRetry: Boolean = false,
        continueStart: (() -> Boolean)? = null,
    ) {
        if (continueStart?.invoke() == false) return
        if (com.wdtt.plus.vk.VkAuthorizedLogout.blocks(params.profileIndex)) return
        val requestedMode = normalizeTunnelMode(params.mode)
        if (requestedMode == TUNNEL_MODE_VPN && shouldBlockVpnStart(vpnSlotYieldRequested.value)) return
        if (!isSwitching) noteStartRequested()
        scope.launch {
            startStopMutex.lock()
            var startedSupportAttempt = 0L
            try {
                if (continueStart?.invoke() == false) return@launch
                if (com.wdtt.plus.vk.VkAuthorizedLogout.blocks(params.profileIndex)) return@launch
                if (running.value && !isSwitching) {
                    clearTransition()
                    return@launch
                }
        
                val appContext = context.applicationContext // Защита от Memory Leak
                val authorizedProfile = SettingsStore(appContext).localContinuationProfile(params.profileIndex)
                val teamsMode = SettingsStore(appContext).teamsEnabledForProfile(params.profileIndex).first()
                val authorizedVk = !teamsMode && com.wdtt.plus.vk.VkAuthorizedGateway.enabled(appContext, authorizedProfile)
                SupportConnectionHistory.initialize(appContext)
                startedSupportAttempt = SupportConnectionHistory.begin(params.profileIndex, params.rtNetwork, params.rtMasque, authorizedVk, teamsMode)
                supportAttemptId = startedSupportAttempt
                val trafficStore = sessionTrafficStore ?: TunnelSessionTrafficStore(appContext).also {
                    sessionTrafficStore = it
                }
                
                if (!isSwitching) {
                    if (!preserveLogs) clearLogs()
                    config.value = null
                    stats.value = "Ожидание данных..."
                    if (restoreSessionTraffic) {
                        val restoredTraffic = trafficStore.load()
                        sessionTraffic.restore(restoredTraffic)
                        if (restoredTraffic != null) {
                            updateLog(
                                "service_session_restored",
                                "[СЛУЖБА] Android повторно запустил службу соединения. Счётчик трафика восстановлен из сохранения; это не подтверждает непрерывную работу VPN.",
                                20,
                                false,
                            )
                        }
                    } else {
                        sessionTraffic.reset()
                        trafficStore.clear()
                    }
                    floodCount = 0
                    mismatchCount = 0
                    refusedCount = 0
                    currentHashErrorCount = 0
                    wrapAuthTimeoutCount = 0
                    resetNetworkRecoveryState()
                    peerDnsWaitStartedAtMs = 0L
                    clearConnectionIssue()
                    processStartedAtMs = 0L
                    resetStatsLivenessState()
                    lastUnderlyingNetworkChangeAtMs = 0L
                    networkTransitionGraceUntilMs = 0L
                    wakeRecoveryGraceUntilMs = 0L
                    lastNetworkSettleRestartAtMs = 0L
                    activeHashIndex = 0
                    currentParams = params
                    activeMode.value = requestedMode
                    lastContext = appContext
                    accessRefreshRequestedForProcess = false
                    forceRegenerateUA = false
                    currentCaptchaMode = params.captchaMode
                    currentCaptchaSolveMethod = params.captchaSolveMethod
                }
                proxyReadyAddress.value = null
                proxyReadyAddresses.value = emptyList()
                
                wgHelper = if (requestedMode == TUNNEL_MODE_VPN) WireGuardHelper(appContext) else null

                currentNativeAuthorized = authorizedVk
                val vkModeSummary = when {
                    teamsMode -> "Без аккаунта · ВК Teams"
                    authorizedVk -> vkCallModeTitle(true)
                    else -> "${vkCallModeTitle(false)} · быстрые звонки ${if (params.vkCallsPreflight) "включены" else "выключены"}"
                }
                updateLog("vk_mode_info", "[ВК] Режим звонков: $vkModeSummary", 1)
                val savedAuthorized = if (authorizedVk) com.wdtt.plus.vk.VkAuthorizedGateway.state(appContext, authorizedProfile) else null
                val targetHash = (if (savedAuthorized?.optBoolean("applied_now") == true) "" else if (activeHashIndex == 0) params.vkHashes else params.secondaryVkHash).ifBlank {
                    if (authorizedVk) com.wdtt.plus.vk.VkAuthorizedProtocol.links(savedAuthorized?.optJSONArray("profile_links")).joinToString(",") else ""
                }

                val customCredentials = CustomVkClientCredentials(
                    enabled = params.customVkCredentialsEnabled,
                    clientId = params.customVkClientId,
                    clientSecret = params.customVkClientSecret
                )
                (if (authorizedVk || teamsMode) null else customVkCredentialsError(customCredentials))?.let { error ->
                    updateLog("custom_vk_credentials_error", "Ошибка: пользовательские реквизиты ВК не заполнены", 99, true)
                    setConnectionIssue(
                        "Не заполнены реквизиты ВК",
                        "$error Откройте «Настройки → Клиент ID» или выключите пользовательский режим."
                    )
                    running.value = false
                    currentParams = null
                    return@launch
                }
                
                // Robust hash parsing: split by comma, newline, or whitespace
                val hashList = targetHash
                    .split(Regex("[,\\s\\n]+"))
                    .map { it.trim() }
                    .filter { it.isNotEmpty() }
                    .take(4)

                if (hashList.isEmpty() && !teamsMode) {
                    val title = "ВК-хеш не указан"
                    updateLog("hash_error", "Ошибка: Хеш не указан", 99, true)
                    setConnectionIssue(title, "Откройте настройку ВК-хешей и добавьте ссылку ВК-звонка или хеш после /join/.")
                    running.value = false
                    currentParams = null
                    return@launch
                }
                if (params.connectionPassword.isBlank()) {
                    val title = "Пароль подключения не указан"
                    updateLog("password_error", "Ошибка: пароль подключения не указан", 99, true)
                    setConnectionIssue(title, "Откройте «Секреты» и введите пароль туннеля или используйте готовую wdtt:// ссылку.")
                    running.value = false
                    currentParams = null
                    return@launch
                }

                val proxyAccess = normalizeProxyAccess(params.proxyAccess)
                val proxyBindings = if (tunnelModeUsesLocalProxy(requestedMode)) {
                    if (!proxySettingsAreValid(
                            mode = requestedMode,
                            port = params.socksPort,
                            access = proxyAccess,
                            authEnabled = params.socksAuthEnabled,
                            username = params.socksUsername,
                            password = params.socksPassword,
                        )
                    ) {
                        setConnectionIssue(
                            "Небезопасные настройки прокси",
                            if (proxyAccessIncludesLan(proxyAccess)) {
                                "Для доступа из локальной сети обязательны непустые логин и пароль."
                            } else {
                                "Проверьте порт, логин и пароль локального прокси."
                            },
                        )
                        running.value = false
                        currentParams = null
                        return@launch
                    }
                    val lanBinding = if (proxyAccessIncludesLan(proxyAccess)) {
                        findProxyLanBinding()
                    } else {
                        null
                    }
                    if (proxyAccess == PROXY_ACCESS_LAN && lanBinding == null) {
                            setConnectionIssue(
                                "Локальная сеть недоступна",
                                "Подключитесь к частной сети Wi-Fi или включите точку доступа и попробуйте снова.",
                            )
                            running.value = false
                            currentParams = null
                            return@launch
                    }
                    buildList {
                        if (proxyAccessIncludesDevice(proxyAccess)) {
                            add(ProxyListenBinding(SOCKS5_LOOPBACK_HOST, ""))
                        }
                        lanBinding?.let(::add)
                    }.also { bindings ->
                        if (bindings.isEmpty()) {
                            setConnectionIssue(
                                "Прокси недоступен",
                                "Не удалось выбрать безопасный адрес для прокси.",
                            )
                            running.value = false
                            currentParams = null
                            return@launch
                        }
                        if (proxyAccess == PROXY_ACCESS_BOTH && lanBinding == null) {
                            updateWarningLog(
                                "proxy_lan_unavailable",
                                "[ПРОКСИ] Частная сеть не найдена: пока доступен только адрес 127.0.0.1.",
                                20,
                            )
                        }
                    }
                } else {
                    null
                }

                val hashCount = hashList.size.coerceIn(1, 4)
                val totalWorkers = normalizeTunnelWorkerCount(
                    requested = params.workersPerHash,
                    profileMaxWorkers = params.profileMaxWorkers
                )
                
                val hashMode = if (activeHashIndex == 0) "Основной" else "Запасной"
                updateLog("config_info", if (teamsMode) "[Без аккаунта] Потоков=$totalWorkers · ВК-хеши не используются" else "[$hashMode] Хешей=$hashCount, Потоков=$totalWorkers", 1)

                val binaryPath = context.applicationInfo.nativeLibraryDir + "/libclient.so"
                val binaryFile = File(binaryPath)
                
                if (!binaryFile.exists()) {
                    updateLog("binary_error", "Ошибка: Бинарный файл не найден", 99, true)
                    setConnectionIssue("Не найден нативный клиент", "Переустановите APK или соберите приложение заново: внутри APK отсутствует libclient.so.")
                    currentParams = null
                    return@launch
                }

                val cmd = mutableListOf(
                    binaryPath,
                    "-peer", params.peer,
                    "-startup-config-stdin=true",
                    "-n", totalWorkers.toString(),
                    "-listen", "127.0.0.1:${params.port}"
                )
                val experiment = effectiveTransportExperiment(params.transportExperiment, requestedMode)
                cmd.add("-transport-experiment")
                cmd.add(experiment)
                if (BuildConfig.TRANSPORT_DIAGNOSTICS) cmd.add("-transport-metrics=true")
                cmd.add("-mode")
                cmd.add(requestedMode)
                if (tunnelModeUsesLocalProxy(requestedMode)) {
                    val bindings = checkNotNull(proxyBindings)
                    val binding = bindings.first()
                    val proxyPort = normalizeProxyPort(params.socksPort, requestedMode)
                    val primaryListenFlag = when (requestedMode) {
                        TUNNEL_MODE_AUTO -> "-proxy-listen"
                        TUNNEL_MODE_SOCKS5 -> "-socks-listen"
                        else -> "-http-listen"
                    }
                    cmd.add(primaryListenFlag)
                    cmd.add("${binding.host}:$proxyPort")
                    bindings.drop(1).forEach { extraBinding ->
                        cmd.add("-proxy-extra-listen")
                        cmd.add("${extraBinding.host}:$proxyPort")
                    }
                    cmd.add("-socks-udp=${params.socksUdpEnabled || requestedMode == TUNNEL_MODE_AUTO}")
                    when (requestedMode) {
                        TUNNEL_MODE_AUTO -> cmd.add("-proxy-auth=${params.socksAuthEnabled}")
                        TUNNEL_MODE_SOCKS5 -> cmd.add("-socks-auth=${params.socksAuthEnabled}")
                        else -> cmd.add("-http-auth=${params.socksAuthEnabled}")
                    }
                    val allowedCidr = bindings.firstNotNullOfOrNull {
                        it.allowedCidr.takeIf(String::isNotBlank)
                    }
                    if (allowedCidr != null) {
                        cmd.add("-proxy-allow-cidr")
                        cmd.add(allowedCidr)
                    }
                }

                if (params.fingerprint.isNotEmpty()) {
                    cmd.add("-fingerprint")
                    cmd.add(params.fingerprint)
                }

                if (params.clientIds.isNotEmpty()) {
                    cmd.add("-client-ids")
                    cmd.add(params.clientIds)
                }

                // Go boolean flags must use -flag=value. A separate "false" value
                // stops flag.Parse and silently drops every argument after it.
                vkCallsPreflightCooldownUntilMs = maxOf(
                    vkCallsPreflightCooldownUntilMs,
                    restoreVkCallsPreflightCooldown(appContext),
                )
                val useVkCallsPreflight = shouldUseVkCallsPreflight(
                    enabledByUser = params.vkCallsPreflight && !authorizedVk && !teamsMode,
                    cooldownUntilMs = vkCallsPreflightCooldownUntilMs,
                )
                cmd.add("-vkcalls-preflight=$useVkCallsPreflight")
                if (!teamsMode && !authorizedVk && params.vkCallsPreflight && !useVkCallsPreflight) {
                    val remainingSeconds = ((vkCallsPreflightCooldownUntilMs -
                        System.currentTimeMillis()).coerceAtLeast(0L) + 999L) / 1_000L
                    updateLog(
                        "vkcalls_restart_cooldown",
                        "[ВКCalls] До следующей проверки ждём ещё ${remainingSeconds} с; используем legacy-резерв",
                        20,
                        false,
                    )
                }
                cmd.add("-turn-stream-first=${params.rtNetwork}")
                updateLog(
                    "connection_mode",
                    "[Подключение] ${connectionModeTitle(params.rtNetwork)}" +
                        (if (params.rtMasque) " · MASQUE разрешён" else " · MASQUE выключен"),
                    3,
                )
                connectionRecoveryNetwork = 0L to ConnectionNetwork.cacheKey(appContext, params)
                connectionPath.value = ""
                connectionRecoveryPaused = false
                connectionRecoveryOffline = false
                if (!isSwitching) {
                    connectionRecoveryBudget.reset()
                    recoveryNetworkKey = connectionRecoveryNetwork.second
                }
                run {
                    val turnSni = normalizeRtTurnSni(params.rtTurnSni)
                    if (turnSni != null) {
                        cmd.add("-turn-sni")
                        cmd.add(turnSni)
                    } else if (params.rtTurnSni.isNotBlank()) {
                        updateWarningLog(
                            "rt_sni_invalid",
                            "[TURN] Внешний SNI имеет неверный формат; запускаем TCP/TLS без подмены SNI",
                            20,
                        )
                    }
                }
                val useRtMasque = shouldUseRtMasque(params.rtMasque)
                cmd.add("-rt-masque=$useRtMasque")
                if (useRtMasque) {
                    val masqueConfig = File(appContext.filesDir, RT_MASQUE_CONFIG_FILE_NAME)
                    cmd.add("-rt-masque-config")
                    cmd.add(masqueConfig.absolutePath)
                    cmd.add("-rt-masque-accept-tos=true")
                    if (
                        !masqueConfig.exists() &&
                        shouldUseRtMasqueServerBootstrap(
                            rtMasque = params.rtMasque,
                            serverBootstrap = params.rtMasqueServerBootstrap,
                        )
                    ) {
                        closeWarpApiSshRelay()
                        when (val relayResult = WarpApiSshRelay.start(appContext, params.profileIndex)) {
                            is WarpApiSshRelayStartResult.Ready -> {
                                warpApiSshRelay = relayResult.relay
                                cmd.add("-warp-api-relay")
                                cmd.add(relayResult.relay.loopbackAddress)
                                updateLog(
                                    "masque_server_bootstrap_ready",
                                    "[MASQUE] Для первой регистрации подготовлен защищённый выход через сервер профиля ✓",
                                    4,
                                )
                            }
                            WarpApiSshRelayStartResult.MissingProfileAccess -> {
                                updateWarningLog(
                                    "masque_server_bootstrap_missing",
                                    "[MASQUE] «Регистрация по SSH» недоступна: в «Деплой → SSH» нет адреса сервера или выбранного SSH-доступа (пароль/приватный ключ); пробуем прямую регистрацию",
                                    20,
                                )
                            }
                            is WarpApiSshRelayStartResult.Failed -> {
                                updateWarningLog(
                                    "masque_server_bootstrap_failed",
                                    "[MASQUE] Выход через сервер не подготовлен: ${relayResult.message}; пробуем прямую регистрацию",
                                    20,
                                )
                            }
                        }
                    }
                }

                val androidId = SettingsStore(appContext).getOrCreateTunnelDeviceId()
                cmd.add("-device-id")
                cmd.add(androidId)
                cmd.add("-device-info")
                cmd.add(buildDeviceInfoJson(appContext))

                if (params.configFirstStart) {
                    cmd.add("-config-first-start=true")
                    // Each group keeps its assigned hash as primary. Every other
                    // configured hash remains an eligible reserve regardless of the
                    // selected worker count or the number of resulting groups.
                    if (!teamsMode && shouldUseHashFallback(hashCount)) {
                        cmd.add("-hash-fallback=true")
                    }
                }

                cmd.add("-captcha-mode")
                cmd.add(params.captchaMode)

                if (authorizedVk) cmd.add("-vk-authorized=true")
                val teamsAccess = if (teamsMode) try {
                    TeamsGuestStorage.access(appContext, authorizedProfile.identity)
                } catch (cancelled: kotlinx.coroutines.CancellationException) { throw cancelled }
                catch (_: Exception) {
                    val failure = TeamsCredentialFailure("storage", "STORAGE")
                    SupportConnectionHistory.teamsFailure(startedSupportAttempt, failure.stage, failure.code)
                    updateLog("vk_teams_error", failure.log, 99, true)
                    setConnectionIssue("Без аккаунта: не удалось подключиться", failure.message, kind = ConnectionIssueKind.VK_MODE_SETTINGS)
                    closeWarpApiSshRelay()
                    running.value = false
                    currentParams = null
                    return@launch
                } else null
                if (teamsMode) cmd.add("-vk-teams=true")
                currentNativeHashes = hashList
                val pb = ProcessBuilder(cmd)
                pb.directory(context.filesDir)
                pb.redirectErrorStream(true)
                
                val env = pb.environment()
                env["LD_LIBRARY_PATH"] = context.applicationInfo.nativeLibraryDir
                env.remove("WDTT_CUSTOM_VK_CLIENT_ID")
                env.remove("WDTT_CUSTOM_VK_CLIENT_SECRET")

                process = startNativeProcess(pb)
                peerDnsWaitStartedAtMs = 0L
                val startupLine = nativeClientStartupConfigLine(
                    NativeClientStartupSecrets(
                        vkHashes = if (teamsMode) "" else hashList.joinToString(","),
                        connectionPassword = params.connectionPassword,
                        customVkClientId = if (!teamsMode && !authorizedVk && params.customVkCredentialsEnabled) params.customVkClientId else "",
                        customVkClientSecret = if (!teamsMode && !authorizedVk && params.customVkCredentialsEnabled) params.customVkClientSecret else "",
                        socksUsername = if (params.socksAuthEnabled) params.socksUsername else "",
                        socksPassword = if (params.socksAuthEnabled) params.socksPassword else "",
                        teamsStore = teamsAccess?.path.orEmpty(),
                        teamsKey = teamsAccess?.key.orEmpty(),
                        teamsRetryPending = allowTeamsPendingRetry && !isSwitching && !restoreSessionTraffic,
                    )
                )
                synchronized(processInputLock) {
                    val startedProcess = process ?: error("Нативный клиент не запущен")
                    startedProcess.outputStream.write("$startupLine\n".toByteArray(Charsets.UTF_8))
                    startedProcess.outputStream.flush()
                }
                processStartedAtMs = System.currentTimeMillis()
                wrapAuthTimeoutCount = 0
                resetStatsLivenessState()
                running.value = true
                clearTransition()
                startLogReader()
                if (deviceSleeping) {
                    // Service могла быть создана уже с выключенным экраном.
                    // Передаём сохранённое состояние после запуска процесса.
                    updateDeviceSleepTransportPolicy(force = true)
                }
                startConnectionMonitor(appContext, params, teamsMode)
                startWatchdog(appContext, params)

            } catch (e: Exception) {
                noteSupportProblem(SupportAttemptReason.START_ERROR, startedSupportAttempt, context.applicationContext)
                SupportConnectionHistory.end(startedSupportAttempt, SupportAttemptReason.START_ERROR, failed = true)
                closeWarpApiSshRelay()
                val message = e.readableMessage()
                updateLog("critical_start_error", "Критическая ошибка запуска: $message", 99, true)
                setConnectionIssue("Не удалось запустить подключение", "Проверьте настройки туннеля и попробуйте подключиться снова. Причина: $message")
                e.printStackTrace()
                if (isSwitching && currentParams != null) {
                    // При автоматическом восстановлении не превращаем неудачную
                    // попытку в окончательную остановку: служба оставляет параметры
                    // сессии и сможет повторить восстановление позже.
                    running.value = true
                    processStartedAtMs = System.currentTimeMillis()
                    updateWarningLog(
                        "vpn_recovery_retry_pending",
                        "[СВЯЗЬ] Автоматическое восстановление пока не завершилось; сохраняем сессию и повторим попытку позже.",
                        50,
                    )
                } else {
                    running.value = false
                    currentParams = null
                }
                clearTransition()
            } finally {
                if (!running.value) {
                    noteSupportProblem(SupportAttemptReason.SETTINGS, startedSupportAttempt, context.applicationContext)
                    SupportConnectionHistory.end(startedSupportAttempt, SupportAttemptReason.SETTINGS, failed = true)
                }
                if (!isSwitching) clearTransition()
                startStopMutex.unlock()
            }
        }
    }

    private var currentNativeHashes: List<String> = emptyList()
    @Volatile private var currentNativeAuthorized = false

    fun usesAuthorizedVkProfile(profile: Int): Boolean =
        currentParams?.profileIndex == profile && currentNativeAuthorized

    internal fun nativeProfileForLogout(): Int? = currentParams?.profileIndex

    fun noteAuthorizedVkEvent(code: String, affectsConnection: Boolean = true) {
        val message = if (code == "LINKS_SAVED") "Ссылки звонков сохранены в выбранном профиле." else com.wdtt.plus.vk.VkAuthorizedProtocol.message(code)
        if (code in setOf("API_REFRESH_REQUIRED", "SESSION_EXPIRED")) {
            // Web access may expire before saved Calls/TURN sessions. This is
            // a failed individual request, not proof that the VPN has failed.
            val warning = "Для одного из запросов нужен свежий доступ ВК. Работающие каналы VPN сохраняются. Откройте «Аккаунт и хеши», чтобы обновить доступ."
            updateWarningLog("vk_authorized_$code", "[ВК Авторизация] $warning", 20)
            if (affectsConnection && connectionIssue.value?.isError != true) {
                setConnectionIssue("ВК: обновление доступа", warning, isError = false)
            }
            return
        }
        updateLog("vk_authorized_$code", "[ВК Авторизация] $message", 20, code !in setOf("LINKS_SAVED", "MODE_ON", "MODE_OFF"))
        if (affectsConnection && code !in setOf("LINKS_SAVED", "MODE_ON", "MODE_OFF")) setConnectionIssue("ВК: требуется действие", message)
    }

    private fun startLogReader() {
        readerJob = scope.launch {
            val observedProcess = process ?: return@launch
            val observedSupportAttempt = supportAttemptId
            val observedHashes = currentNativeHashes
            val observedProfile = currentParams?.profileIndex
            val observedAuthorized = currentNativeAuthorized
            val reader = observedProcess.inputStream.bufferedReader()
            var collectingConfig = false
            var guestAccessRejected = false
            var sawActiveChannel = false
            val teamsIssues = mutableMapOf<Int, ConnectionIssue>()
            val configBuilder = StringBuilder()

            try {
                var lastResetTime = System.currentTimeMillis()

                reader.forEachLine { line ->
                    // Output buffered by a process that has just been replaced must
                    // not poison the recovery state of the new transport generation.
                    if (!isActive || process !== observedProcess) return@forEachLine
                    if (line.startsWith("TEAMS_READY|")) {
                        val group = parseTeamsReadyGroup(line) ?: return@forEachLine
                        val resolved = teamsIssues.remove(group)
                        if (resolved != null && connectionIssue.value === resolved) connectionIssue.value = teamsIssues.values.lastOrNull()
                        return@forEachLine
                    }
                    if (line.startsWith("TEAMS_ERROR|") || line.startsWith("TEAMS_RETRY|")) {
                        val failure = parseTeamsCredentialFailure(line) ?: return@forEachLine
                        SupportConnectionHistory.teamsFailure(observedSupportAttempt, failure.stage, failure.code)
                        if (failure.retrying) updateWarningLog("vk_teams_retry", failure.log, 99)
                        else updateLog("vk_teams_error", failure.log, 99, true)
                        setConnectionIssue(
                            if (failure.retrying) "Без аккаунта: ожидание ВК Teams" else "Без аккаунта: не удалось получить доступ",
                            failure.message, isError = !failure.retrying, kind = ConnectionIssueKind.VK_MODE_SETTINGS,
                        )
                        connectionIssue.value?.let { teamsIssues[failure.group] = it }
                        // The native client owns retry/terminal startup decisions.
                        // A zero worker snapshot is normal during sleep or handover.
                        if (!failure.retrying && !sawActiveChannel) guestAccessRejected = true
                        return@forEachLine
                    }
                    if (line.startsWith("VK_AUTH_REQUEST|")) {
                        val authContext = lastContext
                        if (authContext != null && observedProfile != null) scope.launch {
                            val reply = com.wdtt.plus.vk.VkAuthorizedGateway.handleNativeRequest(authContext, observedProfile, observedHashes, line) {
                                process === observedProcess && running.value
                            }
                            if (reply != null && process === observedProcess) synchronized(processInputLock) {
                                if (process === observedProcess) runCatching {
                                    observedProcess.outputStream.write((reply + "\n").toByteArray(Charsets.UTF_8))
                                    observedProcess.outputStream.flush()
                                }
                            }
                        }
                        return@forEachLine
                    }

                    if (line.contains("[CONNECTION]")) {
                        val event = line.substringAfter("[CONNECTION] ")
                        val entry = connectionEventLog(event, connectionRecoveryNetwork.first)
                            ?: return@forEachLine
                        SupportConnectionHistory.nativeEvent(observedSupportAttempt, event, connectionRecoveryNetwork.first)
                        if (entry.key.startsWith("ready_")) {
                            val parts = event.split(' ')
                            val network = connectionRecoveryNetwork
                            if (parts.size == 3 && parts[1].toLongOrNull() == network.first) {
                                lastContext?.let { ConnectionNetwork.noteReady(it, network.second, parts[2]) }
                                connectionPath.value = connectionPathTitle(parts[2]).orEmpty()
                                connectionRecoveryPaused = false
                                connectionRecoveryBudget.noteReady(observedProcess)
                            }
                        } else if (entry.key == "udp_backoff") {
                            val epoch = event.substringAfter("UDP_BACKOFF ").toLongOrNull()
                            val network = connectionRecoveryNetwork
                            if (epoch == network.first) lastContext?.let { ConnectionNetwork.noteUdpFailure(it, network.second) }
                        } else if (entry.key == "paused") {
                            val parts = event.split(' ')
                            if (parts.size == 3 && parts[1].toLongOrNull() == connectionRecoveryNetwork.first) {
                                connectionRecoveryPaused = true
                                setConnectionIssue("Ожидание повторной попытки", "Рабочий путь пока не найден. Подключение продолжится автоматически после короткой паузы.",
                                    isError = false, kind = ConnectionIssueKind.CONNECTION_RECOVERY)
                            }
                        } else if (entry.key == "retrying") {
                            if (event.substringAfter("RETRYING ").toLongOrNull() == connectionRecoveryNetwork.first) {
                                connectionRecoveryPaused = false
                            }
                        }
                        connectionIssue.update { issue -> connectionIssueAfterPolicyEvent(issue, entry) }
                        entry.let { entry ->
                            if (entry.warning) {
                                updateWarningLog("connection_policy_${entry.key}", "[Подключение] ${entry.message}", 10)
                            } else {
                                if (entry.key.startsWith("ready_") || entry.key == "retrying") {
                                    logs.update { entries -> entries.filterNot { it.key == "connection_policy_paused" } }
                                }
                                updateLog("connection_policy_${entry.key}", "[Подключение] ${entry.message}", 10)
                            }
                        }
                        return@forEachLine
                    }
                    val now = System.currentTimeMillis()
                    if (now - lastResetTime > 60000) {
                        refusedCount = 0
                        floodCount = 0
                        mismatchCount = 0
                        currentHashErrorCount = 0
                        lastResetTime = now
                    }

                    val msgPrefixReplaced = line.replace(Regex("^\\d{4}/\\d{2}/\\d{2}\\s\\d{2}:\\d{2}:\\d{2}(\\.\\d+)?\\s"), "")
                    val lineTrim = msgPrefixReplaced.trim()

                    if (anonymousVkJoinRequiresAccount(lineTrim, observedAuthorized)) {
                        guestAccessRejected = true
                        if (activeWorkers.value == 0) connectionIssue.value = anonymousVkAuthIssue()
                    }

                    ClientTrafficStatus.parse(lineTrim)?.let { status ->
                        val previous = trafficStatus.value
                        trafficStatus.value = status
                        if (previous != status) {
                            if (status.blocked || previous?.blocked == true) {
                                resetNetworkRecoveryState()
                                if (isTrafficStallIssue(connectionIssue.value)) {
                                    clearConnectionIssue(ConnectionIssueKind.GENERAL)
                                }
                            }
                            clientTrafficStatusLog(previous, status)?.let { message ->
                                val key = "client_traffic_${status.wireValue}"
                                if (status.blocked) updateWarningLog(key, message, -1)
                                else updateLog(key, message, 20)
                            }
                            lastContext?.let(VpnWidgetProvider::updateAllWidgets)
                        }
                        return@forEachLine
                    }

                    if (
                        handleUpdateMetadataResult(lineTrim) ||
                        handleOpaqueHttpsResult(lineTrim) ||
                        handleUpdateApkResult(lineTrim) ||
                        handleDeploySafeResult(lineTrim)
                    ) {
                        return@forEachLine
                    }

                    if (lineTrim.startsWith("PEER_DNS_WAIT|")) {
                        val host = lineTrim.substringAfter('|').trim().ifBlank { "сервер" }
                        if (peerDnsWaitStartedAtMs == 0L) {
                            peerDnsWaitStartedAtMs = System.currentTimeMillis()
                        }
                        noteRecoverableNetworkIssue(
                            "Не определяется адрес сервера",
                            "DNS временно не отвечает. TARVIS ждёт восстановления сети и не завершает транспорт.",
                        )
                        setConnectionIssue(
                            "Ожидание адреса сервера",
                            "DNS временно не отвечает. Соединение продолжит запуск автоматически после восстановления сети.",
                            isError = false,
                        )
                        updateWarningLog(
                            "peer_dns_wait",
                            "[DNS] Адрес сервера $host временно не определяется; ждём восстановления сети",
                            20,
                        )
                        return@forEachLine
                    }

                    if (lineTrim.startsWith("PEER_DNS_READY|")) {
                        val host = lineTrim.split('|').getOrNull(1).orEmpty().ifBlank { "сервера" }
                        peerDnsWaitStartedAtMs = 0L
                        resetNetworkRecoveryState()
                        if (connectionIssue.value?.title == "Ожидание адреса сервера") {
                            clearConnectionIssue()
                        }
                        updateLog(
                            "peer_dns_ready",
                            "[DNS] Адрес $host снова определяется; подключение продолжается ✓",
                            20,
                            false,
                        )
                        return@forEachLine
                    }

                    parseWakeWorkerStatus(lineTrim)?.let { status ->
                        val presentRecovery = channelRecoveryPresentation.observe(status.generation)
                        if (channelRecoveryPresentation.acceptsCounters(status.generation) &&
                            !deviceSleeping && status.generation >= wakeRecoveryGeneration) {
                            val progressChanged = status.generation != wakeRecoveryGeneration ||
                                status.ready != wakeRecoveryReadyWorkers.value ||
                                status.total != wakeRecoveryTargetWorkers.value
                            wakeRecoveryGeneration = status.generation
                            wakeRecoveryReadyWorkers.value = status.ready
                            val target = maxOf(wakeRecoveryTargetWorkers.value, status.total)
                            wakeRecoveryTargetWorkers.value = target
                            channelRecoveryCause.value = channelRecoveryPresentation.cause
                            wakeRecoveryInProgress.value = presentRecovery && (target == 0 || status.ready < target)
                            if (presentRecovery && progressChanged && target > 0 && status.ready < target) {
                                val heldConnection = wakeRecoveryHeldConnection.value
                                updateLog(
                                    "wake_worker_progress",
                                    channelRecoveryProgressLog(channelRecoveryCause.value, status.ready, target, heldConnection),
                                    20,
                                    false,
                                )
                            }
                            if (
                                presentRecovery && shouldLogWakeWorkerCompletion(
                                    progressChanged = progressChanged,
                                    readyWorkers = status.ready,
                                    targetWorkers = target,
                                    generation = status.generation,
                                    completedGeneration = completedWakeRecoveryGeneration,
                                )
                            ) {
                                completedWakeRecoveryGeneration = status.generation
                                channelRecoveryPresentation.finish()
                                SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_CONFIRMED, observedSupportAttempt)
                                updateLog(
                                    "wake_worker_progress",
                                    channelRecoveryProgressLog(channelRecoveryCause.value, status.ready, target,
                                        wakeRecoveryHeldConnection.value, complete = true),
                                    20,
                                    false,
                                )
                            }
                        }
                        return@forEachLine
                    }

                    if (lineTrim.startsWith("SOCKS_READY|")) {
                        val parts = lineTrim.substringAfter("SOCKS_READY|").split('|')
                        val address = parts.firstOrNull().orEmpty()
                        proxyReadyAddress.value = address.takeIf { it.isNotBlank() }
                        proxyReadyAddresses.value = listOfNotNull(address.takeIf { it.isNotBlank() })
                        updateLog(
                            "socks_ready",
                            "[SOCKS5] Прокси готов: $address · TCP · " +
                                if (currentParams?.socksUdpEnabled == true) "UDP" else "UDP выключен",
                            2,
                            false,
                        )
                        clearConnectionIssue()
                        return@forEachLine
                    }
                    if (lineTrim.startsWith("SOCKS_ERROR|")) {
                        val reason = lineTrim.substringAfter("SOCKS_ERROR|").ifBlank { "неизвестная ошибка" }
                        proxyReadyAddress.value = null
                        proxyReadyAddresses.value = emptyList()
                        setConnectionIssue(
                            "SOCKS5 не запустился",
                            "Проверьте порт локального прокси и настройки профиля. Причина: $reason",
                        )
                        updateLog("socks_error", "[SOCKS5] $reason", 99, true)
                        stop(TunnelStopReason.CriticalError)
                        return@forEachLine
                    }
                    if (lineTrim.startsWith("HTTP_READY|")) {
                        val parts = lineTrim.substringAfter("HTTP_READY|").split('|')
                        val address = parts.firstOrNull().orEmpty()
                        proxyReadyAddress.value = address.takeIf { it.isNotBlank() }
                        proxyReadyAddresses.value = listOfNotNull(address.takeIf { it.isNotBlank() })
                        updateLog(
                            "http_ready",
                            "[HTTP] CONNECT-прокси готов: $address · TCP",
                            2,
                            false,
                        )
                        clearConnectionIssue()
                        return@forEachLine
                    }
                    if (lineTrim.startsWith("HTTP_ERROR|")) {
                        val reason = lineTrim.substringAfter("HTTP_ERROR|").ifBlank { "неизвестная ошибка" }
                        proxyReadyAddress.value = null
                        proxyReadyAddresses.value = emptyList()
                        setConnectionIssue(
                            "HTTP CONNECT не запустился",
                            "Проверьте порт, сеть и настройки аутентификации. Причина: $reason",
                        )
                        updateLog("http_error", "[HTTP] $reason", 99, true)
                        stop(TunnelStopReason.CriticalError)
                        return@forEachLine
                    }
                    if (lineTrim.contains("[ОТДАЧА]")) {
                        if (BuildConfig.TRANSPORT_DIAGNOSTICS) {
                            val text = lineTrim.substringAfter("[ОТДАЧА]").trim()
                            val channel = Regex("Канал #(\\d+)").find(text)?.groupValues?.get(1)
                            updateLog("uplink_delivery_${channel ?: "status"}", "[ОТДАЧА] $text", 20, false)
                        }
                        return@forEachLine
                    }
                    if (lineTrim.startsWith("TRANSPORT_METRIC|") || lineTrim.startsWith("TRANSPORT_ORDER|")) {
                        if (BuildConfig.TRANSPORT_DIAGNOSTICS) android.util.Log.i("WDTTTransport", lineTrim)
                        return@forEachLine
                    }
                    if (lineTrim.contains("FATAL_TRANSPORT:")) {
                        setConnectionIssue(
                            "Адаптивный транспорт недоступен",
                            "Переподключите туннель. Если ошибка повторяется, обновите сервер.",
                        )
                        updateLog("transport_error", "[ТРАНСПОРТ] Адаптивный режим не запущен", 99, true)
                        stop(TunnelStopReason.CriticalError)
                        return@forEachLine
                    }
                    if (lineTrim.startsWith("PROXY_READY|")) {
                        val parts = lineTrim.substringAfter("PROXY_READY|").split('|')
                        val readyMode = normalizeTunnelMode(parts.getOrNull(0))
                        val addresses = parts.getOrNull(1)
                            .orEmpty()
                            .split(',')
                            .map(String::trim)
                            .filter(String::isNotBlank)
                            .distinct()
                        proxyReadyAddresses.value = addresses
                        proxyReadyAddress.value = addresses.firstOrNull()
                        val protocolText = when (readyMode) {
                            TUNNEL_MODE_AUTO -> "SOCKS5 TCP + UDP · HTTP TCP"
                            TUNNEL_MODE_SOCKS5 -> if (currentParams?.socksUdpEnabled == true) {
                                "SOCKS5 TCP + UDP"
                            } else {
                                "SOCKS5 TCP"
                            }
                            else -> "HTTP CONNECT TCP"
                        }
                        updateLog(
                            "proxy_ready",
                            "[ПРОКСИ] Готов: ${addresses.joinToString(" · ")} · $protocolText",
                            2,
                            false,
                        )
                        clearConnectionIssue()
                        return@forEachLine
                    }
                    if (lineTrim.startsWith("PROXY_ERROR|")) {
                        val presentation = proxyErrorPresentation(
                            lineTrim.substringAfter("PROXY_ERROR|"),
                        )
                        proxyReadyAddress.value = presentation.readyAddress
                        proxyReadyAddresses.value = presentation.readyAddresses
                        connectionIssue.value = presentation.issue
                        updateLog("proxy_error", presentation.logMessage, 99, true)
                        stop(TunnelStopReason.CriticalError)
                        return@forEachLine
                    }

                    val vkCallsCooldownMs = vkCallsPreflightCooldownForLog(lineTrim)
                    if (vkCallsCooldownMs > 0L) {
                        lastContext?.let { context ->
                            extendVkCallsPreflightCooldown(context, vkCallsCooldownMs, now)
                        }
                    }

                    if (lineTrim.contains("[МОЩНОСТЬ] Лимит временно занят", true)) {
                        updateLog(
                            "worker_policy_wait",
                            "[МОЩНОСТЬ] Свободные потоки этого профиля временно заняты; повторяем подключение автоматически",
                            20,
                            false
                        )
                        return@forEachLine
                    }

                    if (lineTrim.contains("[МОЩНОСТЬ] Сервер остановил лишний поток", true)) {
                        updateLog(
                            "worker_policy_limit",
                            "[МОЩНОСТЬ] Лишние потоки остановлены согласно ограничению этого доступа; подключение продолжает работать",
                            20,
                            false
                        )
                        return@forEachLine
                    }

                    val isCaptchaV2FallbackStatus = lineTrim.contains("[КАПЧА] v2", true) &&
                        (
                            lineTrim.contains("fallback продолжит", true) ||
                            lineTrim.contains("getContent не принял", true) ||
                            lineTrim.contains("status not_ok", true) ||
                            lineTrim.contains("attempts exhausted", true)
                        )
                    val isCaptchaProtocolResult = lineTrim.startsWith("[STDIN] CAPTCHA_RESULT|", true)
                    val isVkCallsFallback = lineTrim.contains("[VKCalls]", true) &&
                        (
                            lineTrim.contains("preflight не сработал", true) ||
                                lineTrim.contains("временно ограничил", true) ||
                                lineTrim.contains("временно пропущен", true) ||
                                lineTrim.contains("пробуем совместимый резерв", true)
                        )
                    val isError = !isCaptchaV2FallbackStatus && !isCaptchaProtocolResult && !isVkCallsFallback && (
                        lineTrim.contains("Ошибка", true) ||
                            lineTrim.contains("error", true) ||
                            lineTrim.contains("FAIL", true) ||
                            lineTrim.contains("timeout", true) ||
                            lineTrim.contains("refused", true) ||
                            lineTrim.contains("unreachable", true) ||
                            lineTrim.contains("FATAL_AUTH", true)
                        )

                    if (lineTrim.contains("FATAL_AUTH")) {
                        val isWrapHandshakeTimeout = lineTrim.contains("DTLS timeout", true) ||
                            lineTrim.contains("WRAP_AUTH_TIMEOUT", true)
                        if (isWrapHandshakeTimeout) {
                            if (activeWorkers.value > 0) {
                                wrapAuthTimeoutCount = 0
                                updateLog(
                                    "wrap_timeout_recovered",
                                    WRAP_HANDSHAKE_RETRY_MESSAGE,
                                    20,
                                    false
                                )
                            } else {
                                wrapAuthTimeoutCount++
                                updateWarningLog(
                                    "wrap_timeout_wait",
                                    WRAP_HANDSHAKE_RETRY_MESSAGE,
                                    50
                                )
                            }
                            return@forEachLine
                        }

                        val accessExpired = isExpiredAccessAuthFailure(lineTrim)
                        trafficStatus.value = null
                        val reason = when {
                            lineTrim.contains("неверный пароль") -> "Неверный пароль подключения"
                            accessExpired -> "Срок действия пароля истёк"
                            lineTrim.contains("другому устройству") -> "Пароль привязан к другому устройству"
                            else -> "Ошибка авторизации"
                        }
                        val action = when {
                            lineTrim.contains("неверный пароль") ->
                                "Проверьте пароль в «Секретах» или вставьте актуальную wdtt:// ссылку."
                            accessExpired ->
                                "Откройте профиль, чтобы проверить срок и доступные действия."
                            lineTrim.contains("другому устройству") ->
                                (
                                    "Этот пароль уже закреплён за другим устройством. " +
                                        "Запросите отвязку или новый профиль у поставщика."
                                    )
                            else ->
                                "Проверьте пароль, ВК-хеш и состояние сервера, затем попробуйте подключиться снова."
                        }
                        setConnectionIssue(
                            reason,
                            action,
                            kind = if (accessExpired) {
                                ConnectionIssueKind.ACCESS
                            } else {
                                ConnectionIssueKind.GENERAL
                            },
                        )
                        if (accessExpired) {
                            updateLog(
                                "access_expired",
                                "[ДОСТУП] Срок действия профиля закончился. Откройте вкладку «Туннель», чтобы проверить доступные действия.",
                                20,
                                true,
                            )
                            val accessContext = lastContext
                            val accessProfile = currentParams?.profileIndex
                            if (accessContext != null && accessProfile != null) {
                                scope.launch {
                                    AccessLifecycleCoordinator.noteServerDenied(
                                        accessContext,
                                        accessProfile,
                                    )
                                }
                            }
                        }
                        handleCriticalError(
                            "\uD83D\uDD12 $reason. Воркеры остановлены.",
                            if (accessExpired) {
                                TunnelStopReason.AccessExpired
                            } else {
                                TunnelStopReason.CriticalError
                            },
                        )
                        return@forEachLine
                    }

                    if (lineTrim.contains("Ошибка Reader:", true)) {
                        if (lineTrim.contains("EOF", true) || lineTrim.contains("use of closed network connection", true)) {
                            updateLog(
                                "transport_reader_closed",
                                "[ТРАНСПОРТ] Часть каналов закрылась; воркеры переподключаются",
                                50,
                                false
                            )
                        } else {
                            noteRecoverableNetworkIssue(
                                "Канал транспорта закрылся с ошибкой",
                                "TARVIS переподключит транспорт, если связь не восстановится сама."
                            )
                            updateWarningLog(
                                "transport_reader_error",
                                "[ТРАНСПОРТ] Ошибка чтения канала: ${lineTrim.substringAfter("Ошибка Reader:").trim()}",
                                50
                            )
                        }
                        return@forEachLine
                    }

                    if (lineTrim.contains("WRAP_AUTH_TIMEOUT", true)) {
                        if (activeWorkers.value > 0) {
                            wrapAuthTimeoutCount = 0
                            updateLog(
                                "wrap_timeout_recovered",
                                WRAP_HANDSHAKE_RETRY_MESSAGE,
                                    20,
                                    false
                            )
                        } else {
                            wrapAuthTimeoutCount++
                            updateWarningLog(
                                "wrap_timeout_wait",
                                WRAP_HANDSHAKE_RETRY_MESSAGE,
                                    50
                            )
                        }
                        return@forEachLine
                    }

                    if (lineTrim.startsWith("CAPTCHA_SOLVE|")) {
                        val payload = lineTrim.substringAfter("CAPTCHA_SOLVE|")
                        val parts = payload.split("|", limit = 4)
                        when (parts.size) {
                            4 -> {
                                val requestId = parts[0]
                                val requestMode = parts[1]
                                val redirectUri = parts[2]
                                val sessionToken = parts[3]
                                scope.launch {
                                    handleCaptchaSolve(observedProcess, requestId, requestMode, redirectUri, sessionToken)
                                }
                            }
                            3 -> {
                                val requestMode = parts[0]
                                val redirectUri = parts[1]
                                val sessionToken = parts[2]
                                scope.launch {
                                    handleCaptchaSolve(observedProcess, "", requestMode, redirectUri, sessionToken)
                                }
                            }
                            2 -> {
                                val redirectUri = parts[0]
                                val sessionToken = parts[1]
                                scope.launch {
                                    handleCaptchaSolve(observedProcess, "", "selected", redirectUri, sessionToken)
                                }
                            }
                            else -> {
                                writeCaptchaResult(observedProcess, "", "error:invalid CAPTCHA_SOLVE format")
                            }
                        }
                        return@forEachLine
                    }

                    if (isError) {
                        when {
                            lineTrim.contains("Flood control", true) -> {
                                floodCount++
                                if (floodCount >= 5) {
                                    setConnectionIssue("ВК временно ограничил запросы", "Подождите 10-20 минут, затем попробуйте снова. Если повторяется часто, смените ВК-хеш или уменьшите мощность.")
                                    handleCriticalError("Flood Control (ВК ограничил ваш IP). Попробуйте позже.")
                                    return@forEachLine
                                }
                            }
                            lineTrim.contains("ip mismatch", true) -> {
                                mismatchCount++
                                if (mismatchCount >= 5) {
                                    setConnectionIssue("ВК потерял текущий IP", "Переподключите соединение. Если сеть часто меняется между Wi-Fi/LTE, попробуйте закрепиться на одной сети.")
                                    handleCriticalError("IP Mismatch (IP утерян). Попробуйте переподключиться.")
                                    return@forEachLine
                                }
                            }
                            lineTrim.contains("connection refused", true) ||
                                lineTrim.contains("timeout", true) ||
                                isHardNetworkFailure(lineTrim) -> {
                                refusedCount++
                                if (shouldDeferRepeatedTransportErrorStop(lineTrim, refusedCount)) {
                                    refusedCount = 0
                                    noteRecoverableNetworkIssue(
                                        "Сеть временно недоступна",
                                        "Транспорт получил много сетевых таймаутов. TARVIS попробует восстановить соединение автоматически; если сеть не вернётся, соединение будет безопасно остановлено позже.",
                                        hardFailure = isHardNetworkFailure(lineTrim),
                                        confirmedUserTrafficFailure = true,
                                    )
                                    updateWarningLog(
                                        "network_timeout_recovery_deferred",
                                        "[СЕТЬ] Много таймаутов транспорта; мгновенный стоп отложен, включён recovery.",
                                        80,
                                    )
                                    return@forEachLine
                                }
                            }
                            lineTrim.contains("9000") || lineTrim.contains("Call not found", true) -> {
                                currentHashErrorCount++
                                if (currentHashErrorCount >= 10) {
                                    handleHashError()
                                    return@forEachLine
                                }
                            }
                        }
                    }

                    if (lineTrim.contains("[СТАТИСТИКА]")) {
                        val rawStats = lineTrim.substringAfter("[СТАТИСТИКА]").trim()
                        val msg = sessionTraffic.accumulate(rawStats)
                        persistSessionTraffic()
                        stats.value = msg
                        lastStatsAtMs = now

                        val match = Regex("Активных:\\s*(\\d+)").find(msg)
                        if (match != null) {
                            val active = match.groupValues[1].toIntOrNull() ?: 0
                            activeWorkers.value = active
                            if (active > 0) {
                                sawActiveChannel = true
                                clearConnectionIssue(ConnectionIssueKind.VK_GUEST_AUTH_REQUIRED)
                            }
                            SupportConnectionHistory.channels(observedSupportAttempt, active)

                            val downSignature = trafficSignature(statsDownTrafficRegex, msg)
                            val upSignature = trafficSignature(statsUpTrafficRegex, msg)
                            val trafficDelta = classifyTrafficSignatureDelta(
                                previousDownstream = lastStatsDownTrafficSignature,
                                previousUpstream = lastStatsUpTrafficSignature,
                                currentDownstream = downSignature,
                                currentUpstream = upSignature,
                            )
                            val downstreamChanged = trafficDelta.downstreamChanged
                            val upstreamChanged = trafficDelta.upstreamChanged
                            val trafficChanged = trafficDelta.trafficChanged
                            if (trafficDelta.initializeBaseline) {
                                // Первая строка статистики — только исходная точка.
                                // Она не доказывает, что после пробуждения пришёл новый
                                // пакет, поэтому не обновляем liveness-время до реального
                                // изменения соответствующего счётчика.
                                lastStatsDownTrafficSignature = downSignature
                                lastStatsUpTrafficSignature = upSignature
                            } else if (trafficChanged) {
                                if (downstreamChanged) {
                                    lastStatsDownTrafficSignature = downSignature
                                    lastDownstreamTrafficChangedAtMs = now
                                }
                                if (upstreamChanged) {
                                    lastStatsUpTrafficSignature = upSignature
                                    lastUpstreamTrafficChangedAtMs = now
                                }
                                lastStagnantTrafficIssueAtMs = 0L
                            }

                            if (active > 0) {
                                if (!accessRefreshRequestedForProcess) {
                                    accessRefreshRequestedForProcess = true
                                    val accessContext = lastContext
                                    val accessProfile = currentParams?.profileIndex
                                    if (accessContext != null && accessProfile != null) {
                                        scope.launch {
                                            AccessLifecycleCoordinator.refreshAfterSuccessfulConnect(
                                                accessContext,
                                                accessProfile,
                                            )
                                        }
                                    }
                                }
                                lastActiveAtMs = now
                                wrapAuthTimeoutCount = 0

                                if (recoverableNetworkErrorAtMs > 0L &&
                                    isStatsTrafficStagnant(now) &&
                                    now - lastStagnantTrafficIssueAtMs > 60_000L
                                ) {
                                    lastStagnantTrafficIssueAtMs = now
                                    setConnectionIssue(
                                        "Трафик туннеля остановился",
                                        "Активные воркеры есть, но счётчики трафика долго не меняются. TARVIS попробует восстановить транспорт автоматически."
                                    )
                                } else if (
                                    shouldResetNetworkRecoveryFromStats(
                                        downstreamChanged = downstreamChanged,
                                        hardNetworkFailure = confirmedUserTrafficFailureAtMs > 0L,
                                        trafficChanged = trafficChanged,
                                        statsTrafficStagnant = isStatsTrafficStagnant(now),
                                    )
                                ) {
                                    resetNetworkRecoveryState()
                                    networkTransitionGraceUntilMs = 0L
                                    clearConnectionIssue()
                                }
                            }
                        }

                        updateLog("stats", "[СТАТИСТИКА] $msg", 3, false)
                        return@forEachLine
                    }

                    val workerRetry = classifyRecoverableWorkerRetry(lineTrim, activeWorkers.value)
                    val masquePresentation = classifyMasqueLog(lineTrim)
                    when {
                        masquePresentation != null -> {
                            val presentation = masquePresentation
                            if (presentation.warning) {
                                updateWarningLog(presentation.key, presentation.message, 20)
                            } else {
                                updateLog(presentation.key, presentation.message, 2, false)
                            }
                            if (presentation.startsDtls) {
                                updateLog("dtls_start", "[DTLS] Рукопожатие DTLS...", 1, false)
                            }
                            if (presentation.key == "masque_enrollment_saved") {
                                closeWarpApiSshRelay()
                            }
                        }
                        workerRetry != null -> {
                            if (activeWorkers.value <= 0) {
                                when (workerRetry.first) {
                                    "worker_turn_allocate_retry" -> noteRecoverableNetworkIssue(
                                        "TURN/UDP не отвечает",
                                        "ВК API выдал TURN-данные, но TURN Allocate не получил ответ. TARVIS попробует другие TURN-пути и повторы; если ошибка повторяется, оператор может ограничивать UDP/TURN."
                                    )
                                    "worker_dtls_retry" -> noteRecoverableNetworkIssue(
                                        "VPS не отвечает на DTLS",
                                        "TURN Allocate прошёл, но рукопожатие DTLS до сервера не завершилось. Проверьте порт сервера, доступность VPS и пароль подключения."
                                    )
                                }
                            }
                            updateWarningLog(workerRetry.first, workerRetry.second, 20)
                        }
                        lineTrim.contains("[ВОРКЕР #", true) &&
                            lineTrim.contains("Невосстановимая TURN/STUN ошибка", true) ->
                            updateWarningLog(
                                "worker_turn_stopped",
                                "[TURN] Отдельные каналы завершили попытки подключения; остальные продолжают работу",
                                50
                            )
                        lineTrim.contains("[DNS]", true) -> {
                            val text = lineTrim.substringAfter("[DNS]").trim()
                            when {
                                text.contains("Прямой DNS клиента недоступен", true) &&
                                    text.contains("системный DNS", true) -> {
                                    noteRecoverableNetworkIssue(
                                        "Прямой DNS клиента недоступен",
                                        "Оператор не ответил на прямые DNS-запросы клиента. TARVIS использует системный DNS устройства для этого запуска."
                                    )
                                    updateWarningLog(
                                        "dns_system_fallback",
                                        "[DNS] Прямой DNS клиента недоступен, используем системный DNS устройства",
                                        20
                                    )
                                }
                                isVkDnsUnavailableLog(text) -> {
                                    noteRecoverableNetworkIssue(
                                        "DNS до ВК недоступен",
                                        "Прямой DNS клиента и системный DNS устройства не ответили. Проверьте Private DNS, сеть оператора или попробуйте другую сеть."
                                    )
                                    updateWarningLog("dns_vk_unavailable", "[DNS] DNS до ВК недоступен", 99)
                                }
                                else -> updateLog("dns_status", "[DNS] $text", 2, false)
                            }
                        }
                        lineTrim.contains("[VKCalls]", true) -> {
                            val presentation = classifyVkCallsLog(lineTrim, isError)
                            if (presentation != null) {
                                if (presentation.warning) {
                                    updateWarningLog(presentation.key, presentation.message, 20)
                                } else {
                                    updateLog(presentation.key, presentation.message, 20, false)
                                }
                            }
                        }
                        lineTrim.contains("[VK Provider]", true) -> {
                            when {
                                lineTrim.contains("TURN-данные сохранены", true) -> {
                                    val lifetime = lineTrim.substringAfter("сохранены на", "").trim()
                                    updateLog(
                                        "vk_provider_cache",
                                        "[ВК] TURN-данные сохранены${lifetime.takeIf(String::isNotBlank)?.let { " на $it" }.orEmpty()}",
                                        2,
                                        false
                                    )
                                }
                                lineTrim.contains("legacy-custom", true) && lineTrim.contains("успешно", true) ->
                                    updateLog("vk_provider_custom", "[ВК] Собственный совместимый ID клиента сработал ✓", 5, false)
                                lineTrim.contains("legacy-custom", true) && lineTrim.contains("пробуем", true) ->
                                    updateLog("vk_provider_custom", "[ВК] Пробуем собственный совместимый ID клиента...", 5, false)
                                lineTrim.contains("legacy-custom", true) && lineTrim.contains("CAPTCHA_WAIT_REQUIRED", true) ->
                                    updateLog("vk_provider_custom_wait", "[КАПЧА] Собственный совместимый провайдер ждёт следующую безопасную попытку", 20, false)
                                lineTrim.contains("legacy-custom", true) && lineTrim.contains("не сработал", true) ->
                                    updateLog("vk_provider_custom_fallback", "[ВК] Собственный совместимый ID клиента не сработал — пробуем встроенный резерв", 20, false)
                                lineTrim.contains("legacy-built-in", true) && lineTrim.contains("успешно", true) ->
                                    updateLog("vk_provider_builtin", "[ВК] Встроенный совместимый ID клиента сработал ✓", 5, false)
                                lineTrim.contains("legacy-built-in", true) && lineTrim.contains("пробуем", true) ->
                                    updateLog("vk_provider_builtin", "[ВК] Пробуем встроенный совместимый ID клиента...", 5, false)
                                lineTrim.contains("legacy-built-in", true) && lineTrim.contains("CAPTCHA_WAIT_REQUIRED", true) ->
                                    updateLog("vk_provider_builtin_wait", "[КАПЧА] Встроенный совместимый провайдер ждёт следующую безопасную попытку", 20, false)
                                lineTrim.contains("legacy-built-in", true) && lineTrim.contains("не сработал", true) ->
                                    updateLog("vk_provider_builtin_fallback", "[ВК] Этот встроенный ID клиента не сработал — пробуем следующий", 20, false)
                                lineTrim.contains("modern-vkcalls", true) && lineTrim.contains("успешно", true) ->
                                    updateLog("vk_provider_modern", "[ВК] Используется современный ВКCalls ✓", 2, false)
                                lineTrim.contains("web-guest", true) && lineTrim.contains("успешно", true) ->
                                    updateLog("vk_provider_web_guest", "[ВК] Гостевой веб-протокол ВК сработал ✓", 2, false)
                                lineTrim.contains("web-guest", true) && lineTrim.contains("ANON_BLOCKED", true) -> {
                                    val detail = anonymousVkAuthIssue().action
                                    updateWarningLog("vk_web_guest_rejected", "[ВК] $detail", 50)
                                }
                                else -> updateLog("vk_provider_status", lineTrim, 20, false)
                            }
                        }
                        lineTrim.contains("[VK Auth]", true) -> {
                            when {
                                lineTrim.contains("Using cached credentials", true) ->
                                    updateLog("vk_credentials_cache", "[ВК] Используются ранее полученные TURN-данные", 2, false)
                                lineTrim.contains("Throttling", true) ->
                                    updateLog("vk_credentials_throttle", "[ВК] Безопасная пауза между запросами к ВК", 20, false)
                                lineTrim.contains("Credentials cache invalidated", true) ->
                                    updateLog("vk_credentials_refresh", "[ВК] Кеш TURN-данных сброшен — получаем новые", 5, false)
                                lineTrim.contains("Multiple auth errors", true) ->
                                    updateWarningLog(
                                        "vk_credentials_refresh_after_auth",
                                        "[ВК] TURN-данные несколько раз отклонены — получаем свежие",
                                        20
                                    )
                                lineTrim.contains("getCallPreview failed", true) ->
                                    updateLog("vk_preview_optional", "[ВК] Предпросмотр звонка недоступен, продолжаем получение TURN-данных", 20, false)
                                lineTrim.contains("Rate limit detected", true) ->
                                    updateLog("vk_legacy_rate_limit", "[ВК] Этот совместимый ID клиента временно ограничен — пробуем следующий", 20, false)
                                lineTrim.contains("Все legacy-провайдеры", true) ->
                                    updateLog("vk_legacy_retry", "[ВК] Совместимые провайдеры временно не ответили — выполняется безопасный повтор", 20, false)
                                else -> {
                                    if (isError) updateWarningLog("vk_auth_status", lineTrim, 20)
                                }
                            }
                        }
                        lineTrim.contains("Auth error", true) && lineTrim.contains("[STREAM", true) -> {
                            updateWarningLog(
                                "turn_stream_auth_retry",
                                "[TURN] Сервер отклонил старые TURN-данные — обновляем данные и повторяем подключение",
                                20
                            )
                        }
                        lineTrim.contains("[КАПЧА] AUTO:") -> {
                            var text = lineTrim.substringAfter("[КАПЧА] AUTO:").trim()
                            text = text.replace(Regex("\\s*\\([^)]+\\)\\s*"), " ").trim()

                            val isIntermediateFallback = text.contains("не завершил проверку", true)
                            val isErr = !isIntermediateFallback && (
                                text.contains("ошибка", true) ||
                                    text.contains("timeout", true) ||
                                    text.contains("не решил", true)
                                )
                            // У WebView есть собственное финальное сообщение
                            // «Капча решена». Не дублируем его строкой из Go.
                            // У встроенной Go-проверки такого Android-события нет.
                            if (text.contains("Auto WebView решил капчу", true) ||
                                text.contains("Manual WebView решил капчу", true)
                            ) {
                                return@forEachLine
                            }
                            val displayText = text
                                .replace("стадия", "этап", ignoreCase = true)
                                .replace("Auto WebView", "Авто-WebView", ignoreCase = true)
                                .replace("Manual WebView", "ручной WebView", ignoreCase = true)
                                .replace("Go v2", "встроенная проверка", ignoreCase = true)
                            val stableKey = when {
                                text.contains("старт") -> "captcha_auto_1"
                                isIntermediateFallback -> "captcha_auto_next_challenge"
                                text.contains("Go v2") && text.contains("2 попыт") -> "captcha_auto_2"
                                text.contains("WBV Auto попытка") -> "captcha_auto_3"
                                text.contains("финальная") -> "captcha_auto_4"
                                text.contains("ручной WebView") -> "captcha_auto_5"
                                text.contains("решил") || text.contains("решила") -> "captcha_auto_done"
                                else -> "captcha_auto_${text.take(18).hashCode()}"
                            }
                            if (isErr) updateWarningLog(stableKey, "[КАПЧА AUTO] $displayText", 5)
                            else updateLog(stableKey, "[КАПЧА AUTO] $displayText", 5, false)
                        }

                        lineTrim.contains("[КАПЧА] RJS:") -> {
                            var text = lineTrim.substringAfter("[КАПЧА] RJS:").trim()
                            text = text.replace(Regex("\\s*\\([^)]+\\)\\s*"), " ").trim()
                            
                            val stableKey = when {
                                text.contains("Загрузка") || text.contains("fetch") -> "captcha_rjs_1"
                                text.contains("PoW") -> "captcha_rjs_2"
                                text.contains("осматривает") || text.contains("человек") -> "captcha_rjs_3"
                                text.contains("captchaNotRobot") || text.contains("Отправка") -> "captcha_rjs_4"
                                text.contains("endSession") -> "captcha_rjs_5"
                                text.contains("решена") -> "captcha_rjs_6"
                                else -> "captcha_rjs_${text.take(15).hashCode()}"
                            }
                            updateLog(stableKey, "[КАПЧА RJS] $text", 5, false)
                        }

                        lineTrim.contains("[КАПЧА] WBV:") -> {
                            var text = lineTrim.substringAfter("[КАПЧА] WBV:").trim()
                            text = text.replace(Regex("\\s*\\([^)]+\\)\\s*"), " ").trim()
                            // Такой текст посылали старые native-клиенты после
                            // уже показанного результата WebView.
                            if (text.contains("solve succeeded", true)) return@forEachLine
                            
                            val isErr = text.contains("Ошибка")
                            val stableKey = when {
                                text.contains("Запрос") -> "captcha_wv_step_2"
                                text.contains("Токен") -> "captcha_wv_step_5"
                                isErr -> "captcha_wv_err"
                                else -> "captcha_wv_go_other"
                            }
                            if (isErr) updateWarningLog(stableKey, "[КАПЧА WBV] $text", 5)
                            else updateLog(stableKey, "[КАПЧА WBV] $text", 5, false)
                        }

                        lineTrim.contains("Старт") || lineTrim.contains("Ожидайте") ->
                            updateLog("creds_start", "[ВК] Получение учетных данных...", 2, false)
                        lineTrim.contains("Креды получены") ->
                            updateLog("creds_lifetime", lineTrim, 2, false)
                        lineTrim.contains("Креды OK") || lineTrim.contains("Первые креды") ->
                            updateLog("creds_ok", "[ВК] Учетные данные проверены ✓", 2, false)
                        isVkSmartCaptchaStartLog(lineTrim) ->
                            updateLog("captcha_start", "[КАПЧА] Решение капчи...", 5, false)
                        lineTrim.contains("Smart Captcha решена") ->
                            updateLog("captcha_done", "[КАПЧА] Капча решена ✓", 5, false)
                        lineTrim.contains("капча не решена") ||
                            lineTrim.contains("не решил капчу") ||
                            lineTrim.contains("ошибка решения капчи") ->
                            updateWarningLog("captcha_failed", "[КАПЧА] Текущий способ не решил капчу, пробуем следующий", 5)
                        lineTrim.contains("Timed out waiting for", true) && lineTrim.contains("ms", true) ->
                            updateLog("captcha_auto_timeout", "[КАПЧА] Авто-WebView не успел, используется следующий способ", 5, false)
                        lineTrim.contains("CAPTCHA_WAIT_REQUIRED", true) && activeWorkers.value > 0 ->
                            updateLog("captcha_group_retry", "[КАПЧА] Дополнительная группа повторит получение credentials позже", 20, false)
                        lineTrim.contains("Креды пока не получены", true) ->
                            updateLog("creds_group_retry", "[ВК] Дополнительная группа ждёт повторного получения credentials", 20, false)
                        lineTrim.contains("[WRAP]") -> {
                            val text = lineTrim.substringAfter("[WRAP]").trim()
                            updateLog("wrap_status", "[WRAP] $text", 1, false)
                        }
                        lineTrim.contains("[TURN]") -> {
                            val text = lineTrim.substringAfter("[TURN]").trim()
                            when {
                                text.contains("Креды уже заменены", true) ->
                                    updateLog(
                                        "turn_creds_current",
                                        "[TURN] Используем уже обновлённые данные без повторного запроса к ВК",
                                        5,
                                        false
                                    )
                                text.contains("Креды обновлены", true) ->
                                    updateLog("turn_creds_refreshed", "[TURN] Креды обновлены, продолжаем подключение", 2, false)
                                text.contains("Креды уже обновлялись", true) ->
                                    updateLog("turn_creds_wait", "[TURN] Ждём перед повторным обновлением кредов", 2, false)
                                text.contains("временно ограничил новые allocation", true) ->
                                    updateWarningLog(
                                        "turn_capacity_retry",
                                        "[TURN] Узел временно ограничил новые каналы; повторяем без обновления данных ВК",
                                        20
                                    )
                                text.contains("неполный ответ", true) ->
                                    updateWarningLog("turn_allocate_retry", "[TURN] Неполный Allocate-ответ, обновляем данные и повторяем", 20)
                                text.contains("Ошибка allocation/кредов", true) ->
                                    updateWarningLog("turn_allocate_retry", "[TURN] Allocate не выполнен, обновляем данные и повторяем", 20)
                                text.contains("Не удалось", true) || text.contains("failed", true) ->
                                    updateWarningLog("turn_refresh_failed", "[TURN] Не удалось обновить данные с этой попытки; повторяем", 80)
                                else ->
                                    updateLog("turn_status", "[TURN] $text", 2, false)
                            }
                        }
                        lineTrim.contains("[HEALTH]") -> {
                            val text = lineTrim.substringAfter("[HEALTH]").trim()
                            if (text.contains("сервер ответил на keepalive", true)) {
                                lastKeepaliveResponseAtMs = now
                                lastServerResponseAtMs = now
                            } else if (text.contains("сервер ответил на запрос конфигурации", true)) {
                                lastConfigResponseAtMs = now
                                lastServerResponseAtMs = now
                            } else if (text.contains("сервер ответил пакетом WireGuard", true)) {
                                lastServerResponseAtMs = now
                            } else if (isTransportHealthRecovery(text)) {
                                resetNetworkRecoveryState()
                                clearConnectionIssue(ConnectionIssueKind.GENERAL)
                                updateLog(
                                    "transport_health_recovered",
                                    "[СВЯЗЬ] Ответы на пользовательский трафик снова поступают ✓",
                                    20,
                                    false,
                                )
                            } else {
                                val seconds = trailingSeconds(text)
                                val userTrafficStalled = text.contains("пользовательский трафик", true)
                                if (userTrafficStalled &&
                                    !shouldEscalateUserTrafficStall(activeMode.value)
                                ) {
                                    // Совместимость с нативными клиентами, собранными до
                                    // разделения health-политик: молчащий SOCKS-поток не
                                    // должен создавать красную ошибку всего прокси.
                                    updateLog(
                                        "socks_flow_no_response",
                                        "[SOCKS5] Один запрос не получил ответ" +
                                            (seconds?.let { " за $it сек" } ?: "") +
                                            "; прокси продолжает работу",
                                        10,
                                        false,
                                    )
                                } else {
                                    noteRecoverableNetworkIssue(
                                        if (userTrafficStalled) "Нет ответа на пользовательский трафик" else "Транспорт потерял ответ сервера",
                                        if (userTrafficStalled) {
                                            "Трафик уже передан в соединение, но сервер не ответил. TARVIS восстановит транспорт или безопасно остановит соединение."
                                        } else {
                                            "Keepalive от сервера не пришёл. TARVIS перезапустит транспорт, если связь не восстановится сама."
                                        },
                                        // Нативный клиент уже выдержал собственный таймаут
                                        // неотвеченного пользовательского трафика. Keepalive
                                        // сюда не попадает, поэтому второй минутный порог
                                        // только откладывал восстановление реального зависания.
                                        hardFailure = isConfirmedUserTrafficFailure(userTrafficStalled),
                                        confirmedUserTrafficFailure = userTrafficStalled,
                                    )
                                    updateWarningLog(
                                        if (userTrafficStalled) "transport_health_user_traffic" else "transport_health_keepalive",
                                        if (userTrafficStalled) {
                                            "[СВЯЗЬ] Трафик передан, ответа сервера нет${seconds?.let { " $it сек" } ?: ""}. Восстанавливаем транспорт"
                                        } else {
                                            "[СВЯЗЬ] Сервер не отвечает на keepalive${seconds?.let { " $it сек" } ?: ""}. Переподключаем канал"
                                        },
                                        50
                                    )
                                }
                            }
                        }
                        lineTrim.contains("Relay:") ->
                            updateLog("dtls_start", "[DTLS] Рукопожатие DTLS...", 1, false)
                        lineTrim.contains("DTLS ОК") ->
                            updateLog("dtls_ok", "[DTLS] Соединение установлено ✓", 1, false)
                        lineTrim.contains("Активна ✓") ->
                            updateLog("ready", "[READY] Туннель готов к работе ✓", 2, false)
                        lineTrim.contains("Ошибка конфига", true) &&
                            lineTrim.contains("чтение ответа конфига", true) &&
                            (lineTrim.contains("timeout", true) || lineTrim.contains("context deadline exceeded", true)) ->
                            updateWarningLog(
                                "worker_config_timeout_active",
                                if (activeWorkers.value > 0) {
                                    "[ПОТОК] Один канал не получил конфигурацию вовремя; активных=${activeWorkers.value}, работа продолжается"
                                } else {
                                    "[ПОТОК] Один канал не получил конфигурацию вовремя; пробуем через другие каналы"
                                },
                                3
                            )
                        
                        isError -> {
                            val errorKey = when {
                                isHardNetworkFailure(lineTrim) -> "err_hard_network"
                                isLocalDnsRefused(lineTrim) -> "err_local_dns_refused"
                                lineTrim.contains("lookup ", true) &&
                                    (
                                        lineTrim.contains("login.vk.ru", true) ||
                                            lineTrim.contains("api.vk.ru", true) ||
                                            lineTrim.contains("api.vk.me", true) ||
                                            lineTrim.contains("calls.okcdn.ru", true)
                                        ) -> "err_vk_dns"
                                lineTrim.contains("VK HTTPS", true) -> "err_vk_https"
                                lineTrim.contains("connection refused") -> "err_conn_refused"
                                lineTrim.contains("timeout") -> "err_timeout"
                                lineTrim.contains("кредов") -> "err_creds"
                                lineTrim.contains("DTLS") -> "err_dtls"
                                else -> "general_error_" + lineTrim.take(15).hashCode()
                            }
                            val failedVkHost = listOf("login.vk.ru", "api.vk.ru", "api.vk.me", "calls.okcdn.ru")
                                .firstOrNull { lineTrim.contains(it, true) }
                            val errorMessage = if (errorKey == "err_vk_dns") {
                                "[СЕТЬ] DNS до ВК недоступен: ${failedVkHost ?: "VK/OK"}"
                            } else if (errorKey == "err_vk_https") {
                                "[ВК] HTTPS до ВК/OK не отвечает"
                            } else {
                                lineTrim
                            }
                            if (errorKey == "err_hard_network") {
                                noteRecoverableNetworkIssue(
                                    "Сеть телефона недоступна для транспорта",
                                    "TARVIS попробует быстро восстановить транспорт. Если связь не вернётся, соединение будет безопасно остановлено.",
                                    hardFailure = true
                                )
                            } else if (errorKey == "err_local_dns_refused") {
                                noteRecoverableNetworkIssue(
                                    "DNS телефона не отвечает",
                                    "Локальный DNS вернул отказ. TARVIS попробует быстро восстановить транспорт, затем безопасно остановит соединение, если интернет не вернётся.",
                                    hardFailure = true
                                )
                            } else if (errorKey == "err_vk_dns") {
                                noteRecoverableNetworkIssue(
                                    "DNS до ВК недоступен",
                                    "TARVIS попробует восстановить транспорт автоматически. Если не восстановится, проверьте обычный интернет и DNS на устройстве."
                                )
                            } else if (errorKey == "err_vk_https") {
                                noteRecoverableNetworkIssue(
                                    "HTTPS до ВК/OK не отвечает",
                                    "DNS сработал, но HTTPS-запрос к ВК/OK не завершился. TARVIS попробует восстановить транспорт; если повторяется, проверьте ограничения сети оператора."
                                )
                            } else if (errorKey == "err_timeout" || errorKey == "err_conn_refused") {
                                noteRecoverableNetworkIssue(
                                    "Транспорт не отвечает",
                                    "TARVIS попробует переподключиться. Если ошибка повторяется, проверьте сеть, ВК-хеш и доступность UDP-порта сервера."
                                )
                            }
                            val recoverableError = errorKey in setOf(
                                "err_hard_network",
                                "err_local_dns_refused",
                                "err_vk_dns",
                                "err_vk_https",
                                "err_conn_refused",
                                "err_timeout",
                                "err_creds"
                            ) || (errorKey == "err_dtls" && activeWorkers.value > 0)
                            if (recoverableError) {
                                updateWarningLog(errorKey, errorMessage, 99)
                            } else {
                                updateLog(errorKey, errorMessage, 99, true)
                            }
                        }
                    }

                    if (line.contains("╔") && line.contains("WireGuard")) {
                        collectingConfig = true
                        configBuilder.clear()
                        return@forEachLine
                    } else if (collectingConfig) {
                        if (line.contains("╚")) {
                            collectingConfig = false
                            val configStr = configBuilder.toString().trim()
                            config.value = configStr
                            
                            scope.launch(Dispatchers.Main) {
                                try {
                                    wgHelper?.startTunnel(configStr)
                                } catch (e: Exception) {
                                    val message = e.readableMessage()
                                    updateLog("vpn_start_error", "Ошибка запуска VPN: $message", 99, true)
                                    setConnectionIssue("WireGuard не запустился", "Проверьте VPN-разрешение Android и попробуйте снова. Причина: $message")
                                }
                            }
                        } else if (line.contains("║")) {
                            val content = line.replace("║", "").trim()
                            if (content.isNotEmpty()) {
                                configBuilder.appendLine(content)
                            }
                        }
                        return@forEachLine
                    }
                }
            } catch (e: Exception) {
                if (shouldReportProcessReaderFailure(isActive, process === observedProcess)) {
                    val message = localizedProcessReaderFailure(e.readableMessage())
                    updateLog("sys_error", "Системная ошибка чтения транспорта: $message", -1, true)
                    setConnectionIssue("Системная ошибка туннеля", "Попробуйте подключиться снова. Причина: $message")
                }
            } finally {
                // stdout can close just before the OS publishes process exit.
                // Wait only for this terminal guest refusal, never during a
                // planned restart or after a previously working connection.
                if (guestAccessRejected && !sawActiveChannel && isActive &&
                    process === observedProcess && supportExpectedNativeExit !== observedProcess &&
                    observedProcess.isAlive
                ) {
                    runCatching { observedProcess.waitFor(250L, java.util.concurrent.TimeUnit.MILLISECONDS) }
                }
                if (process === observedProcess && !observedProcess.isAlive) {
                    val exitedParams = currentParams
                    val stopAfterExit = shouldStopAfterUnexpectedNativeExit(
                        readerJobActive = isActive,
                        observedProcessIsCurrent = process === observedProcess,
                        expectedExit = supportExpectedNativeExit === observedProcess,
                        hasConnectionParams = exitedParams != null,
                        guestRejectionBeforeConnect = guestAccessRejected && !sawActiveChannel,
                    )
                    SupportConnectionHistory.event(SupportHistoryEvent.NATIVE_EXIT, observedSupportAttempt)
                    if (supportExpectedNativeExit !== observedProcess) {
                        noteSupportProblem(SupportAttemptReason.NATIVE_EXIT, observedSupportAttempt)
                        SupportConnectionHistory.end(observedSupportAttempt, SupportAttemptReason.NATIVE_EXIT, failed = true)
                    }
                    process = null
                    failPendingUpdateMetadataRequests()
                    failPendingOpaqueHttpsRequests("Соединение TARVIS остановлено")
                    failPendingUpdateApkRequests()
                    failPendingDeploySafeRequests("Соединение TARVIS остановлено")
                    if (currentParams == null) {
                        running.value = false
                    } else if (stopAfterExit) {
                        if (connectionIssue.value == null) {
                            setConnectionIssue(
                                "Транспорт остановлен",
                                "Нативный клиент завершился. Проверьте результаты проверки ВК-хешей и журнал подключения.",
                            )
                        }
                        updateWarningLog("native_unexpected_exit", "[СТОП] Транспорт завершился; подключение остановлено. Проверьте ВК-хеши и журнал.", 99)
                        stop(TunnelStopReason.CriticalError) {
                            process == null && currentParams === exitedParams
                        }
                    }
                }
            }
        }
    }

    private fun handleCriticalError(
        message: String,
        stopReason: TunnelStopReason = TunnelStopReason.CriticalError,
    ) {
        if (connectionIssue.value == null) {
            setConnectionIssue("Подключение остановлено", "$message Проверьте настройки и попробуйте снова.")
        }
        updateLog("circuit_breaker", "[СТОП] $message", -1, true)
        stop(stopReason)
    }

    private fun handleHashError() {
        val params = currentParams ?: return
        val context = lastContext ?: return

        currentHashErrorCount = 0
        forceRegenerateUA = true

        if (params.secondaryVkHash.isNotEmpty() && activeHashIndex == 0) {
            updateWarningLog("hash_switch", "Основной ВК-хеш недоступен, переключаемся на запасной", 50)
            activeHashIndex = 1
            stopOnlyProcess()
            start(context, params, isSwitching = true)
        } else {
            val msg = if (activeHashIndex == 1) "Запасной ВК-хеш тоже недоступен. Подключение остановлено." else "ВК-хеш недоступен, запасного нет. Подключение остановлено."
            setConnectionIssue("ВК-звонок недоступен", "ВК не разрешил присоединиться по сохранённой ссылке. Повторите подключение позже или проверьте ВК-хеши.")
            handleCriticalError(msg)
        }
    }

    @Synchronized
    fun noteUnderlyingNetworkAvailabilityChanged(available: Boolean, recovered: Boolean = false) {
        if (!running.value || transition.value == TunnelTransition.STOPPING) return
        val wasOffline = connectionRecoveryOffline
        val offline = !available
        if (wasOffline != offline || recovered) {
            channelRecoveryPresentation.networkChanged(if (available) ChannelRecoveryCause.NETWORK_RETURNED
                else ChannelRecoveryCause.NETWORK_UNAVAILABLE)
            channelRecoveryCause.value = channelRecoveryPresentation.cause
            underlyingNetworkAvailabilityGeneration++
            SupportConnectionHistory.event(if (available) SupportHistoryEvent.NETWORK_RETURNED else SupportHistoryEvent.NETWORK_LOST_OR_SUSPENDED)
        }
        connectionRecoveryOffline = offline
        if (!available) {
            if (!wasOffline) sendTransportLifecycleCommand("CONNECTION_OFFLINE")
        } else if (wasOffline || recovered) {
            connectionRecoveryPaused = false
            sendTransportLifecycleCommand(if (recovered) "CONNECTION_RECOVERED" else "CONNECTION_ONLINE")
        }
    }

    private fun startConnectionMonitor(context: Context, params: TunnelParams, teamsMode: Boolean) {
        connectionRecoveryJob?.cancel()
        val observedProcess = process ?: return
        val (firstHost, secondHost) = connectionReachabilityHosts(teamsMode)
        connectionRecoveryJob = scope.launch(Dispatchers.IO) {
            var reachability = ConnectionReachability()
            var lastCheck = 0L
            var baselineChecked = false
            while (isActive && process === observedProcess && observedProcess.isAlive) {
                updateDeviceSleepTransportPolicy()
                val availabilityGeneration = underlyingNetworkAvailabilityGeneration
                val key = ConnectionNetwork.cacheKey(context, params)
                if (key != connectionRecoveryNetwork.second) {
                    connectionRecoveryNetwork = (connectionRecoveryNetwork.first + 1L) to key
                    reachability = ConnectionReachability()
                    baselineChecked = false
                    connectionRecoveryPaused = false
                    connectionRecoveryBudget.reset()
                    sendTransportLifecycleCommand("CONNECTION_NETWORK")
                }
                val network = ConnectionNetwork.underlying(context)
                var offline = network == null
                val now = System.currentTimeMillis()
                if (network != null && (!deviceSleeping || holdConnectionDuringSleep ||
                        screenOffStartupRecoveryActive(screenOffStartupRecoveryUntilMs, now)) &&
                    (!baselineChecked || activeWorkers.value == 0) && now - lastCheck >= 30_000L
                ) {
                    lastCheck = now
                    val first = ConnectionNetwork.reachable(network, firstHost)
                    val second = ConnectionNetwork.reachable(network, secondHost)
                    if (process !== observedProcess || key != ConnectionNetwork.cacheKey(context, params) ||
                        availabilityGeneration != underlyingNetworkAvailabilityGeneration
                    ) continue
                    baselineChecked = true
                    offline = reachability.observe(first, second)
                } else if (network != null) {
                    offline = connectionRecoveryOffline && activeWorkers.value == 0
                }
                if (key != ConnectionNetwork.cacheKey(context, params) ||
                    availabilityGeneration != underlyingNetworkAvailabilityGeneration
                ) continue
                synchronized(this@TunnelManager) {
                    if (process === observedProcess && key == ConnectionNetwork.cacheKey(context, params) &&
                        availabilityGeneration == underlyingNetworkAvailabilityGeneration &&
                        offline != connectionRecoveryOffline
                    ) {
                        underlyingNetworkAvailabilityGeneration++
                        connectionRecoveryOffline = offline
                        channelRecoveryPresentation.networkChanged(if (offline) ChannelRecoveryCause.NETWORK_UNAVAILABLE
                            else ChannelRecoveryCause.NETWORK_RETURNED)
                        channelRecoveryCause.value = channelRecoveryPresentation.cause
                        sendTransportLifecycleCommand(if (offline) "CONNECTION_OFFLINE" else "CONNECTION_ONLINE")
                        if (offline) {
                            setConnectionIssue("Ожидание сети", "Новые попытки приостановлены: базовое соединение недоступно. Проверка продолжится автоматически.")
                        }
                    }
                }
                delay(5_000)
            }
        }
    }

    private fun startWatchdog(context: Context, params: TunnelParams) {
        watchdogJob?.cancel()
        watchdogJob = scope.launch {
            var zeroWorkersSince = 0L
            var processDeadSince = 0L
            val powerManager = context.getSystemService(Context.POWER_SERVICE) as? android.os.PowerManager
            delay(10_000)
            while (isActive && running.value) {
                if (
                    !shouldObserveTunnelHealth(
                        deviceInteractive = powerManager?.isInteractive != false,
                        wakeRecoveryGraceActive = isWakeRecoveryGraceActive(),
                        holdConnection = deviceSleeping && holdConnectionDuringSleep,
                    )
                ) {
                    // Сон и первые секунды после пробуждения не входят в длительность
                    // неисправности. Иначе старый таймер срабатывает сразу при включении
                    // экрана и без необходимости перезапускает транспорт.
                    zeroWorkersSince = 0L
                    processDeadSince = 0L
                    delay(10_000)
                    continue
                }
                val proc = process
                if (proc == null || !proc.isAlive) {
                    val now = System.currentTimeMillis()
                    if (processDeadSince == 0L) {
                        processDeadSince = now
                    }
                    if (isNetworkTransitionGraceActive() || isCaptchaInProgress()) {
                        delay(10_000)
                        continue
                    }
                    if (now - processDeadSince < 60_000L) {
                        delay(10_000)
                        continue
                    }
                    forceRegenerateUA = true
                    if (restartTransport(
                            reason = "[WATCHDOG] Процесс транспорта остановился. Мягкий перезапуск...",
                            minIntervalMs = 2 * 60_000L
                        )
                    ) {
                        return@launch
                    }
                } else {
                    processDeadSince = 0L
                }

                if (proc?.isAlive == true) {
                    delay(5_000)
                    continue
                }
                val workers = activeWorkers.value
                if (workers <= 0) {
                    if (zeroWorkersSince == 0L) {
                        zeroWorkersSince = System.currentTimeMillis()
                    } else if (
                        wrapAuthTimeoutCount >= 3 &&
                        processStartedAtMs > 0L &&
                        System.currentTimeMillis() - processStartedAtMs > 30_000 &&
                        lastActiveAtMs == 0L &&
                        !isCaptchaInProgress()
                    ) {
                        val wrapStopMessage =
                            wrapHandshakeTerminalMessage(currentParams?.rtNetwork == true)
                        handleCriticalError(wrapStopMessage)
                        return@launch
                    } else if (
                        System.currentTimeMillis() - zeroWorkersSince > (if (AMNEZIA_STYLE_RECOVERY) STABLE_ZERO_WORKERS_GRACE_MS else 3 * 60_000L) &&
                        !isCaptchaInProgress()
                    ) {
                        if (isNetworkTransitionGraceActive()) {
                            delay(10_000)
                            continue
                        }
                        forceRegenerateUA = true
                        if (restartTransport(
                                reason = if (AMNEZIA_STYLE_RECOVERY) {
                                    "[WATCHDOG] Долго нет рабочих потоков. Одна мягкая попытка восстановления транспорта..."
                                } else {
                                    "[WATCHDOG] Нет рабочих потоков после ожидания сети. Мягкий перезапуск транспорта..."
                                },
                                minIntervalMs = if (AMNEZIA_STYLE_RECOVERY) STABLE_RECOVERY_RETRY_MS else 2 * 60_000L
                            )
                        ) {
                            return@launch
                        }
                        zeroWorkersSince = System.currentTimeMillis()
                    }
                } else {
                    zeroWorkersSince = 0L
                }

                delay(5_000)
            }
        }
    }

    @Synchronized
    fun restartTransport(
        reason: String = "[СЕТЬ] Мягкий перезапуск транспорта...",
        minIntervalMs: Long = 20_000L,
        force: Boolean = false,
        resetNetworkRecovery: Boolean = false,
        continueRestart: ((restartStarted: Boolean) -> Boolean)? = null,
    ): Boolean {
        if (continueRestart?.invoke(false) == false) return false
        val params = currentParams ?: return false
        val context = lastContext ?: return false
        if (transition.value == TunnelTransition.STOPPING) return false
        run {
            val key = ConnectionNetwork.cacheKey(context, params)
            if (key != recoveryNetworkKey) {
                recoveryNetworkKey = key
                connectionRecoveryBudget.reset()
                connectionRecoveryPaused = false
                connectionRecoveryOffline = key == null
            }
            if (connectionRecoveryOffline || (connectionRecoveryPaused && !force)) return false
        }
        if (isCaptchaInProgress() || (activeMode.value == TUNNEL_MODE_VPN && vpnSlotYieldRequested.value)) return false
        val now = System.currentTimeMillis()
        if (!connectionRecoveryBudget.canRestart(now, minIntervalMs, force)) {
            updateLog(
                "network_restart_wait",
                "[СЕТЬ] Перезапуск отложен: ждём стабилизации сети, чтобы не плодить попытки подключения к ВК.",
                50,
                false,
            )
            return false
        }
        if (resetNetworkRecovery) {
            // Wake rescue is already the decision taken for the previous
            // transport generation. Its delayed health lines must not trigger
            // a second full-process restart as soon as the new generation starts.
            resetNetworkRecoveryState()
        }
        lastSoftRestartAtMs = now
        connectionRecoveryBudget.noteRestart(now, process)
        softRestartCount++
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_STARTED)
        SupportConnectionHistory.end(supportAttemptId, SupportAttemptReason.RESTART)
        updateLog("network_restart", reason, 50, false)
        activeWorkers.value = 0
        resetStatsLivenessState()
        noteSessionTransportRestart()
        val restartDelayMs = transportRecoveryPolicy(
            params.configFirstStart
        ).processRestartDelayMs
        scope.launch {
            if (continueRestart?.invoke(false) == false) return@launch
            killProcess()
            delay(restartDelayMs)
            if (currentParams === params && running.value && continueRestart?.invoke(true) != false) {
                start(context, params, isSwitching = true,
                    continueStart = continueRestart?.let { guard -> { guard(true) } })
            }
        }
        return true
    }

    internal fun applyUpdatedProfileConfiguration(
        context: Context,
        params: TunnelParams,
        restartTransport: Boolean,
    ): TunnelProfileRuntimeApplyResult {
        val previous = currentParams ?: return TunnelProfileRuntimeApplyResult.INACTIVE
        if (!running.value || previous.profileIndex != params.profileIndex) {
            return TunnelProfileRuntimeApplyResult.INACTIVE
        }
        if (!tunnelProfileRuntimeConfigurationChanged(previous, params)) {
            return TunnelProfileRuntimeApplyResult.UNCHANGED
        }

        val appContext = context.applicationContext
        currentParams = params
        lastContext = appContext
        activeHashIndex = 0
        currentHashErrorCount = 0
        wrapAuthTimeoutCount = 0
        currentCaptchaMode = params.captchaMode
        currentCaptchaSolveMethod = params.captchaSolveMethod
        accessRefreshRequestedForProcess = false
        resetNetworkRecoveryState()
        resetStatsLivenessState()
        clearConnectionIssue(ConnectionIssueKind.GENERAL)
        activeWorkers.value = 0

        if (!restartTransport) {
            updateLog(
                "profile_runtime_update_pending",
                "[ПРОФИЛЬ] Новые параметры сохранены и будут применены при возобновлении VPN.",
                20,
                false,
            )
            return TunnelProfileRuntimeApplyResult.STORED_FOR_RESUME
        }

        updateLog(
            "profile_runtime_update",
            "[ПРОФИЛЬ] Параметры активного подключения обновлены. Мягко переподключаю транспорт.",
            20,
            false,
        )
        scope.launch {
            startStopMutex.lock()
            try {
                if (currentParams !== params || !running.value) return@launch
                noteSessionTransportRestart()
                killProcess()
                delay(250L)
            } finally {
                startStopMutex.unlock()
            }
            if (currentParams === params && running.value) {
                start(appContext, params, isSwitching = true, preserveLogs = true)
            }
        }
        return TunnelProfileRuntimeApplyResult.RESTARTED
    }

    internal fun noteUnderlyingNetworkChanged(
        reason: String,
        graceMs: Long = RECOVERABLE_NETWORK_GRACE_MS,
        replaceGrace: Boolean = true,
        event: ChannelRecoveryCause = ChannelRecoveryCause.NETWORK_CHANGE,
    ) {
        if (!running.value) return
        val now = System.currentTimeMillis()
        lastUnderlyingNetworkChangeAtMs = now
        if (event != ChannelRecoveryCause.UNKNOWN) {
            channelRecoveryPresentation.networkChanged(event)
            channelRecoveryCause.value = channelRecoveryPresentation.cause
        }
        SupportConnectionHistory.event(if (event == ChannelRecoveryCause.UNKNOWN)
            SupportHistoryEvent.NETWORK_CONFIRMED else SupportHistoryEvent.NETWORK_CHANGED)
        networkTransitionGraceUntilMs = if (replaceGrace) {
            now + graceMs
        } else {
            maxOf(networkTransitionGraceUntilMs, now + graceMs)
        }
        if (recoveryAttempts == 0 && hardNetworkErrorAtMs == 0L) {
            recoverableNetworkErrorAtMs = 0L
            val issueTitle = connectionIssue.value?.title
            if (issueTitle == "DNS до ВК недоступен" ||
                issueTitle == "Транспорт не отвечает" ||
                issueTitle == "Туннель не подаёт признаков жизни"
            ) {
                clearConnectionIssue()
            }
        }
        updateLog(
            "network_transition",
            "[СЕТЬ] $reason. Ждём стабилизации сети без перезапуска VPN.",
            50,
            false
        )
    }

    fun isNetworkTransitionGraceActive(now: Long = System.currentTimeMillis()): Boolean =
        now < networkTransitionGraceUntilMs

    fun isWakeRecoveryGraceActive(now: Long = System.currentTimeMillis()): Boolean =
        now < wakeRecoveryGraceUntilMs

    @Synchronized
    private fun updateDeviceSleepTransportPolicy(force: Boolean = false) {
        if (!deviceSleeping || !running.value || transition.value == TunnelTransition.STOPPING) return
        val command = deviceSleepTransportCommand(
            holdConnectionDuringSleep,
            screenOffStartupRecoveryActive(screenOffStartupRecoveryUntilMs, System.currentTimeMillis()),
        )
        if (force || command != lastSleepTransportCommand) {
            sendTransportLifecycleCommand(command)
            lastSleepTransportCommand = command
        }
    }

    fun noteScreenOffTransportResumeStarted(nowMs: Long = System.currentTimeMillis()) {
        if (!deviceSleeping) return
        // A timer/user resume must bootstrap before balanced sleep suppresses
        // discovery again. This does not turn balanced mode into permanent HOLD.
        screenOffStartupRecoveryUntilMs = nowMs + 2 * 60_000L
        updateDeviceSleepTransportPolicy()
    }

    fun noteDeviceSleepStarted(heldConnection: Boolean = false) {
        val wasSleeping = deviceSleeping
        if (!wasSleeping) SupportConnectionHistory.event(SupportHistoryEvent.SCREEN_OFF)
        deviceSleeping = true
        channelRecoveryPresentation.finish()
        holdConnectionDuringSleep = heldConnection
        // Ошибки, возникшие до или во время сна, нельзя переносить в решение о
        // восстановлении после пробуждения: сеть и вывод статистики в этот период
        // могут штатно приостанавливаться Android.
        wakeRecoveryGraceUntilMs = 0L
        wakeRecoveryInProgress.value = false
        wakeRecoveryReadyWorkers.value = 0
        wakeRecoveryTargetWorkers.value = 0
        wakeRecoveryHeldConnection.value = false
        if (!running.value) return
        updateDeviceSleepTransportPolicy(force = !wasSleeping)
    }

    fun noteDeviceWakeStarted(
        now: Long = System.currentTimeMillis(),
        heldConnection: Boolean = false,
    ) {
        val observedScreenWake = deviceSleeping
        if (observedScreenWake) SupportConnectionHistory.event(SupportHistoryEvent.SCREEN_ON)
        deviceSleeping = false
        screenOffStartupRecoveryUntilMs = 0L
        lastSleepTransportCommand = null
        holdConnectionDuringSleep = heldConnection
        connectionRecoveryPaused = false
        if (!running.value) return
        if (observedScreenWake) channelRecoveryPresentation.screenWake()
        channelRecoveryCause.value = channelRecoveryPresentation.cause
        // Запоминаем границу до команды native-процессу: быстрый pong может
        // прийти раньше, чем TunnelService успеет создать rescue-задачу.
        lastDeviceWakeStartedAtMs = now
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_STARTED)
        wakeRecoveryGeneration = 0L
        completedWakeRecoveryGeneration = 0L
        wakeRecoveryReadyWorkers.value = 0
        wakeRecoveryTargetWorkers.value = currentParams?.let { params ->
            normalizeTunnelWorkerCount(
                requested = params.workersPerHash,
                profileMaxWorkers = params.profileMaxWorkers,
            )
        } ?: activeWorkers.value.coerceAtLeast(0)
        wakeRecoveryHeldConnection.value = heldConnection
        wakeRecoveryInProgress.value = observedScreenWake
        resetNetworkRecoveryState()
        sendTransportLifecycleCommand("DEVICE_WAKE")
        wakeRecoveryGraceUntilMs = now + WAKE_RECOVERY_GRACE_MS
        networkTransitionGraceUntilMs = maxOf(networkTransitionGraceUntilMs, wakeRecoveryGraceUntilMs)
        updateLog(
            "wake_stabilization",
            if (heldConnection) {
                "[СОН] Экран включён; подтверждаем удержанное соединение по каждому каналу без перезапуска VPN."
            } else {
                "[СОН] Экран включён; проверяем каналы отдельно и даём текущему соединению восстановиться без полного перезапуска."
            },
            20,
            false,
        )
        wakeRecoveryTargetWorkers.value.takeIf { it > 0 }?.let { target ->
            updateLog(
                "wake_worker_progress",
                if (heldConnection) {
                    "[СОН] Проверяем $target каналов удержанного соединения; до ответов сервера они не считаются потерянными."
                } else {
                    "[СОН] Проверяем $target каналов после сна; до ответов сервера они не считаются потерянными."
                },
                20,
                false,
            )
        }
    }

    fun wakeRecoveryReferenceAt(now: Long = System.currentTimeMillis()): Long =
        wakeRecoveryReferenceAt(
            lastDeviceWakeAtMs = lastDeviceWakeStartedAtMs,
            nowMs = now,
            maxAgeMs = WAKE_RECOVERY_GRACE_MS,
        )

    fun connectionIssueTitleForNotification(now: Long = System.currentTimeMillis()): String? {
        if (running.value) trafficStatus.value?.issue?.let { return it.title }
        val issue = connectionIssue.value ?: return null
        if (!running.value) return null
        val firstGraceMs = if (hardNetworkErrorAtMs > 0L) HARD_NETWORK_GRACE_MS else RECOVERABLE_NETWORK_GRACE_MS
        val waitingBeforeFirstRecovery = shouldDeferConnectionIssueNotification(
            confirmedUserTrafficFailure = confirmedUserTrafficFailureAtMs > 0L,
            recoverableNetworkErrorAtMs = recoverableNetworkErrorAtMs,
            recoveryAttempts = recoveryAttempts,
            nowMs = now,
            firstGraceMs = firstGraceMs,
        )
        return if (waitingBeforeFirstRecovery) null else issue.title
    }

    fun shouldSoftRestartAfterNetworkSettled(
        now: Long = System.currentTimeMillis(),
        settleMs: Long = 30_000L,
        freshActiveMs: Long = 45_000L
    ): Boolean {
        if (!running.value || isCaptchaInProgress()) return false
        if (now < networkTransitionGraceUntilMs) return false
        val changedAt = lastUnderlyingNetworkChangeAtMs
        if (changedAt == 0L || now - changedAt < settleMs) return false
        if (lastActiveAtMs >= changedAt && now - lastActiveAtMs < freshActiveMs) return false
        if (lastStatsAtMs >= changedAt && activeWorkers.value > 0 && now - lastStatsAtMs < freshActiveMs) return false
        if (now - lastNetworkSettleRestartAtMs < 5 * 60_000L) return false
        lastNetworkSettleRestartAtMs = now
        return true
    }

    internal fun supportRuntimeSnapshot(nowMs: Long = System.currentTimeMillis()): List<String> {
        fun age(timestamp: Long): String = when {
            timestamp <= 0L -> "не зафиксировано в текущем процессе"
            timestamp > nowMs -> "время изменилось, возраст недоступен"
            else -> "${(nowMs - timestamp) / 1000} с назад"
        }
        return listOf(
            "Состояние: ${transition.value}; режим=${activeMode.value}; интерфейс VPN=${vpnInterfaceUp.value}",
            "Передача данных по ответу сервера: ${trafficStatus.value?.wireValue ?: "не сообщена"}",
            "Нативный клиент: жив=${runCatching { process?.isAlive }.getOrNull() ?: false}; старт=${age(processStartedAtMs)}",
            "Статистика транспорта: ${age(lastStatsAtMs)}; входящий трафик=${age(lastDownstreamTrafficChangedAtMs)}; исходящий=${age(lastUpstreamTrafficChangedAtMs)}",
            "Ответ keepalive: ${age(lastKeepaliveResponseAtMs)}; подтверждённый сбой трафика=${age(confirmedUserTrafficFailureAtMs)}",
            "Ответ на запрос конфигурации: ${age(lastConfigResponseAtMs)}; последний подтверждённый ответ сервера=${age(lastServerResponseAtMs)}",
            "Сетевое событие (изменение или подтверждение сети): ${age(lastUnderlyingNetworkChangeAtMs)}; включение экрана=${age(lastDeviceWakeStartedAtMs)}",
            "Восстановление: ${age(lastRecoveryAtMs)}; попыток=$recoveryAttempts; мягких перезапусков=$softRestartCount",
            "Ожидание восстановления: offline=$connectionRecoveryOffline; pause=$connectionRecoveryPaused; эпоха сети=${connectionRecoveryNetwork.first}",
            "Проверка каналов: событие=${channelRecoveryCause.value}; активно=${wakeRecoveryInProgress.value}; каналы=${wakeRecoveryReadyWorkers.value}/${wakeRecoveryTargetWorkers.value}; VPN-слот уступлен=${vpnSlotYieldRequested.value}",
        )
    }

    fun hasFreshTunnelActivitySince(sinceMs: Long, now: Long = System.currentTimeMillis()): Boolean {
        return hasFreshTransportHeartbeat(
            running = running.value,
            activeWorkers = activeWorkers.value,
            lastInboundTrafficAtMs = lastDownstreamTrafficChangedAtMs,
            sinceMs = sinceMs,
            nowMs = now,
        )
    }

    fun hasFreshTransportPathSince(sinceMs: Long, now: Long = System.currentTimeMillis()): Boolean {
        return hasFreshTransportPath(
            running = running.value,
            activeWorkers = activeWorkers.value,
            lastInboundTrafficAtMs = lastDownstreamTrafficChangedAtMs,
            lastKeepaliveResponseAtMs = lastKeepaliveResponseAtMs,
            lastServerResponseAtMs = lastServerResponseAtMs,
            sinceMs = sinceMs,
            nowMs = now,
        )
    }

    fun hasConfirmedNetworkFailureSince(sinceMs: Long): Boolean =
        hasConfirmedNetworkFailureAtOrAfter(
            running = running.value,
            hardNetworkErrorAtMs = confirmedUserTrafficFailureAtMs,
            sinceMs = sinceMs,
        )

    private fun sendTransportLifecycleCommand(command: String) {
        val observedProcess = process ?: return
        synchronized(processInputLock) {
            if (process !== observedProcess || !observedProcess.isAlive) return
            runCatching {
                observedProcess.outputStream.write("$command\n".toByteArray(Charsets.UTF_8))
                observedProcess.outputStream.flush()
            }
        }
    }

    fun noteWakeRescueHealthy() {
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_CONFIRMED)
        val held = wakeRecoveryHeldConnection.value && channelRecoveryCause.value == ChannelRecoveryCause.SCREEN_WAKE
        val cause = channelRecoveryCause.value
        finishWakeRecoveryPresentation()
        updateLog(
            "wake_rescue_ok",
            if (held) {
                "[СОН] Удержанное соединение отвечает после включения экрана."
            } else {
                "${channelRecoveryLogPrefix(cause)} VPN подал свежие признаки жизни ${channelRecoveryContext(cause)}."
            },
            50,
            false
        )
    }

    fun noteWakeRescuePartial(ready: Int, total: Int) {
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_PARTIAL)
        val held = wakeRecoveryHeldConnection.value && channelRecoveryCause.value == ChannelRecoveryCause.SCREEN_WAKE
        val cause = channelRecoveryCause.value
        // Поканальное восстановление продолжается внутри native-транспорта,
        // но через контрольные 15 секунд это уже не переходное состояние UI.
        // Дальше основной экран и уведомление показывают обычное фактическое
        // число активных потоков, а не бессрочную надпись «после сна».
        finishWakeRecoveryPresentation()
        updateWarningLog(
            "wake_rescue_partial",
            if (held) {
                "[СОН] Удержанное соединение подтвердило $ready/$total каналов; используем их, остальные восстанавливаются отдельно."
            } else {
                "${channelRecoveryLogPrefix(cause)} ${channelRecoveryContext(cause).replaceFirstChar { it.uppercase() }} доступны $ready/$total каналов; используем их, остальные восстанавливаются отдельно."
            },
            50,
        )
    }

    fun noteWakeRescueDeferred() {
        updateWarningLog(
            "wake_rescue_deferred",
            if (wakeRecoveryHeldConnection.value && channelRecoveryCause.value == ChannelRecoveryCause.SCREEN_WAKE) {
                "[СОН] Удержанное соединение ещё не подтвердило работу. VPN-интерфейс оставлен активным; продолжаем проверку без аварийного отключения."
            } else {
                "${channelRecoveryLogPrefix(channelRecoveryCause.value)} Транспорт ещё не подал свежих признаков жизни ${channelRecoveryContext(channelRecoveryCause.value)}. VPN-интерфейс оставлен активным; продолжаем наблюдение без аварийного отключения."
            },
            50,
        )
    }

    fun noteSleepVpnPaused() {
        updateLog(
            "sleep_vpn_paused",
            "[СОН] VPN временно отключён для экономии батареи; интернет телефона идёт напрямую.",
            20,
            false,
        )
    }

    fun noteSleepVpnPauseFailed() {
        updateWarningLog(
            "sleep_vpn_pause_failed",
            "[СОН] Режим экономии не применён: системный VPN-интерфейс не удалось безопасно остановить.",
            50,
        )
    }

    fun noteSleepVpnResumed() {
        updateLog(
            "sleep_vpn_resumed",
            "[СОН] Экран включён; возобновляем VPN с сохранёнными настройками.",
            20,
            false,
        )
    }

    fun noteSleepVpnTimerResumed() {
        updateLog(
            "sleep_vpn_timer_resumed",
            "[СОН] Таймер завершён; возобновляем VPN с сохранёнными настройками.",
            20,
            false,
        )
    }

    fun noteSleepVpnUserResumed() {
        updateLog(
            "sleep_vpn_user_resumed",
            "[СОН] VPN включается досрочно по действию пользователя.",
            20,
            false,
        )
    }

    fun noteSleepVpnFailsafeResumed() {
        updateWarningLog(
            "sleep_vpn_failsafe_resumed",
            "[СОН] Таймер включения недоступен; VPN восстанавливается сразу, чтобы не оставлять соединение выключенным.",
            50,
        )
    }

    internal fun noteWakeRescueReconnect(
        cause: ChannelRecoveryCause = channelRecoveryCause.value,
        heldConnection: Boolean = wakeRecoveryHeldConnection.value,
    ) {
        val held = heldConnection && cause == ChannelRecoveryCause.SCREEN_WAKE
        // После принятого решения о мягком перезапуске прежняя проверка сна
        // завершена. Новый транспорт сообщает своё обычное состояние запуска.
        finishWakeRecoveryPresentation()
        updateWarningLog(
            "wake_rescue_reconnect",
            if (held) {
                "[СОН] Удержанный транспорт не подтвердил ни одного канала. Мягко переподключаем его без пересоздания системного VPN."
            } else {
                "${channelRecoveryLogPrefix(cause)} Транспорт не ответил ${channelRecoveryContext(cause)}. Мягко переподключаем его без пересоздания системного VPN."
            },
            50
        )
    }

    private fun finishWakeRecoveryPresentation() {
        channelRecoveryPresentation.finish()
        wakeRecoveryInProgress.value = false
        wakeRecoveryHeldConnection.value = false
    }

    fun noteSleepTimerTransportHealthy() {
        updateLog(
            "sleep_timer_transport_healthy",
            "[СОН] После таймера сервер отвечает; транспорт готов принимать трафик.",
            20,
            false,
        )
    }

    fun noteSleepTimerTransportReconnect() {
        updateWarningLog(
            "sleep_timer_transport_reconnect",
            "[СОН] После таймера сервер не ответил. Мягко переподключаем транспорт до включения экрана.",
            50,
        )
    }

    fun markStoppedAfterWakeRescue() {
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_FAILED)
        resetNetworkRecoveryState()
        setConnectionIssue(
            "VPN остановлен, чтобы вернуть интернет",
            "После пробуждения телефона TARVIS не увидел свежей активности туннеля и выключил VPN, чтобы интернет вернулся напрямую."
        )
        updateLog(
            "wake_rescue_fail_open",
            "[СОН] VPN не восстановился после пробуждения. Останавливаем VPN, чтобы вернуть прямой интернет.",
            -1,
            true
        )
    }

    fun recreateVpnTunnel(
        reason: String = "[VPN] Android потерял системный VPN-интерфейс, создаём его заново",
    ) {
        if (activeMode.value != TUNNEL_MODE_VPN || vpnSlotYieldRequested.value) return
        val params = currentParams ?: return
        val context = lastContext ?: return
        resetNetworkRecoveryState()
        resetStatsLivenessState()
        networkTransitionGraceUntilMs = System.currentTimeMillis() + WAKE_RECOVERY_GRACE_MS
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_STARTED)
        SupportConnectionHistory.end(supportAttemptId, SupportAttemptReason.RESTART)
        updateWarningLog("network_full_restart", reason, 50)
        scope.launch {
            withContext(Dispatchers.Main) {
                wgHelper?.stopTunnel()
            }
            noteSessionTransportRestart()
            killProcess()
            activeWorkers.value = 0
            delay(2500)
            if (currentParams === params && running.value) {
                start(context, params, isSwitching = true)
            }
        }
    }

    fun markStoppedAfterFailedRecovery() {
        SupportConnectionHistory.event(SupportHistoryEvent.RECOVERY_FAILED)
        val peerDnsUnavailable = peerDnsWaitStartedAtMs > 0L
        resetNetworkRecoveryState()
        setConnectionIssue(
            if (peerDnsUnavailable) "Не удалось определить адрес сервера" else "Соединение остановлено после сбоя",
            if (peerDnsUnavailable) {
                "Сеть вернулась, но DNS долго не мог определить адрес сервера. Проверьте адрес профиля и DNS либо попробуйте другую сеть."
            } else {
                "TARVIS несколько раз не смог восстановить транспорт после сетевой ошибки. Включите соединение снова, когда сеть стабилизируется."
            }
        )
        updateLog(
            if (peerDnsUnavailable) "peer_dns_fail_open" else "network_fail_open",
            if (peerDnsUnavailable) {
                "[DNS] Адрес сервера долго не определялся. Соединение безопасно остановлено."
            } else {
                "[СЕТЬ] Автовосстановление не помогло. Соединение безопасно остановлено."
            },
            -1,
            true
        )
    }

    fun pause() {
        if (!running.value) return
        SupportConnectionHistory.event(SupportHistoryEvent.TRANSPORT_PAUSED)
        SupportConnectionHistory.end(supportAttemptId, SupportAttemptReason.RESTART)
        noteSessionTransportRestart()
        killProcess()
        activeWorkers.value = 0
        resetStatsLivenessState()
        resetWakeRecoveryState()
    }

    fun resume() {
        if (currentParams != null && lastContext != null) {
            resetNetworkRecoveryState()
            clearConnectionIssue()
            scope.launch {
                start(lastContext!!, currentParams!!, isSwitching = true)
            }
        }
    }

    private fun killProcess(cancelWatchdog: Boolean = true) {
        if (cancelWatchdog) {
            watchdogJob?.cancel()
        }
        readerJob?.cancel()
        failPendingUpdateMetadataRequests()
        failPendingOpaqueHttpsRequests("Соединение TARVIS остановлено")
        failPendingUpdateApkRequests()
        failPendingDeploySafeRequests("Соединение TARVIS остановлено")
        if (tunnelModeUsesLocalProxy(activeMode.value)) {
            proxyReadyAddress.value = null
            proxyReadyAddresses.value = emptyList()
        }
        synchronized(processLifecycleLock) {
            val stopped = process?.let(::stopNativeProcessLocked) ?: true
            if (stopped) {
                process = null
            } else {
                // Keep ownership and let a later recovery retry. Never crash
                // the application or overlap two transport generations.
                updateWarningLog("native_stop_pending", "[СВЯЗЬ] Завершение предыдущего транспорта задержалось; повторное подключение ожидает его остановки.", 50)
            }
        }
        closeWarpApiSshRelay()
        resetWakeRecoveryState()
    }

    private fun startNativeProcess(builder: ProcessBuilder): Process =
        synchronized(processLifecycleLock) {
            // A recovery/resume request can arrive while the previous reader is
            // still unwinding. Never overlap two libclient processes: retain the
            // Process handle until the OS confirms exit, then start the new one.
            check(process?.let(::stopNativeProcessLocked) != false) {
                "предыдущий нативный процесс ещё завершает работу"
            }
            resetWakeRecoveryState()
            trafficStatus.value = null
            builder.start().also { process = it; supportExpectedNativeExit = null }
        }

    private fun stopNativeProcessLocked(proc: Process): Boolean {
        supportExpectedNativeExit = proc
        if (!proc.isAlive) return true
        try {
            synchronized(processInputLock) {
                proc.outputStream.write("STOP\n".toByteArray(Charsets.UTF_8))
                proc.outputStream.flush()
            }
        } catch (_: Exception) {}
        try { proc.waitFor(1500, java.util.concurrent.TimeUnit.MILLISECONDS) } catch (_: Exception) {}
        if (proc.isAlive) {
            try { proc.destroy() } catch (_: Exception) {}
            try { proc.waitFor(750, java.util.concurrent.TimeUnit.MILLISECONDS) } catch (_: Exception) {}
        }
        if (proc.isAlive) {
            try { proc.destroyForcibly() } catch (_: Exception) {}
            try { proc.waitFor(1000, java.util.concurrent.TimeUnit.MILLISECONDS) } catch (_: Exception) {}
        }
        return !proc.isAlive
    }

    @Synchronized
    private fun closeWarpApiSshRelay() {
        val relay = warpApiSshRelay
        warpApiSshRelay = null
        relay?.close()
    }

    private fun stopOnlyProcess() {
        noteSessionTransportRestart()
        killProcess()
        running.value = false
    }

    private fun markLogSessionStopped(reason: TunnelStopReason, tunnelMode: String = activeMode.value) {
        SupportConnectionHistory.end(supportAttemptId, supportStopReason(reason), failed = reason in setOf(
            TunnelStopReason.CriticalError, TunnelStopReason.NetworkRecoveryFailed, TunnelStopReason.WakeRecoveryFailed, TunnelStopReason.RestoreFailed,
        ))
        activeWorkers.value = 0
        val stoppedStats = buildStoppedSessionStats(stats.value, reason, tunnelMode)
        stats.value = stoppedStats
        updateLog("stats", "[СТАТИСТИКА] $stoppedStats", 3, false)
    }

    fun onVpnEstablishRefused() {
        if (!running.value || activeMode.value != TUNNEL_MODE_VPN || vpnSlotYieldRequested.value) return
        vpnSlotYieldStopReason = TunnelStopReason.VpnSlotUnavailable
        vpnSlotYieldRequested.value = true
        updateWarningLog(
            "vpn_interface_dropped",
            "[VPN] Android не разрешил создать VPN-интерфейс. Автоматическая попытка остановлена.",
            50,
        )
    }

    fun onWireGuardInterfaceDropped(vpnSlotTransferred: Boolean) {
        if (!running.value || activeMode.value != TUNNEL_MODE_VPN) return
        if (vpnSlotTransferred) {
            if (vpnSlotYieldRequested.value) return
            vpnSlotYieldStopReason = TunnelStopReason.VpnSlotTransferred
            noteSupportProblem(SupportAttemptReason.VPN_EXTERNAL)
            SupportConnectionHistory.event(SupportHistoryEvent.VPN_SLOT_TRANSFERRED)
            vpnSlotYieldRequested.value = true
            updateWarningLog(
                "vpn_interface_dropped",
                "[VPN] Android передал VPN-слот другому приложению. " +
                    "TARVIS уступает слот и не будет включать VPN повторно.",
                50,
            )
        } else if (!vpnSlotYieldRequested.value) {
            noteSupportProblem(SupportAttemptReason.VPN_EXTERNAL)
            SupportConnectionHistory.event(SupportHistoryEvent.VPN_INTERFACE_LOST)
            updateWarningLog(
                "vpn_interface_dropped",
                "[VPN] Android сообщил о потере системного VPN-интерфейса. " +
                    "Проверяем состояние перед восстановлением.",
                50,
            )
        }
    }

    fun stop(reason: TunnelStopReason = TunnelStopReason.User, continueStop: (() -> Boolean)? = null) {
        if (continueStop?.invoke() == false) return
        noteStopRequested()
        scope.launch {
            startStopMutex.lock()
            var superseded = false
            try {
                if (continueStop?.invoke() == false) {
                    superseded = true
                    return@launch
                }
                if (!running.value && currentParams == null) return@launch
                if (!reason.isUserInitiated && reason != TunnelStopReason.TrustedWifi) noteSupportProblem(supportStopReason(reason))
                withContext(Dispatchers.Main) {
                    wgHelper?.stopTunnel()
                }
                killProcess()
                running.value = false
                proxyReadyAddress.value = null
                proxyReadyAddresses.value = emptyList()
                val stoppedMode = activeMode.value
                activeMode.value = TUNNEL_MODE_VPN
                lastStopReason.value = reason
                markLogSessionStopped(reason, stoppedMode)
                resetStatsLivenessState()
                currentParams = null
                resetNetworkRecoveryState()
                peerDnsWaitStartedAtMs = 0L
                wakeRecoveryGraceUntilMs = 0L
                ManlCaptchaWebViewManager.cancelCaptcha()
            } finally {
                if (reason.isUserInitiated) {
                    startCooldown(1500L)
                }
                if (!superseded) clearTransition()
                startStopMutex.unlock()
            }
        }
    }

    suspend fun stopAndWait(
        reason: TunnelStopReason = TunnelStopReason.User,
        context: Context? = null,
        forceVpnRelease: Boolean = false,
    ) {
        noteStopRequested()
        startStopMutex.lock()
        try {
            val hadManagedSession = running.value || currentParams != null || process != null
            if (!hadManagedSession && !forceVpnRelease) return
            if (hadManagedSession && !reason.isUserInitiated && reason != TunnelStopReason.TrustedWifi) noteSupportProblem(supportStopReason(reason))
            val stopHelper = wgHelper ?: context?.applicationContext?.let(::WireGuardHelper)
            withContext(Dispatchers.Main) {
                stopHelper?.stopTunnel()
            }
            withContext(Dispatchers.IO) {
                killProcess()
                running.value = false
                proxyReadyAddress.value = null
                proxyReadyAddresses.value = emptyList()
                val stoppedMode = activeMode.value
                activeMode.value = TUNNEL_MODE_VPN
                if (hadManagedSession) {
                    lastStopReason.value = reason
                    markLogSessionStopped(reason, stoppedMode)
                }
                resetStatsLivenessState()
                currentParams = null
                resetNetworkRecoveryState()
                peerDnsWaitStartedAtMs = 0L
                wakeRecoveryGraceUntilMs = 0L
                ManlCaptchaWebViewManager.cancelCaptcha()
            }
        } finally {
            if (reason.isUserInitiated) {
                startCooldown(1500L)
            }
            clearTransition()
            startStopMutex.unlock()
        }
    }

    fun reloadWireGuard() {
        wireGuardReloadJob?.cancel()
        wireGuardReloadJob = scope.launch {
            if (running.value && activeMode.value == TUNNEL_MODE_VPN && !vpnSlotYieldRequested.value) {
                wgHelper?.reloadTunnel()
            }
        }
    }

    fun noteVpnInterfaceState(up: Boolean) {
        if (vpnInterfaceUp.value != up) SupportConnectionHistory.event(
            if (up) SupportHistoryEvent.VPN_INTERFACE_UP else SupportHistoryEvent.VPN_INTERFACE_DOWN,
        )
        vpnInterfaceUp.value = up
    }

    fun scheduleWireGuardReload(profileIndex: Int, delayMs: Long = 250L) {
        if (!shouldReloadWireGuardRouting(running.value, activeTunnelProfile.value, profileIndex)) return
        wireGuardReloadJob?.cancel()
        wireGuardReloadJob = scope.launch {
            delay(delayMs.coerceAtLeast(0L))
            if (
                activeMode.value == TUNNEL_MODE_VPN &&
                !vpnSlotYieldRequested.value &&
                shouldReloadWireGuardRouting(running.value, activeTunnelProfile.value, profileIndex)
            ) {
                wgHelper?.reloadTunnel()
            }
        }
    }

    internal fun scheduleVpnPackageRefresh(profileIndex: Int, packageName: String) {
        if (activeMode.value != TUNNEL_MODE_VPN || vpnSlotYieldRequested.value ||
            !shouldReloadWireGuardRouting(running.value, activeTunnelProfile.value, profileIndex)) return
        val helper = wgHelper ?: return
        packageRefreshQueue.schedule(PackageRefreshTarget(profileIndex, helper), packageName)
    }

    private suspend fun handleCaptchaSolve(
        expectedProcess: Process,
        requestId: String,
        requestMode: String,
        redirectUri: String,
        sessionToken: String
    ) {
        val ctx = lastContext ?: run {
            writeCaptchaResult(expectedProcess, requestId, "error:context is null")
            return
        }
        val mode = requestMode.lowercase()
        val captchaRequestId = beginCaptchaSolve()

        try {
            val token = when (mode) {
                "auto" -> solveSingleAutoWebViewCaptcha(redirectUri, sessionToken)
                "manual" -> {
                updateLog("captcha_wv_step_1", "[КАПЧА WBV] Открываем ручной WebView...", 5, false)
                    ManlCaptchaWebViewManager.solveCaptchaAsync(ctx, redirectUri, sessionToken)
                }
                else -> {
                    if (currentCaptchaSolveMethod == "auto") {
                        solveAutoWebViewCaptcha(ctx, redirectUri, sessionToken)
                    } else {
                        updateLog("captcha_wv_step_1", "[КАПЧА WBV] Открываем ручной WebView...", 5, false)
                        ManlCaptchaWebViewManager.solveCaptchaAsync(ctx, redirectUri, sessionToken)
                    }
                }
            }
            updateLog("captcha_wv_step_4", "[КАПЧА WBV] Капча решена ✓", 5, false)
            writeCaptchaResult(expectedProcess, requestId, token)
        } catch (e: IllegalStateException) {
            val errorMsg = e.message ?: "WV state error"
            val autoFallback = mode == "auto" && (
                errorMsg == CaptchaWebViewManager.ERROR_SLIDER_DETECTED ||
                    errorMsg == CaptchaWebViewManager.ERROR_CHECKBOX_NOT_FOUND ||
                    errorMsg == CaptchaWebViewManager.ERROR_AUTO_CHECK_NOT_SENT ||
                    errorMsg == CaptchaWebViewManager.ERROR_AUTO_NO_RESULT
                )
            if (autoFallback) {
                updateLog("captcha_wv_fallback", "[КАПЧА WBV] Авто-WebView не подходит для этой капчи, идём дальше", 5, false)
            } else {
                updateWarningLog("captcha_wv_err", "[КАПЧА WBV] $errorMsg", 5)
            }
            writeCaptchaResult(expectedProcess, requestId, "error:$errorMsg")
        } catch (e: kotlinx.coroutines.TimeoutCancellationException) {
            if (mode == "auto") {
                updateLog("captcha_wv_timeout", "[КАПЧА WBV] Авто-WebView не успел, идём дальше", 5, false)
            } else {
                updateWarningLog("captcha_wv_err", "[КАПЧА WBV] WebView не ответил вовремя", 5)
            }
            writeCaptchaResult(expectedProcess, requestId, "error:timeout")
        } catch (e: kotlin.coroutines.cancellation.CancellationException) {
            updateWarningLog("captcha_wv_err", "[КАПЧА WBV] Проверка отменена", 5)
            writeCaptchaResult(expectedProcess, requestId, "error:cancelled")
        } catch (e: Exception) {
            val errorMsg = e.message ?: "${e::class.simpleName}"
            if (errorMsg != "tunnel stopped") {
                updateWarningLog("captcha_wv_err", "[КАПЧА WBV] Текущая попытка не выполнена — $errorMsg", 5)
            }
            writeCaptchaResult(expectedProcess, requestId, "error:$errorMsg")
        } finally {
            updateLog("captcha_wv_step_6", "[КАПЧА WBV] WebView уничтожен", 5, false)
            endCaptchaSolve(captchaRequestId)
        }
    }

    private suspend fun solveSingleAutoWebViewCaptcha(
        redirectUri: String,
        sessionToken: String
    ): String {
        updateLog("captcha_wv_step_1", "[КАПЧА WBV] Попытка через авто-WebView, до 18 с...", 5, false)
        return CaptchaWebViewManager.solveCaptchaAsync(redirectUri, sessionToken) { step ->
            updateLog("captcha_wv_auto_step", "[КАПЧА WBV] $step", 5, false)
        }
    }

    private suspend fun solveAutoWebViewCaptcha(
        ctx: Context,
        redirectUri: String,
        sessionToken: String
    ): String {
        for (attempt in 1..2) {
            updateLog("captcha_wv_step_1", "[КАПЧА WBV] Попытка через авто-WebView $attempt/2, до 18 с...", 5, false)
            try {
                return CaptchaWebViewManager.solveCaptchaAsync(redirectUri, sessionToken) { step ->
                    updateLog("captcha_wv_auto_step", "[КАПЧА WBV] $step", 5, false)
                }
            } catch (e: kotlinx.coroutines.TimeoutCancellationException) {
                updateWarningLog(
                    "captcha_wv_timeout",
                    "[КАПЧА WBV] Авто-WebView не ответил вовремя ($attempt/2), продолжаем",
                    5
                )
                if (attempt == 2) {
                    updateLog("captcha_wv_fallback", "[КАПЧА WBV] Две авто-попытки не ответили, открыт ручной WebView", 5, false)
                    return ManlCaptchaWebViewManager.solveCaptchaAsync(ctx, redirectUri, sessionToken)
                }
            } catch (e: IllegalStateException) {
                if (e.message == CaptchaWebViewManager.ERROR_SLIDER_DETECTED) {
                    updateLog("captcha_wv_fallback", "[КАПЧА WBV] Обнаружен слайдер, открыт ручной WebView", 5, false)
                    return ManlCaptchaWebViewManager.solveCaptchaAsync(ctx, redirectUri, sessionToken)
                }
                throw e
            }
        }
        return ManlCaptchaWebViewManager.solveCaptchaAsync(ctx, redirectUri, sessionToken)
    }

    private fun writeCaptchaResult(expectedProcess: Process, requestId: String, result: String) {
        synchronized(processInputLock) {
            if (process !== expectedProcess || !expectedProcess.isAlive) return
            try {
                val payload = if (requestId.isBlank()) result else "$requestId|$result"
                val line = "CAPTCHA_RESULT|$payload\n"
                expectedProcess.outputStream.write(line.toByteArray(Charsets.UTF_8))
                expectedProcess.outputStream.flush()
            } catch (e: Exception) {
                // Остановка туннеля может закрыть stdin между проверкой isAlive и записью.
                // Это штатная гонка завершения, а не ошибка подключения пользователя.
                if (process === expectedProcess && expectedProcess.isAlive) {
                    updateWarningLog(
                        "captcha_write_err",
                        "[КАПЧА] Нативный клиент не принял результат: ${e.message ?: e::class.simpleName}",
                        5
                    )
                }
            }
        }
    }

    internal fun isUpdateRelayAvailable(): Boolean =
        transportControlRelayAvailable(
            running = running.value,
            activeWorkers = activeWorkers.value,
            activeMode = activeMode.value,
            vpnSlotYieldRequested = vpnSlotYieldRequested.value,
        )

    internal suspend fun fetchUpdateMetadataThroughTunnel(): String? {
        if (!isUpdateRelayAvailable()) return null
        val expectedProcess = process?.takeIf { it.isAlive } ?: return null
        val requestId = UUID.randomUUID().toString()
        val deferred = CompletableDeferred<String?>()
        updateMetadataRequests[requestId] = deferred
        try {
            synchronized(processInputLock) {
                if (process !== expectedProcess || !expectedProcess.isAlive) return null
                expectedProcess.outputStream.write("UPDATE_METADATA|$requestId\n".toByteArray(Charsets.UTF_8))
                expectedProcess.outputStream.flush()
            }
            return withTimeoutOrNull(10_000L) { deferred.await() }
        } catch (_: Exception) {
            return null
        } finally {
            updateMetadataRequests.remove(requestId, deferred)
        }
    }

    private fun handleUpdateMetadataResult(line: String): Boolean {
        if (!line.startsWith("UPDATE_METADATA_RESULT|")) return false
        val parts = line.split('|', limit = 4)
        if (parts.size != 4) return true
        val deferred = updateMetadataRequests[parts[1]] ?: return true
        if (parts[2] != "OK") {
            deferred.complete(null)
            return true
        }
        val decoded = runCatching {
            Base64.decode(parts[3], Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING)
                .toString(Charsets.UTF_8)
                .takeIf { it.length <= 64 * 1024 }
        }.getOrNull()
        deferred.complete(decoded)
        return true
    }

    private fun failPendingUpdateMetadataRequests() {
        updateMetadataRequests.values.forEach { it.complete(null) }
        updateMetadataRequests.clear()
    }

    internal suspend fun postOpaqueHttpsStatusThroughTunnel(
        url: String,
        payload: ByteArray,
    ): OpaqueHttpsRelayResult {
        if (!isUpdateRelayAvailable()) {
            return OpaqueHttpsRelayResult.Unavailable("рабочий канал TARVIS ещё не готов")
        }
        if (url.length !in 12..2048 || payload.size !in 1..768) {
            return OpaqueHttpsRelayResult.Unavailable("служебный HTTPS-запрос имеет недопустимый размер")
        }
        val expectedProcess = process?.takeIf { it.isAlive }
            ?: return OpaqueHttpsRelayResult.Unavailable("рабочий канал TARVIS ещё не готов")
        val requestId = UUID.randomUUID().toString()
        val encodedUrl = Base64.encodeToString(
            url.toByteArray(Charsets.UTF_8),
            Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
        )
        val encodedPayload = Base64.encodeToString(
            payload,
            Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
        )
        val deferred = CompletableDeferred<OpaqueHttpsRelayResult>()
        opaqueHttpsRequests[requestId] = deferred
        try {
            synchronized(processInputLock) {
                if (process !== expectedProcess || !expectedProcess.isAlive) {
                    return OpaqueHttpsRelayResult.Unavailable("соединение TARVIS изменилось")
                }
                expectedProcess.outputStream.write(
                    "OPAQUE_HTTPS_POST|$requestId|$encodedUrl|$encodedPayload\n"
                        .toByteArray(Charsets.UTF_8),
                )
                expectedProcess.outputStream.flush()
            }
            return withTimeoutOrNull(10_500L) { deferred.await() }
                ?: OpaqueHttpsRelayResult.Unavailable("сервер TARVIS не ответил вовремя")
        } catch (error: Exception) {
            return OpaqueHttpsRelayResult.Unavailable(
                error.message ?: "не удалось отправить HTTPS-запрос через TARVIS",
            )
        } finally {
            opaqueHttpsRequests.remove(requestId, deferred)
        }
    }

    private fun handleOpaqueHttpsResult(line: String): Boolean {
        if (!line.startsWith("OPAQUE_HTTPS_RESULT|")) return false
        val parts = line.split('|', limit = 4)
        if (parts.size < 3) return true
        val deferred = opaqueHttpsRequests[parts[1]] ?: return true
        if (parts[2] != "OK" || parts.size != 4) {
            val reason = parts.getOrNull(3)
                ?.let { encoded ->
                    runCatching {
                        Base64.decode(encoded, Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING)
                            .toString(Charsets.UTF_8)
                            .take(240)
                    }.getOrNull()
                }
                .orEmpty()
                .ifBlank { "сервер TARVIS не выполнил HTTPS-запрос" }
            deferred.complete(OpaqueHttpsRelayResult.Unavailable(reason))
            return true
        }
        val result = runCatching {
            val decoded = Base64.decode(
                parts[3],
                Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
            ).toString(Charsets.UTF_8)
            require(decoded.length <= 48 * 1024)
            val root = JSONObject(decoded)
            val status = root.getInt("status")
            val body = root.optString("body")
            val codeHint = root.optString("code_hint").trim().take(128)
            require(status in 100..599 && body.length <= 32 * 1024)
            OpaqueHttpsRelayResult.Success(status, body, codeHint)
        }.getOrElse {
            OpaqueHttpsRelayResult.Unavailable("сервер TARVIS вернул повреждённый HTTPS-ответ")
        }
        deferred.complete(result)
        return true
    }

    private fun failPendingOpaqueHttpsRequests(reason: String) {
        opaqueHttpsRequests.values.forEach { deferred ->
            deferred.complete(OpaqueHttpsRelayResult.Unavailable(reason))
        }
        opaqueHttpsRequests.clear()
    }

    internal suspend fun downloadUpdateApkThroughTunnel(
        downloadUrl: String,
        sizeBytes: Long,
        sha256: String,
        outputFile: File,
        onProgress: suspend (Long, Long) -> Unit,
    ): Boolean {
        if (!isUpdateRelayAvailable()) return false
        val expectedProcess = process?.takeIf { it.isAlive } ?: return false
        val requestId = UUID.randomUUID().toString()
        val deferred = CompletableDeferred<Boolean>()
        val waiter = UpdateApkDownloadWaiter(deferred, onProgress)
        updateApkDownloadRequests[requestId] = waiter
        outputFile.delete()
        val encodedUrl = Base64.encodeToString(
            downloadUrl.toByteArray(Charsets.UTF_8),
            Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
        )
        val encodedPath = Base64.encodeToString(
            outputFile.absolutePath.toByteArray(Charsets.UTF_8),
            Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
        )
        try {
            synchronized(processInputLock) {
                if (process !== expectedProcess || !expectedProcess.isAlive) return false
                val command = "UPDATE_APK|$requestId|$sizeBytes|$sha256|$encodedUrl|$encodedPath\n"
                expectedProcess.outputStream.write(command.toByteArray(Charsets.UTF_8))
                expectedProcess.outputStream.flush()
            }
            return withTimeoutOrNull(20L * 60L * 1000L) { deferred.await() } == true
        } catch (_: Exception) {
            return false
        } finally {
            updateApkDownloadRequests.remove(requestId, waiter)
        }
    }

    private fun handleUpdateApkResult(line: String): Boolean {
        if (line.startsWith("UPDATE_APK_PROGRESS|")) {
            val parts = line.split('|', limit = 4)
            if (parts.size != 4) return true
            val waiter = updateApkDownloadRequests[parts[1]] ?: return true
            val downloaded = parts[2].toLongOrNull() ?: return true
            val total = parts[3].toLongOrNull() ?: return true
            if (downloaded < 0L || total < 1L || downloaded > total) return true
            scope.launch(Dispatchers.Main) {
                waiter.onProgress(downloaded, total)
            }
            return true
        }
        if (!line.startsWith("UPDATE_APK_RESULT|")) return false
        val parts = line.split('|', limit = 4)
        if (parts.size < 3) return true
        updateApkDownloadRequests[parts[1]]?.result?.complete(parts[2] == "OK")
        return true
    }

    private fun failPendingUpdateApkRequests() {
        updateApkDownloadRequests.values.forEach { it.result.complete(false) }
        updateApkDownloadRequests.clear()
    }

    internal fun isDeploySafeRelayAvailable(targetHost: String): Boolean =
        isUpdateRelayAvailable() &&
            currentParams?.let { deployTargetMatchesActivePeer(targetHost, it.peer) } == true

    internal suspend fun deploySafeRelayAvailability(targetHost: String): DeploySafeRelayAvailability {
        val params = currentParams
        if (params == null || !isUpdateRelayAvailable()) {
            return DeploySafeRelayAvailability(
                transportAvailable = false,
                targetMatch = DeploySafeRelayTargetMatch.Unresolved,
            )
        }
        if (deployTargetMatchesActivePeer(targetHost, params.peer)) {
            return DeploySafeRelayAvailability(
                transportAvailable = true,
                targetMatch = DeploySafeRelayTargetMatch.Exact,
            )
        }
        val target = normalizedDeployHost(targetHost)
        val active = normalizedDeployHost(params.peer)
        if (!isDeployIpLiteral(target) && !isDeployIpLiteral(active)) {
            return DeploySafeRelayAvailability(
                transportAvailable = true,
                targetMatch = DeploySafeRelayTargetMatch.Unresolved,
            )
        }
        val resolved = withTimeoutOrNull(2_500L) {
            withContext(Dispatchers.IO) {
                val targetAddresses = resolveDeployHostAddresses(target)
                val activeAddresses = resolveDeployHostAddresses(active)
                targetAddresses to activeAddresses
            }
        }
        if (currentParams !== params || !isUpdateRelayAvailable()) {
            return DeploySafeRelayAvailability(
                transportAvailable = false,
                targetMatch = DeploySafeRelayTargetMatch.Unresolved,
            )
        }
        val targetMatch = when {
            resolved == null || resolved.first.isEmpty() || resolved.second.isEmpty() ->
                DeploySafeRelayTargetMatch.Unresolved
            resolved.first.any(resolved.second::contains) -> DeploySafeRelayTargetMatch.Resolved
            else -> DeploySafeRelayTargetMatch.Different
        }
        return DeploySafeRelayAvailability(
            transportAvailable = true,
            targetMatch = targetMatch,
        )
    }

    internal suspend fun executeDeploySafeRequest(
        targetHost: String,
        requestJson: String,
        timeoutMs: Long = 3L * 60L * 1000L,
    ): DeploySafeRelayResult {
        val availability = deploySafeRelayAvailability(targetHost)
        if (!availability.available) {
            return DeploySafeRelayResult.Unavailable(availability.unavailableMessage())
        }
        if (requestJson.isBlank() || requestJson.toByteArray(Charsets.UTF_8).size > 64 * 1024) {
            return DeploySafeRelayResult.Unavailable("безопасный запрос имеет недопустимый размер")
        }
        val expectedProcess = process?.takeIf { it.isAlive }
            ?: return DeploySafeRelayResult.Unavailable("рабочий канал TARVIS ещё не готов")
        val context = lastContext
            ?: return DeploySafeRelayResult.Unavailable("контекст приложения недоступен")
        val requestId = UUID.randomUUID().toString()
        val requestBytes = requestJson.toByteArray(Charsets.UTF_8)
        val digest = MessageDigest.getInstance("SHA-256")
            .digest(requestBytes)
            .joinToString("") { "%02x".format(it) }
        val encodedRequest = Base64.encodeToString(
            requestBytes,
            Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
        )
        val outputFile = File.createTempFile("wdtt-deploy-safe-", ".json", context.cacheDir)
        val encodedPath = Base64.encodeToString(
            outputFile.absolutePath.toByteArray(Charsets.UTF_8),
            Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING,
        )
        val deferred = CompletableDeferred<DeploySafeRelayResult>()
        val waiter = DeploySafeRelayWaiter(deferred, outputFile)
        deploySafeRequests[requestId] = waiter
        try {
            synchronized(processInputLock) {
                if (process !== expectedProcess || !expectedProcess.isAlive) {
                    return DeploySafeRelayResult.Unavailable("соединение TARVIS изменилось")
                }
                expectedProcess.outputStream.write(
                    "DEPLOY_SAFE|$requestId|$digest|$encodedRequest|$encodedPath\n"
                        .toByteArray(Charsets.UTF_8),
                )
                expectedProcess.outputStream.flush()
            }
            return withTimeoutOrNull(timeoutMs.coerceIn(5_000L, 3L * 60L * 1000L)) {
                deferred.await()
            } ?: DeploySafeRelayResult.Unavailable("сервер не завершил безопасную операцию вовремя")
        } catch (error: Exception) {
            return DeploySafeRelayResult.Unavailable(error.message ?: "не удалось отправить безопасный запрос")
        } finally {
            deploySafeRequests.remove(requestId, waiter)
            runCatching { outputFile.delete() }
        }
    }

    private fun handleDeploySafeResult(line: String): Boolean {
        if (!line.startsWith("DEPLOY_SAFE_RESULT|")) return false
        val parts = line.split('|', limit = 4)
        if (parts.size < 3) return true
        val waiter = deploySafeRequests[parts[1]] ?: return true
        if (parts[2] != "OK") {
            val reason = parts.getOrNull(3)
                ?.takeIf(String::isNotBlank)
                ?.let { encoded ->
                    runCatching {
                        Base64.decode(encoded, Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING)
                            .toString(Charsets.UTF_8)
                    }.getOrNull()
                }
                .orEmpty()
                .ifBlank { "сервер не выполнил безопасную операцию" }
            waiter.result.complete(DeploySafeRelayResult.Unavailable(reason))
            return true
        }
        val payload = runCatching {
            val file = waiter.outputFile
            if (!file.isFile || file.length() !in 1L..(12L * 1024L * 1024L)) return@runCatching null
            file.readText(Charsets.UTF_8)
        }.getOrNull()
        waiter.result.complete(
            payload?.let(DeploySafeRelayResult::Success)
                ?: DeploySafeRelayResult.Unavailable("результат безопасной операции повреждён"),
        )
        return true
    }

    private fun failPendingDeploySafeRequests(reason: String) {
        deploySafeRequests.values.forEach { waiter ->
            waiter.result.complete(DeploySafeRelayResult.Unavailable(reason))
            runCatching { waiter.outputFile.delete() }
        }
        deploySafeRequests.clear()
    }

    fun clearLogs() {
        logs.value = emptyList()
        if (!running.value) {
            activeWorkers.value = 0
        }
    }

    fun startCooldown(millis: Long) {
        cooldownJob?.cancel()
        cooldownActive.value = true
        cooldownJob = scope.launch(Dispatchers.Main) {
            delay(millis)
            cooldownActive.value = false
        }
    }

    private fun Throwable.readableMessage(): String {
        val text = message ?: localizedMessage
        return if (text.isNullOrBlank()) this::class.java.simpleName else "${this::class.java.simpleName}: $text"
    }
}

data class TunnelParams(
    val transportExperiment: String = TRANSPORT_AUTO,
    val peer: String,
    val vkHashes: String,
    val secondaryVkHash: String = "",
    val workersPerHash: Int,
    val port: Int,
    val sni: String = "",
    val connectionPassword: String = "",
    val protocol: String = "udp",
    val vkCallsPreflight: Boolean = true,
    val rtNetwork: Boolean = false,
    val rtMasque: Boolean = false,
    val rtMasqueServerBootstrap: Boolean = false,
    val rtTurnSni: String = DEFAULT_RT_TURN_SNI,
    val captchaMode: String = "auto",
    val captchaSolveMethod: String = "auto",
    val fingerprint: String = "firefox",
    val clientIds: String = DEFAULT_VK_CLIENT_IDS,
    val customVkCredentialsEnabled: Boolean = false,
    val customVkClientId: String = "",
    val customVkClientSecret: String = "",
    val profileMaxWorkers: Int = 0,
    val configFirstStart: Boolean = true,
    val profileIndex: Int = 0,
    val mode: String = TUNNEL_MODE_VPN,
    val socksPort: Int = DEFAULT_SOCKS5_PORT,
    val socksUdpEnabled: Boolean = true,
    val proxyAccess: String = PROXY_ACCESS_BOTH,
    val proxyLanEnabled: Boolean = false,
    val socksAuthEnabled: Boolean = false,
    val socksUsername: String = "",
    val socksPassword: String = "",
)

internal enum class TunnelProfileRuntimeApplyResult {
    INACTIVE,
    UNCHANGED,
    STORED_FOR_RESUME,
    RESTARTED,
}
