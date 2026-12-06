package com.wdtt.plus.ui

import android.app.Activity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.semantics.Role
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.HelpOutline
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.TunnelManager
import com.wdtt.plus.vk.VkAuthorizedGateway
import com.wdtt.plus.vk.VkAuthorizedProtocol
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.first
import org.json.JSONObject

internal const val VK_ACCOUNT_RISK_NOTICE =
    "Режим разработан с упором на безопасность аккаунта. Но ВК может изменить правила, " +
        "заморозить или заблокировать аккаунт. Используйте с осторожностью."

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun VkAuthorizedSettings(settingsStore: SettingsStore, profileIndex: Int, tunnelRunning: Boolean, configuredHashes: List<String>, onModeChanged: (Boolean) -> Unit = {}, onHashesApplied: () -> Unit = {}, initialTeamsMode: Boolean = false, initialAccountMode: Boolean? = null) {
    val context = LocalContext.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val scope = rememberCoroutineScope()
    var profile by remember(profileIndex) { mutableStateOf<com.wdtt.plus.LocalContinuationProfile?>(null) }
    var enabled by remember(profileIndex) { mutableStateOf(!initialTeamsMode && initialAccountMode == true) }
    var teamsEnabled by remember(profileIndex) { mutableStateOf(initialTeamsMode) }
    var state by remember(profileIndex) { mutableStateOf(JSONObject()) }
    var accountLoaded by remember(profileIndex) { mutableStateOf(false) }
    var accountReading by remember(profileIndex) { mutableStateOf(true) }
    var accountNoticeSeen by remember(profileIndex) { mutableStateOf(false) }
    var error by remember(profileIndex) { mutableStateOf("") }
    var warning by remember(profileIndex) { mutableStateOf(false) }
    var help by remember { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    var awaitingAccountResult by rememberSaveable(profileIndex) { mutableStateOf(false) }
    var resetGuest by remember(profileIndex) { mutableStateOf(false) }
    val connectionIssue by TunnelManager.connectionIssue.collectAsStateWithLifecycle()
    suspend fun refresh(): Boolean {
        accountReading = true
        try {
            val current = settingsStore.localContinuationProfile(profileIndex)
            profile = current
            accountNoticeSeen = settingsStore.vkAccountModeNoticeSeenForProfile(profileIndex).first()
            teamsEnabled = settingsStore.teamsEnabledForProfile(profileIndex).first()
            enabled = !teamsEnabled && VkAuthorizedGateway.enabled(context, current)
            onModeChanged(enabled)
            if (teamsEnabled) { error = ""; return true }
            VkAuthorizedGateway.observeHashSet(current, configuredHashes)
            val latest = VkAuthorizedGateway.state(context, current)
            if (latest.has("uid")) { state = latest; accountLoaded = true }
            error = latest.optString("code").takeIf(String::isNotEmpty)?.let(VkAuthorizedProtocol::message).orEmpty()
            return error.isEmpty()
        } catch (e: kotlinx.coroutines.CancellationException) { throw e }
        catch (_: Exception) { error = "Не удалось прочитать локальную сессию ВК. Откройте настройки аккаунта."; return false }
        finally { accountReading = false }
    }
    val accountLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        scope.launch {
            try {
                val refreshed = refresh()
                if (result.resultCode == Activity.RESULT_OK && result.data?.getBooleanExtra("hashes_applied", false) == true && refreshed) {
                    if (result.data?.getStringExtra("owner") == profile?.identity) onHashesApplied()
                    else error = "Профиль изменился. Откройте его ВК-хеши и проверьте сохранённые значения."
                }
            } finally { awaitingAccountResult = false }
        }
    }
    LaunchedEffect(profileIndex, configuredHashes) { refresh() }
    DisposableEffect(lifecycle, profileIndex) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME && !awaitingAccountResult) scope.launch { refresh() }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    fun change(value: Boolean, guest: Boolean = false, acknowledgeNotice: Boolean = false) {
        val selected = profile ?: return
        if (saving || tunnelRunning || (value == enabled && guest == teamsEnabled)) return
        saving = true
        scope.launch {
            try {
                if (guest) {
                    settingsStore.saveTeamsEnabled(true, profileIndex)
                } else {
                    VkAuthorizedGateway.setEnabled(context, selected, value)
                    settingsStore.saveTeamsEnabled(false, profileIndex)
                }
                if (value && acknowledgeNotice) {
                    settingsStore.acknowledgeVkAccountModeNotice(profileIndex)
                    accountNoticeSeen = true
                }
                teamsEnabled = guest
                enabled = value; onModeChanged(value); error = ""
                if (value) {
                    accountReading = true
                    VkAuthorizedGateway.observeHashSet(selected, configuredHashes)
                    val latest = VkAuthorizedGateway.state(context, selected)
                    if (latest.has("uid")) { state = latest; accountLoaded = true }
                    error = latest.optString("code").takeIf(String::isNotEmpty)?.let(VkAuthorizedProtocol::message).orEmpty()
                }
                TunnelManager.noteSystemLifecycleEvent("vk_mode_$profileIndex", "Режим ВК: ${if (guest) "Без аккаунта (ВК Teams)" else if (value) "С аккаунтом" else "Анонимно (ВК-хеши)"}.")
            } catch (e: kotlinx.coroutines.CancellationException) { throw e }
            catch (_: Exception) { error = "Не удалось сохранить режим." }
            finally { saving = false; accountReading = false }
        }
    }
    AppSectionCard(contentPadding = PaddingValues(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
            Text("Режим ВК", style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.weight(1f, fill = false), maxLines = 2, overflow = TextOverflow.Ellipsis)
            Spacer(Modifier.width(3.dp))
            HintIconButton(hint = "Какой режим выбрать", onClick = { help = true }, modifier = Modifier.size(28.dp)) {
                Icon(Icons.AutoMirrored.Filled.HelpOutline, "Какой режим выбрать", Modifier.size(20.dp))
            }
        }
        val modeChangeAllowed = profile != null && !tunnelRunning && !saving && !accountReading
        // Full-width choices remain readable on narrow displays and with large fonts.
        Column(Modifier.fillMaxWidth().selectableGroup().alpha(if (modeChangeAllowed) 1f else 0.6f),
            verticalArrangement = Arrangement.spacedBy(3.dp)) {
            listOf("Без аккаунта", "С аккаунтом", "Анонимно").forEachIndexed { index, label ->
                val selected = when (index) { 0 -> teamsEnabled; 1 -> enabled; else -> !teamsEnabled && !enabled }
                Surface(shape = RoundedCornerShape(16.dp),
                    color = if (selected) MaterialTheme.colorScheme.secondaryContainer else MaterialTheme.colorScheme.surface,
                    contentColor = if (selected) MaterialTheme.colorScheme.onSecondaryContainer else MaterialTheme.colorScheme.onSurface) {
                    Row(Modifier.fillMaxWidth().selectable(selected = selected, enabled = modeChangeAllowed,
                        role = Role.RadioButton, onClick = {
                            if (!selected) when (index) {
                                0 -> change(false, guest = true)
                                1 -> if (accountNoticeSeen) change(true) else warning = true
                                else -> change(false)
                            }
                        }).padding(horizontal = 10.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                    RadioButton(selected = selected, onClick = null, enabled = modeChangeAllowed)
                    Spacer(Modifier.width(10.dp))
                    Text(
                        label,
                        modifier = Modifier.weight(1f),
                        maxLines = 1,
                        softWrap = false,
                        overflow = TextOverflow.Ellipsis,
                        style = MaterialTheme.typography.labelLarge,
                    )
                    }
                }
            }
        }
        if (teamsEnabled) Text(
            "Гостевое подключение через ВК Teams. Вход и ВК-хеши не нужны.",
            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        if (teamsEnabled && !tunnelRunning && connectionIssue?.kind == com.wdtt.plus.ConnectionIssueKind.VK_MODE_SETTINGS) {
            OutlinedButton(onClick = { resetGuest = true }, modifier = Modifier.fillMaxWidth(), enabled = !saving) {
                Text("Обновить гостевой доступ")
            }
        }
        if (!enabled && !teamsEnabled) Text(
            "ВК ограничил этот способ. Выберите «Без аккаунта» или «С аккаунтом».",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        if (tunnelRunning) Text("Отключите туннель, чтобы сменить режим.", style = MaterialTheme.typography.bodySmall)
        if (enabled) {
            Text(if (!accountLoaded) { if (accountReading) "Загрузка аккаунта…" else "Аккаунт ВК" } else state.optString("name").ifBlank { "Аккаунт не подключён" },
                modifier = Modifier.fillMaxWidth(), textAlign = TextAlign.Center,
                maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodyMedium)
            OutlinedButton(onClick = {
                profile?.let {
                    try {
                        awaitingAccountResult = true
                        VkAuthorizedGateway.open(context, it, configuredHashes) { target -> accountLauncher.launch(target) }
                    } catch (_: Exception) {
                        awaitingAccountResult = false; error = "Не удалось открыть аккаунт ВК."
                    }
                }
            }, enabled = profile != null && !saving && !accountReading, modifier = Modifier.fillMaxWidth()) {
                Text(when {
                    !accountLoaded -> if (accountReading) "Загрузка аккаунта…" else "Открыть аккаунт ВК"
                    state.optLong("uid") <= 0 -> "Войти в ВК"
                    configuredHashes.isEmpty() -> "Получить ВК-хеши"
                    else -> "Аккаунт и хеши"
                })
            }
            if (configuredHashes.isEmpty()) Text(
                if (state.optLong("uid") > 0) "Получите новые хеши в меню аккаунта или добавьте существующие."
                else "После входа добавьте существующие ВК-хеши или получите новые в меню аккаунта.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        if (error.isNotBlank()) Text(error, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
    }
    if (resetGuest) AlertDialog(
        onDismissRequest = { resetGuest = false },
        title = { Text("Очистить гостевой доступ?") },
        text = { Text("Будет удалён только сохранённый гостевой доступ этого профиля. При следующем подключении приложение получит новый. ВК-хеши, вход в ВК и настройки сервера сохранятся.") },
        confirmButton = { Button(onClick = {
            resetGuest = false
            val selected = profile ?: return@Button
            saving = true
            scope.launch {
                try {
                    kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) { com.wdtt.plus.TeamsGuestStorage.erase(context, selected.identity) }
                    TunnelManager.clearConnectionIssue(com.wdtt.plus.ConnectionIssueKind.VK_MODE_SETTINGS)
                    TunnelManager.noteSystemLifecycleEvent("teams_reset_$profileIndex", "Сохранённый гостевой доступ ВК Teams очищен пользователем. Новые запросы не выполнялись.")
                } catch (cancelled: kotlinx.coroutines.CancellationException) { throw cancelled }
                catch (_: Exception) { error = "Не удалось очистить гостевой доступ." }
                finally { saving = false }
            }
        }) { Text("Очистить") } },
        dismissButton = { OutlinedButton(onClick = { resetGuest = false }) { Text("Отмена") } },
    )
    if (help) SettingsHelpDialog(title = "Режим ВК", paragraphs = listOf(
        "«Без аккаунта» — гостевое подключение через ВК Teams. Личный аккаунт, вход, ВК-хеши и капча не нужны. Доступ сохраняется отдельно для профиля и повторно используется после переподключения.",
        "«С аккаунтом» — подключение с сохранённым входом ВК и ВК-хешами профиля. Войдите в ВК, затем откройте «Аккаунт и хеши», чтобы добавить или получить хеши. Быстрые звонки, резервные реквизиты и капча прежнего анонимного способа здесь не применяются.",
        "«Анонимно» — прежнее подключение по ВК-хешам без входа в аккаунт. Сейчас ВК ограничивает этот способ. Если он не работает, выберите «Без аккаунта» либо «С аккаунтом». «Быстрые ВК Звонки» применяются только здесь.",
        "В «Аккаунт и хеши» можно проверить текущие хеши, получить новые и выйти. Проверка необязательна для подключения. Получение новых хешей создаёт звонки только после вашего подтверждения.",
        "Адрес сервера и пароль подключения нужны во всех трёх режимах. Если действию с аккаунтом понадобится обновление входа, приложение предложит его отдельно."
    ), onDismiss = { help = false })
    if (warning) AlertDialog(
        onDismissRequest = { warning = false },
        title = { Text("Использовать аккаунт ВК?") },
        text = {
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(16.dp),
                color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.72f),
                contentColor = MaterialTheme.colorScheme.onErrorContainer,
            ) {
                Column(Modifier.verticalScroll(rememberScrollState()).padding(14.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text("Важно", style = MaterialTheme.typography.titleSmall)
                    Text(VK_ACCOUNT_RISK_NOTICE, style = MaterialTheme.typography.bodySmall)
                }
            }
        },
        confirmButton = { Button(onClick = { warning = false; change(true, acknowledgeNotice = true) }) { Text("Использовать") } },
        dismissButton = { OutlinedButton(onClick = { warning = false }) { Text("Отмена") } },
    )
}
