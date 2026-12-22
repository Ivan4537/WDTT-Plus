package com.wdtt.plus.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.wdtt.plus.SettingsStore
import com.wdtt.plus.WdttDeepLink
import java.security.MessageDigest

@Composable
internal fun ServerConnectionAddressNotice(
    settingsStore: SettingsStore,
    profileIndex: Int,
    sshHost: String,
    connectMode: Boolean,
) {
    val snapshot by settingsStore.activeTunnelProfileContentUiSnapshot.collectAsStateWithLifecycle()
    val address = snapshot?.takeIf { it.profileIndex == profileIndex }?.let {
        serverTunnelAddressPresentation(sshHost, it.peer, it.manualPortsEnabled,
            it.serverDtlsPort, it.linkMode, it.link)
    }
    if (address?.differsFromSsh == true) {
        val action = if (connectMode) "нажмите «Подключиться»."
            else "выберите «Подключить» и нажмите «Подключиться»."
        Text("SSH: ${sshHost.trim()}. В VPN-профиле сохранён ${address.host}. " +
            "Чтобы получить и применить настройки сервера, $action",
            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

internal data class ServerTunnelAddressPresentation(
    val endpoint: String,
    val differsFromSsh: Boolean,
    val host: String = "",
)

internal fun serverTunnelAddressPresentation(
    sshHost: String,
    peer: String,
    manualPorts: Boolean,
    dtlsPort: Int,
    linkMode: Boolean,
    link: String,
): ServerTunnelAddressPresentation {
    val parts = if (linkMode) {
        WdttDeepLink.validate(link, allowMissingHashes = true, ignoreHashes = true).parts
            ?: return ServerTunnelAddressPresentation("ссылка требует проверки", false)
    } else null
    val host = parts?.host ?: peer.trim()
    if (host.isBlank()) return ServerTunnelAddressPresentation("не настроено", false)
    val port = parts?.dtlsPort ?: if (manualPorts) dtlsPort else 56000
    return ServerTunnelAddressPresentation(
        endpoint = "$host:$port",
        differsFromSsh = sshHost.isNotBlank() && !host.equals(sshHost.trim(), ignoreCase = true),
        host = host,
    )
}

// Scopes transient presentation only. Never use this key for authentication.
internal fun serverAccessPresentationKey(
    host: String,
    user: String,
    port: Int,
    authMode: String,
    password: String,
    privateKey: String,
    keyPassphrase: String,
): String {
    val digest = MessageDigest.getInstance("SHA-256")
    listOf(host.trim(), user.ifBlank { "root" }, port.toString(), authMode,
        password, privateKey, keyPassphrase).forEach { value ->
        val bytes = value.toByteArray(Charsets.UTF_8)
        for (shift in 24 downTo 0 step 8) digest.update((bytes.size ushr shift).toByte())
        digest.update(bytes)
    }
    return digest.digest().joinToString("") { "%02x".format(it) }
}

internal data class ServerConnectionActionMessage(val targetKey: String, val text: String) {
    fun forTarget(currentTargetKey: String): String = text.takeIf { targetKey == currentTargetKey }.orEmpty()
}
