package com.wdtt.plus

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.SystemClock
import android.provider.Settings
import android.util.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout

internal const val ACTION_RESTORE_AFTER_BOOT = "com.wdtt.plus.action.RESTORE_AFTER_BOOT"
internal const val ACTION_PERIODIC_RESTART = "com.wdtt.plus.action.PERIODIC_RESTART"
internal const val EXTRA_AUTOMATION_GENERATION = "automation_generation"
internal const val EXTRA_RESTART_DEADLINE = "restart_deadline_elapsed_ms"

internal object TunnelAutomationRuntime {
    @Volatile private var journal: TunnelAutomationJournal? = null

    fun journal(context: Context): TunnelAutomationJournal = journal ?: synchronized(this) {
        journal ?: run {
            val prefs = context.applicationContext.getSharedPreferences("tunnel_automation_runtime", Context.MODE_PRIVATE)
            TunnelAutomationJournal(object : TunnelAutomationPersistence {
                override fun read() = TunnelAutomationState(
                    profile = prefs.getInt("profile", -1).takeIf { it in 0 until VPN_PROFILE_COUNT },
                    generation = prefs.getLong("generation", 0L),
                    bootCount = prefs.getInt("boot_count", -1),
                    restartElapsedMs = prefs.getLong("restart_elapsed_ms", 0L),
                    intervalMinutes = normalizePeriodicRestartMinutes(prefs.getInt("interval_minutes", 0)),
                    confirmed = prefs.getBoolean("confirmed", false),
                    lastProfile = prefs.getInt("last_profile", prefs.getInt("profile", -1))
                        .takeIf { it in 0 until VPN_PROFILE_COUNT },
                    bootRestorePending = prefs.getBoolean("boot_restore_pending", false),
                    restartRevision = prefs.getLong("restart_revision", 0L),
                )

                override fun write(state: TunnelAutomationState) {
                    // A stop must be durable before a queued boot/alarm can be accepted.
                    check(prefs.edit().putInt("profile", state.profile ?: -1)
                        .putLong("generation", state.generation)
                        .putInt("boot_count", state.bootCount)
                        .putLong("restart_elapsed_ms", state.restartElapsedMs)
                        .putInt("interval_minutes", state.intervalMinutes)
                        .putBoolean("confirmed", state.confirmed)
                        .putInt("last_profile", state.lastProfile ?: -1)
                        .putBoolean("boot_restore_pending", state.bootRestorePending)
                        .putLong("restart_revision", state.restartRevision).commit()) {
                        "Не удалось сохранить состояние автоматического подключения"
                    }
                }
            }).also { journal = it }
        }
    }

    fun bootCount(context: Context): Int =
        Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT, -1)

    fun cancelRestart(context: Context) {
        context.getSystemService(AlarmManager::class.java)?.cancel(restartIntent(context))
    }

    fun scheduleRestart(context: Context, state: TunnelAutomationState, deadline: Long, retryAfterMs: Long = 0L) {
        val intent = restartIntent(context, state.generation, deadline)
        // Inexact alarms need no exact-alarm permission or permanent CPU lock.
        context.getSystemService(AlarmManager::class.java)?.setAndAllowWhileIdle(
            AlarmManager.ELAPSED_REALTIME_WAKEUP,
            maxOf(deadline, SystemClock.elapsedRealtime() + maxOf(1_000L, retryAfterMs)),
            intent,
        )
    }

    private fun restartIntent(context: Context, generation: Long = 0L, deadline: Long = 0L): PendingIntent =
        PendingIntent.getBroadcast(context, 42,
            Intent(context, TunnelRestartReceiver::class.java).setAction(ACTION_PERIODIC_RESTART)
                .putExtra(EXTRA_AUTOMATION_GENERATION, generation)
                .putExtra(EXTRA_RESTART_DEADLINE, deadline),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
}

class TunnelBootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return
        val pending = goAsync()
        val app = context.applicationContext
        CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
            try {
                withTimeout(8_000L) {
                    val mode = SettingsStore(app).readBootRestoreMode()
                    val state = TunnelAutomationRuntime.journal(app).snapshot()
                    if (state.canRestoreAfterBoot(mode, TunnelAutomationRuntime.bootCount(app))) {
                        app.startForegroundService(Intent(app, TunnelService::class.java)
                            .setAction(ACTION_RESTORE_AFTER_BOOT)
                            .putExtra(EXTRA_AUTOMATION_GENERATION, state.generation))
                    }
                }
            } catch (_: Exception) {
                Log.w("TunnelAutomation", "Автовосстановление после загрузки недоступно; подключитесь из приложения")
            } finally {
                pending.finish()
            }
        }
    }
}

class TunnelRestartReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == ACTION_PERIODIC_RESTART) {
            // An alarm may only address an existing service. It cannot resurrect a stopped VPN.
            TunnelService.deliverPeriodicRestartAlarm(
                intent.getLongExtra(EXTRA_AUTOMATION_GENERATION, -1L),
                intent.getLongExtra(EXTRA_RESTART_DEADLINE, -1L),
            )
        }
    }
}
