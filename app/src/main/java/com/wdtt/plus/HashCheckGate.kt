package com.wdtt.plus

import android.content.Context
import java.io.Closeable

internal fun hashCheckRetryDelay(last: Long, now: Long): Long =
    if (last <= 0) 0 else (30_000L - (now - last).coerceAtLeast(0)).coerceAtLeast(0)

internal class HashCheckPaused(message: String) : IllegalStateException(message)

/** Global to anonymous checks in the UI process; survives reopening the dialog. */
internal object HashCheckGate {
    private var active = false
    @Synchronized fun acquire(context: Context): Closeable {
        if (active) throw HashCheckPaused("Проверка уже выполняется. Дождитесь её завершения.")
        val prefs = context.getSharedPreferences("hash-check-pacing-v1", Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        val previous = prefs.getLong("last_start", 0)
        if (previous > now) check(prefs.edit().putLong("last_start", now).commit())
        if (hashCheckRetryDelay(previous, now) > 0) throw HashCheckPaused("Проверка запускалась недавно. Подождите до 30 секунд перед повтором.")
        check(prefs.edit().putLong("last_start", now).commit()) { "Не удалось сохранить состояние проверки. Повторите позже." }
        active = true
        return Closeable { synchronized(this) { active = false } }
    }
}
