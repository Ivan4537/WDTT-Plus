package main

import (
	"bufio"
	"context"
	"crypto/rand"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"net/netip"
	"os"
	"os/signal"
	"runtime"

	"golang.zx2c4.com/wireguard/conn"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"
)

type CaptchaResult struct {
	RequestID string
	Value     string
}

const startupConfigPrefix = "START_CONFIG|"

type nativeStartupSecrets struct {
	VKHashes             string         `json:"vk_hashes"`
	ConnectionPassword   string         `json:"connection_password"`
	CustomVKClientID     string         `json:"custom_vk_client_id"`
	CustomVKClientSecret string         `json:"custom_vk_client_secret"`
	SocksUsername        string         `json:"socks_username,omitempty"`
	SocksPassword        string         `json:"socks_password,omitempty"`
	Routing              *systemRouting `json:"routing,omitempty"`
	TeamsStore           string         `json:"teams_store,omitempty"`
	TeamsKey             string         `json:"teams_key,omitempty"`
	TeamsRetryPending    bool           `json:"teams_retry_pending,omitempty"`
}

type nativeStartupConfigResult struct {
	secrets nativeStartupSecrets
	err     error
}

func decodeNativeStartupSecrets(payload string) (nativeStartupSecrets, error) {
	const maxStartupConfigBytes = 32 * 1024
	maxEncodedStartupConfig := base64.RawURLEncoding.EncodedLen(maxStartupConfigBytes)
	if payload == "" || len(payload) > maxEncodedStartupConfig {
		return nativeStartupSecrets{}, fmt.Errorf("invalid startup config size")
	}
	raw, err := base64.RawURLEncoding.DecodeString(payload)
	if err != nil {
		return nativeStartupSecrets{}, fmt.Errorf("decode startup config: %w", err)
	}
	if len(raw) > maxStartupConfigBytes {
		return nativeStartupSecrets{}, fmt.Errorf("invalid startup config size")
	}
	var secrets nativeStartupSecrets
	if err := json.Unmarshal(raw, &secrets); err != nil {
		return nativeStartupSecrets{}, fmt.Errorf("parse startup config: %w", err)
	}
	return secrets, nil
}

// CaptchaResultChan — канал для получения токена капчи из внешнего решателя (WebView)
var CaptchaResultChan = make(chan CaptchaResult, 8)
var captchaRequestSequence atomic.Uint64
var captchaResultWaiters = struct {
	sync.Mutex
	byRequestID map[string]chan CaptchaResult
}{
	byRequestID: make(map[string]chan CaptchaResult),
}

var captchaModeValue atomic.Value
var vkCallsPreflightEnabled atomic.Bool

func init() {
	captchaModeValue.Store("auto")
	vkCallsPreflightEnabled.Store(true)
}

func normalizeCaptchaMode(mode string) string {
	switch strings.ToLower(strings.TrimSpace(mode)) {
	case "auto", "rjs", "wv":
		return strings.ToLower(strings.TrimSpace(mode))
	default:
		return "auto"
	}
}

func setCaptchaMode(mode string) string {
	normalized := normalizeCaptchaMode(mode)
	captchaModeValue.Store(normalized)
	return normalized
}

func getCaptchaMode() string {
	mode, _ := captchaModeValue.Load().(string)
	if mode == "" {
		return "auto"
	}
	return mode
}

func setVKCallsPreflight(enabled bool) {
	vkCallsPreflightEnabled.Store(enabled)
}

func normalizeBooleanFlagArgs(args []string, flagName string) []string {
	result := make([]string, 0, len(args))
	for i := 0; i < len(args); i++ {
		if args[i] == flagName && i+1 < len(args) {
			value := strings.ToLower(strings.TrimSpace(args[i+1]))
			if value == "true" || value == "false" {
				result = append(result, flagName+"="+value)
				i++
				continue
			}
		}
		result = append(result, args[i])
	}
	return result
}

func runHashChecks(ctx context.Context, hashes []string, streamOnly bool, sni string) {
	runHashChecksUsing(ctx, hashes, streamOnly, sni, GetCreds, probeHashTURN)
}

func runHashChecksUsing(ctx context.Context, hashes []string, streamOnly bool, sni string,
	fetch func(context.Context, string, int) (string, string, []string, error),
	probe func(context.Context, hashTURNProbeInput) (string, error),
) {
	if len(hashes) > 4 {
		hashes = hashes[:4]
	}
	log.Printf("[CHECK] Проверка VK-хешей: %d", len(hashes))
	var sharedErr error
	for i, hash := range hashes {
		if i > 0 {
			select {
			case <-ctx.Done():
				return
			case <-time.After(1500 * time.Millisecond):
			}
		}
		printPlatformHashCheckStart(i+1, hash)
		checkCtx, cancel := context.WithTimeout(ctx, 90*time.Second)
		var user, pass string
		var turnURLs []string
		err := sharedErr
		if err == nil {
			user, pass, turnURLs, err = fetch(checkCtx, hash, (i+1)*100)
		}
		path := ""
		if err == nil {
			path, err = probe(checkCtx, hashTURNProbeInput{Username: user, Password: pass, Addresses: turnURLs, StreamFirst: streamOnly, SNI: sni})
		}
		cancel()

		status, message := classifyHashCheckError(err)
		if err == nil {
			status = "ok"
			message = "Соединение с ВК проверено (" + path + "). Передача трафика до вашего сервера проверяется при подключении VPN или прокси."
		} else if code := hashTURNCode(err); strings.HasPrefix(code, "TURN_") {
			var probe *hashTURNError
			if errors.As(err, &probe) {
				status = "network"
				message = "ВК выдал данные подключения, но соединение с TURN не подтверждено. Хеш не помечен закрытым. Повторите проверку позже."
				if probe.code == "TURN_LIMIT" {
					status = "limited"
					message = "Сервер звонков временно ограничил подключения. Подождите и повторите проверку."
				}
			}
		}
		if status == "limited" || status == "captcha" || authorizedVKNeedsAction(err) {
			sharedErr = err
		}
		printPlatformHashCheck(i+1, hash, status, sanitizeHashCheckMessage(message))
	}
}

func classifyHashCheckError(err error) (string, string) {
	if status, message, ok := classifyAuthorizedVKError(err); ok {
		return status, message
	}
	if err == nil {
		return "ok", ""
	}
	text := strings.ToLower(err.Error())
	switch {
	case strings.Contains(text, "error_code:9005") || strings.Contains(text, "error_code:960") || strings.Contains(text, "call requires auth"):
		code := ""
		for _, candidate := range []string{"960", "9005"} {
			if strings.Contains(text, "error_code:"+candidate) {
				code = " (код " + candidate + ")"
				break
			}
		}
		return "auth_required", "VK требует вход" + code + "; настройка звонка может разрешать анонимный вход"
	case strings.Contains(text, "captcha_required") || strings.Contains(text, "captcha_wait_required"):
		return "captcha", "VK просит капчу"
	case strings.Contains(text, "invalid_join_link") ||
		strings.Contains(text, "call not found") ||
		strings.Contains(text, "join link is not valid") ||
		strings.Contains(text, "error 9000") ||
		strings.Contains(text, "error 9008") ||
		strings.Contains(text, "error_code:9000") ||
		strings.Contains(text, "error_code:9008"):
		return "dead", "ВК не разрешил присоединиться к этому звонку; повторите позже или выберите другую сохранённую ссылку"
	case strings.Contains(text, "anon_blocked") || strings.Contains(text, "anonymous join is disabled"):
		return "blocked", "VK отклонил анонимный вход по этой ссылке"
	case strings.Contains(text, "call_full") || strings.Contains(text, "call is full"):
		return "full", "В звонке сейчас нет свободных мест"
	case strings.Contains(text, "flood") || strings.Contains(text, "rate limit") || strings.Contains(text, "error_code:29"):
		return "limited", "VK временно ограничил запросы"
	case strings.Contains(text, "timeout") || strings.Contains(text, "deadline") || strings.Contains(text, "lookup") ||
		strings.Contains(text, "network") || strings.Contains(text, "vk https"):
		return "network", "Сетевая ошибка"
	default:
		return "error", err.Error()
	}
}

func sanitizeHashCheckMessage(message string) string {
	message = strings.ReplaceAll(message, "\n", " ")
	message = strings.ReplaceAll(message, "\r", " ")
	message = strings.ReplaceAll(message, "|", "/")
	if len(message) > 180 {
		end := 180
		for end > 0 && message[end]&0xc0 == 0x80 {
			end--
		}
		return message[:end]
	}
	return message
}

func nextCaptchaRequestID(streamID int) string {
	return fmt.Sprintf("%d-%d", streamID, captchaRequestSequence.Add(1))
}

func parseCaptchaResultPayload(payload string) CaptchaResult {
	parts := strings.SplitN(payload, "|", 2)
	if len(parts) == 2 && strings.TrimSpace(parts[0]) != "" {
		return CaptchaResult{RequestID: strings.TrimSpace(parts[0]), Value: strings.TrimSpace(parts[1])}
	}
	return CaptchaResult{Value: strings.TrimSpace(payload)}
}

func captchaResultMatchesRequest(result CaptchaResult, requestID string) bool {
	return result.RequestID == "" || result.RequestID == requestID
}

func registerCaptchaResultWaiter(requestID string) (<-chan CaptchaResult, func()) {
	requestID = strings.TrimSpace(requestID)
	if requestID == "" {
		return CaptchaResultChan, func() {}
	}

	ch := make(chan CaptchaResult, 1)
	captchaResultWaiters.Lock()
	captchaResultWaiters.byRequestID[requestID] = ch
	captchaResultWaiters.Unlock()

	cleanup := func() {
		captchaResultWaiters.Lock()
		if captchaResultWaiters.byRequestID[requestID] == ch {
			delete(captchaResultWaiters.byRequestID, requestID)
		}
		captchaResultWaiters.Unlock()
	}
	return ch, cleanup
}

func deliverCaptchaResult(ch chan CaptchaResult, result CaptchaResult) bool {
	select {
	case ch <- result:
		return true
	default:
		return false
	}
}

func enqueueCaptchaResult(result CaptchaResult) {
	if result.RequestID != "" {
		captchaResultWaiters.Lock()
		ch := captchaResultWaiters.byRequestID[result.RequestID]
		captchaResultWaiters.Unlock()
		if ch == nil {
			log.Printf("[КАПЧА] Запоздалый результат без активного ожидателя request=%q", result.RequestID)
			return
		}
		if !deliverCaptchaResult(ch, result) {
			log.Printf("[КАПЧА] Очередь результата заполнена request=%q", result.RequestID)
		}
		return
	}

	select {
	case CaptchaResultChan <- result:
		return
	default:
	}
	select {
	case <-CaptchaResultChan:
	default:
	}
	select {
	case CaptchaResultChan <- result:
	default:
	}
}

// The Windows service sends this only after it has secured the active private hotspot.
var activateMobileHost = make(chan struct{}, 1)

func main() {
	if len(os.Args) == 2 && os.Args[1] == "--sharing-guard" {
		if runSharingGuard() != nil {
			fmt.Fprintln(os.Stderr, "SHARING_GUARD_V1|failed")
			os.Exit(1)
		}
		fmt.Fprintln(os.Stdout, "SHARING_GUARD_V1|ok")
		return
	}
	if printRuntimeInfo() {
		return
	}
	if runTURNCheckCLI() {
		return
	}
	log.SetFlags(log.Ldate | log.Ltime | log.Lmicroseconds)
	configurePlatformLogs()
	os.Args = normalizeBooleanFlagArgs(os.Args, "-vkcalls-preflight")
	os.Args = normalizeBooleanFlagArgs(os.Args, "-turn-stream-first")
	os.Args = normalizeBooleanFlagArgs(os.Args, "-rt-masque")
	os.Args = normalizeBooleanFlagArgs(os.Args, "-rt-masque-accept-tos")

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()

	// Сигналы
	sig := make(chan os.Signal, 1)
	signal.Notify(sig, syscall.SIGTERM, syscall.SIGINT)
	go runNativeShutdownGuard(ctx, cancel, sig, os.Exit, 1250*time.Millisecond)

	var pauseFlag int32
	var activeDispatcher atomic.Pointer[Dispatcher]
	var transportLifecycleMu sync.Mutex
	transportSleeping := false
	var transportSleepTimer *time.Timer
	var transportSleepGeneration uint64
	// Called only with transportLifecycleMu held. A stale timer must never
	// put a woken device or an explicitly held connection back to sleep.
	cancelTransportSleepTimer := func() {
		transportSleepGeneration++
		if transportSleepTimer != nil {
			transportSleepTimer.Stop()
			transportSleepTimer = nil
		}
	}
	startupConfigCh := make(chan nativeStartupConfigResult, 1)

	var connectionController atomic.Pointer[connectionPolicy]
	connectionController.Store(newConnectionPolicy("", false))
	// STDIN для конфигурации запуска, PAUSE/RESUME/STOP и CAPTCHA_RESULT.
	// Секреты запуска не передаются через argv/environment, где их может
	// прочитать системная диагностика Android.
	go func() {
		scanner := bufio.NewScanner(os.Stdin)
		scanner.Buffer(make([]byte, 4096), 48*1024)
		for scanner.Scan() {
			line := strings.TrimSpace(scanner.Text())
			if acceptAuthorizedVKResult(line) {
				continue
			}
			deviceSleepCommand := line == "DEVICE_SLEEP" || line == "DEVICE_SLEEP_HOLD" ||
				line == "DEVICE_SLEEP_STARTUP" || line == "DEVICE_WAKE"
			if controller := connectionController.Load(); controller != nil && !deviceSleepCommand {
				if runtime.GOOS == "windows" && strings.HasPrefix(line, "VPN_REBIND_V1|") {
					rebindPlatformNetwork(controller, line)
					continue
				}
				controller.command(line)
			}
			switch {
			case runtime.GOOS == "windows" && line == "MOBILE_HOST_ACTIVATE":
				select {
				case activateMobileHost <- struct{}{}:
				default:
				}
			case line == "CONNECTION_NETWORK" || line == "CONNECTION_OFFLINE":
			case line == "CONNECTION_ONLINE" || line == "CONNECTION_RECOVERED":
				transportLifecycleMu.Lock()
				if dispatcher := activeDispatcher.Load(); dispatcher != nil && !transportSleeping {
					dispatcher.noteDeviceWake(time.Now())
				}
				transportLifecycleMu.Unlock()
			case strings.HasPrefix(line, startupConfigPrefix):
				secrets, err := decodeNativeStartupSecrets(strings.TrimPrefix(line, startupConfigPrefix))
				select {
				case startupConfigCh <- nativeStartupConfigResult{secrets: secrets, err: err}:
				default:
					log.Printf("[STDIN] Повторная конфигурация запуска проигнорирована")
				}
			case line == "PAUSE":
				log.Printf("[STDIN] Команда PAUSE")
				atomic.StoreInt32(&pauseFlag, 1)
			case line == "RESUME":
				log.Printf("[STDIN] Команда RESUME")
				atomic.StoreInt32(&pauseFlag, 0)
			case line == "DEVICE_SLEEP":
				transportLifecycleMu.Lock()
				cancelTransportSleepTimer()
				connectionController.Load().command(line)
				transportSleeping = true
				if dispatcher := activeDispatcher.Load(); dispatcher != nil {
					dispatcher.noteDeviceSleep()
				}
				transportLifecycleMu.Unlock()
				log.Printf("[STDIN] Экран выключен, контроль сетевых тайм-аутов приостановлен")
			case line == "DEVICE_SLEEP_HOLD" || line == "DEVICE_SLEEP_STARTUP":
				transportLifecycleMu.Lock()
				cancelTransportSleepTimer()
				connectionController.Load().command(line)
				wasSleeping := transportSleeping
				transportSleeping = false
				if dispatcher := activeDispatcher.Load(); dispatcher != nil && wasSleeping {
					dispatcher.noteDeviceWake(time.Now())
				}
				if line == "DEVICE_SLEEP_STARTUP" {
					generation := transportSleepGeneration
					transportSleepTimer = time.AfterFunc(connectionScreenOffStartupWindow, func() {
						transportLifecycleMu.Lock()
						defer transportLifecycleMu.Unlock()
						if generation != transportSleepGeneration {
							return
						}
						transportSleepTimer = nil
						transportSleeping = true
						connectionController.Load().command("DEVICE_SLEEP")
						if dispatcher := activeDispatcher.Load(); dispatcher != nil {
							dispatcher.noteDeviceSleep()
						}
						log.Print("[STDIN] Окно запуска во сне завершено; обычная политика сна восстановлена")
					})
				}
				transportLifecycleMu.Unlock()
				if line == "DEVICE_SLEEP_STARTUP" {
					log.Print("[STDIN] Экран выключен; короткое окно запуска транспорта без постоянного удержания")
				} else {
					log.Print("[STDIN] Экран выключен; удержание и восстановление каналов продолжаются")
				}
			case line == "DEVICE_WAKE":
				transportLifecycleMu.Lock()
				cancelTransportSleepTimer()
				connectionController.Load().command(line)
				transportSleeping = false
				if dispatcher := activeDispatcher.Load(); dispatcher != nil {
					dispatcher.noteDeviceWake(time.Now())
				}
				transportLifecycleMu.Unlock()
				log.Printf("[STDIN] Экран включён, отправлена немедленная проверка каналов")
			case strings.HasPrefix(line, updateMetadataCommandPrefix):
				requestID := normalizeUpdateMetadataRequestID(strings.TrimPrefix(line, updateMetadataCommandPrefix))
				dispatcher := activeDispatcher.Load()
				if requestID == "" || dispatcher == nil {
					printUpdateMetadataResult(requestID, nil, errors.New("рабочий канал WDTT ещё не готов"))
					continue
				}
				go func() {
					requestCtx, requestCancel := context.WithTimeout(ctx, 9*time.Second)
					defer requestCancel()
					payload, requestErr := dispatcher.requestUpdateMetadata(requestCtx, requestID)
					printUpdateMetadataResult(requestID, payload, requestErr)
				}()
			case strings.HasPrefix(line, updateAPKCommandPrefix):
				command, commandErr := parseUpdateAPKDownloadCommand(line)
				dispatcher := activeDispatcher.Load()
				if commandErr != nil || dispatcher == nil {
					if commandErr == nil {
						commandErr = errors.New("рабочий канал WDTT ещё не готов")
					}
					printUpdateAPKResult(command.requestID, commandErr)
					continue
				}
				go func() {
					requestCtx, requestCancel := context.WithTimeout(ctx, 20*time.Minute)
					defer requestCancel()
					printUpdateAPKResult(command.requestID, dispatcher.downloadUpdateAPK(requestCtx, command))
				}()
			case strings.HasPrefix(line, opaqueHTTPSCommandPrefix):
				command, commandErr := parseOpaqueHTTPSCommand(line)
				dispatcher := activeDispatcher.Load()
				if commandErr != nil || dispatcher == nil {
					if commandErr == nil {
						commandErr = errors.New("рабочий канал WDTT ещё не готов")
					}
					printOpaqueHTTPSResult(command.requestID, nil, commandErr)
					continue
				}
				go func() {
					requestCtx, requestCancel := context.WithTimeout(ctx, 10*time.Second)
					defer requestCancel()
					payload, requestErr := dispatcher.requestOpaqueHTTPS(requestCtx, command)
					printOpaqueHTTPSResult(command.requestID, payload, requestErr)
				}()
			case strings.HasPrefix(line, deploySafeCommandPrefix):
				command, commandErr := parseDeploySafeCommand(line)
				dispatcher := activeDispatcher.Load()
				if commandErr != nil || dispatcher == nil {
					if commandErr == nil {
						commandErr = errors.New("рабочий канал WDTT ещё не готов")
					}
					printDeploySafeResult(command.requestID, commandErr)
					continue
				}
				go func() {
					requestCtx, requestCancel := context.WithTimeout(ctx, 3*time.Minute)
					defer requestCancel()
					printDeploySafeResult(command.requestID, dispatcher.executeDeploySafe(requestCtx, command))
				}()
			case line == "STOP":
				log.Printf("[STDIN] Команда STOP")
				cancel()
				return
			case strings.HasPrefix(line, "CAPTCHA_RESULT|"):
				result := parseCaptchaResultPayload(strings.TrimPrefix(line, "CAPTCHA_RESULT|"))
				enqueueCaptchaResult(result)
				log.Printf("[КАПЧА] Результат от Kotlin принят (request=%q)", result.RequestID)
			default:
				log.Printf("[STDIN] Неизвестная команда проигнорирована")
			}
		}
		platformStdinClosed(cancel)
	}()

	ppid := os.Getppid()
	go func() {
		for {
			time.Sleep(2 * time.Second)
			if os.Getppid() != ppid {
				os.Exit(0)
			}
		}
	}()

	host := flag.String("turn", "", "переопределить IP TURN")
	port := flag.String("port", "", "переопределить порт TURN")
	listen := flag.String("listen", "127.0.0.1:9000", "локальный адрес")
	vkHash := flag.String("vk", "", "хеши VK-звонков (через запятую)")
	peerAddr := flag.String("peer", "", "адрес:порт VPS сервера")
	numW := flag.Int("n", 24, "количество воркеров (кратно 9)")
	checkHashes := flag.Bool("check-hashes", false, "проверить VK-хеши и выйти")
	configFirstStart := flag.Bool(
		"config-first-start",
		false,
		"дождаться GETCONF перед запуском остальных воркеров",
	)
	hashFallback := flag.Bool(
		"hash-fallback",
		false,
		"использовать остальные VK-хеши как резерв групп",
	)

	experiment := flag.String("transport-experiment", experimentAuto, "transport compatibility: auto|standard|uplink")
	metrics := flag.Bool("transport-metrics", false, "обезличенные метрики очередей и порядка пакетов")
	deviceID := flag.String("device-id", "unknown", "уникальный ID устройства")
	deviceInfo := flag.String("device-info", "", "JSON с безопасной информацией об устройстве")
	transportSessionFlag := flag.String("transport-session", "", "поколение текущего запуска транспорта")
	connPassword := flag.String("password", "", "пароль подключения")
	captchaMode := flag.String("captcha-mode", "auto", "режим обхода капчи (auto/wv/rjs)")
	vkAuthorized := flag.Bool("vk-authorized", false, "получать TURN через локальную авторизованную сессию Android")
	vkTeams := flag.Bool("vk-teams", false, "гостевой доступ ВК Teams без аккаунта и хешей")
	vkCallsPreflight := flag.Bool("vkcalls-preflight", true, "пробовать VKCalls до captcha-цепочки")
	connectionUDPBackoff := flag.Int("connection-udp-backoff", 0, "пауза после недавнего отказа UDP, секунды")
	turnStreamFirst := flag.Bool(
		"turn-stream-first",
		false,
		"использовать только TURN/TLS, TURN/TCP и MASQUE HTTP/2",
	)
	turnSNI := flag.String(
		"turn-sni",
		"",
		"SNI белого списка для TURN/TLS (используется только внешним TLS-соединением)",
	)
	rtMasque := flag.Bool(
		"rt-masque",
		false,
		"резерв WARP CONNECT-IP по разрешённым протоколам HTTP/2 и HTTP/3",
	)
	rtMasqueConfig := flag.String(
		"rt-masque-config",
		"",
		"путь к приватной конфигурации enrollment WARP MASQUE",
	)
	rtMasqueAcceptTOS := flag.Bool(
		"rt-masque-accept-tos",
		false,
		"пользователь подтвердил условия Cloudflare для первой регистрации WARP",
	)
	warpAPIRelay := flag.String(
		"warp-api-relay",
		"",
		"локальный loopback-выход только для регистрации WARP API",
	)
	fingerprint := flag.String("fingerprint", "firefox", "браузерный фингерпринт (firefox, chrome, safari, ios, android)")
	clientIdsFlag := flag.String("client-ids", "", "ID клиентов VK через запятую")
	startupConfigStdin := flag.Bool(
		"startup-config-stdin",
		false,
		"получить секретные параметры запуска из stdin",
	)
	clientMode := flag.String("mode", "vpn", "режим выхода: vpn, auto, socks5 или http")
	proxyListen := flag.String("proxy-listen", "127.0.0.1:1080", "основной адрес автоматического прокси")
	proxyExtraListen := flag.String("proxy-extra-listen", "", "дополнительный точный IPv4-адрес прокси")
	proxyAuth := flag.Bool("proxy-auth", false, "требовать логин и пароль автоматического прокси из stdin")
	socksListen := flag.String("socks-listen", "127.0.0.1:1080", "локальный адрес SOCKS5")
	socksUDP := flag.Bool("socks-udp", true, "разрешить SOCKS5 UDP ASSOCIATE")
	socksAuth := flag.Bool("socks-auth", false, "требовать логин и пароль SOCKS5 из stdin")
	httpListen := flag.String("http-listen", "127.0.0.1:8080", "локальный адрес HTTP CONNECT")
	httpAuth := flag.Bool("http-auth", false, "требовать логин и пароль HTTP-прокси из stdin")
	proxyAllowedCIDR := flag.String("proxy-allow-cidr", "", "разрешённая подсеть клиента для LAN-прокси")

	flag.Parse()
	if *vkTeams {
		dnsProbeHost = "u.myteam.vmailru.net"
	}
	setupPlatformNetwork()
	transportMetricsEnabled = *metrics
	var startupSecrets nativeStartupSecrets
	if *startupConfigStdin {
		select {
		case result := <-startupConfigCh:
			if result.err != nil {
				log.Fatal("[КЛИЕНТ] Некорректная конфигурация запуска из stdin")
			}
			startupSecrets = result.secrets
			*vkHash = startupSecrets.VKHashes
			*connPassword = startupSecrets.ConnectionPassword
		case <-time.After(10 * time.Second):
			log.Fatal("[КЛИЕНТ] Конфигурация запуска из stdin не получена")
		case <-ctx.Done():
			return
		}
	}
	if err := preparePlatformNetwork(*checkHashes); err != nil {
		log.Fatal("[UNDERLAY] Physical network unavailable")
	}
	if err := configurePlatformRouting(startupSecrets.Routing); err != nil {
		log.Fatal("VPN_ERROR|routing")
	}
	normalizedClientMode := strings.ToLower(strings.TrimSpace(*clientMode))
	if err := validatePlatformMode(normalizedClientMode, *checkHashes); err != nil {
		log.Fatal(err)
	}
	if normalizedClientMode != "vpn" && normalizedClientMode != "auto" && normalizedClientMode != "socks5" && normalizedClientMode != "http" {
		log.Fatal("[КЛИЕНТ] Режим должен быть vpn, auto, socks5 или http")
	}
	if normalizedClientMode != "vpn" {
		primaryListen := *proxyListen
		authEnabled := *proxyAuth
		if normalizedClientMode == "socks5" {
			primaryListen = *socksListen
			authEnabled = *socksAuth
		} else if normalizedClientMode == "http" {
			primaryListen = *httpListen
			authEnabled = *httpAuth
		}
		listenAddresses := []string{primaryListen}
		if strings.TrimSpace(*proxyExtraListen) != "" {
			listenAddresses = append(listenAddresses, *proxyExtraListen)
		}
		if _, _, err := validateProxyListenAddresses(listenAddresses, *proxyAllowedCIDR, authEnabled); err != nil {
			log.Fatalf("[ПРОКСИ] %v", err)
		}
		if authEnabled && (startupSecrets.SocksUsername == "" || startupSecrets.SocksPassword == "") {
			log.Fatal("[ПРОКСИ] Включена аутентификация, но логин или пароль отсутствует")
		}
	}
	transportSession := normalizeTransportSession(*transportSessionFlag)
	if transportSession == "" {
		transportSession = newTransportSession()
	}
	activeCaptchaMode := setCaptchaMode(*captchaMode)
	setVKCallsPreflight(*vkCallsPreflight)
	authorizedVKEnabled.Store(*vkAuthorized)
	if *vkTeams {
		if *vkAuthorized || *checkHashes {
			log.Fatal("[ВК Teams] Несовместимый режим запуска")
		}
		var err error
		activeTeams, err = newTeamsProvider(startupSecrets.TeamsStore, startupSecrets.TeamsKey, startupSecrets.TeamsRetryPending)
		if err != nil {
			log.Fatal("[ВК Teams] Не удалось открыть защищённое хранилище")
		}
		*vkHash = "teams"
		*hashFallback = false
		setVKCallsPreflight(false)
		log.Print("[ВК] Режим: Без аккаунта · ВК Teams")
	}
	normalizedTurnSNI, turnSNIErr := normalizeTURNFrontSNI(*turnSNI)
	if turnSNIErr != nil {
		log.Fatalf("[КЛИЕНТ] Некорректный TURN SNI: %v", turnSNIErr)
	}
	mode := "UDP: сначала UDP, при недоступности — TCP/TLS"
	if *turnStreamFirst {
		mode = "TCP/TLS: внешний UDP и HTTP/3 запрещены"
	}
	log.Printf("[ПОДКЛЮЧЕНИЕ] %s", mode)
	if normalizedTurnSNI != "" {
		log.Printf("[TURN] Внешний TLS SNI=%s", normalizedTurnSNI)
	}

	if *vkHash == "" {
		log.Fatal("[КЛИЕНТ] Нужен -vk")
	}

	if *fingerprint != "" {
		SetActiveFingerprint(*fingerprint)
	}
	customClientID := os.Getenv("WDTT_CUSTOM_VK_CLIENT_ID")
	customClientSecret := os.Getenv("WDTT_CUSTOM_VK_CLIENT_SECRET")
	_ = os.Unsetenv("WDTT_CUSTOM_VK_CLIENT_ID")
	_ = os.Unsetenv("WDTT_CUSTOM_VK_CLIENT_SECRET")
	if *startupConfigStdin {
		customClientID = startupSecrets.CustomVKClientID
		customClientSecret = startupSecrets.CustomVKClientSecret
	}
	if !*vkTeams && *clientIdsFlag != "" {
		SetActiveClientIds(*clientIdsFlag)
	}
	if !*vkTeams && !authorizedVKEnabled.Load() && (customClientID != "" || customClientSecret != "") {
		if err := SetCustomVKCredentials(customClientID, customClientSecret); err != nil {
			log.Fatalf("[КЛИЕНТ] Некорректные пользовательские реквизиты VK: %v", err)
		}
	}

	hashes := ParseHashes(*vkHash)
	if len(hashes) == 0 {
		log.Fatal("[КЛИЕНТ] Нет хешей VK")
	}

	if *checkHashes {
		SetHashCheckMode(true)
		runHashChecks(ctx, hashes, *turnStreamFirst, normalizedTurnSNI)
		return
	}

	if *peerAddr == "" {
		log.Fatal("[КЛИЕНТ] Нужен -peer")
	}

	cleanPeerAddr := strings.TrimSpace(*peerAddr)
	peerEndpoint, err := parsePeerEndpoint(cleanPeerAddr)
	if err != nil {
		log.Fatalf("[КЛИЕНТ] Ошибка адреса сервера: %v", err)
	}
	peer, err := waitForPeerUDPAddr(ctx, peerEndpoint)
	if err != nil {
		if errors.Is(err, context.Canceled) {
			return
		}
		log.Fatalf("[КЛИЕНТ] Не удалось определить адрес сервера: %v", err)
	}

	if *connPassword == "" {
		log.Fatal("[КЛИЕНТ] Нужен -password: WRAP ключ теперь выводится из пароля подключения")
	}

	// WRAP key
	wrapKey, err := deriveWrapKey(*connPassword)
	if err != nil {
		log.Fatalf("[КЛИЕНТ] WRAP key derive: %v", err)
	}

	// Лимит воркеров
	if *numW > maxClientWorkers {
		*numW = maxClientWorkers
	}
	if *numW < workersPerGroup {
		*numW = workersPerGroup
	}
	*numW = (*numW / workersPerGroup) * workersPerGroup
	useConfigFirstStart := true // Both connection modes verify the server before adding workers.
	_ = configFirstStart        // Retained CLI option for callers using the existing startup contract.
	useHashFallback := *hashFallback

	var masqueManager *warpMasqueManager
	if *rtMasque {
		if err := configureWarpAPIRelay(*warpAPIRelay); err != nil {
			log.Printf("[MASQUE] Локальный выход для регистрации WARP отклонён: %v; продолжаем прямые попытки", err)
		}
		masqueManager, err = newWarpMasqueManager(ctx, *rtMasqueConfig, normalizedTurnSNI, *rtMasqueAcceptTOS)
		if err != nil {
			log.Printf("[MASQUE] Не удалось подготовить резерв: %v; подключение без MASQUE остаётся доступно", err)
			masqueManager = nil
		} else {
			defer masqueManager.Close()
			masqueManager.singleEnrollment = true
			if *turnStreamFirst {
				log.Print("[MASQUE] Включён резерв: только HTTP/2 (TCP/443); HTTP/3 запрещён режимом TCP/TLS")
			} else {
				log.Print("[MASQUE] Включён резерв: доступны HTTP/2 (TCP/443) и HTTP/3 (QUIC/443)")
			}
		}
	}

	if err := validateTransportExperiment(*experiment); err != nil {
		log.Fatal(err)
	}
	tp := &TurnParams{
		Experiment:  *experiment,
		Host:        *host,
		Port:        *port,
		Hashes:      hashes,
		TLSFrontSNI: normalizedTurnSNI,
		Masque:      masqueManager,
		WrapKey:     wrapKey,
	}

	tp.NoUDP = *turnStreamFirst
	{
		tp.Auto = connectionController.Load()
		tp.Auto.configure("", *turnStreamFirst)
		tp.Auto.deferUDP(time.Duration(max(0, min(300, *connectionUDPBackoff))) * time.Second)
		transportLifecycleMu.Lock()
		if transportSleeping {
			tp.Auto.command("DEVICE_SLEEP")
		}
		if atomic.LoadInt32(&pauseFlag) != 0 {
			tp.Auto.command("PAUSE")
		}
		connectionController.Store(tp.Auto)
		transportLifecycleMu.Unlock()
	}
	// Слушаем локально с ожиданием (если старый процесс еще не убит Parent Watcher'ом)
	var localConn net.PacketConn
	actualListenAddr := *listen
	for i := 0; localConn == nil && i < 5; i++ {
		localConn, err = net.ListenPacket("udp", actualListenAddr)
		if err == nil {
			break
		}
		log.Printf("[ОЖИДАНИЕ] Порт %s занят (возможно, старый процесс завершается). Жду... (%d/5)", actualListenAddr, i+1)
		time.Sleep(1 * time.Second)
	}

	if err != nil {
		log.Printf("[АВТО-ПОРТ] Порт %s всё ещё занят. Пробую случайный динамический порт...", actualListenAddr)
		actualListenAddr = "127.0.0.1:0"
		localConn, err = net.ListenPacket("udp", actualListenAddr)
		if err != nil {
			log.Fatalf("[ФАТАЛ] Ошибка бинда динамического порта: %v", err)
		}
	}
	if uc, ok := localConn.(*net.UDPConn); ok {
		_ = uc.SetReadBuffer(socketBufSize)
		_ = uc.SetWriteBuffer(socketBufSize)
	}
	stopLocalConn := context.AfterFunc(ctx, func() { _ = localConn.Close() })
	defer stopLocalConn()

	_, localPort, _ := net.SplitHostPort(localConn.LocalAddr().String())
	if localPort == "" {
		localPort = "9000"
	}

	numGroups := *numW / workersPerGroup

	wrapStatus := "OFF"
	if len(wrapKey) == wrapKeyLen {
		wrapStatus = "ON (password HKDF + RTP AEAD)"
	}

	captchaStatus := "AUTO: each fresh challenge starts with WBV Auto -> Go v2 -> Manual WBV"
	switch activeCaptchaMode {
	case "wv":
		captchaStatus = "WBV selected in Android"
	case "rjs":
		captchaStatus = "RJS: each fresh challenge starts with WBV Auto -> Go v2 -> Manual WBV"
	}

	log.Println("[КЛИЕНТ] ═══════════════════════════════════════")
	if !*vkTeams {
		log.Printf("[КЛИЕНТ] VK Creds: Client IDs: %s", GetActiveClientIdsString())
	}
	log.Printf("[КЛИЕНТ] TLS: %s fingerprint", GetActiveFingerprint())
	log.Printf("[КЛИЕНТ] Воркеров: %d (групп: %d, по %d)", *numW, numGroups, workersPerGroup)
	if *vkTeams {
		log.Print("[КЛИЕНТ] ВК Teams: гостевой доступ; хеши и личный аккаунт не используются")
	} else {
		log.Printf("[КЛИЕНТ] Хешей: %d", len(hashes))
	}
	log.Printf("[КЛИЕНТ] Слушаю: %s | Пир: %s", *listen, cleanPeerAddr)
	log.Printf("[КЛИЕНТ] Протокол: UDP")
	log.Printf("[КЛИЕНТ] WRAP: %s", wrapStatus)
	log.Printf("[WRAP] Ключ выведен из пароля, режим RTP AEAD активен")
	log.Printf("[КЛИЕНТ] Идентификатор устройства инициализирован")
	if !*vkTeams {
		log.Printf("[КЛИЕНТ] Captcha: %s", captchaStatus)
	}
	log.Println("[КЛИЕНТ] ═══════════════════════════════════════")

	stats := NewStats()
	shutdownCh := make(chan struct{})
	go func() {
		<-ctx.Done()
		close(shutdownCh)
	}()
	go stats.RunLoop(shutdownCh)

	var localPackets relayPacketIO = localConn
	var wireguardBind conn.Bind
	// Keep the selected port reserved for the advertised endpoint. On Windows
	// the peer lives inside this process; exchanging these packets needs no OS routing.
	if addr, parseErr := netip.ParseAddrPort(localConn.LocalAddr().String()); runtime.GOOS == "windows" && parseErr == nil && addr.Addr().IsLoopback() {
		relay := newEmbeddedRelay(ctx, addr)
		localPackets, wireguardBind = relay, relay
	} else {
		wireguardBind = conn.NewDefaultBind()
	}
	transportCtx := prepareTransportContext(ctx, normalizedClientMode == "vpn")
	disp := NewDispatcher(ctx, localPackets, stats, *experiment)
	configurePlatformTelemetry(disp, *numW)
	disp.setUnansweredUserTrafficHealthEnabled(normalizedClientMode == "vpn")
	transportLifecycleMu.Lock()
	activeDispatcher.Store(disp)
	if transportSleeping {
		disp.noteDeviceSleep()
	}
	transportLifecycleMu.Unlock()
	defer disp.Shutdown()

	configCh := make(chan string, 1)
	configDone := make(chan struct{})
	go func() {
		defer close(configDone)
		select {
		case rawConf, ok := <-configCh:
			if !ok || rawConf == "" {
				return
			}
			finalConf := rawConf
			if !strings.Contains(finalConf, "MTU =") {
				lines := strings.Split(finalConf, "\n")
				var newLines []string
				for _, line := range lines {
					newLines = append(newLines, line)
					if strings.TrimSpace(line) == "[Interface]" {
						newLines = append(newLines, "MTU = 1280")
					}
				}
				finalConf = strings.Join(newLines, "\n")
			}
			if normalizedClientMode == "auto" || normalizedClientMode == "socks5" || normalizedClientMode == "http" {
				wgDevice, tunnelNetwork, err := startSocksWireGuard(finalConf, wireguardBind, stats)
				if err != nil {
					log.Printf("PROXY_ERROR|Не удалось запустить userspace WireGuard: %v", err)
					cancel()
					return
				}
				defer wgDevice.Close()
				primaryListen := *proxyListen
				authEnabled := *proxyAuth
				if normalizedClientMode == "socks5" {
					primaryListen = *socksListen
					authEnabled = *socksAuth
				} else if normalizedClientMode == "http" {
					primaryListen = *httpListen
					authEnabled = *httpAuth
				}
				listenAddresses := []string{primaryListen}
				if strings.TrimSpace(*proxyExtraListen) != "" {
					listenAddresses = append(listenAddresses, *proxyExtraListen)
				}
				err = runUnifiedProxyServer(
					ctx,
					normalizedClientMode,
					listenAddresses,
					netstackSocksDialer{network: tunnelNetwork},
					authEnabled,
					startupSecrets.SocksUsername,
					startupSecrets.SocksPassword,
					*socksUDP || normalizedClientMode == "auto",
					*proxyAllowedCIDR,
					func(addresses []string) {
						log.Printf(
							"PROXY_READY|%s|%s|udp=%t|auth=%t",
							normalizedClientMode,
							strings.Join(addresses, ","),
							*socksUDP || normalizedClientMode == "auto",
							authEnabled,
						)
					},
				)
				if err != nil && ctx.Err() == nil {
					if address, portInUse := proxyPortInUseAddress(err); portInUse {
						log.Printf("[ПРОКСИ] Порт занят: %s", address)
						log.Printf("PROXY_ERROR|port_in_use|%s", address)
					} else {
						log.Printf("PROXY_ERROR|startup|%v", err)
					}
					cancel()
				}
				return
			}
			if err := runPlatformVPN(transportCtx, finalConf, localConn.LocalAddr().String(), wireguardBind, stats); err != nil && ctx.Err() == nil {
				log.Println("VPN_ERROR|runtime")
				cancel()
			}
		case <-ctx.Done():
		}
	}()

	var wg sync.WaitGroup
	workerIDCounter := 1
	startInterval := workerStartInterval(len(hashes), *turnStreamFirst)
	workerStarts := newStartPacer(startInterval)
	credentialRequests := newCredentialRequestGate(credentialRequestCooldown)
	configStartGate := newConfigFirstStartGate(useConfigFirstStart)
	primaryCredentialsReady := make(chan struct{})
	log.Printf(
		"[КЛИЕНТ] Быстрый запуск: новый воркер каждые %v, запросы реквизитов последовательные",
		startInterval,
	)
	if !*vkTeams {
		log.Printf("[КЛИЕНТ] Распределение потоков по VK-хешам: %v", workerDistributionByHash(*numW, len(hashes)))
	} else {
		log.Printf("[ВК Teams] Гостевых групп: %d; до %d потоков на группу", numGroups, workersPerGroup)
	}

	for g := 0; g < numGroups; g++ {
		isFirst := (g == 0)
		var waitForPrimaryCredentials <-chan struct{}
		var signalPrimaryCredentials chan<- struct{}
		if isFirst {
			signalPrimaryCredentials = primaryCredentialsReady
		} else {
			waitForPrimaryCredentials = primaryCredentialsReady
		}

		ids := make([]int, workersPerGroup)
		for i := range ids {
			ids[i] = workerIDCounter
			workerIDCounter++
		}

		gID := g + 1
		var cc chan<- string
		if isFirst {
			cc = configCh
		}

		wg.Add(1)
		go func(
			groupID int,
			isFirstGroup bool,
			configChan chan<- string,
			workerIds []int,
			startHashIndex int,
			waitPrimary <-chan struct{},
			signalPrimary chan<- struct{},
		) {
			defer wg.Done()
			WorkerGroup(transportCtx, cancel, groupID, startHashIndex, tp, peer, disp, localPort,
				isFirstGroup, configChan, workerIds, *numW, useHashFallback, &pauseFlag,
				*deviceID, *connPassword, *deviceInfo, transportSession, stats, *turnStreamFirst,
				configStartGate, workerStarts, credentialRequests, waitPrimary, signalPrimary)
		}(gID, isFirst, cc, ids, g, waitForPrimaryCredentials, signalPrimaryCredentials)
	}

	wg.Wait()
	close(configCh)
	<-configDone
	log.Println("[КЛИЕНТ] Все воркеры завершены")
}

func newTransportSession() string {
	var value [16]byte
	if _, err := rand.Read(value[:]); err == nil {
		return hex.EncodeToString(value[:])
	}
	return fmt.Sprintf("fallback-%d-%d", time.Now().UnixNano(), os.Getpid())
}

func normalizeTransportSession(value string) string {
	value = strings.TrimSpace(value)
	if len(value) < 16 || len(value) > 64 {
		return ""
	}
	for _, char := range value {
		if (char >= 'a' && char <= 'z') ||
			(char >= 'A' && char <= 'Z') ||
			(char >= '0' && char <= '9') ||
			char == '-' || char == '_' {
			continue
		}
		return ""
	}
	return value
}
