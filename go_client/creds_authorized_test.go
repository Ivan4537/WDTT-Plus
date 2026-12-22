package main

import (
	"bufio"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestAuthorizedVKActionRequiredNeverRotatesHashesOrRetriesAccountRequests(t *testing.T) {
	for _, code := range []string{"API_REFRESH_REQUIRED", "WEB_LOGIN_REQUIRED", "ACCOUNT_RESTRICTED", "SESSION_RENEW_REQUIRED", "CAPTCHA_UNAVAILABLE", "LOGOUT_PENDING"} {
		err := fmt.Errorf("wrapped: %w", &authorizedVKError{code: code})
		if !isTerminalGroupCredentialError(err) || shouldRotateHashAfterRepeatedCredentialError(err) || isHashFallbackCredentialError(err) {
			t.Fatalf("account action treated as a retry/invalid hash: %s", code)
		}
	}
	if isTerminalGroupCredentialError(&authorizedVKError{code: "NETWORK_CHANGED"}) {
		t.Fatal("physical network loss must remain recoverable")
	}
	status, _, _ := classifyAuthorizedVKError(&authorizedVKError{code: "API_REFRESH_REQUIRED"})
	if status != "access_required" {
		t.Fatalf("expired web access misreported: %s", status)
	}
}

func TestAuthorizedVKSessionRecoveryWaitDoesNotRequireUserActionOrRotateHashes(t *testing.T) {
	err := &authorizedVKError{code: "SESSION_RECOVERY_WAIT"}
	if authorizedVKNeedsAction(err) || isTerminalGroupCredentialError(err) ||
		shouldRotateHashAfterRepeatedCredentialError(err) || isHashFallbackCredentialError(err) {
		t.Fatal("technical session cooldown must preserve the configured hash and remain recoverable")
	}
}

func TestAuthorizedVKRequestDenialAndExpiredAccessAreNotClosedCalls(t *testing.T) {
	for _, code := range []string{"VK_7", "VK_15", "VK_1051", "WEB_LOGIN_REQUIRED", "API_REFRESH_REQUIRED", "SESSION_EXPIRED"} {
		status, _, ok := classifyAuthorizedVKError(&authorizedVKError{code: code})
		if !ok || status == "dead" || shouldRotateHashAfterRepeatedCredentialError(&authorizedVKError{code: code}) {
			t.Fatalf("request/access refusal treated as a closed call: %s", code)
		}
	}
	_, message, _ := classifyAuthorizedVKError(&authorizedVKError{code: "CALL_UNAVAILABLE"})
	if strings.Contains(strings.ToLower(message), "закрыт") {
		t.Fatal("join refusal alone does not prove that the call was closed")
	}
}

func TestAuthorizedVKConcurrentCancellationAndDuplicateReplies(t *testing.T) {
	const count = 200
	channels := make([]chan authorizedVKReply, count)
	ids := make([]string, count)
	for i := range channels {
		ids[i] = fmt.Sprintf("%032x", i+1)
		channels[i] = make(chan authorizedVKReply, 1)
		authorizedVKReplies.Lock()
		authorizedVKReplies.waiters[ids[i]] = channels[i]
		authorizedVKReplies.Unlock()
	}
	var wg sync.WaitGroup
	for i := range channels {
		for repeat := 0; repeat < 3; repeat++ {
			wg.Add(1)
			go func(i int) {
				defer wg.Done()
				raw, _ := json.Marshal(authorizedVKReply{OK: true, Username: ids[i]})
				acceptAuthorizedVKResult("VK_AUTH_RESULT|" + ids[i] + "|" + base64.RawURLEncoding.EncodeToString(raw))
			}(i)
		}
		wg.Add(1)
		go func(i int) {
			defer wg.Done()
			authorizedVKReplies.Lock()
			delete(authorizedVKReplies.waiters, ids[i])
			authorizedVKReplies.Unlock()
		}(i)
	}
	wg.Wait()
	for i, ch := range channels {
		select {
		case r := <-ch:
			if r.Username != ids[i] {
				t.Fatal("reply crossed request boundary")
			}
		default:
		}
	}
	authorizedVKReplies.Lock()
	remaining := len(authorizedVKReplies.waiters)
	authorizedVKReplies.Unlock()
	if remaining != 0 {
		t.Fatalf("leaked cancelled requests: %d", remaining)
	}
}

func TestAuthorizedVKBrokerCorrelatesReplyWithoutExposingInvitation(t *testing.T) {
	old := os.Stdout
	read, write, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	os.Stdout = write
	defer func() { os.Stdout = old; read.Close(); write.Close() }()
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	done := make(chan error, 1)
	hash := strings.Repeat("q", 43)
	go func() {
		reply, err := requestAuthorizedVK(ctx, hash, 100, true)
		if err == nil && !reply.OK {
			err = errors.New("missing success")
		}
		done <- err
	}()
	line, err := bufio.NewReader(read).ReadString('\n')
	if err != nil {
		t.Fatal(err)
	}
	parts := strings.Split(strings.TrimSpace(line), "|")
	if len(parts) != 5 || len(parts[1]) != 32 || len(parts[2]) != 64 || parts[4] != "check" || strings.Contains(line, hash) {
		t.Fatalf("invalid IPC frame shape")
	}
	encoded := base64.RawURLEncoding.EncodeToString([]byte(`{"ok":true}`))
	acceptAuthorizedVKResult("VK_AUTH_RESULT|" + strings.Repeat("0", 32) + "|" + encoded)
	select {
	case <-done:
		t.Fatal("unrelated reply completed request")
	default:
	}
	acceptAuthorizedVKResult("VK_AUTH_RESULT|" + parts[1] + "|" + encoded)
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	// Late/duplicate replies never create another request or retain an abandoned waiter.
	acceptAuthorizedVKResult("VK_AUTH_RESULT|" + parts[1] + "|" + encoded)
	authorizedVKReplies.Lock()
	count := len(authorizedVKReplies.waiters)
	authorizedVKReplies.Unlock()
	if count != 0 {
		t.Fatalf("leaked waiters: %d", count)
	}
}

func TestAuthorizedVKCancelledRecoveryNeverFallsBackToGuestOrCreatesCalls(t *testing.T) {
	old := os.Stdout
	read, write, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	os.Stdout = write
	defer func() { os.Stdout = old; read.Close(); write.Close(); authorizedVKEnabled.Store(false) }()
	authorizedVKEnabled.Store(true)
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	_, err = fetchVkCreds(ctx, strings.Repeat("z", 43), 100)
	if !errors.Is(err, context.Canceled) {
		t.Fatalf("expected cancellation, got %v", err)
	}
	authorizedVKReplies.Lock()
	count := len(authorizedVKReplies.waiters)
	authorizedVKReplies.Unlock()
	if count != 0 {
		t.Fatal("cancelled worker retained its IPC waiter")
	}
}

func TestAuthorizedVKCredentialValidationRejectsStaleAndMalformedBrokerData(t *testing.T) {
	now := time.Unix(1_800_000_000, 0)
	valid := authorizedVKReply{OK: true, Username: "fixture", Password: "fixture", Addresses: []string{"turn.example.test:3478", "[2001:db8::1]:3478"}, Until: now.Add(time.Hour).UnixMilli()}
	if _, err := validateAuthorizedVKTurn(valid, now); err != nil {
		t.Fatal(err)
	}
	withTransport := valid
	withTransport.Addresses = []string{"turn:turn.example.test:3478?transport=udp", "turns:turn.example.test:443?transport=tcp"}
	if _, err := validateAuthorizedVKTurn(withTransport, now); err != nil {
		t.Fatalf("TURN transport lost: %v", err)
	}
	mutations := []func(*authorizedVKReply){
		func(r *authorizedVKReply) { r.Until = now.UnixMilli() },
		func(r *authorizedVKReply) { r.Until = now.Add(25 * time.Hour).UnixMilli() },
		func(r *authorizedVKReply) { r.Password = "secret\nlog" },
		func(r *authorizedVKReply) { r.Addresses = []string{"turn.example.test:0"} },
		func(r *authorizedVKReply) { r.Addresses = []string{"https://turn.example.test:3478"} },
		func(r *authorizedVKReply) { r.Addresses = nil },
	}
	for i, mutate := range mutations {
		r := valid
		mutate(&r)
		if _, err := validateAuthorizedVKTurn(r, now); err == nil {
			t.Fatalf("accepted mutation %d", i)
		}
	}
}

func TestAuthorizedVKProviderMessagesCannotEnterLogs(t *testing.T) {
	id := strings.Repeat("a", 32)
	ch := make(chan authorizedVKReply, 1)
	authorizedVKReplies.Lock()
	authorizedVKReplies.waiters[id] = ch
	authorizedVKReplies.Unlock()
	defer func() {
		authorizedVKReplies.Lock()
		delete(authorizedVKReplies.waiters, id)
		authorizedVKReplies.Unlock()
	}()
	raw, _ := json.Marshal(authorizedVKReply{Code: "token=private\n"})
	if !acceptAuthorizedVKResult("VK_AUTH_RESULT|" + id + "|" + base64.RawURLEncoding.EncodeToString(raw)) {
		t.Fatal("frame not consumed")
	}
	if r := <-ch; r.Code != "RESPONSE" {
		t.Fatal("unsanitized error")
	}
	if acceptAuthorizedVKResult("ordinary log") {
		t.Fatal("swallowed ordinary output")
	}
}
