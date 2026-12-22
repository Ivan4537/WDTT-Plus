package com.wdtt.plus.ui

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.content.ContextWrapper
import android.graphics.Bitmap
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Handler
import android.os.Looper
import android.os.PersistableBundle
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.HelpOutline
import androidx.compose.material.icons.automirrored.filled.OpenInNew
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.ContentCopy
import androidx.compose.material.icons.filled.ContentPaste
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Cloud
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Key
import androidx.compose.material.icons.filled.Link
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.QrCode2
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Schedule
import androidx.compose.material.icons.filled.SettingsEthernet
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material.icons.filled.Tag
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material.icons.filled.Update
import androidx.compose.material.icons.filled.WarningAmber
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.withLink
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import com.wdtt.plus.AppBranding
import com.wdtt.plus.BuildConfig
import com.wdtt.plus.CachedRemoteAction
import com.wdtt.plus.AccessLifecycleCoordinator
import com.wdtt.plus.AccessLifecycleRefreshResult
import com.wdtt.plus.AccessLifecycleSeverity
import com.wdtt.plus.AccessLifecycleUiState
import com.wdtt.plus.AccessStartDecision
import com.wdtt.plus.CaptchaWebViewManager
import com.wdtt.plus.ConnectionIssueKind
import com.wdtt.plus.DEFAULT_VK_CLIENT_IDS
import com.wdtt.plus.DEFAULT_RT_TURN_SNI
import com.wdtt.plus.DEFAULT_SOCKS5_PORT
import com.wdtt.plus.DEFAULT_HTTP_CONNECT_PORT
import com.wdtt.plus.SOCKS5_LOOPBACK_HOST
import com.wdtt.plus.ManlCaptchaWebViewManager
import com.wdtt.plus.MainActivity
import com.wdtt.plus.LocalContinuationCancelledException
import com.wdtt.plus.LocalContinuationExtensions
import com.wdtt.plus.NativeClientStartupSecrets
import com.wdtt.plus.RemoteContinuation
import com.wdtt.plus.RemoteContinuationLauncher
import com.wdtt.plus.RemoteAccessCapability
import com.wdtt.plus.RemoteActionCatalogGateway
import com.wdtt.plus.RemoteDocumentGateway
import com.wdtt.plus.RemoteLaunchTarget
import com.wdtt.plus.RemoteProfileExchange
import com.wdtt.plus.RemoteUiAction
import com.wdtt.plus.RemoteUiActionLauncher
import com.wdtt.plus.R
import com.wdtt.plus.RT_MASQUE_CONFIG_FILE_NAME
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.TunnelManager
import com.wdtt.plus.TunnelService
import com.wdtt.plus.TunnelStopCoordinator
import com.wdtt.plus.TunnelStopResult
import com.wdtt.plus.TunnelTransition
import com.wdtt.plus.TUNNEL_MODE_SOCKS5
import com.wdtt.plus.TUNNEL_MODE_HTTP
import com.wdtt.plus.TUNNEL_MODE_AUTO
import com.wdtt.plus.TUNNEL_MODE_VPN
import com.wdtt.plus.PROXY_ACCESS_BOTH
import com.wdtt.plus.PROXY_ACCESS_DEVICE
import com.wdtt.plus.PROXY_ACCESS_LAN
import com.wdtt.plus.ProxyCopyOption
import com.wdtt.plus.TransferFiles
import com.wdtt.plus.VpnDnsSettingsSnapshot
import com.wdtt.plus.VpnWidgetProvider
import com.wdtt.plus.buildTunnelStartIntentFromSettings
import com.wdtt.plus.normalizeTunnelWorkerCount
import com.wdtt.plus.normalizeRtTurnSni
import com.wdtt.plus.normalizeProxyPort
import com.wdtt.plus.normalizeTunnelMode
import com.wdtt.plus.nativeClientStartupConfigLine
import com.wdtt.plus.tunnelModeNeedsVpnPermission
import com.wdtt.plus.tunnelModeUsesLocalProxy
import com.wdtt.plus.tunnelModeStatusLabel
import com.wdtt.plus.wakeRecoveryStatusText
import com.wdtt.plus.proxySettingsAreValid
import com.wdtt.plus.proxyDisplayAddress
import com.wdtt.plus.proxyCopyOptions
import com.wdtt.plus.normalizeProxyAccess
import com.wdtt.plus.proxyAccessIncludesDevice
import com.wdtt.plus.proxyAccessIncludesLan
import com.wdtt.plus.proxyAccessNeedsAuthentication
import com.wdtt.plus.expectedProxyReadyAddresses
import com.wdtt.plus.findProxyLanBinding
import com.wdtt.plus.generateProxyPassword
import com.wdtt.plus.TrustedWifiManager
import com.wdtt.plus.VkJoinLink
import com.wdtt.plus.WDTTColors
import com.wdtt.plus.WdttDeepLink
import com.wdtt.plus.WdttDeepLinkApplyPlan
import com.wdtt.plus.WdttDeepLinkValidation
import com.wdtt.plus.isValidVkClientId
import com.wdtt.plus.isStandaloneUiIssue
import com.wdtt.plus.isValidSocks5Credential
import com.wdtt.plus.accessLifecycleDismissalSignature
import com.wdtt.plus.accessLifecycleCanDismiss
import com.wdtt.plus.boundContinuationAvailable
import com.wdtt.plus.fallbackTitle
import com.wdtt.plus.vpnProfileDisplayName
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.withContext
import kotlinx.coroutines.CancellationException
import java.util.concurrent.atomic.AtomicBoolean
import android.content.Intent
import android.net.Uri
import android.net.VpnService
import android.os.Build
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import kotlin.math.roundToInt
import java.io.File

internal fun proxySettingsButtonShowsLabel(availableWidthDp: Int): Boolean = availableWidthDp >= 290

private const val WORKERS_PER_GROUP = 9
private const val REMOTE_ACTION_REFRESH_MS = 10 * 60 * 1000L

private fun mainActivityFrom(context: Context): MainActivity? {
    var current: Context? = context
    while (current != null) {
        if (current is MainActivity) return current
        current = (current as? ContextWrapper)?.baseContext
    }
    return null
}

private fun launchRemoteTarget(context: Context, target: RemoteLaunchTarget) {
    mainActivityFrom(context)?.let { activity ->
        activity.launchRemoteContinuation(target)
        return
    }
    RemoteContinuationLauncher.launch(context, target)
}

internal fun usesCompactTunnelInterface(interfaceRole: String): Boolean = interfaceRole == "user"

internal fun resolveConnectionInputMethod(
    savedMethod: String,
    hasStoredLink: Boolean,
    hasManualConnection: Boolean,
    userInterface: Boolean,
): String = when (savedMethod) {
    "link" -> "link"
    "manual" -> "manual"
    else -> when {
        hasStoredLink -> "link"
        hasManualConnection -> "manual"
        userInterface -> "link"
        else -> "manual"
    }
}

internal fun hasTunnelConnectionSource(
    linkMode: Boolean,
    linkValid: Boolean,
    peer: String,
    password: String,
): Boolean = (linkMode && linkValid) || peer.isNotBlank() && password.isNotBlank()

internal fun shouldShowRemoteActionCard(
    audience: Boolean,
    hasConnectionSource: Boolean,
    dismissed: Boolean,
    dismissCountdown: Int,
    actionResolved: Boolean,
    actionAvailable: Boolean,
): Boolean =
    audience &&
        !hasConnectionSource &&
        (!actionResolved || actionAvailable) &&
        (!dismissed || dismissCountdown > 0)

internal fun shouldShowTunnelRemoteActionCard(
    interfaceRole: String,
    preview: Boolean,
    hasConnectionSource: Boolean,
    dismissed: Boolean,
    dismissCountdown: Int,
    actionResolved: Boolean,
    actionAvailable: Boolean,
): Boolean {
    val adminInterface = interfaceRole == "admin"
    return shouldShowRemoteActionCard(
        audience = preview || interfaceRole == "user" || adminInterface,
        hasConnectionSource = hasConnectionSource && !adminInterface,
        dismissed = dismissed,
        dismissCountdown = dismissCountdown,
        actionResolved = actionResolved,
        actionAvailable = actionAvailable,
    )
}

internal fun shouldShowManagedHashStatusCard(
    continuationAvailable: Boolean,
    lifecycle: AccessLifecycleUiState,
): Boolean =
    !continuationAvailable &&
        lifecycle.managed &&
        lifecycle.allowConnect &&
        lifecycle.severity == AccessLifecycleSeverity.NORMAL &&
        (
            lifecycle.title.isNotBlank() ||
                lifecycle.message.isNotBlank() ||
                lifecycle.detailValue.isNotBlank()
            )

internal data class TunnelConnectionRequirements(
    val connectionConfigured: Boolean,
    val hashesPresent: Boolean,
    val hashesInvalid: Boolean,
) {
    val canStart: Boolean
        get() = connectionConfigured && hashesPresent && !hashesInvalid
}

private fun isStoredLinkHashIssue(message: String): Boolean =
    message.contains("хеш", ignoreCase = true)

internal fun storedLinkConnectionRequirements(
    link: String,
    validation: WdttDeepLinkValidation,
): TunnelConnectionRequirements {
    val hashIssues = validation.errors.filter(::isStoredLinkHashIssue)
    return TunnelConnectionRequirements(
        connectionConfigured = link.isNotBlank() &&
            validation.errors.all(::isStoredLinkHashIssue),
        hashesPresent = hashIssues.isEmpty(),
        hashesInvalid = hashIssues.any {
            it.contains("недопустим", ignoreCase = true) ||
                it.contains("неверн", ignoreCase = true)
        },
    )
}

internal fun selectedTunnelConnectionRequirements(
    selectedMethod: String,
    savedMethod: String,
    storedLinkMode: Boolean,
    storedLink: TunnelConnectionRequirements,
    manual: TunnelConnectionRequirements,
): TunnelConnectionRequirements {
    val source = if (selectedMethod == "link" && storedLinkMode) storedLink else manual
    val selectedSourceMatches = when (selectedMethod) {
        "link" -> storedLinkMode || savedMethod == "link"
        "manual" -> !storedLinkMode && (savedMethod == "manual" || savedMethod.isBlank())
        else -> false
    }
    return source.copy(
        connectionConfigured = selectedSourceMatches && source.connectionConfigured,
    )
}

internal enum class TunnelStartIssueTarget {
    CONNECTION,
    HASHES,
    PARAMETERS,
    PROXY_SETTINGS,
}

internal data class TunnelStartIssue(
    val target: TunnelStartIssueTarget,
    val message: String,
)

internal data class TunnelStartReadiness(
    val issues: List<TunnelStartIssue>,
) {
    val canStart: Boolean
        get() = issues.isEmpty()

    val primaryIssue: TunnelStartIssue?
        get() = issues.firstOrNull()

    fun needsAttention(target: TunnelStartIssueTarget): Boolean = primaryIssue?.target == target
}

internal fun resolveTunnelStartReadiness(
    connectionConfigured: Boolean,
    hashesPresent: Boolean,
    hashesInvalid: Boolean,
    rtSniValid: Boolean,
    proxySettingsValid: Boolean,
): TunnelStartReadiness = TunnelStartReadiness(
    issues = buildList {
        if (!connectionConfigured) {
            add(
                TunnelStartIssue(
                    TunnelStartIssueTarget.CONNECTION,
                    "настройте выбранный способ подключения",
                )
            )
        }
        if (!hashesPresent || hashesInvalid) {
            add(
                TunnelStartIssue(
                    TunnelStartIssueTarget.HASHES,
                    if (hashesInvalid) "исправьте ВК-хеши" else "добавьте хотя бы один ВК-хеш",
                )
            )
        }
        if (!rtSniValid) {
            add(
                TunnelStartIssue(
                    TunnelStartIssueTarget.PARAMETERS,
                    "исправьте SNI в параметрах",
                )
            )
        }
        if (!proxySettingsValid) {
            add(
                TunnelStartIssue(
                    TunnelStartIssueTarget.PROXY_SETTINGS,
                    "исправьте настройки прокси",
                )
            )
        }
    },
)

private fun isValidTunnelHost(value: String): Boolean {
    val host = value.trim()
    if (host.isBlank() || host.length > 253 || host.any { it == '/' || it == '\\' || it == ':' || it == '@' }) return false
    val ipv4 = Regex("^(25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)(\\.(25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)){3}$")
    if (ipv4.matches(host)) return true
    if (host.startsWith(".") || host.endsWith(".") || host.contains("..")) return false
    val labels = host.split(".")
    if (labels.size < 2) return false
    return labels.all { label ->
        label.isNotBlank() &&
            label.length <= 63 &&
            !label.startsWith("-") &&
            !label.endsWith("-") &&
            label.all { it.isLetterOrDigit() || it == '-' }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsTab(
    settingsStore: SettingsStore,
    scrollPosition: MutableIntState = rememberSaveable { mutableIntStateOf(0) },
    onVkHashesSaved: (Int, List<String>) -> Unit = { _, _ -> },
    onOpenProjectSupport: () -> Unit = {},
    onProfileHeaderBounds: (Rect) -> Unit = {},
    onProfileHeaderBoundary: (Float) -> Unit = {},
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    val currentDensity = LocalDensity.current
    CompositionLocalProvider(
        LocalDensity provides Density(currentDensity.density, fontScale = 1f)
    ) {
        SettingsTabContent(
            context = context,
            scope = scope,
            settingsStore = settingsStore,
            scrollPosition = scrollPosition,
            onVkHashesSaved = onVkHashesSaved,
            onOpenProjectSupport = onOpenProjectSupport,
            onProfileHeaderBounds = onProfileHeaderBounds,
            onProfileHeaderBoundary = onProfileHeaderBoundary,
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalFoundationApi::class)
@Composable
fun SettingsTabContent(
    context: android.content.Context,
    scope: kotlinx.coroutines.CoroutineScope,
    settingsStore: SettingsStore,
    scrollPosition: MutableIntState,
    onVkHashesSaved: (Int, List<String>) -> Unit,
    onOpenProjectSupport: () -> Unit,
    onProfileHeaderBounds: (Rect) -> Unit,
    onProfileHeaderBoundary: (Float) -> Unit,
) {
    val profileSnapshotState by
        settingsStore.activeTunnelProfileContentUiSnapshot.collectAsStateWithLifecycle()
    val profileSnapshot = profileSnapshotState ?: return
    val savedConnectionPassword = profileSnapshot.connectionPassword
    val savedPeer = profileSnapshot.peer
    val savedWorkers = profileSnapshot.workersPerHash
    val savedManualPortsEnabled = profileSnapshot.manualPortsEnabled
    val savedServerDtlsPort = profileSnapshot.serverDtlsPort
    val savedServerWgPort = profileSnapshot.serverWgPort
    val savedListenPort = profileSnapshot.listenPort
    val savedSni = profileSnapshot.sni
    val vpnDnsSettings = VpnDnsSettingsSnapshot(
        profileIndex = profileSnapshot.profileIndex,
        selectionId = profileSnapshot.vpnDnsSelectionId,
        customServers = profileSnapshot.vpnDnsCustomServers,
    )
    val savedCaptchaMode = profileSnapshot.captchaMode
    val savedCaptchaMethod = profileSnapshot.captchaSolveMethod
    val activeProfile = profileSnapshot.profileIndex
    val teamsMode = profileSnapshot.vkTeamsEnabled
    val profileNames = profileSnapshot.profileNames
    val wdttLinkMode = profileSnapshot.linkMode
    val wdttLink = profileSnapshot.link
    val savedConnectionInputMethod = profileSnapshot.connectionInputMethod
    val savedVkHashesState = profileSnapshot.vkHashes
    val activeFingerprint = profileSnapshot.fingerprint
    val activeClientIds = profileSnapshot.clientIds
    var authorizedVkMode by remember(activeProfile, activeFingerprint) { mutableStateOf<Boolean?>(null) }
    LaunchedEffect(activeProfile, activeFingerprint, savedVkHashesState, wdttLink) {
        val selected = settingsStore.localContinuationProfile(activeProfile)
        com.wdtt.plus.vk.VkAuthorizedGateway.enabledChanges(context, selected).collect { authorizedVkMode = it }
    }
    val customVkCredentialsEnabled = profileSnapshot.customVkCredentialsEnabled
    val customVkClientId = profileSnapshot.customVkClientId
    val customVkClientSecret = profileSnapshot.customVkClientSecret
    val vkCallsSetting = rememberImmediateSetting(settingsStore to (activeProfile to "vkCalls"),
        com.wdtt.plus.SavedUiSetting(profileSnapshot.vkCallsPreflight, profileSnapshot.uiSettingRevision))
    val rtNetworkSetting = rememberImmediateSetting(settingsStore to (activeProfile to "rtNetwork"),
        com.wdtt.plus.SavedUiSetting(profileSnapshot.rtNetwork, profileSnapshot.uiSettingRevision))
    val rtMasqueSetting = rememberImmediateSetting(settingsStore to (activeProfile to "rtMasque"),
        com.wdtt.plus.SavedUiSetting(profileSnapshot.rtMasque, profileSnapshot.uiSettingRevision))
    val rtMasqueServerSetting = rememberImmediateSetting(settingsStore to (activeProfile to "rtMasqueServer"),
        com.wdtt.plus.SavedUiSetting(profileSnapshot.rtMasqueServerBootstrap, profileSnapshot.uiSettingRevision))
    val vkCallsPreflight = vkCallsSetting.value
    val rtNetwork = rtNetworkSetting.value
    val rtMasque = rtMasqueSetting.value
    val rtMasqueServerBootstrap = rtMasqueServerSetting.value
    val settingSaveFailure = {
        Toast.makeText(context.applicationContext, "Не удалось сохранить настройку. Попробуйте ещё раз.", Toast.LENGTH_LONG).show()
    }
    val rtMasqueServerAccess = profileSnapshot.rtMasqueServerAccessStatus
    val effectiveRtMasqueServerBootstrap =
        rtMasqueServerBootstrap && rtMasqueServerAccess.available
    val savedRtTurnSni = profileSnapshot.rtTurnSni
    val remoteActionKey = profileSnapshot.remoteActionKey
    val remoteActionUrl = profileSnapshot.remoteActionUrl
    val remoteManagedProfile = profileSnapshot.remoteManaged
    val interfaceRole = if (remoteManagedProfile) "user" else profileSnapshot.interfaceRole
    val cachedRemoteAction = profileSnapshot.cachedRemoteAction
    val remoteCardDismissed = profileSnapshot.remoteCardDismissed
    val profileMaxWorkers = profileSnapshot.profileMaxWorkers
    val savedTunnelMode = normalizeTunnelMode(profileSnapshot.proxyMode)
    val savedSocksPort = normalizeProxyPort(profileSnapshot.proxyPort, savedTunnelMode)
    val savedSocksUdpEnabled = profileSnapshot.proxyUdpEnabled
    val savedProxyAccess = normalizeProxyAccess(profileSnapshot.proxyAccess)
    val savedSocksAuthEnabled = profileSnapshot.proxyAuthEnabled
    val savedSocksUsername = profileSnapshot.proxyUsername
    val savedSocksPassword = profileSnapshot.proxyPassword

    LaunchedEffect(
        activeProfile,
        profileSnapshot.rtMasqueServerBootstrap,
        rtMasqueServerAccess.available,
    ) {
        if (profileSnapshot.rtMasqueServerBootstrap && !rtMasqueServerAccess.available) {
            settingsStore.saveRtMasqueServerBootstrap(false, activeProfile)
        }
    }

    val compactTunnelInterface = usesCompactTunnelInterface(interfaceRole)

    val tunnelRunning by TunnelManager.running.collectAsStateWithLifecycle()
    val connectedProfile by TunnelManager.activeTunnelProfile.collectAsStateWithLifecycle()
    val activeWorkers by TunnelManager.activeWorkers.collectAsStateWithLifecycle()
    val connectionPath by TunnelManager.connectionPath.collectAsStateWithLifecycle()
    val wakeRecoveryInProgress by TunnelManager.wakeRecoveryInProgress.collectAsStateWithLifecycle()
    val wakeRecoveryReadyWorkers by TunnelManager.wakeRecoveryReadyWorkers.collectAsStateWithLifecycle()
    val wakeRecoveryTargetWorkers by TunnelManager.wakeRecoveryTargetWorkers.collectAsStateWithLifecycle()
    val wakeRecoveryHeldConnection by TunnelManager.wakeRecoveryHeldConnection.collectAsStateWithLifecycle()
    val channelRecoveryCause by TunnelManager.channelRecoveryCause.collectAsStateWithLifecycle()
    val vpnInterfaceUp by TunnelManager.vpnInterfaceUp.collectAsStateWithLifecycle()
    val activeTunnelMode by TunnelManager.activeMode.collectAsStateWithLifecycle()
    val proxyReadyAddress by TunnelManager.proxyReadyAddress.collectAsStateWithLifecycle()
    val proxyReadyAddresses by TunnelManager.proxyReadyAddresses.collectAsStateWithLifecycle()
    val warpResetBlockedMessage = "Для сброса остановите соединение"
    val tunnelTransition by TunnelManager.transition.collectAsStateWithLifecycle()
    val trustedWifiState by TrustedWifiManager.state.collectAsStateWithLifecycle()
    val trustedWifiWaiting = trustedWifiState.waiting
    val underlyingNetworkAvailable = rememberUnderlyingNetworkAvailable()
    val connectionIssue by TunnelManager.connectionIssue.collectAsStateWithLifecycle()
    val trafficStatus by TunnelManager.trafficStatus.collectAsStateWithLifecycle()
    val standaloneConnectionIssue =
        trafficStatus?.takeIf { tunnelRunning }?.issue
            ?: connectionIssue?.takeIf { it.isStandaloneUiIssue }

    val cooldownActive by TunnelManager.cooldownActive.collectAsStateWithLifecycle()

    val loadedHashSlots = remember(activeProfile, savedVkHashesState) {
        parseVkHashSlots(savedVkHashesState)
    }
    var peerInput by remember(activeProfile, savedPeer) { mutableStateOf(savedPeer) }
    var vkHash1 by remember(activeProfile, savedVkHashesState) {
        mutableStateOf(loadedHashSlots.getOrElse(0) { "" })
    }
    var vkHash2 by remember(activeProfile, savedVkHashesState) {
        mutableStateOf(loadedHashSlots.getOrElse(1) { "" })
    }
    var vkHash3 by remember(activeProfile, savedVkHashesState) {
        mutableStateOf(loadedHashSlots.getOrElse(2) { "" })
    }
    var vkHash4 by remember(activeProfile, savedVkHashesState) {
        mutableStateOf(loadedHashSlots.getOrElse(3) { "" })
    }
    val loadedWorkers = remember(
        activeProfile,
        savedWorkers,
        savedVkHashesState,
        profileMaxWorkers,
    ) {
        val normalized = normalizeTunnelWorkerCount(savedWorkers, profileMaxWorkers)
        roundToGroup(
            normalized.toFloat(),
            maxWorkersForHashSlots(loadedHashSlots, profileMaxWorkers)
        )
    }
    var workersInput by remember(activeProfile, loadedWorkers) {
        mutableFloatStateOf(loadedWorkers)
    }
    var showHashesDialog by rememberSaveable { mutableStateOf(false) }
    var profileRemoteAction by remember(activeProfile) {
        mutableStateOf(RemoteActionCatalogGateway.cached().at("profile"))
    }
    LaunchedEffect(showHashesDialog, activeProfile) {
        if (showHashesDialog) {
            profileRemoteAction = RemoteActionCatalogGateway.fetch().at("profile")
        }
    }
    val captchaSetting = rememberImmediateSetting(settingsStore to (activeProfile to "captcha"),
        com.wdtt.plus.SavedUiSetting(savedCaptchaMode != "wv" || savedCaptchaMethod != "manual", profileSnapshot.uiSettingRevision))
    val autoCaptchaEnabled = captchaSetting.value
    var manualPortsEnabled by remember(activeProfile, savedManualPortsEnabled) {
        mutableStateOf(savedManualPortsEnabled)
    }
    var showPowerHelp by rememberSaveable { mutableStateOf(false) }
    var showVkCallsHelp by rememberSaveable { mutableStateOf(false) }
    var showAutoCaptchaHelp by rememberSaveable { mutableStateOf(false) }
    var showRtNetworkSettings by rememberSaveable { mutableStateOf(false) }
    var showRtNetworkHelp by rememberSaveable { mutableStateOf(false) }
    var showRtMasqueHelp by rememberSaveable { mutableStateOf(false) }
    var showRtMasqueServerBootstrapHelp by rememberSaveable { mutableStateOf(false) }
    var showRtMasqueConsent by rememberSaveable { mutableStateOf(false) }
    var showRtMasqueResetConfirm by rememberSaveable { mutableStateOf(false) }
    var showVpnDnsSettings by rememberSaveable { mutableStateOf(false) }
    var showLaunchParameters by rememberSaveable { mutableStateOf(false) }
    var showSocksSettings by rememberSaveable { mutableStateOf(false) }
    var showSocksHelp by rememberSaveable { mutableStateOf(false) }
    var showProxyCopyDialog by rememberSaveable { mutableStateOf(false) }
    var tunnelMode by remember(activeProfile, savedTunnelMode) { mutableStateOf(savedTunnelMode) }
    var lastProxyMode by rememberSaveable(activeProfile) {
        mutableStateOf(
            savedTunnelMode.takeIf(::tunnelModeUsesLocalProxy) ?: TUNNEL_MODE_AUTO,
        )
    }
    var socksPortInput by remember(activeProfile, savedSocksPort) {
        mutableStateOf(savedSocksPort.toString())
    }
    var socksUdpEnabled by remember(activeProfile, savedSocksUdpEnabled) {
        mutableStateOf(savedSocksUdpEnabled)
    }
    var proxyAccess by remember(activeProfile, savedProxyAccess) {
        mutableStateOf(savedProxyAccess)
    }
    var socksAuthEnabled by remember(activeProfile, savedSocksAuthEnabled, savedProxyAccess) {
        mutableStateOf(savedSocksAuthEnabled || proxyAccessNeedsAuthentication(savedProxyAccess))
    }
    var socksUsername by remember(activeProfile, savedSocksUsername, savedProxyAccess) {
        mutableStateOf(
            savedSocksUsername.ifBlank {
                if (proxyAccessNeedsAuthentication(savedProxyAccess)) AppBranding.DEFAULT_PROXY_USERNAME else ""
            },
        )
    }
    var socksPassword by remember(activeProfile, savedSocksPassword, savedProxyAccess) {
        mutableStateOf(
            savedSocksPassword.ifBlank {
                if (proxyAccessNeedsAuthentication(savedProxyAccess)) generateProxyPassword() else ""
            },
        )
    }
    var serverDtlsPortInput by remember(activeProfile, savedServerDtlsPort) {
        mutableStateOf(savedServerDtlsPort.toString())
    }
    var serverWgPortInput by remember(activeProfile, savedServerWgPort) {
        mutableStateOf(savedServerWgPort.toString())
    }
    var userConnectionEditor by remember(activeProfile) { mutableStateOf("") }
    var userLinkInput by remember(activeProfile) { mutableStateOf("") }
    val storedLinkSelected = remember(activeProfile, savedConnectionInputMethod, wdttLinkMode) {
        wdttLinkMode && WdttDeepLink.parse(wdttLink, allowMissingHashes = true) != null
    }
    var userConnectionMethod by remember(
        activeProfile,
        savedConnectionInputMethod,
        wdttLinkMode,
        wdttLink,
        savedPeer,
        savedConnectionPassword,
        interfaceRole,
    ) {
        mutableStateOf(
            resolveConnectionInputMethod(
                savedMethod = savedConnectionInputMethod,
                hasStoredLink = storedLinkSelected,
                hasManualConnection = savedPeer.isNotBlank() && savedConnectionPassword.isNotBlank(),
                userInterface = compactTunnelInterface,
            )
        )
    }

    val allHashes = remember(vkHash1, vkHash2, vkHash3, vkHash4) {
        listOf(vkHash1, vkHash2, vkHash3, vkHash4).map { stripVkUrlStatic(it) }
    }
    val validHashes = remember(allHashes) { allHashes.filter(VkJoinLink::isValidHash) }
    val wdttLinkValidation = remember(wdttLink, teamsMode) { WdttDeepLink.validate(wdttLink, ignoreHashes = teamsMode) }
    val parsedWdttLink = remember(wdttLinkValidation) { wdttLinkValidation.parts }
    val parsedLinkHashes = remember(parsedWdttLink) { parsedWdttLink?.hashes?.split(",")?.filter { it.isNotBlank() } ?: emptyList() }
    val filledHashCount = remember(vkHash1, vkHash2, vkHash3, vkHash4, wdttLinkMode, parsedLinkHashes) { 
        if (wdttLinkMode) parsedLinkHashes.size else validHashes.size
    }
    val hashSlotsForStorage = remember(vkHash1, vkHash2, vkHash3, vkHash4) {
        encodeVkHashSlots(vkHash1, vkHash2, vkHash3, vkHash4)
    }
    val dynamicMaxWorkers = remember(filledHashCount, profileMaxWorkers, teamsMode) {
        maxWorkersForHashCount(if (teamsMode) 4 else filledHashCount, profileMaxWorkers)
    }
    var portInput by remember(activeProfile, savedListenPort) {
        mutableStateOf(savedListenPort.toString())
    }
    var sniInput by remember(activeProfile, savedSni) { mutableStateOf(savedSni) }
    var rtTurnSniInput by remember(activeProfile, savedRtTurnSni) {
        mutableStateOf(savedRtTurnSni)
    }

    val currentWorkers = workersInput.coerceIn(WORKERS_PER_GROUP.toFloat(), dynamicMaxWorkers)
    val launchParametersSummary = remember(
        currentWorkers,
        tunnelMode,
        vpnDnsSettings,
        vkCallsPreflight,
        authorizedVkMode,
        teamsMode,
        autoCaptchaEnabled,
        rtNetwork,
        rtMasque,
    ) {
        tunnelLaunchParametersSummary(
            workers = currentWorkers.toInt(),
            tunnelMode = tunnelMode,
            dnsSettings = vpnDnsSettings,
            vkCallsPreflight = vkCallsPreflight,
            authorizedVkMode = authorizedVkMode,
            teamsMode = teamsMode,
            autoCaptchaEnabled = autoCaptchaEnabled,
            rtNetwork = rtNetwork,
            rtMasque = rtMasque,
        )
    }

    val hashErrors = remember(vkHash1, vkHash2, vkHash3, vkHash4) {
        buildList {
            allHashes.forEachIndexed { i, h ->
                if (h.isNotBlank() && !VkJoinLink.isValidHash(h)) {
                    add("Хеш ${i + 1} имеет неверный формат")
                }
            }
            val filled = allHashes.filter(VkJoinLink::isValidHash)
            if (filled.size != filled.distinct().size) add("Есть дубликаты хешей")
        }
    }
    val hasInputHashErrors = remember(vkHash1, vkHash2, vkHash3, vkHash4) { hashErrors.isNotEmpty() }

    var showSecretsDialog by rememberSaveable { mutableStateOf(false) }

    LaunchedEffect(activeProfile, savedWorkers, profileMaxWorkers) {
        val normalizedWorkers = normalizeTunnelWorkerCount(savedWorkers, profileMaxWorkers)
        if (normalizedWorkers != savedWorkers) {
            settingsStore.saveWorkersPerHash(normalizedWorkers)
        }
    }

    var saveJob by remember { mutableStateOf<Job?>(null) }

    fun saveTunnelSettingsNow(
        hashes: String = hashSlotsForStorage,
        workers: Float = workersInput,
        onSaved: (() -> Unit)? = null
    ) {
        saveJob?.cancel()
        scope.launch {
            val normalizedWorkers = normalizeTunnelWorkerCount(workers.toInt(), profileMaxWorkers)
            val savedLocalPort = if (manualPortsEnabled) portInput.toIntOrNull()?.coerceIn(1, 65535) ?: 9000 else 9000
            settingsStore.save(
                peerInput, hashes, "",
                normalizedWorkers, "udp", savedLocalPort, sniInput, false
            )
            onVkHashesSaved(
                activeProfile,
                parseVkHashSlots(hashes).filter { it.isNotBlank() },
            )
            onSaved?.invoke()
        }
    }

    fun saveWorkersNow(workers: Float) {
        scope.launch {
            settingsStore.saveWorkersPerHash(
                normalizeTunnelWorkerCount(workers.toInt(), profileMaxWorkers)
            )
        }
    }

    fun scheduleSave() {
        saveJob?.cancel()
        saveJob = scope.launch {
            val normalizedWorkers = normalizeTunnelWorkerCount(workersInput.toInt(), profileMaxWorkers)
            delay(300)
            val savedLocalPort = if (manualPortsEnabled) portInput.toIntOrNull()?.coerceIn(1, 65535) ?: 9000 else 9000
            settingsStore.save(
                peerInput, hashSlotsForStorage, "",
                normalizedWorkers, "udp", savedLocalPort, sniInput, false
            )
        }
    }

    val scrollState = rememberRememberedScrollState(scrollPosition)

    val isPeerValid = isValidTunnelHost(peerInput)
    val linkConnectionPresent = remember(wdttLink) {
        WdttDeepLink.parse(wdttLink, allowMissingHashes = true) != null
    }
    val rtSniValid = normalizeRtTurnSni(rtTurnSniInput) != null
    val socksSettingsValid = proxySettingsAreValid(
        mode = tunnelMode,
        port = socksPortInput.toIntOrNull() ?: 0,
        access = proxyAccess,
        authEnabled = socksAuthEnabled,
        username = socksUsername,
        password = socksPassword,
    )
    val storedLinkRequirements = storedLinkConnectionRequirements(
        link = wdttLink,
        validation = wdttLinkValidation,
    )
    val manualRequirements = TunnelConnectionRequirements(
        connectionConfigured = isPeerValid && savedConnectionPassword.isNotBlank(),
        hashesPresent = validHashes.isNotEmpty(),
        hashesInvalid = hasInputHashErrors,
    )
    val selectedConnectionRequirements = selectedTunnelConnectionRequirements(
        selectedMethod = userConnectionMethod,
        savedMethod = savedConnectionInputMethod,
        storedLinkMode = wdttLinkMode,
        storedLink = storedLinkRequirements,
        manual = manualRequirements,
    )
    val startReadiness = resolveTunnelStartReadiness(
        connectionConfigured = selectedConnectionRequirements.connectionConfigured,
        hashesPresent = teamsMode || selectedConnectionRequirements.hashesPresent,
        hashesInvalid = !teamsMode && selectedConnectionRequirements.hashesInvalid,
        rtSniValid = rtSniValid,
        proxySettingsValid = socksSettingsValid,
    )
    val primaryStartIssue = startReadiness.primaryIssue
    val connectionNeedsAttention = startReadiness.needsAttention(TunnelStartIssueTarget.CONNECTION)
    val hashesNeedAttention = startReadiness.needsAttention(TunnelStartIssueTarget.HASHES)
    val parametersNeedAttention = startReadiness.needsAttention(TunnelStartIssueTarget.PARAMETERS)
    val proxySettingsNeedAttention = startReadiness.needsAttention(TunnelStartIssueTarget.PROXY_SETTINGS)
    val hasConnectionSource = hasTunnelConnectionSource(
        linkMode = wdttLinkMode,
        linkValid = linkConnectionPresent,
        peer = peerInput,
        password = savedConnectionPassword,
    )
    val showManualConnectionFields = false
    val effectiveServerDtlsPort = if (manualPortsEnabled) serverDtlsPortInput.toIntOrNull()?.coerceIn(1, 65535) ?: 56000 else 56000
    val effectiveLocalPort = if (manualPortsEnabled) portInput.toIntOrNull()?.coerceIn(1, 65535) ?: 9000 else 9000
    var pendingStartProfileAfterVpnPermission by remember { mutableStateOf<Int?>(null) }

    fun startTunnelService(profileIndex: Int) {
        scope.launch {
            val intent = buildTunnelStartIntentFromSettings(context, profileIndex)
            if (intent == null) {
                TunnelManager.reportConnectionIssue(
                    "Профиль заполнен не полностью",
                    if (teamsMode) "Проверьте адрес и пароль подключения." else "Проверьте адрес, пароль подключения и ВК-хеши."
                )
                TunnelManager.clearTransition()
                Toast.makeText(context, "Проверьте настройки профиля", Toast.LENGTH_LONG).show()
                return@launch
            }
            if (Build.VERSION.SDK_INT >= 26) context.startForegroundService(intent)
            else context.startService(intent)
        }
    }

    val vpnPermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) {
        pendingStartProfileAfterVpnPermission?.let { profileIndex ->
            pendingStartProfileAfterVpnPermission = null
            if (VpnService.prepare(context) == null) {
                TunnelManager.clearConnectionIssue()
                startTunnelService(profileIndex)
            } else {
                TunnelManager.reportConnectionIssue(
                    "VPN-разрешение не выдано",
                    "Разрешите TARVIS создать VPN-подключение в системном окне Android и нажмите «Подключить» ещё раз."
                )
                TunnelManager.clearTransition()
                Toast.makeText(context, "VPN-разрешение не выдано", Toast.LENGTH_SHORT).show()
            }
        }
    }

    fun requestVpnAndStart(profileIndex: Int) {
        if (!tunnelModeNeedsVpnPermission(tunnelMode)) {
            TunnelManager.clearConnectionIssue()
            startTunnelService(profileIndex)
            return
        }
        val vpnIntent = VpnService.prepare(context)
        if (vpnIntent != null) {
            pendingStartProfileAfterVpnPermission = profileIndex
            vpnPermissionLauncher.launch(vpnIntent)
        } else {
            TunnelManager.clearConnectionIssue()
            startTunnelService(profileIndex)
        }
    }

    fun checkAccessAndStart() {
        TunnelManager.noteStartRequested()
        scope.launch {
            try {
                val requestedProfile = activeProfile
                vkCallsSetting.awaitSaved()
                rtNetworkSetting.awaitSaved()
                rtMasqueSetting.awaitSaved()
                rtMasqueServerSetting.awaitSaved()
                captchaSetting.awaitSaved()
                val effectiveCaptchaMode = if (autoCaptchaEnabled) "auto" else "wv"
                val effectiveCaptchaSolveMethod = if (autoCaptchaEnabled) "auto" else "manual"
                val normalizedWorkers = normalizeTunnelWorkerCount(
                    workersInput.toInt(),
                    profileMaxWorkers,
                )
                saveJob?.cancel()
                settingsStore.saveProxyMode(
                    mode = tunnelMode,
                    port = socksPortInput.toIntOrNull() ?: normalizeProxyPort(0, tunnelMode),
                    udpEnabled = socksUdpEnabled,
                    access = proxyAccess,
                    authEnabled = socksAuthEnabled,
                    username = socksUsername,
                    password = socksPassword,
                )
                settingsStore.saveTunnelOptionsBeforeStart(
                    profileIndex = requestedProfile,
                    peer = peerInput,
                    preserveManagedConnection = remoteManagedProfile,
                    vkHashes = hashSlotsForStorage,
                    secondaryVkHash = "",
                    workersPerHash = normalizedWorkers,
                    protocol = "udp",
                    listenPort = effectiveLocalPort,
                    sni = sniInput,
                    noDns = false,
                    captchaMode = effectiveCaptchaMode,
                    captchaSolveMethod = effectiveCaptchaSolveMethod,
                )
                when (
                    val decision = AccessLifecycleCoordinator.prepareStart(
                        context,
                        requestedProfile,
                    )
                ) {
                    AccessStartDecision.Allowed -> requestVpnAndStart(requestedProfile)
                    is AccessStartDecision.Denied -> {
                        TunnelManager.clearConnectionIssue(ConnectionIssueKind.ACCESS)
                        TunnelManager.clearTransition()
                    }
                }
            } catch (cancelled: CancellationException) {
                TunnelManager.clearTransition()
                throw cancelled
            } catch (error: Exception) {
                TunnelManager.clearTransition()
                TunnelManager.reportConnectionIssue(
                    if (remoteManagedProfile) {
                        "Не удалось проверить доступ"
                    } else {
                        "Не удалось начать подключение"
                    },
                    error.message ?: "Проверьте интернет и повторите попытку.",
                )
            }
        }
    }

    fun openHashesSettings() {
        if (!wdttLinkMode) {
            showHashesDialog = true
            return
        }
        scope.launch {
            val parts = settingsStore.materializeActiveLinkProfile()
            if (parts == null) {
                Toast.makeText(
                    context,
                    "Не удалось подготовить профиль. Получите или добавьте ссылку подключения заново.",
                    Toast.LENGTH_LONG
                ).show()
                return@launch
            }
            val slots = parseVkHashSlots(parts.hashes)
            vkHash1 = slots.getOrElse(0) { "" }
            vkHash2 = slots.getOrElse(1) { "" }
            vkHash3 = slots.getOrElse(2) { "" }
            vkHash4 = slots.getOrElse(3) { "" }
            userConnectionEditor = ""
            showHashesDialog = true
        }
    }

    fun openUserLinkEditor() {
        userConnectionMethod = "link"
        userLinkInput = if (wdttLinkMode) wdttLink else ""
        userConnectionEditor = "link"
    }

    fun openRemoteUpdateEditor() {
        userLinkInput = ""
        userConnectionEditor = "remote-update"
    }

    fun openUserManualEditor() {
        userConnectionMethod = "manual"
        scope.launch {
            if (wdttLinkMode && linkConnectionPresent) {
                val materialized = settingsStore.materializeActiveLinkProfile()
                if (materialized == null) {
                    Toast.makeText(
                        context,
                        "Не удалось подготовить ссылку для ручного изменения.",
                        Toast.LENGTH_LONG
                    ).show()
                    return@launch
                }
            } else if (wdttLinkMode) {
                settingsStore.saveWdttLinkMode(false)
                settingsStore.saveWdttLink("")
            }
            userLinkInput = ""
            userConnectionEditor = "manual"
        }
    }

    fun saveUserWdttLink() {
        val cleanLink = userLinkInput.filterNot(Char::isWhitespace)
        val remoteDocument = RemoteDocumentGateway.extractLink(cleanLink)
        if (remoteManagedProfile && remoteDocument == null) {
            Toast.makeText(
                context,
                "Вставьте короткую HTTPS-ссылку обновления для этого профиля.",
                Toast.LENGTH_LONG
            ).show()
            return
        }
        if (remoteDocument != null) {
            val opened = runCatching {
                context.startActivity(
                    Intent(context, MainActivity::class.java)
                        .setAction(Intent.ACTION_VIEW)
                        .setData(Uri.parse(remoteDocument.url))
                        .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP)
                )
            }.isSuccess
            if (opened) {
                userLinkInput = ""
                userConnectionEditor = ""
            } else {
                Toast.makeText(
                    context,
                    "Не удалось открыть ссылку обновления.",
                    Toast.LENGTH_LONG
                ).show()
            }
            return
        }
        if (WdttDeepLink.parse(cleanLink, allowMissingHashes = true) == null) return
        scope.launch {
            val managedAccess = withContext(Dispatchers.IO) {
                settingsStore.accessLifecycleForProfile(activeProfile).managed
            }
            val result = settingsStore.applyWdttDeepLink(
                plan = WdttDeepLinkApplyPlan(
                    link = cleanLink,
                    targetProfile = activeProfile,
                    requiresConfirmation = hasConnectionSource,
                    storeAsLink = false
                ),
                resetRemoteContinuation = !managedAccess,
                remoteManaged = false
            )
            if (result == null) {
                Toast.makeText(context, "Ссылка TARVIS не распознана.", Toast.LENGTH_LONG).show()
            } else {
                userConnectionMethod = "link"
                userLinkInput = ""
                userConnectionEditor = ""
                Toast.makeText(context, "Подключение сохранено", Toast.LENGTH_SHORT).show()
            }
        }
    }

    // ═══ Dialogs ═══
    if (userConnectionEditor == "link" || userConnectionEditor == "remote-update") {
        UserWdttLinkDialog(
            linkText = userLinkInput,
            onLinkTextChange = { userLinkInput = it.filterNot(Char::isWhitespace) },
            onPaste = {
                val clipboard = context.getSystemService(ClipboardManager::class.java)
                val pasted = clipboard
                    ?.primaryClip
                    ?.takeIf { it.itemCount > 0 }
                    ?.getItemAt(0)
                    ?.coerceToText(context)
                    ?.toString()
                    .orEmpty()
                    .filterNot(Char::isWhitespace)
                if (pasted.isBlank()) {
                    Toast.makeText(context, "В буфере обмена нет ссылки", Toast.LENGTH_SHORT).show()
                } else {
                    userLinkInput = pasted
                }
            },
            onSave = ::saveUserWdttLink,
            allowMissingHashes = true,
            remoteUpdateOnly = userConnectionEditor == "remote-update" || remoteManagedProfile,
            cachedAction = cachedRemoteAction,
            onCachedAction = {
                val clipboard = context.getSystemService(ClipboardManager::class.java)
                clipboard?.setPrimaryClip(
                    ClipData.newPlainText(
                        cachedRemoteAction.clipboardLabel.ifBlank { "TARVIS" },
                        cachedRemoteAction.payload,
                    )
                )
                val opened = runCatching {
                    launchRemoteTarget(context, cachedRemoteAction.target)
                }.isSuccess
                Toast.makeText(
                    context,
                    if (opened) {
                        cachedRemoteAction.copiedMessage.ifBlank {
                            "Данные скопированы. Продолжите в открывшемся приложении."
                        }
                    } else {
                        cachedRemoteAction.failedMessage.ifBlank {
                            "Данные скопированы, но страницу не удалось открыть."
                        }
                    },
                    Toast.LENGTH_LONG,
                ).show()
            },
            title = if (userConnectionEditor == "remote-update" || remoteManagedProfile) {
                "Обновить маршрут"
            } else if (compactTunnelInterface) {
                "Добавить ссылку TARVIS"
            } else {
                "Ссылка TARVIS"
            },
            subtitle = if (userConnectionEditor == "remote-update" || remoteManagedProfile) {
                ""
            } else if (compactTunnelInterface) {
                "Ссылку может бесплатно выдать владелец любого совместимого сервера."
            } else {
                "Вставьте ссылку подключения для текущего профиля."
            },
            onDismiss = {
                userLinkInput = ""
                userConnectionEditor = ""
            }
        )
    }

    if (userConnectionEditor == "manual" && !remoteManagedProfile) {
        UserManualConnectionDialog(
            initialPeer = peerInput,
            initialPassword = savedConnectionPassword,
            initialManualPortsEnabled = manualPortsEnabled,
            initialServerDtlsPort = serverDtlsPortInput,
            initialServerWgPort = serverWgPortInput,
            initialLocalPort = portInput,
            portsHint = if (compactTunnelInterface) {
                "Включите, только если владелец сервера выдал другие порты."
            } else {
                "Включите, если сервер настроен на другие порты."
            },
            onSave = { draft ->
                scope.launch {
                    settingsStore.saveManualTunnelConnection(
                        peer = draft.peer,
                        password = draft.password,
                        manualPortsEnabled = draft.manualPortsEnabled,
                        serverDtlsPort = draft.serverDtlsPort,
                        serverWgPort = draft.serverWgPort,
                        listenPort = draft.localPort,
                    )
                    peerInput = draft.peer
                    manualPortsEnabled = draft.manualPortsEnabled
                    serverDtlsPortInput = draft.serverDtlsPort.toString()
                    serverWgPortInput = draft.serverWgPort.toString()
                    portInput = draft.localPort.toString()
                    userConnectionEditor = ""
                    Toast.makeText(context, "Подключение сохранено", Toast.LENGTH_SHORT).show()
                }
            },
            onDismiss = { userConnectionEditor = "" }
        )
    }

    if (showSecretsDialog) {
        SecretsDialog(
            settingsStore = settingsStore,
            title = if (compactTunnelInterface) "Пароль и порты" else "Секреты",
            passwordLabel = if (compactTunnelInterface) {
                "Пароль подключения"
            } else {
                "Пароль туннеля"
            },
            passwordPlaceholder = if (compactTunnelInterface) {
                "Введите пароль, выданный владельцем сервера"
            } else {
                "Введите пароль туннеля"
            },
            allowPortsSelection = compactTunnelInterface,
            initialPassword = savedConnectionPassword,
            manualPortsEnabled = manualPortsEnabled,
            initialServerDtlsPort = serverDtlsPortInput,
            initialServerWgPort = serverWgPortInput,
            initialLocalPort = portInput,
            onSaved = { dtls, wg, local ->
                serverDtlsPortInput = dtls
                serverWgPortInput = wg
                portInput = local
            },
            onDismiss = { showSecretsDialog = false }
        )
    }

    if (showHashesDialog) {
        val activeAccessSnapshot by
            settingsStore.activeTunnelAccessUiSnapshot.collectAsStateWithLifecycle()
        val accessLifecycle = activeAccessSnapshot
            ?.takeIf { it.profileIndex == activeProfile }
            ?.lifecycle
            ?: AccessLifecycleUiState.Unmanaged
        val hashCheckCaptchaMode = if (autoCaptchaEnabled) "auto" else "wv"
        HashesDialog(
            settingsStore = settingsStore,
            profileIndex = activeProfile,
            hash1 = vkHash1,
            hash2 = vkHash2,
            hash3 = vkHash3,
            hash4 = vkHash4,
            activeFingerprint = activeFingerprint,
            activeClientIds = activeClientIds,
            customVkCredentialsEnabled = customVkCredentialsEnabled,
            customVkClientId = customVkClientId,
            customVkClientSecret = customVkClientSecret,
            remoteContinuation = RemoteContinuation(
                available = boundContinuationAvailable(
                    hasCredential = remoteActionKey.isNotBlank(),
                    hasEndpoint = remoteActionUrl.isNotBlank(),
                    remoteAvailability = accessLifecycle.continuationAvailable,
                    expiresAtSeconds = accessLifecycle.continuationExpiresAtSeconds,
                ),
                key = remoteActionKey,
                url = remoteActionUrl
            ),
            remoteAccessLifecycle = accessLifecycle,
            remoteAction = profileRemoteAction,
            vkCallsPreflight = vkCallsPreflight,
            captchaMode = hashCheckCaptchaMode,
            selectedWebViewManual = !autoCaptchaEnabled,
            onOpenProjectSupport = onOpenProjectSupport,
            onSave = { h1, h2, h3, h4 ->
                val cleaned1 = stripVkUrlStatic(h1)
                val cleaned2 = stripVkUrlStatic(h2)
                val cleaned3 = stripVkUrlStatic(h3)
                val cleaned4 = stripVkUrlStatic(h4)
                vkHash1 = cleaned1
                vkHash2 = cleaned2
                vkHash3 = cleaned3
                vkHash4 = cleaned4
                val maxWorkers = maxWorkersForHashSlots(
                    listOf(cleaned1, cleaned2, cleaned3, cleaned4),
                    profileMaxWorkers
                )
                val savedWorkers = if (workersInput > maxWorkers) {
                    roundToGroup(workersInput, maxWorkers).also { workersInput = it }
                } else {
                    workersInput
                }
                saveTunnelSettingsNow(
                    hashes = encodeVkHashSlots(cleaned1, cleaned2, cleaned3, cleaned4),
                    workers = savedWorkers
                ) {
                    showHashesDialog = false
                }
            },
            onDismiss = { showHashesDialog = false }
        )
    }

    if (showLaunchParameters) {
        TunnelLaunchParametersDialog(
            profileIndex = activeProfile,
            settingsStore = settingsStore,
            configuredHashes = if (wdttLinkMode) parsedLinkHashes else validHashes,
            tunnelMode = tunnelMode,
            vpnDnsSettings = vpnDnsSettings,
            onOpenDnsSettings = { showVpnDnsSettings = true },
            currentWorkers = currentWorkers,
            dynamicMaxWorkers = dynamicMaxWorkers,
            profileMaxWorkers = profileMaxWorkers,
            tunnelRunning = tunnelRunning,
            vkCallsPreflight = vkCallsPreflight,
            authorizedVkMode = authorizedVkMode,
            teamsMode = teamsMode,
            onVkModeChanged = { selected ->
                authorizedVkMode = selected
            },
            onVkHashesApplied = {
                Toast.makeText(context, "ВК-хеши применены", Toast.LENGTH_SHORT).show()
            },
            autoCaptchaEnabled = autoCaptchaEnabled,
            rtNetwork = rtNetwork,
            onWorkersChange = { selected ->
                workersInput = roundToGroup(selected, dynamicMaxWorkers)
            },
            onWorkersChangeFinished = { selected ->
                saveWorkersNow(roundToGroup(selected, dynamicMaxWorkers))
            },
            onPowerHelp = { showPowerHelp = true },
            onVkCallsHelp = { showVkCallsHelp = true },
            onVkCallsChange = { enabled ->
                vkCallsSetting.change(enabled, settingsStore.uiSettingWriteScope,
                    { settingsStore.saveVkCallsPreflight(it, activeProfile) }, settingSaveFailure)
            },
            onAutoCaptchaHelp = { showAutoCaptchaHelp = true },
            onAutoCaptchaChange = { enabled ->
                captchaSetting.change(enabled, settingsStore.uiSettingWriteScope,
                    { settingsStore.saveCaptchaPreference(it, activeProfile) }, settingSaveFailure)
            },
            onRtNetworkSettings = { showRtNetworkSettings = true },
            onDismiss = { showLaunchParameters = false },
        )
    }

    if (showVpnDnsSettings) {
        VpnDnsSettingsDialog(
            initialSettings = vpnDnsSettings,
            onApply = { selectionId, customServers ->
                scope.launch {
                    runCatching {
                        settingsStore.saveVpnDnsSettings(
                            selectionId = selectionId,
                            customServersRaw = customServers,
                            profileIndex = activeProfile,
                        )
                    }.onSuccess { saved ->
                        showVpnDnsSettings = false
                        TunnelManager.noteVpnDnsEvent(
                            key = "settings_${saved.profileIndex}_${saved.selectionId}",
                            message = buildString {
                                append("Для профиля «")
                                append(vpnProfileDisplayName(saved.profileIndex, profileNames))
                                append("» выбран режим DNS «")
                                append(saved.title)
                                append("».")
                                if (
                                    tunnelRunning &&
                                    TunnelManager.activeTunnelProfile.value == saved.profileIndex
                                ) {
                                    append(" Обновляем системный VPN-интерфейс.")
                                } else {
                                    append(" Настройка применится при следующем подключении этого профиля.")
                                }
                            },
                            warning = false,
                        )
                        TunnelManager.scheduleWireGuardReload(saved.profileIndex)
                    }.onFailure { error ->
                        Toast.makeText(
                            context,
                            error.message ?: "Не удалось сохранить DNS.",
                            Toast.LENGTH_LONG,
                        ).show()
                    }
                }
            },
            onDismiss = { showVpnDnsSettings = false },
        )
    }

    if (showSocksSettings) {
        ProxySettingsDialog(
            mode = if (tunnelModeUsesLocalProxy(tunnelMode)) tunnelMode else lastProxyMode,
            initialPort = socksPortInput,
            initialUdpEnabled = socksUdpEnabled,
            initialAccess = proxyAccess,
            initialAuthEnabled = socksAuthEnabled,
            initialUsername = socksUsername,
            initialPassword = socksPassword,
            onSave = { draft ->
                tunnelMode = draft.mode
                lastProxyMode = draft.mode
                socksPortInput = draft.port.toString()
                socksUdpEnabled = draft.udpEnabled
                proxyAccess = draft.access
                socksAuthEnabled = draft.authEnabled
                socksUsername = draft.username
                socksPassword = draft.password
                scope.launch {
                    settingsStore.saveProxyMode(
                        mode = draft.mode,
                        port = draft.port,
                        udpEnabled = draft.udpEnabled,
                        access = draft.access,
                        authEnabled = draft.authEnabled,
                        username = draft.username,
                        password = draft.password,
                    )
                    VpnWidgetProvider.updateAllWidgets(context)
                }
                showSocksSettings = false
            },
            onDismiss = { showSocksSettings = false },
        )
    }

    if (showProxyCopyDialog) {
        ProxyCopyDialog(
            profileName = vpnProfileDisplayName(activeProfile, profileNames),
            mode = tunnelMode,
            access = proxyAccess,
            port = socksPortInput.toIntOrNull() ?: normalizeProxyPort(0, tunnelMode),
            readyAddresses = proxyReadyAddresses,
            lanBinding = findProxyLanBinding(),
            authEnabled = socksAuthEnabled,
            username = socksUsername,
            password = socksPassword,
            onDismiss = { showProxyCopyDialog = false },
        )
    }

    if (showSocksHelp) {
        SettingsHelpDialog(
            title = "Режимы работы",
            paragraphs = listOf(
                "VPN\nTARVIS создаёт системный VPN Android и сам направляет трафик приложений через профиль. Это самый простой вариант, но он занимает единственный VPN-слот устройства.",
                "ПРОКСИ\nНе занимает системный VPN-слот. Доступны SOCKS5, HTTP CONNECT и «Авто»: последний принимает оба протокола на одном порту. Адрес нужно указать во внешнем приложении вручную.",
                "SOCKS5\nРекомендуется для внешних VPN-клиентов и программ, создающих прокси-цепочки. Например: v2rayNG, NekoBox и Exclave. TCP работает всегда, а UDP — через включаемый UDP ASSOCIATE.",
                "HTTP CONNECT\nСовместимый TCP-прокси для браузеров и программ без SOCKS5. UDP, QUIC и ICMP он не передаёт. В VPN-клиентах системный DNS и полноценный интернет через HTTP не гарантируются — для них выберите SOCKS5 с UDP.",
                "Доступ к прокси\n«Оба» одновременно публикует прокси на 127.0.0.1 и конкретном частном адресе телефона. «Устройство» оставляет только 127.0.0.1, а «Сеть» — только Wi-Fi или точку доступа. Любой доступ к сети ограничен ближайшей подсетью и требует логин с паролем. Прокси не шифрует участок до телефона, поэтому используйте его только в доверенной сети.",
                "Цепочка без циклов\nОбязательно исключите TARVIS (com.wdtt.plus) из маршрутизации внешнего VPN-клиента. Иначе он перехватит транспорт TARVIS, отправит его обратно в этот же прокси, интернет пропадёт, а счётчик быстро вырастет. При обнаружении такого цикла TARVIS остановит прокси. После исправления настройки запустите оба соединения снова.",
                "Ограничения\nПрокси маршрутизируют IPv4. SOCKS5 UDP-фрагментация и raw IP/ICMP не поддерживаются; обычный UDP через UDP ASSOCIATE работает.",
            ),
            highlightedParagraphIndices = setOf(4),
            onDismiss = { showSocksHelp = false },
        )
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .focusGroup()
            .verticalScroll(scrollState)
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            TunnelRemoteActionSection(
                settingsStore = settingsStore,
                activeProfile = activeProfile,
                interfaceRole = interfaceRole,
                hasConnectionSource = hasConnectionSource,
                dismissed = remoteCardDismissed,
                onOpenProjectSupport = onOpenProjectSupport,
            )

            Text(
                "Настройки соединения (${vpnProfileDisplayName(activeProfile, profileNames)})",
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)
                    .wrapContentHeight(Alignment.CenterVertically)
                    .onGloballyPositioned { onProfileHeaderBounds(it.boundsInWindow()) },
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.Bold),
                color = MaterialTheme.colorScheme.onSurface,
            )

            ManagedAccessLifecycleSection(
                settingsStore = settingsStore,
                activeProfile = activeProfile,
                routeUpdateAvailable = remoteManagedProfile,
                onRouteUpdate = ::openRemoteUpdateEditor,
            )

            if (!remoteManagedProfile) {
                CompactTunnelProfileCard(
                    modifier = Modifier.onGloballyPositioned { onProfileHeaderBoundary(it.boundsInWindow().top) },
                    hasConnection = hasConnectionSource,
                    connectionMethod = userConnectionMethod,
                    savedConnectionMethod = savedConnectionInputMethod,
                    needsAttention = connectionNeedsAttention,
                    onConnectionMethodChange = { method ->
                        userConnectionMethod = method
                        userLinkInput = ""
                        userConnectionEditor = ""
                    },
                    onAddLinkClick = ::openUserLinkEditor,
                    onManualClick = ::openUserManualEditor,
                    enabled = !tunnelRunning,
                )
            }
            AppSectionCard(
                modifier = if (remoteManagedProfile) Modifier.onGloballyPositioned { onProfileHeaderBoundary(it.boundsInWindow().top) } else Modifier,
                containerColor = if (proxySettingsNeedAttention) {
                    MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.24f)
                } else null,
                contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp),
                verticalArrangement = Arrangement.spacedBy(3.dp),
            ) {
                val proxyModeSelected = tunnelModeUsesLocalProxy(tunnelMode)
                val normalizedPort = socksPortInput.toIntOrNull()?.let {
                    normalizeProxyPort(it, tunnelMode)
                } ?: normalizeProxyPort(0, tunnelMode)
                val proxyNeedsLanAddress = proxyModeSelected && proxyAccessIncludesLan(proxyAccess)
                var currentLanBinding by remember(proxyAccess, activeProfile) {
                    mutableStateOf(if (proxyNeedsLanAddress) findProxyLanBinding() else null)
                }
                DisposableEffect(context, proxyNeedsLanAddress, activeProfile) {
                    if (!proxyNeedsLanAddress) {
                        currentLanBinding = null
                        onDispose { }
                    } else {
                        val connectivityManager =
                            context.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
                        var pendingRefresh: Job? = null
                        fun scheduleRefresh() {
                            pendingRefresh?.cancel()
                            pendingRefresh = scope.launch {
                                delay(350L)
                                currentLanBinding = withContext(Dispatchers.IO) {
                                    findProxyLanBinding()
                                }
                            }
                        }
                        val callback = object : ConnectivityManager.NetworkCallback() {
                            override fun onAvailable(network: Network) = scheduleRefresh()
                            override fun onLost(network: Network) = scheduleRefresh()
                            override fun onCapabilitiesChanged(
                                network: Network,
                                networkCapabilities: NetworkCapabilities,
                            ) = scheduleRefresh()
                        }
                        val request = NetworkRequest.Builder()
                            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                            .build()
                        runCatching { connectivityManager.registerNetworkCallback(request, callback) }
                        scheduleRefresh()
                        onDispose {
                            pendingRefresh?.cancel()
                            runCatching { connectivityManager.unregisterNetworkCallback(callback) }
                        }
                    }
                }
                val displayedProxyAddress = proxyDisplayAddress(
                    lanEnabled = proxyAccess == PROXY_ACCESS_LAN,
                    port = normalizedPort,
                    readyAddress = proxyReadyAddress.takeIf {
                        tunnelRunning && activeTunnelMode == tunnelMode
                    },
                    lanBinding = currentLanBinding,
                )
                BoxWithConstraints(modifier = Modifier.fillMaxWidth()) {
                    val showProxySettingsLabel = proxySettingsButtonShowsLabel(
                        maxWidth.value.roundToInt(),
                    )
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            "Режим работы",
                            style = MaterialTheme.typography.titleSmall,
                            fontWeight = FontWeight.SemiBold,
                        )
                        Spacer(Modifier.width(3.dp))
                        HintIconButton(hint = "Инструкция по режимам работы",
                            onClick = { showSocksHelp = true },
                            modifier = Modifier.size(34.dp).remoteHelpFocus(),
                        ) {
                            Icon(
                                Icons.AutoMirrored.Filled.HelpOutline,
                                contentDescription = "Инструкция по режимам работы",
                                modifier = Modifier.size(19.dp),
                            )
                        }
                        Spacer(Modifier.weight(1f))
                        if (proxyModeSelected) {
                            val settingsButtonShape = RoundedCornerShape(14.dp)
                            Surface(
                                onClick = {
                                    lastProxyMode = tunnelMode
                                    showSocksSettings = true
                                },
                                enabled = !tunnelRunning,
                                modifier = Modifier
                                    .height(34.dp)
                                    .iconHoldHint("Настройки ${tunnelModeStatusLabel(tunnelMode)}")
                                    .remoteCompactFocus(
                                        shape = settingsButtonShape,
                                        enabled = !tunnelRunning,
                                    ),
                                shape = settingsButtonShape,
                                color = Color.Transparent,
                                contentColor = if (tunnelRunning) {
                                    MaterialTheme.colorScheme.onSurface.copy(alpha = 0.38f)
                                } else if (proxySettingsNeedAttention) {
                                    MaterialTheme.colorScheme.error
                                } else {
                                    MaterialTheme.colorScheme.primary
                                },
                            ) {
                                Row(
                                    modifier = Modifier.padding(horizontal = 8.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.Center,
                                ) {
                                    Icon(
                                        Icons.Default.SettingsEthernet,
                                        contentDescription = "Настроить ${tunnelModeStatusLabel(tunnelMode)}",
                                        modifier = Modifier.size(18.dp),
                                    )
                                    if (showProxySettingsLabel) {
                                        Spacer(Modifier.width(6.dp))
                                        Text(
                                            "Настройки",
                                            style = MaterialTheme.typography.labelLarge,
                                            maxLines = 1,
                                        )
                                    }
                                }
                            }
                        }
                    }
                }
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(IntrinsicSize.Min)
                        .clip(RoundedCornerShape(24.dp))
                        .alpha(if (tunnelRunning) 0.55f else 1f),
                ) {
                    SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                        val modes = listOf(
                            Triple(TUNNEL_MODE_VPN, "VPN", "Системный VPN"),
                            Triple("proxy", "Прокси", "Локальный прокси"),
                        )
                        modes
                            .forEachIndexed { index, (mode, label, description) ->
                                val selected = if (mode == TUNNEL_MODE_VPN) {
                                    !proxyModeSelected
                                } else {
                                    proxyModeSelected
                                }
                                SegmentedButton(
                                    selected = selected,
                                    enabled = !tunnelRunning,
                                    onClick = {
                                        if (proxyModeSelected) lastProxyMode = tunnelMode
                                        tunnelMode = if (mode == TUNNEL_MODE_VPN) {
                                            TUNNEL_MODE_VPN
                                        } else {
                                            lastProxyMode
                                        }
                                        scope.launch {
                                            settingsStore.saveProxyMode(
                                                mode = tunnelMode,
                                                port = socksPortInput.toIntOrNull()
                                                    ?: normalizeProxyPort(0, tunnelMode),
                                                udpEnabled = socksUdpEnabled,
                                                access = proxyAccess,
                                                authEnabled = socksAuthEnabled,
                                                username = socksUsername,
                                                password = socksPassword,
                                            )
                                            VpnWidgetProvider.updateAllWidgets(context)
                                        }
                                    },
                                    shape = SegmentedButtonDefaults.itemShape(index, modes.size),
                                    icon = { StableSegmentedButtonIcon(selected = selected) },
                                ) {
                                    Text(
                                        label,
                                        textAlign = TextAlign.Center,
                                        fontWeight = if (selected) {
                                            FontWeight.SemiBold
                                        } else {
                                            FontWeight.Normal
                                        },
                                        modifier = Modifier.semantics {
                                            contentDescription = description
                                        },
                                    )
                                }
                            }
                    }
                    VerticalDivider(
                        modifier = Modifier
                            .align(Alignment.Center)
                            .fillMaxHeight()
                            .padding(vertical = 4.dp),
                        thickness = 1.dp,
                        color = MaterialTheme.colorScheme.outline.copy(alpha = 0.72f),
                    )
                }
                if (proxyModeSelected) {
                    val runningThisMode = tunnelRunning && activeTunnelMode == tunnelMode
                    val copyAvailable = runningThisMode && proxyReadyAddresses.isNotEmpty()
                    val visibleProxyAddresses = if (runningThisMode) {
                        proxyReadyAddresses
                    } else {
                        expectedProxyReadyAddresses(
                            access = proxyAccess,
                            port = normalizedPort,
                            lanHost = currentLanBinding?.host,
                        )
                    }
                    Box(modifier = Modifier.fillMaxWidth()) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(end = if (copyAvailable) 48.dp else 0.dp),
                            verticalArrangement = Arrangement.spacedBy(1.dp),
                        ) {
                            Text(
                                text = proxyTunnelAddressSummary(
                                    mode = tunnelMode,
                                    fallbackAddress = displayedProxyAddress,
                                    readyAddresses = visibleProxyAddresses,
                                    running = runningThisMode,
                                ),
                                modifier = Modifier.fillMaxWidth(),
                                style = MaterialTheme.typography.bodySmall,
                                color = if (runningThisMode && proxyReadyAddress != null) {
                                    MaterialTheme.colorScheme.primary
                                } else {
                                    MaterialTheme.colorScheme.onSurfaceVariant
                                },
                            )
                            Text(
                                text = buildString {
                                    when (tunnelMode) {
                                        TUNNEL_MODE_AUTO -> append("SOCKS5 TCP+UDP · HTTP TCP")
                                        TUNNEL_MODE_SOCKS5 -> {
                                            append("SOCKS5 TCP")
                                            if (socksUdpEnabled) append("+UDP")
                                        }
                                        else -> append("HTTP TCP")
                                    }
                                    append(" · ")
                                    append(
                                        when (proxyAccess) {
                                            PROXY_ACCESS_BOTH -> "Оба доступа"
                                            PROXY_ACCESS_LAN -> "Сеть"
                                            else -> "Устройство"
                                        },
                                    )
                                    append(if (socksAuthEnabled) " · с паролем" else " · без пароля")
                                },
                                modifier = Modifier.fillMaxWidth(),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                        if (copyAvailable) {
                            HintIconButton(hint = "Выбрать параметры прокси для копирования",
                                onClick = { showProxyCopyDialog = true },
                                modifier = Modifier
                                    .align(Alignment.BottomEnd)
                                    .size(38.dp)
                                    .remoteCompactFocus(shape = CircleShape),
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Icon(
                                        Icons.Default.ContentCopy,
                                        contentDescription = "Выбрать параметры прокси для копирования",
                                        modifier = Modifier.size(18.dp),
                                        tint = MaterialTheme.colorScheme.primary,
                                    )
                                    Icon(
                                        Icons.Default.ArrowDropDown,
                                        contentDescription = null,
                                        modifier = Modifier.size(13.dp),
                                        tint = MaterialTheme.colorScheme.primary,
                                    )
                                }
                            }
                        }
                    }
                }
            }
            if (showManualConnectionFields) {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    // ═══ Настройки туннеля ═══
                    AppSectionCard(
                        contentPadding = PaddingValues(16.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp)
                    ) {
                        OutlinedTextField(
                            value = peerInput,
                            onValueChange = {
                                peerInput = it.filter { c -> !c.isWhitespace() }
                                scheduleSave()
                            },
                            label = { Text("IP сервера или домен (без порта)") },
                            placeholder = { Text("1.2.3.4 (или test.com)") },
                            singleLine = true,
                            enabled = !tunnelRunning,
                            isError = !isPeerValid && peerInput.isNotEmpty(),
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(16.dp),
                            colors = OutlinedTextFieldDefaults.colors(
                                focusedBorderColor = MaterialTheme.colorScheme.primary,
                                unfocusedBorderColor = MaterialTheme.colorScheme.outline.copy(alpha = 0.3f),
                            )
                        )

                        if (!teamsMode) OutlinedButton(
                            onClick = ::openHashesSettings,
                            enabled = !tunnelRunning,
                            modifier = Modifier.fillMaxWidth().heightIn(min = 56.dp),
                            shape = RoundedCornerShape(16.dp),
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            colors = ButtonDefaults.outlinedButtonColors(
                                containerColor = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.5f),
                                contentColor = MaterialTheme.colorScheme.onSurface
                            ),
                            border = BorderStroke(
                                1.dp,
                                if (hasInputHashErrors) MaterialTheme.colorScheme.error
                                else MaterialTheme.colorScheme.outline.copy(alpha = 0.5f)
                            )
                        ) {
                            Icon(Icons.Default.Tag, null, Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            FlexibleButtonText("Настройка ВК-хешей ($filledHashCount/4)", fontWeight = FontWeight.SemiBold)
                        }

                        val errorTexts = hashErrors.filter { !it.contains("короткий") }
                        if (errorTexts.isNotEmpty()) {
                            Text(
                                text = errorTexts.joinToString(", "),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.error
                            )
                        }

                    }
                }
            }

            AppSectionCard(
                modifier = Modifier.alpha(if (tunnelRunning) 0.55f else 1f),
                containerColor = if (hashesNeedAttention || parametersNeedAttention) {
                    MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.24f)
                } else null,
                contentPadding = PaddingValues(horizontal = 16.dp, vertical = 12.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    if (!teamsMode) OutlinedButton(
                        onClick = ::openHashesSettings,
                        enabled = !tunnelRunning,
                        modifier = Modifier.weight(1f).height(48.dp),
                        shape = RoundedCornerShape(16.dp),
                        contentPadding = PaddingValues(horizontal = 6.dp, vertical = 4.dp),
                        colors = ButtonDefaults.outlinedButtonColors(
                            contentColor = if (hashesNeedAttention) {
                                MaterialTheme.colorScheme.error
                            } else {
                                MaterialTheme.colorScheme.primary
                            },
                        ),
                        border = BorderStroke(
                            1.dp,
                            if (hashesNeedAttention) MaterialTheme.colorScheme.error
                            else MaterialTheme.colorScheme.outline,
                        ),
                    ) {
                        Icon(
                            Icons.Default.Tag,
                            contentDescription = null,
                            modifier = Modifier.size(18.dp),
                        )
                        Spacer(Modifier.width(4.dp))
                        Text(
                            "ВК-хеши",
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            style = MaterialTheme.typography.labelLarge,
                            fontWeight = FontWeight.SemiBold,
                        )
                    }
                    OutlinedButton(
                        onClick = { showLaunchParameters = true },
                        enabled = !tunnelRunning,
                        modifier = Modifier.weight(1f).height(48.dp),
                        shape = RoundedCornerShape(16.dp),
                        contentPadding = PaddingValues(horizontal = 6.dp, vertical = 4.dp),
                        colors = ButtonDefaults.outlinedButtonColors(
                            contentColor = if (parametersNeedAttention) {
                                MaterialTheme.colorScheme.error
                            } else {
                                MaterialTheme.colorScheme.primary
                            },
                        ),
                        border = BorderStroke(
                            1.dp,
                            if (parametersNeedAttention) MaterialTheme.colorScheme.error
                            else MaterialTheme.colorScheme.outline,
                        ),
                    ) {
                        Icon(
                            Icons.Default.Tune,
                            contentDescription = null,
                            modifier = Modifier.size(18.dp),
                        )
                        Spacer(Modifier.width(4.dp))
                        Text(
                            "Параметры",
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            style = MaterialTheme.typography.labelLarge,
                            fontWeight = FontWeight.SemiBold,
                        )
                    }
                }
                Text(
                    text = buildAnnotatedString {
                        if (!teamsMode) {
                            append("ВК-хеши: ")
                            if (hashesNeedAttention) {
                                withStyle(
                                    SpanStyle(
                                        color = MaterialTheme.colorScheme.error,
                                        fontWeight = FontWeight.Bold,
                                    )
                                ) {
                                    append("$filledHashCount из 4")
                                }
                            } else {
                                append("$filledHashCount из 4")
                            }
                            append(" · ")
                        }
                        append(launchParametersSummary)
                    },
                    modifier = Modifier.fillMaxWidth(),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    lineHeight = 17.sp
                )
            }

        // ═══ Кнопки: Секреты + Подключить ═══
        val tunnelSecretsMissing = savedConnectionPassword.isBlank()

        Column(
            modifier = Modifier.fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            if (showManualConnectionFields) {
                OutlinedButton(
                    onClick = { showSecretsDialog = true },
                    enabled = !tunnelRunning,
                    modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp),
                    shape = RoundedCornerShape(16.dp),
                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp),
                    colors = ButtonDefaults.outlinedButtonColors(
                        containerColor = if (tunnelSecretsMissing) MaterialTheme.colorScheme.errorContainer else MaterialTheme.colorScheme.surface,
                        contentColor = if (tunnelSecretsMissing) MaterialTheme.colorScheme.onErrorContainer else MaterialTheme.colorScheme.onSurface
                    ),
                    border = BorderStroke(
                        1.dp,
                        if (tunnelSecretsMissing) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.outline.copy(alpha = 0.5f)
                    )
                ) {
                    Icon(imageVector = Icons.Default.Key, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(modifier = Modifier.width(6.dp))
                    FlexibleButtonText(
                        if (compactTunnelInterface) "Пароль и порты" else "Секреты",
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }

            AnimatedTunnelPowerButton(
                running = tunnelRunning,
                connectionProfileText = connectedProfile
                    ?.takeIf { tunnelRunning && it != activeProfile }
                    ?.let { profile ->
                        val mode = when (normalizeTunnelMode(activeTunnelMode)) {
                            TUNNEL_MODE_AUTO -> "Авто-прокси"
                            TUNNEL_MODE_HTTP -> "HTTP"
                            else -> tunnelModeStatusLabel(activeTunnelMode)
                        }
                        "$mode через «${vpnProfileDisplayName(profile, profileNames)}»"
                    },
                waiting = trustedWifiWaiting,
                transition = tunnelTransition,
                activeWorkers = activeWorkers,
                wakeRecoveryInProgress = wakeRecoveryInProgress,
                wakeRecoveryReadyWorkers = wakeRecoveryReadyWorkers,
                wakeRecoveryTargetWorkers = wakeRecoveryTargetWorkers,
                wakeRecoveryHeldConnection = wakeRecoveryHeldConnection,
                channelRecoveryCause = channelRecoveryCause,
                vpnInterfaceUp = if (tunnelModeUsesLocalProxy(activeTunnelMode)) {
                    proxyReadyAddress != null
                } else {
                    vpnInterfaceUp
                },
                targetWorkers = currentWorkers.toInt(),
                cooldownActive = cooldownActive,
                underlyingNetworkAvailable = underlyingNetworkAvailable,
                connectionErrorTitle = standaloneConnectionIssue
                    ?.takeIf { it.isError }
                    ?.title,
                enabled = tunnelTransition == TunnelTransition.IDLE &&
                    ((startReadiness.canStart && !cooldownActive) || tunnelRunning || trustedWifiWaiting),
                startIssueText = primaryStartIssue?.message,
                additionalStartIssueCount = (startReadiness.issues.size - 1).coerceAtLeast(0),
                onStartIssueClick = {
                    when (primaryStartIssue?.target) {
                        TunnelStartIssueTarget.CONNECTION -> {
                            if (userConnectionMethod == "link") openUserLinkEditor()
                            else openUserManualEditor()
                        }
                        TunnelStartIssueTarget.HASHES -> openHashesSettings()
                        TunnelStartIssueTarget.PARAMETERS -> showLaunchParameters = true
                        TunnelStartIssueTarget.PROXY_SETTINGS -> showSocksSettings = true
                        null -> Unit
                    }
                },
                onClick = {
                    if (tunnelTransition != TunnelTransition.IDLE) return@AnimatedTunnelPowerButton
                    if (tunnelRunning || trustedWifiWaiting) {
                        TunnelManager.noteStopRequested()
                        context.startService(
                            Intent(context, TunnelService::class.java).apply { action = "STOP" }
                        )
                    } else {
                        TunnelManager.clearConnectionIssue()
                        checkAccessAndStart()
                    }
                },
            )
        }

        if (trustedWifiWaiting) {
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(16.dp),
                color = MaterialTheme.colorScheme.secondaryContainer.copy(alpha = 0.72f),
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.secondary.copy(alpha = 0.35f))
            ) {
                Column(
                    modifier = Modifier.fillMaxWidth().padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(5.dp)
                ) {
                    Text(
                        "Ожидание доверенной сети",
                        style = MaterialTheme.typography.bodyMedium,
                        fontWeight = FontWeight.Bold,
                        color = MaterialTheme.colorScheme.onSecondaryContainer
                    )
                    Text(
                        trustedWifiState.status.ifBlank {
                            "VPN выключен в сети «${trustedWifiState.ssid}» и восстановится после выхода из неё."
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSecondaryContainer
                    )
                }
            }
        }

        standaloneConnectionIssue?.let { issue ->
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(16.dp),
                color = if (issue.isError) {
                    MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.72f)
                } else {
                    MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.55f)
                },
                border = BorderStroke(
                    1.dp,
                    if (issue.isError) MaterialTheme.colorScheme.error.copy(alpha = 0.35f)
                    else MaterialTheme.colorScheme.outline.copy(alpha = 0.25f)
                )
            ) {
                Column(
                    modifier = Modifier.fillMaxWidth().padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(5.dp)
                ) {
                    Text(
                        text = issue.title,
                        style = MaterialTheme.typography.bodyMedium,
                        fontWeight = FontWeight.Bold,
                        color = if (issue.isError) MaterialTheme.colorScheme.onErrorContainer else MaterialTheme.colorScheme.onSurface
                    )
                    Text(
                        text = issue.action,
                        style = MaterialTheme.typography.bodySmall,
                        color = if (issue.isError) MaterialTheme.colorScheme.onErrorContainer else MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    if (issue.kind in setOf(ConnectionIssueKind.VK_GUEST_AUTH_REQUIRED, ConnectionIssueKind.VK_MODE_SETTINGS)) {
                        OutlinedButton(onClick = { showLaunchParameters = true }, modifier = Modifier.fillMaxWidth()) {
                            Text("Открыть выбор режима ВК")
                        }
                    }
                }
            }
        }
    }
    }

    if (showRtNetworkSettings) {
        RtNetworkSettingsDialog(
            rtNetwork = rtNetwork,
            connectionPath = connectionPath.takeIf { tunnelRunning && activeWorkers > 0 }.orEmpty(),
            onConnectionModeChange = { stream ->
                rtNetworkSetting.change(stream, settingsStore.uiSettingWriteScope,
                    { settingsStore.saveConnectionMode(it, activeProfile) }, settingSaveFailure)
            },
            turnSni = rtTurnSniInput,
            turnSniValid = normalizeRtTurnSni(rtTurnSniInput) != null,
            rtMasque = rtMasque,
            rtMasqueServerBootstrap = effectiveRtMasqueServerBootstrap,
            serverAccess = rtMasqueServerAccess,
            tunnelRunning = tunnelRunning,
            onTurnSniChange = { value ->
                val nextSni = value.filterNot(Char::isWhitespace).take(253)
                rtTurnSniInput = nextSni
                saveJob?.cancel()
                saveJob = scope.launch {
                    delay(300)
                    settingsStore.saveConnectionSni(nextSni, activeProfile)
                }
            },
            onRtMasqueChange = { enabled ->
                if (enabled) {
                    showRtMasqueConsent = true
                } else {
                    rtMasqueSetting.change(false, settingsStore.uiSettingWriteScope,
                        { settingsStore.saveRtMasque(it, activeProfile) }, settingSaveFailure)
                }
            },
            onServerBootstrapChange = { enabled ->
                rtMasqueServerSetting.change(enabled, settingsStore.uiSettingWriteScope,
                    { settingsStore.saveRtMasqueServerBootstrap(it, activeProfile) }, settingSaveFailure)
            },
            onShowRtHelp = { showRtNetworkHelp = true },
            onShowMasqueHelp = { showRtMasqueHelp = true },
            onShowServerHelp = { showRtMasqueServerBootstrapHelp = true },
            onDismiss = { showRtNetworkSettings = false },
        )
    }
    if (showPowerHelp) {
        PowerHelpDialog(
            minWorkers = WORKERS_PER_GROUP,
            maxWorkers = dynamicMaxWorkers.toInt(),
            currentWorkers = currentWorkers.toInt(),
            profileMaxWorkers = profileMaxWorkers,
            teamsMode = teamsMode,
            onDismiss = { showPowerHelp = false }
        )
    }
    if (showVkCallsHelp) {
        SettingsHelpDialog(
            title = "Быстрые ВК Звонки",
            paragraphs = listOf(
                "Настройка работает только в режиме «Анонимно». Включено — первым используется быстрый гостевой способ ВК Звонков. Выключено — используются другие анонимные способы; вход с аккаунтом от этого не включается.",
                "Если быстрый способ недоступен, приложение может перейти к резервным реквизитам и выбранным встроенным Client ID. Для этих способов действует выбранный режим капчи.",
                "Если ВК требует авторизацию, смена гостевого способа не гарантирует подключение. Выберите «С аккаунтом» в меню «Режим ВК» и подключите аккаунт. При этом быстрые звонки отключаются, а этот переключатель скрывается."
            ),
            onDismiss = { showVkCallsHelp = false }
        )
    }
    if (showAutoCaptchaHelp) {
        SettingsHelpDialog(
            title = "Режим капчи",
            paragraphs = listOf(
                "Эта настройка применяется только к резервным провайдерам анонимного режима. При входе с аккаунтом проверка ВК открывается отдельно и требует вашего действия.",
                "Авто капча: каждый свежий challenge сначала решается через Auto WebView. Go v2 и ручной WebView используются как запасные этапы, если автоматический WebView не дал рабочий токен или ВК потребовал более строгую проверку.",
                "Всегда вручную: если legacy-провайдер получил капчу, приложение сразу открывает WebView для самостоятельного прохождения проверки."
            ),
            onDismiss = { showAutoCaptchaHelp = false }
        )
    }
    if (showRtNetworkHelp) {
        SettingsHelpDialog(
            title = "Подключение",
            paragraphs = listOf(
                "UDP\nВыбран по умолчанию. Сначала проверяет UDP; если он недоступен, подключается через TCP/TLS. Отказ одного адреса не мешает проверке других UDP-путей и не отключает рабочие каналы. После серии неудач подключение повторяется автоматически с короткой паузой. Рабочее резервное соединение сохраняется до следующего подключения или смены сети.",
                "TCP/TLS\nПодключается через TLS и TCP, не использует внешний UDP и HTTP/3. Подходит для сетей, в которых UDP недоступен или вызывает проблемы. Приложения внутри VPN по-прежнему могут использовать UDP.",
                "Проверка и восстановление\nВ обоих режимах приложение проверяет ответ вашего сервера и восстанавливает потерянные каналы, сохраняя рабочие. После серии неудач действует короткая пауза с автоматическим повтором. Настройка сохраняется отдельно для каждого профиля.",
                "Внешний SNI\nИмя домена для внешнего TLS-соединения. Применяется к TURN/TLS и MASQUE; в TURN/TCP и UDP не используется. Меняйте его, только если знаете подходящее значение для своей сети.",
                "MASQUE\nДополнительный способ подключения через Cloudflare, если основные способы недоступны. Доступен в обоих режимах после отдельного включения и согласия с условиями Cloudflare. Может увеличить задержку и время подключения.",
                "Регистрация по SSH\nНужна только тогда, когда первая регистрация WARP для MASQUE не проходит напрямую. Использует сервер, указанный в «Деплой» по значку ключа; весь VPN-трафик через этот SSH-канал не направляется. Если регистрация уже сохранена, SSH не нужен.",
                "Если интернет пропал полностью\nНастройки подключения не восстанавливают услугу мобильного оператора. Если не открываются даже разрешённые сайты, проверьте мобильный интернет без VPN.",
            ),
            onDismiss = { showRtNetworkHelp = false }
        )
    }
    if (showRtMasqueHelp) {
        SettingsHelpDialog(
            title = "MASQUE",
            paragraphs = listOf(
                "Когда использовать\nВключите MASQUE, если обычные способы подключения недоступны. Это дополнительное соединение через Cloudflare для обоих режимов.",
                "Как подключается\nСначала используется HTTP/2. HTTP/3 доступен только в режиме UDP. Режим TCP/TLS использует только HTTP/2. Отказ отдельного адреса не исключает остальные пути. При новом подключении доступность проверяется снова.",
                "Регистрация WARP\nПри первом использовании MASQUE приложение регистрирует устройство в Cloudflare WARP. Регистрация начинается только при переходе к этому резервному способу. Данные сохраняются в защищённом хранилище приложения и используются повторно.",
                "Если регистрация не проходит\nПриложение сначала обращается к Cloudflare напрямую. Настройка «Регистрация по SSH» позволяет выполнить регистрацию через сервер из «Деплой» по значку ключа, если прямое соединение не установилось. Само подключение MASQUE через SSH не идёт.",
                "Конфиденциальность\nCloudflare обрабатывает внешнее соединение и может видеть служебные сведения и адреса назначения. Шифрование между приложением и вашим TARVIS-сервером сохраняется. Для включения нужно согласиться с условиями Cloudflare.",
                "Ограничения\nMASQUE может увеличить время подключения, задержку, расход батареи и трафика. Он не гарантирует доступ, если сеть блокирует необходимые адреса или соединения с Cloudflare.",
                "Сброс регистрации\nИспользуйте сброс только при сообщении о повреждённых или отклонённых данных WARP. Он удаляет сохранённые ключи: при следующем использовании MASQUE потребуется новая регистрация. Обычную сетевую блокировку сброс не исправляет.",
            ),
            onDismiss = { showRtMasqueHelp = false },
            secondaryActionLabel = "Сбросить регистрацию WARP",
            secondaryActionEnabled = !tunnelRunning,
            onSecondaryActionDisabled = {
                Toast.makeText(context, warpResetBlockedMessage, Toast.LENGTH_LONG).show()
            },
            onSecondaryAction = {
                if (tunnelRunning) {
                    Toast.makeText(context, warpResetBlockedMessage, Toast.LENGTH_LONG).show()
                } else {
                    showRtMasqueHelp = false
                    showRtMasqueResetConfirm = true
                }
            },
        )
    }
    if (showRtMasqueServerBootstrapHelp) {
        SettingsHelpDialog(
            title = "Регистрация по SSH",
            paragraphs = listOf(
                "Когда использовать\nПомогает выполнить первоначальную регистрацию WARP, если Android не может напрямую установить TLS-соединение с API Cloudflare. Настройка работает в обоих режимах с включённым MASQUE; обычный трафик TARVIS, TURN и последующие соединения MASQUE через сервер не проходят.",
                "Настройка сервера\nНастройка доступна, если в активном профиле «Деплой» по значку ключа указан адрес сервера и выбран рабочий вход по SSH: пароль либо корректный приватный ключ. Если данных не хватает, рядом с переключателем указана точная причина.",
                "Расположение сервера\nВероятнее всего, нужен иностранный сервер за пределами РФ — российский сервер может встретить те же ограничения доступа к Cloudflare.",
                "Доступность SSH\nSSH-сервер должен быть доступен из текущей сети и разрешать TCP-переадресацию.",
                "Как это работает\nНа сервер ничего не устанавливается. TARVIS временно использует стандартную SSH-переадресацию только для HTTPS-запросов регистрации; сертификат Cloudflare проверяется сквозным TLS. Cloudflare видит IP сервера, а владелец сервера — факт соединения и объём, но не содержимое HTTPS.",
                "Порядок попыток\nСначала приложение всё равно пробует прямые безопасные HTTPS-пути. К SSH оно переходит только при сбое до отправки регистрационных данных, поэтому запрос не дублируется небезопасным образом. Ошибка SSH записывается в журнал, а незавершённая регистрация не сохраняется.",
                "После регистрации\nПосле успешной регистрации SSH-выход закрывается, а данные WARP сохраняются в приватном хранилище. Пока сохранённая регистрация корректна, приложение не создаёт новую и регистрация по SSH не требуется — даже после перезапуска или временного выключения MASQUE."
            ),
            highlightedParagraphIndices = setOf(2),
            onDismiss = { showRtMasqueServerBootstrapHelp = false },
        )
    }
    if (showRtMasqueConsent) {
        val linkColor = MaterialTheme.colorScheme.primary
        val cloudflareTerms = buildAnnotatedString {
            append("Включая MASQUE, вы соглашаетесь с ")
            withLink(
                LinkAnnotation.Url(
                    url = "https://www.cloudflare.com/application/terms/",
                    styles = TextLinkStyles(
                        style = SpanStyle(
                            color = linkColor,
                            fontWeight = FontWeight.SemiBold,
                            textDecoration = TextDecoration.Underline,
                        ),
                    ),
                ),
            ) {
                append("условиями Cloudflare")
            }
            append(" и разрешаете TARVIS зарегистрировать отдельное устройство WARP.")
        }
        BoundedAlertDialog(
            onDismissRequest = { showRtMasqueConsent = false },
            title = { Text("Включить MASQUE?") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("Это дополнительное соединение через Cloudflare. Сервис будет обрабатывать внешний туннель и сможет видеть служебные сведения о подключениях. При первом использовании MASQUE приложение зарегистрирует устройство WARP; для регистрации может потребоваться сеть без ограничений.")
                    Text(cloudflareTerms)
                }
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        showRtMasqueConsent = false
                        rtMasqueSetting.change(true, settingsStore.uiSettingWriteScope,
                            { settingsStore.saveRtMasque(it, activeProfile) }, settingSaveFailure)
                    },
                ) { Text("Согласен, включить") }
            },
            dismissButton = {
                TextButton(onClick = { showRtMasqueConsent = false }) {
                    Text("Отмена")
                }
            },
        )
    }
    if (showRtMasqueResetConfirm) {
        BoundedAlertDialog(
            onDismissRequest = { showRtMasqueResetConfirm = false },
            title = { Text("Сбросить регистрацию WARP?") },
            text = {
                Text(
                    "Будут удалены только локальные ключи и токен WARP. При следующем запуске VPN с включённым MASQUE приложение зарегистрирует новое устройство. Используйте это при сообщении о повреждённой или отклонённой конфигурации; обычную блокировку HTTP/2 или HTTP/3 такой сброс не исправляет."
                )
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        if (TunnelManager.running.value) {
                            showRtMasqueResetConfirm = false
                            Toast.makeText(context, warpResetBlockedMessage, Toast.LENGTH_LONG).show()
                            return@TextButton
                        }
                        showRtMasqueResetConfirm = false
                        scope.launch {
                            val result = withContext(Dispatchers.IO) {
                                val config = File(context.filesDir, RT_MASQUE_CONFIG_FILE_NAME)
                                when {
                                    !config.exists() -> "Регистрация WARP ещё не создана"
                                    config.delete() -> "Локальная регистрация WARP сброшена"
                                    else -> "Не удалось удалить регистрацию WARP"
                                }
                            }
                            Toast.makeText(context, result, Toast.LENGTH_LONG).show()
                        }
                    },
                ) { Text("Сбросить") }
            },
            dismissButton = {
                TextButton(onClick = { showRtMasqueResetConfirm = false }) {
                    Text("Отмена")
                }
            },
        )
    }
}

private data class ProxySettingsDraft(
    val mode: String,
    val port: Int,
    val udpEnabled: Boolean,
    val access: String,
    val authEnabled: Boolean,
    val username: String,
    val password: String,
)

internal fun proxyAccessInstructions(
    access: String,
    mode: String,
    address: String?,
    port: Int,
    authEnabled: Boolean,
): List<String> {
    val protocol = when (normalizeTunnelMode(mode)) {
        TUNNEL_MODE_AUTO -> "SOCKS5 или HTTP CONNECT"
        TUNNEL_MODE_HTTP -> "HTTP CONNECT"
        else -> "SOCKS5"
    }
    val credentials = if (authEnabled) {
        "Введите показанные ниже логин и пароль."
    } else {
        "Аутентификацию в клиенте оставьте выключенной."
    }
    val protocolNote = when (normalizeTunnelMode(mode)) {
        TUNNEL_MODE_AUTO ->
            "Авто принимает SOCKS5 и HTTP CONNECT на одном порту; SOCKS5 TCP и UDP включены всегда, HTTP передаёт TCP."
        TUNNEL_MODE_HTTP ->
            "HTTP CONNECT передаёт только TCP. В VPN-клиентах системный DNS и UDP могут не работать; для полного подключения выберите SOCKS5 с UDP."
        else -> "Для TCP и UDP оставьте UDP ASSOCIATE включённым."
    }
    val normalizedAccess = normalizeProxyAccess(access)
    return when (normalizedAccess) {
        PROXY_ACCESS_BOTH -> listOf(
            "Прокси одновременно доступен на этом телефоне и в текущей частной сети.",
            "Сохраните настройки и запустите режим ПРОКСИ в TARVIS.",
            "На этом телефоне используйте 127.0.0.1:$port, а на втором устройстве — ${address ?: "локальный адрес телефона"}:$port.",
            "В клиенте выберите $protocol. Изменение сетевого адреса TARVIS применит автоматически.",
            credentials,
            protocolNote,
        )
        PROXY_ACCESS_LAN -> listOf(
            "Подключите второе устройство к той же Wi-Fi-сети или к точке доступа этого телефона.",
            "Сохраните настройки и запустите режим ПРОКСИ в TARVIS.",
            "На втором устройстве откройте настройки прокси нужного приложения и выберите $protocol.",
            "Укажите адрес ${address ?: "телефона в локальной сети"} и порт $port. Не используйте 127.0.0.1 на втором устройстве.",
            credentials,
            protocolNote,
        )
        else -> listOf(
            "Сохраните настройки и запустите режим ПРОКСИ в TARVIS.",
            "Если прокси подключается к другому VPN-клиенту, исключите TARVIS (com.wdtt.plus) из маршрутизации этого VPN.",
            "В нужном приложении на этом телефоне откройте его собственные настройки прокси и выберите $protocol.",
            "Укажите адрес 127.0.0.1 и порт $port.",
            credentials,
            protocolNote,
        )
    }
}

internal fun proxySettingsClipboardText(
    httpMode: Boolean,
    address: String?,
    port: Int,
    authEnabled: Boolean,
    username: String,
    password: String,
): String = buildString {
    appendLine(if (httpMode) "HTTP CONNECT" else "SOCKS5")
    appendLine("Адрес: ${address ?: "не определён"}")
    append("Порт: $port")
    if (authEnabled) {
        appendLine()
        appendLine("Логин: $username")
        append("Пароль: $password")
    }
}

internal fun proxyTunnelAddressSummary(
    mode: String,
    fallbackAddress: String,
    readyAddresses: List<String>,
    running: Boolean,
): String = buildString {
    append(tunnelModeStatusLabel(mode))
    append(" · ")
    if (readyAddresses.isNotEmpty()) {
        if (running) append("готов: ")
        append(readyAddresses.distinct().joinToString(" · "))
    } else if (running) {
        append("не запущен")
    } else {
        append(fallbackAddress)
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun ProxySettingsDialog(
    mode: String,
    initialPort: String,
    initialUdpEnabled: Boolean,
    initialAccess: String,
    initialAuthEnabled: Boolean,
    initialUsername: String,
    initialPassword: String,
    onSave: (ProxySettingsDraft) -> Unit,
    onDismiss: () -> Unit,
) {
    val clipboardManager = LocalClipboardManager.current
    val context = LocalContext.current
    var port by remember(initialPort) { mutableStateOf(initialPort) }
    var udpEnabled by remember(initialUdpEnabled) { mutableStateOf(initialUdpEnabled) }
    var selectedAccess by remember(initialAccess) { mutableStateOf(normalizeProxyAccess(initialAccess)) }
    var authEnabled by remember(initialAuthEnabled, initialAccess) {
        mutableStateOf(initialAuthEnabled || proxyAccessNeedsAuthentication(initialAccess))
    }
    var username by remember(initialUsername) { mutableStateOf(initialUsername) }
    var password by remember(initialPassword) { mutableStateOf(initialPassword) }
    var passwordFocused by remember { mutableStateOf(false) }
    val passwordFocusRequester = remember { FocusRequester() }
    var showAccessHelp by rememberSaveable { mutableStateOf(false) }
    var showProtocolHelp by rememberSaveable { mutableStateOf(false) }
    var selectedMode by remember(mode) {
        mutableStateOf(
            normalizeTunnelMode(mode).takeIf(::tunnelModeUsesLocalProxy) ?: TUNNEL_MODE_AUTO,
        )
    }
    val httpMode = selectedMode == TUNNEL_MODE_HTTP
    val autoMode = selectedMode == TUNNEL_MODE_AUTO
    val includesDevice = proxyAccessIncludesDevice(selectedAccess)
    val includesLan = proxyAccessIncludesLan(selectedAccess)
    var lanBinding by remember { mutableStateOf(findProxyLanBinding()) }
    var lanCheckInProgress by remember { mutableStateOf(false) }
    val lanCheckRotation = remember { Animatable(0f) }
    val dialogScope = rememberCoroutineScope()
    val scrollState = rememberScrollState()
    val parsedPort = port.toIntOrNull()
    val displayedPort = parsedPort ?: normalizeProxyPort(0, selectedMode)
    val settingsProxyAddresses = buildList {
        if (includesDevice) add("$SOCKS5_LOOPBACK_HOST:$displayedPort")
        if (includesLan) lanBinding?.let { add("${it.host}:$displayedPort") }
    }
    val settingsProxyAddress = settingsProxyAddresses.firstOrNull()
    val portValid = parsedPort != null && parsedPort in 1..65535
    val authValid = !authEnabled ||
        isValidSocks5Credential(username) && isValidSocks5Credential(password)
    val lanValid = !includesLan || selectedAccess == PROXY_ACCESS_BOTH || lanBinding != null && authEnabled

    DisposableEffect(context, includesLan) {
        if (!includesLan) {
            onDispose { }
        } else {
            val connectivity = context.getSystemService(ConnectivityManager::class.java)
            var pendingRefresh: Job? = null
            fun scheduleRefresh() {
                pendingRefresh?.cancel()
                pendingRefresh = dialogScope.launch {
                    // События onAvailable и onCapabilitiesChanged обычно идут
                    // рядом. Короткий debounce ждёт обновления IP интерфейса и
                    // сводит их к одному чтению без периодического таймера.
                    delay(350L)
                    lanBinding = withContext(Dispatchers.IO) { findProxyLanBinding() }
                }
            }
            val callback = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) = scheduleRefresh()
                override fun onLost(network: Network) = scheduleRefresh()
                override fun onCapabilitiesChanged(
                    network: Network,
                    networkCapabilities: NetworkCapabilities,
                ) = scheduleRefresh()
            }
            runCatching {
                connectivity?.registerNetworkCallback(
                    NetworkRequest.Builder()
                        .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                        .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                        .build(),
                    callback,
                )
                scheduleRefresh()
            }
            onDispose {
                pendingRefresh?.cancel()
                runCatching { connectivity?.unregisterNetworkCallback(callback) }
            }
        }
    }

    if (showAccessHelp) {
        SettingsHelpDialog(
            title = "Доступ к прокси",
            paragraphs = listOf(
                "Оба — рекомендуемый вариант\nПрокси одновременно доступен приложениям телефона на 127.0.0.1 и устройствам в текущей частной сети. Если Wi-Fi или точка доступа пока не найдены, адрес телефона продолжит работать.",
                "Устройство — для приложений на этом телефоне\nСохраните настройки, запустите ПРОКСИ, затем в самом нужном приложении выберите SOCKS5 или HTTP CONNECT и укажите 127.0.0.1 с показанным портом. Общей автоматической настройки для произвольных приложений в Android нет.",
                "Сеть — для другого устройства\nПодключите его к той же Wi‑Fi-сети или к точке доступа телефона. Сохраните настройки и запустите ПРОКСИ. На другом устройстве укажите показанный адрес телефона, порт, логин и пароль. Адрес 127.0.0.1 там использовать нельзя.",
                "Что приложение делает автоматически\nTARVIS определяет безопасный локальный адрес, создаёт пароль и позволяет скопировать весь набор настроек. Вставить их в произвольное стороннее приложение автоматически Android не позволяет.",
                "Быстрый импорт\nПосле запуска ПРОКСИ нажмите значок копирования в карточке режима работы. Затем выберите во внешнем приложении импорт подключения из буфера обмена. Ссылка содержит адрес, порт и, если включены, логин с паролем.",
                "Если на этом телефоне используется другой VPN\nВ его настройках приложений исключите TARVIS (com.wdtt.plus) из VPN-маршрутизации. Без исключения получается цикл: внешний VPN возвращает транспорт TARVIS в тот же прокси. TARVIS распознаёт это состояние и останавливает прокси, чтобы не расходовать гигабайты трафика.",
                "Безопасность\nДля локального доступа логин и пароль обязательны. Сам прокси не шифрует участок между другим устройством и телефоном — используйте только доверенную сеть и не передавайте пароль посторонним.",
                "Проверка сети\nЕсли частная сеть не найдена, включите Wi‑Fi или точку доступа и нажмите маленький значок обновления рядом со статусом. Во время работы ПРОКСИ новый сетевой адрес применяется автоматически.",
            ),
            highlightedParagraphIndices = setOf(3),
            onDismiss = { showAccessHelp = false },
        )
        return
    }
    if (showProtocolHelp) {
        SettingsHelpDialog(
            title = "Протокол прокси",
            paragraphs = listOf(
                "Авто — рекомендуемый вариант\nSOCKS5 и HTTP CONNECT принимаются на одном адресе и порту. Протокол выбирает клиент в своих настройках, а TARVIS надёжно распознаёт его рукопожатие. SOCKS5 получает TCP и UDP, HTTP — TCP.",
                "SOCKS5\nУниверсальный и рекомендуемый вариант для внешних VPN-клиентов и программ, создающих прокси-цепочки. Например: v2rayNG, NekoBox и Exclave. Передаёт TCP, а при включённом UDP ASSOCIATE — и обычный UDP-трафик.",
                "HTTP\nНа кнопке используется короткое название, полный режим — HTTP CONNECT. Он передаёт только TCP. Настройка удалённого DoH или DoT во внешнем VPN-клиенте сама по себе не гарантирует, что системный DNS пойдёт через этот прокси.",
                "Что выбрать\nАвто подходит для совместного использования разными клиентами. Для строгой конфигурации выберите отдельный SOCKS5 или HTTP. В отдельном SOCKS5 можно отключить UDP ASSOCIATE.",
                "После изменения\nОба протокола работают через TARVIS без занятия системного VPN-слота Android. После смены протокола переподключите соединение.",
            ),
            onDismiss = { showProtocolHelp = false },
        )
        return
    }

    BoundedAlertDialog(
        scrollableText = false,
        onDismissRequest = onDismiss,
        title = {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    "Настройки прокси",
                    modifier = Modifier.weight(1f),
                )
                IconButton(
                    onClick = onDismiss,
                    modifier = Modifier.remoteIconButtonFocus(),
                ) {
                    Icon(Icons.Default.Close, contentDescription = "Закрыть настройки прокси")
                }
            }
        },
        text = {
            Column(
                modifier = Modifier.fillMaxWidth().verticalScroll(scrollState),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        "Протокол",
                        style = MaterialTheme.typography.titleSmall,
                    )
                    Spacer(Modifier.width(3.dp))
                    HintIconButton(hint = "Инструкция по протоколам прокси",
                        onClick = { showProtocolHelp = true },
                        modifier = Modifier.size(32.dp).remoteHelpFocus(),
                    ) {
                        Icon(
                            Icons.AutoMirrored.Filled.HelpOutline,
                            contentDescription = "Инструкция по протоколам прокси",
                            modifier = Modifier.size(19.dp),
                        )
                    }
                    Spacer(Modifier.weight(1f))
                }
                SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                    listOf(
                        TUNNEL_MODE_AUTO to "Авто",
                        TUNNEL_MODE_SOCKS5 to "SOCKS5",
                        TUNNEL_MODE_HTTP to "HTTP",
                    )
                        .forEachIndexed { index, (value, label) ->
                            SegmentedButton(
                                selected = selectedMode == value,
                                onClick = {
                                    val previousMode = selectedMode
                                    val previousPort = port.toIntOrNull()
                                    selectedMode = value
                                    if (
                                        value == TUNNEL_MODE_HTTP &&
                                        previousMode != TUNNEL_MODE_HTTP &&
                                        previousPort == DEFAULT_SOCKS5_PORT
                                    ) {
                                        port = DEFAULT_HTTP_CONNECT_PORT.toString()
                                    } else if (
                                        value != TUNNEL_MODE_HTTP &&
                                        previousMode == TUNNEL_MODE_HTTP &&
                                        previousPort == DEFAULT_HTTP_CONNECT_PORT
                                    ) {
                                        port = DEFAULT_SOCKS5_PORT.toString()
                                    }
                                },
                                shape = SegmentedButtonDefaults.itemShape(index, 3),
                                icon = { StableSegmentedButtonIcon(selected = selectedMode == value) },
                            ) {
                                Text(
                                    label,
                                    textAlign = TextAlign.Center,
                                    maxLines = 1,
                                    fontSize = 12.sp,
                                )
                            }
                        }
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        "Доступ",
                        style = MaterialTheme.typography.titleSmall,
                    )
                    Spacer(Modifier.width(3.dp))
                    HintIconButton(hint = "Инструкция по доступу к прокси",
                        onClick = { showAccessHelp = true },
                        modifier = Modifier.size(32.dp).remoteHelpFocus(),
                    ) {
                        Icon(
                            Icons.AutoMirrored.Filled.HelpOutline,
                            contentDescription = "Инструкция по доступу к прокси",
                            modifier = Modifier.size(19.dp),
                        )
                    }
                    Spacer(Modifier.weight(1f))
                }
                SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                    listOf(
                        PROXY_ACCESS_BOTH to "Оба",
                        PROXY_ACCESS_DEVICE to "Устройство",
                        PROXY_ACCESS_LAN to "Сеть",
                    )
                        .forEachIndexed { index, (value, label) ->
                            SegmentedButton(
                                selected = selectedAccess == value,
                                onClick = {
                                    selectedAccess = value
                                    if (proxyAccessIncludesLan(value)) {
                                        lanBinding = findProxyLanBinding()
                                        authEnabled = true
                                        if (username.isBlank()) username = AppBranding.DEFAULT_PROXY_USERNAME
                                        if (password.isBlank()) password = generateProxyPassword()
                                    }
                                },
                                shape = SegmentedButtonDefaults.itemShape(index, 3),
                                // Заливка уже однозначно показывает выбранный
                                // доступ. Без галочки длинное «Устройство» не
                                // сталкивается с краями на узких экранах.
                                icon = {},
                            ) {
                                Text(
                                    label,
                                    textAlign = TextAlign.Center,
                                    maxLines = 1,
                                    fontSize = 11.sp,
                                    letterSpacing = (-0.1).sp,
                                )
                            }
                        }
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        when (selectedAccess) {
                            PROXY_ACCESS_BOTH -> lanBinding?.let {
                                "Два адреса: $SOCKS5_LOOPBACK_HOST:${parsedPort ?: port} и ${it.host}:${parsedPort ?: port} из ${it.allowedCidr}."
                            } ?: "Сейчас доступен $SOCKS5_LOOPBACK_HOST:${parsedPort ?: port}; сетевой адрес добавится автоматически."
                            PROXY_ACCESS_LAN -> lanBinding?.let {
                                "Будет доступен на ${it.host}:${parsedPort ?: port} только из ${it.allowedCidr}."
                            } ?: "Частная сеть Wi-Fi или точка доступа не найдена."
                            else -> "Доступен только приложениям этого устройства на $SOCKS5_LOOPBACK_HOST:${parsedPort ?: port}."
                        },
                        modifier = Modifier.weight(1f),
                        style = MaterialTheme.typography.bodySmall,
                        color = if (selectedAccess == PROXY_ACCESS_LAN && lanBinding == null) {
                            MaterialTheme.colorScheme.error
                        } else {
                            MaterialTheme.colorScheme.onSurfaceVariant
                        },
                    )
                    if (includesLan) {
                        HintIconButton(hint = "Проверить локальную сеть снова",
                            onClick = {
                                if (!lanCheckInProgress) {
                                    lanCheckInProgress = true
                                    dialogScope.launch {
                                        try {
                                            lanCheckRotation.snapTo(0f)
                                            val rotationJob = launch {
                                                lanCheckRotation.animateTo(
                                                    targetValue = 360f,
                                                    animationSpec = tween(
                                                        durationMillis = 650,
                                                        easing = LinearEasing,
                                                    ),
                                                )
                                            }
                                            val checkedBinding = withContext(Dispatchers.IO) {
                                                findProxyLanBinding()
                                            }
                                            rotationJob.join()
                                            lanBinding = checkedBinding
                                        } finally {
                                            lanCheckInProgress = false
                                        }
                                    }
                                }
                            },
                            enabled = !lanCheckInProgress,
                            modifier = Modifier.size(34.dp).remoteIconButtonFocus(),
                        ) {
                            Icon(
                                Icons.Default.Refresh,
                                contentDescription = "Проверить локальную сеть снова",
                                modifier = Modifier.size(18.dp).rotate(lanCheckRotation.value),
                            )
                        }
                    }
                }
                if (includesDevice) {
                    Text(
                        "С другим VPN обязательно исключите TARVIS из его маршрутизации.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.tertiary,
                    )
                }
                if (includesLan) {
                    Text(
                        "Локальный участок до телефона не шифруется прокси. Используйте только доверенную сеть.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.tertiary,
                    )
                }
                OutlinedTextField(
                    value = port,
                    onValueChange = { value -> port = value.filter(Char::isDigit).take(5) },
                    label = { Text("Порт") },
                    placeholder = {
                        Text(
                            if (httpMode) DEFAULT_HTTP_CONNECT_PORT.toString()
                            else DEFAULT_SOCKS5_PORT.toString(),
                        )
                    },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    singleLine = true,
                    isError = port.isNotEmpty() && !portValid,
                    supportingText = if (!portValid) {
                        { Text("Введите порт от 1 до 65535") }
                    } else null,
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(16.dp),
                )
                Surface(
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(16.dp),
                    color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.35f),
                    border = BorderStroke(
                        1.dp,
                        MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.55f),
                    ),
                ) {
                    Column(
                        modifier = Modifier.padding(start = 12.dp, end = 4.dp, top = 5.dp, bottom = 5.dp),
                    ) {
                        Text(
                            "Адрес прокси",
                            style = MaterialTheme.typography.labelSmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        if (settingsProxyAddresses.isEmpty()) {
                            Text(
                                "Сначала выберите доступную локальную сеть",
                                style = MaterialTheme.typography.bodyMedium,
                            )
                        } else {
                            settingsProxyAddresses.forEach { address ->
                                val accessLabel = if (address.startsWith("$SOCKS5_LOOPBACK_HOST:")) {
                                    "Устройство"
                                } else {
                                    "Сеть"
                                }
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    verticalAlignment = Alignment.CenterVertically,
                                ) {
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text(
                                            accessLabel,
                                            style = MaterialTheme.typography.labelSmall,
                                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                                        )
                                        Text(
                                            address,
                                            style = MaterialTheme.typography.bodyMedium,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                    }
                                    Surface(
                                        modifier = Modifier
                                            .size(36.dp)
                                            .clip(CircleShape)
                                            .remoteIconButtonFocus()
                                            .combinedClickable(
                                                role = Role.Button,
                                                onClick = {
                                                    clipboardManager.setText(
                                                        androidx.compose.ui.text.AnnotatedString(address),
                                                    )
                                                    Toast.makeText(
                                                        context,
                                                        "Скопировано: адрес · $accessLabel",
                                                        Toast.LENGTH_SHORT,
                                                    ).show()
                                                },
                                                onLongClick = {
                                                    Toast.makeText(
                                                        context,
                                                        "Копирует адрес: $accessLabel",
                                                        Toast.LENGTH_SHORT,
                                                    ).show()
                                                },
                                            ),
                                        shape = CircleShape,
                                        color = Color.Transparent,
                                    ) {
                                        Box(contentAlignment = Alignment.Center) {
                                            Icon(
                                                Icons.Default.ContentCopy,
                                                contentDescription = "Скопировать адрес: $accessLabel",
                                                modifier = Modifier.size(18.dp),
                                            )
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                if (!autoMode && settingsProxyAddresses.size == 1) OutlinedButton(
                    enabled = settingsProxyAddress != null && (!authEnabled || authValid),
                    onClick = {
                        clipboardManager.setText(
                            androidx.compose.ui.text.AnnotatedString(
                                proxySettingsClipboardText(
                                    httpMode = httpMode,
                                    address = settingsProxyAddress?.substringBeforeLast(':'),
                                    port = displayedPort,
                                    authEnabled = authEnabled,
                                    username = username.trim(),
                                    password = password,
                                ),
                            ),
                        )
                        Toast.makeText(context, "Настройки прокси скопированы", Toast.LENGTH_SHORT).show()
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(14.dp),
                ) {
                    Icon(Icons.Default.ContentCopy, contentDescription = null, modifier = Modifier.size(17.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("Скопировать все настройки")
                }
                if (selectedMode == TUNNEL_MODE_SOCKS5) {
                    SettingsSwitchRow(
                        title = if (udpEnabled) "TCP и UDP" else "Только TCP",
                        subtitle = if (udpEnabled) {
                            "UDP ASSOCIATE включён; TCP продолжает работать"
                        } else {
                            "UDP ASSOCIATE выключен; включите для UDP-приложений"
                        },
                        checked = udpEnabled,
                        onCheckedChange = { udpEnabled = it },
                    )
                } else if (autoMode) {
                    Text(
                        "SOCKS5: TCP и UDP · HTTP: TCP.\nВ режиме «Авто» UDP ASSOCIATE включён всегда.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.primary,
                    )
                } else {
                    Text(
                        "Только TCP. В VPN-клиентах системный DNS и UDP могут не работать; для полноценного подключения выберите SOCKS5 с UDP.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.tertiary,
                    )
                }
                SettingsSwitchRow(
                    title = "Логин и пароль",
                    subtitle = if (includesLan) {
                        "Обязательны для локальной сети; пароль хранится защищённо"
                    } else {
                        "Необязательны на устройстве; пароль хранится защищённо"
                    },
                    checked = authEnabled,
                    enabled = !includesLan,
                    onCheckedChange = { authEnabled = it },
                )
                if (authEnabled) {
                    OutlinedTextField(
                        value = username,
                        onValueChange = { username = it.filterNot(Char::isWhitespace).take(64) },
                        label = { Text("Логин") },
                        singleLine = true,
                        isError = !isValidSocks5Credential(username),
                        trailingIcon = {
                            HintIconButton(hint = "Скопировать логин",
                                enabled = username.isNotBlank(),
                                onClick = {
                                    clipboardManager.setText(
                                        androidx.compose.ui.text.AnnotatedString(username),
                                    )
                                    Toast.makeText(context, "Логин скопирован", Toast.LENGTH_SHORT).show()
                                },
                            ) {
                                Icon(Icons.Default.ContentCopy, contentDescription = "Скопировать логин")
                            }
                        },
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp),
                    )
                    OutlinedTextField(
                        value = password,
                        onValueChange = { password = it.take(255) },
                        label = { Text("Пароль") },
                        singleLine = true,
                        isError = !isValidSocks5Credential(password),
                        visualTransformation = if (passwordFocused) {
                            VisualTransformation.None
                        } else {
                            PasswordVisualTransformation()
                        },
                        trailingIcon = {
                            Row {
                                HintIconButton(hint = "Создать новый пароль",
                                    onClick = {
                                        password = generateProxyPassword()
                                        passwordFocusRequester.requestFocus()
                                        Toast.makeText(
                                            context,
                                            "Новый пароль создан",
                                            Toast.LENGTH_SHORT,
                                        ).show()
                                    },
                                ) {
                                    Icon(
                                        Icons.Default.Refresh,
                                        contentDescription = "Создать новый пароль",
                                    )
                                }
                                HintIconButton(hint = "Скопировать пароль",
                                    enabled = password.isNotBlank(),
                                    onClick = {
                                        clipboardManager.setText(
                                            androidx.compose.ui.text.AnnotatedString(password),
                                        )
                                        Toast.makeText(context, "Пароль скопирован", Toast.LENGTH_SHORT).show()
                                    },
                                ) {
                                    Icon(Icons.Default.ContentCopy, contentDescription = "Скопировать пароль")
                                }
                            }
                        },
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(min = 56.dp)
                            .focusRequester(passwordFocusRequester)
                            .onFocusChanged { passwordFocused = it.isFocused },
                        shape = RoundedCornerShape(16.dp),
                    )
                }
            }
        },
        confirmButton = {
            TextButton(
                enabled = portValid && authValid && lanValid,
                onClick = {
                    onSave(
                        ProxySettingsDraft(
                            mode = selectedMode,
                            port = checkNotNull(parsedPort),
                            udpEnabled = udpEnabled,
                            access = selectedAccess,
                            authEnabled = authEnabled,
                            username = username.trim(),
                            password = password,
                        ),
                    )
                },
            ) { Text("Сохранить") }
        },
    )
}

@Composable
private fun ProxyCopyDialog(
    profileName: String,
    mode: String,
    access: String,
    port: Int,
    readyAddresses: List<String>,
    lanBinding: com.wdtt.plus.ProxyListenBinding?,
    authEnabled: Boolean,
    username: String,
    password: String,
    onDismiss: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val options = remember(mode, readyAddresses, authEnabled, username, password, profileName) {
        proxyCopyOptions(mode, readyAddresses, authEnabled, username, password, profileName)
    }
    var qrDialogState by remember { mutableStateOf<Pair<ProxyCopyOption, Bitmap>?>(null) }
    var qrInProgress by remember { mutableStateOf<String?>(null) }
    BoundedAlertDialog(
        scrollableText = false,
        onDismissRequest = onDismiss,
        title = {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("Подключение к прокси")
                    Text(
                        "Скопируйте ссылку или покажите QR-код",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
                IconButton(onClick = onDismiss, modifier = Modifier.remoteIconButtonFocus()) {
                    Icon(Icons.Default.Close, contentDescription = "Закрыть выбор прокси")
                }
            }
        },
        text = {
            Column(
                modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                options.forEach { option ->
                    Surface(
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp),
                        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f),
                        border = BorderStroke(
                            1.dp,
                            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.65f),
                        ),
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    "${option.protocolLabel} · ${option.accessLabel}",
                                    fontWeight = FontWeight.SemiBold,
                                )
                                Text(
                                    option.address,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                            HintIconButton(hint = "Показать QR-код: ${option.protocolLabel}, ${option.accessLabel}",
                                enabled = qrInProgress == null,
                                onClick = {
                                    qrInProgress = option.uri
                                    scope.launch {
                                        try {
                                            val bitmap = withContext(Dispatchers.Default) {
                                                TransferFiles.createQrBitmap(context, option.uri)
                                            }
                                            qrDialogState = option to bitmap
                                        } catch (cancelled: CancellationException) {
                                            throw cancelled
                                        } catch (_: Exception) {
                                            Toast.makeText(
                                                context,
                                                "Не удалось создать QR-код",
                                                Toast.LENGTH_SHORT,
                                            ).show()
                                        } finally {
                                            qrInProgress = null
                                        }
                                    }
                                },
                                modifier = Modifier
                                    .size(40.dp)
                                    .remoteIconButtonFocus(),
                            ) {
                                if (qrInProgress == option.uri) {
                                    CircularProgressIndicator(
                                        modifier = Modifier.size(19.dp),
                                        strokeWidth = 2.dp,
                                    )
                                } else {
                                    Icon(
                                        Icons.Default.QrCode2,
                                        contentDescription = "Показать QR-код: ${option.protocolLabel}, ${option.accessLabel}",
                                        tint = MaterialTheme.colorScheme.primary,
                                    )
                                }
                            }
                            HintIconButton(hint = "Скопировать ${option.protocolLabel}, ${option.accessLabel}",
                                onClick = {
                                    copySensitiveProxyLink(
                                        context = context,
                                        label = "TARVIS ${option.protocolLabel} · ${option.accessLabel}",
                                        value = option.uri,
                                    )
                                    Toast.makeText(
                                        context,
                                        "Скопировано: ${option.protocolLabel} · ${option.accessLabel}",
                                        Toast.LENGTH_SHORT,
                                    ).show()
                                },
                                modifier = Modifier
                                    .size(40.dp)
                                    .remoteIconButtonFocus(),
                            ) {
                                Icon(
                                    Icons.Default.ContentCopy,
                                    contentDescription = "Скопировать ${option.protocolLabel}, ${option.accessLabel}",
                                    tint = MaterialTheme.colorScheme.primary,
                                )
                            }
                        }
                    }
                }
                if (options.isEmpty()) {
                    Text(
                        "Прокси ещё не сообщил готовый адрес.",
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
                if (normalizeProxyAccess(access) == PROXY_ACCESS_BOTH &&
                    options.none { it.accessLabel == "Сеть" }
                ) {
                    Text(
                        "Локальная сеть сейчас недоступна. После подключения Wi-Fi или включения точки доступа TARVIS автоматически добавит сетевой адрес; 127.0.0.1 продолжает работать.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.tertiary,
                    )
                } else if (proxyAccessIncludesLan(access) && lanBinding != null) {
                    Text(
                        "Доступ из сети ограничен ${lanBinding.allowedCidr}. Порт: $port.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        },
        confirmButton = {},
    )
    qrDialogState?.let { (option, bitmap) ->
        ProxyQrDialog(
            option = option,
            bitmap = bitmap,
            containsCredentials = authEnabled,
            onDismiss = { qrDialogState = null },
        )
    }
}

@Composable
private fun ProxyQrDialog(
    option: ProxyCopyOption,
    bitmap: Bitmap,
    containsCredentials: Boolean,
    onDismiss: () -> Unit,
) {
    BoundedAlertDialog(
        onDismissRequest = onDismiss,
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            "${option.protocolLabel} · ${option.accessLabel}",
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold,
                        )
                        Text(
                            option.address,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    IconButton(
                        onClick = onDismiss,
                        modifier = Modifier
                            .size(40.dp)
                            .remoteIconButtonFocus(),
                    ) {
                        Icon(Icons.Default.Close, contentDescription = "Закрыть QR-код")
                    }
                }
                Image(
                    bitmap = bitmap.asImageBitmap(),
                    contentDescription = "QR-код ${option.protocolLabel}, ${option.accessLabel}",
                    modifier = Modifier
                        .fillMaxWidth()
                        .aspectRatio(1f),
                )
                Text(
                    if (containsCredentials) {
                        "QR содержит логин и пароль прокси. Показывайте его только доверенному устройству."
                    } else {
                        "QR содержит ссылку подключения к прокси. Показывайте его только доверенному устройству."
                    },
                    style = MaterialTheme.typography.bodySmall,
                    color = if (containsCredentials) {
                        MaterialTheme.colorScheme.error
                    } else {
                        MaterialTheme.colorScheme.onSurfaceVariant
                    },
                )
            }
        },
        confirmButton = {},
    )
}

@Composable
private fun SettingsSwitchRow(
    title: String,
    subtitle: String,
    checked: Boolean,
    enabled: Boolean = true,
    onCheckedChange: (Boolean) -> Unit,
) {
    Row(
        modifier = Modifier.fillMaxWidth().alpha(if (enabled) 1f else 0.62f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.SemiBold)
            Text(
                subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        Switch(
            checked = checked,
            enabled = enabled,
            onCheckedChange = onCheckedChange,
        )
    }
}

@Composable
private fun TunnelRemoteActionSection(
    settingsStore: SettingsStore,
    activeProfile: Int,
    interfaceRole: String,
    hasConnectionSource: Boolean,
    dismissed: Boolean,
    onOpenProjectSupport: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val lifecycleOwner = LocalLifecycleOwner.current
    val fetchAllowed =
        usesCompactTunnelInterface(interfaceRole) ||
            interfaceRole == "admin" ||
            BuildConfig.REMOTE_ACTION_PREVIEW
    var actionCatalog by remember { mutableStateOf(RemoteActionCatalogGateway.cached()) }
    var actionResolved by remember {
        mutableStateOf(RemoteActionCatalogGateway.hasFreshCache())
    }
    var dismissCountdown by remember(activeProfile) { mutableIntStateOf(0) }

    LaunchedEffect(fetchAllowed, lifecycleOwner) {
        if (!fetchAllowed) {
            actionCatalog = com.wdtt.plus.RemoteActionCatalog.Empty
            actionResolved = true
            return@LaunchedEffect
        }
        if (RemoteActionCatalogGateway.hasFreshCache()) {
            actionCatalog = RemoteActionCatalogGateway.cached()
            actionResolved = true
        } else {
            actionResolved = false
        }
        lifecycleOwner.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (isActive) {
                actionCatalog = RemoteActionCatalogGateway.fetch(force = true)
                actionResolved = true
                delay(REMOTE_ACTION_REFRESH_MS)
            }
        }
    }
    LaunchedEffect(activeProfile, dismissCountdown > 0) {
        if (dismissCountdown <= 0) return@LaunchedEffect
        while (dismissCountdown > 0) {
            delay(1_000)
            dismissCountdown--
        }
    }

    val action = actionCatalog.at("tunnel")
    if (!shouldShowTunnelRemoteActionCard(
            interfaceRole = interfaceRole,
            preview = BuildConfig.REMOTE_ACTION_PREVIEW,
            hasConnectionSource = hasConnectionSource,
            dismissed = dismissed,
            dismissCountdown = dismissCountdown,
            actionResolved = actionResolved,
            actionAvailable = action != null,
        )
    ) {
        return
    }
    if (dismissCountdown > 0) {
        DismissedNoticeCard(
            title = "Предложение скрыто",
            message = "Ссылку всегда можно найти в «Инфо» → «Поддержать проект».",
            countdown = dismissCountdown,
            onProjectSupportClick = onOpenProjectSupport,
        )
    } else if (action != null) {
        RemoteActionCard(
            action = action,
            onLinkClick = onOpenProjectSupport,
            onClick = {
                scope.launch {
                    val opened = RemoteUiActionLauncher.open(context, action)
                    if (!opened) {
                        Toast.makeText(
                            context,
                            "Не удалось открыть страницу. Проверьте браузер.",
                            Toast.LENGTH_LONG,
                        ).show()
                    }
                }
            },
            onDismiss = {
                dismissCountdown = 5
                scope.launch {
                    settingsStore.saveRemoteCardDismissed(activeProfile, true)
                }
            },
        )
    }
    Spacer(Modifier.height(12.dp))
}

@Composable
private fun ManagedAccessLifecycleSection(
    settingsStore: SettingsStore,
    activeProfile: Int,
    routeUpdateAvailable: Boolean,
    onRouteUpdate: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val activeAccessSnapshot by
        settingsStore.activeTunnelAccessUiSnapshot.collectAsStateWithLifecycle()
    val lifecycle = activeAccessSnapshot
        ?.takeIf { it.profileIndex == activeProfile }
        ?.lifecycle
        ?: AccessLifecycleUiState.Unmanaged
    val dismissedSignature = activeAccessSnapshot
        ?.takeIf { it.profileIndex == activeProfile }
        ?.dismissedSignature
        .orEmpty()
    val refreshingProfiles by
        AccessLifecycleCoordinator.refreshingProfiles.collectAsStateWithLifecycle()
    val refreshing = activeProfile in refreshingProfiles
    var actionBusy by remember(activeProfile) { mutableStateOf(false) }
    var manualRefreshBusy by remember(activeProfile) { mutableStateOf(false) }
    var dismissCountdown by remember(activeProfile) { mutableIntStateOf(0) }

    LaunchedEffect(activeProfile, lifecycle.managed) {
        if (lifecycle.managed) {
            AccessLifecycleCoordinator.refreshProfile(context, activeProfile, force = false)
        } else {
            TunnelManager.clearConnectionIssue(ConnectionIssueKind.ACCESS)
        }
    }
    LaunchedEffect(activeProfile, dismissCountdown > 0) {
        if (dismissCountdown <= 0) return@LaunchedEffect
        while (dismissCountdown > 0) {
            delay(1_000)
            dismissCountdown--
        }
    }

    if (!lifecycle.managed) return
    val canDismiss = accessLifecycleCanDismiss(lifecycle)
    val signature = accessLifecycleDismissalSignature(lifecycle)
    val dismissed = canDismiss && signature.isNotBlank() && signature == dismissedSignature
    val keepVisibleForRouteUpdate = routeUpdateAvailable && lifecycle.dismissible != true
    val cardDismissed =
        dismissed && dismissCountdown <= 0 && !keepVisibleForRouteUpdate
    if (cardDismissed) return

    if (dismissCountdown > 0 && !keepVisibleForRouteUpdate) {
        DismissedNoticeCard(
            title = "Карточка скрыта",
            message = lifecycle.dismissedMessage.ifBlank {
                "Актуальная информация и доступные действия остаются у поставщика профиля."
            },
            countdown = dismissCountdown,
        )
    } else {
        AccessLifecycleCard(
            lifecycle = lifecycle,
            refreshing = refreshing || manualRefreshBusy,
            actionBusy = actionBusy,
            onRouteUpdate = if (routeUpdateAvailable) onRouteUpdate else null,
            onDismiss = if (canDismiss) {
                {
                    dismissCountdown = 5
                    scope.launch {
                        settingsStore.saveAccessLifecycleDismissedSignature(
                            activeProfile,
                            signature,
                        )
                    }
                }
            } else {
                null
            },
            onRefresh = {
                if (manualRefreshBusy) return@AccessLifecycleCard
                manualRefreshBusy = true
                scope.launch {
                    val startedAt = System.currentTimeMillis()
                    try {
                        when (
                            val result = AccessLifecycleCoordinator.refreshProfile(
                                context,
                                activeProfile,
                                force = true,
                            )
                        ) {
                            is AccessLifecycleRefreshResult.Success -> Toast.makeText(
                                context,
                                "Данные обновлены",
                                Toast.LENGTH_SHORT,
                            ).show()
                            is AccessLifecycleRefreshResult.Cached -> Toast.makeText(
                                context,
                                "Данные уже актуальны",
                                Toast.LENGTH_SHORT,
                            ).show()
                            is AccessLifecycleRefreshResult.Throttled -> Toast.makeText(
                                context,
                                "Проверено недавно. Повторите через несколько секунд",
                                Toast.LENGTH_SHORT,
                            ).show()
                            is AccessLifecycleRefreshResult.Failed -> Toast.makeText(
                                context,
                                result.message,
                                Toast.LENGTH_LONG,
                            ).show()
                            AccessLifecycleRefreshResult.Unmanaged -> Toast.makeText(
                                context,
                                "Проверка недоступна",
                                Toast.LENGTH_SHORT,
                            ).show()
                        }
                    } finally {
                        val visibleFor = System.currentTimeMillis() - startedAt
                        if (visibleFor < 450) delay(450 - visibleFor)
                        manualRefreshBusy = false
                    }
                }
            },
            onAction = {
                if (actionBusy) return@AccessLifecycleCard
                actionBusy = true
                scope.launch {
                    runCatching {
                        AccessLifecycleCoordinator.beginAction(context, activeProfile)
                    }.onSuccess { target ->
                        runCatching {
                            launchRemoteTarget(context, target)
                        }.onFailure { error ->
                            if (error is CancellationException) throw error
                            Toast.makeText(
                                context,
                                error.message ?: "Не удалось открыть страницу.",
                                Toast.LENGTH_LONG,
                            ).show()
                        }
                    }.onFailure { error ->
                        if (error is CancellationException) throw error
                        TunnelManager.noteAccessLifecycleEvent(
                            key = "action_unavailable_$activeProfile",
                            message = error.message ?: "Действие сейчас недоступно",
                            warning = true,
                        )
                        Toast.makeText(
                            context,
                            error.message ?: "Действие сейчас недоступно.",
                            Toast.LENGTH_LONG,
                        ).show()
                    }
                    actionBusy = false
                }
            },
        )
    }
    Spacer(Modifier.height(12.dp))
}

@Composable
private fun AccessLifecycleCard(
    lifecycle: AccessLifecycleUiState,
    refreshing: Boolean,
    actionBusy: Boolean,
    onRouteUpdate: (() -> Unit)?,
    onDismiss: (() -> Unit)?,
    onRefresh: () -> Unit,
    onAction: () -> Unit,
) {
    val severity = lifecycle.severity
    val accent = when {
        severity == AccessLifecycleSeverity.ERROR -> MaterialTheme.colorScheme.error
        severity == AccessLifecycleSeverity.WARNING -> MaterialTheme.colorScheme.tertiary
        else -> MaterialTheme.colorScheme.primary
    }
    val container = when {
        severity == AccessLifecycleSeverity.ERROR ->
            MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.68f)
        severity == AccessLifecycleSeverity.WARNING ->
            MaterialTheme.colorScheme.tertiaryContainer.copy(alpha = 0.62f)
        else -> MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.52f)
    }
    val icon = when {
        lifecycle.checkedAtMillis <= 0 -> Icons.Default.Schedule
        !lifecycle.allowConnect -> Icons.Default.Lock
        severity == AccessLifecycleSeverity.WARNING ||
            severity == AccessLifecycleSeverity.ERROR -> Icons.Default.WarningAmber
        else -> Icons.Default.CheckCircle
    }
    val title = lifecycle.title.ifBlank {
        if (lifecycle.checkedAtMillis <= 0) {
            "Проверяем профиль"
        } else {
            lifecycle.fallbackTitle()
        }
    }

    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(20.dp),
        color = container,
        border = BorderStroke(1.dp, accent.copy(alpha = 0.36f)),
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Icon(
                    imageVector = icon,
                    contentDescription = null,
                    tint = accent,
                    modifier = Modifier.size(23.dp),
                )
                Text(
                    text = title,
                    style = MaterialTheme.typography.titleMedium,
                    fontWeight = FontWeight.Bold,
                    color = MaterialTheme.colorScheme.onSurface,
                    modifier = Modifier.weight(1f),
                )
                if (onRouteUpdate != null) {
                    HintIconButton(hint = "Обновить маршрут",
                        onClick = onRouteUpdate,
                        enabled = !actionBusy,
                        modifier = Modifier.size(36.dp),
                    ) {
                        Icon(
                            Icons.Default.WarningAmber,
                            contentDescription = "Обновить маршрут",
                            tint = accent,
                            modifier = Modifier.size(20.dp),
                        )
                    }
                }
                HintIconButton(hint = "Проверить профиль",
                    onClick = onRefresh,
                    enabled = !refreshing && !actionBusy,
                    modifier = Modifier.size(36.dp),
                ) {
                    if (refreshing) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(19.dp),
                            strokeWidth = 2.dp,
                            color = accent,
                        )
                    } else {
                        Icon(
                            Icons.Default.Refresh,
                            contentDescription = "Проверить профиль",
                            tint = accent,
                            modifier = Modifier.size(20.dp),
                        )
                    }
                }
                if (onDismiss != null) {
                    CardDismissButton(
                        contentDescription = "Скрыть напоминание",
                        onClick = onDismiss,
                    )
                }
            }
            if (lifecycle.message.isNotBlank()) {
                Text(
                    text = lifecycle.message,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            if (lifecycle.actionMessage.isNotBlank() && !lifecycle.actionAvailable) {
                Text(
                    text = lifecycle.actionMessage,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            if (lifecycle.detailValue.isNotBlank() || lifecycle.actionAvailable) {
                val actionLabel = lifecycle.actionLabel.ifBlank { "Продолжить" }
                val textMeasurer = rememberTextMeasurer()
                val density = LocalDensity.current
                val detailLabelWidth = with(density) {
                    textMeasurer.measure(
                        text = lifecycle.detailLabel,
                        style = MaterialTheme.typography.bodySmall,
                        maxLines = 1,
                        softWrap = false,
                    ).size.width.toDp()
                }
                val detailValueWidth = with(density) {
                    textMeasurer.measure(
                        text = lifecycle.detailValue,
                        style = MaterialTheme.typography.bodyMedium.copy(
                            fontWeight = FontWeight.SemiBold,
                        ),
                        maxLines = 1,
                        softWrap = false,
                    ).size.width.toDp()
                }
                val actionLabelWidth = with(density) {
                    textMeasurer.measure(
                        text = actionLabel,
                        style = MaterialTheme.typography.labelLarge.copy(
                            fontWeight = FontWeight.SemiBold,
                        ),
                        maxLines = 1,
                        softWrap = false,
                    ).size.width.toDp()
                }

                BoxWithConstraints(modifier = Modifier.fillMaxWidth()) {
                    val hasDetail = lifecycle.detailValue.isNotBlank()
                    val hasAction = lifecycle.actionAvailable
                    val detailPreferredWidth = maxOf(
                        120.dp,
                        detailLabelWidth,
                        detailValueWidth,
                    )
                    val actionPreferredWidth = maxOf(
                        132.dp,
                        actionLabelWidth + 46.dp,
                    )
                    val stackContent = hasAction && (
                        !hasDetail ||
                            detailPreferredWidth + 12.dp + actionPreferredWidth > maxWidth
                        )

                    if (stackContent) {
                        Column(
                            modifier = Modifier.fillMaxWidth(),
                            verticalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            if (hasDetail) {
                                AccessLifecycleDetail(
                                    lifecycle = lifecycle,
                                    accent = accent,
                                    modifier = Modifier.fillMaxWidth(),
                                )
                            }
                            AccessLifecycleActionButton(
                                lifecycle = lifecycle,
                                label = actionLabel,
                                refreshing = refreshing,
                                actionBusy = actionBusy,
                                onAction = onAction,
                                modifier = Modifier.fillMaxWidth(),
                            )
                        }
                    } else {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(12.dp),
                        ) {
                            if (hasDetail) {
                                AccessLifecycleDetail(
                                    lifecycle = lifecycle,
                                    accent = accent,
                                    modifier = Modifier.weight(1f),
                                )
                            }
                            if (hasAction) {
                                AccessLifecycleActionButton(
                                    lifecycle = lifecycle,
                                    label = actionLabel,
                                    refreshing = refreshing,
                                    actionBusy = actionBusy,
                                    onAction = onAction,
                                    modifier = Modifier.width(actionPreferredWidth),
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun AccessLifecycleDetail(
    lifecycle: AccessLifecycleUiState,
    accent: Color,
    modifier: Modifier = Modifier,
) {
    Column(
        modifier = modifier,
        verticalArrangement = Arrangement.spacedBy(2.dp),
    ) {
        if (lifecycle.detailLabel.isNotBlank()) {
            Text(
                text = lifecycle.detailLabel,
                style = MaterialTheme.typography.bodySmall,
                color = accent.copy(alpha = 0.78f),
            )
        }
        Text(
            text = lifecycle.detailValue,
            style = MaterialTheme.typography.bodyMedium,
            color = accent,
            fontWeight = FontWeight.SemiBold,
        )
    }
}

@Composable
private fun AccessLifecycleActionButton(
    lifecycle: AccessLifecycleUiState,
    label: String,
    refreshing: Boolean,
    actionBusy: Boolean,
    onAction: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Button(
        onClick = onAction,
        enabled = !refreshing && !actionBusy,
        modifier = modifier.heightIn(min = 46.dp),
        shape = RoundedCornerShape(14.dp),
        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 6.dp),
    ) {
        if (actionBusy) {
            CircularProgressIndicator(
                modifier = Modifier.size(17.dp),
                strokeWidth = 2.dp,
                color = MaterialTheme.colorScheme.onPrimary,
            )
        } else {
            Icon(
                imageVector = if (lifecycle.actionIcon == "update") {
                    Icons.Default.Update
                } else {
                    Icons.Default.Link
                },
                contentDescription = null,
                modifier = Modifier.size(17.dp),
            )
            Spacer(Modifier.width(5.dp))
            FlexibleButtonText(label)
        }
    }
}

private fun tunnelLaunchParametersSummary(
    workers: Int,
    tunnelMode: String,
    dnsSettings: VpnDnsSettingsSnapshot,
    vkCallsPreflight: Boolean,
    authorizedVkMode: Boolean?,
    teamsMode: Boolean,
    autoCaptchaEnabled: Boolean,
    rtNetwork: Boolean,
    rtMasque: Boolean,
): String {
    val rtText = when {
        rtNetwork && rtMasque -> "TCP/TLS + MASQUE"
        rtNetwork -> "TCP/TLS"
        rtMasque -> "UDP + MASQUE"
        else -> "UDP"
    }
    return buildList {
        add("$workers потоков")
        if (normalizeTunnelMode(tunnelMode) == TUNNEL_MODE_VPN) {
            add("DNS: ${dnsSettings.title}")
        }
        add(if (teamsMode) "ВК: без аккаунта" else when (authorizedVkMode) { true -> "ВК: аккаунт"; false -> "ВК: анонимно"; null -> "ВК: загрузка режима" })
        if (!teamsMode && authorizedVkMode == false) {
            add(if (vkCallsPreflight) "Быстрые звонки вкл" else "Быстрые звонки выкл")
            add(if (autoCaptchaEnabled) "Капча авто" else "Капча вручную")
        }
        add(rtText)
    }.joinToString(" · ")
}

@Composable
private fun TunnelLaunchParametersDialog(
    profileIndex: Int,
    settingsStore: SettingsStore,
    configuredHashes: List<String>,
    tunnelMode: String,
    vpnDnsSettings: VpnDnsSettingsSnapshot,
    onOpenDnsSettings: () -> Unit,
    currentWorkers: Float,
    dynamicMaxWorkers: Float,
    profileMaxWorkers: Int,
    tunnelRunning: Boolean,
    vkCallsPreflight: Boolean,
    authorizedVkMode: Boolean?,
    teamsMode: Boolean,
    onVkModeChanged: (Boolean) -> Unit,
    onVkHashesApplied: () -> Unit,
    autoCaptchaEnabled: Boolean,
    rtNetwork: Boolean,
    onWorkersChange: (Float) -> Unit,
    onWorkersChangeFinished: (Float) -> Unit,
    onPowerHelp: () -> Unit,
    onVkCallsHelp: () -> Unit,
    onVkCallsChange: (Boolean) -> Unit,
    onAutoCaptchaHelp: () -> Unit,
    onAutoCaptchaChange: (Boolean) -> Unit,
    onRtNetworkSettings: () -> Unit,
    onDismiss: () -> Unit,
) {
    val powerWarning = remember(profileIndex, authorizedVkMode) { VkAccountPowerWarning() }
    var showAccountPowerWarning by rememberSaveable(profileIndex) { mutableStateOf(false) }

    SettingsDialogLayout(
        title = "Параметры соединения",
        onDismiss = onDismiss,
        animateSize = true,
        alignment = Alignment.TopCenter,
    ) {
        Text(
            "Изменения сохраняются сразу и будут использованы при следующем подключении.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )

        if (normalizeTunnelMode(tunnelMode) == TUNNEL_MODE_VPN) {
            VpnDnsSettingsCard(
                settings = vpnDnsSettings,
                onClick = onOpenDnsSettings,
            )
        }

        VkAuthorizedSettings(settingsStore, profileIndex, tunnelRunning, configuredHashes, onVkModeChanged, onVkHashesApplied,
            initialTeamsMode = teamsMode, initialAccountMode = authorizedVkMode)

        ConnectionSettingsCard(
            mode = when {
                        rtNetwork -> "TCP/TLS"
                else -> "UDP"
            },
            onClick = onRtNetworkSettings,
        )

        AppSectionCard(
            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 14.dp),
            verticalArrangement = Arrangement.spacedBy(0.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Text(
                        "Мощность",
                        style = MaterialTheme.typography.titleMedium,
                        color = MaterialTheme.colorScheme.primary,
                        fontWeight = FontWeight.SemiBold,
                    )
                    HintIconButton(hint = "Что такое мощность",
                        onClick = onPowerHelp,
                        modifier = Modifier.size(28.dp).remoteHelpFocus(),
                    ) {
                        Icon(
                            Icons.AutoMirrored.Filled.HelpOutline,
                            contentDescription = "Что такое мощность",
                            tint = MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.size(18.dp),
                        )
                    }
                }
                Text(
                    text = "${currentWorkers.toInt()}",
                    style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.Bold),
                    color = MaterialTheme.colorScheme.primary,
                )
            }

            Spacer(Modifier.height(2.dp))

            val minWorkers = WORKERS_PER_GROUP.toFloat()
            val currentWorkersVal = roundToGroup(
                currentWorkers.coerceIn(minWorkers, dynamicMaxWorkers),
                dynamicMaxWorkers,
            )

            CompactSteppedSlider(
                value = currentWorkersVal,
                onValueChange = { selected ->
                    powerWarning.change(currentWorkersVal)
                    onWorkersChange(selected)
                },
                onValueChangeFinished = { selected ->
                    onWorkersChangeFinished(selected)
                    if (powerWarning.finish(selected) && authorizedVkMode == true) showAccountPowerWarning = true
                },
                valueRange = minWorkers..dynamicMaxWorkers,
                stepSize = WORKERS_PER_GROUP.toFloat(),
                enabled = !tunnelRunning && dynamicMaxWorkers > minWorkers,
                modifier = Modifier.fillMaxWidth(),
            )

            if (profileMaxWorkers >= WORKERS_PER_GROUP) {
                Text(
                    text = "Для этого профиля доступен выбор от ${WORKERS_PER_GROUP.toInt()} до $profileMaxWorkers потоков. Повысить значение выше нельзя.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                Spacer(Modifier.height(4.dp))
            }

            HorizontalDivider(
                modifier = Modifier.padding(vertical = 2.dp),
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f),
            )

            if (authorizedVkMode == false && !teamsMode) {
            LaunchParameterSwitchRow(
                title = "Быстрые ВК Звонки",
                checked = vkCallsPreflight,
                enabled = !tunnelRunning,
                onCheckedChange = onVkCallsChange,
                onHelp = onVkCallsHelp,
                helpDescription = "Как работают ВК Звонки",
            )

            HorizontalDivider(
                modifier = Modifier.padding(vertical = 2.dp),
                color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f),
            )

            LaunchParameterSwitchRow(
                title = if (autoCaptchaEnabled) "Авто капча" else "Всегда вручную",
                checked = autoCaptchaEnabled,
                enabled = true,
                onCheckedChange = onAutoCaptchaChange,
                onHelp = onAutoCaptchaHelp,
                helpDescription = "Как работает режим капчи",
            )
            }

        }
    }
    if (showAccountPowerWarning) BoundedAlertDialog(
        onDismissRequest = { showAccountPowerWarning = false },
        title = { Text("Много потоков с аккаунтом ВК") },
        text = { Text("При работе с аккаунтом используйте больше 18 потоков с осторожностью. Большое количество потоков может увеличить риск ограничений аккаунта ВК.") },
        confirmButton = {
            TextButton(onClick = { showAccountPowerWarning = false }) { Text("Понятно") }
        },
    )
}

@Composable
private fun LaunchParameterSwitchRow(
    title: String,
    checked: Boolean,
    enabled: Boolean,
    onCheckedChange: (Boolean) -> Unit,
    onHelp: () -> Unit,
    helpDescription: String,
    onTitleClick: (() -> Unit)? = null,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 8.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Row(
            modifier = Modifier.weight(1f),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(0.dp),
        ) {
            Text(
                title,
                modifier = Modifier
                    .weight(1f, fill = false)
                    .then(if (onTitleClick != null) {
                        Modifier
                        .remoteFocusOutline(RoundedCornerShape(8.dp))
                        .clickable(onClick = onTitleClick)
                    } else {
                        Modifier.remoteToggleableRow(
                            value = checked,
                            enabled = enabled,
                            shape = RoundedCornerShape(8.dp),
                            onValueChange = onCheckedChange,
                        )
                    })
                    .padding(start = 8.dp, top = 10.dp, bottom = 10.dp),
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.Medium,
            )
            HintIconButton(hint = helpDescription,
                onClick = onHelp,
                modifier = Modifier.size(28.dp).remoteHelpFocus(),
            ) {
                Icon(
                    Icons.AutoMirrored.Filled.HelpOutline,
                    contentDescription = helpDescription,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(18.dp),
                )
            }
        }
        Switch(
            checked = checked,
            enabled = enabled,
            onCheckedChange = onCheckedChange,
            modifier = Modifier.remoteSwitchFocus(enabled = enabled),
        )
    }
}

@Composable
private fun AnimatedTunnelPowerButton(
    running: Boolean,
    connectionProfileText: String?,
    waiting: Boolean,
    transition: TunnelTransition,
    activeWorkers: Int,
    wakeRecoveryInProgress: Boolean,
    wakeRecoveryReadyWorkers: Int,
    wakeRecoveryTargetWorkers: Int,
    wakeRecoveryHeldConnection: Boolean,
    channelRecoveryCause: com.wdtt.plus.ChannelRecoveryCause,
    vpnInterfaceUp: Boolean,
    targetWorkers: Int,
    cooldownActive: Boolean,
    underlyingNetworkAvailable: Boolean,
    connectionErrorTitle: String?,
    enabled: Boolean,
    startIssueText: String?,
    additionalStartIssueCount: Int,
    onStartIssueClick: () -> Unit,
    onClick: () -> Unit,
) {
    val primary = MaterialTheme.colorScheme.primary
    val onPrimary = MaterialTheme.colorScheme.onPrimary
    val outline = MaterialTheme.colorScheme.outline
    val error = MaterialTheme.colorScheme.error
    val isStarting = transition == TunnelTransition.STARTING
    val isStopping = transition == TunnelTransition.STOPPING
    val boundedTargetWorkers = targetWorkers.coerceAtLeast(0)
    val connectionVisible = running || waiting || isStarting || isStopping
    val statusState = tunnelPowerVisualState(
        running = running,
        waitingForTrustedWifi = waiting,
        starting = isStarting,
        stopping = isStopping,
        activeWorkers = activeWorkers,
        vpnInterfaceUp = vpnInterfaceUp,
        underlyingNetworkAvailable = underlyingNetworkAvailable,
        hasConnectionError = connectionErrorTitle != null,
        cooldownActive = cooldownActive,
    )
    val activeWorkerProgress by animateFloatAsState(
        targetValue = activeWorkers.coerceIn(0, boundedTargetWorkers).toFloat(),
        animationSpec = tween(durationMillis = 700),
        label = "tunnel_active_workers_progress",
    )
    val connectionAlpha by animateFloatAsState(
        targetValue = if (connectionVisible) 1f else 0f,
        animationSpec = tween(durationMillis = 350),
        label = "tunnel_connection_alpha",
    )
    // Импульсы запуска живут независимо от того, насколько быстро сменится
    // состояние туннеля: короткий STARTING не должен обрывать волну.
    val startBurst = remember { Animatable(1f) }
    val stopBurst = remember { Animatable(1f) }
    val fullWorkersBurst = remember { Animatable(1f) }
    val workerGrowthBurst = remember { Animatable(1f) }
    var fullWorkersBurstPlayed by remember { mutableStateOf(false) }
    var observedWorkerCount by remember { mutableIntStateOf(activeWorkers.coerceAtLeast(0)) }
    var startBurstRequest by remember { mutableIntStateOf(0) }
    var stopBurstRequest by remember { mutableIntStateOf(0) }
    var fullWorkersBurstRequest by remember { mutableIntStateOf(0) }
    var workerGrowthBurstRequest by remember { mutableIntStateOf(0) }
    LaunchedEffect(startBurstRequest) {
        if (startBurstRequest > 0) {
            startBurst.snapTo(0f)
            startBurst.animateTo(1f, animationSpec = tween(durationMillis = 2_800))
        }
    }
    LaunchedEffect(stopBurstRequest) {
        if (stopBurstRequest > 0) {
            stopBurst.snapTo(0f)
            stopBurst.animateTo(1f, animationSpec = tween(durationMillis = 2_800))
        }
    }
    LaunchedEffect(running, isStarting) {
        if (!running && !isStarting) {
            fullWorkersBurstPlayed = false
            fullWorkersBurst.snapTo(1f)
            workerGrowthBurst.snapTo(1f)
        }
    }
    // Небольшой импульс сообщает именно о появлении очередного рабочего
    // потока. При полной мощности остаётся отдельная, более заметная волна.
    LaunchedEffect(running, activeWorkers, boundedTargetWorkers) {
        val currentWorkers = activeWorkers.coerceIn(0, boundedTargetWorkers)
        if (
            running &&
            currentWorkers > observedWorkerCount &&
            currentWorkers < boundedTargetWorkers
        ) {
            workerGrowthBurstRequest++
        }
        observedWorkerCount = currentWorkers
    }
    LaunchedEffect(running, boundedTargetWorkers, activeWorkers) {
        if (
            running &&
            boundedTargetWorkers > 0 &&
            activeWorkers >= boundedTargetWorkers &&
            !fullWorkersBurstPlayed
        ) {
            fullWorkersBurstPlayed = true
            fullWorkersBurstRequest++
        }
    }
    LaunchedEffect(fullWorkersBurstRequest) {
        if (fullWorkersBurstRequest > 0) {
            fullWorkersBurst.snapTo(0f)
            fullWorkersBurst.animateTo(1f, animationSpec = tween(durationMillis = 3_000))
        }
    }
    LaunchedEffect(workerGrowthBurstRequest) {
        if (workerGrowthBurstRequest > 0) {
            workerGrowthBurst.snapTo(0f)
            workerGrowthBurst.animateTo(1f, animationSpec = tween(durationMillis = 1_650))
        }
    }
    val status = if (running && shouldShowChannelRecoveryProgress(statusState, wakeRecoveryInProgress)) {
        TunnelPowerStatus(
            wakeRecoveryStatusText(
                wakeRecoveryReadyWorkers,
                wakeRecoveryTargetWorkers,
                wakeRecoveryHeldConnection,
                channelRecoveryCause,
            ),
            primary,
        )
    } else when (statusState) {
        TunnelPowerVisualState.Stopping -> TunnelPowerStatus("Отключение…", primary)
        TunnelPowerVisualState.Connecting -> TunnelPowerStatus(
            if (boundedTargetWorkers > 0) "Подключение… · 0/$boundedTargetWorkers потоков"
            else "Подключение…",
            primary,
        )
        TunnelPowerVisualState.Connected -> TunnelPowerStatus(
            if (boundedTargetWorkers > 0) {
                "Подключено · ${activeWorkers.coerceIn(0, boundedTargetWorkers)}/$boundedTargetWorkers потоков"
            } else {
                "Подключено"
            },
            primary,
        )
        TunnelPowerVisualState.NoNetwork -> TunnelPowerStatus("Нет сети", MaterialTheme.colorScheme.tertiary)
        TunnelPowerVisualState.WaitingForTrustedWifi -> TunnelPowerStatus(
            "Ожидание выхода из доверенной сети",
            MaterialTheme.colorScheme.secondary,
        )
        TunnelPowerVisualState.Error -> TunnelPowerStatus(connectionErrorTitle.orEmpty(), error)
        TunnelPowerVisualState.CoolingDown -> TunnelPowerStatus(
            "Подождите…",
            MaterialTheme.colorScheme.onSurfaceVariant,
        )
        TunnelPowerVisualState.Off -> TunnelPowerStatus(
            "Выключено",
            MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
    val enabledAlpha = if (enabled) 1f else 0.48f
    val centerColor = when (statusState) {
        TunnelPowerVisualState.Error -> error
        TunnelPowerVisualState.NoNetwork -> MaterialTheme.colorScheme.tertiary
        TunnelPowerVisualState.Stopping,
        TunnelPowerVisualState.WaitingForTrustedWifi -> MaterialTheme.colorScheme.secondary
        TunnelPowerVisualState.Connecting,
        TunnelPowerVisualState.Connected -> primary
        TunnelPowerVisualState.CoolingDown,
        TunnelPowerVisualState.Off -> primary.copy(alpha = 0.58f)
    }
    val icon = when (statusState) {
        TunnelPowerVisualState.Error,
        TunnelPowerVisualState.NoNetwork -> Icons.Default.WarningAmber
        TunnelPowerVisualState.WaitingForTrustedWifi -> Icons.Default.Schedule
        TunnelPowerVisualState.Stopping,
        TunnelPowerVisualState.Connected -> Icons.Default.Stop
        TunnelPowerVisualState.Connecting,
        TunnelPowerVisualState.CoolingDown,
        TunnelPowerVisualState.Off -> Icons.Default.PowerSettingsNew
    }

    Column(
        modifier = Modifier.fillMaxWidth(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(2.dp),
    ) {
        Box(
            modifier = Modifier
                .padding(top = 2.dp)
                .size(184.dp),
            contentAlignment = Alignment.Center,
        ) {
            Canvas(modifier = Modifier.matchParentSize()) {
                val center = Offset(size.width / 2f, size.height / 2f)
                val minSide = minOf(size.width, size.height)
                val buttonRadius = minSide * 0.25f
                // Ячейки почти касаются кнопки, но сохраняют тонкий "воздух"
                // между собой и центральным кругом.
                val segmentRadius = minSide * 0.315f

                fun drawPulse(
                    progress: Float,
                    color: Color,
                    strength: Float,
                    reverse: Boolean = false,
                ) {
                    repeat(3) { index ->
                        val delay = index * 0.17f
                        if (progress < delay) return@repeat
                        val localProgress = ((progress - delay) / (1f - delay)).coerceIn(0f, 1f)
                        val phase = if (reverse) 1f - localProgress else localProgress
                        if (phase > 0f) {
                            val maxRadius = minSide * 0.49f
                            val waveRadius = buttonRadius + 3.dp.toPx() +
                                phase * (maxRadius - buttonRadius - 3.dp.toPx())
                            // Цвет у источника плотнее, а с удалением от
                            // кнопки постепенно растворяется в прозрачности.
                            val fadeRadius = maxRadius
                            drawCircle(
                                brush = Brush.radialGradient(
                                    colorStops = arrayOf(
                                        0f to color.copy(alpha = strength * 0.44f * enabledAlpha),
                                        (buttonRadius / fadeRadius).coerceIn(0f, 1f) to
                                            color.copy(alpha = strength * 0.38f * enabledAlpha),
                                        0.82f to color.copy(alpha = strength * 0.11f * enabledAlpha),
                                        1f to Color.Transparent,
                                    ),
                                    center = center,
                                    radius = fadeRadius,
                                ),
                                radius = waveRadius,
                                center = center,
                                style = Stroke(width = (6f - phase * 2.4f).dp.toPx()),
                            )
                        }
                    }
                }
                if (startBurst.value < 1f) {
                    drawPulse(startBurst.value, primary, strength = 0.82f)
                }
                if (stopBurst.value < 1f) {
                    drawPulse(stopBurst.value, primary, strength = 0.70f, reverse = true)
                }
                if (fullWorkersBurst.value < 1f) {
                    drawPulse(fullWorkersBurst.value, primary, strength = 1f)
                }
                if (workerGrowthBurst.value < 1f) {
                    // Во время набора потоков волна заметна только вблизи
                    // кнопки и ячеек. Она не конкурирует с полной волной,
                    // которая проигрывается один раз при максимуме.
                    repeat(2) { index ->
                        val delay = index * 0.26f
                        if (workerGrowthBurst.value < delay) return@repeat
                        val phase = ((workerGrowthBurst.value - delay) / (1f - delay))
                            .coerceIn(0f, 1f)
                        val maxRadius = minSide * 0.385f
                        val waveRadius = buttonRadius + 3.dp.toPx() +
                            phase * (maxRadius - buttonRadius - 3.dp.toPx())
                        drawCircle(
                            brush = Brush.radialGradient(
                                colorStops = arrayOf(
                                    0f to primary.copy(alpha = 0.14f * enabledAlpha),
                                    (buttonRadius / maxRadius).coerceIn(0f, 1f) to
                                        primary.copy(alpha = 0.11f * enabledAlpha),
                                    0.78f to primary.copy(alpha = 0.035f * enabledAlpha),
                                    1f to Color.Transparent,
                                ),
                                center = center,
                                radius = maxRadius,
                            ),
                            radius = waveRadius,
                            center = center,
                            style = Stroke(width = (3.5f - phase * 1.6f).dp.toPx()),
                        )
                    }
                }

                val segmentCount = boundedTargetWorkers.coerceIn(1, 128)
                val step = 360f / segmentCount
                // Сегменты всегда делят всё кольцо: при малом числе потоков
                // каждый становится шире, а не оставляет вокруг себя пустоту.
                // Толщина уменьшается только для очень большого числа ячеек.
                val stepRadians = Math.toRadians(step.toDouble()).toFloat()
                val segmentStroke = minOf(
                    11.dp.toPx(),
                    segmentRadius * stepRadians * 0.72f,
                )
                val visualGap = minOf(2.dp.toPx(), maxOf(0.75.dp.toPx(), segmentStroke * 0.18f))
                val gapAngle = Math.toDegrees((visualGap / segmentRadius).toDouble()).toFloat()
                val sweep = (step - gapAngle).coerceAtLeast(step * 0.32f)
                val outerRadius = segmentRadius + segmentStroke / 2f
                val innerRadius = segmentRadius - segmentStroke / 2f

                fun segmentPath(startAngle: Float, segmentSweep: Float): Path {
                    val outerBounds = Rect(
                        center.x - outerRadius,
                        center.y - outerRadius,
                        center.x + outerRadius,
                        center.y + outerRadius,
                    )
                    val innerBounds = Rect(
                        center.x - innerRadius,
                        center.y - innerRadius,
                        center.x + innerRadius,
                        center.y + innerRadius,
                    )
                    return Path().apply {
                        arcTo(outerBounds, startAngle, segmentSweep, forceMoveTo = true)
                        arcTo(innerBounds, startAngle + segmentSweep, -segmentSweep, forceMoveTo = false)
                        close()
                    }
                }
                repeat(segmentCount) { index ->
                    val activeFraction = (activeWorkerProgress - index).coerceIn(0f, 1f)
                    val startAngle = -90f + index * step + (step - sweep) / 2f
                    val outlinePath = segmentPath(startAngle, sweep)
                    drawPath(
                        path = outlinePath,
                        color = outline.copy(alpha = (if (connectionVisible) 0.24f else 0.15f) * enabledAlpha),
                    )
                    if (activeFraction > 0f && connectionAlpha > 0.01f) {
                        val fillSweep = sweep * activeFraction
                        val fillPath = segmentPath(startAngle, fillSweep)
                        // Свечение остаётся в пределах небольшой щели между
                        // секторными ячейками и не превращает кольцо в дугу.
                        drawPath(
                            path = fillPath,
                            color = primary.copy(alpha = 0.16f * activeFraction * connectionAlpha * enabledAlpha),
                            style = Stroke(width = 2.5.dp.toPx()),
                        )
                        drawPath(
                            path = fillPath,
                            color = primary.copy(alpha = (0.58f + 0.42f * activeFraction) * connectionAlpha * enabledAlpha),
                        )
                    }
                }
            }

            Surface(
                modifier = Modifier
                    .size(96.dp)
                    .clip(CircleShape)
                    .remoteFocusOutline(CircleShape, enabled = enabled)
                    .clickable(
                        enabled = enabled,
                        onClick = {
                            if (running || waiting) {
                                stopBurstRequest++
                            } else {
                                startBurstRequest++
                            }
                            onClick()
                        },
                    ),
                shape = CircleShape,
                color = centerColor.copy(alpha = if (running || waiting || isStarting || isStopping) 0.96f else 0.72f),
                contentColor = onPrimary,
                tonalElevation = if (connectionVisible) 10.dp else 2.dp,
                shadowElevation = if (connectionVisible) 10.dp else 3.dp,
            ) {
                Box(contentAlignment = Alignment.Center) {
                    if (statusState == TunnelPowerVisualState.Connecting) {
                        ConnectingTunnelParticleRing(
                            modifier = Modifier.size(52.dp),
                            color = onPrimary.copy(alpha = enabledAlpha),
                        )
                    } else {
                        Icon(
                            imageVector = icon,
                            contentDescription = status.text,
                            modifier = Modifier.size(42.dp),
                            tint = onPrimary.copy(alpha = enabledAlpha),
                        )
                    }
                }
            }
        }
        Text(
            text = status.text,
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.SemiBold,
            textAlign = TextAlign.Center,
            color = status.color.copy(alpha = enabledAlpha),
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp),
        )
        if (connectionProfileText != null) {
            Text(
                text = connectionProfileText,
                style = MaterialTheme.typography.bodySmall,
                textAlign = TextAlign.Center,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 4.dp, start = 16.dp, end = 16.dp),
            )
        }
        if (statusState == TunnelPowerVisualState.Off && !enabled && startIssueText != null) {
            Surface(
                onClick = onStartIssueClick,
                modifier = Modifier
                    .padding(top = 6.dp, start = 16.dp, end = 16.dp)
                    .remoteCompactFocus(RoundedCornerShape(16.dp)),
                shape = RoundedCornerShape(16.dp),
                color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.72f),
                contentColor = MaterialTheme.colorScheme.onErrorContainer,
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                    horizontalArrangement = Arrangement.Center,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(
                        Icons.Default.WarningAmber,
                        contentDescription = null,
                        modifier = Modifier.size(17.dp),
                    )
                    Spacer(Modifier.width(6.dp))
                    Text(
                        text = buildString {
                            append("Для запуска: ")
                            append(startIssueText)
                            if (additionalStartIssueCount > 0) {
                                append(" · ещё ")
                                append(additionalStartIssueCount)
                            }
                        },
                        style = MaterialTheme.typography.bodySmall,
                        fontWeight = FontWeight.SemiBold,
                        textAlign = TextAlign.Center,
                    )
                }
            }
        }
    }
}

private data class TunnelPowerStatus(
    val text: String,
    val color: Color,
)

internal enum class TunnelPowerVisualState {
    Off,
    Connecting,
    Connected,
    NoNetwork,
    WaitingForTrustedWifi,
    Stopping,
    Error,
    CoolingDown,
}

internal fun shouldShowChannelRecoveryProgress(state: TunnelPowerVisualState, checking: Boolean): Boolean =
    checking && (state == TunnelPowerVisualState.Connecting || state == TunnelPowerVisualState.Connected)

/**
 * Системный TUN может быть создан и без внешней сети. Не называем такое
 * состояние подключённым: для этого нужен хотя бы один живой поток.
 */
internal fun tunnelPowerVisualState(
    running: Boolean,
    waitingForTrustedWifi: Boolean,
    starting: Boolean,
    stopping: Boolean,
    activeWorkers: Int,
    vpnInterfaceUp: Boolean,
    underlyingNetworkAvailable: Boolean,
    hasConnectionError: Boolean,
    cooldownActive: Boolean,
): TunnelPowerVisualState = when {
    stopping -> TunnelPowerVisualState.Stopping
    waitingForTrustedWifi -> TunnelPowerVisualState.WaitingForTrustedWifi
    (starting || running) && !underlyingNetworkAvailable -> TunnelPowerVisualState.NoNetwork
    hasConnectionError -> TunnelPowerVisualState.Error
    starting || running && (activeWorkers <= 0 || !vpnInterfaceUp) -> TunnelPowerVisualState.Connecting
    running -> TunnelPowerVisualState.Connected
    cooldownActive -> TunnelPowerVisualState.CoolingDown
    else -> TunnelPowerVisualState.Off
}

@Composable
internal fun rememberUnderlyingNetworkAvailable(): Boolean {
    val context = LocalContext.current.applicationContext
    var available by remember(context) {
        mutableStateOf(hasUnderlyingInternetNetwork(context))
    }
    DisposableEffect(context) {
        val connectivity = context.getSystemService(ConnectivityManager::class.java)
        val mainHandler = Handler(Looper.getMainLooper())
        if (connectivity == null) {
            onDispose { }
        } else {
            fun refresh() {
                mainHandler.post {
                    available = hasUnderlyingInternetNetwork(context)
                }
            }
            val callback = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) = refresh()
                override fun onLost(network: Network) = refresh()
                override fun onCapabilitiesChanged(
                    network: Network,
                    networkCapabilities: NetworkCapabilities,
                ) = refresh()
            }
            runCatching {
                connectivity.registerNetworkCallback(
                    NetworkRequest.Builder()
                        .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                        .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                        .build(),
                    callback,
                )
            }
            onDispose {
                runCatching { connectivity.unregisterNetworkCallback(callback) }
            }
        }
    }
    return available
}

private fun hasUnderlyingInternetNetwork(context: Context): Boolean = runCatching {
    val connectivity = context.getSystemService(ConnectivityManager::class.java) ?: return@runCatching false
    connectivity.allNetworks.any { network ->
        val capabilities = connectivity.getNetworkCapabilities(network) ?: return@any false
        capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
            capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
    }
}.getOrDefault(false)

/**
 * Индикатор запуска не вращается: частицы образуют цельное кольцо и вместе
 * мягко "дышат". Он существует только пока видна фаза STARTING, поэтому не
 * держит кадры и анимацию в работающем/фоновом состоянии.
 */
@Composable
private fun ConnectingTunnelParticleRing(
    modifier: Modifier = Modifier,
    color: Color,
) {
    val breathing = rememberInfiniteTransition(label = "tunnel_connecting_breathing")
    val pulse by breathing.animateFloat(
        initialValue = 0.93f,
        targetValue = 1.07f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 1_150),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "tunnel_connecting_breathing_scale",
    )
    Canvas(modifier = modifier) {
        val center = Offset(size.width / 2f, size.height / 2f)
        val radius = size.minDimension * 0.31f * pulse
        val dotRadius = size.minDimension * 0.055f * (0.94f + (pulse - 0.93f) * 0.7f)
        repeat(12) { index ->
            val angle = Math.toRadians((-90f + index * 30f).toDouble())
            val point = Offset(
                x = center.x + kotlin.math.cos(angle).toFloat() * radius,
                y = center.y + kotlin.math.sin(angle).toFloat() * radius,
            )
            drawCircle(
                color = color.copy(alpha = 0.52f + (index % 3) * 0.12f),
                radius = dotRadius,
                center = point,
            )
        }
    }
}

@Composable
internal fun SettingsHelpDialog(
    title: String,
    paragraphs: List<String>,
    onDismiss: () -> Unit,
    highlightedParagraphIndices: Set<Int> = emptySet(),
    secondaryActionLabel: String? = null,
    onSecondaryAction: (() -> Unit)? = null,
    secondaryActionEnabled: Boolean = true,
    onSecondaryActionDisabled: (() -> Unit)? = null,
) {
    SettingsInformationDialog(
        title = title,
        onDismiss = onDismiss,
    ) {
        paragraphs.forEachIndexed { index, paragraph ->
            if (index in highlightedParagraphIndices) {
                Surface(
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(14.dp),
                    color = MaterialTheme.colorScheme.tertiaryContainer.copy(alpha = 0.72f),
                    contentColor = MaterialTheme.colorScheme.onTertiaryContainer,
                    border = BorderStroke(
                        1.dp,
                        MaterialTheme.colorScheme.tertiary.copy(alpha = 0.32f),
                    ),
                ) {
                    SettingsHelpParagraph(
                        paragraph,
                        modifier = Modifier.padding(12.dp),
                        highlighted = true,
                    )
                }
            } else {
                SettingsHelpParagraph(
                    paragraph,
                    highlighted = false,
                )
            }
        }
        if (secondaryActionLabel != null && onSecondaryAction != null) {
            Box(modifier = Modifier.fillMaxWidth()) {
                OutlinedButton(
                    onClick = onSecondaryAction,
                    enabled = secondaryActionEnabled,
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                    shape = RoundedCornerShape(16.dp),
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                ) {
                    FlexibleButtonText(secondaryActionLabel)
                }
                if (!secondaryActionEnabled && onSecondaryActionDisabled != null) {
                    Box(
                        modifier = Modifier
                            .matchParentSize()
                            .remoteFocusOutline(RoundedCornerShape(16.dp))
                            .clickable(onClick = onSecondaryActionDisabled),
                    )
                }
            }
        }
    }
}

@Composable
private fun SettingsHelpParagraph(
    paragraph: String,
    highlighted: Boolean,
    modifier: Modifier = Modifier,
) {
    val parts = paragraph.split('\n', limit = 2)
    if (parts.size == 1) {
        Text(
            text = paragraph,
            modifier = modifier,
            style = MaterialTheme.typography.bodyMedium,
            color = if (highlighted) {
                MaterialTheme.colorScheme.onTertiaryContainer
            } else {
                MaterialTheme.colorScheme.onSurfaceVariant
            },
        )
        return
    }
    Column(
        modifier = modifier,
        verticalArrangement = Arrangement.spacedBy(3.dp),
    ) {
        Text(
            text = parts[0],
            style = MaterialTheme.typography.titleSmall,
            fontWeight = FontWeight.Bold,
            color = if (highlighted) {
                MaterialTheme.colorScheme.onTertiaryContainer
            } else {
                MaterialTheme.colorScheme.primary
            },
        )
        Text(
            text = parts[1],
            style = MaterialTheme.typography.bodyMedium,
            color = if (highlighted) {
                MaterialTheme.colorScheme.onTertiaryContainer
            } else {
                MaterialTheme.colorScheme.onSurfaceVariant
            },
        )
    }
}

@Composable
private fun PowerHelpDialog(
    minWorkers: Int,
    maxWorkers: Int,
    currentWorkers: Int,
    profileMaxWorkers: Int,
    teamsMode: Boolean,
    onDismiss: () -> Unit
) {
    SettingsInformationDialog(
        title = "Мощность",
        onDismiss = onDismiss,
    ) {
        Text(
            "Мощность задаёт количество параллельных рабочих потоков TURN/DTLS для ВК-звонка. Чем выше значение, тем больше каналов приложение пытается держать одновременно.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            if (teamsMode) "На что влияет: устойчивость при потерях сети, скорость восстановления, расход батареи, нагрев и нагрузка на сервер и гостевой сервис. Больше потоков не всегда означает более высокую скорость."
            else "На что влияет: устойчивость при потерях сети, скорость восстановления, расход батареи, нагрев, нагрузка на сервер и вероятность чаще упираться в ограничения или капчу ВК.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            if (teamsMode) "Начните с 9–18 потоков. Повышайте значение только при необходимости и сравнивайте результат в своей сети."
            else "Ориентир: 9-18 для экономного режима, 18-36 обычно достаточно, выше 36 имеет смысл только если сеть нестабильная, сервер справляется и капча не мешает.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        if (profileMaxWorkers >= WORKERS_PER_GROUP) {
            Text(
                "Владелец этого профиля установил предел $profileMaxWorkers потоков с учётом возможностей сервера. Приложение не позволит выбрать больше для этого профиля. Ограничение не действует на другие самостоятельно настроенные профили.",
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.primary,
                fontWeight = FontWeight.SemiBold
            )
        }
        Text(
            if (teamsMode) "Сейчас: $currentWorkers. Доступный диапазон: $minWorkers–$maxWorkers. ВК-хеши не используются."
            else "Сейчас: $currentWorkers. Доступный диапазон для текущего числа ВК-хешей: $minWorkers-$maxWorkers.",
            style = MaterialTheme.typography.bodySmall,
            fontWeight = FontWeight.SemiBold,
            color = MaterialTheme.colorScheme.onSurface
        )
    }
}

@Composable
internal fun FlexibleButtonText(
    text: String,
    fontWeight: FontWeight = FontWeight.SemiBold,
    color: Color = LocalContentColor.current
) {
    Text(
        text = text,
        fontWeight = fontWeight,
        color = color,
        textAlign = TextAlign.Center
    )
}

@Composable
private fun FullWidthFieldMessage(text: String, color: Color) {
    Text(
        text = text,
        modifier = Modifier.fillMaxWidth(),
        style = MaterialTheme.typography.bodySmall,
        color = color
    )
}

// ═══ Reusable mode chip ═══
@Composable
private fun ProtocolChip(label: String, selected: Boolean, enabled: Boolean = true, isError: Boolean = false, onClick: () -> Unit) {
    FilterChip(
        selected = selected,
        onClick = onClick,
        enabled = enabled,
        label = {
            Text(
                label,
                fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
                color = if (isError) MaterialTheme.colorScheme.error else (if (selected) MaterialTheme.colorScheme.onPrimary else MaterialTheme.colorScheme.onSurface)
            )
        },
        shape = RoundedCornerShape(16.dp),
        colors = FilterChipDefaults.filterChipColors(
            selectedContainerColor = MaterialTheme.colorScheme.primary,
            selectedLabelColor = MaterialTheme.colorScheme.onPrimary,
            containerColor = MaterialTheme.colorScheme.surfaceVariant,
            labelColor = MaterialTheme.colorScheme.onSurface,
            disabledLabelColor = if (isError) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurface.copy(alpha = 0.38f)
        ),
        border = FilterChipDefaults.filterChipBorder(
            enabled = true,
            selected = selected,
            borderColor = MaterialTheme.colorScheme.outline.copy(alpha = 0.4f),
            selectedBorderColor = MaterialTheme.colorScheme.primary
        )
    )
}

@Composable
private fun CompactSteppedSlider(
    value: Float,
    onValueChange: (Float) -> Unit,
    onValueChangeFinished: (Float) -> Unit,
    valueRange: ClosedFloatingPointRange<Float>,
    stepSize: Float,
    enabled: Boolean,
    modifier: Modifier = Modifier
) {
    val activeColor = MaterialTheme.colorScheme.primary.copy(alpha = if (enabled) 1f else 0.38f)
    val inactiveColor = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = if (enabled) 1f else 0.55f)
    val thumbStrokeColor = MaterialTheme.colorScheme.surface
    val density = LocalDensity.current
    val thumbRadiusPx = with(density) { 9.dp.toPx() }
    val trackWidthPx = with(density) { 5.dp.toPx() }
    val currentValue by rememberUpdatedState(value)
    val currentOnValueChange by rememberUpdatedState(onValueChange)
    val currentOnValueChangeFinished by rememberUpdatedState(onValueChangeFinished)
    var remoteValue by remember(value) { mutableFloatStateOf(value) }

    fun snap(raw: Float): Float {
        val min = valueRange.start
        val max = valueRange.endInclusive
        val snapped = (((raw - min) / stepSize).roundToInt() * stepSize) + min
        return snapped.coerceIn(min, max)
    }

    fun positionToValue(x: Float, width: Float): Float {
        val left = thumbRadiusPx
        val right = (width - thumbRadiusPx).coerceAtLeast(left + 1f)
        val fraction = ((x.coerceIn(left, right) - left) / (right - left)).coerceIn(0f, 1f)
        return snap(valueRange.start + fraction * (valueRange.endInclusive - valueRange.start))
    }

    Canvas(
        modifier = modifier
            .height(40.dp)
            .remoteFocusOutline(
                shape = RoundedCornerShape(20.dp),
                enabled = enabled,
            )
            .onKeyEvent { event ->
                if (!enabled || event.type != KeyEventType.KeyDown) return@onKeyEvent false
                val direction = when (event.key) {
                    Key.DirectionLeft -> -1
                    Key.DirectionRight -> 1
                    else -> return@onKeyEvent false
                }
                val selected = steppedSliderValue(
                    value = remoteValue,
                    range = valueRange,
                    stepSize = stepSize,
                    direction = direction,
                )
                if (selected != remoteValue) {
                    remoteValue = selected
                    currentOnValueChange(selected)
                    currentOnValueChangeFinished(selected)
                }
                true
            }
            .semantics {
                progressBarRangeInfo = ProgressBarRangeInfo(
                    current = value,
                    range = valueRange,
                    steps = (((valueRange.endInclusive - valueRange.start) / stepSize).roundToInt() - 1)
                        .coerceAtLeast(0),
                )
                if (enabled) {
                    setProgress { requested ->
                        val selected = snap(requested)
                        remoteValue = selected
                        currentOnValueChange(selected)
                        currentOnValueChangeFinished(selected)
                        true
                    }
                }
            }
            .focusable(enabled = enabled)
            .pointerInput(enabled, valueRange, stepSize) {
                if (!enabled) return@pointerInput
                detectTapGestures { offset ->
                    val selected = positionToValue(offset.x, size.width.toFloat())
                    currentOnValueChange(selected)
                    currentOnValueChangeFinished(selected)
                }
            }
            .pointerInput(enabled, valueRange, stepSize) {
                if (!enabled) return@pointerInput
                var selected = currentValue
                detectDragGestures(
                    onDragStart = { selected = currentValue },
                    onDragEnd = { currentOnValueChangeFinished(selected) },
                    onDragCancel = { currentOnValueChangeFinished(selected) },
                ) { change, _ ->
                    selected = positionToValue(change.position.x, size.width.toFloat())
                    currentOnValueChange(selected)
                }
            }
    ) {
        val centerY = size.height / 2f
        val left = thumbRadiusPx
        val right = size.width - thumbRadiusPx
        val range = (valueRange.endInclusive - valueRange.start).coerceAtLeast(1f)
        val fraction = ((value - valueRange.start) / range).coerceIn(0f, 1f)
        val thumbX = left + (right - left) * fraction

        drawLine(
            color = inactiveColor,
            start = Offset(left, centerY),
            end = Offset(right, centerY),
            strokeWidth = trackWidthPx,
            cap = StrokeCap.Round
        )
        drawLine(
            color = activeColor,
            start = Offset(left, centerY),
            end = Offset(thumbX, centerY),
            strokeWidth = trackWidthPx,
            cap = StrokeCap.Round
        )

        val tickCount = (((valueRange.endInclusive - valueRange.start) / stepSize).roundToInt()).coerceAtLeast(1)
        repeat(tickCount + 1) { index ->
            val tickFraction = index / tickCount.toFloat()
            val tickX = left + (right - left) * tickFraction
            drawCircle(
                color = if (tickX <= thumbX) activeColor else inactiveColor,
                radius = 2.dp.toPx(),
                center = Offset(tickX, centerY)
            )
        }

        drawCircle(
            color = activeColor,
            radius = thumbRadiusPx,
            center = Offset(thumbX, centerY)
        )
        drawCircle(
            color = thumbStrokeColor,
            radius = thumbRadiusPx,
            center = Offset(thumbX, centerY),
            style = androidx.compose.ui.graphics.drawscope.Stroke(width = 2.dp.toPx())
        )
    }
}

internal fun steppedSliderValue(
    value: Float,
    range: ClosedFloatingPointRange<Float>,
    stepSize: Float,
    direction: Int,
): Float {
    if (stepSize <= 0f || direction == 0) return value.coerceIn(range.start, range.endInclusive)
    val steps = ((value - range.start) / stepSize).roundToInt() + if (direction < 0) -1 else 1
    return (range.start + steps * stepSize).coerceIn(range.start, range.endInclusive)
}

// Округление до ближайшего кратного WORKERS_PER_GROUP
private fun roundToGroup(value: Float, maxW: Float = 96f): Float {
    val rounded = (Math.round(value / WORKERS_PER_GROUP) * WORKERS_PER_GROUP).toFloat()
    return rounded.coerceIn(WORKERS_PER_GROUP.toFloat(), maxW)
}

private fun maxWorkersForHashCount(hashCount: Int, profileMaxWorkers: Int = 0): Float {
    val hashMaximum = hashCount.coerceAtLeast(1) * 27
    return if (profileMaxWorkers >= WORKERS_PER_GROUP) {
        minOf(hashMaximum, profileMaxWorkers).toFloat()
    } else {
        hashMaximum.toFloat()
    }
}

private fun maxWorkersForHashSlots(
    hashSlots: List<String>,
    profileMaxWorkers: Int = 0
): Float {
    return maxWorkersForHashCount(
        hashSlots.count { slot ->
            val hash = stripVkUrlStatic(slot)
            VkJoinLink.isValidHash(hash)
        },
        profileMaxWorkers
    )
}

/** Извлекает хеш из VK ссылки */
private fun stripVkUrlStatic(input: String): String {
    return VkJoinLink.extractHash(input)
}

private fun parseVkHashSlots(raw: String): List<String> {
    val tokens = if (raw.contains(",")) {
        raw.split(",")
    } else {
        raw.split(Regex("[\\s\\n]+"))
    }
    return tokens
        .map { stripVkUrlStatic(it) }
        .take(4)
        .let { slots -> slots + List((4 - slots.size).coerceAtLeast(0)) { "" } }
}

internal fun parseBulkVkHashes(raw: String): List<String> {
    val normalized = raw
        .replace(Regex("(?i)%2c"), ",")
        .replace(Regex("(?i)%3b"), ";")
        .replace(Regex("(?i)%20"), " ")
        .replace(Regex("(?i)%09"), " ")
        .replace(Regex("(?i)%0d%0a|%0a|%0d"), "\n")
    return normalized
        .split(Regex("[,;\\s]+"))
        .asSequence()
        .map { stripVkUrlStatic(it) }
        .filter(VkJoinLink::isValidHash)
        .distinct()
        .take(4)
        .toList()
}

internal enum class BulkVkHashPasteMode {
    FillEmpty,
    ReplaceAll
}

internal const val VK_HASH_AUTO_HELP_TEXT =
    "Войдите в свой ВК и подтвердите доступ, если ВК попросит. Приложение само создаст " +
        "ссылки звонков и добавит хеши в этот профиль.\n\n" +
        "Если аккаунт уже сохранён, проверьте имя и нажмите «Продолжить». Чтобы выбрать другой, " +
        "нажмите «Выйти из ВК». Дождитесь сообщения о завершении.\n\n" +
        "Это получение ссылок, а не вход для использования звонков. Если ВК требует авторизацию, " +
        "выберите режим «С аккаунтом» в параметрах соединения и подключите аккаунт. " +
        "Прежние или восстановленные хеши можно оставить — создавать новые только из-за запрета анонимного входа не требуется."

internal fun localizeVkUiText(value: String): String {
    return AppBranding.display(value)
        .replace("ВКонтакте", "ВК")
        .replace(Regex("""(?<![A-Za-zА-Яа-я0-9])VK(?=[-‑–—\sЗзХх]|$)"""), "ВК")
}

internal fun hashAcquisitionButtonLabel(
    hasCompleteHashes: Boolean,
    canRestore: Boolean,
    canAcquire: Boolean,
    busy: Boolean,
): String = when {
    busy -> "Получение ВК-хешей…"
    canRestore && canAcquire -> "Получить или вернуть ВК-хеши"
    canRestore -> "Вернуть ВК-хеши"
    canAcquire && hasCompleteHashes -> "Получить новые ВК-хеши"
    else -> "Получить ВК-хеши"
}

internal data class BulkVkHashPasteResult(
    val slots: List<String>,
    val insertedCount: Int,
    val skippedCount: Int
)

private data class PendingBulkVkHashes(
    val hashes: List<String>
)

internal fun mergeBulkVkHashes(
    existingSlots: List<String>,
    incomingHashes: List<String>,
    mode: BulkVkHashPasteMode
): BulkVkHashPasteResult {
    val normalizedExisting = existingSlots
        .map { stripVkUrlStatic(it) }
        .take(4)
        .let { values -> values + List((4 - values.size).coerceAtLeast(0)) { "" } }
    val incoming = incomingHashes
        .map { stripVkUrlStatic(it) }
        .filter(VkJoinLink::isValidHash)
        .distinct()
        .take(4)
    return when (mode) {
        BulkVkHashPasteMode.ReplaceAll -> {
            val slots = incoming + List((4 - incoming.size).coerceAtLeast(0)) { "" }
            BulkVkHashPasteResult(
                slots = slots,
                insertedCount = incoming.size,
                skippedCount = 0
            )
        }
        BulkVkHashPasteMode.FillEmpty -> {
            val slots = normalizedExisting.toMutableList()
            var inserted = 0
            var skipped = 0
            val occupied = slots.filter(VkJoinLink::isValidHash).toMutableSet()
            incoming.forEach { hash ->
                if (hash in occupied) {
                    skipped++
                    return@forEach
                }
                val emptyIndex = slots.indexOfFirst { !VkJoinLink.isValidHash(it) }
                if (emptyIndex < 0) {
                    skipped++
                } else {
                    slots[emptyIndex] = hash
                    occupied += hash
                    inserted++
                }
            }
            BulkVkHashPasteResult(
                slots = slots,
                insertedCount = inserted,
                skippedCount = skipped
            )
        }
    }
}

private fun encodeVkHashSlots(vararg hashes: String): String {
    val slots = hashes
        .map { stripVkUrlStatic(it) }
        .take(4)
        .let { values -> values + List((4 - values.size).coerceAtLeast(0)) { "" } }
    return slots.joinToString(",")
}

private fun normalizeVkHashSlots(raw: String): String {
    return encodeVkHashSlots(*parseVkHashSlots(raw).toTypedArray())
}

private fun copyVkHashesToClipboard(context: android.content.Context, label: String, value: String) {
    if (value.isBlank()) return
    val clipboard = context.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as ClipboardManager
    clipboard.setPrimaryClip(ClipData.newPlainText(label, value))
    Toast.makeText(context, "Скопировано", Toast.LENGTH_SHORT).show()
}

private fun copySensitiveProxyLink(context: Context, label: String, value: String) {
    val clipboard = context.getSystemService(ClipboardManager::class.java) ?: return
    val clip = ClipData.newPlainText(label, value)
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        clip.description.extras = PersistableBundle().apply {
            putBoolean(ClipDescription.EXTRA_IS_SENSITIVE, true)
        }
    }
    clipboard.setPrimaryClip(clip)
}

private fun Int.hashPlural(): String {
    val mod100 = this % 100
    val mod10 = this % 10
    return when {
        mod100 in 11..14 -> "хешей"
        mod10 == 1 -> "хеш"
        mod10 in 2..4 -> "хеша"
        else -> "хешей"
    }
}

@Composable
private fun CompactTunnelProfileCard(
    modifier: Modifier = Modifier,
    hasConnection: Boolean,
    connectionMethod: String,
    savedConnectionMethod: String,
    needsAttention: Boolean,
    onConnectionMethodChange: (String) -> Unit,
    onAddLinkClick: () -> Unit,
    onManualClick: () -> Unit,
    enabled: Boolean,
) {
    val selectedMethodConfigured = hasConnection && (
        savedConnectionMethod == connectionMethod ||
            savedConnectionMethod.isBlank() && connectionMethod == "manual"
        )
    val actionLabel = if (selectedMethodConfigured) "Изменить" else "Настроить"
    val titleStyle = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.SemiBold)
    val actionStyle = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.SemiBold)
    val textMeasurer = rememberTextMeasurer()
    val density = LocalDensity.current
    val titleWidth = with(density) {
        textMeasurer.measure(
            text = "Способ подключения",
            style = titleStyle,
            maxLines = 1,
            softWrap = false,
        ).size.width.toDp()
    }
    val actionTextWidth = with(density) {
        textMeasurer.measure(
            text = actionLabel,
            style = actionStyle,
            maxLines = 1,
            softWrap = false,
        ).size.width.toDp()
    }
    AppSectionCard(
        modifier = modifier.alpha(if (enabled) 1f else 0.55f),
        containerColor = if (needsAttention) {
            MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.24f)
        } else null,
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp)
    ) {
        BoxWithConstraints(modifier = Modifier.fillMaxWidth()) {
            val actionWidthWithText = maxOf(48.dp, 17.dp + 5.dp + actionTextWidth + 16.dp)
            val showActionText = maxWidth >= titleWidth + 8.dp + actionWidthWithText
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    "Способ подключения",
                    modifier = Modifier.weight(1f),
                    style = titleStyle,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    color = if (needsAttention) MaterialTheme.colorScheme.error
                    else MaterialTheme.colorScheme.onSurface,
                )
                TextButton(
                    onClick = if (connectionMethod == "link") onAddLinkClick else onManualClick,
                    enabled = enabled,
                    modifier = Modifier.height(36.dp).remoteIconButtonFocus(enabled = enabled),
                    contentPadding = PaddingValues(
                        horizontal = if (showActionText) 8.dp else 4.dp,
                        vertical = 0.dp,
                    ),
                    colors = ButtonDefaults.textButtonColors(
                        contentColor = if (needsAttention) MaterialTheme.colorScheme.error
                        else MaterialTheme.colorScheme.primary,
                    ),
                ) {
                    Icon(
                        Icons.Default.Edit,
                        contentDescription = if (showActionText) null else actionLabel,
                        modifier = Modifier.size(17.dp),
                    )
                    if (showActionText) {
                        Spacer(Modifier.width(5.dp))
                        Text(actionLabel, style = actionStyle)
                    }
                }
            }
        }
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(IntrinsicSize.Min)
                .clip(RoundedCornerShape(24.dp)),
        ) {
            SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                listOf("link" to "Ссылка TARVIS", "manual" to "Вручную")
                    .forEachIndexed { index, (mode, label) ->
                        SegmentedButton(
                            selected = connectionMethod == mode,
                            enabled = enabled,
                            onClick = { onConnectionMethodChange(mode) },
                            shape = SegmentedButtonDefaults.itemShape(index, 2),
                            icon = {
                                StableSegmentedButtonIcon(selected = connectionMethod == mode)
                            },
                        ) {
                            Text(label, textAlign = TextAlign.Center)
                        }
                    }
            }
            VerticalDivider(
                modifier = Modifier
                    .align(Alignment.Center)
                    .fillMaxHeight()
                    .padding(vertical = 4.dp),
                thickness = 1.dp,
                color = MaterialTheme.colorScheme.outline.copy(alpha = 0.72f),
            )
        }
    }
}

private data class ManualTunnelConnectionDraft(
    val peer: String,
    val password: String,
    val manualPortsEnabled: Boolean,
    val serverDtlsPort: Int,
    val serverWgPort: Int,
    val localPort: Int,
)

@Composable
private fun UserManualConnectionDialog(
    initialPeer: String,
    initialPassword: String,
    initialManualPortsEnabled: Boolean,
    initialServerDtlsPort: String,
    initialServerWgPort: String,
    initialLocalPort: String,
    portsHint: String,
    onSave: (ManualTunnelConnectionDraft) -> Unit,
    onDismiss: () -> Unit,
) {
    val focusManager = LocalFocusManager.current
    var peer by rememberSaveable { mutableStateOf(initialPeer) }
    var password by rememberSaveable { mutableStateOf(initialPassword) }
    var passwordFocused by remember { mutableStateOf(false) }
    var manualPortsEnabled by rememberSaveable { mutableStateOf(initialManualPortsEnabled) }
    var serverDtlsPort by rememberSaveable {
        mutableStateOf(initialServerDtlsPort.ifBlank { "56000" })
    }
    var serverWgPort by rememberSaveable {
        mutableStateOf(initialServerWgPort.ifBlank { "56001" })
    }
    var localPort by rememberSaveable {
        mutableStateOf(initialLocalPort.ifBlank { "9000" })
    }

    val passwordValid = password.isNotEmpty() &&
        password.matches(Regex("^[a-zA-Z0-9_.!?:#/-]+$"))
    val parsedDtlsPort = serverDtlsPort.toIntOrNull()
    val parsedWgPort = serverWgPort.toIntOrNull()
    val parsedLocalPort = localPort.toIntOrNull()
    val portsValid = !manualPortsEnabled || listOf(
        parsedDtlsPort,
        parsedWgPort,
        parsedLocalPort
    ).all { it != null && it in 1..65535 }
    val canSave = isValidTunnelHost(peer) && passwordValid && portsValid

    BoundedAppDialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .padding(8.dp)
                .pointerInput(focusManager) {
                    awaitPointerEventScope {
                        while (true) {
                            val event = awaitPointerEvent(PointerEventPass.Initial)
                            if (event.type == PointerEventType.Press) {
                                focusManager.clearFocus()
                            }
                        }
                    }
                },
            contentAlignment = Alignment.Center
        ) {
            Surface(
                modifier = Modifier
                    .fillMaxWidth(0.92f)
                    .widthIn(max = 560.dp)
                    .heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                contentColor = MaterialTheme.colorScheme.onSurface,
                tonalElevation = 8.dp
            ) {
                Column(
                    modifier = Modifier.padding(22.dp).verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text(
                            "Подключение вручную",
                            modifier = Modifier.weight(1f),
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold,
                            color = MaterialTheme.colorScheme.primary
                        )
                        IconButton(onClick = onDismiss) {
                            Icon(Icons.Default.Close, contentDescription = "Закрыть ручную настройку")
                        }
                    }

                    Column(
                        modifier = Modifier.fillMaxWidth(),
                        verticalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        val peerInvalid = peer.isNotBlank() && !isValidTunnelHost(peer)
                        OutlinedTextField(
                            value = peer,
                            onValueChange = { peer = it.filterNot(Char::isWhitespace) },
                            label = { Text("IP сервера или домен") },
                            placeholder = { Text("1.2.3.4 или server.example") },
                            singleLine = true,
                            isError = peerInvalid,
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(16.dp)
                        )
                        if (peerInvalid) {
                            FullWidthFieldMessage(
                                text = "Укажите адрес без порта",
                                color = MaterialTheme.colorScheme.error
                            )
                        }
                    }

                    Column(
                        modifier = Modifier.fillMaxWidth(),
                        verticalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        val passwordInvalid = password.isNotBlank() && !passwordValid
                        OutlinedTextField(
                            value = password,
                            onValueChange = { password = it.filterNot(Char::isWhitespace) },
                            label = { Text("Пароль подключения") },
                            placeholder = { Text("Введите пароль туннеля") },
                            singleLine = true,
                            isError = passwordInvalid,
                            visualTransformation = if (passwordFocused) {
                                VisualTransformation.None
                            } else {
                                PasswordVisualTransformation()
                            },
                            modifier = Modifier
                                .fillMaxWidth()
                                .onFocusChanged { passwordFocused = it.isFocused },
                            shape = RoundedCornerShape(16.dp)
                        )
                        if (passwordInvalid) {
                            FullWidthFieldMessage(
                                text = "Разрешены буквы, цифры и знаки . ! ? : # - _ /",
                                color = MaterialTheme.colorScheme.error
                            )
                        }
                    }

                    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .remoteToggleableRow(value = manualPortsEnabled) {
                                manualPortsEnabled = it
                            }
                            .padding(horizontal = 8.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Column(modifier = Modifier.weight(1f).padding(end = 12.dp)) {
                            Text("Нестандартные порты", fontWeight = FontWeight.SemiBold)
                            Text(
                                portsHint,
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                        Switch(
                            checked = manualPortsEnabled,
                            onCheckedChange = null,
                        )
                    }

                    if (manualPortsEnabled) {
                        listOf(
                            Triple(serverDtlsPort, "Порт сервера DTLS", { value: String -> serverDtlsPort = value }),
                            Triple(serverWgPort, "Порт сервера WireGuard", { value: String -> serverWgPort = value }),
                            Triple(localPort, "Локальный порт VPN", { value: String -> localPort = value }),
                        ).forEach { (value, label, update) ->
                            val parsed = value.toIntOrNull()
                            OutlinedTextField(
                                value = value,
                                onValueChange = { update(it.filter(Char::isDigit).take(5)) },
                                label = { Text(label) },
                                singleLine = true,
                                isError = value.isNotBlank() && (parsed == null || parsed !in 1..65535),
                                modifier = Modifier.fillMaxWidth(),
                                shape = RoundedCornerShape(16.dp),
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number)
                            )
                        }
                    }

                    Button(
                        onClick = {
                            onSave(
                                ManualTunnelConnectionDraft(
                                    peer = peer.trim(),
                                    password = password,
                                    manualPortsEnabled = manualPortsEnabled,
                                    serverDtlsPort = if (manualPortsEnabled) parsedDtlsPort!! else 56000,
                                    serverWgPort = if (manualPortsEnabled) parsedWgPort!! else 56001,
                                    localPort = if (manualPortsEnabled) parsedLocalPort!! else 9000,
                                )
                            )
                        },
                        enabled = canSave,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 50.dp),
                        shape = RoundedCornerShape(16.dp)
                    ) {
                        FlexibleButtonText("Сохранить подключение", fontWeight = FontWeight.Bold)
                    }
                    Spacer(Modifier.height(2.dp))
                }
            }
        }
    }
}

@Composable
private fun UserWdttLinkDialog(
    linkText: String,
    onLinkTextChange: (String) -> Unit,
    onPaste: () -> Unit,
    onSave: () -> Unit,
    allowMissingHashes: Boolean,
    remoteUpdateOnly: Boolean,
    cachedAction: CachedRemoteAction = CachedRemoteAction.Unavailable,
    onCachedAction: () -> Unit = {},
    title: String,
    subtitle: String,
    onDismiss: () -> Unit,
) {
    var showRemoteUpdateHelp by rememberSaveable { mutableStateOf(false) }
    val remoteDocument = remember(linkText) {
        RemoteDocumentGateway.extractLink(linkText) != null
    }
    val parsed = remember(linkText, allowMissingHashes) {
        if (remoteUpdateOnly) {
            null
        } else {
            WdttDeepLink.parse(linkText, allowMissingHashes = allowMissingHashes)
        }
    }
    val validation = remember(linkText, allowMissingHashes) {
        WdttDeepLink.validate(linkText, allowMissingHashes = allowMissingHashes)
    }
    val invalid =
        linkText.isNotBlank() && parsed == null && !remoteDocument

    BoundedAppDialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize().padding(8.dp),
            contentAlignment = Alignment.Center
        ) {
            Surface(
                modifier = Modifier
                    .fillMaxWidth(0.92f)
                    .widthIn(max = 560.dp)
                    .heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                contentColor = MaterialTheme.colorScheme.onSurface,
                tonalElevation = 8.dp
            ) {
                Column(
                    modifier = Modifier.padding(22.dp).verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(title, style = MaterialTheme.typography.titleLarge,
                                    fontWeight = FontWeight.Bold, color = MaterialTheme.colorScheme.primary,
                                    modifier = Modifier.weight(1f, fill = false))
                                if (remoteUpdateOnly) {
                                    HintIconButton(hint = "Как обновить маршрут", onClick = { showRemoteUpdateHelp = true },
                                        modifier = Modifier.size(40.dp).remoteHelpFocus()) {
                                        Icon(Icons.AutoMirrored.Filled.HelpOutline,
                                            contentDescription = "Как обновить маршрут",
                                            tint = MaterialTheme.colorScheme.onSurfaceVariant,
                                            modifier = Modifier.size(22.dp))
                                    }
                                }
                            }
                            if (subtitle.isNotBlank()) {
                                Text(subtitle, style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                        }
                        IconButton(onClick = onDismiss) {
                            Icon(Icons.Default.Close, contentDescription = "Закрыть ввод ссылки")
                        }
                    }

                    if (remoteUpdateOnly && cachedAction.available) {
                        ElevatedCard(
                            modifier = Modifier.fillMaxWidth(),
                            colors = CardDefaults.elevatedCardColors(
                                containerColor =
                                    MaterialTheme.colorScheme.secondaryContainer.copy(alpha = 0.55f)
                            ),
                        ) {
                            Column(
                                modifier = Modifier.padding(14.dp),
                                verticalArrangement = Arrangement.spacedBy(10.dp),
                            ) {
                                if (cachedAction.title.isNotBlank()) {
                                    Text(
                                        cachedAction.title,
                                        style = MaterialTheme.typography.titleSmall,
                                        fontWeight = FontWeight.SemiBold,
                                        color = MaterialTheme.colorScheme.onSecondaryContainer,
                                    )
                                }
                                Text(
                                    cachedAction.message,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSecondaryContainer,
                                )
                                OutlinedButton(
                                    onClick = onCachedAction,
                                    modifier = Modifier.fillMaxWidth(),
                                    shape = RoundedCornerShape(14.dp),
                                ) {
                                    Icon(
                                        Icons.AutoMirrored.Filled.OpenInNew,
                                        contentDescription = null,
                                    )
                                    Spacer(Modifier.width(8.dp))
                                    FlexibleButtonText(
                                        cachedAction.label.ifBlank { "Открыть другой способ" }
                                    )
                                }
                            }
                        }
                    }

                    Column(
                        modifier = Modifier.fillMaxWidth(),
                        verticalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        OutlinedTextField(
                            value = linkText,
                            onValueChange = onLinkTextChange,
                            label = {
                                Text(if (remoteUpdateOnly) "Ссылка обновления" else "Ссылка wdtt://")
                            },
                            placeholder = {
                                Text(if (remoteUpdateOnly) "https://…" else "wdtt://...")
                            },
                            minLines = 2,
                            maxLines = 4,
                            isError = invalid,
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(16.dp)
                        )
                        if (linkText.isNotBlank()) {
                        FullWidthFieldMessage(
                            text = when {
                                remoteDocument ->
                                    "Короткая ссылка откроет обновление в TARVIS."
                                remoteUpdateOnly ->
                                    "Вставьте короткую HTTPS-ссылку обновления."
                                parsed == null -> validation.userMessage()
                                validation.canStartVpn -> "Ссылка распознана и готова к подключению."
                                else -> "Ссылка распознана. После сохранения выберите «Без аккаунта» либо добавьте ВК-хеши для другого режима."
                                },
                                color = if (invalid) {
                                    MaterialTheme.colorScheme.error
                                } else {
                                    MaterialTheme.colorScheme.onSurfaceVariant
                                }
                            )
                        }
                    }

                    OutlinedButton(
                        onClick = onPaste,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 46.dp),
                        shape = RoundedCornerShape(14.dp)
                    ) {
                        Icon(Icons.Default.ContentCopy, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        FlexibleButtonText("Вставить из буфера")
                    }

                    Button(
                        onClick = onSave,
                        enabled = if (remoteUpdateOnly) {
                            remoteDocument
                        } else {
                            parsed != null || remoteDocument
                        },
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                        shape = RoundedCornerShape(16.dp)
                    ) {
                        FlexibleButtonText("Сохранить подключение", fontWeight = FontWeight.Bold)
                    }

                    Text(
                        if (remoteUpdateOnly) {
                            "Ссылка предназначена только для этого профиля и устройства — не публикуйте её."
                        } else {
                            "Ссылку также можно отправить в TARVIS через системное меню «Поделиться». Она содержит пароль подключения — не публикуйте её."
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )

                    Spacer(Modifier.height(2.dp))
                }
            }
        }
    }
    if (remoteUpdateOnly && showRemoteUpdateHelp) {
        RemoteUpdateHelpDialog(
            cachedAction = cachedAction,
            onDismiss = { showRemoteUpdateHelp = false },
        )
    }
}

@Composable
private fun RemoteUpdateHelpDialog(
    cachedAction: CachedRemoteAction,
    onDismiss: () -> Unit,
) {
    val television = isTelevisionDevice()
    val scrollState = rememberScrollState()
    BoundedAppDialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize().padding(8.dp),
            contentAlignment = Alignment.Center,
        ) {
            Surface(
                modifier = (if (television) {
                    Modifier.televisionDialogWidth(television)
                } else {
                    Modifier.fillMaxWidth(0.92f).widthIn(max = 540.dp)
                })
                    .heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                contentColor = MaterialTheme.colorScheme.onSurface,
                tonalElevation = 10.dp,
            ) {
                Column(
                    modifier = Modifier
                        .padding(20.dp)
                        .verticalScroll(scrollState)
                        .tvDpadScrollable(scrollState, television),
                    verticalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            cachedAction.helpTitle.ifBlank { "Как обновить маршрут" },
                            modifier = Modifier.weight(1f),
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold,
                            color = MaterialTheme.colorScheme.primary,
                        )
                        IconButton(
                            onClick = onDismiss,
                            modifier = Modifier.remoteIconButtonFocus(),
                        ) {
                            Icon(
                                Icons.Default.Close,
                                contentDescription = "Вернуться к обновлению маршрута",
                            )
                        }
                    }
                    Text(
                        cachedAction.helpIntro.ifBlank {
                            ("Обычно профиль обновляется автоматически. Это меню понадобится, "
                                + "если короткая ссылка не открыла TARVIS."
                            )
                        },
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    Text(
                        cachedAction.helpSteps.ifBlank {
                            ("1. Откройте полученную короткую HTTPS-ссылку на телефоне с "
                                + "TARVIS.\n\n"
                                + "2. Если приложение не открылось автоматически, скопируйте "
                                + "эту же ссылку, вставьте её в поле «Ссылка обновления» и "
                                + "нажмите «Сохранить подключение».\n\n"
                                + "3. Если доступен другой способ, используйте отдельную кнопку "
                                + "над полем ссылки."
                            )
                        },
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurface,
                    )
                }
            }
        }
    }
}

@Composable
private fun ManagedHashStatusCard(lifecycle: AccessLifecycleUiState) {
    val accent = MaterialTheme.colorScheme.primary
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.52f),
        contentColor = MaterialTheme.colorScheme.onPrimaryContainer,
        border = BorderStroke(1.dp, accent.copy(alpha = 0.36f)),
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(9.dp),
            ) {
                Icon(
                    Icons.Default.CheckCircle,
                    contentDescription = null,
                    tint = accent,
                    modifier = Modifier.size(21.dp),
                )
                Text(
                    localizeVkUiText(lifecycle.title.ifBlank { "Автоматическое получение ВК-хешей" }),
                    modifier = Modifier.weight(1f),
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.SemiBold,
                )
            }
            if (lifecycle.message.isNotBlank()) {
                Text(
                    lifecycle.message,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onPrimaryContainer.copy(alpha = 0.86f),
                )
            }
            if (lifecycle.detailLabel.isNotBlank() || lifecycle.detailValue.isNotBlank()) {
                AccessLifecycleDetail(
                    lifecycle = lifecycle,
                    accent = accent,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        }
    }
}

@Composable
private fun RemoteActionCard(
    action: RemoteUiAction,
    onClick: () -> Unit,
    onLinkClick: (() -> Unit)? = null,
    onDismiss: (() -> Unit)? = null,
) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        color = MaterialTheme.colorScheme.secondaryContainer.copy(alpha = 0.48f),
        contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
        border = BorderStroke(
            1.dp,
            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
        )
    ) {
        Column(
            modifier = Modifier.padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(9.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(9.dp)
            ) {
                Icon(Icons.Default.Cloud, contentDescription = null, modifier = Modifier.size(21.dp))
                Text(
                    action.title,
                    modifier = Modifier.weight(1f),
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.SemiBold
                )
                if (onDismiss != null) {
                    CardDismissButton(
                        contentDescription = "Скрыть карточку",
                        onClick = onDismiss,
                    )
                }
            }
            RemoteActionLinkedText(
                text = action.compactMessage.ifBlank { action.message },
                linkText = action.compactLinkText,
                color = MaterialTheme.colorScheme.onSecondaryContainer.copy(alpha = 0.86f),
                onClick = onLinkClick ?: onClick,
            )
            if (action.compactButtonVisible) {
                OutlinedButton(
                    onClick = onClick,
                    modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp),
                    shape = RoundedCornerShape(14.dp),
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 7.dp)
                ) {
                    FlexibleButtonText(
                        action.compactLabel.ifBlank { action.label },
                        fontWeight = FontWeight.SemiBold,
                    )
                    Spacer(Modifier.width(6.dp))
                    Icon(
                        Icons.AutoMirrored.Filled.OpenInNew,
                        contentDescription = null,
                        modifier = Modifier.size(17.dp),
                    )
                }
            }
        }
    }
}

@Composable
private fun RemoteActionLinkedText(
    text: String,
    linkText: String,
    color: Color,
    onClick: (() -> Unit)?,
) {
    val linkStart = text.indexOf(linkText)
        .takeIf { onClick != null && linkText.isNotBlank() && it >= 0 }
    if (linkStart == null) {
        Text(text = text, style = MaterialTheme.typography.bodySmall, color = color)
        return
    }
    val linkColor = MaterialTheme.colorScheme.primary
    val annotatedText = buildAnnotatedString {
        append(text.substring(0, linkStart))
        withLink(
            LinkAnnotation.Clickable(
                tag = "remote-action",
                styles = TextLinkStyles(
                    style = SpanStyle(
                        color = linkColor,
                        fontWeight = FontWeight.SemiBold,
                        textDecoration = TextDecoration.Underline,
                    ),
                    pressedStyle = SpanStyle(color = linkColor.copy(alpha = 0.68f)),
                ),
                linkInteractionListener = { onClick?.invoke() },
            )
        ) {
            append(linkText)
        }
        append(text.substring(linkStart + linkText.length))
    }
    Text(
        text = annotatedText,
        style = MaterialTheme.typography.bodySmall,
        color = color,
    )
}

@Composable
private fun CardDismissButton(
    contentDescription: String,
    onClick: () -> Unit,
) {
    IconButton(
        onClick = onClick,
        modifier = Modifier.size(32.dp),
    ) {
        Icon(
            imageVector = Icons.Default.Close,
            contentDescription = contentDescription,
            modifier = Modifier.size(18.dp),
            tint = MaterialTheme.colorScheme.onSecondaryContainer,
        )
    }
}

@Composable
private fun DismissedNoticeCard(
    title: String,
    message: String,
    countdown: Int,
    onProjectSupportClick: (() -> Unit)? = null,
) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        color = MaterialTheme.colorScheme.secondaryContainer.copy(alpha = 0.48f),
        contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
        border = BorderStroke(
            1.dp,
            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f)
        )
    ) {
        Column(
            modifier = Modifier.padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(7.dp)
        ) {
            Text(
                title,
                style = MaterialTheme.typography.titleSmall,
                fontWeight = FontWeight.SemiBold
            )
            RemoteActionLinkedText(
                text = message,
                linkText = "«Инфо» → «Поддержать проект»",
                color = MaterialTheme.colorScheme.onSecondaryContainer.copy(alpha = 0.86f),
                onClick = onProjectSupportClick,
            )
            Text(
                "Карточка исчезнет через $countdown с",
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSecondaryContainer.copy(alpha = 0.68f)
            )
        }
    }
}

// ═══ Модальное окно хешей ═══
@OptIn(ExperimentalFoundationApi::class, ExperimentalMaterial3Api::class)
@Composable
fun HashesDialog(
    settingsStore: SettingsStore,
    profileIndex: Int,
    hash1: String,
    hash2: String,
    hash3: String,
    hash4: String,
    activeFingerprint: String,
    activeClientIds: String,
    customVkCredentialsEnabled: Boolean,
    customVkClientId: String,
    customVkClientSecret: String,
    remoteContinuation: RemoteContinuation,
    remoteAccessLifecycle: AccessLifecycleUiState,
    remoteAction: RemoteUiAction?,
    vkCallsPreflight: Boolean,
    captchaMode: String,
    selectedWebViewManual: Boolean,
    onOpenProjectSupport: () -> Unit,
    onSave: (String, String, String, String) -> Unit,
    onDismiss: () -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var h1 by remember(hash1) { mutableStateOf(hash1) }
    var h2 by remember(hash2) { mutableStateOf(hash2) }
    var h3 by remember(hash3) { mutableStateOf(hash3) }
    var h4 by remember(hash4) { mutableStateOf(hash4) }
    var isChecking by remember { mutableStateOf(false) }
    var checkJob by remember { mutableStateOf<Job?>(null) }
    var isRemoteActionRunning by remember { mutableStateOf(false) }
    var remoteActionJob by remember { mutableStateOf<Job?>(null) }
    var isRestoreRunning by remember { mutableStateOf(false) }
    var restoreJob by remember { mutableStateOf<Job?>(null) }
    var restoreCapability by remember(profileIndex) {
        mutableStateOf(RemoteAccessCapability.Unavailable)
    }
    var remoteActionMessage by rememberSaveable { mutableStateOf<String?>(null) }
    var remoteActionHasError by rememberSaveable { mutableStateOf(false) }
    var bulkPasteMessage by rememberSaveable { mutableStateOf<String?>(null) }
    var bulkPasteHasError by rememberSaveable { mutableStateOf(false) }
    var pendingBulkPasteHashes by remember { mutableStateOf<PendingBulkVkHashes?>(null) }
    var showHashesHelp by rememberSaveable { mutableStateOf(false) }
    var showAcquisitionDialog by rememberSaveable { mutableStateOf(false) }
    var accountAcquisition by remember(profileIndex) { mutableStateOf(false) }
    val teamsAcquisition by remember(settingsStore, profileIndex) {
        settingsStore.teamsEnabledForProfile(profileIndex)
    }.collectAsStateWithLifecycle(initialValue = false)
    var checkResults by remember { mutableStateOf<Map<Int, HashCheckResult>>(emptyMap()) }
    var detailSlot by remember { mutableStateOf<Int?>(null) }
    val dialogScrollState = rememberScrollState()
    val snackbarHostState = remember { SnackbarHostState() }
    val currentHashes = remember(h1, h2, h3, h4) {
        listOf(h1, h2, h3, h4).map { stripVkUrlStatic(it) }
    }
    val copiedHashesText = remember(currentHashes) {
        currentHashes
            .filter { it.isNotBlank() }
            .joinToString(",")
    }
    val checkableHashes = remember(currentHashes) {
        currentHashes.mapIndexedNotNull { index, hash ->
            if (VkJoinLink.isValidHash(hash)) index + 1 to hash else null
        }
    }
    LaunchedEffect(profileIndex, remoteAccessLifecycle.checkedAtMillis) {
        if (remoteAccessLifecycle.managed) {
            AccessLifecycleCoordinator.refreshProfile(
                context = context,
                profileIndex = profileIndex,
                force = false,
            )
        }
        restoreCapability = settingsStore
            .accessLifecycleForProfile(profileIndex)
            .capability
    }
    val dialogHashErrors = remember(currentHashes) {
        buildList {
            currentHashes.forEachIndexed { index, hash ->
                if (hash.isNotBlank() && !VkJoinLink.isValidHash(hash)) {
                    add("ВК-хеш ${index + 1} имеет неверный формат")
                }
            }
            val filled = currentHashes.filter(VkJoinLink::isValidHash)
            if (filled.size != filled.distinct().size) add("Есть дубликаты ВК-хешей")
        }
    }
    val canSaveHashes = dialogHashErrors.isEmpty()
    val completedChecks = checkResults.values.count { it.status !in setOf("pending", "checking", "solving_captcha") }
    val currentCheckSlot = checkResults.entries.firstOrNull { it.value.status in setOf("checking", "solving_captcha") }?.key
    val detailResult = detailSlot?.let { slot -> checkResults[slot]?.let { slot to it } }
    val hashCheckLifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    suspend fun syncAuthorizedChecks() {
        if (isChecking) return
        try {
            val selected = settingsStore.localContinuationProfile(profileIndex)
            accountAcquisition = !teamsAcquisition && com.wdtt.plus.vk.VkAuthorizedGateway.enabled(context, selected)
            if (teamsAcquisition) { checkResults = emptyMap(); return }
            if (!accountAcquisition) {
                checkResults = checkResults.filterValues { !it.accountMode }
                return
            }
            com.wdtt.plus.vk.VkAuthorizedGateway.observeHashSet(selected, currentHashes)
            val saved = com.wdtt.plus.vk.VkAuthorizedGateway.state(context, selected).optJSONObject("hash_checks")
            if (isChecking) return
            checkResults = currentHashes.mapIndexedNotNull { index, hash ->
                val record = saved?.optJSONObject(com.wdtt.plus.vk.VkAuthorizedProtocol.hashKey(hash)) ?: return@mapIndexedNotNull null
                val code = record.optString("code")
                (index + 1) to HashCheckResult(hash, com.wdtt.plus.vk.VkAuthorizedProtocol.previewStatus(code),
                    if (code.isBlank()) "Соединение с сервером звонков ВК проверено. Передача трафика до вашего сервера проверяется при запуске VPN или прокси."
                    else com.wdtt.plus.vk.VkAuthorizedProtocol.message(code), accountMode = true)
            }.toMap()
        } catch (e: CancellationException) { throw e }
        catch (_: Exception) { checkResults = checkResults.filterValues { !it.accountMode } }
    }
    LaunchedEffect(profileIndex, currentHashes, teamsAcquisition) { syncAuthorizedChecks() }
    DisposableEffect(profileIndex, currentHashes, hashCheckLifecycle) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, event ->
            if (event == androidx.lifecycle.Lifecycle.Event.ON_RESUME) scope.launch { syncAuthorizedChecks() }
        }
        hashCheckLifecycle.addObserver(observer)
        onDispose { hashCheckLifecycle.removeObserver(observer) }
    }
    val acquisitionScrollState = rememberScrollState()
    fun showNotice(message: String) {
        scope.launch {
            snackbarHostState.currentSnackbarData?.dismiss()
            snackbarHostState.showSnackbar(
                message = localizeVkUiText(message),
                duration = SnackbarDuration.Short,
            )
        }
    }
    fun cancelHashCheck(updateUi: Boolean = true) {
        val runningJob = checkJob
        val wasRunning = isChecking || runningJob?.isActive == true
        checkJob = null
        runningJob?.cancel()
        if (updateUi && wasRunning) {
            isChecking = false
            val activeSlots = checkResults.filterValues { it.status in setOf("pending", "checking", "solving_captcha") }
            if (activeSlots.isNotEmpty()) {
                checkResults = checkResults + activeSlots.mapValues { (_, result) ->
                    result.copy(status = "cancelled", message = "Проверка остановлена пользователем")
                }
            }
            showNotice("Проверка ВК-хешей остановлена.")
        }
    }
    fun cancelRemoteAction(updateUi: Boolean = true) {
        remoteActionJob?.cancel(CancellationException("Remote action cancelled by user"))
        remoteActionJob = null
        isRemoteActionRunning = false
        if (updateUi) {
            remoteActionMessage = remoteAction?.cancelledMessage
                ?.takeIf { it.isNotBlank() }
                ?: "Действие остановлено."
        }
    }
    fun applyBulkHashes(
        hashes: List<String>,
        mode: BulkVkHashPasteMode
    ) {
        val result = mergeBulkVkHashes(
            existingSlots = listOf(h1, h2, h3, h4),
            incomingHashes = hashes,
            mode = mode
        )
        h1 = result.slots[0]
        h2 = result.slots[1]
        h3 = result.slots[2]
        h4 = result.slots[3]
        bulkPasteHasError = when (mode) {
            BulkVkHashPasteMode.ReplaceAll -> result.insertedCount < 4
            BulkVkHashPasteMode.FillEmpty -> result.insertedCount == 0
        }
        bulkPasteMessage = when (mode) {
            BulkVkHashPasteMode.ReplaceAll -> {
                if (result.insertedCount == 4) {
                    "Готово: все четыре поля перезаписаны из буфера обмена."
                } else {
                    "Перезаписал поля: найдено ${result.insertedCount} ${result.insertedCount.hashPlural()}."
                }
            }
            BulkVkHashPasteMode.FillEmpty -> {
                when {
                    result.insertedCount == 0 ->
                        "Пустых мест для новых хешей нет или все найденные хеши уже были в полях."
                    result.skippedCount > 0 ->
                        "Заполнил ${result.insertedCount} ${result.insertedCount.hashPlural()} в пустых полях, ${result.skippedCount} пропущено."
                    else ->
                        "Заполнил ${result.insertedCount} ${result.insertedCount.hashPlural()} в пустых полях."
                }
            }
        }
        pendingBulkPasteHashes = null
    }
    fun startRemoteAction() {
        cancelHashCheck()
        remoteActionJob?.cancel(CancellationException("Restarting remote action"))
        if (!remoteContinuation.available) {
            isRemoteActionRunning = false
            remoteActionHasError = true
            remoteActionMessage = remoteAction?.message
                ?.takeIf { it.isNotBlank() }
                ?: remoteContinuation.message.takeIf { it.isNotBlank() }
                ?: "Автоматическое заполнение недоступно. Данные можно добавить вручную."
            return
        }
        remoteActionJob = scope.launch {
            val runningJob = coroutineContext[Job]
            isRemoteActionRunning = true
            remoteActionHasError = false
            remoteActionMessage = remoteAction?.preparingMessage
                ?.takeIf { it.isNotBlank() }
                ?: "Подготавливаю переход..."
            try {
                val activity = mainActivityFrom(context)
                val deviceId = settingsStore.getOrCreateConnectDeviceId()
                val localDocument = settingsStore.remoteActionProfileDocument(profileIndex)
                if (LocalContinuationExtensions.available && activity != null) {
                    remoteActionMessage = "Связываемся с TARVIS через ещё работающее соединение..."
                    val target = RemoteContinuationLauncher.begin(
                        context = context,
                        capability = remoteContinuation,
                        device = deviceId,
                        localDocument = localDocument,
                    )
                    val hasCompleteLocalValues = VkJoinLink.hasCompleteHashSet(
                        currentHashes.joinToString(","),
                    )
                    val progress: (String) -> Unit = { message ->
                        remoteActionMessage = message
                    }
                    val documentUri = LocalContinuationExtensions.execute(
                        activity = activity,
                        target = target.copy(localProfile = settingsStore.localContinuationProfile(profileIndex)),
                        deviceId = deviceId,
                        hasCompleteLocalValues = hasCompleteLocalValues,
                        onProgress = progress,
                    )
                    activity.acceptLocalContinuationDocument(documentUri)
                    remoteActionMessage = "Хеши получены. Обновляем профиль..."
                    onDismiss()
                } else {
                    // Preserve the legacy stop-first behavior exactly; only the
                    // privately selected in-app build uses split destination routing.
                    if (
                        TunnelManager.running.value ||
                        TunnelManager.transition.value != TunnelTransition.IDLE
                    ) {
                        remoteActionMessage = remoteAction?.stoppingMessage
                            ?.takeIf { it.isNotBlank() }
                            ?: "Останавливаю соединение перед продолжением..."
                    }
                    val stopResult = TunnelStopCoordinator.stopAndAwait(context)
                    if (!stopResult.succeeded) {
                        throw IllegalStateException(
                            if (stopResult == TunnelStopResult.TIMED_OUT) {
                                "Соединение не остановилось за 20 секунд. Повторите попытку."
                            } else {
                                "Не удалось запросить остановку соединения. Остановите его и повторите попытку."
                            }
                        )
                    }
                    if (stopResult == TunnelStopResult.STOPPED) {
                        delay(TunnelStopCoordinator.DIRECT_NETWORK_SETTLE_MS)
                    }
                    remoteActionMessage = remoteAction?.openingMessage
                        ?.takeIf { it.isNotBlank() }
                        ?: "Открываю продолжение..."
                    val target = RemoteContinuationLauncher.begin(
                        context = context,
                        capability = remoteContinuation,
                        device = deviceId,
                        localDocument = localDocument,
                    )
                    try {
                        launchRemoteTarget(context, target)
                    } catch (error: Exception) {
                        throw IllegalStateException(
                            error.message
                                ?: "Не удалось открыть страницу. Проверьте доступные приложения и браузер."
                        )
                    }
                    remoteActionMessage = remoteAction?.successMessage
                        ?.takeIf { it.isNotBlank() }
                        ?: "Страница открыта. Завершите действие и вернитесь в TARVIS."
                }
            } catch (_: LocalContinuationCancelledException) {
                remoteActionMessage = remoteAction?.cancelledMessage
                    ?.takeIf { it.isNotBlank() }
                    ?: "Действие остановлено."
            } catch (cancelled: CancellationException) {
                remoteActionMessage = remoteAction?.cancelledMessage
                    ?.takeIf { it.isNotBlank() }
                    ?: "Действие остановлено."
            } catch (error: Exception) {
                remoteActionHasError = true
                remoteActionMessage = error.message
                    ?: remoteAction?.failureMessage?.takeIf { it.isNotBlank() }
                    ?: "Не удалось выполнить действие."
            } finally {
                if (remoteActionJob === runningJob) {
                    isRemoteActionRunning = false
                }
                if (remoteActionJob === runningJob) {
                    remoteActionJob = null
                }
            }
        }
    }
    fun restoreSavedProfileValues() {
        if (isRestoreRunning || restoreJob?.isActive == true) return
        cancelHashCheck()
        val expected = restoreCapability
        if (!expected.available || !expected.exchange.actionAvailable) {
            remoteActionHasError = true
            remoteActionMessage = "Сохранённые данные для этого профиля сейчас недоступны."
            return
        }
        restoreJob?.cancel()
        isRestoreRunning = true
        remoteActionHasError = false
        remoteActionMessage = "Получаем сохранённые ВК-хеши…"
        restoreJob = scope.launch {
            val runningJob = coroutineContext[Job]
            try {
                AccessLifecycleCoordinator.restoreProfileValues(
                    context = context,
                    profileIndex = profileIndex,
                    expectedCapability = expected,
                )
                val restored = settingsStore.tunnelProfileSnapshot(profileIndex)
                    .vkHashes
                    .split(',')
                    .map(VkJoinLink::extractHash)
                    .filter(VkJoinLink::isValidHash)
                    .distinct()
                    .take(4)
                h1 = restored.getOrElse(0) { "" }
                h2 = restored.getOrElse(1) { "" }
                h3 = restored.getOrElse(2) { "" }
                h4 = restored.getOrElse(3) { "" }
                restoreCapability = settingsStore
                    .accessLifecycleForProfile(profileIndex)
                    .capability
                remoteActionMessage = "ВК-хеши получены и сохранены в профиле."
                showAcquisitionDialog = false
            } catch (_: CancellationException) {
                // Closing the dialog cancels the request. It must not escape from
                // the UI scope or be presented as a failed restore operation.
            } catch (error: Exception) {
                remoteActionHasError = true
                remoteActionMessage = error.message
                    ?: "Не удалось получить сохранённые данные профиля."
                TunnelManager.noteAccessLifecycleEvent(
                    key = "profile_values_restore_$profileIndex",
                    message = remoteActionMessage.orEmpty(),
                    warning = true,
                )
            } finally {
                if (restoreJob === runningJob) {
                    isRestoreRunning = false
                    restoreJob = null
                }
            }
        }
    }
    fun pasteHashesFromClipboard() {
        val clipboard = context.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as ClipboardManager
        val raw = clipboard.primaryClip
            ?.takeIf { it.itemCount > 0 }
            ?.getItemAt(0)
            ?.coerceToText(context)
            ?.toString()
            .orEmpty()
        val hashes = parseBulkVkHashes(raw)
        if (hashes.isEmpty()) {
            bulkPasteHasError = true
            bulkPasteMessage = "В буфере обмена не нашёл ВК-хеши или ссылки ВК Звонков."
            return
        }
        val hasExistingHashes = listOf(h1, h2, h3, h4)
            .map { stripVkUrlStatic(it) }
            .any(VkJoinLink::isValidHash)
        if (hasExistingHashes) {
            pendingBulkPasteHashes = PendingBulkVkHashes(hashes)
        } else {
            applyBulkHashes(hashes, BulkVkHashPasteMode.ReplaceAll)
        }
    }
    fun startHashCheck() {
        if (isChecking) return
        if (teamsAcquisition) {
            showNotice("В режиме «Без аккаунта» ВК-хеши не используются. Гостевой доступ проверяется при подключении.")
            return
        }
        if (checkableHashes.isEmpty()) {
            showNotice("Сначала заполните хотя бы один ВК-хеш.")
            return
        }
        checkJob?.cancel()
        checkJob = scope.launch {
            val runningJob = coroutineContext[Job]
            isChecking = true
            checkResults = checkableHashes.associate { (slot, hash) ->
                slot to HashCheckResult(hash = hash, status = "pending", message = "Ожидает проверки")
            }
            try {
                val finalResults = checkVkHashes(
                    context = context,
                    hashes = checkableHashes,
                    profileIndex = profileIndex,
                    fingerprint = activeFingerprint,
                    clientIds = activeClientIds,
                    customVkCredentialsEnabled = customVkCredentialsEnabled,
                    customVkClientId = customVkClientId,
                    customVkClientSecret = customVkClientSecret,
                    vkCallsPreflight = vkCallsPreflight,
                    captchaMode = captchaMode,
                    selectedWebViewManual = selectedWebViewManual,
                    onUpdate = { slot, result ->
                        checkResults = checkResults + (slot to result)
                    },
                )
                checkResults = checkResults + finalResults
                val available = finalResults.values.count { it.status == "ok" }
                val unchecked = finalResults.values.count { it.status !in setOf("ok", "dead", "blocked", "full") }
                showNotice(if (unchecked > 0) "Проверено успешно: $available. Не удалось проверить: $unchecked. Подробности — у хешей."
                    else "Проверка завершена: успешно $available из ${finalResults.size}.")
            } catch (_: CancellationException) {
                // cancelHashCheck already updates the visible state immediately.
                // Cancellation is an expected control-flow event, not an error.
            } catch (error: Exception) {
                val message = error.message ?: "Не удалось выполнить проверку"
                checkResults = checkResults + checkableHashes.associate { (slot, hash) ->
                        slot to HashCheckResult(hash = hash, status = if (error is com.wdtt.plus.HashCheckPaused) "cooldown" else "error", message = message)
                }
                showNotice("Не удалось проверить ВК-хеши: $message")
            } finally {
                if (checkJob === runningJob) {
                    isChecking = false
                    checkJob = null
                }
            }
        }
    }
    fun closeDialog() {
        cancelHashCheck(updateUi = false)
        cancelRemoteAction(updateUi = false)
        restoreJob?.cancel()
        restoreJob = null
        onDismiss()
    }

    var accountRequestOwner by remember { mutableStateOf("") }
    val acquisitionAccountLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        if (result.resultCode == android.app.Activity.RESULT_OK && result.data?.getBooleanExtra("hashes_applied", false) == true &&
            result.data?.getStringExtra("owner") == accountRequestOwner) {
            scope.launch {
                try {
                    val selected = settingsStore.localContinuationProfile(profileIndex)
                    if (selected.identity != accountRequestOwner) { showNotice("Профиль изменился."); return@launch }
                    val saved = com.wdtt.plus.vk.VkAuthorizedGateway.state(context, selected)
                    if (saved.optString("code").isNotBlank()) {
                        showNotice(com.wdtt.plus.vk.VkAuthorizedProtocol.message(saved.getString("code")))
                    } else {
                        // The isolated account screen publishes the selection;
                        // the main process must import it before this dialog closes.
                        closeDialog()
                    }
                } catch (e: CancellationException) { throw e }
                catch (_: Exception) { showNotice("Не удалось применить сохранённые ВК-хеши. Откройте меню аккаунта ещё раз.") }
            }
        }
    }
    fun openAccountAcquisition() {
        cancelHashCheck(updateUi = false)
        scope.launch {
            try {
                val selected = settingsStore.localContinuationProfile(profileIndex)
                if (!com.wdtt.plus.vk.VkAuthorizedGateway.enabled(context, selected)) return@launch
                accountRequestOwner = selected.identity
                showAcquisitionDialog = false
                com.wdtt.plus.vk.VkAuthorizedGateway.open(context, selected, currentHashes) {
                    acquisitionAccountLauncher.launch(it)
                }
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { showNotice("Не удалось открыть аккаунт ВК. Повторите действие.") }
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            cancelHashCheck(updateUi = false)
            cancelRemoteAction(updateUi = false)
            restoreJob?.cancel()
            restoreJob = null
        }
    }

    LaunchedEffect(remoteActionMessage, isRemoteActionRunning, isRestoreRunning, showAcquisitionDialog) {
        val message = remoteActionMessage
        if (!isRemoteActionRunning && !isRestoreRunning && !showAcquisitionDialog && !message.isNullOrBlank()) {
            snackbarHostState.currentSnackbarData?.dismiss()
            snackbarHostState.showSnackbar(localizeVkUiText(message), duration = SnackbarDuration.Short)
        }
    }
    LaunchedEffect(bulkPasteMessage) {
        val message = bulkPasteMessage
        if (!message.isNullOrBlank()) {
            snackbarHostState.currentSnackbarData?.dismiss()
            snackbarHostState.showSnackbar(localizeVkUiText(message), duration = SnackbarDuration.Short)
        }
    }

    detailResult?.let { (slot, result) ->
        BoundedAlertDialog(
            onDismissRequest = { detailSlot = null },
            title = { Text("ВК-хеш $slot: ${hashStatusLabel(result.status)}") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(result.message)
                    Text(
                        result.hash,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            },
            confirmButton = {
                TextButton(
                    onClick = { detailSlot = null },
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp)
                ) {
                    FlexibleButtonText("Понятно")
                }
            },
            dismissButton = {
                if (result.accountMode && result.status !in setOf("ok", "dead")) TextButton(onClick = {
                    detailSlot = null
                    scope.launch {
                        val selected = settingsStore.localContinuationProfile(profileIndex)
                        com.wdtt.plus.vk.VkAuthorizedGateway.open(context, selected,
                            listOf(hash1, hash2, hash3, hash4).map(::stripVkUrlStatic).filter(VkJoinLink::isValidHash))
                    }
                }) { Text("Аккаунт ВК") }
            }
        )
    }

    pendingBulkPasteHashes?.let { pending ->
        val hashes = pending.hashes
        val titleText = "Вставить хеши из буфера?"
        val sourceText = "В буфере найдено"
        BoundedAlertDialog(
            onDismissRequest = { pendingBulkPasteHashes = null },
            title = {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(titleText)
                    IconButton(
                        onClick = { pendingBulkPasteHashes = null },
                        modifier = Modifier.size(42.dp)
                    ) {
                        Surface(
                            shape = CircleShape,
                            color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.72f),
                            modifier = Modifier.size(32.dp)
                        ) {
                            Box(contentAlignment = Alignment.Center) {
                                Icon(
                                    Icons.Default.Close,
                                    contentDescription = "Отмена",
                                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                                    modifier = Modifier.size(20.dp)
                                )
                            }
                        }
                    }
                }
            },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("В полях уже есть сохранённые хеши. $sourceText ${hashes.size} ${hashes.size.hashPlural()}.")
                    Text("«Заполнить пустые» сохранит уже заполненные поля и вставит новые хеши только в свободные места.")
                    Text(
                        if (hashes.size >= 4) {
                            "«Перезаписать все 4» полностью заменит текущие четыре поля хешами из буфера."
                        } else {
                            "«Перезаписать» заменит поля найденными хешами, а оставшиеся позиции очистит."
                        },
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            },
            confirmButton = {
                TextButton(
                    onClick = { applyBulkHashes(hashes, BulkVkHashPasteMode.ReplaceAll) },
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp)
                ) {
                    FlexibleButtonText(
                        if (hashes.size >= 4) "Перезаписать все 4" else "Перезаписать",
                        color = MaterialTheme.colorScheme.error
                    )
                }
            },
            dismissButton = {
                TextButton(
                    onClick = { applyBulkHashes(hashes, BulkVkHashPasteMode.FillEmpty) },
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp)
                ) {
                    FlexibleButtonText("Заполнить пустые")
                }
            }
        )
    }

    if (showAcquisitionDialog) {
        val showManagedStatus = shouldShowManagedHashStatusCard(
            continuationAvailable = remoteContinuation.available,
            lifecycle = remoteAccessLifecycle,
        )
        BoundedAlertDialog(
            scrollableText = false,
            onDismissRequest = {
                if (!isRemoteActionRunning && !isRestoreRunning) showAcquisitionDialog = false
            },
            title = {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(
                        Icons.Default.Key,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.primary,
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        "Получение ВК-хешей",
                        modifier = Modifier.weight(1f),
                        style = MaterialTheme.typography.titleLarge,
                        fontWeight = FontWeight.Bold,
                    )
                    IconButton(
                        onClick = { showAcquisitionDialog = false },
                        enabled = !isRemoteActionRunning && !isRestoreRunning,
                        modifier = Modifier.size(44.dp),
                    ) {
                        Surface(
                            shape = CircleShape,
                            color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.78f),
                            modifier = Modifier.size(34.dp),
                        ) {
                            Box(contentAlignment = Alignment.Center) {
                                Icon(
                                    Icons.Default.Close,
                                    contentDescription = "Закрыть",
                                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                                    modifier = Modifier.size(22.dp),
                                )
                            }
                        }
                    }
                }
            },
            text = {
                Column(
                    modifier = Modifier.verticalScroll(acquisitionScrollState),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Text(
                        if (teamsAcquisition) "Выбран режим «Без аккаунта». Вход и ВК-хеши не нужны: гостевой доступ будет получен при подключении. Сохранённые хеши можно оставить для других режимов."
                        else if (accountAcquisition) "Используйте сохранённые хеши или получите новый набор через аккаунт профиля."
                        else "Выберите подходящее действие. Вход ВК сохраняется в защищённом хранилище приложения.",
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )

                    if (!teamsAcquisition && restoreCapability.exchange.actionAvailable) {
                        HashAcquisitionOptionCard(
                            title = localizeVkUiText(restoreCapability.exchange.label.ifBlank {
                                "Сохранённые ВК-хеши"
                            }),
                            description = localizeVkUiText(
                                restoreCapability.exchange.message.ifBlank {
                                    "В профиле есть ранее сохранённые ВК-хеши. Их можно вернуть без нового входа в ВК."
                                },
                            ),
                            buttonText = localizeVkUiText(restoreCapability.exchange.label.ifBlank {
                                "Вернуть сохранённые ВК-хеши"
                            }),
                            icon = Icons.Default.Cloud,
                            busy = isRestoreRunning,
                            enabled = !isChecking && !isRemoteActionRunning && !isRestoreRunning,
                            onClick = { restoreSavedProfileValues() },
                        )
                    }

                    if (!teamsAcquisition) {
                    if (accountAcquisition) {
                        HashAcquisitionOptionCard(
                            title = "С аккаунтом ВК",
                            description = "Аккаунт привязан к этому профилю. Новые звонки создаются только после подтверждения.",
                            buttonText = "Открыть аккаунт и хеши",
                            icon = Icons.Default.Person,
                            busy = false,
                            enabled = !isChecking && !isRemoteActionRunning && !isRestoreRunning,
                            onClick = { openAccountAcquisition() },
                        )
                    } else if (remoteContinuation.available) {
                        val hasCompleteHashes = VkJoinLink.hasCompleteHashSet(currentHashes.joinToString(","))
                        HashAcquisitionOptionCard(
                            title = if (hasCompleteHashes) "Новые ВК-хеши" else "ВК-хеши из ВК",
                            description = if (hasCompleteHashes) {
                                "Новое получение заменит четыре ВК-хеша текущего профиля. Перед созданием ссылок приложение попросит подтверждение."
                            } else {
                                "При необходимости войдите в ВК или подтвердите сохранённый аккаунт. Четыре ВК-хеша будут получены и сохранены в этом профиле."
                            },
                            buttonText = if (hasCompleteHashes) {
                                "Получить новые ВК-хеши"
                            } else {
                                "Получить ВК-хеши"
                            },
                            icon = Icons.Default.Key,
                            busy = isRemoteActionRunning,
                            enabled = !isChecking && !isRemoteActionRunning && !isRestoreRunning,
                            onClick = { startRemoteAction() },
                        )
                    } else if (showManagedStatus) {
                        ManagedHashStatusCard(remoteAccessLifecycle)
                    } else if (remoteAction != null) {
                        RemoteActionCard(
                            action = remoteAction,
                            onLinkClick = {
                                showAcquisitionDialog = false
                                closeDialog()
                                onOpenProjectSupport()
                            },
                            onClick = {
                                scope.launch {
                                    val opened = RemoteUiActionLauncher.open(context, remoteAction)
                                    if (!opened) showNotice("Не удалось открыть страницу. Проверьте браузер.")
                                }
                            },
                        )
                    }

                    }
                    remoteActionMessage?.takeIf { it.isNotBlank() }?.let { message ->
                        Surface(
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(14.dp),
                            color = if (remoteActionHasError) {
                                MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.72f)
                            } else {
                                MaterialTheme.colorScheme.secondaryContainer.copy(alpha = 0.55f)
                            },
                        ) {
                            Text(
                                localizeVkUiText(message),
                                modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
                                style = MaterialTheme.typography.bodySmall,
                            )
                        }
                    }

                    if (isRemoteActionRunning) {
                        TextButton(
                            onClick = { cancelRemoteAction() },
                            modifier = Modifier.fillMaxWidth().heightIn(min = 44.dp),
                        ) {
                            Icon(Icons.Default.Stop, contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            FlexibleButtonText("Остановить", color = MaterialTheme.colorScheme.error)
                        }
                    }

                    if (!teamsAcquisition && !accountAcquisition) Text(
                        "Для создания ссылок нужна краткая защищённая связь с TARVIS. Если она временно недоступна, вход ВК останется сохранён — действие можно продолжить позже без повторной авторизации.",
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            },
            confirmButton = {},
        )
    }

    BoundedAppDialog(
        onDismissRequest = { closeDialog() },
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .padding(8.dp),
            contentAlignment = Alignment.Center
        ) {
            Surface(
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                contentColor = MaterialTheme.colorScheme.onSurface,
                tonalElevation = 8.dp,
                modifier = Modifier
                    .fillMaxWidth(0.96f)
                    .widthIn(max = 720.dp)
                    .heightIn(max = maxHeight * 0.92f)
            ) {
                Box {
                    Column(
                        modifier = Modifier
                            .padding(24.dp)
                            .fillMaxWidth()
                            .verticalScroll(dialogScrollState),
                        verticalArrangement = Arrangement.spacedBy(9.dp)
                    ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Row(
                            modifier = Modifier.weight(1f),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Icon(Icons.Default.Tag, null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(24.dp))
                            Spacer(Modifier.width(8.dp))
                            Text("ВК-хеши", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
                            Spacer(Modifier.width(4.dp))
                            HintIconButton(hint = "Как получить ВК-хеши",
                                onClick = { showHashesHelp = true },
                                modifier = Modifier.size(36.dp).remoteHelpFocus(),
                            ) {
                                Icon(
                                    Icons.AutoMirrored.Filled.HelpOutline,
                                    contentDescription = "Как получить ВК-хеши",
                                    tint = MaterialTheme.colorScheme.primary,
                                    modifier = Modifier.size(20.dp),
                                )
                            }
                            if (!teamsAcquisition) CheckActionIcon(
                                checking = isChecking,
                                idleIcon = Icons.Default.Refresh,
                                description = "Проверить ВК-хеши",
                                cancelDescription = "Остановить проверку ВК-хешей",
                                onClick = { if (isChecking) cancelHashCheck() else startHashCheck() },
                                onLongClick = {
                                    showNotice(if (isChecking) {
                                        "Нажмите, чтобы остановить проверку ВК-хешей."
                                    } else {
                                        "Проверить доступность заполненных ВК-хешей."
                                    })
                                },
                            )
                        }
                        IconButton(
                            onClick = { closeDialog() },
                            modifier = Modifier.size(44.dp),
                        ) {
                            Icon(Icons.Default.Close, contentDescription = "Закрыть")
                        }
                    }

                    Text(
                        text = if (isChecking) {
                            val current = currentCheckSlot?.let { " Сейчас: ВК-хеш $it." } ?: ""
                            "Обработано $completedChecks из ${checkableHashes.size} · успешно ${checkResults.values.count { it.status == "ok" }}.$current"
                        } else if (isRemoteActionRunning) {
                            remoteActionMessage
                                ?: remoteAction?.progressLabel?.takeIf { it.isNotBlank() }
                                ?: "Выполняется…"
                        } else if (teamsAcquisition) {
                            "В режиме «Без аккаунта» эти хеши не используются. Они сохранены для других режимов."
                        } else {
                            "Больше хешей — выше лимит потоков и лучшее распределение нагрузки."
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        minLines = 2,
                        maxLines = if (isRemoteActionRunning) Int.MAX_VALUE else 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.padding(bottom = 4.dp)
                    )

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        OutlinedButton(
                            onClick = { pasteHashesFromClipboard() },
                            modifier = Modifier.weight(1f).heightIn(min = 44.dp),
                            shape = RoundedCornerShape(14.dp),
                            enabled = !isChecking && !isRemoteActionRunning && !isRestoreRunning,
                            contentPadding = PaddingValues(horizontal = 8.dp, vertical = 7.dp),
                        ) {
                            Icon(Icons.Default.ContentPaste, contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(5.dp))
                            FlexibleButtonText("Вставить", fontWeight = FontWeight.SemiBold)
                        }
                        OutlinedButton(
                            onClick = { copyVkHashesToClipboard(context, "ВК-хеши TARVIS", copiedHashesText) },
                            modifier = Modifier.weight(1f).heightIn(min = 44.dp),
                            shape = RoundedCornerShape(14.dp),
                            enabled = copiedHashesText.isNotBlank(),
                            contentPadding = PaddingValues(horizontal = 8.dp, vertical = 7.dp),
                        ) {
                            Icon(Icons.Default.ContentCopy, contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(5.dp))
                            FlexibleButtonText("Копировать", fontWeight = FontWeight.SemiBold)
                        }
                    }

                listOf(
                    Triple("ВК-хеш 1", h1) { v: String -> h1 = v },
                    Triple("ВК-хеш 2", h2) { v: String -> h2 = v },
                    Triple("ВК-хеш 3", h3) { v: String -> h3 = v },
                    Triple("ВК-хеш 4", h4) { v: String -> h4 = v }
                ).forEachIndexed { idx, (label, value, onChange) ->
                    val slot = idx + 1
                    val cleanedValue = stripVkUrlStatic(value)
                    HashInputField(
                        slot = slot,
                        label = label,
                        value = value,
                        onValueChange = { raw ->
                            val cleaned = raw.filter { c -> c != ' ' && c != '\n' }
                            onChange(stripVkUrlStatic(cleaned))
                        },
                        result = checkResults[slot],
                        onInfoClick = { detailSlot = slot },
                        canCopy = cleanedValue.isNotBlank(),
                        onCopyClick = { copyVkHashesToClipboard(context, "ВК-хеш $slot", cleanedValue) },
                        canClear = value.isNotBlank(),
                        onClearClick = {
                            onChange("")
                            checkResults = checkResults - slot
                        }
                    )
                }

                val showManagedStatus = shouldShowManagedHashStatusCard(
                    continuationAvailable = remoteContinuation.available,
                    lifecycle = remoteAccessLifecycle,
                )
                if (
                    accountAcquisition ||
                    restoreCapability.exchange.actionAvailable ||
                    remoteContinuation.available ||
                    showManagedStatus ||
                    remoteAction != null
                ) {
                    OutlinedButton(
                        onClick = { showAcquisitionDialog = true },
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                        shape = RoundedCornerShape(16.dp),
                        enabled = !isChecking,
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                    ) {
                        if (isRemoteActionRunning || isRestoreRunning) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(18.dp),
                                strokeWidth = 2.dp,
                                color = MaterialTheme.colorScheme.primary,
                            )
                        } else {
                            Icon(Icons.Default.Key, contentDescription = null, modifier = Modifier.size(18.dp))
                        }
                        Spacer(Modifier.width(6.dp))
                        FlexibleButtonText(
                            hashAcquisitionButtonLabel(
                                hasCompleteHashes = VkJoinLink.hasCompleteHashSet(currentHashes.joinToString(",")),
                                canRestore = restoreCapability.exchange.actionAvailable,
                                canAcquire = accountAcquisition || remoteContinuation.available,
                                busy = isRemoteActionRunning || isRestoreRunning,
                            ),
                            fontWeight = FontWeight.SemiBold,
                        )
                    }
                }

                dialogHashErrors.firstOrNull()?.let { error ->
                    Text(
                        text = error,
                        color = MaterialTheme.colorScheme.error,
                        style = MaterialTheme.typography.bodySmall
                    )
                }

                Button(
                    onClick = {
                        cancelHashCheck(updateUi = false)
                        onSave(h1, h2, h3, h4)
                    },
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                    shape = RoundedCornerShape(16.dp),
                    enabled = canSaveHashes,
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                    colors = ButtonDefaults.buttonColors(contentColor = MaterialTheme.colorScheme.onPrimary)
                ) {
                    FlexibleButtonText("Сохранить", fontWeight = FontWeight.SemiBold)
                }
                    }
                    SnackbarHost(
                        hostState = snackbarHostState,
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .padding(horizontal = 12.dp, vertical = 10.dp),
                    ) { data ->
                        WdttInlineNotice(data.visuals.message)
                    }
                }
            }
        }
    }

    if (showHashesHelp) {
        VkHashesInstructionDialog(
            remoteAction = remoteAction.takeUnless {
                remoteAccessLifecycle.managed ||
                    remoteContinuation.available ||
                    restoreCapability.exchange.actionAvailable
            },
            profileExchange = restoreCapability.exchange,
            automaticAvailable = remoteContinuation.available,
            accountMode = accountAcquisition,
            onOpenProjectSupport = {
                showHashesHelp = false
                closeDialog()
                onOpenProjectSupport()
            },
            onDismiss = { showHashesHelp = false },
        )
    }
}

@Composable
private fun VkHashesInstructionDialog(
    remoteAction: RemoteUiAction?,
    profileExchange: RemoteProfileExchange,
    automaticAvailable: Boolean,
    accountMode: Boolean,
    onOpenProjectSupport: () -> Unit,
    onDismiss: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    SettingsDialogLayout(
        title = "Как получить ВК-хеши",
        onDismiss = onDismiss,
    ) {
        Surface(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp),
            color = MaterialTheme.colorScheme.secondaryContainer.copy(alpha = 0.55f),
            contentColor = MaterialTheme.colorScheme.onSecondaryContainer
        ) {
            Text(
                "ВК-хеш — часть ссылки-приглашения в звонок. Он используется в обоих режимах: «Анонимно» и «С аккаунтом».",
                modifier = Modifier.padding(14.dp),
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.SemiBold
            )
        }

        Text(
            "Уже добавленные хеши не требуют замены только из-за запрета анонимного входа. Выберите режим в параметрах соединения и нажмите «Проверить» в меню «ВК-хеши». Проверка получает данные подключения и проверяет соединение с сервером звонков ВК. Новые звонки не создаются; передача трафика до вашего сервера проверяется при запуске VPN или прокси.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )

        if (profileExchange.actionAvailable) {
            val label = localizeVkUiText(profileExchange.label.ifBlank { "Данные профиля" })
            Text(
                label,
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.Bold,
            )
            Text(
                localizeVkUiText(profileExchange.helpText.ifBlank {
                    profileExchange.message
                }.ifBlank { "Сервис предлагает данные для этого профиля." }),
                style = MaterialTheme.typography.bodyMedium,
            )
            Text(
                "Откройте меню получения ВК-хешей и выберите «$label».",
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        }

        if (accountMode) {
            Text("С аккаунтом ВК", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
            Text("В меню получения выберите «Открыть аккаунт и хеши». Здесь можно применить сохранённый набор или подтвердить получение новых хешей.",
                style = MaterialTheme.typography.bodyMedium)
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        } else if (automaticAvailable) {
            Text(
                "Получить автоматически",
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.Bold,
            )
            Text(
                "Откройте меню получения ВК-хешей и выберите получение из ВК.",
                style = MaterialTheme.typography.bodyMedium,
            )
            Text(
                VK_HASH_AUTO_HELP_TEXT,
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        }

        Text(
            "Из приложения ВК",
            style = MaterialTheme.typography.titleMedium,
            fontWeight = FontWeight.Bold
        )
        VkHashInstructionStep(1, "Откройте приложение ВК или ВК Звонки.")
        VkHashInstructionStep(2, "Создайте либо откройте групповой звонок.")
        VkHashInstructionStep(3, "Нажмите приглашение участников и выберите «Поделиться ссылкой».")
        VkHashInstructionStep(4, "В системном меню Android выберите TARVIS.")
        VkHashInstructionStep(5, "Приложение извлечёт хэш и добавит его в первое свободное поле активного профиля.")
        VkHashInstructionStep(6, "Для дополнительных хэшей повторите действия с другими звонками. Можно использовать до четырёх хэшей.")

        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)

        Text(
            "Как добавить вручную",
            style = MaterialTheme.typography.titleMedium,
            fontWeight = FontWeight.Bold
        )
        Text(
            "Скопируйте ссылку из ВК Звонков и вставьте её целиком в поле либо нажмите «Вставить».",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Surface(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(14.dp),
            color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.72f)
        ) {
            Column(
                modifier = Modifier.padding(14.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Text(
                    "https://vk.ru/call/join/AbCdEf123456789",
                    style = MaterialTheme.typography.bodySmall,
                    fontWeight = FontWeight.SemiBold
                )
                Text(
                    "Хэш — часть после /join/:",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Text(
                    "AbCdEf123456789",
                    style = MaterialTheme.typography.bodyMedium,
                    fontWeight = FontWeight.Bold,
                    color = MaterialTheme.colorScheme.primary
                )
            }
        }
        Text(
            "Параметр ?from=share необязателен. Если после хэша есть знак ? или #, он и всё после него в хэш не входят. Поддерживаются ссылки vk.ru и vk.com.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )

        Surface(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp),
            color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.72f),
            contentColor = MaterialTheme.colorScheme.onErrorContainer
        ) {
            Column(
                modifier = Modifier.padding(14.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                Text("Важно", fontWeight = FontWeight.Bold)
                Text(
                    "Не выбирайте «Завершить для всех»: после закрытия комнаты ссылка может перестать работать. Можно просто выйти из звонка — постоянно оставаться в нём не требуется.",
                    style = MaterialTheme.typography.bodyMedium
                )
            }
        }

        if (remoteAction != null) {
            RemoteActionCard(
                action = remoteAction,
                onLinkClick = onOpenProjectSupport,
                onClick = {
                    scope.launch {
                        RemoteUiActionLauncher.open(context, remoteAction)
                    }
                },
            )
        }
    }
}

@Composable
private fun VkHashInstructionStep(number: Int, text: String) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.Top,
        horizontalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        Surface(
            shape = CircleShape,
            color = MaterialTheme.colorScheme.primaryContainer,
            contentColor = MaterialTheme.colorScheme.onPrimaryContainer,
            modifier = Modifier.size(28.dp)
        ) {
            Box(contentAlignment = Alignment.Center) {
                Text(
                    number.toString(),
                    style = MaterialTheme.typography.labelMedium,
                    fontWeight = FontWeight.Bold
                )
            }
        }
        Text(
            text,
            modifier = Modifier.weight(1f).padding(top = 3.dp),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
    }
}

private data class HashCheckResult(
    val hash: String,
    val status: String,
    val message: String,
    val accountMode: Boolean = false,
)

@Composable
internal fun WdttInlineNotice(message: String, modifier: Modifier = Modifier) {
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(28.dp),
        color = MaterialTheme.colorScheme.surfaceContainerHighest,
        contentColor = MaterialTheme.colorScheme.onSurface,
        border = BorderStroke(
            1.dp,
            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f),
        ),
        shadowElevation = 10.dp,
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 18.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            // R.mipmap.ic_launcher resolves to an adaptive-icon XML on Android 8+.
            // Compose painterResource only accepts vector/raster drawables and throws
            // during composition for adaptive icons, which used to close the activity
            // as soon as this notice appeared. Android's ImageView handles every
            // launcher-icon variant selected for the current device.
            AndroidView(
                factory = { viewContext ->
                    android.widget.ImageView(viewContext).apply {
                        scaleType = android.widget.ImageView.ScaleType.FIT_CENTER
                        setImageResource(R.mipmap.ic_launcher)
                        importantForAccessibility = android.view.View.IMPORTANT_FOR_ACCESSIBILITY_NO
                    }
                },
                modifier = Modifier.size(28.dp),
            )
            Text(
                message,
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.Medium,
            )
        }
    }
}

@Composable
private fun HashAcquisitionOptionCard(
    title: String,
    description: String,
    buttonText: String,
    icon: ImageVector,
    busy: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.42f),
        border = BorderStroke(
            1.dp,
            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.55f),
        ),
    ) {
        Column(
            modifier = Modifier.padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Icon(
                    icon,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(20.dp),
                )
                Text(
                    title,
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.SemiBold,
                )
            }
            Text(
                description,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            OutlinedButton(
                onClick = onClick,
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                enabled = enabled,
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
            ) {
                if (busy) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(18.dp),
                        strokeWidth = 2.dp,
                    )
                } else {
                    Icon(icon, contentDescription = null, modifier = Modifier.size(18.dp))
                }
                Spacer(Modifier.width(6.dp))
                FlexibleButtonText(buttonText, fontWeight = FontWeight.SemiBold)
            }
        }
    }
}

@Composable
private fun HashInputField(
    slot: Int,
    label: String,
    value: String,
    onValueChange: (String) -> Unit,
    result: HashCheckResult?,
    onInfoClick: () -> Unit,
    canCopy: Boolean,
    onCopyClick: () -> Unit,
    canClear: Boolean,
    onClearClick: () -> Unit
) {
    val isInvalid = value.isNotBlank() && !VkJoinLink.isValidHash(value)
    val visibleResult = result?.takeIf { it.status != "pending" }
    val statusColor = visibleResult?.let { hashStatusColor(it.status) }
    val borderColor = when {
        isInvalid -> MaterialTheme.colorScheme.error
        statusColor != null -> statusColor
        else -> MaterialTheme.colorScheme.outline.copy(alpha = 0.45f)
    }
    Column(
        modifier = Modifier.fillMaxWidth(),
        verticalArrangement = Arrangement.spacedBy(3.dp)
    ) {
        OutlinedTextField(
            value = value,
            onValueChange = onValueChange,
            label = { Text(label) },
            placeholder = { Text("Ссылка звонка или хеш") },
            singleLine = true,
            isError = isInvalid,
            trailingIcon = {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(2.dp)
            ) {
                if (canClear) {
                    IconButton(
                        onClick = onClearClick,
                        modifier = Modifier.size(34.dp)
                    ) {
                        Icon(
                            Icons.Default.Close,
                            contentDescription = "Очистить ВК-хеш $slot",
                            modifier = Modifier.size(18.dp),
                            tint = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }
                HintIconButton(hint = "Скопировать ВК-хеш $slot",
                    onClick = onCopyClick,
                    enabled = canCopy,
                    modifier = Modifier.size(34.dp)
                ) {
                    Icon(
                        Icons.Default.ContentCopy,
                        contentDescription = "Скопировать ВК-хеш $slot",
                        modifier = Modifier.size(18.dp),
                        tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = if (canCopy) 1f else 0.38f)
                    )
                }
                if (visibleResult != null) {
                    HintIconButton(hint = "Результат проверки ВК-хеша",
                        onClick = onInfoClick,
                        modifier = Modifier.size(34.dp)
                    ) {
                        Surface(
                            shape = CircleShape,
                            color = borderColor.copy(alpha = 0.14f),
                            border = BorderStroke(1.dp, borderColor.copy(alpha = 0.7f)),
                            modifier = Modifier.size(22.dp)
                        ) {
                            Box(contentAlignment = Alignment.Center) {
                                Text(
                                    "?",
                                    color = borderColor,
                                    style = MaterialTheme.typography.labelSmall,
                                    fontWeight = FontWeight.Bold
                                )
                            }
                        }
                    }
                } else {
                    Spacer(Modifier.size(34.dp))
                }
            }
            },
            modifier = Modifier.fillMaxWidth().heightIn(min = 54.dp),
            shape = RoundedCornerShape(14.dp),
            colors = OutlinedTextFieldDefaults.colors(
                focusedBorderColor = borderColor,
                unfocusedBorderColor = borderColor,
                errorBorderColor = MaterialTheme.colorScheme.error,
                focusedLabelColor = MaterialTheme.colorScheme.onSurfaceVariant,
                unfocusedLabelColor = MaterialTheme.colorScheme.onSurfaceVariant,
                errorLabelColor = MaterialTheme.colorScheme.error,
                cursorColor = MaterialTheme.colorScheme.primary
            )
        )
        when {
            isInvalid -> FullWidthFieldMessage(
                text = "Хеш $slot имеет неверный формат",
                color = MaterialTheme.colorScheme.error
            )
        }
    }
}

@Composable
private fun hashStatusColor(status: String): Color {
    return when (status) {
        "ok" -> WDTTColors.connected
        "dead", "blocked", "auth_required" -> MaterialTheme.colorScheme.error
        "full", "captcha", "solving_captcha", "limited", "network", "access_required", "not_checked", "cooldown" -> WDTTColors.warning
        "checking" -> MaterialTheme.colorScheme.primary
        "pending" -> MaterialTheme.colorScheme.outline
        "cancelled" -> MaterialTheme.colorScheme.outline
        else -> MaterialTheme.colorScheme.error
    }
}

private fun hashStatusLabel(status: String): String {
    return when (status) {
        "ok" -> "проверен"
        "dead" -> "недоступен"
        "blocked" -> "вход запрещён"
        "auth_required" -> "нужен вход"
        "access_required" -> "обновить доступ"
        "not_checked" -> "не проверен"
        "cooldown" -> "пауза проверки"
        "full" -> "заполнен"
        "captcha" -> "капча"
        "solving_captcha" -> "решаем капчу"
        "limited" -> "лимит ВК"
        "network" -> "сеть"
        "checking" -> "проверяется"
        "pending" -> "ожидает"
        "cancelled" -> "остановлено"
        else -> "ошибка"
    }
}

private suspend fun emitHashCheckResult(
    slot: Int,
    result: HashCheckResult,
    parsed: MutableMap<Int, HashCheckResult>,
    onUpdate: (Int, HashCheckResult) -> Unit
) {
    parsed[slot] = result
    withContext(Dispatchers.Main) {
        onUpdate(slot, result)
    }
}

private suspend fun solveHashCheckCaptcha(
    context: android.content.Context,
    mode: String,
    redirectUri: String,
    sessionToken: String,
    selectedWebViewManual: Boolean,
    onProgress: suspend (String) -> Unit
): String {
    val normalizedMode = mode.lowercase().trim()
    if (normalizedMode == "manual" || (normalizedMode == "selected" && selectedWebViewManual)) {
        onProgress("Открыта ручная капча ВК")
        return ManlCaptchaWebViewManager.solveCaptchaAsync(context, redirectUri, sessionToken)
    }

    onProgress("Авто капча")
    return CaptchaWebViewManager.solveCaptchaAsync(redirectUri, sessionToken) { step ->
        // Go управляет fresh challenge и fallback-стадиями; здесь решается ровно одна сессия.
        android.util.Log.d("HashCheck", "Captcha step: $step")
    }
}

private suspend fun checkVkHashes(
    context: android.content.Context,
    hashes: List<Pair<Int, String>>,
    profileIndex: Int,
    fingerprint: String,
    clientIds: String,
    customVkCredentialsEnabled: Boolean,
    customVkClientId: String,
    customVkClientSecret: String,
    vkCallsPreflight: Boolean,
    captchaMode: String,
    selectedWebViewManual: Boolean,
    onUpdate: (Int, HashCheckResult) -> Unit
): Map<Int, HashCheckResult> = withContext(Dispatchers.IO) {
    if (hashes.isEmpty()) return@withContext emptyMap()
    val profile = SettingsStore(context).localContinuationProfile(profileIndex)
    if (com.wdtt.plus.vk.VkAuthorizedGateway.enabled(context, profile)) {
        com.wdtt.plus.vk.VkAuthorizedGateway.observeHashSet(profile, hashes.map { it.second })
        val results = linkedMapOf<Int, HashCheckResult>()
        fun renderBatch(batch: org.json.JSONObject) {
            val items = batch.optJSONObject("items") ?: org.json.JSONObject()
            for ((index, pair) in hashes.withIndex()) {
                val (slot, hash) = pair
                val item = items.optJSONObject(com.wdtt.plus.vk.VkAuthorizedProtocol.hashKey(hash))
                val result = if (item != null) {
                    val code = item.optString("code")
                    HashCheckResult(hash, com.wdtt.plus.vk.VkAuthorizedProtocol.previewStatus(code),
                        if (code.isBlank()) "Соединение с сервером звонков ВК проверено. Передача трафика до вашего сервера проверяется при запуске VPN или прокси."
                        else com.wdtt.plus.vk.VkAuthorizedProtocol.message(code), accountMode = true)
                } else HashCheckResult(hash,
                    if (batch.optBoolean("running") && batch.optInt("current") == index + 1) "checking" else "pending",
                    "Ожидает проверки", accountMode = true)
                results[slot] = result; onUpdate(slot, result)
            }
        }
        val response = com.wdtt.plus.vk.VkAuthorizedGateway.request(context, profile, "check_batch",
            org.json.JSONObject().put("hashes", org.json.JSONArray(hashes.map { it.second })), onProgress = ::renderBatch)
        withContext(Dispatchers.Main) {
            if (response.optString("code").isNotBlank()) {
                val code = response.getString("code")
                for ((slot, hash) in hashes) {
                    val result = HashCheckResult(hash, com.wdtt.plus.vk.VkAuthorizedProtocol.previewStatus(code), com.wdtt.plus.vk.VkAuthorizedProtocol.message(code), accountMode = true)
                    results[slot] = result; onUpdate(slot, result)
                }
            } else renderBatch(response)
        }
        return@withContext results
    }

    if (customVkCredentialsEnabled && (!isValidVkClientId(customVkClientId) || customVkClientSecret.isBlank())) {
        error("Заполните Client ID и Client secret в настройках собственных резервных реквизитов")
    }
    val checkPermit = com.wdtt.plus.HashCheckGate.acquire(context)
    try {
    val checkSettings = SettingsStore(context).tunnelProfileSnapshot(profileIndex)
    val binaryPath = context.applicationInfo.nativeLibraryDir + "/libclient.so"
    val command = mutableListOf(
        binaryPath,
        "-check-hashes",
        "-startup-config-stdin=true",
        "-captcha-mode",
        captchaMode,
        "-vkcalls-preflight=$vkCallsPreflight",
        "-device-id",
        SettingsStore(context).getOrCreateTunnelDeviceId()
    )
    command += listOf("-turn-stream-first=${checkSettings.rtNetwork}", "-turn-sni", checkSettings.rtTurnSni)
    if (fingerprint.isNotBlank()) {
        command += listOf("-fingerprint", fingerprint)
    }
    if (clientIds.isNotBlank()) {
        command += listOf("-client-ids", clientIds)
    }

    val process = ProcessBuilder(command)
        .redirectErrorStream(true)
        .apply {
            environment()["LD_LIBRARY_PATH"] = context.applicationInfo.nativeLibraryDir
            environment().remove("WDTT_CUSTOM_VK_CLIENT_ID")
            environment().remove("WDTT_CUSTOM_VK_CLIENT_SECRET")
        }
        .start()

    val startupLine = nativeClientStartupConfigLine(
        NativeClientStartupSecrets(
            vkHashes = hashes.joinToString(",") { it.second },
            customVkClientId = if (customVkCredentialsEnabled) customVkClientId else "",
            customVkClientSecret = if (customVkCredentialsEnabled) customVkClientSecret else "",
        )
    )
    process.outputStream.write("$startupLine\n".toByteArray(Charsets.UTF_8))
    process.outputStream.flush()

    val byOrder = hashes.mapIndexed { order, pair -> order + 1 to pair }.toMap()
    val parsed = mutableMapOf<Int, HashCheckResult>()
    val startedAutoWebView = !TunnelManager.running.value
    val timedOut = AtomicBoolean(false)
    var currentSlot: Int? = null
    val timeoutMs = (hashes.size * 120_000L).coerceAtLeast(120_000L)
    val cleanedUp = AtomicBoolean(false)

    fun cleanupCheckProcess() {
        if (!cleanedUp.compareAndSet(false, true)) return
        if (process.isAlive) {
            process.destroy()
            val until = android.os.SystemClock.elapsedRealtime() + 1_500
            while (process.isAlive && android.os.SystemClock.elapsedRealtime() < until) Thread.sleep(50)
            if (process.isAlive) process.destroyForcibly()
        }
        ManlCaptchaWebViewManager.cancelCaptcha()
        if (startedAutoWebView && !TunnelManager.running.value) {
            CaptchaWebViewManager.onTunnelStop()
        }
    }

    if (startedAutoWebView) {
        CaptchaWebViewManager.onTunnelStart(context.applicationContext)
    }

    val ownerJob = kotlinx.coroutines.currentCoroutineContext()[Job]
    // readLine is blocking: a completion callback alone cannot stop it during
    // cancellation. This watcher closes the process while the job is cancelling.
    val cancellationWatcher = Thread {
        try {
            while (process.isAlive) {
                if (ownerJob?.isActive == false) { cleanupCheckProcess(); break }
                Thread.sleep(100)
            }
        } catch (_: InterruptedException) { }
    }.apply { isDaemon = true; start() }

    val killerThread = Thread {
        try {
            Thread.sleep(timeoutMs)
            if (process.isAlive) {
                timedOut.set(true)
                process.destroyForcibly()
            }
        } catch (_: InterruptedException) {
        }
    }.apply {
        isDaemon = true
        start()
    }

    try {
        val writer = process.outputStream.bufferedWriter(Charsets.UTF_8)
        val reader = process.inputStream.bufferedReader()

        readLoop@ while (true) {
            val line = reader.readLine() ?: break
            when {
                line.startsWith("HASH_CHECK_START|") -> {
                    val parts = line.split("|", limit = 3)
                    val order = parts.getOrNull(1)?.toIntOrNull() ?: continue@readLoop
                    val original = byOrder[order] ?: continue@readLoop
                    currentSlot = original.first
                    emitHashCheckResult(
                        original.first,
                        HashCheckResult(
                            hash = original.second,
                            status = "checking",
                            message = "Проверяется ВК-хеш ${original.first}"
                        ),
                        parsed,
                        onUpdate
                    )
                }
                line.startsWith("CAPTCHA_SOLVE|") -> {
                    val payload = line.substringAfter("CAPTCHA_SOLVE|")
                    val parts = payload.split("|", limit = 4)
                    val slot = currentSlot
                    val requestId = if (parts.size == 4) parts[0] else ""
                    val mode = if (parts.size == 4) parts[1] else parts.getOrNull(0)
                    val redirectUri = if (parts.size == 4) parts[2] else parts.getOrNull(1)
                    val sessionToken = if (parts.size == 4) parts[3] else parts.getOrNull(2)
                    if (mode != null && redirectUri != null && sessionToken != null && slot != null) {
                        val currentHash = parsed[slot]?.hash ?: hashes.firstOrNull { it.first == slot }?.second ?: ""
                        emitHashCheckResult(
                            slot,
                            HashCheckResult(
                                hash = currentHash,
                                status = "solving_captcha",
                                message = "ВК запросил капчу, решаем..."
                            ),
                            parsed,
                            onUpdate
                        )
                        val captchaResult = try {
                            solveHashCheckCaptcha(
                                context,
                                mode,
                                redirectUri,
                                sessionToken,
                                selectedWebViewManual
                            ) { progress ->
                                emitHashCheckResult(
                                    slot,
                                    HashCheckResult(hash = currentHash, status = "solving_captcha", message = progress),
                                    parsed,
                                    onUpdate
                                )
                            }
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (error: Exception) {
                            "error:${error.message ?: "captcha failed"}"
                        }
                        val resultPayload = if (requestId.isBlank()) captchaResult else "$requestId|$captchaResult"
                        writer.write("CAPTCHA_RESULT|$resultPayload\n")
                        writer.flush()
                    } else {
                        val resultPayload = if (requestId.isBlank()) {
                            "error:invalid CAPTCHA_SOLVE format"
                        } else {
                            "$requestId|error:invalid CAPTCHA_SOLVE format"
                        }
                        writer.write("CAPTCHA_RESULT|$resultPayload\n")
                        writer.flush()
                    }
                }
                line.startsWith("HASH_CHECK|") -> {
                    val parts = line.split("|", limit = 5)
                    if (parts.size >= 5) {
                        val order = parts[1].toIntOrNull() ?: continue@readLoop
                        val original = byOrder[order] ?: continue@readLoop
                        currentSlot = null
                        emitHashCheckResult(
                            original.first,
                            HashCheckResult(
                                hash = parts[2],
                                status = parts[3],
                                message = parts[4].ifBlank { hashStatusMessage(parts[3]) }
                            ),
                            parsed,
                            onUpdate
                        )
                    }
                }
            }
        }

        process.waitFor()
    } finally {
        cancellationWatcher.interrupt()
        killerThread.interrupt()
        cleanupCheckProcess()
    }

    hashes.associate { (slot, hash) ->
        val fallbackMessage = if (timedOut.get()) "Проверка не завершилась за отведённое время" else "Нет ответа проверки"
        val fallbackStatus = if (timedOut.get()) "network" else "error"
        slot to (parsed[slot] ?: HashCheckResult(hash = hash, status = fallbackStatus, message = fallbackMessage))
    }
    } finally { checkPermit.close() }
}

private fun hashStatusMessage(status: String): String {
    return when (status) {
        "ok" -> "Соединение с сервером звонков ВК проверено. Передача трафика до вашего сервера проверяется при подключении."
        "dead" -> "ВК не разрешил присоединиться к этому звонку. Повторите позже или выберите другую сохранённую ссылку."
        "blocked" -> "ВК отклонил анонимный вход по этой ссылке"
        "auth_required" -> "ВК отклонил гостевой запрос. В параметрах соединения можно включить авторизованные звонки"
        "full" -> "Звонок существует, но сейчас в нём нет свободных мест"
        "captcha" -> "ВК запросил капчу, но решить её не удалось"
        "limited" -> "ВК временно ограничил запросы"
        "network" -> "Сетевая ошибка при проверке"
        "cancelled" -> "Проверка остановлена"
        else -> "Не удалось проверить хеш"
    }
}

// ═══ Модальное окно секретов ═══
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SecretsDialog(
    settingsStore: SettingsStore,
    title: String = "Секреты",
    passwordLabel: String = "Заданный пароль туннеля",
    passwordPlaceholder: String = "Придумайте надежный пароль",
    allowPortsSelection: Boolean = false,
    initialPassword: String,
    manualPortsEnabled: Boolean,
    initialServerDtlsPort: String,
    initialServerWgPort: String,
    initialLocalPort: String,
    onSaved: (String, String, String) -> Unit,
    onDismiss: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var passwordInput by rememberSaveable { mutableStateOf(initialPassword) }
    var passwordFocused by remember { mutableStateOf(false) }
    var serverDtlsPort by rememberSaveable { mutableStateOf(initialServerDtlsPort.ifBlank { "56000" }) }
    var serverWgPort by rememberSaveable { mutableStateOf(initialServerWgPort.ifBlank { "56001" }) }
    var localPort by rememberSaveable { mutableStateOf(initialLocalPort.ifBlank { "9000" }) }
    var portsEnabled by rememberSaveable { mutableStateOf(manualPortsEnabled) }

    fun normalizePort(value: String, fallback: String): String {
        return value.toIntOrNull()?.takeIf { it in 1..65535 }?.toString() ?: fallback
    }

    BoundedAppDialog(properties = androidx.compose.ui.window.DialogProperties(), onDismissRequest = onDismiss) {
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize().padding(8.dp),
            contentAlignment = Alignment.Center
        ) {
            Surface(
                modifier = Modifier.heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                contentColor = MaterialTheme.colorScheme.onSurface,
                tonalElevation = 8.dp
            ) {
                Column(
                    modifier = Modifier.padding(24.dp).fillMaxWidth().verticalScroll(rememberScrollState())
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(
                                imageVector = Icons.Default.Key,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(24.dp)
                            )
                            Spacer(modifier = Modifier.width(8.dp))
                            Text(title, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
                        }
                        IconButton(onClick = onDismiss) {
                            Icon(imageVector = Icons.Default.Close, contentDescription = "Закрыть")
                        }
                    }

                Spacer(modifier = Modifier.height(16.dp))

                val isPasswordValid = passwordInput.isNotEmpty() && passwordInput.matches(Regex("^[a-zA-Z0-9_.!?:#/-]+$"))

                val passwordInvalid = passwordInput.isNotEmpty() && !isPasswordValid
                Column(
                    modifier = Modifier.fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    OutlinedTextField(
                        value = passwordInput,
                        onValueChange = { passwordInput = it.filter { c -> !c.isWhitespace() } },
                        label = { Text(passwordLabel) },
                        placeholder = { Text(passwordPlaceholder) },
                        singleLine = true,
                        isError = passwordInvalid,
                        visualTransformation = if (passwordFocused) VisualTransformation.None else PasswordVisualTransformation(),
                        modifier = Modifier
                            .fillMaxWidth()
                            .onFocusChanged { passwordFocused = it.isFocused },
                        shape = RoundedCornerShape(16.dp),
                    )
                    if (passwordInvalid) {
                        FullWidthFieldMessage(
                            text = "Разрешены только буквы, цифры и знаки . ! ? : # - _ /",
                            color = MaterialTheme.colorScheme.error
                        )
                    }
                }

                if (allowPortsSelection) {
                    Spacer(modifier = Modifier.height(12.dp))
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .remoteToggleableRow(value = portsEnabled) { portsEnabled = it }
                            .padding(horizontal = 8.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Column(modifier = Modifier.weight(1f).padding(end = 12.dp)) {
                            Text(
                                "Нестандартные порты",
                                style = MaterialTheme.typography.bodyMedium,
                                fontWeight = FontWeight.SemiBold
                            )
                            Text(
                                "Включите, если владелец сервера выдал порты, отличающиеся от стандартных.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                        Switch(
                            checked = portsEnabled,
                            onCheckedChange = null,
                        )
                    }
                }

                if (portsEnabled) {
                    Spacer(modifier = Modifier.height(16.dp))
                    HorizontalDivider()
                    Spacer(modifier = Modifier.height(8.dp))
                    Text("Порты", color = MaterialTheme.colorScheme.primary, fontWeight = FontWeight.SemiBold)
                    Spacer(modifier = Modifier.height(8.dp))
                    OutlinedTextField(
                        value = serverDtlsPort,
                        onValueChange = { serverDtlsPort = it.filter(Char::isDigit).take(5) },
                        label = { Text("Порт сервера DTLS") },
                        placeholder = { Text("56000") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number)
                    )
                    Spacer(modifier = Modifier.height(8.dp))
                    OutlinedTextField(
                        value = serverWgPort,
                        onValueChange = { serverWgPort = it.filter(Char::isDigit).take(5) },
                        label = { Text("Порт сервера WireGuard") },
                        placeholder = { Text("56001") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number)
                    )
                    Spacer(modifier = Modifier.height(8.dp))
                    OutlinedTextField(
                        value = localPort,
                        onValueChange = { localPort = it.filter(Char::isDigit).take(5) },
                        label = { Text("Локальный порт VPN") },
                        placeholder = { Text("9000") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number)
                    )
                }

                Spacer(modifier = Modifier.height(20.dp))

                    Button(
                        onClick = {
                            val finalDtls = normalizePort(serverDtlsPort, "56000")
                            val finalWg = normalizePort(serverWgPort, "56001")
                            val finalLocal = normalizePort(localPort, "9000")
                            scope.launch {
                                settingsStore.saveConnectionPassword(passwordInput)
                                if (allowPortsSelection) {
                                    settingsStore.saveManualPortsEnabled(portsEnabled)
                                }
                                settingsStore.savePorts(finalDtls.toInt(), finalWg.toInt(), finalLocal.toInt())
                                onSaved(finalDtls, finalWg, finalLocal)
                                onDismiss()
                            }
                        },
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                        shape = RoundedCornerShape(16.dp),
                        enabled = isPasswordValid,
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                        colors = ButtonDefaults.buttonColors(contentColor = MaterialTheme.colorScheme.onPrimary)
                    ) {
                        FlexibleButtonText("Сохранить", fontWeight = FontWeight.SemiBold)
                    }
                    Spacer(Modifier.height(4.dp))
                }
            }
        }
    }
}

// extension
private fun androidx.compose.ui.graphics.Color.luminance(): Float {
    val r = red
    val g = green
    val b = blue
    return 0.2126f * r + 0.7152f * g + 0.0722f * b
}
