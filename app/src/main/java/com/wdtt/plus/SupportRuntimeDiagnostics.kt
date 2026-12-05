package com.wdtt.plus

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.Build
import android.os.PowerManager
import android.os.Process
import android.os.SystemClock
import java.io.File
import java.io.InputStream
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private fun diagnosticSha256(open: () -> InputStream): String = runCatching {
    val digest = MessageDigest.getInstance("SHA-256")
    open().use { input ->
        val buffer = ByteArray(64 * 1024)
        while (true) {
            val size = input.read(buffer)
            if (size < 0) break
            digest.update(buffer, 0, size)
        }
    }
    digest.digest().joinToString("") { "%02x".format(it) }
}.getOrDefault("недоступно")

internal suspend fun collectSupportRuntimeDiagnostics(context: Context): List<DeviceCheckItem> =
    withContext(Dispatchers.IO) {
        val now = System.currentTimeMillis()
        val time = SimpleDateFormat("dd.MM.yyyy HH:mm:ss Z", Locale.ROOT)
        val power = context.getSystemService(PowerManager::class.java)
        val battery = runCatching { context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED)) }.getOrNull()
        val level = battery?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = battery?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
        val charge = if (level >= 0 && scale > 0) "${level * 100 / scale}%" else "недоступно"
        val info = context.applicationInfo
        val items = mutableListOf(
            DeviceCheckItem(
                title = "Снимок процесса и питания",
                status = time.format(Date(now)),
                details = "Часовой пояс=${TimeZone.getDefault().id}; PID=${Process.myPid()}; " +
                    "возраст процесса=${(SystemClock.elapsedRealtime() - Process.getStartElapsedRealtime()).coerceAtLeast(0L) / 1000} с; " +
                    "uptime устройства=${SystemClock.elapsedRealtime() / 1000} с; " +
                    "экран активен=${power?.isInteractive}; Doze=${power?.isDeviceIdleMode}; " +
                    "экономия=${power?.isPowerSaveMode}; батарея=$charge; " +
                    "внешнее питание=${battery?.getIntExtra(BatteryManager.EXTRA_PLUGGED, -1)?.let { if (it < 0) "недоступно" else (it != 0).toString() }}. " +
                    "Состояние экрана снято при проверке и не описывает экран в момент предыдущего сбоя.",
                severity = DeviceCheckSeverity.Info,
            ),
            DeviceCheckItem(
                title = "Тип установленного APK",
                status = installedApkAbiSummary(listOf(info.sourceDir) + info.splitSourceDirs.orEmpty()),
                details = "Определяется по libclient.so внутри установленного APK и его split-файлов; ABI телефона показывается отдельно.",
                severity = DeviceCheckSeverity.Info,
            ),
            DeviceCheckItem(
                title = "Идентичность установленной сборки",
                status = "SHA-256",
                details = "base.apk=${diagnosticSha256 { File(info.sourceDir).inputStream() }}; " +
                    "libclient.so=${diagnosticSha256 { File(info.nativeLibraryDir, "libclient.so").inputStream() }}; " +
                    "встроенный wdtt-server=${diagnosticSha256 { context.assets.open("server") }}. " +
                    "Контрольные суммы позволяют различить сборки с одинаковым номером версии.",
                severity = DeviceCheckSeverity.Info,
            ),
            DeviceCheckItem(
                title = "Состояние транспорта и восстановления",
                status = if (TunnelManager.running.value) "запущен" else "остановлен",
                details = TunnelManager.supportRuntimeSnapshot(now).joinToString(". ") +
                    ". Отсутствие нового трафика в простое само по себе не доказывает сбой. Данные относятся к текущему процессу.",
                severity = DeviceCheckSeverity.Info,
            ),
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val records = runCatching {
                context.getSystemService(ActivityManager::class.java)
                    ?.getHistoricalProcessExitReasons(context.packageName, 0, 32)
                    ?.filter { it.processName == context.packageName && it.timestamp in (now - 7L * 86_400_000L)..now }
                    ?.sortedByDescending { it.timestamp }
            }.getOrNull()
            items += DeviceCheckItem(
                title = "История завершений TARVIS",
                status = records?.let { "за 7 дней: ${it.size}, показано ${minOf(it.size, 8)}" } ?: "недоступна",
                details = records?.take(8)?.joinToString(" | ") { record ->
                    val category = classifyProcessExit(ProcessExitRecord(record.timestamp, record.reason))
                    val marker = Regex("o-kill\\(\\d+\\)", RegexOption.IGNORE_CASE).find(record.description.orEmpty())?.value.orEmpty()
                    "${time.format(Date(record.timestamp))}: $category, reason=${record.reason}, status=${record.status}, importance=${record.importance}${if (marker.isEmpty()) "" else ", $marker"}"
                }?.ifBlank { "В возвращённой Android истории нет завершений основного процесса за этот период." }
                    ?: "Android не предоставил историю. Проверяются только процессы TARVIS; произвольные описания и трассировки не включаются.",
                recommendation = "Android возвращает ограниченную историю: отсутствие записи не доказывает отсутствие сбоя. Внутренний код производителя не объясняет, почему прошивка завершила процесс.",
                severity = DeviceCheckSeverity.Info,
            )
        }
        items + SupportConnectionHistory.report(context)
    }
