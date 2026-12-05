package com.wdtt.plus

import kotlin.math.abs
import java.util.Locale

internal fun serverClockDiagnosticItem(output: String, startedWallMs: Long, endedWallMs: Long, elapsedMs: Long): DeviceCheckItem {
    val stamps = output.lineSequence().filter { it.startsWith("WDTT_DIAG_CLOCK_MS=") }
        .map { it.substringAfter('=').toLongOrNull()?.takeIf { value -> value in 1..253402300799000L } }.toList()
    val server = stamps.singleOrNull()
    if (server == null || elapsedMs < 0 || abs((endedWallMs - startedWallMs) - elapsedMs) > 1_000) {
        return DeviceCheckItem("Разница времени телефон ↔ VPS", "не определена",
            "Сервер не вернул однозначную метку времени либо часы телефона изменились во время запроса. Результат не подставляется из часового пояса.", severity = DeviceCheckSeverity.Info)
    }
    // The server timestamp was sampled somewhere between request and response.
    // The shell timestamp has second precision; allow a full second on that side.
    val lower = server - (startedWallMs + elapsedMs)
    val upper = server + 999 - startedWallMs
    val middle = lower + (upper - lower) / 2
    val uncertainty = (upper - lower) / 2
    val warning = lower > 5_000 || upper < -5_000
    fun seconds(ms: Long) = String.format(Locale.ROOT, "%.1f", ms / 1000.0)
    return DeviceCheckItem("Разница времени телефон ↔ VPS", "${if (middle >= 0) "+" else ""}${seconds(middle)} с ±${seconds(uncertainty)} с",
        "Знак плюс: часы VPS впереди телефона. Интервал возможного отклонения: ${seconds(lower)}…${seconds(upper)} с; запрос занял $elapsedMs мс. Учитываются задержка запроса и точность метки. Это не измерение NTP; широкая погрешность не позволяет подтвердить небольшое расхождение.",
        recommendation = if (warning) "Проверьте автоматическую настройку времени телефона и синхронизацию NTP сервера." else "",
        severity = if (warning) DeviceCheckSeverity.Warning else DeviceCheckSeverity.Info)
}
