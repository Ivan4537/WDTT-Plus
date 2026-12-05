package main

import (
	"net"
	"net/netip"
	"regexp"
	"strconv"
	"strings"
)

var safeRuntimeLogLine = regexp.MustCompile(`^(\[CONNECTION\] (READY [0-9]+ (udp|tcp|tls|tls-front|h2|h3)|TRY (udp|tcp|tls|tls-front|h2|h3)|PAUSED [0-9]+ [0-9]+|RETRYING [0-9]+)|PROXY_READY\|(auto|socks5|http)\|127\.0\.0\.1:[0-9]+\|udp=(true|false)\|auth=(true|false))$`)
var runtimeLogTimestamp = regexp.MustCompile(`^\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}\.\d{6} `)

// Rejection details come from the server. Only these public reason codes may
// cross the Windows IPC/log boundary; an unknown reason has no raw text.
func serverRejectionCode(reason string) string {
	switch reason {
	case "wrong_password", "expired", "device_mismatch", "deactivated", "server_storage", "denied":
		return reason
	default:
		return "denied"
	}
}

// Only the Windows logger calls this filter. It is platform-independent so
// regression tests can exercise provider-secret rejection on every CI host.
func safeRuntimeEvent(raw string) string {
	line := strings.TrimSpace(raw)
	line = runtimeLogTimestamp.ReplaceAllString(line, "")
	if strings.ContainsAny(line, "\r\n") {
		return "" // never promote a machine-event substring in a provider response
	}
	switch {
	case strings.HasPrefix(line, "SERVER_REJECTED_V1|"):
		code := strings.TrimPrefix(line, "SERVER_REJECTED_V1|")
		if code == serverRejectionCode(code) {
			return line
		}
		return ""
	case strings.Contains(line, "VK_AUTH_"):
		for _, code := range []string{"API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED", "LOGIN_REQUIRED", "SESSION_EXPIRED", "SESSION_RENEW_REQUIRED", "ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED", "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE", "LOGOUT_PENDING", "STORAGE_LOCKED", "VK_7", "VK_15", "VK_1051"} {
			if strings.Contains(line, "VK_AUTH_"+code) {
				return "VK_ACCOUNT_V1|" + code
			}
		}
		return ""
	case terminalCredentialFailure(line) && (strings.Contains(line, "ANON_BLOCKED") || strings.Contains(line, "Call requires auth: anonymous calls are disabled")):
		return "VK_ACCOUNT_V1|ANON_BLOCKED"
	case terminalCredentialFailure(line) && strings.Contains(line, "INVALID_JOIN_LINK"):
		return "VK_ACCOUNT_V1|CALL_UNAVAILABLE"
	case terminalCredentialFailure(line) && strings.Contains(line, "CALL_FULL"):
		return "VK_ACCOUNT_V1|CALL_FULL"
	case line == "TRAFFIC_STATUS_V1|quota_both_exhausted" || line == "TRAFFIC_STATUS_V1|available" || line == "TRAFFIC_STATUS_V1|quota_exhausted" || line == "TRAFFIC_STATUS_V1|quota_download_exhausted" || line == "TRAFFIC_STATUS_V1|quota_upload_exhausted" || line == "TRAFFIC_STATUS_V1|paused":
		return line
	case validRuntimePaths(line):
		return line
	case validTrafficCounters(line):
		return line
	case validRuntimeTelemetry(line):
		return line
	case safeRuntimeLogLine.MatchString(line):
		return line
	case safeProxyReady(line):
		return line
	case strings.HasPrefix(line, "[КЛИЕНТ] Не удалось определить адрес сервера:"):
		return "RUNTIME_ERROR_V1|server_dns"
	case strings.HasPrefix(line, "[КЛИЕНТ] Ошибка адреса сервера:"):
		return "RUNTIME_ERROR_V1|server_address"
	case strings.HasPrefix(line, "[ФАТАЛ] Ошибка бинда динамического порта:"):
		return "RUNTIME_ERROR_V1|transport_socket"
	case strings.HasPrefix(line, "PROXY_ERROR|port_in_use|"):
		return "RUNTIME_ERROR_V1|proxy_port"
	case strings.HasPrefix(line, "PROXY_ERROR|"):
		return "PROXY_ERROR|runtime"
	case strings.HasPrefix(line, "VPN_ERROR|"):
		return "VPN_ERROR|runtime"
	case strings.Contains(line, "CAPTCHA_WAIT_REQUIRED") || strings.Contains(line, "FATAL_CAPTCHA"):
		return "USER_INTERACTION_REQUIRED_V1|captcha"
	case strings.HasPrefix(line, "[UNDERLAY]"):
		return "RUNTIME_ERROR_V1|underlay"
	}
	return ""
}

// Both initial server-configuration fetch and later worker fetches can terminate
// after configured hash fallbacks. Keep both paths: the initial group cancels
// startup before reaching the later "Креды недоступны" log. Intermediate guest
// provider rejections must not stop that chain.
var terminalCredentialLog = regexp.MustCompile(`^(\[ГРУППА #[0-9]+\] (Креды недоступны без восстановления|Стартовые креды не получены): |\[STREAM [0-9]+\] (\[VK Auth\] )?terminal join error: )`)

func terminalCredentialFailure(line string) bool { return terminalCredentialLog.MatchString(line) }

func safeProxyReady(line string) bool {
	parts := strings.Split(line, "|")
	if len(parts) != 5 || parts[0] != "PROXY_READY" || (parts[1] != "auto" && parts[1] != "socks5" && parts[1] != "http") ||
		(parts[3] != "udp=true" && parts[3] != "udp=false") || (parts[4] != "auth=true" && parts[4] != "auth=false") {
		return false
	}
	addresses := strings.Split(parts[2], ",")
	if len(addresses) < 1 || len(addresses) > 2 {
		return false
	}
	lastPort := ""
	seen := map[string]bool{}
	for _, address := range addresses {
		host, port, err := net.SplitHostPort(address)
		ip, parseErr := netip.ParseAddr(host)
		number, portErr := strconv.Atoi(port)
		if err != nil || parseErr != nil || portErr != nil || number < 1024 || number > 65535 || !ip.Is4() ||
			(host != "127.0.0.1" && (!ip.IsPrivate() || parts[4] != "auth=true")) || seen[address] || (lastPort != "" && port != lastPort) {
			return false
		}
		seen[address] = true
		lastPort = port
	}
	return true
}
