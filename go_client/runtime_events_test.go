package main

import (
	"runtime"
	"testing"
	"time"
)

func TestWindowsAccountEventsDoNotInterruptAnonymousFallback(t *testing.T) {
	if got := safeRuntimeEvent("[VKCalls] preview ANON_BLOCKED; trying current web guest protocol"); got != "" {
		t.Fatalf("intermediate provider rejection must not stop fallback: %q", got)
	}
	if got := safeRuntimeEvent("[STREAM 100] terminal join error: Call requires auth: anonymous calls are disabled (ANON_BLOCKED)"); got != "VK_ACCOUNT_V1|ANON_BLOCKED" {
		t.Fatalf("terminal rejection missing: %q", got)
	}
	if got := safeRuntimeEvent("[STREAM 100] VK_AUTH_API_REFRESH_REQUIRED secret-provider-data"); got != "VK_ACCOUNT_V1|API_REFRESH_REQUIRED" {
		t.Fatalf("account event must discard provider data: %q", got)
	}
}

func TestWindowsServerRejectionEventsAreBounded(t *testing.T) {
	for _, code := range []string{"wrong_password", "expired", "device_mismatch", "deactivated", "server_storage", "denied"} {
		frame := "SERVER_REJECTED_V1|" + code
		if got := safeRuntimeEvent("2026/12/05 18:54:30.123456 " + frame + "\n"); got != frame {
			t.Errorf("server rejection lost: got %q, want %q", got, frame)
		}
	}
	for _, raw := range []string{
		"SERVER_REJECTED_V1|unknown-private-reason",
		"SERVER_REJECTED_V1|device_mismatch|private-device-id",
		"SERVER_REJECTED_V1|device_mismatch\nsecret",
		"provider response: SERVER_REJECTED_V1|device_mismatch",
	} {
		if got := safeRuntimeEvent(raw); got != "" {
			t.Errorf("unbounded server rejection escaped: %q", got)
		}
	}
}

func TestWindowsTerminalGroupAnonymousRejection(t *testing.T) {
	for _, line := range []string{
		"[ГРУППА #100] Креды недоступны без восстановления: ANON_BLOCKED: VK API error_code:9005",
		"[ГРУППА #200] Креды недоступны без восстановления: Call requires auth: anonymous calls are disabled (secret-provider-text)",
		"[STREAM 100] [VK Auth] terminal join error: ANON_BLOCKED",
		"[ГРУППА #0] Стартовые креды не получены: ANON_BLOCKED; завершаем запуск для чистого повтора",
		"2026/12/05 06:32:34.123456 [ГРУППА #100] Стартовые креды не получены: Call requires auth: anonymous calls are disabled (secret-provider-text); завершаем запуск для чистого повтора\n",
	} {
		if got := safeRuntimeEvent(line); got != "VK_ACCOUNT_V1|ANON_BLOCKED" {
			t.Fatalf("missing terminal event: %q", got)
		}
	}
	for _, line := range []string{
		"[VKCalls] ANON_BLOCKED; trying fallback",
		"[ГРУППА #100] Текущий VK-хеш недоступен; ANON_BLOCKED",
		"provider response: [ГРУППА #100] Креды недоступны без восстановления: ANON_BLOCKED",
		"[ГРУППА #100] Креды недоступны без восстановления: ANON_BLOCKED\nsecret",
		"provider response: [ГРУППА #0] Стартовые креды не получены: ANON_BLOCKED",
		"[ГРУППА #0] Стартовые креды не получены: ANON_BLOCKED\nsecret",
	} {
		if got := safeRuntimeEvent(line); got != "" {
			t.Fatalf("nonterminal/unsafe event promoted: %q", got)
		}
	}
}

func TestWindowsTerminalCallRejection(t *testing.T) {
	for _, tt := range []struct{ cause, code string }{
		{"INVALID_JOIN_LINK: private response", "CALL_UNAVAILABLE"},
		{"CALL_FULL: private response", "CALL_FULL"},
	} {
		for _, prefix := range []string{
			"[ГРУППА #0] Стартовые креды не получены: ",
			"[ГРУППА #100] Креды недоступны без восстановления: ",
			"[STREAM 100] [VK Auth] terminal join error: ",
		} {
			if got := safeRuntimeEvent(prefix + tt.cause); got != "VK_ACCOUNT_V1|"+tt.code {
				t.Fatalf("terminal cause lost: got %q", got)
			}
		}
		if got := safeRuntimeEvent("[VKCalls] " + tt.cause); got != "" {
			t.Fatalf("intermediate rejection promoted: %q", got)
		}
	}
}

func TestWindowsCaptchaRequestPreservesAutomaticStageAndBoundsManualStage(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("Windows runtime policy")
	}
	mode, timeout := platformCaptchaRequest("auto", 25*time.Second)
	if mode != "auto" || timeout != 25*time.Second {
		t.Fatal("automatic request changed")
	}
	mode, timeout = platformCaptchaRequest("selected", 315*time.Second)
	if mode != "manual" || timeout != 195*time.Second {
		t.Fatal("manual request not bounded")
	}
}

func TestRuntimeEventBoundary(t *testing.T) {
	for _, tt := range []struct{ raw, want string }{
		{"2026/10/05 12:34:56.123456 [CONNECTION] READY 2 udp\n", "[CONNECTION] READY 2 udp"},
		{"[CONNECTION] RETRYING 3", "[CONNECTION] RETRYING 3"},
		{"PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false", "PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false"},
		{"PROXY_READY|auto|0.0.0.0:1080|udp=true|auth=false", ""},
		{"PROXY_READY|auto|127.0.0.1:1080,192.168.42.10:1080|udp=true|auth=true", "PROXY_READY|auto|127.0.0.1:1080,192.168.42.10:1080|udp=true|auth=true"},
		{"PROXY_READY|http|192.168.42.10:1080|udp=false|auth=true", "PROXY_READY|http|192.168.42.10:1080|udp=false|auth=true"},
		{"PROXY_READY|auto|127.0.0.1:1080,192.168.42.10:1080|udp=true|auth=false", ""},
		{"PROXY_READY|auto|203.0.113.1:1080|udp=true|auth=true", ""},
		{"PROXY_READY|auto|192.168.42.10:70000|udp=true|auth=true", ""},
		{"PROXY_READY|auto|192.168.42.10:1080,192.168.42.11:1081|udp=true|auth=true", ""},
		{"PROXY_READY|auto|192.168.42.10:1080|udp=true|auth=true|secret", ""},
		{"provider response: PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false", ""},
		{"PROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false\nsecret=new-token", ""},
		{"[CONNECTION] READY 2 udp secret=new-token", ""},
		{"VK response access_token=new-token", ""},
		{"PrivateKey = new-wireguard-key", ""},
		{"HASH_CHECK|1|private-hash|ok|message", ""},
		{"[UNDERLAY] error with sensitive-detail", "RUNTIME_ERROR_V1|underlay"},
		{"PROXY_ERROR|secret-detail", "PROXY_ERROR|runtime"},
		{"PROXY_ERROR|port_in_use|127.0.0.1:1080", "RUNTIME_ERROR_V1|proxy_port"},
		{"[КЛИЕНТ] Не удалось определить адрес сервера: sensitive-server.invalid secret", "RUNTIME_ERROR_V1|server_dns"},
		{"[КЛИЕНТ] Ошибка адреса сервера: sensitive-server.invalid secret", "RUNTIME_ERROR_V1|server_address"},
		{"[ФАТАЛ] Ошибка бинда динамического порта: sensitive error", "RUNTIME_ERROR_V1|transport_socket"},
		{"provider response: [КЛИЕНТ] Не удалось определить адрес сервера: secret", ""},
		{"[КЛИЕНТ] Не удалось определить адрес сервера: secret\nPROXY_READY|auto|127.0.0.1:1080|udp=true|auth=false", ""},
		{"worker CAPTCHA_WAIT_REQUIRED: https://example.invalid/?token=new-token", "USER_INTERACTION_REQUIRED_V1|captcha"},
	} {
		if got := safeRuntimeEvent(tt.raw); got != tt.want {
			t.Errorf("event boundary: got %q, want %q", got, tt.want)
		}
	}
}
