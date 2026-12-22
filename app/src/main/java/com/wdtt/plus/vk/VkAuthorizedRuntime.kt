package com.wdtt.plus.vk

import android.annotation.SuppressLint
import android.content.Context
import android.content.MutableContextWrapper
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.Uri
import android.net.http.SslError
import android.webkit.CookieManager
import android.webkit.PermissionRequest
import android.webkit.SslErrorHandler
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebResourceError
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlin.coroutines.resume
import okhttp3.OkHttpClient
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.util.UUID

/** All account-bearing requests execute here, on the device's non-VPN Network. */
@androidx.annotation.MainThread
internal class VkAuthorizedRuntime private constructor(private val context: Context, val profile: Int) {
    companion object {
        private var instance: VkAuthorizedRuntime? = null
        fun get(context: Context, profile: Int): VkAuthorizedRuntime {
            require(profile in 0..2)
            check(android.app.Application.getProcessName() == context.packageName + ":vk_authorized_p$profile")
            return instance?.also { check(it.profile == profile) }
                ?: VkAuthorizedRuntime(context.applicationContext, profile).also { instance = it }
        }

        fun readLoginDiagnostic(context: Context, profile: Int, owner: String): JSONObject {
            require(profile in 0..2)
            check(android.app.Application.getProcessName() == context.packageName + ":vk_authorized_p$profile")
            // Do not construct a runtime: its initialization recovers the ledger
            // and migrates account state. A report only reads retained timings.
            val state = instance?.takeIf { it.profile == profile }?.data
                ?: VkAuthorizedStore(context.applicationContext, profile).load(readOnly = true)
            return VkAuthorizedProtocol.loginDiagnosticForOwner(state, owner)
        }
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val mutex = Mutex()
    private val store = VkAuthorizedStore(context, profile)
    private val data = store.load()
    private val problems = VkAuthorizedProblems(data.optString("status"))
    val problemRevision = MutableStateFlow(problems.revision)
    val presentation = MutableStateFlow(JSONObject())
    val showWeb = MutableStateFlow(false)
    val webLoading = MutableStateFlow(false)
    val webCompleting = MutableStateFlow(false)
    val webHost = MutableStateFlow("")
    val webNetwork = MutableStateFlow("")
    var foreground = false
    var webView: WebView? = null
        private set
    private var network: Network? = null
    private var http: OkHttpClient? = null
    private var route = ""
    private var bootstrap: CompletableDeferred<JSONObject>? = null
    private var loginCompletionJob: kotlinx.coroutines.Job? = null
    private var loginReturnOpened = false
    private var refreshingAccess = false
    private var forceTokenRefresh = false
    private var nonce = ""
    private var scriptSent = false
    private var sessionCaptureScript: androidx.webkit.ScriptHandler? = null
    private var cookieFlushJob: kotlinx.coroutines.Job? = null
    private var cookieFlushRequested = false
    private fun flushCookies() {
        cookieFlushRequested = true
        if (cookieFlushJob?.isActive == true) return
        val cookies = CookieManager.getInstance()
        // flush() blocks on disk IO. It must not hold the UI thread, token
        // acceptance, or the user's first explicit Calls request.
        cookieFlushJob = scope.launch {
            do {
                cookieFlushRequested = false
                withContext(Dispatchers.IO) { runCatching { cookies.flush() } }
            } while (cookieFlushRequested)
        }
    }
    private var loginTraceStartedAt = 0L
    private fun traceLogin(stage: String) {
        val elapsed = android.os.SystemClock.elapsedRealtime() - loginTraceStartedAt
        data.optJSONObject("login_timing")?.let { if (!it.has(stage)) it.put(stage, elapsed.coerceAtLeast(0)) }
        android.util.Log.i("VkAuthorizedWeb", "login stage=$stage elapsed_ms=$elapsed")
    }
    private var webActive = false
    private var webContext: MutableContextWrapper? = null
    private var uiContext: Context = context
    private var directCallback: ConnectivityManager.NetworkCallback? = null
    private var environmentCallback: ConnectivityManager.NetworkCallback? = null
    private val directNetworks = mutableSetOf<Network>()
    private var pendingAccount: JSONObject? = null
    private var captchaProof = ""
    private var captchaNonce = ""
    private var avatarJob: kotlinx.coroutines.Job? = null
    private var avatarGeneration = 0L
    private val ledger = VkAuthorizedLedger(data) { save() }
    private val sessionRecovery = VkAuthorizedSessionRecovery(data) { save() }
    private val checks = VkAuthorizedChecks()
    private val checkBatchMutex = Mutex()

    fun observeCheckEpoch(epoch: String) { checks.scope(epoch, data.optLong("uid")); publish() }

    init {
        ledger.recoverServerFailures()
        if (VkAuthorizedProtocol.upgradeJoinContract(data)) save() else publish()
    }

    private fun save() { store.save(data); publish() }
    private fun publish() { presentation.value = snapshot() }
    private fun pools(): JSONObject = data.optJSONObject("pools") ?: JSONObject().also { data.put("pools", it) }
    private fun pool(): List<String> {
        val uid = data.optLong("uid")
        val received = data.optJSONArray("attempts") ?: JSONArray()
        val recovered = (0 until received.length()).map(received::getJSONObject).filter {
            it.optLong("owner") == uid && it.optString("phase") == "received"
        }.map { it.optString("hash") }.filter(com.wdtt.plus.VkJoinLink::isValidHash)
        return (VkAuthorizedProtocol.links(pools().optJSONArray(uid.toString())) + recovered).distinct().take(4)
    }
    fun snapshot(): JSONObject = JSONObject().put("name", data.optString("name"))
        .put("avatar", if (data.optBoolean("logout_pending")) "" else data.optString("avatar"))
        .put("uid", data.optLong("uid")).put("status", if (data.optBoolean("logout_pending")) "LOGOUT_PENDING"
            else problems.visible(data.optString("status")).takeUnless { it in VkAuthorizedProtocol.accessCodes }.orEmpty())
        .put("page_issue", if (data.optBoolean("logout_pending")) "" else problems.pageFailure)
        .put("access_issue", VkAuthorizedProtocol.accessIssue(data, System.currentTimeMillis()).orEmpty())
        .put("connection_access_issue", VkAuthorizedProtocol.connectionAccessIssue(data, System.currentTimeMillis()).orEmpty())
        .put("access_expires", data.optLong("api_expires"))
        .put("pause_until", data.optLong("pause_until"))
        .put("access_ready", VkAuthorizedProtocol.sessionIssue(data, System.currentTimeMillis()) == null)
        .put("calls_saved", (data.optJSONObject("sdk")?.length() ?: 0) > 0)
        .put("hash_checks", checks.snapshot(System.currentTimeMillis()))
        .put("check_batch", checks.batch(System.currentTimeMillis()))
        .put("check_access_issue", data.optString("check_access_issue").takeIf { VkAuthorizedProtocol.accessIssue(data, System.currentTimeMillis()) != null }.orEmpty())
        .put("links", JSONArray(pool())).put("revision", data.optLong("revision"))
        .put("profile_links", if (data.optLong("published_owner") == data.optLong("uid"))
            data.optJSONArray("published_links") ?: JSONArray() else JSONArray())
        .put("blocked_creation", ledger.blocked(data.optLong("uid"))).put("owner", data.optString("owner"))
        .put("renew_pending", data.optJSONObject("sdk_pending")?.keys()?.asSequence()
            ?.any { it.toIntOrNull()?.let(sessionRecovery::uncertain) == true } == true)
        .put("session_recovery", JSONObject()
            .put("waiting", data.optJSONObject("sdk_expired")?.keys()?.asSequence()
                ?.count { it.toIntOrNull()?.let { group -> !sessionRecovery.uncertain(group) } == true } ?: 0)
            .put("last_success", data.optLong("sdk_recovered_at")))
        .put("pending_name", pendingAccount?.optString("name").orEmpty())
        .put("login_timing", data.optJSONObject("login_timing") ?: JSONObject())
        .put("last_creation", data.optJSONObject("last_creation") ?: JSONObject())

    suspend fun prepare(owner: String) = mutex.withLock {
        require(owner.matches(Regex("[a-f0-9]{64}")))
        if (data.optString("owner") != owner) {
            // A replaced VPN profile must never inherit the old profile's account.
            data.put("logout_pending", true); save()
            cancelAvatar()
            clearWeb()
            data.keys().asSequence().toList().forEach(data::remove)
            data.put("owner", owner)
            VkAuthorizedProtocol.upgradeJoinContract(data)
            save()
        } else if (data.optBoolean("logout_pending")) {
            finishLogout()
        }
    }

    private suspend fun selectNetwork() {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val preferred = cm.activeNetwork?.takeIf { it in directNetworks }
        val candidate = (preferred ?: network)?.takeIf { value -> value in directNetworks && cm.getNetworkCapabilities(value)?.let {
            it.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                it.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        } == true } ?: awaitDirectNetwork(cm)
        if (network == candidate && http != null) return
        checks.clear()
        webNetwork.value = when {
            cm.getNetworkCapabilities(candidate)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true -> "Wi-Fi"
            cm.getNetworkCapabilities(candidate)?.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) == true -> "Мобильная сеть"
            else -> "Прямая сеть"
        }
        // A previous login may have pinned this process to a now-lost network.
        // Move that binding directly to the new physical network BEFORE creating
        // sockets; never unbind to a possibly active VPN as a fallback.
        if (cm.boundNetworkForProcess != null && cm.boundNetworkForProcess != candidate) {
            val moved = try { cm.bindProcessToNetwork(candidate) }
            catch (e: Exception) { throw VkAuthorizedFailure(VkAuthorizedProtocol.networkFailure(e)) }
            if (!moved) throw VkAuthorizedFailure("NETWORK_BLOCKED")
        }
        // HTTP uses explicit sockets. Do not require process-wide WebView binding
        // just to reuse a Calls session while the VPN is running.
        val selected = VkHttp.client(candidate)
        try { withContext(Dispatchers.IO) { VkHttp.checkSocketAccess(selected) } }
        catch (e: Exception) {
            selected.connectionPool.evictAll()
            if (e is kotlinx.coroutines.CancellationException) throw e
            throw VkAuthorizedFailure(VkAuthorizedProtocol.networkFailure(e))
        }
        // The callback may have lost or blocked this Network during the IO
        // preflight. Never publish that stale selection afterward.
        val caps = cm.getNetworkCapabilities(candidate)
        if (candidate !in directNetworks || caps?.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN) != true ||
            !caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) {
            selected.connectionPool.evictAll()
            throw VkAuthorizedFailure("NETWORK_CHANGED")
        }
        http?.connectionPool?.evictAll()
        network = candidate; http = selected
        val boot = android.provider.Settings.Global.getInt(context.contentResolver,
            android.provider.Settings.Global.BOOT_COUNT, -1)
        route = "$boot:${candidate.networkHandle}"
    }

    private suspend fun awaitDirectNetwork(cm: ConnectivityManager): Network {
        directCallback?.let { runCatching { cm.unregisterNetworkCallback(it) } }
        directNetworks.clear()
        val ready = CompletableDeferred<Network>()
        val gates = mutableMapOf<Network, NativeVkNetworkGate<Network>>()
        var blocked = false
        val callback = object : ConnectivityManager.NetworkCallback() {
            private fun complete(value: Network) {
                if (gates[value]?.ready(value) == true) {
                    directNetworks.add(value)
                    if (!ready.isCompleted) {
                        // A cellular callback can arrive before the current Wi-Fi.
                        // Prefer the system's physical default once snapshots settle.
                        scope.launch {
                            delay(120)
                            val preferred = cm.activeNetwork?.takeIf { it in directNetworks }
                            val selected = preferred ?: directNetworks.firstOrNull {
                                cm.getNetworkCapabilities(it)?.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED) == true
                            } ?: directNetworks.firstOrNull()
                            if (!ready.isCompleted && selected != null) ready.complete(selected)
                        }
                    }
                } else directNetworks.remove(value)
            }
            override fun onAvailable(value: Network) {
                directNetworks.remove(value)
                gates[value] = NativeVkNetworkGate<Network>(android.os.Build.VERSION.SDK_INT >= 29).also { it.available(value) }
            }
            override fun onCapabilitiesChanged(value: Network, caps: NetworkCapabilities) {
                gates[value]?.capabilities(value, caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN),
                    caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)); complete(value)
            }
            override fun onLinkPropertiesChanged(value: Network, properties: android.net.LinkProperties) {
                gates[value]?.linkProperties(value); complete(value)
            }
            override fun onBlockedStatusChanged(value: Network, isBlocked: Boolean) {
                gates[value]?.blocked(value, isBlocked); blocked = blocked || isBlocked; complete(value)
                if (isBlocked && network == value) {
                    checks.clear(); publish()
                    network = null; http?.dispatcher?.cancelAll(); http?.connectionPool?.evictAll(); http = null
                    bootstrap?.completeExceptionally(VkAuthorizedFailure("NETWORK_BLOCKED"))
                }
            }
            override fun onLost(value: Network) {
                gates.remove(value)
                directNetworks.remove(value)
                if (network == value) {
                    checks.clear(); publish()
                    network = null; http?.dispatcher?.cancelAll(); http?.connectionPool?.evictAll(); http = null
                    bootstrap?.completeExceptionally(VkAuthorizedFailure("NETWORK_CHANGED"))
                }
            }
        }
        directCallback = callback
        try {
            // Callback snapshots avoid the transient allNetworks/capabilities gap
            // when another VPN is established. Never select its VPN Network.
            cm.registerNetworkCallback(NetworkRequest.Builder()
                .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), callback,
                android.os.Handler(android.os.Looper.getMainLooper()))
            return try { withTimeout(5_000) { ready.await() } }
            catch (_: kotlinx.coroutines.TimeoutCancellationException) {
                throw VkAuthorizedFailure(if (blocked) "NETWORK_BLOCKED" else "NETWORK_REQUIRED")
            }
        } finally {
            if (!ready.isCompleted || ready.isCancelled) {
                runCatching { cm.unregisterNetworkCallback(callback) }
                if (directCallback === callback) directCallback = null
            }
        }
    }

    fun resumeUi() {
        foreground = true
        publish()
        if (webActive && webView != null) showWeb.value = true
    }

    fun beginUiOperation() { resetTransientProblem() }

    private fun resetTransientProblem(networkOnly: Boolean = false) {
        problems.reset(data.optString("status"), networkOnly)
        problemRevision.value = problems.revision
        publish()
    }

    private fun observeNetworkEnvironment() {
        if (environmentCallback != null) return
        val cm = context.getSystemService(ConnectivityManager::class.java)
        // Observe VPN appearance/disappearance too, without selecting its route
        // or making a socket/provider request. Initial snapshots are not recovery.
        val changes = VkAuthorizedNetworkChanges(runCatching { cm.allNetworks.toSet() }.getOrDefault(emptySet()))
        val callback = object : ConnectivityManager.NetworkCallback() {
            private fun changed(value: Boolean) { if (value) resetTransientProblem(networkOnly = true) }
            override fun onAvailable(value: Network) { changed(changes.available(value)) }
            override fun onCapabilitiesChanged(value: Network, caps: NetworkCapabilities) {
                changed(changes.capabilities(value, listOf(
                    caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET),
                    caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN),
                    caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN),
                    caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI),
                    caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR))))
            }
            override fun onLinkPropertiesChanged(value: Network, properties: android.net.LinkProperties) {
                changed(changes.links(value, listOf(properties.interfaceName, properties.dnsServers.toList(),
                    properties.routes.toList(), properties.linkAddresses.toList(), properties.httpProxy,
                    if (android.os.Build.VERSION.SDK_INT >= 29) properties.mtu else null,
                    if (android.os.Build.VERSION.SDK_INT >= 28) properties.privateDnsServerName else null)))
            }
            override fun onBlockedStatusChanged(value: Network, blocked: Boolean) { changed(changes.blocked(value, blocked)) }
            override fun onLost(value: Network) { changed(changes.lost(value)) }
        }
        try {
            cm.registerNetworkCallback(NetworkRequest.Builder()
                .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), callback,
                android.os.Handler(android.os.Looper.getMainLooper()))
            environmentCallback = callback
        } catch (_: Exception) {
            // Observation failure must not invent a VK outage or block explicit login.
            android.util.Log.w("VkAuthorizedWeb", "network environment observation unavailable")
        }
    }

    fun attachUi(activity: android.app.Activity) {
        uiContext = activity; webContext?.baseContext = activity
        resetTransientProblem()
        observeNetworkEnvironment()
    }
    fun detachUi(activity: android.app.Activity) {
        if (uiContext === activity) {
            (webView?.parent as? android.view.ViewGroup)?.removeView(webView)
            cancelLogin(); uiContext = context; webContext?.baseContext = context
        }
    }

    private fun pinWebNetwork() {
        val direct = network ?: throw VkAuthorizedFailure("NETWORK_REQUIRED")
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val pinned = try { cm.boundNetworkForProcess == direct || cm.bindProcessToNetwork(direct) }
        catch (e: Exception) { throw VkAuthorizedFailure(VkAuthorizedProtocol.networkFailure(e)) }
        if (!pinned) throw VkAuthorizedFailure("NETWORK_BLOCKED")
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun ensureWeb(): WebView {
        webView?.let { return it }
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)) {
            throw VkAuthorizedFailure("WEBVIEW_REQUIRED")
        }
        val pageContext = MutableContextWrapper(uiContext).also { webContext = it }
        val view = WebView(pageContext)
        view.setRendererPriorityPolicy(WebView.RENDERER_PRIORITY_IMPORTANT, false)
        view.settings.apply {
            javaScriptEnabled = true; domStorageEnabled = true
            allowFileAccess = false; allowContentAccess = false
            javaScriptCanOpenWindowsAutomatically = false; setSupportMultipleWindows(false)
            mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
            // Honour the site's cache headers, including its versioned public JS.
            // API requests still use no-store; logout clears this profile's web data.
            cacheMode = WebSettings.LOAD_DEFAULT
            useWideViewPort = true; loadWithOverviewMode = true
            setSupportZoom(true); builtInZoomControls = true; displayZoomControls = false
            // The official mobile root exposes the same session API. Keep the
            // normal mobile UA and viewport throughout the redirect chain.
            textZoom = 100
        }
        CookieManager.getInstance().setAcceptCookie(true)
        // VK ID can be embedded across vk.ru/vk.com. This jar is already
        // isolated from every other profile and from the main app process.
        CookieManager.getInstance().setAcceptThirdPartyCookies(view, true)
        WebViewCompat.addWebMessageListener(view, "WdttAuthorizedSession", setOf("https://calls.vk.ru")) {
                _, message, origin, mainFrame, _ ->
            if (!mainFrame || origin.toString().removeSuffix("/") != "https://calls.vk.ru" ||
                !webActive || !VkAuthorizedProtocol.loginReturnPage(view.url.orEmpty())) return@addWebMessageListener
            if (message.data.orEmpty().length > 17_000) return@addWebMessageListener
            val json = runCatching { JSONObject(message.data.orEmpty()) }.getOrNull() ?: return@addWebMessageListener
            if (json.optString("nonce") != nonce || nonce.isEmpty()) return@addWebMessageListener
            if (json.optString("stage") == "return_ready") {
                // This notification carries no credential. The official return
                // already has an authenticated session API; images/analytics need
                // not finish before opening our fixed canonical capture document.
                if (!VkAuthorizedProtocol.sessionPage(view.url.orEmpty()) && !loginReturnOpened && bootstrap?.isActive == true) {
                    loginReturnOpened = true; scriptSent = false
                    traceLogin("return_ready")
                    view.loadUrl(VkAuthorizedProtocol.HOME)
                }
                return@addWebMessageListener
            }
            // Credentials and final errors are accepted on the canonical document
            // only. OAuth queries/fragments never become a token capture surface.
            if (!VkAuthorizedProtocol.sessionPage(view.url.orEmpty())) return@addWebMessageListener
            if (json.optString("stage") in setOf("capture_started", "site_ready")) {
                traceLogin(json.getString("stage"))
                return@addWebMessageListener
            }
            android.util.Log.i("VkAuthorizedWeb", "login result=${if (json.has("error")) "rejected" else "received"}")
            traceLogin("session_reply")
            bootstrap?.complete(json)
        }
        if (WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) {
            WebViewCompat.addWebMessageListener(view, "WDTTApiCaptchaResult", VkCaptchaPolicy.origins) {
                    source, message, origin, mainFrame, reply ->
                if (source !== view || !mainFrame || !foreground || captchaNonce.isEmpty() ||
                    !VkCaptchaPolicy.trustedOrigin(origin.toString())) return@addWebMessageListener
                val raw = message.data.orEmpty()
                if (raw.length > 17000) return@addWebMessageListener
                val json = runCatching { JSONObject(raw) }.getOrNull() ?: return@addWebMessageListener
                val pending = data.optJSONObject("captcha") ?: return@addWebMessageListener
                val challenge = VkApiCaptcha.parse(pending.optJSONObject("response") ?: JSONObject()) ?: return@addWebMessageListener
                if (json.optString("page") == challenge.url) {
                    reply.postMessage(JSONObject().put("observe", captchaNonce).toString())
                } else if (json.optString("nonce") == captchaNonce && VkApiCaptcha.validProof(json.optString("proof"))) {
                    captchaProof = json.optString("proof")
                    captchaNonce = ""
                    // Closing a completed challenge does not retry the protected
                    // API operation or create a call. The user's next action does.
                    data.put("status", "").put("pause_until", 0L); save()
                    closeWebDocument()
                }
            }
            WebViewCompat.addDocumentStartJavaScript(view, VkApiCaptcha.completionScript, VkCaptchaPolicy.origins)
        }
        view.webChromeClient = object : android.webkit.WebChromeClient() {
            override fun onPermissionRequest(request: PermissionRequest) = request.deny()
            override fun onProgressChanged(view: WebView, progress: Int) {
                if (view === webView && webActive) webLoading.value = progress < 100
            }
        }
        view.webViewClient = object : WebViewClient() {
            private fun stopUnexpectedLogin(url: String): Boolean {
                if (refreshingAccess && bootstrap?.isActive == true && Uri.parse(url).host in setOf("id.vk.ru", "id.vk.com")) {
                    failWeb("WEB_LOGIN_REQUIRED")
                    return true
                }
                return !VkAuthorizedProtocol.trustedPage(url)
            }
            override fun shouldOverrideUrlLoading(v: WebView, r: WebResourceRequest): Boolean =
                r.isForMainFrame && stopUnexpectedLogin(r.url.toString())

            @Deprecated("Legacy callback")
            override fun shouldOverrideUrlLoading(v: WebView, url: String): Boolean = stopUnexpectedLogin(url)

            override fun shouldInterceptRequest(v: WebView, r: WebResourceRequest): WebResourceResponse? {
                if (r.url.scheme !in setOf("https", "data", "blob")) {
                    return WebResourceResponse("text/plain", "UTF-8", ByteArrayInputStream(ByteArray(0)))
                }
                return null
            }
            override fun onReceivedSslError(v: WebView, h: SslErrorHandler, e: SslError) {
                h.cancel()
                if (v === webView && webActive && NativeVkSslPolicy.isMainFrameFailure(v.url.orEmpty(), e.url)) failWeb("TLS")
            }
            override fun onPageStarted(v: WebView, url: String, icon: android.graphics.Bitmap?) {
                if (v !== webView || !webActive) return
                webHost.value = Uri.parse(url).host.orEmpty(); webLoading.value = true
                if (refreshingAccess && webHost.value in setOf("id.vk.ru", "id.vk.com")) {
                    failWeb("WEB_LOGIN_REQUIRED"); return
                }
                if (bootstrap?.isActive == true) {
                    webCompleting.value = VkAuthorizedProtocol.loginReturnPage(url)
                    if (webCompleting.value) { traceLogin("return_started"); watchLoginCompletion(v) }
                    else { loginCompletionJob?.cancel(); loginCompletionJob = null }
                }
                if (foreground) showWeb.value = true
            }
            override fun onPageCommitVisible(v: WebView, url: String) {
                if (v === webView && webActive) {
                    v.requestLayout(); v.invalidate()
                    // Analytics/images may hold onPageFinished indefinitely. The
                    // committed official document is enough to wait for its session API.
                    captureLoginSession(v, url)
                }
            }
            override fun onPageFinished(v: WebView, url: String) {
                if (v !== webView || !webActive || v.url != url) return
                webLoading.value = false
                flushCookies()
                val isReturn = VkAuthorizedProtocol.loginReturnPage(url)
                android.util.Log.i("VkAuthorizedWeb", "page host=${Uri.parse(url).host.orEmpty()} return=$isReturn canonical=${VkAuthorizedProtocol.sessionPage(url)}")
                if (isReturn && bootstrap?.isActive == true && !scriptSent && !loginReturnOpened &&
                    !VkAuthorizedProtocol.sessionPage(url)) {
                    // Finish the official VK ID return on one fixed, read-only
                    // Calls document. Do not retain OAuth query/fragment routing
                    // or display the marketing landing as the login result.
                    loginReturnOpened = true
                    webCompleting.value = true
                    v.loadUrl(VkAuthorizedProtocol.HOME)
                    return
                }
                if (!VkAuthorizedProtocol.sessionPage(url)) {
                    if (url.contains("challenge", true) || url.contains("captcha", true)) {
                        setStatus("CAPTCHA_REQUIRED"); showWeb.value = foreground
                        if (!foreground) bootstrap?.completeExceptionally(VkAuthorizedFailure("CAPTCHA_REQUIRED"))
                    }
                    return
                }
                captureLoginSession(v, url)
            }
            override fun onReceivedError(v: WebView, r: WebResourceRequest, e: WebResourceError) {
                if (v !== webView || !webActive || r.url.scheme != "https") return
                // Navigation cancellation during the VK ID redirect is not a failed login.
                if (e.description.toString().contains("ERR_ABORTED")) return
                val host = r.url.host.orEmpty()
                android.util.Log.w("VkAuthorizedWeb", "resource host=$host code=${e.errorCode} main=${r.isForMainFrame}")
                if (!r.isForMainFrame || !VkAuthorizedProtocol.trustedPage(r.url.toString())) return
                failWeb(when (e.errorCode) {
                    ERROR_HOST_LOOKUP -> "NETWORK_DNS"
                    ERROR_FAILED_SSL_HANDSHAKE -> "TLS"
                    ERROR_TIMEOUT -> "TIMEOUT"
                    else -> "WEB_NETWORK"
                })
            }
            override fun onReceivedHttpError(v: WebView, r: WebResourceRequest, response: WebResourceResponse) {
                if (v === webView && webActive && r.isForMainFrame) {
                    android.util.Log.w("VkAuthorizedWeb", "page HTTP ${response.statusCode}")
                    failWeb("WEB_HTTP")
                }
            }
            override fun onRenderProcessGone(v: WebView, detail: RenderProcessGoneDetail): Boolean {
                val current = v === webView
                val code = VkAuthorizedProtocol.rendererFailure(current, webActive, detail.didCrash())
                android.util.Log.w("VkAuthorizedWeb", "renderer crash=${detail.didCrash()} active=${code != null}")
                if (current) { webView = null; webContext = null }
                (v.parent as? android.view.ViewGroup)?.removeView(v); v.destroy()
                // Reclaiming a closed/blank or superseded document is not a
                // failed login and must not overwrite network/captcha/account state.
                if (code != null) failWeb(code)
                return true
            }
        }
        webView = view
        return view
    }

    private fun setStatus(code: String) {
        problems.recorded(); problemRevision.value = problems.revision
        data.put("status", code); save()
    }

    private fun watchLoginCompletion(view: WebView) {
        if (loginCompletionJob?.isActive == true) return
        val pending = bootstrap ?: return
        val attempt = nonce
        loginCompletionJob = scope.launch {
            delay(45_000)
            if (webView === view && webActive && bootstrap === pending && pending.isActive && nonce == attempt) {
                failWeb("WEB_SESSION_TIMEOUT")
            }
        }
    }

    private fun captureLoginSession(view: WebView, url: String) {
        if (view !== webView || !webActive || view.url != url || !VkAuthorizedProtocol.loginReturnPage(url) ||
            scriptSent || bootstrap?.isActive != true) return
        scriptSent = true
        webCompleting.value = true
        watchLoginCompletion(view)
        android.util.Log.i("VkAuthorizedWeb", "session capture script submitted")
        // Reuse the official site's existing session. No password/cookie extraction,
        // automatic retry or alternative login protocol is involved.
        view.evaluateJavascript(VkAuthorizedProtocol.sessionScript(nonce, forceTokenRefresh), null)
        traceLogin("script_injected")
    }

    private fun failWeb(code: String) {
        closeWebDocument()
        if (bootstrap?.isCompleted == false) bootstrap?.completeExceptionally(VkAuthorizedFailure(code))
        else {
            // A challenge page can fail after showCaptcha() has returned. Keep
            // CAPTCHA_REQUIRED and the paused protected operation intact so the
            // user can reopen the challenge rather than bypass its action gate.
            problems.documentFailed(code); problemRevision.value = problems.revision
            publish()
        }
    }

    fun cancelLogin() {
        closeWebDocument()
        bootstrap?.cancel(); bootstrap = null; nonce = ""; scriptSent = false
        captchaNonce = ""
    }

    private fun invalidateWebAttempt() {
        webView?.evaluateJavascript("delete window.__wdttAuthorizedAttempt;", null)
    }

    private fun closeWebDocument() {
        loginCompletionJob?.cancel(); loginCompletionJob = null
        sessionCaptureScript?.remove(); sessionCaptureScript = null
        invalidateWebAttempt()
        webActive = false; showWeb.value = false; webLoading.value = false; webCompleting.value = false
        webView?.let { view ->
            // Keep the isolated cookie session, but discard the document and
            // its timers, pending scripts and credential fields when hidden.
            flushCookies()
            view.stopLoading()
            if (view.url != "about:blank") view.loadUrl("about:blank")
        }
    }

    private suspend fun awaitWebLayout(view: WebView) {
        // VK ID chooses its responsive layout during startup. Loading a detached
        // 0x0 WebView can leave its form outside the visible viewport.
        withTimeout(8_000) {
            suspendCancellableCoroutine { continuation ->
                val observer = view.viewTreeObserver
                val listener = object : android.view.ViewTreeObserver.OnGlobalLayoutListener {
                    override fun onGlobalLayout() {
                        if (view.isAttachedToWindow && view.width > 0 && view.height > 0 && continuation.isActive) {
                            if (view.viewTreeObserver.isAlive) view.viewTreeObserver.removeOnGlobalLayoutListener(this)
                            continuation.resume(Unit)
                        }
                    }
                }
                observer.addOnGlobalLayoutListener(listener)
                continuation.invokeOnCancellation {
                    view.post { if (view.viewTreeObserver.isAlive) view.viewTreeObserver.removeOnGlobalLayoutListener(listener) }
                }
                listener.onGlobalLayout()
            }
        }
    }

    private suspend fun bootstrapSession(login: Boolean): JSONObject {
        loginTraceStartedAt = android.os.SystemClock.elapsedRealtime()
        data.put("login_timing", JSONObject().put("at", System.currentTimeMillis()))
        selectNetwork()
        pinWebNetwork()
        traceLogin("network_ready")
        // Each explicit login starts a clean document/renderer attachment. The
        // profile-isolated cookie jar survives; stale callbacks cannot close it.
        webView?.let { old ->
            webView = null
            (old.parent as? android.view.ViewGroup)?.removeView(old)
            old.stopLoading(); old.destroy()
        }
        val view = ensureWeb()
        val wait = CompletableDeferred<JSONObject>()
        bootstrap?.cancel(); bootstrap = wait
        nonce = UUID.randomUUID().toString(); scriptSent = false
        // A normal login can reuse the token prepared by the official page.
        // Only an explicit access refresh / rejected token bypasses that cache.
        forceTokenRefresh = !login || data.optBoolean("api_invalid") || data.optBoolean("web_login_required") ||
            data.optString("status") in VkAuthorizedProtocol.accountBlocks ||
            VkAuthorizedProtocol.accountRecoveryRequired(data.optString("status"))
        if (WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) {
            // Start waiting as soon as the canonical document exists, rather than
            // after its images, analytics and render/commit callbacks have finished.
            sessionCaptureScript = WebViewCompat.addDocumentStartJavaScript(view,
                VkAuthorizedProtocol.sessionScript(nonce, forceTokenRefresh), setOf("https://calls.vk.ru"))
        }
        loginReturnOpened = false
        webActive = true; webLoading.value = true; webHost.value = "calls.vk.ru"
        refreshingAccess = !login
        // Even a cookie-based refresh needs a measured, attached mobile WebView.
        // It is foreground-only and never opens VK ID without another user action.
        showWeb.value = foreground
        webCompleting.value = !login
        return try {
            awaitWebLayout(view)
            if (bootstrap !== wait || !wait.isActive || !webActive || !foreground) {
                throw kotlinx.coroutines.CancellationException("Login cancelled before navigation")
            }
            view.loadUrl(if (login) VkAuthorizedProtocol.LOGIN else VkAuthorizedProtocol.HOME)
            traceLogin("navigation_started")
            withTimeout(if (foreground && login) 600_000L else 35_000L) { wait.await() }
        } finally {
            if (bootstrap === wait) { closeWebDocument(); bootstrap = null; nonce = ""; traceLogin("document_closed") }
            refreshingAccess = false
        }
    }

    private suspend fun acceptSession(json: JSONObject, accountConfirmed: Boolean = false) {
        if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
        json.optString("error").takeIf(String::isNotBlank)?.let { throw VkAuthorizedFailure(it) }
        val token = json.optString("token")
        require(token.length in 1..8192 && token.none(Char::isISOControl))
        val uid = json.getString("uid").toLong(); require(uid > 0)
        val verified = rawApi("users.get", mapOf("access_token" to token, "fields" to "photo_100,has_photo"))
        traceLogin("identity_verified")
        val account = VkAccountIdentity.fromApi(verified)
        if (account.id != uid) throw VkAuthorizedFailure("ACCOUNT_CHANGED")
        val candidate = JSONObject(json.toString()).put("name", account.name)
        if (data.optLong("uid") > 0 && data.optLong("uid") != uid && !accountConfirmed) {
            pendingAccount = candidate; publish(); throw VkAuthorizedFailure("ACCOUNT_CHANGED")
        }
        if (data.optLong("uid") != uid) {
            data.remove("avatar"); data.remove("avatar_source")
            data.remove("last_creation")
            checks.clear()
            data.remove("check_groups")
            data.remove("sdk"); data.remove("sdk_pending"); data.remove("creation_sdk"); data.remove("creation_sdk_pending")
            listOf("sdk_expired", "sdk_pending_at", "sdk_recovery", "sdk_recovered_at").forEach(data::remove)
            data.remove("turn"); data.remove("captcha"); captchaProof = ""
        }
        data.put("uid", uid).put("name", account.name).put("api_token", token)
            .put("api_expires", json.optLong("expires") * 1000).put("route", route)
            .put("api_invalid", false).put("web_login_required", false)
            .put("status", "").put("pause_until", 0L).put("failures", 0)
        data.remove("connection_access_issue")
        data.remove("check_access_issue")
        data.remove("check_times")
        data.remove("captcha"); data.remove("captcha_url"); captchaProof = ""
        val avatarUrl = VkAuthorizedAvatar.photoUrl(verified)
        if (avatarUrl == null) { data.remove("avatar"); data.remove("avatar_source") }
        traceLogin("session_saved")
        pendingAccount = null; webActive = false; showWeb.value = false; save()
        checks.clear(); publish()
        refreshAvatar(uid, avatarUrl)
    }

    private fun cancelAvatar() {
        avatarGeneration++
        avatarJob?.cancel(); avatarJob = null
    }

    private fun refreshAvatar(uid: Long, url: String?) {
        cancelAvatar()
        if (url == null || data.optBoolean("logout_pending")) return
        val source = VkAuthorizedProtocol.hashKey(url)
        // Only explicit login/access refresh calls this method. The same CDN URL
        // can now contain a changed photo; fetch it once without adding account requests.
        val selected = http ?: return
        val owner = data.optString("owner")
        val generation = avatarGeneration
        avatarJob = scope.launch {
            try {
                val image = VkAuthorizedAvatar.fetch(selected, url) ?: return@launch
                mutex.withLock {
                    // A completed old download must never restore a deleted or replaced profile.
                    if (generation == avatarGeneration && data.optLong("uid") == uid &&
                        data.optString("owner") == owner && !data.optBoolean("logout_pending")) {
                        val candidate = JSONObject(data.toString()).put("avatar", image).put("avatar_source", source)
                        if (candidate.toString().toByteArray(Charsets.UTF_8).size > 240_000) return@withLock
                        val previous = data.opt("avatar")
                        val previousSource = data.opt("avatar_source")
                        data.put("avatar", image).put("avatar_source", source)
                        try { save() } catch (e: Exception) {
                            data.put("avatar", previous).put("avatar_source", previousSource)
                            throw e
                        }
                    }
                }
            } catch (e: kotlinx.coroutines.CancellationException) { throw e }
            catch (_: Exception) { /* An optional photo cannot invalidate a working login. */ }
        }
    }

    suspend fun login() = mutex.withLock {
        if (!foreground) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        VkAuthorizedProtocol.loginRetryIssue(data, System.currentTimeMillis())?.let { throw VkAuthorizedFailure(it, localGate = true) }
        runLoginOperation { acceptSession(bootstrapSession(true)) }
    }

    suspend fun refreshAccess() = mutex.withLock {
        if (!foreground || data.optLong("uid") <= 0) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        VkAuthorizedProtocol.loginRetryIssue(data, System.currentTimeMillis())?.let { throw VkAuthorizedFailure(it, localGate = true) }
        if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
        data.optString("status").takeIf { it in VkAuthorizedProtocol.accountBlocks }
            ?.let { throw VkAuthorizedFailure(it) }
        // Only this explicit button can obtain another web token using existing
        // official cookies. No scheduled refresh, relogin or call creation.
        runLoginOperation {
            val reply = bootstrapSession(false)
            if (reply.optString("error") == "LOGIN_REQUIRED") {
                throw VkAuthorizedFailure("WEB_LOGIN_REQUIRED")
            }
            acceptSession(reply)
        }
    }

    suspend fun confirmAccount() = mutex.withLock {
        if (!foreground) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        val pending = pendingAccount ?: throw VkAuthorizedFailure("LOGIN_REQUIRED")
        runLoginOperation { acceptSession(pending, true) }
    }

    private suspend fun <T> runLoginOperation(block: suspend () -> T): T {
        val priorStatus = data.optString("status")
        return try {
            runOperation(block = block)
        } catch (error: Exception) {
            val retained = VkAuthorizedProtocol.retainedLoginStatus(priorStatus, data.optString("status"))
            if (!data.optBoolean("logout_pending") && retained != data.optString("status")) setStatus(retained)
            // Diagnostic failure must never alter login, cancellation or retry policy.
            runCatching {
                data.optJSONObject("login_timing")?.let { timing ->
                    val code = if (error is kotlinx.coroutines.CancellationException) "CANCELLED"
                        else (error as? VkAuthorizedFailure)?.code ?: "VK_RESPONSE"
                    VkAuthorizedProtocol.recordLoginFailure(timing, code,
                        android.os.SystemClock.elapsedRealtime() - loginTraceStartedAt)
                    save(); publish()
                }
            }
            throw error
        }
    }

    private suspend fun ensureSession() {
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis())
        VkAuthorizedProtocol.accessIssue(data, System.currentTimeMillis())?.let { throw VkAuthorizedFailure(it) }
        selectNetwork()
    }

    private suspend fun rawApi(method: String, fields: Map<String, String> = emptyMap()): JSONObject {
        if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
        check(method in VkAuthorizedProtocol.methods)
        val (endpoint, requestFields) = VkAuthorizedProtocol.apiRequest(method, fields)
        var args = requestFields
        val signature = VkAuthorizedProtocol.hashKey(endpoint + JSONObject(requestFields.filterKeys { it != "access_token" }.toSortedMap()).toString())
        val pending = data.optJSONObject("captcha")
        val continuing = pending?.optString("signature") == signature && pending.optLong("uid") == data.optLong("uid") && captchaProof.isNotEmpty()
        if (continuing) {
            val challenge = VkApiCaptcha.parse(pending!!.getJSONObject("response")) ?: throw VkAuthorizedFailure("CAPTCHA_REQUIRED")
            args = args + challenge.continuation(captchaProof)
            // A proof is consumed once, before the HTTP call. Never replay it after timeout/restart.
            captchaProof = ""; data.remove("captcha"); save()
        }
        val client = http ?: throw VkAuthorizedFailure("NETWORK_REQUIRED")
        val started = android.os.SystemClock.elapsedRealtime()
        val result = withContext(Dispatchers.IO) { VkHttp.request(client, endpoint, args) }
        val elapsed = android.os.SystemClock.elapsedRealtime() - started
        val providerCode = result.optJSONObject("error")?.optInt("error_code") ?: 0
        if (method == "calls.start") data.put("last_creation", JSONObject().put("at", System.currentTimeMillis())
            .put("version", VkAuthorizedProtocol.CREATE_API_VERSION).put("elapsed_ms", elapsed)
            .put("error", providerCode).put("index", pool().size + 1))
        android.util.Log.i("VkAuthorizedWeb", "api method=$method version=${args["v"]} elapsed_ms=$elapsed error=$providerCode")
        result.optJSONObject("error")?.let { error ->
            if (result.has("response")) throw VkAuthorizedFailure("VK_RESPONSE")
            if (error.optInt("error_code") == 14) {
                captchaProof = ""
                data.put("captcha", JSONObject().put("response", result).put("signature", signature).put("uid", data.optLong("uid")))
                save()
            }
            val failure = VkAuthorizedProtocol.providerError(error)
            if (failure.code == "SESSION_EXPIRED") throw VkAuthorizedFailure("API_REFRESH_REQUIRED")
            throw failure
        }
        return result
    }

    private suspend fun api(method: String, fields: Map<String, String> = emptyMap()): JSONObject =
        rawApi(method, fields + ("access_token" to data.optString("api_token")))

    private suspend fun post(endpoint: String, fields: Map<String, String>): JSONObject {
        if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
        require(fields["method"] in VkAuthorizedProtocol.sdkMethods)
        require(VkAuthorizedProtocol.sdkEndpoint(endpoint) == endpoint)
        val client = http ?: throw VkAuthorizedFailure("NETWORK_REQUIRED", localGate = true)
        val started = android.os.SystemClock.elapsedRealtime()
        val result = try { withContext(Dispatchers.IO) { VkHttp.request(client, endpoint, fields) } }
        catch (e: VkHttpFailure) { if (e.status == 401) throw VkAuthorizedFailure("SDK_401") else throw e }
        android.util.Log.i("VkAuthorizedWeb", "sdk method=${fields["method"]} elapsed_ms=${android.os.SystemClock.elapsedRealtime() - started} error=${result.optJSONObject("error")?.optInt("error_code") ?: result.optInt("error_code")}")
        if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
        if (result.has("error") || result.has("error_code")) {
            val error = result.optJSONObject("error") ?: result
            val failure = VkAuthorizedProtocol.providerError(error, sdk = true)
            if (failure.code == "CAPTCHA_REQUIRED") {
                // Keep the official challenge URL only in encrypted local state.
                error.optString("redirect_uri").takeIf(VkAuthorizedProtocol::trustedPage)?.let { data.put("captcha_url", it) }
            }
            throw VkAuthorizedFailure(failure.code, VkAuthorizedProtocol.sdkDiagnostic(fields, error))
        }
        return result
    }

    private suspend fun <T> runOperation(connection: Boolean = false, block: suspend () -> T): T {
        try { return block().also {
            data.put("failures", 0)
            resetTransientProblem()
            if (connection && data.has("connection_access_issue")) { data.remove("connection_access_issue"); save() }
        } }
        catch (_: kotlinx.coroutines.TimeoutCancellationException) {
            data.put("pause_until", System.currentTimeMillis() + 30_000L); setStatus("TIMEOUT")
            throw VkAuthorizedFailure("TIMEOUT")
        }
        catch (e: kotlinx.coroutines.CancellationException) { throw e }
        catch (e: Exception) {
            // A persisted account/pause gate sent no request. Many waiting VPN
            // groups must not turn one provider failure into seven failures.
            if (e is VkAuthorizedFailure && e.localGate) throw e
            val code = (e as? VkAuthorizedFailure)?.code ?: when (e) {
                is VkHttpFailure -> when (e.status) {
                    401 -> "API_REFRESH_REQUIRED"
                    429 -> "LIMITED"
                    else -> "HTTP_${e.status}"
                }
                is java.io.IOException, is SecurityException -> VkAuthorizedProtocol.networkFailure(e)
                else -> "VK_RESPONSE"
            }
            if (VkAuthorizedProtocol.recordAccessIssue(data, code, connection)) {
                // Retain provider-issued credentials until explicit logout/profile
                // deletion. Mark unusable tokens, never replay them or stop live SDK sessions.
                save()
                android.util.Log.i("VkAuthorizedWeb", "access requires action code=$code")
                throw VkAuthorizedFailure(code)
            }
            if (code in setOf("CREATE_BLOCKED", "CREATE_BUDGET", "FOREGROUND_REQUIRED", "BUSY", "CHECK_COOLDOWN")) {
                // A local gate sent no request. Preserve the existing provider
                // backoff instead of extending it on each button/worker attempt.
                setStatus(code)
                throw VkAuthorizedFailure(code)
            }
            val failures = (data.optInt("failures") + 1).coerceIn(1, 7)
            data.put("failures", failures)
            val pause = (15_000L * (1L shl (failures - 1))).coerceAtMost(600_000L)
            // Repeated native workers hit this persisted gate, never the provider.
            if (code != "CALL_UNAVAILABLE" && data.optLong("pause_until") <= System.currentTimeMillis()) {
                data.put("pause_until", System.currentTimeMillis() + if (code == "LIMITED") maxOf(60_000L, pause) else pause)
            }
            android.util.Log.w("VkAuthorizedWeb", "operation code=$code cause=${e.javaClass.simpleName}")
            setStatus(code)
            throw VkAuthorizedFailure(code, (e as? VkAuthorizedFailure)?.sdkDiagnostic)
        }
    }

    suspend fun preview(hash: String, epoch: String): JSONObject {
        try { return withTimeout(80_000) { mutex.withLock {
        require(com.wdtt.plus.VkJoinLink.isValidHash(hash))
        val checkedOwner = data.optLong("uid")
        if (!checks.matches(epoch, checkedOwner)) throw VkAuthorizedFailure("CHECK_CANCELLED")
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis(), includePause = false)
        val now = System.currentTimeMillis()
        val key = VkAuthorizedProtocol.hashKey(hash)
        val times = data.optJSONObject("check_times") ?: JSONObject().also { data.put("check_times", it) }
        val last = times.optLong(key)
        if (last > now) { times.put(key, now); save() }
        if (com.wdtt.plus.hashCheckRetryDelay(last, now) > 0) {
            val previous = checks.cached(hash, now)
            if (previous != null) {
                previous.optString("code").takeIf(String::isNotBlank)?.let { throw VkAuthorizedFailure(it) }
                return@withLock JSONObject().put("ok", true).put("cached", true)
            }
            throw VkAuthorizedFailure("CHECK_COOLDOWN")
        }
        val checkGroup = VkAuthorizedProtocol.checkGroup(data, hash, now)
        VkAuthorizedProtocol.checkPreflightIssue(data, hash, checkGroup, now)?.let { throw VkAuthorizedFailure(it, localGate = true) }
        while (times.length() >= 16) times.remove(times.keys().next())
        times.put(key, now); save()
        try {
            val group = checkGroup
            val groups = data.optJSONObject("check_groups") ?: JSONObject().also { data.put("check_groups", it) }
            while (groups.length() >= 16 && !groups.has(key)) groups.remove(groups.keys().next())
            groups.put(key, group); save()
            val credentials = credentialsLocked(hash, group, connection = false)
            if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
            if (!checks.matches(epoch, checkedOwner)) throw VkAuthorizedFailure("CHECK_CANCELLED")
            val path = VkTurnConnectionCheck.run(context, profile, credentials)
            if (data.optBoolean("logout_pending")) throw VkAuthorizedFailure("LOGOUT_PENDING")
            if (!checks.matches(epoch, checkedOwner)) throw VkAuthorizedFailure("CHECK_CANCELLED")
            checks.record(hash, "", System.currentTimeMillis(), epoch, checkedOwner); publish()
            JSONObject().put("ok", true).put("path", path)
        } catch (e: kotlinx.coroutines.TimeoutCancellationException) {
            checks.record(hash, "TIMEOUT", System.currentTimeMillis(), epoch, checkedOwner); publish(); throw e
        } catch (e: kotlinx.coroutines.CancellationException) {
            checks.record(hash, "CHECK_CANCELLED", System.currentTimeMillis(), epoch, checkedOwner); publish(); throw e
        } catch (e: VkAuthorizedFailure) {
            if (e.code == "TURN_AUTH") data.optJSONObject("turn")?.keys()?.asSequence()?.toList()
                ?.filter { it.startsWith("$key:") }?.forEach { data.optJSONObject("turn")?.remove(it) }
            if (e.code == "TURN_AUTH") save()
            checks.record(hash, e.code, System.currentTimeMillis(), epoch, checkedOwner); publish(); throw e
        }
        } } }
        catch (_: kotlinx.coroutines.TimeoutCancellationException) { throw VkAuthorizedFailure("TIMEOUT") }
    }

    /** One batch/result source for both account UI and the ordinary hashes dialog. */
    suspend fun checkHashes(hashes: List<String>, epoch: String, update: (JSONObject) -> Unit = {}): JSONObject {
        require(hashes.size in 1..4 && hashes.distinct().size == hashes.size && hashes.all(com.wdtt.plus.VkJoinLink::isValidHash))
        if (!checkBatchMutex.tryLock()) throw VkAuthorizedFailure("BUSY", localGate = true)
        val checkedOwner = data.optLong("uid")
        try {
            if (!checks.matches(epoch, checkedOwner)) throw VkAuthorizedFailure("CHECK_CANCELLED")
            resetTransientProblem()
            checks.begin(hashes, System.currentTimeMillis())
            fun publishBatch() { publish(); update(checks.batch(System.currentTimeMillis())) }
            publishBatch()
            var shared = ""
            for ((index, hash) in hashes.withIndex()) {
                kotlinx.coroutines.currentCoroutineContext().ensureActive()
                if (!checks.matches(epoch, checkedOwner)) throw VkAuthorizedFailure("CHECK_CANCELLED")
                if (shared.isNotEmpty()) {
                    checks.completed(hash, shared, System.currentTimeMillis(), checked = false)
                    publishBatch(); continue
                }
                checks.checking(index + 1); publishBatch()
                val before = checks.cached(hash, System.currentTimeMillis())
                val retryAt = data.optJSONObject("check_times")?.optLong(VkAuthorizedProtocol.hashKey(hash)) ?: 0L
                val reusing = before != null && com.wdtt.plus.hashCheckRetryDelay(retryAt, System.currentTimeMillis()) > 0
                var code = ""; var cached = false; var checked = true
                try { cached = preview(hash, epoch).optBoolean("cached") }
                catch (e: kotlinx.coroutines.CancellationException) { throw e }
                catch (e: Exception) {
                    val failure = e as? VkAuthorizedFailure
                    code = failure?.code ?: when (e) {
                        is java.io.IOException, is SecurityException -> VkAuthorizedProtocol.networkFailure(e)
                        else -> "VK_RESPONSE"
                    }
                    if (failure?.localGate == true && code !in VkAuthorizedProtocol.accessCodes &&
                        VkAuthorizedProtocol.accountIssue(data, System.currentTimeMillis(), includePause = false) == null &&
                        data.optLong("pause_until") > System.currentTimeMillis()) code = "CHECK_PAUSED"
                    checked = failure?.localGate != true && code !in VkAuthorizedProtocol.accessCodes && code !in setOf("CHECK_COOLDOWN", "CHECK_PAUSED", "BUSY", "LOGIN_REQUIRED")
                    if (code in VkAuthorizedProtocol.accessCodes) {
                        data.put("check_access_issue", code)
                        VkAuthorizedProtocol.recordAccessIssue(data, code); save()
                    }
                    // A cached failure is still the original observation, with its original time.
                    cached = reusing && before?.optString("code") == code
                }
                if (!checks.matches(epoch, checkedOwner)) throw VkAuthorizedFailure("CHECK_CANCELLED")
                val previous = checks.cached(hash, System.currentTimeMillis())
                val observedAt = if (cached) previous?.optLong("at") ?: System.currentTimeMillis() else System.currentTimeMillis()
                checks.completed(hash, code, observedAt, checked, cached)
                if (VkAuthorizedProtocol.sharedCheckFailure(code)) shared = code
                publishBatch()
                if (shared.isBlank() && index < hashes.lastIndex) delay(1_500)
            }
            // Errors of this batch are shown beside its hashes, not as an unrelated old login failure.
            resetTransientProblem()
        } finally {
            try {
                if (checks.matches(epoch, checkedOwner)) {
                    checks.finish(System.currentTimeMillis()); publish(); update(checks.batch(System.currentTimeMillis()))
                }
            } finally { checkBatchMutex.unlock() }
        }
        return checks.batch(System.currentTimeMillis())
    }

    private fun device(): String = data.optString("device").ifBlank {
        UUID.randomUUID().toString().also { data.put("device", it); save() }
    }

    suspend fun credentials(hash: String, group: Int): JSONObject = mutex.withLock { credentialsLocked(hash, group, connection = true) }

    private suspend fun credentialsLocked(hash: String, group: Int, connection: Boolean): JSONObject = runOperation(connection = connection) {
        require(com.wdtt.plus.VkJoinLink.isValidHash(hash) && group in 0..4096)
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis(), includePause = false)
        val key = VkAuthorizedProtocol.hashKey(hash) + ":" + group
        val cache = data.optJSONObject("turn")
        cache?.optJSONObject(key)?.takeIf { it.optLong("until") > System.currentTimeMillis() + 60_000 }?.let {
            return@runOperation JSONObject(it.toString()).put("cached", true)
        }
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis())
        // One persistent authenticated SDK session per transport group; no guest identities or new calls.
        val sessions = data.optJSONObject("sdk") ?: JSONObject().also { data.put("sdk", it) }
        val pendingSessions = data.optJSONObject("sdk_pending") ?: JSONObject().also { data.put("sdk_pending", it) }
        var sdk = sessions.optJSONObject(group.toString())
        val reusedSession = sdk != null
        var renewed = false
        // Legacy pending entries with a retained session can be tested without
        // issuing a new session. An unanswered login has no usable saved session.
        if (sessionRecovery.uncertain(group)) throw VkAuthorizedFailure("SESSION_RENEW_REQUIRED", localGate = true)
        if (sdk == null) ensureSession() else {
            // An existing SDK session can still work after the web API token expires.
            // Reuse it instead of asking the user to log in needlessly.
            selectNetwork()
        }
        suspend fun obtainSession(): JSONObject {
            sessionRecovery.check(group, System.currentTimeMillis())
            ensureSession()
            if (sessions.length() >= 64) throw VkAuthorizedFailure("LIMITED")
            val settings = api("calls.getSettings").getJSONObject("response").getJSONObject("settings")
            val publicKey = settings.getString("public_key"); require(publicKey.matches(Regex("[A-Z0-9]{8,64}")))
            val tokenResponse = api("messages.getCallToken", mapOf("env" to "production")).getJSONObject("response")
            val token = tokenResponse.getString("token")
            val endpoint = VkAuthorizedProtocol.sdkEndpoint(tokenResponse.optString("api_base_url"))
            val devices = data.optJSONObject("sdk_devices") ?: JSONObject().also { data.put("sdk_devices", it) }
            val device = devices.optString(group.toString()).ifBlank { UUID.randomUUID().toString().also { devices.put(group.toString(), it); save() } }
            sessionRecovery.begin(group, System.currentTimeMillis())
            val session = try { post(endpoint, mapOf("method" to "auth.anonymLogin", "format" to "JSON",
                "application_key" to publicKey, "session_data" to JSONObject().put("version", 3)
                    .put("device_id", device).put("client_type", "SDK_JS")
                    .put("client_version", 1.1).put("auth_token", token).toString())) }
            catch (e: VkAuthorizedFailure) {
                if (e.localGate && e.code == "NETWORK_REQUIRED") sessionRecovery.notDispatched(group)
                if (e.code in setOf("SESSION_EXPIRED", "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "LIMITED", "ACCOUNT_RESTRICTED", "SDK_104", "SDK_401")) {
                    pendingSessions.remove(group.toString())
                    data.optJSONObject("sdk_pending_at")?.remove(group.toString())
                    save()
                }
                if (e.code == "SESSION_EXPIRED") {
                    // This is a rejected LOGIN, not expiry of a previously
                    // accepted session. Refresh account access instead of looping.
                    throw VkAuthorizedFailure("API_REFRESH_REQUIRED")
                }
                throw e
            }
            val sessionKey = session.getString("session_key"); require(sessionKey.length in 1..8192)
            // SDK uid belongs to its own namespace; users.get above verifies the VK account.
            val created = JSONObject().put("key", publicKey).put("session", sessionKey).put("endpoint", endpoint)
            sessions.put(group.toString(), created); sessionRecovery.accepted(group)
            return created
        }
        if (sdk == null) {
            renewed = data.optJSONObject("sdk_expired")?.has(group.toString()) == true
            sdk = obtainSession()
        }
        suspend fun join(session: JSONObject): JSONObject = post(
            VkAuthorizedProtocol.sdkEndpoint(session.optString("endpoint")), VkAuthorizedProtocol.webJoinFields(hash) +
                mapOf("application_key" to session.getString("key"), "session_key" to session.getString("session")))
        val joined = try { join(sdk!!) } catch (e: VkAuthorizedFailure) {
            e.sdkDiagnostic?.put("session_state", if (reusedSession) "saved" else "new")
            if (e.code != "SESSION_EXPIRED") throw e
            sessionRecovery.expired(group)
            // At most one replacement and one repeat of the rejected join in
            // this operation. The durable per-group budget also spans restarts.
            sdk = obtainSession()
            renewed = true
            try { join(sdk!!) } catch (second: VkAuthorizedFailure) {
                second.sdkDiagnostic?.put("session_state", "new")
                if (second.code == "SESSION_EXPIRED") {
                    sessionRecovery.expired(group)
                    throw VkAuthorizedFailure("SESSION_RECOVERY_WAIT", localGate = true)
                }
                throw second
            }
        }
        sessionRecovery.accepted(group)
        val turn = joined.getJSONObject("turn_server")
        val username = turn.getString("username"); val password = turn.getString("credential")
        require(username.length in 1..4096 && password.length in 1..8192)
        val addresses = JSONArray()
        val urls = turn.getJSONArray("urls")
        for (i in 0 until urls.length()) {
            VkAuthorizedProtocol.turnAddress(urls.optString(i))?.let(addresses::put)
        }
        if (addresses.length() == 0) throw VkAuthorizedFailure("VK_RESPONSE")
        val until = username.substringBefore(':').toLongOrNull()?.times(1000)
            ?.takeIf { it > System.currentTimeMillis() && it <= System.currentTimeMillis() + 86_400_000 }
            ?: (System.currentTimeMillis() + 8 * 60_000)
        if (renewed) data.put("sdk_recovered_at", System.currentTimeMillis())
        val result = JSONObject().put("username", username).put("password", password).put("addresses", addresses)
            .put("session_recovered", renewed)
            .put("session_retry_pending", data.optJSONObject("sdk_pending")?.keys()?.asSequence()
                ?.any { it.toIntOrNull()?.let(sessionRecovery::uncertain) == true } == true)
            .put("until", until).put("ok", true)
        val turns = cache ?: JSONObject().also { data.put("turn", it) }
        while (turns.length() >= 64) turns.remove(turns.keys().next())
        turns.put(key, result); data.put("status", ""); save()
        result
    }

    suspend fun createCalls(resumeUnknown: Boolean = false) = mutex.withLock { runOperation {
        if (!foreground) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis())
        if (ledger.blocked(data.optLong("uid")) && !resumeUnknown) throw VkAuthorizedFailure("CREATE_BLOCKED")
        val owner = data.optLong("uid")
        var links = pool()
        if (links.size == VkAuthorizedProtocol.MAX_CALLS) {
            if (resumeUnknown) { ledger.acknowledgeUnknown(owner); setStatus("") }
            return@runOperation
        }
        ensureSession()
        // Called only after explicit continuation; retain every prior attempt in the budget.
        if (resumeUnknown) ledger.acknowledgeUnknown(owner)
        while (links.size < VkAuthorizedProtocol.MAX_CALLS) {
            VkAuthorizedProtocol.requireCreationOwner(data, owner, foreground)
            delay(VkAuthorizedProtocol.CREATE_SPACING_MS)
            VkAuthorizedProtocol.requireCreationOwner(data, owner, foreground)
            val index = ledger.begin(owner, System.currentTimeMillis())
            val hash = try {
                val reply = api("calls.start")
                VkAuthorizedProtocol.callLink(reply)
            } catch (e: VkAuthorizedFailure) {
                if (VkAuthorizedProtocol.definitiveCreationRejection(e.code)) {
                    ledger.rejected(index, e.code)
                } else {
                    ledger.unknown(index)
                    if (e.code !in setOf("VK_1", "VK_10", "VK_13", "VK_36")) throw VkAuthorizedFailure("CREATE_UNKNOWN")
                }
                throw e
            } catch (e: Exception) {
                ledger.unknown(index)
                if (e is kotlinx.coroutines.CancellationException) throw e
                throw VkAuthorizedFailure("CREATE_UNKNOWN")
            }
            if (hash in links) { ledger.unknown(index); throw VkAuthorizedFailure("CREATE_UNKNOWN") }
            ledger.received(index, hash)
            links = (links + hash).distinct()
            pools().put(owner.toString(), JSONArray(links))
            save()
        }
        // A previous provider rejection is not the result of this completed
        // foreground batch. Persist success before returning to either entry UI.
        data.put("failures", 0).put("pause_until", 0L)
        setStatus("")
    } }

    suspend fun showCaptcha() = mutex.withLock {
        if (!foreground) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        selectNetwork()
        pinWebNetwork()
        val pending = data.optJSONObject("captcha")
        val challenge = pending?.optJSONObject("response")?.let(VkApiCaptcha::parse)
        if (pending != null && challenge == null) throw VkAuthorizedFailure("CAPTCHA_UNAVAILABLE")
        if (challenge != null && !WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) throw VkAuthorizedFailure("WEBVIEW_REQUIRED")
        val url = challenge?.url ?: VkAuthorizedProtocol.HOME
        captchaNonce = UUID.randomUUID().toString(); captchaProof = ""
        webActive = true
        showWeb.value = true
        val view = ensureWeb()
        awaitWebLayout(view)
        if (!webActive || !foreground || captchaNonce.isEmpty()) throw kotlinx.coroutines.CancellationException("Challenge cancelled")
        view.loadUrl(url)
    }

    suspend fun useSavedLinks() = mutex.withLock {
        if (!foreground || pool().isEmpty()) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        data.put("published_links", JSONArray(pool())).put("published_owner", data.optLong("uid"))
        data.put("revision", data.optLong("revision") + 1); save()
    }

    suspend fun allowSessionRenewal() = mutex.withLock {
        if (!foreground) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis(), includePause = false)
        val status = data.optString("status")
        if (status in setOf("CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED", "LOGIN_REQUIRED")) throw VkAuthorizedFailure(status)
        if (status == "LIMITED" && data.optLong("pause_until") > System.currentTimeMillis())
            throw VkAuthorizedFailure("LIMITED", localGate = true)
        sessionRecovery.requireRetryPause(System.currentTimeMillis())
        // The confirmation authorizes only the failed technical Calls sessions.
        // Working sessions, account login and all call links remain untouched.
        // A legacy pending entry may still have a usable saved session. Only
        // acknowledge the lost reply; probe/reuse any retained session normally.
        data.remove("sdk_pending")
        data.remove("sdk_pending_at")
        if (data.optBoolean("creation_sdk_pending")) {
            data.remove("creation_sdk"); data.remove("creation_sdk_pending")
        }
        data.remove("check_times")
        data.put("status", "").put("pause_until", 0L).put("failures", 0); save()
    }

    suspend fun prepareReplacement() = mutex.withLock {
        if (!foreground) throw VkAuthorizedFailure("FOREGROUND_REQUIRED")
        VkAuthorizedProtocol.requireAccount(data, System.currentTimeMillis())
        val owner = data.optLong("uid")
        ledger.archiveReceived(owner)
        pools().remove(owner.toString())
        // Existing connection settings are replaced only after a new successful result.
        save()
    }

    suspend fun logout() {
        // All state lives on Main. Persist withdrawal BEFORE waiting for an
        // in-flight operation's mutex, so the rest of a batch cannot be sent.
        VkAuthorizedProtocol.requestLogout(data) { save() }
        cancelAvatar()
        bootstrap?.cancel()
        mutex.withLock { finishLogout() }
    }

    private suspend fun finishLogout() {
        // Idempotent after a crash between withdrawal, credential removal and
        // cookie cleanup. Never re-enable a persisted token on restoration.
        cancelAvatar()
        VkAuthorizedProtocol.eraseSession(data)
        checks.clear()
        captchaProof = ""; captchaNonce = ""
        pendingAccount = null; bootstrap?.cancel(); save()
        clearWeb()
        data.remove("logout_pending"); data.put("status", "LOGIN_REQUIRED"); save()
    }

    private suspend fun clearWeb() {
        closeWebDocument()
        resetTransientProblem()
        VkLocalSession.clearWebData()
    }
}
