package com.wdtt.plus.ui

import android.app.Activity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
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
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.HelpOutline
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.TunnelManager
import com.wdtt.plus.vk.VkAuthorizedGateway
import com.wdtt.plus.vk.VkAuthorizedProtocol
import kotlinx.coroutines.launch
import org.json.JSONObject

internal const val VK_ACCOUNT_RISK_NOTICE =
    "Режим разработан с упором на безопасность аккаунта. Но ВК может изменить правила, " +
        "заморозить или заблокировать аккаунт. Используйте с осторожностью."

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun VkAuthorizedSettings(settingsStore: SettingsStore, profileIndex: Int, tunnelRunning: Boolean, configuredHashes: List<String>, onModeChanged: (Boolean) -> Unit = {}, onHashesApplied: () -> Unit = {}) {
    val context = LocalContext.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val scope = rememberCoroutineScope()
    var profile by remember(profileIndex) { mutableStateOf<com.wdtt.plus.LocalContinuationProfile?>(null) }
    var enabled by remember(profileIndex) { mutableStateOf(false) }
    var state by remember(profileIndex) { mutableStateOf(JSONObject()) }
    var error by remember(profileIndex) { mutableStateOf("") }
    var warning by remember(profileIndex) { mutableStateOf(false) }
    var help by remember { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    var awaitingAccountResult by rememberSaveable(profileIndex) { mutableStateOf(false) }
    suspend fun refresh(): Boolean {
        try {
            val current = settingsStore.localContinuationProfile(profileIndex)
            profile = current
            enabled = VkAuthorizedGateway.enabled(context, current)
            onModeChanged(enabled)
            VkAuthorizedGateway.observeHashSet(current, configuredHashes)
            state = VkAuthorizedGateway.state(context, current)
            error = state.optString("code").takeIf(String::isNotEmpty)?.let(VkAuthorizedProtocol::message).orEmpty()
            return error.isEmpty()
        } catch (e: kotlinx.coroutines.CancellationException) { throw e }
        catch (_: Exception) { error = "Не удалось прочитать локальную сессию ВК. Откройте настройки аккаунта."; return false }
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
    fun change(value: Boolean) {
        val selected = profile ?: return
        if (saving || tunnelRunning || value == enabled) return
        saving = true
        scope.launch {
            try {
                // Persist the anonymous provider as disabled before enabling account mode.
                if (value) settingsStore.saveVkCallsPreflight(false, profileIndex)
                VkAuthorizedGateway.setEnabled(context, selected, value)
                enabled = value; onModeChanged(value); error = ""
                TunnelManager.noteAuthorizedVkEvent(if (value) "MODE_ON" else "MODE_OFF")
            } catch (e: kotlinx.coroutines.CancellationException) { throw e }
            catch (_: Exception) { error = "Не удалось сохранить режим." }
            finally { saving = false }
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
        val modeChangeAllowed = profile != null && !tunnelRunning && !saving
        val modeColors = SegmentedButtonDefaults.colors(
            activeContainerColor = MaterialTheme.colorScheme.secondaryContainer,
            activeContentColor = MaterialTheme.colorScheme.onSecondaryContainer,
            inactiveContainerColor = MaterialTheme.colorScheme.surface,
            inactiveContentColor = MaterialTheme.colorScheme.onSurface,
            disabledActiveContainerColor = MaterialTheme.colorScheme.secondaryContainer,
            disabledActiveContentColor = MaterialTheme.colorScheme.onSecondaryContainer,
            disabledInactiveContainerColor = MaterialTheme.colorScheme.surface,
            disabledInactiveContentColor = MaterialTheme.colorScheme.onSurface,
            disabledActiveBorderColor = MaterialTheme.colorScheme.outline,
            disabledInactiveBorderColor = MaterialTheme.colorScheme.outline,
        )
        // Dim the whole selector equally while locked; preserve the selected mode's contrast.
        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().alpha(if (modeChangeAllowed) 1f else 0.6f)) {
            listOf(false to "Анонимно", true to "С аккаунтом").forEachIndexed { index, (accountMode, label) ->
                SegmentedButton(selected = enabled == accountMode,
                    onClick = { if (accountMode != enabled) { if (accountMode) warning = true else change(false) } },
                    shape = SegmentedButtonDefaults.itemShape(index, 2),
                    enabled = modeChangeAllowed,
                    colors = modeColors,
                    icon = { StableSegmentedButtonIcon(selected = enabled == accountMode) }) {
                    Text(label, maxLines = 1, style = MaterialTheme.typography.labelLarge)
                }
            }
        }
        if (!enabled) Text(
            "ВК ограничил анонимное подключение. Рекомендуем «С аккаунтом».",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        if (tunnelRunning) Text("Отключите туннель, чтобы сменить режим.", style = MaterialTheme.typography.bodySmall)
        if (enabled) {
            Row(Modifier.fillMaxWidth()) {
                Spacer(Modifier.weight(1f))
                Text(state.optString("name").ifBlank { "Аккаунт не подключён" },
                    modifier = Modifier.weight(1f), textAlign = TextAlign.Center,
                    maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.bodyMedium)
            }
            if (error.isNotBlank()) Text(error, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
            OutlinedButton(onClick = {
                profile?.let {
                    try {
                        awaitingAccountResult = true
                        VkAuthorizedGateway.open(context, it, configuredHashes) { target -> accountLauncher.launch(target) }
                    } catch (_: Exception) {
                        awaitingAccountResult = false; error = "Не удалось открыть аккаунт ВК."
                    }
                }
            }, enabled = profile != null && !saving, modifier = Modifier.fillMaxWidth()) {
                Text(when {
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
    }
    if (help) SettingsHelpDialog(title = "Режим ВК", paragraphs = listOf(
        "«Анонимно» — подключение без аккаунта. Сейчас ВК ограничивает этот способ, поэтому рекомендуем «С аккаунтом». «Быстрые ВК Звонки» меняют только способ анонимного подключения.",
        "«С аккаунтом» — подключение с сохранённым входом ВК. Быстрые звонки отключаются; резервные реквизиты и режим капчи анонимного подключения здесь не используются. Уже добавленные хеши можно оставить и проверить в выбранном режиме.",
        "В «Аккаунт и хеши» можно проверить текущие хеши, получить новые и выйти. Проверка необязательна для подключения. Получение новых хешей создаёт звонки только после вашего подтверждения.",
        "Вход и хеши сохраняются при смене режима, отключении VPN и перезагрузке. Если выбранному действию понадобится обновление доступа, приложение предложит его отдельно. Для работающего VPN обновлять доступ заранее не нужно."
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
        confirmButton = { Button(onClick = { warning = false; change(true) }) { Text("Использовать") } },
        dismissButton = { OutlinedButton(onClick = { warning = false }) { Text("Отмена") } },
    )
}
