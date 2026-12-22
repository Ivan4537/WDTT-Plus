package main

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"net"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// Android owns authenticated sessions. Only derived TURN credentials cross stdin;
// account tokens never enter argv, environment, diagnostics or the generic server.
var authorizedVKEnabled atomic.Bool
var authorizedVKReplies = struct {
	sync.Mutex
	waiters map[string]chan authorizedVKReply
}{waiters: make(map[string]chan authorizedVKReply)}

type authorizedVKReply struct {
	OK        bool     `json:"ok"`
	Username  string   `json:"username"`
	Password  string   `json:"password"`
	Addresses []string `json:"addresses"`
	Until     int64    `json:"until"`
	Code      string   `json:"code"`
	Cached    bool     `json:"cached"`
}

type authorizedVKError struct{ code string }

func (e *authorizedVKError) Error() string { return "VK_AUTH_" + e.code }

func authorizedVKNeedsAction(err error) bool {
	var auth *authorizedVKError
	if !errors.As(err, &auth) {
		return false
	}
	switch auth.code {
	case "LOGIN_REQUIRED", "SESSION_EXPIRED", "API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED",
		"ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED", "SESSION_RENEW_REQUIRED", "CAPTCHA_REQUIRED",
		"CAPTCHA_UNAVAILABLE", "LOGOUT_PENDING", "DISABLED", "STORAGE_LOCKED", "VK_7", "VK_15", "VK_1051":
		return true
	default:
		return false
	}
}

func acceptAuthorizedVKResult(line string) bool {
	if !strings.HasPrefix(line, "VK_AUTH_RESULT|") {
		return false
	}
	parts := strings.SplitN(line, "|", 3)
	if len(parts) != 3 || len(parts[1]) != 32 || len(parts[2]) > 48*1024 {
		return true
	}
	raw, err := base64.RawURLEncoding.DecodeString(parts[2])
	if err != nil || len(raw) > 32*1024 {
		return true
	}
	var result authorizedVKReply
	if json.Unmarshal(raw, &result) != nil {
		return true
	}
	if result.Code != "" {
		if len(result.Code) > 64 || strings.IndexFunc(result.Code, func(r rune) bool {
			return !(r >= 'A' && r <= 'Z') && !(r >= '0' && r <= '9') && r != '_'
		}) >= 0 {
			result = authorizedVKReply{Code: "RESPONSE"}
		}
	}
	authorizedVKReplies.Lock()
	ch := authorizedVKReplies.waiters[parts[1]]
	authorizedVKReplies.Unlock()
	if ch != nil {
		select {
		case ch <- result:
		default:
		}
	}
	return true
}

func requestAuthorizedVK(ctx context.Context, link string, streamID int, check bool) (authorizedVKReply, error) {
	if err := ctx.Err(); err != nil {
		return authorizedVKReply{}, err
	}
	var nonce [16]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		return authorizedVKReply{}, &authorizedVKError{code: "RANDOM"}
	}
	id := hex.EncodeToString(nonce[:])
	key := sha256.Sum256([]byte(link))
	kind := "turn"
	if check {
		kind = "check"
	}
	group := getCacheID(streamID)
	if group < 0 || group > 4096 {
		return authorizedVKReply{}, &authorizedVKError{code: "GROUP"}
	}
	ch := make(chan authorizedVKReply, 1)
	authorizedVKReplies.Lock()
	authorizedVKReplies.waiters[id] = ch
	authorizedVKReplies.Unlock()
	defer func() {
		authorizedVKReplies.Lock()
		delete(authorizedVKReplies.waiters, id)
		authorizedVKReplies.Unlock()
	}()
	// This is an IPC frame, not a log. The host consumes it before diagnostics.
	// A digest identifies a configured link without disclosing the invitation.
	fmt.Printf("VK_AUTH_REQUEST|%s|%x|%d|%s\n", id, key, group, kind)
	wait, cancel := context.WithTimeout(ctx, 90*time.Second)
	defer cancel()
	select {
	case response := <-ch:
		if err := ctx.Err(); err != nil {
			return authorizedVKReply{}, err
		}
		if response.Code != "" {
			return authorizedVKReply{}, &authorizedVKError{code: response.Code}
		}
		if !response.OK {
			return authorizedVKReply{}, &authorizedVKError{code: "RESPONSE"}
		}
		return response, nil
	case <-wait.Done():
		if ctx.Err() != nil {
			return authorizedVKReply{}, ctx.Err()
		}
		return authorizedVKReply{}, &authorizedVKError{code: "TIMEOUT"}
	}
}

func validateAuthorizedVKTurn(response authorizedVKReply, now time.Time) (fetchedTurnCredentials, error) {
	if len(response.Username) == 0 || len(response.Username) > 4096 || len(response.Password) == 0 || len(response.Password) > 8192 ||
		strings.ContainsAny(response.Username+response.Password, "\r\n\x00") || len(response.Addresses) == 0 || len(response.Addresses) > 32 {
		return fetchedTurnCredentials{}, &authorizedVKError{code: "RESPONSE"}
	}
	for _, address := range response.Addresses {
		host, port, err := net.SplitHostPort(address)
		if strings.HasPrefix(address, "turn:") || strings.HasPrefix(address, "turns:") {
			endpoint, parseErr := parseTURNEndpoint(address)
			host, port, err = endpoint.Host, endpoint.Port, parseErr
			if at := strings.IndexByte(address, '?'); at >= 0 && address[at+1:] != "transport=udp" && address[at+1:] != "transport=tcp" {
				err = fmt.Errorf("invalid TURN query")
			}
		}
		p, portErr := strconv.Atoi(port)
		if err != nil || portErr != nil || p < 1 || p > 65535 || host == "" || len(host) > 253 || strings.ContainsAny(host, "/\\\r\n\x00@") {
			return fetchedTurnCredentials{}, &authorizedVKError{code: "RESPONSE"}
		}
	}
	lifetime := time.UnixMilli(response.Until).Sub(now)
	if lifetime <= 0 || lifetime > 24*time.Hour {
		return fetchedTurnCredentials{}, &authorizedVKError{code: "EXPIRED"}
	}
	return fetchedTurnCredentials{Username: response.Username, Password: response.Password,
		ServerAddrs: cloneStringSlice(response.Addresses), Lifetime: lifetime, Provider: "vk-authorized"}, nil
}

func fetchAuthorizedVK(ctx context.Context, link string, streamID int) (fetchedTurnCredentials, error) {
	response, err := requestAuthorizedVK(ctx, link, streamID, false)
	if err != nil {
		return fetchedTurnCredentials{}, err
	}
	credentials, err := validateAuthorizedVKTurn(response, time.Now())
	if err == nil {
		log.Print("[VK Authorized] Сохранённая сессия VK; новый звонок не создавался")
	}
	return credentials, err
}

func classifyAuthorizedVKError(err error) (string, string, bool) {
	var auth *authorizedVKError
	if !errors.As(err, &auth) {
		return "", "", false
	}
	switch auth.code {
	case "SESSION_EXPIRED", "API_REFRESH_REQUIRED":
		return "access_required", "Обновите доступ в настройках аккаунта VK; сохранённые сессии звонков не удалены", true
	case "LOGIN_REQUIRED", "WEB_LOGIN_REQUIRED", "ACCOUNT_CHANGED", "ACCOUNT_RESTRICTED", "SESSION_RENEW_REQUIRED", "DISABLED":
		return "auth_required", "Откройте настройки авторизованных звонков VK", true
	case "CAPTCHA_REQUIRED", "CAPTCHA_UNAVAILABLE":
		return "captcha", "Пройдите проверку VK в настройках авторизованных звонков", true
	case "LIMITED":
		return "limited", "VK временно ограничил запросы", true
	case "VK_7", "VK_15", "VK_1051":
		return "auth_required", "VK не разрешил действие; проверьте вход в настройках аккаунта VK", true
	case "CALL_UNAVAILABLE":
		return "dead", "VK не разрешил присоединиться к этому звонку; повторите позже или выберите другую сохранённую ссылку", true
	default:
		return "network", "Не удалось получить ответ от авторизованной сессии VK", true
	}
}
