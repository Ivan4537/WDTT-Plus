package com.wdtt.plus.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.ViewTreeObserver
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.HelpOutline
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.ChevronLeft
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.CloudUpload
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.ContentCopy
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.Key
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import com.wdtt.plus.TunnelService
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.jcraft.jsch.ChannelExec
import com.jcraft.jsch.ChannelSftp
import com.jcraft.jsch.Session
import com.wdtt.plus.DeployManager
import com.wdtt.plus.BuildConfig
import com.wdtt.plus.DeviceCheckItem
import com.wdtt.plus.DeviceCheckSeverity
import com.wdtt.plus.DeviceCompatibilityReport
import com.wdtt.plus.ServerAdminClient
import com.wdtt.plus.buildSshExecStdinPlan
import com.wdtt.plus.buildAdminRootStdinExecPlan
import com.wdtt.plus.friendlyAdminSudoError
import com.wdtt.plus.ServerAdminProfileInfo
import com.wdtt.plus.ServerAdminTarget
import com.wdtt.plus.ServerBackupManagerInfo
import com.wdtt.plus.ServerStoredBackupDocument
import com.wdtt.plus.ServerStoredBackupInfo
import com.wdtt.plus.ServerConnectionAccess
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.SshCredentials
import com.wdtt.plus.SshRoutePolicy
import com.wdtt.plus.TunnelManager
import com.wdtt.plus.VPN_DNS_PROFILE_ID
import com.wdtt.plus.WDTTColors
import com.wdtt.plus.WdttTransferCodec
import com.wdtt.plus.decodeStoredCustomVpnDnsServers
import com.wdtt.plus.hasMeaningfulAdminProfileFields
import com.wdtt.plus.hasManagedServerCredentials
import com.wdtt.plus.latestServerMigrationLevel
import com.wdtt.plus.createSshSession
import com.wdtt.plus.capitalizeUserSentence
import com.wdtt.plus.normalizeSshPrivateKey
import com.wdtt.plus.normalizeVpnDnsSelectionId
import com.wdtt.plus.sshPrivateKeyIssue
import com.wdtt.plus.sshCredentialsForMode
import com.wdtt.plus.vpnProfileRestorableName
import com.wdtt.plus.vpnProfileDisplayName
import com.wdtt.plus.vpnProfileTransferName
import kotlinx.coroutines.asContextElement
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.Job
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.launch
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.security.SecureRandom
import java.text.SimpleDateFormat
import java.time.Instant
import java.time.LocalDateTime
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Base64
import java.util.Date
import java.util.Locale
import org.json.JSONArray
import org.json.JSONObject

private const val CMD_TIMEOUT = 900000L // 15 minutes
private const val DEPLOY_READY_HOLD_MS = 800L
internal const val DANGEROUS_SERVER_HOLD_MS = 3_000L
private const val TUN_STATE_POLL_INTERVAL_MS = 10_000L
private const val SERVER_BACKUP_FORMAT_VERSION = 4
private const val MAX_SERVER_BACKUP_FILE_CHARS = 16_000_000
private const val MAX_SERVER_DATABASE_CHARS = 5_000_000
private const val MAX_SERVER_WG_KEYS_CHARS = 4_096
private const val MAX_SERVER_OUTBOUND_PROFILE_CHARS = 2_000_000
internal const val THREEPROXY_VERSION = "0.9.7"
private const val THREEPROXY_SOURCE_SHA256 =
    "efe862ef8b7c0ddf7b1c45d6b5d72f0b7cd0a3c54447419c7f1bd2239a06fc30"
private const val THREEPROXY_SOURCE_URL =
    "https://github.com/3proxy/3proxy/archive/refs/tags/$THREEPROXY_VERSION.tar.gz"

internal enum class DeployMode {
    FreshInstall,
    PreserveData,
    ResetAll
}

internal enum class ServerUninstallMode {
    PreserveData,
    RemoveAll
}

internal data class DangerousServerHoldState(
    val startedAtElapsedMs: Long? = null,
    val completedForCurrentPress: Boolean = false
)

internal data class DangerousServerHoldUpdate(
    val state: DangerousServerHoldState,
    val remainingMs: Long,
    val confirmed: Boolean
)

internal fun advanceDangerousServerHold(
    current: DangerousServerHoldState,
    pressed: Boolean,
    safetyReady: Boolean,
    nowElapsedMs: Long,
    durationMs: Long = DANGEROUS_SERVER_HOLD_MS
): DangerousServerHoldUpdate {
    val safeDurationMs = durationMs.coerceAtLeast(1L)
    if (!pressed || !safetyReady) {
        return DangerousServerHoldUpdate(
            state = DangerousServerHoldState(),
            remainingMs = safeDurationMs,
            confirmed = false
        )
    }
    if (current.completedForCurrentPress) {
        return DangerousServerHoldUpdate(current, remainingMs = 0L, confirmed = false)
    }

    val startedAt = current.startedAtElapsedMs ?: nowElapsedMs
    val elapsedMs = (nowElapsedMs - startedAt).coerceAtLeast(0L)
    val remainingMs = (safeDurationMs - elapsedMs).coerceAtLeast(0L)
    val completed = remainingMs == 0L
    return DangerousServerHoldUpdate(
        state = DangerousServerHoldState(
            startedAtElapsedMs = startedAt,
            completedForCurrentPress = completed
        ),
        remainingMs = remainingMs,
        confirmed = completed
    )
}

internal fun hasUnsavedServerBackupSettings(
    savedEnabled: Boolean?,
    savedIntervalHours: Int?,
    savedRetentionCount: Int?,
    enabledInput: Boolean,
    intervalInput: String,
    retentionInput: String
): Boolean {
    if (savedEnabled == null || savedIntervalHours == null || savedRetentionCount == null) return false
    return enabledInput != savedEnabled ||
        intervalInput.toIntOrNull() != savedIntervalHours ||
        retentionInput.toIntOrNull() != savedRetentionCount
}

internal fun serverBackupSettingsAreValid(intervalInput: String, retentionInput: String): Boolean {
    val intervalHours = intervalInput.toIntOrNull()
    val retentionCount = retentionInput.toIntOrNull()
    return intervalHours != null && intervalHours in 6..168 &&
        retentionCount != null && retentionCount in 2..90
}

internal fun restoreSectionScrollTarget(
    currentScroll: Int,
    titleTopInWindow: Float,
    viewportTopInWindow: Float,
    revealOffsetPx: Float,
    maxScroll: Int
): Int = (
    currentScroll + titleTopInWindow - viewportTopInWindow - revealOffsetPx
).toInt().coerceIn(0, maxScroll.coerceAtLeast(0))

internal enum class ServerImportMode {
    Replace,
    Merge
}

internal enum class OutboundDialog {
    LocalProxy,
    ExternalProxy,
    TunInterface,
    WireGuardVps,
    FreeWarp,
    ImportedWireGuard,
    Diagnostics
}

private enum class OwnerProfileSource {
    Server,
    LocalOnly
}

internal fun sshAuthenticationIssueForMode(
    mode: String,
    password: String,
    privateKey: String,
    passwordLabel: String = "SSH-пароль",
    privateKeyLabel: String = "приватный SSH-ключ"
): String? {
    return if (mode == "key") {
        when {
            privateKey.isBlank() -> "Выбран вход по SSH-ключу — добавьте $privateKeyLabel."
            else -> sshPrivateKeyIssue(privateKey)
        }
    } else {
        if (password.isBlank()) "Укажите $passwordLabel." else null
    }
}

internal fun primaryServerSshAccessIssue(
    host: String,
    hostValid: Boolean,
    mode: String,
    password: String,
    privateKey: String,
    sshPort: Int
): String? {
    if (host.isBlank()) return "Укажите IP-адрес или домен сервера в настройках SSH."
    if (!hostValid) return "Проверьте IP-адрес или домен сервера в настройках SSH."
    sshAuthenticationIssueForMode(
        mode = mode,
        password = password,
        privateKey = privateKey,
        passwordLabel = "SSH-пароль",
        privateKeyLabel = "приватный SSH-ключ"
    )?.let { return it }
    if (sshPort !in 1..65535) return "Откройте настройки SSH и укажите корректный SSH-порт от 1 до 65535."
    return null
}

internal fun shouldAutoRefreshOutboundState(
    expanded: Boolean,
    outboundBusy: Boolean,
    snapshotBusy: Boolean,
    hostValid: Boolean,
    hasSshAuthentication: Boolean,
    targetKey: String,
    checkedTargetKey: String
): Boolean = expanded &&
    !outboundBusy &&
    !snapshotBusy &&
    hostValid &&
    hasSshAuthentication &&
    checkedTargetKey != targetKey

internal fun shouldPollTunOutboundState(
    visible: Boolean,
    expanded: Boolean,
    dialog: OutboundDialog?,
    mode: String?,
    hasSshAuthentication: Boolean,
): Boolean = hasSshAuthentication && (
    dialog == OutboundDialog.TunInterface ||
        (visible && expanded && mode == "tun_interface")
    )

private enum class ProxyKind(val label: String, val protocol: String) {
    Socks5("SOCKS5", "socks5"),
    Http("HTTP", "http")
}

internal fun localProxyCredentialsIssue(login: String, password: String): String? = when {
    login.isBlank() -> "Укажите логин прокси."
    !login.matches(Regex("^[A-Za-z0-9._@+-]{1,40}$")) ->
        "В логине допустимы латинские буквы, цифры и знаки . _ @ + -"
    password.length !in 8..80 -> "Пароль должен содержать от 8 до 80 символов."
    !password.matches(Regex("^[A-Za-z0-9._~!@%+?,=-]{8,80}$")) ->
        "В пароле допустимы латинские буквы, цифры и знаки . _ ~ ! @ % + ? , = -"
    else -> null
}

internal fun externalProxyCredentialsIssue(login: String, password: String): String? = when {
    login.isBlank() && password.isNotBlank() -> "Для пароля внешнего прокси укажите логин."
    login.isNotBlank() && password.isBlank() -> "Для указанного логина внешнего прокси введите пароль."
    login.length > 80 -> "Логин внешнего прокси не должен быть длиннее 80 символов."
    password.length > 120 -> "Пароль внешнего прокси не должен быть длиннее 120 символов."
    ':' in login -> "Логин внешнего прокси не должен содержать двоеточие."
    login.any(Char::isISOControl) || password.any(Char::isISOControl) ->
        "Логин и пароль внешнего прокси содержат недопустимые символы."
    else -> null
}

internal fun tunInterfaceNameIssue(value: String): String? {
    val name = value.trim()
    return when {
        name.isBlank() -> "Укажите имя TUN-интерфейса."
        name.length > 15 -> "Имя сетевого интерфейса не должно быть длиннее 15 символов."
        !name.matches(Regex("^[A-Za-z0-9][A-Za-z0-9_.:-]*$")) ->
            "Имя интерфейса должно начинаться с латинской буквы или цифры; далее допустимы знаки . _ : -"
        name in setOf("lo", "wdtt0", "wg-wdtt-exit") ->
            "Интерфейс $name зарезервирован и не может быть выбран как внешний TUN."
        else -> null
    }
}

internal data class TunInterfaceCandidate(
    val name: String,
    val isUp: Boolean
)

internal fun tunInterfaceSelectionIssue(
    value: String,
    candidates: List<TunInterfaceCandidate>
): String? {
    val nameIssue = tunInterfaceNameIssue(value)
    if (nameIssue != null) return nameIssue
    return candidates.firstOrNull { it.name == value.trim() && !it.isUp }
        ?.let { "Интерфейс ${it.name} найден, но остановлен. Сначала запустите создающую его службу." }
}

internal fun escapeRedsocksQuotedValue(value: String): String =
    value.replace("\\", "\\\\").replace("\"", "\\\"")

private data class OutboundSshTarget(
    val host: String,
    val user: String,
    val pass: String,
    val privateKey: String,
    val keyPassphrase: String,
    val allowPasswordAuthentication: Boolean,
    val port: Int,
    val mainPassword: String,
) {
    val credentials: SshCredentials
        get() = SshCredentials(pass, privateKey, keyPassphrase, allowPasswordAuthentication)

    val adminTarget: ServerAdminTarget
        get() = ServerAdminTarget(
            host = host,
            user = user,
            sshPassword = pass,
            sshPort = port,
            mainPassword = mainPassword,
            sshPrivateKey = privateKey,
            sshKeyPassphrase = keyPassphrase,
            allowPasswordAuthentication = allowPasswordAuthentication,
        )
}

internal data class ServerBackup(
    val passwordsJson: String,
    val wgKeysDat: String?,
    val createdAt: String,
    val sourceHost: String,
    val passwordCount: Int,
    val deviceCount: Int,
    val mainPassword: String,
    val adminId: String,
    val botToken: String,
    val dns: String,
    val formatVersion: Int = SERVER_BACKUP_FORMAT_VERSION,
    val integrityVerified: Boolean = true,
    val ownerProfileFromApp: Boolean = false,
    val passwordProtected: Boolean = false,
    val outboundProfileEnv: String? = null,
    val backupPolicyJson: String? = null,
    val serverManagedSnapshot: Boolean = false
) {
    val hasWgKeys: Boolean
        get() = !wgKeysDat.isNullOrBlank()
}

internal data class PreparedServerBackupDatabase(
    val json: String,
    val ownerProfileFromApp: Boolean
)

private data class ServerImportPlan(
    val backup: ServerBackup,
    val mode: ServerImportMode
)

internal data class ExistingServerConnection(
    val host: String,
    val password: String,
    val ports: Triple<Int, Int, Int>,
    val adminId: String,
    val botToken: String,
    val dns1: String,
    val dns2: String,
    val adminProfile: ServerAdminProfileInfo
)

private data class PendingExistingConnectionApply(
    val connection: ExistingServerConnection,
    val profileIndex: Int,
    val target: OutboundSshTarget,
    val accessKey: String,
    val localProfile: ServerAdminProfileInfo,
    val serverProfile: ServerAdminProfileInfo,
    val diffLines: List<String>
)

private data class DeployServerComparison(
    val overwriteLines: List<String> = emptyList(),
    val notes: List<String> = emptyList(),
    val checkError: String? = null
)

internal data class DeployRequest(
    val host: String,
    val user: String,
    val pass: String,
    val privateKey: String,
    val keyPassphrase: String,
    val allowPasswordAuthentication: Boolean,
    val sshPort: Int,
    val mainPass: String,
    val adminId: String,
    val botToken: String,
    val dtlsPort: Int,
    val wgPort: Int,
    val localPort: Int,
    val dns1: String,
    val dns2: String,
    val disableBot: Boolean = false
)

private data class ExistingInstallInfo(
    val serviceExists: Boolean,
    val binaryExists: Boolean,
    val configDirExists: Boolean,
    val accessDbExists: Boolean,
    val wgKeysExist: Boolean,
    val active: Boolean,
    val installationTraceExists: Boolean = configDirExists,
    val alternateServiceExists: Boolean = false,
    val interfaceExists: Boolean = false,
    val installerStateExists: Boolean = false,
    val runtimeSocketExists: Boolean = false,
    val sysctlExists: Boolean = false,
    val standaloneManaged: Boolean = false,
    val androidDeployManaged: Boolean = false,
    val legacyAndroidDeployCandidate: Boolean = false,
    val preservedAndroidData: Boolean = false,
    val incompleteAndroidDeployCandidate: Boolean = false,
    val updateRollbackState: ServerUpdateRollbackState = ServerUpdateRollbackState.None,
    val checkError: String? = null,
    val comparison: DeployServerComparison? = null
) {
    val hasInstalledServer: Boolean
        get() = serviceExists && binaryExists && accessDbExists && wgKeysExist

    val hasAnyTrace: Boolean
        get() = serviceExists || binaryExists || installationTraceExists || accessDbExists || wgKeysExist || active ||
            alternateServiceExists || interfaceExists || runtimeSocketExists
}

internal data class ServerUpdateRollbackMarkers(
    val hadConfig: Boolean,
    val hadBinary: Boolean,
    val hadService: Boolean,
    val wasActive: Boolean,
    val wasEnabled: Boolean,
)

internal sealed class ServerUpdateRollbackState {
    data object None : ServerUpdateRollbackState()
    data object PreparationIncomplete : ServerUpdateRollbackState()
    data object Committed : ServerUpdateRollbackState()
    data class PreparedValid(val markers: ServerUpdateRollbackMarkers) : ServerUpdateRollbackState()
    data class PreparedCorrupted(val diagnostic: String) : ServerUpdateRollbackState()
    data class UnknownState(val diagnostic: String) : ServerUpdateRollbackState()
}

internal fun parseServerUpdateRollbackState(output: String): ServerUpdateRollbackState {
    fun flag(name: String): Boolean = markerValue(output, name) == "1"
    val diagnostic = markerValue(output, "WDTT_UPDATE_BACKUP_DIAGNOSTIC")
        ?.replace('_', ' ')
        ?.take(160)
        .orEmpty()
    return when (markerValue(output, "WDTT_UPDATE_BACKUP_STATUS")) {
        "none" -> ServerUpdateRollbackState.None
        "preparation_incomplete" -> ServerUpdateRollbackState.PreparationIncomplete
        "committed_valid" -> ServerUpdateRollbackState.Committed
        "prepared_valid" -> ServerUpdateRollbackState.PreparedValid(
            ServerUpdateRollbackMarkers(
                hadConfig = flag("WDTT_UPDATE_BACKUP_HAD_CONFIG"),
                hadBinary = flag("WDTT_UPDATE_BACKUP_HAD_BINARY"),
                hadService = flag("WDTT_UPDATE_BACKUP_HAD_SERVICE"),
                wasActive = flag("WDTT_UPDATE_BACKUP_WAS_ACTIVE"),
                wasEnabled = flag("WDTT_UPDATE_BACKUP_WAS_ENABLED"),
            ),
        )
        "prepared_corrupted" -> ServerUpdateRollbackState.PreparedCorrupted(
            diagnostic.ifBlank { "неполная или небезопасная структура копии" },
        )
        else -> ServerUpdateRollbackState.UnknownState(
            diagnostic.ifBlank { "неизвестное состояние страховочной копии" },
        )
    }
}

internal enum class DeploymentOwnership {
    NoInstall,
    StandaloneInstaller,
    AndroidDeploy,
    LegacyAndroidDeploy,
    PreservedAndroidData,
    IncompleteAndroidDeploy,
    UnknownExisting
}

internal fun existingInstallOwnershipFromFlags(
    standaloneManaged: Boolean,
    androidDeployManaged: Boolean,
    legacyAndroidDeployCandidate: Boolean,
    preservedAndroidData: Boolean = false,
    incompleteAndroidDeployCandidate: Boolean = false,
): DeploymentOwnership = when {
    standaloneManaged -> DeploymentOwnership.StandaloneInstaller
    androidDeployManaged -> DeploymentOwnership.AndroidDeploy
    legacyAndroidDeployCandidate -> DeploymentOwnership.LegacyAndroidDeploy
    preservedAndroidData -> DeploymentOwnership.PreservedAndroidData
    incompleteAndroidDeployCandidate -> DeploymentOwnership.IncompleteAndroidDeploy
    else -> DeploymentOwnership.UnknownExisting
}

internal fun existingInstallAllowsPreservingUpdate(
    ownership: DeploymentOwnership,
    checkSucceeded: Boolean
): Boolean = checkSucceeded && ownership in setOf(
    DeploymentOwnership.AndroidDeploy,
    DeploymentOwnership.LegacyAndroidDeploy,
    DeploymentOwnership.PreservedAndroidData
)

internal fun existingInstallAllowsReset(
    ownership: DeploymentOwnership,
    checkSucceeded: Boolean
): Boolean = checkSucceeded && ownership in setOf(
    DeploymentOwnership.AndroidDeploy,
    DeploymentOwnership.PreservedAndroidData,
    DeploymentOwnership.IncompleteAndroidDeploy,
)

internal data class OutboundProfileForms(
    val localProxyPort: String,
    val localProxyLogin: String,
    val localProxyPassword: String,
    val externalProxyKindName: String,
    val externalProxyHost: String,
    val externalProxyPort: String,
    val externalProxyLogin: String,
    val externalProxyPassword: String,
    val wireGuardExitHost: String,
    val wireGuardExitSshPort: String,
    val wireGuardExitUser: String,
    val wireGuardExitPassword: String,
    val wireGuardExitPort: String,
    val wireGuardExitDns: String,
    val importedWireGuardConfig: String,
    val tunInterface: String = ""
)

internal data class OutboundServerSnapshot(
    val mode: String,
    val detail: String,
    val updatedAt: String,
    val hasProfile: Boolean,
    val localProxyPresent: Boolean,
    val localProxyActive: Boolean,
    val localProxyPort: String,
    val localProxyLogin: String,
    val localProxyPassword: String,
    val externalProxyPresent: Boolean,
    val externalProxyActive: Boolean,
    val externalProxyKindName: String,
    val externalProxyHost: String,
    val externalProxyPort: String,
    val externalProxyLogin: String,
    val externalProxyPassword: String,
    val externalProxyProfileSaved: Boolean = false,
    val wireGuardPresent: Boolean,
    val wireGuardActive: Boolean,
    val wireGuardExitHost: String,
    val wireGuardExitSshPort: String,
    val wireGuardExitUser: String,
    val wireGuardExitPassword: String,
    val wireGuardExitPort: String,
    val wireGuardExitDns: String,
    val warpPresent: Boolean,
    val warpMtu: String,
    val importedWireGuardConfig: String,
    val checkedAtMillis: Long = System.currentTimeMillis(),
    val externalProxyServiceActive: Boolean = externalProxyActive,
    val externalProxyRouteActive: Boolean = externalProxyActive,
    val wireGuardInterfaceActive: Boolean = wireGuardActive,
    val wireGuardServiceActive: Boolean = wireGuardActive,
    val wireGuardPolicyRuleActive: Boolean = wireGuardActive,
    val wireGuardDefaultRouteActive: Boolean = wireGuardActive,
    val wireGuardNatActive: Boolean = wireGuardActive,
    val wireGuardOwnerMode: String = "",
    val wireGuardConfigOwnerMode: String = "",
    val wireGuardMatchesWarp: Boolean = false,
    val localProxyServiceEnabled: Boolean = localProxyActive,
    val externalProxyServiceEnabled: Boolean = externalProxyServiceActive,
    val wireGuardServiceEnabled: Boolean = wireGuardServiceActive,
    val tunInterface: String = "",
    val tunProfileSaved: Boolean = false,
    val tunPresent: Boolean = false,
    val tunInterfaceActive: Boolean = false,
    val tunServiceActive: Boolean = false,
    val tunServiceEnabled: Boolean = false,
    val tunPolicyRuleActive: Boolean = false,
    val tunDefaultRouteActive: Boolean = false,
    val tunForwardRulesActive: Boolean = false,
    val tunIpForwardActive: Boolean = false,
    val tunFailClosedActive: Boolean = false
) {
    val modeLabel: String
        get() = when (mode) {
            "direct" -> "прямой выход"
            "external_proxy" -> "внешний TCP-прокси"
            "tun_interface" -> "существующий TUN-интерфейс"
            "warp_free" -> "бесплатный WARP"
            "imported_wg" -> "VPN/WireGuard-файл"
            "wireguard_vps" -> "выход через другой сервер"
            else -> mode.ifBlank { "не указан" }
        }

    fun preferredDialog(): OutboundDialog? = when {
        mode == "external_proxy" -> OutboundDialog.ExternalProxy
        mode == "tun_interface" -> OutboundDialog.TunInterface
        mode == "wireguard_vps" -> OutboundDialog.WireGuardVps
        mode == "warp_free" -> OutboundDialog.FreeWarp
        mode == "imported_wg" -> OutboundDialog.ImportedWireGuard
        localProxyPresent -> OutboundDialog.LocalProxy
        else -> null
    }

    val activeRouteLabels: List<String>
        get() = buildList {
            if (externalProxyRouteActive) add("внешний TCP-прокси")
            if (wireGuardRoutingPresent) add("WireGuard-выход")
            if (tunRoutingPresent) add("TUN-интерфейс")
        }

    val externalProxyRoutingPresent: Boolean
        get() = externalProxyServiceActive || externalProxyRouteActive

    val wireGuardRoutingPresent: Boolean
        get() = wireGuardInterfaceActive ||
            wireGuardPolicyRuleActive ||
            wireGuardDefaultRouteActive ||
            wireGuardNatActive

    val wireGuardHealthy: Boolean
        get() = wireGuardActive && wireGuardServiceActive && wireGuardServiceEnabled

    val tunRoutingPresent: Boolean
        get() = tunServiceActive || tunPolicyRuleActive || tunDefaultRouteActive || tunForwardRulesActive

    val tunHealthy: Boolean
        get() = tunPresent && tunInterfaceActive && tunServiceActive && tunServiceEnabled &&
            tunPolicyRuleActive && tunDefaultRouteActive && tunForwardRulesActive && tunIpForwardActive

    val hasRouteConflict: Boolean
        get() = listOf(
            externalProxyRouteActive,
            wireGuardRoutingPresent,
            tunRoutingPresent
        ).count { it } > 1

    val routeConflictMessage: String?
        get() = if (hasRouteConflict) {
            "На сервере одновременно остались несколько маршрутов внешнего выхода TARVIS: ${activeRouteLabels.joinToString(" и ")}. Это может нарушить интернет у клиентов; нажмите «Вернуть прямой выход», затем включите только один режим."
        } else {
            null
        }
}

private data class OutboundProcessSnapshot(
    val snapshot: OutboundServerSnapshot?,
    val lastCheckAttemptAt: Long,
    val lastCheckError: String,
    val attempted: Boolean
)

private object OutboundProcessCache {
    private val values = java.util.concurrent.ConcurrentHashMap<String, OutboundProcessSnapshot>()

    fun get(targetKey: String): OutboundProcessSnapshot? = values[targetKey]

    fun put(targetKey: String, snapshot: OutboundProcessSnapshot) {
        values[targetKey] = snapshot
    }
}

internal enum class OutboundModeVisualState {
    Unknown,
    Off,
    Active,
    Warning,
    Error
}

internal data class OutboundModeIndicator(
    val state: OutboundModeVisualState,
    val text: String
)

private val wireGuardOutboundModes = setOf("wireguard_vps", "warp_free", "imported_wg")

private fun OutboundServerSnapshot.orphanedWireGuardDialog(): OutboundDialog? {
    if (!wireGuardRoutingPresent || mode in wireGuardOutboundModes) return null
    return when {
        wireGuardOwnerMode == "warp_free" -> OutboundDialog.FreeWarp
        wireGuardOwnerMode == "imported_wg" -> OutboundDialog.ImportedWireGuard
        wireGuardOwnerMode == "wireguard_vps" -> OutboundDialog.WireGuardVps
        wireGuardConfigOwnerMode == "warp_free" -> OutboundDialog.FreeWarp
        wireGuardConfigOwnerMode == "imported_wg" -> OutboundDialog.ImportedWireGuard
        wireGuardConfigOwnerMode == "wireguard_vps" -> OutboundDialog.WireGuardVps
        wireGuardMatchesWarp -> OutboundDialog.FreeWarp
        importedWireGuardConfig.isNotBlank() && wireGuardExitHost.isBlank() ->
            OutboundDialog.ImportedWireGuard
        wireGuardExitHost.isNotBlank() -> OutboundDialog.WireGuardVps
        warpPresent -> OutboundDialog.FreeWarp
        else -> null
    }
}

internal fun outboundModeIndicator(
    snapshot: OutboundServerSnapshot?,
    dialog: OutboundDialog
): OutboundModeIndicator {
    if (snapshot == null) {
        return OutboundModeIndicator(OutboundModeVisualState.Unknown, "не проверено")
    }

    if (dialog == OutboundDialog.LocalProxy) {
        return when {
            snapshot.localProxyActive && snapshot.localProxyServiceEnabled ->
                OutboundModeIndicator(OutboundModeVisualState.Active, "запущен")
            snapshot.localProxyActive ->
                OutboundModeIndicator(OutboundModeVisualState.Warning, "без автозапуска")
            snapshot.localProxyPresent -> OutboundModeIndicator(OutboundModeVisualState.Warning, "найден")
            else -> OutboundModeIndicator(OutboundModeVisualState.Off, "выключен")
        }
    }

    if (dialog == OutboundDialog.ExternalProxy) {
        return when {
            snapshot.hasRouteConflict && snapshot.externalProxyRouteActive -> OutboundModeIndicator(OutboundModeVisualState.Error, "конфликт")
            snapshot.mode == "external_proxy" &&
                snapshot.externalProxyActive &&
                snapshot.externalProxyServiceEnabled ->
                OutboundModeIndicator(OutboundModeVisualState.Active, "активен")
            snapshot.mode == "external_proxy" && snapshot.externalProxyActive ->
                OutboundModeIndicator(OutboundModeVisualState.Warning, "без автозапуска")
            snapshot.mode == "external_proxy" && snapshot.externalProxyRoutingPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "запущен частично")
            snapshot.mode == "external_proxy" -> OutboundModeIndicator(OutboundModeVisualState.Error, "не запущен")
            snapshot.externalProxyRoutingPresent -> OutboundModeIndicator(OutboundModeVisualState.Warning, "остались правила")
            snapshot.externalProxyPresent -> OutboundModeIndicator(OutboundModeVisualState.Warning, "настроен")
            snapshot.externalProxyProfileSaved -> OutboundModeIndicator(OutboundModeVisualState.Warning, "поля сохранены")
            else -> OutboundModeIndicator(OutboundModeVisualState.Off, "выключен")
        }
    }

    if (dialog == OutboundDialog.TunInterface) {
        return when {
            snapshot.hasRouteConflict && snapshot.tunRoutingPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "конфликт")
            snapshot.mode == "tun_interface" && snapshot.tunHealthy ->
                OutboundModeIndicator(OutboundModeVisualState.Active, "активен")
            snapshot.mode == "tun_interface" && snapshot.tunRoutingPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "запущен частично")
            snapshot.mode == "tun_interface" && snapshot.tunPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "не запущен")
            snapshot.mode == "tun_interface" ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "не настроен")
            snapshot.tunRoutingPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Warning, "остались правила")
            snapshot.tunPresent -> OutboundModeIndicator(OutboundModeVisualState.Warning, "настроен")
            else -> OutboundModeIndicator(OutboundModeVisualState.Off, "выключен")
        }
    }

    if (dialog == OutboundDialog.FreeWarp) {
        return when {
            snapshot.hasRouteConflict && snapshot.wireGuardRoutingPresent && snapshot.mode == "warp_free" -> OutboundModeIndicator(OutboundModeVisualState.Error, "конфликт")
            snapshot.mode == "warp_free" && snapshot.wireGuardHealthy -> OutboundModeIndicator(OutboundModeVisualState.Active, "активен")
            snapshot.mode == "warp_free" && snapshot.wireGuardActive ->
                OutboundModeIndicator(OutboundModeVisualState.Warning, "без автозапуска")
            snapshot.mode == "warp_free" && snapshot.wireGuardRoutingPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "запущен частично")
            snapshot.orphanedWireGuardDialog() == OutboundDialog.FreeWarp ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "не отключён")
            snapshot.mode == "warp_free" && snapshot.warpPresent -> OutboundModeIndicator(OutboundModeVisualState.Error, "не запущен")
            snapshot.warpPresent -> OutboundModeIndicator(OutboundModeVisualState.Warning, "настроен")
            else -> OutboundModeIndicator(OutboundModeVisualState.Off, "выключен")
        }
    }

    val expectedMode = when (dialog) {
        OutboundDialog.WireGuardVps -> "wireguard_vps"
        OutboundDialog.ImportedWireGuard -> "imported_wg"
        else -> ""
    }
    if (expectedMode.isNotBlank()) {
        return when {
            snapshot.hasRouteConflict && snapshot.wireGuardRoutingPresent -> OutboundModeIndicator(OutboundModeVisualState.Error, "конфликт")
            snapshot.mode == expectedMode && snapshot.wireGuardHealthy -> OutboundModeIndicator(OutboundModeVisualState.Active, "активен")
            snapshot.mode == expectedMode && snapshot.wireGuardActive ->
                OutboundModeIndicator(OutboundModeVisualState.Warning, "без автозапуска")
            snapshot.mode == expectedMode && snapshot.wireGuardRoutingPresent ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "запущен частично")
            snapshot.mode == expectedMode && snapshot.wireGuardPresent -> OutboundModeIndicator(OutboundModeVisualState.Error, "не запущен")
            snapshot.mode == expectedMode -> OutboundModeIndicator(OutboundModeVisualState.Error, "нет конфига")
            snapshot.orphanedWireGuardDialog() == dialog ->
                OutboundModeIndicator(OutboundModeVisualState.Error, "не отключён")
            else -> OutboundModeIndicator(OutboundModeVisualState.Off, "выключен")
        }
    }

    return OutboundModeIndicator(OutboundModeVisualState.Off, "выключен")
}

private fun OutboundServerSnapshot.outboundModeMismatchWarning(): String? = when {
    routeConflictMessage != null -> routeConflictMessage
    mode == "direct" && (externalProxyRoutingPresent || wireGuardRoutingPresent || tunRoutingPresent) ->
        "записан прямой выход, но на сервере остались внешние службы или правила маршрутизации. Нажмите «Вернуть прямой выход» для полной очистки."
    mode == "external_proxy" && externalProxyServiceActive && !externalProxyRouteActive ->
        "служба внешнего TCP-прокси запущена, но правило перенаправления трафика TARVIS отсутствует."
    mode == "external_proxy" && !externalProxyServiceActive && externalProxyRouteActive ->
        "правило внешнего TCP-прокси осталось, но его служба не запущена; TCP-трафик клиентов может не работать."
    mode == "external_proxy" && externalProxyActive && !externalProxyServiceEnabled ->
        "внешний TCP-прокси работает, но его автозапуск выключен; после перезагрузки сервера режим пропадёт."
    mode == "external_proxy" && !externalProxyActive ->
        "режим записан как внешний TCP-прокси, но он запущен не полностью."
    mode in wireGuardOutboundModes && wireGuardActive && !wireGuardServiceActive ->
        "WireGuard-маршрут работает, но постоянная служба не активна; после перезагрузки сервера режим может пропасть."
    mode in wireGuardOutboundModes && wireGuardActive && !wireGuardServiceEnabled ->
        "WireGuard-маршрут работает, но автозапуск службы выключен; после перезагрузки сервера режим пропадёт."
    mode in wireGuardOutboundModes && !wireGuardActive ->
        "режим записан как ${modeLabel}, но не все компоненты WireGuard-маршрута запущены."
    mode == "tun_interface" && tunHealthy.not() ->
        if (tunFailClosedActive) {
            "внешний TUN недоступен; аварийная блокировка защищает трафик TARVIS от прямого выхода."
        } else {
            "режим записан как существующий TUN-интерфейс, но интерфейс, служба или управляемые маршруты запущены не полностью."
        }
    externalProxyRoutingPresent && mode != "external_proxy" ->
        "на сервере остались компоненты внешнего TCP-прокси, хотя записан режим «${modeLabel}»."
    wireGuardRoutingPresent && mode !in wireGuardOutboundModes ->
        "на сервере остались компоненты WireGuard-выхода, хотя записан режим «${modeLabel}»."
    tunRoutingPresent && mode != "tun_interface" ->
        "на сервере остались компоненты выхода через TUN-интерфейс, хотя записан режим «${modeLabel}»."
    else -> null
}

private fun outboundServerShortState(snapshot: OutboundServerSnapshot): String = when {
    snapshot.hasRouteConflict -> "конфликт — ${snapshot.activeRouteLabels.joinToString(" и ")}"
    snapshot.externalProxyActive -> "внешний TCP-прокси"
    snapshot.wireGuardActive -> snapshot.modeLabel.takeIf { snapshot.mode in wireGuardOutboundModes } ?: "WireGuard-выход"
    snapshot.tunHealthy -> "TUN-интерфейс ${snapshot.tunInterface.ifBlank { "не указан" }}"
    snapshot.tunFailClosedActive -> "TUN недоступен, трафик заблокирован"
    snapshot.externalProxyRoutingPresent -> "внешний TCP-прокси запущен частично"
    snapshot.wireGuardRoutingPresent -> "WireGuard-выход запущен частично"
    snapshot.tunRoutingPresent -> "TUN-выход запущен частично"
    snapshot.mode != "direct" -> "${snapshot.modeLabel} не запущен"
    else -> "прямой выход"
}

private fun outboundServerStateHint(snapshot: OutboundServerSnapshot): String {
    val checkedAt = formatOutboundCheckTime(snapshot.checkedAtMillis)
    val modeChangedAt = formatOutboundTimestamp(snapshot.updatedAt)
    val warning = snapshot.routeConflictMessage ?: snapshot.outboundModeMismatchWarning()
    if (warning != null) {
        return buildString {
            append(warning)
            if (checkedAt.isNotBlank()) append(" Проверено: $checkedAt.")
            if (modeChangedAt.isNotBlank()) append(" Режим изменён: $modeChangedAt.")
        }
    }
    return buildString {
        append("Конфликтных режимов не найдено.")
        if (snapshot.localProxyActive) {
            append(" Прокси на этом VPS запущен отдельно и не переключает выход TARVIS-клиентов.")
            if (!snapshot.localProxyServiceEnabled) {
                append(" Его автозапуск выключен.")
            }
        }
        if (checkedAt.isNotBlank()) {
            append(" Проверено: $checkedAt.")
        }
        if (modeChangedAt.isNotBlank()) {
            append(" Режим изменён: $modeChangedAt.")
        }
    }
}

private fun outboundServerStateSummary(snapshot: OutboundServerSnapshot): String {
    val parts = mutableListOf<String>()
    parts += "Состояние выхода TARVIS прочитано с сервера: ${outboundServerShortState(snapshot)}."
    snapshot.routeConflictMessage?.let { parts += it }
    snapshot.outboundModeMismatchWarning()?.takeIf { it != snapshot.routeConflictMessage }?.let { parts += it }
    if (snapshot.localProxyActive) {
        parts += if (snapshot.localProxyServiceEnabled) {
            "Прокси на этом VPS запущен отдельно; он не конфликтует с маршрутизацией выхода TARVIS."
        } else {
            "Прокси на этом VPS работает, но его автозапуск выключен."
        }
    } else if (snapshot.localProxyPresent) {
        parts += "Прокси на этом VPS найден, но служба не запущена."
    }
    formatOutboundCheckTime(snapshot.checkedAtMillis).takeIf { it.isNotBlank() }?.let {
        parts += "Состояние проверено: $it."
    }
    formatOutboundTimestamp(snapshot.updatedAt).takeIf { it.isNotBlank() }?.let {
        parts += "Режим последний раз изменён: $it."
    }
    return parts.joinToString(" ")
}

internal fun canReturnDirect(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot != null && (
        snapshot.mode != "direct" ||
            snapshot.externalProxyRoutingPresent ||
            snapshot.wireGuardRoutingPresent ||
            snapshot.tunRoutingPresent
        )

internal fun canDisableOutboundDialog(
    snapshot: OutboundServerSnapshot?,
    dialog: OutboundDialog
): Boolean {
    if (snapshot == null) return false
    return when (dialog) {
        OutboundDialog.ExternalProxy ->
            snapshot.mode == "external_proxy" || snapshot.externalProxyRoutingPresent
        OutboundDialog.TunInterface ->
            snapshot.mode == "tun_interface" || snapshot.tunRoutingPresent
        OutboundDialog.WireGuardVps ->
            snapshot.mode == "wireguard_vps" ||
                snapshot.orphanedWireGuardDialog() == OutboundDialog.WireGuardVps
        OutboundDialog.FreeWarp ->
            snapshot.mode == "warp_free" ||
                snapshot.orphanedWireGuardDialog() == OutboundDialog.FreeWarp
        OutboundDialog.ImportedWireGuard ->
            snapshot.mode == "imported_wg" ||
                snapshot.orphanedWireGuardDialog() == OutboundDialog.ImportedWireGuard
        else -> false
    }
}

private fun canCheckOutboundDialog(snapshot: OutboundServerSnapshot?, dialog: OutboundDialog): Boolean {
    if (snapshot == null) return false
    return when (dialog) {
        OutboundDialog.WireGuardVps -> snapshot.mode == "wireguard_vps" && snapshot.wireGuardActive
        OutboundDialog.FreeWarp -> snapshot.mode == "warp_free" && snapshot.wireGuardActive
        OutboundDialog.ImportedWireGuard -> snapshot.mode == "imported_wg" && snapshot.wireGuardActive
        OutboundDialog.TunInterface -> snapshot.mode == "tun_interface" && snapshot.tunHealthy
        else -> false
    }
}

private fun canUpdateFreeWarp(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot?.warpPresent == true

private fun canDeleteFreeWarp(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot?.warpPresent == true

private fun canDeleteImportedWireGuard(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot != null && (
        snapshot.mode == "imported_wg" ||
            snapshot.wireGuardConfigOwnerMode == "imported_wg" ||
            snapshot.importedWireGuardConfig.isNotBlank()
        )

private fun canDeleteExternalProxy(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot?.externalProxyPresent == true || snapshot?.externalProxyProfileSaved == true

private fun canDeleteTunInterface(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot?.tunPresent == true || snapshot?.tunProfileSaved == true

private fun canDeleteWireGuardVps(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot != null && (
        snapshot.mode == "wireguard_vps" ||
            snapshot.wireGuardOwnerMode == "wireguard_vps" ||
            snapshot.wireGuardConfigOwnerMode == "wireguard_vps" ||
            snapshot.wireGuardExitHost.isNotBlank()
        )

private fun canStopLocalProxy(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot?.localProxyActive == true

private fun canRemoveLocalProxy(snapshot: OutboundServerSnapshot?): Boolean =
    snapshot?.localProxyPresent == true

private fun outboundDialogServerStateSummary(snapshot: OutboundServerSnapshot, dialog: OutboundDialog): String {
    val indicator = outboundModeIndicator(snapshot, dialog)
    val checkedAt = formatOutboundCheckTime(snapshot.checkedAtMillis)
    val prefix = when (dialog) {
        OutboundDialog.LocalProxy -> "Прокси на этом VPS"
        OutboundDialog.ExternalProxy -> "Внешний TCP-прокси"
        OutboundDialog.TunInterface -> "Существующий TUN-интерфейс"
        OutboundDialog.WireGuardVps -> "Выход через другой сервер"
        OutboundDialog.FreeWarp -> "Бесплатный WARP"
        OutboundDialog.ImportedWireGuard -> "VPN/WireGuard-файл"
        OutboundDialog.Diagnostics -> "Диагностика"
    }
    val parts = mutableListOf("$prefix: ${indicator.text}.")
    when (dialog) {
        OutboundDialog.LocalProxy -> when {
            snapshot.localProxyActive && snapshot.localProxyServiceEnabled ->
                parts += "Служба прокси на сервере запущена и включена в автозапуск."
            snapshot.localProxyActive ->
                parts += "Служба прокси запущена, но её автозапуск выключен."
            snapshot.localProxyPresent -> parts += "Настройки прокси найдены, но служба сейчас не запущена."
            else -> parts += "Настройки прокси на сервере не найдены."
        }
        OutboundDialog.ExternalProxy -> when {
            snapshot.externalProxyActive -> parts += "Маршрутизация обычного TCP-трафика TARVIS через внешний прокси включена."
            snapshot.externalProxyRoutingPresent -> parts +=
                "Служба или правило внешнего прокси запущены не полностью. Нажмите «Отключить» для очистки либо включите режим заново."
            snapshot.externalProxyPresent -> parts += "Настройки внешнего прокси найдены, но маршрутизация сейчас не активна."
            snapshot.externalProxyProfileSaved -> parts +=
                "На сервере сохранены только поля внешнего прокси для повторного включения; его служба и маршрутизация TARVIS не настроены."
            else -> parts += "Внешний TCP-прокси на сервере не настроен."
        }
        OutboundDialog.TunInterface -> when {
            snapshot.mode == "tun_interface" && snapshot.tunHealthy ->
                parts += "Маршрутизация TARVIS через ${snapshot.tunInterface.ifBlank { "выбранный TUN-интерфейс" }} активна."
            snapshot.mode == "tun_interface" && snapshot.tunFailClosedActive -> parts +=
                "Внешний TUN сейчас недоступен. Аварийная блокировка не позволяет трафику TARVIS уйти через прямой выход; восстановите TUN или нажмите «Отключить»."
            snapshot.tunRoutingPresent -> parts +=
                "Служба или правила TUN-выхода запущены не полностью. Нажмите «Отключить» для очистки либо включите режим заново."
            snapshot.tunPresent -> parts +=
                "Настройка TUN-интерфейса сохранена, но маршрутизация сейчас не активна."
            snapshot.tunProfileSaved -> parts +=
                "На сервере сохранено только имя TUN-интерфейса для повторного включения; маршрутизация TARVIS через него не настроена."
            else -> parts += "TUN-интерфейс для выхода TARVIS на сервере не настроен."
        }
        OutboundDialog.WireGuardVps -> when {
            snapshot.mode == "wireguard_vps" && snapshot.wireGuardHealthy -> parts += "WireGuard-выход через другой сервер активен."
            snapshot.mode == "wireguard_vps" && snapshot.wireGuardActive -> parts +=
                "Маршрут через другой сервер работает, но постоянная служба не активна."
            snapshot.mode == "wireguard_vps" && snapshot.wireGuardRoutingPresent -> parts +=
                "WireGuard-выход через другой сервер запущен не полностью."
            snapshot.mode == "wireguard_vps" && snapshot.wireGuardPresent -> parts += "Конфиг выхода через другой сервер найден, но WireGuard сейчас не запущен."
            snapshot.wireGuardExitHost.isNotBlank() || snapshot.wireGuardExitPort.isNotBlank() -> parts += "Сохранённые поля второго сервера найдены; нажмите «Настроить выход», чтобы включить режим."
            else -> parts += "Настройки выхода через другой сервер на сервере не найдены."
        }
        OutboundDialog.FreeWarp -> when {
            snapshot.mode == "warp_free" && snapshot.wireGuardHealthy -> parts += "WARP активен; можно выполнить глубокую проверку Cloudflare."
            snapshot.mode == "warp_free" && snapshot.wireGuardActive -> parts +=
                "WARP-маршрут работает, но постоянная служба не активна."
            snapshot.mode == "warp_free" && snapshot.wireGuardRoutingPresent -> parts +=
                "WARP запущен не полностью. Нажмите «Отключить» для очистки либо выполните восстановление."
            snapshot.orphanedWireGuardDialog() == OutboundDialog.FreeWarp -> parts += "После неудачного включения WARP его общий WireGuard-интерфейс остался запущен. Нажмите «Отключить», чтобы принудительно вернуть прямой выход; регистрация WARP сохранится."
            snapshot.warpPresent -> parts += "Регистрация или профиль WARP найдены, но WARP сейчас не активен. Нажмите «Установить / восстановить», чтобы включить его без новой регистрации, если сохранённый аккаунт рабочий."
            else -> parts += "Регистрация WARP на сервере не найдена."
        }
        OutboundDialog.ImportedWireGuard -> when {
            snapshot.mode == "imported_wg" && snapshot.wireGuardHealthy -> parts += "Импортированный VPN/WireGuard-файл активен."
            snapshot.mode == "imported_wg" && snapshot.wireGuardActive -> parts +=
                "Маршрут из VPN/WireGuard-файла работает, но постоянная служба не активна."
            snapshot.mode == "imported_wg" && snapshot.wireGuardRoutingPresent -> parts +=
                "VPN/WireGuard-выход запущен не полностью."
            snapshot.importedWireGuardConfig.isNotBlank() -> parts += "Сохранённый VPN/WireGuard-файл найден, но сейчас не активен. Нажмите «Включить», чтобы применить его."
            snapshot.mode == "imported_wg" && snapshot.wireGuardPresent -> parts += "Рабочий WireGuard-конфиг найден, но интерфейс сейчас не запущен."
            else -> parts += "Импортированный VPN/WireGuard-файл на сервере не найден."
        }
        OutboundDialog.Diagnostics -> Unit
    }
    snapshot.routeConflictMessage?.let { parts += it }
    if (checkedAt.isNotBlank()) parts += "Проверено: $checkedAt."
    return parts.joinToString(" ")
}

private fun formatOutboundTimestamp(raw: String): String {
    val cleaned = raw.trim()
    if (cleaned.isBlank()) return ""
    val ru = Locale.forLanguageTag("ru-RU")
    val formatter = DateTimeFormatter.ofPattern("dd.MM.yyyy HH:mm", ru)
    val moscow = ZoneId.of("Europe/Moscow")
    val deviceZone = runCatching { ZoneId.systemDefault() }.getOrDefault(moscow)
    val normalized = cleaned.replace(Regex("([+-]\\d{2})(\\d{2})$"), "$1:$2")

    runCatching {
        val zoned = OffsetDateTime.parse(normalized).atZoneSameInstant(deviceZone)
        val suffix = if (deviceZone == moscow) " МСК" else " ${zoned.offset}"
        return formatter.format(zoned) + suffix
    }
    runCatching {
        val zoned = LocalDateTime.parse(normalized).atZone(moscow)
        return formatter.format(zoned) + " МСК"
    }
    return cleaned
}

private fun formatOutboundCheckTime(millis: Long): String {
    if (millis <= 0L) return ""
    val ru = Locale.forLanguageTag("ru-RU")
    val formatter = DateTimeFormatter.ofPattern("dd.MM.yyyy HH:mm", ru)
    val moscow = ZoneId.of("Europe/Moscow")
    val deviceZone = runCatching { ZoneId.systemDefault() }.getOrDefault(moscow)
    return runCatching {
        val zoned = Instant.ofEpochMilli(millis).atZone(deviceZone)
        val suffix = if (deviceZone == moscow) " МСК" else " ${zoned.offset}"
        formatter.format(zoned) + suffix
    }.getOrDefault(
        formatter.format(Instant.ofEpochMilli(millis).atZone(moscow)) + " МСК"
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DeployTab(
    scrollPosition: MutableIntState = rememberSaveable { mutableIntStateOf(0) },
    modifier: Modifier = Modifier,
    visible: Boolean = true,
    openInstallRequest: Int = 0,
    openInstallProfile: Int? = null,
    navigationRevision: Int = 0,
    onOpenTunnel: (Int, Int) -> Unit = { _, _ -> },
    onProfileHeaderBounds: (Rect) -> Unit = {},
    onProfileHeaderBoundary: (Float) -> Unit = {},
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val settingsStore = remember { SettingsStore(context) }
    val deployScrollState = rememberRememberedScrollState(scrollPosition)
    val topRevealOffsetPx = with(LocalDensity.current) { 10.dp.toPx() }
    var clientsSectionTopInWindow by remember { mutableStateOf<Float?>(null) }
    var outboundSectionTopInWindow by remember { mutableStateOf<Float?>(null) }
    var migrationSectionTopInWindow by remember { mutableStateOf<Float?>(null) }
    var revealClientsRequested by remember { mutableStateOf(false) }
    var revealOutboundRequested by remember { mutableStateOf(false) }
    var revealMigrationRequested by remember { mutableStateOf(false) }
    var deployViewportTopInWindow by remember { mutableStateOf<Float?>(null) }
    var migrationImportTopInWindow by remember { mutableStateOf<Float?>(null) }
    var restoreScrollRequestId by remember { mutableIntStateOf(0) }

    LaunchedEffect(restoreScrollRequestId) {
        if (restoreScrollRequestId == 0) return@LaunchedEffect
        repeat(30) {
            withFrameNanos { }
            val titleTop = migrationImportTopInWindow
            val viewportTop = deployViewportTopInWindow
            if (titleTop != null && viewportTop != null) {
                val target = restoreSectionScrollTarget(
                    currentScroll = deployScrollState.value,
                    titleTopInWindow = titleTop,
                    viewportTopInWindow = viewportTop,
                    revealOffsetPx = topRevealOffsetPx,
                    maxScroll = deployScrollState.maxValue
                )
                deployScrollState.animateScrollTo(target)
                return@LaunchedEffect
            }
        }
    }

    LaunchedEffect(Unit) { DeployManager.init(context) }

    val activeProfile by settingsStore.activeProfile.collectAsStateWithLifecycle(initialValue = 0)
    val profileNames by settingsStore.profileNames.collectAsStateWithLifecycle(initialValue = emptyList())
    val setupSnapshot by settingsStore.serverSetupSettings.collectAsStateWithLifecycle(initialValue = null)
    val serverSettings = setupSnapshot?.takeIf { it.profileIndex == activeProfile }
    val savedIp = serverSettings?.host.orEmpty()
    val currentActiveProfile by rememberUpdatedState(activeProfile)
    val setupCompleted = serverSettings?.completed ?: false
    val setupCompletion by settingsStore.deploySetupCompletion.collectAsStateWithLifecycle(initialValue = null)
    var showFirstServerSetup by remember(activeProfile) { mutableStateOf(false) }
    var setupInitial by remember(activeProfile) { mutableStateOf<ServerSetupDraft?>(null) }
    var pendingBotAction by remember(activeProfile) { mutableIntStateOf(0) }
    var accessSaveJob by remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    var openingSetup by remember { mutableStateOf(false) }
    var setupOpenError by remember(activeProfile) { mutableStateOf("") }
    fun openSetup() {
        val profile = activeProfile
        openingSetup = true
        setupOpenError = ""
        scope.launch {
            try {
                accessSaveJob?.join()
                val settings = settingsStore.readServerSetupSettings(profile)
                if (currentActiveProfile != profile) return@launch
                setupInitial = ServerSetupDraft(settings.host, settings.user.ifBlank { "root" }, settings.sshPassword,
                    settings.sshPort, settings.authMode, settings.privateKey, settings.keyPassphrase,
                    settings.mainPassword, settings.dns1, settings.dns2, settings.dtlsPort.toString(),
                    settings.wgPort.toString(), settings.localPort.toString(), settings.adminId, settings.botToken)
                showFirstServerSetup = true
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                if (currentActiveProfile == profile) setupOpenError = friendlyDeployError(e, "чтение настроек")
            } finally { openingSetup = false }
        }
    }
    val savedLogin = serverSettings?.user ?: ""
    val savedPassword = serverSettings?.sshPassword ?: ""
    val savedSshPrivateKey = serverSettings?.privateKey ?: ""
    val savedSshKeyPassphrase = serverSettings?.keyPassphrase ?: ""
    val storedSshAuthMode = serverSettings?.authMode
    var sshAuthMode by rememberSaveable(activeProfile) { mutableStateOf<String?>(null) }
    val savedWireGuardExitSshPrivateKey by settingsStore.wireGuardExitSshPrivateKey.collectAsStateWithLifecycle(initialValue = "")
    val savedWireGuardExitSshKeyPassphrase by settingsStore.wireGuardExitSshKeyPassphrase.collectAsStateWithLifecycle(initialValue = "")
    val storedWireGuardExitSshAuthMode by produceState<String?>(initialValue = null, settingsStore, activeProfile) {
        settingsStore.wireGuardExitSshAuthMode.collect { value = it }
    }
    var wireGuardExitSshAuthMode by rememberSaveable(activeProfile) { mutableStateOf<String?>(null) }
    val savedPeer by settingsStore.peer.collectAsStateWithLifecycle(initialValue = "")
    val savedConnectionPassword by settingsStore.connectionPassword.collectAsStateWithLifecycle(initialValue = "")
    val savedVkHashes by settingsStore.vkHashes.collectAsStateWithLifecycle(initialValue = "")
    val savedSecondaryVkHash by settingsStore.secondaryVkHash.collectAsStateWithLifecycle(initialValue = "")
    val savedWorkersPerHash by settingsStore.workersPerHash.collectAsStateWithLifecycle(initialValue = 18)
    val savedProtocol by settingsStore.protocol.collectAsStateWithLifecycle(initialValue = "udp")
    val savedSni by settingsStore.sni.collectAsStateWithLifecycle(initialValue = "")
    val savedNoDns by settingsStore.noDns.collectAsStateWithLifecycle(initialValue = false)
    val savedVpnDns by settingsStore.vpnDnsSettings.collectAsStateWithLifecycle(
        initialValue = com.wdtt.plus.VpnDnsSettingsSnapshot(profileIndex = activeProfile)
    )

    var ip by remember(activeProfile) { mutableStateOf("") }
    var login by remember(activeProfile) { mutableStateOf("") }
    var password by remember(activeProfile) { mutableStateOf("") }

    val savedDns1 = serverSettings?.dns1 ?: "1.1.1.1"
    val savedDns2 = serverSettings?.dns2 ?: "1.0.0.1"
    var dns1 by remember { mutableStateOf("1.1.1.1") }
    var dns2 by remember { mutableStateOf("1.0.0.1") }

    val savedMainPass = serverSettings?.mainPassword ?: ""
    val savedAdminId = serverSettings?.adminId ?: ""
    val savedBotToken = serverSettings?.botToken ?: ""
    val savedSshPort = serverSettings?.sshPort ?: "22"
    val savedManualPorts = serverSettings?.manualPorts ?: false
    val savedServerDtlsPort = serverSettings?.dtlsPort ?: 56000
    val savedServerWgPort = serverSettings?.wgPort ?: 56001
    val savedListenPort = serverSettings?.localPort ?: 9000
    val storedClientsSectionExpanded by remember(settingsStore) {
        settingsStore.deployClientsSectionExpanded.map { it as Boolean? }
    }.collectAsStateWithLifecycle(initialValue = null)
    val storedOutboundSectionExpanded by remember(settingsStore) {
        settingsStore.deployOutboundSectionExpanded.map { it as Boolean? }
    }.collectAsStateWithLifecycle(initialValue = null)
    val storedMigrationSectionExpanded by remember(settingsStore) {
        settingsStore.deployMigrationSectionExpanded.map { it as Boolean? }
    }.collectAsStateWithLifecycle(initialValue = null)

    var clientsExpandedOverride by remember(activeProfile) { mutableStateOf<Boolean?>(null) }
    var outboundExpandedOverride by remember(activeProfile) { mutableStateOf<Boolean?>(null) }
    var migrationExpandedOverride by remember(activeProfile) { mutableStateOf<Boolean?>(null) }
    val clientsSectionExpanded = clientsExpandedOverride ?: storedClientsSectionExpanded
    val outboundSectionExpanded = outboundExpandedOverride ?: storedOutboundSectionExpanded
    val migrationSectionExpanded = migrationExpandedOverride ?: storedMigrationSectionExpanded

    suspend fun revealExpandedSection(sectionTop: () -> Float?) {
        val top = sectionTop() ?: return
        val viewportTop = deployViewportTopInWindow ?: return
        val start = deployScrollState.value
        val target = (start + top - viewportTop - topRevealOffsetPx).coerceAtLeast(0f)
        // Follow the growing scroll range during expansion, starting on the first frame.
        deployScrollState.scroll {
            animate(0f, 1f, animationSpec = tween(300)) { progress, _ ->
                val next = (start + (target - start) * progress)
                    .coerceIn(0f, deployScrollState.maxValue.toFloat())
                scrollBy(next - deployScrollState.value)
            }
        }
    }

    LaunchedEffect(clientsSectionExpanded, revealClientsRequested) {
        if (clientsSectionExpanded == true && revealClientsRequested) {
            revealExpandedSection { clientsSectionTopInWindow }
            revealClientsRequested = false
        }
    }
    LaunchedEffect(outboundSectionExpanded, revealOutboundRequested) {
        if (outboundSectionExpanded == true && revealOutboundRequested) {
            revealExpandedSection { outboundSectionTopInWindow }
            revealOutboundRequested = false
        }
    }
    LaunchedEffect(migrationSectionExpanded, revealMigrationRequested) {
        if (migrationSectionExpanded == true && revealMigrationRequested) {
            revealExpandedSection { migrationSectionTopInWindow }
            revealMigrationRequested = false
        }
    }
    val serverMigrationState by settingsStore.serverMigrationState.collectAsStateWithLifecycle(initialValue = null)

    var serverAction by rememberSaveable(activeProfile) { mutableStateOf("install") }
    var handledInstallRequest by rememberSaveable { mutableIntStateOf(0) }
    LaunchedEffect(openInstallRequest, openInstallProfile, activeProfile, visible) {
        if (visible && (openInstallProfile == null || openInstallProfile == activeProfile) && openInstallRequest > handledInstallRequest) {
            handledInstallRequest = openInstallRequest
            serverAction = "install"
            deployScrollState.scrollTo(0)
        }
    }

    var showServerAccessDialog by remember(activeProfile) { mutableStateOf(false) }
    var showServerWorkflowHelp by remember(activeProfile) { mutableStateOf(false) }
    var showSecretsDialog by remember(activeProfile) { mutableStateOf(false) }
    var showSshKeyDialog by remember(activeProfile) { mutableStateOf(false) }
    var showSshAuthHelp by remember(activeProfile) { mutableStateOf(false) }
    var showWireGuardExitSshKeyDialog by remember { mutableStateOf(false) }
    var showWireGuardExitSshHelp by remember { mutableStateOf(false) }
    var showUninstallDialog by remember { mutableStateOf(false) }
    var pendingDeployRequest by remember(activeProfile) { mutableStateOf<DeployRequest?>(null) }
    var pendingDeployImportRequest by remember { mutableStateOf<DeployRequest?>(null) }
    var pendingDirectImportRequest by remember { mutableStateOf<DeployRequest?>(null) }
    var pendingDeploySettings by remember(activeProfile) {
        mutableStateOf<Pair<ServerAdminProfileInfo, OutboundProfileForms>?>(null)
    }
    var existingInstallInfo by remember(activeProfile) { mutableStateOf<ExistingInstallInfo?>(null) }
    var isCheckingExistingInstall by remember { mutableStateOf(false) }
    var rollbackResolutionBusy by remember { mutableStateOf(false) }
    var rollbackResolutionMessage by rememberSaveable { mutableStateOf("") }
    var exportIncludeWgKeys by rememberSaveable { mutableStateOf(true) }
    var pendingExportBackup by remember { mutableStateOf<ServerBackup?>(null) }
    var pendingExportDocument by remember { mutableStateOf<String?>(null) }
    var exportPasswordBackup by remember { mutableStateOf<ServerBackup?>(null) }
    var encryptedImportDocument by remember { mutableStateOf<String?>(null) }
    var selectedImportBackup by remember { mutableStateOf<ServerBackup?>(null) }
    var selectedImportModeName by rememberSaveable { mutableStateOf(ServerImportMode.Replace.name) }
    var migrationBusy by remember { mutableStateOf(false) }
    var migrationStatus by rememberSaveable { mutableStateOf("") }
    var backupManagerInfo by remember { mutableStateOf<ServerBackupManagerInfo?>(null) }
    var backupBusy by remember { mutableStateOf(false) }
    var backupStatusMessage by rememberSaveable { mutableStateOf("") }
    var backupEnabledInput by rememberSaveable { mutableStateOf(false) }
    var backupIntervalInput by rememberSaveable { mutableStateOf("24") }
    var backupRetentionInput by rememberSaveable { mutableStateOf("14") }
    var pendingBackupDelete by remember { mutableStateOf<ServerStoredBackupInfo?>(null) }
    var existingConnectBusy by remember { mutableStateOf(false) }
    var existingConnectMessage by remember(activeProfile) { mutableStateOf<ServerConnectionActionMessage?>(null) }
    var pendingExistingConnectionApply by remember(activeProfile) { mutableStateOf<PendingExistingConnectionApply?>(null) }
    var serverDiagnosticsBusy by remember { mutableStateOf(false) }
    var serverDiagnosticsReport by remember { mutableStateOf<DeviceCompatibilityReport?>(null) }
    var serverDiagnosticsJob by remember { mutableStateOf<Job?>(null) }
    var serverDiagnosticsRunToken by remember { mutableLongStateOf(0L) }
    var outboundDialog by remember { mutableStateOf<OutboundDialog?>(null) }
    var outboundBusy by remember { mutableStateOf(false) }
    var outboundProgressActive by remember { mutableStateOf(false) }
    var outboundActionTitle by remember { mutableStateOf("") }
    var outboundStatus by remember { mutableStateOf("") }
    var outboundFeedback by remember { mutableStateOf<OutboundActionFeedback?>(null) }
    var outboundStatusOwner by rememberSaveable { mutableStateOf<String?>(null) }
    var outboundSnapshot by remember { mutableStateOf<OutboundServerSnapshot?>(null) }
    var outboundSnapshotBusy by remember { mutableStateOf(false) }
    var outboundLastCheckAttemptAt by remember { mutableLongStateOf(0L) }
    var outboundLastCheckError by remember { mutableStateOf("") }
    var outboundAutoCheckedTargetKey by remember { mutableStateOf("") }
    var tunCandidates by remember { mutableStateOf<List<TunInterfaceCandidate>>(emptyList()) }
    var tunCandidatesBusy by remember { mutableStateOf(false) }
    val outboundFormsStore = remember { OutboundFormsStore(context) }
    val storedOutboundForms = remember(activeProfile) {
        outboundFormsStore.load(activeProfile)
    }
    var importedWgConfigText by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.importedWireGuardConfig)
    }
    var localProxyPortInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.localProxyPort)
    }
    var localProxyLoginInput by rememberSaveable(activeProfile) {
        mutableStateOf(
            storedOutboundForms.forms.localProxyLogin.takeIf(String::isNotBlank)
                ?: "tarvis_${randomToken(5).lowercase()}"
        )
    }
    var localProxyPasswordInput by rememberSaveable(activeProfile) {
        mutableStateOf(
            storedOutboundForms.forms.localProxyPassword.takeIf(String::isNotBlank)
                ?: randomToken(18)
        )
    }
    var externalProxyKindName by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.externalProxyKindName)
    }
    var externalProxyHostInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.externalProxyHost)
    }
    var externalProxyPortInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.externalProxyPort)
    }
    var externalProxyLoginInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.externalProxyLogin)
    }
    var externalProxyPasswordInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.externalProxyPassword)
    }
    var wireGuardExitHostInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.wireGuardExitHost)
    }
    var wireGuardExitSshPortInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.wireGuardExitSshPort)
    }
    var wireGuardExitUserInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.wireGuardExitUser)
    }
    var wireGuardExitPasswordInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.wireGuardExitPassword)
    }
    var wireGuardExitPortInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.wireGuardExitPort)
    }
    var wireGuardExitDnsInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.wireGuardExitDns)
    }
    var freeWarpMtuInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.warpMtu)
    }
    var tunInterfaceInput by rememberSaveable(activeProfile) {
        mutableStateOf(storedOutboundForms.forms.tunInterface)
    }

    val otherServerWindowOpen = serverAction != "install" || revealClientsRequested || revealOutboundRequested || revealMigrationRequested ||
        showServerAccessDialog || showServerWorkflowHelp || showSecretsDialog ||
        showSshKeyDialog || showSshAuthHelp || showWireGuardExitSshKeyDialog || showWireGuardExitSshHelp ||
        showUninstallDialog || showFirstServerSetup || outboundDialog != null || serverDiagnosticsReport != null ||
        existingInstallInfo != null || pendingExistingConnectionApply != null || pendingDeployImportRequest != null ||
        pendingDirectImportRequest != null || pendingBackupDelete != null || exportPasswordBackup != null || encryptedImportDocument != null
    val completionNavigation = rememberServerInstallCompletionNavigation(
        activeProfile, navigationRevision, visible, setupCompletion?.profileIndex, otherServerWindowOpen, onOpenTunnel,
    )
    var showSuccessBanner by completionNavigation.showSuccessBanner
    var successCountdown by completionNavigation.successCountdown
    var successProfile by completionNavigation.successProfile
    var firstInstallTunnelProfile by completionNavigation.firstInstallTunnelProfile
    var firstInstallationProfile by completionNavigation.firstInstallationProfile
    var firstInstallationNavigationRevision by completionNavigation.firstInstallationNavigationRevision
    var firstInstallationNavigationCancelled by completionNavigation.firstInstallationNavigationCancelled

    val isDeploying by DeployManager.isDeploying.collectAsStateWithLifecycle()
    val deployProgress by DeployManager.deployProgress.collectAsStateWithLifecycle()
    val currentStep by DeployManager.currentStep.collectAsStateWithLifecycle()
    val lastDeployResult by DeployManager.lastResult.collectAsStateWithLifecycle()
    val installedServerVersion by DeployManager.installedServerVersion.collectAsStateWithLifecycle()

    LaunchedEffect(activeProfile, savedIp, showServerAccessDialog) { if (!showServerAccessDialog) ip = savedIp }
    LaunchedEffect(activeProfile, savedLogin, showServerAccessDialog) { if (!showServerAccessDialog) login = savedLogin }
    LaunchedEffect(activeProfile, savedPassword, showServerAccessDialog) { if (!showServerAccessDialog) password = savedPassword }
    LaunchedEffect(savedDns1) { dns1 = savedDns1 }
    LaunchedEffect(savedDns2) { dns2 = savedDns2 }
    LaunchedEffect(storedSshAuthMode) {
        storedSshAuthMode?.let { sshAuthMode = it }
    }
    LaunchedEffect(storedWireGuardExitSshAuthMode) {
        storedWireGuardExitSshAuthMode?.let { wireGuardExitSshAuthMode = it }
    }
    val selectedSshAuthMode = sshAuthMode ?: storedSshAuthMode ?: "password"
    val selectedWireGuardExitSshAuthMode = wireGuardExitSshAuthMode
        ?: storedWireGuardExitSshAuthMode
        ?: "password"
    val sshCredentials = remember(password, savedSshPrivateKey, savedSshKeyPassphrase, selectedSshAuthMode) {
        sshCredentialsForMode(selectedSshAuthMode, password, savedSshPrivateKey, savedSshKeyPassphrase)
    }
    val hasSshAuthentication = sshCredentials.hasAuthentication
    val wireGuardExitSshCredentials = remember(
        wireGuardExitPasswordInput,
        savedWireGuardExitSshPrivateKey,
        savedWireGuardExitSshKeyPassphrase,
        selectedWireGuardExitSshAuthMode
    ) {
        sshCredentialsForMode(
            selectedWireGuardExitSshAuthMode,
            wireGuardExitPasswordInput,
            savedWireGuardExitSshPrivateKey,
            savedWireGuardExitSshKeyPassphrase
        )
    }
    val isServerAddressValid = ip.isValidPublicHost()
    val primarySshPort = savedSshPort.toIntOrNull()
        ?: if (savedSshPort.isBlank()) 22 else 0
    val primarySshAccessIssue = remember(
        ip,
        isServerAddressValid,
        selectedSshAuthMode,
        password,
        savedSshPrivateKey,
        primarySshPort
    ) {
        primaryServerSshAccessIssue(
            host = ip.trim(),
            hostValid = isServerAddressValid,
            mode = selectedSshAuthMode,
            password = password,
            privateKey = savedSshPrivateKey,
            sshPort = primarySshPort
        )
    }
    val primarySshAccessReady = primarySshAccessIssue == null
    val backupAdminTarget = remember(
        ip,
        login,
        password,
        savedSshPrivateKey,
        savedSshKeyPassphrase,
        selectedSshAuthMode,
        primarySshPort,
        savedMainPass,
        primarySshAccessReady
    ) {
        if (!primarySshAccessReady || savedMainPass.isBlank()) {
            null
        } else {
            ServerAdminTarget(
                host = ip.trim(),
                user = login.ifBlank { "root" },
                sshPassword = password,
                sshPrivateKey = sshCredentials.privateKey,
                sshKeyPassphrase = sshCredentials.privateKeyPassphrase,
                allowPasswordAuthentication = sshCredentials.allowPasswordAuthentication,
                sshPort = primarySshPort,
                mainPassword = savedMainPass
            )
        }
    }

    LaunchedEffect(migrationSectionExpanded, backupAdminTarget) {
        if (migrationSectionExpanded != true || backupAdminTarget == null || backupBusy) return@LaunchedEffect
        backupBusy = true
        backupStatusMessage = "Проверяю резервные копии на сервере..."
        runCatching { ServerAdminClient.backupStatus(backupAdminTarget) }
            .onSuccess { state ->
                backupManagerInfo = state
                backupEnabledInput = state.policy.enabled
                backupIntervalInput = state.policy.intervalHours.toString()
                backupRetentionInput = state.policy.retentionCount.toString()
                backupStatusMessage = "Состояние резервных копий обновлено."
            }
            .onFailure { error ->
                backupManagerInfo = null
                backupStatusMessage = "Управление резервными копиями недоступно: ${friendlyDeployError(error, "проверка")}"
            }
        backupBusy = false
    }

    val outboundTargetKey = remember(
        ip,
        login,
        password,
        savedSshPrivateKey,
        savedSshKeyPassphrase,
        primarySshPort,
        selectedSshAuthMode
    ) {
        serverAccessPresentationKey(ip, login, primarySshPort, selectedSshAuthMode,
            password, savedSshPrivateKey, savedSshKeyPassphrase)
    }
    val currentOutboundTargetKey by rememberUpdatedState(outboundTargetKey)
    val existingConnectStatus = existingConnectMessage?.forTarget(outboundTargetKey).orEmpty()
    fun updateExistingConnectStatus(text: String, targetKey: String = outboundTargetKey) {
        existingConnectMessage = ServerConnectionActionMessage(targetKey, text)
    }
    LaunchedEffect(outboundTargetKey) {
        val cached = OutboundProcessCache.get(outboundTargetKey)
        outboundSnapshot = cached?.snapshot
        outboundLastCheckAttemptAt = cached?.lastCheckAttemptAt ?: 0L
        outboundLastCheckError = cached?.lastCheckError.orEmpty()
        outboundAutoCheckedTargetKey = if (cached?.attempted == true) outboundTargetKey else ""
        outboundStatus = ""
        outboundStatusOwner = null
        tunCandidates = emptyList()
        tunCandidatesBusy = false
    }
    LaunchedEffect(activeProfile, outboundTargetKey) {
        serverDiagnosticsReport = null
        serverDiagnosticsRunToken += 1L
        serverDiagnosticsJob?.cancel()
        serverDiagnosticsJob = null
        serverDiagnosticsBusy = false
    }
    LaunchedEffect(
        activeProfile,
        localProxyPortInput,
        localProxyLoginInput,
        localProxyPasswordInput,
        externalProxyKindName,
        externalProxyHostInput,
        externalProxyPortInput,
        externalProxyLoginInput,
        externalProxyPasswordInput,
        wireGuardExitHostInput,
        wireGuardExitSshPortInput,
        wireGuardExitUserInput,
        wireGuardExitPasswordInput,
        selectedWireGuardExitSshAuthMode,
        wireGuardExitPortInput,
        wireGuardExitDnsInput,
        freeWarpMtuInput,
        importedWgConfigText,
        tunInterfaceInput,
    ) {
        kotlinx.coroutines.delay(250)
        outboundFormsStore.save(
            activeProfile,
            OutboundProfileForms(
                localProxyPort = localProxyPortInput,
                localProxyLogin = localProxyLoginInput,
                localProxyPassword = localProxyPasswordInput,
                externalProxyKindName = externalProxyKindName,
                externalProxyHost = externalProxyHostInput,
                externalProxyPort = externalProxyPortInput,
                externalProxyLogin = externalProxyLoginInput,
                externalProxyPassword = externalProxyPasswordInput,
                wireGuardExitHost = wireGuardExitHostInput,
                wireGuardExitSshPort = wireGuardExitSshPortInput,
                wireGuardExitUser = wireGuardExitUserInput,
                wireGuardExitPassword = wireGuardExitPasswordInput,
                wireGuardExitPort = wireGuardExitPortInput,
                wireGuardExitDns = wireGuardExitDnsInput,
                importedWireGuardConfig = importedWgConfigText,
                tunInterface = tunInterfaceInput,
            ),
            freeWarpMtuInput,
        )
    }
    val animatedProgress by animateFloatAsState(
        targetValue = deployProgress,
        animationSpec = tween(durationMillis = 1200, easing = androidx.compose.animation.core.FastOutSlowInEasing),
        label = "progress"
    )
    val selectedImportMode = remember(selectedImportModeName) {
        runCatching { ServerImportMode.valueOf(selectedImportModeName) }.getOrDefault(ServerImportMode.Replace)
    }
    val exportLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("application/json")
    ) { uri: Uri? ->
        val backup = pendingExportBackup
        val document = pendingExportDocument
        pendingExportBackup = null
        pendingExportDocument = null
        if (uri == null) {
            migrationStatus = "Экспорт отменён"
            migrationBusy = false
            return@rememberLauncherForActivityResult
        }
        if (backup == null || document == null) {
            migrationStatus = "Ошибка экспорта: бэкап не был подготовлен"
            migrationBusy = false
            return@rememberLauncherForActivityResult
        }
        migrationStatus = "Сохраняю файл экспорта..."
        scope.launch {
            try {
                writeServerBackupDocumentToUri(context, uri, document)
                migrationStatus = buildString {
                    append("${if (backup.hasWgKeys) "Полный" else "Частичный"} защищённый экспорт готов и перечитан: ${backupClientCountLabel(backup.passwordCount)}, ${backupDeviceCountLabel(backup.deviceCount)}.")
                    if (backup.ownerProfileFromApp) append(" Актуальные поля профиля владельца взяты из вкладки «Туннель».")
                }
            } catch (e: Exception) {
                migrationStatus = "Ошибка экспорта: ${friendlyDeployError(e, "экспорт")}"
                DeployManager.writeError("Server export error: ${e.message}")
            } finally {
                migrationBusy = false
            }
        }
    }
    val importLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.GetContent()
    ) { uri: Uri? ->
        if (uri == null) return@rememberLauncherForActivityResult
        migrationBusy = true
        migrationStatus = "Читаю файл импорта..."
        scope.launch {
            try {
                val document = readServerBackupDocumentFromUri(context, uri)
                if (WdttTransferCodec.isEncryptedServerBackup(document)) {
                    encryptedImportDocument = document
                    selectedImportBackup = null
                    migrationStatus = "Защищённый бэкап прочитан. Введите пароль файла для проверки и импорта."
                } else {
                    val backup = parseBackupFile(document)
                    selectedImportBackup = backup
                    selectedImportModeName = ServerImportMode.Replace.name
                    migrationStatus = serverBackupSelectionStatus(backup, encrypted = false)
                }
            } catch (e: Exception) {
                encryptedImportDocument = null
                selectedImportBackup = null
                migrationStatus = "Ошибка файла импорта: ${friendlyDeployError(e, "файл импорта")}"
                DeployManager.writeError("Server import file error: ${e.message}")
            } finally {
                migrationBusy = false
            }
        }
    }
    val wgConfigLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.GetContent()
    ) { uri: Uri? ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            try {
                importedWgConfigText = readTextFromUri(context, uri)
                outboundDialog = OutboundDialog.ImportedWireGuard
                outboundStatus = ""
                outboundStatusOwner = OutboundDialog.ImportedWireGuard.name
            } catch (e: Exception) {
                outboundStatus = "Ошибка чтения VPN/WireGuard-файла: ${friendlyDeployError(e, "импорт VPN/WireGuard")}"
                outboundStatusOwner = OutboundDialog.ImportedWireGuard.name
            }
        }
    }

    val ownerTunnelSnapshot by settingsStore.activeTunnelProfileContentUiSnapshot.collectAsStateWithLifecycle()
    fun currentOwnerProfile(): ServerAdminProfileInfo = buildOwnerProfile(
        vkHashes = savedVkHashes,
        secondaryVkHash = savedSecondaryVkHash,
        workersPerHash = savedWorkersPerHash,
        protocol = savedProtocol,
        listenPort = ownerTunnelSnapshot?.takeIf { it.profileIndex == activeProfile }?.listenPort ?: 9000,
        sni = savedSni,
        noDns = savedNoDns,
        vpnDnsSelectionId = savedVpnDns.selectionId,
        vpnDnsCustomServers = savedVpnDns.customServers,
        dtlsPort = ownerTunnelSnapshot?.takeIf { it.profileIndex == activeProfile }?.let { if (it.manualPortsEnabled) it.serverDtlsPort else 56000 } ?: 56000,
        wgPort = ownerTunnelSnapshot?.takeIf { it.profileIndex == activeProfile }?.let { if (it.manualPortsEnabled) it.serverWgPort else 56001 } ?: 56001,
        profileName = vpnProfileTransferName(activeProfile, profileNames)
    )

    fun currentOutboundProfileForms(): OutboundProfileForms = OutboundProfileForms(
        localProxyPort = localProxyPortInput,
        localProxyLogin = localProxyLoginInput,
        localProxyPassword = localProxyPasswordInput,
        externalProxyKindName = externalProxyKindName,
        externalProxyHost = externalProxyHostInput,
        externalProxyPort = externalProxyPortInput,
        externalProxyLogin = externalProxyLoginInput,
        externalProxyPassword = externalProxyPasswordInput,
        wireGuardExitHost = wireGuardExitHostInput,
        wireGuardExitSshPort = wireGuardExitSshPortInput,
        wireGuardExitUser = wireGuardExitUserInput,
        wireGuardExitPassword = wireGuardExitPasswordInput,
        wireGuardExitPort = wireGuardExitPortInput,
        wireGuardExitDns = wireGuardExitDnsInput,
        importedWireGuardConfig = importedWgConfigText,
        tunInterface = tunInterfaceInput
    )

    fun applyBackupManagerState(state: ServerBackupManagerInfo, message: String) {
        backupManagerInfo = state
        backupEnabledInput = state.policy.enabled
        backupIntervalInput = state.policy.intervalHours.toString()
        backupRetentionInput = state.policy.retentionCount.toString()
        backupStatusMessage = message
    }

    fun runBackupStateOperation(
        progressMessage: String,
        successMessage: String,
        action: suspend (ServerAdminTarget) -> ServerBackupManagerInfo
    ) {
        val target = backupAdminTarget
        if (target == null) {
            backupStatusMessage = if (savedMainPass.isBlank()) {
                "Укажите главный пароль в разделе параметры сервера."
            } else {
                primarySshAccessIssue ?: "Проверьте SSH-доступ к серверу."
            }
            return
        }
        backupBusy = true
        backupStatusMessage = progressMessage
        scope.launch {
            runCatching { action(target) }
                .onSuccess { applyBackupManagerState(it, successMessage) }
                .onFailure { error ->
                    backupStatusMessage = "Ошибка резервного копирования: ${friendlyDeployError(error, "операция")}"
                    DeployManager.writeError("Server backup action error: ${error.message}")
                }
            backupBusy = false
        }
    }

    fun loadStoredBackup(backup: ServerStoredBackupInfo, restore: Boolean) {
        val target = backupAdminTarget
        if (target == null) {
            backupStatusMessage = primarySshAccessIssue ?: "Укажите главный пароль и проверьте SSH-доступ."
            return
        }
        backupBusy = true
        backupStatusMessage = if (restore) "Проверяю копию для восстановления..." else "Готовлю копию для скачивания..."
        scope.launch {
            runCatching {
                val snapshot = ServerAdminClient.exportBackup(target, backup.id)
                portableBackupFromServerSnapshot(snapshot, ip.trim())
            }.onSuccess { portable ->
                if (restore) {
                    migrationImportTopInWindow = null
                    selectedImportBackup = portable.copy(serverManagedSnapshot = true)
                    selectedImportModeName = ServerImportMode.Replace.name
                    migrationStatus = ""
                    backupStatusMessage = "Копия подготовлена для восстановления. Текущий сервер пока не изменён."
                    restoreScrollRequestId += 1
                } else {
                    exportPasswordBackup = portable
                    migrationBusy = true
                    backupStatusMessage = "Копия подготовлена. Задайте пароль для файла на устройстве."
                }
            }.onFailure { error ->
                backupStatusMessage = "Не удалось подготовить копию: ${friendlyDeployError(error, "резервная копия")}"
                DeployManager.writeError("Stored backup export error: ${error.message}")
            }
            backupBusy = false
        }
    }

    fun prepareSelectedBackupApply(backup: ServerBackup) {
        if (!primarySshAccessReady) {
            val issue = primarySshAccessIssue ?: "Для применения проверьте доступ к серверу."
            if (backup.serverManagedSnapshot) backupStatusMessage = issue else migrationStatus = issue
            return
        }
        val effectiveLogin = if (login.isBlank()) "root" else login
        val effectiveDtlsPort = if (savedManualPorts) savedServerDtlsPort.coerceIn(1, 65535) else 56000
        val effectiveWgPort = if (savedManualPorts) savedServerWgPort.coerceIn(1, 65535) else 56001
        val effectiveLocalPort = if (savedManualPorts) savedListenPort.coerceIn(1, 65535) else 9000
        val effectiveMainPass = savedMainPass.ifBlank {
            if (selectedImportMode == ServerImportMode.Replace) backup.mainPassword else ""
        }
        pendingDirectImportRequest = DeployRequest(
            host = ip.trim(),
            user = effectiveLogin,
            pass = password,
            privateKey = sshCredentials.privateKey,
            keyPassphrase = sshCredentials.privateKeyPassphrase,
            allowPasswordAuthentication = sshCredentials.allowPasswordAuthentication,
            sshPort = primarySshPort,
            mainPass = effectiveMainPass,
            adminId = savedAdminId,
            botToken = savedBotToken,
            dtlsPort = effectiveDtlsPort,
            wgPort = effectiveWgPort,
            localPort = effectiveLocalPort,
            dns1 = dns1,
            dns2 = dns2
        )
    }

    suspend fun syncOwnerProfileToServer(
        requestHost: String,
        requestUser: String,
        requestPassword: String,
        requestPrivateKey: String,
        requestKeyPassphrase: String,
        requestAllowPasswordAuthentication: Boolean,
        requestSshPort: Int,
        requestMainPassword: String,
        profile: ServerAdminProfileInfo
    ): Result<Boolean> = runCatching {
        if (!hasMeaningfulAdminProfileFields(profile)) return@runCatching false
        ServerAdminClient.updateAdminProfileFromTunnel(
            ServerAdminTarget(
                host = requestHost,
                user = requestUser.ifBlank { "root" },
                sshPassword = requestPassword,
                sshPrivateKey = requestPrivateKey,
                sshKeyPassphrase = requestKeyPassphrase,
                allowPasswordAuthentication = requestAllowPasswordAuthentication,
                sshPort = requestSshPort,
                mainPassword = requestMainPassword
            ),
            profile
        )
        true
    }

    suspend fun applyExistingConnection(
        connection: ExistingServerConnection,
        profileIndex: Int,
        target: OutboundSshTarget,
        profile: ServerAdminProfileInfo,
        source: OwnerProfileSource
    ) {
        val ports = profile.effectivePorts(connection.ports)
        val normalizedProfile = profile.copy(
            listenPort = ports.third,
            ports = ports.asPortsSpec()
        )
        settingsStore.applyImportedServerConnection(
            profileIndex, connection.host, connection.password, ports.first, ports.second, normalizedProfile,
            ServerConnectionAccess(target.user, target.pass, target.port, target.privateKey, target.keyPassphrase,
                if (target.allowPasswordAuthentication) "password" else "key",
                connection.adminId, connection.botToken, connection.dns1, connection.dns2),
        )
        if (currentActiveProfile != profileIndex) return

        updateExistingConnectStatus(when (source) {
            OwnerProfileSource.Server -> "Готово: данные восстановлены с сервера в приложение. Сервер не изменялся. Адрес: ${connection.host}; порты: ${ports.first}, ${ports.second}, ${ports.third}."
            OwnerProfileSource.LocalOnly -> "Готово: подключение настроено по данным сервера, но сохранённого профиля владельца на нём нет — локальные поля «Туннеля» оставлены без изменений. Сервер не изменялся."
        }, serverAccessPresentationKey(connection.host, target.user, target.port,
            if (target.allowPasswordAuthentication) "password" else "key",
            target.pass, target.privateKey, target.keyPassphrase))
    }

    fun launchDeploy(request: DeployRequest, mode: DeployMode) {
        showSuccessBanner = false
        firstInstallTunnelProfile = null
        val appContext = context.applicationContext
        val importPlan = selectedImportBackup?.let { ServerImportPlan(it, selectedImportMode) }
        firstInstallationProfile = activeProfile.takeIf { mode == DeployMode.FreshInstall && importPlan == null }
        firstInstallationNavigationRevision = navigationRevision.takeIf { firstInstallationProfile != null }
        firstInstallationNavigationCancelled = false
        val outboundProfile = currentOutboundProfileForms()
        val deployProfile = activeProfile
        val deployOwnerProfile = currentOwnerProfile().copy(
            listenPort = request.localPort,
            ports = Triple(request.dtlsPort, request.wgPort, request.localPort).asPortsSpec()
        )
        DeployManager.scope.launch {
            try {
                DeployManager.startDeploy()
                val intent = Intent(appContext, TunnelService::class.java).apply { action = "DEPLOY_START" }
                if (Build.VERSION.SDK_INT >= 26) appContext.startForegroundService(intent)
                else appContext.startService(intent)

                val success = performDeploy(
                    context = appContext,
                    host = request.host,
                    user = request.user,
	                    pass = request.pass,
	                    privateKey = request.privateKey,
	                    keyPassphrase = request.keyPassphrase,
	                    allowPasswordAuthentication = request.allowPasswordAuthentication,
	                    port = request.sshPort,
                    mainPass = request.mainPass,
                    adminId = request.adminId,
                    botToken = request.botToken,
                    disableBot = request.disableBot,
                    dtlsPort = request.dtlsPort,
                    wgPort = request.wgPort,
                    localPort = request.localPort,
                    dns1 = request.dns1,
                    dns2 = request.dns2,
                    mode = mode,
                    importPlan = importPlan,
                    onProgress = { p, s -> DeployManager.updateProgress(p, s) }
                )
                if (success) {
                    settingsStore.markProfileServerMigrationComplete(
                        profile = deployProfile,
                        level = latestServerMigrationLevel(BuildConfig.VERSION_CODE),
                        host = request.host,
                        sshPort = request.sshPort,
                    )
                    val restoredConnection = importPlan
                        ?.takeIf { it.mode == ServerImportMode.Replace }
                        ?.let { importedServerConnectionForTarget(it.backup, request) }
                    if (restoredConnection != null) {
                        val restoredPorts = restoredConnection.adminProfile.effectivePorts(restoredConnection.ports)
                        settingsStore.applyImportedServerConnection(
                            profileIndex = deployProfile,
                            host = restoredConnection.host,
                            connectionPassword = restoredConnection.password,
                            dtlsPort = restoredPorts.first,
                            wgPort = restoredPorts.second,
                            ownerProfile = restoredConnection.adminProfile.copy(listenPort = restoredPorts.third)
                        )
                    }
                    if (shouldInitializeServerProfilesAfterDeploy(mode, importPlan != null)) {
                    val ownerProfile = restoredConnection?.adminProfile ?: deployOwnerProfile
                    DeployManager.updateProgress(
                        0.97f,
                        if (restoredConnection != null) {
                            "Обновляю локальный профиль для нового сервера..."
                        } else if (hasMeaningfulAdminProfileFields(ownerProfile)) {
                            "Сохраняю заданные поля профиля владельца на сервере..."
                        } else {
                            "Поля «Туннеля» стандартные — профиль владельца на сервере не изменяю..."
                        }
                    )
                    syncOwnerProfileToServer(
                        requestHost = request.host,
                        requestUser = request.user,
                        requestPassword = request.pass,
                        requestPrivateKey = request.privateKey,
                        requestKeyPassphrase = request.keyPassphrase,
                        requestAllowPasswordAuthentication = request.allowPasswordAuthentication,
                        requestSshPort = request.sshPort,
                        requestMainPassword = request.mainPass,
                        profile = ownerProfile
                    ).onFailure {
                        DeployManager.writeError("Owner profile sync after deploy error: ${it.message}")
                        TunnelManager.addDeployErrorLog("Профиль владельца после деплоя: ${friendlyDeployError(it, "сохранение")}")
                    }
                    DeployManager.updateProgress(0.985f, "Сохраняю профиль выходного IP на сервере...")
                    runCatching {
                        writeOutboundProfileToServer(
                            context = appContext,
                            target = OutboundSshTarget(
                                host = request.host,
                                user = request.user.ifBlank { "root" },
	                                pass = request.pass,
	                                privateKey = request.privateKey,
	                                keyPassphrase = request.keyPassphrase,
	                                allowPasswordAuthentication = request.allowPasswordAuthentication,
	                                port = request.sshPort,
	                                mainPassword = request.mainPass,
                            ),
                            forms = outboundProfile
                        )
                    }.onFailure {
                        DeployManager.writeError("Outbound profile sync after deploy error: ${it.message}")
                        TunnelManager.addDeployErrorLog("Профиль выходного IP после деплоя: ${friendlyDeployError(it, "сохранение")}")
                    }
                    } else {
                        DeployManager.updateProgress(0.985f, "Профиль владельца и настройки выходного IP сохранены на сервере без изменений...")
                    }
                    if ((mode == DeployMode.FreshInstall || request.disableBot) && importPlan == null) {
                        settingsStore.saveServerSetup(deployProfile, request.host, request.user, request.pass, request.sshPort,
                            request.privateKey, request.keyPassphrase, if (request.allowPasswordAuthentication) "password" else "key",
                            request.mainPass, request.adminId, request.botToken, request.dns1, request.dns2,
                            request.dtlsPort, request.wgPort, request.localPort, completeFirstInstallation = mode == DeployMode.FreshInstall)
                    } else {
                        settingsStore.finishServerSetup(deployProfile)
                    }
                    DeployManager.updateProgress(1f, "Готово!")
                    kotlinx.coroutines.delay(DEPLOY_READY_HOLD_MS)
                    DeployManager.stopDeploy("success")
                    TunnelManager.addDeploySuccessLog(
                        "Деплой успешно завершён. Серверная часть TARVIS " +
                            "${DeployManager.installedServerVersion.value}; состояние службы сохранено согласно выбранной операции."
                    )
                    if (request.disableBot) TunnelManager.addDeploySuccessLog("Telegram-бот сервера отключён; запись настроек проверена.")
                    pendingBotAction = 0
                    successProfile = deployProfile
                    firstInstallTunnelProfile = null
                    successCountdown = 5
                    // The initial installation first shows its one-time credentials; closing them starts the countdown.
                    showSuccessBanner = mode != DeployMode.FreshInstall || importPlan != null
                }
            } finally {
                try { appContext.startService(Intent(appContext, TunnelService::class.java).apply { action = "DEPLOY_STOP" }) } catch (_: Exception) {}
            }
        }
    }

    fun startDeployCheck(request: DeployRequest, requireExistingServer: Boolean = false) {
        showSuccessBanner = false
        firstInstallTunnelProfile = null
        val checkProfile = activeProfile
        val localOwnerProfile = currentOwnerProfile().copy(
            listenPort = request.localPort,
            ports = Triple(request.dtlsPort, request.wgPort, request.localPort).asPortsSpec()
        )
        val localOutboundProfile = currentOutboundProfileForms()
        isCheckingExistingInstall = true
        pendingDeploySettings = null
        scope.launch {
            try {
                var info = checkExistingInstall(
                    host = request.host,
                    user = request.user,
                    credentials = SshCredentials(
                        password = request.pass,
                        privateKey = request.privateKey,
                        privateKeyPassphrase = request.keyPassphrase,
                        allowPasswordAuthentication = request.allowPasswordAuthentication
                    ),
                    port = request.sshPort,
                    mainPassword = request.mainPass,
                )
                if (currentActiveProfile != checkProfile) return@launch
                settingsStore.recordProfileServerInstallation(checkProfile, request.host, request.sshPort, info.hasInstalledServer)
                if (info.updateRollbackState !is ServerUpdateRollbackState.None) {
                    val validation = when (val rollback = info.updateRollbackState) {
                        ServerUpdateRollbackState.PreparationIncomplete -> "preparation_incomplete"
                        ServerUpdateRollbackState.Committed -> "committed_valid"
                        is ServerUpdateRollbackState.PreparedValid -> "prepared_valid"
                        is ServerUpdateRollbackState.PreparedCorrupted ->
                            "prepared_corrupted:${rollback.diagnostic}"
                        is ServerUpdateRollbackState.UnknownState ->
                            "unknown_state:${rollback.diagnostic}"
                        ServerUpdateRollbackState.None -> "none"
                    }
                    DeployManager.writeError(
                        "Server update rollback backup found; validation=$validation",
                    )
                    TunnelManager.addDeployErrorLog("На сервере осталось незавершённое действие обновления. Нужна проверка страховочной копии.")
                    pendingDeployRequest = request
                    existingInstallInfo = info
                    rollbackResolutionMessage = ""
                    return@launch
                }
                if (info.hasAnyTrace) {
                    val comparison = runCatching {
                        compareDeployWithServer(
                            context = context,
                            request = request,
                            localOwnerProfile = localOwnerProfile,
                            localOutboundProfile = localOutboundProfile,
                            inspectDatabase = info.accessDbExists
                        )
                    }.getOrElse {
                        DeployManager.writeError("Pre-deploy data comparison error: ${it.message}")
                        DeployServerComparison(
                            checkError = friendlyDeployError(it, "сверка данных перед установкой")
                        )
                    }
                    if (currentActiveProfile != checkProfile) return@launch
                    val currentOwner = currentOwnerProfile().copy(listenPort = request.localPort,
                        ports = Triple(request.dtlsPort, request.wgPort, request.localPort).asPortsSpec())
                    check(currentOwner == localOwnerProfile && currentOutboundProfileForms() == localOutboundProfile) {
                        "Локальные настройки изменились. Повторите проверку сервера."
                    }
                    pendingDeploySettings = localOwnerProfile to localOutboundProfile
                    info = info.copy(comparison = comparison)
                    pendingDeployRequest = request
                    existingInstallInfo = info
                } else if (requireExistingServer) {
                    openSetup()
                } else {
                    launchDeploy(request, DeployMode.FreshInstall)
                }
            } catch (e: Exception) {
                if (currentActiveProfile != checkProfile) return@launch
                val friendly = friendlyDeployError(e, "проверка сервера")
                DeployManager.writeError("Pre-deploy check error: ${e.message}")
                TunnelManager.addDeployErrorLog("Проверка сервера перед деплоем: $friendly")
                pendingDeployRequest = request
                existingInstallInfo = ExistingInstallInfo(
                    serviceExists = false,
                    binaryExists = false,
                    configDirExists = false,
                    accessDbExists = false,
                    wgKeysExist = false,
                    active = false,
                    checkError = friendly
                )
            } finally {
                isCheckingExistingInstall = false
            }
        }
    }

    fun runRollbackResolution(action: ServerUpdateRollbackAction) {
        val request = pendingDeployRequest ?: return
        if (rollbackResolutionBusy) return
        scope.launch {
            rollbackResolutionBusy = true
            rollbackResolutionMessage = "Выполняется безопасная проверка сервера..."
            runCatching { resolveServerUpdateRollback(request, action) }
                .onSuccess { message ->
                    rollbackResolutionMessage = message
                    TunnelManager.addDeploySuccessLog(message)
                    Toast.makeText(context, message, Toast.LENGTH_LONG).show()
                    pendingDeployRequest = null
                    existingInstallInfo = null
                    startDeployCheck(request)
                }
                .onFailure { error ->
                    val message = friendlyDeployError(error, "восстановление после обновления")
                    rollbackResolutionMessage = message
                    TunnelManager.addDeployErrorLog("Страховочная копия обновления: $message")
                }
            rollbackResolutionBusy = false
        }
    }


    fun currentOutboundTarget(): OutboundSshTarget? {
        if (!primarySshAccessReady) {
            outboundStatus = primarySshAccessIssue
                ?: "Проверьте доступ к серверу в настройках SSH."
            outboundStatusOwner = outboundDialog?.name
            return null
        }
        val effectiveLogin = if (login.isBlank()) "root" else login
        return OutboundSshTarget(
            host = ip.trim(),
            user = effectiveLogin,
            pass = password,
            privateKey = sshCredentials.privateKey,
            keyPassphrase = sshCredentials.privateKeyPassphrase,
            allowPasswordAuthentication = sshCredentials.allowPasswordAuthentication,
            port = primarySshPort,
            mainPassword = savedMainPass,
        )
    }

    fun refreshTunCandidates() {
        if (tunCandidatesBusy || outboundBusy) return
        val target = currentOutboundTarget() ?: return
        val requestTargetKey = outboundTargetKey
        tunCandidatesBusy = true
        outboundStatus = "Ищу доступные TUN-интерфейсы на сервере..."
        outboundStatusOwner = OutboundDialog.TunInterface.name
        val capture = RemoteCommandCapture(listOf(target.pass, savedMainPass, localProxyPasswordInput, externalProxyPasswordInput, wireGuardExitPasswordInput))
        var feedbackCategory = RemoteLogCategory.Info
        scope.launch(remoteCommandOutputCapture.asContextElement(capture)) {
            try {
                val candidates = discoverTunInterfaces(target)
                if (currentOutboundTargetKey != requestTargetKey) return@launch
                if (candidates.isEmpty()) feedbackCategory = RemoteLogCategory.Warning
                tunCandidates = candidates
                outboundStatus = if (candidates.isEmpty()) {
                    "Автоматически определить TUN-интерфейсы не удалось. Введите точное имя вручную."
                } else {
                    "Найдено TUN-интерфейсов: ${candidates.size}. Выберите подходящий или введите другое имя вручную."
                }
                outboundStatusOwner = OutboundDialog.TunInterface.name
            } catch (e: Exception) {
                capture.append(e.message.orEmpty())
                feedbackCategory = RemoteLogCategory.Error
                if (currentOutboundTargetKey != requestTargetKey) return@launch
                tunCandidates = emptyList()
                outboundStatus = "Не удалось получить список TUN-интерфейсов: ${outboundErrorSummary(capture.sanitize(friendlyDeployError(e, "поиск TUN-интерфейсов")))}. Имя можно ввести вручную."
                outboundStatusOwner = OutboundDialog.TunInterface.name
            } finally {
                if (currentOutboundTargetKey == requestTargetKey) {
                    outboundStatus = capture.sanitize(outboundStatus)
                    outboundFeedback = OutboundActionFeedback(outboundStatus, feedbackCategory, capture.text())
                }
                if (currentOutboundTargetKey == requestTargetKey) tunCandidatesBusy = false
            }
        }
    }

    fun acceptOutboundSnapshot(requestTargetKey: String, snapshot: OutboundServerSnapshot): Boolean {
        if (currentOutboundTargetKey != requestTargetKey) return false
        outboundSnapshot = snapshot
        outboundLastCheckAttemptAt = snapshot.checkedAtMillis
        outboundLastCheckError = ""
        outboundAutoCheckedTargetKey = requestTargetKey
        OutboundProcessCache.put(
            requestTargetKey,
            OutboundProcessSnapshot(
                snapshot = snapshot,
                lastCheckAttemptAt = snapshot.checkedAtMillis,
                lastCheckError = "",
                attempted = true
            )
        )
        return true
    }

    fun recordOutboundCheckFailure(requestTargetKey: String, error: Throwable) {
        if (currentOutboundTargetKey != requestTargetKey) return
        // Сохраняем последнее подтверждённое состояние: карточка всё равно
        // показывает ошибку проверки, а TUN-монитор сможет повторить опрос
        // после временного сбоя SSH вместо молчаливой остановки наблюдения.
        val lastConfirmedSnapshot = outboundSnapshot
        outboundLastCheckAttemptAt = System.currentTimeMillis()
        outboundLastCheckError = friendlyDeployError(error, "выходной IP")
        outboundAutoCheckedTargetKey = requestTargetKey
        OutboundProcessCache.put(
            requestTargetKey,
            OutboundProcessSnapshot(
                snapshot = lastConfirmedSnapshot,
                lastCheckAttemptAt = outboundLastCheckAttemptAt,
                lastCheckError = outboundLastCheckError,
                attempted = true
            )
        )
    }

    fun refreshOutboundSnapshot(showStatus: Boolean = true) {
        if (outboundBusy || outboundSnapshotBusy) return
        val target = currentOutboundTarget() ?: return
        val requestTargetKey = outboundTargetKey
        outboundAutoCheckedTargetKey = requestTargetKey
        OutboundProcessCache.put(
            requestTargetKey,
            OutboundProcessSnapshot(
                snapshot = outboundSnapshot,
                lastCheckAttemptAt = outboundLastCheckAttemptAt,
                lastCheckError = "",
                attempted = true
            )
        )
        outboundSnapshotBusy = true
        outboundLastCheckError = ""
        if (showStatus) {
            outboundStatus = "Проверяю, какой выходной IP/прокси сейчас активен на сервере..."
            outboundStatusOwner = null
        }
        val capture = RemoteCommandCapture(listOf(target.pass, savedMainPass, localProxyPasswordInput, externalProxyPasswordInput, wireGuardExitPasswordInput))
        var feedbackCategory = RemoteLogCategory.Info
        scope.launch(remoteCommandOutputCapture.asContextElement(capture)) {
            try {
                val snapshot = readOutboundServerSnapshot(context, target)
                val accepted = acceptOutboundSnapshot(requestTargetKey, snapshot)
                if (showStatus && accepted) {
                    outboundStatus = outboundServerStateSummary(snapshot)
                    outboundStatusOwner = null
                }
            } catch (e: Exception) {
                capture.append(e.message.orEmpty())
                feedbackCategory = RemoteLogCategory.Error
                recordOutboundCheckFailure(requestTargetKey, e)
                if (showStatus && currentOutboundTargetKey == requestTargetKey) {
                    outboundStatus = "Не удалось прочитать состояние выходного IP: ${outboundErrorSummary(capture.sanitize(friendlyDeployError(e, "выходной IP")))}"
                    outboundStatusOwner = null
                }
                DeployManager.writeError("Outbound state refresh failed: ${e.message}")
            } finally {
                if (currentOutboundTargetKey == requestTargetKey && showStatus) {
                    outboundStatus = capture.sanitize(outboundStatus)
                    outboundFeedback = OutboundActionFeedback(outboundStatus, feedbackCategory, capture.text())
                }
                outboundSnapshotBusy = false
                DeployManager.updateProgress(0f, "")
            }
        }
    }

    fun runOutboundAction(
        title: String,
        preflightRouteMode: String? = null,
        onSuccess: (() -> Unit)? = null,
        action: suspend (OutboundSshTarget) -> String
    ) {
        val owner = outboundDialog?.name
        val target = currentOutboundTarget() ?: return
        val requestTargetKey = outboundTargetKey
        outboundBusy = true
        outboundSnapshotBusy = true
        outboundProgressActive = true
        outboundActionTitle = title
        DeployManager.updateProgress(0.02f, title)
        outboundStatus = "$title..."
        outboundStatusOwner = owner
        val capture = RemoteCommandCapture(listOf(target.pass, savedMainPass, localProxyPasswordInput, externalProxyPasswordInput, wireGuardExitPasswordInput))
        outboundFeedback = null
        scope.launch(remoteCommandOutputCapture.asContextElement(capture)) {
            try {
                if (preflightRouteMode != null) {
                    DeployManager.updateProgress(0.04f, "Проверяю текущий выход перед переключением...")
                    val before = readOutboundServerSnapshot(context, target, reportProgress = false)
                    if (!acceptOutboundSnapshot(requestTargetKey, before)) return@launch
                    before.routeConflictMessage?.let { conflict ->
                        outboundStatus = "Установка остановлена. $conflict"
                        outboundFeedback = OutboundActionFeedback(outboundStatus, RemoteLogCategory.Warning, capture.text())
                        TunnelManager.addDeployMessageLog(outboundStatus, warning = true)
                        outboundStatusOwner = owner
                        return@launch
                    }
                }

                val actionResult = action(target).ifBlank { "$title: готово" }
                val afterSnapshot = runCatching {
                    readOutboundServerSnapshot(context, target, reportProgress = false)
                }.onSuccess {
                    acceptOutboundSnapshot(requestTargetKey, it)
                }.onFailure {
                    recordOutboundCheckFailure(requestTargetKey, it)
                }.getOrNull()
                val afterWarning = afterSnapshot?.routeConflictMessage
                    ?: afterSnapshot?.outboundModeMismatchWarning()
                    ?: if (afterSnapshot == null) "Действие завершено, но обновить состояние сервера не удалось. Повторите проверку." else null
                val resultText = listOfNotNull(
                    actionResult,
                    afterWarning?.let { "Проверьте сервер: $it" }
                ).joinToString("\n")
                if (capture.text().isBlank()) capture.append(actionResult)
                val warning = afterWarning != null || actionResult.lineSequence().any {
                    classifyRemoteCommandLine(it).category == RemoteLogCategory.Warning
                }
                outboundStatus = outboundResultSummary(capture.sanitize(resultText))
                outboundFeedback = OutboundActionFeedback(
                    outboundStatus, if (warning) RemoteLogCategory.Warning else RemoteLogCategory.Info, capture.text()
                )
                outboundStatusOwner = owner
                TunnelManager.addDeployMessageLog(outboundStatus, warning)
                onSuccess?.invoke()
            } catch (e: Exception) {
                val friendly = outboundErrorSummary(capture.sanitize(friendlyDeployError(e, "выходной IP")))
                capture.append(e.message.orEmpty())
                outboundStatus = friendly
                outboundFeedback = OutboundActionFeedback(friendly, RemoteLogCategory.Error, capture.text())
                outboundStatusOwner = owner
                DeployManager.writeError("Ошибка действия «$title»: $friendly")
                TunnelManager.addDeployErrorLog("$title: $friendly")
            } finally {
                outboundBusy = false
                outboundSnapshotBusy = false
                outboundProgressActive = false
                outboundActionTitle = ""
                DeployManager.updateProgress(0f, "")
            }
        }
    }

    fun applyOutboundSnapshot(snapshot: OutboundServerSnapshot) {
        snapshot.localProxyPort.takeIf { it.isNotBlank() }?.let { localProxyPortInput = it }
        snapshot.localProxyLogin.takeIf { it.isNotBlank() }?.let { localProxyLoginInput = it }
        snapshot.localProxyPassword.takeIf { it.isNotBlank() }?.let { localProxyPasswordInput = it }

        snapshot.externalProxyKindName.takeIf { name -> ProxyKind.entries.any { it.name == name } }?.let {
            externalProxyKindName = it
        }
        snapshot.externalProxyHost.takeIf { it.isNotBlank() }?.let { externalProxyHostInput = it }
        snapshot.externalProxyPort.takeIf { it.isNotBlank() }?.let { externalProxyPortInput = it }
        snapshot.externalProxyLogin.takeIf { it.isNotBlank() }?.let { externalProxyLoginInput = it }
        snapshot.externalProxyPassword.takeIf { it.isNotBlank() }?.let { externalProxyPasswordInput = it }

        snapshot.wireGuardExitHost.takeIf { it.isNotBlank() }?.let { wireGuardExitHostInput = it }
        snapshot.wireGuardExitSshPort.takeIf { it.isNotBlank() }?.let { wireGuardExitSshPortInput = it }
        snapshot.wireGuardExitUser.takeIf { it.isNotBlank() }?.let { wireGuardExitUserInput = it }
        snapshot.wireGuardExitPassword.takeIf { it.isNotBlank() }?.let { wireGuardExitPasswordInput = it }
        snapshot.wireGuardExitPort.takeIf { it.isNotBlank() }?.let { wireGuardExitPortInput = it }
        snapshot.wireGuardExitDns.takeIf { it.isNotBlank() }?.let { wireGuardExitDnsInput = it }
        snapshot.warpMtu.takeIf { raw -> raw.toIntOrNull()?.let { it in 1280..1500 } == true }
            ?.let { freeWarpMtuInput = it }
        snapshot.tunInterface.takeIf { it.isNotBlank() }?.let { tunInterfaceInput = it }

        if (snapshot.importedWireGuardConfig.isNotBlank()) {
            importedWgConfigText = snapshot.importedWireGuardConfig
        }

        val restoredDialog = snapshot.preferredDialog()
        outboundDialog = restoredDialog
        outboundStatusOwner = restoredDialog?.name
    }

    fun restoreOutboundFromServer() {
        val target = currentOutboundTarget() ?: return
        val requestTargetKey = outboundTargetKey
        outboundBusy = true
        outboundSnapshotBusy = true
        outboundProgressActive = true
        outboundActionTitle = "Читаю выходной IP с сервера"
        outboundStatus = "Читаю настройки выходного IP и прокси с сервера..."
        outboundStatusOwner = null
        DeployManager.updateProgress(0.02f, "Читаю настройки выходного IP и прокси с сервера...")
        val capture = RemoteCommandCapture(listOf(target.pass, savedMainPass, localProxyPasswordInput, externalProxyPasswordInput, wireGuardExitPasswordInput))
        var feedbackCategory = RemoteLogCategory.Info
        scope.launch(remoteCommandOutputCapture.asContextElement(capture)) {
            try {
                val snapshot = readOutboundServerSnapshot(context, target)
                if (!acceptOutboundSnapshot(requestTargetKey, snapshot)) return@launch
                applyOutboundSnapshot(snapshot)
                outboundStatus = outboundRestoreSummary(snapshot)
            } catch (e: Exception) {
                capture.append(e.message.orEmpty())
                feedbackCategory = RemoteLogCategory.Error
                recordOutboundCheckFailure(requestTargetKey, e)
                outboundStatus = "Не удалось прочитать настройки выходного IP с сервера: ${outboundErrorSummary(capture.sanitize(friendlyDeployError(e, "выходной IP")))}"
                outboundStatusOwner = null
                DeployManager.writeError("Outbound profile restore failed: ${e.message}")
            } finally {
                if (currentOutboundTargetKey == requestTargetKey) {
                    outboundStatus = capture.sanitize(outboundStatus)
                    outboundFeedback = OutboundActionFeedback(outboundStatus, feedbackCategory, capture.text())
                }
                outboundBusy = false
                outboundSnapshotBusy = false
                outboundProgressActive = false
                outboundActionTitle = ""
                DeployManager.updateProgress(0f, "")
            }
        }
    }

    fun runServerDiagnostics() {
        val issue = primarySshAccessIssue
        val effectiveLogin = if (login.isBlank()) "root" else login
        val diagnosticsProfile = activeProfile
        val diagnosticsProfileName = vpnProfileDisplayName(activeProfile, profileNames)
        val diagnosticsTargetKey = outboundTargetKey
        val diagnosticsRunToken = serverDiagnosticsRunToken + 1L
        serverDiagnosticsRunToken = diagnosticsRunToken
        if (issue != null) {
            serverDiagnosticsReport = serverDiagnosticsErrorReport(
                title = "SSH-доступ",
                status = "не готов",
                details = issue,
                recommendation = "Откройте SSH в «Деплой», исправьте адрес, порт или способ входа, затем повторите диагностику.",
                profileName = diagnosticsProfileName,
                profileIndex = diagnosticsProfile
            )
            return
        }
        serverDiagnosticsJob?.cancel()
        val target = OutboundSshTarget(
            host = ip.trim(),
            user = effectiveLogin,
            pass = password,
            privateKey = sshCredentials.privateKey,
            keyPassphrase = sshCredentials.privateKeyPassphrase,
            allowPasswordAuthentication = sshCredentials.allowPasswordAuthentication,
            port = primarySshPort,
            mainPassword = savedMainPass,
        )
        serverDiagnosticsBusy = true
        Toast.makeText(context, "Выполняется диагностика сервера", Toast.LENGTH_SHORT).show()
        serverDiagnosticsJob = scope.launch {
            val report = try {
                withTimeout(95_000L) {
                    collectServerDiagnostics(
                        target = target,
                        selectedAuthMode = selectedSshAuthMode,
                        profileName = diagnosticsProfileName,
                        profileIndex = diagnosticsProfile,
                        expectedDtlsPort = savedServerDtlsPort,
                        expectedWgPort = savedServerWgPort,
                        expectedClientPort = savedListenPort,
                        connectionProfile = runCatching { settingsStore.tunnelProfileSnapshot(diagnosticsProfile) }.getOrNull(),
                    )
                }
            } catch (error: TimeoutCancellationException) {
                serverDiagnosticsErrorReport(
                    title = "Серверная диагностика",
                    status = "время ожидания истекло",
                    details = "Проверка не завершилась за 95 секунд. SSH-канал остановлен; состояние сервера не изменено.",
                    recommendation = "Повторите проверку при стабильном соединении. Если ошибка сохраняется, проверьте доступ к VPS без другого VPN.",
                    profileName = diagnosticsProfileName,
                    profileIndex = diagnosticsProfile,
                )
            } catch (error: CancellationException) {
                throw error
            } catch (error: Exception) {
                serverDiagnosticsErrorReport(
                    title = "Серверная диагностика",
                    status = "не удалось",
                    details = friendlyDeployError(error, "диагностика сервера"),
                    recommendation = "Проверьте логин, пароль или SSH-ключ, порт SSH и доступность сервера из сети.",
                    profileName = diagnosticsProfileName,
                    profileIndex = diagnosticsProfile
                )
            } finally {
                if (serverDiagnosticsRunToken == diagnosticsRunToken) {
                    serverDiagnosticsBusy = false
                    serverDiagnosticsJob = null
                }
            }
            if (
                serverDiagnosticsRunToken == diagnosticsRunToken &&
                currentActiveProfile == diagnosticsProfile &&
                currentOutboundTargetKey == diagnosticsTargetKey
            ) {
                serverDiagnosticsReport = report
            }
        }
    }

    fun cancelServerDiagnostics() {
        if (!serverDiagnosticsBusy) return
        serverDiagnosticsRunToken += 1L
        serverDiagnosticsBusy = false
        serverDiagnosticsJob?.cancel()
        serverDiagnosticsJob = null
        Toast.makeText(context, "Диагностика сервера отменена", Toast.LENGTH_SHORT).show()
    }

    fun openOutboundDialog(dialog: OutboundDialog) {
        outboundStatus = ""
        outboundStatusOwner = dialog.name
        outboundDialog = dialog
        if (dialog == OutboundDialog.TunInterface) {
            refreshOutboundSnapshot(showStatus = false)
            if (tunCandidates.isEmpty()) {
                refreshTunCandidates()
            }
        }
    }

    fun dialogStatus(dialog: OutboundDialog): String =
        if (outboundStatusOwner == dialog.name) outboundStatus else ""

    LaunchedEffect(
        visible,
        outboundSectionExpanded,
        outboundTargetKey,
        outboundBusy,
        outboundSnapshotBusy,
        primarySshAccessReady,
        outboundAutoCheckedTargetKey
    ) {
        if (shouldAutoRefreshOutboundState(
                expanded = visible && outboundSectionExpanded == true,
                outboundBusy = outboundBusy,
                snapshotBusy = outboundSnapshotBusy,
                hostValid = isServerAddressValid,
                hasSshAuthentication = primarySshAccessReady,
                targetKey = outboundTargetKey,
                checkedTargetKey = outboundAutoCheckedTargetKey
            )
        ) {
            refreshOutboundSnapshot(showStatus = false)
        }
    }

    LaunchedEffect(
        visible,
        outboundSectionExpanded,
        outboundDialog,
        outboundSnapshot?.mode,
        outboundTargetKey,
        primarySshAccessReady,
    ) {
        if (!shouldPollTunOutboundState(
                visible = visible,
                expanded = outboundSectionExpanded == true,
                dialog = outboundDialog,
                mode = outboundSnapshot?.mode,
                hasSshAuthentication = primarySshAccessReady,
            )
        ) return@LaunchedEffect
        while (true) {
            kotlinx.coroutines.delay(TUN_STATE_POLL_INTERVAL_MS)
            refreshOutboundSnapshot(showStatus = false)
        }
    }

    Box(modifier = modifier.fillMaxSize()) {
    Column(
        modifier = Modifier.fillMaxSize()
            .focusGroup()
            .padding(16.dp)
            .onGloballyPositioned {
                deployViewportTopInWindow = it.boundsInWindow().top
            }
            .verticalScroll(deployScrollState),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Text(
            "Настройки сервера (${vpnProfileDisplayName(activeProfile, profileNames)})",
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)
                .wrapContentHeight(Alignment.CenterVertically)
                .onGloballyPositioned { onProfileHeaderBounds(it.boundsInWindow()) },
            style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.Bold),
            color = MaterialTheme.colorScheme.onSurface
        )

        if (
            serverMigrationState?.profileIndex == activeProfile &&
            serverMigrationState?.profileUpdateRequired == true &&
            hasManagedServerCredentials(
                host = savedIp,
                sshAuthMode = selectedSshAuthMode,
                sshPassword = savedPassword,
                mainPassword = savedMainPass,
                sshPrivateKey = savedSshPrivateKey
            )
        ) {
            ServerMigrationNoticeCard(vpnProfileDisplayName(activeProfile, profileNames))
        }

        val importCanProvideMainPassword = selectedImportMode == ServerImportMode.Replace &&
            selectedImportBackup?.mainPassword?.isNotBlank() == true
        val deploySecretsReady = savedMainPass.isNotBlank() || importCanProvideMainPassword
        val serverWorkflowBusy = isDeploying || isCheckingExistingInstall || serverDiagnosticsBusy || migrationBusy || existingConnectBusy || openingSetup || serverSettings == null || ownerTunnelSnapshot?.profileIndex != activeProfile
        val selectedSettingsReady = if (serverAction == "install") deploySecretsReady else savedMainPass.isNotBlank()
        val updateCandidate = offersServerUpdate(setupCompleted, primarySshAccessReady, savedMainPass)
        AppSectionCard(
            modifier = Modifier.onGloballyPositioned { onProfileHeaderBoundary(it.boundsInWindow().top) },
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Row(Modifier.weight(1f), verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        if (serverAction == "install") "Установка на сервер" else "Подключение к серверу",
                        modifier = Modifier.weight(1f, fill = false),
                        style = MaterialTheme.typography.titleSmall,
                        fontWeight = FontWeight.Bold,
                    )
                    HintIconButton(hint = "Установка и подключение: справка", onClick = { showServerWorkflowHelp = true }, modifier = Modifier.size(36.dp).remoteHelpFocus()) {
                        Icon(Icons.AutoMirrored.Filled.HelpOutline, "Установка и подключение: справка", Modifier.size(20.dp))
                    }
                }
                CheckActionIcon(
                    checking = serverDiagnosticsBusy,
                    enabled = serverDiagnosticsBusy || !serverWorkflowBusy,
                    idleIcon = Icons.Default.Search,
                    description = "Проверить сервер",
                    cancelDescription = "Остановить проверку сервера",
                    onClick = { if (serverDiagnosticsBusy) cancelServerDiagnostics() else runServerDiagnostics() },
                )
                HintIconButton(hint = "Удаление сервера: открыть подтверждение",
                    onClick = { showUninstallDialog = true },
                    enabled = !serverWorkflowBusy && primarySshAccessReady,
                    modifier = Modifier.size(40.dp).remoteIconButtonFocus(enabled = !serverWorkflowBusy && primarySshAccessReady),
                ) {
                    Icon(Icons.Default.Delete, "Удаление сервера: открыть подтверждение", Modifier.size(20.dp))
                }
            }
            if (serverDiagnosticsBusy) {
                Text(
                    "Проверяю VPS. Обычно это занимает до минуты; проверка остановится через 95 секунд. Чтобы отменить её раньше, нажмите ×.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                listOf("install" to "Установить", "connect" to "Подключить").forEachIndexed { index, (mode, label) ->
                    SegmentedButton(
                        selected = serverAction == mode,
                        onClick = { serverAction = mode },
                        enabled = !serverWorkflowBusy,
                        shape = SegmentedButtonDefaults.itemShape(index, 2),
                        icon = { StableSegmentedButtonIcon(selected = serverAction == mode) },
                    ) {
                        Text(label, maxLines = 1, textAlign = TextAlign.Center)
                    }
                }
            }
            Text(
                if (serverAction == "install") "Установка или обновление TARVIS на своём сервере."
                else "Получение настроек готового сервера без его изменения.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            ServerSshConnectionRow(
                host = ip, port = primarySshPort, authMode = selectedSshAuthMode,
                accessReady = primarySshAccessReady, settingsReady = selectedSettingsReady,
                busy = serverWorkflowBusy, installMode = serverAction == "install",
                onAccess = { showServerAccessDialog = true }, onSettings = { showSecretsDialog = true },
            )
            ServerConnectionAddressNotice(settingsStore, activeProfile, ip, serverAction == "connect")
            if ((!primarySshAccessReady || !selectedSettingsReady) && (setupCompleted || serverAction == "connect" || selectedImportBackup != null)) {
                Text(
                    when {
                        !primarySshAccessReady -> primarySshAccessIssue ?: "Заполните настройки SSH."
                        serverAction == "install" -> "Укажите главный пароль в параметрах установки."
                        else -> "Укажите главный пароль администратора в параметрах подключения."
                    },
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.error,
                )
            }
            if (serverAction == "install") {
                if (setupOpenError.isNotBlank()) InlineActionMessage(setupOpenError)
                if (!updateCandidate && selectedImportBackup == null) {
                    Button(onClick = { openSetup() }, enabled = !serverWorkflowBusy,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 50.dp), shape = RoundedCornerShape(16.dp)) {
                        Text(
                            if (ip.isBlank() && savedIp.isBlank() && savedPassword.isBlank() &&
                                savedSshPrivateKey.isBlank() && savedPeer.isBlank() &&
                                savedConnectionPassword.isBlank() && savedVkHashes.isBlank() &&
                                savedMainPass.isBlank() && savedAdminId.isBlank() && savedBotToken.isBlank()
                            ) "Установка сервера" else "Настроить сервер",
                            fontWeight = FontWeight.Bold,
                        )
                    }
                    Text("Мастер поможет установить TARVIS и проверит, есть ли на VPS прежние данные. Готовый сервер можно подключить кнопкой «Подключить» выше.", style = MaterialTheme.typography.bodySmall)
                } else Button(
                    onClick = {
                        if (!primarySshAccessReady || !deploySecretsReady) return@Button
                        val effectiveLogin = if (login.isBlank()) "root" else login
                        val effectiveDtlsPort = if (savedManualPorts) savedServerDtlsPort.coerceIn(1, 65535) else 56000
                        val effectiveWgPort = if (savedManualPorts) savedServerWgPort.coerceIn(1, 65535) else 56001
                        val effectiveLocalPort = if (savedManualPorts) savedListenPort.coerceIn(1, 65535) else 9000
                        val importBackup = selectedImportBackup
                        val effectiveMainPass = savedMainPass.ifBlank {
                            if (selectedImportMode == ServerImportMode.Replace) importBackup?.mainPassword.orEmpty() else ""
                        }
                        val request = DeployRequest(
                            host = ip.trim(),
                            user = effectiveLogin,
                            pass = password,
                            privateKey = sshCredentials.privateKey,
                            keyPassphrase = sshCredentials.privateKeyPassphrase,
                            allowPasswordAuthentication = sshCredentials.allowPasswordAuthentication,
                            sshPort = primarySshPort,
                            mainPass = effectiveMainPass,
                            adminId = if (pendingBotAction == 1) savedAdminId else "",
                            botToken = if (pendingBotAction == 1) savedBotToken else "",
                            dtlsPort = effectiveDtlsPort,
                            wgPort = effectiveWgPort,
                            localPort = effectiveLocalPort,
                            dns1 = dns1,
                            dns2 = dns2,
                            disableBot = pendingBotAction == 2
                        )
                        pendingBotAction = 0 // This selection belongs to this operation only.
                        if (selectedImportBackup != null) {
                            pendingDeployImportRequest = request
                        } else {
                            startDeployCheck(request, requireExistingServer = true)
                        }
                    },
                    modifier = Modifier.fillMaxWidth().heightIn(min = 50.dp),
                    shape = RoundedCornerShape(16.dp),
                    colors = ButtonDefaults.buttonColors(contentColor = MaterialTheme.colorScheme.onPrimary),
                    enabled = !serverWorkflowBusy && primarySshAccessReady && deploySecretsReady,
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp)
                ) {
                    if (isDeploying || isCheckingExistingInstall) {
                        CircularProgressIndicator(modifier = Modifier.size(18.dp), color = MaterialTheme.colorScheme.onPrimary, strokeWidth = 2.dp)
                    } else {
                        Icon(Icons.Default.CloudUpload, null, Modifier.size(18.dp))
                    }
                    Spacer(Modifier.width(6.dp))
                    Text(
                        when {
                            isDeploying -> "Установка"
                            isCheckingExistingInstall -> "Проверка..."
                            else -> if (selectedImportBackup != null) "Установить" else "Обновить сервер"
                        },
                        fontWeight = FontWeight.Bold,
                        textAlign = TextAlign.Center
                    )
                }
                if (updateCandidate && selectedImportBackup == null && !serverWorkflowBusy) {
                    TextButton(onClick = { openSetup() }, modifier = Modifier.fillMaxWidth()) {
                        Text("Изменить настройки")
                    }
                }
                if (isCheckingExistingInstall || (isDeploying && !migrationBusy)) {
                    DeployProgressPanel(
                        title = if (isCheckingExistingInstall) "Проверяю сервер перед установкой..." else currentStep,
                        progress = animatedProgress,
                        determinate = !isCheckingExistingInstall
                    )
                }

                if (!isDeploying &&
                    !isCheckingExistingInstall &&
                    lastDeployResult.isNotBlank() &&
                    !lastDeployResult.equals("success", ignoreCase = true)
                ) {
                    DeployResultPanel(
                        result = lastDeployResult,
                        lastStep = currentStep
                    )
                }

                if (showSuccessBanner && successProfile == activeProfile) {
                    DeploySuccessBanner(
                        successCountdown = successCountdown,
                        serverVersion = installedServerVersion,
                        openTunnelAfterCountdown = firstInstallTunnelProfile == activeProfile
                    )
                }
            } else {
                Button(
                    onClick = {
                        if (!primarySshAccessReady) {
                            updateExistingConnectStatus(primarySshAccessIssue
                                ?: "Проверьте доступ к серверу в настройках SSH.")
                            return@Button
                        }
                        if (savedMainPass.isBlank()) {
                            updateExistingConnectStatus("Укажите главный пароль администратора в параметрах сервера, затем повторите подключение.")
                            return@Button
                        }
                        val connectProfile = activeProfile
                        val connectTargetKey = outboundTargetKey
                        val target = OutboundSshTarget(ip.trim(), login.ifBlank { "root" }, sshCredentials.password,
                            sshCredentials.privateKey, sshCredentials.privateKeyPassphrase, sshCredentials.allowPasswordAuthentication,
                            primarySshPort, savedMainPass)
                        val localProfile = currentOwnerProfile()
                        val localPeer = savedPeer
                        val localPassword = savedConnectionPassword
                        val localAdminId = savedAdminId
                        val localBotToken = savedBotToken
                        val localDns1 = dns1
                        val localDns2 = dns2
                        existingConnectBusy = true
                        updateExistingConnectStatus("Проверяю главный пароль и читаю настройки сервера...")
                        scope.launch {
                            try {
                                val connection = readExistingServerConnection(
                                    host = target.host,
                                    user = target.user,
                                    credentials = target.credentials,
                                    port = target.port,
                                    adminMainPassword = target.mainPassword
                                )
                                if (currentActiveProfile != connectProfile || currentOutboundTargetKey != connectTargetKey) return@launch
                                val serverProfile = connection.adminProfile
                                val diffLines = existingConnectionDiffLines(
                                    connection = connection,
                                    localPeer = localPeer,
                                    localConnectionPassword = localPassword,
                                    localAdminId = localAdminId,
                                    localBotToken = localBotToken,
                                    localDns1 = localDns1,
                                    localDns2 = localDns2,
                                    localProfile = localProfile
                                )
                                if (diffLines.isNotEmpty()) {
                                    pendingExistingConnectionApply = PendingExistingConnectionApply(
                                        connection = connection,
                                        profileIndex = connectProfile,
                                        target = target,
                                        accessKey = connectTargetKey,
                                        localProfile = localProfile,
                                        serverProfile = serverProfile,
                                        diffLines = diffLines
                                    )
                                    updateExistingConnectStatus("Данные сервера отличаются от локальных полей. Проверьте изменения перед восстановлением.")
                                } else {
                                    val profile = if (serverProfile.hasSavedFields) serverProfile else localProfile
                                    val source = if (serverProfile.hasSavedFields) OwnerProfileSource.Server else OwnerProfileSource.LocalOnly
                                    applyExistingConnection(connection, connectProfile, target, profile, source)
                                }
                            } catch (e: Exception) {
                                if (currentActiveProfile != connectProfile || currentOutboundTargetKey != connectTargetKey) return@launch
                                updateExistingConnectStatus("Ошибка подключения к готовому серверу: ${friendlyDeployError(e, "подключение")}")
                                DeployManager.writeError("Existing server connect error: ${e.message}")
                            } finally {
                                existingConnectBusy = false
                            }
                        }
                    },
                    enabled = !serverWorkflowBusy && primarySshAccessReady && savedMainPass.isNotBlank(),
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                    shape = RoundedCornerShape(16.dp)
                ) {
                    if (existingConnectBusy) {
                        CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp)
                    } else {
                        Icon(Icons.Default.Key, contentDescription = null, modifier = Modifier.size(18.dp))
                    }
                    Spacer(Modifier.width(8.dp))
                    Text("Подключиться", fontWeight = FontWeight.SemiBold)
                }
                if (existingConnectStatus.isNotBlank()) {
                    InlineActionMessage(existingConnectStatus)
                }
            }
        }

        if (showServerAccessDialog) {
            SettingsDialogLayout(
                title = "Доступ к серверу",
                onDismiss = { showServerAccessDialog = false },
                onHelp = { showSshAuthHelp = true },
            ) {
                var loginFocused by remember { mutableStateOf(false) }
                var passwordFocused by remember { mutableStateOf(false) }
                var sshPortInput by rememberSaveable(activeProfile) { mutableStateOf(savedSshPort.ifBlank { "22" }) }
                val accessProfile = activeProfile
                fun saveAccess() {
                    existingConnectMessage = null
                    val host = ip.trim(); val user = login; val pass = password; val port = sshPortInput
                    val previousSave = accessSaveJob
                    accessSaveJob = scope.launch {
                        previousSave?.join()
                        settingsStore.saveServerAccess(accessProfile, host, user, pass, port)
                    }
                }
                Text("SSH-настройки сохраняются сразу и используются для управления сервером. Чтобы обновить VPN-профиль, после сохранения выберите «Подключить» и нажмите «Подключиться».",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                OutlinedTextField(
                    value = ip,
                    onValueChange = {
                        ip = it.filter { c -> !c.isWhitespace() }
                        saveAccess()
                    },
                    label = { Text("IP сервера или домен (без порта)") },
                    placeholder = { Text("site.ru или 1.2.3.4") },
                    singleLine = true,
                    isError = ip.isNotBlank() && !isServerAddressValid,
                    supportingText = {
                        if (ip.isNotBlank() && !isServerAddressValid) {
                            Text("Укажите домен или IPv4 без https://, без / и без порта")
                        }
                    },
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(16.dp),
                    enabled = !serverWorkflowBusy,
                )

                Text("Способ входа", style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.SemiBold)
                SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                    listOf("password" to "Пароль", "key" to "SSH-ключ").forEachIndexed { index, (mode, label) ->
                        SegmentedButton(
                            selected = selectedSshAuthMode == mode,
                            onClick = {
                                sshAuthMode = mode
                                updateExistingConnectStatus("")
                                val previousSave = accessSaveJob
                                accessSaveJob = scope.launch { previousSave?.join(); settingsStore.saveDeploySshAuthMode(mode, accessProfile) }
                            },
                            shape = SegmentedButtonDefaults.itemShape(index, 2),
                            enabled = !serverWorkflowBusy,
                            icon = {
                                StableSegmentedButtonIcon(selected = selectedSshAuthMode == mode)
                            },
                        ) {
                            Text(
                                label,
                                modifier = Modifier.fillMaxWidth(),
                                maxLines = 1,
                                textAlign = TextAlign.Center,
                            )
                        }
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    OutlinedTextField(
                        value = login,
                        onValueChange = {
                            login = it.filter { c -> !c.isWhitespace() }
                            saveAccess()
                        },
                        label = { Text("Логин") },
                        placeholder = { Text("root") },
                        singleLine = true,
                        visualTransformation = if (loginFocused) VisualTransformation.None else PasswordVisualTransformation(),
                        modifier = Modifier
                            .weight(1f)
                            .onFocusChanged { loginFocused = it.isFocused },
                        shape = RoundedCornerShape(16.dp),
                        enabled = !serverWorkflowBusy,
                    )
                    OutlinedTextField(
                        value = password,
                        onValueChange = {
                            password = it
                            saveAccess()
                        },
                        label = { Text(if (selectedSshAuthMode == "key") "Пароль sudo" else "Пароль SSH") },
                        placeholder = { Text(if (selectedSshAuthMode == "key") "необязательно" else "password") },
                        singleLine = true,
                        visualTransformation = if (passwordFocused) VisualTransformation.None else PasswordVisualTransformation(),
                        modifier = Modifier
                            .weight(1f)
                            .onFocusChanged { passwordFocused = it.isFocused },
                        shape = RoundedCornerShape(16.dp),
                        enabled = !serverWorkflowBusy,
                    )
                }

                if (selectedSshAuthMode == "key") {
                    OutlinedButton(
                        onClick = { showSshKeyDialog = true },
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                        shape = RoundedCornerShape(16.dp),
                        colors = ButtonDefaults.outlinedButtonColors(
                            containerColor = if (!hasSshAuthentication) MaterialTheme.colorScheme.errorContainer else MaterialTheme.colorScheme.surface,
                            contentColor = if (!hasSshAuthentication) MaterialTheme.colorScheme.onErrorContainer else MaterialTheme.colorScheme.onSurface
                        ),
                        border = BorderStroke(
                            1.dp,
                            if (!hasSshAuthentication) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.outline.copy(alpha = 0.5f)
                        )
                    ) {
                        Icon(Icons.Default.Key, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(
                            when {
                                savedSshPrivateKey.isNotBlank() && password.isNotBlank() -> "SSH-ключ добавлен · пароль sudo указан"
                                savedSshPrivateKey.isNotBlank() -> "SSH-ключ добавлен"
                                else -> "Добавить приватный SSH-ключ"
                            },
                            modifier = Modifier.weight(1f),
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }

                OutlinedTextField(
                    value = sshPortInput,
                    onValueChange = { value ->
                        sshPortInput = value.filter(Char::isDigit).take(5)
                        saveAccess()
                    },
                    label = { Text("Порт SSH") }, singleLine = true,
                    enabled = !serverWorkflowBusy,
                    placeholder = { Text("22") },
                    isError = sshPortInput.isNotBlank() && (sshPortInput.toIntOrNull() ?: 0) !in 1..65535,
                    modifier = Modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp),
                    keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Number),
                )
                primarySshAccessIssue?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall) }
            }
        }
        if (showFirstServerSetup && visible) {
            val setupProfile = activeProfile
            var reviewedLocalSettings by remember(setupProfile) {
                mutableStateOf<Pair<ServerAdminProfileInfo, OutboundProfileForms>?>(null)
            }
            FirstServerSetupDialog(
                initial = checkNotNull(setupInitial),
                onDismiss = { showFirstServerSetup = false },
                onProbe = { draft ->
                    check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Откройте настройку заново." }
                    val info = checkExistingInstall(draft.host.trim(), draft.user.ifBlank { "root" },
                        sshCredentialsForMode(draft.authMode, draft.sshPassword, draft.privateKey, draft.keyPassphrase),
                        draft.sshPort.ifBlank { "22" }.toInt(), "")
                    check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Откройте настройку заново." }
                    settingsStore.recordProfileServerInstallation(setupProfile, draft.host, draft.sshPort.ifBlank { "22" }.toInt(), info.hasInstalledServer)
                    classifyFirstServerSetup(info.hasAnyTrace, existingInstallOwnershipFromFlags(
                        info.standaloneManaged, info.androidDeployManaged, info.legacyAndroidDeployCandidate,
                        info.preservedAndroidData, info.incompleteAndroidDeployCandidate),
                        info.updateRollbackState !is ServerUpdateRollbackState.None)
                        ?: error("Найдены компоненты TARVIS неизвестного происхождения. Автоматическая установка заблокирована. Проверьте сервер по значку лупы; готовый сервер можно подключить без установки.")
                },
                onReview = { draft, kind ->
                    check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Откройте настройку заново." }
                    val request = draft.request()
                    val localSettings = currentOwnerProfile() to currentOutboundProfileForms()
                    reviewedLocalSettings = null
                    val info = checkExistingInstall(request.host, request.user,
                        SshCredentials(request.pass, request.privateKey, request.keyPassphrase, request.allowPasswordAuthentication),
                        request.sshPort, request.mainPass)
                    val currentKind = classifyFirstServerSetup(info.hasAnyTrace, existingInstallOwnershipFromFlags(
                        info.standaloneManaged, info.androidDeployManaged, info.legacyAndroidDeployCandidate,
                        info.preservedAndroidData, info.incompleteAndroidDeployCandidate),
                        info.updateRollbackState !is ServerUpdateRollbackState.None)
                    check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Откройте настройку заново." }
                    check(currentKind == kind) { "Состояние сервера изменилось. Вернитесь к шагу «Доступ» и проверьте VPS снова." }
                    settingsStore.recordProfileServerInstallation(setupProfile, request.host, request.sshPort, info.hasInstalledServer)
                    if (kind in setOf(ServerSetupKind.FRESH, ServerSetupKind.STANDALONE, ServerSetupKind.RECOVERY)) {
                        reviewedLocalSettings = localSettings
                        ServerSetupReview()
                    } else {
                        val ownerProfile = localSettings.first.copy(
                            listenPort = request.localPort,
                            ports = Triple(request.dtlsPort, request.wgPort, request.localPort).asPortsSpec()
                        )
                        val comparison = compareDeployWithServer(context, request, ownerProfile,
                            localSettings.second, info.accessDbExists)
                        check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Откройте настройку заново." }
                        check(comparison.checkError == null) {
                            "Не удалось сравнить настройки с сервером: ${comparison.checkError}. Повторите проверку перед установкой."
                        }
                        check(localSettings == (currentOwnerProfile() to currentOutboundProfileForms())) {
                            "Локальные настройки изменились. Повторите сравнение."
                        }
                        reviewedLocalSettings = localSettings
                        ServerSetupReview(comparison.overwriteLines, comparison.notes)
                    }
                },
                onInstall = { draft, kind ->
                    check(reviewedLocalSettings == (currentOwnerProfile() to currentOutboundProfileForms())) {
                        "Локальные настройки изменились. Повторите сравнение."
                    }
                    check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Откройте настройку заново." }
                    val request = draft.request()
                    settingsStore.saveServerSetup(setupProfile, request.host, request.user, draft.sshPassword, request.sshPort,
                        draft.privateKey, draft.keyPassphrase, draft.authMode, request.mainPass,
                        request.adminId.ifBlank { savedAdminId }, request.botToken.ifBlank { savedBotToken }, request.dns1, request.dns2,
                        request.dtlsPort, request.wgPort, request.localPort)
                    check(currentActiveProfile == setupProfile) { "Выбран другой профиль. Настройки сохранены в исходном профиле; установка не запущена." }
                    existingConnectMessage = null
                    ip = request.host; login = request.user; password = draft.sshPassword
                    dns1 = request.dns1; dns2 = request.dns2; sshAuthMode = draft.authMode
                    showFirstServerSetup = false
                    if (kind == ServerSetupKind.STANDALONE) serverAction = "connect"
                    else startDeployCheck(request)
                },
            )
        }
        ServerSetupCompletionSection(settingsStore, setupCompletion, activeProfile, visible,
            isDeploying, completionNavigation, otherServerWindowOpen)
        if (showServerWorkflowHelp) ServerWorkflowHelpDialog { showServerWorkflowHelp = false }

        pendingExistingConnectionApply?.let { pending ->
            BoundedAlertDialog(
                onDismissRequest = {
                    if (!existingConnectBusy) {
                        pendingExistingConnectionApply = null
                        updateExistingConnectStatus("Подключение без установки отменено: локальные данные не изменены. Сервер также не изменялся.")
                    }
                },
                title = {
                    DialogTitleWithClose(
                        title = "Данные отличаются",
                        onDismiss = {
                            pendingExistingConnectionApply = null
                            updateExistingConnectStatus("Подключение без установки отменено: локальные данные и сервер не изменены.")
                        },
                        enabled = !existingConnectBusy,
                        color = MaterialTheme.colorScheme.primary
                    )
                },
                text = {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(
                            "Подключение без установки заменит перечисленные локальные значения данными сервера. На сервер ничего записано не будет.",
                            style = MaterialTheme.typography.bodyMedium
                        )
                        HorizontalDivider()
                        pending.diffLines.forEach { line ->
                            Text("• $line", style = MaterialTheme.typography.bodySmall)
                        }
                        if (!pending.serverProfile.hasSavedFields) {
                            Text(
                                "На сервере нет сохранённого профиля владельца: поля «Туннеля» останутся локальными и не будут отправлены на сервер.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                    }
                },
                confirmButton = {
                    Button(
                        onClick = {
                            val selected = pending
                            pendingExistingConnectionApply = null
                            existingConnectBusy = true
                            updateExistingConnectStatus("Восстанавливаю данные с сервера в приложение...")
                            scope.launch {
                                try {
                                    check(currentActiveProfile == selected.profileIndex) { "Выбран другой профиль. Повторите подключение." }
                                    check(currentOutboundTargetKey == selected.accessKey) { "SSH-настройки изменились. Повторите подключение к серверу." }
                                    val source = if (selected.serverProfile.hasSavedFields) {
                                        OwnerProfileSource.Server
                                    } else {
                                        OwnerProfileSource.LocalOnly
                                    }
                                    applyExistingConnection(
                                        connection = selected.connection,
                                        profileIndex = selected.profileIndex,
                                        target = selected.target,
                                        profile = if (selected.serverProfile.hasSavedFields) selected.serverProfile else selected.localProfile,
                                        source = source
                                    )
                                } catch (e: Exception) {
                                    updateExistingConnectStatus("Ошибка восстановления данных: ${friendlyDeployError(e, "подключение")}")
                                    DeployManager.writeError("Existing server owner profile apply error: ${e.message}")
                                } finally {
                                    existingConnectBusy = false
                                }
                            }
                        },
                        enabled = !existingConnectBusy
                    ) { Text("Применить с сервера") }
                }
            )
        }

        clientsSectionExpanded?.let { clientsExpanded ->
            ServerClientsSection(
                host = ip.trim(),
                user = if (login.isBlank()) "root" else login,
                sshPassword = password,
                sshPrivateKey = sshCredentials.privateKey,
                sshKeyPassphrase = sshCredentials.privateKeyPassphrase,
                allowPasswordAuthentication = sshCredentials.allowPasswordAuthentication,
                sshPort = primarySshPort,
                mainPassword = savedMainPass,
                defaultPorts = "${if (savedManualPorts) savedServerDtlsPort else 56000},${if (savedManualPorts) savedServerWgPort else 56001},${if (savedManualPorts) savedListenPort else 9000}",
                adminProfile = currentOwnerProfile(),
                sourceProfileName = vpnProfileTransferName(activeProfile, profileNames),
                enabled = visible && !isDeploying && !isCheckingExistingInstall && !migrationBusy && !outboundBusy,
                hostValid = isServerAddressValid,
                expanded = clientsExpanded,
                modifier = Modifier.onGloballyPositioned {
                    clientsSectionTopInWindow = it.boundsInWindow().top
                },
                onExpandedChange = { expanded ->
                    clientsExpandedOverride = expanded
                    revealClientsRequested = expanded
                    scope.launch { settingsStore.saveDeployClientsSectionExpanded(expanded) }
                },
                onExpanded = {
                    revealClientsRequested = true
                }
            )
        }

        outboundSectionExpanded?.let { outboundExpanded ->
            OutboundRoutingSection(
                busy = outboundBusy,
                snapshot = outboundSnapshot,
                snapshotBusy = outboundSnapshotBusy,
                lastCheckAttemptAt = outboundLastCheckAttemptAt,
                lastCheckError = outboundLastCheckError,
                status = if (outboundDialog == null && outboundStatusOwner == null) outboundStatus else "",
                feedback = outboundFeedback,
                actionTitle = outboundActionTitle,
                accessIssue = primarySshAccessIssue,
                enabled = !isDeploying && !migrationBusy && !outboundBusy && !outboundSnapshotBusy,
                directEnabled = canReturnDirect(outboundSnapshot),
                expanded = outboundExpanded,
                modifier = Modifier.onGloballyPositioned {
                    outboundSectionTopInWindow = it.boundsInWindow().top
                },
                onToggleExpanded = {
                    val willExpand = !outboundExpanded
                    outboundExpandedOverride = willExpand
                    revealOutboundRequested = willExpand
                    scope.launch { settingsStore.saveDeployOutboundSectionExpanded(willExpand) }
                },
                onOpen = { openOutboundDialog(it) },
                onRestore = { restoreOutboundFromServer() },
                onRefreshState = { refreshOutboundSnapshot(showStatus = true) },
                onStatus = { runOutboundAction("Проверяю текущий выход TARVIS") { readOutboundStatus(it) } },
                onDirect = { runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) } }
            )
        }

        outboundDialog?.let { dialog ->
            when (dialog) {
                OutboundDialog.LocalProxy -> LocalProxyDialog(
                    busy = outboundBusy,
                    status = dialogStatus(OutboundDialog.LocalProxy),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    indicator = outboundModeIndicator(outboundSnapshot, OutboundDialog.LocalProxy),
                    portInput = localProxyPortInput,
                    loginInput = localProxyLoginInput,
                    passwordInput = localProxyPasswordInput,
                    stopEnabled = canStopLocalProxy(outboundSnapshot),
                    removeEnabled = canRemoveLocalProxy(outboundSnapshot),
                    onPortChanged = { localProxyPortInput = it },
                    onLoginChanged = { localProxyLoginInput = it },
                    onPasswordChanged = { localProxyPasswordInput = it },
                    onDismiss = { if (!outboundBusy) outboundDialog = null },
                    onInstall = { proxyPort, loginValue, passwordValue ->
                        val forms = currentOutboundProfileForms().copy(
                            localProxyPort = proxyPort.toString(),
                            localProxyLogin = loginValue,
                            localProxyPassword = passwordValue
                        )
                        runOutboundAction("Устанавливаю прокси на этом сервере") {
                            val result = installLocalProxy(context, it, proxyPort, loginValue, passwordValue)
                            val saveMessage = saveOutboundProfileMessage(context, it, forms, "Поля прокси сохранены на сервере для восстановления.")
                            "$result\n$saveMessage"
                        }
                    },
                    onCheck = { proxyPort, loginValue, passwordValue ->
                        runOutboundAction("Проверяю прокси на этом сервере") {
                            checkLocalProxy(context, it, proxyPort, loginValue, passwordValue)
                        }
                    },
                    onOpenWeb = { proxyPort ->
                        runCatching {
                            val url = "http://${ip.trim()}:${proxyPort + 2}/"
                            context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
                        }.onFailure {
                            outboundStatus = "Не удалось открыть браузер для веб-страницы 3proxy."
                            outboundStatusOwner = OutboundDialog.LocalProxy.name
                        }
                    },
                    onStop = {
                        runOutboundAction("Останавливаю прокси на этом сервере") { stopLocalProxy(it) }
                    },
                    onRemove = {
                        runOutboundAction(
                            title = "Удаляю прокси с этого сервера",
                            onSuccess = {
                                localProxyPortInput = ""
                                localProxyLoginInput = ""
                                localProxyPasswordInput = ""
                            }
                        ) { removeLocalProxy(it) }
                    }
                )
                OutboundDialog.ExternalProxy -> ExternalProxyDialog(
                    busy = outboundBusy,
                    status = dialogStatus(OutboundDialog.ExternalProxy),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    indicator = outboundModeIndicator(outboundSnapshot, OutboundDialog.ExternalProxy),
                    kind = ProxyKind.entries.firstOrNull { it.name == externalProxyKindName } ?: ProxyKind.Socks5,
                    hostInput = externalProxyHostInput,
                    portInput = externalProxyPortInput,
                    loginInput = externalProxyLoginInput,
                    passwordInput = externalProxyPasswordInput,
                    disableEnabled = canDisableOutboundDialog(outboundSnapshot, OutboundDialog.ExternalProxy),
                    deleteEnabled = canDeleteExternalProxy(outboundSnapshot),
                    onKindChanged = { externalProxyKindName = it.name },
                    onHostChanged = { externalProxyHostInput = it },
                    onPortChanged = { externalProxyPortInput = it },
                    onLoginChanged = { externalProxyLoginInput = it },
                    onPasswordChanged = { externalProxyPasswordInput = it },
                    onDismiss = { outboundDialog = null },
                    onCheck = { kind, hostValue, proxyPort, loginValue, passwordValue ->
                        runOutboundAction("Проверяю доступность внешнего TCP-прокси") {
                            checkExternalProxy(context, it, kind, hostValue, proxyPort, loginValue, passwordValue)
                        }
                    },
                    onEnable = { kind, hostValue, proxyPort, loginValue, passwordValue ->
                        val forms = currentOutboundProfileForms().copy(
                            externalProxyKindName = kind.name,
                            externalProxyHost = hostValue,
                            externalProxyPort = proxyPort.toString(),
                            externalProxyLogin = loginValue,
                            externalProxyPassword = passwordValue
                        )
                        runOutboundAction("Проверяю и включаю внешний TCP-прокси", preflightRouteMode = "external_proxy") {
                            val result = enableExternalProxy(context, it, kind, hostValue, proxyPort, loginValue, passwordValue)
                            val saveMessage = saveOutboundProfileMessage(context, it, forms, "Поля внешнего прокси сохранены на сервере для восстановления.")
                            "$result\n$saveMessage"
                        }
                    },
                    onDisable = {
                        runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) }
                    },
                    onDelete = {
                        runOutboundAction(
                            title = "Удаляю настройки внешнего TCP-прокси",
                            onSuccess = {
                                externalProxyKindName = ProxyKind.Socks5.name
                                externalProxyHostInput = ""
                                externalProxyPortInput = ""
                                externalProxyLoginInput = ""
                                externalProxyPasswordInput = ""
                            }
                        ) { deleteExternalProxy(it) }
                    }
                )
                OutboundDialog.TunInterface -> TunInterfaceDialog(
                    busy = outboundBusy,
                    candidatesBusy = tunCandidatesBusy,
                    status = dialogStatus(OutboundDialog.TunInterface),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    indicator = outboundModeIndicator(outboundSnapshot, OutboundDialog.TunInterface),
                    interfaceInput = tunInterfaceInput,
                    candidates = tunCandidates,
                    disableEnabled = canDisableOutboundDialog(outboundSnapshot, OutboundDialog.TunInterface),
                    checkEnabled = canCheckOutboundDialog(outboundSnapshot, OutboundDialog.TunInterface),
                    deleteEnabled = canDeleteTunInterface(outboundSnapshot),
                    onInterfaceChanged = { tunInterfaceInput = it.take(15) },
                    onRefreshCandidates = { refreshTunCandidates() },
                    onDismiss = { if (!outboundBusy && !tunCandidatesBusy) outboundDialog = null },
                    onEnable = { interfaceName ->
                        tunInterfaceInput = interfaceName
                        val forms = currentOutboundProfileForms().copy(tunInterface = interfaceName)
                        runOutboundAction(
                            title = "Включаю выход через TUN-интерфейс",
                            preflightRouteMode = "tun_interface"
                        ) {
                            val result = enableTunInterface(it, interfaceName)
                            val saveMessage = saveOutboundProfileMessage(
                                context,
                                it,
                                forms,
                                "Имя TUN-интерфейса сохранено на сервере для восстановления."
                            )
                            "$result\n$saveMessage"
                        }
                    },
                    onCheck = {
                        runOutboundAction("Проверяю выход через TUN-интерфейс") {
                            val snapshot = readOutboundServerSnapshot(context, it)
                            outboundSnapshot = snapshot
                            if (snapshot.mode == "tun_interface" && snapshot.tunHealthy) {
                                checkTunInterfaceExit(it, snapshot.tunInterface)
                            } else {
                                outboundDialogServerStateSummary(snapshot, OutboundDialog.TunInterface)
                            }
                        }
                    },
                    onDisable = {
                        runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) }
                    },
                    onDelete = {
                        runOutboundAction(
                            title = "Удаляю настройку TUN-выхода",
                            onSuccess = { tunInterfaceInput = "" }
                        ) { deleteTunInterfaceExit(it) }
                    }
                )
                OutboundDialog.WireGuardVps -> WireGuardExitVpsDialog(
                    busy = outboundBusy,
                    status = dialogStatus(OutboundDialog.WireGuardVps),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    indicator = outboundModeIndicator(outboundSnapshot, OutboundDialog.WireGuardVps),
                    hostInput = wireGuardExitHostInput,
                    sshPortInput = wireGuardExitSshPortInput,
                    userInput = wireGuardExitUserInput,
                    passwordInput = wireGuardExitPasswordInput,
                    sshAuthMode = selectedWireGuardExitSshAuthMode,
                    privateKeyConfigured = savedWireGuardExitSshPrivateKey.isNotBlank(),
                    hasSshAuthentication = wireGuardExitSshCredentials.hasAuthentication,
                    wgPortInput = wireGuardExitPortInput,
                    disableEnabled = canDisableOutboundDialog(outboundSnapshot, OutboundDialog.WireGuardVps),
                    checkEnabled = true,
                    deleteEnabled = canDeleteWireGuardVps(outboundSnapshot),
                    onHostChanged = { wireGuardExitHostInput = it },
                    onSshPortChanged = { wireGuardExitSshPortInput = it },
                    onUserChanged = { wireGuardExitUserInput = it },
                    onPasswordChanged = { wireGuardExitPasswordInput = it },
                    onSshAuthModeChanged = { mode ->
                        wireGuardExitSshAuthMode = mode
                        scope.launch { settingsStore.saveWireGuardExitSshAuthMode(mode) }
                    },
                    onEditSshKey = { showWireGuardExitSshKeyDialog = true },
                    onSshHelp = { showWireGuardExitSshHelp = true },
                    onWgPortChanged = { wireGuardExitPortInput = it },
                    onDismiss = { outboundDialog = null },
                    onInstall = { foreignHost, foreignPort, foreignUser, foreignPassword, wgPort ->
                        val forms = currentOutboundProfileForms().copy(
                            wireGuardExitHost = foreignHost,
                            wireGuardExitSshPort = foreignPort.toString(),
                            wireGuardExitUser = foreignUser,
                            wireGuardExitPassword = foreignPassword,
                            wireGuardExitPort = wgPort.toString()
                        )
                        runOutboundAction("Настраиваю WireGuard-выход через другой сервер", preflightRouteMode = "wireguard_vps") {
                            val result = installWireGuardExitVps(
                                context = context,
                                current = it,
                                foreignHost = foreignHost,
                                foreignPort = foreignPort,
                                foreignUser = foreignUser,
                                foreignCredentials = wireGuardExitSshCredentials,
                                wgPort = wgPort
                            )
                            val saveMessage = saveOutboundProfileMessage(context, it, forms, "Поля выхода через другой сервер сохранены на сервере для восстановления.")
                            "$result\n$saveMessage"
                        }
                    },
                    onCheck = {
                        runOutboundAction("Проверяю выход через другой сервер") {
                            val snapshot = readOutboundServerSnapshot(context, it)
                            outboundSnapshot = snapshot
                            if (snapshot.mode == "wireguard_vps" && snapshot.wireGuardActive) {
                                checkWireGuardExit(it, expectedMode = "wireguard_vps")
                            } else {
                                outboundDialogServerStateSummary(snapshot, OutboundDialog.WireGuardVps)
                            }
                        }
                    },
                    onDisable = {
                        runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) }
                    },
                    onDelete = {
                        val foreignHost = wireGuardExitHostInput.trim()
                        val foreignPort = wireGuardExitSshPortInput.toIntOrNull() ?: 0
                        val foreignUser = wireGuardExitUserInput.trim()
                        runOutboundAction(
                            title = "Удаляю выход через другой сервер",
                            onSuccess = {
                                wireGuardExitHostInput = ""
                                wireGuardExitSshPortInput = ""
                                wireGuardExitUserInput = ""
                                wireGuardExitPasswordInput = ""
                                wireGuardExitPortInput = ""
                                wireGuardExitDnsInput = ""
                                scope.launch {
                                    settingsStore.saveWireGuardExitSshKey("", "")
                                    settingsStore.saveWireGuardExitSshAuthMode("password")
                                }
                                wireGuardExitSshAuthMode = "password"
                            }
                        ) {
                            deleteWireGuardExitVps(
                                current = it,
                                foreignHost = foreignHost,
                                foreignPort = foreignPort,
                                foreignUser = foreignUser,
                                foreignCredentials = wireGuardExitSshCredentials
                            )
                        }
                    }
                )
                OutboundDialog.FreeWarp -> FreeWarpDialog(
                    busy = outboundBusy,
                    status = dialogStatus(OutboundDialog.FreeWarp),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    indicator = outboundModeIndicator(outboundSnapshot, OutboundDialog.FreeWarp),
                    mtuInput = freeWarpMtuInput,
                    disableEnabled = canDisableOutboundDialog(outboundSnapshot, OutboundDialog.FreeWarp),
                    checkEnabled = true,
                    restartEnabled = canCheckOutboundDialog(outboundSnapshot, OutboundDialog.FreeWarp),
                    updateToolEnabled = canUpdateFreeWarp(outboundSnapshot),
                    deleteEnabled = canDeleteFreeWarp(outboundSnapshot),
                    resetRegistrationEnabled = canDeleteFreeWarp(outboundSnapshot),
                    onMtuChanged = { freeWarpMtuInput = it },
                    onDismiss = { if (!outboundBusy) outboundDialog = null },
                    onInstall = { mtu ->
                        runOutboundAction("Устанавливаю и проверяю бесплатный WARP", preflightRouteMode = "warp_free") {
                            installOrRepairFreeWarp(context, it, mtu)
                        }
                    },
                    onCheck = {
                        runOutboundAction("Проверяю бесплатный WARP") {
                            val snapshot = readOutboundServerSnapshot(context, it, reportProgress = false)
                            outboundSnapshot = snapshot
                            if (snapshot.mode == "warp_free" && snapshot.wireGuardActive) {
                                checkFreeWarp(it, restartOnFailure = false)
                            } else {
                                outboundDialogServerStateSummary(snapshot, OutboundDialog.FreeWarp)
                            }
                        }
                    },
                    onRestart = {
                        runOutboundAction("Перезапускаю и проверяю бесплатный WARP") {
                            checkFreeWarp(it, restartOnFailure = true)
                        }
                    },
                    onUpdateTool = {
                        runOutboundAction("Проверяю обновление wgcf") { updateWgcfTool(context, it) }
                    },
                    onResetRegistration = {
                        runOutboundAction("Сбрасываю регистрацию WARP") { resetFreeWarpRegistration(it) }
                    },
                    onDisable = {
                        runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) }
                    },
                    onDelete = {
                        runOutboundAction("Удаляю бесплатный WARP и возвращаю прямой выход") {
                            deleteFreeWarp(it)
                        }
                    }
                )
                OutboundDialog.ImportedWireGuard -> ImportedWireGuardDialog(
                    busy = outboundBusy,
                    status = dialogStatus(OutboundDialog.ImportedWireGuard),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    indicator = outboundModeIndicator(outboundSnapshot, OutboundDialog.ImportedWireGuard),
                    initialConfig = importedWgConfigText,
                    disableEnabled = canDisableOutboundDialog(outboundSnapshot, OutboundDialog.ImportedWireGuard),
                    serverCheckEnabled = true,
                    deleteEnabled = canDeleteImportedWireGuard(outboundSnapshot),
                    onConfigChanged = { importedWgConfigText = it },
                    onPickFile = { wgConfigLauncher.launch("*/*") },
                    onDismiss = { outboundDialog = null },
                    onValidate = { config ->
                        outboundStatus = validateWireGuardConfigText(config).fold(
                            onSuccess = { "Файл подходит: TARVIS применит его как VPN/WireGuard-выход только для TARVIS-пользователей, включая собственный WARP/WARP+ WireGuard-конфиг; обычный интернет сервера не изменится." },
                            onFailure = { "Ошибка VPN/WireGuard-файла: ${it.message}" }
                        )
                        outboundStatusOwner = OutboundDialog.ImportedWireGuard.name
                    },
                    onEnable = { config ->
                        importedWgConfigText = config
                        val forms = currentOutboundProfileForms().copy(importedWireGuardConfig = config)
                        runOutboundAction("Включаю VPN/WireGuard-выход из файла", preflightRouteMode = "imported_wg") {
                            val result = enableImportedWireGuardExit(context, it, config)
                            val saveMessage = saveOutboundProfileMessage(context, it, forms, "VPN/WireGuard-файл сохранён на сервере для восстановления.")
                            "$result\n$saveMessage"
                        }
                    },
                    onDisable = {
                        runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) }
                    },
                    onServerCheck = {
                        runOutboundAction("Проверяю установленный VPN/WireGuard-выход") {
                            val snapshot = readOutboundServerSnapshot(context, it)
                            outboundSnapshot = snapshot
                            if (snapshot.mode == "imported_wg" && snapshot.wireGuardActive) {
                                checkWireGuardExit(it, expectedMode = "imported_wg")
                            } else {
                                outboundDialogServerStateSummary(snapshot, OutboundDialog.ImportedWireGuard)
                            }
                        }
                    },
                    onDelete = {
                        runOutboundAction(
                            title = "Удаляю VPN/WireGuard-файл",
                            onSuccess = { importedWgConfigText = "" }
                        ) { deleteImportedWireGuardExit(it) }
                    }
                )
                OutboundDialog.Diagnostics -> OutboundDiagnosticsDialog(
                    busy = outboundBusy,
                    status = dialogStatus(OutboundDialog.Diagnostics),
                    feedback = outboundFeedback,
                    actionTitle = outboundActionTitle,
                    progressTitle = if (outboundProgressActive) currentStep else "",
                    progress = deployProgress,
                    cleanupEnabled = canReturnDirect(outboundSnapshot),
                    onDismiss = { outboundDialog = null },
                    onRun = { runOutboundAction("Собираю диагностику выхода TARVIS") { readOutboundDiagnostics(it) } },
                    onCleanup = { runOutboundAction("Возвращаю прямой выход TARVIS") { disableOutboundExit(it) } }
                )
            }
        }

        if (showSecretsDialog) {
            DeployServerParametersDialog(
                settingsStore = settingsStore,
                profileIndex = activeProfile,
                settings = serverSettings,
                dns1 = dns1,
                dns2 = dns2,
                onDismiss = { showSecretsDialog = false },
                connectionOnly = serverAction == "connect",
                initialBotAction = pendingBotAction,
                onBotActionSaved = { pendingBotAction = it },
            )
        }

        serverDiagnosticsReport?.takeIf { visible }?.let { report ->
            DeviceCompatibilityDialog(
                report = report,
                title = "Диагностика сервера",
                subtitle = "Состояние выбранного VPS: служба TARVIS, порты, маршрутизация, система и доступ сервера к интернету. При недоступном SSH проверка через работающий TARVIS показывает только основные сведения.",
                note = "Пароли, приватные ключи и токены не включаются в отчёт. Недоступные проверки отмечены отдельно; неполный ответ не подтверждает исправность сервера.",
                onDismiss = { serverDiagnosticsReport = null },
                onCopy = {
                    val clipboard = context.getSystemService(ClipboardManager::class.java)
                    clipboard?.setPrimaryClip(
                        ClipData.newPlainText(
                            "TARVIS Server Diagnostics",
                            serverDiagnosticsPlainText(report)
                        )
                    )
                    Toast.makeText(context, "Диагностика сервера скопирована", Toast.LENGTH_SHORT).show()
                }
            )
        }

        migrationSectionExpanded?.let { migrationExpanded ->
            val migrationArrowRotation by animateFloatAsState(
                targetValue = if (migrationExpanded) 180f else 0f,
                label = "migration_arrow_rotation"
            )

            AppSectionCard(
                modifier = Modifier.onGloballyPositioned {
                    migrationSectionTopInWindow = it.boundsInWindow().top
                },
                contentPadding = PaddingValues(16.dp),
                verticalArrangement = Arrangement.spacedBy(0.dp)
            ) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(24.dp))
                        .remoteFocusOutline(RoundedCornerShape(24.dp))
                        .clickable {
                            val willExpand = !migrationExpanded
                            migrationExpandedOverride = willExpand
                            revealMigrationRequested = willExpand
                            scope.launch { settingsStore.saveDeployMigrationSectionExpanded(willExpand) }
                        }
                        .padding(vertical = 2.dp),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.primaryContainer) {
                        Box(modifier = Modifier.size(40.dp), contentAlignment = Alignment.Center) {
                            Icon(
                                imageVector = Icons.Default.CloudUpload,
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(18.dp)
                            )
                        }
                    }
                    Text(
                        "Резервные копии и перенос",
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.Bold,
                        color = MaterialTheme.colorScheme.onSurface,
                        modifier = Modifier.weight(1f)
                    )
                    Icon(
                        imageVector = Icons.Default.KeyboardArrowDown,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier
                            .size(24.dp)
                            .rotate(migrationArrowRotation)
                    )
                }

            AnimatedVisibility(
                visible = migrationExpanded,
                enter = expandVertically(animationSpec = tween(300)) + fadeIn(tween(300)),
                exit = shrinkVertically(animationSpec = tween(225)) + fadeOut(tween(225))
            ) {
                Column(
                    modifier = Modifier.padding(top = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.30f))
                    Text(
                        "Резервное копирование",
                        style = MaterialTheme.typography.titleSmall,
                        fontWeight = FontWeight.Bold
                    )
                    ServerBackupManagementCard(
                        state = backupManagerInfo,
                        busy = backupBusy || migrationBusy || isDeploying,
                        statusMessage = backupStatusMessage,
                        accessIssue = when {
                            !primarySshAccessReady -> primarySshAccessIssue
                            savedMainPass.isBlank() -> "Укажите главный пароль в разделе параметры сервера."
                            else -> null
                        },
                        enabledInput = backupEnabledInput,
                        intervalInput = backupIntervalInput,
                        retentionInput = backupRetentionInput,
                        onEnabledChanged = { backupEnabledInput = it },
                        onIntervalChanged = { backupIntervalInput = it },
                        onRetentionChanged = { backupRetentionInput = it },
                        onRefresh = {
                            runBackupStateOperation(
                                progressMessage = "Обновляю состояние резервных копий...",
                                successMessage = "Состояние резервных копий обновлено."
                            ) { ServerAdminClient.backupStatus(it) }
                        },
                        onSave = {
                            val interval = backupIntervalInput.toIntOrNull()
                            val retention = backupRetentionInput.toIntOrNull()
                            if (interval == null || interval !in 6..168 || retention == null || retention !in 2..90) {
                                backupStatusMessage = "Интервал должен быть 6–168 часов, количество копий — 2–90."
                            } else {
                                runBackupStateOperation(
                                    progressMessage = "Сохраняю настройки и проверяю первую копию...",
                                    successMessage = if (backupEnabledInput) {
                                        "Автоматическое резервное копирование включено."
                                    } else {
                                        "Автоматическое резервное копирование выключено; существующие копии сохранены."
                                    }
                                ) {
                                    ServerAdminClient.configureBackups(
                                        target = it,
                                        enabled = backupEnabledInput,
                                        intervalHours = interval ?: 24,
                                        retentionCount = retention ?: 14
                                    )
                                }
                            }
                        },
                        onCreate = {
                            runBackupStateOperation(
                                progressMessage = "Создаю и проверяю резервную копию...",
                                successMessage = "Новая резервная копия создана и проверена."
                            ) { ServerAdminClient.createBackup(it) }
                        },
                        onVerify = { backup ->
                            val target = backupAdminTarget
                            if (target == null) {
                                backupStatusMessage = "Укажите главный пароль и проверьте SSH-доступ."
                            } else {
                                backupBusy = true
                                backupStatusMessage = "Повторно проверяю копию..."
                                scope.launch {
                                    runCatching { ServerAdminClient.verifyBackup(target, backup.id) }
                                        .onSuccess {
                                            backupStatusMessage = "Копия ${formatServerBackupTime(it.createdAt)} исправна; SHA-256 и содержимое совпали."
                                        }
                                        .onFailure { error ->
                                            backupStatusMessage = "Проверка не пройдена: ${friendlyDeployError(error, "копия")}"
                                        }
                                    backupBusy = false
                                }
                            }
                        },
                        onDownload = { loadStoredBackup(it, restore = false) },
                        onRestore = { loadStoredBackup(it, restore = true) },
                        onDelete = { pendingBackupDelete = it }
                    )
            selectedImportBackup?.takeIf { it.serverManagedSnapshot }?.let { backup ->
                SelectedBackupApplyCard(
                    title = "Восстановление выбранной копии",
                    subtitle = "Продолжение восстановления с текущего VPS. Оно отделено от переноса файлов на другой сервер.",
                    backup = backup,
                    selectedMode = selectedImportMode,
                    busy = migrationBusy || isDeploying,
                    onModeSelected = { selectedImportModeName = it.name },
                    onRemove = {
                        selectedImportBackup = null
                        migrationImportTopInWindow = null
                        backupStatusMessage = "Восстановление отменено; сервер не изменён."
                    },
                    onApply = { prepareSelectedBackupApply(backup) },
                    titleModifier = Modifier.onGloballyPositioned {
                        migrationImportTopInWindow = it.boundsInWindow().top
                    }
                )
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.30f))
            Text(
                "Перенос сервера",
                style = MaterialTheme.typography.titleSmall,
                fontWeight = FontWeight.Bold
            )
            Text(
                "Создайте защищённый файл текущего состояния или загрузите ранее сохранённый файл. " +
                    "Загрузка только подготавливает данные: сервер изменится после выбора режима и подтверждения.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .remoteToggleableRow(
                        value = exportIncludeWgKeys,
                        enabled = !migrationBusy && !isDeploying,
                    ) { exportIncludeWgKeys = it }
                    .padding(horizontal = 8.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Text(
                        if (exportIncludeWgKeys) "С ключами WireGuard" else "Без ключей WireGuard",
                        style = MaterialTheme.typography.bodyMedium,
                        fontWeight = FontWeight.SemiBold,
                        color = MaterialTheme.colorScheme.onSurface
                    )
                    Text(
                        if (exportIncludeWgKeys) {
                            "В файл войдут база, ключи WireGuard и сохранённый профиль выхода. Это переносит серверную WireGuard-идентичность."
                        } else {
                            "В файл войдут база и сохранённый профиль выхода без ключей WireGuard. Целевой сервер сохранит свои ключи либо создаст новые."
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
                Switch(
                    checked = exportIncludeWgKeys,
                    enabled = !migrationBusy && !isDeploying,
                    onCheckedChange = null,
                )
            }

            Text(
                "Файл сохраняет профиль выхода, но не переносит сами внешние прокси, отдельные VPN-серверы и TUN-интерфейсы — после импорта проверьте выходной IP. " +
                    "Старые ссылки сохранятся только при прежних адресе и портах; иначе создайте новые.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )

            OutlinedButton(
                onClick = {
                    if (!primarySshAccessReady) {
                        migrationStatus = primarySshAccessIssue
                            ?: "Для экспорта проверьте доступ к серверу."
                        return@OutlinedButton
                    }
                    val effectiveLogin = if (login.isBlank()) "root" else login
                    val sshPort = primarySshPort
                    val includeKeys = exportIncludeWgKeys
                    migrationBusy = true
                    migrationStatus = "Проверяю сервер и готовлю экспорт..."
                    scope.launch {
                        try {
                            val backup = readServerBackup(
                                host = ip.trim(),
                                user = effectiveLogin,
                                credentials = sshCredentials,
                                port = sshPort,
                                mainPassword = savedMainPass,
                                includeWgKeys = includeKeys,
                                localOwnerProfile = currentOwnerProfile(),
                                localPeer = savedPeer
                            )
                            exportPasswordBackup = backup
                            migrationStatus = "Бэкап подготовлен: ${backupClientCountLabel(backup.passwordCount)}, ${backupDeviceCountLabel(backup.deviceCount)}. Задайте пароль файла."
                        } catch (e: Exception) {
                            exportPasswordBackup = null
                            migrationStatus = "Ошибка экспорта: ${friendlyDeployError(e, "экспорт")}"
                            DeployManager.writeError("Server export prepare error: ${e.message}")
                            migrationBusy = false
                        }
                    }
                },
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                enabled = !migrationBusy && !isDeploying
            ) {
                Text("Создать файл", fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
            Button(
                onClick = { importLauncher.launch("*/*") },
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                enabled = !migrationBusy && !isDeploying
            ) {
                Text("Загрузить файл", fontWeight = FontWeight.SemiBold, maxLines = 1)
            }

            if (migrationBusy || migrationStatus.isNotBlank()) {
                InlineActionMessage(migrationStatus.ifBlank { "Операция выполняется..." })
            } else if (primarySshAccessIssue != null) {
                InlineActionMessage("Экспорт и применение импорта пока недоступны: $primarySshAccessIssue")
            }

            selectedImportBackup?.takeUnless { it.serverManagedSnapshot }?.let { backup ->
                SelectedBackupApplyCard(
                    title = "Применение файла переноса",
                    subtitle = "Продолжение работы с файлом, выбранным на устройстве. Серверные копии выше управляются отдельно.",
                    backup = backup,
                    selectedMode = selectedImportMode,
                    busy = migrationBusy || isDeploying,
                    onModeSelected = { selectedImportModeName = it.name },
                    onRemove = {
                        selectedImportBackup = null
                        migrationStatus = ""
                    },
                    onApply = { prepareSelectedBackupApply(backup) }
                )
            }

            if (migrationBusy && isDeploying) {
                DeployProgressPanel(
                    title = currentStep,
                    progress = animatedProgress,
                    determinate = true
                )
            }

                }
            }
        }
        }

        pendingBackupDelete?.let { backup ->
            ServerBackupDeleteConfirmDialog(
                backup = backup,
                onDismiss = { pendingBackupDelete = null },
                onConfirm = {
                    pendingBackupDelete = null
                    runBackupStateOperation(
                        progressMessage = "Удаляю выбранную резервную копию...",
                        successMessage = "Резервная копия удалена. Последняя исправная копия всегда сохраняется."
                    ) { ServerAdminClient.deleteBackup(it, backup.id) }
                }
            )
        }

        exportPasswordBackup?.let { backup ->
            ServerBackupExportPasswordDialog(
                backup = backup,
                onDismiss = {
                    exportPasswordBackup = null
                    migrationBusy = false
                    migrationStatus = "Экспорт отменён"
                },
                onReady = { document ->
                    exportPasswordBackup = null
                    pendingExportBackup = backup
                    pendingExportDocument = document
                    migrationStatus = "Защищённый бэкап подготовлен. Выберите место сохранения."
                    val stamp = SimpleDateFormat("yyyyMMdd-HHmm", Locale.US).format(Date())
                    exportLauncher.launch("TARVIS-Backup-$stamp.wdtt-backup")
                },
                onError = { message ->
                    migrationStatus = "Ошибка защиты экспорта: $message"
                }
            )
        }

        encryptedImportDocument?.let { document ->
            ServerBackupImportPasswordDialog(
                document = document,
                onDismiss = {
                    encryptedImportDocument = null
                    migrationStatus = "Импорт отменён"
                },
                onImported = { backup ->
                    encryptedImportDocument = null
                    selectedImportBackup = backup
                    selectedImportModeName = ServerImportMode.Replace.name
                    migrationStatus = serverBackupSelectionStatus(backup, encrypted = true)
                }
            )
        }

        if (showSshKeyDialog) {
            val keyProfile = activeProfile
            SshPrivateKeyDialog(
                title = "SSH-ключ основного сервера",
                initialPrivateKey = savedSshPrivateKey,
                initialPassphrase = savedSshKeyPassphrase,
                host = ip.trim(),
                user = login.ifBlank { "root" },
                port = primarySshPort,
                onSave = { privateKey, passphrase ->
                    val previousSave = accessSaveJob
                    accessSaveJob = scope.launch {
                        previousSave?.join()
                        settingsStore.saveDeploySshKey(privateKey, passphrase, keyProfile)
                        showSshKeyDialog = false
                    }
                },
                onDismiss = { showSshKeyDialog = false }
            )
        }
        if (showWireGuardExitSshKeyDialog) {
            SshPrivateKeyDialog(
                title = "SSH-ключ дополнительного VPS",
                initialPrivateKey = savedWireGuardExitSshPrivateKey,
                initialPassphrase = savedWireGuardExitSshKeyPassphrase,
                host = wireGuardExitHostInput.trim(),
                user = wireGuardExitUserInput.ifBlank { "root" },
                port = wireGuardExitSshPortInput.toIntOrNull() ?: 22,
                onSave = { privateKey, passphrase ->
                    scope.launch {
                        settingsStore.saveWireGuardExitSshKey(privateKey, passphrase)
                        if (privateKey.isNotBlank()) {
                            wireGuardExitSshAuthMode = "key"
                            settingsStore.saveWireGuardExitSshAuthMode("key")
                        }
                        showWireGuardExitSshKeyDialog = false
                    }
                },
                onDismiss = { showWireGuardExitSshKeyDialog = false }
            )
        }
        if (showSshAuthHelp) {
            SshAuthenticationHelpDialog(onDismiss = { showSshAuthHelp = false })
        }
        if (showWireGuardExitSshHelp) {
            SshAuthenticationHelpDialog(
                additionalServer = true,
                onDismiss = { showWireGuardExitSshHelp = false }
            )
        }

        if (showUninstallDialog) {
            UninstallConfirmDialog(
                onDismiss = { showUninstallDialog = false },
                onConfirm = { uninstallMode ->
                    showUninstallDialog = false
                    val uninstallHost = ip.trim()
                    val effectiveLogin = if (login.isBlank()) "root" else login
                    DeployManager.scope.launch {
                        try {
                            DeployManager.startDeploy()
                            performUninstall(
                                context = context.applicationContext,
                                host = uninstallHost, user = effectiveLogin, credentials = sshCredentials, port = primarySshPort,
                                mode = uninstallMode,
                                onProgress = { p, s -> DeployManager.updateProgress(p, s) }
                            )
                        } catch (_: Exception) {}
                    }
                }
            )
        }

        selectedImportBackup?.let { backup ->
            pendingDeployImportRequest?.let { request ->
                ServerImportConfirmDialog(
                    title = "Деплой с импортом",
                    backup = backup,
                    request = request,
                    mode = selectedImportMode,
                    isDeploy = true,
                    onDismiss = { pendingDeployImportRequest = null },
                    onConfirm = {
                        pendingDeployImportRequest = null
                        startDeployCheck(request)
                    }
                )
            }

            pendingDirectImportRequest?.let { request ->
                ServerImportConfirmDialog(
                    title = "Импорт на работающий сервер",
                    backup = backup,
                    request = request,
                    mode = selectedImportMode,
                    isDeploy = false,
                    onDismiss = { pendingDirectImportRequest = null },
                    onConfirm = {
                        pendingDirectImportRequest = null
                        val appContext = context.applicationContext
                        val importMode = selectedImportMode
                        val importProfile = activeProfile
                        migrationBusy = true
                        migrationStatus = "Импортирую состояние на сервер..."
                        DeployManager.scope.launch {
                            try {
                                DeployManager.startDeploy()
                                val intent = Intent(appContext, TunnelService::class.java).apply { action = "DEPLOY_START" }
                                if (Build.VERSION.SDK_INT >= 26) appContext.startForegroundService(intent)
                                else appContext.startService(intent)
                                val ok = performServerImportNow(
                                    context = appContext,
                                    request = request,
                                    backup = backup,
                                    mode = importMode,
                                    onProgress = { p, s -> DeployManager.updateProgress(p, s) }
                                )
                                if (ok && importMode == ServerImportMode.Replace) {
                                    val restoredConnection = importedServerConnectionForTarget(backup, request)
                                    val restoredPorts = restoredConnection.adminProfile.effectivePorts(restoredConnection.ports)
                                    settingsStore.applyImportedServerConnection(
                                        profileIndex = importProfile,
                                        host = restoredConnection.host,
                                        connectionPassword = restoredConnection.password,
                                        dtlsPort = restoredPorts.first,
                                        wgPort = restoredPorts.second,
                                        ownerProfile = restoredConnection.adminProfile.copy(listenPort = restoredPorts.third)
                                    )
                                }
                                migrationStatus = when {
                                    !ok -> "Ошибка импорта: операция не была применена, подробности записаны в лог деплоя"
                                    importMode == ServerImportMode.Replace -> "Импорт завершён, wdtt.service перезапущен, активный профиль переключён на новый сервер"
                                    else -> "Импорт завершён, wdtt.service перезапущен"
                                }
                            } catch (e: Exception) {
                                migrationStatus = "Ошибка импорта: ${friendlyDeployError(e, "импорт")}"
                                DeployManager.writeError("Server direct import error: ${e.message}")
                                DeployManager.stopDeploy("Ошибка импорта")
                            } finally {
                                migrationBusy = false
                                try { appContext.startService(Intent(appContext, TunnelService::class.java).apply { action = "DEPLOY_STOP" }) } catch (_: Exception) {}
                            }
                        }
                    }
                )
            }
        }

        val deployRequest = pendingDeployRequest
        val installInfo = existingInstallInfo
        if (deployRequest != null && installInfo != null) {
            val rollbackState = installInfo.updateRollbackState
            if (rollbackState !is ServerUpdateRollbackState.None) {
                ServerUpdateRollbackHost(
                    info = installInfo,
                    busy = rollbackResolutionBusy,
                    statusMessage = rollbackResolutionMessage,
                    onDismiss = {
                        if (!rollbackResolutionBusy) {
                            pendingDeployRequest = null
                            existingInstallInfo = null
                            rollbackResolutionMessage = ""
                        }
                    },
                    onAction = ::runRollbackResolution,
                    onRetryInspection = {
                        pendingDeployRequest = null
                        existingInstallInfo = null
                        rollbackResolutionMessage = ""
                        startDeployCheck(deployRequest, requireExistingServer = true)
                    },
                    onDiagnosticStatus = { rollbackResolutionMessage = it },
                )
            } else {
                ExistingInstallDialog(
                    info = installInfo,
                    importMode = selectedImportBackup?.let { selectedImportMode },
                    onDismiss = {
                        pendingDeployRequest = null
                        existingInstallInfo = null
                    },
                    onPreserve = {
                        pendingDeployRequest = null
                        existingInstallInfo = null
                        val owner = currentOwnerProfile().copy(listenPort = deployRequest.localPort,
                            ports = Triple(deployRequest.dtlsPort, deployRequest.wgPort, deployRequest.localPort).asPortsSpec())
                        if (pendingDeploySettings == (owner to currentOutboundProfileForms())) {
                            launchDeploy(deployRequest, DeployMode.PreserveData)
                        } else {
                            startDeployCheck(deployRequest, requireExistingServer = true)
                        }
                    },
                    onReset = {
                        pendingDeployRequest = null
                        existingInstallInfo = null
                        val owner = currentOwnerProfile().copy(listenPort = deployRequest.localPort,
                            ports = Triple(deployRequest.dtlsPort, deployRequest.wgPort, deployRequest.localPort).asPortsSpec())
                        if (pendingDeploySettings == (owner to currentOutboundProfileForms())) {
                            launchDeploy(deployRequest, DeployMode.ResetAll)
                        } else {
                            startDeployCheck(deployRequest, requireExistingServer = true)
                        }
                    }
                )
            }
        }

    }
    }
}

@Composable
private fun DeployProgressPanel(
    title: String,
    progress: Float,
    determinate: Boolean
) {
    val visibleTitle = title.ifBlank { "Операция выполняется..." }
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.22f))
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.Start,
                verticalAlignment = Alignment.CenterVertically
            ) {
                CircularProgressIndicator(
                    modifier = Modifier.size(18.dp),
                    strokeWidth = 2.dp,
                    color = MaterialTheme.colorScheme.primary
                )
                Spacer(Modifier.width(10.dp))
                Text(
                    text = visibleTitle,
                    style = MaterialTheme.typography.bodyMedium,
                    fontWeight = FontWeight.Medium,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.weight(1f)
                )
                if (determinate) {
                    Spacer(Modifier.width(10.dp))
                    Text(
                        text = "${(progress.coerceIn(0f, 1f) * 100).toInt()}%",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            }
            if (determinate) {
                LinearProgressIndicator(
                    progress = { progress.coerceIn(0f, 1f) },
                    modifier = Modifier.fillMaxWidth().height(8.dp).clip(RoundedCornerShape(4.dp)),
                    color = MaterialTheme.colorScheme.primary,
                    trackColor = MaterialTheme.colorScheme.surfaceVariant,
                )
            } else {
                LinearProgressIndicator(
                    modifier = Modifier.fillMaxWidth().height(8.dp).clip(RoundedCornerShape(4.dp)),
                    color = MaterialTheme.colorScheme.primary,
                    trackColor = MaterialTheme.colorScheme.surfaceVariant,
                )
            }
        }
    }
}

@Composable
private fun DeployResultPanel(
    result: String,
    lastStep: String
) {
    val isError = result.contains("ошибка", ignoreCase = true)
    val title = if (isError) result else "Итог деплоя: $result"
    val details = when {
        isError && lastStep.isNotBlank() -> "Последний шаг: $lastStep"
        lastStep.isNotBlank() -> lastStep
        else -> ""
    }
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = if (isError) {
            MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.7f)
        } else {
            MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f)
        },
        contentColor = if (isError) MaterialTheme.colorScheme.onErrorContainer else MaterialTheme.colorScheme.onSurface,
        border = BorderStroke(
            1.dp,
            if (isError) MaterialTheme.colorScheme.error.copy(alpha = 0.45f)
            else MaterialTheme.colorScheme.outline.copy(alpha = 0.22f)
        )
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp)
        ) {
            Text(
                title,
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.SemiBold
            )
            if (details.isNotBlank()) {
                Text(
                    details,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
        }
    }
}

@Composable
private fun DeploySuccessBanner(successCountdown: Int, serverVersion: String, openTunnelAfterCountdown: Boolean) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = WDTTColors.connected.copy(alpha = 0.12f),
        contentColor = MaterialTheme.colorScheme.onSurface,
        border = BorderStroke(1.dp, WDTTColors.connected.copy(alpha = 0.4f))
    ) {
        Row(
            modifier = Modifier.padding(16.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Icon(Icons.Default.CheckCircle, contentDescription = null, tint = WDTTColors.connected)
            Spacer(Modifier.width(8.dp))
            Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    text = "Деплой успешно завершён ($successCountdown)",
                    color = WDTTColors.connected,
                    fontWeight = FontWeight.Bold,
                    style = MaterialTheme.typography.bodyMedium
                )
                Text(
                    text = if (openTunnelAfterCountdown) "Переход на вкладку «Туннель» через $successCountdown с"
                    else "Серверная часть: TARVIS $serverVersion",
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodySmall
                )
            }
        }
    }
}

@Composable
private fun OutboundRoutingSection(
    busy: Boolean,
    snapshot: OutboundServerSnapshot?,
    snapshotBusy: Boolean,
    lastCheckAttemptAt: Long,
    lastCheckError: String,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    accessIssue: String?,
    enabled: Boolean,
    directEnabled: Boolean,
    expanded: Boolean,
    modifier: Modifier = Modifier,
    onToggleExpanded: () -> Unit,
    onOpen: (OutboundDialog) -> Unit,
    onRestore: () -> Unit,
    onRefreshState: () -> Unit,
    onStatus: () -> Unit,
    onDirect: () -> Unit
) {
    val arrowRotation by animateFloatAsState(
        targetValue = if (expanded) 180f else 0f,
        label = "outbound_arrow_rotation"
    )
    AppSectionCard(
        modifier = modifier,
        contentPadding = PaddingValues(horizontal = 18.dp, vertical = 18.dp),
        verticalArrangement = Arrangement.spacedBy(0.dp)
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(24.dp))
                .remoteFocusOutline(RoundedCornerShape(24.dp))
                .clickable(onClick = onToggleExpanded)
                .padding(vertical = 2.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.primaryContainer) {
                Box(modifier = Modifier.size(40.dp), contentAlignment = Alignment.Center) {
                    Icon(
                        imageVector = Icons.Default.Key,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.primary,
                        modifier = Modifier.size(18.dp)
                    )
                }
            }

            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.Center) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        "Выходной IP и прокси",
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.Bold,
                        color = MaterialTheme.colorScheme.onSurface
                    )
                    BetaBadge()
                }
            }

            Icon(
                imageVector = Icons.Default.KeyboardArrowDown,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier
                    .size(24.dp)
                    .rotate(arrowRotation)
            )
        }

        AnimatedVisibility(
            visible = expanded,
            enter = expandVertically(animationSpec = tween(300)) + fadeIn(tween(300)),
            exit = shrinkVertically(animationSpec = tween(225)) + fadeOut(tween(225))
        ) {
            Column(
                modifier = Modifier.padding(top = 12.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.30f))
                Text(
                    "Выбирает IP, который видят сайты и сервисы у пользователей TARVIS. Сам адрес TARVIS-сервера, входящие DTLS/SSH и ссылка подключения этим не скрываются.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Text(
                    "Обычная сеть самого сервера не меняется. Для другого выходного IP используйте бесплатный WARP, внешний TCP-прокси, существующий TUN-интерфейс, другой сервер или VPN/WireGuard-файл.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Text(
                    "Отдельного переключателя режимов нет: кнопка включения или установки внутри выбранного варианта делает его текущим и отключает прежний выход. «Вернуть прямой выход» принудительно отключает все внешние маршруты TARVIS, но сохраняет их настройки для повторного включения.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.tertiary
                )
                OutboundServerStateCard(
                    snapshot = snapshot,
                    snapshotBusy = snapshotBusy,
                    lastCheckAttemptAt = lastCheckAttemptAt,
                    lastCheckError = lastCheckError,
                    accessIssue = accessIssue,
                    enabled = enabled && accessIssue == null,
                    onRefreshState = onRefreshState
                )
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutboundModeButton(
                        title = "Прокси на этом VPS",
                        description = "Создаёт SOCKS5/HTTP на этом сервере. IP не скрывает: выход будет через тот же VPS.",
                        enabled = enabled,
                        indicator = outboundModeIndicator(snapshot, OutboundDialog.LocalProxy)
                    ) {
                        onOpen(OutboundDialog.LocalProxy)
                    }
                    OutboundModeButton(
                        title = "Внешний TCP-прокси",
                        description = "Скрывает IP для обычного TCP-трафика. UDP, QUIC и часть звонков могут пройти напрямую.",
                        enabled = enabled,
                        indicator = outboundModeIndicator(snapshot, OutboundDialog.ExternalProxy)
                    ) {
                        onOpen(OutboundDialog.ExternalProxy)
                    }
                    OutboundModeButton(
                        title = "Существующий TUN-интерфейс",
                        description = "Направляет весь трафик TARVIS в уже настроенный на сервере TUN, например созданный Xray или sing-box.",
                        enabled = enabled,
                        indicator = outboundModeIndicator(snapshot, OutboundDialog.TunInterface)
                    ) {
                        onOpen(OutboundDialog.TunInterface)
                    }
                    OutboundModeButton(
                        title = "Другой сервер",
                        description = "Надёжно выносит выходной IP на отдельный VPS через WireGuard.",
                        enabled = enabled,
                        indicator = outboundModeIndicator(snapshot, OutboundDialog.WireGuardVps)
                    ) {
                        onOpen(OutboundDialog.WireGuardVps)
                    }
                    OutboundModeButton(
                        title = "Бесплатный WARP",
                        description = "Автоматически регистрирует WARP и скрывает IP VPS без покупки второго сервера.",
                        enabled = enabled,
                        indicator = outboundModeIndicator(snapshot, OutboundDialog.FreeWarp)
                    ) {
                        onOpen(OutboundDialog.FreeWarp)
                    }
                    OutboundModeButton(
                        title = "VPN/WireGuard-файл",
                        description = "Принимает готовый WireGuard .conf от VPN-провайдера, собственного WARP/WARP+ или другой совместимой службы.",
                        enabled = enabled,
                        indicator = outboundModeIndicator(snapshot, OutboundDialog.ImportedWireGuard)
                    ) {
                        onOpen(OutboundDialog.ImportedWireGuard)
                    }
                }
                Text(
                    "«Загрузить настройки» читает сохранённые значения с сервера и заменяет ими только поля текущего профиля подключения в приложении. На сервер ничего не записывается; активный режим выхода не переключается.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    OutlinedButton(
                        onClick = onRestore,
                        enabled = enabled,
                        modifier = Modifier.weight(1f).heightIn(min = 48.dp),
                        shape = RoundedCornerShape(16.dp),
                        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
                    ) {
                        val restoring = busy && actionTitle.contains("Читаю выходной IP", ignoreCase = true)
                        if (restoring) {
                            CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                            Spacer(Modifier.width(6.dp))
                        }
                        Text(if (restoring) "Загрузка..." else "Загрузить настройки", fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center)
                    }
                    OutlinedButton(
                        onClick = onStatus,
                        enabled = enabled,
                        modifier = Modifier.weight(1f).heightIn(min = 48.dp),
                        shape = RoundedCornerShape(16.dp)
                    ) {
                        val readingStatus = busy && actionTitle.contains("Проверяю текущий", ignoreCase = true)
                        if (readingStatus) {
                            CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                            Spacer(Modifier.width(6.dp))
                        }
                        Text(if (readingStatus) "Проверка..." else "Подробный статус", fontWeight = FontWeight.SemiBold)
                    }
                }
                if (status.isNotBlank()) {
                    if (feedback?.summary == status) OutboundActionMessage(feedback) else InlineActionMessage(status)
                }
                OutlinedButton(
                    onClick = { onOpen(OutboundDialog.Diagnostics) },
                    enabled = enabled,
                    modifier = Modifier.align(Alignment.CenterHorizontally).heightIn(min = 48.dp),
                    shape = RoundedCornerShape(16.dp)
                ) {
                    Text("Диагностика", fontWeight = FontWeight.SemiBold)
                }
                Button(
                    onClick = onDirect,
                    enabled = enabled && accessIssue == null && directEnabled,
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                    shape = RoundedCornerShape(16.dp),
                    colors = ButtonDefaults.buttonColors(
                        containerColor = MaterialTheme.colorScheme.secondaryContainer,
                        contentColor = MaterialTheme.colorScheme.onSecondaryContainer
                    )
                ) {
                    val returningDirect = busy && actionTitle.contains("Возвращаю", ignoreCase = true)
                    if (returningDirect) {
                        CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                        Spacer(Modifier.width(8.dp))
                    }
                    Text(if (returningDirect) "Возврат..." else "Вернуть прямой выход", fontWeight = FontWeight.Bold)
                }
            }
        }
    }
}

@Composable
private fun BetaBadge() {
    Surface(
        modifier = Modifier.size(24.dp),
        shape = CircleShape,
        color = MaterialTheme.colorScheme.tertiaryContainer,
        contentColor = MaterialTheme.colorScheme.onTertiaryContainer
    ) {
        Box(contentAlignment = Alignment.Center) {
            Text(
                "β",
                modifier = Modifier.offset(x = (-0.5).dp),
                style = MaterialTheme.typography.labelMedium,
                fontWeight = FontWeight.Black,
                textAlign = TextAlign.Center
            )
        }
    }
}

@Composable
private fun OutboundServerStateCard(
    snapshot: OutboundServerSnapshot?,
    snapshotBusy: Boolean,
    lastCheckAttemptAt: Long,
    lastCheckError: String,
    accessIssue: String?,
    enabled: Boolean,
    onRefreshState: () -> Unit
) {
    val state = when {
        accessIssue != null -> OutboundModeVisualState.Unknown
        lastCheckError.isNotBlank() -> OutboundModeVisualState.Error
        snapshot == null -> OutboundModeVisualState.Unknown
        snapshot.hasRouteConflict -> OutboundModeVisualState.Error
        snapshot.mode == "tun_interface" && !snapshot.tunHealthy -> OutboundModeVisualState.Error
        snapshot.outboundModeMismatchWarning() != null -> OutboundModeVisualState.Warning
        snapshot.mode == "direct" && snapshot.activeRouteLabels.isEmpty() -> OutboundModeVisualState.Off
        snapshot.activeRouteLabels.isNotEmpty() -> OutboundModeVisualState.Active
        else -> OutboundModeVisualState.Off
    }
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.40f),
        border = BorderStroke(1.dp, outboundIndicatorColor(state).copy(alpha = 0.42f))
    ) {
        Column(
            modifier = Modifier.padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                OutboundStateDot(state)
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(
                        text = when {
                            snapshotBusy -> "Проверяю состояние на сервере..."
                            accessIssue != null -> "Обновление пока недоступно"
                            lastCheckError.isNotBlank() -> "Не удалось проверить выходной IP"
                            snapshot != null -> "На сервере: ${outboundServerShortState(snapshot)}"
                            else -> "На сервере: состояние ещё не проверено"
                        },
                        style = MaterialTheme.typography.bodyMedium,
                        fontWeight = FontWeight.SemiBold,
                        color = MaterialTheme.colorScheme.onSurface
                    )
                    Text(
                        text = when {
                            snapshotBusy -> "Читаю активный режим и проверяю конфликтующие маршруты."
                            accessIssue != null -> accessIssue
                            lastCheckError.isNotBlank() -> buildString {
                                if (lastCheckAttemptAt > 0L) {
                                    append("Последняя попытка: ${formatOutboundCheckTime(lastCheckAttemptAt)}. ")
                                }
                                append(lastCheckError)
                            }
                            snapshot != null -> outboundServerStateHint(snapshot)
                            else -> "Откройте блок или нажмите «Обновить состояние», чтобы увидеть, что реально запущено на сервере."
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = if (lastCheckError.isNotBlank()) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            }
            TextButton(
                onClick = onRefreshState,
                enabled = enabled && !snapshotBusy,
                modifier = Modifier.align(Alignment.End)
            ) {
                if (snapshotBusy) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (snapshotBusy) "Проверяю..." else "Обновить состояние")
            }
        }
    }
}

@Composable
private fun OutboundModeButton(
    title: String,
    description: String,
    enabled: Boolean,
    indicator: OutboundModeIndicator,
    onClick: () -> Unit
) {
    OutlinedButton(
        onClick = onClick,
        enabled = enabled,
        modifier = Modifier.fillMaxWidth().heightIn(min = 58.dp),
        shape = RoundedCornerShape(16.dp),
        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 10.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            OutboundStateDot(indicator.state)
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        title,
                        modifier = Modifier.weight(1f),
                        fontWeight = FontWeight.SemiBold,
                        color = LocalContentColor.current,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )
                    Text(
                        indicator.text,
                        modifier = Modifier.padding(start = 8.dp),
                        style = MaterialTheme.typography.labelSmall,
                        color = outboundIndicatorColor(indicator.state),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
                Text(
                    description,
                    style = MaterialTheme.typography.bodySmall,
                    color = LocalContentColor.current.copy(alpha = 0.72f)
                )
            }
        }
    }
}

@Composable
private fun OutboundStateDot(state: OutboundModeVisualState) {
    Surface(
        modifier = Modifier.size(11.dp),
        shape = CircleShape,
        color = outboundIndicatorColor(state),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.surface.copy(alpha = 0.55f))
    ) {}
}

@Composable
private fun OutboundDialogStateBanner(indicator: OutboundModeIndicator) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.38f),
        border = BorderStroke(1.dp, outboundIndicatorColor(indicator.state).copy(alpha = 0.38f))
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 9.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            OutboundStateDot(indicator.state)
            Text(
                "Статус на сервере",
                modifier = Modifier.weight(1f),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
            Text(
                indicator.text,
                style = MaterialTheme.typography.bodySmall,
                fontWeight = FontWeight.SemiBold,
                color = outboundIndicatorColor(indicator.state),
                textAlign = TextAlign.End
            )
        }
    }
}

@Composable
private fun outboundIndicatorColor(state: OutboundModeVisualState): Color = when (state) {
    OutboundModeVisualState.Active -> WDTTColors.connected
    OutboundModeVisualState.Warning -> WDTTColors.warning
    OutboundModeVisualState.Error -> MaterialTheme.colorScheme.error
    OutboundModeVisualState.Off -> MaterialTheme.colorScheme.outline
    OutboundModeVisualState.Unknown -> MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.55f)
}

@Composable
private fun LocalProxyDialog(
    busy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    indicator: OutboundModeIndicator,
    portInput: String,
    loginInput: String,
    passwordInput: String,
    stopEnabled: Boolean,
    removeEnabled: Boolean,
    onPortChanged: (String) -> Unit,
    onLoginChanged: (String) -> Unit,
    onPasswordChanged: (String) -> Unit,
    onDismiss: () -> Unit,
    onInstall: (Int, String, String) -> Unit,
    onCheck: (Int, String, String) -> Unit,
    onOpenWeb: (Int) -> Unit,
    onStop: () -> Unit,
    onRemove: () -> Unit
) {
    var passwordFocused by rememberSaveable { mutableStateOf(false) }
    var confirmRemove by rememberSaveable { mutableStateOf(false) }
    val port = portInput.toIntOrNull()?.takeIf { it in 1..65533 }
    val credentialsIssue = localProxyCredentialsIssue(loginInput, passwordInput)
    OutboundDialogFrame("Прокси на этом VPS", status, progressTitle, progress, onDismiss, feedback) {
        OutboundDialogStateBanner(indicator)
        Text(
            "На этом же VPS будут созданы два входа с одним логином и паролем: SOCKS5 и HTTP. Это удобно как прокси, но IP не маскирует: наружу будет виден текущий сервер.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        OutlinedTextField(
            value = portInput,
            onValueChange = { onPortChanged(it.filter(Char::isDigit).take(5)) },
            label = { Text("Порт SOCKS5") },
            placeholder = { Text("1080") },
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        OutlinedTextField(
            value = loginInput,
            onValueChange = { onLoginChanged(it.filter { c -> !c.isWhitespace() }.take(40)) },
            label = { Text("Логин") },
            singleLine = true,
            isError = credentialsIssue != null && loginInput.isNotBlank(),
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        OutlinedTextField(
            value = passwordInput,
            onValueChange = { onPasswordChanged(it.filter { c -> !c.isWhitespace() }.take(80)) },
            label = { Text("Пароль") },
            singleLine = true,
            isError = credentialsIssue != null && passwordInput.isNotBlank(),
            visualTransformation = if (passwordFocused) VisualTransformation.None else PasswordVisualTransformation(),
            modifier = Modifier
                .fillMaxWidth()
                .onFocusChanged { passwordFocused = it.isFocused },
            shape = RoundedCornerShape(16.dp)
        )
        if (credentialsIssue != null) {
            InlineActionMessage(credentialsIssue)
        }
        if (port != null) {
            Text(
                "SOCKS5: порт $port. HTTP: порт ${port + 1}. Веб-страница 3proxy: порт ${port + 2}. Логин и пароль одинаковые для всех вариантов. «Проверить» не устанавливает прокси, а подключается к уже запущенному SOCKS5 с этими данными.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
        DialogButtons(
            busy = busy,
            primaryBusy = actionTitle.contains("Устанавливаю", ignoreCase = true),
            secondaryBusy = actionTitle.contains("Проверяю прокси", ignoreCase = true),
            primaryText = "Установить",
            primaryBusyText = "Установка...",
            primaryEnabled = port != null && credentialsIssue == null,
            onPrimary = { onInstall(port ?: 1080, loginInput, passwordInput) },
            secondaryText = "Проверить",
            secondaryBusyText = "Проверка...",
            secondaryEnabled = port != null && credentialsIssue == null,
            onSecondary = { onCheck(port ?: 1080, loginInput, passwordInput) }
        )
        OutlinedButton(
            onClick = { onOpenWeb(port ?: 1080) },
            enabled = !busy && port != null && stopEnabled,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp),
            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp)
        ) {
            Text("Открыть веб-страницу 3proxy", textAlign = TextAlign.Center)
        }
        Row(
            modifier = Modifier.fillMaxWidth().height(IntrinsicSize.Min),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onStop,
                enabled = !busy && stopEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                val stopping = actionTitle.contains("Останавливаю", ignoreCase = true)
                if (stopping) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (stopping) "Остановка..." else "Остановить", textAlign = TextAlign.Center)
            }
            OutlinedButton(
                onClick = { confirmRemove = true },
                enabled = !busy && removeEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                val removing = actionTitle.contains("Удаляю", ignoreCase = true)
                if (removing) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (removing) "Удаление..." else "Удалить", textAlign = TextAlign.Center)
            }
        }
    }
    if (confirmRemove) {
        BoundedAlertDialog(
            onDismissRequest = { if (!busy) confirmRemove = false },
            title = { Text("Удалить прокси с этого VPS?") },
            text = {
                Text(
                    "Будут удалены служба, конфигурация и правила доступа к портам. Установленный бинарник 3proxy останется в системе и сможет использоваться при повторной установке."
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        confirmRemove = false
                        onRemove()
                    },
                    enabled = !busy
                ) { Text("Удалить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmRemove = false }, enabled = !busy) { Text("Отмена") }
            }
        )
    }
}

@Composable
private fun ExternalProxyDialog(
    busy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    indicator: OutboundModeIndicator,
    kind: ProxyKind,
    hostInput: String,
    portInput: String,
    loginInput: String,
    passwordInput: String,
    disableEnabled: Boolean,
    deleteEnabled: Boolean,
    onKindChanged: (ProxyKind) -> Unit,
    onHostChanged: (String) -> Unit,
    onPortChanged: (String) -> Unit,
    onLoginChanged: (String) -> Unit,
    onPasswordChanged: (String) -> Unit,
    onDismiss: () -> Unit,
    onCheck: (ProxyKind, String, Int, String, String) -> Unit,
    onEnable: (ProxyKind, String, Int, String, String) -> Unit,
    onDisable: () -> Unit,
    onDelete: () -> Unit
) {
    var passwordFocused by rememberSaveable { mutableStateOf(false) }
    var confirmDelete by rememberSaveable { mutableStateOf(false) }
    val port = portInput.toIntOrNull()?.takeIf { it in 1..65535 }
    val hostValid = hostInput.isValidPublicHost()
    val credentialsIssue = externalProxyCredentialsIssue(loginInput, passwordInput)
    OutboundDialogFrame("Внешний TCP-прокси", status, progressTitle, progress, onDismiss, feedback) {
        OutboundDialogStateBanner(indicator)
        Text(
            "TARVIS будет отправлять обычные TCP-подключения пользователей через выбранный прокси. UDP, QUIC и часть голосового/звонкового трафика могут идти напрямую.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            ProxyKind.entries.forEach { item ->
                FilterChip(
                    selected = kind == item,
                    onClick = { onKindChanged(item) },
                    label = { Text(item.label) }
                )
            }
        }
        OutlinedTextField(
            value = hostInput,
            onValueChange = { onHostChanged(it.filter { c -> !c.isWhitespace() }) },
            label = { Text("Адрес внешнего прокси") },
            placeholder = { Text("proxy.example.com") },
            singleLine = true,
            isError = hostInput.isNotBlank() && !hostValid,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        OutlinedTextField(
            value = portInput,
            onValueChange = { onPortChanged(it.filter(Char::isDigit).take(5)) },
            label = { Text("Порт") },
            placeholder = { Text("1080") },
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        OutlinedTextField(
            value = loginInput,
            onValueChange = { onLoginChanged(it.filter { c -> !c.isWhitespace() }.take(80)) },
            label = { Text("Логин, если нужен") },
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        OutlinedTextField(
            value = passwordInput,
            onValueChange = { onPasswordChanged(it.filter { c -> !c.isWhitespace() }.take(120)) },
            label = { Text("Пароль, если нужен") },
            singleLine = true,
            visualTransformation = if (passwordFocused) VisualTransformation.None else PasswordVisualTransformation(),
            modifier = Modifier
                .fillMaxWidth()
                .onFocusChanged { passwordFocused = it.isFocused },
            shape = RoundedCornerShape(16.dp)
        )
        if (credentialsIssue != null) {
            InlineActionMessage(credentialsIssue)
        }
        Text(
            "При включении прежний внешний выход TARVIS будет выключен, затем начнёт работать этот прокси. Это маскирует только поддерживаемый TCP-трафик пользователей; обычный интернет самого сервера не меняется.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.error
        )
        DialogButtons(
            busy = busy,
            primaryBusy = actionTitle.contains("включаю внешний TCP-прокси", ignoreCase = true),
            secondaryBusy = actionTitle.contains("Проверяю доступность", ignoreCase = true),
            primaryText = "Включить",
            primaryBusyText = "Включение...",
            primaryEnabled = hostValid && port != null && credentialsIssue == null,
            onPrimary = { onEnable(kind, hostInput.trim(), port ?: 1080, loginInput, passwordInput) },
            secondaryText = "Проверить",
            secondaryBusyText = "Проверка...",
            secondaryEnabled = hostValid && port != null && credentialsIssue == null,
            onSecondary = { onCheck(kind, hostInput.trim(), port ?: 1080, loginInput, passwordInput) }
        )
        Row(
            modifier = Modifier.fillMaxWidth().height(IntrinsicSize.Min),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onDisable,
                enabled = !busy && disableEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                val disabling = actionTitle.contains("Возвращаю", ignoreCase = true)
                if (disabling) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (disabling) "Отключение..." else "Отключить")
            }
            OutlinedButton(
                onClick = { confirmDelete = true },
                enabled = !busy && deleteEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                Text("Удалить")
            }
        }
    }
    if (confirmDelete) {
        BoundedAlertDialog(
            onDismissRequest = { if (!busy) confirmDelete = false },
            title = { Text("Удалить настройки внешнего прокси?") },
            text = {
                Text("С текущего VPS будут удалены служба, конфигурация, сохранённые реквизиты и правила перенаправления внешнего TCP-прокси.")
            },
            confirmButton = {
                Button(
                    onClick = {
                        confirmDelete = false
                        onDelete()
                    },
                    enabled = !busy
                ) { Text("Удалить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmDelete = false }, enabled = !busy) { Text("Отмена") }
            }
        )
    }
}

@Composable
private fun WireGuardExitVpsDialog(
    busy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    indicator: OutboundModeIndicator,
    hostInput: String,
    sshPortInput: String,
    userInput: String,
    passwordInput: String,
    sshAuthMode: String,
    privateKeyConfigured: Boolean,
    hasSshAuthentication: Boolean,
    wgPortInput: String,
    disableEnabled: Boolean,
    checkEnabled: Boolean,
    deleteEnabled: Boolean,
    onHostChanged: (String) -> Unit,
    onSshPortChanged: (String) -> Unit,
    onUserChanged: (String) -> Unit,
    onPasswordChanged: (String) -> Unit,
    onSshAuthModeChanged: (String) -> Unit,
    onEditSshKey: () -> Unit,
    onSshHelp: () -> Unit,
    onWgPortChanged: (String) -> Unit,
    onDismiss: () -> Unit,
    onInstall: (String, Int, String, String, Int) -> Unit,
    onCheck: () -> Unit,
    onDisable: () -> Unit,
    onDelete: () -> Unit
) {
    var passwordFocused by rememberSaveable { mutableStateOf(false) }
    var confirmDelete by rememberSaveable { mutableStateOf(false) }
    val hostValid = hostInput.isValidPublicHost()
    val sshPort = sshPortInput.toIntOrNull()?.takeIf { it in 1..65535 }
    val wgPort = wgPortInput.toIntOrNull()?.takeIf { it in 1..65535 }
    OutboundDialogFrame("Выход через другой сервер", status, progressTitle, progress, onDismiss, feedback) {
        OutboundDialogStateBanner(indicator)
        Text(
            "TARVIS подключит текущий сервер к другому VPS по WireGuard и будет выпускать пользователей TARVIS в интернет через этот второй сервер. Это самый понятный вариант для отдельного выходного IP.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(2.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text("Вход на дополнительный VPS", style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f, fill = false))
            HintIconButton(hint = "Как работает вход по SSH",
                onClick = onSshHelp,
                modifier = Modifier.size(32.dp).remoteHelpFocus(),
            ) {
                Icon(Icons.AutoMirrored.Filled.HelpOutline, contentDescription = "Как работает вход по SSH", modifier = Modifier.size(20.dp))
            }
        }
        SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
            listOf("password" to "Пароль", "key" to "SSH-ключ").forEachIndexed { index, (mode, label) ->
                SegmentedButton(
                    selected = sshAuthMode == mode,
                    onClick = { onSshAuthModeChanged(mode) },
                    shape = SegmentedButtonDefaults.itemShape(index, 2),
                    enabled = !busy,
                    icon = {
                        StableSegmentedButtonIcon(selected = sshAuthMode == mode)
                    },
                ) {
                    Text(
                        label,
                        modifier = Modifier.fillMaxWidth(),
                        maxLines = 1,
                        textAlign = TextAlign.Center,
                    )
                }
            }
        }
        OutlinedTextField(
            value = hostInput,
            onValueChange = { onHostChanged(it.filter { c -> !c.isWhitespace() }) },
            label = { Text("Адрес другого сервера") },
            placeholder = { Text("exit.example.com") },
            singleLine = true,
            isError = hostInput.isNotBlank() && !hostValid,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
            OutlinedTextField(
                value = userInput,
                onValueChange = { onUserChanged(it.filter { c -> !c.isWhitespace() }) },
                label = { Text("Логин SSH") },
                singleLine = true,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(16.dp)
            )
            OutlinedTextField(
                value = sshPortInput,
                onValueChange = { onSshPortChanged(it.filter(Char::isDigit).take(5)) },
                label = { Text("SSH порт") },
                singleLine = true,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(16.dp)
            )
        }
        OutlinedTextField(
            value = passwordInput,
            onValueChange = { onPasswordChanged(it) },
            label = { Text(if (sshAuthMode == "key") "Пароль sudo" else "SSH-пароль другого сервера") },
            singleLine = true,
            visualTransformation = if (passwordFocused) VisualTransformation.None else PasswordVisualTransformation(),
            modifier = Modifier
                .fillMaxWidth()
                .onFocusChanged { passwordFocused = it.isFocused },
            shape = RoundedCornerShape(16.dp)
        )
        if (sshAuthMode == "key") {
            OutlinedButton(
                onClick = onEditSshKey,
                enabled = !busy,
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                colors = ButtonDefaults.outlinedButtonColors(
                    containerColor = if (!hasSshAuthentication) MaterialTheme.colorScheme.errorContainer else MaterialTheme.colorScheme.surface
                )
            ) {
                Icon(Icons.Default.Key, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(8.dp))
                Text(if (privateKeyConfigured) "Приватный SSH-ключ добавлен" else "Добавить приватный SSH-ключ")
            }
        }
        OutlinedTextField(
            value = wgPortInput,
            onValueChange = { onWgPortChanged(it.filter(Char::isDigit).take(5)) },
            label = { Text("UDP-порт WireGuard") },
            supportingText = { Text("Порт будет открыт на дополнительном VPS.") },
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        Text(
            "Если настройка не получится, TARVIS восстановит прежние настройки на обоих VPS. DNS-параметры профиля здесь не применяются: DNS для клиентов задаётся в основных настройках TARVIS. Приватный SSH-ключ дополнительного VPS хранится только на этом Android-устройстве; после переустановки приложения его потребуется добавить снова.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.error
        )
        Text(
            "«Отключить» возвращает прямой выход на текущем VPS и оставляет WireGuard на дополнительном VPS готовым для повторного включения. «Удалить» очищает созданную TARVIS-конфигурацию на обоих VPS.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        DialogButtons(
            busy = busy,
            primaryBusy = actionTitle.contains("Настраиваю WireGuard", ignoreCase = true),
            secondaryBusy = actionTitle.contains("Проверяю выход", ignoreCase = true),
            primaryText = "Настроить выход",
            primaryBusyText = "Настройка...",
            primaryEnabled = hostValid && sshPort != null && wgPort != null && userInput.isNotBlank() && hasSshAuthentication,
            onPrimary = { onInstall(hostInput.trim(), sshPort ?: 22, userInput, passwordInput, wgPort ?: 51820) },
            secondaryText = "Проверить",
            secondaryBusyText = "Проверка...",
            secondaryEnabled = checkEnabled,
            onSecondary = onCheck
        )
        Row(
            modifier = Modifier.fillMaxWidth().height(IntrinsicSize.Min),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onDisable,
                enabled = !busy && disableEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                val disabling = actionTitle.contains("Возвращаю", ignoreCase = true)
                if (disabling) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (disabling) "Отключение..." else "Отключить")
            }
            OutlinedButton(
                onClick = { confirmDelete = true },
                enabled = !busy && deleteEnabled && hostValid && sshPort != null &&
                    userInput.isNotBlank() && hasSshAuthentication,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                Text("Удалить")
            }
        }
    }
    if (confirmDelete) {
        BoundedAlertDialog(
            onDismissRequest = { if (!busy) confirmDelete = false },
            title = { Text("Удалить выход через другой сервер?") },
            text = {
                Text(
                    "Текущий VPS сначала вернётся на прямой выход. Затем на дополнительном VPS будут удалены созданные TARVIS WireGuard-служба, конфигурация, ключи и правила firewall. Потребуется рабочий SSH-доступ к обоим серверам."
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        confirmDelete = false
                        onDelete()
                    },
                    enabled = !busy
                ) { Text("Удалить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmDelete = false }, enabled = !busy) { Text("Отмена") }
            }
        )
    }
}

@Composable
private fun FreeWarpDialog(
    busy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    indicator: OutboundModeIndicator,
    mtuInput: String,
    disableEnabled: Boolean,
    checkEnabled: Boolean,
    restartEnabled: Boolean,
    updateToolEnabled: Boolean,
    deleteEnabled: Boolean,
    resetRegistrationEnabled: Boolean,
    onMtuChanged: (String) -> Unit,
    onDismiss: () -> Unit,
    onInstall: (Int) -> Unit,
    onCheck: () -> Unit,
    onRestart: () -> Unit,
    onUpdateTool: () -> Unit,
    onResetRegistration: () -> Unit,
    onDisable: () -> Unit,
    onDelete: () -> Unit
) {
    var termsAccepted by rememberSaveable { mutableStateOf(false) }
    var confirmDelete by rememberSaveable { mutableStateOf(false) }
    var confirmReset by rememberSaveable { mutableStateOf(false) }
    val mtu = mtuInput.toIntOrNull()?.takeIf { it in 1280..1500 }
    OutboundDialogFrame("Бесплатный WARP", status, progressTitle, progress, onDismiss, feedback) {
        OutboundDialogStateBanner(indicator)
        Text(
            "TARVIS автоматически зарегистрирует бесплатный Cloudflare WARP и направит через него только трафик TARVIS-пользователей. Второй сервер и готовый конфиг не нужны.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "Сайты будут видеть общий выходной IP Cloudflare вместо IP вашего VPS. Адрес может меняться, страну и постоянный IP выбрать нельзя; отдельные сайты могут ограничивать WARP.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "Для регистрации используется неофициальный wgcf. При установке и восстановлении TARVIS проверяет последний стабильный выпуск на GitHub и его SHA-256. Резервный выпуск — $WGCF_VERSION. При обычном перезапуске и автопроверке обновления не скачиваются. Ключи и профиль остаются на сервере с правами 600.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        OutlinedTextField(
            value = mtuInput,
            onValueChange = { onMtuChanged(it.filter(Char::isDigit).take(4)) },
            label = { Text("MTU WARP") },
            supportingText = {
                Text(
                    if (mtu == null) "Допустимо от 1280 до 1500."
                    else "1280 — максимальная совместимость; 1392/1420 иногда дают лучшую скорость."
                )
            },
            isError = mtu == null,
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            listOf(1280, 1392, 1420).forEach { value ->
                OutlinedButton(
                    onClick = { onMtuChanged(value.toString()) },
                    enabled = !busy,
                    modifier = Modifier.weight(1f),
                    contentPadding = PaddingValues(horizontal = 4.dp, vertical = 6.dp),
                    shape = RoundedCornerShape(14.dp)
                ) {
                    Text(value.toString())
                }
            }
        }
        Text(
            "Изменение MTU применяется при «Установить / восстановить» без создания новой регистрации, если сохранённый аккаунт WARP уже есть на сервере. Остальные параметры WARP защищены от ручного ввода. DNS из профиля не меняет DNS самого VPS.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "Устанавливается только бесплатный WARP, без WARP+ и Zero Trust. Если первый запуск нестабилен, приложение само попробует несколько MTU и endpoint WARP; если Cloudflare ограничил WARP в регионе, включение будет отменено и сохранится прямой выход.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.tertiary
        )
        Text(
            "IPv4 и IPv6 выбираются автоматически. Если сервер не разрешает IPv6, WARP продолжит включение с IPv4 в той же попытке. При следующем запуске доступность IPv6 проверяется заново.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "«Отключить» только возвращает прямой выход и оставляет регистрацию WARP на сервере. «Удалить» стирает регистрацию, ключи, профиль и автопроверку; следующая установка создаст WARP заново.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Surface(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(16.dp))
                .remoteFocusOutline(RoundedCornerShape(16.dp), enabled = !busy)
                .clickable(enabled = !busy) { termsAccepted = !termsAccepted },
            shape = RoundedCornerShape(16.dp),
            color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 10.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Checkbox(
                    checked = termsAccepted,
                    onCheckedChange = { termsAccepted = it },
                    enabled = !busy
                )
                Text(
                    "Я разрешаю создать WARP-регистрацию и принимаю условия Cloudflare: cloudflare.com/terms",
                    style = MaterialTheme.typography.bodySmall,
                    modifier = Modifier.weight(1f)
                )
            }
        }
        val installing = actionTitle.contains("Устанавливаю", ignoreCase = true)
        Button(
            onClick = { mtu?.let(onInstall) },
            enabled = !busy && termsAccepted && mtu != null,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            if (installing) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(8.dp))
            }
            Text(if (installing) "Установка..." else "Установить / восстановить", fontWeight = FontWeight.Bold)
        }
        OutlinedButton(
            onClick = onCheck,
            enabled = !busy && checkEnabled,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            val checking = actionTitle == "Проверяю бесплатный WARP"
            if (checking) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(if (checking) "Проверка..." else "Проверить", fontWeight = FontWeight.SemiBold)
        }
        OutlinedButton(
            onClick = onRestart,
            enabled = !busy && restartEnabled,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            val restarting = actionTitle.contains("Перезапускаю", ignoreCase = true)
            if (restarting) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(if (restarting) "Перезапуск..." else "Перезапустить и проверить", fontWeight = FontWeight.SemiBold)
        }
        OutlinedButton(
            onClick = onUpdateTool,
            enabled = !busy && updateToolEnabled,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            val updating = actionTitle.contains("обновление wgcf", ignoreCase = true)
            if (updating) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(if (updating) "Обновление..." else "Проверить обновление wgcf", fontWeight = FontWeight.SemiBold)
        }
        OutlinedButton(
            onClick = { confirmReset = true },
            enabled = !busy && resetRegistrationEnabled,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            val resetting = actionTitle.contains("Сбрасываю регистрацию", ignoreCase = true)
            if (resetting) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(if (resetting) "Сброс..." else "Сбросить регистрацию WARP", fontWeight = FontWeight.SemiBold)
        }
        Row(
            modifier = Modifier.fillMaxWidth().height(IntrinsicSize.Min),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onDisable,
                enabled = !busy && disableEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                Text("Отключить", textAlign = TextAlign.Center)
            }
            OutlinedButton(
                onClick = { confirmDelete = true },
                enabled = !busy && deleteEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                Text("Удалить", textAlign = TextAlign.Center)
            }
        }
    }
    if (confirmReset) {
        BoundedAlertDialog(
            onDismissRequest = { confirmReset = false },
            title = { Text("Сбросить регистрацию WARP?") },
            text = {
                Text("Приложение отключит WARP, удалит текущую бесплатную регистрацию, ключи и профиль, но оставит проверенный инструмент wgcf. Следующая установка создаст новую регистрацию Cloudflare WARP.")
            },
            confirmButton = {
                Button(onClick = {
                    confirmReset = false
                    onResetRegistration()
                }) { Text("Сбросить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmReset = false }) { Text("Отмена") }
            }
        )
    }
    if (confirmDelete) {
        BoundedAlertDialog(
            onDismissRequest = { confirmDelete = false },
            title = { Text("Удалить бесплатный WARP?") },
            text = {
                Text("Регистрация, ключи, WireGuard-профиль и автоматическая проверка WARP будут удалены с сервера. Трафик TARVIS вернётся на прямой выход через VPS.")
            },
            confirmButton = {
                Button(onClick = {
                    confirmDelete = false
                    onDelete()
                }) { Text("Удалить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmDelete = false }) { Text("Отмена") }
            }
        )
    }
}

@Composable
private fun TunInterfaceDialog(
    busy: Boolean,
    candidatesBusy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    indicator: OutboundModeIndicator,
    interfaceInput: String,
    candidates: List<TunInterfaceCandidate>,
    disableEnabled: Boolean,
    checkEnabled: Boolean,
    deleteEnabled: Boolean,
    onInterfaceChanged: (String) -> Unit,
    onRefreshCandidates: () -> Unit,
    onDismiss: () -> Unit,
    onEnable: (String) -> Unit,
    onCheck: () -> Unit,
    onDisable: () -> Unit,
    onDelete: () -> Unit
) {
    var confirmDelete by rememberSaveable { mutableStateOf(false) }
    var showSetupHelp by rememberSaveable { mutableStateOf(false) }
    val normalizedInterface = interfaceInput.trim()
    val interfaceIssue = tunInterfaceSelectionIssue(normalizedInterface, candidates)
    OutboundDialogFrame("Существующий TUN-интерфейс", status, progressTitle, progress, onDismiss, feedback) {
        OutboundDialogStateBanner(indicator)
        Text(
            "Использует уже подготовленный на сервере TUN. TARVIS добавляет только собственные маршруты клиентской подсети и не меняет конфигурацию Xray, sing-box или другой службы.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "Пока это окно открыто, состояние сервера обновляется автоматически каждые 10 секунд. Если TUN пропадёт, здесь появится предупреждение, а прямой выход трафика TARVIS будет заблокирован.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(2.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                "Подготовка внешнего TUN",
                style = MaterialTheme.typography.labelLarge,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier.weight(1f, fill = false)
            )
            HintIconButton(hint = "Как подготовить TUN-интерфейс",
                onClick = { showSetupHelp = true },
                enabled = !busy,
                modifier = Modifier.size(32.dp).remoteHelpFocus(enabled = !busy)
            ) {
                Icon(
                    Icons.AutoMirrored.Filled.HelpOutline,
                    contentDescription = "Как подготовить TUN-интерфейс",
                    modifier = Modifier.size(20.dp)
                )
            }
        }
        Column(
            modifier = Modifier.fillMaxWidth(),
            verticalArrangement = Arrangement.spacedBy(2.dp)
        ) {
            Text("Найденные кандидаты", style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.SemiBold)
            TextButton(
                onClick = onRefreshCandidates,
                enabled = !busy && !candidatesBusy,
                modifier = Modifier.align(Alignment.Start)
            ) {
                if (candidatesBusy) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                } else {
                    Icon(Icons.Default.Search, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (candidatesBusy) "Поиск..." else "Обновить")
            }
        }
        if (candidates.isEmpty() && !candidatesBusy) {
            Text(
                "Кандидаты не найдены. Точное имя можно ввести вручную ниже.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        } else {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                candidates.forEach { candidate ->
                    Surface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(8.dp))
                            .remoteFocusOutline(
                                RoundedCornerShape(8.dp),
                                enabled = !busy && !candidatesBusy,
                            )
                            .clickable(enabled = !busy && !candidatesBusy) {
                                onInterfaceChanged(candidate.name)
                            },
                        shape = RoundedCornerShape(8.dp),
                        color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.35f),
                        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.25f))
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 10.dp, vertical = 7.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            RadioButton(
                                selected = normalizedInterface == candidate.name,
                                onClick = { onInterfaceChanged(candidate.name) },
                                enabled = !busy && !candidatesBusy
                            )
                            Text(candidate.name, modifier = Modifier.weight(1f), fontWeight = FontWeight.SemiBold)
                            Text(
                                if (candidate.isUp) "поднят" else "остановлен",
                                style = MaterialTheme.typography.labelSmall,
                                color = if (candidate.isUp) WDTTColors.connected else MaterialTheme.colorScheme.error
                            )
                        }
                    }
                }
            }
        }
        OutlinedTextField(
            value = interfaceInput,
            onValueChange = onInterfaceChanged,
            label = { Text("Имя TUN-интерфейса") },
            placeholder = { Text("xray0") },
            singleLine = true,
            isError = interfaceIssue != null && interfaceInput.isNotBlank(),
            supportingText = {
                Text(interfaceIssue ?: "Выберите кандидата выше или укажите точное имя вручную.")
            },
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp),
            enabled = !busy
        )
        DialogButtons(
            busy = busy,
            primaryBusy = actionTitle.contains("Включаю выход через TUN", ignoreCase = true),
            secondaryBusy = actionTitle.contains("Проверяю выход через TUN", ignoreCase = true),
            primaryText = "Включить",
            primaryBusyText = "Включение...",
            primaryEnabled = interfaceIssue == null,
            onPrimary = { onEnable(normalizedInterface) },
            secondaryText = "Проверить",
            secondaryBusyText = "Проверка...",
            secondaryEnabled = checkEnabled,
            onSecondary = onCheck
        )
        Column(
            modifier = Modifier.fillMaxWidth(),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onDisable,
                enabled = !busy && disableEnabled,
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                Text(if (actionTitle.contains("Возвращаю", true)) "Отключение..." else "Отключить", textAlign = TextAlign.Center)
            }
            OutlinedButton(
                onClick = { confirmDelete = true },
                enabled = !busy && deleteEnabled,
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                Text(if (actionTitle.contains("Удаляю настройку TUN", true)) "Удаление..." else "Удалить", textAlign = TextAlign.Center)
            }
        }
    }
    if (showSetupHelp) {
        SettingsDialogLayout(
            title = "Как подготовить TUN-интерфейс",
            onDismiss = { showSetupHelp = false },
        ) {
            Text("1. Создайте и запустите TUN-интерфейс в Xray, sing-box или другом приложении на этом сервере.")
            Text("2. Настройте правила маршрутизации внутри этого приложения. Для правил по доменам включите распознавание доменов там же. TARVIS не меняет эти настройки.")
            Text("3. Вернитесь сюда, обновите кандидатов и выберите имя поднятого интерфейса. Если его нет в списке, введите точное имя вручную. Системные интерфейсы сервера использовать нельзя.")
            Text("4. После включения проверьте выход. Если внешний TUN остановится, клиентский трафик TARVIS будет заблокирован до его восстановления или возврата в прямой режим.")
            Text("5. Пока открыт блок или окно TUN, TARVIS перечитывает состояние сервера каждые 10 секунд. Если внешний TUN пропадёт, приложение покажет предупреждение, а трафик TARVIS останется заблокированным до восстановления TUN или возврата в прямой режим.")
        }
    }
    if (confirmDelete) {
        BoundedAlertDialog(
            onDismissRequest = { if (!busy) confirmDelete = false },
            title = { Text("Удалить настройку TUN-выхода?") },
            text = {
                Text("TARVIS удалит только собственную службу, маршруты и сохранённое имя интерфейса. Сам TUN-интерфейс и создавшее его приложение останутся без изменений.")
            },
            confirmButton = {
                Button(
                    onClick = {
                        confirmDelete = false
                        onDelete()
                    },
                    enabled = !busy
                ) { Text("Удалить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmDelete = false }, enabled = !busy) { Text("Отмена") }
            }
        )
    }
}

@Composable
private fun ImportedWireGuardDialog(
    busy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    indicator: OutboundModeIndicator,
    initialConfig: String,
    disableEnabled: Boolean,
    serverCheckEnabled: Boolean,
    deleteEnabled: Boolean,
    onConfigChanged: (String) -> Unit,
    onPickFile: () -> Unit,
    onDismiss: () -> Unit,
    onValidate: (String) -> Unit,
    onEnable: (String) -> Unit,
    onDisable: () -> Unit,
    onServerCheck: () -> Unit,
    onDelete: () -> Unit
) {
    var configText by rememberSaveable(initialConfig) { mutableStateOf(initialConfig) }
    var confirmDelete by rememberSaveable { mutableStateOf(false) }
    val valid = configText.isNotBlank() && validateWireGuardConfigText(configText).isSuccess
    OutboundDialogFrame("VPN/WireGuard-файл", status, progressTitle, progress, onDismiss, feedback) {
        OutboundDialogStateBanner(indicator)
        Text(
            "Можно выбрать готовый WireGuard .conf от VPN-провайдера, собственного WARP/WARP+ или другой совместимой службы. Для автоматической бесплатной регистрации WARP используйте отдельный вариант «Бесплатный WARP».",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "TARVIS применит файл только к пользователям TARVIS и не поменяет обычный интернет самого сервера. Перед включением приложение проверит, что на сервере нет конфликтующего выходного маршрута.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        OutlinedButton(onClick = onPickFile, enabled = !busy, modifier = Modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp)) {
            Text("Выбрать VPN/WireGuard-файл")
        }
        OutlinedTextField(
            value = configText,
            onValueChange = {
                configText = it
                onConfigChanged(it)
            },
            label = { Text("Содержимое WireGuard .conf") },
            minLines = 8,
            maxLines = 14,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(16.dp)
        )
        Text(
            "Команды запуска и остановки из выбранного файла не выполняются. Это защита от настроек, которые могли бы изменить сеть всего сервера.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.error
        )
        Text(
            "«Отключить» возвращает прямой выход, но оставляет файл для повторного включения. «Удалить» стирает рабочий файл и сохранённую копию из серверного профиля.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        DialogButtons(
            busy = busy,
            primaryBusy = actionTitle.contains("Включаю VPN/WireGuard", ignoreCase = true),
            secondaryBusy = false,
            primaryText = "Включить",
            primaryBusyText = "Включение...",
            primaryEnabled = valid,
            onPrimary = { onEnable(configText) },
            secondaryText = "Проверить файл",
            secondaryBusyText = "Проверка...",
            onSecondary = { onValidate(configText) }
        )
        OutlinedButton(
            onClick = onServerCheck,
            enabled = !busy && serverCheckEnabled,
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            val checkingServer = actionTitle.contains("Проверяю установленный", ignoreCase = true)
            if (checkingServer) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(if (checkingServer) "Проверка..." else "Проверить на сервере", fontWeight = FontWeight.SemiBold)
        }
        Row(
            modifier = Modifier.fillMaxWidth().height(IntrinsicSize.Min),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onDisable,
                enabled = !busy && disableEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                val disabling = actionTitle.contains("Возвращаю", ignoreCase = true)
                if (disabling) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (disabling) "Отключение..." else "Отключить", textAlign = TextAlign.Center)
            }
            OutlinedButton(
                onClick = { confirmDelete = true },
                enabled = !busy && deleteEnabled,
                modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp)
            ) {
                val deleting = actionTitle.contains("Удаляю WireGuard", ignoreCase = true)
                if (deleting) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                }
                Text(if (deleting) "Удаление..." else "Удалить", textAlign = TextAlign.Center)
            }
        }
    }
    if (confirmDelete) {
        BoundedAlertDialog(
            onDismissRequest = { if (!busy) confirmDelete = false },
            title = { Text("Удалить VPN/WireGuard-файл?") },
            text = {
                Text(
                    "Рабочий файл и его сохранённая копия на текущем сервере будут удалены, а выход TARVIS вернётся на прямой. Для повторного включения потребуется выбрать файл заново."
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        confirmDelete = false
                        onDelete()
                    },
                    enabled = !busy
                ) { Text("Удалить") }
            },
            dismissButton = {
                TextButton(onClick = { confirmDelete = false }, enabled = !busy) { Text("Отмена") }
            }
        )
    }
}

@Composable
private fun OutboundDiagnosticsDialog(
    busy: Boolean,
    status: String,
    feedback: OutboundActionFeedback?,
    actionTitle: String,
    progressTitle: String,
    progress: Float,
    cleanupEnabled: Boolean,
    onDismiss: () -> Unit,
    onRun: () -> Unit,
    onCleanup: () -> Unit
) {
    OutboundDialogFrame("Диагностика выхода TARVIS", status, progressTitle, progress, onDismiss, feedback) {
        Text(
            "Диагностика показывает, какой выход сейчас включён, какой внешний IP видит сервер и какие сетевые правила применены для TARVIS.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        DialogButtons(
            busy = busy,
            primaryBusy = actionTitle.contains("диагност", ignoreCase = true),
            secondaryBusy = actionTitle.contains("Возвращаю", ignoreCase = true),
            primaryText = "Показать статус",
            primaryBusyText = "Диагностика...",
            primaryEnabled = true,
            onPrimary = onRun,
            secondaryText = "Вернуть прямой выход",
            secondaryBusyText = "Возврат...",
            secondaryEnabled = cleanupEnabled,
            onSecondary = onCleanup
        )
    }
}

@Composable
private fun ServerSshConnectionRow(
    host: String,
    port: Int,
    authMode: String,
    accessReady: Boolean,
    settingsReady: Boolean,
    busy: Boolean,
    installMode: Boolean,
    onAccess: () -> Unit,
    onSettings: () -> Unit,
) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text("SSH: ${host.ifBlank { "сервер не указан" }}", style = MaterialTheme.typography.bodyMedium,
                fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(
                if (accessReady) "SSH · ${if (authMode == "key") "ключ" else "пароль"} · порт $port"
                else "Нужны настройки SSH",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        ServerSetupIcon(
            icon = Icons.Default.Key, label = "SSH", description = "Доступ к серверу",
            needsAttention = !accessReady, enabled = !busy, onClick = onAccess,
        )
        ServerSetupIcon(
            icon = Icons.Default.Settings, label = "Параметры",
            description = if (installMode) "Параметры установки" else "Главный пароль администратора",
            needsAttention = !settingsReady, enabled = !busy, onClick = onSettings,
        )
    }
}

@Composable
private fun InlineActionMessage(status: String, modifier: Modifier = Modifier) {
    val isError = status.startsWith("Ошибка", true) ||
        status.startsWith("Укажите", true) ||
        status.startsWith("В логине", true) ||
        status.startsWith("В пароле", true) ||
        status.startsWith("Пароль должен", true) ||
        status.startsWith("Для указанного", true) ||
        status.startsWith("Для пароля", true) ||
        status.startsWith("Логин внешнего", true) ||
        status.startsWith("Пароль внешнего", true) ||
        status.startsWith("Выбран публичный", true) ||
        status.startsWith("Формат ключа", true) ||
        status.contains("добавьте приватный", true) ||
        status.contains("обрезан", true) ||
        status.contains("не удалось", true) ||
        status.contains("недоступ", true) ||
        status.contains("запрещ", true) ||
        status.contains("отклонил", true) ||
        status.contains("повреж", true) ||
        status.contains("превыш", true) ||
        status.contains("нет текста", true) ||
        status.startsWith("error:", true)
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(14.dp),
        color = if (isError) {
            MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.55f)
        } else {
            MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f)
        },
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.22f))
    ) {
        Text(
            status,
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurface
        )
    }
}

@Composable
private fun OutboundDialogFrame(
    title: String,
    status: String,
    progressTitle: String,
    progress: Float,
    onDismiss: () -> Unit,
    feedback: OutboundActionFeedback?,
    content: @Composable ColumnScope.() -> Unit
) {
    val scrollState = rememberScrollState()
    val density = LocalDensity.current
    var viewportBounds by remember { mutableStateOf<androidx.compose.ui.geometry.Rect?>(null) }
    var progressBounds by remember { mutableStateOf<androidx.compose.ui.geometry.Rect?>(null) }
    var statusBounds by remember { mutableStateOf<androidx.compose.ui.geometry.Rect?>(null) }
    LaunchedEffect(status, progressTitle.isNotBlank()) {
        if (status.isNotBlank() || progressTitle.isNotBlank()) {
            kotlinx.coroutines.delay(80)
            val bounds = if (status.isNotBlank()) statusBounds else progressBounds
            val viewport = viewportBounds
            if (bounds != null && viewport != null) {
                val marginPx = with(density) { 12.dp.toPx() }
                val delta = when {
                    bounds.bottom > viewport.bottom - marginPx ->
                        bounds.bottom - (viewport.bottom - marginPx)
                    bounds.top < viewport.top + marginPx ->
                        bounds.top - (viewport.top + marginPx)
                    else -> 0f
                }
                if (kotlin.math.abs(delta) >= 1f) {
                    scrollState.animateScrollTo(
                        value = (scrollState.value + delta.toInt()).coerceIn(0, scrollState.maxValue),
                        animationSpec = tween(
                            durationMillis = 320,
                            easing = androidx.compose.animation.core.FastOutSlowInEasing
                        )
                    )
                }
            }
        }
    }
    BoundedAppDialog(properties = androidx.compose.ui.window.DialogProperties(), onDismissRequest = onDismiss) {
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize().padding(8.dp),
            contentAlignment = Alignment.Center
        ) {
            Surface(
                modifier = Modifier
                    .fillMaxWidth(0.96f)
                    .widthIn(max = 720.dp)
                    .heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                contentColor = MaterialTheme.colorScheme.onSurface,
                tonalElevation = 8.dp
            ) {
                Column(
                    modifier = Modifier
                        .padding(24.dp)
                        .fillMaxWidth()
                        .onGloballyPositioned { viewportBounds = it.boundsInWindow() }
                        .verticalScroll(scrollState),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            title,
                            modifier = Modifier.weight(1f),
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold
                        )
                        IconButton(
                            onClick = onDismiss,
                            modifier = Modifier.remoteIconButtonFocus(),
                        ) {
                            Icon(Icons.Default.Close, contentDescription = "Закрыть")
                        }
                    }
                    content()
                    if (progressTitle.isNotBlank()) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .onGloballyPositioned { progressBounds = it.boundsInWindow() }
                        ) {
                            DeployProgressPanel(
                                title = progressTitle,
                                progress = progress,
                                determinate = true
                            )
                        }
                    }
                    if (status.isNotBlank()) {
                        val resultModifier = Modifier.onGloballyPositioned { statusBounds = it.boundsInWindow() }
                        if (feedback?.summary == status) OutboundActionMessage(feedback, resultModifier)
                        else InlineActionMessage(status, resultModifier)
                    }
                    Spacer(Modifier.height(4.dp))
                }
            }
        }
    }
}

@Composable
private fun DialogButtons(
    busy: Boolean,
    primaryBusy: Boolean = busy,
    secondaryBusy: Boolean = false,
    primaryText: String,
    primaryBusyText: String = busyButtonText(primaryText),
    primaryEnabled: Boolean,
    onPrimary: () -> Unit,
    secondaryText: String,
    secondaryBusyText: String = busyButtonText(secondaryText),
    secondaryEnabled: Boolean = true,
    onSecondary: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth().height(IntrinsicSize.Min),
        horizontalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        OutlinedButton(
            onClick = onSecondary,
            enabled = !busy && secondaryEnabled,
            modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp),
            contentPadding = PaddingValues(horizontal = if (secondaryBusy) 6.dp else 10.dp, vertical = 8.dp)
        ) {
            if (secondaryBusy) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(
                if (secondaryBusy) secondaryBusyText else secondaryText,
                fontWeight = FontWeight.SemiBold,
                textAlign = TextAlign.Center
            )
        }
        Button(
            onClick = onPrimary,
            enabled = !busy && primaryEnabled,
            modifier = Modifier.weight(1f).fillMaxHeight().heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp),
            contentPadding = PaddingValues(horizontal = if (primaryBusy) 6.dp else 10.dp, vertical = 8.dp)
        ) {
            if (primaryBusy) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                Spacer(Modifier.width(6.dp))
            }
            Text(
                if (primaryBusy) primaryBusyText else primaryText,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center
            )
        }
    }
}

private fun busyButtonText(text: String): String = when {
    text.contains("Установ", ignoreCase = true) -> "Установка..."
    text.contains("Провер", ignoreCase = true) -> "Проверка..."
    text.contains("Включ", ignoreCase = true) -> "Включение..."
    text.contains("Настро", ignoreCase = true) -> "Настройка..."
    text.contains("Отключ", ignoreCase = true) -> "Отключение..."
    text.contains("Удал", ignoreCase = true) -> "Удаление..."
    text.contains("Вернуть", ignoreCase = true) -> "Возврат..."
    text.contains("Показать", ignoreCase = true) -> "Проверка..."
    else -> "Выполняю..."
}

internal fun serverDiagnosticsScript(
    expectedDtlsPort: Int? = null,
    expectedWgPort: Int? = null,
    expectedClientPort: Int? = null
): String {
    val dtlsPort = expectedDtlsPort?.takeIf { it in 1..65535 } ?: 56000
    val wgPort = expectedWgPort?.takeIf { it in 1..65535 } ?: 56001
    val clientPort = expectedClientPort?.takeIf { it in 1..65535 } ?: 9000
    return """
    set +e
    ${outboundProbeFunctions().replace("\n", "\n    ")}
    WDTT_EXPECTED_DTLS_PORT="$dtlsPort"
    WDTT_EXPECTED_WG_PORT="$wgPort"
    WDTT_EXPECTED_CLIENT_PORT="$clientPort"
    WDTT_WGCF_URL="$WGCF_LINUX_AMD64_URL"
    WDTT_WGCF_API="$WGCF_LATEST_RELEASE_API"
    wdtt_diag_safe() {
      printf '%s' "${'$'}1" | tr '\n\r|' '   ' | sed -E 's/[[:space:]]+/ /g; s/^ //; s/ ${'$'}//' | cut -c1-700
    }
    wdtt_diag_emit() {
      severity="${'$'}1"
      title="${'$'}(wdtt_diag_safe "${'$'}2")"
      status="${'$'}(wdtt_diag_safe "${'$'}3")"
      details="${'$'}(wdtt_diag_safe "${'$'}4")"
      recommendation="${'$'}(wdtt_diag_safe "${'$'}5")"
      printf 'WDTT_SERVER_DIAG|%s|%s|%s|%s|%s\n' "${'$'}severity" "${'$'}title" "${'$'}status" "${'$'}details" "${'$'}recommendation"
    }
    wdtt_diag_cmd() {
      command -v "${'$'}1" >/dev/null 2>&1
    }
    wdtt_diag_service_state() {
      unit="${'$'}1"
      if wdtt_diag_cmd systemctl; then
        systemctl is-active "${'$'}unit" 2>/dev/null || echo "inactive"
      else
        echo "systemctl отсутствует"
      fi
    }
    wdtt_diag_file_state() {
      path="${'$'}1"
      if [ -e "${'$'}path" ]; then
        echo "есть"
      else
        echo "нет"
      fi
    }
    wdtt_diag_pkg_manager() {
      for tool in apt-get dnf yum zypper apk pacman; do
        if wdtt_diag_cmd "${'$'}tool"; then
          printf '%s' "${'$'}tool"
          return 0
        fi
      done
      printf 'не найден'
    }
    wdtt_diag_missing_installable_tools() {
      missing_tools=""
      for tool in bash curl ip ss free df sha256sum; do
        if ! wdtt_diag_cmd "${'$'}tool"; then
          missing_tools="${'$'}missing_tools ${'$'}tool"
        fi
      done
      printf '%s' "${'$'}missing_tools"
    }
    wdtt_diag_os_name() {
      if [ -r /etc/os-release ]; then
        awk -F= '
          ${'$'}1=="PRETTY_NAME" {
            value=${'$'}2
            gsub(/^"/, "", value)
            gsub(/"$/, "", value)
            print value
            exit
          }
        ' /etc/os-release
      else
        uname -s 2>/dev/null
      fi
    }
    wdtt_diag_os_id() {
      if [ -r /etc/os-release ]; then
        awk -F= '
          ${'$'}1=="ID" { id=${'$'}2; gsub(/"/, "", id) }
          ${'$'}1=="VERSION_ID" { version=${'$'}2; gsub(/"/, "", version) }
          END {
            if (id != "" && version != "") print id " " version
            else if (id != "") print id
          }
        ' /etc/os-release
      fi
    }
    wdtt_diag_public_ip() {
      if wdtt_diag_cmd curl; then
        curl -4fsS --connect-timeout 3 --max-time 6 https://api.ipify.org 2>/dev/null
      fi
    }
    wdtt_diag_resolve_host() {
      host="${'$'}1"
      case "${'$'}host" in
        [0-9]*.[0-9]*.[0-9]*.[0-9]*) printf '%s' "${'$'}host"; return 0 ;;
      esac
      if wdtt_diag_cmd getent; then
        if wdtt_diag_cmd timeout; then
          timeout 3 getent ahostsv4 "${'$'}host" 2>/dev/null | awk '{print ${'$'}1; exit}'
        else
          getent ahostsv4 "${'$'}host" 2>/dev/null | awk '{print ${'$'}1; exit}'
        fi
      elif wdtt_diag_cmd nslookup; then
        if wdtt_diag_cmd timeout; then
          timeout 3 nslookup "${'$'}host" 2>/dev/null | awk '/^Address: / {print ${'$'}2; exit}'
        else
          nslookup "${'$'}host" 2>/dev/null | awk '/^Address: / {print ${'$'}2; exit}'
        fi
      elif wdtt_diag_cmd ping; then
        ping -4 -c 1 -W 2 "${'$'}host" >/dev/null 2>&1 && printf 'ping-ok'
      fi
    }
    wdtt_diag_http_probe() {
      url="${'$'}1"
      if ! wdtt_diag_cmd curl; then
        echo "curl отсутствует"
        return 2
      fi
      errfile="/tmp/wdtt-diag-curl-${'$'}${'$'}.err"
      code="${'$'}(curl -4sS -o /dev/null -w '%{http_code}' --connect-timeout 3 --max-time 6 "${'$'}url" 2>"${'$'}errfile")"
      exit_code="${'$'}?"
      err="${'$'}(tr '\n\r|' '   ' <"${'$'}errfile" 2>/dev/null | cut -c1-180)"
      rm -f "${'$'}errfile"
      if [ "${'$'}exit_code" = "0" ] && [ "${'$'}code" != "000" ] && [ -n "${'$'}code" ]; then
        echo "HTTP ${'$'}code"
        return 0
      fi
      echo "ошибка curl ${'$'}exit_code${'$'}{err:+: ${'$'}err}"
      return 1
    }
    wdtt_diag_udp_probe() {
      host="${'$'}1"
      port="${'$'}2"
      if wdtt_diag_cmd nc; then
        if nc -4 -u -z -w 3 "${'$'}host" "${'$'}port" >/dev/null 2>&1; then
          echo "UDP-проба отправлена через nc"
          return 0
        fi
        echo "UDP-проба через nc не подтвердилась"
        return 1
      elif wdtt_diag_cmd bash; then
        if bash -c 'printf x >"/dev/udp/${'$'}1/${'$'}2"' sh "${'$'}host" "${'$'}port" >/dev/null 2>&1; then
          echo "UDP-пакет отправлен через bash /dev/udp"
          return 0
        fi
        echo "UDP-отправка через bash /dev/udp не удалась"
        return 1
      fi
      echo "не проверено: нет nc или bash"
      return 2
    }
    wdtt_diag_udp_listen_port() {
      port="${'$'}1"
      if wdtt_diag_cmd ss; then
        sockets="${'$'}(ss -H -lun 2>/dev/null)" || return 2
        printf '%s\n' "${'$'}sockets" | awk -v needle=":${'$'}port" '${'$'}4 ~ (needle "${'$'}") {found=1} END {exit found ? 0 : 1}'
        return "${'$'}?"
      fi
      return 2
    }
    wdtt_diag_tcp_listen_port() {
      port="${'$'}1"
      if wdtt_diag_cmd ss; then
        ss -H -lnt 2>/dev/null | awk -v needle=":${'$'}port" 'index(${'$'}4, needle) && ${'$'}4 ~ (needle "${'$'}") {found=1} END {exit found ? 0 : 1}'
        return "${'$'}?"
      fi
      return 2
    }
    wdtt_diag_wireguard_kernel() {
      if [ -d /sys/module/wireguard ] || grep -qw wireguard /proc/modules 2>/dev/null; then
        echo "wireguard в ядре найден"
        return 0
      fi
      if wdtt_diag_cmd modprobe && modprobe -n wireguard >/dev/null 2>&1; then
        echo "модуль wireguard доступен для загрузки"
        return 0
      fi
      echo "поддержка wireguard в ядре не подтверждена"
      return 1
    }
    wdtt_diag_outbound_mode() {
      if [ -r /etc/wdtt/outbound.json ]; then
        sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1
      fi
    }
    wdtt_diag_wg_exit_probe() {
      mode="${'$'}1"
      source_ip="${'$'}(ip -4 -o addr show dev wdtt0 2>/dev/null | awk '{split(${'$'}4, addr, "/"); print addr[1]; exit}')"
      if ! wdtt_diag_cmd curl; then
        echo "не выполнена: curl отсутствует"
        return 2
      fi
      if [ -z "${'$'}source_ip" ]; then
        echo "не выполнена: адрес интерфейса wdtt0 не найден"
        return 1
      fi
      trace="${'$'}(wdtt_routed_https "${'$'}source_ip" "wg-wdtt-exit" https://www.cloudflare.com/cdn-cgi/trace || true)"
      if [ -z "${'$'}trace" ]; then
        echo "не пройдена: HTTPS через маршрут TARVIS не отвечает"
        return 1
      fi
      exit_ip="${'$'}(printf '%s\n' "${'$'}trace" | sed -n 's/^ip=//p' | head -n 1)"
      if [ "${'$'}mode" = "warp_free" ]; then
        warp_state="${'$'}(printf '%s\n' "${'$'}trace" | sed -n 's/^warp=//p' | head -n 1)"
        case "${'$'}warp_state" in
          on|plus)
            echo "пройдена: Cloudflare подтвердил warp=${'$'}warp_state, выходной IPv4 ${'$'}{exit_ip:-определён}"
            return 0
            ;;
          *)
            echo "не пройдена: маршрут отвечает, но Cloudflare сообщил warp=${'$'}{warp_state:-не определён}"
            return 1
            ;;
        esac
      fi
      echo "пройдена: HTTPS через маршрут TARVIS отвечает, выходной IPv4 ${'$'}{exit_ip:-определён}"
      return 0
    }

    OS_NAME="${'$'}(wdtt_diag_os_name)"
    OS_ID="${'$'}(wdtt_diag_os_id)"
    KERNEL="${'$'}(uname -srmo 2>/dev/null)"
    ARCH="${'$'}(uname -m 2>/dev/null)"
    wdtt_diag_emit "OK" "Операционная система" "${'$'}{OS_NAME:-не определена}" "ID/версия: ${'$'}{OS_ID:-не указано}. Ядро: ${'$'}{KERNEL:-не определено}. Архитектура: ${'$'}{ARCH:-не определена}." ""

    INIT_STATUS="не определён"
    INIT_DETAILS=""
    INIT_SEVERITY="INFO"
    if wdtt_diag_cmd systemctl; then
      INIT_STATUS="systemd доступен"
      INIT_DETAILS="${'$'}(systemctl --version 2>/dev/null | head -n 1)"
      INIT_SEVERITY="OK"
    else
      PID1="${'$'}(ps -p 1 -o comm= 2>/dev/null | head -n 1)"
      INIT_STATUS="systemctl не найден"
      INIT_DETAILS="PID 1: ${'$'}{PID1:-не определён}. Деплой TARVIS управляет службами через systemd; на такой системе установка может быть ограничена."
      INIT_SEVERITY="WARNING"
    fi
    wdtt_diag_emit "${'$'}INIT_SEVERITY" "Init и службы" "${'$'}INIT_STATUS" "${'$'}INIT_DETAILS" "Для полной автоматической установки нужен systemd/systemctl."

    if [ "${'$'}(id -u 2>/dev/null)" = "0" ]; then
      ROOT_STATUS="root"
      ROOT_SEVERITY="OK"
      ROOT_DETAILS="Диагностический скрипт выполняется с правами root."
    else
      ROOT_STATUS="не root"
      ROOT_SEVERITY="WARNING"
      ROOT_DETAILS="id -u=${'$'}(id -u 2>/dev/null). Для установки нужны root-права или sudo."
    fi
    if wdtt_diag_cmd sudo; then
      ROOT_DETAILS="${'$'}ROOT_DETAILS sudo найден."
    else
      ROOT_DETAILS="${'$'}ROOT_DETAILS sudo не найден."
    fi
    wdtt_diag_emit "${'$'}ROOT_SEVERITY" "Права администратора" "${'$'}ROOT_STATUS" "${'$'}ROOT_DETAILS" "Если установка падает на правах, войдите под root или настройте sudo для SSH-пользователя."

    PKG_MANAGER="${'$'}(wdtt_diag_pkg_manager)"
    if [ "${'$'}PKG_MANAGER" = "не найден" ]; then
      wdtt_diag_emit "WARNING" "Пакетный менеджер" "не найден" "Не найдены apt-get, dnf, yum, zypper, apk или pacman. Автоустановка зависимостей может не сработать на этой ОС." "Установите зависимости вручную или используйте распространённый Linux-дистрибутив с поддерживаемым пакетным менеджером."
    else
      wdtt_diag_emit "OK" "Пакетный менеджер" "${'$'}PKG_MANAGER" "Будет использоваться для установки curl, WireGuard tools, iproute/iptables и других зависимостей, если они отсутствуют." ""
    fi

    OUT_MODE="${'$'}(wdtt_diag_outbound_mode)"
    MISSING_BEFORE="${'$'}(wdtt_diag_missing_installable_tools)"
    if [ "${'$'}PKG_MANAGER" = "не найден" ]; then
      wdtt_diag_emit "INFO" "Подготовка диагностики" "пакетный менеджер не найден" "Диагностика не устанавливает пакеты. Отсутствующие диагностические инструменты:${'$'}{MISSING_BEFORE:- нет}." "Если нужны недостающие инструменты, установите их вручную."
    elif [ -z "${'$'}MISSING_BEFORE" ]; then
      wdtt_diag_emit "OK" "Подготовка диагностики" "доустановка не нужна" "Все основные диагностические инструменты уже доступны." ""
    else
      wdtt_diag_emit "WARNING" "Подготовка диагностики" "часть инструментов отсутствует" "Пакетный менеджер: ${'$'}PKG_MANAGER. Отсутствуют:${'$'}MISSING_BEFORE. Диагностика ничего не устанавливала и продолжилась с доступными командами." "Установите недостающие пакеты вручную либо выполните явный деплой после проверки его плана."
    fi

    TOOLS=""
    MISSING=""
    for tool in bash sh curl ip ss systemctl awk sed grep sha256sum; do
      if wdtt_diag_cmd "${'$'}tool"; then
        TOOLS="${'$'}TOOLS ${'$'}tool"
      else
        MISSING="${'$'}MISSING ${'$'}tool"
      fi
    done
    if [ -n "${'$'}MISSING" ]; then
      wdtt_diag_emit "WARNING" "Системные инструменты" "часть отсутствует" "Найдены:${'$'}{TOOLS:- нет}. Отсутствуют:${'$'}MISSING." "Отсутствующие команды могут ограничить деплой, WARP, прокси или диагностику на этой Linux-системе."
    else
      wdtt_diag_emit "OK" "Системные инструменты" "всё основное найдено" "Найдены:${'$'}TOOLS." ""
    fi

    STACK_SEVERITY="OK"
    STACK_STATUS="готов"
    TUN_STATE="не найден"
    if [ -c /dev/net/tun ]; then
      TUN_STATE="/dev/net/tun есть"
    else
      STACK_SEVERITY="WARNING"
      STACK_STATUS="есть ограничения"
    fi
    IP_FORWARD="${'$'}(sysctl -n net.ipv4.ip_forward 2>/dev/null || cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)"
    if [ "${'$'}IP_FORWARD" != "1" ]; then
      STACK_SEVERITY="WARNING"
      STACK_STATUS="есть ограничения"
    fi
    WG_KERNEL="${'$'}(wdtt_diag_wireguard_kernel)"
    WG_KERNEL_CODE="${'$'}?"
    STACK_DETAILS="TUN: ${'$'}TUN_STATE. net.ipv4.ip_forward=${'$'}{IP_FORWARD:-не прочитано}. ${'$'}WG_KERNEL. wg: ${'$'}(wdtt_diag_cmd wg && echo есть || echo нет), wg-quick: ${'$'}(wdtt_diag_cmd wg-quick && echo есть || echo нет)."
    wdtt_diag_emit "${'$'}STACK_SEVERITY" "Сетевой стек TARVIS" "${'$'}STACK_STATUS" "${'$'}STACK_DETAILS Основной сервер использует встроенную реализацию WireGuard." "Для основного сервера нужны TUN и маршрутизация IPv4. Модуль WireGuard ядра и wg/wg-quick проверяются отдельно для дополнительного WireGuard/WARP-выхода."

    MEM_INFO=""
    if wdtt_diag_cmd free; then
      MEM_INFO="${'$'}(free -h 2>/dev/null | awk '/^Mem:/ {print "RAM всего " ${'$'}2 ", свободно " ${'$'}4 ", доступно " ${'$'}7} /^Swap:/ {print "Swap всего " ${'$'}2 ", свободно " ${'$'}4}')"
    elif [ -r /proc/meminfo ]; then
      MEM_INFO="${'$'}(awk '/MemTotal|MemAvailable|SwapTotal/ {printf "%s=%s %s; ", ${'$'}1, ${'$'}2, ${'$'}3}' /proc/meminfo)"
    fi
    wdtt_diag_emit "INFO" "Память" "${'$'}{MEM_INFO:-не удалось прочитать}" "Память важна для стабильной работы сервера, WireGuard/WARP и прокси-компонентов." ""

    DISK_INFO=""
    if wdtt_diag_cmd df; then
      DISK_INFO="${'$'}(df -h / /etc /tmp 2>/dev/null | awk 'NR>1 {printf "%s: свободно %s из %s; ", ${'$'}6, ${'$'}4, ${'$'}2}')"
    fi
    wdtt_diag_emit "INFO" "Диск" "${'$'}{DISK_INFO:-не удалось прочитать}" "Для установки нужны место под бинарник сервера, временные файлы, WireGuard/WARP-профили и журналы systemd." ""

    WDTT_SERVICE_FOR_ROUTING="${'$'}(wdtt_diag_service_state wdtt.service)"
    FIREWALL_DETAILS=""
    WG_DEFAULT_ROUTE_ACTIVE=0
    WG_INTERFACE_ACTIVE=0
    WG_SERVICE_ACTIVE=0
    EXTERNAL_PROXY_CONFIG_PRESENT=0
    EXTERNAL_PROXY_SERVICE_ACTIVE=0
    EXTERNAL_PROXY_SERVICE_ENABLED=0
    EXTERNAL_PROXY_LISTEN_ACTIVE=0
    EXTERNAL_PROXY_ROUTE_ACTIVE=0
    EXTERNAL_PROXY_REDIRECT_ACTIVE=0
    [ -r /etc/wdtt/redsocks.conf ] && EXTERNAL_PROXY_CONFIG_PRESENT=1
    if wdtt_diag_cmd systemctl && systemctl is-active --quiet wdtt-redsocks.service 2>/dev/null; then
      EXTERNAL_PROXY_SERVICE_ACTIVE=1
    fi
    if wdtt_diag_cmd systemctl && systemctl is-enabled --quiet wdtt-redsocks.service 2>/dev/null; then
      EXTERNAL_PROXY_SERVICE_ENABLED=1
    fi
    wdtt_diag_tcp_listen_port 12345 && EXTERNAL_PROXY_LISTEN_ACTIVE=1
    LOCAL_PROXY_PRESENT=0
    LOCAL_PROXY_SERVICE_ACTIVE=0
    LOCAL_PROXY_SERVICE_ENABLED=0
    LOCAL_PROXY_LISTEN_ACTIVE=0
    LOCAL_PROXY_FIREWALL_RULES=0
    LOCAL_PROXY_PORT="${'$'}(sed -n -E 's/^[[:space:]]*socks[[:space:]].*-p([0-9]+).*/\1/p' /etc/wdtt/3proxy.cfg 2>/dev/null | head -n 1)"
    if [ -r /etc/wdtt/3proxy.cfg ] || [ -r /etc/wdtt/local-proxy.json ] ||
       [ -e /etc/systemd/system/wdtt-3proxy.service ]; then
      LOCAL_PROXY_PRESENT=1
    fi
    if wdtt_diag_cmd systemctl && systemctl is-active --quiet wdtt-3proxy.service 2>/dev/null; then
      LOCAL_PROXY_SERVICE_ACTIVE=1
      LOCAL_PROXY_PRESENT=1
    fi
    if wdtt_diag_cmd systemctl && systemctl is-enabled --quiet wdtt-3proxy.service 2>/dev/null; then
      LOCAL_PROXY_SERVICE_ENABLED=1
    fi
    case "${'$'}LOCAL_PROXY_PORT" in
      ''|*[!0-9]*) ;;
      *) wdtt_diag_tcp_listen_port "${'$'}LOCAL_PROXY_PORT" && LOCAL_PROXY_LISTEN_ACTIVE=1 ;;
    esac
    TUN_INTERFACE="${'$'}(cat /etc/wdtt-plus/tun-exit/interface 2>/dev/null | head -n 1)"
    TUN_INTERFACE_ACTIVE=0
    TUN_SERVICE_ACTIVE=0
    TUN_DEFAULT_ROUTE_ACTIVE=0
    TUN_FAIL_CLOSED_ACTIVE=0
    TUN_FORWARD_RULES_ACTIVE=0
    TUN_IP_FORWARD_ACTIVE=0
    [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = "1" ] && TUN_IP_FORWARD_ACTIVE=1
    ${serverRoutingSnapshotScript().replace("\n", "\n    ")}
    if wdtt_diag_cmd iptables; then
      FIREWALL_DETAILS="iptables найден; NAT-правил TARVIS/MASQUERADE: ${'$'}NAT_RULES."
      FIREWALL_SEVERITY="OK"
      FIREWALL_STATUS="iptables доступен"
      if [ "${'$'}IPTABLES_NAT_CHECKED" != "1" ]; then
        FIREWALL_SEVERITY="WARNING"
        FIREWALL_STATUS="NAT не проверен"
        FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS Не удалось прочитать правила iptables; отсутствие NAT не установлено."
      fi
      iptables -t nat -C PREROUTING -i wdtt0 -p tcp -j WDTT_PROXY_OUT 2>/dev/null &&
        EXTERNAL_PROXY_ROUTE_ACTIVE=1
      iptables -t nat -S WDTT_PROXY_OUT 2>/dev/null |
        grep -q -- '--to-ports 12345' && EXTERNAL_PROXY_REDIRECT_ACTIVE=1
      LOCAL_PROXY_FIREWALL_RULES="${'$'}(iptables -S INPUT 2>/dev/null | grep -c -- '--comment WDTT_LOCAL_PROXY' 2>/dev/null)"
    elif wdtt_diag_cmd nft; then
      FIREWALL_DETAILS="iptables не найден, nft найден. Часть скриптов TARVIS ожидает iptables-совместимый интерфейс."
      FIREWALL_SEVERITY="WARNING"
      FIREWALL_STATUS="только nft"
    else
      FIREWALL_DETAILS="Не найдены iptables и nft."
      FIREWALL_SEVERITY="WARNING"
      FIREWALL_STATUS="не найден"
    fi
    if wdtt_diag_cmd ip; then
      ROUTE100_SNAPSHOT="${'$'}(ip route show table 100 2>/dev/null)"
      ROUTE100_CODE="${'$'}?"
      ROUTE100="${'$'}(printf '%s\n' "${'$'}ROUTE100_SNAPSHOT" | head -n 2 | tr '\n' '; ')"
      [ "${'$'}ROUTE100_CODE" = "0" ] || ROUTE100="не удалось проверить"
      FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS Policy routing table 100 rules: ${'$'}RULES. table 100: ${'$'}{ROUTE100:-пусто}."
      if [ "${'$'}ROUTE100_CODE" = "0" ]; then
        printf '%s\n' "${'$'}ROUTE100_SNAPSHOT" |
          grep -Eq '^default([[:space:]].*)? dev wg-wdtt-exit([[:space:]]|${'$'})' &&
          WG_DEFAULT_ROUTE_ACTIVE=1
      else
        WG_DEFAULT_ROUTE_ACTIVE=unknown
      fi
      ip link show dev wg-wdtt-exit >/dev/null 2>&1 && WG_INTERFACE_ACTIVE=1
      if [ -n "${'$'}TUN_INTERFACE" ] &&
         ip -o link show dev "${'$'}TUN_INTERFACE" 2>/dev/null | grep -q '<[^>]*UP[,>]'; then
        TUN_INTERFACE_ACTIVE=1
      fi
      if [ -n "${'$'}TUN_INTERFACE" ] &&
         ip route show table 110 2>/dev/null |
           grep -Eq "^default([[:space:]].*)? dev ${'$'}TUN_INTERFACE([[:space:]]|${'$'})"; then
        TUN_DEFAULT_ROUTE_ACTIVE=1
      fi
    fi
    if wdtt_diag_cmd systemctl && systemctl is-active --quiet wdtt-wg-exit.service 2>/dev/null; then
      WG_SERVICE_ACTIVE=1
    fi
    if wdtt_diag_cmd systemctl && systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null; then
      TUN_SERVICE_ACTIVE=1
    fi
    if wdtt_diag_cmd iptables && [ -n "${'$'}TUN_INTERFACE" ] &&
       iptables -C FORWARD -i wdtt0 -o "${'$'}TUN_INTERFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null &&
       iptables -C FORWARD -i "${'$'}TUN_INTERFACE" -o wdtt0 -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null; then
      TUN_FORWARD_RULES_ACTIVE=1
    fi
    ip route show table 110 2>/dev/null | grep -Eq '^unreachable default([[:space:]]|${'$'})' &&
      TUN_FAIL_CLOSED_ACTIVE=1
    case "${'$'}OUT_MODE" in
      warp_free|wireguard_vps|imported_wg)
        FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS WireGuard-выход: интерфейс=${'$'}WG_INTERFACE_ACTIVE, служба=${'$'}WG_SERVICE_ACTIVE, правило=${'$'}WG_POLICY_RULE_ACTIVE, маршрут=${'$'}WG_DEFAULT_ROUTE_ACTIVE, NAT=${'$'}WG_NAT_ACTIVE."
        WG_EXIT_PROBE="${'$'}(wdtt_diag_wg_exit_probe "${'$'}OUT_MODE")"
        WG_EXIT_PROBE_CODE="${'$'}?"
        FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS Сквозная проверка: ${'$'}WG_EXIT_PROBE."
        if [ "${'$'}WG_INTERFACE_ACTIVE" = "1" ] &&
           [ "${'$'}WG_SERVICE_ACTIVE" = "1" ] &&
           [ "${'$'}WG_POLICY_RULE_ACTIVE" = "1" ] &&
           [ "${'$'}WG_DEFAULT_ROUTE_ACTIVE" = "1" ] &&
           [ "${'$'}WG_NAT_ACTIVE" = "1" ] &&
           [ "${'$'}WG_EXIT_PROBE_CODE" = "0" ]; then
          FIREWALL_SEVERITY="OK"
          FIREWALL_STATUS="WireGuard-выход исправен"
        elif [ "${'$'}WG_INTERFACE_ACTIVE" = "0" ] ||
             [ "${'$'}WG_SERVICE_ACTIVE" = "0" ] ||
             [ "${'$'}WG_POLICY_RULE_ACTIVE" = "0" ] ||
             [ "${'$'}WG_DEFAULT_ROUTE_ACTIVE" = "0" ] ||
             [ "${'$'}WG_NAT_ACTIVE" = "0" ] ||
             [ "${'$'}WG_EXIT_PROBE_CODE" = "1" ]; then
          FIREWALL_SEVERITY="ERROR"
          FIREWALL_STATUS="WireGuard-выход запущен не полностью"
        else
          FIREWALL_SEVERITY="WARNING"
          FIREWALL_STATUS="WireGuard-выход проверен частично"
        fi
        ;;
      tun_interface)
        TUN_TEST_SOURCE="${'$'}(ip -4 -o addr show dev wdtt0 scope global 2>/dev/null | awk '{split(${'$'}4, value, "/"); print value[1]; exit}')"
        TUN_EXIT_IP=""
        [ -n "${'$'}TUN_TEST_SOURCE" ] && TUN_EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}TUN_TEST_SOURCE" "${'$'}TUN_INTERFACE" || true)"
        FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS TUN-выход ${'$'}{TUN_INTERFACE:-не указан}: интерфейс=${'$'}TUN_INTERFACE_ACTIVE, служба=${'$'}TUN_SERVICE_ACTIVE, правило=${'$'}TUN_POLICY_RULE_ACTIVE, маршрут=${'$'}TUN_DEFAULT_ROUTE_ACTIVE, блокировка=${'$'}TUN_FAIL_CLOSED_ACTIVE, FORWARD=${'$'}TUN_FORWARD_RULES_ACTIVE, ip_forward=${'$'}TUN_IP_FORWARD_ACTIVE, проверочный IP=${'$'}{TUN_EXIT_IP:-нет}."
        if [ "${'$'}TUN_INTERFACE_ACTIVE" = "1" ] &&
           [ "${'$'}TUN_SERVICE_ACTIVE" = "1" ] &&
           [ "${'$'}TUN_POLICY_RULE_ACTIVE" = "1" ] &&
           [ "${'$'}TUN_DEFAULT_ROUTE_ACTIVE" = "1" ] &&
           [ "${'$'}TUN_FORWARD_RULES_ACTIVE" = "1" ] &&
           [ "${'$'}TUN_IP_FORWARD_ACTIVE" = "1" ] &&
           [ -n "${'$'}TUN_EXIT_IP" ]; then
          FIREWALL_SEVERITY="OK"
          FIREWALL_STATUS="TUN-выход исправен"
        else
          FIREWALL_SEVERITY="ERROR"
          FIREWALL_STATUS="TUN-выход запущен не полностью"
        fi
        ;;
      external_proxy)
        FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS Внешний TCP-прокси: конфиг=${'$'}EXTERNAL_PROXY_CONFIG_PRESENT, служба=${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE, автозапуск=${'$'}EXTERNAL_PROXY_SERVICE_ENABLED, порт 12345=${'$'}EXTERNAL_PROXY_LISTEN_ACTIVE, PREROUTING=${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE, REDIRECT=${'$'}EXTERNAL_PROXY_REDIRECT_ACTIVE."
        if [ "${'$'}EXTERNAL_PROXY_CONFIG_PRESENT" = "1" ] &&
           [ "${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE" = "1" ] &&
           [ "${'$'}EXTERNAL_PROXY_SERVICE_ENABLED" = "1" ] &&
           [ "${'$'}EXTERNAL_PROXY_LISTEN_ACTIVE" = "1" ] &&
           [ "${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE" = "1" ] &&
           [ "${'$'}EXTERNAL_PROXY_REDIRECT_ACTIVE" = "1" ]; then
          FIREWALL_SEVERITY="OK"
          FIREWALL_STATUS="внешний TCP-прокси настроен"
        else
          FIREWALL_SEVERITY="ERROR"
          FIREWALL_STATUS="внешний TCP-прокси запущен не полностью"
        fi
        ;;
      direct|"")
        if [ "${'$'}WDTT_SERVICE_FOR_ROUTING" = "active" ] && [ "${'$'}IPTABLES_NAT_CHECKED" != "1" ]; then
          FIREWALL_SEVERITY="WARNING"
          FIREWALL_STATUS="NAT прямого выхода не проверен"
        elif [ "${'$'}WDTT_SERVICE_FOR_ROUTING" = "active" ] && [ "${'$'}DIRECT_NAT_ACTIVE" != "1" ]; then
          FIREWALL_SEVERITY="ERROR"
          FIREWALL_STATUS="NAT прямого выхода отсутствует"
        elif [ "${'$'}WDTT_SERVICE_FOR_ROUTING" = "active" ]; then
          FIREWALL_SEVERITY="OK"
          FIREWALL_STATUS="прямой выход настроен"
        fi
        ;;
      *)
        FIREWALL_SEVERITY="WARNING"
        FIREWALL_STATUS="неизвестный режим выхода"
        FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS В outbound.json записан неизвестный режим: ${'$'}{OUT_MODE:-пусто}."
        ;;
    esac
    ACTIVE_ROUTE_COMPONENTS=0
    [ "${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE" = "1" ] && ACTIVE_ROUTE_COMPONENTS="${'$'}((ACTIVE_ROUTE_COMPONENTS + 1))"
    if [ "${'$'}WG_POLICY_RULE_ACTIVE" = "1" ] || [ "${'$'}WG_DEFAULT_ROUTE_ACTIVE" = "1" ] || [ "${'$'}WG_NAT_ACTIVE" = "1" ]; then
      ACTIVE_ROUTE_COMPONENTS="${'$'}((ACTIVE_ROUTE_COMPONENTS + 1))"
    fi
    if [ "${'$'}TUN_POLICY_RULE_ACTIVE" = "1" ] || [ "${'$'}TUN_DEFAULT_ROUTE_ACTIVE" = "1" ] || [ "${'$'}TUN_FORWARD_RULES_ACTIVE" = "1" ]; then
      ACTIVE_ROUTE_COMPONENTS="${'$'}((ACTIVE_ROUTE_COMPONENTS + 1))"
    fi
    if [ "${'$'}ACTIVE_ROUTE_COMPONENTS" -gt 1 ]; then
      FIREWALL_SEVERITY="ERROR"
      FIREWALL_STATUS="конфликт маршрутов внешнего выхода"
      FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS Одновременно найдены компоненты нескольких режимов внешнего выхода."
    elif [ "${'$'}OUT_MODE" != "external_proxy" ] &&
         { [ "${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE" = "1" ] || [ "${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE" = "1" ]; }; then
      FIREWALL_SEVERITY="ERROR"
      FIREWALL_STATUS="остались компоненты внешнего TCP-прокси"
    elif { [ "${'$'}OUT_MODE" != "warp_free" ] && [ "${'$'}OUT_MODE" != "wireguard_vps" ] && [ "${'$'}OUT_MODE" != "imported_wg" ]; } &&
         { [ "${'$'}WG_POLICY_RULE_ACTIVE" = "1" ] || [ "${'$'}WG_DEFAULT_ROUTE_ACTIVE" = "1" ] || [ "${'$'}WG_NAT_ACTIVE" = "1" ]; }; then
      FIREWALL_SEVERITY="ERROR"
      FIREWALL_STATUS="остались компоненты WireGuard-выхода"
    elif [ "${'$'}OUT_MODE" != "tun_interface" ] &&
         { [ "${'$'}TUN_POLICY_RULE_ACTIVE" = "1" ] || [ "${'$'}TUN_DEFAULT_ROUTE_ACTIVE" = "1" ] || [ "${'$'}TUN_FORWARD_RULES_ACTIVE" = "1" ]; }; then
      FIREWALL_SEVERITY="ERROR"
      FIREWALL_STATUS="остались компоненты TUN-выхода"
    fi
    if [ "${'$'}IP_RULES_CHECKED" != "1" ]; then
      FIREWALL_DETAILS="${'$'}FIREWALL_DETAILS Правила policy routing не удалось проверить."
      if [ "${'$'}FIREWALL_SEVERITY" = "OK" ]; then
        FIREWALL_SEVERITY="WARNING"
        FIREWALL_STATUS="маршрутизация проверена частично"
      fi
    fi
    wdtt_diag_emit "${'$'}FIREWALL_SEVERITY" "Маршрутизация и NAT" "${'$'}FIREWALL_STATUS" "${'$'}FIREWALL_DETAILS" "Для WARP/VPN нужны активные интерфейс и служба, правило ip rule, маршрут таблицы 100, NAT WDTT_EXIT и успешный HTTPS-выход. Для существующего TUN нужны интерфейс, служба TARVIS, таблица 110, помеченные FORWARD-правила и успешный HTTPS-выход. Для внешнего TCP-прокси нужны активные redsocks, автозапуск, локальный порт и оба правила перенаправления. Откройте выбранный режим в «Выходной IP и прокси» и повторите включение."

    EXTERNAL_PROXY_PRESENT=0
    if [ "${'$'}EXTERNAL_PROXY_CONFIG_PRESENT" = "1" ] ||
       [ "${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE" = "1" ] ||
       [ "${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE" = "1" ] ||
       [ "${'$'}OUT_MODE" = "external_proxy" ]; then
      EXTERNAL_PROXY_PRESENT=1
    fi
    EXTERNAL_PROXY_DETAILS="конфиг=${'$'}EXTERNAL_PROXY_CONFIG_PRESENT, служба=${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE, автозапуск=${'$'}EXTERNAL_PROXY_SERVICE_ENABLED, порт 12345=${'$'}EXTERNAL_PROXY_LISTEN_ACTIVE, правило PREROUTING=${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE, REDIRECT=${'$'}EXTERNAL_PROXY_REDIRECT_ACTIVE. Учётные данные и адрес прокси диагностикой не выводятся."
    if [ "${'$'}OUT_MODE" = "external_proxy" ]; then
      if [ "${'$'}EXTERNAL_PROXY_CONFIG_PRESENT" = "1" ] &&
         [ "${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE" = "1" ] &&
         [ "${'$'}EXTERNAL_PROXY_SERVICE_ENABLED" = "1" ] &&
         [ "${'$'}EXTERNAL_PROXY_LISTEN_ACTIVE" = "1" ] &&
         [ "${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE" = "1" ] &&
         [ "${'$'}EXTERNAL_PROXY_REDIRECT_ACTIVE" = "1" ]; then
        wdtt_diag_emit "OK" "Внешний TCP-прокси" "компоненты активны" "${'$'}EXTERNAL_PROXY_DETAILS" "Доступность самого прокси проверяется при включении режима без раскрытия реквизитов в отчёте."
      else
        wdtt_diag_emit "ERROR" "Внешний TCP-прокси" "режим запущен не полностью" "${'$'}EXTERNAL_PROXY_DETAILS" "Откройте внешний TCP-прокси в «Выходной IP и прокси» и повторите включение или верните прямой выход."
      fi
    elif [ "${'$'}EXTERNAL_PROXY_ROUTE_ACTIVE" = "1" ] || [ "${'$'}EXTERNAL_PROXY_SERVICE_ACTIVE" = "1" ]; then
      wdtt_diag_emit "ERROR" "Внешний TCP-прокси" "активен вне выбранного режима" "${'$'}EXTERNAL_PROXY_DETAILS" "Верните прямой выход, затем включите только один нужный режим."
    elif [ "${'$'}EXTERNAL_PROXY_PRESENT" = "1" ]; then
      wdtt_diag_emit "INFO" "Внешний TCP-прокси" "настроен, но выключен" "${'$'}EXTERNAL_PROXY_DETAILS" "Это нормально, пока выбран другой режим выхода."
    else
      wdtt_diag_emit "INFO" "Внешний TCP-прокси" "не настроен" "Компоненты перенаправления redsocks не найдены." ""
    fi

    LOCAL_PROXY_DETAILS="конфиг=${'$'}LOCAL_PROXY_PRESENT, служба=${'$'}LOCAL_PROXY_SERVICE_ACTIVE, автозапуск=${'$'}LOCAL_PROXY_SERVICE_ENABLED, SOCKS5-порт=${'$'}{LOCAL_PROXY_PORT:-не определён}, порт слушается=${'$'}LOCAL_PROXY_LISTEN_ACTIVE, правил доступа=${'$'}LOCAL_PROXY_FIREWALL_RULES. Учётные данные диагностикой не читаются и не выводятся."
    if [ "${'$'}LOCAL_PROXY_PRESENT" != "1" ]; then
      wdtt_diag_emit "INFO" "Прокси на этом VPS (3proxy)" "не установлен" "Локальный SOCKS5/HTTP-прокси не настроен; на работу выбранного выхода TARVIS это не влияет." ""
    elif [ "${'$'}LOCAL_PROXY_SERVICE_ACTIVE" = "1" ] &&
         [ "${'$'}LOCAL_PROXY_SERVICE_ENABLED" = "1" ] &&
         [ "${'$'}LOCAL_PROXY_LISTEN_ACTIVE" = "1" ] &&
         [ "${'$'}LOCAL_PROXY_FIREWALL_RULES" -ge 3 ] 2>/dev/null; then
      wdtt_diag_emit "OK" "Прокси на этом VPS (3proxy)" "служба и порт активны" "${'$'}LOCAL_PROXY_DETAILS" "Функциональную проверку с логином и паролем запускайте кнопкой «Проверить» в настройках 3proxy."
    elif [ "${'$'}LOCAL_PROXY_SERVICE_ACTIVE" = "1" ]; then
      wdtt_diag_emit "WARNING" "Прокси на этом VPS (3proxy)" "запущен не полностью" "${'$'}LOCAL_PROXY_DETAILS" "Повторите установку 3proxy или остановите его, если он больше не нужен."
    elif [ "${'$'}LOCAL_PROXY_SERVICE_ENABLED" = "1" ]; then
      wdtt_diag_emit "WARNING" "Прокси на этом VPS (3proxy)" "автозапуск включён, служба не работает" "${'$'}LOCAL_PROXY_DETAILS" "Проверьте журнал wdtt-3proxy.service и повторите установку 3proxy или выключите его."
    else
      wdtt_diag_emit "INFO" "Прокси на этом VPS (3proxy)" "настроен, но остановлен" "${'$'}LOCAL_PROXY_DETAILS" "Это не влияет на маршрут клиентов TARVIS; включите прокси только если он нужен как отдельная служба."
    fi

    WDTT_SERVICE="${'$'}(wdtt_diag_service_state wdtt.service)"
    ${serverInstallationDiagnosticsScript()}
    ${serverBackupMetadataDiagnosticsScript()}
    WDTT_LIFECYCLE="${'$'}(systemctl show wdtt.service --property=ActiveState,SubState,UnitFileState,MainPID,NRestarts,Result,ExecMainCode,ExecMainStatus,ActiveEnterTimestamp,InactiveEnterTimestamp,ExecMainExitTimestamp,MemoryCurrent,CPUUsageNSec,TasksCurrent --no-pager 2>/dev/null)"
    wdtt_diag_emit "INFO" "Состояние службы TARVIS" "${'$'}WDTT_SERVICE" "${'$'}{WDTT_LIFECYCLE:-systemd не вернул сведения о службе}" "NRestarts — автоматические рестарты systemd; MemoryCurrent — память всей службы, CPUUsageNSec — накопленное время CPU. Недоступные счётчики не означают нулевую нагрузку."
    WDTT_HOST_CPU="${'$'}(nproc 2>/dev/null)"
    WDTT_HOST_LOAD="${'$'}(awk '{print ${'$'}1, ${'$'}2, ${'$'}3}' /proc/loadavg 2>/dev/null)"
    wdtt_diag_emit "INFO" "Нагрузка VPS" "моментальный снимок" "vCPU=${'$'}{WDTT_HOST_CPU:-недоступно}; load average=${'$'}{WDTT_HOST_LOAD:-недоступно}." "Load average не является процентом загрузки CPU."
    WDTT_CHECK_TIME="${'$'}(date '+%Y-%m-%d %H:%M:%S %z' 2>/dev/null)"
    WDTT_UPTIME="${'$'}(cut -d ' ' -f 1 /proc/uptime 2>/dev/null)"
    wdtt_diag_emit "INFO" "Время проверки на сервере" "${'$'}{WDTT_CHECK_TIME:-не определено}" "Uptime устройства: ${'$'}{WDTT_UPTIME:-недоступно} с. Время включает смещение часового пояса VPS." "Сопоставляйте время сервера и телефона с учётом часовых поясов."
    WDTT_ROLLBACK_PROBE=""
    if wdtt_diag_cmd bash && wdtt_diag_cmd timeout; then
      WDTT_ROLLBACK_PROBE="${'$'}(timeout 5 bash -c ${shellQuote(serverUpdateRollbackProbeScript())} 2>/dev/null)"
    fi
    WDTT_ROLLBACK_STATUS="${'$'}(printf '%s\n' "${'$'}WDTT_ROLLBACK_PROBE" | sed -n 's/^WDTT_UPDATE_BACKUP_STATUS=//p')"
    case "${'$'}WDTT_ROLLBACK_STATUS" in
      none) WDTT_ROLLBACK_LABEL="нет" ;;
      preparation_incomplete) WDTT_ROLLBACK_LABEL="подготовка не завершена" ;;
      prepared_valid) WDTT_ROLLBACK_LABEL="проверена и готова" ;;
      prepared_corrupted) WDTT_ROLLBACK_LABEL="повреждена или небезопасна" ;;
      committed_valid) WDTT_ROLLBACK_LABEL="обновление завершено" ;;
      unknown_state) WDTT_ROLLBACK_LABEL="неизвестное состояние" ;;
      *) WDTT_ROLLBACK_STATUS="недоступно"; WDTT_ROLLBACK_LABEL="проверка не завершена" ;;
    esac
    wdtt_diag_emit "INFO" "Страховочная копия обновления" "${'$'}WDTT_ROLLBACK_LABEL" "Код состояния: ${'$'}WDTT_ROLLBACK_STATUS. Проверка ограничена пятью секундами и не восстанавливает или удаляет файлы." "При незавершённом обновлении откройте управление обновлением сервера."
    WDTT_PERMISSIONS=""
    for WDTT_PATH in /etc/wdtt /etc/wdtt/passwords.json /etc/wdtt/wg-keys.dat; do
      if [ -L "${'$'}WDTT_PATH" ]; then
        WDTT_MODE="ссылка, не читается"
      else
        WDTT_MODE="${'$'}(stat -c '%a:%u:%g' "${'$'}WDTT_PATH" 2>/dev/null)"
      fi
      WDTT_PERMISSIONS="${'$'}WDTT_PERMISSIONS ${'$'}WDTT_PATH=${'$'}{WDTT_MODE:-недоступно};"
    done
    wdtt_diag_emit "INFO" "Права файлов TARVIS" "режим:UID:GID" "${'$'}WDTT_PERMISSIONS Содержимое базы и ключей не включается в отчёт." ""
    WDTT_BIN="${'$'}(wdtt_diag_file_state /usr/local/bin/wdtt-server)"
    WDTT_CONFIG="${'$'}(wdtt_diag_file_state /etc/wdtt)"
    WDTT_ACCESS="${'$'}(wdtt_diag_file_state /etc/wdtt/passwords.json)"
    if [ -S /run/wdtt/admin.sock ]; then
      WDTT_ADMIN_SOCKET="/run/wdtt/admin.sock есть"
    elif [ -S /etc/wdtt/admin.sock ]; then
      WDTT_ADMIN_SOCKET="/etc/wdtt/admin.sock есть"
    else
      WDTT_ADMIN_SOCKET="не найден"
    fi
    WDTT_DETAILS="wdtt.service: ${'$'}WDTT_SERVICE. /usr/local/bin/wdtt-server: ${'$'}WDTT_BIN. /etc/wdtt: ${'$'}WDTT_CONFIG. passwords.json: ${'$'}WDTT_ACCESS. admin socket: ${'$'}WDTT_ADMIN_SOCKET."
    case "${'$'}WDTT_SERVICE" in
      active)
        if [ "${'$'}WDTT_ADMIN_SOCKET" = "не найден" ]; then
          wdtt_diag_emit "WARNING" "TARVIS сервер" "служба активна, admin-сокет не найден" "${'$'}WDTT_DETAILS" "Управление клиентами из приложения может не работать. Выполните обновление сервера с сохранением данных или проверьте журналы wdtt.service."
        else
          wdtt_diag_emit "OK" "TARVIS сервер" "служба активна" "${'$'}WDTT_DETAILS" ""
        fi
        ;;
      inactive|failed) wdtt_diag_emit "WARNING" "TARVIS сервер" "служба не активна" "${'$'}WDTT_DETAILS" "Если сервер уже установлен, проверьте установку или журналы systemd. Если установка ещё не выполнялась — это нормально." ;;
      *) wdtt_diag_emit "INFO" "TARVIS сервер" "${'$'}WDTT_SERVICE" "${'$'}WDTT_DETAILS" "Если установка ещё не выполнялась — это нормально." ;;
    esac

    PORT_EXPECT_DETAILS="Активный профиль приложения ожидает DTLS UDP ${'$'}WDTT_EXPECTED_DTLS_PORT и серверный WireGuard UDP ${'$'}WDTT_EXPECTED_WG_PORT. Локальный порт Android-клиента ${'$'}WDTT_EXPECTED_CLIENT_PORT проверяется на телефоне, а не на VPS. Режим TCP/TLS на телефоне не отменяет UDP на сервере; доступность портов извне здесь не проверяется."
    PORT_EXPECT_SEVERITY="INFO"
    PORT_EXPECT_STATUS="проверено частично"
    if wdtt_diag_udp_listen_port "${'$'}WDTT_EXPECTED_DTLS_PORT"; then
      PORT_EXPECT_DETAILS="${'$'}PORT_EXPECT_DETAILS DTLS-порт слушается на сервере."
      [ "${'$'}WDTT_SERVICE" = "active" ] && PORT_EXPECT_SEVERITY="OK" && PORT_EXPECT_STATUS="UDP-порты слушаются"
    else
      PORT_LISTEN_CODE="${'$'}?"
      if [ "${'$'}PORT_LISTEN_CODE" = "2" ]; then
        PORT_EXPECT_DETAILS="${'$'}PORT_EXPECT_DETAILS Не удалось проверить UDP listening: ss отсутствует или вернул ошибку."
      else
        PORT_EXPECT_DETAILS="${'$'}PORT_EXPECT_DETAILS DTLS-порт ${'$'}WDTT_EXPECTED_DTLS_PORT не найден среди UDP listening sockets."
        [ "${'$'}WDTT_SERVICE" = "active" ] && PORT_EXPECT_SEVERITY="WARNING" && PORT_EXPECT_STATUS="порт не слушается"
      fi
    fi
    if wdtt_diag_udp_listen_port "${'$'}WDTT_EXPECTED_WG_PORT"; then
      PORT_EXPECT_DETAILS="${'$'}PORT_EXPECT_DETAILS WireGuard-порт ${'$'}WDTT_EXPECTED_WG_PORT слушается."
    else
      WG_LISTEN_CODE="${'$'}?"
      if [ "${'$'}WG_LISTEN_CODE" = "2" ]; then
        PORT_EXPECT_DETAILS="${'$'}PORT_EXPECT_DETAILS Не удалось проверить WireGuard UDP listening: ss отсутствует или вернул ошибку."
      else
        PORT_EXPECT_DETAILS="${'$'}PORT_EXPECT_DETAILS WireGuard-порт ${'$'}WDTT_EXPECTED_WG_PORT не найден среди UDP listening sockets."
        [ "${'$'}WDTT_SERVICE" = "active" ] && PORT_EXPECT_SEVERITY="WARNING" && PORT_EXPECT_STATUS="часть портов не слушается"
      fi
    fi
    wdtt_diag_emit "${'$'}PORT_EXPECT_SEVERITY" "Порты активного профиля" "${'$'}PORT_EXPECT_STATUS" "${'$'}PORT_EXPECT_DETAILS" "Если порты не совпадают, выполните установку/обновление с сохранением данных или проверьте ручные порты в параметрах сервера."

    ${serverHandshakeDiagnosticsScript().replace("\n", "\n    ")}

    LISTEN_INFO=""
    if wdtt_diag_cmd ss; then
      LISTEN_INFO="${'$'}(ss -lntu 2>/dev/null | awk 'NR>1 && (${'$'}5 ~ /:(22|56000|56001|9000|1080|12345|51820)${'$'}/) {printf "%s %s; ", ${'$'}1, ${'$'}5}' | head -c 600)"
    fi
    wdtt_diag_emit "INFO" "Порты" "${'$'}{LISTEN_INFO:-не удалось проверить}" "Показаны только типичные порты SSH/TARVIS/WireGuard/прокси без имён процессов и без секретов." ""

    WG_TOOLS="wg: ${'$'}(wdtt_diag_cmd wg && echo есть || echo нет), wg-quick: ${'$'}(wdtt_diag_cmd wg-quick && echo есть || echo нет)"
    WG_IFACES=""
    if wdtt_diag_cmd wg; then
      WG_IFACES="${'$'}(wg show interfaces 2>/dev/null)"
    fi
    ${serverWireGuardToolsDiagnosticScript().replace("\n", "\n    ")}

    ${wireGuardExitDiagnosticFunctions().replace("\n", "\n    ")}
    ${freeWarpProfileFunctions().replace("\n", "\n    ")}
    WG_EXIT="${'$'}(wdtt_diag_service_state wdtt-wg-exit.service)"
    WARP_TIMER="${'$'}(wdtt_diag_service_state wdtt-warp-watchdog.timer)"
    PROXY_SERVICE="${'$'}(wdtt_diag_service_state wdtt-3proxy.service)"
    REDSOCKS_SERVICE="${'$'}(wdtt_diag_service_state wdtt-redsocks.service)"
    OUT_DETAILS="mode=${'$'}{OUT_MODE:-direct/не задан}. wg-exit=${'$'}WG_EXIT. warp-watchdog=${'$'}WARP_TIMER. 3proxy=${'$'}PROXY_SERVICE. redsocks=${'$'}REDSOCKS_SERVICE."
    WG_IPV6_STATE="${'$'}(wdtt_wg_ipv6_state)"
    WARP_FAMILY_SUMMARY="${'$'}(wdtt_warp_family_summary)"
    wdtt_diag_emit "INFO" "IPv6 для WireGuard-выхода" "${'$'}WG_IPV6_STATE" "${'$'}WARP_FAMILY_SUMMARY WARP автоматически учитывает доступность IPv6. Значения all/default справочные; состояние существующего интерфейса показано отдельно." ""
    if wdtt_diag_cmd journalctl && [ "${'$'}WG_EXIT" != "active" ]; then
      wdtt_wg_capture_start_failure
      WG_EXIT_LOG="${'$'}(wdtt_wg_print_start_failure | tr '\n|' '; ' | head -c 1600)"
      [ -n "${'$'}WG_EXIT_LOG" ] && OUT_DETAILS="${'$'}OUT_DETAILS Последний журнал wg-exit: ${'$'}WG_EXIT_LOG"
      case "${'$'}WDTT_WG_FAILURE_CODE" in
        wireguard_exit_ipv6_disabled|wireguard_exit_ipv6_unavailable)
          wdtt_diag_emit "WARNING" "Последний запуск WireGuard-выхода" "IPv6-адрес запрещён или не поддерживается сервером" "Журнал последнего запуска подтвердил отказ настройки IPv6. ${'$'}WG_IPV6_STATE" "Повторите установку бесплатного WARP для адаптации профиля. Для импортированного WireGuard-файла проверьте IPv6-адреса в конфигурации."
          ;;
        wireguard_exit_not_supported)
          wdtt_diag_emit "WARNING" "Последний запуск WireGuard-выхода" "WireGuard не поддерживается ядром VPS" "${'$'}WG_EXIT_LOG" "Проверьте поддержку WireGuard ядром и ограничения виртуализации у провайдера VPS."
          ;;
        wireguard_exit_config_invalid)
          wdtt_diag_emit "WARNING" "Последний запуск WireGuard-выхода" "ошибка конфигурации WireGuard" "${'$'}WG_EXIT_LOG" "Восстановите автоматический WARP либо проверьте импортированный WireGuard-файл. Значения ключей в журнале скрыты."
          ;;
      esac
    fi
    if [ -r /etc/wdtt-plus/warp/selected.env ]; then
      WARP_SELECTED="${'$'}(sed -n 's/^WARP_MTU=/MTU /p;s/^WARP_ENDPOINT=/endpoint /p' /etc/wdtt-plus/warp/selected.env 2>/dev/null | tr '\n' '; ')"
      OUT_DETAILS="${'$'}OUT_DETAILS WARP подбор: ${'$'}WARP_SELECTED"
    fi
    wdtt_diag_emit "INFO" "Выходной IP / прокси" "${'$'}{OUT_MODE:-direct/не задан}" "${'$'}OUT_DETAILS" "Этот пункт помогает понять, включён ли WARP, внешний WireGuard, локальный или внешний прокси."

    if wdtt_diag_cmd timedatectl; then
      TIME_INFO="${'$'}(timedatectl 2>/dev/null | awk -F: '/Time zone|System clock synchronized|NTP service/ {gsub(/^[ \t]+/, "", ${'$'}2); printf "%s: %s; ", ${'$'}1, ${'$'}2}')"
    else
      TIME_INFO="date: ${'$'}(date -Is 2>/dev/null)"
    fi
    wdtt_diag_emit "INFO" "Время сервера" "${'$'}{TIME_INFO:-не удалось проверить}" "Сильно неверное время может ломать TLS, загрузки и часть внешних проверок." ""

    VIRT_INFO=""
    if wdtt_diag_cmd systemd-detect-virt; then
      VIRT_INFO="${'$'}(systemd-detect-virt 2>/dev/null || echo physical/unknown)"
    fi
    wdtt_diag_emit "INFO" "Виртуализация" "${'$'}{VIRT_INFO:-не определена}" "Некоторые VPS-провайдеры или регионы могут ограничивать WARP/UDP; этот пункт помогает сопоставлять отчёты." ""
    PUBLIC_IP="${'$'}(wdtt_diag_public_ip)"
    DEFAULT_ROUTE=""
    if wdtt_diag_cmd ip; then
      DEFAULT_ROUTE="${'$'}(ip -4 route show default 2>/dev/null | head -n 1)"
    fi
    NET_DETAILS="Публичный IPv4 самого сервера: ${'$'}{PUBLIC_IP:-не удалось определить}. Default route: ${'$'}{DEFAULT_ROUTE:-не определён}."
    if [ -n "${'$'}PUBLIC_IP" ]; then
      wdtt_diag_emit "OK" "Сеть сервера" "интернет доступен" "${'$'}NET_DETAILS" ""
    else
      wdtt_diag_emit "WARNING" "Сеть сервера" "публичный IPv4 не проверен" "${'$'}NET_DETAILS" "Проверьте исходящий HTTPS-доступ с сервера; он нужен для wgcf, WARP-проверок и обновлений."
    fi

    VK_DETAILS=""
    for host in api.vk.me calls.okcdn.ru login.vk.ru api.vk.ru; do
      resolved="${'$'}(wdtt_diag_resolve_host "${'$'}host")"
      if [ -n "${'$'}resolved" ]; then
        VK_DETAILS="${'$'}VK_DETAILS ${'$'}host DNS: ${'$'}resolved;"
      else
        VK_DETAILS="${'$'}VK_DETAILS ${'$'}host DNS: не разрешается;"
      fi
    done
    VK_API_ME_HTTP="${'$'}(wdtt_diag_http_probe 'https://api.vk.me/method/users.get?v=5.276')"
    VK_DETAILS="${'$'}VK_DETAILS основной api.vk.me HTTPS: ${'$'}VK_API_ME_HTTP;"
    OK_HTTP="${'$'}(wdtt_diag_http_probe https://calls.okcdn.ru/fb.do)"
    VK_DETAILS="${'$'}VK_DETAILS основной calls.okcdn.ru HTTPS: ${'$'}OK_HTTP;"
    VK_LOGIN_HTTP="${'$'}(wdtt_diag_http_probe https://login.vk.ru/)"
    VK_DETAILS="${'$'}VK_DETAILS legacy login.vk.ru HTTPS: ${'$'}VK_LOGIN_HTTP;"
    VK_API_RU_HTTP="${'$'}(wdtt_diag_http_probe 'https://api.vk.ru/method/users.get?v=5.275')"
    VK_DETAILS="${'$'}VK_DETAILS legacy api.vk.ru HTTPS: ${'$'}VK_API_RU_HTTP."
    wdtt_diag_emit "INFO" "VK/OK с VPS (справочно)" "не влияет на основной VK-вход" "${'$'}VK_DETAILS Получение VK-токенов и решение капчи выполняются на телефоне, а не на VPS. Поэтому недоступность этих HTTPS-адресов именно с сервера не считается ошибкой туннеля; серверу важнее рабочая служба, UDP-порты, маршрутизация и выходной интернет." "Если туннель не стартует, запустите «Проверить устройство»: она проверяет api.vk.me, calls.okcdn.ru, DNS и резервную цепочку из реальной сети телефона."

    TELEGRAM_CONFIGURED=0
    if [ -r /etc/wdtt/passwords.json ] && grep -Eq '"bot_token"[[:space:]]*:[[:space:]]*"[^"]{10,}"' /etc/wdtt/passwords.json 2>/dev/null; then
      TELEGRAM_CONFIGURED=1
    fi
    TG_HTTP="${'$'}(wdtt_diag_http_probe https://api.telegram.org/)"; TG_HTTP_CODE="${'$'}?"
    if [ "${'$'}TG_HTTP_CODE" = "0" ]; then
      wdtt_diag_emit "INFO" "Telegram API" "доступен" "api.telegram.org: ${'$'}TG_HTTP. Настроен ли бот на сервере: ${'$'}([ "${'$'}TELEGRAM_CONFIGURED" = "1" ] && echo да || echo нет)." ""
    elif [ "${'$'}TELEGRAM_CONFIGURED" = "1" ]; then
      wdtt_diag_emit "WARNING" "Telegram API" "недоступен" "На сервере найден признак настроенного Telegram-бота, но api.telegram.org не отвечает: ${'$'}TG_HTTP." "Если бот нужен, проверьте DNS/HTTPS-доступ к Telegram API с VPS или ограничения региона/провайдера."
    else
      wdtt_diag_emit "INFO" "Telegram API" "не проверен как обязательный" "api.telegram.org не отвечает: ${'$'}TG_HTTP. Бот на сервере не выглядит настроенным, поэтому это не мешает основному туннелю." ""
    fi

    if [ "${'$'}OUT_MODE" = "warp_free" ]; then
      WARP_WARN=0
      WARP_DETAILS=""
      WARP_API_HTTP="${'$'}(wdtt_diag_http_probe https://api.cloudflareclient.com/)"; WARP_API_HTTP_CODE="${'$'}?"
      [ "${'$'}WARP_API_HTTP_CODE" = "0" ] || WARP_WARN=1
      WARP_DETAILS="${'$'}WARP_DETAILS регистрация api.cloudflareclient.com: ${'$'}WARP_API_HTTP;"
      CF_TRACE="${'$'}(curl -4fsS --connect-timeout 3 --max-time 6 https://www.cloudflare.com/cdn-cgi/trace 2>/dev/null)"
      if [ -n "${'$'}CF_TRACE" ]; then
        CF_WARP="${'$'}(printf '%s\n' "${'$'}CF_TRACE" | sed -n 's/^warp=//p' | head -n 1)"
        CF_COLO="${'$'}(printf '%s\n' "${'$'}CF_TRACE" | sed -n 's/^colo=//p' | head -n 1)"
        WARP_DETAILS="${'$'}WARP_DETAILS Cloudflare trace доступен: warp=${'$'}{CF_WARP:-не указано}, colo=${'$'}{CF_COLO:-не указано};"
      else
        WARP_WARN=1
        WARP_DETAILS="${'$'}WARP_DETAILS Cloudflare trace недоступен;"
      fi
      WGCF_HTTP="${'$'}(wdtt_diag_http_probe "${'$'}WDTT_WGCF_URL")"; WGCF_HTTP_CODE="${'$'}?"
      [ "${'$'}WGCF_HTTP_CODE" = "0" ] || WARP_WARN=1
      WARP_DETAILS="${'$'}WARP_DETAILS wgcf download: ${'$'}WGCF_HTTP;"
      WGCF_API_HTTP="${'$'}(wdtt_diag_http_probe "${'$'}WDTT_WGCF_API")"; WGCF_API_HTTP_CODE="${'$'}?"
      [ "${'$'}WGCF_API_HTTP_CODE" = "0" ] || WARP_WARN=1
      WARP_DETAILS="${'$'}WARP_DETAILS GitHub API wgcf: ${'$'}WGCF_API_HTTP;"
      ENGAGE_IP="${'$'}(wdtt_diag_resolve_host engage.cloudflareclient.com)"
      if [ -n "${'$'}ENGAGE_IP" ]; then
        WARP_DETAILS="${'$'}WARP_DETAILS engage.cloudflareclient.com DNS: ${'$'}ENGAGE_IP;"
      else
        WARP_WARN=1
        WARP_DETAILS="${'$'}WARP_DETAILS engage.cloudflareclient.com DNS: не разрешается;"
      fi
      WARP_UDP_2408="${'$'}(wdtt_diag_udp_probe engage.cloudflareclient.com 2408)"; WARP_UDP_2408_CODE="${'$'}?"
      [ "${'$'}WARP_UDP_2408_CODE" = "1" ] && WARP_WARN=1
      WARP_DETAILS="${'$'}WARP_DETAILS UDP 2408: ${'$'}WARP_UDP_2408;"
      WARP_UDP_500="${'$'}(wdtt_diag_udp_probe engage.cloudflareclient.com 500)"; WARP_UDP_500_CODE="${'$'}?"
      [ "${'$'}WARP_UDP_500_CODE" = "1" ] && WARP_WARN=1
      WARP_DETAILS="${'$'}WARP_DETAILS UDP 500: ${'$'}WARP_UDP_500;"
      WARP_STACK="${'$'}(wdtt_diag_wireguard_kernel)"
      WARP_STACK_CODE="${'$'}?"
      [ "${'$'}WARP_STACK_CODE" = "0" ] || WARP_WARN=1
      WARP_DETAILS="${'$'}WARP_DETAILS ${'$'}WARP_STACK; wg=${'$'}(wdtt_diag_cmd wg && echo есть || echo нет); wg-quick=${'$'}(wdtt_diag_cmd wg-quick && echo есть || echo нет)."
      if [ "${'$'}WARP_WARN" = "0" ]; then
        wdtt_diag_emit "OK" "Бесплатный WARP" "предпосылки выглядят рабочими" "${'$'}WARP_DETAILS" "Это не гарантирует регистрацию WARP: Cloudflare может временно ограничивать регион/VPS, но базовая сеть и инструменты выглядят пригодными."
      else
        wdtt_diag_emit "WARNING" "Бесплатный WARP" "есть риск, что не заработает" "${'$'}WARP_DETAILS" "Проверьте исходящий HTTPS к Cloudflare/GitHub, UDP к WARP endpoint, WireGuard-стек ядра и попробуйте другой MTU/endpoint или регион VPS."
      fi
    else
      wdtt_diag_emit "INFO" "Бесплатный WARP" "не используется в выбранном режиме" "Дополнительные проверки WARP не выполнялись и не влияют на результат выбранного выхода." "Для проверки WARP откройте его окно в разделе «Выходной IP и прокси»."
    fi

    printf '%s\n' 'WDTT_SERVER_DIAG_COMPLETE=1'
    """.trimIndent()
}

private fun serverDiagnosticSeverity(value: String): DeviceCheckSeverity = when (value.uppercase(Locale.ROOT)) {
    "OK" -> DeviceCheckSeverity.Ok
    "WARNING" -> DeviceCheckSeverity.Warning
    "ERROR" -> DeviceCheckSeverity.Error
    else -> DeviceCheckSeverity.Info
}

private fun parseServerDiagnosticsItems(output: String): List<DeviceCheckItem> =
    output.lineSequence()
        .filter { it.startsWith("WDTT_SERVER_DIAG|") }
        .mapNotNull { line ->
            val parts = line.split("|", limit = 6)
            if (parts.size < 6) return@mapNotNull null
            DeviceCheckItem(
                title = com.wdtt.plus.sanitizeSupportDiagnosticText(parts[2]).ifBlank { "Пункт диагностики" },
                status = com.wdtt.plus.sanitizeSupportDiagnosticText(parts[3]).ifBlank { "нет данных" },
                details = com.wdtt.plus.sanitizeSupportDiagnosticText(parts[4]).ifBlank { "Сервер не вернул подробности по этому пункту." },
                recommendation = com.wdtt.plus.sanitizeSupportDiagnosticText(parts[5]),
                severity = serverDiagnosticSeverity(parts[1])
            )
        }
        .toList()

internal fun serverDiagnosticsOutputIssue(output: String): String? {
    val lower = output.lowercase(Locale.ROOT)
    return when {
        "ssh channel closed before exit status" in lower ||
            "ssh channel interrupted" in lower ||
            "remote command exited with code -1" in lower ||
            "session is down" in lower ->
            "SSH-канал закрылся без подтверждения завершения команды. Ответ сервера может быть неполным."
        "error: timeout" in lower ->
            "Превышено время ожидания ответа VPS. Проверка остановлена; ответ может быть неполным."
        Regex("(?m)^error: remote command exited with code [1-9]").containsMatchIn(lower) ->
            "Команда проверки завершилась с ошибкой на VPS. Полученные пункты могут быть неполными."
        output.lineSequence().any { it.trimStart().startsWith("error:", ignoreCase = true) } ->
            "SSH-команда не завершилась. Ответ сервера может быть неполным."
        else -> null
    }
}

internal fun serverDiagnosticsSshInterrupted(output: String): Boolean {
    val lower = output.lowercase(Locale.ROOT)
    return "ssh channel closed before exit status" in lower ||
        "ssh channel interrupted" in lower ||
        "remote command exited with code -1" in lower ||
        "session is down" in lower ||
        "error: timeout" in lower
}

internal fun serverDiagnosticsCompletionItem(output: String, directInspection: Boolean): DeviceCheckItem? {
    val issue = serverDiagnosticsOutputIssue(output)
    return when {
        issue != null -> DeviceCheckItem(
            title = "Полнота диагностики",
            status = "ответ прерван",
            details = issue,
            recommendation = "Повторите проверку при стабильном соединении. Полученные выше пункты сохраняются для анализа.",
            severity = DeviceCheckSeverity.Warning,
        )
        markerValue(output, "WDTT_SERVER_DIAG_COMPLETE") == "1" -> null
        !directInspection -> DeviceCheckItem(
            title = "Объём диагностики",
            status = "сокращённая проверка",
            details = "Получены только доступные сведения сервера. Расширенные проверки ОС и сети не выполнялись.",
            recommendation = "Для полной проверки откройте «Деплой» при доступном прямом SSH-подключении.",
            severity = DeviceCheckSeverity.Info,
        )
        else -> DeviceCheckItem(
            title = "Полнота диагностики",
            status = "ответ не завершён",
            details = "Полученные пункты сохранены, но сервер не подтвердил завершение полной проверки.",
            recommendation = "Повторите проверку при стабильном SSH-соединении.",
            severity = DeviceCheckSeverity.Warning,
        )
    }
}

private fun serverDiagnosticsErrorReport(
    title: String,
    status: String,
    details: String,
    recommendation: String,
    profileName: String? = null,
    profileIndex: Int? = null
): DeviceCompatibilityReport = DeviceCompatibilityReport(
    checkedAt = System.currentTimeMillis(),
    items = listOfNotNull(
        profileName?.let { serverProfileDiagnosticItem(it, profileIndex) },
        DeviceCheckItem(
            title = title,
            status = status,
            details = details,
            recommendation = recommendation,
            severity = DeviceCheckSeverity.Error
        )
    )
)

private fun serverProfileDiagnosticItem(profileName: String, profileIndex: Int?): DeviceCheckItem {
    val number = profileIndex?.let { (it + 1).coerceAtLeast(1).toString() } ?: "?"
    return DeviceCheckItem(
        title = "Выбранный профиль",
        status = "профиль $number — $profileName",
        details = "Диагностика собрана строго из профиля, выбранного в приложении на момент запуска: его адреса сервера, логина, SSH-порта и способа входа.",
        recommendation = "Если нужно проверить другой сервер, сначала переключите профиль подключения в приложении и запустите диагностику заново.",
        severity = DeviceCheckSeverity.Info
    )
}

private fun serverDiagnosticsPlainText(report: DeviceCompatibilityReport): String {
    val formatter = SimpleDateFormat("dd.MM.yyyy HH:mm:ss Z", Locale.ROOT)
    fun label(severity: DeviceCheckSeverity): String = when (severity) {
        DeviceCheckSeverity.Ok -> "OK"
        DeviceCheckSeverity.Info -> "INFO"
        DeviceCheckSeverity.Warning -> "WARN"
        DeviceCheckSeverity.Error -> "ERROR"
    }
    return com.wdtt.plus.sanitizeSupportReportText(buildString {
        appendLine("Диагностика сервера TARVIS")
        appendLine("Платформа приложения: Android ${Build.VERSION.RELEASE}, API ${Build.VERSION.SDK_INT}")
        appendLine("Отчёт создан приложением: ${BuildConfig.VERSION_NAME} (code ${BuildConfig.VERSION_CODE})")
        appendLine("Проверено: ${formatter.format(Date(report.checkedAt))}")
        appendLine("Итог: ${report.overallStatus}")
        report.items.forEach { item ->
            appendLine()
            appendLine("[${label(item.severity)}] ${item.title}: ${item.status}")
            appendLine(item.details)
            if (item.recommendation.isNotBlank()) {
                appendLine("Рекомендация: ${item.recommendation}")
            }
        }
    }.trim())
}

private suspend fun collectServerDiagnostics(
    target: OutboundSshTarget,
    selectedAuthMode: String,
    profileName: String,
    profileIndex: Int,
    expectedDtlsPort: Int,
    expectedWgPort: Int,
    expectedClientPort: Int,
    connectionProfile: com.wdtt.plus.TunnelProfileSnapshot?,
): DeviceCompatibilityReport = withContext(Dispatchers.IO) {
    val authLabel = if (selectedAuthMode == "key") "SSH-ключ" else "логин/пароль"
    val localItems = mutableListOf(
        serverProfileDiagnosticItem(profileName, profileIndex),
        DeviceCheckItem(
            title = "SSH-подключение",
            status = "подключено",
            details = "Подключение выполнено к ${target.host}:${target.port} пользователем ${target.user.ifBlank { "root" }}. Способ входа: $authLabel. Ожидаемые порты активного профиля: DTLS $expectedDtlsPort, WG $expectedWgPort, локальный Android $expectedClientPort.",
            recommendation = "Пароли, приватные ключи и пароль ключа не включаются в диагностику.",
            severity = DeviceCheckSeverity.Ok
        )
    )
    connectionProfile?.let {
        localItems += com.wdtt.plus.connectionModeDiagnostic(it.rtNetwork)
    }
    localItems += DeviceCheckItem(
        title = "Границы проверки",
        status = "проверяется сервер, а не сеть оператора",
        details = "Режимы «UDP» и «TCP/TLS» относятся к внешнему пути телефона. Оба проверяют ответ сервера и восстанавливают потерянные каналы. На TARVIS-сервере UDP-порты по-прежнему нужны. Прослушивание порта не доказывает его доступность извне или работу пути через TURN/MASQUE.",
        recommendation = "Для проверки пути запустите подключение и откройте «Логи». «Проверить устройство» проверяет сеть телефона. Эта диагностика не определяет блокировку SIM.",
        severity = DeviceCheckSeverity.Info,
    )
    var directInspection = false
    val diagnosticConnection = connectionProfile?.let { com.wdtt.plus.buildTunnelParams(it) }
    var passwordCheckOutput = ""
    val inspectionStartedAt = System.nanoTime()
    var clockStartedAt = System.currentTimeMillis()
    var clockStartedNanos = System.nanoTime()
    var clockEndedAt = clockStartedAt
    var clockElapsedMs = 0L
    var clockOutput = ""
    val output = runSafeInspection(
        target = target,
        relayOperation = listOf(
            "server-diagnostics",
            expectedDtlsPort.toString(),
            expectedWgPort.toString(),
            expectedClientPort.toString(),
        ),
        timeout = 80_000L,
    ) { ssh ->
        directInspection = true
        diagnosticConnection?.let { connection ->
            val plan = buildAdminRootStdinExecPlan(
                command = serverPasswordDiagnosticCommand(),
                sudoPassword = target.pass,
                stdinPayload = serverPasswordDiagnosticPayload(connection.connectionPassword),
                shell = "sh",
            )
            passwordCheckOutput = ssh.exec(
                plan.command,
                timeout = 6_000L,
                stdinPayload = plan.stdinPayload,
                preservePartialOnFailure = true,
            )
        }
        val diagnosticsOutput = ssh.exec(
            rootShCommand(
                serverDiagnosticsScript(
                    expectedDtlsPort = expectedDtlsPort,
                    expectedWgPort = expectedWgPort,
                    expectedClientPort = expectedClientPort
                )
            ),
            // Leave time to return the partial report before the outer deadline.
            timeout = (85_000L - (System.nanoTime() - inspectionStartedAt) / 1_000_000L).coerceAtLeast(1_000L),
            preservePartialOnFailure = true,
        )
        // A short separate read avoids treating the full network diagnostic duration
        // as clock accuracy. Failure never discards the main report.
        clockStartedAt = System.currentTimeMillis()
        clockStartedNanos = System.nanoTime()
        val remainingClockBudget = 80_000L - (System.nanoTime() - inspectionStartedAt) / 1_000_000L
        clockOutput = if (remainingClockBudget > 1_000L) runCatching {
            ssh.exec("printf 'WDTT_DIAG_CLOCK_MS=%s000\\n' \"${'$'}(date +%s)\"",
                timeout = minOf(2_000L, remainingClockBudget - 500L), preservePartialOnFailure = true)
        }.getOrDefault("") else ""
        clockElapsedMs = (System.nanoTime() - clockStartedNanos) / 1_000_000L
        clockEndedAt = System.currentTimeMillis()
        diagnosticsOutput
    }.trim()
    if (!directInspection) {
        clockOutput = output
        clockElapsedMs = (System.nanoTime() - clockStartedNanos) / 1_000_000L
        clockEndedAt = System.currentTimeMillis()
    }
    localItems += com.wdtt.plus.serverClockDiagnosticItem(clockOutput, clockStartedAt, clockEndedAt, clockElapsedMs)
    localItems += serverPasswordDiagnosticItem(passwordCheckOutput, diagnosticConnection, target.host, directInspection)
    val parsedRemoteItems = parseServerDiagnosticsItems(output)
    val remoteItems = if (parsedRemoteItems.isEmpty()) emptyList() else withServerIdentityDiagnostics(parsedRemoteItems)
    val outputIssue = serverDiagnosticsOutputIssue(output)
    if (!directInspection) {
        localItems[1] = DeviceCheckItem(
            title = "Доступ к серверу",
            status = "через работающий TARVIS",
            details = "Прямое SSH-подключение не ответило. Сведения получены через безопасную проверку серверной части TARVIS.",
            recommendation = "Для расширенной диагностики нужен прямой SSH-доступ к выбранному VPS.",
            severity = DeviceCheckSeverity.Info,
        )
    } else if (serverDiagnosticsSshInterrupted(output)) {
        localItems[1] = localItems[1].copy(
            status = "проверка прервана",
            details = "SSH-подключение к ${target.host}:${target.port} было установлено. ${outputIssue.orEmpty()}",
            recommendation = "Проверьте устойчивость сети телефона и повторите диагностику. Состояние VPS нельзя оценить по неполному ответу.",
            severity = DeviceCheckSeverity.Warning,
        )
    }
    if (remoteItems.isNotEmpty()) {
        val completionItem = serverDiagnosticsCompletionItem(output, directInspection)
        DeviceCompatibilityReport(
            checkedAt = System.currentTimeMillis(),
            items = localItems + remoteItems + serverConnectionDiagnosticSummary(localItems + remoteItems) + listOfNotNull(completionItem),
        )
    } else {
        val sudoFailure = friendlyAdminSudoError(output)
        val commandTooLong = output.contains("Argument list too long", ignoreCase = true)
        localItems += DeviceCheckItem(
            title = if (sudoFailure != null) "Root/sudo диагностика" else "Серверная диагностика",
            status = "не выполнена",
            details = when {
                sudoFailure != null -> sudoFailure
                commandTooLong -> "Команда проверки превысила лимит аргументов оболочки сервера."
                outputIssue != null -> outputIssue
                else -> compactRemoteTail(output).ifBlank {
                    "Сервер не вернул диагностические строки."
                }
            },
            recommendation = when {
                sudoFailure != null -> "Проверьте права выбранного SSH-пользователя и повторите проверку."
                commandTooLong -> "Обновите приложение и запустите проверку снова."
                else -> "Повторите проверку. Если ошибка сохраняется, проверьте SSH-соединение и откройте «Логи»."
            },
            severity = DeviceCheckSeverity.Warning
        )
        DeviceCompatibilityReport(checkedAt = System.currentTimeMillis(), items = localItems)
    }
}

// ==================== SSH ====================

private fun createSafeReadOnlySshSession(
    target: OutboundSshTarget,
    connectTimeoutMs: Int = 20_000,
): Session = createSafeReadOnlySshSession(
    target.host,
    target.user,
    target.credentials,
    target.port,
    connectTimeoutMs,
)

private fun createSafeReadOnlySshSession(
    host: String,
    user: String,
    credentials: SshCredentials,
    port: Int,
    connectTimeoutMs: Int = 20_000,
): Session = createSshSession(
    host = host,
    user = user,
    credentials = credentials,
    port = port,
    routePolicy = SshRoutePolicy.SAFE_READ_ONLY_DIRECT,
    connectTimeoutMs = connectTimeoutMs,
)

private fun Throwable.isDeployConnectivityFailure(): Boolean =
    com.wdtt.plus.isSshConnectivityFailure(
        generateSequence(this) { it.cause }
            .mapNotNull { it.message?.takeIf(String::isNotBlank) }
            .joinToString(": "),
    )

private suspend fun runSafeInspection(
    target: OutboundSshTarget,
    relayOperation: List<String>,
    timeout: Long,
    direct: (SSHClient) -> String,
): String = withContext(Dispatchers.IO) {
    val relayAvailability = if (target.mainPassword.isNotBlank()) {
        TunnelManager.deploySafeRelayAvailability(target.host)
    } else {
        null
    }
    val relayReady = relayAvailability?.available == true
    val fastDirectCheck = relayAvailability?.transportAvailable == true
    var directFailure: Exception? = null
    var session: Session? = null
    try {
        session = try {
            createSafeReadOnlySshSession(
                target,
                connectTimeoutMs = if (fastDirectCheck) 4_000 else 20_000,
            )
        } catch (error: Exception) {
            if (!fastDirectCheck || !error.isDeployConnectivityFailure()) throw error
            directFailure = error
            null
        }
        if (session != null) {
            // Команда выполняется только после успешного подключения. После её
            // отправки второй путь не запускается, чтобы ничего не дублировать.
            return@withContext runInterruptible { direct(SSHClient(session, target.pass)).trim() }
        }
    } finally {
        runCatching { session?.disconnect() }
    }

    if (!relayReady) {
        throw IllegalStateException(
            relayAvailability?.unavailableMessage()
                ?: "Откройте параметры сервера и укажите главный пароль администратора.",
            directFailure,
        )
    }

    TunnelManager.noteDeployNetworkRoute(
        key = "deploy_safe_inspect_relay",
        message = "Прямая проверка не ответила; читаем состояние сервера через активный TARVIS.",
        warning = false,
    )
    try {
        ServerAdminClient.safeInspectThroughTunnel(target.adminTarget, relayOperation, timeout).trim()
    } catch (relayError: Exception) {
        val relayMessage = relayError.message.orEmpty()
        if (relayMessage.contains("ещё не поддерживает", ignoreCase = true) ||
            relayMessage.contains("не поддерживает проверку через туннель", ignoreCase = true)
        ) {
            TunnelManager.noteDeployNetworkRoute(
                key = "deploy_safe_inspect_legacy",
                message = "Старая серверная часть не поддерживает безопасную проверку через TARVIS; повторяем прямое SSH-подключение.",
                warning = true,
            )
            var legacySession: Session? = null
            try {
                legacySession = createSafeReadOnlySshSession(target)
                return@withContext runInterruptible { direct(SSHClient(legacySession, target.pass)).trim() }
            } finally {
                runCatching { legacySession?.disconnect() }
            }
        }
        throw IllegalStateException(
            "Безопасная проверка не выполнена через активный TARVIS: ${relayMessage.ifBlank { "сервер не ответил" }}. " +
                "Прямая попытка: ${directFailure?.message.orEmpty()}",
            relayError,
        )
    }
}

private fun createCriticalSshSession(target: OutboundSshTarget): Session =
    createCriticalSshSession(target.host, target.user, target.credentials, target.port)

private fun createCriticalSshSession(
    host: String,
    user: String,
    credentials: SshCredentials,
    port: Int,
): Session = createSshSession(
    host = host,
    user = user,
    credentials = credentials,
    port = port,
    routePolicy = SshRoutePolicy.SERVER_MUTATION_DIRECT_ONLY,
)

private fun recordRemoteCommandEvent(event: RemoteLogEvent) {
    val safeMessage = remoteCommandOutputCapture.get()?.sanitize(event.message) ?: redactRemoteDiagnostics(event.message)
    val userText = remoteEventUserText(event.copy(message = safeMessage))
    when (event.category) {
        RemoteLogCategory.Error -> {
            DeployManager.writeError(userText)
            TunnelManager.addDeployErrorLog(userText)
        }
        RemoteLogCategory.Warning -> TunnelManager.addDeployMessageLog(userText, warning = true)
        RemoteLogCategory.Info -> if (event.message.startsWith("systemd:")) TunnelManager.addDeployMessageLog(userText)
        RemoteLogCategory.Technical -> Unit // Preserved in command output for the caller.
    }
}

private class SSHClient(private val session: Session, private val pass: String) {
    private var protectedAttempt: String? = null

    fun armOperation(context: Context, staging: String, attempt: String) {
        val runtime = File.createTempFile("wdtt-operation-", ".bin", context.cacheDir)
        val recovery = File.createTempFile("wdtt-recovery-", ".sh", context.cacheDir)
        try {
            context.assets.open("server-operation").use { input -> runtime.outputStream().use { output -> input.copyTo(output) } }
            recovery.writeText(serverOperationRecoveryScript(attempt))
            upload(runtime, "$staging/server-operation", 0b111000000)
            upload(recovery, "$staging/recovery.sh", 0b110000000)
            val result = exec(rootCommand(serverOperationArmScript(
                staging, attempt, sha256File(runtime), sha256File(recovery),
            )), 60_000L)
            check(markerValue(result, "WDTT_OPERATION_ARMED") == attempt) { "Защита восстановления не запущена; сервер не остановлен." }
            protectedAttempt = attempt
        } finally { runtime.delete(); recovery.delete() }
    }

    fun finishOperation() {
        val attempt = protectedAttempt ?: return
        val result = exec(rootCommand("${shellQuote(SERVER_OPERATION_RUNTIME)} finish ${shellQuote(attempt)}"), 30_000L)
        check(markerValue(result, "WDTT_OPERATION_COMPLETE") == attempt) { "Результат операции сохранён на сервере; требуется повторная проверка." }
        protectedAttempt = null
    }

    /** Critical mutations must not mistake partial output or a nonzero remote exit for success. */
    fun execChecked(command: String, timeout: Long = CMD_TIMEOUT): String {
        val guarded = protectedAttempt?.let { rootCommand(serverOperationStepScript(it, command)) } ?: command
        val output = exec(guarded, timeout, preservePartialOnFailure = true)
        if (Regex("^error:", RegexOption.MULTILINE).containsMatchIn(output)) {
            val detail = serverUpdateFailureDetail(output).let {
                if (pass.isNotBlank()) it.replace(pass, "[скрыто]") else it
            }
            DeployManager.writeError("Ошибка выполнения серверной операции:\n$detail")
            throw IllegalStateException("Серверная операция не завершена:\n$detail")
        }
        return output
    }

    fun createPrivateStagingDirectory(): String {
        val path = "/tmp/wdtt-deploy-${java.util.UUID.randomUUID()}"
        val channel = session.openChannel("sftp") as ChannelSftp
        try {
            channel.connect(15_000)
            channel.mkdir(path) // Refuse an existing path; do not follow/adopt it.
            channel.chmod(0b111000000, path)
            return path
        } finally { channel.disconnect() }
    }

    fun exec(
        command: String,
        timeout: Long = CMD_TIMEOUT,
        preservePartialOnFailure: Boolean = false,
        stdinPayload: String? = null,
    ): String {
        if (!session.isConnected) {
            DeployManager.writeError("SSH: соединение с сервером потеряно перед выполнением команды.")
            return "error: session is down"
        }

        var channel: ChannelExec? = null
        val result = StringBuilder()
        val stderrLines = ArrayDeque<String>()
        val startedAt = System.nanoTime()

        return try {
            val plan = buildSshExecStdinPlan(command, pass, stdinPayload)
            channel = session.openChannel("exec") as ChannelExec
            // Root-команды сами явно выбирают sudo -S. Нельзя переписывать
            // произвольный текст: строка `command -v sudo` — это проверка
            // наличия программы, а не её запуск.
            val cmd = plan?.command ?: command

            channel.setCommand(cmd)
            val outStream = channel.outputStream
            val input = channel.inputStream
            val err = channel.errStream
            channel.connect(15000)

            if (plan != null) {
                outStream.write(plan.stdinPayload.toByteArray(Charsets.UTF_8))
                outStream.flush()
                outStream.close()
            }

            val reader = SshCommandOutput(input)
            val errReader = SshCommandOutput(err)
            val progressRegex = Regex("^WDTT_PROGRESS\\|(\\d+\\.?\\d*)\\|(.+)$")

            while (!channel.isClosed || reader.ready || errReader.ready) {
                if ((System.nanoTime() - startedAt) / 1_000_000L > timeout) {
                    DeployManager.writeError("SSH: сервер не завершил команду за ${timeout/1000} с.")
                    try { channel.disconnect() } catch (_: Exception) {}
                    if (preservePartialOnFailure) {
                        result.appendLine("error: timeout")
                        return result.toString()
                    }
                    return "error: timeout"
                }

                reader.drain { line ->
                    run {
                        val match = progressRegex.find(line.trim())
                        if (match != null) {
                            val p = match.groupValues[1].toFloatOrNull() ?: 0f
                            DeployManager.updateProgress(p, match.groupValues[2])
                        } else if (!line.contains("WDTT_PROGRESS")) {
                            val clean = line.replace(Regex("\u001B\\[[;\\d]*m"), "")
                            result.appendLine(clean)
                            val event = classifyRemoteCommandLine(clean)
                            if (event.category == RemoteLogCategory.Error || event.category == RemoteLogCategory.Warning) {
                                recordRemoteCommandEvent(event)
                            }
                        }
                    }
                }
                errReader.drain { line ->
                    if (!line.contains("password for")) {
                        val clean = line.replace(Regex("\u001B\\[[;\\d]*m"), "")
                        result.appendLine(clean)
                        // Defer unknown stderr severity until SSH reports the exit status.
                        if (stderrLines.size == 200) stderrLines.removeFirst()
                        stderrLines.addLast(clean)
                    }
                }
                if (!reader.ready && !errReader.ready) Thread.sleep(100)
            }

            reader.finish()?.let(result::appendLine)
            errReader.finish()?.let(result::appendLine)

            stderrLines.forEach { line ->
                recordRemoteCommandEvent(classifyRemoteCommandLine(line, channel.exitStatus, stderr = true))
            }
            if (channel.exitStatus < 0) {
                if (!preservePartialOnFailure) return "error: SSH channel closed before exit status"
                result.appendLine("error: SSH channel closed before exit status")
            } else if (channel.exitStatus != 0) {
                result.appendLine("error: remote command exited with code ${channel.exitStatus}")
            }
            result.toString()
        } catch (e: InterruptedException) {
            throw e
        } catch (e: java.io.InterruptedIOException) {
            throw e
        } catch (e: Exception) {
            remoteCommandOutputCapture.get()?.append("SSH: ${e.message}")
            DeployManager.writeError("SSH: не удалось выполнить команду на сервере.")
            TunnelManager.addDeployErrorLog("Не удалось выполнить команду по SSH. Подробности — в результате действия.")
            if (preservePartialOnFailure && result.isNotEmpty()) {
                result.appendLine("error: SSH channel interrupted")
                return result.toString()
            }
            "error: ${e.message}"
        } finally {
            remoteCommandOutputCapture.get()?.append(result.toString())
            try { channel?.disconnect() } catch (_: Exception) {}
        }
    }

    fun upload(localFile: File, remotePath: String, permissions: Int? = null) {
        if (!session.isConnected) {
            DeployManager.writeError("SSH upload: сессия разорвана")
            throw Exception("Session is down")
        }
        var sftp: ChannelSftp? = null
        try {
            sftp = session.openChannel("sftp") as ChannelSftp
            sftp.connect(15000)
            sftp.put(localFile.absolutePath, remotePath)
            permissions?.let { sftp.chmod(it, remotePath) }
        } catch (e: Exception) {
            DeployManager.writeError("SFTP upload error: ${e.message} | file: ${localFile.name}")
            throw e
        } finally {
            try { sftp?.disconnect() } catch (_: Exception) {}
        }
    }
}

internal fun shellQuote(value: String): String {
    return "'" + value.replace("'", "'\"'\"'") + "'"
}

internal fun rootCommand(command: String): String {
    val quoted = shellQuote(command)
    return "if [ \"\$(id -u)\" = \"0\" ]; then bash -c $quoted; " +
        "elif command -v sudo >/dev/null 2>&1; then sudo -S -p '' bash -c $quoted; " +
        "else echo 'error: root privileges required and sudo not found'; exit 1; fi"
}

private fun rootShCommand(command: String): String {
    val quoted = shellQuote(command)
    return "if [ \"\$(id -u)\" = \"0\" ]; then sh -c $quoted; " +
        "elif command -v sudo >/dev/null 2>&1; then sudo -S -p '' sh -c $quoted; " +
        "else echo 'error: root privileges required and sudo not found'; exit 1; fi"
}

private fun shellScript(vararg blocks: String): String =
    blocks.joinToString("\n") { it.trimIndent().trim('\n') }.trim() + "\n"

private fun randomToken(length: Int): String {
    val alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789"
    val random = SecureRandom()
    return buildString(length) {
        repeat(length) { append(alphabet[random.nextInt(alphabet.length)]) }
    }
}

private suspend fun readTextFromUri(context: Context, uri: Uri): String = withContext(Dispatchers.IO) {
    context.contentResolver.openInputStream(uri)?.bufferedReader()?.use { it.readText() }
        ?: throw IllegalArgumentException("не удалось открыть файл")
}

private suspend fun runRootScript(
    context: Context,
    target: OutboundSshTarget,
    script: String,
    timeout: Long = CMD_TIMEOUT,
    safeReadOnly: Boolean = false,
    relayOperation: List<String>? = null,
): String = withContext(Dispatchers.IO) {
    if (safeReadOnly && relayOperation != null) {
        return@withContext runSafeInspection(target, relayOperation, timeout) { ssh ->
            val directFile = File(context.cacheDir, "wdtt-outbound-${System.currentTimeMillis()}.sh")
            val directRemotePath = "/tmp/${directFile.name}"
            try {
                directFile.writeText(script.trimIndent() + "\n")
                ssh.upload(directFile, directRemotePath)
                ssh.exec(
                    rootCommand("chmod 700 $directRemotePath; bash $directRemotePath; code=\$?; rm -f $directRemotePath; exit \$code"),
                    timeout = timeout,
                )
            } finally {
                directFile.delete()
            }
        }.also { output ->
            remoteCommandOutputCapture.get()?.append(output)
            markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(output)) }
            if (output.startsWith("error:", true) || output.contains("\nerror:", true)) {
                throw IllegalStateException(output.take(500))
            }
        }
    }
    var session: Session? = null
    val scriptFile = File(context.cacheDir, "wdtt-outbound-${System.currentTimeMillis()}.sh")
    val remotePath = "/tmp/${scriptFile.name}"
    try {
        scriptFile.writeText(com.wdtt.plus.guardServerScript(script.trimIndent() + "\n", safeReadOnly))
        session = if (safeReadOnly) {
            createSafeReadOnlySshSession(target)
        } else {
            createCriticalSshSession(target)
        }
        val ssh = SSHClient(session, target.pass)
        ssh.upload(scriptFile, remotePath)
        val output = ssh.exec(
            rootCommand("chmod 700 $remotePath; bash $remotePath; code=\$?; rm -f $remotePath; exit \$code"),
            timeout = timeout
        )
        markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(output)) }
        if (output.startsWith("error:", ignoreCase = true) || output.contains("\nerror:", ignoreCase = true)) {
            throw IllegalStateException(output.trim().take(500))
        }
        output.trim()
    } finally {
        scriptFile.delete()
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

private suspend fun runCheckedRootScript(
    target: OutboundSshTarget,
    script: String,
    timeout: Long = CMD_TIMEOUT,
    safeReadOnly: Boolean = false,
    relayOperation: List<String>? = null,
): String = withContext(Dispatchers.IO) {
    if (safeReadOnly && relayOperation != null) {
        val output = runSafeInspection(target, relayOperation, timeout) { ssh ->
            ssh.exec(rootCommand(script), timeout = timeout)
        }.trim()
        markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(output)) }
        if (output.startsWith("error:", true) || output.contains("\nerror:", true)) {
            throw IllegalStateException(rootScriptErrorExcerpt(output))
        }
        return@withContext output
    }
    var session: Session? = null
    try {
        session = if (safeReadOnly) {
            createSafeReadOnlySshSession(target)
        } else {
            createCriticalSshSession(target)
        }
        val output = SSHClient(session, target.pass)
            .exec(rootCommand(com.wdtt.plus.guardServerScript(script, safeReadOnly)), timeout = timeout)
            .trim()
        markerValue(output, "WDTT_ERROR")?.let {
            throw IllegalStateException(rootScriptErrorExcerpt(output))
        }
        if (output.startsWith("error:", ignoreCase = true) ||
            output.contains("\nerror:", ignoreCase = true)
        ) {
            throw IllegalStateException(rootScriptErrorExcerpt(output))
        }
        output
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

internal fun outboundShellPrelude(): String = """
    set -e
    umask 077
    WDTT_SUBNET="${'$'}(ip -4 route show dev wdtt0 scope link 2>/dev/null | awk '{print ${'$'}1; exit}')"
    [ -n "${'$'}WDTT_SUBNET" ] || WDTT_SUBNET="10.66.66.0/24"
    WDTT_IFACE="wdtt0"
    WDTT_TABLE="100"
    WDTT_WG_IFACE="wg-wdtt-exit"
    WDTT_WG_OWNER_FILE="/etc/wdtt-plus/wg-exit/owner"
    WDTT_WG_CONFIG_OWNER_FILE="/etc/wdtt-plus/wg-exit/config-owner"
    WDTT_TUN_TABLE="110"
    WDTT_TUN_PRIORITY="90"
    WDTT_TUN_CONFIG_FILE="/etc/wdtt-plus/tun-exit/interface"
    WDTT_TUN_OWNER_FILE="/etc/wdtt-plus/tun-exit/owner"
    install -d -m 0700 /etc/wdtt /etc/wdtt/outbound /etc/wdtt-plus /etc/wdtt-plus/wg-exit /etc/wdtt-plus/tun-exit
    wdtt_ext_iface() {
      ip -o route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<=NF;i++) if (${'$'}i=="dev") {print ${'$'}(i+1); exit}}'
    }
    wdtt_test_source() {
      ip -4 -o addr show dev "${'$'}WDTT_IFACE" scope global 2>/dev/null | awk '{split(${'$'}4, value, "/"); print value[1]; exit}'
    }
    wdtt_install_pkg() {
      if command -v apt-get >/dev/null 2>&1; then
        apt-get update -y >/dev/null 2>&1 || true
        DEBIAN_FRONTEND=noninteractive apt-get install -y "${'$'}@" >/dev/null
      elif command -v dnf >/dev/null 2>&1; then
        dnf install -y "${'$'}@" >/dev/null
      elif command -v yum >/dev/null 2>&1; then
        yum install -y "${'$'}@" >/dev/null
      elif command -v zypper >/dev/null 2>&1; then
        zypper --non-interactive install -y "${'$'}@" >/dev/null
      elif command -v apk >/dev/null 2>&1; then
        apk add --no-cache "${'$'}@" >/dev/null
      elif command -v pacman >/dev/null 2>&1; then
        pacman -Sy --noconfirm --needed "${'$'}@" >/dev/null
      else
        return 1
      fi
    }
    wdtt_install_redsocks_tools() {
      if command -v apt-get >/dev/null 2>&1; then
        wdtt_install_pkg redsocks curl iptables psmisc iproute2 coreutils
      elif command -v dnf >/dev/null 2>&1; then
        wdtt_install_pkg redsocks curl iptables psmisc iproute coreutils
      elif command -v yum >/dev/null 2>&1; then
        wdtt_install_pkg redsocks curl iptables psmisc iproute coreutils
      elif command -v zypper >/dev/null 2>&1; then
        wdtt_install_pkg redsocks curl iptables psmisc iproute2 coreutils
      elif command -v apk >/dev/null 2>&1; then
        wdtt_install_pkg redsocks curl iptables psmisc iproute2 coreutils
      elif command -v pacman >/dev/null 2>&1; then
        wdtt_install_pkg redsocks curl iptables psmisc iproute2 coreutils
      else
        return 1
      fi
    }
    wdtt_install_wireguard_tools() {
      if command -v apt-get >/dev/null 2>&1; then
        wdtt_install_pkg wireguard-tools curl ca-certificates iptables iproute2
      elif command -v dnf >/dev/null 2>&1; then
        wdtt_install_pkg wireguard-tools curl ca-certificates iptables iproute
      elif command -v yum >/dev/null 2>&1; then
        wdtt_install_pkg wireguard-tools curl ca-certificates iptables iproute
      elif command -v zypper >/dev/null 2>&1; then
        wdtt_install_pkg wireguard-tools curl ca-certificates iptables iproute2
      elif command -v apk >/dev/null 2>&1; then
        wdtt_install_pkg wireguard-tools curl ca-certificates iptables iproute2
      elif command -v pacman >/dev/null 2>&1; then
        wdtt_install_pkg wireguard-tools curl ca-certificates iptables iproute2
      else
        return 1
      fi
    }
    wdtt_clear_proxy_out() {
      if command -v iptables >/dev/null 2>&1; then
        while iptables -t nat -D PREROUTING -i "${'$'}WDTT_IFACE" -p tcp -j WDTT_PROXY_OUT 2>/dev/null; do :; done
        while iptables -D INPUT -i "${'$'}WDTT_IFACE" -s "${'$'}WDTT_SUBNET" -p tcp --dport 12345 -m comment --comment WDTT_PROXY_OUT -j ACCEPT 2>/dev/null; do :; done
        iptables -t nat -F WDTT_PROXY_OUT 2>/dev/null || true
        iptables -t nat -X WDTT_PROXY_OUT 2>/dev/null || true
      fi
      systemctl disable --now wdtt-redsocks 2>/dev/null || systemctl stop wdtt-redsocks 2>/dev/null || true
      wdtt_kill_redsocks_listener
      systemctl reset-failed wdtt-redsocks.service 2>/dev/null || true
    }
    wdtt_clear_wireguard_out() {
      systemctl disable --now wdtt-warp-watchdog.timer 2>/dev/null || true
      systemctl stop wdtt-warp-watchdog.service 2>/dev/null || true
      systemctl disable --now wdtt-wg-exit.service 2>/dev/null || true
      if command -v iptables >/dev/null 2>&1; then
        while iptables -D FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}WDTT_WG_IFACE" -s "${'$'}WDTT_SUBNET" -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
        while iptables -D FORWARD -i "${'$'}WDTT_WG_IFACE" -o "${'$'}WDTT_IFACE" -d "${'$'}WDTT_SUBNET" -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
        while iptables -t nat -D POSTROUTING -s "${'$'}WDTT_SUBNET" -o "${'$'}WDTT_WG_IFACE" -m comment --comment WDTT_EXIT -j MASQUERADE 2>/dev/null; do :; done
      fi
      while ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TABLE" priority 100 2>/dev/null; do :; done
      ip route flush table "${'$'}WDTT_TABLE" 2>/dev/null || true
      if ! wg-quick down "${'$'}WDTT_WG_IFACE" 2>/dev/null; then
        ip link delete "${'$'}WDTT_WG_IFACE" 2>/dev/null || true
      fi
      rm -f "${'$'}WDTT_WG_OWNER_FILE"
      systemctl reset-failed wdtt-wg-exit.service 2>/dev/null || true
    }
    wdtt_tun_is_owned() {
      [ "${'$'}(cat "${'$'}WDTT_TUN_OWNER_FILE" 2>/dev/null | head -n 1)" = WDTT_TUN_EXIT_V1 ]
    }
    wdtt_tun_reserved_state_present() {
      [ -e "${'$'}WDTT_TUN_OWNER_FILE" ] && return 0
      [ -e "${'$'}WDTT_TUN_CONFIG_FILE" ] && return 0
      [ -e /etc/systemd/system/wdtt-tun-exit.service ] && return 0
      [ -e /usr/local/lib/wdtt/tun-exit-route ] && return 0
      [ -e /usr/local/lib/wdtt/tun-exit-watch ] && return 0
      systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null && return 0
      ip rule show 2>/dev/null | grep -Eq "lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})" && return 0
      [ -n "${'$'}(ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null)" ] && return 0
      command -v iptables >/dev/null 2>&1 &&
        iptables -S FORWARD 2>/dev/null | grep -q -- '--comment WDTT_TUN_EXIT' && return 0
      return 1
    }
    wdtt_require_tun_cleanup_ownership() {
      ! wdtt_tun_reserved_state_present || wdtt_tun_is_owned
    }
    wdtt_clear_tun_out() {
      wdtt_require_tun_cleanup_ownership || return 1
      wdtt_tun_is_owned || return 0
      systemctl disable --now wdtt-tun-exit.service 2>/dev/null || systemctl stop wdtt-tun-exit.service 2>/dev/null || true
      if [ -x /usr/local/lib/wdtt/tun-exit-route ]; then
        /usr/local/lib/wdtt/tun-exit-route down >/dev/null 2>&1 || true
      else
        tun_iface="${'$'}(cat "${'$'}WDTT_TUN_CONFIG_FILE" 2>/dev/null | head -n 1)"
        while ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TUN_TABLE" priority "${'$'}WDTT_TUN_PRIORITY" 2>/dev/null; do :; done
        ip route flush table "${'$'}WDTT_TUN_TABLE" 2>/dev/null || true
        if command -v iptables >/dev/null 2>&1 && [ -n "${'$'}tun_iface" ]; then
          while iptables -D FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}tun_iface" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null; do :; done
          while iptables -D FORWARD -i "${'$'}tun_iface" -o "${'$'}WDTT_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null; do :; done
        fi
      fi
      if command -v iptables >/dev/null 2>&1; then
        while :; do
          tun_rule="${'$'}(iptables -S FORWARD 2>/dev/null | grep -- '--comment WDTT_TUN_EXIT' | head -n 1 || true)"
          [ -n "${'$'}tun_rule" ] || break
          set -- ${'$'}tun_rule
          [ "${'$'}{1:-}" = "-A" ] || break
          shift
          iptables -D "${'$'}@" 2>/dev/null || break
        done
      fi
      rm -f /run/wdtt-tun-exit.state
      systemctl reset-failed wdtt-tun-exit.service 2>/dev/null || true
    }
    wdtt_clear_external_out() {
      wdtt_require_tun_cleanup_ownership || { echo WDTT_ERROR=tun_exit_not_owned; exit 3; }
      wdtt_clear_proxy_out
      wdtt_clear_wireguard_out
      wdtt_clear_tun_out
    }
    wdtt_kill_redsocks_listener() {
      rm -f /run/wdtt-redsocks.pid 2>/dev/null || true
      if command -v fuser >/dev/null 2>&1; then
        fuser -k 12345/tcp >/dev/null 2>&1 || true
      elif command -v ss >/dev/null 2>&1; then
        ss -ltnp 2>/dev/null | awk '/127\\.0\\.0\\.1:12345|\\*:12345/ {print}' | sed -n 's/.*pid=\\([0-9][0-9]*\\).*/\\1/p' | while read -r pid; do
          [ -n "${'$'}pid" ] && kill "${'$'}pid" 2>/dev/null || true
        done
      fi
      if command -v ss >/dev/null 2>&1 && ss -ltnp 2>/dev/null | grep -q ':12345'; then
        pkill -x redsocks 2>/dev/null || true
      fi
      systemctl reset-failed wdtt-redsocks 2>/dev/null || true
    }
    wdtt_proxy_reserved_returns() {
      chain="${'$'}1"
      proxy_ip="${'$'}2"
      for net in 0.0.0.0/8 10.0.0.0/8 127.0.0.0/8 169.254.0.0/16 172.16.0.0/12 192.168.0.0/16 224.0.0.0/4 240.0.0.0/4; do
        iptables -t nat -A "${'$'}chain" -d "${'$'}net" -j RETURN || return 1
      done
      if [ -n "${'$'}proxy_ip" ]; then
        iptables -t nat -A "${'$'}chain" -d "${'$'}proxy_ip" -j RETURN || return 1
      fi
    }
    wdtt_cleanup_proxy_test() {
      cleanup_test_source="${'$'}{WDTT_PROXY_TEST_SOURCE:-}"
      [ -n "${'$'}cleanup_test_source" ] && iptables -t nat -D OUTPUT -s "${'$'}cleanup_test_source" -p tcp -j WDTT_PROXY_TEST 2>/dev/null || true
      # Удаляем также правило старых версий, если предыдущая проверка была прервана.
      iptables -t nat -D OUTPUT -p tcp -m owner --uid-owner 0 -j WDTT_PROXY_TEST 2>/dev/null || true
      iptables -t nat -F WDTT_PROXY_TEST 2>/dev/null || true
      iptables -t nat -X WDTT_PROXY_TEST 2>/dev/null || true
      if [ -n "${'$'}cleanup_test_source" ]; then
        iptables -D INPUT -i lo -s "${'$'}cleanup_test_source" -d 127.0.0.1 -p tcp --dport 12345 -m comment --comment WDTT_PROXY_TEST -j ACCEPT 2>/dev/null || true
      fi
      WDTT_PROXY_TEST_SOURCE=""
    }
    ${outboundProbeFunctions().replace("\n", "\n    ")}
    ${externalProxyProbeFunctions().replace("\n", "\n    ")}
    wdtt_write_mode() {
      mode="${'$'}1"
      detail="${'$'}2"
      cat >/etc/wdtt/outbound.json <<EOF
    {
      "outboundMode": "${'$'}mode",
      "detail": "${'$'}detail",
      "wdttSubnet": "${'$'}WDTT_SUBNET",
      "interface": "${'$'}WDTT_IFACE",
      "routingTable": ${'$'}WDTT_TABLE,
      "updatedAt": "$(date -Is)"
    }
    EOF
      chmod 0600 /etc/wdtt/outbound.json
    }
""".trimIndent()

private fun outboundReadPrelude(): String = """
    set -e
    WDTT_IFACE="wdtt0"
    WDTT_TABLE="100"
    WDTT_WG_IFACE="wg-wdtt-exit"
    WDTT_WG_OWNER_FILE="/etc/wdtt-plus/wg-exit/owner"
    WDTT_WG_CONFIG_OWNER_FILE="/etc/wdtt-plus/wg-exit/config-owner"
    WDTT_TUN_TABLE="110"
    WDTT_TUN_PRIORITY="90"
    WDTT_TUN_CONFIG_FILE="/etc/wdtt-plus/tun-exit/interface"
    WDTT_TUN_OWNER_FILE="/etc/wdtt-plus/tun-exit/owner"
""".trimIndent()

internal fun outboundStatusScript(): String = shellScript(
    outboundReadPrelude(),
    outboundProbeFunctions(),
    """
    WDTT_SUBNET="${'$'}(ip -4 route show dev wdtt0 scope link 2>/dev/null | awk '{print ${'$'}1; exit}')"
    [ -n "${'$'}WDTT_SUBNET" ] || WDTT_SUBNET="10.66.66.0/24"
    wdtt_test_source() {
      ip -4 -o addr show dev "${'$'}WDTT_IFACE" scope global 2>/dev/null | awk '{split(${'$'}4, value, "/"); print value[1]; exit}'
    }
    MODE="direct"
    if [ -f /etc/wdtt/outbound.json ]; then
      MODE="${'$'}(grep -o '"outboundMode"[[:space:]]*:[[:space:]]*"[^"]*"' /etc/wdtt/outbound.json | sed 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"//;s/".*//' | head -1)"
      [ -n "${'$'}MODE" ] || MODE="direct"
    fi
    case "${'$'}MODE" in
      direct) MODE_LABEL="прямой выход";;
      external_proxy) MODE_LABEL="внешний TCP-прокси";;
      tun_interface) MODE_LABEL="существующий TUN-интерфейс";;
      warp_free) MODE_LABEL="бесплатный WARP";;
      imported_wg) MODE_LABEL="VPN/WireGuard-файл";;
      wireguard_vps) MODE_LABEL="выход через другой сервер";;
      *) MODE_LABEL="${'$'}MODE";;
    esac
    SERVER_IP="${'$'}(curl -4fsS --max-time 8 https://api.ipify.org 2>/dev/null || echo 'не удалось определить')"
    echo "Текущий выход TARVIS: ${'$'}MODE_LABEL"
    echo "Подсеть клиентов TARVIS: ${'$'}WDTT_SUBNET"
    echo "Интерфейс клиентов: ${'$'}WDTT_IFACE"
    echo "Внешний IP самого сервера: ${'$'}SERVER_IP"
    case "${'$'}MODE" in
      direct)
        echo "Проверочный выход TARVIS: ${'$'}SERVER_IP (прямой выход)"
        ;;
      warp_free|imported_wg|wireguard_vps|tun_interface)
        TEST_SOURCE="${'$'}(wdtt_test_source)"
        STATUS_EXIT_IFACE=wg-wdtt-exit
        [ "${'$'}MODE" != tun_interface ] || STATUS_EXIT_IFACE="${'$'}(cat "${'$'}WDTT_TUN_CONFIG_FILE" 2>/dev/null | head -n 1)"
        WDTT_EXIT_IP=""
        [ -n "${'$'}TEST_SOURCE" ] && WDTT_EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}TEST_SOURCE" "${'$'}STATUS_EXIT_IFACE" || true)"
        if [ -n "${'$'}WDTT_EXIT_IP" ]; then
          echo "Проверочный выход TARVIS: ${'$'}WDTT_EXIT_IP"
        else
          if [ "${'$'}MODE" = "tun_interface" ]; then
            TUN_STATUS_IFACE="${'$'}(cat "${'$'}WDTT_TUN_CONFIG_FILE" 2>/dev/null | head -n 1)"
            echo "Проверочный выход TARVIS: не удалось проверить через TUN-интерфейс ${'$'}{TUN_STATUS_IFACE:-не указан}"
          else
            echo "Проверочный выход TARVIS: не удалось проверить через ${'$'}WDTT_WG_IFACE"
          fi
        fi
        if [ "${'$'}MODE" = "warp_free" ]; then
          WARP_TRACE=""
          [ -n "${'$'}TEST_SOURCE" ] && WARP_TRACE="${'$'}(wdtt_routed_https "${'$'}TEST_SOURCE" "wg-wdtt-exit" https://www.cloudflare.com/cdn-cgi/trace || true)"
          WARP_STATE="${'$'}(printf '%s\n' "${'$'}WARP_TRACE" | sed -n 's/^warp=//p' | head -n 1)"
          echo "Cloudflare WARP: ${'$'}{WARP_STATE:-проверка не пройдена}"
          echo "Автопроверка WARP: ${'$'}(systemctl is-active wdtt-warp-watchdog.timer 2>/dev/null || echo не запущена)"
          echo "wgcf: ${'$'}(cat /etc/wdtt-plus/warp/wgcf-version 2>/dev/null || echo версия неизвестна)"
          WARP_SELECTED_MTU="${'$'}(sed -n 's/^WARP_MTU=//p' /etc/wdtt-plus/warp/selected.env 2>/dev/null | head -n 1)"
          WARP_SELECTED_ENDPOINT="${'$'}(sed -n 's/^WARP_ENDPOINT=//p' /etc/wdtt-plus/warp/selected.env 2>/dev/null | head -n 1)"
          if [ -n "${'$'}WARP_SELECTED_MTU" ] || [ -n "${'$'}WARP_SELECTED_ENDPOINT" ]; then
            echo "Подбор WARP: MTU ${'$'}{WARP_SELECTED_MTU:-неизвестно}, endpoint ${'$'}{WARP_SELECTED_ENDPOINT:-неизвестен}"
          fi
        fi
        ;;
      external_proxy)
        echo "Проверочный выход TARVIS: через внешний TCP-прокси; точный IP смотрите при проверке/диагностике прокси"
        ;;
      *)
        echo "Проверочный выход TARVIS: режим не распознан"
        ;;
    esac
    if systemctl is-active wdtt-3proxy >/dev/null 2>&1; then echo "Прокси на этом VPS: служба запущена"; else echo "Прокси на этом VPS: служба остановлена"; fi
    if systemctl is-enabled wdtt-3proxy >/dev/null 2>&1; then echo "Автозапуск прокси на этом VPS: включён"; else echo "Автозапуск прокси на этом VPS: выключен"; fi
    if systemctl is-active wdtt-redsocks >/dev/null 2>&1; then echo "Служба внешнего TCP-прокси для TARVIS: запущена"; else echo "Служба внешнего TCP-прокси для TARVIS: остановлена"; fi
    if systemctl is-enabled wdtt-redsocks >/dev/null 2>&1; then echo "Автозапуск внешнего TCP-прокси: включён"; else echo "Автозапуск внешнего TCP-прокси: выключен"; fi
    if command -v iptables >/dev/null 2>&1 &&
       iptables -t nat -C PREROUTING -i "${'$'}WDTT_IFACE" -p tcp -j WDTT_PROXY_OUT 2>/dev/null; then
      echo "Маршрут обычного TCP-трафика TARVIS через внешний прокси: применён"
    else
      echo "Маршрут обычного TCP-трафика TARVIS через внешний прокси: отсутствует"
    fi
    if systemctl is-active wdtt-wg-exit.service >/dev/null 2>&1; then echo "Служба WireGuard-выхода: запущена"; else echo "Служба WireGuard-выхода: остановлена"; fi
    if systemctl is-enabled wdtt-wg-exit.service >/dev/null 2>&1; then echo "Автозапуск WireGuard-выхода: включён"; else echo "Автозапуск WireGuard-выхода: выключен"; fi
    if ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TABLE([[:space:]]|${'$'})|from [^ ]+ lookup wdtt-exit([[:space:]]|${'$'})"; then
      echo "Правило маршрутизации подсети TARVIS: применено"
    else
      echo "Правило маршрутизации подсети TARVIS: отсутствует"
    fi
    if ip route show table "${'$'}WDTT_TABLE" 2>/dev/null | grep -Eq "^default([[:space:]].*)? dev ${'$'}WDTT_WG_IFACE([[:space:]]|${'$'})"; then
      echo "Маршрут по умолчанию через WireGuard: применён"
    else
      echo "Маршрут по умолчанию через WireGuard: отсутствует"
    fi
    if command -v iptables >/dev/null 2>&1 &&
       iptables -t nat -S POSTROUTING 2>/dev/null |
         grep -q -- "-o ${'$'}WDTT_WG_IFACE .*--comment WDTT_EXIT .*MASQUERADE"; then
      echo "NAT WireGuard-выхода для подсети TARVIS: применён"
    else
      echo "NAT WireGuard-выхода для подсети TARVIS: отсутствует"
    fi
    if command -v wg >/dev/null 2>&1 && wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1; then
      echo "WireGuard ${'$'}WDTT_WG_IFACE:"
      wg show "${'$'}WDTT_WG_IFACE" | sed -E 's/(private key: ).*/\1(скрыт)/'
    else
      echo "WireGuard ${'$'}WDTT_WG_IFACE: не запущен"
    fi
    TUN_STATUS_IFACE="${'$'}(cat "${'$'}WDTT_TUN_CONFIG_FILE" 2>/dev/null | head -n 1)"
    echo "TUN-интерфейс выхода TARVIS: ${'$'}{TUN_STATUS_IFACE:-не настроен}"
    if [ -n "${'$'}TUN_STATUS_IFACE" ] && [ -d "/sys/class/net/${'$'}TUN_STATUS_IFACE" ]; then
      echo "Состояние TUN-интерфейса: ${'$'}(cat "/sys/class/net/${'$'}TUN_STATUS_IFACE/operstate" 2>/dev/null || echo неизвестно)"
    else
      echo "Состояние TUN-интерфейса: не найден"
    fi
    if systemctl is-active wdtt-tun-exit.service >/dev/null 2>&1; then echo "Служба TUN-выхода: запущена"; else echo "Служба TUN-выхода: остановлена"; fi
    if systemctl is-enabled wdtt-tun-exit.service >/dev/null 2>&1; then echo "Автозапуск TUN-выхода: включён"; else echo "Автозапуск TUN-выхода: выключен"; fi
    if [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = "1" ]; then echo "Пересылка IPv4-пакетов: включена"; else echo "Пересылка IPv4-пакетов: выключена"; fi
    if [ -n "${'$'}TUN_STATUS_IFACE" ] &&
       ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})"; then
      echo "Правило маршрутизации TARVIS через TUN: применено"
    else
      echo "Правило маршрутизации TARVIS через TUN: отсутствует"
    fi
    if [ -n "${'$'}TUN_STATUS_IFACE" ] &&
       ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null |
         grep -Eq "^default([[:space:]].*)? dev ${'$'}TUN_STATUS_IFACE([[:space:]]|${'$'})"; then
      echo "Маршрут по умолчанию через TUN: применён"
    else
      echo "Маршрут по умолчанию через TUN: отсутствует"
    fi
    if ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null | grep -Eq '^unreachable default([[:space:]]|${'$'})'; then
      echo "Аварийная блокировка прямого выхода: активна"
    else
      echo "Аварийная блокировка прямого выхода: не требуется"
    fi
    """
)

private suspend fun readOutboundStatus(target: OutboundSshTarget): String = withContext(Dispatchers.IO) {
    DeployManager.updateProgress(0.25f, "Подключаюсь к серверу и читаю текущий режим выхода...")
    val output = runSafeInspection(target, listOf("outbound-status"), 30_000L) { ssh ->
        DeployManager.updateProgress(0.70f, "Проверяю службы прокси и WireGuard...")
        ssh.exec(rootCommand(outboundStatusScript()), timeout = 30000L)
    }
    DeployManager.updateProgress(1f, "Статус выхода получен.")
    output
}

internal fun tunInterfaceCandidatesScript(): String = """
    set -e
    for iface_path in /sys/class/net/*; do
      [ -f "${'$'}iface_path/tun_flags" ] || continue
      iface="${'$'}{iface_path##*/}"
      case "${'$'}iface" in
        ''|[!A-Za-z0-9]*|*[!A-Za-z0-9_.:-]*|lo|wdtt0|wg-wdtt-exit) continue;;
      esac
      [ "${'$'}{#iface}" -le 15 ] || continue
      if ip -o link show dev "${'$'}iface" 2>/dev/null | grep -q '<[^>]*UP[,>]'; then
        state=1
      else
        state=0
      fi
      printf 'WDTT_TUN_CANDIDATE=%s|%s\n' "${'$'}iface" "${'$'}state"
    done | sort -u
""".trimIndent()

internal fun parseTunInterfaceCandidates(output: String): List<TunInterfaceCandidate> =
    output.lineSequence()
        .mapNotNull { line ->
            val value = line.removePrefix("WDTT_TUN_CANDIDATE=")
            if (value == line) return@mapNotNull null
            val name = value.substringBefore('|').trim()
            val state = value.substringAfter('|', "0").trim()
            if (tunInterfaceNameIssue(name) != null) return@mapNotNull null
            TunInterfaceCandidate(name = name, isUp = state == "1")
        }
        .distinctBy(TunInterfaceCandidate::name)
        .sortedWith(compareByDescending<TunInterfaceCandidate> { it.isUp }.thenBy { it.name })
        .take(32)
        .toList()

private suspend fun discoverTunInterfaces(target: OutboundSshTarget): List<TunInterfaceCandidate> =
    withContext(Dispatchers.IO) {
        val output = runSafeInspection(target, listOf("tun-candidates"), 30_000L) { ssh ->
            ssh.exec(rootCommand(tunInterfaceCandidatesScript()), timeout = 30000L)
        }
        parseTunInterfaceCandidates(output)
    }

private fun outboundProfileSaveScript(forms: OutboundProfileForms): String {
    val kindName = ProxyKind.entries.firstOrNull { it.name == forms.externalProxyKindName }?.name.orEmpty()
    fun port(value: String): String = value.filter(Char::isDigit).take(5)
    fun line(name: String, value: String): String = "$name=$value"
    fun b64Line(name: String, value: String): String = "$name=${encodeBase64Text(value)}"
    val profileLines = listOf(
        line("VERSION", "1"),
        line("LOCAL_PROXY_PORT", port(forms.localProxyPort)),
        b64Line("LOCAL_PROXY_LOGIN_B64", forms.localProxyLogin),
        b64Line("LOCAL_PROXY_PASSWORD_B64", forms.localProxyPassword),
        line("EXTERNAL_PROXY_KIND", kindName),
        b64Line("EXTERNAL_PROXY_HOST_B64", forms.externalProxyHost),
        line("EXTERNAL_PROXY_PORT", port(forms.externalProxyPort)),
        b64Line("EXTERNAL_PROXY_LOGIN_B64", forms.externalProxyLogin),
        b64Line("EXTERNAL_PROXY_PASSWORD_B64", forms.externalProxyPassword),
        b64Line("WG_VPS_HOST_B64", forms.wireGuardExitHost),
        line("WG_VPS_SSH_PORT", port(forms.wireGuardExitSshPort)),
        b64Line("WG_VPS_USER_B64", forms.wireGuardExitUser),
        // SSH-пароль второго VPS нужен только во время настройки. Не оставляем
        // root-доступ к нему на основном сервере.
        b64Line("WG_VPS_PASSWORD_B64", ""),
        line("WG_VPS_PORT", port(forms.wireGuardExitPort)),
        // DNS для клиентов задаётся в основных настройках TARVIS, а не в
        // policy-routed WireGuard-выходе.
        b64Line("WG_VPS_DNS_B64", ""),
        b64Line("IMPORTED_WG_CONFIG_B64", forms.importedWireGuardConfig),
        b64Line("TUN_INTERFACE_B64", forms.tunInterface)
    ).joinToString("\n")
    val profileScript = """
        PROFILE_FILE=/etc/wdtt/outbound-profile.env
        TMP_FILE="${'$'}PROFILE_FILE.tmp"
        cat >"${'$'}TMP_FILE" <<'WDTT_OUTBOUND_PROFILE'
    """.trimIndent() + "\n" + profileLines + "\n" + """
        WDTT_OUTBOUND_PROFILE
        printf 'UPDATED_AT=%s\n' "$(date -Is)" >>"${'$'}TMP_FILE"
        chmod 600 "${'$'}TMP_FILE"
        mv "${'$'}TMP_FILE" "${'$'}PROFILE_FILE"
        echo "Профиль полей выходного IP сохранён на сервере."
    """.trimIndent()
    return shellScript(outboundShellPrelude(), profileScript)
}

private suspend fun writeOutboundProfileToServer(
    context: Context,
    target: OutboundSshTarget,
    forms: OutboundProfileForms
): String = runRootScript(
    context = context,
    target = target,
    script = outboundProfileSaveScript(forms),
    timeout = 30000L
)

private suspend fun saveOutboundProfileMessage(
    context: Context,
    target: OutboundSshTarget,
    forms: OutboundProfileForms,
    successMessage: String
): String = runCatching {
    writeOutboundProfileToServer(context, target, forms)
}.fold(
    onSuccess = { successMessage },
    onFailure = {
        DeployManager.writeError("Outbound profile save failed: ${it.message}")
        "Режим включён, но профиль полей не сохранился на сервере: ${friendlyDeployError(it, "сохранение")}."
    }
)

internal fun outboundSnapshotScript(): String = shellScript(
    outboundReadPrelude(),
    """
    PROFILE_FILE=/etc/wdtt/outbound-profile.env
    wdtt_profile_value() {
      key="${'$'}1"
      [ -f "${'$'}PROFILE_FILE" ] || return 0
      grep -E "^${'$'}key=" "${'$'}PROFILE_FILE" 2>/dev/null | tail -n 1 | sed 's/^[^=]*=//'
    }
    wdtt_profile_has_key() {
      key="${'$'}1"
      [ -f "${'$'}PROFILE_FILE" ] && grep -q -E "^${'$'}key=" "${'$'}PROFILE_FILE" 2>/dev/null
    }
    wdtt_b64() {
      command -v base64 >/dev/null 2>&1 || return 0
      printf '%s' "${'$'}1" | base64 | tr -d '\n'
    }
    wdtt_file_b64() {
      file="${'$'}1"
      [ -f "${'$'}file" ] || return 0
      command -v base64 >/dev/null 2>&1 || return 0
      base64 "${'$'}file" 2>/dev/null | tr -d '\n'
    }
    wdtt_json_string() {
      file="${'$'}1"
      key="${'$'}2"
      [ -f "${'$'}file" ] || return 0
      grep -o "\"${'$'}key\"[[:space:]]*:[[:space:]]*\"[^\"]*\"" "${'$'}file" 2>/dev/null | sed "s/.*\"${'$'}key\"[[:space:]]*:[[:space:]]*\"//;s/\".*//" | head -n 1
    }
    wdtt_json_number() {
      file="${'$'}1"
      key="${'$'}2"
      [ -f "${'$'}file" ] || return 0
      grep -o "\"${'$'}key\"[[:space:]]*:[[:space:]]*[0-9][0-9]*" "${'$'}file" 2>/dev/null | sed "s/.*\"${'$'}key\"[[:space:]]*:[[:space:]]*//" | head -n 1
    }
    wdtt_redsocks_value() {
      key="${'$'}1"
      [ -f /etc/wdtt/redsocks.conf ] || return 0
      sed -n "s/^[[:space:]]*${'$'}key[[:space:]]*=[[:space:]]*//Ip" /etc/wdtt/redsocks.conf 2>/dev/null | head -n 1 | sed 's/[;[:space:]]*$//;s/^"//;s/"$//'
    }
    wdtt_3proxy_login() {
      [ -f /etc/wdtt/3proxy.cfg ] || return 0
      grep -E '^[[:space:]]*users[[:space:]]+' /etc/wdtt/3proxy.cfg 2>/dev/null | head -n 1 | sed -E 's/^[[:space:]]*users[[:space:]]+([^:]+):CL:.*/\1/'
    }
    wdtt_3proxy_password() {
      [ -f /etc/wdtt/3proxy.cfg ] || return 0
      grep -E '^[[:space:]]*users[[:space:]]+' /etc/wdtt/3proxy.cfg 2>/dev/null | head -n 1 | sed -E 's/^[[:space:]]*users[[:space:]]+[^:]+:CL:(.*)$/\1/'
    }
    wdtt_3proxy_port() {
      [ -f /etc/wdtt/3proxy.cfg ] || return 0
      grep -E '^[[:space:]]*socks[[:space:]].*-p[0-9]+' /etc/wdtt/3proxy.cfg 2>/dev/null | head -n 1 | sed -E 's/.*-p([0-9]+).*/\1/'
    }

    MODE="${'$'}(wdtt_json_string /etc/wdtt/outbound.json outboundMode)"
    [ -n "${'$'}MODE" ] || MODE="direct"
    DETAIL="${'$'}(wdtt_json_string /etc/wdtt/outbound.json detail)"
    UPDATED_AT="${'$'}(wdtt_json_string /etc/wdtt/outbound.json updatedAt)"
    HAS_PROFILE=0
    [ -f "${'$'}PROFILE_FILE" ] && HAS_PROFILE=1
    PROFILE_UPDATED_AT="${'$'}(wdtt_profile_value UPDATED_AT)"
    [ -n "${'$'}UPDATED_AT" ] || UPDATED_AT="${'$'}PROFILE_UPDATED_AT"

    LOCAL_PRESENT=0
    if [ -f /etc/wdtt/local-proxy.json ] || [ -f /etc/wdtt/3proxy.cfg ]; then
      LOCAL_PRESENT=1
    fi
    if command -v systemctl >/dev/null 2>&1 && systemctl is-active --quiet wdtt-3proxy 2>/dev/null; then
      LOCAL_SERVICE_ACTIVE=1
      LOCAL_PRESENT=1
    else
      LOCAL_SERVICE_ACTIVE=0
    fi
    if command -v systemctl >/dev/null 2>&1 && systemctl is-enabled --quiet wdtt-3proxy 2>/dev/null; then
      LOCAL_SERVICE_ENABLED=1
    else
      LOCAL_SERVICE_ENABLED=0
    fi
    if wdtt_profile_has_key LOCAL_PROXY_PORT; then
      LOCAL_PORT="${'$'}(wdtt_profile_value LOCAL_PROXY_PORT)"
    else
      LOCAL_PORT="${'$'}(wdtt_json_number /etc/wdtt/local-proxy.json socks5Port)"
      [ -n "${'$'}LOCAL_PORT" ] || LOCAL_PORT="${'$'}(wdtt_3proxy_port)"
    fi
    LOCAL_ACTIVE="${'$'}LOCAL_SERVICE_ACTIVE"
    case "${'$'}LOCAL_PORT" in
      ''|*[!0-9]*) LOCAL_ACTIVE=0;;
      *)
        if [ "${'$'}LOCAL_SERVICE_ACTIVE" = 1 ] &&
           command -v ss >/dev/null 2>&1 &&
           ! ss -ltn 2>/dev/null | awk '{print ${'$'}4}' | grep -Eq ":${'$'}LOCAL_PORT${'$'}"; then
          LOCAL_ACTIVE=0
        fi
        ;;
    esac
    if wdtt_profile_has_key LOCAL_PROXY_LOGIN_B64; then
      LOCAL_LOGIN_B64="${'$'}(wdtt_profile_value LOCAL_PROXY_LOGIN_B64)"
    else
      LOCAL_LOGIN="${'$'}(wdtt_json_string /etc/wdtt/local-proxy.json login)"
      [ -n "${'$'}LOCAL_LOGIN" ] || LOCAL_LOGIN="${'$'}(wdtt_3proxy_login)"
      LOCAL_LOGIN_B64="${'$'}(wdtt_b64 "${'$'}LOCAL_LOGIN")"
    fi
    if wdtt_profile_has_key LOCAL_PROXY_PASSWORD_B64; then
      LOCAL_PASSWORD_B64="${'$'}(wdtt_profile_value LOCAL_PROXY_PASSWORD_B64)"
    else
      LOCAL_PASSWORD="${'$'}(wdtt_json_string /etc/wdtt/local-proxy.json password)"
      [ -n "${'$'}LOCAL_PASSWORD" ] || LOCAL_PASSWORD="${'$'}(wdtt_3proxy_password)"
      LOCAL_PASSWORD_B64="${'$'}(wdtt_b64 "${'$'}LOCAL_PASSWORD")"
    fi

    DETAIL_KIND=""
    DETAIL_HOST=""
    DETAIL_PORT=""
    case "${'$'}DETAIL" in
      socks5://*|http://*)
        DETAIL_KIND="${'$'}{DETAIL%%://*}"
        DETAIL_REST="${'$'}{DETAIL#*://}"
        DETAIL_HOST="${'$'}{DETAIL_REST%:*}"
        DETAIL_PORT="${'$'}{DETAIL_REST##*:}"
        ;;
    esac
    REDSOCKS_TYPE="${'$'}(wdtt_redsocks_value type)"
    REDSOCKS_KIND=""
    case "${'$'}REDSOCKS_TYPE" in
      socks5) REDSOCKS_KIND="Socks5";;
      http|http-connect) REDSOCKS_KIND="Http";;
    esac
    if wdtt_profile_has_key EXTERNAL_PROXY_KIND; then
      EXTERNAL_KIND="${'$'}(wdtt_profile_value EXTERNAL_PROXY_KIND)"
    else
      case "${'$'}DETAIL_KIND" in
        socks5) EXTERNAL_KIND="Socks5";;
        http) EXTERNAL_KIND="Http";;
        *) EXTERNAL_KIND="${'$'}REDSOCKS_KIND";;
      esac
    fi
    EXTERNAL_PROXY_PROFILE_SAVED=0
    if wdtt_profile_has_key EXTERNAL_PROXY_HOST_B64; then
      EXTERNAL_HOST_B64="${'$'}(wdtt_profile_value EXTERNAL_PROXY_HOST_B64)"
      [ -n "${'$'}EXTERNAL_HOST_B64" ] && EXTERNAL_PROXY_PROFILE_SAVED=1
    else
      EXTERNAL_HOST="${'$'}DETAIL_HOST"
      [ -n "${'$'}EXTERNAL_HOST" ] || EXTERNAL_HOST="${'$'}(wdtt_redsocks_value ip)"
      EXTERNAL_HOST_B64="${'$'}(wdtt_b64 "${'$'}EXTERNAL_HOST")"
    fi
    if wdtt_profile_has_key EXTERNAL_PROXY_PORT; then
      EXTERNAL_PORT="${'$'}(wdtt_profile_value EXTERNAL_PROXY_PORT)"
    else
      EXTERNAL_PORT="${'$'}DETAIL_PORT"
      [ -n "${'$'}EXTERNAL_PORT" ] || EXTERNAL_PORT="${'$'}(wdtt_redsocks_value port)"
    fi
    if wdtt_profile_has_key EXTERNAL_PROXY_LOGIN_B64; then
      EXTERNAL_LOGIN_B64="${'$'}(wdtt_profile_value EXTERNAL_PROXY_LOGIN_B64)"
    else
      EXTERNAL_LOGIN_B64="${'$'}(wdtt_b64 "$(wdtt_redsocks_value login)")"
    fi
    if wdtt_profile_has_key EXTERNAL_PROXY_PASSWORD_B64; then
      EXTERNAL_PASSWORD_B64="${'$'}(wdtt_profile_value EXTERNAL_PROXY_PASSWORD_B64)"
    else
      EXTERNAL_PASSWORD_B64="${'$'}(wdtt_b64 "$(wdtt_redsocks_value password)")"
    fi
    EXTERNAL_PRESENT=0
    if [ -f /etc/wdtt/redsocks.conf ]; then
      EXTERNAL_PRESENT=1
    fi
    if command -v systemctl >/dev/null 2>&1 && systemctl is-active --quiet wdtt-redsocks 2>/dev/null; then
      EXTERNAL_SERVICE_ACTIVE=1
      EXTERNAL_PRESENT=1
      if command -v ss >/dev/null 2>&1 &&
         ! ss -ltn 2>/dev/null | awk '{print ${'$'}4}' | grep -Eq ':12345${'$'}'; then
        EXTERNAL_SERVICE_ACTIVE=0
      fi
    else
      EXTERNAL_SERVICE_ACTIVE=0
    fi
    if command -v systemctl >/dev/null 2>&1 && systemctl is-enabled --quiet wdtt-redsocks 2>/dev/null; then
      EXTERNAL_SERVICE_ENABLED=1
    else
      EXTERNAL_SERVICE_ENABLED=0
    fi
    EXTERNAL_ROUTE_ACTIVE=0
    if command -v iptables >/dev/null 2>&1 &&
       iptables -t nat -C PREROUTING -i "${'$'}WDTT_IFACE" -p tcp -j WDTT_PROXY_OUT 2>/dev/null &&
       iptables -t nat -S WDTT_PROXY_OUT 2>/dev/null | grep -q -- '--to-ports 12345'; then
      EXTERNAL_ROUTE_ACTIVE=1
    fi
    EXTERNAL_ACTIVE=0
    if [ "${'$'}EXTERNAL_SERVICE_ACTIVE" = 1 ] && [ "${'$'}EXTERNAL_ROUTE_ACTIVE" = 1 ]; then
      EXTERNAL_ACTIVE=1
    fi

    WG_CONF=""
    [ -f /etc/wireguard/wg-wdtt-exit.conf ] && WG_CONF=/etc/wireguard/wg-wdtt-exit.conf
    [ -z "${'$'}WG_CONF" ] && [ -f /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf ] && WG_CONF=/etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
    WG_PRESENT=0
    [ -n "${'$'}WG_CONF" ] && WG_PRESENT=1
    if command -v wg >/dev/null 2>&1 && wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1; then
      WG_INTERFACE_ACTIVE=1
      WG_PRESENT=1
    else
      WG_INTERFACE_ACTIVE=0
    fi
    if command -v systemctl >/dev/null 2>&1 &&
       systemctl is-active --quiet wdtt-wg-exit.service 2>/dev/null; then
      WG_SERVICE_ACTIVE=1
    else
      WG_SERVICE_ACTIVE=0
    fi
    if command -v systemctl >/dev/null 2>&1 &&
       systemctl is-enabled --quiet wdtt-wg-exit.service 2>/dev/null; then
      WG_SERVICE_ENABLED=1
    else
      WG_SERVICE_ENABLED=0
    fi
    WG_POLICY_RULE_ACTIVE=0
    ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TABLE([[:space:]]|${'$'})|from [^ ]+ lookup wdtt-exit([[:space:]]|${'$'})" &&
      WG_POLICY_RULE_ACTIVE=1
    WG_DEFAULT_ROUTE_ACTIVE=0
    ip route show table "${'$'}WDTT_TABLE" 2>/dev/null | grep -Eq "^default([[:space:]].*)? dev ${'$'}WDTT_WG_IFACE([[:space:]]|${'$'})" &&
      WG_DEFAULT_ROUTE_ACTIVE=1
    WG_NAT_ACTIVE=0
    if command -v iptables >/dev/null 2>&1 &&
       iptables -t nat -S POSTROUTING 2>/dev/null |
         grep -q -- "-o ${'$'}WDTT_WG_IFACE .*--comment WDTT_EXIT .*MASQUERADE"; then
      WG_NAT_ACTIVE=1
    fi
    WG_ACTIVE=0
    if [ "${'$'}WG_INTERFACE_ACTIVE" = 1 ] &&
       [ "${'$'}WG_POLICY_RULE_ACTIVE" = 1 ] &&
       [ "${'$'}WG_DEFAULT_ROUTE_ACTIVE" = 1 ] &&
       [ "${'$'}WG_NAT_ACTIVE" = 1 ]; then
      WG_ACTIVE=1
    fi
    WG_OWNER_MODE="${'$'}(cat "${'$'}WDTT_WG_OWNER_FILE" 2>/dev/null | head -n 1)"
    case "${'$'}WG_OWNER_MODE" in
      wireguard_vps|warp_free|imported_wg) ;;
      *) WG_OWNER_MODE="";;
    esac
    WG_CONFIG_OWNER_MODE="${'$'}(cat "${'$'}WDTT_WG_CONFIG_OWNER_FILE" 2>/dev/null | head -n 1)"
    case "${'$'}WG_CONFIG_OWNER_MODE" in
      wireguard_vps|warp_free|imported_wg) ;;
      *) WG_CONFIG_OWNER_MODE="";;
    esac
    WG_ENDPOINT=""
    WG_DNS=""
    WG_MTU=""
    if [ -n "${'$'}WG_CONF" ]; then
      WG_ENDPOINT="${'$'}(sed -n 's/^[[:space:]]*Endpoint[[:space:]]*=[[:space:]]*//Ip' "${'$'}WG_CONF" 2>/dev/null | head -n 1 | tr -d ' ')"
      WG_DNS="${'$'}(sed -n 's/^[[:space:]]*DNS[[:space:]]*=[[:space:]]*//Ip' "${'$'}WG_CONF" 2>/dev/null | head -n 1 | tr -d ' ')"
      WG_MTU="${'$'}(sed -n 's/^[[:space:]]*MTU[[:space:]]*=[[:space:]]*//Ip' "${'$'}WG_CONF" 2>/dev/null | head -n 1 | tr -d ' ')"
    fi
    WG_ENDPOINT_HOST=""
    WG_ENDPOINT_PORT=""
    if [ -n "${'$'}WG_ENDPOINT" ]; then
      WG_ENDPOINT_HOST="${'$'}{WG_ENDPOINT%:*}"
      WG_ENDPOINT_PORT="${'$'}{WG_ENDPOINT##*:}"
      WG_ENDPOINT_HOST="${'$'}{WG_ENDPOINT_HOST#[}"
      WG_ENDPOINT_HOST="${'$'}{WG_ENDPOINT_HOST%]}"
    fi
    if wdtt_profile_has_key WG_VPS_HOST_B64; then
      WG_VPS_HOST_B64="${'$'}(wdtt_profile_value WG_VPS_HOST_B64)"
    elif [ "${'$'}MODE" = "wireguard_vps" ]; then
      WG_VPS_HOST_B64="${'$'}(wdtt_b64 "${'$'}WG_ENDPOINT_HOST")"
    else
      WG_VPS_HOST_B64=""
    fi
    WG_VPS_SSH_PORT="${'$'}(wdtt_profile_value WG_VPS_SSH_PORT)"
    WG_VPS_USER_B64="${'$'}(wdtt_profile_value WG_VPS_USER_B64)"
    WG_VPS_PASSWORD_B64="${'$'}(wdtt_profile_value WG_VPS_PASSWORD_B64)"
    if wdtt_profile_has_key WG_VPS_PORT; then
      WG_VPS_PORT="${'$'}(wdtt_profile_value WG_VPS_PORT)"
    elif [ "${'$'}MODE" = "wireguard_vps" ]; then
      WG_VPS_PORT="${'$'}WG_ENDPOINT_PORT"
    else
      WG_VPS_PORT=""
    fi
    if wdtt_profile_has_key WG_VPS_DNS_B64; then
      WG_VPS_DNS_B64="${'$'}(wdtt_profile_value WG_VPS_DNS_B64)"
    elif [ "${'$'}MODE" = "wireguard_vps" ]; then
      WG_VPS_DNS_B64="${'$'}(wdtt_b64 "${'$'}WG_DNS")"
    else
      WG_VPS_DNS_B64=""
    fi
    if [ -n "${'$'}WG_VPS_HOST_B64" ]; then
      WG_PRESENT=1
    fi
    IMPORTED_WG_CONFIG_B64="${'$'}(wdtt_profile_value IMPORTED_WG_CONFIG_B64)"
    if [ "${'$'}MODE" = "imported_wg" ] && ! wdtt_profile_has_key IMPORTED_WG_CONFIG_B64 && [ -n "${'$'}WG_CONF" ]; then
      IMPORTED_WG_CONFIG_B64="${'$'}(wdtt_file_b64 "${'$'}WG_CONF")"
    fi
    [ -n "${'$'}IMPORTED_WG_CONFIG_B64" ] && WG_PRESENT=1
    WARP_PRESENT=0
    if [ -d /etc/wdtt-plus/warp ] ||
       [ -f /usr/local/bin/wgcf ] ||
       [ -f /usr/local/lib/wdtt/warp-watchdog ] ||
       [ -f /etc/systemd/system/wdtt-warp-watchdog.service ] ||
       [ -f /etc/systemd/system/wdtt-warp-watchdog.timer ]; then
      WARP_PRESENT=1
    fi
    WG_MATCHES_WARP=0
    if [ -n "${'$'}WG_CONF" ] &&
       [ -f /etc/wdtt-plus/warp/wgcf-profile.conf ] &&
       cmp -s "${'$'}WG_CONF" /etc/wdtt-plus/warp/wgcf-profile.conf; then
      WG_MATCHES_WARP=1
    fi

    TUN_CONFIG_INTERFACE="${'$'}(cat "${'$'}WDTT_TUN_CONFIG_FILE" 2>/dev/null | head -n 1)"
    TUN_INTERFACE="${'$'}TUN_CONFIG_INTERFACE"
    TUN_PROFILE_SAVED=0
    if wdtt_profile_has_key TUN_INTERFACE_B64; then
      TUN_INTERFACE_B64="${'$'}(wdtt_profile_value TUN_INTERFACE_B64)"
      [ -n "${'$'}TUN_INTERFACE_B64" ] && TUN_PROFILE_SAVED=1
      if [ -z "${'$'}TUN_INTERFACE" ] && [ -n "${'$'}TUN_INTERFACE_B64" ] && command -v base64 >/dev/null 2>&1; then
        TUN_INTERFACE="${'$'}(printf '%s' "${'$'}TUN_INTERFACE_B64" | base64 -d 2>/dev/null || true)"
      fi
    else
      TUN_INTERFACE_B64="${'$'}(wdtt_b64 "${'$'}TUN_INTERFACE")"
    fi
    TUN_OWNED=0
    [ "${'$'}(cat "${'$'}WDTT_TUN_OWNER_FILE" 2>/dev/null | head -n 1)" = WDTT_TUN_EXIT_V1 ] && TUN_OWNED=1
    TUN_PRESENT=0
    # Сохранённое поле имени нужно лишь для повторного включения. Оно не
    # означает, что TARVIS уже настроил маршрутизацию через внешний TUN.
    if [ "${'$'}TUN_OWNED" = 1 ]; then
      TUN_PRESENT=1
    fi
    TUN_INTERFACE_ACTIVE=0
    if [ -n "${'$'}TUN_INTERFACE" ] && [ -d "/sys/class/net/${'$'}TUN_INTERFACE" ] &&
       ip -o link show dev "${'$'}TUN_INTERFACE" 2>/dev/null | grep -q '<[^>]*UP[,>]'; then
      TUN_INTERFACE_ACTIVE=1
    fi
    if command -v systemctl >/dev/null 2>&1 && systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null; then
      TUN_SERVICE_ACTIVE=1
    else
      TUN_SERVICE_ACTIVE=0
    fi
    if command -v systemctl >/dev/null 2>&1 && systemctl is-enabled --quiet wdtt-tun-exit.service 2>/dev/null; then
      TUN_SERVICE_ENABLED=1
    else
      TUN_SERVICE_ENABLED=0
    fi
    TUN_POLICY_RULE_ACTIVE=0
    [ "${'$'}TUN_PRESENT" = 1 ] &&
      ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})" &&
      TUN_POLICY_RULE_ACTIVE=1
    TUN_DEFAULT_ROUTE_ACTIVE=0
    TUN_FAIL_CLOSED_ACTIVE=0
    if [ -n "${'$'}TUN_INTERFACE" ] &&
       ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null |
         grep -Eq "^default([[:space:]].*)? dev ${'$'}TUN_INTERFACE([[:space:]]|${'$'})"; then
      TUN_DEFAULT_ROUTE_ACTIVE=1
    fi
    ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null | grep -Eq '^unreachable default([[:space:]]|${'$'})' &&
      TUN_FAIL_CLOSED_ACTIVE=1
    TUN_FORWARD_RULES_ACTIVE=0
    if command -v iptables >/dev/null 2>&1 && [ -n "${'$'}TUN_INTERFACE" ] &&
       iptables -C FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}TUN_INTERFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null &&
       iptables -C FORWARD -i "${'$'}TUN_INTERFACE" -o "${'$'}WDTT_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null; then
      TUN_FORWARD_RULES_ACTIVE=1
    fi
    TUN_IP_FORWARD_ACTIVE=0
    [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = "1" ] && TUN_IP_FORWARD_ACTIVE=1

    printf 'WDTT_OUTBOUND_MODE=%s\n' "${'$'}MODE"
    printf 'WDTT_OUTBOUND_DETAIL_B64=%s\n' "$(wdtt_b64 "${'$'}DETAIL")"
    printf 'WDTT_OUTBOUND_UPDATED_AT=%s\n' "${'$'}UPDATED_AT"
    printf 'WDTT_HAS_PROFILE=%s\n' "${'$'}HAS_PROFILE"
    printf 'WDTT_LOCAL_PROXY_PRESENT=%s\n' "${'$'}LOCAL_PRESENT"
    printf 'WDTT_LOCAL_PROXY_ACTIVE=%s\n' "${'$'}LOCAL_ACTIVE"
    printf 'WDTT_LOCAL_PROXY_SERVICE_ENABLED=%s\n' "${'$'}LOCAL_SERVICE_ENABLED"
    printf 'WDTT_LOCAL_PROXY_PORT=%s\n' "${'$'}LOCAL_PORT"
    printf 'WDTT_LOCAL_PROXY_LOGIN_B64=%s\n' "${'$'}LOCAL_LOGIN_B64"
    printf 'WDTT_LOCAL_PROXY_PASSWORD_B64=%s\n' "${'$'}LOCAL_PASSWORD_B64"
    printf 'WDTT_EXTERNAL_PROXY_PRESENT=%s\n' "${'$'}EXTERNAL_PRESENT"
    printf 'WDTT_EXTERNAL_PROXY_ACTIVE=%s\n' "${'$'}EXTERNAL_ACTIVE"
    printf 'WDTT_EXTERNAL_PROXY_SERVICE_ACTIVE=%s\n' "${'$'}EXTERNAL_SERVICE_ACTIVE"
    printf 'WDTT_EXTERNAL_PROXY_SERVICE_ENABLED=%s\n' "${'$'}EXTERNAL_SERVICE_ENABLED"
    printf 'WDTT_EXTERNAL_PROXY_ROUTE_ACTIVE=%s\n' "${'$'}EXTERNAL_ROUTE_ACTIVE"
    printf 'WDTT_EXTERNAL_PROXY_KIND_NAME=%s\n' "${'$'}EXTERNAL_KIND"
    printf 'WDTT_EXTERNAL_PROXY_HOST_B64=%s\n' "${'$'}EXTERNAL_HOST_B64"
    printf 'WDTT_EXTERNAL_PROXY_PORT=%s\n' "${'$'}EXTERNAL_PORT"
    printf 'WDTT_EXTERNAL_PROXY_LOGIN_B64=%s\n' "${'$'}EXTERNAL_LOGIN_B64"
    printf 'WDTT_EXTERNAL_PROXY_PASSWORD_B64=%s\n' "${'$'}EXTERNAL_PASSWORD_B64"
    printf 'WDTT_EXTERNAL_PROXY_PROFILE_SAVED=%s\n' "${'$'}EXTERNAL_PROXY_PROFILE_SAVED"
    printf 'WDTT_WG_PRESENT=%s\n' "${'$'}WG_PRESENT"
    printf 'WDTT_WG_ACTIVE=%s\n' "${'$'}WG_ACTIVE"
    printf 'WDTT_WG_INTERFACE_ACTIVE=%s\n' "${'$'}WG_INTERFACE_ACTIVE"
    printf 'WDTT_WG_SERVICE_ACTIVE=%s\n' "${'$'}WG_SERVICE_ACTIVE"
    printf 'WDTT_WG_SERVICE_ENABLED=%s\n' "${'$'}WG_SERVICE_ENABLED"
    printf 'WDTT_WG_POLICY_RULE_ACTIVE=%s\n' "${'$'}WG_POLICY_RULE_ACTIVE"
    printf 'WDTT_WG_DEFAULT_ROUTE_ACTIVE=%s\n' "${'$'}WG_DEFAULT_ROUTE_ACTIVE"
    printf 'WDTT_WG_NAT_ACTIVE=%s\n' "${'$'}WG_NAT_ACTIVE"
    printf 'WDTT_WG_OWNER_MODE=%s\n' "${'$'}WG_OWNER_MODE"
    printf 'WDTT_WG_CONFIG_OWNER_MODE=%s\n' "${'$'}WG_CONFIG_OWNER_MODE"
    printf 'WDTT_WG_MATCHES_WARP=%s\n' "${'$'}WG_MATCHES_WARP"
    printf 'WDTT_WG_VPS_HOST_B64=%s\n' "${'$'}WG_VPS_HOST_B64"
    printf 'WDTT_WG_VPS_SSH_PORT=%s\n' "${'$'}WG_VPS_SSH_PORT"
    printf 'WDTT_WG_VPS_USER_B64=%s\n' "${'$'}WG_VPS_USER_B64"
    printf 'WDTT_WG_VPS_PASSWORD_B64=%s\n' "${'$'}WG_VPS_PASSWORD_B64"
    printf 'WDTT_WG_VPS_PORT=%s\n' "${'$'}WG_VPS_PORT"
    printf 'WDTT_WG_VPS_DNS_B64=%s\n' "${'$'}WG_VPS_DNS_B64"
    printf 'WDTT_WARP_PRESENT=%s\n' "${'$'}WARP_PRESENT"
    printf 'WDTT_WARP_MTU=%s\n' "${'$'}WG_MTU"
    printf 'WDTT_IMPORTED_WG_CONFIG_B64=%s\n' "${'$'}IMPORTED_WG_CONFIG_B64"
    printf 'WDTT_TUN_INTERFACE_B64=%s\n' "${'$'}TUN_INTERFACE_B64"
    printf 'WDTT_TUN_PROFILE_SAVED=%s\n' "${'$'}TUN_PROFILE_SAVED"
    printf 'WDTT_TUN_PRESENT=%s\n' "${'$'}TUN_PRESENT"
    printf 'WDTT_TUN_INTERFACE_ACTIVE=%s\n' "${'$'}TUN_INTERFACE_ACTIVE"
    printf 'WDTT_TUN_SERVICE_ACTIVE=%s\n' "${'$'}TUN_SERVICE_ACTIVE"
    printf 'WDTT_TUN_SERVICE_ENABLED=%s\n' "${'$'}TUN_SERVICE_ENABLED"
    printf 'WDTT_TUN_POLICY_RULE_ACTIVE=%s\n' "${'$'}TUN_POLICY_RULE_ACTIVE"
    printf 'WDTT_TUN_DEFAULT_ROUTE_ACTIVE=%s\n' "${'$'}TUN_DEFAULT_ROUTE_ACTIVE"
    printf 'WDTT_TUN_FAIL_CLOSED_ACTIVE=%s\n' "${'$'}TUN_FAIL_CLOSED_ACTIVE"
    printf 'WDTT_TUN_FORWARD_RULES_ACTIVE=%s\n' "${'$'}TUN_FORWARD_RULES_ACTIVE"
    printf 'WDTT_TUN_IP_FORWARD_ACTIVE=%s\n' "${'$'}TUN_IP_FORWARD_ACTIVE"
    """
)

private suspend fun readOutboundServerSnapshot(
    context: Context,
    target: OutboundSshTarget,
    reportProgress: Boolean = true,
): OutboundServerSnapshot {
    if (reportProgress) DeployManager.updateProgress(0.25f, "Подключаюсь к серверу и ищу профиль выходного IP...")
    val output = runRootScript(
        context = context,
        target = target,
        script = outboundSnapshotScript(),
        timeout = 30000L,
        safeReadOnly = true,
        relayOperation = listOf("outbound-snapshot"),
    )
    if (reportProgress) DeployManager.updateProgress(1f, "Настройки выходного IP прочитаны.")
    return parseOutboundServerSnapshot(output)
}

internal fun parseOutboundServerSnapshot(output: String): OutboundServerSnapshot {
    fun value(name: String): String = markerValue(output, name).orEmpty()
    fun decoded(name: String): String {
        val raw = value(name)
        if (raw.isBlank()) return ""
        return runCatching { decodeBase64Text(raw) }.getOrDefault("")
    }
    fun flag(name: String): Boolean = value(name) == "1"
    return OutboundServerSnapshot(
        mode = value("WDTT_OUTBOUND_MODE").ifBlank { "direct" },
        detail = decoded("WDTT_OUTBOUND_DETAIL_B64"),
        updatedAt = value("WDTT_OUTBOUND_UPDATED_AT"),
        hasProfile = flag("WDTT_HAS_PROFILE"),
        localProxyPresent = flag("WDTT_LOCAL_PROXY_PRESENT"),
        localProxyActive = flag("WDTT_LOCAL_PROXY_ACTIVE"),
        localProxyPort = value("WDTT_LOCAL_PROXY_PORT"),
        localProxyLogin = decoded("WDTT_LOCAL_PROXY_LOGIN_B64"),
        localProxyPassword = decoded("WDTT_LOCAL_PROXY_PASSWORD_B64"),
        externalProxyPresent = flag("WDTT_EXTERNAL_PROXY_PRESENT"),
        externalProxyActive = flag("WDTT_EXTERNAL_PROXY_ACTIVE"),
        externalProxyKindName = value("WDTT_EXTERNAL_PROXY_KIND_NAME").takeIf { name -> ProxyKind.entries.any { it.name == name } }.orEmpty(),
        externalProxyHost = decoded("WDTT_EXTERNAL_PROXY_HOST_B64"),
        externalProxyPort = value("WDTT_EXTERNAL_PROXY_PORT"),
        externalProxyLogin = decoded("WDTT_EXTERNAL_PROXY_LOGIN_B64"),
        externalProxyPassword = decoded("WDTT_EXTERNAL_PROXY_PASSWORD_B64"),
        externalProxyProfileSaved = flag("WDTT_EXTERNAL_PROXY_PROFILE_SAVED"),
        wireGuardPresent = flag("WDTT_WG_PRESENT"),
        wireGuardActive = flag("WDTT_WG_ACTIVE"),
        wireGuardExitHost = decoded("WDTT_WG_VPS_HOST_B64"),
        wireGuardExitSshPort = value("WDTT_WG_VPS_SSH_PORT"),
        wireGuardExitUser = decoded("WDTT_WG_VPS_USER_B64"),
        wireGuardExitPassword = decoded("WDTT_WG_VPS_PASSWORD_B64"),
        wireGuardExitPort = value("WDTT_WG_VPS_PORT"),
        wireGuardExitDns = decoded("WDTT_WG_VPS_DNS_B64"),
        warpPresent = flag("WDTT_WARP_PRESENT"),
        warpMtu = value("WDTT_WARP_MTU"),
        importedWireGuardConfig = decoded("WDTT_IMPORTED_WG_CONFIG_B64"),
        externalProxyServiceActive = flag("WDTT_EXTERNAL_PROXY_SERVICE_ACTIVE"),
        externalProxyRouteActive = flag("WDTT_EXTERNAL_PROXY_ROUTE_ACTIVE"),
        wireGuardInterfaceActive = flag("WDTT_WG_INTERFACE_ACTIVE"),
        wireGuardServiceActive = flag("WDTT_WG_SERVICE_ACTIVE"),
        wireGuardPolicyRuleActive = flag("WDTT_WG_POLICY_RULE_ACTIVE"),
        wireGuardDefaultRouteActive = flag("WDTT_WG_DEFAULT_ROUTE_ACTIVE"),
        wireGuardNatActive = flag("WDTT_WG_NAT_ACTIVE"),
        wireGuardOwnerMode = value("WDTT_WG_OWNER_MODE"),
        wireGuardConfigOwnerMode = value("WDTT_WG_CONFIG_OWNER_MODE"),
        wireGuardMatchesWarp = flag("WDTT_WG_MATCHES_WARP"),
        localProxyServiceEnabled = flag("WDTT_LOCAL_PROXY_SERVICE_ENABLED"),
        externalProxyServiceEnabled = flag("WDTT_EXTERNAL_PROXY_SERVICE_ENABLED"),
        wireGuardServiceEnabled = flag("WDTT_WG_SERVICE_ENABLED"),
        tunInterface = decoded("WDTT_TUN_INTERFACE_B64"),
        tunProfileSaved = flag("WDTT_TUN_PROFILE_SAVED"),
        tunPresent = flag("WDTT_TUN_PRESENT"),
        tunInterfaceActive = flag("WDTT_TUN_INTERFACE_ACTIVE"),
        tunServiceActive = flag("WDTT_TUN_SERVICE_ACTIVE"),
        tunServiceEnabled = flag("WDTT_TUN_SERVICE_ENABLED"),
        tunPolicyRuleActive = flag("WDTT_TUN_POLICY_RULE_ACTIVE"),
        tunDefaultRouteActive = flag("WDTT_TUN_DEFAULT_ROUTE_ACTIVE"),
        tunForwardRulesActive = flag("WDTT_TUN_FORWARD_RULES_ACTIVE"),
        tunIpForwardActive = flag("WDTT_TUN_IP_FORWARD_ACTIVE"),
        tunFailClosedActive = flag("WDTT_TUN_FAIL_CLOSED_ACTIVE")
    )
}

private fun outboundRestoreSummary(snapshot: OutboundServerSnapshot): String {
    val parts = mutableListOf<String>()
    parts += "Поля выходного IP прочитаны с сервера."
    parts += "Активный режим: ${snapshot.modeLabel}."
    if (snapshot.hasProfile) parts += "Сохранённый профиль найден."
    if (snapshot.localProxyPresent) {
        parts += if (snapshot.localProxyActive) "Прокси на этом VPS найден и запущен." else "Прокси на этом VPS найден, служба не запущена."
    }
    if (snapshot.externalProxyPresent) {
        parts += if (snapshot.externalProxyActive) "Внешний TCP-прокси включён." else "Поля внешнего TCP-прокси заполнены."
    } else if (snapshot.externalProxyProfileSaved) {
        parts += "Сохранены только поля внешнего TCP-прокси; служба и маршрутизация TARVIS не настроены."
    }
    if (snapshot.wireGuardPresent) {
        parts += if (snapshot.wireGuardActive) "WireGuard-выход найден и запущен." else "Поля WireGuard-выхода заполнены."
    }
    if (snapshot.tunPresent) {
        parts += if (snapshot.tunHealthy) {
            "Выход через TUN-интерфейс ${snapshot.tunInterface} найден и запущен."
        } else {
            "Настройка TUN-интерфейса ${snapshot.tunInterface.ifBlank { "без имени" }} найдена, но маршрут сейчас не активен."
        }
    } else if (snapshot.tunProfileSaved) {
        parts += "Сохранено только имя TUN-интерфейса для повторного включения; маршрутизация TARVIS через него не настроена."
    }
    if (snapshot.mode == "warp_free") {
        parts += if (snapshot.wireGuardActive) {
            "Бесплатный WARP найден; откройте его окно для проверки Cloudflare и автопроверки."
        } else {
            "Профиль бесплатного WARP найден, но WireGuard сейчас не запущен. Нажмите «Установить / восстановить»."
        }
    }
    if (snapshot.localProxyPresent && snapshot.localProxyPassword.isBlank()) {
        parts += "Пароль прокси не найден в старом серверном конфиге; введите его вручную."
    }
    if (snapshot.mode == "wireguard_vps" && snapshot.wireGuardExitPassword.isBlank()) {
        parts += "SSH-пароль второго сервера в сохранённом профиле не найден; введите пароль или локально добавьте приватный SSH-ключ."
    }
    return parts.joinToString(" ")
}

private suspend fun checkWireGuardExit(
    target: OutboundSshTarget,
    expectedMode: String
): String = withContext(Dispatchers.IO) {
    DeployManager.updateProgress(0.25f, "Подключаюсь к серверу и проверяю WireGuard-выход...")
    val expectedLabel = when (expectedMode) {
        "wireguard_vps" -> "выход через другой сервер"
        "warp_free" -> "бесплатный WARP"
        "imported_wg" -> "VPN/WireGuard-файл"
        else -> expectedMode
    }
    val script = shellScript(
            outboundShellPrelude(),
            """
            MODE="${'$'}(grep -o '"outboundMode"[[:space:]]*:[[:space:]]*"[^"]*"' /etc/wdtt/outbound.json 2>/dev/null | sed 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"//;s/".*//' | head -n 1)"
            [ -n "${'$'}MODE" ] || MODE="direct"
            case "${'$'}MODE" in
              warp_free) MODE_LABEL="бесплатный WARP";;
              imported_wg) MODE_LABEL="VPN/WireGuard-файл";;
              wireguard_vps) MODE_LABEL="выход через другой сервер";;
              external_proxy) MODE_LABEL="внешний TCP-прокси";;
              direct) MODE_LABEL="прямой выход";;
              *) MODE_LABEL="${'$'}MODE";;
            esac
            echo "Активный режим TARVIS: ${'$'}MODE_LABEL"
            if [ "${'$'}MODE" != ${shellQuote(expectedMode)} ]; then
              echo "Предупреждение: сейчас включён не режим «$expectedLabel»."
            fi
            command -v wg >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_tools_required; exit 2; }
            wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_not_active; exit 3; }
            echo "WireGuard ${'$'}WDTT_WG_IFACE запущен."
            TEST_SOURCE="${'$'}(wdtt_test_source)"
            [ -n "${'$'}TEST_SOURCE" ] || { echo WDTT_ERROR=wdtt_test_source_missing; exit 3; }
            EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}TEST_SOURCE" "wg-wdtt-exit" || true)"
            if [ -n "${'$'}EXIT_IP" ]; then
              echo "Проверка маршрута сервера через WireGuard успешна. Проверочный IP: ${'$'}EXIT_IP"
            else
              echo WDTT_ERROR=wireguard_exit_check_failed
              exit 3
            fi
            wg show "${'$'}WDTT_WG_IFACE" | sed -E 's/(private key: ).*/\1(скрыт)/' || true
            """
        )
    DeployManager.updateProgress(0.70f, "Проверяю внешний IP через WireGuard-интерфейс...")
    val output = runSafeInspection(target, listOf("check-wireguard", expectedMode), 30_000L) { ssh ->
        ssh.exec(rootCommand(script), timeout = 30000L)
    }.trim()
    markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(it) }
    DeployManager.updateProgress(1f, "WireGuard-выход проверен.")
    output
}

private suspend fun readOutboundDiagnostics(target: OutboundSshTarget): String = withContext(Dispatchers.IO) {
    DeployManager.updateProgress(0.20f, "Подключаюсь к серверу для диагностики...")
    DeployManager.updateProgress(0.45f, "Читаю режим выхода, службы и внешний IP...")
    val script = shellScript(
            outboundStatusScript(),
            """
            echo
            echo "Правила, которые выбирают выход для TARVIS-пользователей:"
            ROUTE_RULES="${'$'}(ip rule show | grep -E 'lookup (100|110|wdtt)|10\.66\.66' || true)"
            if [ -n "${'$'}ROUTE_RULES" ]; then
              printf '%s\n' "${'$'}ROUTE_RULES"
            else
              echo "Отдельных правил выбора маршрута для TARVIS сейчас нет."
            fi
            echo
            echo "Маршрутные таблицы TARVIS-пользователей:"
            WDTT_ROUTES="${'$'}({ ip route show table 100 2>/dev/null; ip route show table 110 2>/dev/null; } || true)"
            if [ -n "${'$'}WDTT_ROUTES" ]; then
              printf '%s\n' "${'$'}WDTT_ROUTES"
            else
              echo "Маршрутная таблица TARVIS сейчас пуста."
            fi
            echo
            echo "Правила перенаправления через прокси, WireGuard или TUN:"
            REDIRECT_RULES="${'$'}({ iptables -t nat -S 2>/dev/null; iptables -S FORWARD 2>/dev/null; } | grep -E 'WDTT_PROXY_OUT|WDTT_EXIT|WDTT_LOCAL_PROXY|WDTT_TUN_EXIT' || true)"
            if [ -n "${'$'}REDIRECT_RULES" ]; then
              printf '%s\n' "${'$'}REDIRECT_RULES"
            else
              echo "Управляемых правил TARVIS через прокси, WireGuard или TUN сейчас нет."
            fi
            echo
            echo "Служба внешнего TCP-прокси TARVIS:"
            systemctl status wdtt-redsocks --no-pager -l 2>/dev/null | sed -n '1,12p' || echo "Служба wdtt-redsocks не найдена или systemctl недоступен."
            echo
            echo "Служба существующего TUN-интерфейса TARVIS:"
            systemctl status wdtt-tun-exit --no-pager -l 2>/dev/null | sed -n '1,12p' || echo "Служба wdtt-tun-exit не найдена или systemctl недоступен."
            echo
            echo "Локальный порт redsocks:"
            if command -v ss >/dev/null 2>&1; then
              REDSOCKS_LISTEN="${'$'}(ss -ltnp 2>/dev/null | grep ':12345' || true)"
              if [ -n "${'$'}REDSOCKS_LISTEN" ]; then
                printf '%s\n' "${'$'}REDSOCKS_LISTEN"
                if printf '%s\n' "${'$'}REDSOCKS_LISTEN" | grep -q '127\\.0\\.0\\.1:12345'; then
                  echo "Внимание: redsocks слушает только 127.0.0.1. Для трафика TARVIS из PREROUTING нужен 0.0.0.0:12345, иначе пинги могут работать, а сайты у пользователей не открываться."
                fi
              else
                echo "redsocks сейчас не слушает порт 12345."
              fi
            else
              echo "Команда ss недоступна."
            fi
            echo
            echo "Последние сообщения redsocks:"
            tail -n 20 /var/log/wdtt-redsocks.log 2>/dev/null || echo "Лог redsocks пуст или недоступен."
            """
        )
    DeployManager.updateProgress(0.75f, "Собираю маршруты и правила перенаправления...")
    val output = runSafeInspection(target, listOf("outbound-diagnostics"), 30_000L) { ssh ->
        ssh.exec(rootCommand(script), timeout = 30000L)
    }.trim()
    DeployManager.updateProgress(1f, "Диагностика собрана.")
    com.wdtt.plus.sanitizeSupportReportText(output)
}

internal fun disableOutboundExitScript(): String = shellScript(
    outboundShellPrelude(),
    """
    MODE_BEFORE_CLEANUP="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
    TUN_OWNED=0
    [ "${'$'}(cat "${'$'}WDTT_TUN_OWNER_FILE" 2>/dev/null | head -n 1)" = WDTT_TUN_EXIT_V1 ] && TUN_OWNED=1
    echo "WDTT_PROGRESS|0.25|Останавливаю внешний TCP-прокси, WireGuard- и TUN-выход, если они включены..."
    wdtt_clear_external_out
    if command -v wg >/dev/null 2>&1 && wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1; then
      ip link delete "${'$'}WDTT_WG_IFACE" 2>/dev/null || true
    fi
    while ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TABLE" priority 100 2>/dev/null; do :; done
    ip route flush table "${'$'}WDTT_TABLE" 2>/dev/null || true
    CLEANUP_LEFT=0
    (command -v wg >/dev/null 2>&1 && wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1) && CLEANUP_LEFT=1
    systemctl is-active --quiet wdtt-wg-exit.service 2>/dev/null && CLEANUP_LEFT=1
    systemctl is-active --quiet wdtt-redsocks.service 2>/dev/null && CLEANUP_LEFT=1
    ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TABLE([[:space:]]|${'$'})|from [^ ]+ lookup wdtt-exit([[:space:]]|${'$'})" &&
      CLEANUP_LEFT=1
    ip route show table "${'$'}WDTT_TABLE" 2>/dev/null | grep -Eq "^default([[:space:]].*)? dev ${'$'}WDTT_WG_IFACE([[:space:]]|${'$'})" &&
      CLEANUP_LEFT=1
    if [ "${'$'}TUN_OWNED" = 1 ]; then
      systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null && CLEANUP_LEFT=1
      ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})" && CLEANUP_LEFT=1
      [ -n "${'$'}(ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null)" ] && CLEANUP_LEFT=1
    elif [ "${'$'}MODE_BEFORE_CLEANUP" = "tun_interface" ]; then
      CLEANUP_LEFT=1
    fi
    if command -v iptables >/dev/null 2>&1; then
      iptables -t nat -S PREROUTING 2>/dev/null | grep -q -- "-i ${'$'}WDTT_IFACE .* -j WDTT_PROXY_OUT" &&
        CLEANUP_LEFT=1
      iptables -t nat -S POSTROUTING 2>/dev/null | grep -q -- "-o ${'$'}WDTT_WG_IFACE .*--comment WDTT_EXIT .*MASQUERADE" &&
        CLEANUP_LEFT=1
      if [ "${'$'}TUN_OWNED" = 1 ]; then
        iptables -S FORWARD 2>/dev/null | grep -q -- '--comment WDTT_TUN_EXIT' && CLEANUP_LEFT=1
      fi
    fi
    if [ "${'$'}CLEANUP_LEFT" != 0 ]; then
      echo WDTT_ERROR=direct_cleanup_failed
      exit 3
    fi
    echo "WDTT_PROGRESS|0.75|Сохраняю режим прямого выхода через текущий сервер..."
    wdtt_write_mode "direct" "прямой выход"
    echo "WDTT_PROGRESS|1.0|Прямой выход включён."
    echo "Внешний TCP-прокси, WireGuard- и TUN-выход отключены. TARVIS-пользователи снова идут напрямую через текущий сервер."
    """
)

private suspend fun disableOutboundExit(target: OutboundSshTarget): String = withContext(Dispatchers.IO) {
    runCheckedRootScript(target, disableOutboundExitScript(), timeout = 30000L)
}

internal fun buildTunInterfaceExitScript(interfaceName: String): String {
    require(tunInterfaceNameIssue(interfaceName) == null) {
        tunInterfaceNameIssue(interfaceName) ?: "некорректное имя TUN-интерфейса"
    }
    val quotedInterface = shellQuote(interfaceName.trim())
    return shellScript(
        outboundShellPrelude(),
        """
        TUN_IFACE=$quotedInterface
        command -v ip >/dev/null 2>&1 || { echo WDTT_ERROR=iproute_required; exit 2; }
        command -v iptables >/dev/null 2>&1 || { echo WDTT_ERROR=iptables_required; exit 2; }
        command -v systemctl >/dev/null 2>&1 || { echo WDTT_ERROR=systemd_required; exit 2; }
        command -v curl >/dev/null 2>&1 || { echo WDTT_ERROR=curl_not_installed; exit 2; }
        [ -d "/sys/class/net/${'$'}WDTT_IFACE" ] || { echo WDTT_ERROR=wdtt_iface_not_found; exit 2; }
        [ -d "/sys/class/net/${'$'}TUN_IFACE" ] || { echo WDTT_ERROR=tun_interface_not_found; exit 2; }
        ip -o link show dev "${'$'}TUN_IFACE" 2>/dev/null | grep -q '<[^>]*UP[,>]' ||
          { echo WDTT_ERROR=tun_interface_not_up; exit 2; }
        EXT_IFACE="${'$'}(wdtt_ext_iface)"
        [ -n "${'$'}EXT_IFACE" ] || { echo WDTT_ERROR=external_interface_not_found; exit 2; }
        [ "${'$'}TUN_IFACE" != "${'$'}EXT_IFACE" ] || { echo WDTT_ERROR=tun_interface_is_primary; exit 2; }
        TUN_OWNED=0
        [ "${'$'}(cat "${'$'}WDTT_TUN_OWNER_FILE" 2>/dev/null | head -n 1)" = WDTT_TUN_EXIT_V1 ] && TUN_OWNED=1
        if [ "${'$'}TUN_OWNED" = 0 ]; then
          TUN_COLLISION=0
          [ -e /etc/systemd/system/wdtt-tun-exit.service ] && TUN_COLLISION=1
          [ -e /usr/local/lib/wdtt/tun-exit-route ] && TUN_COLLISION=1
          [ -e /usr/local/lib/wdtt/tun-exit-watch ] && TUN_COLLISION=1
          [ -e "${'$'}WDTT_TUN_CONFIG_FILE" ] && TUN_COLLISION=1
          ip rule show 2>/dev/null | grep -Eq "lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})" && TUN_COLLISION=1
          [ -n "${'$'}(ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null)" ] && TUN_COLLISION=1
          iptables -S FORWARD 2>/dev/null | grep -q -- '--comment WDTT_TUN_EXIT' && TUN_COLLISION=1
          [ "${'$'}TUN_COLLISION" = 0 ] || { echo WDTT_ERROR=tun_exit_ownership_conflict; exit 2; }
        fi

        echo "WDTT_PROGRESS|0.20|Отключаю прежний внешний выход TARVIS..."
        wdtt_clear_external_out
        TUN_COMMITTED=0
        tun_rollback() {
          [ "${'$'}TUN_COMMITTED" = 1 ] && return 0
          wdtt_clear_tun_out >/dev/null 2>&1 || true
          wdtt_write_mode "direct" "rollback after TUN setup error" >/dev/null 2>&1 || true
        }
        trap tun_rollback EXIT
        if [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" != "1" ]; then
          printf '1\n' >/proc/sys/net/ipv4/ip_forward 2>/dev/null || true
        fi
        if [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" != "1" ]; then
          wdtt_write_mode "direct" "rollback after IPv4 forwarding error"
          echo WDTT_ERROR=tun_ip_forward_failed
          exit 3
        fi
        echo "WDTT_PROGRESS|0.42|Создаю управляемые маршруты через ${'$'}TUN_IFACE..."
        mkdir -p /usr/local/lib/wdtt /etc/wdtt-plus/tun-exit
        printf '%s\n' WDTT_TUN_EXIT_V1 >"${'$'}WDTT_TUN_OWNER_FILE"
        printf '%s\n' "${'$'}TUN_IFACE" >"${'$'}WDTT_TUN_CONFIG_FILE"
        chmod 600 "${'$'}WDTT_TUN_OWNER_FILE" "${'$'}WDTT_TUN_CONFIG_FILE"

        cat >/usr/local/lib/wdtt/tun-exit-route <<'WDTT_TUN_ROUTE'
        #!/bin/sh
        set -u
        WDTT_IFACE=wdtt0
        TUN_IFACE=$quotedInterface
        WDTT_TUN_TABLE=110
        WDTT_TUN_PRIORITY=90
        WDTT_SUBNET="${'$'}(ip -4 route show dev "${'$'}WDTT_IFACE" scope link 2>/dev/null | awk '{print ${'$'}1; exit}')"
        [ -n "${'$'}WDTT_SUBNET" ] || WDTT_SUBNET=10.66.66.0/24
        clear_forward_rules() {
          if command -v iptables >/dev/null 2>&1; then
            while iptables -D FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}TUN_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null; do :; done
            while iptables -D FORWARD -i "${'$'}TUN_IFACE" -o "${'$'}WDTT_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null; do :; done
          fi
        }
        policy_rule_present() {
          ip rule show 2>/dev/null |
            grep -Eq "from ${'$'}WDTT_SUBNET lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})|from ${'$'}WDTT_SUBNET table ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})"
        }
        blocked_status() {
          policy_rule_present || return 1
          ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null |
            grep -Eq '^unreachable default([[:space:]]|${'$'})'
        }
        cleanup() {
          while ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TUN_TABLE" priority "${'$'}WDTT_TUN_PRIORITY" 2>/dev/null; do :; done
          ip route flush table "${'$'}WDTT_TUN_TABLE" 2>/dev/null || true
          clear_forward_rules
        }
        status() {
          [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = "1" ] || return 1
          [ -d "/sys/class/net/${'$'}WDTT_IFACE" ] || return 1
          [ -d "/sys/class/net/${'$'}TUN_IFACE" ] || return 1
          ip -o link show dev "${'$'}TUN_IFACE" 2>/dev/null | grep -q '<[^>]*UP[,>]' || return 1
          ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})" || return 1
          ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null |
            grep -Eq "^default([[:space:]].*)? dev ${'$'}TUN_IFACE([[:space:]]|${'$'})" || return 1
          iptables -C FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}TUN_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null || return 1
          iptables -C FORWARD -i "${'$'}TUN_IFACE" -o "${'$'}WDTT_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT 2>/dev/null || return 1
        }
        block() {
          blocked_status && return 0
          ip route replace unreachable default table "${'$'}WDTT_TUN_TABLE" || exit 1
          policy_rule_present ||
            ip rule add from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TUN_TABLE" priority "${'$'}WDTT_TUN_PRIORITY" || exit 1
          blocked_status
        }
        case "${'$'}{1:-}" in
          block)
            block
            ;;
          down)
            cleanup
            ;;
          status)
            status || exit 1
            ;;
          up)
            if [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" != "1" ]; then
              printf '1\n' >/proc/sys/net/ipv4/ip_forward 2>/dev/null || exit 1
            fi
            [ "${'$'}(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = "1" ] || exit 1
            [ -d "/sys/class/net/${'$'}WDTT_IFACE" ] || exit 1
            [ -d "/sys/class/net/${'$'}TUN_IFACE" ] || exit 1
            ip -o link show dev "${'$'}TUN_IFACE" 2>/dev/null | grep -q '<[^>]*UP[,>]' || exit 1
            EXT_IFACE="${'$'}(ip -o route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<=NF;i++) if (${'$'}i=="dev") {print ${'$'}(i+1); exit}}')"
            [ -n "${'$'}EXT_IFACE" ] && [ "${'$'}TUN_IFACE" != "${'$'}EXT_IFACE" ] || exit 1
            # Сначала удерживаем подсеть на unreachable-маршруте. Рабочий
            # default через TUN ставим только после полной подготовки правил.
            ip route replace unreachable default table "${'$'}WDTT_TUN_TABLE" || exit 1
            policy_rule_present ||
              ip rule add from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TUN_TABLE" priority "${'$'}WDTT_TUN_PRIORITY" || exit 1
            trap 'code=${'$'}?; trap - 0; [ "${'$'}code" -eq 0 ] || block; exit "${'$'}code"' 0
            clear_forward_rules
            iptables -I FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}TUN_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT || exit 1
            iptables -I FORWARD -i "${'$'}TUN_IFACE" -o "${'$'}WDTT_IFACE" -m comment --comment WDTT_TUN_EXIT -j ACCEPT || exit 1
            ip route replace default dev "${'$'}TUN_IFACE" table "${'$'}WDTT_TUN_TABLE" || exit 1
            status || exit 1
            trap - 0
            ;;
          *) exit 2;;
        esac
        WDTT_TUN_ROUTE

        cat >/usr/local/lib/wdtt/tun-exit-watch <<'WDTT_TUN_WATCH'
        #!/bin/sh
        set -u
        ROUTE_HELPER=/usr/local/lib/wdtt/tun-exit-route
        STATE_FILE=/run/wdtt-tun-exit.state
        report_state() {
          new_state="${'$'}1"
          old_state="${'$'}(cat "${'$'}STATE_FILE" 2>/dev/null || true)"
          [ "${'$'}new_state" = "${'$'}old_state" ] && return 0
          printf '%s\n' "${'$'}new_state" >"${'$'}STATE_FILE" 2>/dev/null || true
          if command -v logger >/dev/null 2>&1; then
            case "${'$'}new_state" in
              active) logger -t wdtt-tun-exit "TUN route is active";;
              blocked) logger -t wdtt-tun-exit "TUN unavailable; TARVIS direct exit is blocked";;
              error) logger -t wdtt-tun-exit "TUN unavailable; fail-closed route could not be confirmed";;
            esac
          fi
        }
        stop_watch() {
          trap - INT TERM EXIT
          "${'$'}ROUTE_HELPER" down >/dev/null 2>&1 || true
          rm -f "${'$'}STATE_FILE"
          exit 0
        }
        trap stop_watch INT TERM EXIT
        while :; do
          if "${'$'}ROUTE_HELPER" status >/dev/null 2>&1; then
            report_state active
          elif "${'$'}ROUTE_HELPER" up >/dev/null 2>&1; then
            report_state active
          elif "${'$'}ROUTE_HELPER" block >/dev/null 2>&1; then
            report_state blocked
          else
            report_state error
          fi
          sleep 10 &
          wait "${'$'}!"
        done
        WDTT_TUN_WATCH
        chmod 700 /usr/local/lib/wdtt/tun-exit-route /usr/local/lib/wdtt/tun-exit-watch

        cat >/etc/systemd/system/wdtt-tun-exit.service <<'WDTT_TUN_SERVICE'
        [Unit]
        Description=TARVIS policy-routed existing TUN exit
        After=network-online.target wdtt.service
        Wants=network-online.target

        [Service]
        Type=simple
        ExecStart=/usr/local/lib/wdtt/tun-exit-watch
        ExecStop=/usr/local/lib/wdtt/tun-exit-route down
        Restart=always
        RestartSec=5s

        [Install]
        WantedBy=multi-user.target
        WDTT_TUN_SERVICE
        systemctl daemon-reload
        if ! systemctl enable --now wdtt-tun-exit.service >/tmp/wdtt-tun-exit-start.log 2>&1; then
          tail -n 12 /tmp/wdtt-tun-exit-start.log 2>/dev/null || true
          wdtt_clear_tun_out
          wdtt_write_mode "direct" "rollback after TUN service start error"
          rm -f /tmp/wdtt-tun-exit-start.log
          echo WDTT_ERROR=tun_exit_service_inactive
          exit 3
        fi
        TUN_READY=0
        for attempt in 1 2 3 4 5 6 7 8 9 10; do
          if systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null &&
             /usr/local/lib/wdtt/tun-exit-route status >/dev/null 2>&1; then
            TUN_READY=1
            break
          fi
          sleep 1
        done
        if [ "${'$'}TUN_READY" != 1 ]; then
          tail -n 12 /tmp/wdtt-tun-exit-start.log 2>/dev/null || true
          wdtt_clear_tun_out
          wdtt_write_mode "direct" "rollback after TUN route error"
          rm -f /tmp/wdtt-tun-exit-start.log
          echo WDTT_ERROR=tun_exit_route_inactive
          exit 3
        fi
        rm -f /tmp/wdtt-tun-exit-start.log
        echo "WDTT_PROGRESS|0.78|Проверяю реальный выход трафика TARVIS через ${'$'}TUN_IFACE..."
        TEST_SOURCE="${'$'}(wdtt_test_source)"
        [ -n "${'$'}TEST_SOURCE" ] || {
          wdtt_clear_tun_out
          wdtt_write_mode "direct" "rollback after missing WDTT test source"
          echo WDTT_ERROR=wdtt_test_source_missing
          exit 3
        }
        EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}TEST_SOURCE" "${'$'}TUN_IFACE" || true)"
        if [ -z "${'$'}EXIT_IP" ]; then
          wdtt_clear_tun_out
          wdtt_write_mode "direct" "rollback after TUN traffic test error"
          echo WDTT_ERROR=tun_exit_check_failed
          exit 3
        fi
        echo "WDTT_PROGRESS|0.94|Сохраняю режим выхода через TUN-интерфейс..."
        wdtt_write_mode "tun_interface" "${'$'}TUN_IFACE"
        TUN_COMMITTED=1
        trap - EXIT
        echo "WDTT_PROGRESS|1.0|Выход через TUN-интерфейс включён."
        echo "TUN-выход включён только для TARVIS-пользователей. Интерфейс: ${'$'}TUN_IFACE. Проверочный IP: ${'$'}EXIT_IP"
        """
    )
}

private suspend fun enableTunInterface(
    target: OutboundSshTarget,
    interfaceName: String
): String = withContext(Dispatchers.IO) {
    runCheckedRootScript(target, buildTunInterfaceExitScript(interfaceName), timeout = 60000L)
}

internal fun checkTunInterfaceExitScript(interfaceName: String): String {
    require(tunInterfaceNameIssue(interfaceName) == null) {
        tunInterfaceNameIssue(interfaceName) ?: "некорректное имя TUN-интерфейса"
    }
    return shellScript(
        outboundShellPrelude(),
        """
        TUN_IFACE=${shellQuote(interfaceName.trim())}
        [ "${'$'}(cat "${'$'}WDTT_TUN_OWNER_FILE" 2>/dev/null | head -n 1)" = WDTT_TUN_EXIT_V1 ] ||
          { echo WDTT_ERROR=tun_exit_not_owned; exit 3; }
        [ "${'$'}(cat "${'$'}WDTT_TUN_CONFIG_FILE" 2>/dev/null | head -n 1)" = "${'$'}TUN_IFACE" ] ||
          { echo WDTT_ERROR=tun_interface_mismatch; exit 3; }
        systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null || { echo WDTT_ERROR=tun_exit_service_inactive; exit 3; }
        /usr/local/lib/wdtt/tun-exit-route status >/dev/null 2>&1 || { echo WDTT_ERROR=tun_exit_route_inactive; exit 3; }
        TEST_SOURCE="${'$'}(wdtt_test_source)"
        [ -n "${'$'}TEST_SOURCE" ] || { echo WDTT_ERROR=wdtt_test_source_missing; exit 3; }
        EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}TEST_SOURCE" "${'$'}TUN_IFACE" || true)"
        [ -n "${'$'}EXIT_IP" ] || { echo WDTT_ERROR=tun_exit_check_failed; exit 3; }
        echo "Проверка маршрута сервера через TUN-интерфейс ${'$'}TUN_IFACE. Проверочный IP: ${'$'}EXIT_IP"
        """
    )
}

private suspend fun checkTunInterfaceExit(
    target: OutboundSshTarget,
    interfaceName: String
): String = withContext(Dispatchers.IO) {
    runCheckedRootScript(
        target,
        checkTunInterfaceExitScript(interfaceName),
        timeout = 30000L,
        safeReadOnly = true,
        relayOperation = listOf("check-tun", interfaceName.trim()),
    )
}

internal fun deleteTunInterfaceExitScript(): String = shellScript(
    outboundShellPrelude(),
    """
    MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
    wdtt_require_tun_cleanup_ownership || { echo WDTT_ERROR=tun_exit_not_owned; exit 3; }
    echo "WDTT_PROGRESS|0.25|Останавливаю управляемый TUN-выход TARVIS..."
    wdtt_clear_tun_out
    if [ "${'$'}MODE" = "tun_interface" ]; then
      wdtt_write_mode "direct" "прямой выход"
    fi
    echo "WDTT_PROGRESS|0.55|Удаляю только файлы маршрутизации TARVIS..."
    rm -f /etc/systemd/system/wdtt-tun-exit.service \
      /usr/local/lib/wdtt/tun-exit-route \
      /usr/local/lib/wdtt/tun-exit-watch \
      /run/wdtt-tun-exit.state \
      "${'$'}WDTT_TUN_CONFIG_FILE" \
      "${'$'}WDTT_TUN_OWNER_FILE"
    rmdir /etc/wdtt-plus/tun-exit 2>/dev/null || true
    if [ -f /etc/wdtt/outbound-profile.env ]; then
      tmp_profile=/etc/wdtt/outbound-profile.env.tmp
      grep -v '^TUN_INTERFACE_B64=' /etc/wdtt/outbound-profile.env >"${'$'}tmp_profile" 2>/dev/null || true
      chmod 600 "${'$'}tmp_profile"
      mv "${'$'}tmp_profile" /etc/wdtt/outbound-profile.env
    fi
    systemctl daemon-reload 2>/dev/null || true
    systemctl reset-failed wdtt-tun-exit.service 2>/dev/null || true
    TUN_REMOVE_LEFT=0
    systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null && TUN_REMOVE_LEFT=1
    systemctl is-enabled --quiet wdtt-tun-exit.service 2>/dev/null && TUN_REMOVE_LEFT=1
    ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TUN_TABLE([[:space:]]|${'$'})" && TUN_REMOVE_LEFT=1
    [ -n "${'$'}(ip route show table "${'$'}WDTT_TUN_TABLE" 2>/dev/null)" ] && TUN_REMOVE_LEFT=1
    command -v iptables >/dev/null 2>&1 && iptables -S FORWARD 2>/dev/null | grep -q 'WDTT_TUN_EXIT' && TUN_REMOVE_LEFT=1
    [ -e /etc/systemd/system/wdtt-tun-exit.service ] && TUN_REMOVE_LEFT=1
    [ -e /usr/local/lib/wdtt/tun-exit-route ] && TUN_REMOVE_LEFT=1
    [ -e /usr/local/lib/wdtt/tun-exit-watch ] && TUN_REMOVE_LEFT=1
    [ -e "${'$'}WDTT_TUN_CONFIG_FILE" ] && TUN_REMOVE_LEFT=1
    [ -e "${'$'}WDTT_TUN_OWNER_FILE" ] && TUN_REMOVE_LEFT=1
    grep -q '^TUN_INTERFACE_B64=' /etc/wdtt/outbound-profile.env 2>/dev/null && TUN_REMOVE_LEFT=1
    if [ "${'$'}TUN_REMOVE_LEFT" != 0 ]; then
      echo WDTT_ERROR=tun_exit_remove_failed
      exit 3
    fi
    echo "WDTT_PROGRESS|1.0|Настройка TUN-выхода удалена."
    echo "Служба и маршруты TARVIS удалены. Сам TUN-интерфейс и создавшее его приложение не изменялись."
    """
)

private suspend fun deleteTunInterfaceExit(target: OutboundSshTarget): String = withContext(Dispatchers.IO) {
    runCheckedRootScript(target, deleteTunInterfaceExitScript(), timeout = 30000L)
}

internal fun localProxyFirewallScript(port: Int): String {
    require(port in 1..65533) { "порт SOCKS5 должен быть от 1 до 65533" }
    val httpPort = port + 1
    val adminPort = port + 2
    return """
        #!/bin/sh
        set -eu
        set -f
        action="${'$'}{1:-}"
        cleanup() {
          command -v iptables >/dev/null 2>&1 || return 0
          while :; do
            rule="${'$'}(iptables -S INPUT 2>/dev/null | grep 'WDTT_LOCAL_PROXY' | head -n 1 || true)"
            [ -n "${'$'}rule" ] || break
            set -- ${'$'}rule
            [ "${'$'}{1:-}" = "-A" ] || break
            shift
            iptables -D "${'$'}@" 2>/dev/null || break
          done
        }
        if [ "${'$'}action" = down ]; then
          cleanup
          exit 0
        fi
        [ "${'$'}action" = up ] || exit 2
        command -v iptables >/dev/null 2>&1 || exit 0
        cleanup
        iptables -I INPUT -p tcp --dport $port -m comment --comment WDTT_LOCAL_PROXY -j ACCEPT
        iptables -I INPUT -p tcp --dport $httpPort -m comment --comment WDTT_LOCAL_PROXY -j ACCEPT
        iptables -I INPUT -p tcp --dport $adminPort -m comment --comment WDTT_LOCAL_PROXY -j ACCEPT
    """.trimIndent() + "\n"
}

internal fun buildLocalProxyInstallScript(
    port: Int,
    login: String,
    proxyPassword: String
): String {
    require(port in 1..65533) { "порт SOCKS5 должен быть от 1 до 65533" }
    require(localProxyCredentialsIssue(login, proxyPassword) == null) {
        localProxyCredentialsIssue(login, proxyPassword).orEmpty()
    }
    val httpPort = (port + 1).coerceAtMost(65535)
    val firewallScriptBase64 = encodeBase64Text(localProxyFirewallScript(port))
    val script = shellScript(
        outboundShellPrelude(),
        """
        PROXY_PORT=$port
        HTTP_PORT=$httpPort
        ADMIN_PORT=${httpPort + 1}
        PROXY_LOGIN=${shellQuote(login)}
        PROXY_PASSWORD=${shellQuote(proxyPassword)}
        THREEPROXY_VERSION=${shellQuote(THREEPROXY_VERSION)}
        THREEPROXY_SOURCE_URL=${shellQuote(THREEPROXY_SOURCE_URL)}
        THREEPROXY_SOURCE_SHA256=${shellQuote(THREEPROXY_SOURCE_SHA256)}
        wdtt_progress() { echo "WDTT_PROGRESS|${'$'}1|${'$'}2"; }
        install_pkg() {
          if command -v apt-get >/dev/null 2>&1; then
            apt-get update -y >/dev/null 2>&1 || true
            DEBIAN_FRONTEND=noninteractive apt-get install -y "${'$'}@" >/dev/null 2>&1
          elif command -v dnf >/dev/null 2>&1; then
            dnf install -y "${'$'}@" >/dev/null 2>&1
          elif command -v yum >/dev/null 2>&1; then
            yum install -y "${'$'}@" >/dev/null 2>&1
          elif command -v zypper >/dev/null 2>&1; then
            zypper --non-interactive install -y "${'$'}@" >/dev/null 2>&1
          elif command -v apk >/dev/null 2>&1; then
            apk add --no-cache "${'$'}@" >/dev/null 2>&1
          elif command -v pacman >/dev/null 2>&1; then
            pacman -Sy --noconfirm --needed "${'$'}@" >/dev/null 2>&1
          else
            return 1
          fi
        }
        install_3proxy_build_deps() {
          if command -v apt-get >/dev/null 2>&1; then
            install_pkg curl ca-certificates tar gzip make gcc coreutils libc6-dev libssl-dev libpcre2-dev
          elif command -v dnf >/dev/null 2>&1; then
            install_pkg curl ca-certificates tar gzip make gcc coreutils glibc-devel openssl-devel pcre2-devel
          elif command -v yum >/dev/null 2>&1; then
            install_pkg curl ca-certificates tar gzip make gcc coreutils glibc-devel openssl-devel pcre2-devel
          elif command -v zypper >/dev/null 2>&1; then
            install_pkg curl ca-certificates tar gzip make gcc coreutils glibc-devel libopenssl-devel pcre2-devel
          elif command -v apk >/dev/null 2>&1; then
            install_pkg curl ca-certificates tar gzip make gcc coreutils musl-dev linux-headers openssl-dev pcre2-dev
          elif command -v pacman >/dev/null 2>&1; then
            install_pkg curl ca-certificates tar gzip make gcc coreutils glibc openssl pcre2
          else
            return 1
          fi
        }
        install_3proxy_from_source() {
          TMP_DIR="${'$'}(mktemp -d)"
          cleanup() { rm -rf "${'$'}TMP_DIR"; }
          trap cleanup EXIT
          wdtt_progress 0.50 "Готовлю проверенную сборку 3proxy из исходников..."
          install_3proxy_build_deps || true
          command -v curl >/dev/null 2>&1 || { echo WDTT_ERROR=3proxy_source_no_curl; exit 2; }
          command -v tar >/dev/null 2>&1 || { echo WDTT_ERROR=3proxy_source_no_tar; exit 2; }
          command -v gzip >/dev/null 2>&1 || { echo WDTT_ERROR=3proxy_source_no_gzip; exit 2; }
          command -v make >/dev/null 2>&1 || { echo WDTT_ERROR=3proxy_source_no_make; exit 2; }
          command -v sha256sum >/dev/null 2>&1 || { echo WDTT_ERROR=3proxy_source_no_sha256sum; exit 2; }
          (command -v gcc >/dev/null 2>&1 || command -v cc >/dev/null 2>&1) || { echo WDTT_ERROR=3proxy_source_no_compiler; exit 2; }
          [ -f /usr/include/openssl/evp.h ] || [ -f /usr/local/include/openssl/evp.h ] || { echo WDTT_ERROR=3proxy_source_no_openssl_headers; exit 2; }
          [ -f /usr/include/pcre2.h ] || [ -f /usr/local/include/pcre2.h ] || { echo WDTT_ERROR=3proxy_source_no_pcre2_headers; exit 2; }
          cd "${'$'}TMP_DIR"
          wdtt_progress 0.58 "Скачиваю закреплённый выпуск 3proxy ${'$'}THREEPROXY_VERSION..."
          curl -fsSL --retry 2 --connect-timeout 12 --max-time 180 \
            -o 3proxy.tar.gz "${'$'}THREEPROXY_SOURCE_URL" ||
            { echo WDTT_ERROR=3proxy_source_download_failed; exit 2; }
          ACTUAL_SOURCE_SHA256="${'$'}(sha256sum 3proxy.tar.gz | awk '{print ${'$'}1}')"
          [ "${'$'}ACTUAL_SOURCE_SHA256" = "${'$'}THREEPROXY_SOURCE_SHA256" ] ||
            { echo WDTT_ERROR=3proxy_source_checksum_failed; exit 2; }
          tar -xzf 3proxy.tar.gz || { echo WDTT_ERROR=3proxy_source_unpack_failed; exit 2; }
          cd "3proxy-${'$'}THREEPROXY_VERSION"
          wdtt_progress 0.68 "Собираю 3proxy на сервере..."
          ln -sf Makefile.Linux Makefile
          make >/tmp/wdtt-3proxy-build.log 2>&1 || { echo WDTT_ERROR=3proxy_source_build_failed; tail -n 20 /tmp/wdtt-3proxy-build.log; exit 2; }
          BUILT_BIN="${'$'}(find . -type f -name 3proxy -perm -111 | head -n1)"
          [ -n "${'$'}BUILT_BIN" ] || { echo WDTT_ERROR=3proxy_source_binary_missing; exit 2; }
          install -m 755 "${'$'}BUILT_BIN" /usr/local/bin/3proxy || { echo WDTT_ERROR=3proxy_source_install_failed; exit 2; }
          printf '%s\n' "${'$'}THREEPROXY_VERSION" >/etc/wdtt/3proxy-version
          chmod 600 /etc/wdtt/3proxy-version
        }
        wdtt_progress 0.08 "Определяю систему и права..."
        command -v systemctl >/dev/null 2>&1 || { echo WDTT_ERROR=systemd_required; exit 2; }
        wdtt_progress 0.18 "Готовлю пакетный менеджер..."
        install_pkg curl ca-certificates coreutils || true
        THREEPROXY_BIN="${'$'}(command -v 3proxy || true)"
        INSTALLED_THREEPROXY_VERSION="${'$'}(cat /etc/wdtt/3proxy-version 2>/dev/null || true)"
        if [ -z "${'$'}THREEPROXY_BIN" ] || [ "${'$'}INSTALLED_THREEPROXY_VERSION" != "${'$'}THREEPROXY_VERSION" ]; then
          wdtt_progress 0.32 "Устанавливаю закреплённый выпуск 3proxy ${'$'}THREEPROXY_VERSION..."
          install_3proxy_from_source
          THREEPROXY_BIN="${'$'}(command -v 3proxy || true)"
        else
          wdtt_progress 0.50 "Закреплённый выпуск 3proxy ${'$'}THREEPROXY_VERSION уже установлен."
        fi
        [ -n "${'$'}THREEPROXY_BIN" ] || { echo WDTT_ERROR=3proxy_install_failed; exit 2; }
        wdtt_progress 0.76 "Пишу настройки SOCKS5 и HTTP..."
        cat >/etc/wdtt/3proxy.cfg <<EOF
        daemon
        nserver 1.1.1.1
        nserver 8.8.8.8
        nscache 65536
        timeouts 1 5 30 60 180 1800 15 60
        auth strong
        users ${'$'}PROXY_LOGIN:CL:${'$'}PROXY_PASSWORD
        allow ${'$'}PROXY_LOGIN
        socks -p${'$'}PROXY_PORT -i0.0.0.0 -e0.0.0.0
        proxy -p${'$'}HTTP_PORT -i0.0.0.0 -e0.0.0.0
        admin -p${'$'}ADMIN_PORT -i0.0.0.0
        EOF
        chmod 600 /etc/wdtt/3proxy.cfg
        mkdir -p /usr/local/lib/wdtt
        command -v base64 >/dev/null 2>&1 || { echo WDTT_ERROR=local_proxy_helper_write_failed; exit 2; }
        printf '%s' ${shellQuote(firewallScriptBase64)} | base64 -d >/usr/local/lib/wdtt/local-proxy-firewall ||
          { echo WDTT_ERROR=local_proxy_helper_write_failed; exit 2; }
        chmod 700 /usr/local/lib/wdtt/local-proxy-firewall
        wdtt_progress 0.82 "Настраиваю службу wdtt-3proxy..."
        cat >/etc/systemd/system/wdtt-3proxy.service <<EOF
        [Unit]
        Description=TARVIS authenticated proxy
        After=network-online.target
        Wants=network-online.target

        [Service]
        Type=forking
        ExecStart=${'$'}THREEPROXY_BIN /etc/wdtt/3proxy.cfg
        ExecStartPost=/usr/local/lib/wdtt/local-proxy-firewall up
        ExecStopPost=/usr/local/lib/wdtt/local-proxy-firewall down
        ExecReload=/bin/kill -HUP ${'$'}MAINPID
        Restart=on-failure

        [Install]
        WantedBy=multi-user.target
        EOF
        systemctl daemon-reload
        systemctl reset-failed wdtt-3proxy 2>/dev/null || true
        wdtt_progress 0.88 "Запускаю прокси-службу..."
        if ! systemctl enable wdtt-3proxy >/dev/null ||
           ! systemctl restart wdtt-3proxy >/dev/null ||
           ! systemctl is-active --quiet wdtt-3proxy; then
          systemctl disable --now wdtt-3proxy 2>/dev/null || true
          echo WDTT_ERROR=local_proxy_service_inactive
          exit 3
        fi
        wdtt_progress 0.92 "Открываю порты в firewall, если он есть..."
        /usr/local/lib/wdtt/local-proxy-firewall up ||
          { echo WDTT_ERROR=local_proxy_firewall_failed; systemctl disable --now wdtt-3proxy 2>/dev/null || true; exit 3; }
        wdtt_progress 0.96 "Проверяю подключение через установленный SOCKS5..."
        ${outboundProbeFunctions().replace("\n", "\n        ")}
        TEST_IP="${'$'}(curl -q --noproxy '' --proxy-user "${'$'}PROXY_LOGIN:${'$'}PROXY_PASSWORD" --socks5-hostname "127.0.0.1:${'$'}PROXY_PORT" -4fsS --max-time 12 https://api.ipify.org 2>/dev/null)" || TEST_IP=""
        wdtt_probe_ipv4 "${'$'}TEST_IP" ||
          { systemctl disable --now wdtt-3proxy 2>/dev/null || true; echo WDTT_ERROR=local_proxy_check_failed; exit 3; }
        SERVER_IP="${'$'}(curl -4fsS --max-time 8 https://api.ipify.org 2>/dev/null || hostname -I | awk '{print ${'$'}1}')"
        cat >/etc/wdtt/local-proxy.json <<EOF
        {
          "enabled": true,
          "type": "socks5,http",
          "host": "${'$'}SERVER_IP",
          "socks5Port": ${'$'}PROXY_PORT,
          "httpPort": ${'$'}HTTP_PORT,
          "webPort": ${'$'}ADMIN_PORT,
          "login": "${'$'}PROXY_LOGIN",
          "password": "${'$'}PROXY_PASSWORD"
        }
        EOF
        chmod 600 /etc/wdtt/local-proxy.json
        wdtt_progress 1.0 "Прокси установлен и проверен."
        echo "Прокси на этом VPS включён."
        echo "SOCKS5-прокси: socks5://${'$'}PROXY_LOGIN:********@${'$'}SERVER_IP:${'$'}PROXY_PORT"
        echo "HTTP-прокси: http://${'$'}PROXY_LOGIN:********@${'$'}SERVER_IP:${'$'}HTTP_PORT"
        echo "Веб-страница 3proxy: http://${'$'}SERVER_IP:${'$'}ADMIN_PORT/"
        """
    )
    return script
}

private suspend fun installLocalProxy(
    context: Context,
    target: OutboundSshTarget,
    port: Int,
    login: String,
    proxyPassword: String
): String = runRootScript(
    context = context,
    target = target,
    script = buildLocalProxyInstallScript(port, login, proxyPassword),
    timeout = CMD_TIMEOUT,
)

private suspend fun checkLocalProxy(
    context: Context,
    target: OutboundSshTarget,
    port: Int,
    login: String,
    proxyPassword: String
): String {
    require(port in 1..65533) { "порт SOCKS5 должен быть от 1 до 65533" }
    require(localProxyCredentialsIssue(login, proxyPassword) == null) {
        localProxyCredentialsIssue(login, proxyPassword).orEmpty()
    }
    val script = """
        PROXY_PORT=$port
        PROXY_LOGIN=${shellQuote(login)}
        PROXY_PASSWORD=${shellQuote(proxyPassword)}
        echo "WDTT_PROGRESS|0.15|Проверяю, запущена ли служба прокси..."
        if command -v systemctl >/dev/null 2>&1 && systemctl list-unit-files wdtt-3proxy.service >/dev/null 2>&1; then
          systemctl is-active --quiet wdtt-3proxy || { echo WDTT_ERROR=local_proxy_service_inactive; exit 3; }
        fi
        echo "WDTT_PROGRESS|0.45|Проверяю curl на сервере..."
        command -v curl >/dev/null 2>&1 || { echo WDTT_ERROR=curl_not_installed; exit 2; }
        echo "WDTT_PROGRESS|0.70|Подключаюсь через SOCKS5 127.0.0.1:${'$'}PROXY_PORT..."
        ${outboundProbeFunctions().replace("\n", "\n        ")}
        IP="${'$'}(curl -q --noproxy '' --proxy-user "${'$'}PROXY_LOGIN:${'$'}PROXY_PASSWORD" --socks5-hostname "127.0.0.1:${'$'}PROXY_PORT" -4fsS --max-time 12 https://api.ipify.org 2>/dev/null)" || IP=""
        wdtt_probe_ipv4 "${'$'}IP" || { echo WDTT_ERROR=local_proxy_check_failed; exit 3; }
        echo "WDTT_PROGRESS|1.0|Прокси отвечает."
        echo "Проверка успешна: SOCKS5 на 127.0.0.1:${'$'}PROXY_PORT отвечает с указанными логином и паролем. Выходной IP: ${'$'}IP"
    """.trimIndent()
    return runRootScript(
        context,
        target,
        script,
        timeout = 30000L,
        safeReadOnly = true,
        relayOperation = listOf("check-local-proxy", port.toString(), login, proxyPassword),
    )
}

internal fun stopLocalProxyScript(): String = """
    set -e
    echo "WDTT_PROGRESS|0.35|Останавливаю службу прокси на этом сервере..."
    systemctl disable --now wdtt-3proxy 2>/dev/null || systemctl stop wdtt-3proxy 2>/dev/null || true
    echo "WDTT_PROGRESS|0.85|Проверяю, что прокси больше не запущен..."
    if systemctl is-active --quiet wdtt-3proxy 2>/dev/null ||
       systemctl is-enabled --quiet wdtt-3proxy 2>/dev/null; then
      echo WDTT_ERROR=local_proxy_service_still_active
      exit 3
    fi
    echo "WDTT_PROGRESS|1.0|Прокси остановлен."
    echo "Прокси на этом VPS остановлен и убран из автозапуска. Настройки сохранены, его можно снова включить кнопкой «Установить»."
""".trimIndent()

private suspend fun stopLocalProxy(target: OutboundSshTarget): String =
    runCheckedRootScript(target, stopLocalProxyScript(), timeout = 20000L)

internal fun removeLocalProxyScript(): String = shellScript(
    outboundShellPrelude(),
    """
    echo "WDTT_PROGRESS|0.25|Останавливаю службу прокси..."
    systemctl disable --now wdtt-3proxy 2>/dev/null || true
    echo "WDTT_PROGRESS|0.55|Удаляю файлы настроек прокси..."
    rm -f /etc/systemd/system/wdtt-3proxy.service /etc/wdtt/3proxy.cfg /etc/wdtt/local-proxy.json \
      /usr/local/lib/wdtt/local-proxy-firewall
    systemctl daemon-reload 2>/dev/null || true
    echo "WDTT_PROGRESS|0.80|Удаляю правила доступа к портам прокси..."
    if command -v iptables >/dev/null 2>&1; then
      iptables -S INPUT 2>/dev/null | grep WDTT_LOCAL_PROXY | sed 's/^-A /iptables -D /' | while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
    fi
    if [ -f /etc/wdtt/outbound-profile.env ]; then
      tmp_profile=/etc/wdtt/outbound-profile.env.tmp
      grep -Ev '^(LOCAL_PROXY_PORT|LOCAL_PROXY_LOGIN_B64|LOCAL_PROXY_PASSWORD_B64)=' \
        /etc/wdtt/outbound-profile.env >"${'$'}tmp_profile" 2>/dev/null || true
      chmod 600 "${'$'}tmp_profile"
      mv "${'$'}tmp_profile" /etc/wdtt/outbound-profile.env
    fi
    LOCAL_REMOVE_LEFT=0
    systemctl is-active --quiet wdtt-3proxy 2>/dev/null && LOCAL_REMOVE_LEFT=1
    systemctl is-enabled --quiet wdtt-3proxy 2>/dev/null && LOCAL_REMOVE_LEFT=1
    [ -e /etc/systemd/system/wdtt-3proxy.service ] && LOCAL_REMOVE_LEFT=1
    [ -e /etc/wdtt/3proxy.cfg ] && LOCAL_REMOVE_LEFT=1
    [ -e /etc/wdtt/local-proxy.json ] && LOCAL_REMOVE_LEFT=1
    [ -e /usr/local/lib/wdtt/local-proxy-firewall ] && LOCAL_REMOVE_LEFT=1
    if command -v iptables >/dev/null 2>&1 &&
       iptables -S INPUT 2>/dev/null | grep -q WDTT_LOCAL_PROXY; then
      LOCAL_REMOVE_LEFT=1
    fi
    if [ "${'$'}LOCAL_REMOVE_LEFT" != 0 ]; then
      echo WDTT_ERROR=local_proxy_remove_failed
      exit 3
    fi
    echo "WDTT_PROGRESS|1.0|Прокси удалён."
    echo "Прокси на этом VPS удалён: служба, настройки, сохранённые реквизиты и правила доступа к портам очищены."
    """
)

private suspend fun removeLocalProxy(target: OutboundSshTarget): String =
    runCheckedRootScript(target, removeLocalProxyScript(), timeout = 30000L)

private suspend fun checkExternalProxy(
    context: Context,
    target: OutboundSshTarget,
    kind: ProxyKind,
    host: String,
    port: Int,
    login: String,
    proxyPassword: String
): String {
    require(host.isValidPublicHost()) { "укажите домен или IPv4 внешнего прокси без схемы и порта" }
    require(port in 1..65535) { "порт внешнего прокси должен быть от 1 до 65535" }
    require(externalProxyCredentialsIssue(login, proxyPassword) == null) {
        externalProxyCredentialsIssue(login, proxyPassword).orEmpty()
    }
    val scheme = if (kind == ProxyKind.Socks5) "socks5h" else "http"
    val proxyUri = "$scheme://$host:$port"
    val script = shellScript(externalProxyProbeFunctions(), """
        echo "WDTT_PROGRESS|0.25|Проверяю curl на сервере..."
        command -v curl >/dev/null 2>&1 || { echo WDTT_ERROR=curl_not_installed; exit 2; }
        echo "WDTT_PROGRESS|0.55|Пробую выйти в интернет через указанный ${kind.label}..."
        PROXY_URI=${shellQuote(proxyUri)}
        PROXY_LOGIN=${shellQuote(login)}
        PROXY_PASSWORD=${shellQuote(proxyPassword)}
        CHECK_EXIT=0
        if [ -n "${'$'}PROXY_LOGIN" ]; then
          ${outboundProbeFunctions().replace("\n", "\n        ")}
        IP="${'$'}(curl -q --noproxy '' --proxy "${'$'}PROXY_URI" --proxy-user "${'$'}PROXY_LOGIN:${'$'}PROXY_PASSWORD" -4fsS --max-time 15 https://api.ipify.org 2>/dev/null)" || CHECK_EXIT=${'$'}?
        else
          ${outboundProbeFunctions().replace("\n", "\n        ")}
        IP="${'$'}(curl -q --noproxy '' --proxy "${'$'}PROXY_URI" -4fsS --max-time 15 https://api.ipify.org 2>/dev/null)" || CHECK_EXIT=${'$'}?
        fi
        [ "${'$'}CHECK_EXIT" = 0 ] && wdtt_valid_proxy_test_ip "${'$'}IP" || { echo WDTT_ERROR=external_proxy_check_failed; exit 3; }
        echo "WDTT_PROGRESS|1.0|Внешний TCP-прокси отвечает."
        echo "Проверка успешна: ${kind.label} отвечает, сервер смог открыть проверочный сайт через него. IP через прокси: ${'$'}IP"
    """.trimIndent())
    return runRootScript(
        context,
        target,
        script,
        timeout = 30000L,
        safeReadOnly = true,
        relayOperation = listOf(
            "check-external-proxy",
            kind.name,
            host,
            port.toString(),
            login,
            proxyPassword,
        ),
    )
}

internal fun externalProxyRoutesScript(): String = """
    #!/bin/sh
    set -eu
    action="${'$'}{1:-}"
    PROXY_IP="${'$'}{2:-}"
    WDTT_IFACE=wdtt0
    WDTT_SUBNET="${'$'}(ip -4 route show dev "${'$'}WDTT_IFACE" scope link | awk '{print ${'$'}1; exit}')"
    [ -n "${'$'}WDTT_SUBNET" ] || WDTT_SUBNET=10.66.66.0/24
    cleanup() {
      while iptables -D INPUT -i "${'$'}WDTT_IFACE" -s "${'$'}WDTT_SUBNET" -p tcp --dport 12345 -m comment --comment WDTT_PROXY_OUT -j ACCEPT 2>/dev/null; do :; done
      while iptables -t nat -D PREROUTING -i "${'$'}WDTT_IFACE" -p tcp -j WDTT_PROXY_OUT 2>/dev/null; do :; done
      iptables -t nat -F WDTT_PROXY_OUT 2>/dev/null || true
      iptables -t nat -X WDTT_PROXY_OUT 2>/dev/null || true
    }
    if [ "${'$'}action" = down ]; then
      cleanup
      exit 0
    fi
    [ "${'$'}action" = up ] || exit 2
    [ -n "${'$'}PROXY_IP" ] || exit 2
    cleanup
    iptables -t nat -N WDTT_PROXY_OUT
    for net in 0.0.0.0/8 10.0.0.0/8 127.0.0.0/8 169.254.0.0/16 172.16.0.0/12 192.168.0.0/16 224.0.0.0/4 240.0.0.0/4; do
      iptables -t nat -A WDTT_PROXY_OUT -d "${'$'}net" -j RETURN
    done
    iptables -t nat -A WDTT_PROXY_OUT -d "${'$'}PROXY_IP" -j RETURN
    iptables -t nat -A WDTT_PROXY_OUT -p tcp -j REDIRECT --to-ports 12345
    iptables -I INPUT -i "${'$'}WDTT_IFACE" -s "${'$'}WDTT_SUBNET" -p tcp --dport 12345 -m comment --comment WDTT_PROXY_OUT -j ACCEPT
    iptables -t nat -A PREROUTING -i "${'$'}WDTT_IFACE" -p tcp -j WDTT_PROXY_OUT
""".trimIndent() + "\n"

private suspend fun enableExternalProxy(
    context: Context,
    target: OutboundSshTarget,
    kind: ProxyKind,
    host: String,
    port: Int,
    login: String,
    proxyPassword: String
): String {
    require(host.isValidPublicHost()) { "укажите домен или IPv4 внешнего прокси без схемы и порта" }
    require(port in 1..65535) { "порт внешнего прокси должен быть от 1 до 65535" }
    require(externalProxyCredentialsIssue(login, proxyPassword) == null) {
        externalProxyCredentialsIssue(login, proxyPassword).orEmpty()
    }
    val redsocksType = if (kind == ProxyKind.Socks5) "socks5" else "http-connect"
    val routesScriptBase64 = encodeBase64Text(externalProxyRoutesScript())
    val script = shellScript(
        outboundShellPrelude(),
        """
        PROXY_KIND=${shellQuote(kind.protocol)}
        REDSOCKS_TYPE=${shellQuote(redsocksType)}
        PROXY_HOST=${shellQuote(host)}
        PROXY_PORT=$port
        PROXY_LOGIN=${shellQuote(login)}
        PROXY_PASSWORD=${shellQuote(proxyPassword)}
        PROXY_LOGIN_CONFIG=${shellQuote(escapeRedsocksQuotedValue(login))}
        PROXY_PASSWORD_CONFIG=${shellQuote(escapeRedsocksQuotedValue(proxyPassword))}
        wdtt_progress() { echo "WDTT_PROGRESS|${'$'}1|${'$'}2"; }
        wdtt_progress 0.12 "Готовлю компонент перенаправления через внешний TCP-прокси..."
        wdtt_install_redsocks_tools || true
        REDSOCKS_BIN="${'$'}(command -v redsocks || true)"
        [ -n "${'$'}REDSOCKS_BIN" ] || { echo WDTT_ERROR=redsocks_not_installed; exit 2; }
        wdtt_progress 0.30 "Проверяю сетевые инструменты и интерфейс TARVIS..."
        command -v iptables >/dev/null 2>&1 || { echo WDTT_ERROR=iptables_required; exit 2; }
        [ -d /sys/class/net/"${'$'}WDTT_IFACE" ] || { echo WDTT_ERROR=wdtt_iface_not_found; exit 2; }
        wdtt_progress 0.45 "Определяю адрес внешнего прокси..."
        PROXY_IP="${'$'}(getent ahostsv4 "${'$'}PROXY_HOST" | awk '{print ${'$'}1; exit}')"
        [ -n "${'$'}PROXY_IP" ] || PROXY_IP="${'$'}PROXY_HOST"
        wdtt_progress 0.55 "Отключаю прежний внешний выход TARVIS..."
        wdtt_clear_external_out
        wdtt_progress 0.65 "Записываю настройки внешнего прокси..."
        cat >/etc/wdtt/redsocks.conf <<EOF
        base {
          log_debug = off;
          log_info = on;
          log = "file:/var/log/wdtt-redsocks.log";
          daemon = on;
          redirector = iptables;
        }
        redsocks {
          local_ip = 0.0.0.0;
          local_port = 12345;
          ip = ${'$'}PROXY_IP;
          port = ${'$'}PROXY_PORT;
          type = ${'$'}REDSOCKS_TYPE;
        EOF
        if [ -n "${'$'}PROXY_LOGIN" ]; then
          printf '  login = "%s";\n' "${'$'}PROXY_LOGIN_CONFIG" >>/etc/wdtt/redsocks.conf
          printf '  password = "%s";\n' "${'$'}PROXY_PASSWORD_CONFIG" >>/etc/wdtt/redsocks.conf
        fi
        cat >>/etc/wdtt/redsocks.conf <<EOF
        }
        EOF
        chmod 600 /etc/wdtt/redsocks.conf
        mkdir -p /usr/local/lib/wdtt
        command -v base64 >/dev/null 2>&1 || { echo WDTT_ERROR=external_proxy_helper_write_failed; exit 2; }
        printf '%s' ${shellQuote(routesScriptBase64)} | base64 -d >/usr/local/lib/wdtt/redsocks-routes ||
          { echo WDTT_ERROR=external_proxy_helper_write_failed; exit 2; }
        chmod 700 /usr/local/lib/wdtt/redsocks-routes
        wdtt_progress 0.76 "Настраиваю службу перенаправления TARVIS..."
        cat >/etc/systemd/system/wdtt-redsocks.service <<EOF
        [Unit]
        Description=TARVIS external proxy redirector
        After=network-online.target wdtt.service
        Wants=network-online.target

        [Service]
        Type=forking
        ExecStart=${'$'}REDSOCKS_BIN -c /etc/wdtt/redsocks.conf -p /run/wdtt-redsocks.pid
        ExecStartPost=/usr/local/lib/wdtt/redsocks-routes up ${'$'}PROXY_IP
        ExecStopPost=/usr/local/lib/wdtt/redsocks-routes down ${'$'}PROXY_IP
        PIDFile=/run/wdtt-redsocks.pid
        Restart=on-failure

        [Install]
        WantedBy=multi-user.target
        EOF
        systemctl daemon-reload
        wdtt_progress 0.84 "Запускаю службу внешнего TCP-прокси..."
        if ! systemctl enable wdtt-redsocks >/dev/null ||
           ! systemctl restart wdtt-redsocks >/dev/null ||
           ! systemctl is-active --quiet wdtt-redsocks; then
          journalctl -u wdtt-redsocks -n 30 --no-pager 2>/dev/null || true
          wdtt_clear_external_out
          wdtt_write_mode "direct" "rollback after external proxy service error"
          echo WDTT_ERROR=external_proxy_service_inactive
          exit 3
        fi
        wdtt_progress 0.92 "Направляю обычные TCP-подключения TARVIS через внешний TCP-прокси..."
        /usr/local/lib/wdtt/redsocks-routes up "${'$'}PROXY_IP" ||
          { echo WDTT_ERROR=external_proxy_route_install_failed; wdtt_clear_external_out; wdtt_write_mode "direct" "rollback after external proxy route error"; exit 3; }
        wdtt_progress 0.96 "Проверяю путь TARVIS через внешний TCP-прокси..."
        if ! wdtt_test_redsocks_path "${'$'}PROXY_IP"; then
          wdtt_clear_external_out
          wdtt_write_mode "direct" "rollback after external proxy error"
          exit 3
        fi
        wdtt_write_mode "external_proxy" "${'$'}PROXY_KIND://${'$'}PROXY_HOST:${'$'}PROXY_PORT"
        wdtt_progress 1.0 "Внешний TCP-прокси включён."
        echo "Внешний TCP-прокси включён для обычных TCP-подключений TARVIS-пользователей. UDP, QUIC и голосовой трафик через него не перенаправляются."
        echo "Подсеть клиентов TARVIS: ${'$'}WDTT_SUBNET"
        echo "Прокси: ${'$'}PROXY_KIND://${'$'}PROXY_HOST:${'$'}PROXY_PORT"
        """
    )
    return runRootScript(context, target, script, timeout = CMD_TIMEOUT)
}

internal fun deleteExternalProxyScript(): String = shellScript(
    outboundShellPrelude(),
    """
    MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
    echo "WDTT_PROGRESS|0.25|Останавливаю внешний TCP-прокси..."
    wdtt_clear_proxy_out
    echo "WDTT_PROGRESS|0.55|Удаляю службу и настройки внешнего прокси..."
    rm -f /etc/systemd/system/wdtt-redsocks.service \
      /etc/wdtt/redsocks.conf \
      /usr/local/lib/wdtt/redsocks-routes \
      /var/log/wdtt-redsocks.log \
      /run/wdtt-redsocks.pid
    systemctl daemon-reload 2>/dev/null || true
    if [ -f /etc/wdtt/outbound-profile.env ]; then
      tmp_profile=/etc/wdtt/outbound-profile.env.tmp
      grep -Ev '^(EXTERNAL_PROXY_KIND|EXTERNAL_PROXY_HOST_B64|EXTERNAL_PROXY_PORT|EXTERNAL_PROXY_LOGIN_B64|EXTERNAL_PROXY_PASSWORD_B64)=' \
        /etc/wdtt/outbound-profile.env >"${'$'}tmp_profile" 2>/dev/null || true
      chmod 600 "${'$'}tmp_profile"
      mv "${'$'}tmp_profile" /etc/wdtt/outbound-profile.env
    fi
    if [ "${'$'}MODE" = "external_proxy" ]; then
      wdtt_write_mode "direct" "прямой выход"
    fi
    EXTERNAL_REMOVE_LEFT=0
    systemctl is-active --quiet wdtt-redsocks 2>/dev/null && EXTERNAL_REMOVE_LEFT=1
    systemctl is-enabled --quiet wdtt-redsocks 2>/dev/null && EXTERNAL_REMOVE_LEFT=1
    [ -e /etc/systemd/system/wdtt-redsocks.service ] && EXTERNAL_REMOVE_LEFT=1
    [ -e /etc/wdtt/redsocks.conf ] && EXTERNAL_REMOVE_LEFT=1
    [ -e /usr/local/lib/wdtt/redsocks-routes ] && EXTERNAL_REMOVE_LEFT=1
    if command -v iptables >/dev/null 2>&1 &&
       { iptables -t nat -S WDTT_PROXY_OUT >/dev/null 2>&1 ||
         iptables -t nat -S PREROUTING 2>/dev/null | grep -q -- "-i ${'$'}WDTT_IFACE .* -j WDTT_PROXY_OUT"; }; then
      EXTERNAL_REMOVE_LEFT=1
    fi
    if [ "${'$'}EXTERNAL_REMOVE_LEFT" != 0 ]; then
      echo WDTT_ERROR=external_proxy_remove_failed
      exit 3
    fi
    echo "WDTT_PROGRESS|1.0|Настройки внешнего TCP-прокси удалены."
    echo "Служба, конфигурация, сохранённые реквизиты и правила внешнего TCP-прокси удалены."
    """
)

private suspend fun deleteExternalProxy(target: OutboundSshTarget): String =
    runCheckedRootScript(target, deleteExternalProxyScript(), timeout = 30000L)

internal fun validateWireGuardConfigText(config: String): Result<Unit> = runCatching {
    val raw = config.trim()
    require(raw.toByteArray(Charsets.UTF_8).size <= 64 * 1024) { "файл больше 64 КБ" }
    require('\u0000' !in raw) { "файл содержит недопустимые нулевые байты" }
    require(raw.contains(Regex("(?im)^\\s*\\[Interface]\\s*$"))) { "не найден раздел с настройками вашего WireGuard-клиента" }
    require(raw.contains(Regex("(?im)^\\s*PrivateKey\\s*=\\s*\\S+"))) { "в файле нет приватного ключа клиента" }
    require(raw.contains(Regex("(?im)^\\s*Address\\s*=\\s*\\S+"))) { "в файле нет адреса клиента" }
    require(raw.contains(Regex("(?im)^\\s*\\[Peer]\\s*$"))) { "не найден раздел с настройками удалённого сервера" }
    require(raw.contains(Regex("(?im)^\\s*PublicKey\\s*=\\s*\\S+"))) { "в файле нет публичного ключа удалённого сервера" }
    require(raw.contains(Regex("(?im)^\\s*Endpoint\\s*=\\s*\\S+"))) { "в файле нет адреса удалённого сервера" }
    require(raw.contains(Regex("(?im)^\\s*AllowedIPs\\s*=\\s*\\S+"))) { "в файле нет маршрутов для WireGuard" }
    require(!raw.contains(Regex("(?im)^\\s*(PreUp|PostUp|PreDown|PostDown)\\s*="))) {
        "команды запуска и остановки запрещены для безопасного импорта"
    }
    val interfaceKeys = setOf("privatekey", "address", "dns", "mtu", "table", "listenport")
    val peerKeys = setOf("publickey", "presharedkey", "allowedips", "endpoint", "persistentkeepalive")
    var section = ""
    var interfaceCount = 0
    var peerCount = 0
    raw.lineSequence().forEachIndexed { index, sourceLine ->
        val line = sourceLine.trim()
        if (line.isBlank() || line.startsWith("#") || line.startsWith(";")) return@forEachIndexed
        if (line.startsWith("[") && line.endsWith("]")) {
            section = line.substring(1, line.length - 1).trim().lowercase(Locale.ROOT)
            when (section) {
                "interface" -> interfaceCount++
                "peer" -> peerCount++
                else -> throw IllegalArgumentException("неподдерживаемый раздел в строке ${index + 1}")
            }
            return@forEachIndexed
        }
        val separator = line.indexOf('=')
        require(separator in 1 until line.lastIndex) { "неверная строка ${index + 1}" }
        val key = line.substring(0, separator).trim().lowercase(Locale.ROOT)
        val value = line.substring(separator + 1).trim()
        require(value.isNotBlank()) { "пустое значение в строке ${index + 1}" }
        val allowed = when (section) {
            "interface" -> interfaceKeys
            "peer" -> peerKeys
            else -> emptySet()
        }
        require(key in allowed) { "параметр ${line.substring(0, separator).trim()} не разрешён для безопасного импорта" }
        if (key == "mtu") {
            val mtuValue = value.toIntOrNull()
            require(mtuValue != null && mtuValue in 576..9000) { "MTU должен быть от 576 до 9000" }
        }
        if (key == "endpoint") {
            val port = value.substringAfterLast(':', "").toIntOrNull()
            require(port != null && port in 1..65535 && !value.any(Char::isWhitespace)) { "Endpoint должен содержать адрес и порт от 1 до 65535" }
        }
    }
    require(interfaceCount == 1) { "должен быть ровно один раздел [Interface]" }
    require(peerCount == 1) { "должен быть ровно один раздел [Peer]" }
    val allowedIps = Regex("(?im)^\\s*AllowedIPs\\s*=\\s*(.+)$")
        .find(raw)?.groupValues?.getOrNull(1).orEmpty()
        .split(',').map(String::trim)
    require("0.0.0.0/0" in allowedIps) { "для выходного VPN в AllowedIPs должен быть маршрут 0.0.0.0/0" }
}

internal fun sanitizeWireGuardConfigForWdttExit(config: String): String {
    validateWireGuardConfigText(config).getOrThrow()
    val lines = config.trim().lines()
    val out = mutableListOf<String>()
    var inInterface = false
    var tableInserted = false
    lines.forEach { line ->
        val trimmed = line.trim()
        if (trimmed.equals("[Interface]", ignoreCase = true)) {
            inInterface = true
            tableInserted = false
            out += "[Interface]"
            return@forEach
        }
        if (trimmed.startsWith("[") && trimmed.endsWith("]")) {
            if (inInterface && !tableInserted) {
                out += "Table = off"
                tableInserted = true
            }
            inInterface = false
            out += trimmed
            return@forEach
        }
        if (trimmed.startsWith("Table", ignoreCase = true) ||
            trimmed.startsWith("DNS", ignoreCase = true)
        ) return@forEach
        if (trimmed.startsWith("PreUp", ignoreCase = true) ||
            trimmed.startsWith("PostUp", ignoreCase = true) ||
            trimmed.startsWith("PreDown", ignoreCase = true) ||
            trimmed.startsWith("PostDown", ignoreCase = true)
        ) return@forEach
        out += line
    }
    if (inInterface && !tableInserted) out += "Table = off"
    return out.joinToString("\n").trim() + "\n"
}

internal fun wireGuardPolicyScript(mode: String, detail: String): String = shellScript(
    outboundShellPrelude(),
    wireGuardExitDiagnosticFunctions(),
    if (mode == "warp_free") freeWarpProgressFunctions() else "",
    """
    [ -d /sys/class/net/"${'$'}WDTT_IFACE" ] || { echo WDTT_ERROR=wdtt_iface_not_found; exit 2; }
    command -v wg-quick >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_tools_required; exit 2; }
    command -v iptables >/dev/null 2>&1 || { echo WDTT_ERROR=iptables_required; exit 2; }
    sed -i -E '/^[[:space:]]*DNS[[:space:]]*=/Id' /etc/wireguard/wg-wdtt-exit.conf
    echo "WDTT_PROGRESS|0.72|Отключаю прежний внешний выход TARVIS..."
    wdtt_clear_external_out
    ${if (mode == "warp_free") "WARP_SETUP_APPLIED=1" else ""}
    echo "WDTT_PROGRESS|0.78|Создаю постоянную службу WireGuard-выхода..."
    mkdir -p /usr/local/lib/wdtt /etc/wdtt-plus/wg-exit
    printf '%s\n' ${shellQuote(mode)} >"${'$'}WDTT_WG_OWNER_FILE"
    printf '%s\n' ${shellQuote(mode)} >"${'$'}WDTT_WG_CONFIG_OWNER_FILE"
    chmod 600 "${'$'}WDTT_WG_OWNER_FILE"
    chmod 600 "${'$'}WDTT_WG_CONFIG_OWNER_FILE"
    cat >/usr/local/lib/wdtt/wg-exit-up <<'WDTT_WG_UP'
    #!/bin/sh
    set -eu
    WDTT_IFACE=wdtt0
    WDTT_WG_IFACE=wg-wdtt-exit
    WDTT_TABLE=100
    WDTT_SUBNET="${'$'}(ip -4 route show dev "${'$'}WDTT_IFACE" scope link 2>/dev/null | awk '{print ${'$'}1; exit}')"
    [ -n "${'$'}WDTT_SUBNET" ] || WDTT_SUBNET=10.66.66.0/24
    wdtt_wg_up_cleanup() {
      status="${'$'}?"
      trap - 0
      if [ "${'$'}status" -ne 0 ]; then
        set +e
        while iptables -D FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}WDTT_WG_IFACE" -s "${'$'}WDTT_SUBNET" -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
        while iptables -D FORWARD -i "${'$'}WDTT_WG_IFACE" -o "${'$'}WDTT_IFACE" -d "${'$'}WDTT_SUBNET" -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
        iptables -t nat -D POSTROUTING -s "${'$'}WDTT_SUBNET" -o "${'$'}WDTT_WG_IFACE" -m comment --comment WDTT_EXIT -j MASQUERADE 2>/dev/null
        while ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TABLE" priority 100 2>/dev/null; do :; done
        ip route flush table "${'$'}WDTT_TABLE" 2>/dev/null
        wg-quick down "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1 || ip link delete "${'$'}WDTT_WG_IFACE" 2>/dev/null
      fi
      exit "${'$'}status"
    }
    trap wdtt_wg_up_cleanup 0
    wg-quick down "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1 || true
    ${if (mode == "warp_free") freeWarpStartupFunctions().replace("\n", "\n    ") + "\n    wdtt_warp_start /etc/wireguard/wg-wdtt-exit.conf /etc/wdtt-plus/warp /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf" else "wg-quick up \"${'$'}WDTT_WG_IFACE\""}
    ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TABLE" priority 100 2>/dev/null || true
    ip rule add from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TABLE" priority 100
    ip route replace default dev "${'$'}WDTT_WG_IFACE" table "${'$'}WDTT_TABLE"
    iptables -t nat -C POSTROUTING -s "${'$'}WDTT_SUBNET" -o "${'$'}WDTT_WG_IFACE" -m comment --comment WDTT_EXIT -j MASQUERADE 2>/dev/null || \
      iptables -t nat -A POSTROUTING -s "${'$'}WDTT_SUBNET" -o "${'$'}WDTT_WG_IFACE" -m comment --comment WDTT_EXIT -j MASQUERADE
    while iptables -D FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}WDTT_WG_IFACE" -s "${'$'}WDTT_SUBNET" -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
    while iptables -D FORWARD -i "${'$'}WDTT_WG_IFACE" -o "${'$'}WDTT_IFACE" -d "${'$'}WDTT_SUBNET" -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
    iptables -I FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}WDTT_WG_IFACE" -s "${'$'}WDTT_SUBNET" -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT
    iptables -I FORWARD -i "${'$'}WDTT_WG_IFACE" -o "${'$'}WDTT_IFACE" -d "${'$'}WDTT_SUBNET" -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT
    trap - 0
    WDTT_WG_UP
    cat >/usr/local/lib/wdtt/wg-exit-down <<'WDTT_WG_DOWN'
    #!/bin/sh
    WDTT_IFACE=wdtt0
    WDTT_WG_IFACE=wg-wdtt-exit
    WDTT_TABLE=100
    WDTT_SUBNET="${'$'}(ip -4 route show dev "${'$'}WDTT_IFACE" scope link 2>/dev/null | awk '{print ${'$'}1; exit}')"
    [ -n "${'$'}WDTT_SUBNET" ] || WDTT_SUBNET=10.66.66.0/24
    while iptables -D FORWARD -i "${'$'}WDTT_IFACE" -o "${'$'}WDTT_WG_IFACE" -s "${'$'}WDTT_SUBNET" -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
    while iptables -D FORWARD -i "${'$'}WDTT_WG_IFACE" -o "${'$'}WDTT_IFACE" -d "${'$'}WDTT_SUBNET" -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FORWARD -j ACCEPT 2>/dev/null; do :; done
    iptables -t nat -D POSTROUTING -s "${'$'}WDTT_SUBNET" -o "${'$'}WDTT_WG_IFACE" -m comment --comment WDTT_EXIT -j MASQUERADE 2>/dev/null || true
    ip rule del from "${'$'}WDTT_SUBNET" table "${'$'}WDTT_TABLE" priority 100 2>/dev/null || true
    ip route flush table "${'$'}WDTT_TABLE" 2>/dev/null || true
    wg-quick down "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1 || true
    WDTT_WG_DOWN
    chmod 700 /usr/local/lib/wdtt/wg-exit-up /usr/local/lib/wdtt/wg-exit-down
    cat >/etc/systemd/system/wdtt-wg-exit.service <<'WDTT_WG_SERVICE'
    [Unit]
    Description=TARVIS policy-routed WireGuard exit
    After=network-online.target wdtt.service
    Wants=network-online.target

    [Service]
    Type=oneshot
    RemainAfterExit=yes
    ExecStart=/usr/local/lib/wdtt/wg-exit-up
    ExecStop=/usr/local/lib/wdtt/wg-exit-down

    [Install]
    WantedBy=multi-user.target
    WDTT_WG_SERVICE
    systemctl daemon-reload
    echo ${shellQuote(if (mode == "warp_free") "WDTT_PROGRESS|0.84|Запускаю WARP с автоматическим выбором IPv4/IPv6..." else "WDTT_PROGRESS|0.84|Поднимаю WireGuard-интерфейс и маршруты TARVIS...")}
    WG_EXIT_START_AT="${'$'}(date -u '+%Y-%m-%d %H:%M:%S UTC')"
    if ! ${if (mode == "warp_free") "wdtt_warp_service_action 0.84 /tmp/wdtt-wg-exit-start.log enable --now wdtt-wg-exit.service" else "systemctl enable --now wdtt-wg-exit.service >/tmp/wdtt-wg-exit-start.log 2>&1"} ||
       ! systemctl is-active --quiet wdtt-wg-exit.service; then
      echo "WDTT_PROGRESS|0.84|Запуск не завершён. Разбираю причину и очищаю частичные настройки..."
      echo "WireGuard-служба не запустилась; очищаю частично созданный интерфейс и маршруты."
      wdtt_wg_capture_start_failure "${'$'}WG_EXIT_START_AT"
      WG_START_LOG="${'$'}(tail -n 12 /tmp/wdtt-wg-exit-start.log 2>/dev/null | wdtt_wg_sanitize_log)"
      systemctl disable --now wdtt-wg-exit.service 2>/dev/null || true
      /usr/local/lib/wdtt/wg-exit-down >/dev/null 2>&1 || true
      ip link delete "${'$'}WDTT_WG_IFACE" 2>/dev/null || true
      systemctl reset-failed wdtt-wg-exit.service 2>/dev/null || true
      wdtt_write_mode "direct" "rollback after WireGuard service start error"
      rm -f "${'$'}WDTT_WG_OWNER_FILE"
      rm -f /tmp/wdtt-wg-exit-start.log
      echo "WDTT_ERROR=${'$'}WDTT_WG_FAILURE_CODE"
      wdtt_wg_print_start_failure
      printf '%s\n' "${'$'}WG_START_LOG"
      exit 3
    fi
    rm -f /tmp/wdtt-wg-exit-start.log
    if [ ${shellQuote(mode)} != warp_free ]; then
      TEST_SOURCE="${'$'}(wdtt_test_source)"
      if ! wdtt_routed_public_ip "${'$'}TEST_SOURCE" "${'$'}WDTT_WG_IFACE" >/dev/null; then
        wdtt_clear_wireguard_out
        wdtt_write_mode direct "rollback after WireGuard route check error"
        echo WDTT_ERROR=wireguard_exit_check_failed
        exit 3
      fi
    fi
    echo ${shellQuote(if (mode == "warp_free") "WDTT_PROGRESS|0.90|Маршруты WARP созданы. Сохраняю режим перед проверкой трафика..." else "WDTT_PROGRESS|0.95|Сохраняю новый режим выхода TARVIS...")}
    wdtt_write_mode ${shellQuote(mode)} ${shellQuote(detail)}
    sleep 1
    if [ ${shellQuote(mode)} != warp_free ]; then
      echo "WDTT_PROGRESS|1.0|WireGuard-выход включён."
      echo "Выход через WireGuard включён только для TARVIS-пользователей."
      echo "Подсеть клиентов TARVIS: ${'$'}WDTT_SUBNET"
      wg show "${'$'}WDTT_WG_IFACE" | sed -E 's/(private key: ).*/\1(скрыт)/' || true
    fi
    """
)

private fun freeWarpWatchdogInstallScript(): String = """
    echo "WDTT_PROGRESS|0.92|Настраиваю автоматическую проверку и восстановление WARP..."
    mkdir -p /usr/local/lib/wdtt /etc/wdtt-plus/warp
    cat >/usr/local/lib/wdtt/warp-watchdog <<'WDTT_WARP_WATCHDOG'
    #!/bin/sh
    set -u
    ${outboundProbeFunctions().replace("\n", "\n    ")}
    MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
    [ "${'$'}MODE" = warp_free ] || exit 0
    STATE_DIR=/etc/wdtt-plus/warp
    IFACE=wg-wdtt-exit
    TEST_SOURCE="${'$'}(ip -4 -o addr show dev wdtt0 scope global 2>/dev/null | awk '{split(${'$'}4, value, "/"); print value[1]; exit}')"
    check_warp() {
      [ -n "${'$'}TEST_SOURCE" ] || return 1
      trace="${'$'}(wdtt_routed_https "${'$'}TEST_SOURCE" "wg-wdtt-exit" https://www.cloudflare.com/cdn-cgi/trace || true)"
      printf '%s\n' "${'$'}trace" | grep -Eq '^warp=(on|plus)${'$'}'
    }
    write_state() {
      status="${'$'}1"
      printf 'STATUS=%s\nCHECKED_AT=%s\n' "${'$'}status" "${'$'}(date -Is)" >"${'$'}STATE_DIR/health.env"
      chmod 600 "${'$'}STATE_DIR/health.env"
    }
    if check_warp; then
      write_state healthy
      exit 0
    fi
    systemctl restart wdtt-wg-exit.service >/dev/null 2>&1 || true
    sleep 8
    if check_warp; then
      write_state recovered
      exit 0
    fi
    write_state failed
    exit 1
    WDTT_WARP_WATCHDOG
    chmod 700 /usr/local/lib/wdtt/warp-watchdog
    cat >/etc/systemd/system/wdtt-warp-watchdog.service <<'WDTT_WARP_WATCHDOG_SERVICE'
    [Unit]
    Description=TARVIS free WARP health check
    After=network-online.target wdtt-wg-exit.service

    [Service]
    Type=oneshot
    ExecStart=/usr/local/lib/wdtt/warp-watchdog
    WDTT_WARP_WATCHDOG_SERVICE
    cat >/etc/systemd/system/wdtt-warp-watchdog.timer <<'WDTT_WARP_WATCHDOG_TIMER'
    [Unit]
    Description=Check TARVIS free WARP every five minutes

    [Timer]
    OnBootSec=2min
    OnUnitActiveSec=5min
    RandomizedDelaySec=30
    Persistent=true

    [Install]
    WantedBy=timers.target
    WDTT_WARP_WATCHDOG_TIMER
    systemctl daemon-reload
""".trimIndent()

internal fun freeWarpAutoTuneScript(): String = """
    ${freeWarpProfileFunctions()}
    ${wireGuardExitDiagnosticFunctions()}
    ${freeWarpProgressFunctions()}
    WARP_LAST_REASON=""
    WARP_LAST_ERROR=""
    WARP_LAST_SERVICE_DIAGNOSTICS=""
    WARP_SESSION_FAMILY=auto
    WARP_LAST_STATE=""
    WARP_LAST_HANDSHAKE=""
    WARP_LAST_EXIT_IP=""
    WARP_SELECTED_MTU=""
    WARP_SELECTED_ENDPOINT=""
    WARP_ENDPOINT_CANDIDATES=""
    WARP_ENDPOINT_COUNT=0
    WARP_MTU_CANDIDATES=""

    wdtt_warp_endpoint_valid() {
      local value="${'$'}1"
      local port
      [ -n "${'$'}value" ] || return 1
      printf '%s' "${'$'}value" | grep -Eq '^[A-Za-z0-9._-]+:[0-9]{1,5}${'$'}' || return 1
      port="${'$'}{value##*:}"
      [ "${'$'}port" -ge 1 ] 2>/dev/null && [ "${'$'}port" -le 65535 ] || return 1
      return 0
    }

    wdtt_warp_add_endpoint() {
      local candidate="${'$'}1"
      wdtt_warp_endpoint_valid "${'$'}candidate" || return 0
      case " ${'$'}WARP_ENDPOINT_CANDIDATES " in
        *" ${'$'}candidate "*) return 0;;
      esac
      [ "${'$'}WARP_ENDPOINT_COUNT" -lt 10 ] || return 0
      WARP_ENDPOINT_CANDIDATES="${'$'}WARP_ENDPOINT_CANDIDATES ${'$'}candidate"
      WARP_ENDPOINT_COUNT=${'$'}((WARP_ENDPOINT_COUNT + 1))
    }

    wdtt_warp_profile_endpoint() {
      awk -F= 'tolower(${'$'}1) ~ /^[[:space:]]*endpoint[[:space:]]*${'$'}/ { value=${'$'}2; sub(/^[[:space:]]*/, "", value); sub(/[[:space:]]*${'$'}/, "", value); print value; exit }' "${'$'}RAW_PROFILE"
    }

    wdtt_warp_build_endpoint_candidates() {
      local original host port p ip
      WARP_ENDPOINT_CANDIDATES=""
      WARP_ENDPOINT_COUNT=0
      original="${'$'}(wdtt_warp_profile_endpoint || true)"
      wdtt_warp_add_endpoint "${'$'}original"
      wdtt_warp_add_endpoint "engage.cloudflareclient.com:2408"
      wdtt_warp_add_endpoint "engage.cloudflareclient.com:500"
      if wdtt_warp_endpoint_valid "${'$'}original"; then
        host="${'$'}{original%:*}"
        port="${'$'}{original##*:}"
        for p in "${'$'}port" 2408 500 1701 4500; do
          wdtt_warp_add_endpoint "${'$'}host:${'$'}p"
        done
        if command -v getent >/dev/null 2>&1; then
          for ip in ${'$'}(getent ahostsv4 "${'$'}host" 2>/dev/null | awk '{print ${'$'}1}' | grep -E '^[0-9.]+${'$'}' | awk '!seen[${'$'}0]++' | head -n 4); do
            for p in 2408 500; do
              wdtt_warp_add_endpoint "${'$'}ip:${'$'}p"
            done
          done
        fi
      fi
      wdtt_warp_add_endpoint "162.159.192.1:2408"
      wdtt_warp_add_endpoint "162.159.193.1:2408"
      wdtt_warp_add_endpoint "162.159.192.1:500"
      wdtt_warp_add_endpoint "162.159.193.1:500"
    }

    wdtt_warp_add_mtu() {
      local value="${'$'}1"
      printf '%s' "${'$'}value" | grep -Eq '^(12[89][0-9]|1[3-4][0-9][0-9]|1500)${'$'}' || return 0
      case " ${'$'}WARP_MTU_CANDIDATES " in
        *" ${'$'}value "*) return 0;;
      esac
      WARP_MTU_CANDIDATES="${'$'}WARP_MTU_CANDIDATES ${'$'}value"
    }

    wdtt_warp_build_mtu_candidates() {
      local value
      WARP_MTU_CANDIDATES=""
      for value in "${'$'}WARP_MTU" 1420 1392 1360 1280; do
        wdtt_warp_add_mtu "${'$'}value"
      done
    }

    wdtt_warp_write_profile() {
      local mtu="${'$'}1"
      local endpoint="${'$'}2"
      local family="${'$'}{3:-${'$'}WARP_SESSION_FAMILY}"
      local tmp
      printf '%s' "${'$'}mtu" | grep -Eq '^(12[89][0-9]|1[3-4][0-9][0-9]|1500)${'$'}' || { WARP_LAST_REASON="invalid_mtu"; return 2; }
      wdtt_warp_endpoint_valid "${'$'}endpoint" || { WARP_LAST_REASON="invalid_endpoint"; return 2; }
      tmp="${'$'}(mktemp "${'$'}SAFE_PROFILE.XXXXXX")" || return 2
      wdtt_warp_render_profile "${'$'}RAW_PROFILE" "${'$'}tmp" "${'$'}mtu" "${'$'}endpoint" "${'$'}family" || return 2
      grep -Eq '^[[:space:]]*\[Interface\][[:space:]]*${'$'}' "${'$'}tmp" || { rm -f "${'$'}tmp"; WARP_LAST_REASON="profile_without_interface"; return 2; }
      grep -Eq '^[[:space:]]*\[Peer\][[:space:]]*${'$'}' "${'$'}tmp" || { rm -f "${'$'}tmp"; WARP_LAST_REASON="profile_without_peer"; return 2; }
      grep -Eq '^[[:space:]]*PrivateKey[[:space:]]*=' "${'$'}tmp" || { rm -f "${'$'}tmp"; WARP_LAST_REASON="profile_without_private_key"; return 2; }
      grep -Eq '^[[:space:]]*Endpoint[[:space:]]*=[[:space:]]*[^[:space:]]+:[0-9]+' "${'$'}tmp" || { rm -f "${'$'}tmp"; WARP_LAST_REASON="profile_without_endpoint"; return 2; }
      grep -Eq '^[[:space:]]*AllowedIPs[[:space:]]*=.*0\.0\.0\.0/0' "${'$'}tmp" || { rm -f "${'$'}tmp"; WARP_LAST_REASON="profile_without_default_route"; return 2; }
      ! grep -Eqi '^[[:space:]]*(DNS|PreUp|PostUp|PreDown|PostDown)[[:space:]]*=' "${'$'}tmp" || { rm -f "${'$'}tmp"; WARP_LAST_REASON="profile_has_unsafe_lines"; return 2; }
      wdtt_warp_profile_progress 0.97 /etc/wireguard/wg-wdtt-exit.conf
      chmod 600 "${'$'}tmp"
      install -m 600 "${'$'}tmp" /etc/wireguard/wg-wdtt-exit.conf
      install -m 600 "${'$'}tmp" /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
      mv -f "${'$'}tmp" "${'$'}SAFE_PROFILE"
    }

    wdtt_warp_trace_state() {
      printf '%s\n' "${'$'}1" | sed -n 's/^warp=//p' | head -n 1
    }

    wdtt_warp_latest_handshake() {
      wg show "${'$'}WDTT_WG_IFACE" latest-handshakes 2>/dev/null | awk '{print ${'$'}2}' | sort -nr | head -n 1
    }

    wdtt_warp_check_current() {
      local source="${'$'}1"
      local trace
      [ -n "${'$'}source" ] || { WARP_LAST_REASON="wdtt_test_source_missing"; return 1; }
      trace="${'$'}(wdtt_routed_https "${'$'}source" "wg-wdtt-exit" https://www.cloudflare.com/cdn-cgi/trace || true)"
      WARP_LAST_STATE="${'$'}(wdtt_warp_trace_state "${'$'}trace")"
      WARP_LAST_HANDSHAKE="${'$'}(wdtt_warp_latest_handshake || true)"
      case "${'$'}WARP_LAST_STATE" in
        on|plus) return 0;;
      esac
      if [ -z "${'$'}trace" ]; then
        WARP_LAST_REASON="trace_empty"
      elif [ -n "${'$'}WARP_LAST_STATE" ]; then
        WARP_LAST_REASON="trace_warp_${'$'}WARP_LAST_STATE"
      else
        WARP_LAST_REASON="trace_without_warp_state"
      fi
      return 1
    }

    wdtt_warp_save_selected() {
      local endpoint_safe
      endpoint_safe="${'$'}(printf '%s' "${'$'}WARP_SELECTED_ENDPOINT" | tr -cd 'A-Za-z0-9._:-')"
      printf 'WARP_MTU=%s\nWARP_ENDPOINT=%s\nWARP_STATE=%s\nCHECKED_AT=%s\n' \
        "${'$'}WARP_SELECTED_MTU" "${'$'}endpoint_safe" "${'$'}WARP_LAST_STATE" "${'$'}(date -Is)" >"${'$'}WARP_DIR/selected.env"
      printf 'STATUS=healthy\nCHECKED_AT=%s\n' "${'$'}(date -Is)" >"${'$'}WARP_DIR/health.env"
      chmod 600 "${'$'}WARP_DIR/selected.env" "${'$'}WARP_DIR/health.env"
    }

    wdtt_warp_try_candidate() {
      local mtu="${'$'}1"
      local endpoint="${'$'}2"
      local source="${'$'}3"
      local attempt started_at service_status
      WARP_LAST_ERROR=""
      WARP_LAST_SERVICE_DIAGNOSTICS=""
      echo "WDTT_PROGRESS|0.97|Пробую WARP: MTU ${'$'}mtu, endpoint ${'$'}endpoint..."
      if ! wdtt_warp_write_profile "${'$'}mtu" "${'$'}endpoint"; then
        [ "${'$'}WARP_LAST_REASON" != profile_without_ipv4_address_or_default_route ] || WARP_LAST_ERROR=warp_profile_ipv4_required
        return 1
      fi
      started_at="${'$'}(date -u '+%Y-%m-%d %H:%M:%S UTC')"
      service_status=0
      wdtt_warp_service_action 0.97 /dev/null restart wdtt-wg-exit.service || service_status=${'$'}?
      if [ "${'$'}service_status" != 0 ]; then
        wdtt_wg_capture_start_failure "${'$'}started_at"
        case "${'$'}WDTT_WG_FAILURE_CODE" in
          wireguard_exit_ipv6_disabled|wireguard_exit_ipv6_unavailable)
            if [ "${'$'}WARP_PROFILE_FAMILY" = dual ]; then
              echo "WDTT_PROGRESS|0.97|Сервер отклонил IPv6. Автоматически продолжаю включение WARP с IPv4..."
              WARP_SESSION_FAMILY=ipv4
              wdtt_warp_write_profile "${'$'}mtu" "${'$'}endpoint" ipv4 || return 1
              started_at="${'$'}(date -u '+%Y-%m-%d %H:%M:%S UTC')"
              service_status=0
              wdtt_warp_service_action 0.97 /dev/null restart wdtt-wg-exit.service || service_status=${'$'}?
              [ "${'$'}service_status" = 0 ] || wdtt_wg_capture_start_failure "${'$'}started_at"
            fi
            ;;
        esac
      fi
      if [ "${'$'}service_status" != 0 ]; then
        WARP_LAST_ERROR="${'$'}WDTT_WG_FAILURE_CODE"
        WARP_LAST_SERVICE_DIAGNOSTICS="${'$'}(wdtt_wg_print_start_failure)"
        WARP_LAST_REASON="${'$'}WDTT_WG_FAILURE_CODE"
        return 1
      fi
      if grep -Eq '^Address[[:space:]]*=.*:' /etc/wireguard/wg-wdtt-exit.conf; then
        WARP_PROFILE_FAMILY=dual
        WARP_PROFILE_REASON=ipv6_start_accepted
      elif [ "${'$'}WARP_PROFILE_FAMILY" = dual ]; then
        # A newer installed helper may have adapted the profile during this restart.
        WARP_PROFILE_FAMILY=ipv4
        WARP_PROFILE_REASON=ipv6_start_failed
      fi
      wdtt_warp_save_family_state "${'$'}WARP_DIR" || return 1
      echo "WDTT_PROGRESS|0.97|Проверяю HTTPS через WARP и подтверждение Cloudflare..."
      sleep 3
      if ! wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1; then
        WARP_LAST_REASON="wireguard_not_active"
        return 1
      fi
      for attempt in 1 2; do
        if wdtt_warp_check_current "${'$'}source"; then
          WARP_SELECTED_MTU="${'$'}mtu"
          WARP_SELECTED_ENDPOINT="${'$'}endpoint"
          WARP_LAST_EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}source" "wg-wdtt-exit" || true)"
          wdtt_warp_save_selected
          return 0
        fi
        [ "${'$'}attempt" = 2 ] || echo "WDTT_PROGRESS|0.97|WARP пока не подтвердил выход. Повторяю проверку автоматически..."
        [ "${'$'}attempt" = 2 ] || sleep 4
      done
      return 1
    }

    wdtt_warp_fatal_error() {
      case "${'$'}WARP_LAST_ERROR" in
        warp_profile_ipv4_required|wireguard_exit_ipv6_disabled|wireguard_exit_ipv6_unavailable|wireguard_exit_not_supported|wireguard_exit_config_invalid) return 0;;
        *) return 1;;
      esac
    }

    wdtt_warp_autotune() {
      local source primary mtu endpoint attempted
      source="${'$'}(wdtt_test_source)"
      [ -n "${'$'}source" ] || { WARP_LAST_REASON="wdtt_test_source_missing"; return 1; }
      primary="${'$'}(wdtt_warp_profile_endpoint || true)"
      wdtt_warp_build_mtu_candidates
      wdtt_warp_build_endpoint_candidates
      [ -n "${'$'}WARP_ENDPOINT_CANDIDATES" ] || { WARP_LAST_REASON="no_endpoint_candidates"; return 1; }
      attempted=0
      if wdtt_warp_endpoint_valid "${'$'}primary"; then
        for mtu in ${'$'}WARP_MTU_CANDIDATES; do
          attempted=${'$'}((attempted + 1))
          wdtt_warp_try_candidate "${'$'}mtu" "${'$'}primary" "${'$'}source" && return 0
          wdtt_warp_fatal_error && return 1
        done
      fi
      for endpoint in ${'$'}WARP_ENDPOINT_CANDIDATES; do
        [ "${'$'}endpoint" = "${'$'}primary" ] && continue
        attempted=${'$'}((attempted + 1))
        wdtt_warp_try_candidate "1280" "${'$'}endpoint" "${'$'}source" && return 0
        wdtt_warp_fatal_error && return 1
      done
      WARP_LAST_REASON="${'$'}{WARP_LAST_REASON:-all_candidates_failed}; attempts=${'$'}attempted"
      return 1
    }
""".trimIndent()

private suspend fun updateWgcfTool(context: Context, target: OutboundSshTarget): String =
    runRootScript(
        context = context,
        target = target,
        script = shellScript(
            outboundShellPrelude(),
            wgcfToolManagementScript(),
            """
            echo "WDTT_PROGRESS|0.15|Проверяю архитектуру и инструменты загрузки..."
            wdtt_install_wireguard_tools || true
            echo "WDTT_PROGRESS|0.45|Проверяю свежий выпуск wgcf и контрольную сумму..."
            wdtt_install_or_update_wgcf
            echo "WDTT_PROGRESS|1.0|Проверка обновления wgcf завершена."
            """
        ),
        timeout = 8 * 60 * 1000L
    )

internal fun buildFreeWarpInstallScript(mtu: Int = 1280): String {
    require(mtu in 1280..1500) { "MTU WARP должен быть от 1280 до 1500" }
    return shellScript(
        "WARP_MTU=$mtu",
        outboundShellPrelude(),
        wgcfToolManagementScript(),
        freeWarpAutoTuneScript(),
        """
        echo "WDTT_PROGRESS|0.08|Проверяю сервер и устанавливаю WireGuard-инструменты..."
        [ -d /sys/class/net/"${'$'}WDTT_IFACE" ] || { echo WDTT_ERROR=wdtt_iface_not_found; exit 2; }
        wdtt_install_wireguard_tools || true
        command -v wg-quick >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_tools_required; exit 2; }
        WARP_DIR=/etc/wdtt-plus/warp
        mkdir -p "${'$'}WARP_DIR"
        chmod 700 "${'$'}WARP_DIR"
        WARP_INSTALL_TMP="${'$'}(mktemp -d "${'$'}WARP_DIR/install.XXXXXX")"
        WARP_SETUP_APPLIED=0
        wdtt_warp_install_cleanup() {
          local status="${'$'}?"
          trap - EXIT
          if [ "${'$'}status" != 0 ] && [ "${'$'}WARP_SETUP_APPLIED" = 1 ]; then
            echo "WDTT_PROGRESS|0.97|Включение WARP не завершено. Возвращаю прямой выход..."
            systemctl disable --now wdtt-warp-watchdog.timer 2>/dev/null || true
            wdtt_clear_wireguard_out || true
            wdtt_write_mode direct "rollback after WARP setup error" || true
          fi
          rm -rf "${'$'}WARP_INSTALL_TMP"
          exit "${'$'}status"
        }
        trap wdtt_warp_install_cleanup EXIT
        echo "WDTT_PROGRESS|0.24|Проверяю выпуск и SHA-256 инструмента wgcf..."
        wdtt_install_or_update_wgcf
        WARP_DIR=/etc/wdtt-plus/warp
        ACCOUNT="${'$'}WARP_DIR/wgcf-account.toml"
        RAW_PROFILE="${'$'}WARP_DIR/wgcf-profile.raw.conf"
        SAFE_PROFILE="${'$'}WARP_DIR/wgcf-profile.conf"
        mkdir -p "${'$'}WARP_DIR" /etc/wireguard /etc/wdtt-plus/wg-exit
        chmod 700 "${'$'}WARP_DIR"
        umask 077
        echo "WDTT_PROGRESS|0.38|Проверяю сохранённую регистрацию WARP..."
        NEED_REGISTER=0
        if [ -e "${'$'}ACCOUNT" ] || [ -L "${'$'}ACCOUNT" ]; then
          [ -f "${'$'}ACCOUNT" ] && [ ! -L "${'$'}ACCOUNT" ] || { echo WDTT_ERROR=warp_account_invalid; exit 3; }
          echo "Использую сохранённую регистрацию WARP; новая не создаётся."
        else NEED_REGISTER=1; fi
        if [ "${'$'}NEED_REGISTER" = 1 ]; then
          echo "WDTT_PROGRESS|0.46|Регистрирую бесплатный профиль Cloudflare WARP..."
          if ! /usr/local/bin/wgcf --config "${'$'}ACCOUNT" register --accept-tos --name "TARVIS" --model "TARVIS Server" >"${'$'}WARP_INSTALL_TMP/register.log" 2>&1; then
            if [ ! -f "${'$'}ACCOUNT" ] || [ -L "${'$'}ACCOUNT" ]; then
              REGISTER_ERROR="${'$'}(wdtt_wgcf_registration_error "${'$'}WARP_INSTALL_TMP/register.log")"
              echo "WDTT_ERROR=${'$'}REGISTER_ERROR"
              exit 3
            fi
            echo "Регистрация сохранена, но wgcf не завершил все проверки. Проверяю генерацию профиля без повторной регистрации."
          fi
        fi
        chmod 600 "${'$'}ACCOUNT"
        echo "WDTT_PROGRESS|0.56|Создаю WireGuard-профиль WARP..."
        GENERATED_PROFILE="${'$'}WARP_INSTALL_TMP/generated.conf"
        wdtt_wgcf_generate /usr/local/bin/wgcf "${'$'}ACCOUNT" "${'$'}GENERATED_PROFILE" >"${'$'}WARP_INSTALL_TMP/generate.log" 2>&1 || {
          echo WDTT_ERROR=warp_profile_generation_failed
          echo "Сохранённая регистрация и прежний профиль WARP оставлены без замены."
          tail -n 8 "${'$'}WARP_INSTALL_TMP/generate.log" | wdtt_wg_sanitize_log
          exit 3
        }
        wdtt_wgcf_validate_profile "${'$'}GENERATED_PROFILE" || { echo WDTT_ERROR=warp_profile_invalid; exit 3; }
        printf '%s' "${'$'}WARP_MTU" | grep -Eq '^(12[89][0-9]|1[3-4][0-9][0-9]|1500)${'$'}' || { echo WDTT_ERROR=warp_mtu_invalid; exit 3; }
        echo "WDTT_PROGRESS|0.62|Определяю доступность IPv6 и адаптирую профиль WARP..."
        INITIAL_PROFILE="${'$'}WARP_INSTALL_TMP/adapted.conf"
        wdtt_warp_render_profile "${'$'}GENERATED_PROFILE" "${'$'}INITIAL_PROFILE" "${'$'}WARP_MTU" || {
          echo WDTT_ERROR=warp_profile_ipv4_required
          exit 3
        }
        wdtt_warp_profile_progress 0.68 /etc/wireguard/wg-wdtt-exit.conf
        install -m 600 "${'$'}GENERATED_PROFILE" "${'$'}WARP_INSTALL_TMP/raw.conf"
        mv -f "${'$'}WARP_INSTALL_TMP/raw.conf" "${'$'}RAW_PROFILE"
        install -m 600 "${'$'}INITIAL_PROFILE" "${'$'}SAFE_PROFILE"
        install -m 600 "${'$'}INITIAL_PROFILE" /etc/wireguard/wg-wdtt-exit.conf
        install -m 600 "${'$'}INITIAL_PROFILE" /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
        rm -f "${'$'}INITIAL_PROFILE"
        """,
        wireGuardPolicyScript("warp_free", "бесплатный Cloudflare WARP"),
        freeWarpWatchdogInstallScript(),
        """
        echo "WDTT_PROGRESS|0.96|Подбираю MTU/endpoint и проверяю выход через WARP..."
        if ! wdtt_warp_autotune; then
          echo "WDTT_PROGRESS|0.97|WARP не прошёл проверку. Возвращаю прямой выход и собираю диагностику..."
          systemctl disable --now wdtt-warp-watchdog.timer 2>/dev/null || true
          wdtt_clear_wireguard_out
          wdtt_write_mode "direct" "rollback after WARP check error"
          echo "WDTT_ERROR=${'$'}{WARP_LAST_ERROR:-warp_trace_check_failed}"
          echo "Диагностика WARP: ${'$'}{WARP_LAST_REASON:-проверка Cloudflare не прошла}."
          [ -z "${'$'}WARP_LAST_SERVICE_DIAGNOSTICS" ] || printf '%s\n' "${'$'}WARP_LAST_SERVICE_DIAGNOSTICS"
          exit 3
        fi
        systemctl enable --now wdtt-warp-watchdog.timer >/dev/null || {
          echo WDTT_ERROR=warp_watchdog_enable_failed
          exit 3
        }
        WARP_SETUP_APPLIED=0
        echo "WDTT_PROGRESS|1.0|WARP включён. Выход через Cloudflare подтверждён."
        echo "Бесплатный WARP включён только для TARVIS-пользователей."
        wdtt_warp_family_summary "${'$'}WARP_DIR"
        echo "Системные настройки IPv6 не менялись."
        echo "Подобрано: MTU ${'$'}WARP_SELECTED_MTU, endpoint ${'$'}WARP_SELECTED_ENDPOINT."
        [ -n "${'$'}WARP_LAST_EXIT_IP" ] && echo "Проверочный выходной IP Cloudflare: ${'$'}WARP_LAST_EXIT_IP"
        [ -n "${'$'}WARP_LAST_HANDSHAKE" ] && [ "${'$'}WARP_LAST_HANDSHAKE" != 0 ] && echo "WireGuard-рукопожатие WARP получено."
        echo "Автоматическая проверка запускается каждые 5 минут и один раз перезапускает WireGuard при сбое."
        """
    )
}

private suspend fun installOrRepairFreeWarp(
    context: Context,
    target: OutboundSshTarget,
    mtu: Int
): String = runRootScript(context, target, buildFreeWarpInstallScript(mtu), timeout = CMD_TIMEOUT)

internal fun buildFreeWarpCheckScript(restartOnFailure: Boolean): String {
    val restart = if (restartOnFailure) "1" else "0"
    return shellScript(
        outboundShellPrelude(),
        """
        WARP_DIR=/etc/wdtt-plus/warp
        ACCOUNT="${'$'}WARP_DIR/wgcf-account.toml"
        RAW_PROFILE="${'$'}WARP_DIR/wgcf-profile.raw.conf"
        SAFE_PROFILE="${'$'}WARP_DIR/wgcf-profile.conf"
        CURRENT_MTU="${'$'}(sed -n 's/^[[:space:]]*MTU[[:space:]]*=[[:space:]]*//Ip' /etc/wireguard/wg-wdtt-exit.conf 2>/dev/null | head -n 1)"
        printf '%s' "${'$'}CURRENT_MTU" | grep -Eq '^(12[89][0-9]|1[3-4][0-9][0-9]|1500)${'$'}' || CURRENT_MTU=1280
        WARP_MTU="${'$'}CURRENT_MTU"
        """,
        freeWarpAutoTuneScript(),
        """
        MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
        [ "${'$'}MODE" = "warp_free" ] || { echo WDTT_ERROR=warp_mode_not_active; exit 3; }
        [ -f "${'$'}ACCOUNT" ] || { echo WDTT_ERROR=warp_account_missing; exit 3; }
        [ -f /etc/wireguard/wg-wdtt-exit.conf ] || { echo WDTT_ERROR=warp_profile_missing; exit 3; }
        command -v wg >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_tools_required; exit 2; }
        if [ "$restart" = 1 ]; then
          [ -f "${'$'}RAW_PROFILE" ] || { echo WDTT_ERROR=warp_profile_missing; exit 3; }
          BACKUP_PROFILE="${'$'}(mktemp)"
          wdtt_warp_render_profile /etc/wireguard/wg-wdtt-exit.conf "${'$'}BACKUP_PROFILE" "${'$'}CURRENT_MTU" || {
            echo WDTT_ERROR=warp_profile_ipv4_required
            exit 3
          }
          WARP_TIMER_WAS_ACTIVE=0
          systemctl is-active --quiet wdtt-warp-watchdog.timer && WARP_TIMER_WAS_ACTIVE=1
          WARP_RESUME_TIMER=0
          wdtt_warp_restart_cleanup() {
            local status="${'$'}?"
            trap - EXIT
            rm -f "${'$'}BACKUP_PROFILE"
            if [ "${'$'}WARP_TIMER_WAS_ACTIVE" = 1 ] && [ "${'$'}WARP_RESUME_TIMER" = 1 ]; then
              systemctl start wdtt-warp-watchdog.timer >/dev/null 2>&1 || true
            fi
            exit "${'$'}status"
          }
          trap wdtt_warp_restart_cleanup EXIT
          systemctl stop wdtt-warp-watchdog.timer wdtt-warp-watchdog.service 2>/dev/null || true
          echo "WDTT_PROGRESS|0.30|Проверяю доступность IPv6 и перезапускаю WARP с подбором параметров..."
          if ! wdtt_warp_autotune; then
            echo "WDTT_PROGRESS|0.97|WARP не прошёл проверку. Восстанавливаю предыдущий профиль и собираю диагностику..."
            WARP_FAILURE_CODE="${'$'}{WARP_LAST_ERROR:-warp_trace_check_failed}"
            WARP_FAILURE_REASON="${'$'}{WARP_LAST_REASON:-проверка Cloudflare не прошла}"
            WARP_FAILURE_DETAILS="${'$'}WARP_LAST_SERVICE_DIAGNOSTICS"
            install -m 600 "${'$'}BACKUP_PROFILE" /etc/wireguard/wg-wdtt-exit.conf 2>/dev/null || true
            install -m 600 "${'$'}BACKUP_PROFILE" /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf 2>/dev/null || true
            install -m 600 "${'$'}BACKUP_PROFILE" "${'$'}SAFE_PROFILE" 2>/dev/null || true
            rm -f "${'$'}BACKUP_PROFILE"
            if systemctl restart wdtt-wg-exit.service >/dev/null 2>&1 &&
               wdtt_warp_check_current "${'$'}(wdtt_test_source)"; then
              WARP_RESUME_TIMER=1
              WARP_ROLLBACK_RESULT="Предыдущий профиль WARP восстановлен и прошёл проверку HTTPS."
            else
              wdtt_clear_wireguard_out
              wdtt_write_mode direct "rollback after failed WARP restart"
              WARP_ROLLBACK_RESULT="Предыдущий профиль WARP не прошёл проверку; восстановлен прямой выход TARVIS."
            fi
            echo "WDTT_ERROR=${'$'}WARP_FAILURE_CODE"
            printf '%s\n' "${'$'}WARP_ROLLBACK_RESULT"
            echo "Диагностика WARP: ${'$'}WARP_FAILURE_REASON."
            [ -z "${'$'}WARP_FAILURE_DETAILS" ] || printf '%s\n' "${'$'}WARP_FAILURE_DETAILS"
            exit 3
          fi
          WARP_RESUME_TIMER=1
          if [ "${'$'}WARP_TIMER_WAS_ACTIVE" = 1 ]; then
            systemctl start wdtt-warp-watchdog.timer >/dev/null 2>&1 ||
              echo "Предупреждение: WARP проверен, но возобновить автопроверку не удалось."
          fi
          WARP_RESUME_TIMER=0
          rm -f "${'$'}BACKUP_PROFILE"
        else
          wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_not_active; exit 3; }
          TEST_SOURCE="${'$'}(wdtt_test_source)"
          [ -n "${'$'}TEST_SOURCE" ] || { echo WDTT_ERROR=wdtt_test_source_missing; exit 3; }
          echo "WDTT_PROGRESS|0.60|Проверяю HTTPS через текущий WARP без изменения настроек..."
          if ! wdtt_warp_check_current "${'$'}TEST_SOURCE"; then
            echo "Диагностика WARP: ${'$'}{WARP_LAST_REASON:-проверка Cloudflare не прошла}."
            echo WDTT_ERROR=warp_trace_check_failed
            exit 3
          fi
          WARP_LAST_EXIT_IP="${'$'}(wdtt_routed_public_ip "${'$'}TEST_SOURCE" "wg-wdtt-exit" || true)"
        fi
        WARP_KIND="${'$'}WARP_LAST_STATE"
        VERSION="${'$'}(cat "${'$'}WARP_DIR/wgcf-version" 2>/dev/null || echo неизвестна)"
        TIMER="${'$'}(systemctl is-active wdtt-warp-watchdog.timer 2>/dev/null || true)"
        printf 'STATUS=healthy\nCHECKED_AT=%s\n' "${'$'}(date -Is)" >/etc/wdtt-plus/warp/health.env
        chmod 600 /etc/wdtt-plus/warp/health.env
        echo "WDTT_PROGRESS|1.0|Проверка завершена. Выход через Cloudflare WARP подтверждён."
        echo "Проверка успешна: Cloudflare сообщает warp=${'$'}WARP_KIND."
        wdtt_warp_family_summary "${'$'}WARP_DIR"
        [ -n "${'$'}WARP_LAST_EXIT_IP" ] && echo "Выходной IP: ${'$'}WARP_LAST_EXIT_IP"
        if [ -n "${'$'}WARP_SELECTED_MTU" ]; then
          echo "Подобрано: MTU ${'$'}WARP_SELECTED_MTU, endpoint ${'$'}WARP_SELECTED_ENDPOINT."
        fi
        echo "wgcf: ${'$'}VERSION"
        echo "Автопроверка: ${'$'}{TIMER:-не запущена}"
        [ -n "${'$'}WARP_LAST_HANDSHAKE" ] && [ "${'$'}WARP_LAST_HANDSHAKE" != 0 ] && echo "Последнее WireGuard-рукопожатие: $(date -d @${'$'}WARP_LAST_HANDSHAKE -Is 2>/dev/null || echo ${'$'}WARP_LAST_HANDSHAKE)" || true
        """
    )
}

private suspend fun checkFreeWarp(
    target: OutboundSshTarget,
    restartOnFailure: Boolean
): String = withContext(Dispatchers.IO) {
    var session: Session? = null
    try {
        session = createSshSession(
            host = target.host,
            user = target.user,
            credentials = target.credentials,
            port = target.port,
            routePolicy = if (restartOnFailure) {
                SshRoutePolicy.SERVER_MUTATION_DIRECT_ONLY
            } else {
                SshRoutePolicy.SAFE_READ_ONLY_DIRECT
            },
        )
        val ssh = SSHClient(session, target.pass)
        val script = buildFreeWarpCheckScript(restartOnFailure)
        val output = ssh.execChecked(rootCommand(script), timeout = if (restartOnFailure) CMD_TIMEOUT else 45000L).trim()
        markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(output)) }
        output
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

private suspend fun resetFreeWarpRegistration(target: OutboundSshTarget): String = withContext(Dispatchers.IO) {
    var session: Session? = null
    try {
        session = createCriticalSshSession(target)
        val ssh = SSHClient(session, target.pass)
        val script = shellScript(
            outboundShellPrelude(),
            """
            WARP_DIR=/etc/wdtt-plus/warp
            MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
            OWNER="${'$'}(cat "${'$'}WDTT_WG_OWNER_FILE" 2>/dev/null | head -n 1)"
            CONFIG_OWNER="${'$'}(cat "${'$'}WDTT_WG_CONFIG_OWNER_FILE" 2>/dev/null | head -n 1)"
            WARP_CONFIG_MATCH=0
            if [ -f /etc/wireguard/wg-wdtt-exit.conf ] &&
               [ -f "${'$'}WARP_DIR/wgcf-profile.conf" ] &&
               cmp -s /etc/wireguard/wg-wdtt-exit.conf "${'$'}WARP_DIR/wgcf-profile.conf"; then
              WARP_CONFIG_MATCH=1
            fi
            WARP_OWNS_CONFIG=0
            if [ "${'$'}CONFIG_OWNER" = "warp_free" ] ||
               { [ -z "${'$'}CONFIG_OWNER" ] && [ "${'$'}WARP_CONFIG_MATCH" = 1 ]; }; then
              WARP_OWNS_CONFIG=1
            fi
            WARP_OWNS_ACTIVE_WG=0
            if [ "${'$'}MODE" = "warp_free" ] ||
               { [ "${'$'}MODE" = "direct" ] && [ "${'$'}OWNER" = "warp_free" ]; } ||
               { [ "${'$'}MODE" = "direct" ] && [ -z "${'$'}OWNER" ] && [ "${'$'}WARP_CONFIG_MATCH" = 1 ]; }; then
              WARP_OWNS_ACTIVE_WG=1
            fi
            echo "WDTT_PROGRESS|0.20|Останавливаю WARP и автопроверку..."
            systemctl disable --now wdtt-warp-watchdog.timer wdtt-warp-watchdog.service 2>/dev/null || true
            if [ "${'$'}MODE" = "warp_free" ] || [ "${'$'}WARP_OWNS_ACTIVE_WG" = 1 ]; then
              echo "WDTT_PROGRESS|0.45|Возвращаю прямой выход TARVIS..."
              wdtt_clear_wireguard_out
              wdtt_write_mode "direct" "WARP registration reset"
            fi
            if [ "${'$'}WARP_OWNS_CONFIG" = 1 ]; then
              rm -f /etc/wireguard/wg-wdtt-exit.conf \
                /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf \
                "${'$'}WDTT_WG_CONFIG_OWNER_FILE"
            fi
            echo "WDTT_PROGRESS|0.75|Удаляю текущую регистрацию и профиль WARP..."
            mkdir -p "${'$'}WARP_DIR"
            rm -f "${'$'}WARP_DIR"/wgcf-account.toml "${'$'}WARP_DIR"/wgcf-account.toml.invalid-* \
              "${'$'}WARP_DIR"/wgcf-profile.raw.conf "${'$'}WARP_DIR"/wgcf-profile.conf \
              "${'$'}WARP_DIR"/selected.env "${'$'}WARP_DIR"/health.env "${'$'}WARP_DIR"/ip-family.env "${'$'}WARP_DIR"/start-progress
            chmod 700 "${'$'}WARP_DIR" 2>/dev/null || true
            systemctl reset-failed wdtt-warp-watchdog.service wdtt-wg-exit.service 2>/dev/null || true
            if [ -e "${'$'}WARP_DIR/wgcf-account.toml" ] ||
               [ -e "${'$'}WARP_DIR/wgcf-profile.conf" ]; then
              echo WDTT_ERROR=warp_registration_reset_failed
              exit 3
            fi
            echo "WDTT_PROGRESS|1.0|Регистрация WARP сброшена."
            echo "Текущая регистрация, ключи и профиль WARP удалены. Проверенный wgcf оставлен на сервере."
            if [ "${'$'}MODE" = "warp_free" ] || [ "${'$'}WARP_OWNS_ACTIVE_WG" = 1 ]; then
              echo "TARVIS-пользователи снова выходят напрямую через текущий VPS. Для новой регистрации нажмите «Установить / восстановить»."
            else
              echo "Активный режим выхода TARVIS не был WARP; он не изменён."
            fi
            """
        )
        val output = ssh.exec(rootCommand(script), timeout = 60000L).trim()
        markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(output)) }
        output
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

private suspend fun deleteFreeWarp(target: OutboundSshTarget): String = withContext(Dispatchers.IO) {
    var session: Session? = null
    try {
        session = createCriticalSshSession(target)
        val ssh = SSHClient(session, target.pass)
        val script = shellScript(
            outboundShellPrelude(),
            """
            WARP_DIR=/etc/wdtt-plus/warp
            MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
            OWNER="${'$'}(cat "${'$'}WDTT_WG_OWNER_FILE" 2>/dev/null | head -n 1)"
            CONFIG_OWNER="${'$'}(cat "${'$'}WDTT_WG_CONFIG_OWNER_FILE" 2>/dev/null | head -n 1)"
            WARP_CONFIG_MATCH=0
            if [ -f /etc/wireguard/wg-wdtt-exit.conf ] &&
               [ -f "${'$'}WARP_DIR/wgcf-profile.conf" ] &&
               cmp -s /etc/wireguard/wg-wdtt-exit.conf "${'$'}WARP_DIR/wgcf-profile.conf"; then
              WARP_CONFIG_MATCH=1
            fi
            WARP_OWNS_CONFIG=0
            if [ "${'$'}CONFIG_OWNER" = "warp_free" ] ||
               { [ -z "${'$'}CONFIG_OWNER" ] && [ "${'$'}WARP_CONFIG_MATCH" = 1 ]; }; then
              WARP_OWNS_CONFIG=1
            fi
            WARP_OWNS_ACTIVE_WG=0
            if [ "${'$'}MODE" = "warp_free" ] ||
               { [ "${'$'}MODE" = "direct" ] && [ "${'$'}OWNER" = "warp_free" ]; } ||
               { [ "${'$'}MODE" = "direct" ] && [ -z "${'$'}OWNER" ] && [ "${'$'}WARP_CONFIG_MATCH" = 1 ]; }; then
              WARP_OWNS_ACTIVE_WG=1
            fi
            echo "WDTT_PROGRESS|0.20|Останавливаю автоматическую проверку WARP..."
            systemctl disable --now wdtt-warp-watchdog.timer wdtt-warp-watchdog.service 2>/dev/null || true
            if [ "${'$'}MODE" = "warp_free" ] || [ "${'$'}WARP_OWNS_ACTIVE_WG" = 1 ]; then
              echo "WDTT_PROGRESS|0.45|Возвращаю прямой выход TARVIS..."
              wdtt_clear_wireguard_out
              wdtt_write_mode "direct" "прямой выход"
            fi
            if [ "${'$'}WARP_OWNS_CONFIG" = 1 ]; then
              rm -f /etc/wireguard/wg-wdtt-exit.conf \
                /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf \
                "${'$'}WDTT_WG_CONFIG_OWNER_FILE"
            fi
            echo "WDTT_PROGRESS|0.70|Удаляю регистрацию, ключи и профиль WARP..."
            rm -rf "${'$'}WARP_DIR"
            rm -f /usr/local/bin/wgcf /usr/local/bin/wgcf.previous /usr/local/lib/wdtt/warp-watchdog
            rm -f /etc/systemd/system/wdtt-warp-watchdog.service /etc/systemd/system/wdtt-warp-watchdog.timer
            systemctl daemon-reload 2>/dev/null || true
            systemctl reset-failed wdtt-warp-watchdog.service 2>/dev/null || true
            WARP_REMOVE_LEFT=0
            [ -e "${'$'}WARP_DIR" ] && WARP_REMOVE_LEFT=1
            [ -e /usr/local/bin/wgcf ] && WARP_REMOVE_LEFT=1
            [ -e /usr/local/lib/wdtt/warp-watchdog ] && WARP_REMOVE_LEFT=1
            [ -e /etc/systemd/system/wdtt-warp-watchdog.service ] && WARP_REMOVE_LEFT=1
            [ -e /etc/systemd/system/wdtt-warp-watchdog.timer ] && WARP_REMOVE_LEFT=1
            systemctl is-active --quiet wdtt-warp-watchdog.timer 2>/dev/null && WARP_REMOVE_LEFT=1
            systemctl is-enabled --quiet wdtt-warp-watchdog.timer 2>/dev/null && WARP_REMOVE_LEFT=1
            if [ "${'$'}WARP_REMOVE_LEFT" != 0 ]; then
              echo WDTT_ERROR=warp_remove_failed
              exit 3
            fi
            echo "WDTT_PROGRESS|1.0|Бесплатный WARP удалён."
            echo "Регистрация, ключи, профиль и автоматическая проверка WARP удалены с сервера."
            if [ "${'$'}MODE" = "warp_free" ] || [ "${'$'}WARP_OWNS_ACTIVE_WG" = 1 ]; then
              echo "TARVIS-пользователи снова выходят напрямую через текущий VPS."
            else
              echo "Другой активный режим выхода не изменён."
            fi
            """
        )
        val output = ssh.exec(rootCommand(script), timeout = 60000L).trim()
        markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(output)) }
        output
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

private suspend fun enableImportedWireGuardExit(
    context: Context,
    target: OutboundSshTarget,
    config: String
): String = withContext(Dispatchers.IO) {
    val sanitized = sanitizeWireGuardConfigForWdttExit(config)
    var session: Session? = null
    val configFile = File(context.cacheDir, "wdtt-imported-wg.conf")
    try {
        configFile.writeText(sanitized)
        session = createCriticalSshSession(target)
        val ssh = SSHClient(session, target.pass)
        ssh.upload(configFile, "/tmp/wdtt-imported-wg.conf")
        val script = shellScript(
            outboundShellPrelude(),
            """
            echo "WDTT_PROGRESS|0.18|Готовлю инструменты WireGuard на текущем сервере..."
            wdtt_install_wireguard_tools || true
            echo "WDTT_PROGRESS|0.45|Сохраняю выбранный VPN/WireGuard-файл без опасных команд..."
            mkdir -p /etc/wdtt-plus/wg-exit /etc/wireguard
            install -m 600 /tmp/wdtt-imported-wg.conf /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
            install -m 600 /tmp/wdtt-imported-wg.conf /etc/wireguard/wg-wdtt-exit.conf
            rm -f /tmp/wdtt-imported-wg.conf
            """,
            wireGuardPolicyScript("imported_wg", "VPN/WireGuard-файл")
        )
        val output = ssh.exec(rootCommand(script), timeout = CMD_TIMEOUT)
        markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException(it) }
        output.trim()
    } finally {
        configFile.delete()
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

internal fun deleteImportedWireGuardExitScript(): String = shellScript(
    outboundShellPrelude(),
    """
    MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
    OWNER="${'$'}(cat "${'$'}WDTT_WG_OWNER_FILE" 2>/dev/null | head -n 1)"
    CONFIG_OWNER="${'$'}(cat "${'$'}WDTT_WG_CONFIG_OWNER_FILE" 2>/dev/null | head -n 1)"
    OWNS_ACTIVE=0
    OWNS_CONFIG=0
    if [ "${'$'}MODE" = "imported_wg" ] ||
       { [ "${'$'}MODE" = "direct" ] && [ "${'$'}OWNER" = "imported_wg" ]; }; then
      OWNS_ACTIVE=1
      OWNS_CONFIG=1
    fi
    if [ "${'$'}CONFIG_OWNER" = "imported_wg" ] ||
       { [ -z "${'$'}CONFIG_OWNER" ] &&
         grep -q '^IMPORTED_WG_CONFIG_B64=.' /etc/wdtt/outbound-profile.env 2>/dev/null &&
         [ "${'$'}MODE" != "warp_free" ] &&
         [ "${'$'}MODE" != "wireguard_vps" ]; }; then
      OWNS_CONFIG=1
    fi
    echo "WDTT_PROGRESS|0.25|Отключаю импортированный WireGuard-выход, если он запущен..."
    if [ "${'$'}OWNS_ACTIVE" = 1 ]; then
      wdtt_clear_wireguard_out
      wdtt_write_mode "direct" "прямой выход"
    fi
    if [ "${'$'}OWNS_CONFIG" = 1 ]; then
      rm -f /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf \
        /etc/wireguard/wg-wdtt-exit.conf \
        "${'$'}WDTT_WG_CONFIG_OWNER_FILE"
    fi
    echo "WDTT_PROGRESS|0.60|Удаляю сохранённую копию VPN/WireGuard-файла..."
    if [ -f /etc/wdtt/outbound-profile.env ]; then
      tmp_profile=/etc/wdtt/outbound-profile.env.tmp
      grep -v '^IMPORTED_WG_CONFIG_B64=' /etc/wdtt/outbound-profile.env >"${'$'}tmp_profile" 2>/dev/null || true
      chmod 600 "${'$'}tmp_profile"
      mv "${'$'}tmp_profile" /etc/wdtt/outbound-profile.env
    fi
    IMPORTED_REMOVE_LEFT=0
    grep -q '^IMPORTED_WG_CONFIG_B64=' /etc/wdtt/outbound-profile.env 2>/dev/null &&
      IMPORTED_REMOVE_LEFT=1
    if [ "${'$'}OWNS_CONFIG" = 1 ]; then
      if [ "${'$'}OWNS_ACTIVE" = 1 ] &&
         command -v wg >/dev/null 2>&1 &&
         wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1; then
        IMPORTED_REMOVE_LEFT=1
      fi
      [ -e /etc/wireguard/wg-wdtt-exit.conf ] && IMPORTED_REMOVE_LEFT=1
      [ -e /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf ] && IMPORTED_REMOVE_LEFT=1
    fi
    if [ "${'$'}IMPORTED_REMOVE_LEFT" != 0 ]; then
      echo WDTT_ERROR=imported_wireguard_remove_failed
      exit 3
    fi
    echo "WDTT_PROGRESS|1.0|VPN/WireGuard-файл удалён."
    if [ "${'$'}OWNS_ACTIVE" = 1 ]; then
      echo "VPN/WireGuard-файл удалён, выход TARVIS возвращён напрямую через текущий сервер."
    else
      echo "Сохранённая копия VPN/WireGuard-файла удалена. Другой активный режим выхода не изменён."
    fi
    """
)

private suspend fun deleteImportedWireGuardExit(target: OutboundSshTarget): String =
    runCheckedRootScript(target, deleteImportedWireGuardExitScript(), timeout = 30000L)

internal fun deleteWireGuardVpsCurrentScript(): String = shellScript(
    outboundShellPrelude(),
    """
    MODE="${'$'}(sed -n 's/.*"outboundMode"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' /etc/wdtt/outbound.json 2>/dev/null | head -n 1)"
    OWNER="${'$'}(cat "${'$'}WDTT_WG_OWNER_FILE" 2>/dev/null | head -n 1)"
    CONFIG_OWNER="${'$'}(cat "${'$'}WDTT_WG_CONFIG_OWNER_FILE" 2>/dev/null | head -n 1)"
    OWNS_ACTIVE=0
    OWNS_CONFIG=0
    if [ "${'$'}MODE" = "wireguard_vps" ] ||
       { [ "${'$'}MODE" = "direct" ] && [ "${'$'}OWNER" = "wireguard_vps" ]; }; then
      OWNS_ACTIVE=1
      OWNS_CONFIG=1
    fi
    if [ "${'$'}CONFIG_OWNER" = "wireguard_vps" ] ||
       { [ -z "${'$'}CONFIG_OWNER" ] &&
         [ -f /etc/wireguard/wg-wdtt-exit.conf ] &&
         grep -Eq 'Address[[:space:]]*=[[:space:]]*10\\.77\\.77\\.2/30' /etc/wireguard/wg-wdtt-exit.conf 2>/dev/null &&
         grep -Eq 'AllowedIPs[[:space:]]*=[[:space:]]*0\\.0\\.0\\.0/0' /etc/wireguard/wg-wdtt-exit.conf 2>/dev/null; }; then
      OWNS_CONFIG=1
    fi
    echo "WDTT_PROGRESS|0.25|Возвращаю прямой выход на текущем VPS..."
    if [ "${'$'}OWNS_ACTIVE" = 1 ]; then
      wdtt_clear_wireguard_out
      wdtt_write_mode "direct" "прямой выход"
    fi
    if [ "${'$'}OWNS_CONFIG" = 1 ]; then
      rm -f /etc/wireguard/wg-wdtt-exit.conf \
        /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf \
        "${'$'}WDTT_WG_CONFIG_OWNER_FILE" \
        /etc/wdtt-plus/wg-exit/private.key \
        /etc/wdtt-plus/wg-exit/public.key \
        /etc/systemd/system/wdtt-wg-exit.service \
        /usr/local/lib/wdtt/wg-exit-up \
        /usr/local/lib/wdtt/wg-exit-down
      rm -rf /etc/wdtt-plus/wg-exit/transactions
      rmdir /etc/wdtt-plus/wg-exit 2>/dev/null || true
      systemctl daemon-reload 2>/dev/null || true
    fi
    echo "WDTT_PROGRESS|0.55|Удаляю сохранённые поля дополнительного VPS..."
    if [ -f /etc/wdtt/outbound-profile.env ]; then
      tmp_profile=/etc/wdtt/outbound-profile.env.tmp
      grep -Ev '^(WG_VPS_HOST_B64|WG_VPS_SSH_PORT|WG_VPS_USER_B64|WG_VPS_PASSWORD_B64|WG_VPS_PORT|WG_VPS_DNS_B64)=' \
        /etc/wdtt/outbound-profile.env >"${'$'}tmp_profile" 2>/dev/null || true
      chmod 600 "${'$'}tmp_profile"
      mv "${'$'}tmp_profile" /etc/wdtt/outbound-profile.env
    fi
    CURRENT_REMOVE_LEFT=0
    if [ "${'$'}OWNS_CONFIG" = 1 ]; then
      systemctl is-active --quiet wdtt-wg-exit.service 2>/dev/null && CURRENT_REMOVE_LEFT=1
      systemctl is-enabled --quiet wdtt-wg-exit.service 2>/dev/null && CURRENT_REMOVE_LEFT=1
      if [ "${'$'}OWNS_ACTIVE" = 1 ]; then
        (command -v wg >/dev/null 2>&1 && wg show "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1) &&
          CURRENT_REMOVE_LEFT=1
        ip rule show 2>/dev/null | grep -Eq "from [^ ]+ lookup ${'$'}WDTT_TABLE([[:space:]]|${'$'})|from [^ ]+ lookup wdtt-exit([[:space:]]|${'$'})" &&
          CURRENT_REMOVE_LEFT=1
      fi
      [ -e /etc/wireguard/wg-wdtt-exit.conf ] && CURRENT_REMOVE_LEFT=1
      [ -e /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf ] && CURRENT_REMOVE_LEFT=1
      [ -e /etc/wdtt-plus/wg-exit/private.key ] && CURRENT_REMOVE_LEFT=1
      [ -e /etc/wdtt-plus/wg-exit/public.key ] && CURRENT_REMOVE_LEFT=1
    fi
    if [ "${'$'}CURRENT_REMOVE_LEFT" != 0 ]; then
      echo WDTT_ERROR=wireguard_vps_current_remove_failed
      exit 3
    fi
    echo WDTT_CURRENT_WG_REMOVED=1
    """
)

internal fun deleteWireGuardVpsForeignScript(): String = """
    set -e
    WG_IFACE=wg-wdtt-exit
    WG_CONF=/etc/wireguard/wg-wdtt-exit.conf
    OWNED=0
    if [ -f "${'$'}WG_CONF" ]; then
      if grep -q 'WDTT_EXIT_FOREIGN' "${'$'}WG_CONF" 2>/dev/null &&
         grep -Eq 'Address[[:space:]]*=[[:space:]]*10\\.77\\.77\\.1/30' "${'$'}WG_CONF" 2>/dev/null; then
        OWNED=1
      else
        echo WDTT_ERROR=foreign_wireguard_not_owned
        exit 3
      fi
    fi
    if command -v iptables >/dev/null 2>&1 &&
       { iptables -S INPUT 2>/dev/null | grep -q WDTT_EXIT_FOREIGN ||
         iptables -S FORWARD 2>/dev/null | grep -q WDTT_EXIT_FOREIGN ||
         iptables -t nat -S POSTROUTING 2>/dev/null | grep -q WDTT_EXIT_FOREIGN; }; then
      OWNED=1
    fi
    if [ "${'$'}OWNED" != 1 ]; then
      echo WDTT_FOREIGN_WG_REMOVED=1
      echo "На дополнительном VPS созданная TARVIS конфигурация WireGuard уже отсутствует."
      exit 0
    fi
    echo "WDTT_PROGRESS|0.72|Останавливаю WireGuard на дополнительном VPS..."
    systemctl disable --now wg-quick@wg-wdtt-exit 2>/dev/null || true
    if command -v iptables >/dev/null 2>&1; then
      iptables -S INPUT 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
        while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
      iptables -S FORWARD 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
        while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
      iptables -t nat -S POSTROUTING 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -t nat -D /' |
        while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
    fi
    echo "WDTT_PROGRESS|0.86|Удаляю конфигурацию и ключи с дополнительного VPS..."
    rm -f "${'$'}WG_CONF" \
      /etc/sysctl.d/99-wdtt-exit-forward.conf \
      /etc/wdtt-plus/wg-exit/private.key \
      /etc/wdtt-plus/wg-exit/public.key \
      /etc/wdtt-plus/wg-exit/owner \
      /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
    rm -rf /etc/wdtt-plus/wg-exit/transactions
    rmdir /etc/wdtt-plus/wg-exit 2>/dev/null || true
    FOREIGN_REMOVE_LEFT=0
    systemctl is-active --quiet wg-quick@wg-wdtt-exit 2>/dev/null && FOREIGN_REMOVE_LEFT=1
    systemctl is-enabled --quiet wg-quick@wg-wdtt-exit 2>/dev/null && FOREIGN_REMOVE_LEFT=1
    [ -e "${'$'}WG_CONF" ] && FOREIGN_REMOVE_LEFT=1
    [ -e /etc/wdtt-plus/wg-exit/private.key ] && FOREIGN_REMOVE_LEFT=1
    [ -e /etc/wdtt-plus/wg-exit/public.key ] && FOREIGN_REMOVE_LEFT=1
    if command -v iptables >/dev/null 2>&1 &&
       { iptables -S INPUT 2>/dev/null | grep -q WDTT_EXIT_FOREIGN ||
         iptables -S FORWARD 2>/dev/null | grep -q WDTT_EXIT_FOREIGN ||
         iptables -t nat -S POSTROUTING 2>/dev/null | grep -q WDTT_EXIT_FOREIGN; }; then
      FOREIGN_REMOVE_LEFT=1
    fi
    if [ "${'$'}FOREIGN_REMOVE_LEFT" != 0 ]; then
      echo WDTT_ERROR=foreign_wireguard_remove_failed
      exit 3
    fi
    echo WDTT_FOREIGN_WG_REMOVED=1
    echo "WDTT_PROGRESS|1.0|Выход через другой сервер удалён с обоих VPS."
""".trimIndent()

private suspend fun deleteWireGuardExitVps(
    current: OutboundSshTarget,
    foreignHost: String,
    foreignPort: Int,
    foreignUser: String,
    foreignCredentials: SshCredentials
): String = withContext(Dispatchers.IO) {
    require(foreignHost.isValidPublicHost()) { "укажите адрес дополнительного VPS" }
    require(foreignPort in 1..65535) { "укажите корректный SSH-порт дополнительного VPS" }
    require(foreignUser.isNotBlank()) { "укажите SSH-логин дополнительного VPS" }
    require(foreignCredentials.hasAuthentication) { "добавьте пароль или SSH-ключ дополнительного VPS" }
    var currentSession: Session? = null
    var foreignSession: Session? = null
    try {
        DeployManager.updateProgress(0.08f, "Проверяю SSH-доступ к обоим VPS...")
        currentSession = createCriticalSshSession(current)
        foreignSession = createCriticalSshSession(foreignHost, foreignUser, foreignCredentials, foreignPort)
        val currentOutput = SSHClient(currentSession, current.pass)
            .exec(rootCommand(deleteWireGuardVpsCurrentScript()), timeout = 30000L)
        markerValue(currentOutput, "WDTT_ERROR")?.let {
            throw IllegalStateException(rootScriptErrorExcerpt(currentOutput))
        }
        require(markerValue(currentOutput, "WDTT_CURRENT_WG_REMOVED") == "1") {
            "текущий VPS не подтвердил удаление WireGuard-выхода"
        }
        val foreignOutput = SSHClient(foreignSession, foreignCredentials.password)
            .exec(rootCommand(deleteWireGuardVpsForeignScript()), timeout = 30000L)
        markerValue(foreignOutput, "WDTT_ERROR")?.let {
            throw IllegalStateException(rootScriptErrorExcerpt(foreignOutput))
        }
        require(markerValue(foreignOutput, "WDTT_FOREIGN_WG_REMOVED") == "1") {
            "дополнительный VPS не подтвердил удаление WireGuard"
        }
        "Выход через другой сервер удалён: текущий VPS использует прямой выход, созданные TARVIS настройки дополнительного VPS очищены."
    } finally {
        try { currentSession?.disconnect() } catch (_: Exception) {}
        try { foreignSession?.disconnect() } catch (_: Exception) {}
    }
}

private suspend fun installWireGuardExitVps(
    context: Context,
    current: OutboundSshTarget,
    foreignHost: String,
    foreignPort: Int,
    foreignUser: String,
    foreignCredentials: SshCredentials,
    wgPort: Int
): String = withContext(Dispatchers.IO) {
    require(foreignHost.isValidPublicHost()) { "укажите домен или IPv4 дополнительного VPS без схемы и порта" }
    require(foreignPort in 1..65535) { "SSH-порт дополнительного VPS должен быть от 1 до 65535" }
    require(foreignUser.isNotBlank()) { "укажите SSH-логин дополнительного VPS" }
    require(foreignCredentials.hasAuthentication) { "добавьте пароль или SSH-ключ дополнительного VPS" }
    require(wgPort in 1..65535) { "порт WireGuard должен быть от 1 до 65535" }
    var currentSession: Session? = null
    var foreignSession: Session? = null
    val transactionId = randomToken(12).lowercase()
    val foreignBackupDir = "/etc/wdtt-plus/wg-exit/transactions/$transactionId/foreign"
    val currentBackupDir = "/etc/wdtt-plus/wg-exit/transactions/$transactionId/current"
    var foreignTouched = false
    var currentTouched = false
    try {
        DeployManager.updateProgress(0.10f, "Подключаюсь к текущему серверу TARVIS...")
        currentSession = createCriticalSshSession(current)
        DeployManager.updateProgress(0.18f, "Подключаюсь к другому серверу для WireGuard-выхода...")
        foreignSession = createCriticalSshSession(
            foreignHost,
            foreignUser,
            foreignCredentials,
            foreignPort
        )
        val currentSsh = SSHClient(currentSession, current.pass)
        val foreignSsh = SSHClient(foreignSession, foreignCredentials.password)
        val previousHostOutput = currentSsh.exec(
            rootCommand(
                """
                SAVED_B64="${'$'}(grep '^WG_VPS_HOST_B64=' /etc/wdtt/outbound-profile.env 2>/dev/null | tail -n 1 | sed 's/^[^=]*=//')"
                SAVED_HOST=""
                [ -z "${'$'}SAVED_B64" ] || SAVED_HOST="${'$'}(printf '%s' "${'$'}SAVED_B64" | base64 -d 2>/dev/null || true)"
                if [ -z "${'$'}SAVED_HOST" ] && [ -f /etc/wireguard/wg-wdtt-exit.conf ]; then
                  ENDPOINT="${'$'}(sed -n 's/^[[:space:]]*Endpoint[[:space:]]*=[[:space:]]*//Ip' /etc/wireguard/wg-wdtt-exit.conf | head -n 1 | tr -d ' ')"
                  SAVED_HOST="${'$'}{ENDPOINT%:*}"
                  SAVED_HOST="${'$'}{SAVED_HOST#[}"
                  SAVED_HOST="${'$'}{SAVED_HOST%]}"
                fi
                printf 'WDTT_PREVIOUS_WG_VPS_HOST=%s\n' "${'$'}SAVED_HOST"
                """.trimIndent()
            ),
            timeout = 15000L
        )
        val previousHost = markerValue(previousHostOutput, "WDTT_PREVIOUS_WG_VPS_HOST").orEmpty()
        if (previousHost.isNotBlank() && !previousHost.equals(foreignHost, ignoreCase = true)) {
            throw IllegalStateException("WDTT_ERROR=wireguard_vps_previous_server_requires_removal")
        }

        val prepareKeys = shellScript(outboundShellPrelude(), """
            echo "WDTT_PROGRESS|0.26|Готовлю WireGuard-инструменты и ключи..."
            wdtt_install_wireguard_tools || true
            command -v wg >/dev/null 2>&1 || { echo WDTT_ERROR=wireguard_tools_required; exit 2; }
            mkdir -p /etc/wdtt-plus/wg-exit
            umask 077
            [ -f /etc/wdtt-plus/wg-exit/private.key ] || wg genkey >/etc/wdtt-plus/wg-exit/private.key
            wg pubkey </etc/wdtt-plus/wg-exit/private.key >/etc/wdtt-plus/wg-exit/public.key
            printf 'WDTT_WG_PUB='; cat /etc/wdtt-plus/wg-exit/public.key; printf '\n'
        """)
        DeployManager.updateProgress(0.28f, "Готовлю WireGuard-ключи на текущем сервере...")
        val currentPub = markerValue(currentSsh.exec(rootCommand(prepareKeys), timeout = CMD_TIMEOUT), "WDTT_WG_PUB")
            ?: throw IllegalStateException("текущий сервер не отдал публичный ключ WireGuard")
        DeployManager.updateProgress(0.38f, "Готовлю WireGuard-ключи на другом сервере...")
        val foreignPub = markerValue(foreignSsh.exec(rootCommand(prepareKeys), timeout = CMD_TIMEOUT), "WDTT_WG_PUB")
            ?: throw IllegalStateException("другой сервер не отдал публичный ключ WireGuard")

        val foreignConfigScript = shellScript(
            """
            CURRENT_PUB=${shellQuote(currentPub)}
            WG_PORT=$wgPort
            BACKUP_DIR=${shellQuote(foreignBackupDir)}
            """,
            outboundShellPrelude(),
            """
            command -v systemctl >/dev/null 2>&1 || { echo WDTT_ERROR=systemd_required; exit 2; }
            command -v iptables >/dev/null 2>&1 || { echo WDTT_ERROR=iptables_required; exit 2; }
            echo "WDTT_PROGRESS|0.50|Определяю внешний интерфейс другого сервера..."
            EXT_IFACE="${'$'}(wdtt_ext_iface)"
            [ -n "${'$'}EXT_IFACE" ] || { echo WDTT_ERROR=foreign_ext_iface_not_found; exit 2; }
            echo "WDTT_PROGRESS|0.53|Сохраняю прежнее состояние другого сервера для отката..."
            rm -rf "${'$'}BACKUP_DIR"
            mkdir -p "${'$'}BACKUP_DIR"
            chmod 700 "${'$'}BACKUP_DIR"
            [ ! -f /etc/wireguard/wg-wdtt-exit.conf ] ||
              { cp -a /etc/wireguard/wg-wdtt-exit.conf "${'$'}BACKUP_DIR/wg.conf"; touch "${'$'}BACKUP_DIR/had_wg_conf"; }
            [ ! -f /etc/sysctl.d/99-wdtt-exit-forward.conf ] ||
              { cp -a /etc/sysctl.d/99-wdtt-exit-forward.conf "${'$'}BACKUP_DIR/sysctl.conf"; touch "${'$'}BACKUP_DIR/had_sysctl_conf"; }
            sysctl -n net.ipv4.ip_forward >"${'$'}BACKUP_DIR/ip_forward" 2>/dev/null || printf '0\n' >"${'$'}BACKUP_DIR/ip_forward"
            systemctl is-active --quiet wg-quick@wg-wdtt-exit 2>/dev/null && touch "${'$'}BACKUP_DIR/was_active" || true
            systemctl is-enabled --quiet wg-quick@wg-wdtt-exit 2>/dev/null && touch "${'$'}BACKUP_DIR/was_enabled" || true
            iptables -S INPUT 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' >"${'$'}BACKUP_DIR/input.rules" || true
            iptables -S FORWARD 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' >"${'$'}BACKUP_DIR/forward.rules" || true
            iptables -t nat -S POSTROUTING 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' >"${'$'}BACKUP_DIR/nat.rules" || true
            chmod 600 "${'$'}BACKUP_DIR"/*
            systemctl stop wg-quick@wg-wdtt-exit 2>/dev/null || true
            iptables -S INPUT 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
              while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
            iptables -S FORWARD 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
              while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
            iptables -t nat -S POSTROUTING 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -t nat -D /' |
              while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
            echo "WDTT_PROGRESS|0.56|Включаю пересылку трафика на другом сервере..."
            sysctl -w net.ipv4.ip_forward=1 >/dev/null ||
              { echo WDTT_ERROR=foreign_ip_forward_failed; exit 3; }
            mkdir -p /etc/sysctl.d /etc/wireguard
            printf 'net.ipv4.ip_forward=1\n' >/etc/sysctl.d/99-wdtt-exit-forward.conf
            PRIV="${'$'}(cat /etc/wdtt-plus/wg-exit/private.key)"
            echo "WDTT_PROGRESS|0.62|Записываю WireGuard-настройки другого сервера..."
            cat >/etc/wireguard/wg-wdtt-exit.conf <<EOF
            [Interface]
            Address = 10.77.77.1/30
            ListenPort = ${'$'}WG_PORT
            PrivateKey = ${'$'}PRIV
            PostUp = iptables -C INPUT -p udp --dport ${'$'}WG_PORT -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null || iptables -I INPUT -p udp --dport ${'$'}WG_PORT -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT
            PostUp = iptables -t nat -C POSTROUTING -s 10.77.77.0/30 -o ${'$'}EXT_IFACE -m comment --comment WDTT_EXIT_FOREIGN -j MASQUERADE 2>/dev/null || iptables -t nat -A POSTROUTING -s 10.77.77.0/30 -o ${'$'}EXT_IFACE -m comment --comment WDTT_EXIT_FOREIGN -j MASQUERADE
            PostUp = iptables -I FORWARD -i wg-wdtt-exit -o ${'$'}EXT_IFACE -s 10.77.77.0/30 -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT
            PostDown = iptables -D FORWARD -i wg-wdtt-exit -o ${'$'}EXT_IFACE -s 10.77.77.0/30 -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null || true
            PostUp = iptables -I FORWARD -i ${'$'}EXT_IFACE -o wg-wdtt-exit -d 10.77.77.0/30 -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT
            PostDown = iptables -D FORWARD -i ${'$'}EXT_IFACE -o wg-wdtt-exit -d 10.77.77.0/30 -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null || true
            PostDown = iptables -D INPUT -p udp --dport ${'$'}WG_PORT -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null || true
            PostDown = iptables -t nat -D POSTROUTING -s 10.77.77.0/30 -o ${'$'}EXT_IFACE -m comment --comment WDTT_EXIT_FOREIGN -j MASQUERADE 2>/dev/null || true

            [Peer]
            PublicKey = ${'$'}CURRENT_PUB
            AllowedIPs = 10.77.77.2/32
            EOF
            chmod 600 /etc/wireguard/wg-wdtt-exit.conf
            echo "WDTT_PROGRESS|0.68|Запускаю WireGuard на другом сервере..."
            systemctl enable wg-quick@wg-wdtt-exit >/dev/null ||
              { echo WDTT_ERROR=foreign_wireguard_enable_failed; exit 3; }
            systemctl restart wg-quick@wg-wdtt-exit >/dev/null ||
              { echo WDTT_ERROR=foreign_wireguard_start_failed; exit 3; }
            systemctl is-active --quiet wg-quick@wg-wdtt-exit ||
              { echo WDTT_ERROR=foreign_wireguard_start_failed; exit 3; }
            iptables -C INPUT -p udp --dport "${'$'}WG_PORT" -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null &&
              iptables -C FORWARD -i wg-wdtt-exit -o ${'$'}EXT_IFACE -s 10.77.77.0/30 -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null &&
              iptables -C FORWARD -i ${'$'}EXT_IFACE -o wg-wdtt-exit -d 10.77.77.0/30 -m conntrack --ctstate ESTABLISHED,RELATED -m comment --comment WDTT_EXIT_FOREIGN -j ACCEPT 2>/dev/null &&
              iptables -t nat -C POSTROUTING -s 10.77.77.0/30 -o "${'$'}EXT_IFACE" -m comment --comment WDTT_EXIT_FOREIGN -j MASQUERADE 2>/dev/null ||
              { echo WDTT_ERROR=foreign_firewall_failed; exit 3; }
            echo WDTT_FOREIGN_READY=1
            echo "WireGuard на другом сервере запущен: ${'$'}EXT_IFACE"
            """
        )
        DeployManager.updateProgress(0.48f, "Настраиваю WireGuard на другом сервере...")
        foreignTouched = true
        val foreignOutput = foreignSsh.exec(rootCommand(foreignConfigScript), timeout = CMD_TIMEOUT)
        markerValue(foreignOutput, "WDTT_ERROR")?.let { throw IllegalStateException(rootScriptErrorExcerpt(foreignOutput)) }
        require(markerValue(foreignOutput, "WDTT_FOREIGN_READY") == "1") {
            "другой сервер не подтвердил запуск WireGuard"
        }

        val currentConfigScript = shellScript(
            """
            FOREIGN_PUB=${shellQuote(foreignPub)}
            FOREIGN_HOST=${shellQuote(foreignHost)}
            WG_PORT=$wgPort
            CURRENT_BACKUP_DIR=${shellQuote(currentBackupDir)}
            """,
            outboundShellPrelude(),
            """
            echo "WDTT_PROGRESS|0.70|Сохраняю прежний режим выхода текущего сервера..."
            rm -rf "${'$'}CURRENT_BACKUP_DIR"
            mkdir -p "${'$'}CURRENT_BACKUP_DIR"
            chmod 700 "${'$'}CURRENT_BACKUP_DIR"
            touch "${'$'}CURRENT_BACKUP_DIR/created"
            [ ! -f /etc/wireguard/wg-wdtt-exit.conf ] ||
              { cp -a /etc/wireguard/wg-wdtt-exit.conf "${'$'}CURRENT_BACKUP_DIR/wg.conf"; touch "${'$'}CURRENT_BACKUP_DIR/had_wg_conf"; }
            [ ! -f /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf ] ||
              { cp -a /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf "${'$'}CURRENT_BACKUP_DIR/saved_wg.conf"; touch "${'$'}CURRENT_BACKUP_DIR/had_saved_wg_conf"; }
            [ ! -f /etc/wdtt/outbound.json ] ||
              { cp -a /etc/wdtt/outbound.json "${'$'}CURRENT_BACKUP_DIR/outbound.json"; touch "${'$'}CURRENT_BACKUP_DIR/had_outbound_json"; }
            [ ! -f "${'$'}WDTT_WG_OWNER_FILE" ] ||
              { cp -a "${'$'}WDTT_WG_OWNER_FILE" "${'$'}CURRENT_BACKUP_DIR/owner"; touch "${'$'}CURRENT_BACKUP_DIR/had_owner"; }
            [ ! -f "${'$'}WDTT_WG_CONFIG_OWNER_FILE" ] ||
              { cp -a "${'$'}WDTT_WG_CONFIG_OWNER_FILE" "${'$'}CURRENT_BACKUP_DIR/config-owner"; touch "${'$'}CURRENT_BACKUP_DIR/had_config_owner"; }
            systemctl is-active --quiet wdtt-wg-exit.service 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/wg_was_active" || true
            systemctl is-enabled --quiet wdtt-wg-exit.service 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/wg_was_enabled" || true
            systemctl is-active --quiet wdtt-redsocks.service 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/proxy_was_active" || true
            systemctl is-enabled --quiet wdtt-redsocks.service 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/proxy_was_enabled" || true
            systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/tun_was_active" || true
            systemctl is-enabled --quiet wdtt-tun-exit.service 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/tun_was_enabled" || true
            systemctl is-active --quiet wdtt-warp-watchdog.timer 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/warp_timer_was_active" || true
            systemctl is-enabled --quiet wdtt-warp-watchdog.timer 2>/dev/null && touch "${'$'}CURRENT_BACKUP_DIR/warp_timer_was_enabled" || true
            chmod 600 "${'$'}CURRENT_BACKUP_DIR"/*
            echo "WDTT_PROGRESS|0.72|Записываю WireGuard-настройки текущего сервера..."
            mkdir -p /etc/wireguard /etc/wdtt-plus/wg-exit
            PRIV="${'$'}(cat /etc/wdtt-plus/wg-exit/private.key)"
            cat >/etc/wireguard/wg-wdtt-exit.conf <<EOF
            [Interface]
            Address = 10.77.77.2/30
            PrivateKey = ${'$'}PRIV
            Table = off

            [Peer]
            PublicKey = ${'$'}FOREIGN_PUB
            Endpoint = ${'$'}FOREIGN_HOST:${'$'}WG_PORT
            AllowedIPs = 0.0.0.0/0
            PersistentKeepalive = 25
            EOF
            chmod 600 /etc/wireguard/wg-wdtt-exit.conf
            install -m 600 /etc/wireguard/wg-wdtt-exit.conf /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
            """,
            wireGuardPolicyScript("wireguard_vps", "другой сервер ${foreignHost}:${wgPort}")
        )
        DeployManager.updateProgress(0.72f, "Применяю WireGuard-выход на текущем сервере...")
        currentTouched = true
        val output = currentSsh.exec(rootCommand(currentConfigScript), timeout = CMD_TIMEOUT)
        if (output.contains("WDTT_ERROR=") || output.lineSequence().any { it.startsWith("error:") }) throw IllegalStateException(rootScriptErrorExcerpt(output))
        currentSsh.exec(rootCommand("rm -rf ${shellQuote("/etc/wdtt-plus/wg-exit/transactions/$transactionId")}"), timeout = 15000L)
        foreignSsh.exec(rootCommand("rm -rf ${shellQuote("/etc/wdtt-plus/wg-exit/transactions/$transactionId")}"), timeout = 15000L)
        currentTouched = false
        foreignTouched = false
        DeployManager.updateProgress(1f, "WireGuard-выход через другой сервер включён.")
        output.trim().ifBlank { "Выход через WireGuard включён для TARVIS-пользователей." }
    } catch (e: Exception) {
        var rollbackIncomplete = false
        if (foreignTouched) {
            val rollbackScript = shellScript(
                "BACKUP_DIR=${shellQuote(foreignBackupDir)}",
                """
                [ -d "${'$'}BACKUP_DIR" ] || { echo WDTT_ROLLBACK_OK=1; exit 0; }
                systemctl disable --now wg-quick@wg-wdtt-exit 2>/dev/null || true
                if command -v iptables >/dev/null 2>&1; then
                  iptables -S INPUT 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
                    while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
                  iptables -S FORWARD 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
                    while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
                  iptables -t nat -S POSTROUTING 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -t nat -D /' |
                    while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
                fi
                if [ -f "${'$'}BACKUP_DIR/had_wg_conf" ]; then
                  install -m 600 "${'$'}BACKUP_DIR/wg.conf" /etc/wireguard/wg-wdtt-exit.conf
                else
                  rm -f /etc/wireguard/wg-wdtt-exit.conf
                fi
                if [ -f "${'$'}BACKUP_DIR/had_sysctl_conf" ]; then
                  install -m 644 "${'$'}BACKUP_DIR/sysctl.conf" /etc/sysctl.d/99-wdtt-exit-forward.conf
                else
                  rm -f /etc/sysctl.d/99-wdtt-exit-forward.conf
                fi
                PREVIOUS_FORWARD="${'$'}(cat "${'$'}BACKUP_DIR/ip_forward" 2>/dev/null || echo 0)"
                sysctl -w "net.ipv4.ip_forward=${'$'}PREVIOUS_FORWARD" >/dev/null 2>&1 || true
                if [ -f "${'$'}BACKUP_DIR/was_enabled" ]; then
                  systemctl enable wg-quick@wg-wdtt-exit >/dev/null 2>&1 || true
                else
                  systemctl disable wg-quick@wg-wdtt-exit >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/was_active" ]; then
                  systemctl start wg-quick@wg-wdtt-exit >/dev/null 2>&1 || true
                else
                  systemctl stop wg-quick@wg-wdtt-exit >/dev/null 2>&1 || true
                fi
                if command -v iptables >/dev/null 2>&1; then
                  iptables -S INPUT 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
                    while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
                  iptables -S FORWARD 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -D /' |
                    while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
                  iptables -t nat -S POSTROUTING 2>/dev/null | grep 'WDTT_EXIT_FOREIGN' | sed 's/^-A /iptables -t nat -D /' |
                    while read -r cmd; do ${'$'}cmd 2>/dev/null || true; done
                  while IFS= read -r rule; do [ -z "${'$'}rule" ] || iptables ${'$'}rule 2>/dev/null || true; done <"${'$'}BACKUP_DIR/input.rules"
                  while IFS= read -r rule; do
                    [ -z "${'$'}rule" ] && continue
                    # Owned ACCEPT rules must precede a pre-existing terminal DROP.
                    rule="${'$'}(printf '%s\n' "${'$'}rule" | sed 's/^-A /-I /')"
                    iptables ${'$'}rule 2>/dev/null || exit 3
                  done <"${'$'}BACKUP_DIR/forward.rules"
                  while IFS= read -r rule; do [ -z "${'$'}rule" ] || iptables -t nat ${'$'}rule 2>/dev/null || true; done <"${'$'}BACKUP_DIR/nat.rules"
                fi
                if [ -f "${'$'}BACKUP_DIR/was_active" ] &&
                   ! systemctl is-active --quiet wg-quick@wg-wdtt-exit 2>/dev/null; then
                  exit 3
                fi
                rm -rf "${'$'}BACKUP_DIR"
                echo WDTT_ROLLBACK_OK=1
                """
            )
            suspend fun rollbackForeign(session: Session): Boolean = runCatching {
                val rollbackOutput = SSHClient(session, foreignCredentials.password)
                    .exec(rootCommand(rollbackScript), timeout = 45000L)
                markerValue(rollbackOutput, "WDTT_ROLLBACK_OK") == "1"
            }.getOrDefault(false)
            val rolledBack = foreignSession?.let { rollbackForeign(it) } ?: false
            if (!rolledBack) {
                try { foreignSession?.disconnect() } catch (_: Exception) {}
                foreignSession = runCatching {
                    createCriticalSshSession(foreignHost, foreignUser, foreignCredentials, foreignPort)
                }.getOrNull()
                if (foreignSession?.let { rollbackForeign(it) } != true) rollbackIncomplete = true
            }
        }
        if (currentTouched) {
            val rollbackCurrentScript = shellScript(
                "BACKUP_DIR=${shellQuote(currentBackupDir)}",
                outboundShellPrelude(),
                """
                [ -d "${'$'}BACKUP_DIR" ] || { echo WDTT_ROLLBACK_OK=1; exit 0; }
                wdtt_clear_external_out
                if [ -f "${'$'}BACKUP_DIR/had_wg_conf" ]; then
                  install -m 600 "${'$'}BACKUP_DIR/wg.conf" /etc/wireguard/wg-wdtt-exit.conf
                else
                  rm -f /etc/wireguard/wg-wdtt-exit.conf
                fi
                if [ -f "${'$'}BACKUP_DIR/had_saved_wg_conf" ]; then
                  install -m 600 "${'$'}BACKUP_DIR/saved_wg.conf" /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
                else
                  rm -f /etc/wdtt-plus/wg-exit/wg-wdtt-exit.conf
                fi
                if [ -f "${'$'}BACKUP_DIR/had_outbound_json" ]; then
                  install -m 600 "${'$'}BACKUP_DIR/outbound.json" /etc/wdtt/outbound.json
                else
                  rm -f /etc/wdtt/outbound.json
                fi
                if [ -f "${'$'}BACKUP_DIR/had_owner" ]; then
                  install -m 600 "${'$'}BACKUP_DIR/owner" "${'$'}WDTT_WG_OWNER_FILE"
                else
                  rm -f "${'$'}WDTT_WG_OWNER_FILE"
                fi
                if [ -f "${'$'}BACKUP_DIR/had_config_owner" ]; then
                  install -m 600 "${'$'}BACKUP_DIR/config-owner" "${'$'}WDTT_WG_CONFIG_OWNER_FILE"
                else
                  rm -f "${'$'}WDTT_WG_CONFIG_OWNER_FILE"
                fi
                if [ -f "${'$'}BACKUP_DIR/wg_was_enabled" ]; then
                  systemctl enable wdtt-wg-exit.service >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/proxy_was_enabled" ]; then
                  systemctl enable wdtt-redsocks.service >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/tun_was_enabled" ]; then
                  systemctl enable wdtt-tun-exit.service >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/wg_was_active" ]; then
                  systemctl restart wdtt-wg-exit.service >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/proxy_was_active" ]; then
                  systemctl restart wdtt-redsocks.service >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/tun_was_active" ]; then
                  systemctl restart wdtt-tun-exit.service >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/warp_timer_was_enabled" ]; then
                  systemctl enable wdtt-warp-watchdog.timer >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/warp_timer_was_active" ]; then
                  systemctl start wdtt-warp-watchdog.timer >/dev/null 2>&1 || true
                fi
                if [ -f "${'$'}BACKUP_DIR/wg_was_active" ] &&
                   ! systemctl is-active --quiet wdtt-wg-exit.service 2>/dev/null; then
                  exit 3
                fi
                if [ -f "${'$'}BACKUP_DIR/proxy_was_active" ] &&
                   ! systemctl is-active --quiet wdtt-redsocks.service 2>/dev/null; then
                  exit 3
                fi
                if [ -f "${'$'}BACKUP_DIR/tun_was_active" ] &&
                   { ! systemctl is-active --quiet wdtt-tun-exit.service 2>/dev/null ||
                     ! /usr/local/lib/wdtt/tun-exit-route status >/dev/null 2>&1; }; then
                  exit 3
                fi
                if [ -f "${'$'}BACKUP_DIR/warp_timer_was_active" ] &&
                   ! systemctl is-active --quiet wdtt-warp-watchdog.timer 2>/dev/null; then
                  exit 3
                fi
                rm -rf ${shellQuote("/etc/wdtt-plus/wg-exit/transactions/$transactionId")}
                echo WDTT_ROLLBACK_OK=1
                """
            )
            suspend fun rollbackCurrent(session: Session): Boolean = runCatching {
                val rollbackOutput = SSHClient(session, current.pass)
                    .exec(rootCommand(rollbackCurrentScript), timeout = 45000L)
                markerValue(rollbackOutput, "WDTT_ROLLBACK_OK") == "1"
            }.getOrDefault(false)
            var currentRollbackOk = currentSession?.let { rollbackCurrent(it) } ?: false
            if (!currentRollbackOk) {
                try { currentSession?.disconnect() } catch (_: Exception) {}
                currentSession = runCatching {
                    createCriticalSshSession(current)
                }.getOrNull()
                currentRollbackOk = currentSession?.let { rollbackCurrent(it) } ?: false
            }
            if (!currentRollbackOk) rollbackIncomplete = true
        }
        if (rollbackIncomplete) {
            throw IllegalStateException(
                "${e.message.orEmpty()}\nWDTT_ERROR=outbound_rollback_incomplete",
                e
            )
        }
        throw e
    } finally {
        try { currentSession?.disconnect() } catch (_: Exception) {}
        try { foreignSession?.disconnect() } catch (_: Exception) {}
    }
}

private fun File.containsBinaryToken(token: String): Boolean {
    val data = readBytes()
    val needle = token.toByteArray()
    if (needle.isEmpty() || data.size < needle.size) return false
    for (i in 0..data.size - needle.size) {
        var matched = true
        for (j in needle.indices) {
            if (data[i + j] != needle[j]) {
                matched = false
                break
            }
        }
        if (matched) return true
    }
    return false
}

private fun isUnsafeLegacyServerAsset(serverFile: File): Boolean {
	val hasCurrentLayout = serverFile.containsBinaryToken("/etc/wdtt") &&
		serverFile.containsBinaryToken("wdtt0")
	val hasLegacyMarkers = serverFile.containsBinaryToken("/etc/wireguard") ||
		serverFile.containsBinaryToken("wg0")
	return hasLegacyMarkers && !hasCurrentLayout
}

private suspend fun checkExistingInstall(
	host: String,
	user: String,
	credentials: SshCredentials,
	port: Int,
    mainPassword: String,
): ExistingInstallInfo = withContext(Dispatchers.IO) {
    val target = OutboundSshTarget(
        host = host,
        user = user,
        pass = credentials.password,
        privateKey = credentials.privateKey,
        keyPassphrase = credentials.privateKeyPassphrase,
        allowPasswordAuthentication = credentials.allowPasswordAuthentication,
        port = port,
        mainPassword = mainPassword,
    )
	val output = runSafeInspection(target, listOf("existing-install"), 30_000L) { ssh ->
		verifyRootAccess(ssh)
        ssh.execChecked(
            rootCommand(serverInstallationTraceProbeScript() + "\n" + serverUpdateRollbackProbeScript()),
            timeout = 15000L,
        )
	}
	if (output.startsWith("error:", ignoreCase = true) || output.contains("\nerror:", ignoreCase = true)) {
		throw IllegalStateException(output.trim().take(300))
	}
    validateExistingInstallProbe(output)
		fun flag(name: String): Boolean = Regex("^$name=1$", RegexOption.MULTILINE).containsMatchIn(output)
	ExistingInstallInfo(
			serviceExists = flag("SERVICE"),
			binaryExists = flag("BINARY"),
			configDirExists = flag("CONFIG_DIR"),
            installationTraceExists = existingInstallTraceExists(output),
			accessDbExists = flag("ACCESS_DB"),
			wgKeysExist = flag("WG_KEYS"),
			active = Regex("^ACTIVE=active$", RegexOption.MULTILINE).containsMatchIn(output),
            alternateServiceExists = flag("SERVICE_ALTERNATE"),
            interfaceExists = flag("INTERFACE"),
            installerStateExists = flag("INSTALLER_STATE"),
            runtimeSocketExists = flag("RUNTIME_SOCKET"),
            sysctlExists = flag("SYSCTL"),
			standaloneManaged = markerValue(output, "WDTT_STANDALONE_MANAGED") == "1",
            androidDeployManaged = markerValue(output, "WDTT_ANDROID_DEPLOY_MANAGED") == "1",
            legacyAndroidDeployCandidate = markerValue(output, "WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE") == "1",
            preservedAndroidData = markerValue(output, "WDTT_ANDROID_DATA_PRESERVED") == "1",
            incompleteAndroidDeployCandidate = markerValue(
                output,
                "WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE"
            ) == "1",
            updateRollbackState = parseServerUpdateRollbackState(output),
	)
}

internal fun validateExistingInstallProbe(output: String) {
    val flags = listOf("SERVICE", "BINARY", "CONFIG_DIR", "ACCESS_DB", "WG_KEYS",
        "WDTT_STANDALONE_MANAGED", "WDTT_ANDROID_DEPLOY_MANAGED", "WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE",
        "WDTT_ANDROID_DATA_PRESERVED", "WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE")
    require(flags.all { name ->
        val matches = Regex("^$name=([01])$", RegexOption.MULTILINE).findAll(output).toList()
        matches.size == 1
    } && listOf("SERVICE_ALTERNATE", "INTERFACE", "INSTALLER_STATE", "RUNTIME_SOCKET", "SYSCTL", "WDTT_INSTALL_TRACE").all { name ->
        val values = Regex("^$name=(.*)$", RegexOption.MULTILINE).findAll(output).toList()
        values.isEmpty() || (values.size == 1 && values.single().groupValues[1] in setOf("0", "1"))
    } && markerValue(output, "ACTIVE") in setOf("active", "inactive", "failed", "unknown", "activating", "deactivating") &&
        markerValue(output, "WDTT_UPDATE_BACKUP_STATUS") != null) {
        "Проверка VPS вернула неполные сведения. Установка не запущена; повторите проверку."
    }
}

internal fun existingInstallTraceExists(output: String): Boolean {
    val trace = markerValue(output, "WDTT_INSTALL_TRACE")
    val versions = Regex("^WDTT_INSTALL_PROBE_VERSION=(.*)$", RegexOption.MULTILINE).findAll(output).toList()
    // Legacy probes did not reliably count dangling links. Only the detailed
    // version-2 probe may declare an existing config directory harmless.
    val detailedProbe = versions.singleOrNull()?.groupValues?.get(1)?.trim() == "2"
    return trace == "1" || (markerValue(output, "CONFIG_DIR") == "1" && (!detailedProbe || trace != "0"))
}

private fun markerValue(output: String, name: String): String? =
    Regex("^$name=(.*)$", setOf(RegexOption.MULTILINE)).find(output)?.groupValues?.getOrNull(1)?.trim()


internal fun standaloneInstallerOwnershipProbeScript(pathPrefix: String = ""): String {
    val normalizedPrefix = pathPrefix.trimEnd('/')
    return serverInstallationFileHelpers() + "\n" + """
    root_prefix=${shellQuote(normalizedPrefix)}
    ownership="${'$'}root_prefix/var/lib/wdtt-server-installer/ownership"
    manual_transaction="${'$'}root_prefix/var/lib/wdtt-server-installer/transaction"
    unit="${'$'}root_prefix/etc/systemd/system/wdtt.service"
    binary="${'$'}root_prefix/usr/local/bin/wdtt-server"
    config="${'$'}root_prefix/etc/wdtt"
    passwords="${'$'}root_prefix/etc/wdtt/passwords.json"
    wg_keys="${'$'}root_prefix/etc/wdtt/wg-keys.dat"
    preserved_marker="${'$'}root_prefix/etc/wdtt/.android-deploy-preserved"
    marker='Managed by WDTT Plus standalone server installer'
    if [ -f "${'$'}ownership" ] && [ ! -L "${'$'}ownership" ] &&
       [ -f "${'$'}unit" ] && [ ! -L "${'$'}unit" ] &&
       grep -Fqx "${'$'}marker" "${'$'}ownership" &&
       grep -Fqx "# ${'$'}marker" "${'$'}unit"; then
      printf 'WDTT_STANDALONE_MANAGED=1\n'
    else
      printf 'WDTT_STANDALONE_MANAGED=0\n'
    fi
    android_marker_present=0
    if [ -f "${'$'}unit" ] && [ ! -L "${'$'}unit" ] &&
       grep -Fqx '# Managed by WDTT Plus Android deploy' "${'$'}unit" &&
       grep -Fqx '# WDTT deploy compatibility: 1' "${'$'}unit"; then
      android_marker_present=1
    fi
    android_deploy_managed=0
    if [ ! -e "${'$'}ownership" ] && [ ! -L "${'$'}ownership" ] &&
       [ ! -e "${'$'}manual_transaction" ] && [ ! -L "${'$'}manual_transaction" ] &&
       [ "${'$'}android_marker_present" = "1" ] &&
       [ -f "${'$'}binary" ] && [ ! -L "${'$'}binary" ] && [ -x "${'$'}binary" ] &&
       [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ] &&
       [ -f "${'$'}passwords" ] && [ ! -L "${'$'}passwords" ] && [ -s "${'$'}passwords" ] &&
       [ -f "${'$'}wg_keys" ] && [ ! -L "${'$'}wg_keys" ] && [ -s "${'$'}wg_keys" ] &&
       grep -Eq '^ExecStart=/usr/local/bin/wdtt-server([[:space:]]|${'$'})' "${'$'}unit" &&
       grep -Eq '(^|[[:space:]])-config-dir[[:space:]]+/etc/wdtt([[:space:]]|${'$'})' "${'$'}unit"; then
      android_deploy_managed=1
      printf 'WDTT_ANDROID_DEPLOY_MANAGED=1\n'
    else
      printf 'WDTT_ANDROID_DEPLOY_MANAGED=0\n'
    fi
    if [ ! -e "${'$'}ownership" ] && [ ! -L "${'$'}ownership" ] &&
       [ ! -e "${'$'}manual_transaction" ] && [ ! -L "${'$'}manual_transaction" ] &&
       ! grep -q '^# WDTT deploy compatibility:' "${'$'}unit" 2>/dev/null &&
       [ -f "${'$'}unit" ] && [ ! -L "${'$'}unit" ] &&
       [ -f "${'$'}binary" ] && [ ! -L "${'$'}binary" ] && [ -x "${'$'}binary" ] &&
       [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ] &&
       [ -f "${'$'}passwords" ] && [ ! -L "${'$'}passwords" ] && [ -s "${'$'}passwords" ] &&
       [ -f "${'$'}wg_keys" ] && [ ! -L "${'$'}wg_keys" ] && [ -s "${'$'}wg_keys" ] &&
       grep -Eq '^ExecStart=/usr/local/bin/wdtt-server([[:space:]]|${'$'})' "${'$'}unit" &&
       grep -Eq '(^|[[:space:]])-config-dir[[:space:]]+/etc/wdtt([[:space:]]|${'$'})' "${'$'}unit" &&
       grep -Fq 'wdtt0' "${'$'}unit"; then
      printf 'WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE=1\n'
    else
      printf 'WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE=0\n'
    fi
    preserved_extra=''
    if [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ]; then
      preserved_extra="${'$'}(find "${'$'}config" -mindepth 1 -maxdepth 1 \
        ! -path "${'$'}passwords" ! -path "${'$'}wg_keys" ! -path "${'$'}preserved_marker" \
        -print -quit 2>/dev/null || true)"
    fi
    if [ ! -e "${'$'}manual_transaction" ] && [ ! -L "${'$'}manual_transaction" ] &&
       [ ! -e "${'$'}ownership" ] && [ ! -L "${'$'}ownership" ] &&
       [ ! -e "${'$'}unit" ] && [ ! -L "${'$'}unit" ] &&
       [ ! -e "${'$'}binary" ] && [ ! -L "${'$'}binary" ] &&
       [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ] &&
       [ -f "${'$'}passwords" ] && [ ! -L "${'$'}passwords" ] && [ -s "${'$'}passwords" ] &&
       [ -f "${'$'}wg_keys" ] && [ ! -L "${'$'}wg_keys" ] && [ -s "${'$'}wg_keys" ] &&
       [ "${'$'}(stat -c '%a' "${'$'}config" 2>/dev/null || true)" = "700" ] &&
       [ "${'$'}(stat -c '%a' "${'$'}passwords" 2>/dev/null || true)" = "600" ] &&
       [ "${'$'}(stat -c '%a' "${'$'}wg_keys" 2>/dev/null || true)" = "600" ] &&
       { { [ -f "${'$'}preserved_marker" ] && [ ! -L "${'$'}preserved_marker" ] &&
             [ "${'$'}(cat "${'$'}preserved_marker" 2>/dev/null)" = 'Preserved by WDTT Plus Android deploy' ]; } ||
         { [ ! -e "${'$'}preserved_marker" ] && [ -z "${'$'}preserved_extra" ]; }; }; then
      printf 'WDTT_ANDROID_DATA_PRESERVED=1\n'
    else
      printf 'WDTT_ANDROID_DATA_PRESERVED=0\n'
    fi
    incomplete_extra=''
    if [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ]; then
      incomplete_extra="${'$'}(find "${'$'}config" -mindepth 1 -maxdepth 1 ! -path "${'$'}passwords" -print -quit 2>/dev/null || true)"
    fi
    if [ ! -e "${'$'}manual_transaction" ] && [ ! -L "${'$'}manual_transaction" ] &&
       [ "${'$'}android_deploy_managed" = "0" ] &&
       [ "${'$'}android_marker_present" = "1" ] &&
       [ ! -e "${'$'}ownership" ] && [ ! -L "${'$'}ownership" ] &&
       { { [ ! -e "${'$'}binary" ] && [ ! -L "${'$'}binary" ]; } ||
         { [ -f "${'$'}binary" ] && [ ! -L "${'$'}binary" ]; }; } &&
       { { [ ! -e "${'$'}config" ] && [ ! -L "${'$'}config" ]; } ||
         { [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ]; }; } &&
       { { [ ! -e "${'$'}passwords" ] && [ ! -L "${'$'}passwords" ]; } ||
         { [ -f "${'$'}passwords" ] && [ ! -L "${'$'}passwords" ]; }; } &&
       { { [ ! -e "${'$'}wg_keys" ] && [ ! -L "${'$'}wg_keys" ]; } ||
         { [ -f "${'$'}wg_keys" ] && [ ! -L "${'$'}wg_keys" ]; }; }; then
      printf 'WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE=1\n'
    elif [ ! -e "${'$'}manual_transaction" ] && [ ! -L "${'$'}manual_transaction" ] &&
       [ ! -e "${'$'}ownership" ] && [ ! -L "${'$'}ownership" ] &&
       [ ! -e "${'$'}unit" ] && [ ! -L "${'$'}unit" ] &&
       [ ! -e "${'$'}binary" ] && [ ! -L "${'$'}binary" ] &&
       [ -d "${'$'}config" ] && [ ! -L "${'$'}config" ] &&
       [ -f "${'$'}passwords" ] && [ ! -L "${'$'}passwords" ] && [ -s "${'$'}passwords" ] &&
       [ ! -e "${'$'}wg_keys" ] && [ -z "${'$'}incomplete_extra" ] &&
       [ "${'$'}(stat -c '%a' "${'$'}config" 2>/dev/null || true)" = "700" ] &&
       [ "${'$'}(stat -c '%a' "${'$'}passwords" 2>/dev/null || true)" = "600" ]; then
      printf 'WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE=1\n'
    else
      printf 'WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE=0\n'
    fi
    # Archived manual-installer data is informational. Active ownership and
    # pending transactions are checked explicitly below; archives are untouched.
    if wdtt_path_present "${'$'}root_prefix/lib/systemd/system/wdtt.service" ||
       wdtt_path_present "${'$'}root_prefix/run/systemd/system/wdtt.service" ||
       wdtt_path_present "${'$'}root_prefix/sys/class/net/wdtt0" ||
       wdtt_path_present "${'$'}root_prefix/run/wdtt/admin.sock" ||
       [ -e "${'$'}ownership" ] || [ -L "${'$'}ownership" ] || [ -e "${'$'}manual_transaction" ] || [ -L "${'$'}manual_transaction" ] ||
       [ -e "${'$'}unit" ] || [ -L "${'$'}unit" ] || [ -e "${'$'}binary" ] || [ -L "${'$'}binary" ] || wdtt_config_state_present "${'$'}config" ||
       [ -f "${'$'}passwords" ] || [ -f "${'$'}wg_keys" ]; then
      printf 'WDTT_INSTALL_TRACE=1\n'
    else
      printf 'WDTT_INSTALL_TRACE=0\n'
    fi
""".trimIndent()
}


internal fun deploymentOwnershipFromProbe(output: String): DeploymentOwnership {
    val requiredMarkers = listOf(
        "WDTT_STANDALONE_MANAGED",
        "WDTT_ANDROID_DEPLOY_MANAGED",
        "WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE",
        "WDTT_ANDROID_DATA_PRESERVED",
        "WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE",
        "WDTT_INSTALL_TRACE",
    )
    if (requiredMarkers.any { markerValue(output, it) !in setOf("0", "1") }) {
        throw IllegalStateException("не удалось безопасно проверить владельца установки. Изменяющая операция остановлена.")
    }
    return when {
        markerValue(output, "WDTT_STANDALONE_MANAGED") == "1" -> DeploymentOwnership.StandaloneInstaller
        markerValue(output, "WDTT_ANDROID_DEPLOY_MANAGED") == "1" -> DeploymentOwnership.AndroidDeploy
        markerValue(output, "WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE") == "1" -> DeploymentOwnership.LegacyAndroidDeploy
        markerValue(output, "WDTT_ANDROID_DATA_PRESERVED") == "1" -> DeploymentOwnership.PreservedAndroidData
        markerValue(output, "WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE") == "1" ->
            DeploymentOwnership.IncompleteAndroidDeploy
        markerValue(output, "WDTT_INSTALL_TRACE") == "0" -> DeploymentOwnership.NoInstall
        markerValue(output, "WDTT_INSTALL_TRACE") == "1" -> DeploymentOwnership.UnknownExisting
        else -> throw IllegalStateException("не удалось безопасно проверить владельца установки. Изменяющая операция остановлена.")
    }
}

private fun deploymentOwnership(ssh: SSHClient): DeploymentOwnership {
    val output = ssh.exec(rootCommand(standaloneInstallerOwnershipProbeScript()), timeout = 15_000L)
    return deploymentOwnershipFromProbe(output)
}

private fun verifyRootAccess(ssh: SSHClient) {
    val output = ssh.exec(rootCommand("printf 'WDTT_ROOT_ACCESS=ok\\n'"), timeout = 20_000L)
    validateRootAccessOutput(output)
}

internal fun validateRootAccessOutput(output: String) {
    // A missing marker does not prove a permission denial: the SSH command may
    // have timed out or lost its channel before returning a complete answer.
    friendlyAdminSudoError(output)?.let { throw IllegalStateException(it) }
    val commandErrors = output.lineSequence()
        .map(String::trim)
        .filter { it.startsWith("error:", ignoreCase = true) }
        .joinToString("\n")
    check(commandErrors.isBlank()) { commandErrors.take(2000) }
    check(markerValue(output, "WDTT_ROOT_ACCESS") == "ok") {
        "Сервер не подтвердил проверку прав администратора. Установка не запущена; проверьте соединение и повторите проверку."
    }
}

private fun markPreservedAndroidData(ssh: SSHClient) {
    val output = ssh.exec(
        rootCommand(
            "set -e; " +
                "[ -d /etc/wdtt ] && [ ! -L /etc/wdtt ]; " +
                "[ -f /etc/wdtt/passwords.json ] && [ ! -L /etc/wdtt/passwords.json ]; " +
                "[ -f /etc/wdtt/wg-keys.dat ] && [ ! -L /etc/wdtt/wg-keys.dat ]; " +
                "printf '%s\\n' 'Preserved by WDTT Plus Android deploy' > /etc/wdtt/.android-deploy-preserved.new; " +
                "chmod 600 /etc/wdtt/.android-deploy-preserved.new; " +
                "mv -f /etc/wdtt/.android-deploy-preserved.new /etc/wdtt/.android-deploy-preserved; " +
                "echo WDTT_PRESERVED_MARKER=ready"
        ),
        timeout = 15_000L
    )
    require(markerValue(output, "WDTT_PRESERVED_MARKER") == "ready") {
        "не удалось безопасно отметить сохранённые данные Android-деплоя"
    }
}

internal fun assertDeploymentMayBeUpdated(
    ownership: DeploymentOwnership,
    mode: DeployMode,
) {
    when {
        ownership == DeploymentOwnership.StandaloneInstaller -> throw IllegalStateException(
            "сервер управляется отдельным standalone-инсталлером. Android-приложение не обновляет " +
                "и не перезаписывает такую установку; используйте server-installer/install.sh на VPS."
        )
        ownership == DeploymentOwnership.UnknownExisting -> throw IllegalStateException(
            "на сервере есть неизвестная установка TARVIS без безопасных признаков Android-деплоя. " +
                "Изменяющая операция остановлена."
        )
        mode == DeployMode.FreshInstall && ownership != DeploymentOwnership.NoInstall ->
            throw IllegalStateException(
                "первичная установка остановлена: на сервере появились следы TARVIS. " +
                    "Повторите проверку и выберите безопасное действие для найденной установки."
            )
        mode == DeployMode.PreserveData && ownership !in setOf(
            DeploymentOwnership.AndroidDeploy,
            DeploymentOwnership.LegacyAndroidDeploy,
            DeploymentOwnership.PreservedAndroidData,
        ) -> throw IllegalStateException(
            "обновление с сохранением разрешено только для подтверждённой Android-установки."
        )
        ownership == DeploymentOwnership.LegacyAndroidDeploy && mode == DeployMode.ResetAll -> {
            throw IllegalStateException(
                "старая Android-установка без метки допускает только обновление с сохранением. " +
                    "После успешного обновления появится метка, а сброс по-прежнему потребует отдельного подтверждения."
            )
        }
        mode == DeployMode.ResetAll && ownership !in setOf(
            DeploymentOwnership.AndroidDeploy,
            DeploymentOwnership.PreservedAndroidData,
            DeploymentOwnership.IncompleteAndroidDeploy,
        ) ->
            throw IllegalStateException(
                "полный сброс разрешён только для установки с подтверждённой меткой Android-деплоя."
            )
        else -> Unit
    }
}

private fun assertAndroidDeployMayManageServer(ssh: SSHClient, operation: String) {
    when (deploymentOwnership(ssh)) {
        DeploymentOwnership.AndroidDeploy,
        DeploymentOwnership.PreservedAndroidData -> Unit
        DeploymentOwnership.StandaloneInstaller -> throw IllegalStateException(
            "сервер управляется standalone-инсталлером. Для $operation используйте server-installer/install.sh на VPS; Android-деплой не будет менять эту установку."
        )
        DeploymentOwnership.LegacyAndroidDeploy -> throw IllegalStateException(
            "старая Android-установка без метки не допускает $operation. Сначала выполните обновление с сохранением."
        )
        DeploymentOwnership.NoInstall,
        DeploymentOwnership.IncompleteAndroidDeploy,
        DeploymentOwnership.UnknownExisting -> throw IllegalStateException(
            "не удалось безопасно подтвердить, что установка принадлежит Android-деплою. $operation остановлено."
        )
    }
}

private fun compactRemoteTail(raw: String): String {
    val lines = raw.lineSequence()
        .map { it.trim() }
        .filter { it.isNotBlank() && !it.startsWith("WDTT_PROGRESS|") && !it.startsWith("WDTT_ERROR=") }
        .toList()
    return lines.takeLast(4).joinToString(" ").take(260)
}

internal fun friendlyDeployError(error: Throwable, operation: String): String {
    val rawFull = listOfNotNull(error.message, error.cause?.message)
        .joinToString(" ")
        .ifBlank { error.toString() }
    val raw = rawFull
        .replace(Regex("\\s+"), " ")
        .trim()
    val lower = raw.lowercase(Locale.ROOT)
    val remoteTail = compactRemoteTail(rawFull)
    val withTail: (String) -> String = { message ->
        if (remoteTail.isBlank()) message else "$message Последние строки сервера: $remoteTail"
    }
    val hint = when {
        operation.contains("экспорт", ignoreCase = true) && "permission denied" in lower ->
            "Android не разрешил записать файл экспорта в выбранное место."
        "адрес в «деплое» ведёт к другому серверу" in lower ||
            "не удалось подтвердить, что адрес в «деплое»" in lower ->
            error.message.orEmpty().take(420).ifBlank { raw.take(420) }
        "эта операция изменяет сервер и не выполняется через активный wdtt" in lower ->
            "Эта операция изменяет сервер и поэтому не выполняется через активный TARVIS. " +
                "При подключении к этому же серверу это защищает от обрыва управления. " +
                "Используйте прямой интернет или временно отключите TARVIS. " +
                "Управление другим сервером через отдельный активный профиль пока не поддерживается."
        "3proxy_source_no_curl" in lower ->
            "не удалось скачать исходники 3proxy: на сервере нет curl, и пакетный менеджер не смог его поставить."
        "3proxy_source_no_tar" in lower ->
            "не удалось распаковать исходники 3proxy: на сервере нет tar, и пакетный менеджер не смог его поставить."
        "3proxy_source_no_gzip" in lower ->
            "не удалось распаковать исходники 3proxy: на сервере нет gzip, и пакетный менеджер не смог его поставить."
        "3proxy_source_no_make" in lower ->
            "не удалось собрать 3proxy: на сервере нет make, и пакетный менеджер не смог его поставить."
        "3proxy_source_no_sha256sum" in lower ->
            "не удалось безопасно проверить архив 3proxy: на сервере нет sha256sum."
        "3proxy_source_no_compiler" in lower ->
            "не удалось собрать 3proxy: на сервере нет компилятора gcc/cc, и пакетный менеджер не смог его поставить."
        "3proxy_source_no_openssl_headers" in lower ->
            "не удалось собрать 3proxy: на сервере нет OpenSSL-заголовков. Нужен пакет libssl-dev, openssl-devel, libopenssl-devel или openssl-dev в зависимости от Linux-дистрибутива."
        "3proxy_source_no_pcre2_headers" in lower ->
            "не удалось собрать актуальный 3proxy: на сервере нет заголовков PCRE2. Нужен пакет libpcre2-dev или pcre2-devel в зависимости от Linux-дистрибутива."
        "3proxy_source_download_failed" in lower ->
            "не удалось скачать закреплённый выпуск 3proxy с GitHub. Проверьте, открывается ли github.com с сервера и не блокирует ли сеть исходящие HTTPS-подключения."
        "3proxy_source_checksum_failed" in lower ->
            "контрольная сумма архива 3proxy не совпала с закреплённым выпуском. Архив не был распакован или запущен."
        "3proxy_source_unpack_failed" in lower ->
            "архив 3proxy скачался, но сервер не смог его распаковать. Возможен битый архив, нехватка места или проблема с tar/gzip."
        "3proxy_source_build_failed" in lower ->
            withTail("исходники 3proxy скачались, но сборка на сервере не завершилась. Часто причина в отсутствующих dev-пакетах libc, нестандартной ОС или ошибке компилятора.")
        "3proxy_source_binary_missing" in lower ->
            "сборка 3proxy завершилась без явной ошибки, но готовый файл 3proxy не найден."
        "3proxy_source_install_failed" in lower ->
            "3proxy собрался, но сервер не дал записать файл в /usr/local/bin. Проверьте root-права SSH-пользователя и sudo."
        "3proxy_install_failed" in lower || "3proxy_not_installed" in lower ->
            "не удалось установить закреплённый выпуск 3proxy из проверенных исходников. Повторите установку: приложение покажет конкретный шаг, на котором она сорвалась."
        "systemd_required" in lower ->
            "для прокси на этом сервере нужна systemd-служба. На сервере не найден systemctl, поэтому приложение не может безопасно запустить 3proxy как сервис."
        "curl_not_installed" in lower ->
            "на сервере не найден curl, поэтому проверка внешнего IP не выполнилась."
        "local_proxy_check_failed" in lower ->
            "проверка не устанавливает прокси: она подключается к уже запущенному SOCKS5 на 127.0.0.1 с указанными портом, логином и паролем. Подключение не удалось. Нажмите «Установить» или проверьте эти данные."
        "local_proxy_service_inactive" in lower ->
            "служба wdtt-3proxy не запущена. Нажмите «Установить», чтобы создать или обновить прокси на сервере."
        "local_proxy_service_still_active" in lower ->
            "приложение отправило команду остановки, но служба wdtt-3proxy всё ещё запущена или осталась в автозапуске. Проверьте права пользователя SSH."
        "local_proxy_remove_failed" in lower ->
            "сервер не подтвердил полное удаление локального прокси. Служба, конфигурация или правило firewall ещё остались; повторите удаление и откройте диагностику сервера."
        "local_proxy_helper_write_failed" in lower ->
            "не удалось безопасно записать служебный скрипт firewall для 3proxy. Проверьте наличие coreutils/base64 и права записи в /usr/local/lib/wdtt."
        "local_proxy_firewall_failed" in lower ->
            "прокси запустился, но сервер не смог открыть его порты в firewall. Служба остановлена, чтобы интерфейс не показывал неработающий режим."
        "external_proxy_check_failed" in lower ->
            "внешний TCP-прокси не ответил на проверку. Проверьте адрес, порт, логин и пароль."
        "external_proxy_service_inactive" in lower ->
            "служба перенаправления через внешний TCP-прокси не запустилась. Приложение откатило правила и вернуло прямой выход, чтобы интернет через VPN не остался сломанным."
        "external_proxy_helper_write_failed" in lower ->
            "не удалось безопасно записать служебный скрипт маршрутизации внешнего прокси. Проверьте наличие coreutils/base64 и права записи в /usr/local/lib/wdtt."
        "external_proxy_route_install_failed" in lower ->
            "служба внешнего прокси запустилась, но сервер не применил постоянное правило маршрутизации TARVIS. Режим отключён и прямой выход сохранён."
        "external_proxy_apply_failed" in lower ->
            externalProxyFailureMessage(rawFull)
        "external_proxy_test_not_redirected" in lower ->
            "проверочный запрос не прошёл через правило перенаправления redsocks. Внешний прокси отключён, восстановлен прямой выход TARVIS."
        "external_proxy_test_temp_failed" in lower ->
            "не удалось создать временный файл проверки прокси. Внешний выход отключён; проверьте свободное место и права в /tmp на сервере."
        "external_proxy_test_rule_failed" in lower ->
            "сервер не разрешил создать временное правило для проверки пути TARVIS через внешний прокси. Режим не считается проверенным и был отключён."
        "external_proxy_remove_failed" in lower ->
            "сервер не подтвердил полное удаление внешнего TCP-прокси. Служба, конфигурация или правило перенаправления ещё остались."
        "redsocks_not_installed" in lower ->
            "не удалось установить компонент перенаправления через внешний TCP-прокси. Проверьте пакетный менеджер и доступ сервера к интернету."
        "iptables_required" in lower ->
            "на сервере не найдены правила межсетевого экрана iptables, без них этот режим не включить."
        "wdtt_iface_not_found" in lower ->
            "на сервере не найден интерфейс TARVIS. Сначала запустите сервер TARVIS и проверьте подключение."
        "wdtt_test_source_missing" in lower ->
            "интерфейс TARVIS запущен без IPv4-адреса, поэтому безопасно проверить реальный путь клиентского трафика не получилось."
        "wireguard_tools_required" in lower ->
            "на сервере не найдены инструменты WireGuard, без них этот режим не включить."
        "warp_profile_ipv4_required" in lower ->
            "в профиле WARP нет IPv4-адреса или маршрута 0.0.0.0/0. Такой профиль нельзя использовать для IPv4-подсети TARVIS. Прежняя регистрация сохранена."
        "wireguard_exit_ipv6_disabled" in lower || "wireguard_exit_ipv6_unavailable" in lower || "ipv6 is disabled on this device" in lower ->
            "сервер запретил назначение IPv6-адреса WireGuard-интерфейсу или не поддерживает его. Автоматический WARP пробует IPv4 в той же операции. Если включение всё равно завершилось ошибкой, откройте подробности последнего запуска. Для импортированного WireGuard-файла проверьте IPv6-адреса в конфигурации. Системные настройки IPv6 приложение не меняет."
        "wireguard_exit_not_supported" in lower ->
            withTail("ядро VPS не поддерживает создание WireGuard-интерфейса. Проверьте поддержку WireGuard и ограничения виртуализации у провайдера VPS.")
        "wireguard_exit_config_invalid" in lower ->
            withTail("WireGuard отклонил конфигурацию. Восстановите автоматический WARP либо проверьте импортированный WireGuard-файл. Значения ключей скрыты.")
        "wireguard_exit_service_inactive" in lower ->
            withTail("служба WireGuard-выхода не запустилась. Приложение удалило частично созданный интерфейс и маршруты и сохранило прямой выход. Откройте диагностику, чтобы увидеть причину запуска systemd.")
        "tun_interface_not_found" in lower ->
            "выбранный TUN-интерфейс не найден на сервере. Запустите создающую его службу и обновите список кандидатов."
        "tun_interface_not_up" in lower ->
            "выбранный TUN-интерфейс найден, но не поднят. Сначала запустите создающую его службу."
        "tun_interface_is_primary" in lower ->
            "основной сетевой интерфейс сервера нельзя использовать как TUN-выход TARVIS. Выберите интерфейс, созданный TUN-службой."
        "tun_interface_mismatch" in lower ->
            "активная служба TUN-выхода настроена на другой интерфейс. Обновите состояние и включите нужный интерфейс заново."
        "tun_exit_service_inactive" in lower ->
            withTail("служба маршрутизации через TUN-интерфейс не запустилась. Частичные правила удалены, прямой выход сохранён.")
        "tun_exit_route_inactive" in lower ->
            "служба TUN-выхода запущена, но не смогла применить все управляемые маршруты и правила. Режим отключён и прямой выход сохранён."
        "tun_ip_forward_failed" in lower ->
            "сервер не разрешил включить пересылку IPv4-пакетов, без которой трафик клиентов нельзя передать из TARVIS в TUN. Прежний внешний режим отключён, прямой выход сохранён."
        "tun_exit_check_failed" in lower ->
            withTail("маршруты через TUN применились, но реальный HTTPS-трафик TARVIS через них не прошёл. Режим отключён и прямой выход сохранён; проверьте маршрутизацию TUN-приложения.")
        "tun_exit_remove_failed" in lower ->
            "сервер не подтвердил полное удаление управляемой TUN-службы или её правил. Сам внешний TUN-интерфейс приложение не удаляло."
        "tun_exit_ownership_conflict" in lower ->
            "таблица маршрутизации 110 или служебные пути TUN-выхода уже заняты конфигурацией, которой TARVIS не владеет. Приложение ничего не удалило; освободите конфликт вручную или выберите другой сервер."
        "tun_exit_not_owned" in lower ->
            "служебные файлы TUN-выхода не имеют маркера TARVIS. Для безопасности приложение отказалось их удалять."
        "external_interface_not_found" in lower ->
            "не удалось определить основной сетевой интерфейс сервера, поэтому безопасно отделить его от TUN-выхода нельзя."
        "iproute_required" in lower ->
            "на сервере не найден набор команд iproute2, необходимый для управляемой маршрутизации."
        "direct_cleanup_failed" in lower ->
            "сервер не подтвердил полную остановку прежнего WireGuard, TUN или прокси-выхода. Запустите «Диагностику» и не включайте другой режим, пока оставшийся маршрут не будет устранён."
        "wireguard_not_active" in lower ->
            "WireGuard-выход TARVIS сейчас не запущен. Включите «Бесплатный WARP», «Другой сервер» или «VPN/WireGuard-файл», затем повторите проверку."
        "wireguard_exit_check_failed" in lower ->
            "WireGuard-интерфейс запущен, но проверочный сайт через него не открылся. Проверьте конфиг, endpoint, NAT и доступ второго сервера/VPN к интернету."
        "wireguard_vps_current_remove_failed" in lower ->
            "текущий VPS не подтвердил полное удаление WireGuard-выхода. Прямой маршрут, служба или рабочий конфиг ещё остались."
        "wireguard_vps_previous_server_requires_removal" in lower ->
            "на текущем VPS сохранён другой дополнительный сервер. Сначала откройте прежний адрес и нажмите «Удалить», чтобы не оставить на нём работающую WireGuard-службу, затем настройте новый."
        "foreign_wireguard_not_owned" in lower ->
            "на дополнительном VPS найден интерфейс wg-wdtt-exit, но приложение не подтвердило, что конфигурация была создана TARVIS. Файл не удалён, чтобы не повредить чужую настройку."
        "foreign_wireguard_remove_failed" in lower ->
            "дополнительный VPS не подтвердил полное удаление созданной TARVIS конфигурации WireGuard или её правил firewall."
        "imported_wireguard_remove_failed" in lower ->
            "сервер не подтвердил удаление импортированного VPN/WireGuard-файла. Другие активные режимы выхода не очищались."
        "warp_registration_reset_failed" in lower ->
            "сервер не подтвердил удаление текущей регистрации и профиля WARP."
        "warp_remove_failed" in lower ->
            "сервер не подтвердил полное удаление WARP: остался профиль, инструмент или служба автоматической проверки."
        "warp_unsupported_arch" in lower ->
            "автоматический WARP поддерживает Linux amd64 — ту же архитектуру, для которой собирается сервер TARVIS. На этом сервере определена другая архитектура."
        "warp_download_tools_missing" in lower ->
            "на сервере нет curl, поэтому безопасно скачать wgcf не получилось. Проверьте пакетный менеджер и доступ сервера к интернету."
        "warp_checksum_tool_missing" in lower ->
            "на сервере нет sha256sum, поэтому приложение отказалось запускать wgcf без проверки контрольной суммы."
        "warp_wgcf_download_failed" in lower ->
            "не удалось получить совместимый wgcf с корректной SHA-256. Проверены свежий выпуск и закреплённая резервная версия; ни один файл не был запущен."
        "warp_wgcf_update_check_failed" in lower ->
            withTail("новый wgcf не смог подтвердить генерацию профиля из сохранённой регистрации. Установленная версия, регистрация и профиль сохранены. Причина проверки указана в подробностях; автоматически сбрасывать регистрацию не требуется.")
        "warp_wgcf_install_failed" in lower ->
            "не удалось атомарно установить проверенный wgcf. Прежний исполняемый файл сохранён; проверьте свободное место и права записи на сервере."
        "warp_account_invalid" in lower ->
            "файл регистрации WARP имеет небезопасный тип. Автоматическая замена и новая регистрация не выполнялись; проверьте файл wgcf-account.toml на сервере."
        "warp_wgcf_update_rolled_back" in lower ->
            "новый wgcf прошёл проверку файла, но не смог прочитать действующую WARP-регистрацию. Приложение вернуло предыдущий бинарник."
        "warp_registration_rate_limited" in lower ->
            "Cloudflare временно ограничил новые регистрации WARP для IP этого сервера (429). Не повторяйте попытки подряд; подождите и попробуйте позже либо используйте другой IP/VPS."
        "warp_registration_certificate_failed" in lower ->
            "сервер не смог проверить TLS-сертификат WARP API. Проверьте дату и время VPS, синхронизацию часов и пакет корневых CA-сертификатов."
        "warp_registration_tls_failed" in lower ->
            "TLS-соединение VPS с api.cloudflareclient.com не завершилось. Вероятна фильтрация или поломка маршрута для IP сервера; проверьте доступ у хостера или попробуйте другой IP/VPS."
        "warp_registration_dns_failed" in lower ->
            "VPS не смог определить адрес api.cloudflareclient.com. Проверьте DNS-настройки и исходящий доступ сервера."
        "warp_registration_network_failed" in lower ->
            "VPS не смог установить сетевое соединение с api.cloudflareclient.com. Проверьте исходящий HTTPS, маршрутизацию и ограничения хостера."
        "warp_registration_rejected" in lower ->
            "Cloudflare отклонил регистрацию WARP для этого запроса или IP сервера. Повторные попытки подряд не помогут; попробуйте позже или с другого IP/VPS."
        "warp_registration_service_failed" in lower ->
            "WARP API вернул серверную ошибку. Это может быть временный сбой Cloudflare или изменение API; повторите попытку позже."
        "warp_registration_failed" in lower ->
            "wgcf не завершил регистрацию бесплатного WARP, но безопасно определить причину ответа не удалось. Запустите диагностику сервера и проверьте доступ VPS к api.cloudflareclient.com."
        "warp_watchdog_enable_failed" in lower ->
            "WARP прошёл проверку трафика, но служба автопроверки не включилась. Включение отменено, восстановлен прямой выход; регистрация и профиль сохранены."
        "warp_profile_generation_failed" in lower ->
            withTail("регистрация WARP найдена, но wgcf не смог создать WireGuard-профиль. Существующие ключи сохранены; повторите восстановление.")
        "warp_profile_invalid" in lower ->
            "wgcf создал неполный WireGuard-профиль. Он не был применён к серверу."
        "warp_mtu_invalid" in lower ->
            "сервер отклонил MTU WARP: допустимо только целое значение от 1280 до 1500."
        "warp_trace_check_failed" in lower ->
            withTail("WireGuard запустился, но Cloudflare не подтвердил warp=on/plus даже после безопасного подбора MTU/endpoint. Возможны временный сбой endpoint, блокировка WARP у провайдера VPS или региональное ограничение Cloudflare. При установке приложение вернуло прямой выход; можно попробовать «Сбросить регистрацию WARP» и затем «Установить / восстановить».")
        "warp_mode_not_active" in lower ->
            "бесплатный WARP сейчас не выбран как активный выход TARVIS. Сначала нажмите «Установить / восстановить»."
        "warp_account_missing" in lower ->
            "на сервере не найдена регистрация бесплатного WARP. Нажмите «Установить / восстановить» и подтвердите условия Cloudflare."
        "warp_profile_missing" in lower ->
            "регистрация WARP есть, но WireGuard-профиль отсутствует. Нажмите «Установить / восстановить»."
        "outbound_rollback_incomplete" in lower ->
            "настройка не завершилась, и один из серверов не подтвердил автоматическое восстановление прежнего состояния. Проверьте оба VPS вручную перед повторной попыткой."
        "foreign_ext_iface_not_found" in lower ->
            "на другом сервере не удалось определить основной сетевой интерфейс."
        "foreign_ip_forward_failed" in lower ->
            "на другом сервере не удалось включить пересылку IPv4. Приложение попыталось восстановить его прежние настройки."
        "foreign_wireguard_enable_failed" in lower ->
            "на другом сервере не удалось включить автозапуск WireGuard. Приложение попыталось восстановить его прежние настройки."
        "foreign_wireguard_start_failed" in lower ->
            "WireGuard на другом сервере не запустился. Приложение попыталось восстановить прежний конфиг, службу и сетевые правила."
        "foreign_firewall_failed" in lower ->
            "WireGuard на другом сервере запустился, но правила порта или NAT не применились. Приложение попыталось восстановить прежнее состояние."
        "ssh-сервер отклонил приватный ключ" in lower ||
            "ssh-сервер отклонил пароль" in lower ||
            "не удалось расшифровать приватный ssh-ключ" in lower ||
            "приватный ssh-ключ повреждён" in lower ->
            error.message.orEmpty().take(260).ifBlank { raw.take(260) }
        "root privileges required" in lower ||
            "sudo not found" in lower ->
            "для операции нужны права администратора на сервере: войдите под root или установите sudo."
        "auth fail" in lower ||
            "authentication failed" in lower ||
            "auth cancel" in lower ||
            "permission denied" in lower ->
            "не удалось войти по SSH. Проверьте логин, SSH-пароль или приватный ключ, пароль ключа и порт."
        "connection refused" in lower ->
            "Сервер доступен, но SSH-порт отклоняет подключение. Проверьте SSH-порт и правила межсетевого экрана."
        "unknownhost" in lower ||
            "unknown host" in lower ||
            "name or service not known" in lower ||
            "no address associated" in lower ->
            "не удалось найти сервер. Проверьте IP или домен."
        "timeout" in lower ||
            "timed out" in lower ->
            "Сервер не ответил вовремя. Проверьте сеть, IP, SSH-порт и правила межсетевого экрана."
        "network is unreachable" in lower ||
            "no route to host" in lower ->
            "Сервер недоступен из текущей сети. Проверьте интернет, IP и правила межсетевого экрана."
        "session is down" in lower || "ssh-сессия разорвана" in lower ||
            "ssh channel closed before exit status" in lower ||
            "connection reset" in lower || "socket closed" in lower ||
            "pipe closed" in lower || "broken pipe" in lower ||
            "channel is not opened" in lower ->
            "SSH-сессия оборвалась во время операции. Повторите действие после проверки соединения."
        "no_passwords_json" in lower ||
            "passwords.json" in lower && ("не найден" in lower || "не отдал" in lower) ->
            "на сервере не найдена база TARVIS. Сначала выполните деплой или проверьте путь /etc/wdtt/passwords.json."
        "главный пароль" in lower ||
            "main_password" in lower && "пуст" !in lower ->
            "главный пароль администратора не совпадает с сервером."
        "это не файл бэкапа" in lower ||
            "format" in lower && "wdtt-server-backup" in lower ->
            "выбран файл не того формата. Нужен JSON-экспорт TARVIS."
        "контрольн" in lower && ("не совпала" in lower || "нет" in lower) ->
            "файл импорта повреждён или изменён: проверка целостности не пройдена."
        "passwords должен быть объектом" in lower ||
            "devices должен быть объектом" in lower ||
            "некоррект" in lower ||
            "неподдерживаемая версия" in lower ||
            "слишком" in lower ->
            "файл импорта повреждён или не соответствует ожидаемой структуре: ${raw.take(160)}"
        "wdtt.service" in lower && "active" in lower ->
            "импорт записан, но сервис wdtt.service не запустился. Проверьте журнал сервиса на сервере."
        else -> raw.take(180).ifBlank { "операция «$operation» завершилась с неизвестной ошибкой" }
    }
    return capitalizeUserSentence(hint)
}

private fun decodeBase64Text(value: String): String =
    String(Base64.getDecoder().decode(value), Charsets.UTF_8)

private fun encodeBase64Text(value: String): String =
    Base64.getEncoder().encodeToString(value.toByteArray(Charsets.UTF_8))

private fun sha256Text(value: String): String =
    MessageDigest.getInstance("SHA-256")
        .digest(value.toByteArray(Charsets.UTF_8))
        .joinToString("") { "%02x".format(it) }

private fun JSONObject.childObject(name: String): JSONObject {
    val current = optJSONObject(name)
    if (current != null) return current
    val created = JSONObject()
    put(name, created)
    return created
}

private fun dbSummary(dbJson: String): JSONObject = JSONObject(dbJson)

private fun String.isValidBase64Key(): Boolean =
    runCatching { Base64.getDecoder().decode(this) }.getOrNull()?.size == 32

private fun String.isValidPortsSpec(): Boolean {
    val parts = split(",").map { it.trim() }
    return parts.size == 3 && parts.all { it.toIntOrNull()?.let { port -> port in 1..65535 } == true }
}

internal fun String.isValidPublicHost(): Boolean {
    val value = trim()
    if (value.isBlank() || value.length > 253 || value.any { it == '/' || it == '\\' || it == ':' || it == '@' }) return false
    val ipv4 = Regex("^(25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)(\\.(25[0-5]|2[0-4]\\d|1\\d\\d|[1-9]?\\d)){3}$")
    if (ipv4.matches(value)) return true
    if (value.startsWith(".") || value.endsWith(".") || value.contains("..")) return false
    val labels = value.split(".")
    if (labels.size < 2) return false
    return labels.all { label ->
        label.isNotBlank() &&
            label.length <= 63 &&
            !label.startsWith("-") &&
            !label.endsWith("-") &&
            label.all { it.isLetterOrDigit() || it == '-' }
    }
}

private fun JSONObject.optStringLength(name: String, limit: Int, owner: String) {
    require(optString(name, "").length <= limit) { "$name у $owner слишком длинный" }
}

private fun validateBindHistoryEntry(pass: String, index: Int, event: JSONObject) {
    val owner = "bind_history[$index] пароля $pass"
    event.optStringLength("device_id", 256, owner)
    event.optStringLength("device_name", 120, owner)
    event.optStringLength("device_ip", 64, owner)
    event.optStringLength("remote_ip", 64, owner)
    event.optStringLength("country", 32, owner)
    event.optStringLength("note", 256, owner)
    val status = event.optString("status", "")
    require(status in setOf("active", "unbound", "denied_mismatch")) { "неизвестный status у $owner" }
    listOf("bound_at", "unbound_at", "event_at").forEach { field ->
        require(event.optLong(field, 0) >= 0) { "$field у $owner должен быть >= 0" }
    }
}

private fun validateTrafficBucket(owner: String, index: Int, bucket: JSONObject) {
    val date = bucket.optString("date", "")
    require(Regex("^\\d{4}-\\d{2}-\\d{2}$").matches(date)) { "traffic[$index] у $owner должен содержать дату YYYY-MM-DD" }
    require(bucket.optLong("down_bytes", 0) >= 0) { "down_bytes traffic[$index] у $owner должен быть >= 0" }
    require(bucket.optLong("up_bytes", 0) >= 0) { "up_bytes traffic[$index] у $owner должен быть >= 0" }
}

private fun validatePasswordEntry(pass: String, entry: JSONObject) {
    require(pass.isNotBlank()) { "пустой пароль в passwords" }
    require(pass.length <= 256) { "пароль в passwords слишком длинный" }
    entry.optStringLength("device_id", 256, "пароля $pass")
    entry.optStringLength("label", 120, "пароля $pass")
    entry.optStringLength("vk_hash", 512, "пароля $pass")
    val expiresAt = entry.optLong("expires_at", 0)
    val purgeAfter = entry.optLong("purge_after", 0)
    require(expiresAt >= 0) { "expires_at у пароля $pass должен быть >= 0" }
    require(purgeAfter >= 0) { "purge_after у пароля $pass должен быть >= 0" }
    require(expiresAt != 0L || purgeAfter == 0L) {
        "purge_after у бессрочного пароля $pass должен быть 0"
    }
    require(purgeAfter == 0L || purgeAfter >= expiresAt) {
        "purge_after у пароля $pass не может быть раньше expires_at"
    }
    require(entry.optLong("down_bytes", 0) >= 0) { "down_bytes у пароля $pass должен быть >= 0" }
    require(entry.optLong("up_bytes", 0) >= 0) { "up_bytes у пароля $pass должен быть >= 0" }
    val ports = entry.optString("ports", "")
    require(ports.isBlank() || ports.isValidPortsSpec()) { "некорректные ports у пароля $pass" }
    val history = entry.optJSONArray("bind_history")
    if (history != null) {
        require(history.length() <= 500) { "bind_history у пароля $pass слишком большой" }
        for (i in 0 until history.length()) {
            val event = history.optJSONObject(i)
                ?: throw IllegalArgumentException("bind_history у пароля $pass должен содержать объекты")
            validateBindHistoryEntry(pass, i, event)
        }
    }
    val traffic = entry.optJSONArray("traffic")
    if (traffic != null) {
        require(traffic.length() <= 500) { "traffic у пароля $pass слишком большой" }
        for (i in 0 until traffic.length()) {
            val bucket = traffic.optJSONObject(i)
                ?: throw IllegalArgumentException("traffic у пароля $pass должен содержать объекты")
            validateTrafficBucket("пароля $pass", i, bucket)
        }
    }
    val trafficImports = if (entry.has("traffic_imports")) {
        entry.optJSONObject("traffic_imports")
            ?: throw IllegalArgumentException("traffic_imports у пароля $pass должен быть объектом")
    } else {
        null
    }
    if (trafficImports != null) {
        require(trafficImports.length() <= 1_000) { "traffic_imports у пароля $pass слишком большой" }
        trafficImports.keys().forEach { operationId ->
            require(operationId.isNotBlank() && operationId.length <= 160) {
                "некорректный operation-id в traffic_imports у пароля $pass"
            }
            val imported = trafficImports.optJSONObject(operationId)
                ?: throw IllegalArgumentException("traffic_imports у пароля $pass должен содержать объекты")
            require(imported.optLong("down_bytes", 0) >= 0) {
                "down_bytes в traffic_imports у пароля $pass должен быть >= 0"
            }
            require(imported.optLong("up_bytes", 0) >= 0) {
                "up_bytes в traffic_imports у пароля $pass должен быть >= 0"
            }
            require(imported.optLong("applied_at", 0) >= 0) {
                "applied_at в traffic_imports у пароля $pass должен быть >= 0"
            }
        }
    }
}

private fun validateDeviceEntry(deviceId: String, device: JSONObject) {
    require(deviceId.isNotBlank()) { "пустой ключ устройства в devices" }
    require(deviceId.length <= 256) { "ключ устройства слишком длинный" }
    val storedId = device.optString("device_id", deviceId)
    require(storedId.isNotBlank()) { "device_id устройства $deviceId пустой" }
    val ip = device.optString("ip")
    require(ip.isBlank() || Regex("^10\\.66\\.66\\.([2-9]|[1-9][0-9]|1[0-9]{2}|2[0-4][0-9]|250)$").matches(ip)) {
        "некорректный IP устройства $deviceId"
    }
    val priv = device.optString("priv_key")
    val pub = device.optString("pub_key")
    require(priv.isBlank() || priv.isValidBase64Key()) { "некорректный priv_key устройства $deviceId" }
    require(pub.isBlank() || pub.isValidBase64Key()) { "некорректный pub_key устройства $deviceId" }
    listOf("name", "model").forEach { device.optStringLength(it, 120, "устройства $deviceId") }
    listOf("manufacturer", "brand", "android_version", "abi", "app_version", "locale", "country").forEach {
        device.optStringLength(it, 64, "устройства $deviceId")
    }
    device.optStringLength("time_zone", 96, "устройства $deviceId")
    device.optStringLength("remote_ip", 64, "устройства $deviceId")
    require(device.optInt("sdk", 0) >= 0) { "sdk устройства $deviceId должен быть >= 0" }
    require(device.optLong("last_seen_at", 0) >= 0) { "last_seen_at устройства $deviceId должен быть >= 0" }
}

private fun validateAdminProfile(profile: JSONObject?) {
    if (profile == null) return
    profile.optStringLength("vk_hashes", 2048, "admin_profile")
    profile.optStringLength("secondary_vk_hash", 512, "admin_profile")
    profile.optStringLength("profile_name", 48, "admin_profile")
    profile.optStringLength("sni", 253, "admin_profile")
    profile.optStringLength("vpn_dns_selection", 32, "admin_profile")
    profile.optStringLength("vpn_dns_custom", 64, "admin_profile")
    if (profile.has("workers_per_hash")) {
        require(profile.optInt("workers_per_hash", 0) in 1..128) { "workers_per_hash в admin_profile должен быть 1..128" }
    }
    if (profile.has("protocol")) {
        require(profile.optString("protocol").lowercase() in setOf("udp", "tcp")) { "protocol в admin_profile должен быть udp или tcp" }
    }
    if (profile.has("listen_port")) {
        require(profile.optInt("listen_port", 0) in 1..65535) { "listen_port в admin_profile некорректен" }
    }
    if (profile.has("vpn_dns_selection")) {
        val rawSelection = profile.optString("vpn_dns_selection").trim().lowercase()
        require(normalizeVpnDnsSelectionId(rawSelection) == rawSelection) {
            "vpn_dns_selection в admin_profile некорректен"
        }
        val custom = decodeStoredCustomVpnDnsServers(profile.optString("vpn_dns_custom", ""))
        require(rawSelection != com.wdtt.plus.VPN_DNS_CUSTOM_ID || custom.isNotEmpty()) {
            "для custom DNS в admin_profile нужны IPv4-адреса"
        }
    }
    val ports = profile.optString("ports", "")
    require(ports.isBlank() || ports.isValidPortsSpec()) { "ports в admin_profile некорректны" }
    require(profile.optLong("updated_at", 0L) >= 0L) { "updated_at в admin_profile должен быть >= 0" }
    profile.optJSONArray("device_ids")?.let { ids ->
        require(ids.length() <= 64) { "слишком много device_ids в admin_profile" }
        for (index in 0 until ids.length()) {
            require(ids.optString(index).length <= 256) { "device_id в admin_profile слишком длинный" }
        }
    }
}

internal fun validatePasswordsDbStructure(db: JSONObject) {
    require(db.has("main_password")) { "в базе нет main_password" }
    require(db.optString("main_password").isNotBlank()) { "main_password пустой" }
    require(db.optString("main_password").length <= 256) { "main_password слишком длинный" }
    require(db.optString("admin_id", "").length <= 64) { "admin_id слишком длинный" }
    require(db.optString("bot_token", "").length <= 256) { "bot_token слишком длинный" }
    val passwords = db.optJSONObject("passwords") ?: throw IllegalArgumentException("passwords должен быть объектом")
    val devices = db.optJSONObject("devices") ?: throw IllegalArgumentException("devices должен быть объектом")
    require(passwords.length() <= 500) { "в бэкапе больше 500 паролей" }
    require(devices.length() <= 500) { "в бэкапе больше 500 устройств" }
    val dns = db.optString("dns", "")
    require(dns.isBlank() || dns.length <= 256) { "dns слишком длинный" }
    val publicHost = db.optString("public_ip", "")
    require(publicHost.isBlank() || publicHost.isValidPublicHost()) {
        "public_ip должен быть доменом или IPv4 без http:// и без порта"
    }
    val defaultPorts = db.optString("default_ports", "")
    require(defaultPorts.isBlank() || defaultPorts.isValidPortsSpec()) { "default_ports должен быть в формате DTLS,WG,TUN" }
    val maxPasswords = db.optInt("max_passwords", 50)
    require(maxPasswords in 0..500) { "max_passwords должен быть 0..500" }
    require(db.optLong("admin_down_bytes", 0) >= 0) { "admin_down_bytes должен быть >= 0" }
    require(db.optLong("admin_up_bytes", 0) >= 0) { "admin_up_bytes должен быть >= 0" }
    val adminTraffic = db.optJSONArray("admin_traffic")
    if (adminTraffic != null) {
        require(adminTraffic.length() <= 500) { "admin_traffic слишком большой" }
        for (i in 0 until adminTraffic.length()) {
            val bucket = adminTraffic.optJSONObject(i)
                ?: throw IllegalArgumentException("admin_traffic должен содержать объекты")
            validateTrafficBucket("admin_traffic", i, bucket)
        }
    }
    validateAdminProfile(db.optJSONObject("admin_profile"))
    passwords.keys().forEach { pass ->
        val entry = passwords.optJSONObject(pass) ?: throw IllegalArgumentException("passwords.$pass должен быть объектом")
        validatePasswordEntry(pass, entry)
        entry.optString("device_id", "").takeIf { it.isNotBlank() }?.let { deviceId ->
            require(devices.has(deviceId)) { "у пароля $pass указано отсутствующее устройство $deviceId" }
        }
    }
    devices.keys().forEach { deviceId ->
        val device = devices.optJSONObject(deviceId) ?: throw IllegalArgumentException("devices.$deviceId должен быть объектом")
        validateDeviceEntry(deviceId, device)
    }
}

internal fun validatePasswordsDbForPreserving(
    db: JSONObject,
    replacementMainPassword: String
): Boolean {
    val mainPasswordNeedsRecovery =
        !db.has("main_password") || db.optString("main_password").isBlank()
    if (!mainPasswordNeedsRecovery) {
        validatePasswordsDbStructure(db)
        return false
    }
    require(replacementMainPassword.isNotBlank()) {
        "main_password пустой; укажите главный пароль в параметрах сервера"
    }
    val validatedCopy = JSONObject(db.toString())
        .put("main_password", replacementMainPassword)
    validatePasswordsDbStructure(validatedCopy)
    return true
}

internal fun prepareDeployDatabaseJson(
    currentJson: String?,
    mainPassword: String,
    adminId: String,
    botToken: String,
    dns: String,
    ports: String,
    disableBot: Boolean = false
): String {
    return mergeDeployInstallSettings(currentJson, mainPassword, adminId, botToken, dns, ports, disableBot)
}

private fun validateWgKeysDat(value: String) {
    val lines = value.trim().lines().map { it.trim() }.filter { it.isNotBlank() }
    require(lines.size == 4) { "wg-keys.dat должен содержать ровно 4 ключа" }
    lines.forEachIndexed { index, key ->
        require(key.isValidBase64Key()) { "ключ WireGuard #${index + 1} некорректен" }
    }
}

internal fun parseBackup(
    passwordsJson: String,
    wgKeysDat: String?,
    createdAt: String,
    sourceHost: String,
    formatVersion: Int = SERVER_BACKUP_FORMAT_VERSION,
    integrityVerified: Boolean = true,
    ownerProfileFromApp: Boolean = false,
    outboundProfileEnv: String? = null,
    backupPolicyJson: String? = null
): ServerBackup {
    require(passwordsJson.length <= MAX_SERVER_DATABASE_CHARS) { "база в бэкапе слишком большая" }
    require(wgKeysDat == null || wgKeysDat.length <= MAX_SERVER_WG_KEYS_CHARS) {
        "wg-keys.dat в бэкапе слишком большой"
    }
    require(createdAt.length <= 64) { "дата создания бэкапа слишком длинная" }
    require(sourceHost.length <= 253) { "адрес исходного сервера слишком длинный" }
    val db = dbSummary(passwordsJson)
    validatePasswordsDbStructure(db)
    if (!wgKeysDat.isNullOrBlank()) {
        validateWgKeysDat(wgKeysDat)
    }
    if (outboundProfileEnv != null) validateOutboundProfileBackup(outboundProfileEnv)
    if (backupPolicyJson != null) validateBackupPolicyJson(backupPolicyJson)
    val passwords = db.optJSONObject("passwords") ?: JSONObject()
    return ServerBackup(
        passwordsJson = passwordsJson,
        wgKeysDat = wgKeysDat,
        createdAt = createdAt,
        sourceHost = sourceHost,
        passwordCount = passwords.length(),
        deviceCount = clientDeviceCountForBackup(db),
        mainPassword = db.optString("main_password"),
        adminId = db.optString("admin_id"),
        botToken = db.optString("bot_token"),
        dns = db.optString("dns"),
        formatVersion = formatVersion,
        integrityVerified = integrityVerified,
        ownerProfileFromApp = ownerProfileFromApp,
        outboundProfileEnv = outboundProfileEnv,
        backupPolicyJson = backupPolicyJson
    )
}

internal fun clientDeviceCountForBackup(database: JSONObject): Int {
    val result = linkedSetOf<String>()
    val passwords = database.optJSONObject("passwords") ?: return 0
    passwords.keys().forEach { password ->
        val entry = passwords.optJSONObject(password) ?: return@forEach
        entry.optString("device_id").trim().takeIf(String::isNotEmpty)?.let(result::add)
        val history = entry.optJSONArray("bind_history") ?: return@forEach
        for (index in 0 until history.length()) {
            val event = history.optJSONObject(index) ?: continue
            val deviceId = event.optString("device_id").trim()
            val status = event.optString("status")
            if (deviceId.isEmpty() || status == "denied_mismatch") continue
            if (event.optLong("bound_at", 0L) > 0L || status == "active" || status == "unbound") {
                result += deviceId
            }
        }
    }
    return result.size
}

internal fun backupToJson(backup: ServerBackup): String {
    val obj = JSONObject()
        .put("format", "wdtt-server-backup")
        .put("version", SERVER_BACKUP_FORMAT_VERSION)
        .put("created_at", backup.createdAt)
        .put("source_host", backup.sourceHost)
        .put("passwords_json_b64", encodeBase64Text(backup.passwordsJson))
        .put("passwords_json_sha256", sha256Text(backup.passwordsJson))
        .put("password_count", backup.passwordCount)
        .put("device_count", backup.deviceCount)
        .put("owner_profile_source", if (backup.ownerProfileFromApp) "app" else "server")
    if (!backup.wgKeysDat.isNullOrBlank()) {
        obj
            .put("wg_keys_dat_b64", encodeBase64Text(backup.wgKeysDat))
            .put("wg_keys_dat_sha256", sha256Text(backup.wgKeysDat))
    }
    if (backup.outboundProfileEnv != null) {
        validateOutboundProfileBackup(backup.outboundProfileEnv)
        obj
            .put("outbound_profile_env_b64", encodeBase64Text(backup.outboundProfileEnv))
            .put("outbound_profile_env_sha256", sha256Text(backup.outboundProfileEnv))
    }
    if (backup.backupPolicyJson != null) {
        validateBackupPolicyJson(backup.backupPolicyJson)
        obj
            .put("backup_policy_json_b64", encodeBase64Text(backup.backupPolicyJson))
            .put("backup_policy_json_sha256", sha256Text(backup.backupPolicyJson))
    }
    return obj.toString(2)
}

internal fun parseBackupFile(raw: String): ServerBackup {
    require(raw.length <= MAX_SERVER_BACKUP_FILE_CHARS) { "файл бэкапа слишком большой" }
    val obj = JSONObject(raw)
    require(obj.optString("format") == "wdtt-server-backup") { "это не файл бэкапа TARVIS" }
    val version = obj.optInt("version", 0)
    require(version in 1..SERVER_BACKUP_FORMAT_VERSION) { "неподдерживаемая версия бэкапа" }
    val passwordsB64 = obj.optString("passwords_json_b64")
    require(passwordsB64.isNotBlank()) { "в бэкапе нет базы passwords.json" }
    require(passwordsB64.length <= 6_700_000) { "база в бэкапе слишком большая" }
    val passwordsJson = decodeBase64Text(passwordsB64)
    require(passwordsJson.length <= MAX_SERVER_DATABASE_CHARS) { "база в бэкапе слишком большая" }
    val wgKeysB64 = obj.optString("wg_keys_dat_b64")
    require(wgKeysB64.length <= 5_500) { "wg-keys.dat в бэкапе слишком большой" }
    val wgKeys = if (wgKeysB64.isNotBlank()) decodeBase64Text(wgKeysB64) else null
    val outboundB64 = obj.optString("outbound_profile_env_b64")
    require(outboundB64.length <= 2_700_000) { "профиль выходного IP в бэкапе слишком большой" }
    val outboundProfile = if (outboundB64.isNotBlank()) decodeBase64Text(outboundB64) else null
    val policyB64 = obj.optString("backup_policy_json_b64")
    require(policyB64.length <= 88_000) { "настройки резервного копирования слишком большие" }
    val backupPolicy = if (policyB64.isNotBlank()) decodeBase64Text(policyB64) else null
    if (version >= 2) {
        val passwordsSha256 = obj.optString("passwords_json_sha256").lowercase()
        require(Regex("^[0-9a-f]{64}$").matches(passwordsSha256)) {
            "в бэкапе нет контрольной суммы базы"
        }
        require(sha256Text(passwordsJson) == passwordsSha256) {
            "контрольная сумма базы не совпала"
        }
        if (wgKeys != null) {
            val wgKeysSha256 = obj.optString("wg_keys_dat_sha256").lowercase()
            require(Regex("^[0-9a-f]{64}$").matches(wgKeysSha256)) {
                "в бэкапе нет контрольной суммы WireGuard-ключей"
            }
            require(sha256Text(wgKeys) == wgKeysSha256) {
                "контрольная сумма WireGuard-ключей не совпала"
            }
        }
        if (version >= 3 && outboundProfile != null) {
            val outboundSha256 = obj.optString("outbound_profile_env_sha256").lowercase()
            require(Regex("^[0-9a-f]{64}$").matches(outboundSha256)) {
                "в бэкапе нет контрольной суммы профиля выходного IP"
            }
            require(sha256Text(outboundProfile) == outboundSha256) {
                "контрольная сумма профиля выходного IP не совпала"
            }
        }
        if (version >= 4 && backupPolicy != null) {
            val policySha256 = obj.optString("backup_policy_json_sha256").lowercase()
            require(Regex("^[0-9a-f]{64}$").matches(policySha256)) {
                "в бэкапе нет контрольной суммы настроек резервного копирования"
            }
            require(sha256Text(backupPolicy) == policySha256) {
                "контрольная сумма настроек резервного копирования не совпала"
            }
        }
    }
    return parseBackup(
        passwordsJson = passwordsJson,
        wgKeysDat = wgKeys,
        createdAt = obj.optString("created_at", "неизвестно"),
        sourceHost = obj.optString("source_host", "неизвестно"),
        formatVersion = version,
        integrityVerified = version >= 2,
        ownerProfileFromApp = obj.optString("owner_profile_source") == "app",
        outboundProfileEnv = outboundProfile,
        backupPolicyJson = backupPolicy
    )
}

private fun validateOutboundProfileBackup(value: String) {
    require(value.length in 1..MAX_SERVER_OUTBOUND_PROFILE_CHARS) {
        "профиль выходного IP в бэкапе имеет недопустимый размер"
    }
    require('\u0000' !in value) { "профиль выходного IP содержит недопустимые данные" }
    value.lineSequence().filter(String::isNotBlank).forEach { line ->
        val key = line.substringBefore('=', "")
        require(Regex("^[A-Z][A-Z0-9_]{0,63}$").matches(key)) {
            "профиль выходного IP содержит неизвестную строку"
        }
    }
}

private fun validateBackupPolicyJson(value: String) {
    require(value.length in 1..65_536) { "настройки резервного копирования имеют недопустимый размер" }
    val policy = JSONObject(value)
    require(policy.has("enabled") && policy.get("enabled") is Boolean) {
        "в настройках резервного копирования некорректно задано включение расписания"
    }
    require(policy.optInt("interval_hours", 0) in 6..168) {
        "в настройках резервного копирования некорректно задан интервал"
    }
    require(policy.optInt("retention_count", 0) in 2..90) {
        "в настройках резервного копирования некорректно задано число копий"
    }
    require(policy.optLong("updated_at", 0L) >= 0L) {
        "в настройках резервного копирования некорректно задано время изменения"
    }
}

internal fun portableBackupFromServerSnapshot(
    snapshot: ServerStoredBackupDocument,
    sourceHost: String
): ServerBackup {
    val files = snapshot.files.associateBy { it.path }
    val passwords = files["passwords.json"]?.data?.toString(Charsets.UTF_8)
        ?: throw IllegalArgumentException("в серверной копии нет passwords.json")
    val wgKeys = files["wg-keys.dat"]?.data?.toString(Charsets.UTF_8)
        ?: throw IllegalArgumentException("в серверной копии нет wg-keys.dat")
    val outbound = files["outbound-profile.env"]?.data?.toString(Charsets.UTF_8)
    val backupPolicy = files["backup-policy.json"]?.data?.toString(Charsets.UTF_8)
    return parseBackup(
        passwordsJson = passwords,
        wgKeysDat = wgKeys,
        createdAt = java.time.Instant.ofEpochSecond(snapshot.createdAt).toString(),
        sourceHost = sourceHost,
        outboundProfileEnv = outbound,
        backupPolicyJson = backupPolicy
    )
}

private suspend fun readServerBackupDocumentFromUri(context: Context, uri: Uri): String = withContext(Dispatchers.IO) {
    context.contentResolver.openInputStream(uri)?.bufferedReader()?.use { reader ->
        val result = StringBuilder()
        val buffer = CharArray(16 * 1024)
        while (true) {
            val read = reader.read(buffer)
            if (read < 0) break
            require(result.length + read <= MAX_SERVER_BACKUP_FILE_CHARS) {
                "файл бэкапа слишком большой"
            }
            result.append(buffer, 0, read)
        }
        result.toString()
    } ?: throw IllegalArgumentException("не удалось открыть файл")
}

private suspend fun writeServerBackupDocumentToUri(context: Context, outputUri: Uri, document: String) = withContext(Dispatchers.IO) {
    require(document.length <= MAX_SERVER_BACKUP_FILE_CHARS) { "файл бэкапа слишком большой" }
    context.contentResolver.openOutputStream(outputUri, "wt")?.use { out ->
        out.write(document.toByteArray(Charsets.UTF_8))
        out.flush()
    } ?: throw IllegalStateException("не удалось записать файл")
    val saved = readServerBackupDocumentFromUri(context, outputUri)
    require(saved == document) {
        "сохранённый файл не совпал с подготовленным бэкапом; выберите другое место"
    }
}

private fun serverBackupSelectionStatus(backup: ServerBackup, encrypted: Boolean): String = buildString {
    append("Выбран ${if (backup.hasWgKeys) "полный" else "частичный"} бэкап: ${backupClientCountLabel(backup.passwordCount)}, ${backupDeviceCountLabel(backup.deviceCount)}.")
    append(if (encrypted) " Пароль и подлинность файла проверены." else if (backup.integrityVerified) " Целостность файла проверена, но файл не зашифрован." else " Это совместимый старый незашифрованный формат без контрольной суммы.")
    if (backup.ownerProfileFromApp) append(" Профиль владельца сохранён из вкладки «Туннель».")
}

private fun serverBackupReasonLabel(reason: String): String = when (reason) {
    "manual" -> "вручную"
    "scheduled" -> "по расписанию"
    "enabled" -> "при включении"
    "pre_deploy" -> "перед обновлением"
    "pre_restore" -> "перед восстановлением"
    else -> "сервером"
}

private fun serverBackupOutboundLabel(mode: String): String = when (mode) {
    "direct" -> "прямой выход"
    "external_proxy" -> "внешний TCP-прокси"
    "tun_interface" -> "TUN-интерфейс"
    "warp_free" -> "WARP"
    "imported_wg" -> "VPN/WireGuard-файл"
    "wireguard_vps" -> "другой сервер"
    "configured" -> "настроенный профиль"
    else -> ""
}

internal fun backupClientCountLabel(count: Int): String =
    "$count ${russianPluralForm(count, "клиент", "клиента", "клиентов")}"

internal fun backupDeviceCountLabel(count: Int): String =
    "$count ${russianPluralForm(count, "устройство", "устройства", "устройств")}"

private fun russianPluralForm(count: Int, one: String, few: String, many: String): String {
    val mod100 = count % 100
    if (mod100 in 11..14) return many
    return when (count % 10) {
        1 -> one
        2, 3, 4 -> few
        else -> many
    }
}

private fun formatServerBackupTime(epochSeconds: Long): String {
    if (epochSeconds <= 0L) return "нет"
    return SimpleDateFormat("dd.MM.yyyy HH:mm", Locale.getDefault()).format(Date(epochSeconds * 1000L))
}

private fun formatServerBackupBytes(bytes: Long): String = when {
    bytes >= 1024L * 1024L -> String.format(Locale.getDefault(), "%.1f МиБ", bytes / (1024.0 * 1024.0))
    bytes >= 1024L -> String.format(Locale.getDefault(), "%.1f КиБ", bytes / 1024.0)
    else -> "$bytes Б"
}

private fun normalizedServerAddress(value: String): String =
    value.trim().trimEnd('.').lowercase(Locale.ROOT)

internal fun prepareServerDatabaseForBackup(
    sourceJson: String,
    localOwnerProfile: ServerAdminProfileInfo?,
    localPeer: String,
    sourceHost: String
): PreparedServerBackupDatabase {
    val db = JSONObject(sourceJson)
    validatePasswordsDbStructure(db)
    val localAddress = normalizedServerAddress(localPeer)
    val belongsToSource = localAddress.isNotBlank() && sequenceOf(
        sourceHost,
        db.optString("public_ip")
    ).map(::normalizedServerAddress).any { it.isNotBlank() && it == localAddress }
    if (!belongsToSource || localOwnerProfile == null) {
        return PreparedServerBackupDatabase(db.toString(), ownerProfileFromApp = false)
    }

    val profile = db.optJSONObject("admin_profile")
        ?.let { JSONObject(it.toString()) }
        ?: JSONObject()
    profile
        .put("vk_hashes", localOwnerProfile.vkHashes.trim())
        .put("secondary_vk_hash", localOwnerProfile.secondaryVkHash.trim())
        .put("profile_name", vpnProfileRestorableName(localOwnerProfile.profileName))
        .put("workers_per_hash", localOwnerProfile.workersPerHash.coerceIn(1, 128))
        .put("protocol", localOwnerProfile.protocol.trim().lowercase().takeIf { it == "udp" || it == "tcp" } ?: "udp")
        .put("listen_port", localOwnerProfile.listenPort.coerceIn(1, 65535))
        .put("sni", localOwnerProfile.sni.trim())
        .put("no_dns", localOwnerProfile.noDns)
        .put("ports", localOwnerProfile.ports)
        .put("updated_at", System.currentTimeMillis() / 1000L)
    if (localOwnerProfile.vpnDnsStored) {
        profile
            .put("vpn_dns_selection", normalizeVpnDnsSelectionId(localOwnerProfile.vpnDnsSelectionId))
            .put("vpn_dns_custom", localOwnerProfile.vpnDnsCustomServers.joinToString(","))
    }
    db.put("admin_profile", profile)
    validatePasswordsDbStructure(db)
    return PreparedServerBackupDatabase(db.toString(), ownerProfileFromApp = true)
}

private suspend fun readServerBackup(
    host: String,
    user: String,
    credentials: SshCredentials,
    port: Int,
    mainPassword: String,
    includeWgKeys: Boolean,
    localOwnerProfile: ServerAdminProfileInfo?,
    localPeer: String
): ServerBackup = withContext(Dispatchers.IO) {
    val target = OutboundSshTarget(
        host = host,
        user = user,
        pass = credentials.password,
        privateKey = credentials.privateKey,
        keyPassphrase = credentials.privateKeyPassphrase,
        allowPasswordAuthentication = credentials.allowPasswordAuthentication,
        port = port,
        mainPassword = mainPassword,
    )
    val documentText = runSafeInspection(
        target,
        listOf("config-export", includeWgKeys.toString()),
        120_000L,
    ) { ssh ->
        val passwords = readRemotePasswordsJson(ssh)
            ?: throw IllegalStateException("сервер не отдал passwords.json")
        val wgKeys = if (includeWgKeys) readRemoteWgKeysDat(ssh) else null
        if (includeWgKeys && wgKeys.isNullOrBlank()) {
            throw IllegalStateException("полный экспорт невозможен: на сервере не найден корректный /etc/wdtt/wg-keys.dat. Выполните установку сервера или выберите частичный экспорт")
        }
        JSONObject()
            .put("passwords_b64", encodeBase64Text(passwords))
            .put("wg_keys_b64", encodeBase64Text(wgKeys.orEmpty()))
            .put("outbound_profile_b64", encodeBase64Text(readRemoteOutboundProfile(ssh).orEmpty()))
            .put("backup_policy_b64", encodeBase64Text(readRemoteBackupPolicy(ssh)))
            .toString()
    }
    val document = JSONObject(documentText)
    fun decoded(name: String, maxEncoded: Int): String {
        val encoded = document.optString(name, "")
        require(encoded.length <= maxEncoded) { "сервер вернул слишком большой файл настроек" }
        return if (encoded.isBlank()) "" else decodeBase64Text(encoded)
    }
    val passwordsJson = decoded("passwords_b64", 6_700_000)
    val wgKeys = decoded("wg_keys_b64", 6_000).takeIf(String::isNotBlank)
    val outboundProfile = decoded("outbound_profile_b64", 2_700_000).takeIf(String::isNotBlank)
    val backupPolicy = decoded("backup_policy_b64", 88_000)
    if (includeWgKeys && wgKeys.isNullOrBlank()) {
        throw IllegalStateException("полный экспорт невозможен: сервер не вернул корректные WireGuard-ключи")
    }
    outboundProfile?.let(::validateOutboundProfileBackup)
    validateBackupPolicyJson(backupPolicy)
    val prepared = prepareServerDatabaseForBackup(
        sourceJson = passwordsJson,
        localOwnerProfile = localOwnerProfile,
        localPeer = localPeer,
        sourceHost = host
    )
    parseBackup(
        passwordsJson = prepared.json,
        wgKeysDat = wgKeys,
        createdAt = SimpleDateFormat("dd.MM.yyyy HH:mm", Locale.getDefault()).format(Date()),
        sourceHost = host,
        ownerProfileFromApp = prepared.ownerProfileFromApp,
        outboundProfileEnv = outboundProfile,
        backupPolicyJson = backupPolicy,
    )
}

private suspend fun readServerDatabaseSafely(target: OutboundSshTarget): String =
    runSafeInspection(target, listOf("database-snapshot"), 60_000L) { ssh ->
        readRemotePasswordsJson(ssh) ?: throw IllegalStateException("на сервере не найдена база доступа")
    }

private fun readRemoteOutboundProfile(ssh: SSHClient): String? {
    val output = ssh.exec(
        rootCommand(
            "path=/etc/wdtt/outbound-profile.env; " +
                "if [ -e \"${'$'}path\" ]; then " +
                "[ -f \"${'$'}path\" ] && [ ! -L \"${'$'}path\" ] || { echo WDTT_ERROR=unsafe_outbound_profile; exit 2; }; " +
                "size=${'$'}(stat -c %s \"${'$'}path\" 2>/dev/null || echo 0); " +
                "[ \"${'$'}size\" -gt 0 ] && [ \"${'$'}size\" -le $MAX_SERVER_OUTBOUND_PROFILE_CHARS ] || { echo WDTT_ERROR=bad_outbound_profile_size; exit 2; }; " +
                "printf 'WDTT_OUTBOUND_PROFILE_B64='; base64 \"${'$'}path\" | tr -d '\\n'; printf '\\n'; fi"
        ),
        timeout = 20_000L
    )
    markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException("сервер отклонил профиль выходного IP: $it") }
    val encoded = markerValue(output, "WDTT_OUTBOUND_PROFILE_B64") ?: return null
    require(encoded.length <= 2_700_000) { "профиль выходного IP на сервере слишком большой" }
    return decodeBase64Text(encoded).also(::validateOutboundProfileBackup)
}

private fun readRemoteBackupPolicy(ssh: SSHClient): String {
    val output = ssh.exec(
        rootCommand(
            "path=/etc/wdtt/backup-policy.json; " +
                "if [ -e \"${'$'}path\" ]; then " +
                "[ -f \"${'$'}path\" ] && [ ! -L \"${'$'}path\" ] || { echo WDTT_ERROR=unsafe_backup_policy; exit 2; }; " +
                "size=${'$'}(stat -c %s \"${'$'}path\" 2>/dev/null || echo 0); " +
                "[ \"${'$'}size\" -gt 0 ] && [ \"${'$'}size\" -le 65536 ] || { echo WDTT_ERROR=bad_backup_policy_size; exit 2; }; " +
                "printf 'WDTT_BACKUP_POLICY_B64='; base64 \"${'$'}path\" | tr -d '\\n'; printf '\\n'; " +
                "else printf 'WDTT_BACKUP_POLICY_B64=eyJlbmFibGVkIjpmYWxzZSwiaW50ZXJ2YWxfaG91cnMiOjI0LCJyZXRlbnRpb25fY291bnQiOjE0fQ==\\n'; fi"
        ),
        timeout = 20_000L
    )
    markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException("сервер отклонил настройки резервного копирования: $it") }
    val encoded = markerValue(output, "WDTT_BACKUP_POLICY_B64")
        ?: throw IllegalStateException("сервер не вернул настройки резервного копирования")
    require(encoded.length <= 88_000) { "настройки резервного копирования на сервере слишком большие" }
    return decodeBase64Text(encoded).also(::validateBackupPolicyJson)
}

private fun readRemotePasswordsJson(ssh: SSHClient): String? {
    val output = ssh.exec(
        rootCommand(
            "path=/etc/wdtt/passwords.json; " +
                "if [ -e \"${'$'}path\" ]; then " +
                "[ -f \"${'$'}path\" ] && [ ! -L \"${'$'}path\" ] || { echo WDTT_ERROR=unsafe_passwords_json; exit 2; }; " +
                "size=${'$'}(stat -c %s \"${'$'}path\" 2>/dev/null || echo 0); " +
                "[ \"${'$'}size\" -gt 0 ] && [ \"${'$'}size\" -le 5000000 ] || { echo WDTT_ERROR=bad_passwords_json_size; exit 2; }; " +
                "printf 'WDTT_DB_B64='; base64 \"${'$'}path\" | tr -d '\\n'; printf '\\n'; fi"
        ),
        timeout = 20000L
    )
    markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException("сервер отклонил passwords.json: $it") }
    val dbB64 = markerValue(output, "WDTT_DB_B64") ?: return null
    return decodeBase64Text(dbB64)
}

private fun readRemoteWgKeysDat(ssh: SSHClient): String? {
    val output = ssh.exec(
        rootCommand(
            "path=/etc/wdtt/wg-keys.dat; " +
                "if [ -e \"${'$'}path\" ]; then " +
                "[ -f \"${'$'}path\" ] && [ ! -L \"${'$'}path\" ] || { echo WDTT_ERROR=unsafe_wg_keys; exit 2; }; " +
                "size=${'$'}(stat -c %s \"${'$'}path\" 2>/dev/null || echo 0); " +
                "[ \"${'$'}size\" -gt 0 ] && [ \"${'$'}size\" -le 4096 ] || { echo WDTT_ERROR=bad_wg_keys_size; exit 2; }; " +
                "printf 'WDTT_WG_KEYS_B64='; base64 \"${'$'}path\" | tr -d '\\n'; printf '\\n'; fi"
        ),
        timeout = 20_000L
    )
    markerValue(output, "WDTT_ERROR")?.let { throw IllegalStateException("сервер отклонил wg-keys.dat: $it") }
    val encoded = markerValue(output, "WDTT_WG_KEYS_B64") ?: return null
    require(encoded.length <= 5_500) { "wg-keys.dat на сервере слишком большой" }
    return decodeBase64Text(encoded).also(::validateWgKeysDat)
}

private fun parsePortsTriple(value: String): Triple<Int, Int, Int> {
    val parts = value.split(",").map { it.trim().toIntOrNull() }
    require(parts.size == 3 && parts.all { it != null && it in 1..65535 }) { "некорректные порты подключения" }
    return Triple(parts[0] ?: 56000, parts[1] ?: 56001, parts[2] ?: 9000)
}

private fun parsePortsTripleOrNull(value: String): Triple<Int, Int, Int>? {
    val parts = value.split(",").map { it.trim().toIntOrNull() }
    if (parts.size != 3 || parts.any { it == null || it !in 1..65535 }) return null
    return Triple(parts[0] ?: return null, parts[1] ?: return null, parts[2] ?: return null)
}

private fun Triple<Int, Int, Int>.asPortsSpec(): String = "$first,$second,$third"

private fun buildOwnerProfile(
    vkHashes: String,
    secondaryVkHash: String,
    workersPerHash: Int,
    protocol: String,
    listenPort: Int,
    sni: String,
    noDns: Boolean,
    vpnDnsSelectionId: String,
    vpnDnsCustomServers: List<String>,
    dtlsPort: Int,
    wgPort: Int,
    profileName: String = ""
): ServerAdminProfileInfo {
    val safeListenPort = listenPort.coerceIn(1, 65535)
    val ports = Triple(
        dtlsPort.coerceIn(1, 65535),
        wgPort.coerceIn(1, 65535),
        safeListenPort
    )
    return ServerAdminProfileInfo(
        vkHashes = vkHashes.trim(),
        secondaryVkHash = secondaryVkHash.trim(),
        profileName = vpnProfileRestorableName(profileName),
        workersPerHash = workersPerHash.coerceIn(1, 128),
        protocol = protocol.trim().lowercase().takeIf { it == "udp" || it == "tcp" } ?: "udp",
        listenPort = safeListenPort,
        sni = sni.trim(),
        noDns = noDns,
        vpnDnsSelectionId = normalizeVpnDnsSelectionId(vpnDnsSelectionId),
        vpnDnsCustomServers = vpnDnsCustomServers,
        vpnDnsStored = true,
        ports = ports.asPortsSpec()
    )
}

private fun parseOwnerProfileFromDb(json: JSONObject?, defaultPorts: String): ServerAdminProfileInfo {
    val fallbackPorts = parsePortsTripleOrNull(defaultPorts) ?: Triple(56000, 56001, 9000)
    val ports = parsePortsTripleOrNull(json?.optString("ports", defaultPorts).orEmpty())
        ?: fallbackPorts
    val listenPort = json?.optInt("listen_port", 0)
        ?.takeIf { it in 1..65535 }
        ?: ports.third
    val deviceIds = buildList {
        val raw = json?.optJSONArray("device_ids") ?: return@buildList
        for (i in 0 until raw.length()) {
            raw.optString(i).trim().takeIf { it.isNotBlank() }?.let(::add)
        }
    }
    return ServerAdminProfileInfo(
        vkHashes = json?.optString("vk_hashes", "").orEmpty().trim(),
        secondaryVkHash = json?.optString("secondary_vk_hash", "").orEmpty().trim(),
        profileName = vpnProfileRestorableName(json?.optString("profile_name", "").orEmpty()),
        workersPerHash = (json?.optInt("workers_per_hash", 18) ?: 18).coerceIn(1, 128),
        protocol = json?.optString("protocol", "udp").orEmpty().lowercase().takeIf { it == "udp" || it == "tcp" } ?: "udp",
        listenPort = listenPort,
        sni = json?.optString("sni", "").orEmpty().trim(),
        noDns = json?.optBoolean("no_dns", false) ?: false,
        vpnDnsSelectionId = normalizeVpnDnsSelectionId(
            json?.optString("vpn_dns_selection", VPN_DNS_PROFILE_ID)
        ),
        vpnDnsCustomServers = decodeStoredCustomVpnDnsServers(
            json?.optString("vpn_dns_custom", "").orEmpty()
        ),
        vpnDnsStored = json?.has("vpn_dns_selection") == true,
        ports = Triple(ports.first, ports.second, listenPort).asPortsSpec(),
        deviceIds = deviceIds,
        updatedAt = json?.optLong("updated_at", 0L) ?: 0L
    )
}

private fun ServerAdminProfileInfo.effectivePorts(fallback: Triple<Int, Int, Int>): Triple<Int, Int, Int> {
    val parsed = parsePortsTripleOrNull(ports) ?: fallback
    val safeListenPort = listenPort.takeIf { it in 1..65535 } ?: parsed.third
    return Triple(parsed.first, parsed.second, safeListenPort)
}

private data class OwnerProfileComparable(
    val vkHashes: String,
    val secondaryVkHash: String,
    val profileName: String,
    val workersPerHash: Int,
    val protocol: String,
    val listenPort: Int,
    val sni: String,
    val noDns: Boolean,
    val vpnDnsSelectionId: String,
    val vpnDnsCustomServers: List<String>,
    val vpnDnsStored: Boolean,
    val ports: String
)

private fun ServerAdminProfileInfo.comparableOwnerProfile(): OwnerProfileComparable {
    val ports = effectivePorts(Triple(56000, 56001, 9000))
    return OwnerProfileComparable(
        vkHashes = vkHashes.trim(),
        secondaryVkHash = secondaryVkHash.trim(),
        profileName = vpnProfileRestorableName(profileName),
        workersPerHash = workersPerHash.coerceIn(1, 128),
        protocol = protocol.trim().lowercase().takeIf { it == "udp" || it == "tcp" } ?: "udp",
        listenPort = ports.third,
        sni = sni.trim(),
        noDns = noDns,
        vpnDnsSelectionId = normalizeVpnDnsSelectionId(vpnDnsSelectionId),
        vpnDnsCustomServers = vpnDnsCustomServers,
        vpnDnsStored = vpnDnsStored,
        ports = ports.asPortsSpec()
    )
}

private fun ownerProfilesDiffer(server: ServerAdminProfileInfo, local: ServerAdminProfileInfo): Boolean =
    server.comparableOwnerProfile().let { serverComparable ->
        local.comparableOwnerProfile().let { localComparable ->
            serverComparable.copy(
                profileName = "",
                vpnDnsSelectionId = VPN_DNS_PROFILE_ID,
                vpnDnsCustomServers = emptyList(),
                vpnDnsStored = false,
            ) != localComparable.copy(
                profileName = "",
                vpnDnsSelectionId = VPN_DNS_PROFILE_ID,
                vpnDnsCustomServers = emptyList(),
                vpnDnsStored = false,
            ) ||
                (serverComparable.profileName.isNotBlank() && serverComparable.profileName != localComparable.profileName) ||
                (
                    serverComparable.vpnDnsStored &&
                        (
                            serverComparable.vpnDnsSelectionId != localComparable.vpnDnsSelectionId ||
                                serverComparable.vpnDnsCustomServers != localComparable.vpnDnsCustomServers
                            )
                    )
        }
    }

private fun ownerProfileDiffLines(server: ServerAdminProfileInfo, local: ServerAdminProfileInfo): List<String> {
    val serverComparable = server.comparableOwnerProfile()
    val localComparable = local.comparableOwnerProfile()
    val lines = mutableListOf<String>()
    if (serverComparable.vkHashes != localComparable.vkHashes) {
        lines += "ВК-хеши: сервер — ${secretPresenceLabel(serverComparable.vkHashes)}, приложение — ${secretPresenceLabel(localComparable.vkHashes)}"
    }
    if (serverComparable.secondaryVkHash != localComparable.secondaryVkHash) {
        lines += "Резервный ВК-хеш: сервер — ${secretPresenceLabel(serverComparable.secondaryVkHash)}, приложение — ${secretPresenceLabel(localComparable.secondaryVkHash)}"
    }
    if (serverComparable.profileName.isNotBlank() && serverComparable.profileName != localComparable.profileName) {
        lines += "Название профиля: сервер — ${serverComparable.profileName.ifBlank { "стандартное" }}, приложение — ${localComparable.profileName.ifBlank { "стандартное" }}"
    }
    if (serverComparable.workersPerHash != localComparable.workersPerHash) {
        lines += "Потоки на хеш: сервер — ${serverComparable.workersPerHash}, приложение — ${localComparable.workersPerHash}"
    }
    if (serverComparable.protocol != localComparable.protocol) {
        lines += "Протокол: сервер — ${serverComparable.protocol}, приложение — ${localComparable.protocol}"
    }
    if (serverComparable.listenPort != localComparable.listenPort) {
        lines += "Локальный порт: сервер — ${serverComparable.listenPort}, приложение — ${localComparable.listenPort}"
    }
    if (serverComparable.ports != localComparable.ports) {
        lines += "Порты ссылки: сервер — ${serverComparable.ports}, приложение — ${localComparable.ports}"
    }
    if (serverComparable.sni != localComparable.sni) {
        lines += "SNI: сервер — ${serverComparable.sni.ifBlank { "не задан" }}, приложение — ${localComparable.sni.ifBlank { "не задан" }}"
    }
    if (serverComparable.noDns != localComparable.noDns) {
        lines += "No DNS: сервер — ${if (serverComparable.noDns) "включено" else "выключено"}, приложение — ${if (localComparable.noDns) "включено" else "выключено"}"
    }
    if (
        serverComparable.vpnDnsStored &&
        (
            serverComparable.vpnDnsSelectionId != localComparable.vpnDnsSelectionId ||
                serverComparable.vpnDnsCustomServers != localComparable.vpnDnsCustomServers
            )
    ) {
        lines += "DNS внутри VPN: сервер — ${server.vpnDnsDisplayLabel}, приложение — ${local.vpnDnsDisplayLabel}"
    }
    return lines.ifEmpty { listOf("Отличия есть только в служебных данных профиля.") }
}

private fun ownerProfileInstallDiffLines(
    server: ServerAdminProfileInfo,
    local: ServerAdminProfileInfo
): List<String> {
    val serverComparable = server.comparableOwnerProfile()
    val localComparable = local.comparableOwnerProfile()
    return buildList {
        if (localComparable.vkHashes.isNotBlank() && serverComparable.vkHashes != localComparable.vkHashes) {
            add("ВК-хеши: сервер — ${secretPresenceLabel(serverComparable.vkHashes)}, приложение — ${secretPresenceLabel(localComparable.vkHashes)}")
        }
        if (localComparable.secondaryVkHash.isNotBlank() && serverComparable.secondaryVkHash != localComparable.secondaryVkHash) {
            add("Резервный ВК-хеш: сервер — ${secretPresenceLabel(serverComparable.secondaryVkHash)}, приложение — ${secretPresenceLabel(localComparable.secondaryVkHash)}")
        }
        if (localComparable.profileName.isNotBlank() && serverComparable.profileName != localComparable.profileName) {
            add("Название профиля: сервер — ${serverComparable.profileName.ifBlank { "стандартное" }}, приложение — ${localComparable.profileName}")
        }
        if (localComparable.workersPerHash != 18 && serverComparable.workersPerHash != localComparable.workersPerHash) {
            add("Потоки на хеш: сервер — ${serverComparable.workersPerHash}, приложение — ${localComparable.workersPerHash}")
        }
        if (localComparable.protocol != "udp" && serverComparable.protocol != localComparable.protocol) {
            add("Протокол: сервер — ${serverComparable.protocol}, приложение — ${localComparable.protocol}")
        }
        if (localComparable.listenPort != 9000 && serverComparable.listenPort != localComparable.listenPort) {
            add("Локальный порт: сервер — ${serverComparable.listenPort}, приложение — ${localComparable.listenPort}")
        }
        if (localComparable.ports != "56000,56001,9000" && serverComparable.ports != localComparable.ports) {
            add("Порты ссылки: сервер — ${serverComparable.ports}, приложение — ${localComparable.ports}")
        }
        if (localComparable.sni.isNotBlank() && serverComparable.sni != localComparable.sni) {
            add("SNI: сервер — ${serverComparable.sni.ifBlank { "не задан" }}, приложение — ${localComparable.sni}")
        }
        if (localComparable.noDns && !serverComparable.noDns) {
            add("No DNS: сервер — выключено, приложение — включено")
        }
        if (
            localComparable.vpnDnsStored &&
            (
                !serverComparable.vpnDnsStored ||
                    serverComparable.vpnDnsSelectionId != localComparable.vpnDnsSelectionId ||
                    serverComparable.vpnDnsCustomServers != localComparable.vpnDnsCustomServers
                )
        ) {
            add("DNS внутри VPN: сервер — ${server.vpnDnsDisplayLabel}, приложение — ${local.vpnDnsDisplayLabel}")
        }
    }
}

internal fun ownerProfileOverwriteLines(diffLines: List<String>): List<String> = when (diffLines.size) {
    0 -> emptyList()
    1 -> diffLines
    else -> listOf("Поля профиля владельца («Туннель» и порты):") +
        diffLines.map { "  $it" }
}

private fun existingConnectionDiffLines(
    connection: ExistingServerConnection,
    localPeer: String,
    localConnectionPassword: String,
    localAdminId: String,
    localBotToken: String,
    localDns1: String,
    localDns2: String,
    localProfile: ServerAdminProfileInfo
): List<String> = buildList {
    if (!connection.host.equals(localPeer.trim(), ignoreCase = true)) {
        add("Адрес подключения: локальное значение будет заменено адресом сервера ${connection.host}")
    }
    if (connection.password != localConnectionPassword) {
        add("Пароль VPN-подключения будет заменён главным паролем владельца с сервера")
    }
    if (connection.adminId != localAdminId.trim()) {
        add("Telegram Admin ID отличается")
    }
    if (connection.botToken != localBotToken.trim()) {
        add("Telegram Bot Token отличается")
    }
    if (normalizeDnsValues(connection.dns1, connection.dns2) != normalizeDnsValues(localDns1, localDns2)) {
        add("DNS: сервер — ${normalizeDnsValues(connection.dns1, connection.dns2)}, приложение — ${normalizeDnsValues(localDns1, localDns2)}")
    }
    if (connection.adminProfile.hasSavedFields && ownerProfilesDiffer(connection.adminProfile, localProfile)) {
        addAll(ownerProfileDiffLines(connection.adminProfile, localProfile))
    }
}

internal fun normalizeDnsValues(first: String, second: String = ""): String =
    listOf(first, second)
        .flatMap { it.split(',') }
        .map { it.trim() }
        .filter { it.isNotBlank() }
        .joinToString(",")

internal fun normalizedDeployDns(first: String, second: String = ""): String {
    val values = listOf(first, second)
        .flatMap { it.split(',') }
        .map { it.trim() }
        .filter { it.isNotBlank() }
    require(values.isNotEmpty()) { "Укажите хотя бы один DNS" }
    require(values.size <= 4) { "Можно указать не больше четырёх DNS" }
    values.forEach { value ->
        require(value.length <= 64) { "DNS слишком длинный" }
        require(value.all { char ->
            char == '.' || char == ':' || char == '-' || char == '_' ||
                char in '0'..'9' || char in 'a'..'z' || char in 'A'..'Z'
        }) { "DNS содержит недопустимые символы" }
    }
    return values.joinToString(",")
}

internal fun isLegacyDefaultDnsUpgrade(serverDns: String, localDns: String): Boolean =
    normalizeDnsValues(serverDns) == "1.1.1.1" &&
        normalizeDnsValues(localDns) == "1.1.1.1,1.0.0.1"

internal fun outboundProfilesDiffer(
    server: OutboundServerSnapshot,
    local: OutboundProfileForms
): Boolean {
    fun text(raw: String): String = raw.trim().replace("\r\n", "\n").replace('\r', '\n')
    fun port(raw: String): String = raw.filter(Char::isDigit).take(5)
    // Не сравниваем автоматически созданные заготовки для ещё не настроенных режимов.
    // Иначе новый логин/пароль прокси или стандартные порты чистой установки выглядят
    // как пользовательское изменение, хотя на сервер они пока ни на что не влияют.
    val localProxyDiffers = server.localProxyPresent && listOf(
        port(server.localProxyPort) to port(local.localProxyPort),
        text(server.localProxyLogin) to text(local.localProxyLogin),
        text(server.localProxyPassword) to text(local.localProxyPassword)
    ).any { (serverValue, localValue) -> serverValue != localValue }

    val externalProxyConfigured = server.externalProxyPresent ||
        local.externalProxyHost.isNotBlank()
    val externalProxyDiffers = externalProxyConfigured && listOf(
        text(server.externalProxyKindName) to text(local.externalProxyKindName),
        text(server.externalProxyHost) to text(local.externalProxyHost),
        port(server.externalProxyPort) to port(local.externalProxyPort),
        text(server.externalProxyLogin) to text(local.externalProxyLogin),
        text(server.externalProxyPassword) to text(local.externalProxyPassword)
    ).any { (serverValue, localValue) -> serverValue != localValue }

    val wireGuardVpsConfigured = server.mode == "wireguard_vps" ||
        server.wireGuardExitHost.isNotBlank() ||
        local.wireGuardExitHost.isNotBlank()
    val wireGuardVpsDiffers = wireGuardVpsConfigured && listOf(
        text(server.wireGuardExitHost) to text(local.wireGuardExitHost),
        port(server.wireGuardExitSshPort) to port(local.wireGuardExitSshPort),
        text(server.wireGuardExitUser) to text(local.wireGuardExitUser),
        port(server.wireGuardExitPort) to port(local.wireGuardExitPort)
    ).any { (serverValue, localValue) -> serverValue != localValue }

    val importedWireGuardConfigured = server.mode == "imported_wg" ||
        server.importedWireGuardConfig.isNotBlank() ||
        local.importedWireGuardConfig.isNotBlank()
    val importedWireGuardDiffers = importedWireGuardConfigured &&
        text(server.importedWireGuardConfig) != text(local.importedWireGuardConfig)

    val tunConfigured = server.mode == "tun_interface" ||
        server.tunInterface.isNotBlank() ||
        local.tunInterface.isNotBlank()
    val tunDiffers = tunConfigured &&
        text(server.tunInterface) != text(local.tunInterface)

    return localProxyDiffers || externalProxyDiffers ||
        wireGuardVpsDiffers || importedWireGuardDiffers || tunDiffers
}

private suspend fun compareDeployWithServer(
    context: Context,
    request: DeployRequest,
    localOwnerProfile: ServerAdminProfileInfo,
    localOutboundProfile: OutboundProfileForms,
    inspectDatabase: Boolean
): DeployServerComparison {
    val overwriteLines = mutableListOf<String>()
    val notes = mutableListOf<String>()
    val errors = mutableListOf<String>()

    if (inspectDatabase) {
        runCatching {
            withContext(Dispatchers.IO) {
                    val target = OutboundSshTarget(
                        host = request.host,
                        user = request.user,
                        pass = request.pass,
                        privateKey = request.privateKey,
                        keyPassphrase = request.keyPassphrase,
                        allowPasswordAuthentication = request.allowPasswordAuthentication,
                        port = request.sshPort,
                        mainPassword = request.mainPass,
                    )
                    val raw = readServerDatabaseSafely(target)
                    val db = JSONObject(raw)
                    val mainPasswordNeedsRecovery =
                        validatePasswordsDbForPreserving(db, request.mainPass)

                    if (mainPasswordNeedsRecovery) {
                        overwriteLines += "Главный пароль владельца (пустое поле сервера будет восстановлено)"
                    } else if (db.optString("main_password") != request.mainPass) {
                        throw IllegalArgumentException("Для обновления укажите текущий главный пароль TARVIS. Обновление не заменяет пароль существующего сервера.")
                    }
                    if (request.disableBot) overwriteLines += "Telegram-бот будет отключён: ID администратора и токен будут удалены из настроек сервера"
                    if (!request.disableBot && request.adminId.isNotBlank() && db.optString("admin_id") != request.adminId) {
                        overwriteLines += "Telegram ID администратора: сервер — ${db.optString("admin_id").ifBlank { "не задан" }}, будет — ${request.adminId}"
                    }
                    if (!request.disableBot && request.botToken.isNotBlank() && db.optString("bot_token") != request.botToken) {
                        overwriteLines += "Токен Telegram-бота: будет ${if (db.optString("bot_token").isBlank()) "добавлен" else "заменён"}"
                    }
                    val serverDns = normalizeDnsValues(db.optString("dns"))
                    val localDns = normalizeDnsValues(
                        request.dns1.ifBlank { "1.1.1.1" },
                        request.dns2
                    )
                    if (isLegacyDefaultDnsUpgrade(serverDns, localDns)) {
                        notes += "На сервере осталось прежнее стандартное значение DNS 1.1.1.1; обновление безопасно добавит резервный 1.0.0.1."
                    } else if (serverDns != localDns) {
                        overwriteLines += "DNS: сервер — ${serverDns.ifBlank { "не задан" }}, приложение — $localDns"
                    }

                    val defaultPorts = db.optString("default_ports").ifBlank { "56000,56001,9000" }
                    val requestedPorts = Triple(request.dtlsPort, request.wgPort, request.localPort).asPortsSpec()
                    if (defaultPorts != requestedPorts) {
                        overwriteLines += "Порты подключения: сервер — $defaultPorts, будет — $requestedPorts"
                        notes += "После смены портов ранее выданные профили потребуется обновить."
                    }
                    val serverProfile = parseOwnerProfileFromDb(db.optJSONObject("admin_profile"), defaultPorts)
                    val ownerInstallDiff = ownerProfileInstallDiffLines(serverProfile, localOwnerProfile)
                        .filterNot { it.startsWith("Порты ссылки:") || it.startsWith("Локальный порт:") }
                    if (serverProfile.hasSavedFields && ownerInstallDiff.isNotEmpty()) {
                        notes += "Профиль владельца отличается от приложения и будет сохранён на сервере. Его можно изменить отдельно в управлении сервером."
                    } else if (!serverProfile.hasSavedFields && hasMeaningfulAdminProfileFields(localOwnerProfile)) {
                        notes += "Обновление с сохранением не заменяет профиль владельца полями «Туннеля»."
                    } else if (serverProfile.hasSavedFields && !hasMeaningfulAdminProfileFields(localOwnerProfile)) {
                        notes += "Поля «Туннеля» в приложении пустые или стандартные — сохранённый профиль владельца на сервере не изменится."
                    }
            }
        }.onFailure {
            errors += friendlyDeployError(it, "сверка профиля сервера")
        }
    }

    runCatching {
        val target = OutboundSshTarget(
            host = request.host,
            user = request.user.ifBlank { "root" },
            pass = request.pass,
            privateKey = request.privateKey,
            keyPassphrase = request.keyPassphrase,
            allowPasswordAuthentication = request.allowPasswordAuthentication,
            port = request.sshPort,
            mainPassword = request.mainPass,
        )
        val output = runRootScript(
            context = context,
            target = target,
            script = outboundSnapshotScript(),
            timeout = 30000L,
            safeReadOnly = true,
            relayOperation = listOf("outbound-snapshot"),
        )
        val snapshot = parseOutboundServerSnapshot(output)
        if (snapshot.hasProfile && outboundProfilesDiffer(snapshot, localOutboundProfile)) {
            notes += "Настройки выходного IP отличаются; обновление сохранит серверные значения. Для их изменения используйте отдельное действие применения."
        } else if (!snapshot.hasProfile) {
            notes += "Обновление с сохранением не меняет настройки выходного IP."
        }
    }.onFailure {
        errors += friendlyDeployError(it, "сверка выходного IP")
    }

    return DeployServerComparison(
        overwriteLines = overwriteLines,
        notes = notes + if (request.disableBot)
            "После подтверждения бот будет отключён; остальные выбранные настройки установки применятся. Клиенты, привязки, история и WireGuard-ключи сохраняются."
        else "После подтверждения применятся DNS, порты и заполненные настройки Telegram-бота из приложения. Пустые поля бота сохраняют его текущие настройки. Клиенты, привязки, история и WireGuard-ключи сохраняются.",
        checkError = errors.takeIf { it.isNotEmpty() }?.joinToString(" ")
    )
}

private fun secretPresenceLabel(value: String): String {
    val count = value.split(',', ' ', '\n', '\t')
        .map { it.trim() }
        .count { it.isNotBlank() }
    return if (count == 0) "не заданы" else "заданы ($count)"
}

internal fun selectExistingServerConnection(
    dbJson: String,
    fallbackHost: String,
    adminMainPassword: String
): ExistingServerConnection {
    val db = JSONObject(dbJson)
    validatePasswordsDbStructure(db)
    val mainPassword = db.optString("main_password")
    require(adminMainPassword.isNotBlank() && adminMainPassword == mainPassword) {
        "главный пароль администратора не совпадает с сервером"
    }
    val serverAdminId = db.optString("admin_id")
    val serverBotToken = db.optString("bot_token")
    val dnsParts = db.optString("dns")
        .split(",")
        .map { it.trim() }
        .filter { it.isNotBlank() }
    val serverDns1 = dnsParts.getOrNull(0) ?: "1.1.1.1"
    val serverDns2 = dnsParts.getOrNull(1) ?: "1.0.0.1"
    val publicHost = db.optString("public_ip").ifBlank { fallbackHost }
    val defaultPorts = db.optString("default_ports").ifBlank { "56000,56001,9000" }
    return ExistingServerConnection(
        host = publicHost,
        password = mainPassword,
        ports = parsePortsTriple(defaultPorts),
        adminId = serverAdminId,
        botToken = serverBotToken,
        dns1 = serverDns1,
        dns2 = serverDns2,
        adminProfile = parseOwnerProfileFromDb(db.optJSONObject("admin_profile"), defaultPorts)
    )
}

private suspend fun readExistingServerConnection(
    host: String,
    user: String,
    credentials: SshCredentials,
    port: Int,
    adminMainPassword: String
): ExistingServerConnection = withContext(Dispatchers.IO) {
    val target = OutboundSshTarget(
        host = host,
        user = user,
        pass = credentials.password,
        privateKey = credentials.privateKey,
        keyPassphrase = credentials.privateKeyPassphrase,
        allowPasswordAuthentication = credentials.allowPasswordAuthentication,
        port = port,
        mainPassword = adminMainPassword,
    )
    val dbJson = readServerDatabaseSafely(target)
    selectExistingServerConnection(dbJson, host, adminMainPassword)
}

internal fun mergeServerDatabaseEntries(
    source: JSONObject,
    target: JSONObject,
    portsSpec: String
) {
    require(portsSpec.isValidPortsSpec()) { "некорректные порты целевого сервера" }
    val sourcePasswords = source.optJSONObject("passwords") ?: JSONObject()
    val sourceDevices = source.optJSONObject("devices") ?: JSONObject()
    val targetPasswords = target.childObject("passwords")
    val targetDevices = target.childObject("devices")
    val devicesToImport = linkedSetOf<String>()
    val usedDeviceIps = targetDevices.keys()
        .asSequence()
        .mapNotNull { targetDevices.optJSONObject(it)?.optString("ip")?.takeIf(String::isNotBlank) }
        .toMutableSet()

    sourcePasswords.keys().forEach { password ->
        if (targetPasswords.has(password)) return@forEach
        val entry = JSONObject(sourcePasswords.getJSONObject(password).toString())
        entry.put("ports", portsSpec)
        entry.optString("device_id", "").takeIf { it.isNotBlank() }?.let { deviceId ->
            val sourceDevice = sourceDevices.optJSONObject(deviceId)
                ?: throw IllegalArgumentException("в бэкапе нет устройства $deviceId, привязанного к клиенту ${password.take(4)}…")
            targetDevices.optJSONObject(deviceId)?.let { targetDevice ->
                val sameKeys = sourceDevice.optString("priv_key") == targetDevice.optString("priv_key") &&
                    sourceDevice.optString("pub_key") == targetDevice.optString("pub_key")
                require(sameKeys) {
                    "на целевом сервере уже есть другое устройство с ID $deviceId. Отвяжите конфликтующее устройство или используйте импорт с заменой"
                }
            } ?: devicesToImport.add(deviceId)
        }
        targetPasswords.put(password, entry)
    }

    devicesToImport.forEach { deviceId ->
        val importedDevice = JSONObject(sourceDevices.getJSONObject(deviceId).toString())
        val sourceIp = importedDevice.optString("ip")
        val targetIp = sourceIp.takeIf { it.isNotBlank() && it !in usedDeviceIps }
            ?: (2..250)
                .asSequence()
                .map { "10.66.66.$it" }
                .firstOrNull { it !in usedDeviceIps }
            ?: throw IllegalStateException("на целевом сервере нет свободных внутренних IP для импортируемых устройств")
        importedDevice.put("ip", targetIp)
        usedDeviceIps += targetIp
        targetDevices.put(deviceId, importedDevice)
    }
}

internal fun prepareServerDatabaseForTarget(
    sourceJson: String,
    currentDbJson: String?,
    merge: Boolean,
    portsSpec: String,
    dnsValue: String,
    publicHost: String,
    mainPasswordOverride: String = "",
    adminIdOverride: String = "",
    botTokenOverride: String = ""
): String {
    require(portsSpec.isValidPortsSpec()) { "некорректные порты целевого сервера" }
    require(publicHost.isValidPublicHost()) { "некорректный адрес целевого сервера" }
    val source = JSONObject(sourceJson)
    validatePasswordsDbStructure(source)
    val mergeIntoExisting = merge && !currentDbJson.isNullOrBlank()
    val target = if (mergeIntoExisting) {
        JSONObject(currentDbJson)
    } else {
        JSONObject(source.toString())
    }

    if (mergeIntoExisting) {
        if (validatePasswordsDbForPreserving(target, source.optString("main_password"))) {
            target.put("main_password", source.optString("main_password"))
        }
        mergeServerDatabaseEntries(source, target, portsSpec)
        if (!target.has("admin_id") || target.optString("admin_id").isBlank()) {
            target.put("admin_id", source.optString("admin_id"))
        }
        if (!target.has("bot_token") || target.optString("bot_token").isBlank()) {
            target.put("bot_token", source.optString("bot_token"))
        }
    } else {
        val passwords = target.optJSONObject("passwords") ?: JSONObject()
        passwords.keys().forEach { key ->
            passwords.optJSONObject(key)?.put("ports", portsSpec)
        }
        target.optJSONObject("admin_profile")?.apply {
            put("ports", portsSpec)
            put("listen_port", portsSpec.substringAfterLast(",").toInt())
        }
    }

    if (mainPasswordOverride.isNotBlank()) target.put("main_password", mainPasswordOverride)
    if (adminIdOverride.isNotBlank()) target.put("admin_id", adminIdOverride)
    if (botTokenOverride.isNotBlank()) target.put("bot_token", botTokenOverride)
    target.put("dns", normalizedDeployDns(dnsValue))
    target.put("default_ports", portsSpec)
    target.put("public_ip", publicHost)
    if (!target.has("passwords")) target.put("passwords", JSONObject())
    if (!target.has("devices")) target.put("devices", JSONObject())
    if (!target.has("max_passwords")) target.put("max_passwords", 50)
    validatePasswordsDbStructure(target)
    return target.toString(2)
}

internal fun normalizeDbForTarget(
    backup: ServerBackup,
    currentDbJson: String?,
    mode: ServerImportMode,
    request: DeployRequest
): String {
    if (backup.serverManagedSnapshot && mode == ServerImportMode.Replace) {
        val exact = JSONObject(backup.passwordsJson)
        validatePasswordsDbStructure(exact)
        return exact.toString(2)
    }
    val portsSpec = "${request.dtlsPort},${request.wgPort},${request.localPort}"
    val dnsValue = listOf(request.dns1, request.dns2)
        .filter { it.isNotBlank() }
        .joinToString(",")
        .ifBlank { backup.dns.ifBlank { "1.1.1.1,1.0.0.1" } }
    return prepareServerDatabaseForTarget(
        sourceJson = backup.passwordsJson,
        currentDbJson = currentDbJson,
        merge = mode == ServerImportMode.Merge,
        portsSpec = portsSpec,
        dnsValue = dnsValue,
        publicHost = request.host,
        mainPasswordOverride = request.mainPass,
        adminIdOverride = request.adminId,
        botTokenOverride = request.botToken
    )
}

private fun importedServerConnectionForTarget(
    backup: ServerBackup,
    request: DeployRequest
): ExistingServerConnection {
    val normalizedJson = normalizeDbForTarget(
        backup = backup,
        currentDbJson = null,
        mode = ServerImportMode.Replace,
        request = request
    )
    val normalized = JSONObject(normalizedJson)
    return selectExistingServerConnection(
        dbJson = normalizedJson,
        fallbackHost = request.host,
        adminMainPassword = normalized.optString("main_password")
    )
}

private fun applyServerImport(
    context: Context,
    ssh: SSHClient,
    request: DeployRequest,
    backup: ServerBackup,
    mode: ServerImportMode,
    restartService: Boolean,
    standaloneManaged: Boolean = false,
    updateAttemptId: String? = null,
) {
    val currentDb = if (mode == ServerImportMode.Merge) readRemotePasswordsJson(ssh) else null
    val preparedDb = normalizeDbForTarget(backup, currentDb, mode, request)
    val dbFile = File.createTempFile("wdtt-import-passwords-", ".json", context.cacheDir)
    val wgFile = File.createTempFile("wdtt-import-wg-keys-", ".dat", context.cacheDir)
    val outboundFile = File.createTempFile("wdtt-import-outbound-", ".env", context.cacheDir)
    val policyFile = File.createTempFile("wdtt-import-backup-policy-", ".json", context.cacheDir)
    val staging = ssh.createPrivateStagingDirectory()
    val remoteDbFile = "$staging/passwords.json"
    val remoteWgFile = "$staging/wg-keys.dat"
    val remoteOutboundFile = "$staging/outbound.env"
    val remotePolicyFile = "$staging/backup-policy.json"
    listOf(dbFile, wgFile, outboundFile, policyFile).forEach { file ->
        file.setReadable(false, false)
        file.setWritable(false, false)
        file.setExecutable(false, false)
        file.setReadable(true, true)
        file.setWritable(true, true)
    }
    dbFile.writeText(preparedDb)
    try {
        ssh.upload(dbFile, remoteDbFile, permissions = 0b110000000)
        val replaceWgKeys = mode == ServerImportMode.Replace && backup.hasWgKeys
        if (replaceWgKeys) {
            wgFile.writeText(backup.wgKeysDat.orEmpty())
            ssh.upload(wgFile, remoteWgFile, permissions = 0b110000000)
        }
        val replaceOutboundProfile = mode == ServerImportMode.Replace && backup.outboundProfileEnv != null
        val removeOutboundProfile = mode == ServerImportMode.Replace &&
            backup.outboundProfileEnv == null &&
            backup.formatVersion >= 3
        if (replaceOutboundProfile) {
            val outbound = backup.outboundProfileEnv.orEmpty()
            validateOutboundProfileBackup(outbound)
            outboundFile.writeText(outbound)
            ssh.upload(outboundFile, remoteOutboundFile, permissions = 0b110000000)
        }
        val replaceBackupPolicy = mode == ServerImportMode.Replace && backup.backupPolicyJson != null
        val removeBackupPolicy = mode == ServerImportMode.Replace &&
            backup.backupPolicyJson == null &&
            backup.formatVersion >= 4
        if (replaceBackupPolicy) {
            val policy = backup.backupPolicyJson.orEmpty()
            validateBackupPolicyJson(policy)
            policyFile.writeText(policy)
            ssh.upload(policyFile, remotePolicyFile, permissions = 0b110000000)
        }
        val command = buildString {
            append("set -e; ")
            append("wdtt_stop_service; ")
            append("mkdir -p -m 700 /etc/wdtt; [ -d /etc/wdtt ] && [ ! -L /etc/wdtt ]; ")
            append("install -m 600 ${shellQuote(remoteDbFile)} /etc/wdtt/.passwords.json.import; ")
            append("mv -f /etc/wdtt/.passwords.json.import /etc/wdtt/passwords.json; ")
            append("rm -f ${shellQuote(remoteDbFile)}; ")
            if (replaceWgKeys) {
                append("install -m 600 ${shellQuote(remoteWgFile)} /etc/wdtt/.wg-keys.dat.import; ")
                append("mv -f /etc/wdtt/.wg-keys.dat.import /etc/wdtt/wg-keys.dat; rm -f ${shellQuote(remoteWgFile)}; ")
            }
            if (replaceOutboundProfile) {
                append("install -m 600 ${shellQuote(remoteOutboundFile)} /etc/wdtt/.outbound-profile.env.import; ")
                append("mv -f /etc/wdtt/.outbound-profile.env.import /etc/wdtt/outbound-profile.env; rm -f ${shellQuote(remoteOutboundFile)}; ")
            } else if (removeOutboundProfile) {
                append("rm -f /etc/wdtt/outbound-profile.env; ")
            }
            if (replaceBackupPolicy) {
                append("install -m 600 ${shellQuote(remotePolicyFile)} /etc/wdtt/.backup-policy.json.import; ")
                append("mv -f /etc/wdtt/.backup-policy.json.import /etc/wdtt/backup-policy.json; rm -f ${shellQuote(remotePolicyFile)}; ")
            } else if (removeBackupPolicy) {
                append("rm -f /etc/wdtt/backup-policy.json; ")
            }
            append("echo WDTT_IMPORT_FILES=1; ")
            if (restartService) {
                append("systemctl restart wdtt; ")
                append("systemctl is-active --quiet wdtt; ")
                append("for attempt in 1 2 3 4 5 6 7 8 9 10; do [ -S /run/wdtt/admin.sock ] && break; sleep 1; done; ")
                append("[ -S /run/wdtt/admin.sock ]; ")
                append("echo WDTT_IMPORT_SERVICE=active; ")
            }
        }
        val serializedCommand = if (standaloneManaged) {
            "flock -n /var/lib/wdtt-server-installer/installer.lock bash -c ${shellQuote(command)}"
        } else {
            command
        }
        val guardedCommand = if (updateAttemptId != null) {
            serverUpdateApplyGuardScript(serializedCommand, updateAttemptId)
        } else serverUpdateShellContext() + "\nwdtt_lock\n" + serializedCommand
        val output = ssh.execChecked(rootCommand(guardedCommand), timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS)
        if (markerValue(output, "WDTT_IMPORT_FILES") != "1") {
            throw IllegalStateException(
                compactRemoteTail(output).ifBlank { "сервер не подтвердил запись импортируемых файлов" }
            )
        }
        if (replaceWgKeys) {
            val installedWgKeys = readRemoteWgKeysDat(ssh)
                ?: throw IllegalStateException("после импорта не найдены WireGuard-ключи")
            require(installedWgKeys.trim() == backup.wgKeysDat.orEmpty().trim()) {
                "WireGuard-ключи на сервере не совпали с бэкапом"
            }
        }
        if (replaceOutboundProfile) {
            val installedOutbound = readRemoteOutboundProfile(ssh)
                ?: throw IllegalStateException("после восстановления не найден профиль выходного IP")
            require(installedOutbound == backup.outboundProfileEnv) {
                "профиль выходного IP на сервере не совпал с бэкапом"
            }
        }
        if (replaceBackupPolicy) {
            val installedPolicy = readRemoteBackupPolicy(ssh)
            require(JSONObject(installedPolicy).toString() == JSONObject(backup.backupPolicyJson.orEmpty()).toString()) {
                "настройки резервного копирования на сервере не совпали с бэкапом"
            }
        }
        if (restartService && markerValue(output, "WDTT_IMPORT_SERVICE") != "active") {
            throw IllegalStateException("wdtt.service не стал active после импорта")
        }
    } finally {
        runCatching {
            ssh.exec(
                rootCommand("rm -f ${shellQuote(remoteDbFile)} ${shellQuote(remoteWgFile)} ${shellQuote(remoteOutboundFile)} ${shellQuote(remotePolicyFile)}; rmdir -- ${shellQuote(staging)}"),
                timeout = 10_000L
            )
        }
        dbFile.delete()
        wgFile.delete()
        outboundFile.delete()
        policyFile.delete()
    }
}

private fun isBackupFeatureUnavailable(error: Throwable): Boolean {
    val message = error.message.orEmpty().lowercase(Locale.ROOT)
    return "не поддерживает" in message ||
        "неизвестная admin-команда" in message ||
        "admin_socket_unavailable" in message ||
        "старый wdtt-server" in message
}

private suspend fun createPersistentSafetyBackup(
    request: DeployRequest,
    reason: String
): Boolean {
    return try {
        ServerAdminClient.createBackup(
            target = ServerAdminTarget(
                host = request.host,
                user = request.user.ifBlank { "root" },
                sshPassword = request.pass,
                sshPrivateKey = request.privateKey,
                sshKeyPassphrase = request.keyPassphrase,
                allowPasswordAuthentication = request.allowPasswordAuthentication,
                sshPort = request.sshPort,
                mainPassword = request.mainPass
            ),
            reason = reason
        )
        true
    } catch (error: Throwable) {
        if (isBackupFeatureUnavailable(error)) {
            DeployManager.writeError("Persistent backup is unavailable on the previous server version; transactional rollback remains active.")
            false
        } else {
            throw IllegalStateException("не удалось создать обязательную серверную копию перед изменением: ${error.message}", error)
        }
    }
}

private suspend fun performServerImportNow(
    context: Context,
    request: DeployRequest,
    backup: ServerBackup,
    mode: ServerImportMode,
    onProgress: (Float, String) -> Unit
): Boolean = withContext(Dispatchers.IO) {
    var session: Session? = null
    var preparationStarted = false
    val updateAttemptId = java.util.UUID.randomUUID().toString()
    var importVerified = false
    try {
        onProgress(0.05f, "Подключение...")
        session = createCriticalSshSession(
            request.host,
            request.user,
            SshCredentials(
                password = request.pass,
                privateKey = request.privateKey,
                privateKeyPassphrase = request.keyPassphrase,
                allowPasswordAuthentication = request.allowPasswordAuthentication
            ),
            request.sshPort
        )
        DeployManager.activeSession = session
        val ssh = SSHClient(session, request.pass)
        onProgress(0.10f, "Проверяю владельца установки...")
        val ownership = deploymentOwnership(ssh)
        if (ownership == DeploymentOwnership.StandaloneInstaller) {
            throw IllegalStateException(
                "Восстановление остановлено до изменения данных: эта установка управляется ручным установщиком. " +
                    "Сначала выполните handoff-android на VPS — он сохраняет базу, ключи и настройки. " +
                    "Обычное управление клиентами и резервное копирование доступны без передачи управления."
            )
        }
        if (ownership != DeploymentOwnership.AndroidDeploy) {
            throw IllegalStateException(
                "импорт доступен только для подтверждённой установки приложения. " +
                    "Для старой Android-установки без метки сначала выполните «Обновить с сохранением»."
            )
        }
        val standaloneManaged = ownership == DeploymentOwnership.StandaloneInstaller
        onProgress(0.12f, "Создаю постоянную копию перед восстановлением...")
        createPersistentSafetyBackup(request, "pre_restore")
        onProgress(0.15f, "Проверяю текущую базу и создаю страховочную копию...")
        readRemotePasswordsJson(ssh)?.also {
            validatePasswordsDbStructure(JSONObject(it))
        }
        val operationStaging = ssh.createPrivateStagingDirectory()
        ssh.armOperation(context, operationStaging, updateAttemptId)
        preparationStarted = true
        prepareServerUpdateRollback(ssh, updateAttemptId)
        val beforeJson = readRemotePasswordsJson(ssh)?.also { validatePasswordsDbStructure(JSONObject(it)) }
        onProgress(0.35f, "Подготовка импорта...")
        applyServerImport(
            context, ssh, request, backup, mode,
            restartService = true,
            standaloneManaged = standaloneManaged,
            updateAttemptId = updateAttemptId,
        )
        onProgress(0.85f, "Проверяю импортированные данные и службу...")
        val afterJson = readRemotePasswordsJson(ssh)
            ?: throw IllegalStateException("после импорта не найдена база passwords.json")
        validateImportedServerState(
            sourceJson = backup.passwordsJson,
            beforeJson = beforeJson,
            afterJson = afterJson,
            replace = mode == ServerImportMode.Replace
        )
        importVerified = true
        runCatching { cleanupServerUpdateRollback(ssh, updateAttemptId) }
            .onFailure { DeployManager.writeError("Импорт проверен; очистка страховочной копии не завершена: ${it.message}") }
        ssh.finishOperation()
        onProgress(1.0f, "Импорт завершён")
        DeployManager.stopDeploy("success")
        TunnelManager.addDeploySuccessLog("Импорт состояния TARVIS завершён.")
        true
    } catch (e: Exception) {
        if (preparationStarted && !importVerified) {
            runCatching { recoverServerUpdateAfterFailure(session, updateAttemptId, request) }
                .onFailure { rollbackError -> DeployManager.writeError("Import rollback failed: ${rollbackError.message}") }
        }
        DeployManager.writeError("Server import critical: ${e.message}\n${e.stackTraceToString().take(500)}")
        DeployManager.stopDeploy("Ошибка импорта")
        throw e
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
        DeployManager.activeSession = null
    }
}

// ==================== Deploy ====================

private const val SERVER_UPDATE_BACKUP_DIR = "/var/tmp/wdtt-plus-update-backup"

internal fun serverUpdateRollbackProbeScript(
    backupDir: String = SERVER_UPDATE_BACKUP_DIR,
): String = serverUpdateShellContext(ServerUpdatePaths(backup = backupDir)) + "\n" + """
    wdtt_backup_result() {
      printf 'WDTT_UPDATE_BACKUP_STATUS=%s\n' "${'$'}1"
      printf 'WDTT_UPDATE_BACKUP_DIAGNOSTIC=%s\n' "${'$'}2"
      exit 0
    }
    if [ ! -e "${'$'}BACKUP" ] && [ ! -L "${'$'}BACKUP" ]; then
      wdtt_backup_result none absent
    fi
    if [ -L "${'$'}BACKUP" ] || [ ! -d "${'$'}BACKUP" ]; then
      wdtt_backup_result prepared_corrupted unsafe_backup_path
    fi
    wdtt_private_backup || wdtt_backup_result prepared_corrupted unsafe_backup_permissions
    if [ ! -f "${'$'}BACKUP/state" ] || [ -L "${'$'}BACKUP/state" ]; then
      wdtt_backup_result prepared_corrupted missing_or_unsafe_state
    fi
    backup_state=${'$'}(cat "${'$'}BACKUP/state" 2>/dev/null || true)
    if [ "${'$'}backup_state" = preparing ] || [ "${'$'}backup_state" = preparation_failed ]; then
      wdtt_regular "${'$'}BACKUP/format" && [ "${'$'}(cat "${'$'}BACKUP/format")" = 2 ] ||
        wdtt_backup_result unknown_state unknown_preparation
      wdtt_safe_tree "${'$'}BACKUP" || wdtt_backup_result prepared_corrupted unsafe_preparation
      unknown=${'$'}(find "${'$'}BACKUP" -mindepth 1 -maxdepth 1 \
        ! -name state ! -name state.next ! -name format ! -name attempt ! -name checksums ! -name failure \
        ! -name config ! -name wdtt-server ! -name wdtt.service \
        ! -name had_config ! -name had_binary ! -name had_service \
        ! -name was_active ! -name was_enabled -print -quit)
      [ -z "${'$'}unknown" ] || wdtt_backup_result prepared_corrupted unknown_backup_entry
      wdtt_backup_result preparation_incomplete preparation_not_finished
    fi
    if [ "${'$'}backup_state" != prepared ] && [ "${'$'}backup_state" != applying ] &&
       [ "${'$'}backup_state" != rolling_back ] && [ "${'$'}backup_state" != committed ]; then
      wdtt_backup_result unknown_state state_not_prepared
    fi
    if [ "${'$'}backup_state" != prepared ]; then
      wdtt_regular "${'$'}BACKUP/format" && [ "${'$'}(cat "${'$'}BACKUP/format")" = 2 ] ||
        wdtt_backup_result unknown_state legacy_state_not_prepared
    fi
    for marker in had_config had_binary had_service was_active was_enabled; do
      marker_path="${'$'}BACKUP/${'$'}marker"
      if [ -e "${'$'}marker_path" ] || [ -L "${'$'}marker_path" ]; then
        [ -f "${'$'}marker_path" ] && [ ! -L "${'$'}marker_path" ] ||
          wdtt_backup_result prepared_corrupted unsafe_marker
      fi
    done
    if [ -f "${'$'}BACKUP/had_config" ]; then
      [ -d "${'$'}BACKUP/config" ] && [ ! -L "${'$'}BACKUP/config" ] ||
        wdtt_backup_result prepared_corrupted missing_config
      unsafe=${'$'}(find "${'$'}BACKUP/config" -mindepth 1 \( -type l -o ! \( -type f -o -type d \) \) -print -quit) ||
        wdtt_backup_result prepared_corrupted unreadable_config_tree
      [ -z "${'$'}unsafe" ] || wdtt_backup_result prepared_corrupted unsafe_config_tree
    elif [ -e "${'$'}BACKUP/config" ] || [ -L "${'$'}BACKUP/config" ]; then
      wdtt_backup_result prepared_corrupted unexpected_config
    fi
    if [ -f "${'$'}BACKUP/had_binary" ]; then
      [ -f "${'$'}BACKUP/wdtt-server" ] && [ ! -L "${'$'}BACKUP/wdtt-server" ] ||
        wdtt_backup_result prepared_corrupted missing_binary
    elif [ -e "${'$'}BACKUP/wdtt-server" ] || [ -L "${'$'}BACKUP/wdtt-server" ]; then
      wdtt_backup_result prepared_corrupted unexpected_binary
    fi
    if [ -f "${'$'}BACKUP/had_service" ]; then
      [ -f "${'$'}BACKUP/wdtt.service" ] && [ ! -L "${'$'}BACKUP/wdtt.service" ] ||
        wdtt_backup_result prepared_corrupted missing_service
    elif [ -e "${'$'}BACKUP/wdtt.service" ] || [ -L "${'$'}BACKUP/wdtt.service" ]; then
      wdtt_backup_result prepared_corrupted unexpected_service
    fi
    if { [ -f "${'$'}BACKUP/was_active" ] || [ -f "${'$'}BACKUP/was_enabled" ]; } &&
       [ ! -f "${'$'}BACKUP/had_service" ]; then
      wdtt_backup_result prepared_corrupted service_state_without_service
    fi
    unknown=${'$'}(find "${'$'}BACKUP" -mindepth 1 -maxdepth 1 \
      ! -name state ! -name had_config ! -name config \
      ! -name had_binary ! -name wdtt-server \
      ! -name had_service ! -name wdtt.service \
      ! -name was_active ! -name was_enabled ! -name format ! -name attempt ! -name checksums \
      ! -name failure -print -quit)
    [ -z "${'$'}unknown" ] || wdtt_backup_result prepared_corrupted unknown_backup_entry
    ${serverUpdateManifestProbe()}
    if [ "${'$'}backup_state" = committed ]; then wdtt_backup_result committed_valid committed; fi
    printf 'WDTT_UPDATE_BACKUP_STATUS=prepared_valid\n'
    printf 'WDTT_UPDATE_BACKUP_DIAGNOSTIC=prepared\n'
    printf 'WDTT_UPDATE_BACKUP_HAD_CONFIG=%s\n' "$([ -f "${'$'}BACKUP/had_config" ] && echo 1 || echo 0)"
    printf 'WDTT_UPDATE_BACKUP_HAD_BINARY=%s\n' "$([ -f "${'$'}BACKUP/had_binary" ] && echo 1 || echo 0)"
    printf 'WDTT_UPDATE_BACKUP_HAD_SERVICE=%s\n' "$([ -f "${'$'}BACKUP/had_service" ] && echo 1 || echo 0)"
    printf 'WDTT_UPDATE_BACKUP_WAS_ACTIVE=%s\n' "$([ -f "${'$'}BACKUP/was_active" ] && echo 1 || echo 0)"
    printf 'WDTT_UPDATE_BACKUP_WAS_ENABLED=%s\n' "$([ -f "${'$'}BACKUP/was_enabled" ] && echo 1 || echo 0)"
""".trimIndent()

private fun sha256File(file: File): String {
    val digest = MessageDigest.getInstance("SHA-256")
    file.inputStream().use { input ->
        val buffer = ByteArray(64 * 1024)
        while (true) {
            val read = input.read(buffer)
            if (read <= 0) break
            digest.update(buffer, 0, read)
        }
    }
    return digest.digest().joinToString("") { "%02x".format(it) }
}

private fun recoverServerUpdateAfterFailure(session: Session?, attemptId: String, request: DeployRequest): Boolean {
    // One recovery connection, never a retry of install/copy. Ownership is checked again
    // so a stale attempt cannot roll back another device's update.
    // A timed-out SSH channel can leave JSch's isConnected optimistically true.
    // Recovery always gets an independent connection, with the same host checks.
    val recoverySession = createCriticalSshSession(
        request.host, request.user,
        SshCredentials(request.pass, request.privateKey, request.keyPassphrase, request.allowPasswordAuthentication),
        request.sshPort,
    )
    try {
        val ssh = SSHClient(recoverySession, request.pass)
        val jobState = "/var/lib/wdtt-server-installer/update-runtime/$attemptId/state.json"
        val managed = ssh.exec(rootCommand("if [ -e ${shellQuote(jobState)} ] || [ -L ${shellQuote(jobState)} ]; then echo WDTT_OPERATION_MANAGED=1; fi"), timeout = 15_000L)
        if (markerValue(managed, "WDTT_OPERATION_MANAGED") == "1") {
            ssh.exec(rootCommand("${shellQuote(SERVER_OPERATION_RUNTIME)} recover ${shellQuote(attemptId)}"), timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS)
            val status = ssh.exec(rootCommand("${shellQuote(SERVER_OPERATION_RUNTIME)} status ${shellQuote(attemptId)}"), timeout = 15_000L)
            return markerValue(status, "WDTT_OPERATION_STATUS") in setOf("complete", "recovered")
        }
        val own = ssh.execChecked(rootCommand(serverUpdateShellContext() + "\n" + """
            if wdtt_regular "${'$'}BACKUP/attempt" && [ "${'$'}(cat "${'$'}BACKUP/attempt")" = ${shellQuote(attemptId)} ]; then
              echo WDTT_UPDATE_ATTEMPT_OWNED=1
            fi
        """.trimIndent()), timeout = 15_000L)
        if (markerValue(own, "WDTT_UPDATE_ATTEMPT_OWNED") != "1") return false
        when (inspectServerUpdateRollback(ssh)) {
            is ServerUpdateRollbackState.PreparedValid -> rollbackServerUpdate(ssh, attemptId)
            ServerUpdateRollbackState.PreparationIncomplete ->
                ssh.execChecked(rootCommand(cancelServerUpdatePreparationScript(attemptId = attemptId)), timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS)
            ServerUpdateRollbackState.Committed, ServerUpdateRollbackState.None -> Unit
            else -> error("Страховочная копия не прошла проверку; автоматический откат запрещён")
        }
        return true
    } finally { if (recoverySession !== session) recoverySession.disconnect() }
}

private fun prepareServerUpdateRollback(ssh: SSHClient, attemptId: String, allowIncomplete: Boolean = false, allowFresh: Boolean = false) {
    val output = ssh.execChecked(
        rootCommand(prepareServerUpdateRollbackScript(attemptId = attemptId, allowIncomplete = allowIncomplete, allowFresh = allowFresh)),
        timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS,
    )
    markerValue(output, "WDTT_UPDATE_BACKUP")?.takeIf { it != "ready" }?.let { state ->
        throw IllegalStateException(
            if (state == "stale") {
                "найдена незавершённая страховочная копия прошлого обновления; " +
                    "новая установка заблокирована до проверки или отката"
            } else {
                "страховочная копия отклонена: $state"
            }
        )
    }
    require(Regex("^WDTT_UPDATE_BACKUP=ready$", RegexOption.MULTILINE).containsMatchIn(output)) {
        "не удалось подготовить страховочную копию обновления"
    }
}

private fun inspectServerUpdateRollback(ssh: SSHClient): ServerUpdateRollbackState {
    val output = ssh.exec(
        rootCommand(serverUpdateRollbackProbeScript()),
        timeout = 15_000L,
    )
    return parseServerUpdateRollbackState(output)
}

private fun cleanupServerUpdateRollback(ssh: SSHClient, attemptId: String, allowStopped: Boolean = false) {
    val state = inspectServerUpdateRollback(ssh)
    require(state is ServerUpdateRollbackState.PreparedValid || state is ServerUpdateRollbackState.Committed) {
        "страховочная копия изменилась или повреждена; автоматическое завершение запрещено"
    }
    val command = cleanupServerUpdateBackupScript(attemptId = attemptId, allowStopped = allowStopped)
    val output = ssh.execChecked(rootCommand(command), timeout = 30_000L)
    check(markerValue(output, "WDTT_UPDATE_CLEANUP") == "ok") { "Сохранение страховочной копии в архиве не подтверждено" }
}

private fun rollbackServerUpdate(ssh: SSHClient, attemptId: String? = null) {
    require(inspectServerUpdateRollback(ssh) is ServerUpdateRollbackState.PreparedValid) {
        "страховочная копия не прошла повторную проверку; восстановление остановлено"
    }
    val command = rollbackServerUpdateScript(attemptId = attemptId)
    val output = ssh.execChecked(rootCommand(command), timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS)
    require(Regex("^WDTT_ROLLBACK=ok$", RegexOption.MULTILINE).containsMatchIn(output)) {
        "сервер не подтвердил откат обновления"
    }
}

private fun cleanupAbandonedServerUpdateRollback(ssh: SSHClient) {
    val state = inspectServerUpdateRollback(ssh)
    require(state is ServerUpdateRollbackState.PreparedValid || state is ServerUpdateRollbackState.Committed) {
        "страховочная копия не прошла повторную проверку; удаление запрещено"
    }
    val output = ssh.execChecked(
        rootCommand(
            cleanupServerUpdateBackupScript(),
        ),
        timeout = 30_000L,
    )
    require(markerValue(output, "WDTT_UPDATE_CLEANUP") == "ok") {
        "текущее состояние TARVIS не прошло проверку; страховочная копия сохранена"
    }
}

internal enum class ServerUpdateRollbackAction {
    RestorePrevious,
    KeepCurrentAndDeleteBackup,
    CancelPreparation,
    ArchiveLegacyPreparation,
}

private suspend fun resolveServerUpdateRollback(
    request: DeployRequest,
    action: ServerUpdateRollbackAction,
): String = withContext(Dispatchers.IO) {
    val actionName = when (action) {
        ServerUpdateRollbackAction.RestorePrevious -> "restore_previous"
        ServerUpdateRollbackAction.KeepCurrentAndDeleteBackup -> "keep_current_delete_backup"
        ServerUpdateRollbackAction.CancelPreparation -> "cancel_preparation"
        ServerUpdateRollbackAction.ArchiveLegacyPreparation -> "archive_legacy_preparation"
    }
    DeployManager.writeError("Server update rollback action selected: $actionName")
    var session: Session? = null
    try {
        session = createCriticalSshSession(
            request.host,
            request.user,
            SshCredentials(
                password = request.pass,
                privateKey = request.privateKey,
                privateKeyPassphrase = request.keyPassphrase,
                allowPasswordAuthentication = request.allowPasswordAuthentication,
            ),
            request.sshPort,
        )
        val ssh = SSHClient(session, request.pass)
        verifyRootAccess(ssh)
        when (action) {
            ServerUpdateRollbackAction.RestorePrevious -> rollbackServerUpdate(ssh)
            ServerUpdateRollbackAction.KeepCurrentAndDeleteBackup ->
                cleanupAbandonedServerUpdateRollback(ssh)
            ServerUpdateRollbackAction.CancelPreparation -> {
                check(inspectServerUpdateRollback(ssh) is ServerUpdateRollbackState.PreparationIncomplete)
                val output = ssh.execChecked(rootCommand(cancelServerUpdatePreparationScript()), timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS)
                check(markerValue(output, "WDTT_UPDATE_PREPARATION") == "cancelled")
            }
            ServerUpdateRollbackAction.ArchiveLegacyPreparation -> {
                val state = inspectServerUpdateRollback(ssh)
                check(state is ServerUpdateRollbackState.PreparedCorrupted && state.diagnostic == "missing or unsafe state")
                check(deploymentOwnership(ssh) in setOf(DeploymentOwnership.AndroidDeploy, DeploymentOwnership.LegacyAndroidDeploy))
                val current = readRemotePasswordsJson(ssh) ?: error("Рабочая база сервера не найдена")
                validatePasswordsDbForPreserving(JSONObject(current), request.mainPass)
                val output = ssh.execChecked(rootCommand(archiveLegacyUpdatePreparationScript()), timeout = 30_000L)
                check(markerValue(output, "WDTT_UPDATE_PREPARATION") == "archived")
            }
        }
        check(inspectServerUpdateRollback(ssh) is ServerUpdateRollbackState.None) {
            "операция завершилась, но каталог страховочной копии всё ещё найден"
        }
        DeployManager.writeError("Server update rollback action result: $actionName=success")
        when (action) {
            ServerUpdateRollbackAction.RestorePrevious ->
                "Прежнее состояние TARVIS восстановлено и проверено. Страховочная копия сохранена отдельно."
            ServerUpdateRollbackAction.KeepCurrentAndDeleteBackup ->
                "Текущее состояние TARVIS проверено. Страховочная копия сохранена отдельно; можно повторить деплой."
            ServerUpdateRollbackAction.CancelPreparation ->
                "Подготовка отменена. Состояние службы проверено; незавершённая копия сохранена отдельно. Можно повторить обновление."
            ServerUpdateRollbackAction.ArchiveLegacyPreparation ->
                "Рабочая установка проверена. Незавершённая копия сохранена отдельно; можно повторить обновление."
        }
    } catch (error: Exception) {
        DeployManager.writeError(
            "Server update rollback action result: $actionName=failed; ${error.message}",
        )
        throw error
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
    }
}

private data class PreservedTrafficCounter(
    val downBytes: Long,
    val upBytes: Long
)

private fun trafficCountersByDate(history: JSONArray?): Map<String, PreservedTrafficCounter> {
    if (history == null) return emptyMap()
    val result = linkedMapOf<String, PreservedTrafficCounter>()
    for (index in 0 until history.length()) {
        val bucket = history.optJSONObject(index) ?: continue
        val date = bucket.optString("date", "")
        val previous = result[date] ?: PreservedTrafficCounter(0L, 0L)
        result[date] = PreservedTrafficCounter(
            downBytes = Math.addExact(previous.downBytes, bucket.optLong("down_bytes", 0L)),
            upBytes = Math.addExact(previous.upBytes, bucket.optLong("up_bytes", 0L))
        )
    }
    return result
}

private fun requireCounterNotRegressed(
    expected: Long,
    actual: Long,
    description: String
) {
    require(actual >= expected) { "$description уменьшился" }
}

private fun requireTrafficHistoryNotRegressed(
    expected: JSONArray?,
    actual: JSONArray?,
    description: String
) {
    val actualByDate = trafficCountersByDate(actual)
    trafficCountersByDate(expected).forEach { (date, expectedCounter) ->
        val actualCounter = actualByDate[date]
        require(
            actualCounter != null &&
                actualCounter.downBytes >= expectedCounter.downBytes &&
                actualCounter.upBytes >= expectedCounter.upBytes
        ) {
            "$description за $date уменьшилась или пропала"
        }
    }
}

private fun bindHistoryEntries(history: JSONArray?): List<String> {
    if (history == null) return emptyList()
    return buildList(history.length()) {
        for (index in 0 until history.length()) {
            add(history.getJSONObject(index).toString())
        }
    }
}

private fun requireBindHistoryNotRegressed(
    expected: JSONArray?,
    actual: JSONArray?,
    description: String
) {
    val expectedEntries = bindHistoryEntries(expected)
    if (expectedEntries.isEmpty()) return
    val actualEntries = bindHistoryEntries(actual)

    if (actualEntries.size >= expectedEntries.size &&
        actualEntries.subList(0, expectedEntries.size) == expectedEntries
    ) {
        return
    }

    // Сервер хранит последние 50 событий. Новые события могут вытеснить
    // только начало истории, поэтому требуем непрерывное пересечение:
    // хвост прежней истории должен стать началом новой.
    if (actualEntries.size == 50) {
        val maxOverlap = minOf(expectedEntries.size, actualEntries.size)
        for (overlap in maxOverlap downTo 1) {
            if (expectedEntries.takeLast(overlap) == actualEntries.take(overlap)) {
                return
            }
        }
    }

    throw IllegalArgumentException("$description была изменена или потеряна")
}

private fun requireStringArrayContainsAll(
    expected: JSONArray?,
    actual: JSONArray?,
    description: String
) {
    val actualValues = buildSet {
        if (actual != null) {
            for (index in 0 until actual.length()) {
                actual.optString(index).takeIf(String::isNotBlank)?.let(::add)
            }
        }
    }
    if (expected != null) {
        for (index in 0 until expected.length()) {
            val value = expected.optString(index)
            require(value.isBlank() || value in actualValues) { "$description был сокращён" }
        }
    }
}

private fun requireDeviceBindingNotRegressed(
    expectedDeviceId: String,
    actualDeviceId: String,
    actualDevices: JSONObject,
    description: String
) {
    if (expectedDeviceId.isNotBlank()) {
        require(actualDeviceId == expectedDeviceId) { "$description была удалена или заменена" }
        return
    }
    require(actualDeviceId.isBlank() || actualDevices.has(actualDeviceId)) {
        "$description ссылается на отсутствующее устройство"
    }
}

internal fun validatePreservedServerState(beforeJson: String, afterJson: String) {
    val before = JSONObject(beforeJson)
    val after = JSONObject(afterJson)
    validatePasswordsDbStructure(after)
    val beforePasswords = before.optJSONObject("passwords") ?: JSONObject()
    val afterPasswords = after.optJSONObject("passwords") ?: JSONObject()
    val afterDevices = after.optJSONObject("devices") ?: JSONObject()
    val safeExpiryCutoff = System.currentTimeMillis() / 1000L + 300L
    beforePasswords.keys().forEach { password ->
        val oldEntry = beforePasswords.optJSONObject(password) ?: return@forEach
        if (!passwordShouldRemainAfterImport(oldEntry, safeExpiryCutoff)) return@forEach
        val newEntry = afterPasswords.optJSONObject(password)
            ?: throw IllegalStateException("после обновления пропал действующий клиент ${password.take(4)}…")
        requireDeviceBindingNotRegressed(
            expectedDeviceId = oldEntry.optString("device_id", ""),
            actualDeviceId = newEntry.optString("device_id", ""),
            actualDevices = afterDevices,
            description = "после обновления привязка клиента ${password.take(4)}…"
        )
        listOf("label", "vk_hash", "ports").forEach { field ->
            require(oldEntry.optString(field, "") == newEntry.optString(field, "")) {
                "после обновления изменилось поле $field у клиента ${password.take(4)}…"
            }
        }
        require(oldEntry.optLong("expires_at", 0) == newEntry.optLong("expires_at", 0)) {
            "после обновления изменился срок клиента ${password.take(4)}…"
        }
        require(oldEntry.optLong("purge_after", 0) == newEntry.optLong("purge_after", 0)) {
            "после обновления изменился срок хранения записи клиента ${password.take(4)}…"
        }
        require(oldEntry.optBoolean("is_deactivated", false) == newEntry.optBoolean("is_deactivated", false)) {
            "после обновления изменился статус клиента ${password.take(4)}…"
        }
        listOf("down_bytes", "up_bytes").forEach { field ->
            requireCounterNotRegressed(
                expected = oldEntry.optLong(field, 0L),
                actual = newEntry.optLong(field, 0L),
                description = "после обновления поле $field у клиента ${password.take(4)}…"
            )
        }
        requireTrafficHistoryNotRegressed(
            expected = oldEntry.optJSONArray("traffic"),
            actual = newEntry.optJSONArray("traffic"),
            description = "после обновления история traffic у клиента ${password.take(4)}…"
        )
        requireBindHistoryNotRegressed(
            expected = oldEntry.optJSONArray("bind_history"),
            actual = newEntry.optJSONArray("bind_history"),
            description = "после обновления история bind_history у клиента ${password.take(4)}…"
        )
        require(
            oldEntry.optJSONObject("traffic_imports")?.toString().orEmpty() ==
                newEntry.optJSONObject("traffic_imports")?.toString().orEmpty()
        ) {
            "после обновления изменилась история учёта перенесённого трафика клиента ${password.take(4)}…"
        }
        val deviceId = oldEntry.optString("device_id", "")
        if (deviceId.isNotBlank()) {
            require(afterDevices.has(deviceId)) { "после обновления пропала привязка устройства клиента ${password.take(4)}…" }
        }
    }
    listOf("admin_down_bytes", "admin_up_bytes").forEach { field ->
        requireCounterNotRegressed(
            expected = before.optLong(field, 0L),
            actual = after.optLong(field, 0L),
            description = "после обновления поле $field владельца"
        )
    }
    requireTrafficHistoryNotRegressed(
        expected = before.optJSONArray("admin_traffic"),
        actual = after.optJSONArray("admin_traffic"),
        description = "после обновления история трафика владельца"
    )
}

private fun passwordShouldRemainAfterImport(entry: JSONObject, safeExpiryCutoff: Long): Boolean {
    val expiresAt = entry.optLong("expires_at", 0L)
    val purgeAfter = entry.optLong("purge_after", 0L)
    return com.wdtt.plus.shouldKeepServerClientRecord(expiresAt, purgeAfter, safeExpiryCutoff)
}

private fun validateImportedDevice(
    deviceId: String,
    expected: JSONObject,
    actual: JSONObject,
    allowIpReassignment: Boolean
) {
    val immutableStringFields = listOf(
        "device_id",
        "priv_key",
        "pub_key"
    )
    immutableStringFields.forEach { field ->
        require(expected.optString(field, "") == actual.optString(field, "")) {
            "после импорта изменилось поле $field у устройства ${deviceId.take(8)}…"
        }
    }
    if (!allowIpReassignment) {
        require(expected.optString("ip", "") == actual.optString("ip", "")) {
            "после импорта изменился внутренний IP устройства ${deviceId.take(8)}…"
        }
    }

    val expectedLastSeen = expected.optLong("last_seen_at", 0L)
    val actualLastSeen = actual.optLong("last_seen_at", 0L)
    requireCounterNotRegressed(
        expected = expectedLastSeen,
        actual = actualLastSeen,
        description = "после импорта last_seen_at устройства ${deviceId.take(8)}…"
    )

    // После запуска импортированное устройство может сразу переподключиться
    // и штатно освежить эти сведения. Без нового last_seen они должны
    // совпадать с резервной копией точно.
    if (actualLastSeen == expectedLastSeen) {
        val observedStringFields = listOf(
            "name",
            "manufacturer",
            "brand",
            "model",
            "android_version",
            "abi",
            "app_version",
            "locale",
            "country",
            "time_zone",
            "remote_ip"
        )
        observedStringFields.forEach { field ->
            require(expected.optString(field, "") == actual.optString(field, "")) {
                "после импорта изменилось поле $field у устройства ${deviceId.take(8)}…"
            }
        }
        require(expected.optInt("sdk", 0) == actual.optInt("sdk", 0)) {
            "после импорта изменилось поле sdk у устройства ${deviceId.take(8)}…"
        }
    }
}

internal fun validateImportedServerState(
    sourceJson: String,
    beforeJson: String?,
    afterJson: String,
    replace: Boolean
) {
    val source = JSONObject(sourceJson)
    val after = JSONObject(afterJson)
    validatePasswordsDbStructure(source)
    validatePasswordsDbStructure(after)
    if (!replace && beforeJson != null) {
        validatePreservedServerState(beforeJson, afterJson)
    }

    val sourcePasswords = source.optJSONObject("passwords") ?: JSONObject()
    val beforePasswords = beforeJson?.let { JSONObject(it).optJSONObject("passwords") } ?: JSONObject()
    val afterPasswords = after.optJSONObject("passwords") ?: JSONObject()
    val sourceDevices = source.optJSONObject("devices") ?: JSONObject()
    val afterDevices = after.optJSONObject("devices") ?: JSONObject()
    val safeExpiryCutoff = System.currentTimeMillis() / 1000L + 300L

    sourcePasswords.keys().forEach { password ->
        if (!replace && beforePasswords.has(password)) return@forEach
        val expected = sourcePasswords.optJSONObject(password) ?: return@forEach
        if (!passwordShouldRemainAfterImport(expected, safeExpiryCutoff)) return@forEach
        val actual = afterPasswords.optJSONObject(password)
            ?: throw IllegalStateException("после импорта не найден клиент ${password.take(4)}…")
        requireDeviceBindingNotRegressed(
            expectedDeviceId = expected.optString("device_id", ""),
            actualDeviceId = actual.optString("device_id", ""),
            actualDevices = afterDevices,
            description = "после импорта привязка клиента ${password.take(4)}…"
        )
        listOf("label", "vk_hash").forEach { field ->
            require(expected.optString(field, "") == actual.optString(field, "")) {
                "после импорта изменилось поле $field у клиента ${password.take(4)}…"
            }
        }
        listOf("expires_at", "purge_after").forEach { field ->
            require(expected.optLong(field, 0L) == actual.optLong(field, 0L)) {
                "после импорта изменилось поле $field у клиента ${password.take(4)}…"
            }
        }
        listOf("down_bytes", "up_bytes").forEach { field ->
            requireCounterNotRegressed(
                expected = expected.optLong(field, 0L),
                actual = actual.optLong(field, 0L),
                description = "после импорта поле $field у клиента ${password.take(4)}…"
            )
        }
        require(expected.optBoolean("is_deactivated", false) == actual.optBoolean("is_deactivated", false)) {
            "после импорта изменился статус клиента ${password.take(4)}…"
        }
        requireTrafficHistoryNotRegressed(
            expected = expected.optJSONArray("traffic"),
            actual = actual.optJSONArray("traffic"),
            description = "после импорта история traffic у клиента ${password.take(4)}…"
        )
        requireBindHistoryNotRegressed(
            expected = expected.optJSONArray("bind_history"),
            actual = actual.optJSONArray("bind_history"),
            description = "после импорта история bind_history у клиента ${password.take(4)}…"
        )
        require(
            expected.optJSONObject("traffic_imports")?.toString().orEmpty() ==
                actual.optJSONObject("traffic_imports")?.toString().orEmpty()
        ) {
            "после импорта изменилась история учёта перенесённого трафика у клиента ${password.take(4)}…"
        }
        val deviceId = expected.optString("device_id", "")
        if (deviceId.isNotBlank()) {
            val expectedDevice = sourceDevices.optJSONObject(deviceId)
                ?: throw IllegalStateException("в бэкапе отсутствует устройство клиента ${password.take(4)}…")
            val actualDevice = afterDevices.optJSONObject(deviceId)
                ?: throw IllegalStateException("после импорта отсутствует привязанное устройство клиента ${password.take(4)}…")
            validateImportedDevice(
                deviceId = deviceId,
                expected = expectedDevice,
                actual = actualDevice,
                allowIpReassignment = !replace
            )
        }
    }

    if (replace) {
        listOf("admin_down_bytes", "admin_up_bytes").forEach { field ->
            requireCounterNotRegressed(
                expected = source.optLong(field, 0L),
                actual = after.optLong(field, 0L),
                description = "после импорта поле $field владельца"
            )
        }
        requireTrafficHistoryNotRegressed(
            expected = source.optJSONArray("admin_traffic"),
            actual = after.optJSONArray("admin_traffic"),
            description = "после импорта история трафика владельца"
        )
        require(source.optInt("max_passwords", 50) == after.optInt("max_passwords", 50)) {
            "после импорта изменился лимит клиентов"
        }

        val expectedProfile = source.optJSONObject("admin_profile")?.let { JSONObject(it.toString()) }
        val actualProfile = after.optJSONObject("admin_profile")
        if (expectedProfile != null) {
            val targetPorts = after.optString("default_ports", "56000,56001,9000")
            expectedProfile.put("ports", targetPorts)
            expectedProfile.put("listen_port", targetPorts.substringAfterLast(",").toInt())
            listOf(
                "vk_hashes",
                "secondary_vk_hash",
                "profile_name",
                "protocol",
                "sni",
                "vpn_dns_selection",
                "vpn_dns_custom",
                "ports"
            ).forEach { field ->
                require(expectedProfile.optString(field, "") == actualProfile?.optString(field, "").orEmpty()) {
                    "после импорта изменилось поле $field профиля владельца"
                }
            }
            listOf("workers_per_hash", "listen_port").forEach { field ->
                require(expectedProfile.optInt(field, 0) == actualProfile?.optInt(field, 0)) {
                    "после импорта изменилось поле $field профиля владельца"
                }
            }
            require(expectedProfile.optBoolean("no_dns", false) == actualProfile?.optBoolean("no_dns", false)) {
                "после импорта изменилось поле no_dns профиля владельца"
            }
            require(expectedProfile.optLong("updated_at", 0L) == actualProfile?.optLong("updated_at", 0L)) {
                "после импорта изменилось время профиля владельца"
            }
            requireStringArrayContainsAll(
                expected = expectedProfile.optJSONArray("device_ids"),
                actual = actualProfile?.optJSONArray("device_ids"),
                description = "после импорта список устройств владельца"
            )
        }

        val purgeableDeviceIds = sourcePasswords.keys()
            .asSequence()
            .mapNotNull { sourcePasswords.optJSONObject(it) }
            .filterNot { passwordShouldRemainAfterImport(it, safeExpiryCutoff) }
            .mapNotNull { it.optString("device_id", "").takeIf(String::isNotBlank) }
            .toSet()
        val retainedDeviceIds = sourcePasswords.keys()
            .asSequence()
            .mapNotNull { sourcePasswords.optJSONObject(it) }
            .filter { passwordShouldRemainAfterImport(it, safeExpiryCutoff) }
            .mapNotNull { it.optString("device_id", "").takeIf(String::isNotBlank) }
            .toMutableSet()
        expectedProfile?.optJSONArray("device_ids")?.let { ids ->
            for (index in 0 until ids.length()) {
                ids.optString(index).takeIf(String::isNotBlank)?.let(retainedDeviceIds::add)
            }
        }
        sourceDevices.keys().forEach { deviceId ->
            if (deviceId in purgeableDeviceIds && deviceId !in retainedDeviceIds) return@forEach
            val expectedDevice = sourceDevices.optJSONObject(deviceId) ?: return@forEach
            val actualDevice = afterDevices.optJSONObject(deviceId)
                ?: throw IllegalStateException("после импорта отсутствует устройство ${deviceId.take(8)}…")
            validateImportedDevice(deviceId, expectedDevice, actualDevice, allowIpReassignment = false)
        }
    }
}

private suspend fun performDeploy(
	context: Context,
	host: String, user: String, pass: String, privateKey: String, keyPassphrase: String,
	allowPasswordAuthentication: Boolean, port: Int,
	mainPass: String, adminId: String, botToken: String,
	dtlsPort: Int, wgPort: Int, localPort: Int, dns1: String, dns2: String,
	mode: DeployMode,
	importPlan: ServerImportPlan?,
    disableBot: Boolean = false,
	onProgress: (Float, String) -> Unit
): Boolean = withContext(Dispatchers.IO) {
    var session: Session? = null
    var sshClient: SSHClient? = null
    var rollbackPrepared = false
    var preparationStarted = false
    val updateAttemptId = java.util.UUID.randomUUID().toString()
    var installationVerified = false
    var operationStarted = false
    var operationSettled = false
    var preservedDbJson: String? = null
    var preImportDbJson: String? = null
    var stagedDatabaseFile: File? = null
    var expectedDatabaseJson: String? = null
    var remoteStagingDirectory: String? = null
    try {
        require(!disableBot || importPlan == null) { "Отключите бота обновлением с сохранением без одновременного импорта резервной копии." }
        onProgress(0.02f, "Подключение...")
	        session = createCriticalSshSession(
	            host,
	            user,
	            SshCredentials(pass, privateKey, keyPassphrase, allowPasswordAuthentication),
	            port
	        )
        DeployManager.activeSession = session
        val ssh = SSHClient(session, pass)
        sshClient = ssh

        onProgress(0.03f, "Проверяю root-права...")
        verifyRootAccess(ssh)
        onProgress(0.04f, "Проверяю владельца установки...")
        val ownership = deploymentOwnership(ssh)
        assertDeploymentMayBeUpdated(ownership, mode)
        if (ownership == DeploymentOwnership.LegacyAndroidDeploy && importPlan != null) {
            throw IllegalStateException(
                "старая Android-установка без метки допускает только обновление с сохранением без импорта. " +
                    "После успешного обновления можно повторить импорт."
            )
        }
        if (ownership == DeploymentOwnership.AndroidDeploy) {
            onProgress(0.045f, "Создаю постоянную копию перед деплоем...")
            createPersistentSafetyBackup(
                request = DeployRequest(
                    host = host,
                    user = user,
                    pass = pass,
                    privateKey = privateKey,
                    keyPassphrase = keyPassphrase,
                    allowPasswordAuthentication = allowPasswordAuthentication,
                    sshPort = port,
                    mainPass = mainPass,
                    adminId = adminId,
                    botToken = botToken,
                    dtlsPort = dtlsPort,
                    wgPort = wgPort,
                    localPort = localPort,
                    dns1 = dns1,
                    dns2 = dns2
                ),
                reason = "pre_deploy"
            )
        }

        onProgress(0.05f, "Подготовка файлов...")
        val desiredDns = normalizedDeployDns(
            first = dns1.ifBlank { "1.1.1.1" },
            second = dns2
        )

        val scriptFile = File(context.cacheDir, "deploy.sh")
        val serverFile = File(context.cacheDir, "server")
        try {
            context.assets.open("deploy.sh").use { inp -> FileOutputStream(scriptFile).use { out -> inp.copyTo(out) } }
            context.assets.open("server").use { inp -> FileOutputStream(serverFile).use { out -> inp.copyTo(out) } }
        } catch (e: Exception) {
            DeployManager.writeError("Assets extraction failed: ${e.message}")
            DeployManager.failDeploy("файлы deploy.sh/server не найдены внутри APK. Переустановите свежий APK.")
            return@withContext false
        }
        if (isUnsafeLegacyServerAsset(serverFile)) {
            scriptFile.delete()
            serverFile.delete()
            DeployManager.writeError("Unsafe legacy server asset: найдено wg0 или /etc/wireguard. Нужна пересборка server под wdtt0 и /etc/wdtt.")
            DeployManager.failDeploy("server asset выглядит устаревшим. Соберите APK заново.")
            return@withContext false
        }
        val expectedServerSha256 = sha256File(serverFile)
        // Upload the large immutable files while the old VPN still runs.
        onProgress(0.05f, "Загружаю и проверяю файлы без остановки VPN...")
        val staging = ssh.createPrivateStagingDirectory()
        remoteStagingDirectory = staging
        ssh.upload(scriptFile, "$staging/deploy.sh", permissions = 0b110000000)
        ssh.upload(serverFile, "$staging/server", permissions = 0b111000000)
        val remoteHash = ssh.execChecked(rootCommand("sha256sum ${shellQuote("$staging/server")} | cut -d ' ' -f1"), timeout = 30_000L).trim()
        check(remoteHash == expectedServerSha256) { "Загруженный файл сервера не прошёл проверку; VPN не остановлен." }
        ssh.armOperation(context, staging, updateAttemptId)
        operationStarted = true
        scriptFile.delete()
        serverFile.delete()
        var currentDbJsonForDeploy: String? = null
        if (mode == DeployMode.FreshInstall) {
            preparationStarted = true
            prepareServerUpdateRollback(ssh, updateAttemptId, allowFresh = true)
            rollbackPrepared = true
        }
		if (
			mode == DeployMode.PreserveData ||
			importPlan != null ||
			(mode == DeployMode.ResetAll && ownership in setOf(
                DeploymentOwnership.AndroidDeploy,
                DeploymentOwnership.PreservedAndroidData,
                DeploymentOwnership.IncompleteAndroidDeploy,
            ))
		) {
			onProgress(0.055f, "Проверка сохранённых данных...")
            var currentDbJson = readRemotePasswordsJson(ssh)?.also {
				if (ownership == DeploymentOwnership.IncompleteAndroidDeploy) {
					validatePasswordsDbStructure(JSONObject(it))
				} else {
					validatePasswordsDbForPreserving(JSONObject(it), mainPass)
				}
			}
            if (mode == DeployMode.PreserveData && currentDbJson == null) {
                throw IllegalStateException(
                    "обновление с сохранением остановлено: на сервере нет passwords.json; " +
                        "создание пустой базы вместо неизвестного состояния запрещено"
                )
            }
            preparationStarted = true
            prepareServerUpdateRollback(ssh, updateAttemptId, allowIncomplete = ownership == DeploymentOwnership.IncompleteAndroidDeploy)
            rollbackPrepared = true
            // The first read was preflight only. The daemon has now flushed and stopped:
            // use this stable database, including its latest devices and traffic counters.
            currentDbJson = readRemotePasswordsJson(ssh)?.also {
                if (ownership == DeploymentOwnership.IncompleteAndroidDeploy) validatePasswordsDbStructure(JSONObject(it))
                else validatePasswordsDbForPreserving(JSONObject(it), mainPass)
            }
            if (mode == DeployMode.PreserveData && currentDbJson == null) {
                throw IllegalStateException("После подготовки копии база сервера не найдена; обновление остановлено")
            }
            currentDbJsonForDeploy = currentDbJson
            if (mode == DeployMode.PreserveData) {
                if (importPlan == null) preservedDbJson = currentDbJson
                if (importPlan?.mode == ServerImportMode.Merge) preImportDbJson = currentDbJson
            }
            if (ownership == DeploymentOwnership.PreservedAndroidData) {
                markPreservedAndroidData(ssh)
            }
        }

        if (importPlan == null) {
            val preparedDatabase = prepareDeployDatabaseJson(
                currentJson = if (mode == DeployMode.PreserveData) currentDbJsonForDeploy else null,
                mainPassword = mainPass,
                adminId = adminId,
                botToken = botToken,
                dns = desiredDns,
                ports = "$dtlsPort,$wgPort,$localPort",
                disableBot = disableBot
            )
            expectedDatabaseJson = preparedDatabase
            stagedDatabaseFile = File.createTempFile("wdtt-passwords-", ".json", context.cacheDir).apply {
                setReadable(false, false)
                setWritable(false, false)
                setExecutable(false, false)
                setReadable(true, true)
                setWritable(true, true)
                writeText(preparedDatabase, Charsets.UTF_8)
            }
        }

        onProgress(0.06f, "Передаю согласованные настройки...")
        stagedDatabaseFile?.let { ssh.upload(it, "$staging/passwords.json", permissions = 0b110000000) }

		onProgress(0.08f, "Установка...")
		if (mode == DeployMode.ResetAll) {
			onProgress(0.075f, "Сброс старых данных...")
			val resetOwnership = deploymentOwnership(ssh)
			require(resetOwnership == ownership) {
				"состояние установки изменилось после проверки; сброс остановлен"
			}
			assertDeploymentMayBeUpdated(resetOwnership, DeployMode.ResetAll)
			ssh.execChecked(
				rootCommand(
                    serverUpdateApplyGuardScript(
					"wdtt_stop_service; " +
						"wdtt_cleanup_network; wdtt_mount_safety; " +
						"rm -rf --one-file-system /etc/wdtt; " +
						"rm -f /etc/systemd/system/wdtt.service /usr/local/bin/wdtt-server; " +
						"systemctl daemon-reload",
                    updateAttemptId)
				),
				timeout = 30000L
			)
		}
        if (importPlan != null) {
            onProgress(0.085f, "Импорт состояния сервера...")
            applyServerImport(
                context = context,
                ssh = ssh,
                request = DeployRequest(
                    host = host,
                    user = user,
	                    pass = pass,
	                    privateKey = privateKey,
	                    keyPassphrase = keyPassphrase,
	                    allowPasswordAuthentication = allowPasswordAuthentication,
	                    sshPort = port,
                    mainPass = mainPass,
                    adminId = adminId,
                    botToken = botToken,
                    dtlsPort = dtlsPort,
                    wgPort = wgPort,
                    localPort = localPort,
                    dns1 = dns1,
                    dns2 = dns2
                ),
                backup = importPlan.backup,
                mode = importPlan.mode,
                restartService = false,
                updateAttemptId = updateAttemptId,
            )
        }
        val savedPorts = listOf(dtlsPort.toString(), wgPort.toString(), localPort.toString())
        val installCommand =
                // The rollback journal records the service state before stopping it.
                "env WDTT_START_SERVICE=\"\$(if [ ! -f \"\$BACKUP/had_service\" ] || [ -f \"\$BACKUP/was_active\" ]; then echo 1; else echo 0; fi)\" " +
                    "WDTT_DTLS_PORT=${savedPorts[0]} WDTT_WG_PORT=${savedPorts[1]} WDTT_SSH_PORT=$port " +
                    "WDTT_INSTALL_MODE=${when (mode) {
                        DeployMode.FreshInstall -> "fresh"
                        DeployMode.PreserveData -> "preserve"
                        DeployMode.ResetAll -> "reset"
                    }} " +
                    "WDTT_PRESERVE_DATA=${if (mode == DeployMode.PreserveData) 1 else 0} " +
                    "WDTT_APPLY_INSTALL_SETTINGS=1 " +
                    (if (mode == DeployMode.PreserveData && ownership != DeploymentOwnership.PreservedAndroidData) "WDTT_SERVICE_BASELINE=\"\$BACKUP/wdtt.service\" " else "") +
                    "WDTT_STAGED_SERVER=${shellQuote("$staging/server")} " +
                    "${if (stagedDatabaseFile != null) "WDTT_STAGED_DB=${shellQuote("$staging/passwords.json")} " else ""}" +
                    "bash ${shellQuote("$staging/deploy.sh")}"
		val output = ssh.execChecked(
			rootCommand(if (rollbackPrepared) serverUpdateApplyGuardScript(installCommand, updateAttemptId) else serverUpdateShellContext() + "\nwdtt_lock\nwdtt_no_manual_owner\n[ ! -e \"${'$'}BACKUP\" ] && [ ! -L \"${'$'}BACKUP\" ] || exit 2\n" + installCommand),
			timeout = CMD_TIMEOUT
        )

        if (markerValue(output, "WDTT_INSTALL_RESULT") == "success") {
			val verifyOutput = ssh.exec(
				rootCommand(
					"sleep 2; printf 'BINARY=%s\\n' \"$([ -x /usr/local/bin/wdtt-server ] && echo 1 || echo 0)\"; " +
					"printf 'CONFIG=%s\\n' \"$([ -d /etc/wdtt ] && echo 1 || echo 0)\"; " +
					"printf 'SERVICE=%s\\n' \"$(systemctl is-active wdtt 2>/dev/null || true)\"; " +
					"printf 'ADMIN_SOCKET=%s\\n' \"$([ -S /run/wdtt/admin.sock ] && echo 1 || echo 0)\"; " +
					"printf 'SERVER_SHA256=%s\\n' \"$(sha256sum /usr/local/bin/wdtt-server 2>/dev/null | awk '{print ${'$'}1}')\"; " +
					"printf 'SERVER_VERSION=%s\\n' \"$(/usr/local/bin/wdtt-server --version 2>/dev/null | head -n 1)\""
				),
                timeout = 20000L
            )
            val binaryOk = Regex("^BINARY=1$", RegexOption.MULTILINE).containsMatchIn(verifyOutput)
			val configOk = Regex("^CONFIG=1$", RegexOption.MULTILINE).containsMatchIn(verifyOutput)
			val serviceActive = Regex("^SERVICE=active$", RegexOption.MULTILINE).containsMatchIn(verifyOutput)
			val adminSocketOk = Regex("^ADMIN_SOCKET=1$", RegexOption.MULTILINE).containsMatchIn(verifyOutput)
			val installedSha256 = Regex("^SERVER_SHA256=([0-9a-fA-F]{64})$", RegexOption.MULTILINE)
				.find(verifyOutput)?.groupValues?.getOrNull(1)?.lowercase()
			val installedServerVersion = Regex("^SERVER_VERSION=([0-9][0-9A-Za-z._-]*)$", RegexOption.MULTILINE)
				.find(verifyOutput)?.groupValues?.getOrNull(1).orEmpty()
            val keptStopped = mode == DeployMode.PreserveData &&
                markerValue(output, "WDTT_INSTALL_SERVICE") == "inactive"
            val serviceOk = if (keptStopped) !serviceActive else serviceActive && adminSocketOk
			val binaryCurrent = installedSha256 == expectedServerSha256
			if (!binaryOk || !configOk || !serviceOk || !binaryCurrent || installedServerVersion.isBlank()) {
				DeployManager.writeError("Deploy verify failed: ${verifyOutput.take(500)}")
				val missing = buildList {
					if (!binaryOk) add("бинарник")
					if (!configOk) add("конфиг /etc/wdtt")
					if (!serviceOk) add("состояние службы wdtt и admin-сокета")
					if (!binaryCurrent) add("актуальная версия бинарника")
					if (installedServerVersion.isBlank()) add("версия серверной части")
				}.joinToString(", ")
				throw IllegalStateException("скрипт завершился, но проверка не прошла: $missing")
			}
			val updatedDbJson = readRemotePasswordsJson(ssh)
				?: throw IllegalStateException("после обновления не найдена база passwords.json")
			validatePasswordsDbStructure(JSONObject(updatedDbJson))
			expectedDatabaseJson?.let { validateAppliedDeployInstallSettings(it, updatedDbJson) }
			preservedDbJson?.let { validatePreservedServerState(it, updatedDbJson) }
			importPlan?.let { plan ->
				validateImportedServerState(
					sourceJson = plan.backup.passwordsJson,
					beforeJson = if (plan.mode == ServerImportMode.Merge) preImportDbJson else null,
					afterJson = updatedDbJson,
					replace = plan.mode == ServerImportMode.Replace
				)
			}
            installationVerified = true
			if (rollbackPrepared) {
                // Data, binary identity and service have been verified. Cleanup failure
                // is not installation failure and must not revert a working new server.
                rollbackPrepared = false
                runCatching { cleanupServerUpdateRollback(ssh, updateAttemptId, allowStopped = keptStopped) }
                    .onFailure {
                        DeployManager.writeError("Обновление проверено; очистка страховочной копии не завершена: ${it.message}")
                        TunnelManager.addDeployMessageLog("Сервер обновлён. Очистка страховочной копии не завершена; подробности — в журнале ошибок.", warning = true)
                    }
			}
			DeployManager.installedServerVersion.value = installedServerVersion
            ssh.finishOperation()
            operationSettled = true
            return@withContext true
        } else if (output.contains("error:")) {
            DeployManager.writeError("Deploy script output contains error")
            throw IllegalStateException("скрипт установки вернул ошибку; подробности сохранены в errors.log")
        } else {
            DeployManager.writeError("Deploy unclear output: ${output.take(500)}")
            throw IllegalStateException("не удалось подтвердить установку: нет итогового подтверждения скрипта")
        }

	} catch (e: Exception) {
        if ((preparationStarted || operationStarted) && !installationVerified) {
            runCatching {
                recoverServerUpdateAfterFailure(session, updateAttemptId, DeployRequest(
                    host = host, user = user, pass = pass, privateKey = privateKey, keyPassphrase = keyPassphrase,
                    allowPasswordAuthentication = allowPasswordAuthentication, sshPort = port,
                    mainPass = mainPass, adminId = adminId, botToken = botToken,
                    dtlsPort = dtlsPort, wgPort = wgPort, localPort = localPort, dns1 = dns1, dns2 = dns2,
                ))
            }
				.onSuccess { operationSettled = it }
				.onFailure { rollbackError -> DeployManager.writeError("Update rollback failed: ${rollbackError.message}") }
			rollbackPrepared = false
		}
		DeployManager.writeError("Deploy critical: ${e.message}\n${e.stackTraceToString().take(500)}")
        DeployManager.failDeploy(friendlyDeployError(e, "установка сервера"))
        return@withContext false
    } finally {
        stagedDatabaseFile?.delete()
        runCatching {
            remoteStagingDirectory?.takeIf { !operationStarted || operationSettled }?.let { staging -> sshClient?.exec(
                rootCommand("rm -f -- ${shellQuote("$staging/deploy.sh")} ${shellQuote("$staging/server")} ${shellQuote("$staging/passwords.json")} ${shellQuote("$staging/server-operation")} ${shellQuote("$staging/recovery.sh")}; rmdir -- ${shellQuote(staging)}"),
                timeout = 10_000L
            ) }
        }
        try { session?.disconnect() } catch (_: Exception) {}
        DeployManager.activeSession = null
    }
}


// ==================== Uninstall ====================

private suspend fun performUninstall(
    context: Context,
    host: String, user: String, credentials: SshCredentials, port: Int,
    mode: ServerUninstallMode,
    onProgress: (Float, String) -> Unit
) = withContext(Dispatchers.IO) {
    var session: Session? = null
    try {
        val script = context.assets.open("server-uninstall.sh").bufferedReader().use { it.readText() }
        onProgress(0.05f, "Подключение...")
        session = createCriticalSshSession(host, user, credentials, port)
        DeployManager.activeSession = session
        val ssh = SSHClient(session, credentials.password)
        onProgress(0.08f, "Проверяю root-права...")
        verifyRootAccess(ssh)
        val output = ssh.execChecked(
            rootCommand(serverUninstallScript(mode, script)),
            timeout = SERVER_UPDATE_PREPARE_TIMEOUT_MS,
        )
        val outcome = parseServerUninstallOutcome(output)
        onProgress(1.0f, if (outcome.message == "success") "Готово!" else "Сервер удалён, проверьте оставшиеся объекты")
        DeployManager.stopDeploy(outcome.message)
    } catch (e: Exception) {
        DeployManager.writeError("Uninstall error: ${e.message}")
        DeployManager.stopDeploy("Ошибка: ${friendlyDeployError(e, "удаление сервера")}")
    } finally {
        try { session?.disconnect() } catch (_: Exception) {}
        DeployManager.activeSession = null
    }
}

// ==================== Dialogs ====================

@Composable
private fun ServerBackupExportPasswordDialog(
    backup: ServerBackup,
    onDismiss: () -> Unit,
    onReady: (String) -> Unit,
    onError: (String) -> Unit
) {
    val scope = rememberCoroutineScope()
    var password by remember { mutableStateOf("") }
    var repeatPassword by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val validationError = when {
        password.isNotEmpty() && password.length < 8 -> "Минимум 8 символов."
        repeatPassword.isNotEmpty() && password != repeatPassword -> "Пароли не совпадают."
        else -> null
    }

    BoundedAlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = {
            DialogTitleWithClose(
                title = "Защитить бэкап",
                onDismiss = onDismiss,
                enabled = !busy,
                color = MaterialTheme.colorScheme.primary
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(
                    "В файле будут главный и клиентские пароли${if (backup.hasWgKeys) ", приватные WireGuard-ключи" else ""}. Задайте отдельный пароль и храните его отдельно от бэкапа.",
                    style = MaterialTheme.typography.bodyMedium
                )
                OutlinedTextField(
                    value = password,
                    onValueChange = { password = it.take(256); error = null },
                    label = { Text("Пароль файла") },
                    visualTransformation = PasswordVisualTransformation(),
                    singleLine = true,
                    enabled = !busy,
                    modifier = Modifier.fillMaxWidth()
                )
                OutlinedTextField(
                    value = repeatPassword,
                    onValueChange = { repeatPassword = it.take(256); error = null },
                    label = { Text("Повторите пароль") },
                    visualTransformation = PasswordVisualTransformation(),
                    singleLine = true,
                    enabled = !busy,
                    modifier = Modifier.fillMaxWidth()
                )
                (error ?: validationError)?.let {
                    Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                }
                if (busy) Text("Шифрую и проверяю бэкап...", style = MaterialTheme.typography.bodySmall)
            }
        },
        confirmButton = {
            Button(
                enabled = !busy && password.length >= 8 && password == repeatPassword,
                onClick = {
                    busy = true
                    error = null
                    val chars = password.toCharArray()
                    scope.launch {
                        runCatching {
                            withContext(Dispatchers.Default) {
                                WdttTransferCodec.encryptServerBackup(backupToJson(backup), chars)
                            }
                        }.onSuccess { document ->
                            password = ""
                            repeatPassword = ""
                            onReady(document)
                        }.onFailure {
                            val message = it.message ?: "Не удалось зашифровать бэкап."
                            error = message
                            onError(message)
                        }
                        chars.fill('\u0000')
                        busy = false
                    }
                }
            ) { Text("Продолжить") }
        }
    )
}

@Composable
private fun ServerBackupImportPasswordDialog(
    document: String,
    onDismiss: () -> Unit,
    onImported: (ServerBackup) -> Unit
) {
    val scope = rememberCoroutineScope()
    var password by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }

    BoundedAlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = {
            DialogTitleWithClose(
                title = "Пароль бэкапа",
                onDismiss = onDismiss,
                enabled = !busy,
                color = MaterialTheme.colorScheme.primary
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Введите пароль, заданный при экспорте. Проверка не изменяет сервер.")
                OutlinedTextField(
                    value = password,
                    onValueChange = { password = it.take(256); error = null },
                    label = { Text("Пароль файла") },
                    visualTransformation = PasswordVisualTransformation(),
                    singleLine = true,
                    enabled = !busy,
                    modifier = Modifier.fillMaxWidth()
                )
                error?.let {
                    Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                }
                if (busy) Text("Расшифровываю и проверяю данные...", style = MaterialTheme.typography.bodySmall)
            }
        },
        confirmButton = {
            Button(
                enabled = !busy && password.isNotEmpty(),
                onClick = {
                    busy = true
                    error = null
                    val chars = password.toCharArray()
                    scope.launch {
                        runCatching {
                            withContext(Dispatchers.Default) {
                                parseBackupFile(WdttTransferCodec.decryptServerBackup(document, chars))
                                    .copy(passwordProtected = true)
                            }
                        }.onSuccess { backup ->
                            password = ""
                            onImported(backup)
                        }.onFailure {
                            error = it.message ?: "Не удалось открыть бэкап."
                        }
                        chars.fill('\u0000')
                        busy = false
                    }
                }
            ) { Text("Проверить") }
        }
    )
}

@Composable
private fun rememberServerActionNetworkAvailable(): Boolean {
    val context = LocalContext.current.applicationContext
    var available by remember(context) { mutableStateOf(false) }
    DisposableEffect(context) {
        val connectivity = context.getSystemService(ConnectivityManager::class.java)
        val mainHandler = Handler(Looper.getMainLooper())
        if (connectivity == null) {
            available = false
            onDispose { }
        } else {
            val matchingNetworks = mutableSetOf<Network>()
            fun update(network: Network, present: Boolean) {
                mainHandler.post {
                    if (present) matchingNetworks += network else matchingNetworks -= network
                    available = matchingNetworks.isNotEmpty()
                }
            }
            val callback = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) = update(network, present = true)
                override fun onLost(network: Network) = update(network, present = false)
                override fun onCapabilitiesChanged(
                    network: Network,
                    networkCapabilities: NetworkCapabilities
                ) = update(network, present = true)
            }
            val registered = runCatching {
                connectivity.registerNetworkCallback(
                    NetworkRequest.Builder()
                        .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                        .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                        .build(),
                    callback
                )
            }.isSuccess
            if (!registered) available = false
            onDispose {
                if (registered) runCatching { connectivity.unregisterNetworkCallback(callback) }
            }
        }
    }
    return available
}

@Composable
private fun DangerousServerHoldButton(
    actionLabel: String,
    enabled: Boolean,
    modifier: Modifier = Modifier,
    guardKey: Any? = Unit,
    buttonWidthFraction: Float = 0.82f,
    actionLabelMaxLines: Int = 1,
    onConfirmed: () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val pressed by interactionSource.collectIsPressedAsState()
    val lifecycleOwner = LocalLifecycleOwner.current
    val view = LocalView.current
    val networkAvailable = rememberServerActionNetworkAvailable()
    var lifecycleResumed by remember(lifecycleOwner) {
        mutableStateOf(lifecycleOwner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED))
    }
    var windowFocused by remember(view) { mutableStateOf(view.hasWindowFocus()) }
    var holdState by remember(guardKey) { mutableStateOf(DangerousServerHoldState()) }
    var remainingMs by remember(guardKey) { mutableLongStateOf(DANGEROUS_SERVER_HOLD_MS) }
    val currentOnConfirmed by rememberUpdatedState(onConfirmed)

    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, _ ->
            lifecycleResumed = lifecycleOwner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }
    DisposableEffect(view) {
        val listener = ViewTreeObserver.OnWindowFocusChangeListener { hasFocus ->
            windowFocused = hasFocus
        }
        view.viewTreeObserver.addOnWindowFocusChangeListener(listener)
        onDispose {
            val observer = view.viewTreeObserver
            if (observer.isAlive) observer.removeOnWindowFocusChangeListener(listener)
        }
    }

    val safetyReady = enabled && networkAvailable && lifecycleResumed && windowFocused
    LaunchedEffect(pressed, safetyReady, guardKey) {
        if (!pressed || !safetyReady) {
            holdState = DangerousServerHoldState()
            remainingMs = DANGEROUS_SERVER_HOLD_MS
            return@LaunchedEffect
        }
        while (true) {
            val update = advanceDangerousServerHold(
                current = holdState,
                pressed = true,
                safetyReady = safetyReady,
                nowElapsedMs = SystemClock.elapsedRealtime()
            )
            holdState = update.state
            remainingMs = update.remainingMs
            if (update.confirmed) {
                currentOnConfirmed()
                return@LaunchedEffect
            }
            kotlinx.coroutines.delay(25L)
        }
    }

    val secondsRemaining = ((remainingMs + 999L) / 1_000L).coerceAtLeast(1L)
    val progress = if (holdState.completedForCurrentPress) {
        1f
    } else {
        ((DANGEROUS_SERVER_HOLD_MS - remainingMs).toFloat() / DANGEROUS_SERVER_HOLD_MS)
            .coerceIn(0f, 1f)
    }
    val statusText = when {
        !networkAvailable -> "Нет подключения к сети"
        holdState.completedForCurrentPress -> "Подтверждение принято"
        pressed -> "Осталось $secondsRemaining с · отпустите, чтобы отменить"
        else -> "Удерживайте кнопку 3 секунды"
    }

    Column(
        modifier = modifier,
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        Text(
            text = statusText,
            modifier = Modifier.fillMaxWidth(),
            style = MaterialTheme.typography.bodySmall,
            color = if (!networkAvailable) {
                MaterialTheme.colorScheme.error
            } else {
                MaterialTheme.colorScheme.onSurfaceVariant
            },
            fontWeight = if (pressed) FontWeight.SemiBold else FontWeight.Normal,
            textAlign = TextAlign.Center,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(6.dp)
                .clip(CircleShape)
                .background(MaterialTheme.colorScheme.surfaceVariant)
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth(progress)
                    .fillMaxHeight()
                    .background(MaterialTheme.colorScheme.error)
            )
        }
        Box(
            modifier = Modifier.fillMaxWidth(),
            contentAlignment = Alignment.Center
        ) {
            Button(
                onClick = {},
                enabled = safetyReady,
                interactionSource = interactionSource,
                modifier = Modifier
                    .fillMaxWidth(buttonWidthFraction.coerceIn(0.5f, 1f))
                    .heightIn(min = 52.dp),
                shape = RoundedCornerShape(16.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = MaterialTheme.colorScheme.error,
                    contentColor = MaterialTheme.colorScheme.onError
                )
            ) {
                Text(
                    actionLabel,
                    fontWeight = FontWeight.Bold,
                    textAlign = TextAlign.Center,
                    maxLines = actionLabelMaxLines.coerceAtLeast(1),
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
    }
}

@Composable
private fun DialogTitleWithClose(
    title: String,
    onDismiss: () -> Unit,
    enabled: Boolean = true,
    color: Color = MaterialTheme.colorScheme.error
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        Text(
            text = title,
            modifier = Modifier.weight(1f),
            style = MaterialTheme.typography.titleLarge,
            fontWeight = FontWeight.Bold,
            color = color
        )
        IconButton(
            onClick = onDismiss,
            enabled = enabled,
            modifier = Modifier.size(40.dp)
        ) {
            Icon(
                imageVector = Icons.Default.Close,
                contentDescription = "Закрыть"
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ServerImportConfirmDialog(
    title: String,
    backup: ServerBackup,
    request: DeployRequest,
    mode: ServerImportMode,
    isDeploy: Boolean,
    onDismiss: () -> Unit,
    onConfirm: () -> Unit
) {
    val television = isTelevisionDevice()
    val scrollState = rememberScrollState()
    val portsSpec = "${request.dtlsPort},${request.wgPort},${request.localPort}"
    val dnsValue = listOf(request.dns1, request.dns2).filter { it.isNotBlank() }.joinToString(",")
    val modeText = if (mode == ServerImportMode.Replace) "Заменить базу сервера бэкапом" else "Добавить отсутствующих клиентов и устройства"
    val mainPasswordText = when {
        request.mainPass.isNotBlank() -> "из текущих секретов деплоя"
        mode == ServerImportMode.Replace && backup.mainPassword.isNotBlank() -> "из бэкапа"
        else -> "оставить текущий на сервере"
    }
    val adminText = when {
        request.adminId.isNotBlank() || request.botToken.isNotBlank() -> "поля деплоя заменят значения из бэкапа/сервера"
        mode == ServerImportMode.Replace -> "из бэкапа"
        else -> "оставить текущие на сервере"
    }
    val wgText = when {
        mode == ServerImportMode.Replace && backup.hasWgKeys -> "заменить WG-ключи из бэкапа"
        mode == ServerImportMode.Replace -> "не менять ключи целевого сервера; если их нет, сервер создаст новые"
        backup.hasWgKeys -> "не трогать ключи целевого сервера; WG-ключи из бэкапа в режиме «Добавить» не применяются"
        else -> "не трогать WG-ключи текущего сервера"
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
                    modifier = Modifier
                        .padding(24.dp)
                        .fillMaxWidth()
                        .verticalScroll(scrollState)
                        .tvDpadScrollable(scrollState, television),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                DialogTitleWithClose(
                    title = title,
                    onDismiss = onDismiss,
                    color = MaterialTheme.colorScheme.primary
                )
                Text(
                    if (isDeploy) {
                        "Перед деплоем приложение подготовит импорт под текущие поля нового сервера. Старые IP и порты быстрых ссылок из бэкапа не будут перенесены вслепую."
                    } else {
                        "Импорт остановит wdtt.service, обновит базу и перезапустит сервис. Текущие подключения на короткое время оборвутся."
                    },
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Surface(
                    shape = RoundedCornerShape(16.dp),
                    color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f),
                    border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.25f))
                ) {
                    Column(
                        modifier = Modifier.fillMaxWidth().padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(7.dp)
                    ) {
                        ConfirmLine("Режим", modeText)
                        ConfirmLine("Бэкап", "${backup.sourceHost}, ${backup.createdAt}")
                        ConfirmLine("Данные", "${backupClientCountLabel(backup.passwordCount)}, ${backupDeviceCountLabel(backup.deviceCount)}")
                        ConfirmLine("Адрес сервера для ссылок", request.host)
                        ConfirmLine("Порты быстрых ссылок", portsSpec)
                        ConfirmLine("Главный пароль", mainPasswordText)
                        ConfirmLine("Telegram-админ/бот", adminText)
                        ConfirmLine("DNS", dnsValue.ifBlank { "из бэкапа или стандартный" })
                        ConfirmLine("WireGuard-ключи", wgText)
                    }
                }
                Text(
                    if (mode == ServerImportMode.Replace) {
                        "В режиме «Заменить» текущая база паролей и устройств на целевом сервере будет перезаписана. Используйте это для переезда на новый сервер."
                    } else {
                        "В режиме «Добавить» совпадающие клиенты и устройства не перезаписываются. Это безопаснее для уже используемого сервера."
                    },
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                if (mode == ServerImportMode.Replace) {
                    Text(
                        "Для запуска замены непрерывно удерживайте опасную кнопку 3 секунды. " +
                            "Перед изменением будет создана постоянная и транзакционная копия текущего состояния.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
                if (mode == ServerImportMode.Replace) {
                    DangerousServerHoldButton(
                        actionLabel = if (isDeploy) "Продолжить" else "Заменить",
                        enabled = true,
                        guardKey = listOf(backup.sourceHost, backup.createdAt, request.host, mode.name),
                        onConfirmed = onConfirm,
                        modifier = Modifier.fillMaxWidth()
                    )
                } else {
                    Box(
                        modifier = Modifier.fillMaxWidth(),
                        contentAlignment = Alignment.Center
                    ) {
                        Button(
                            onClick = onConfirm,
                            modifier = Modifier.fillMaxWidth(0.82f).heightIn(min = 52.dp),
                            shape = RoundedCornerShape(16.dp)
                        ) {
                            Text(
                                if (isDeploy) "Продолжить" else "Импорт",
                                fontWeight = FontWeight.Bold,
                                textAlign = TextAlign.Center
                            )
                        }
                    }
                }
                Spacer(Modifier.height(4.dp))
            }
        }
    }
}
}

@Composable
private fun ConfirmLine(label: String, value: String) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.Top
    ) {
        Text(
            label,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.weight(0.9f)
        )
        Text(
            value,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurface,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.weight(1.1f)
        )
    }
}

@Composable
private fun SshAuthenticationHelpDialog(
    additionalServer: Boolean = false,
    onDismiss: () -> Unit
) {
    val television = isTelevisionDevice()
    val scrollState = rememberScrollState()
    BoundedAppDialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = !television),
    ) {
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize().padding(8.dp),
            contentAlignment = Alignment.Center,
        ) {
            Surface(
                modifier = (if (television) {
                    Modifier.televisionDialogWidth(television)
                } else {
                    Modifier.fillMaxWidth()
                }).heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                tonalElevation = 8.dp
            ) {
                Column(
                    modifier = Modifier
                        .padding(20.dp)
                        .verticalScroll(scrollState)
                        .tvDpadScrollable(scrollState, television),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text("Вход по SSH", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
                        IconButton(
                            onClick = onDismiss,
                            modifier = Modifier.remoteIconButtonFocus(),
                        ) {
                            Icon(Icons.Default.Close, contentDescription = "Закрыть")
                        }
                    }
                    Text(
                        if (additionalServer) {
                            "Выберите, как текущий TARVIS-сервер войдёт на дополнительный VPS во время настройки WireGuard-выхода."
                        } else {
                            "Выбранный способ используется для установки, подключения без установки и всех инструментов управления этим TARVIS-сервером."
                        },
                        style = MaterialTheme.typography.bodyMedium
                    )
                    Text("• «Пароль» — обычный вход по логину и SSH-паролю.", style = MaterialTheme.typography.bodySmall)
                    Text(
                        "• «SSH-ключ» — вход по приватному ключу; соответствующий публичный ключ должен находиться на сервере в authorized_keys.",
                        style = MaterialTheme.typography.bodySmall
                    )
                    Text(
                        "В режиме ключа пароль необязателен для root или passwordless sudo. Если sudo требует пароль, укажите его в поле «Пароль sudo».",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    if (!additionalServer) {
                        Text(
                            "Главный пароль администратора требуется отдельно: SSH открывает доступ к системе, а главный пароль подтверждает владельца TARVIS.",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun SshPrivateKeyDialog(
    title: String,
    initialPrivateKey: String,
    initialPassphrase: String,
    host: String,
    user: String,
    port: Int,
    onSave: (String, String) -> Unit,
    onDismiss: () -> Unit
) {
    val context = LocalContext.current
    val focusManager = LocalFocusManager.current
    val keyboardController = LocalSoftwareKeyboardController.current
    val configuration = LocalConfiguration.current
    val scope = rememberCoroutineScope()
    var privateKey by remember(initialPrivateKey) { mutableStateOf(initialPrivateKey) }
    var passphrase by remember(initialPassphrase) { mutableStateOf(initialPassphrase) }
    var status by remember { mutableStateOf("") }
    var statusNearCheck by remember { mutableStateOf(false) }
    var checking by remember { mutableStateOf(false) }
    val keyIssue = privateKey.takeIf { it.isNotBlank() }?.let(::sshPrivateKeyIssue)
    val maxDialogHeight = (configuration.screenHeightDp * 0.86f).dp

    val fileLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) {
            scope.launch {
                runCatching { readSshPrivateKeyFromUri(context, uri) }
                    .onSuccess {
                        privateKey = it
                        statusNearCheck = false
                        status = "Приватный ключ загружен из файла."
                    }
                    .onFailure {
                        statusNearCheck = false
                        status = "Ошибка файла: ${it.message ?: "не удалось прочитать ключ"}"
                    }
            }
        }
    }

    BoundedAppDialog(properties = androidx.compose.ui.window.DialogProperties(), onDismissRequest = { if (!checking) onDismiss() }) {
        Surface(
            modifier = Modifier
                .fillMaxWidth()
                .heightIn(max = maxDialogHeight)
                .pointerInput(focusManager, keyboardController) {
                    detectTapGestures {
                        focusManager.clearFocus(force = true)
                        keyboardController?.hide()
                    }
                },
            shape = RoundedCornerShape(24.dp),
            color = MaterialTheme.colorScheme.surface,
            tonalElevation = 8.dp
        ) {
            Column(
                modifier = Modifier.padding(20.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        title,
                        style = MaterialTheme.typography.titleLarge,
                        fontWeight = FontWeight.Bold,
                        modifier = Modifier.weight(1f)
                    )
                    IconButton(onClick = onDismiss, enabled = !checking) {
                        Icon(Icons.Default.Close, contentDescription = "Закрыть")
                    }
                }
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .weight(1f, fill = false)
                        .verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Text(
                        "Вставьте весь приватный SSH-ключ целиком или выберите файл. Нужен именно приватный ключ с первой и последней строкой BEGIN/END; публичная строка вида ssh-ed25519 или ssh-rsa сюда не подходит. Соответствующий публичный ключ уже должен быть добавлен на сервер в authorized_keys.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    OutlinedTextField(
                        value = privateKey,
                        onValueChange = {
                            if (it.length <= com.wdtt.plus.MAX_SSH_PRIVATE_KEY_CHARS) {
                                privateKey = it
                                status = ""
                            }
                        },
                        label = { Text("Приватный ключ") },
                        placeholder = {
                            Text(
                                "-----BEGIN OPENSSH PRIVATE KEY-----\n...\n-----END OPENSSH PRIVATE KEY-----"
                            )
                        },
                        minLines = 5,
                        maxLines = 9,
                        isError = keyIssue != null,
                        supportingText = {
                            if (keyIssue != null) {
                                Text(keyIssue)
                            } else {
                                Text("Поддерживаются OpenSSH-ключи ed25519/rsa/ecdsa и PEM-ключи RSA/EC/PRIVATE/ENCRYPTED PRIVATE KEY.")
                            }
                        },
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp)
                    )
                    OutlinedTextField(
                        value = passphrase,
                        onValueChange = { if (it.length <= 4096) passphrase = it },
                        label = { Text("Пароль ключа — если ключ зашифрован") },
                        singleLine = true,
                        visualTransformation = PasswordVisualTransformation(),
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp)
                    )
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        OutlinedButton(
                            onClick = {
                                focusManager.clearFocus()
                                fileLauncher.launch(
                                    arrayOf("application/x-pem-file", "application/octet-stream", "text/plain", "*/*")
                                )
                            },
                            modifier = Modifier.weight(1f),
                            enabled = !checking
                        ) { Text("Выбрать файл", textAlign = TextAlign.Center) }
                        OutlinedButton(
                            onClick = {
                                focusManager.clearFocus()
                                statusNearCheck = false
                                val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                                val text = clipboard.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString().orEmpty()
                                if (text.isBlank()) {
                                    status = "В буфере обмена нет текста."
                                } else if (text.length > com.wdtt.plus.MAX_SSH_PRIVATE_KEY_CHARS) {
                                    status = "Ключ из буфера превышает 128 КБ."
                                } else {
                                    privateKey = text
                                    status = "Текст вставлен из буфера обмена."
                                }
                            },
                            modifier = Modifier.weight(1f),
                            enabled = !checking
                        ) { Text("Из буфера", textAlign = TextAlign.Center) }
                    }
                    if (status.isNotBlank() && !statusNearCheck) {
                        InlineActionMessage(status)
                    }
                    Text(
                        "При входе по ключу поле «Пароль sudo» можно оставить пустым для root или passwordless sudo. Если sudo требует пароль, оставьте его заполненным.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Text(
                        "Приватный ключ и пароль ключа сохраняются только на этом устройстве в зашифрованном хранилище Android и не входят в передачу настроек администратора.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Button(
                        onClick = {
                            focusManager.clearFocus()
                            onSave(normalizeSshPrivateKey(privateKey), passphrase)
                        },
                        modifier = Modifier.fillMaxWidth(),
                        enabled = !checking && (privateKey.isBlank() || keyIssue == null)
                    ) { Text("Сохранить", textAlign = TextAlign.Center) }
                    OutlinedButton(
                        onClick = {
                            focusManager.clearFocus()
                            checking = true
                            statusNearCheck = true
                            status = "Проверяю вход по SSH-ключу..."
                            scope.launch {
                                runCatching {
                                    withContext(Dispatchers.IO) {
                                        createSafeReadOnlySshSession(
                                            host = host,
                                            user = user,
                                            credentials = SshCredentials(
                                                privateKey = normalizeSshPrivateKey(privateKey),
                                                privateKeyPassphrase = passphrase
                                            ),
                                            port = port
                                        ).disconnect()
                                    }
                                }.onSuccess {
                                    status = "Вход по приватному ключу успешно проверен."
                                }.onFailure {
                                    status = "Ошибка проверки: ${it.message ?: "подключение отклонено"}"
                                }
                                checking = false
                            }
                        },
                        modifier = Modifier.fillMaxWidth(),
                        enabled = !checking && host.isNotBlank() && privateKey.isNotBlank() && keyIssue == null
                    ) {
                        if (checking) {
                            CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                            Spacer(Modifier.width(6.dp))
                        }
                        Text(if (checking) "Проверяю..." else "Проверить", textAlign = TextAlign.Center)
                    }
                    if (status.isNotBlank() && statusNearCheck) {
                        InlineActionMessage(status)
                    }
                    TextButton(
                        onClick = {
                            focusManager.clearFocus()
                            privateKey = ""
                            passphrase = ""
                            statusNearCheck = true
                            status = "Ключ будет удалён после сохранения."
                        },
                        modifier = Modifier.fillMaxWidth(),
                        enabled = !checking && (privateKey.isNotBlank() || initialPrivateKey.isNotBlank())
                    ) { Text("Очистить", textAlign = TextAlign.Center) }
                }
            }
        }
    }
}

private suspend fun readSshPrivateKeyFromUri(context: Context, uri: Uri): String = withContext(Dispatchers.IO) {
    val bytes = context.contentResolver.openInputStream(uri)?.use { input ->
        val output = java.io.ByteArrayOutputStream()
        val buffer = ByteArray(8 * 1024)
        while (true) {
            val read = input.read(buffer)
            if (read < 0) break
            output.write(buffer, 0, read)
            if (output.size() > com.wdtt.plus.MAX_SSH_PRIVATE_KEY_CHARS) {
                throw IllegalArgumentException("Файл ключа превышает 128 КБ.")
            }
        }
        output.toByteArray()
    } ?: throw IllegalArgumentException("Не удалось открыть файл ключа.")
    val text = normalizeSshPrivateKey(bytes.toString(Charsets.UTF_8))
    sshPrivateKeyIssue(text)?.let { throw IllegalArgumentException(it) }
    text
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DeployServerParametersDialog(
    settingsStore: SettingsStore,
    profileIndex: Int,
    settings: com.wdtt.plus.ServerSetupSettings?,
    dns1: String,
    dns2: String,
    onDismiss: () -> Unit,
    connectionOnly: Boolean,
    initialBotAction: Int,
    onBotActionSaved: (Int) -> Unit,
) {
    DeploySecretsDialog(
        settingsStore, profileIndex, settings?.mainPassword.orEmpty(),
        settings?.adminId.orEmpty(), settings?.botToken.orEmpty(), dns1, dns2,
        settings?.manualPorts ?: false, (settings?.dtlsPort ?: 56000).toString(),
        (settings?.wgPort ?: 56001).toString(), onSaved = { _, _ -> },
        onDismiss = onDismiss, connectionOnly = connectionOnly,
        initialBotAction = initialBotAction, onBotActionSaved = onBotActionSaved,
    )
}

@Composable
fun DeploySecretsDialog(
    settingsStore: SettingsStore,
    profileIndex: Int,
    initialMainPass: String,
    initialAdminId: String,
    initialBotToken: String,
    initialDns1: String,
    initialDns2: String,
    initialManualPortsEnabled: Boolean,
    initialServerDtlsPort: String,
    initialServerWgPort: String,
    onSaved: (String, String) -> Unit,
    onDismiss: () -> Unit,
    connectionOnly: Boolean = false,
    initialBotAction: Int = 0,
    onBotActionSaved: (Int) -> Unit = {},
) {
    val scope = rememberCoroutineScope()
    var savingParameters by remember { mutableStateOf(false) }
    var passInput by rememberSaveable { mutableStateOf(initialMainPass) }
    var adminIdInput by rememberSaveable { mutableStateOf(initialAdminId) }
    var botTokenInput by rememberSaveable { mutableStateOf(initialBotToken) }
    var botAction by remember { mutableIntStateOf(initialBotAction.coerceIn(0, 2)) }
    var showTelegramBotHelp by rememberSaveable { mutableStateOf(false) }
    var passInputFocused by remember { mutableStateOf(false) }
    var botTokenFocused by remember { mutableStateOf(false) }
    var dns1Input by rememberSaveable { mutableStateOf(initialDns1.ifBlank { "1.1.1.1" }) }
    var dns2Input by rememberSaveable { mutableStateOf(initialDns2.ifBlank { "1.0.0.1" }) }
    var manualDnsInput by rememberSaveable {
        mutableStateOf(
            initialDns1.isNotBlank() && initialDns1 != "1.1.1.1" ||
                initialDns2.isNotBlank() && initialDns2 != "1.0.0.1"
        )
    }
    var manualPortsInput by rememberSaveable {
        mutableStateOf(
            initialManualPortsEnabled &&
                (initialServerDtlsPort.ifBlank { "56000" } != "56000" ||
                    initialServerWgPort.ifBlank { "56001" } != "56001")
        )
    }
    var dtlsPortInput by rememberSaveable { mutableStateOf(initialServerDtlsPort.ifBlank { "56000" }) }
    var wgPortInput by rememberSaveable { mutableStateOf(initialServerWgPort.ifBlank { "56001" }) }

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
                Column(modifier = Modifier.padding(24.dp).fillMaxWidth().verticalScroll(rememberScrollState())) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(if (connectionOnly) "Пароль администратора" else "Параметры установки", modifier = Modifier.weight(1f), style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
                    IconButton(
                        onClick = onDismiss,
                        modifier = Modifier.remoteIconButtonFocus(),
                    ) {
                        Icon(Icons.Default.Close, contentDescription = "Закрыть")
                    }
                }

                Spacer(Modifier.height(16.dp))

                val portsInputValid = connectionOnly || !manualPortsInput ||
                    ((dtlsPortInput.toIntOrNull() ?: 0) in 1..65535 && (wgPortInput.toIntOrNull() ?: 0) in 1..65535 &&
                        dtlsPortInput.toIntOrNull() != wgPortInput.toIntOrNull())
                val isPasswordValid = passInput.isNotEmpty() && passInput.matches(Regex("^[a-zA-Z0-9_.!?:#/-]+$"))
                val dnsInputIssue = if (!connectionOnly && manualDnsInput) {
                    runCatching { normalizedDeployDns(dns1Input, dns2Input) }
                        .exceptionOrNull()?.message
                } else {
                    null
                }
                val botInputIssue = if (connectionOnly || botAction != 1) null else deployBotSettingsIssue(adminIdInput, botTokenInput)

                OutlinedTextField(
                    value = passInput,
                    onValueChange = { passInput = it.filter { c -> !c.isWhitespace() } },
                    label = { Text("Главный пароль администратора") },
                    placeholder = { Text(if (connectionOnly) "Пароль работающего сервера" else "Придумайте надёжный пароль") },
                    singleLine = true,
                    visualTransformation = if (passInputFocused) VisualTransformation.None else PasswordVisualTransformation(),
                    modifier = Modifier
                        .fillMaxWidth()
                        .onFocusChanged { passInputFocused = it.isFocused },
                    shape = RoundedCornerShape(16.dp),
                    isError = passInput.isNotEmpty() && !isPasswordValid
                )
                Text(
                    if (passInput.isNotEmpty() && !isPasswordValid) {
                        "Разрешены только буквы, цифры и симв: _ . ! ? : # - /"
                    } else {
                        if (connectionOnly) "Введите главный пароль работающего TARVIS-сервера. Это отдельный пароль, а не пароль SSH."
                        else "Для новой установки задайте пароль администратора; для обновления используйте текущий пароль сервера."
                    },
                    style = MaterialTheme.typography.bodySmall,
                    color = if (passInput.isNotEmpty() && !isPasswordValid) {
                        MaterialTheme.colorScheme.error
                    } else {
                        MaterialTheme.colorScheme.onSurfaceVariant
                    },
                    modifier = Modifier.padding(top = 4.dp)
                )

                if (!connectionOnly) {
                    Spacer(Modifier.height(16.dp))
                    HorizontalDivider()
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text(
                            "Telegram-бот для управления",
                            color = MaterialTheme.colorScheme.primary,
                            fontWeight = FontWeight.SemiBold,
                            style = MaterialTheme.typography.titleSmall,
                            modifier = Modifier.weight(1f, fill = false)
                        )
                        HintIconButton(hint = "Как создать и подключить Telegram-бота",
                            onClick = { showTelegramBotHelp = true },
                            modifier = Modifier.size(36.dp).remoteHelpFocus()
                        ) {
                            Icon(
                                Icons.AutoMirrored.Filled.HelpOutline,
                                contentDescription = "Как создать и подключить Telegram-бота",
                                tint = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier.size(20.dp)
                            )
                        }
                    }
                    Text(
                        "Действие применится при следующем подтверждённом обновлении с сохранением. «Не менять» и пустые поля сохраняют бота. «Отключить» удалит его ID и токен из настроек сервера; клиенты и ключи останутся прежними.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    Spacer(Modifier.height(8.dp))
                    SetupChoice("Действие с ботом", listOf("Не менять", "Настроить", "Отключить"), botAction) { botAction = it }

                    if (botAction == 1) {
                    OutlinedTextField(
                        value = adminIdInput,
                        onValueChange = { adminIdInput = it },
                        label = { Text("ID Админа (опционально)") },
                        placeholder = { Text("ID из @userinfobot") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(16.dp),
                        keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                            keyboardType = androidx.compose.ui.text.input.KeyboardType.Number
                        )
                    )

                    Spacer(Modifier.height(8.dp))

                    OutlinedTextField(
                        value = botTokenInput,
                        onValueChange = { botTokenInput = it },
                        label = { Text("Токен Бота (опционально)") },
                        placeholder = { Text("Токен от BotFather") },
                        singleLine = true,
                        visualTransformation = if (botTokenFocused) VisualTransformation.None else PasswordVisualTransformation(),
                        modifier = Modifier
                            .fillMaxWidth()
                            .onFocusChanged { botTokenFocused = it.isFocused },
                        shape = RoundedCornerShape(16.dp)
                    )
                    botInputIssue?.let {
                        Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall)
                    }
                    }

                    Spacer(Modifier.height(16.dp))
                    HorizontalDivider()
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .remoteToggleableRow(value = manualDnsInput) { manualDnsInput = it }
                            .padding(horizontal = 8.dp, vertical = 6.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("DNS сервера", color = MaterialTheme.colorScheme.primary, fontWeight = FontWeight.SemiBold)
                            Text(
                                "Оставьте выключенным, если подходят стандартные DNS 1.1.1.1 и 1.0.0.1.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                        Switch(
                            checked = manualDnsInput,
                            onCheckedChange = null,
                        )
                    }

                    if (manualDnsInput) {
                        Spacer(Modifier.height(8.dp))
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(12.dp)
                        ) {
                            OutlinedTextField(
                                value = dns1Input,
                                onValueChange = { dns1Input = it.filter { c -> !c.isWhitespace() } },
                                label = { Text("Основной DNS") },
                                placeholder = { Text("1.1.1.1") },
                                singleLine = true,
                                modifier = Modifier.weight(1f),
                                shape = RoundedCornerShape(16.dp)
                            )
                            OutlinedTextField(
                                value = dns2Input,
                                onValueChange = { dns2Input = it.filter { c -> !c.isWhitespace() } },
                                label = { Text("Резервный DNS") },
                                placeholder = { Text("1.0.0.1") },
                                singleLine = true,
                                modifier = Modifier.weight(1f),
                                shape = RoundedCornerShape(16.dp)
                            )
                        }
                        if (dnsInputIssue != null) {
                            Text(
                                text = dnsInputIssue,
                                modifier = Modifier.padding(top = 4.dp),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.error
                            )
                        }
                    }

                    Spacer(Modifier.height(16.dp))
                    HorizontalDivider()
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .remoteToggleableRow(value = manualPortsInput) { manualPortsInput = it }
                            .padding(horizontal = 8.dp, vertical = 6.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("Порты сервера", color = MaterialTheme.colorScheme.primary, fontWeight = FontWeight.SemiBold)
                            Text(
                                "Оставьте выключенным, если подходят стандартные порты: DTLS 56000 и WireGuard 56001.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                        Switch(
                            checked = manualPortsInput,
                            onCheckedChange = null,
                        )
                    }

                    if (manualPortsInput) {
                        if (!portsInputValid) Text("Укажите два разных порта от 1 до 65535.", color = MaterialTheme.colorScheme.error,
                            style = MaterialTheme.typography.bodySmall)
                        Spacer(Modifier.height(8.dp))
                        OutlinedTextField(
                            value = dtlsPortInput,
                            onValueChange = { dtlsPortInput = it.filter(Char::isDigit).take(5) },
                            label = { Text("Порт DTLS сервера") },
                            placeholder = { Text("56000") },
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(16.dp),
                            keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                                keyboardType = androidx.compose.ui.text.input.KeyboardType.Number
                            )
                        )
                        Spacer(Modifier.height(8.dp))
                        OutlinedTextField(
                            value = wgPortInput,
                            onValueChange = { wgPortInput = it.filter(Char::isDigit).take(5) },
                            label = { Text("Порт WireGuard сервера") },
                            placeholder = { Text("56001") },
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth(),
                            shape = RoundedCornerShape(16.dp),
                            keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                                keyboardType = androidx.compose.ui.text.input.KeyboardType.Number
                            )
                        )
                    }

                }

                Spacer(Modifier.height(24.dp))
                Button(
                    onClick = {
                        val finalDtls = if (manualPortsInput) normalizePort(dtlsPortInput, "56000") else "56000"
                        val finalWg = if (manualPortsInput) normalizePort(wgPortInput, "56001") else "56001"
                        val finalDns1 = if (manualDnsInput) dns1Input.trim().ifBlank { "1.1.1.1" } else "1.1.1.1"
                        val finalDns2 = if (manualDnsInput) dns2Input.trim().ifBlank { "1.0.0.1" } else "1.0.0.1"
                        savingParameters = true
                        scope.launch {
                            settingsStore.saveServerParameters(profileIndex, passInput,
                                if (botAction == 1) adminIdInput else initialAdminId,
                                if (botAction == 1) botTokenInput else initialBotToken,
                                dns1 = finalDns1.takeUnless { connectionOnly }, dns2 = finalDns2.takeUnless { connectionOnly },
                                dtlsPort = finalDtls.toInt().takeUnless { connectionOnly },
                                wgPort = finalWg.toInt().takeUnless { connectionOnly })
                            if (!connectionOnly) {
                                onBotActionSaved(botAction)
                                onSaved(finalDtls, finalWg)
                            }
                            onDismiss()
                        }
                    },
                    modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                    shape = RoundedCornerShape(16.dp),
                    enabled = isPasswordValid && dnsInputIssue == null && botInputIssue == null && portsInputValid && !savingParameters,
                    colors = ButtonDefaults.buttonColors(contentColor = MaterialTheme.colorScheme.onPrimary)
                ) { Text("Сохранить", fontWeight = FontWeight.SemiBold) }
                    Spacer(Modifier.height(4.dp))
                }
            }
        }
    }

    if (showTelegramBotHelp) {
        TelegramBotHelpDialog(onDismiss = { showTelegramBotHelp = false })
    }
}

@Composable
private fun TelegramBotHelpDialog(onDismiss: () -> Unit) {
    val context = LocalContext.current

    fun openTelegramBot(username: String, miniApp: Boolean = false) {
        val tgUri = if (miniApp) {
            "tg://resolve?domain=$username&startapp="
        } else {
            "tg://resolve?domain=$username"
        }
        val webUri = if (miniApp) {
            "https://t.me/$username?startapp"
        } else {
            "https://t.me/$username"
        }
        val tgIntent = Intent(Intent.ACTION_VIEW, Uri.parse(tgUri)).apply {
            addCategory(Intent.CATEGORY_BROWSABLE)
        }
        val webIntent = Intent(Intent.ACTION_VIEW, Uri.parse(webUri)).apply {
            addCategory(Intent.CATEGORY_BROWSABLE)
        }
        val intent = if (tgIntent.resolveActivity(context.packageManager) != null) tgIntent else webIntent
        runCatching {
            context.startActivity(intent)
        }.onFailure {
            Toast.makeText(context, "Не удалось открыть Telegram", Toast.LENGTH_SHORT).show()
        }
    }

    fun copyTelegramHandle(handle: String) {
        val clipboard = context.getSystemService(ClipboardManager::class.java)
        clipboard?.setPrimaryClip(ClipData.newPlainText("Telegram", handle))
        Toast.makeText(context, "$handle скопирован", Toast.LENGTH_SHORT).show()
    }

    SettingsDialogLayout(
        title = "Подключение Telegram-бота",
        onDismiss = onDismiss,
    ) {
        Text(
            "1. Откройте мини-приложение BotFather и создайте бота без ручной отправки команд. Если мини-приложение недоступно в вашей версии Telegram, откройте обычный чат @BotFather, нажмите «Запустить» и отправьте /newbot. Задайте имя и username, который заканчивается на bot, затем скопируйте выданный токен.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        TelegramBotFatherRows(
            onOpenMiniApp = { openTelegramBot("BotFather", miniApp = true) },
            onOpenChat = { openTelegramBot("BotFather") },
            onCopy = { copyTelegramHandle("@BotFather") }
        )

        Text(
            "2. Откройте @userinfobot, нажмите «Запустить» и скопируйте свой числовой Telegram ID.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        TelegramBotActionRow(
            buttonText = "Открыть @userinfobot",
            handle = "@userinfobot",
            onOpen = { openTelegramBot("userinfobot") },
            onCopy = { copyTelegramHandle("@userinfobot") }
        )

        Text(
            "3. В мастере настройки сервера или в «Параметрах установки» найдите «Telegram-бот» и выберите «Настроить». Вставьте ID администратора и токен. Подтвердите установку или обновление с сохранением, чтобы передать настройки серверу. Для отключения выберите отдельное действие «Отключить» и подтвердите обновление; пустые поля сохраняют текущего бота.",
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Text(
            "Токен даёт доступ к управлению ботом. Не отправляйте его другим людям и не публикуйте; при утечке перевыпустите токен через @BotFather.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.error
        )
    }
}

@Composable
private fun TelegramBotFatherRows(
    onOpenMiniApp: () -> Unit,
    onOpenChat: () -> Unit,
    onCopy: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(
            modifier = Modifier.weight(1f),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            OutlinedButton(
                onClick = onOpenMiniApp,
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                Text("Мини-приложение BotFather", textAlign = TextAlign.Center)
            }
            OutlinedButton(
                onClick = onOpenChat,
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                Text("Обычный чат @BotFather", textAlign = TextAlign.Center)
            }
        }
        HintFilledTonalIconButton(hint = "Скопировать @BotFather",
            onClick = onCopy,
            modifier = Modifier.size(48.dp)
        ) {
            Icon(
                Icons.Default.ContentCopy,
                contentDescription = "Скопировать @BotFather",
                modifier = Modifier.size(20.dp)
            )
        }
    }
}

@Composable
private fun TelegramBotActionRow(
    buttonText: String,
    handle: String,
    onOpen: () -> Unit,
    onCopy: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        OutlinedButton(
            onClick = onOpen,
            modifier = Modifier
                .weight(1f)
                .heightIn(min = 48.dp),
            shape = RoundedCornerShape(16.dp)
        ) {
            Text(buttonText, textAlign = TextAlign.Center)
        }
        HintFilledTonalIconButton(hint = "Скопировать $handle",
            onClick = onCopy,
            modifier = Modifier.size(48.dp)
        ) {
            Icon(
                Icons.Default.ContentCopy,
                contentDescription = "Скопировать $handle",
                modifier = Modifier.size(20.dp)
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ServerBackupDeleteConfirmDialog(
    backup: ServerStoredBackupInfo,
    onDismiss: () -> Unit,
    onConfirm: () -> Unit
) {
    BoundedAlertDialog(
        onDismissRequest = onDismiss,
        title = {
            DialogTitleWithClose(
                title = "Удалить резервную копию?",
                onDismiss = onDismiss
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(
                    "Копия от ${formatServerBackupTime(backup.createdAt)} будет удалена только с VPS. " +
                        "Файлы, уже скачанные на устройство, не изменятся. Последнюю исправную копию сервер удалить не позволит."
                )
                Text(
                    "Для удаления непрерывно удерживайте кнопку 3 секунды. Отпускание или потеря связи отменит отсчёт.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                DangerousServerHoldButton(
                    actionLabel = "Удалить",
                    enabled = true,
                    modifier = Modifier.fillMaxWidth(),
                    guardKey = backup.id,
                    onConfirmed = onConfirm
                )
            }
        },
        confirmButton = {}
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ServerBackupManagementCard(
    state: ServerBackupManagerInfo?,
    busy: Boolean,
    statusMessage: String,
    accessIssue: String?,
    enabledInput: Boolean,
    intervalInput: String,
    retentionInput: String,
    onEnabledChanged: (Boolean) -> Unit,
    onIntervalChanged: (String) -> Unit,
    onRetentionChanged: (String) -> Unit,
    onRefresh: () -> Unit,
    onSave: () -> Unit,
    onCreate: () -> Unit,
    onVerify: (ServerStoredBackupInfo) -> Unit,
    onDownload: (ServerStoredBackupInfo) -> Unit,
    onRestore: (ServerStoredBackupInfo) -> Unit,
    onDelete: (ServerStoredBackupInfo) -> Unit
) {
    val backups = state?.backups.orEmpty()
    val settingsValid = serverBackupSettingsAreValid(intervalInput, retentionInput)
    val hasUnsavedSettings = hasUnsavedServerBackupSettings(
        savedEnabled = state?.policy?.enabled,
        savedIntervalHours = state?.policy?.intervalHours,
        savedRetentionCount = state?.policy?.retentionCount,
        enabledInput = enabledInput,
        intervalInput = intervalInput,
        retentionInput = retentionInput
    )
    val unsavedSettingsAreaHeight by animateDpAsState(
        targetValue = if (hasUnsavedSettings) 58.dp else 0.dp,
        animationSpec = tween(durationMillis = 260),
        label = "backupUnsavedSettingsHeight"
    )
    val unsavedSettingsAreaAlpha = (unsavedSettingsAreaHeight.value / 58f).coerceIn(0f, 1f)
    var selectedBackupId by rememberSaveable { mutableStateOf<String?>(null) }
    LaunchedEffect(backups.map(ServerStoredBackupInfo::id)) {
        if (selectedBackupId !in backups.map(ServerStoredBackupInfo::id)) {
            selectedBackupId = backups.firstOrNull()?.id
        }
    }
    val selectedBackupIndex = backups.indexOfFirst { it.id == selectedBackupId }
        .takeIf { it >= 0 }
        ?: 0

    Column(
        modifier = Modifier.fillMaxWidth(),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Text(
                "Копии хранятся на VPS, а расписание работает независимо от приложения.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.weight(1f)
            )
            if (busy) CircularProgressIndicator(modifier = Modifier.size(22.dp), strokeWidth = 2.dp)
        }

        if (state != null) {
            Text(
                "Исправных копий: ${state.validCount} · повреждённых: ${state.brokenCount} · ${formatServerBackupBytes(state.totalBytes)}",
                style = MaterialTheme.typography.bodySmall
            )
            Text(
                "Последняя успешная: ${formatServerBackupTime(state.lastSuccessAt)}" +
                    if (state.policy.enabled) " · следующая: ${formatServerBackupTime(state.nextRunAt)}" else " · расписание выключено",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
            if (state.lastError.isNotBlank()) {
                Text(
                    "Последняя ошибка: ${state.lastError}",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.error
                )
            }
        }

        ServerBackupPanel {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .remoteToggleableRow(
                        value = enabledInput,
                        enabled = !busy && accessIssue == null,
                        onValueChange = onEnabledChanged
                    )
                    .padding(vertical = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("Автоматические копии", fontWeight = FontWeight.SemiBold)
                    Text(
                        if (enabledInput) "Будут создаваться по заданному расписанию" else "Создаются только вручную и перед опасными операциями",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
                Switch(checked = enabledInput, onCheckedChange = null, enabled = !busy && accessIssue == null)
            }

            Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                OutlinedTextField(
                    value = intervalInput,
                    onValueChange = { onIntervalChanged(it.filter(Char::isDigit).take(3)) },
                    label = { Text("Интервал (ч)") },
                    supportingText = { Text("6–168") },
                    singleLine = true,
                    enabled = !busy,
                    modifier = Modifier.weight(1f)
                )
                OutlinedTextField(
                    value = retentionInput,
                    onValueChange = { onRetentionChanged(it.filter(Char::isDigit).take(2)) },
                    label = { Text("Количество") },
                    supportingText = { Text("2–90") },
                    singleLine = true,
                    enabled = !busy,
                    modifier = Modifier.weight(1f)
                )
            }

            Column(modifier = Modifier.fillMaxWidth()) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(unsavedSettingsAreaHeight)
                        .clipToBounds()
                ) {
                    if (unsavedSettingsAreaHeight > 0.dp) {
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(48.dp)
                                .graphicsLayer { alpha = unsavedSettingsAreaAlpha },
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Box(
                                modifier = Modifier
                                    .size(8.dp)
                                    .background(MaterialTheme.colorScheme.primary, CircleShape)
                            )
                            Text(
                                "Изменения не сохранены",
                                style = MaterialTheme.typography.labelLarge,
                                fontWeight = FontWeight.Bold,
                                color = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.weight(1f)
                            )
                            TextButton(
                                onClick = {
                                    state?.policy?.let { policy ->
                                        onEnabledChanged(policy.enabled)
                                        onIntervalChanged(policy.intervalHours.toString())
                                        onRetentionChanged(policy.retentionCount.toString())
                                    }
                                },
                                enabled = hasUnsavedSettings && !busy
                            ) { Text("Отменить") }
                        }
                    }
                }
                if (hasUnsavedSettings) {
                    Button(
                        onClick = onSave,
                        enabled = !busy && accessIssue == null && settingsValid,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)
                    ) { Text("Сохранить изменения", maxLines = 1, overflow = TextOverflow.Ellipsis) }
                } else {
                    OutlinedButton(
                        onClick = {},
                        enabled = false,
                        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)
                    ) { Text("Сохранить изменения", maxLines = 1, overflow = TextOverflow.Ellipsis) }
                }
                Spacer(Modifier.height(10.dp))
                OutlinedButton(
                    onClick = onCreate,
                    enabled = !busy && accessIssue == null && !hasUnsavedSettings,
                    modifier = Modifier.fillMaxWidth()
                ) { Text("Создать резервную копию", maxLines = 1, overflow = TextOverflow.Ellipsis) }
                Spacer(Modifier.height(10.dp))
                TextButton(
                    onClick = onRefresh,
                    enabled = !busy && accessIssue == null && !hasUnsavedSettings,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Обновить состояние")
                }
            }
        }

        if (accessIssue != null) {
            InlineActionMessage(accessIssue)
        } else if (statusMessage.isNotBlank()) {
            InlineActionMessage(statusMessage)
        }

        if (backups.isNotEmpty()) {
            val selectedBackup = backups[selectedBackupIndex]
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.30f))
            Text("История копий", fontWeight = FontWeight.SemiBold)
            ServerBackupPanel(contentPadding = PaddingValues(vertical = 12.dp)) {
                ServerBackupsPager(
                    backups = backups,
                    selectedIndex = selectedBackupIndex,
                    onSelectedIndexChange = { index -> selectedBackupId = backups[index].id }
                )
                ServerBackupSwipeHint(
                    selectedIndex = selectedBackupIndex,
                    count = backups.size,
                    modifier = Modifier.align(Alignment.CenterHorizontally)
                )
            }
            ServerBackupPanel {
                ServerBackupActions(
                    backup = selectedBackup,
                    busy = busy,
                    allowStateChangingActions = !hasUnsavedSettings,
                    onVerify = onVerify,
                    onDownload = onDownload,
                    onRestore = onRestore,
                    onDelete = onDelete
                )
            }
        }
    }
}

@Composable
private fun ServerBackupPanel(
    modifier: Modifier = Modifier,
    contentPadding: PaddingValues = PaddingValues(12.dp),
    content: @Composable ColumnScope.() -> Unit
) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(22.dp),
        color = MaterialTheme.colorScheme.surface.copy(alpha = 0.48f),
        contentColor = MaterialTheme.colorScheme.onSurface,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.14f)),
        tonalElevation = 0.dp,
        shadowElevation = 0.dp
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(contentPadding),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            content = content
        )
    }
}

@Composable
private fun ServerBackupsPager(
    backups: List<ServerStoredBackupInfo>,
    selectedIndex: Int,
    onSelectedIndexChange: (Int) -> Unit
) {
    val pagerState = rememberPagerState(
        initialPage = selectedIndex.coerceIn(0, backups.lastIndex),
        pageCount = { backups.size }
    )
    LaunchedEffect(selectedIndex, backups.size) {
        val target = selectedIndex.coerceIn(0, backups.lastIndex)
        if (pagerState.currentPage != target) pagerState.scrollToPage(target)
    }
    LaunchedEffect(pagerState, backups.size) {
        snapshotFlow { pagerState.currentPage }.collect { page ->
            if (page in backups.indices) onSelectedIndexChange(page)
        }
    }
    HorizontalPager(
        state = pagerState,
        key = { index -> backups[index].id },
        beyondViewportPageCount = 1,
        contentPadding = PaddingValues(horizontal = 18.dp),
        pageSpacing = 12.dp,
        modifier = Modifier.fillMaxWidth()
    ) { page ->
        ServerBackupCard(
            backup = backups[page],
            modifier = Modifier.fillMaxWidth()
        )
    }
}

@Composable
private fun ServerBackupCard(
    backup: ServerStoredBackupInfo,
    modifier: Modifier = Modifier
) {
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(18.dp),
        color = MaterialTheme.colorScheme.surface.copy(alpha = 0.55f),
        border = BorderStroke(
            1.dp,
            if (backup.valid) MaterialTheme.colorScheme.outline.copy(alpha = 0.16f)
            else MaterialTheme.colorScheme.error.copy(alpha = 0.55f)
        )
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Text(
                "${formatServerBackupTime(backup.createdAt)} · ${serverBackupReasonLabel(backup.reason)}",
                fontWeight = FontWeight.SemiBold,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis
            )
            Text(
                if (backup.valid) {
                    "${backupClientCountLabel(backup.passwordCount)} · ${backupDeviceCountLabel(backup.deviceCount)} · " +
                        "${formatServerBackupBytes(backup.sizeBytes)} · сервер ${backup.serverVersion}"
                } else {
                    "Повреждена: ${backup.error.ifBlank { "проверка не пройдена" }}"
                },
                style = MaterialTheme.typography.bodySmall,
                color = if (backup.valid) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.error,
                maxLines = 3,
                overflow = TextOverflow.Ellipsis
            )
            if (backup.valid && backup.contentMetadataAvailable) {
                Text(
                    buildString {
                        append("Содержимое: база")
                        if (backup.hasWireGuardKeys) append(", ключи WireGuard")
                        if (backup.hasBackupPolicy) append(", расписание копий")
                    },
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis
                )
                serverBackupOutboundLabel(backup.outboundProfileMode).takeIf(String::isNotBlank)?.let { label ->
                    Text(
                        "Выходной маршрут: $label",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ColumnScope.ServerBackupActions(
    backup: ServerStoredBackupInfo,
    busy: Boolean,
    allowStateChangingActions: Boolean,
    onVerify: (ServerStoredBackupInfo) -> Unit,
    onDownload: (ServerStoredBackupInfo) -> Unit,
    onRestore: (ServerStoredBackupInfo) -> Unit,
    onDelete: (ServerStoredBackupInfo) -> Unit
) {
    Text(
        "Действия для копии от ${formatServerBackupTime(backup.createdAt)}",
        style = MaterialTheme.typography.labelLarge,
        fontWeight = FontWeight.Bold,
        textAlign = TextAlign.Center,
        modifier = Modifier.align(Alignment.CenterHorizontally)
    )
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
        verticalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        Button(
            onClick = { onRestore(backup) },
            enabled = !busy && backup.valid
        ) { Text("Восстановить", maxLines = 1) }
        OutlinedButton(
            onClick = { onDownload(backup) },
            enabled = !busy && backup.valid
        ) { Text("Скачать", maxLines = 1) }
        OutlinedButton(
            onClick = { onVerify(backup) },
            enabled = !busy && backup.valid
        ) { Text("Проверить", maxLines = 1) }
        TextButton(
            onClick = { onDelete(backup) },
            enabled = !busy && allowStateChangingActions,
            colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)
        ) { Text("Удалить", maxLines = 1) }
    }
}

@Composable
private fun ServerBackupSwipeHint(
    selectedIndex: Int,
    count: Int,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier,
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        Icon(
            Icons.Default.ChevronLeft,
            contentDescription = null,
            modifier = Modifier.size(18.dp),
            tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = if (selectedIndex > 0) 0.9f else 0.28f)
        )
        Row(horizontalArrangement = Arrangement.spacedBy(5.dp), verticalAlignment = Alignment.CenterVertically) {
            repeat(count.coerceAtMost(7)) { dot ->
                val active = when {
                    count <= 7 -> dot == selectedIndex
                    selectedIndex <= 3 -> dot == selectedIndex
                    selectedIndex >= count - 4 -> dot == 7 - (count - selectedIndex)
                    else -> dot == 3
                }
                Box(
                    modifier = Modifier
                        .size(if (active) 8.dp else 6.dp)
                        .background(
                            color = if (active) MaterialTheme.colorScheme.primary
                            else MaterialTheme.colorScheme.outline.copy(alpha = 0.42f),
                            shape = CircleShape
                        )
                )
            }
        }
        Text(
            "${selectedIndex + 1}/$count",
            style = MaterialTheme.typography.labelSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
        Icon(
            Icons.Default.ChevronRight,
            contentDescription = null,
            modifier = Modifier.size(18.dp),
            tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = if (selectedIndex < count - 1) 0.9f else 0.28f)
        )
    }
}

@Composable
private fun SelectedBackupApplyCard(
    title: String,
    subtitle: String,
    backup: ServerBackup,
    selectedMode: ServerImportMode,
    busy: Boolean,
    onModeSelected: (ServerImportMode) -> Unit,
    onRemove: () -> Unit,
    onApply: () -> Unit,
    modifier: Modifier = Modifier,
    titleModifier: Modifier = Modifier
) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(22.dp),
        color = MaterialTheme.colorScheme.surface.copy(alpha = 0.48f),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.18f)),
        tonalElevation = 0.dp,
        shadowElevation = 0.dp
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Text(
                text = title,
                modifier = titleModifier,
                style = MaterialTheme.typography.titleSmall,
                fontWeight = FontWeight.Bold
            )
            Text(
                subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.30f))
            Text(
                "${if (backup.hasWgKeys) "Полная" else "Частичная"} копия: " +
                    "${backupClientCountLabel(backup.passwordCount)}, ${backupDeviceCountLabel(backup.deviceCount)}" +
                    if (backup.hasWgKeys) ", ключи WireGuard включены." else ", без ключей WireGuard.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurface
            )
            Text(
                when {
                    backup.serverManagedSnapshot ->
                        "Копия повторно проверена по SHA-256 и подготовлена для восстановления."
                    backup.passwordProtected ->
                        "Файл защищён паролем; подлинность и целостность подтверждены."
                    backup.integrityVerified ->
                        "Целостность подтверждена, но старый файл не зашифрован."
                    else -> "Старый незашифрованный формат: контрольной суммы в файле нет."
                },
                style = MaterialTheme.typography.bodySmall,
                color = if (backup.passwordProtected || backup.serverManagedSnapshot) {
                    MaterialTheme.colorScheme.primary
                } else {
                    MaterialTheme.colorScheme.error
                }
            )
            SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                listOf(
                    ServerImportMode.Replace to "Заменить",
                    ServerImportMode.Merge to "Добавить"
                ).forEachIndexed { index, (mode, label) ->
                    val selected = selectedMode == mode
                    SegmentedButton(
                        selected = selected,
                        onClick = { onModeSelected(mode) },
                        shape = SegmentedButtonDefaults.itemShape(index, 2),
                        enabled = !busy,
                        icon = { StableSegmentedButtonIcon(selected = selected) },
                    ) {
                        Text(
                            label,
                            modifier = Modifier.fillMaxWidth(),
                            maxLines = 1,
                            textAlign = TextAlign.Center,
                        )
                    }
                }
            }
            Text(
                if (selectedMode == ServerImportMode.Replace) {
                    if (backup.serverManagedSnapshot) {
                        "Текущее состояние сервера будет заменено выбранной копией. Перед изменением создаётся страховочная копия."
                    } else {
                        "База целевого сервера будет заменена данными из файла. Это основной режим полного переноса."
                    }
                } else {
                    "Текущие настройки сохранятся, а отсутствующие клиенты и устройства будут добавлены без перезаписи конфликтов."
                },
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
            Button(
                onClick = onApply,
                enabled = !busy,
                modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
                shape = RoundedCornerShape(16.dp)
            ) {
                Text(
                    if (backup.serverManagedSnapshot) "Продолжить восстановление" else "Применить файл на сервере",
                    fontWeight = FontWeight.Bold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
            TextButton(onClick = onRemove, enabled = !busy, modifier = Modifier.fillMaxWidth()) {
                Text(if (backup.serverManagedSnapshot) "Отменить восстановление" else "Убрать файл")
            }
        }
    }
}

@Composable
private fun ServerUpdateRollbackHost(
    info: ExistingInstallInfo,
    busy: Boolean,
    statusMessage: String,
    onDismiss: () -> Unit,
    onAction: (ServerUpdateRollbackAction) -> Unit,
    onRetryInspection: () -> Unit,
    onDiagnosticStatus: (String) -> Unit,
) {
    ServerUpdateRollbackDialog(
        info = info,
        busy = busy,
        statusMessage = statusMessage,
        onDismiss = onDismiss,
        onRestore = { onAction(ServerUpdateRollbackAction.RestorePrevious) },
        onKeepCurrent = {
            onAction(when (info.updateRollbackState) {
                ServerUpdateRollbackState.PreparationIncomplete -> ServerUpdateRollbackAction.CancelPreparation
                is ServerUpdateRollbackState.PreparedCorrupted -> ServerUpdateRollbackAction.ArchiveLegacyPreparation
                else -> ServerUpdateRollbackAction.KeepCurrentAndDeleteBackup
            })
        },
        onRetryInspection = onRetryInspection,
        onDiagnosticStatus = onDiagnosticStatus,
    )
}

@Composable
private fun ServerUpdateRollbackDialog(
    info: ExistingInstallInfo,
    busy: Boolean,
    statusMessage: String,
    onDismiss: () -> Unit,
    onRestore: () -> Unit,
    onKeepCurrent: () -> Unit,
    onRetryInspection: () -> Unit,
    onDiagnosticStatus: (String) -> Unit,
) {
    val state = info.updateRollbackState
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var reportForExport by remember(info) { mutableStateOf<String?>(null) }
    val diagnosticLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("text/plain")
    ) { uri: Uri? ->
        val report = reportForExport
        reportForExport = null
        if (uri == null) {
            onDiagnosticStatus("Сохранение диагностики отменено.")
        } else if (report == null) {
            onDiagnosticStatus("Отчёт больше не доступен. Повторите сохранение.")
        } else {
            scope.launch {
                runCatching {
                    withContext(Dispatchers.IO) {
                        val output = context.contentResolver.openOutputStream(uri, "w")
                            ?: error("Не удалось открыть выбранный файл")
                        output.bufferedWriter(Charsets.UTF_8).use { it.write(report) }
                    }
                }.onSuccess {
                    onDiagnosticStatus("Диагностика сохранена в выбранный файл.")
                }.onFailure {
                    onDiagnosticStatus("Не удалось сохранить диагностику. Выберите другой файл.")
                }
            }
        }
    }
    fun saveDiagnostics() {
        val snapshot = ServerUpdateDiagnosticSnapshot(
            rollbackState = info.updateRollbackState,
            serviceExists = info.serviceExists,
            binaryExists = info.binaryExists,
            configDirExists = info.configDirExists,
            accessDbExists = info.accessDbExists,
            wgKeysExist = info.wgKeysExist,
            serviceActive = info.active,
            inspectionSucceeded = info.checkError == null,
            interfaceExists = info.interfaceExists,
            installerStateExists = info.installerStateExists,
            alternateServiceExists = info.alternateServiceExists,
            runtimeSocketExists = info.runtimeSocketExists,
            sysctlExists = info.sysctlExists,
        )
        reportForExport = buildServerUpdateDiagnosticReport(
            snapshot = snapshot,
            generatedAt = Instant.now().toString(),
            appVersion = BuildConfig.VERSION_NAME,
        )
        val filename = SimpleDateFormat("yyyyMMdd-HHmmss", Locale.ROOT).format(Date())
        diagnosticLauncher.launch("TARVIS-update-diagnostic-$filename.txt")
    }
    val television = isTelevisionDevice()
    val scrollState = rememberScrollState()
    BoundedAppDialog(properties = androidx.compose.ui.window.DialogProperties(), onDismissRequest = { if (!busy) onDismiss() }) {
        BoxWithConstraints(
            modifier = Modifier.fillMaxSize().padding(8.dp),
            contentAlignment = Alignment.Center,
        ) {
            Surface(
                modifier = Modifier.heightIn(max = maxHeight * 0.92f),
                shape = RoundedCornerShape(24.dp),
                color = MaterialTheme.colorScheme.surface,
                tonalElevation = 8.dp,
            ) {
                Column(
                    modifier = Modifier
                        .padding(24.dp)
                        .fillMaxWidth()
                        .verticalScroll(scrollState)
                        .tvDpadScrollable(scrollState, television),
                    verticalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    DialogTitleWithClose(
                        title = "Незавершённое обновление",
                        onDismiss = onDismiss,
                        enabled = !busy,
                        color = MaterialTheme.colorScheme.error,
                    )
                    Text(
                        "На сервере остались данные предыдущей попытки обновления TARVIS. Приложение проверит их перед продолжением.",
                        style = MaterialTheme.typography.bodyMedium,
                    )
                    when (state) {
                        ServerUpdateRollbackState.PreparationIncomplete -> {
                            Text("Подготовка страховочной копии была прервана до замены сервера. Можно восстановить прежнее состояние службы и сохранить незавершённую копию отдельно. Настройки и бинарник не заменяются.")
                            DangerousServerHoldButton(
                                actionLabel = "Восстановить работу и сохранить копию отдельно",
                                enabled = !busy,
                                guardKey = "server-update-preparation-cancel",
                                buttonWidthFraction = 1f,
                                actionLabelMaxLines = 3,
                                onConfirmed = onKeepCurrent,
                                modifier = Modifier.fillMaxWidth(),
                            )
                        }
                        ServerUpdateRollbackState.Committed -> {
                            Text("Обновление было подтверждено, но завершение страховочной операции не удалось подтвердить. Приложение проверит рабочую установку и сохранит копию отдельно.")
                            DangerousServerHoldButton(
                                actionLabel = "Проверить сервер и сохранить копию отдельно",
                                enabled = !busy,
                                guardKey = "server-update-committed-cleanup",
                                buttonWidthFraction = 1f,
                                actionLabelMaxLines = 2,
                                onConfirmed = onKeepCurrent,
                                modifier = Modifier.fillMaxWidth(),
                            )
                        }
                        is ServerUpdateRollbackState.PreparedValid -> {
                            Surface(
                                shape = RoundedCornerShape(14.dp),
                                color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.45f),
                                border = BorderStroke(
                                    1.dp,
                                    MaterialTheme.colorScheme.primary.copy(alpha = 0.25f),
                                ),
                            ) {
                                Column(
                                    modifier = Modifier.fillMaxWidth().padding(12.dp),
                                    verticalArrangement = Arrangement.spacedBy(5.dp),
                                ) {
                                    Text("Копия проверена и готова к восстановлению.", fontWeight = FontWeight.SemiBold)
                                    InstallTraceLine("Конфигурация", state.markers.hadConfig)
                                    InstallTraceLine("Бинарник", state.markers.hadBinary)
                                    InstallTraceLine("Служба systemd", state.markers.hadService)
                                    InstallTraceLine("Служба была активна", state.markers.wasActive)
                                }
                            }
                            Button(
                                onClick = onRestore,
                                enabled = !busy,
                                modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp),
                                shape = RoundedCornerShape(16.dp),
                            ) {
                                Text("Восстановить прежнее состояние", fontWeight = FontWeight.Bold)
                            }
                            Text(
                                "Если текущая установка уже полностью работает, можно сохранить копию отдельно и продолжить работу. " +
                                    "Приложение сначала проверит бинарник, конфигурацию, unit и активную службу; рабочая установка не удаляется.",
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                            DangerousServerHoldButton(
                                actionLabel = "Оставить текущую установку и сохранить копию",
                                enabled = !busy,
                                guardKey = "server-update-backup-cleanup",
                                buttonWidthFraction = 1f,
                                actionLabelMaxLines = 2,
                                onConfirmed = onKeepCurrent,
                                modifier = Modifier.fillMaxWidth(),
                            )
                        }
                        is ServerUpdateRollbackState.PreparedCorrupted -> {
                            Text(
                                "Страховочная копия неполная или не прошла проверку: ${state.diagnostic}. Восстановление и автоматическое перемещение заблокированы.",
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.error,
                            )
                            if (state.diagnostic == "missing or unsafe state") {
                                Text("Если сервер работает, приложение может проверить установку и сохранить старую незавершённую копию отдельно, не удаляя её. При небезопасной структуре действие будет остановлено.", style = MaterialTheme.typography.bodySmall)
                                DangerousServerHoldButton(
                                    actionLabel = "Проверить сервер и сохранить копию отдельно",
                                    enabled = !busy,
                                    guardKey = "server-update-legacy-preparation-archive",
                                    buttonWidthFraction = 1f,
                                    actionLabelMaxLines = 3,
                                    onConfirmed = onKeepCurrent,
                                    modifier = Modifier.fillMaxWidth(),
                                )
                            } else {
                                Text("Нужна ручная проверка сервера по SSH.", style = MaterialTheme.typography.bodySmall)
                            }
                        }
                        is ServerUpdateRollbackState.UnknownState -> {
                            Text(
                                "Состояние страховочной копии не распознано: ${state.diagnostic}. Ничего не удалено; обычный деплой заблокирован до ручной проверки по SSH.",
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.error,
                            )
                        }
                        ServerUpdateRollbackState.None -> Unit
                    }
                    if (state is ServerUpdateRollbackState.PreparedCorrupted ||
                        state is ServerUpdateRollbackState.UnknownState
                    ) {
                        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                        Text(
                            "Без изменений на сервере",
                            style = MaterialTheme.typography.labelLarge,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        OutlinedButton(
                            onClick = onRetryInspection,
                            enabled = !busy,
                            modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp),
                            shape = RoundedCornerShape(16.dp),
                        ) { Text("Повторить проверку") }
                        OutlinedButton(
                            onClick = ::saveDiagnostics,
                            enabled = !busy,
                            modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp),
                            shape = RoundedCornerShape(16.dp),
                        ) { Text("Сохранить диагностику") }
                    }
                    if (busy) {
                        LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
                    }
                    if (statusMessage.isNotBlank()) {
                        Text(
                            statusMessage,
                            style = MaterialTheme.typography.bodySmall,
                            color = if (busy) {
                                MaterialTheme.colorScheme.onSurfaceVariant
                            } else {
                                MaterialTheme.colorScheme.error
                            },
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ExistingInstallDialog(
	info: ExistingInstallInfo,
	importMode: ServerImportMode? = null,
	onDismiss: () -> Unit,
	onPreserve: () -> Unit,
	onReset: () -> Unit
) {
	var showResetConfirmation by rememberSaveable { mutableStateOf(false) }
	val television = isTelevisionDevice()
	val scrollState = rememberScrollState()
	val checkError = info.checkError
	val ownership = existingInstallOwnershipFromFlags(
		standaloneManaged = info.standaloneManaged,
		androidDeployManaged = info.androidDeployManaged,
		legacyAndroidDeployCandidate = info.legacyAndroidDeployCandidate,
		preservedAndroidData = info.preservedAndroidData,
		incompleteAndroidDeployCandidate = info.incompleteAndroidDeployCandidate,
	)
	val preservingUpdateAllowed = existingInstallAllowsPreservingUpdate(
		ownership = ownership,
		checkSucceeded = checkError == null && info.comparison?.checkError == null
	)
	val resetAllowed = existingInstallAllowsReset(
		ownership = ownership,
		checkSucceeded = checkError == null && info.comparison?.checkError == null
	)
	LaunchedEffect(resetAllowed) {
		if (!resetAllowed) showResetConfirmation = false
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
					modifier = Modifier
						.padding(24.dp)
						.fillMaxWidth()
						.verticalScroll(scrollState)
						.tvDpadScrollable(scrollState, television),
					verticalArrangement = Arrangement.spacedBy(16.dp)
				) {
                DialogTitleWithClose(
                    title = if (checkError == null) "TARVIS уже найден на сервере" else "Проверка сервера не завершилась",
                    onDismiss = onDismiss,
                    color = MaterialTheme.colorScheme.primary
                )
				Text(
					if (checkError == null) {
						"На сервере есть следы установленного TARVIS. Выберите, как продолжить деплой."
					} else {
						"Не удалось надёжно проверить установку и её владельца. Все изменяющие действия заблокированы; проверьте SSH-доступ и повторите проверку."
					},
					style = MaterialTheme.typography.bodyMedium,
					color = MaterialTheme.colorScheme.onSurfaceVariant
				)
				if (checkError != null) {
					Surface(
						shape = RoundedCornerShape(14.dp),
						color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.55f),
						border = BorderStroke(1.dp, MaterialTheme.colorScheme.error.copy(alpha = 0.35f))
					) {
						Text(
							text = checkError,
							modifier = Modifier.fillMaxWidth().padding(12.dp),
							style = MaterialTheme.typography.bodySmall,
							color = MaterialTheme.colorScheme.onErrorContainer
						)
					}
				}
				Surface(
					shape = RoundedCornerShape(16.dp),
					color = MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.45f),
					border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline.copy(alpha = 0.25f))
				) {
					Column(
						modifier = Modifier.fillMaxWidth().padding(14.dp),
						verticalArrangement = Arrangement.spacedBy(6.dp)
					) {
						InstallTraceLine("Сервис systemd", info.serviceExists)
						InstallTraceLine("Бинарник сервера", info.binaryExists)
						InstallTraceLine("Каталог /etc/wdtt", info.configDirExists)
                        if (info.alternateServiceExists) InstallTraceLine("Другой unit-файл TARVIS", true)
                        if (info.interfaceExists) InstallTraceLine("VPN-интерфейс wdtt0", true)
                        if (info.installerStateExists) InstallTraceLine("Данные отдельного установщика", true)
                        if (info.runtimeSocketExists) InstallTraceLine("Сокет управления TARVIS", true)
                        if (info.sysctlExists) InstallTraceLine("Сетевые настройки TARVIS", true)
						InstallTraceLine("База паролей", info.accessDbExists)
						InstallTraceLine("WireGuard-ключи", info.wgKeysExist)
						InstallTraceLine("Сервис активен", info.active)
						if (ownership == DeploymentOwnership.StandaloneInstaller) {
							Text(
								"Управление: отдельный standalone-инсталлер. Приложение распознало установку, но не обновляет и не перезаписывает её. Для обновления используйте server-installer/install.sh на VPS.",
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.primary
							)
						} else if (ownership == DeploymentOwnership.AndroidDeploy) {
							Text(
								"Управление: Android-деплой. После обновления с сохранением можно при необходимости выполнить на VPS `install.sh adopt-android` — только с отдельным подтверждением и rollback.",
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.primary
							)
						} else if (ownership == DeploymentOwnership.LegacyAndroidDeploy) {
							Text(
								"Найдена старая Android-установка без метки. Доступно только обновление с сохранением: оно создаст страховочную копию, сохранит данные и добавит метку для следующих операций.",
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.primary
							)
						} else if (ownership == DeploymentOwnership.PreservedAndroidData) {
							Text(
								"Серверная часть удалена, а данные сохранены приложением. Можно переустановить сервер с сохранением клиентов, привязок, ключей и настроек либо явно начать с нуля.",
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.primary
							)
						} else if (ownership == DeploymentOwnership.IncompleteAndroidDeploy) {
							Text(
								"Найдена незавершённая Android-установка с подтверждённой меткой приложения, но часть обязательных файлов отсутствует. Обновление с сохранением недоступно; можно только явно начать установку с нуля.",
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.primary
							)
						} else if (info.hasAnyTrace) {
							Text(
								"Установка без подтверждённых признаков Android-деплоя. Чтобы не изменить чужой сервер, обновление, импорт, удаление и сброс заблокированы.",
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.error
							)
						}
					}
				}
				Surface(
					shape = RoundedCornerShape(14.dp),
					color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.45f),
					border = BorderStroke(1.dp, MaterialTheme.colorScheme.primary.copy(alpha = 0.25f))
				) {
					Text(
						"После подтверждения сервер получит DNS, порты и заполненные настройки бота из приложения. Пустые поля бота сохраняют текущие значения. Профиль владельца и выходной IP изменяются отдельными действиями.",
						modifier = Modifier.fillMaxWidth().padding(12.dp),
						style = MaterialTheme.typography.bodySmall,
						color = MaterialTheme.colorScheme.onPrimaryContainer
					)
				}
				info.comparison?.let { comparison ->
					when {
						comparison.checkError != null -> Surface(
							shape = RoundedCornerShape(14.dp),
							color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.55f),
							border = BorderStroke(1.dp, MaterialTheme.colorScheme.error.copy(alpha = 0.35f))
						) {
							Text(
								"Не удалось сравнить сохранённые поля сервера с приложением. Повторите проверку перед обновлением: ${comparison.checkError}",
								modifier = Modifier.fillMaxWidth().padding(12.dp),
								style = MaterialTheme.typography.bodySmall,
								color = MaterialTheme.colorScheme.onErrorContainer
							)
						}
						comparison.overwriteLines.isNotEmpty() -> Surface(
							shape = RoundedCornerShape(14.dp),
							color = MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.55f),
							border = BorderStroke(1.dp, MaterialTheme.colorScheme.error.copy(alpha = 0.35f))
						) {
							Column(
								modifier = Modifier.fillMaxWidth().padding(12.dp),
								verticalArrangement = Arrangement.spacedBy(6.dp)
							) {
								Text("Будут заменены серверные значения:", fontWeight = FontWeight.SemiBold)
								comparison.overwriteLines.forEach { Text("• $it", style = MaterialTheme.typography.bodySmall) }
								Text(
									"Если нужны значения сервера, отмените установку и сначала выполните режим «Подключить». Для выходного IP используйте «Загрузить настройки».",
									style = MaterialTheme.typography.bodySmall
								)
							}
						}
						else -> Text(
							"Сверка завершена: конфликтующих сохранённых значений не найдено.",
							style = MaterialTheme.typography.bodySmall,
							color = MaterialTheme.colorScheme.onSurfaceVariant
						)
					}
					comparison.notes.forEach {
						Text("• $it", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
					}
				}
				Text(
					if (ownership == DeploymentOwnership.StandaloneInstaller) {
						"Standalone-установка отделена от Android-деплоя. Обновление, повторный деплой, сброс и удаление здесь заблокированы, чтобы не обойти журнал и откат ручного установщика. Подключение, управление клиентами и резервное копирование доступны. Для восстановления копии сначала выполните handoff-android на VPS; данные сохранятся."
					} else if (ownership == DeploymentOwnership.LegacyAndroidDeploy) {
						"С сохранением данных: обновится бинарник, серверные настройки будут взяты из приложения, а клиентские пароли, привязки устройств, история и ключи сохранятся. Перед изменением создаётся страховочная копия.\n\nЭто одноразовый путь миграции старого Android-деплоя. Сброс, удаление и импорт будут доступны только после успешного обновления и появления метки."
					} else if (ownership == DeploymentOwnership.AndroidDeploy) {
						"С сохранением данных: обновится серверная часть, применятся DNS, порты и заполненные настройки бота из приложения. Клиентские пароли, привязки устройств, история и ключи сохранятся. Перед изменением создаётся страховочная копия.\n\nС нуля: данные TARVIS на сервере будут удалены, все выданные ссылки и привязки пропадут; затем сервер получит текущие поля приложения."
					} else if (ownership == DeploymentOwnership.IncompleteAndroidDeploy) {
						"Незавершённая установка не содержит полного рабочего комплекта. «Начать с нуля» включит найденные остатки в транзакционный откат, а затем заново установит сервер. Любые другие неизвестные следы по-прежнему блокируются."
					} else if (ownership == DeploymentOwnership.PreservedAndroidData) {
						"С сохранением данных: сервер будет установлен заново, а сохранённые клиенты, привязки, история, настройки и WireGuard-ключи останутся на месте.\n\nС нуля: все сохранённые данные TARVIS будут удалены перед новой установкой."
					} else {
						"Владелец установки не подтверждён. Обновление, импорт, сброс и удаление заблокированы до успешной безопасной проверки."
					},
					style = MaterialTheme.typography.bodySmall,
					color = MaterialTheme.colorScheme.onSurfaceVariant
				)
				if (importMode != null) {
					Surface(
						shape = RoundedCornerShape(14.dp),
						color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.45f),
						border = BorderStroke(1.dp, MaterialTheme.colorScheme.primary.copy(alpha = 0.25f))
					) {
						Text(
							text = if (importMode == ServerImportMode.Replace) {
								"Выбран импорт с заменой. При любом варианте база будет подготовлена из бэкапа, а IP и порты быстрых ссылок будут взяты из текущих полей деплоя."
							} else {
								"Выбран импорт с добавлением. При обновлении с сохранением новые записи добавятся к текущей базе без перезаписи конфликтов. При варианте «с нуля» сервер сначала очистится, затем будут добавлены данные из бэкапа."
							},
							modifier = Modifier.fillMaxWidth().padding(12.dp),
							style = MaterialTheme.typography.bodySmall,
							color = MaterialTheme.colorScheme.onPrimaryContainer
						)
					}
				}
				Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
					Button(
						onClick = onPreserve,
						enabled = preservingUpdateAllowed,
						modifier = Modifier.fillMaxWidth().heightIn(min = 50.dp),
						shape = RoundedCornerShape(16.dp)
					) {
						Icon(Icons.Default.CloudUpload, null, Modifier.size(18.dp))
						Spacer(Modifier.width(8.dp))
						Text(
							if (checkError == null) "Обновить с сохранением" else "Продолжить с сохранением",
							modifier = Modifier.weight(1f),
							fontWeight = FontWeight.Bold
						)
					}
					OutlinedButton(
						onClick = { showResetConfirmation = true },
						enabled = resetAllowed,
						modifier = Modifier.fillMaxWidth().heightIn(min = 50.dp),
						shape = RoundedCornerShape(16.dp),
						colors = ButtonDefaults.outlinedButtonColors(contentColor = MaterialTheme.colorScheme.error),
						border = BorderStroke(1.dp, MaterialTheme.colorScheme.error.copy(alpha = 0.6f))
					) {
						Icon(Icons.Default.Delete, null, Modifier.size(18.dp))
						Spacer(Modifier.width(8.dp))
						Text("Начать с нуля", fontWeight = FontWeight.Bold)
					}
					Spacer(Modifier.height(4.dp))
				}
			}
		}
		}
	}
	if (showResetConfirmation) {
		ServerResetConfirmDialog(
			incompleteInstall = ownership == DeploymentOwnership.IncompleteAndroidDeploy,
			onDismiss = { showResetConfirmation = false },
			onConfirm = {
				showResetConfirmation = false
				onReset()
			}
		)
	}
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ServerResetConfirmDialog(
	incompleteInstall: Boolean = false,
	onDismiss: () -> Unit,
	onConfirm: () -> Unit
) {
	BoundedAlertDialog(
		onDismissRequest = onDismiss,
		title = {
			DialogTitleWithClose(
				title = "Начать установку с нуля?",
				onDismiss = onDismiss
			)
		},
		text = {
			Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
				Text(
					if (incompleteInstall) {
						"Найденные остатки незавершённой установки TARVIS будут удалены. " +
							"Затем сервер будет заново установлен из текущих полей приложения."
					} else {
						"Текущая база TARVIS, все выданные ссылки и привязки устройств на сервере будут удалены. " +
							"Затем сервер будет заново установлен из текущих полей приложения."
					}
				)
				Text(
					(if (incompleteInstall) {
						"Найденные файлы будут сохранены для отката, если новая установка не запустится. "
					} else {
						"Перед удалением приложение создаст проверенную страховочную копию. "
					}) + "Для запуска непрерывно удерживайте кнопку 3 секунды.",
					style = MaterialTheme.typography.bodySmall,
					color = MaterialTheme.colorScheme.onSurfaceVariant
				)
				DangerousServerHoldButton(
					actionLabel = "Начать с нуля",
					enabled = true,
					modifier = Modifier.fillMaxWidth(),
					guardKey = "server-reset",
					onConfirmed = onConfirm
				)
			}
		},
		confirmButton = {}
	)
}

@Composable
private fun InstallTraceLine(label: String, present: Boolean) {
	Row(
		modifier = Modifier.fillMaxWidth(),
		verticalAlignment = Alignment.CenterVertically,
		horizontalArrangement = Arrangement.spacedBy(8.dp)
	) {
		Icon(
			imageVector = if (present) Icons.Default.CheckCircle else Icons.Default.Close,
			contentDescription = null,
			tint = if (present) WDTTColors.connected else MaterialTheme.colorScheme.onSurfaceVariant,
			modifier = Modifier.size(16.dp)
		)
		Text(
			text = label,
			style = MaterialTheme.typography.bodySmall,
			color = MaterialTheme.colorScheme.onSurface,
			modifier = Modifier.weight(1f)
		)
		Text(
			text = if (present) "найдено" else "нет",
			style = MaterialTheme.typography.bodySmall,
			color = MaterialTheme.colorScheme.onSurfaceVariant
		)
	}
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun UninstallConfirmDialog(
    onDismiss: () -> Unit,
    onConfirm: (ServerUninstallMode) -> Unit
) {
    val television = isTelevisionDevice()
    val scrollState = rememberScrollState()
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
                    modifier = Modifier
                        .padding(24.dp)
                        .fillMaxWidth()
                        .verticalScroll(scrollState)
                        .tvDpadScrollable(scrollState, television),
                    verticalArrangement = Arrangement.spacedBy(16.dp)
                ) {
                DialogTitleWithClose(
                    title = "Удаление TARVIS с сервера",
                    onDismiss = onDismiss
                )
                Text(
                    "Выберите, нужно ли оставить данные для последующей установки. Каждое действие запускается только после непрерывного удержания кнопки в течение 3 секунд.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                ServerBackupPanel {
                    Text("Удалить сервер, сохранить данные", fontWeight = FontWeight.Bold)
                    Text(
                        "Служба, бинарник, интерфейс и правила TARVIS будут удалены. База клиентов, привязки, ключи и настройки останутся в защищённом каталоге и будут распознаны при следующей установке.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    DangerousServerHoldButton(
                        actionLabel = "Удалить сервер, сохранить данные",
                        enabled = true,
                        guardKey = "server-uninstall-preserve",
                        buttonWidthFraction = 1f,
                        actionLabelMaxLines = 2,
                        onConfirmed = { onConfirm(ServerUninstallMode.PreserveData) },
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                ServerBackupPanel {
                    Text(
                        "Удалить полностью",
                        fontWeight = FontWeight.Bold,
                        color = MaterialTheme.colorScheme.error
                    )
                    Text(
                        "Будут безвозвратно удалены сервер TARVIS, база клиентов, все выданные ссылки, привязки устройств, ключи и настройки. После этого установка начнётся как на чистом сервере.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    DangerousServerHoldButton(
                        actionLabel = "Удалить полностью",
                        enabled = true,
                        guardKey = "server-uninstall-all",
                        buttonWidthFraction = 1f,
                        onConfirmed = { onConfirm(ServerUninstallMode.RemoveAll) },
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                Spacer(Modifier.height(4.dp))
            }
        }
    }
}
}

@Composable
private fun ServerMigrationNoticeCard(profileName: String) {
    AppSectionCard(
        containerColor = MaterialTheme.colorScheme.tertiaryContainer.copy(alpha = 0.72f),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.Top
        ) {
            Icon(
                Icons.Default.CloudUpload,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onTertiaryContainer,
                modifier = Modifier.size(22.dp)
            )
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    "Нужно обновить серверную часть",
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = FontWeight.Bold,
                    color = MaterialTheme.colorScheme.onTertiaryContainer
                )
                Text(
                    "Для профиля «${profileName}» выберите «Установить» → «Обновить сервер» → «Обновить с сохранением». После успешного обновления это напоминание исчезнет.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onTertiaryContainer
                )
            }
        }
    }
}
