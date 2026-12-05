package com.wdtt.plus.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.wdtt.plus.*
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun ClientLimitFields(quota: String, down: String, up: String, onQuota: (String) -> Unit, onDown: (String) -> Unit, onUp: (String) -> Unit,
    split: Boolean = false, quotaDown: String = "0", quotaUp: String = "0", onSplit: (Boolean) -> Unit = {}, onQuotaDown: (String) -> Unit = {}, onQuotaUp: (String) -> Unit = {}, directionalSupported: Boolean = false) {
    Text("Общая квота включает приём и отдачу. Смена режима сохраняет расход с момента включения или последнего сброса. Автоматического сброса нет. 0 — без ограничений.", style = MaterialTheme.typography.bodySmall)
    Row { FilterChip(selected = !split, onClick = { onSplit(false) }, label = { Text("Общая") }); Spacer(Modifier.width(8.dp)); FilterChip(selected = split, onClick = { onSplit(true) }, enabled = directionalSupported, label = { Text("Раздельно") }) }
    if (!directionalSupported) Text("Для раздельных квот обновите сервер.", style = MaterialTheme.typography.bodySmall)
    if (split) {
        LimitValueField("Приём, ГБ", quotaDown, 1_000_000_000, 1_000_000_000_000_000, listOf("0", "5", "10", "50", "100"), onQuotaDown)
        LimitValueField("Отдача, ГБ", quotaUp, 1_000_000_000, 1_000_000_000_000_000, listOf("0", "5", "10", "50", "100"), onQuotaUp)
        Text("Приём — на устройство, отдача — с устройства. Исчерпание одного направления может остановить TCP в обоих.", style = MaterialTheme.typography.bodySmall)
    } else LimitValueField("Трафик, ГБ", quota, 1_000_000_000, 1_000_000_000_000_000, listOf("0", "5", "10", "50", "100", "500"), onQuota)
    LimitValueField("Скачивание, Мбит/с", down, 1000, 10_000_000, listOf("0", "0.8", "1", "5", "10", "50", "100"), onDown)
    LimitValueField("Отдача, Мбит/с", up, 1000, 10_000_000, listOf("0", "0.8", "1", "5", "10", "50", "100"), onUp)
    Text("Скорость суммарная для всех потоков. 0,8 Мбит/с ≈ 100 КБ/с. Общий лимит сервера, если задан, продолжает действовать.", style = MaterialTheme.typography.bodySmall)
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun LimitValueField(title: String, value: String, multiplier: Long, maximum: Long, presets: List<String>, onChange: (String) -> Unit) {
    val valid = parseLimitValue(value, multiplier, maximum) != null
    OutlinedTextField(value = value, onValueChange = { onChange(it.take(20)) }, label = { Text(title) }, singleLine = true,
        isError = !valid, supportingText = if (!valid) ({ Text("Введите число от 0 до ${limitNumber(maximum, multiplier)}") }) else null,
        modifier = Modifier.fillMaxWidth())
    FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        presets.forEach { preset ->
            FilterChip(selected = parseLimitValue(value, multiplier, maximum) == parseLimitValue(preset, multiplier, maximum),
                onClick = { onChange(preset) }, label = { Text(if (preset == "0") "∞ Без ограничений" else preset.replace('.', ',')) })
        }
    }
}

internal fun limitsFromInputs(quota: String, down: String, up: String, split: Boolean = false, quotaDown: String = "0", quotaUp: String = "0", previous: ServerClientLimits = ServerClientLimits()): ServerClientLimits? {
    return ServerClientLimits(
        quotaMode = if (split) "split" else "total",
        downloadQuotaBytes = if (split) parseLimitValue(quotaDown, 1_000_000_000, 1_000_000_000_000_000) ?: return null else previous.downloadQuotaBytes,
        uploadQuotaBytes = if (split) parseLimitValue(quotaUp, 1_000_000_000, 1_000_000_000_000_000) ?: return null else previous.uploadQuotaBytes,
        quotaBytes = if (split) previous.quotaBytes else parseLimitValue(quota, 1_000_000_000, 1_000_000_000_000_000) ?: return null,
        downloadKbps = parseLimitValue(down, 1000, 10_000_000) ?: return null,
        uploadKbps = parseLimitValue(up, 1000, 10_000_000) ?: return null,
    )
}

@Composable
internal fun ServerClientLimitsDialog(client: ServerClientInfo, busy: Boolean, onDismiss: () -> Unit, onSave: (ServerClientLimits, Boolean) -> Unit) {
    val initial = client.limits
    var quota by rememberSaveable(client.password) { mutableStateOf(limitNumber(initial.quotaBytes, 1_000_000_000)) }
    var down by rememberSaveable(client.password) { mutableStateOf(limitNumber(initial.downloadKbps, 1000)) }
    var up by rememberSaveable(client.password) { mutableStateOf(limitNumber(initial.uploadKbps, 1000)) }
    var reset by rememberSaveable(client.password) { mutableStateOf(false) }
    var split by rememberSaveable(client.password) { mutableStateOf(initial.split) }
    var quotaDown by rememberSaveable(client.password) { mutableStateOf(limitNumber(initial.downloadQuotaBytes, 1_000_000_000)) }
    var quotaUp by rememberSaveable(client.password) { mutableStateOf(limitNumber(initial.uploadQuotaBytes, 1_000_000_000)) }
    val parsed = limitsFromInputs(quota, down, up, split, quotaDown, quotaUp, initial)
    BoundedAlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { DialogTitle("Трафик и скорость", onDismiss, enabled = !busy) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                ClientLimitFields(quota, down, up, { quota = it }, { down = it }, { up = it }, split, quotaDown, quotaUp, { split = it }, { quotaDown = it }, { quotaUp = it }, initial.version >= 2)
                if (initial.directionalState) Text("Учтённый приём: ${limitNumber(initial.downloadUsedBytes, 1_000_000_000)} ГБ · отдача: ${limitNumber(initial.uploadUsedBytes, 1_000_000_000)} ГБ")
                if (split && initial.unattributed > 0) Text("Старый расход без направления: ${volume(initial.unattributed)}. Он учитывается в обеих квотах до явного сброса.")
                Text("Израсходовано по квоте: ${limitNumber(initial.usedBytes, 1_000_000_000)} ГБ", fontWeight = FontWeight.Bold)
                if (initial.quotaHeld) Text("Передача приостановлена до завершения переноса", color = MaterialTheme.colorScheme.error)
                if (initial.exhausted) Text("Квота исчерпана", color = MaterialTheme.colorScheme.error)
                Row { Checkbox(checked = reset, onCheckedChange = { reset = it }, enabled = !busy); Text("Начать отсчёт квоты заново", modifier = Modifier.padding(top = 12.dp)) }
                if (reset) Text("При сохранении расход квоты станет нулевым, пауза сверки расхода завершится. Обычная статистика сохранится.", style = MaterialTheme.typography.bodySmall)
                if (initial.events.isNotEmpty()) {
                    HorizontalDivider()
                    Text("Журнал", fontWeight = FontWeight.Bold)
                    initial.events.asReversed().forEach { event ->
                        val date = SimpleDateFormat("dd.MM HH:mm", Locale.getDefault()).format(Date(event.at * 1000))
                        Text("$date · ${event.description}", style = MaterialTheme.typography.bodySmall,
                            color = if (event.level == "error" || event.level == "warning") MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
        },
        confirmButton = { Button(enabled = !busy && parsed != null, onClick = { parsed?.let { onSave(it, reset) } }) { Text("Сохранить") } },
        dismissButton = { TextButton(enabled = !busy, onClick = onDismiss) { Text("Отмена") } },
    )
}
