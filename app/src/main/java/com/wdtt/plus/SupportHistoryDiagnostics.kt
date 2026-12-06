package com.wdtt.plus

import android.content.Context
import android.app.ActivityManager
import android.content.Intent
import android.content.IntentFilter
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.BatteryManager
import android.os.PowerManager
import android.telephony.SubscriptionManager
import android.telephony.TelephonyManager
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

internal object SupportConnectionHistory {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val initialization = Mutex()
    private val writes = Channel<Unit>(Channel.CONFLATED)
    private val processSession = UUID.randomUUID().toString()
    @Volatile private var recorder: SupportHistoryRecorder? = null
    @Volatile private var storageStatus = "не инициализирована"
    @Volatile private var observedScreenOffMode = "unknown"
    val revision: Long get() = recorder?.snapshot()?.revision ?: 0L

    suspend fun initialize(context: Context) = initialization.withLock {
        if (recorder != null) return@withLock
        withContext(Dispatchers.IO) {
            // Excluded from Android backup: a restored phone must not inherit another device's history.
            val file = runCatching { SupportHistoryFile(File(context.noBackupFilesDir, "support-connection-history-v1.bin")) }.getOrNull()
            if (file == null) {
                storageStatus = "хранилище недоступно; история только в текущем процессе"
                recorder = SupportHistoryRecorder(processSession = processSession)
                return@withContext
            }
            val loaded = runCatching { file.read() }
            storageStatus = if (loaded.isSuccess) "загружена" else "предыдущий файл повреждён или недоступен; история начата заново"
            val history = SupportHistoryRecorder(loaded.getOrDefault(SupportHistorySnapshot()), processSession,
                changed = { writes.trySend(Unit) })
            recorder = history
            history.processStarted()
            scope.launch {
                var savedRevision = loaded.getOrNull()?.revision ?: -1L
                for (ignored in writes) {
                    // At most four writes per second, never a write for every packet/heartbeat.
                    delay(250)
                    val snapshot = history.snapshot()
                    if (snapshot.revision == savedRevision) continue
                    runCatching { file.write(snapshot) }.onSuccess {
                        savedRevision = snapshot.revision
                        storageStatus = "сохранена"
                    }.onFailure { storageStatus = "запись недоступна; новые события доступны только в текущем процессе" }
                }
            }
        }
    }

    fun begin(profile: Int, streamOnly: Boolean, masque: Boolean, vkAuthorized: Boolean, vkTeams: Boolean = false): Long =
        recorder?.begin(profile, streamOnly, masque, vkAuthorized, vkTeams) ?: 0L
    fun nativeEvent(id: Long, event: String, epoch: Long) { recorder?.nativeEvent(id, event, epoch) }
    fun teamsFailure(id: Long, stage: String, code: String) { recorder?.teamsFailure(id, stage, code) }
    fun channels(id: Long, count: Int) { recorder?.channels(id, count) }
    fun end(id: Long, reason: SupportAttemptReason, failed: Boolean = false) { recorder?.end(id, reason, failed) }
    fun event(kind: SupportHistoryEvent, attemptId: Long? = null) { recorder?.event(kind, attemptId) }
    fun screenOffModeUpdated(mode: ScreenOffMode) { observedScreenOffMode = mode.storedValue }

    fun problem(context: Context, id: Long, reason: SupportAttemptReason, activeChannels: Int,
        recovering: Boolean, offline: Boolean, paused: Boolean) {
        val history = recorder ?: return
        // Passive system reads at detection time. No probe, permission request or raw network identifier.
        val power = runCatching { context.getSystemService(PowerManager::class.java) }.getOrNull()
        val battery = runCatching { context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED)) }.getOrNull()
        val level = battery?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = battery?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
        val manager = runCatching { context.getSystemService(ConnectivityManager::class.java) }.getOrNull()
        val capabilities = runCatching {
            @Suppress("DEPRECATION")
            manager?.allNetworks?.mapNotNull { manager.getNetworkCapabilities(it) }?.firstOrNull {
                it.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                    it.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            }
        }.getOrNull()
        val type = when {
            capabilities == null -> if (manager == null) "unknown" else "none"
            capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "wifi"
            capabilities.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "cellular"
            capabilities.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> "ethernet"
            else -> "other"
        }
        val operator = if (type == "cellular") runCatching {
            context.getSystemService(TelephonyManager::class.java)
                ?.createForSubscriptionId(SubscriptionManager.getDefaultDataSubscriptionId())
                ?.networkOperator?.takeIf { it.matches(Regex("[0-9]{5,6}")) }
        }.getOrNull().orEmpty() else ""
        val attempt = history.snapshot().attempt
        history.problem(SupportProblemSnapshot(System.currentTimeMillis(), id, attempt?.profile ?: -1, reason,
            runCatching { power?.isInteractive }.getOrNull(), runCatching { power?.isDeviceIdleMode }.getOrNull(),
            runCatching { power?.isPowerSaveMode }.getOrNull(),
            battery?.getIntExtra(BatteryManager.EXTRA_PLUGGED, -1)?.takeIf { it >= 0 }?.let { it != 0 },
            if (level >= 0 && scale > 0) (level * 100 / scale).coerceIn(0, 100) else -1,
            runCatching { power?.isIgnoringBatteryOptimizations(context.packageName) }.getOrNull(),
            runCatching { context.getSystemService(ActivityManager::class.java)?.isBackgroundRestricted }.getOrNull(),
            type, capabilities?.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED),
            capabilities?.let { !it.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_SUSPENDED) }, operator,
            activeChannels.coerceIn(0, 500), attempt?.path.orEmpty(), recovering, offline, paused, observedScreenOffMode,
            vkAuthorized = attempt?.vkAuthorized, vkTeams = attempt?.vkTeams == true))
    }

    suspend fun report(context: Context): List<DeviceCheckItem> {
        initialize(context)
        val snapshot = recorder?.snapshot() ?: SupportHistorySnapshot()
        val formatter = SimpleDateFormat("dd.MM.yyyy HH:mm:ss.SSS Z", Locale.ROOT)
        fun time(ms: Long) = if (ms > 0) formatter.format(Date(ms)) else "не зафиксировано"
        val attempt = snapshot.attempt
        val attemptDetails = if (attempt == null) "Попытки ещё не записаны." else buildString {
            append("Попытка=${attempt.id}; профиль=${attempt.profile + 1}; начало=${time(attempt.startedAt)}; окончание=${time(attempt.endedAt)}; ")
            append("режим=${connectionModeTitle(attempt.streamOnly)}; MASQUE=${attempt.masque}; ")
            append("режим ВК при запуске=${if (attempt.vkTeams) "Без аккаунта (ВК Teams)" else vkCallModeTitle(attempt.vkAuthorized)}; ")
            append("результат=${attempt.result}; завершение=${attempt.endReason}; максимум активных каналов=${attempt.maxChannels}; ")
            append("последний наблюдаемый путь=${connectionPathTitle(attempt.path) ?: "не зафиксирован"}; этап=${attempt.stage.ifEmpty { "не зафиксирован" }}; ошибка канала=${attempt.failure.ifEmpty { "не зафиксирована" }}. ")
            snapshot.lastResponse?.let { response ->
                append("Последний ответ сервера: профиль=${response.profile + 1}, путь=${connectionPathTitle(response.path)}, время=${time(response.time)}. ")
            }
            append("Активные каналы и ответ сервера не доказывают работоспособность пользовательского трафика. Ошибка отдельного канала не является итогом всей попытки. Незавершённая запись после перезапуска означает только отсутствие сохранённого окончания; время и причина завершения неизвестны.")
        }
        val problem = snapshot.problem
        return listOf(
            DeviceCheckItem("Сохранённый снимок при обнаружении проблемы", problem?.let { time(it.time) } ?: "нет записи",
                problem?.let { p ->
                    "Попытка=${p.attemptId}; профиль=${if (p.profile >= 0) (p.profile + 1).toString() else "нет"}; причина=${p.reason}; " +
                        "режим ВК при сбое=${if (p.vkTeams) "Без аккаунта (ВК Teams)" else vkCallModeTitle(p.vkAuthorized)}; " +
                        "экран=${p.interactive}; Doze=${p.doze}; экономия=${p.savingPower}; зарядка=${p.charging}; батарея=${p.batteryPercent.takeIf { it >= 0 } ?: "недоступно"}%; " +
                        "режим выключенного экрана=${p.screenOffMode}; без ограничения батареи=${p.batteryUnrestricted}; ограничен в фоне=${p.backgroundRestricted}; физическая сеть=${p.networkType}; " +
                        "validated=${p.networkValidated}; suspended=${p.networkSuspended}; оператор MCC/MNC=${p.operatorCode.ifEmpty { "недоступно" }}; " +
                        "активных каналов=${p.activeChannels}; путь=${connectionPathTitle(p.path) ?: "не зафиксирован"}; recovery=${p.recovering}; offline=${p.offline}; pause=${p.paused}. " +
                        "Это состояние в момент обнаружения приложением, до остановки транспорта. При нескольких физических сетях показана одна доступная; сеть конкретного канала не устанавливается. При внезапном завершении всего процесса снять новый снимок невозможно."
                } ?: "Проблемы ещё не зафиксированы приложением. Текущее состояние приведено в других пунктах отчёта.", severity = DeviceCheckSeverity.Info),
            DeviceCheckItem("Сохранённая последняя попытка подключения", attempt?.result?.name ?: "нет записей",
                "$attemptDetails Хранение: $storageStatus. Запись выполняется в фоне; при внезапном завершении последние изменения могли не сохраниться.", severity = DeviceCheckSeverity.Info),
            DeviceCheckItem("Хронология соединения и восстановления", "событий: ${snapshot.entries.size}, максимум 50",
                snapshot.entries.joinToString("\n") { event ->
                    "${time(event.time)}: ${event.kind}; попытка=${event.attemptId}; профиль=${if (event.profile >= 0) (event.profile + 1).toString() else "не задан"}" +
                        (if (event.path.isEmpty()) "" else "; путь=${connectionPathTitle(event.path)}") +
                        (if (event.stage.isEmpty()) "" else "; этап=${event.stage}; ошибка=${event.failure}")
                }.ifEmpty { "События ещё не записаны." } +
                    "\nПорядок — порядок наблюдения приложением. Часы устройства могут меняться. Событие приостановки сети не подтверждает мобильный звонок; история звонков не читается.",
                severity = DeviceCheckSeverity.Info),
        )
    }
}

internal fun supportStopReason(reason: TunnelStopReason): SupportAttemptReason = when (reason) {
    TunnelStopReason.User -> SupportAttemptReason.USER
    TunnelStopReason.Shortcut -> SupportAttemptReason.SHORTCUT
    TunnelStopReason.VpnStoppedExternally -> SupportAttemptReason.VPN_EXTERNAL
    TunnelStopReason.VpnSlotUnavailable -> SupportAttemptReason.SETTINGS
    TunnelStopReason.ProxyCapturedByVpn, TunnelStopReason.VpnSlotTransferred,
    TunnelStopReason.VpnInterfaceLost -> SupportAttemptReason.VPN_EXTERNAL
    TunnelStopReason.NetworkRecoveryFailed, TunnelStopReason.WakeRecoveryFailed -> SupportAttemptReason.RESTORE_FAILED
    TunnelStopReason.CriticalError -> SupportAttemptReason.CRITICAL
    TunnelStopReason.CaptchaCancelled -> SupportAttemptReason.CAPTCHA
    TunnelStopReason.TrustedWifi -> SupportAttemptReason.TRUSTED_WIFI
    TunnelStopReason.RestoreFailed -> SupportAttemptReason.RESTORE_FAILED
    TunnelStopReason.ServiceDestroyed -> SupportAttemptReason.SERVICE_DESTROYED
    TunnelStopReason.AccessExpired -> SupportAttemptReason.ACCESS_EXPIRED
}
