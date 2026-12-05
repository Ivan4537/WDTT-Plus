package com.wdtt.plus.ui

import android.widget.Toast
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.wdtt.plus.MAX_PERIODIC_RESTART_MINUTES
import com.wdtt.plus.SavedUiSetting
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.PeriodicRestartSetting
import com.wdtt.plus.BootRestoreMode
import com.wdtt.plus.normalizePeriodicRestartMinutes

@Composable
internal fun TunnelAutomationSettings(settingsStore: SettingsStore) {
    val context = LocalContext.current
    val savedRestore by settingsStore.bootRestoreUiSetting.collectAsStateWithLifecycle()
    val savedRestart by settingsStore.periodicRestartUiSetting.collectAsStateWithLifecycle()
    val restore = rememberImmediateSetting(settingsStore to "bootRestoreMode", savedRestore ?: SavedUiSetting(BootRestoreMode.OFF, 0L))
    val restart = rememberImmediateSetting(settingsStore to "periodicRestart", savedRestart ?: SavedUiSetting(PeriodicRestartSetting(), 0L))
    var showTimer by rememberSaveable { mutableStateOf(false) }
    var showBootMode by rememberSaveable { mutableStateOf(false) }
    var helpTopic by rememberSaveable { mutableStateOf<String?>(null) }
    val saveFailed = {
        Toast.makeText(context.applicationContext, "Не удалось сохранить настройку. Попробуйте ещё раз.", Toast.LENGTH_LONG).show()
    }

    AutomationSettingRow(
        title = when (restore.value) {
            BootRestoreMode.OFF -> "Автозапуск выключен"
            BootRestoreMode.PREVIOUS -> "Автозапуск прежнего VPN"
            BootRestoreMode.ALWAYS -> "Автозапуск всегда"
        },
        subtitle = when (restore.value) {
            BootRestoreMode.OFF -> "После перезагрузки · подключение вручную"
            BootRestoreMode.PREVIOUS -> "После перезагрузки · если был включён"
            BootRestoreMode.ALWAYS -> "После каждой перезагрузки · прежний профиль"
        },
        onClick = { if (savedRestore != null) showBootMode = true },
    ) {
        Text("›", style = MaterialTheme.typography.titleLarge)
    }
    AutomationSettingRow(
        title = if (restart.value.enabled) "Перезапуск включён" else "Перезапуск выключен",
        subtitle = if (restart.value.enabled) "Каждые ${formatSleepTimerDuration(restart.value.minutes)} · изменить" else
            if (restart.value.minutes > 0) "Сохранён интервал ${formatSleepTimerDuration(restart.value.minutes)}" else "Выбрать интервал на круговом таймере",
        onClick = { if (savedRestart != null) showTimer = true },
    ) {
        Switch(checked = restart.value.enabled, enabled = savedRestart != null,
            onCheckedChange = { enabled ->
                if (enabled && restart.value.minutes == 0) showTimer = true
                else restart.change(restart.value.copy(enabled = enabled), settingsStore.uiSettingWriteScope,
                    settingsStore::savePeriodicRestartSetting, saveFailed)
            }, modifier = Modifier.remoteSwitchFocus(enabled = savedRestart != null).sizeIn(minWidth = 48.dp))
    }

    if (showBootMode) {
        BootRestoreModeDialog(initialMode = restore.value, onApply = { mode ->
            restore.change(mode, settingsStore.uiSettingWriteScope, settingsStore::saveBootRestoreMode, saveFailed)
            showBootMode = false
        }, onHelp = { helpTopic = "boot" }, onDismiss = { showBootMode = false })
    }
    if (showTimer) {
        PeriodicRestartDialog(initialMinutes = restart.value.minutes,
            onApply = { minutes ->
                restart.change(PeriodicRestartSetting(enabled = minutes > 0, minutes = minutes),
                    settingsStore.uiSettingWriteScope, settingsStore::savePeriodicRestartSetting, saveFailed)
                showTimer = false
            }, onHelp = { helpTopic = "restart" }, onDismiss = { showTimer = false })
    }
    helpTopic?.let { topic ->
        AutomationHelpDialog(topic, restore.value, onDismiss = { helpTopic = null })
    }
}

@Composable
private fun AutomationHelpDialog(topic: String, mode: BootRestoreMode, onDismiss: () -> Unit) {
    val modeText = when (mode) {
        BootRestoreMode.OFF -> "Сейчас выключен: после перезагрузки подключение запускается вручную."
        BootRestoreMode.PREVIOUS -> "В режиме «Если был включён» восстановится только подключение, работавшее до перезагрузки. Ручное отключение отменяет восстановление."
        BootRestoreMode.ALWAYS -> "В режиме «Всегда» подключение запускается после каждой перезагрузки, даже если было выключено. Ручное отключение действует до следующей перезагрузки."
    }
    SettingsHelpDialog(
        title = if (topic == "boot") "Автозапуск" else "Перезапуск по таймеру",
        paragraphs = if (topic == "boot") listOf(
            "Как работает\n$modeText Используется последний запущенный профиль, даже если в меню выбран другой. Если подключений ещё не было — выбранный профиль.",
            "Условия запуска\nПосле первой разблокировки приложение дождётся сети. Доверенные Wi-Fi и экономия батареи продолжают действовать; VPN другого приложения не отключается. Первое VPN-разрешение и капча требуют вашего участия. На некоторых телефонах нужно разрешить автозапуск и фоновую работу. После принудительной остановки откройте приложение.",
        ) else listOf(
            "Выбор времени\nИнтервал задаётся на круге, как у таймера экономии: от 0 минут до 24 часов. 0 минут выключает перезапуск. Переключатель сохраняет выбранное время при выключении; включение или изменение интервала начинает отсчёт заново.",
            "Работа таймера\nПерезапускается только работающее подключение; звонки и загрузки могут прерваться. Во время сна, доверенной Wi-Fi, капчи, отсутствия сети или другого восстановления таймер ждёт. После ручного отключения он не включает соединение. Android может выполнить перезапуск позже, особенно в глубоком сне; перезапуск приложения не сбрасывает отсчёт.",
        ),
        onDismiss = onDismiss,
    )
}

@Composable
private fun BootRestoreModeDialog(initialMode: BootRestoreMode, onApply: (BootRestoreMode) -> Unit,
    onHelp: () -> Unit, onDismiss: () -> Unit) {
    var selected by rememberSaveable(initialMode) { mutableStateOf(initialMode) }
    val options = listOf(
        BootRestoreMode.OFF to ("Выключен" to "Подключение после перезагрузки запускается вручную. Режим по умолчанию."),
        BootRestoreMode.PREVIOUS to ("Если был включён" to "Восстановить прежний профиль, только если подключение работало перед перезагрузкой."),
        BootRestoreMode.ALWAYS to ("Всегда" to "Запускать последний использованный профиль после каждой перезагрузки, даже если подключение было выключено."),
    )
    SettingsDialogLayout(title = "Автозапуск", onDismiss = onDismiss, onHelp = onHelp,
        footer = { Button(onClick = { onApply(selected) }) { Text("Сохранить") } }) {
        options.forEach { (mode, presentation) ->
            Row(Modifier.fillMaxWidth().remoteFocusOutline(RoundedCornerShape(8.dp))
                .clickable { selected = mode }.padding(vertical = 6.dp), verticalAlignment = Alignment.Top) {
                RadioButton(selected = selected == mode, onClick = { selected = mode })
                Column(Modifier.weight(1f).padding(start = 8.dp)) {
                    Text(presentation.first, fontWeight = FontWeight.SemiBold)
                    Text(presentation.second, style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
    }
}

@Composable
private fun AutomationSettingRow(
    title: String, subtitle: String, onClick: (() -> Unit)? = null,
    trailing: @Composable () -> Unit,
) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).then(if (onClick != null) Modifier
            .remoteFocusOutline(RoundedCornerShape(8.dp)).clickable(onClick = onClick) else Modifier)
            .padding(end = 4.dp, top = 6.dp, bottom = 6.dp)) {
            Text(title, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.SemiBold)
            Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, lineHeight = 15.sp)
        }
        trailing()
    }
}

@Composable
internal fun PeriodicRestartDialog(initialMinutes: Int, onApply: (Int) -> Unit, onHelp: () -> Unit, onDismiss: () -> Unit) {
    var minutes by rememberSaveable(initialMinutes) { mutableIntStateOf(normalizePeriodicRestartMinutes(initialMinutes)) }
    SettingsDialogLayout(title = "Перезапуск по таймеру", onDismiss = onDismiss, onHelp = onHelp, footer = {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            TextButton(onClick = { minutes = 0 }) { Text("Выключить") }
            Button(onClick = { onApply(minutes) }) { Text("Применить") }
        }
    }) {
        Text("Выберите интервал перезапуска",
            modifier = Modifier.fillMaxWidth(), textAlign = TextAlign.Center)
        Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
            DurationTimerDial(minutes, "Круговой таймер перезапуска подключения",
                if (minutes == 0) "выключен" else "между перезапусками", { minutes = normalizePeriodicRestartMinutes(it) })
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
            OutlinedButton(onClick = { minutes = adjustSleepTimerHours(minutes, -1) }, enabled = minutes > 0) { Text("−1 ч") }
            Spacer(Modifier.width(12.dp))
            OutlinedButton(onClick = { minutes = adjustSleepTimerHours(minutes, 1) }, enabled = minutes < MAX_PERIODIC_RESTART_MINUTES) { Text("+1 ч") }
        }
        Text("Во время паузы и без сети перезапуск откладывается. Текущие соединения могут прерваться.",
            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}
