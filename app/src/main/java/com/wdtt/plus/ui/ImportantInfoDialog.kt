package com.wdtt.plus.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Cloud
import androidx.compose.material.icons.filled.ContentCopy
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material.icons.filled.Link
import androidx.compose.material.icons.filled.SettingsEthernet
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material.icons.filled.WarningAmber
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp

@Composable
fun ImportantInfoDialog(onDismiss: () -> Unit) {
    var expandedTopic by rememberSaveable { mutableStateOf<String?>("tunnel") }
    SettingsDialogLayout(title = "Справка", onDismiss = onDismiss) {
        helpTopics.forEach { topic ->
            HelpTopicCard(
                topic = topic,
                expanded = expandedTopic == topic.id,
                onToggle = { expandedTopic = topic.id.takeUnless { expandedTopic == it } },
            )
        }
    }
}

private data class HelpTopic(
    val id: String,
    val title: String,
    val icon: ImageVector,
    val paragraphs: List<String>,
)

private val helpTopics = listOf(
    HelpTopic("tunnel", "VPN и прокси", Icons.Default.SettingsEthernet, listOf(
        "VPN подключает приложения с учётом настроенных исключений.",
        "Прокси используют только приложения, в которых указан его адрес.",
    )),
    HelpTopic("connection", "Способы подключения", Icons.Default.Link, listOf(
        "По умолчанию используется UDP. Если он недоступен, приложение пробует резервные способы.",
        "TCP/TLS подходит для сетей с ограничением UDP. Оба режима восстанавливают потерянные каналы.",
    )),
    HelpTopic("settings", "Параметры и ВК-хеши", Icons.Default.Tune, listOf(
        "DNS, режим подключения, мощность и капча находятся в параметрах туннеля.",
        "Начните с умеренной мощности: её увеличение повышает расход батареи.",
        "В режиме «Без аккаунта» аккаунт ВК и хеши не нужны. Для других режимов хеши добавляются и проверяются в настройках.",
    )),
    HelpTopic("server", "Свой сервер и клиенты", Icons.Default.Cloud, listOf(
        "В «Деплой» действие «Установить» открывает первую установку или обновление. «Обновить сервер» на заполненном профиле сразу проверяет VPS; «Изменить настройки» открывает мастер.",
        "Действие «Подключить» читает готовый сервер без изменений на нём. После первой установки SSH и параметры сохраняются. В подготовленном пустом «Туннеле» выберите режим ВК: для «Без аккаунта» аккаунт ВК и хеши не нужны; для других режимов добавьте свои ВК-хеши.",
        "SSH доступен по значку ключа, параметры — по шестерёнке. В режиме «Я — админ» можно управлять доступом клиентов.",
        "Если сервер не поддерживает нужное действие, обновите его через «Установить» с сохранением данных.",
    )),
    HelpTopic("profiles", "Профили и перенос", Icons.Default.ContentCopy, listOf(
        "Профиль выбирается в настройках. Долгое нажатие открывает переименование и очистку.",
        "Для переноса откройте «Получить или передать» и следуйте подсказкам выбранного профиля.",
    )),
    HelpTopic("diagnostics", "Если не работает", Icons.Default.WarningAmber, listOf(
        "Проверьте устройство в «Инфо → Действия», а сервер — по значку лупы в «Деплой».",
        "В шаблоне обращения указан нужный отчёт и путь к его кнопке. Для ошибок подключения журнал входит в отчёт автоматически; повторять сбой ради обращения не требуется.",
    )),
)

@Composable
private fun HelpTopicCard(topic: HelpTopic, expanded: Boolean, onToggle: () -> Unit) {
    val shape = RoundedCornerShape(16.dp)
    val television = isTelevisionDevice()
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = shape,
        color = if (expanded) MaterialTheme.colorScheme.surfaceContainerHigh
            else MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
    ) {
        Column {
            Row(
                modifier = Modifier.fillMaxWidth()
                    .remoteFocusOutline(shape)
                    .semantics {
                        heading()
                        stateDescription = if (expanded) "Развёрнуто" else "Свёрнуто"
                    }
                    .clickable(
                        role = Role.Button,
                        onClickLabel = if (expanded) "Свернуть тему" else "Развернуть тему",
                        onClick = onToggle,
                    )
                    .heightIn(min = 56.dp)
                    .padding(horizontal = 14.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Icon(topic.icon, contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(22.dp))
                Text(topic.title, modifier = Modifier.weight(1f),
                    style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
                Icon(if (expanded) Icons.Default.KeyboardArrowUp else Icons.Default.KeyboardArrowDown,
                    contentDescription = null, modifier = Modifier.size(20.dp),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            AnimatedVisibility(visible = expanded) {
                Column(
                    modifier = Modifier.padding(start = 14.dp, end = 14.dp, bottom = 14.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                    topic.paragraphs.forEach { paragraph ->
                        Text(paragraph,
                            modifier = Modifier.fillMaxWidth().then(
                                if (television) Modifier.remoteReadableItem() else Modifier),
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
        }
    }
}
