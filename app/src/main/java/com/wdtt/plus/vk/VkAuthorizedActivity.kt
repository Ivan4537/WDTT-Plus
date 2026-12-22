package com.wdtt.plus.vk

import android.content.Intent
import android.os.Bundle
import android.view.ViewGroup
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.HelpOutline
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.style.TextAlign
import com.wdtt.plus.ui.HintIconButton
import com.wdtt.plus.ui.SettingsHelpDialog
import com.wdtt.plus.ui.SettingsDialogLayout
import com.wdtt.plus.ui.VK_ACCOUNT_RISK_NOTICE
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Person
import androidx.compose.ui.Alignment
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.Image
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.lifecycleScope
import com.wdtt.plus.WDTTTheme
import kotlinx.coroutines.launch

private enum class VkAccountAction { CHECK, CREATE, REPLACE, RESUME, RENEW, CONNECT }

@Composable
private fun VkAccountAvatar(encoded: String) {
    val photo = remember(encoded) {
        runCatching {
            if (encoded.isEmpty() || encoded.length > 16_384) return@runCatching null
            val bytes = android.util.Base64.decode(encoded, android.util.Base64.NO_WRAP)
            val bounds = android.graphics.BitmapFactory.Options().apply { inJustDecodeBounds = true }
            android.graphics.BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
            if (bounds.outWidth !in 1..128 || bounds.outHeight !in 1..128) return@runCatching null
            android.graphics.BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap()
        }.getOrNull()
    }
    Surface(modifier = Modifier.size(44.dp), shape = RoundedCornerShape(16.dp), color = MaterialTheme.colorScheme.primaryContainer) {
        if (photo != null) Image(photo, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        else Icon(Icons.Default.Person, null, Modifier.padding(10.dp).size(24.dp), tint = MaterialTheme.colorScheme.onPrimaryContainer)
    }
}

open class VkAuthorizedActivity : ComponentActivity() {
    private lateinit var runtime: VkAuthorizedRuntime
    private var busy by mutableStateOf(false)
    private var errorCode by mutableStateOf("")
    private var errorRevision by mutableLongStateOf(-1L)
    private var prepared by mutableStateOf(false)
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val profile = intent.getIntExtra("profile", -1)
        val owner = intent.getStringExtra("owner").orEmpty()
        val checkEpoch = intent.getStringExtra("check_epoch").orEmpty().ifBlank { java.util.UUID.randomUUID().toString() }
        if (profile !in 0..2 || !owner.matches(Regex("[a-f0-9]{64}"))) { finish(); return }
        try { runtime = VkAuthorizedRuntime.get(this, profile) }
        catch (_: Exception) {
            setContent { WDTTTheme { Surface(Modifier.fillMaxSize()) {
                Column(Modifier.systemBarsPadding().padding(24.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
                    Text(VkAuthorizedProtocol.message("STORAGE_LOCKED"))
                    Button(onClick = { finish() }) { Text("Закрыть") }
                }
            } } }
            return
        }
        runtime.attachUi(this)
        fun work(block: suspend () -> Unit) {
            if (busy) return
            busy = true; errorCode = ""
            runtime.beginUiOperation()
            lifecycleScope.launch {
                try { block() }
                catch (e: kotlinx.coroutines.CancellationException) { throw e }
                catch (e: Exception) {
                    errorCode = (e as? VkAuthorizedFailure)?.code ?: "VK_RESPONSE"
                    errorRevision = runtime.problemRevision.value
                }
                finally { busy = false }
            }
        }
        setContent { WDTTTheme {
            val liveState by runtime.presentation.collectAsState()
            val web by runtime.showWeb.collectAsState()
            val loading by runtime.webLoading.collectAsState()
            val completing by runtime.webCompleting.collectAsState()
            val host by runtime.webHost.collectAsState()
            val problemRevision by runtime.problemRevision.collectAsState()
            val network by runtime.webNetwork.collectAsState()
            var confirmCreate by remember { mutableStateOf(false) }
            var confirmLogout by remember { mutableStateOf(false) }
            var confirmUnknown by remember { mutableStateOf(false) }
            var confirmReplace by remember { mutableStateOf(false) }
            var confirmRenew by remember { mutableStateOf(false) }
            var help by remember { mutableStateOf("") }
            var accessDialog by remember { mutableStateOf<VkAccountAction?>(null) }
            var lastAction by remember { mutableStateOf(VkAccountAction.CHECK) }
            var checkingHashes by remember { mutableStateOf(false) }
            var creatingHashes by remember { mutableStateOf(false) }
            var creationSnapshot by remember { mutableStateOf<org.json.JSONObject?>(null) }
            var creationStartedAt by remember { mutableLongStateOf(0L) }
            var checkProgress by remember { mutableStateOf(org.json.JSONObject()) }
            var detailHash by remember { mutableIntStateOf(-1) }
            var checkStartedAt by remember { mutableLongStateOf(0L) }
            var checkSnapshot by remember { mutableStateOf<org.json.JSONObject?>(null) }
            // Ledger entries are pending between dispatch and durable receipt.
            // Those are not recovery actions while the batch is running.
            // Freeze the cards/actions for either batch; only its progress is live.
            val state = checkSnapshot ?: creationSnapshot ?: liveState
            val links = VkAuthorizedProtocol.links(state.optJSONArray("links"))
            val receivedCount = VkAuthorizedProtocol.links(liveState.optJSONArray("links")).size
            val configuredHashes = remember { intent.getStringArrayListExtra("configured_hashes").orEmpty()
                .filter(com.wdtt.plus.VkJoinLink::isValidHash).distinct().take(4) }
            val configuredHashCount = configuredHashes.size
            val accountMode = intent.getBooleanExtra("account_mode", true)
            var clock by remember { mutableLongStateOf(System.currentTimeMillis()) }
            LaunchedEffect(Unit) { while (true) { kotlinx.coroutines.delay(15_000); clock = System.currentTimeMillis() } }
            val observations = configuredHashes.map { state.optJSONObject("hash_checks")?.optJSONObject(VkAuthorizedProtocol.hashKey(it)) }
            val checkTime = when {
                checkingHashes -> checkStartedAt
                creatingHashes -> creationStartedAt
                else -> maxOf(clock, System.currentTimeMillis())
            }
            val recent = observations.filterNotNull().filter { checkTime - it.optLong("at") in 0..120_000L }
            val verified = recent.count { it.optString("code").isBlank() }
            val unavailable = recent.count { it.optString("code") == "CALL_UNAVAILABLE" }
            val accessIssue = state.optString("access_issue").ifBlank {
                if (state.optLong("access_expires") > 0 && state.optLong("access_expires") <= maxOf(clock, System.currentTimeMillis()) + 30_000)
                    "API_REFRESH_REQUIRED" else ""
            }
            val hasAccount = state.optLong("uid") > 0
            val accountBlocked = state.optString("status") in VkAuthorizedProtocol.accountBlocks
            val pauseActive = state.optLong("pause_until") > maxOf(clock, System.currentTimeMillis())
            // A persisted request pause can expire while this screen stays open.
            // Do not wait for a provider request to refresh the old snapshot flag.
            val accessReady = hasAccount && accessIssue.isBlank() && !accountBlocked && !pauseActive
            val canRequestAccess = hasAccount && accessIssue.isNotBlank() && !accountBlocked &&
                !(state.optString("status") == "LIMITED" && pauseActive)
            val connectionNeedsAccess = canRequestAccess && state.optString("connection_access_issue").isNotBlank()
            val actionNeedsAccess = canRequestAccess && (state.optString("check_access_issue") in VkAuthorizedProtocol.accessCodes ||
                VkAuthorizedProtocol.localProblem(errorCode, errorRevision, problemRevision) in VkAuthorizedProtocol.accessCodes)
            val currentError = VkAuthorizedProtocol.localProblem(errorCode, errorRevision, problemRevision)
            val problemCode = (if (hasAccount && currentError in VkAuthorizedProtocol.accessCodes) "" else currentError)
                .ifBlank { state.optString("page_issue").ifBlank {
                    state.optString("status").takeUnless { state.optJSONObject("check_batch")?.has("items") == true &&
                        !accountBlocked && !state.optBoolean("blocked_creation") }.orEmpty()
                } }
            val problem = problemCode.takeIf(String::isNotBlank)?.let(VkAuthorizedProtocol::message).orEmpty()
            val accountRecoveryNeeded = hasAccount && listOf(problemCode, state.optString("status"))
                .any(VkAuthorizedProtocol::accountRecoveryRequired)
            suspend fun completeAction(action: VkAccountAction) {
                when (action) {
                    VkAccountAction.CHECK -> {
                        checkSnapshot = state
                        checkStartedAt = System.currentTimeMillis()
                        checkingHashes = true
                        checkProgress = org.json.JSONObject()
                        try {
                            runtime.observeCheckEpoch(checkEpoch)
                            runtime.checkHashes(configuredHashes, checkEpoch) { checkProgress = it }
                        } finally {
                            checkingHashes = false
                            checkSnapshot = null
                        }
                    }
                    VkAccountAction.CREATE -> confirmCreate = true
                    VkAccountAction.REPLACE -> confirmReplace = true
                    VkAccountAction.RESUME -> confirmUnknown = true
                    VkAccountAction.RENEW -> confirmRenew = true
                    VkAccountAction.CONNECT -> Unit
                }
            }
            suspend fun receiveHashes(replace: Boolean = false, resumeUnknown: Boolean = false) {
                creationSnapshot = org.json.JSONObject(runtime.snapshot().toString())
                creationStartedAt = System.currentTimeMillis()
                creatingHashes = true
                try {
                    if (replace) runtime.prepareReplacement()
                    runtime.createCalls(resumeUnknown = resumeUnknown)
                } finally {
                    creatingHashes = false
                    creationSnapshot = null
                }
            }
            fun beginAction(action: VkAccountAction) {
                lastAction = action
                if (canRequestAccess && (action != VkAccountAction.CHECK || actionNeedsAccess)) accessDialog = action else work { completeAction(action) }
            }
            DisposableEffect(web) {
                if (web) window.addFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                else window.clearFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                onDispose { window.clearFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
            }
            BackHandler(enabled = web) { runtime.cancelLogin(); errorCode = "" }
            Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                Column(Modifier.fillMaxSize().systemBarsPadding().imePadding()) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically) {
                        if (web) IconButton(onClick = { runtime.cancelLogin(); errorCode = "" }) {
                            Icon(Icons.AutoMirrored.Filled.ArrowBack, "Назад")
                        }
                        Column(Modifier.weight(1f).padding(start = if (web) 0.dp else 12.dp)) {
                            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                                Text(if (web) "Вход в ВК" else "Аккаунт ВК", style = MaterialTheme.typography.titleLarge,
                                    modifier = Modifier.weight(1f, fill = false), maxLines = 2, overflow = TextOverflow.Ellipsis)
                                if (!web) {
                                    Spacer(Modifier.width(3.dp))
                                    HintIconButton(hint = "О входе и сессии ВК", onClick = { help = "account" }, modifier = Modifier.size(28.dp)) {
                                        Icon(Icons.AutoMirrored.Filled.HelpOutline, "О входе и сессии ВК", Modifier.size(20.dp))
                                    }
                                }
                            }
                            Text(if (web) host else "Авторизованные звонки",
                                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                        IconButton(onClick = { runtime.cancelLogin(); finish() }) { Icon(Icons.Default.Close, "Закрыть") }
                    }
                    if (web && runtime.webView != null) {
                        Row(Modifier.padding(horizontal = 20.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            Icon(Icons.Default.Lock, null, Modifier.size(14.dp), tint = MaterialTheme.colorScheme.primary)
                            Text("Официальная страница ВК" + if (network.isBlank()) "" else " · $network",
                                style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                        if (loading) LinearProgressIndicator(Modifier.fillMaxWidth()) else Spacer(Modifier.height(4.dp))
                        Box(Modifier.fillMaxWidth().weight(1f)) {
                            key(runtime.webView) {
                                AndroidView(factory = {
                                    android.widget.FrameLayout(it).apply {
                                        val page = runtime.webView!!
                                        (page.parent as? ViewGroup)?.removeView(page)
                                        addView(page, android.widget.FrameLayout.LayoutParams(
                                            ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
                                    }
                                }, modifier = Modifier.fillMaxSize())
                            }
                            if (completing) Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                                Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally,
                                    verticalArrangement = Arrangement.spacedBy(16.dp, Alignment.CenterVertically)) {
                                    CircularProgressIndicator()
                                    Text("Завершаем вход…", style = MaterialTheme.typography.titleMedium)
                                }
                            }
                        }
                    } else {
                        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(16.dp),
                            verticalArrangement = Arrangement.spacedBy(12.dp)) {
                            Surface(shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh) {
                                Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                        VkAccountAvatar(state.optString("avatar"))
                                        Column(Modifier.weight(1f)) {
                                            Text(state.optString("name").ifBlank { "Аккаунт не подключён" }, style = MaterialTheme.typography.titleMedium)
                                            Text(when {
                                                !hasAccount -> "Вход на официальной странице ВК"
                                                !accountMode -> "Аккаунт сохранён · режим анонимный"
                                                else -> "Вход сохранён на телефоне"
                                            },
                                                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                        }
                                    }
                                    if (state.optString("pending_name").isNotBlank()) {
                                        Text("Открыт другой аккаунт: ${state.optString("pending_name")}", style = MaterialTheme.typography.bodyMedium)
                                        Button(onClick = { work { runtime.confirmAccount() } }, enabled = !busy,
                                            modifier = Modifier.fillMaxWidth()) { Text("Использовать этот аккаунт") }
                                    }
                                    if (busy && !checkingHashes && !creatingHashes) {
                                        LinearProgressIndicator(Modifier.fillMaxWidth())
                                        Text("Подождите…", style = MaterialTheme.typography.bodySmall)
                                    }
                                    if (!busy && hasAccount && pauseActive && problem.isBlank()) {
                                        Text("Пауза перед повторным запросом", style = MaterialTheme.typography.bodySmall,
                                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                                    }
                                    if (!hasAccount) {
                                        Button(onClick = { work { runtime.login() } }, enabled = prepared && !busy,
                                            modifier = Modifier.fillMaxWidth()) { Text("Войти в ВК") }
                                    }
                                    if (accountRecoveryNeeded) {
                                        OutlinedButton(onClick = { work { runtime.login() } }, enabled = prepared && !busy && !pauseActive,
                                            modifier = Modifier.fillMaxWidth()) { Text("Проверить вход ВК") }
                                        Text("Откроется официальная страница ВК. Выходить из аккаунта и удалять хеши не нужно.", style = MaterialTheme.typography.bodySmall)
                                    }
                                    if (hasAccount) {
                                        OutlinedButton(onClick = { confirmLogout = true }, enabled = !busy, modifier = Modifier.fillMaxWidth()) { Text("Выйти из ВК") }
                                    }
                                }
                            }
                            if (accountMode && (connectionNeedsAccess || actionNeedsAccess || canRequestAccess && accessIssue == "WEB_LOGIN_REQUIRED") && !busy) {
                                Surface(shape = RoundedCornerShape(20.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh) {
                                    Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                        Text(if (connectionNeedsAccess) "Продолжение подключения" else "Выбранное действие", style = MaterialTheme.typography.titleSmall)
                                        Text(if (connectionNeedsAccess)
                                            "Для подключения ВК запросил свежий доступ. Вход и хеши сохранены. После обновления повторите подключение."
                                            else "Для этого действия нужен свежий доступ ВК. Вход и хеши сохранены.",
                                            style = MaterialTheme.typography.bodySmall)
                                        OutlinedButton(onClick = { accessDialog = if (connectionNeedsAccess) VkAccountAction.CONNECT else lastAction },
                                            enabled = prepared && !busy, modifier = Modifier.fillMaxWidth()) {
                                            Text(if (accessIssue == "WEB_LOGIN_REQUIRED") "Подтвердить вход ВК" else "Обновить доступ ВК")
                                        }
                                    }
                                }
                            }
                            if (problem.isNotBlank() && !busy) Surface(shape = RoundedCornerShape(20.dp), color = MaterialTheme.colorScheme.errorContainer) {
                                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                    Text(if (state.optBoolean("blocked_creation")) "Получение приостановлено" else VkAuthorizedProtocol.problemTitle(problemCode), style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.onErrorContainer)
                                    Text(problem, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onErrorContainer)
                                    if (state.optString("status") == "CAPTCHA_REQUIRED") OutlinedButton(onClick = { work { runtime.showCaptcha() } }, enabled = !busy, modifier = Modifier.fillMaxWidth()) {
                                        Text("Пройти проверку ВК")
                                    }
                                }
                            }
                            if (hasAccount && accountMode) {
                            Surface(shape = RoundedCornerShape(24.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh) {
                                Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                                        Row(Modifier.weight(1f), verticalAlignment = Alignment.CenterVertically) {
                                            Text("ВК-хеши профиля", style = MaterialTheme.typography.titleMedium,
                                                modifier = Modifier.weight(1f, fill = false), maxLines = 2, overflow = TextOverflow.Ellipsis)
                                            Spacer(Modifier.width(3.dp))
                                            HintIconButton(hint = "Как сохраняются ВК-хеши", onClick = { help = "links" }, modifier = Modifier.size(28.dp)) {
                                                Icon(Icons.AutoMirrored.Filled.HelpOutline, "Как сохраняются ВК-хеши", Modifier.size(20.dp))
                                            }
                                        }
                                        Spacer(Modifier.width(8.dp))
                                        Column(horizontalAlignment = Alignment.End) {
                                            Text("$configuredHashCount / 4", style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.primary)
                                            Text("добавлено", style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                        }
                                    }
                                    Text(when {
                                        creatingHashes -> "Получено новых хешей: $receivedCount из 4…"
                                        checkingHashes -> "Проверяем ВК-хеш ${checkProgress.optInt("current").coerceAtLeast(1)} из $configuredHashCount…\nУспешно: " +
                                            (checkProgress.optJSONObject("items")?.let { items -> items.keys().asSequence().count { items.getJSONObject(it).optString("code").isBlank() } } ?: 0)
                                        VkAuthorizedProtocol.hasUnappliedLinks(links, configuredHashes) ->
                                            "Готово к применению: ${links.size} из 4." + if (links.size < 4) " Можно использовать неполный набор." else ""
                                        configuredHashCount == 0 -> "Добавьте существующие ВК-хеши или получите новые."
                                        recent.isEmpty() -> "Результата проверки пока нет"
                                        else -> "Соединение подтверждено: $verified из $configuredHashCount" +
                                            (if (unavailable > 0) "\nНедоступно: $unavailable" else "") +
                                            (if (configuredHashCount > verified + unavailable) "\nНе удалось проверить: ${configuredHashCount - verified - unavailable}" else "")
                                    },
                                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                    if (creatingHashes) LinearProgressIndicator(Modifier.fillMaxWidth())
                                    if (recent.isNotEmpty() && !checkingHashes) Text("Время проверки: " + java.text.SimpleDateFormat("HH:mm", java.util.Locale.getDefault())
                                        .format(java.util.Date(recent.maxOf { it.optLong("at") })), style = MaterialTheme.typography.labelSmall,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                                    if (configuredHashes.isNotEmpty() && accountMode) OutlinedButton(onClick = { beginAction(VkAccountAction.CHECK) },
                                        enabled = prepared && !busy, modifier = Modifier.fillMaxWidth()) {
                                        Text(if (checkingHashes) "Проверка выполняется…" else "Проверить хеши профиля")
                                    }
                                    if (!checkingHashes) observations.forEachIndexed { index, observation ->
                                        if (observation != null && checkTime - observation.optLong("at") in 0..120_000L && observation.optString("code").isNotBlank()) {
                                            OutlinedButton(onClick = { detailHash = index }, enabled = !busy, modifier = Modifier.fillMaxWidth()) {
                                                Text("ВК-хеш ${index + 1}: " + VkAuthorizedProtocol.checkLabel(observation.optString("code")), textAlign = TextAlign.Center)
                                            }
                                        }
                                    }
                                    if (state.optLong("uid") > 0 && links.size < 4) {
                                        OutlinedButton(onClick = {
                                            beginAction(VkAccountAction.CREATE)
                                        }, enabled = prepared && !busy && (accessReady || canRequestAccess) && !state.optBoolean("blocked_creation"), modifier = Modifier.fillMaxWidth()) {
                                            Text(if (links.isEmpty()) "Получить новые ВК-хеши" else "Продолжить получение ВК-хешей")
                                        }
                                    }
                                    if (VkAuthorizedProtocol.hasUnappliedLinks(links, configuredHashes)) Button(onClick = { work {
                                        runtime.useSavedLinks()
                                        setResult(RESULT_OK, Intent().putExtra("hashes_applied", true).putExtra("owner", owner))
                                        finish()
                                    } },
                                        enabled = !busy, modifier = Modifier.fillMaxWidth()) { Text("Применить хеши (${links.size})") }
                                    if (!creatingHashes && state.optBoolean("blocked_creation")) {
                                        OutlinedButton(onClick = { beginAction(VkAccountAction.RESUME) },
                                            enabled = prepared && !busy && (accessReady || canRequestAccess), modifier = Modifier.fillMaxWidth()) { Text("Продолжить получение") }
                                    } else if (links.isNotEmpty()) {
                                        if (links.size == 4) OutlinedButton(onClick = { beginAction(VkAccountAction.REPLACE) }, enabled = !busy && (accessReady || canRequestAccess), modifier = Modifier.fillMaxWidth()) { Text("Получить другой набор") }
                                    }
                                    if (state.optBoolean("renew_pending")) {
                                        OutlinedButton(onClick = { beginAction(VkAccountAction.RENEW) }, enabled = !busy, modifier = Modifier.fillMaxWidth()) { Text("Разрешить повторное подключение") }
                                    }
                                }
                            }
                            }
                            Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp),
                                color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.72f),
                                contentColor = MaterialTheme.colorScheme.onErrorContainer) {
                                Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    Text("Важно", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                                    Text(VK_ACCOUNT_RISK_NOTICE,
                                        style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                    }
                }
            }
            if (detailHash in observations.indices && !web) {
                val code = observations[detailHash]?.optString("code").orEmpty()
                AlertDialog(onDismissRequest = { detailHash = -1 },
                    title = { Text("ВК-хеш ${detailHash + 1}: ${VkAuthorizedProtocol.checkLabel(code)}") },
                    text = { Text(VkAuthorizedProtocol.message(code)) },
                    confirmButton = { Button(onClick = { detailHash = -1 }) { Text("Понятно") } },
                    dismissButton = {
                        if (code in VkAuthorizedProtocol.accessCodes && canRequestAccess) OutlinedButton(onClick = {
                            detailHash = -1; accessDialog = VkAccountAction.CHECK
                        }) { Text("Обновить доступ") }
                    })
            }
            if (accessDialog != null && !web) {
                val action = accessDialog!!
                val confirmLogin = accessIssue == "WEB_LOGIN_REQUIRED"
                SettingsDialogLayout(
                    title = if (action == VkAccountAction.CHECK) "Проверка ВК-хешей" else "Доступ ВК",
                    onDismiss = { if (!busy) accessDialog = null },
                    footer = {
                        Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                            Button(onClick = {
                                accessDialog = null
                                work {
                                    if (confirmLogin) runtime.login() else runtime.refreshAccess()
                                    completeAction(action)
                                }
                            }, enabled = prepared && !busy && canRequestAccess,
                                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
                                Text(if (confirmLogin) "Подтвердить вход" else if (action == VkAccountAction.CHECK) "Обновить и проверить" else "Обновить и продолжить",
                                    textAlign = TextAlign.Center)
                            }
                            OutlinedButton(onClick = { accessDialog = null }, modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp)) {
                                Text("Отмена")
                            }
                        }
                    },
                ) {
                    Text(if (action == VkAccountAction.CHECK) "Для проверки хешей нужно обновить доступ ВК. Проверять их перед подключением необязательно."
                        else "Для этого действия нужно обновить доступ ВК.",
                        style = MaterialTheme.typography.bodyMedium)
                    Text(if (confirmLogin) "Вход и хеши сохранены. Подтвердите вход на официальной странице ВК."
                        else "Используем сохранённый вход. Обновление доступа не создаёт звонки.",
                        style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            if (help.isNotEmpty()) SettingsHelpDialog(
                title = if (help == "links") "ВК-хеши профиля" else "Вход и сессия ВК",
                paragraphs = if (help == "links") listOf(
                    "Счётчик показывает уже добавленные хеши. Их можно использовать с аккаунтом без создания новых звонков.",
                    "Проверка получает данные подключения и устанавливает короткое соединение с сервером звонков ВК. Новые звонки не создаются. Передача трафика до вашего сервера проверяется при запуске VPN или прокси. Проверять хеши заранее необязательно. Результат общий с меню «ВК-хеши» и хранится до двух минут.",
                    "Получение новых хешей создаёт до четырёх звонков после вашего подтверждения. Новые хеши сохраняются отдельно; «Применить хеши» заменяет ими текущий набор.",
                    "Если ответ ВК потерян, полученные хеши останутся доступны. Продолжение запускается только по вашей кнопке; все попытки учитываются в лимите 8 запросов в час."
                ) else listOf(
                    "Пароль обрабатывает только официальная страница ВК. Приложение хранит сессию в защищённом хранилище телефона отдельно для каждого VPN-профиля.",
                    "Вход и хеши сохраняются при отключении VPN и перезагрузке. Выход или удаление профиля стирает местную сессию, но не закрывает звонки для всех. ВК может сам ограничить срок действия входа.",
                    "Обновление доступа предлагается, когда оно нужно для выбранного действия или подключения. Для работающего VPN обновлять доступ заранее не требуется. Новые звонки при этом не создаются.",
                    "ВК открывается через прямую сеть телефона. При сетевой ошибке попробуйте Wi-Fi или мобильную сеть. Если другой VPN мешает, добавьте TARVIS в его исключения."
                ), onDismiss = { help = "" })
            if (confirmCreate) AlertDialog(onDismissRequest = { confirmCreate = false },
                title = { Text("Получить новые ВК-хеши?") },
                text = { Text("Для получения хешей будет создано до ${4 - links.size} новых звонков с паузами. В профиле уже сохранено хешей: $configuredHashCount; они могут работать с аккаунтом без замены. Новые хеши сохранятся отдельно, а замена настроек потребует кнопки «Применить хеши». ВК может ограничить аккаунт.") },
                confirmButton = { Button(onClick = { confirmCreate = false; work {
                    receiveHashes()
                } }) { Text("Получить") } },
                dismissButton = { OutlinedButton(onClick = { confirmCreate = false }) { Text("Отмена") } })
            if (confirmLogout) AlertDialog(onDismissRequest = { confirmLogout = false },
                title = { Text("Выйти из ВК?") },
                text = { Text("Если подключение этого профиля использует аккаунт ВК, приложение сначала остановит его и отменит восстановление. Затем удалит вход на этом устройстве. ВК-хеши сохранятся; звонки не закрываются.") },
                confirmButton = { Button(onClick = {
                    confirmLogout = false
                    work {
                        VkAuthorizedLogout.request(this@VkAuthorizedActivity, com.wdtt.plus.LocalContinuationProfile(profile, owner))
                    }
                }) { Text("Выйти") } },
                dismissButton = { OutlinedButton(onClick = { confirmLogout = false }) { Text("Отмена") } })
            if (confirmUnknown) SettingsDialogLayout(
                title = "Продолжить получение?",
                onDismiss = { confirmUnknown = false },
                footer = {
                    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Button(onClick = { confirmUnknown = false; work { receiveHashes(resumeUnknown = true) } },
                            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
                            Text("Продолжить получение", textAlign = TextAlign.Center)
                        }
                        OutlinedButton(onClick = { confirmUnknown = false }, modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp)) {
                            Text("Отмена")
                        }
                    }
                },
            ) {
                Text("Ответ на прошлый запрос не получен. Он мог создать звонок без сохранённого хеша. Продолжение может создать дополнительный звонок.")
                Text("Приложение сохранит полученные хеши и запросит только недостающие. Обе попытки учитываются в лимите 8 запросов в час.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            if (confirmReplace) AlertDialog(onDismissRequest = { confirmReplace = false },
                title = { Text("Получить новый набор ВК-хешей?") },
                text = { Text("Сначала попробуйте текущие хеши с действующей сессией. Если они больше не подходят, можно создать до четырёх новых звонков и сохранить их хеши. Старые звонки не закроются. За последний час допускается не более 8 запросов создания, включая неудачные попытки.") },
                confirmButton = { Button(onClick = { confirmReplace = false; work {
                    receiveHashes(replace = true)
                } }) { Text("Получить новые") } },
                dismissButton = { OutlinedButton(onClick = { confirmReplace = false }) { Text("Оставить текущие") } })
            if (confirmRenew) AlertDialog(onDismissRequest = { confirmRenew = false },
                title = { Text("Повторить подключение после обрыва?") },
                text = { Text("Ответ на получение технической сессии потерян. При следующем подключении приложение сможет запросить её заново. Рабочие сессии, вход и ВК-хеши сохранятся; новые звонки не создаются.") },
                confirmButton = { Button(onClick = { confirmRenew = false; work { runtime.allowSessionRenewal() } }) { Text("Разрешить повтор") } },
                dismissButton = { OutlinedButton(onClick = { confirmRenew = false }) { Text("Отмена") } })
        } }
        work { runtime.prepare(owner); runtime.observeCheckEpoch(checkEpoch); prepared = true }
    }
    override fun onResume() { super.onResume(); if (::runtime.isInitialized) runtime.resumeUi() }
    override fun onPause() { if (::runtime.isInitialized) runtime.foreground = false; super.onPause() }
    override fun onDestroy() {
        if (::runtime.isInitialized) {
            runtime.detachUi(this)
        }
        super.onDestroy()
    }
}

class VkAuthorizedProfile0Activity : VkAuthorizedActivity()
class VkAuthorizedProfile1Activity : VkAuthorizedActivity()
class VkAuthorizedProfile2Activity : VkAuthorizedActivity()
