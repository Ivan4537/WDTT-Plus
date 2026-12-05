package com.wdtt.plus

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.ShortcutInfo
import android.content.pm.ShortcutManager
import android.graphics.drawable.Icon
import android.net.VpnService
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.lifecycleScope
import com.wdtt.plus.ui.SettingsDialogLayout
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.withTimeout

internal const val ACTION_TUNNEL_CONNECT = "com.wdtt.plus.action.CONNECT"
internal const val ACTION_TUNNEL_DISCONNECT = "com.wdtt.plus.action.DISCONNECT"
internal const val EXTRA_IDEMPOTENT_CONNECT = "idempotent_connect"
internal const val EXTRA_CONTROL_GENERATION = "control_generation"
internal const val EXTRA_DISCONNECT_FROM_SHORTCUT = "disconnect_from_shortcut"

internal object TunnelControlShortcuts {
    fun label(command: TunnelControlCommand): String = when (command) {
        TunnelControlCommand.CONNECT -> "Подключить"
        TunnelControlCommand.DISCONNECT -> "Отключить"
    }

    fun intent(context: Context, command: TunnelControlCommand): Intent =
        Intent(context, TunnelControlActivity::class.java).setAction(when (command) {
            TunnelControlCommand.CONNECT -> ACTION_TUNNEL_CONNECT
            TunnelControlCommand.DISCONNECT -> ACTION_TUNNEL_DISCONNECT
        })

    fun info(context: Context, command: TunnelControlCommand): ShortcutInfo =
        ShortcutInfo.Builder(context, if (command == TunnelControlCommand.CONNECT) "tunnel_connect" else "tunnel_disconnect")
            .setShortLabel(label(command))
            .setLongLabel("${label(command)} TARVIS")
            .setIcon(Icon.createWithResource(context, if (command == TunnelControlCommand.CONNECT)
                R.drawable.ic_shortcut_connect else R.drawable.ic_shortcut_disconnect))
            .setIntent(intent(context, command)).build()

}

/** Public commands carry no settings or credentials; the app reads its own selected profile. */
class TunnelControlActivity : ComponentActivity() {
    private var awaitingPermission = false
    private var startGeneration = -1L
    private val vpnPermissionLauncher = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        awaitingPermission = false
        if (result.resultCode == Activity.RESULT_OK) execute(TunnelControlCommand.CONNECT) else finish()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        awaitingPermission = savedInstanceState?.getBoolean("awaiting_vpn_permission") == true
        startGeneration = savedInstanceState?.getLong(EXTRA_CONTROL_GENERATION)
            ?: TunnelAutomationRuntime.journal(applicationContext).snapshot().generation
        when (intent.action) {
            Intent.ACTION_CREATE_SHORTCUT -> showShortcutChooser()
            ACTION_TUNNEL_CONNECT -> if (!awaitingPermission) execute(TunnelControlCommand.CONNECT)
            ACTION_TUNNEL_DISCONNECT -> execute(TunnelControlCommand.DISCONNECT)
            else -> finish()
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        outState.putBoolean("awaiting_vpn_permission", awaitingPermission)
        outState.putLong(EXTRA_CONTROL_GENERATION, startGeneration)
        super.onSaveInstanceState(outState)
    }

    private fun execute(command: TunnelControlCommand) {
        lifecycleScope.launch {
            try {
                if (command == TunnelControlCommand.CONNECT &&
                    !TunnelAutomationRuntime.journal(applicationContext).snapshot().canAcceptControlStart(startGeneration)
                ) {
                    finish()
                    return@launch
                }
                var decision = TunnelControlDecision.NO_OP
                withTimeout(TunnelStopCoordinator.DEFAULT_TIMEOUT_MS + 2_000L) {
                    do {
                        decision = tunnelControlDecision(command,
                            running = TunnelManager.running.value,
                            starting = TunnelManager.transition.value == TunnelTransition.STARTING ||
                                TunnelService.hasPendingConnection,
                            stopping = TunnelManager.transition.value == TunnelTransition.STOPPING ||
                                TunnelService.isConnectionStopping,
                            waiting = TrustedWifiManager.state.value.waiting,
                            desiredProfile = TunnelAutomationRuntime.journal(applicationContext).snapshot().profile)
                        if (decision == TunnelControlDecision.WAIT_FOR_STOP) delay(100L)
                    } while (decision == TunnelControlDecision.WAIT_FOR_STOP)
                }
                when (decision) {
                    TunnelControlDecision.STOP -> {
                        TunnelAutomationRuntime.journal(applicationContext).stop()
                        TunnelAutomationRuntime.cancelRestart(applicationContext)
                        startService(Intent(this@TunnelControlActivity, TunnelService::class.java).setAction("STOP")
                            .putExtra(EXTRA_DISCONNECT_FROM_SHORTCUT, true))
                    }
                    TunnelControlDecision.START -> {
                        val start = buildTunnelStartIntentFromSettings(this@TunnelControlActivity)
                        if (!TunnelAutomationRuntime.journal(applicationContext).snapshot().canAcceptControlStart(startGeneration)) {
                            finish()
                            return@launch
                        }
                        if (start == null) {
                            Toast.makeText(this@TunnelControlActivity, "Заполните настройки подключения в TARVIS", Toast.LENGTH_LONG).show()
                            startActivity(Intent(this@TunnelControlActivity, MainActivity::class.java))
                        } else {
                            val permission = if (tunnelModeNeedsVpnPermission(start.getStringExtra("tunnel_mode")))
                                VpnService.prepare(this@TunnelControlActivity) else null
                            if (permission != null) {
                                awaitingPermission = true
                                vpnPermissionLauncher.launch(permission)
                                return@launch
                            }
                            startForegroundService(start.putExtra(EXTRA_IDEMPOTENT_CONNECT, true)
                                .putExtra(EXTRA_CONTROL_GENERATION, startGeneration))
                        }
                    }
                    TunnelControlDecision.NO_OP, TunnelControlDecision.WAIT_FOR_STOP -> {
                        if (command == TunnelControlCommand.DISCONNECT) {
                            // Also invalidate a CONNECT currently waiting for VPN permission.
                            TunnelAutomationRuntime.journal(applicationContext).stop()
                            TunnelAutomationRuntime.cancelRestart(applicationContext)
                        }
                    }
                }
            } catch (_: TimeoutCancellationException) {
                Toast.makeText(this@TunnelControlActivity, "Отключение ещё не завершено. Повторите подключение", Toast.LENGTH_LONG).show()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                Toast.makeText(this@TunnelControlActivity, "Не удалось выполнить команду. Откройте TARVIS", Toast.LENGTH_LONG).show()
            }
            finish()
        }
    }

    private fun showShortcutChooser() {
        setContent {
            val store = remember { SettingsStore(this@TunnelControlActivity) }
            val theme by store.themeMode.collectAsStateWithLifecycle(initialValue = "system")
            val palette by store.themePalette.collectAsStateWithLifecycle(initialValue = "indigo")
            val dynamic by store.dynamicColorUiSetting.collectAsStateWithLifecycle()
            WDTTTheme(theme, dynamic?.value ?: false, palette) {
                SettingsDialogLayout(title = "Ярлык TARVIS", onDismiss = { finish() }) {
                    Text("Выберите действие. Подключение использует выбранный в приложении профиль.")
                    TunnelControlCommand.entries.forEach { command ->
                        OutlinedButton(modifier = Modifier.fillMaxWidth(), onClick = { returnShortcut(command) }) {
                            Text(TunnelControlShortcuts.label(command))
                        }
                    }
                }
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun returnShortcut(command: TunnelControlCommand) {
        val result = getSystemService(ShortcutManager::class.java)
            ?.createShortcutResultIntent(TunnelControlShortcuts.info(this, command)) ?: Intent()
        // MacroDroid and other legacy shortcut pickers read these result fields.
        result.putExtra(Intent.EXTRA_SHORTCUT_INTENT, TunnelControlShortcuts.intent(this, command))
            .putExtra(Intent.EXTRA_SHORTCUT_NAME, "${TunnelControlShortcuts.label(command)} TARVIS")
            .putExtra(Intent.EXTRA_SHORTCUT_ICON_RESOURCE,
                Intent.ShortcutIconResource.fromContext(this, R.mipmap.ic_launcher))
        setResult(Activity.RESULT_OK, result)
        finish()
    }
}
