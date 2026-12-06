package main

import (
	"bytes"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"
)

// Every request is injected. These tests never contact a provider or create resources.
type teamsFixture struct {
	mu                      sync.Mutex
	now                     time.Time
	requests                []string
	fail                    string
	failErr                 error
	guestWrites, callWrites int
	t                       *testing.T
}

func teamsJSON(value any) map[string]json.RawMessage {
	raw, _ := json.Marshal(value)
	var result map[string]json.RawMessage
	_ = json.Unmarshal(raw, &result)
	return result
}
func (f *teamsFixture) clock() time.Time      { f.mu.Lock(); defer f.mu.Unlock(); return f.now }
func (f *teamsFixture) shift(d time.Duration) { f.mu.Lock(); defer f.mu.Unlock(); f.now = f.now.Add(d) }
func (f *teamsFixture) post(_ context.Context, target, contentType string, body []byte, aim string) (map[string]json.RawMessage, time.Time, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.now = f.now.Add(3 * time.Second)
	stage := strings.TrimPrefix(target, teamsAPI)
	form, _ := url.ParseQuery(string(body))
	if target == teamsCallsAPI {
		stage = form.Get("method")
	}
	f.requests = append(f.requests, stage)
	if stage == "rapi/auth/guest" {
		f.guestWrites++
	}
	if stage == "vchat.startConversation" {
		f.callWrites++
	}
	if stage == f.fail {
		if f.failErr != nil {
			return nil, f.now, f.failErr
		}
		return nil, f.now, &teamsFailure{"network", "NETWORK"}
	}
	var response any
	switch stage {
	case "rapi/auth/guest":
		if contentType != "application/json" || !strings.Contains(string(body), "calls/probe") {
			f.t.Error("guest request contract")
		}
		response = map[string]any{"status": map[string]any{"code": 20000}, "results": map[string]any{"token": "guest-secret", "sn": "guest-sn"}}
	case "wim/aim/startSession":
		if form.Get("k") != "ic1zmlWFTdkiTnkL" || form.Get("a") != "guest-secret" || form.Get("deviceId") == "" {
			f.t.Error("session request contract")
		}
		response = map[string]any{"response": map[string]any{"statusCode": 200, "data": map[string]any{"aimsid": "aim-secret"}}}
	case "rapi/okcalls/getAuthToken":
		if aim != "aim-secret" {
			f.t.Error("missing Teams session header")
		}
		response = map[string]any{"status": map[string]any{"code": 20000}, "results": map[string]any{"token": "calls-secret"}}
	case "auth.anonymLogin":
		if form.Get("application_key") != teamsApplicationKey || !strings.Contains(form.Get("session_data"), "calls-secret") {
			f.t.Error("login request contract")
		}
		response = map[string]any{"session_key": "session-secret"}
	case "vchat.startConversation":
		if form.Get("protocolVersion") != "6" || form.Get("session_key") != "session-secret" || form.Get("conversationId") == "" {
			f.t.Error("call request contract")
		}
		response = map[string]any{"turn_server": map[string]any{
			"username":   strings.Join([]string{formatTeamsExpiry(f.now.Add(8 * time.Hour)), "guest"}, ":"),
			"credential": "turn-secret", "urls": []string{"turn:127.0.0.1:3478?transport=udp"},
		}}
	default:
		f.t.Fatalf("unexpected target %s", stage)
	}
	result := teamsJSON(response)
	return result, f.now, teamsResponseError(result)
}
func formatTeamsExpiry(at time.Time) string { return strconv.FormatInt(at.Unix(), 10) }
func newTeamsFixture(t *testing.T) (*teamsProvider, *teamsFixture) {
	t.Helper()
	f := &teamsFixture{now: time.Unix(1_800_000_000, 0), t: t}
	p, err := newTeamsProvider(filepath.Join(t.TempDir(), "guest.enc"), base64.RawURLEncoding.EncodeToString(make([]byte, 32)), false)
	if err != nil {
		t.Fatal(err)
	}
	p.post, p.now = f.post, f.clock
	return p, f
}
func reopenTeams(t *testing.T, p *teamsProvider, f *teamsFixture, explicit bool) *teamsProvider {
	t.Helper()
	next, err := newTeamsProvider(p.path, base64.RawURLEncoding.EncodeToString(p.key), explicit)
	if err != nil {
		t.Fatal(err)
	}
	next.post, next.now = f.post, f.clock
	return next
}
func requireTeamsCode(t *testing.T, err error, code string) {
	t.Helper()
	var failure *teamsFailure
	if !errors.As(err, &failure) || failure.Code != code {
		t.Fatalf("error=%v, expected %s", err, code)
	}
}

func TestTeamsPersistsAndReusesEncryptedCredentialsAcrossRestart(t *testing.T) {
	p, f := newTeamsFixture(t)
	first, err := p.fetch(context.Background(), 1)
	if err != nil {
		t.Fatal(err)
	}
	if first.Provider != "vk-teams" || first.Lifetime < 7*time.Hour {
		t.Fatalf("invalid credential lifetime/provider: %v", first.Lifetime)
	}
	data, err := os.ReadFile(p.path)
	if err != nil {
		t.Fatal(err)
	}
	for _, secret := range []string{"guest-secret", "aim-secret", "calls-secret", "session-secret", "turn-secret"} {
		if strings.Contains(string(data), secret) {
			t.Fatal("plaintext credential in store")
		}
	}
	next, err := reopenTeams(t, p, f, false).fetch(context.Background(), 1)
	if err != nil || next.Username != first.Username || f.guestWrites != 1 || f.callWrites != 1 || len(f.requests) != 5 {
		t.Fatalf("cached access not reused: %v, requests=%v", err, f.requests)
	}
	f.shift(9 * time.Hour)
	if _, err = p.fetch(context.Background(), 1); err != nil {
		t.Fatal(err)
	}
	if f.guestWrites != 2 || f.callWrites != 2 {
		t.Fatal("expired credentials were reused")
	}
}

func TestTeamsResumesAfterReadFailureWithoutCreatingAnotherGuest(t *testing.T) {
	p, f := newTeamsFixture(t)
	f.fail = "rapi/okcalls/getAuthToken"
	_, err := p.fetch(context.Background(), 1)
	requireTeamsCode(t, err, "NETWORK")
	var failure *teamsFailure
	errors.As(err, &failure)
	if failure.Stage != "token" {
		t.Fatalf("wrong error stage: %s", failure.Stage)
	}
	f.fail = ""
	f.shift(time.Minute)
	if _, err = reopenTeams(t, p, f, false).fetch(context.Background(), 1); err != nil {
		t.Fatal(err)
	}
	if f.guestWrites != 1 || f.callWrites != 1 {
		t.Fatal("successful guest stage replayed")
	}
}

func TestTeamsUncertainWritesDoNotReplayOnAutomaticRecovery(t *testing.T) {
	for _, stage := range []string{"rapi/auth/guest", "vchat.startConversation"} {
		t.Run(stage, func(t *testing.T) {
			p, f := newTeamsFixture(t)
			f.fail = stage
			_, err := p.fetch(context.Background(), 1)
			requireTeamsCode(t, err, "NETWORK")
			before := len(f.requests)
			f.fail = ""
			_, err = p.fetch(context.Background(), 1)
			requireTeamsCode(t, err, "RETRY_REQUIRED")
			f.shift(2 * time.Minute)
			_, err = reopenTeams(t, p, f, false).fetch(context.Background(), 1)
			requireTeamsCode(t, err, "RETRY_REQUIRED")
			if len(f.requests) != before {
				t.Fatal("uncertain write automatically replayed")
			}
			if _, err = reopenTeams(t, p, f, true).fetch(context.Background(), 1); err != nil {
				t.Fatal(err)
			}
		})
	}
}

func TestTeamsConcurrentProvidersShareOneGuestAndCall(t *testing.T) {
	p, f := newTeamsFixture(t)
	other := reopenTeams(t, p, f, false)
	var wg sync.WaitGroup
	wg.Add(2)
	for _, provider := range []*teamsProvider{p, other} {
		go func(p *teamsProvider) {
			defer wg.Done()
			if _, err := p.fetch(context.Background(), 1); err != nil {
				t.Error(err)
			}
		}(provider)
	}
	wg.Wait()
	if f.guestWrites != 1 || f.callWrites != 1 {
		t.Fatal("duplicate creation across processes/providers")
	}
}

func TestTeamsCorruptionAndWrongKeyDoNotTriggerNetworkFallback(t *testing.T) {
	p, f := newTeamsFixture(t)
	if _, err := p.fetch(context.Background(), 1); err != nil {
		t.Fatal(err)
	}
	wrong := reopenTeams(t, p, f, false)
	wrong.key = bytes.Repeat([]byte{1}, 32)
	_, err := wrong.fetch(context.Background(), 1)
	requireTeamsCode(t, err, "STORAGE")
	if err = os.WriteFile(p.path, []byte("broken"), 0600); err != nil {
		t.Fatal(err)
	}
	_, err = p.fetch(context.Background(), 1)
	requireTeamsCode(t, err, "STORAGE")
	if len(f.requests) != 5 {
		t.Fatal("storage failure caused account creation")
	}
}
func TestTeamsRateLimitSurvivesRestartButDoesNotBlockValidCache(t *testing.T) {
	p, f := newTeamsFixture(t)
	if _, err := p.fetch(context.Background(), 1); err != nil {
		t.Fatal(err)
	}
	d, err := p.read()
	if err != nil {
		t.Fatal(err)
	}
	d.Attempts = nil
	for i := 0; i < 40; i++ {
		d.Attempts = append(d.Attempts, f.clock())
	}
	if err = p.save(d); err != nil {
		t.Fatal(err)
	}
	next := reopenTeams(t, p, f, true)
	if _, err = next.fetch(context.Background(), 1); err != nil {
		t.Fatal("valid cache blocked by creation limit", err)
	}
	_, err = next.fetch(context.Background(), 2)
	requireTeamsCode(t, err, "LIMIT")
	if len(f.requests) != 5 {
		t.Fatal("limit did not prevent new requests")
	}
	f.shift(11 * time.Minute)
	if _, err = next.fetch(context.Background(), 2); err != nil {
		t.Fatal(err)
	}
}

func TestTeamsCancellationAndSymlinkNeverDispatchRequests(t *testing.T) {
	p, f := newTeamsFixture(t)
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err := p.fetch(ctx, 1); !errors.Is(err, context.Canceled) {
		t.Fatalf("cancellation: %v", err)
	}
	target := filepath.Join(filepath.Dir(p.path), "target")
	_ = os.WriteFile(target, []byte("fixture"), 0600)
	if err := os.Symlink(target, p.path); err != nil {
		t.Skip("symlinks unavailable")
	}
	_, err := p.fetch(context.Background(), 1)
	requireTeamsCode(t, err, "STORAGE")
	if len(f.requests) != 0 {
		t.Fatal("unexpected request")
	}
}

func TestTeamsTURNRejectsExpiredMalformedAndUnboundedReplies(t *testing.T) {
	now := time.Unix(1_800_000_000, 0)
	for _, expiry := range []string{"invalid", formatTeamsExpiry(now.Add(-time.Hour)), formatTeamsExpiry(now.Add(48 * time.Hour))} {
		r := teamsJSON(map[string]any{"turn_server": map[string]any{"username": expiry + ":guest", "credential": "fixture", "urls": []string{"turn:127.0.0.1:3478"}}})
		_, err := parseTeamsTURN(r, now, now)
		requireTeamsCode(t, err, "RESPONSE")
	}
	for _, r := range []map[string]json.RawMessage{
		teamsJSON(map[string]any{"error_code": 1107}),
		teamsJSON(map[string]any{"response": map[string]any{"status": map[string]any{"code": 401}}}),
	} {
		var failure *teamsFailure
		if !errors.As(teamsResponseError(r), &failure) || !strings.HasPrefix(failure.Code, "API_") {
			t.Fatal("API error not classified")
		}
	}
}

func TestTeamsResponseUsesProtocolSpecificSuccessCodes(t *testing.T) {
	for _, test := range []struct {
		name, reply, want string
	}{
		{"rapi success", `{"status":{"code":20000},"results":{"token":"fixture"}}`, ""},
		{"wim success", `{"response":{"statusCode":200,"data":{"aimsid":"fixture"}}}`, ""},
		{"nested wim success", `{"response":{"status":{"code":200}}}`, ""},
		{"calls success", `{"session_key":"fixture"}`, ""},
		{"rapi failure with payload", `{"status":{"code":40001},"results":{"token":"fixture"}}`, "API_40001"},
		{"wim failure", `{"response":{"statusCode":401}}`, "API_401"},
		{"nested wim failure", `{"response":{"status":{"code":401}}}`, "API_401"},
		{"calls failure", `{"error_code":1107}`, "API_1107"},
		{"error takes precedence", `{"error_code":4,"status":{"code":20000}}`, "API_4"},
		{"wim code is not rapi success", `{"status":{"code":200}}`, "API_200"},
		{"rapi code is not wim success", `{"response":{"statusCode":20000}}`, "API_20000"},
	} {
		t.Run(test.name, func(t *testing.T) {
			var reply map[string]json.RawMessage
			if err := json.Unmarshal([]byte(test.reply), &reply); err != nil {
				t.Fatal(err)
			}
			err := teamsResponseError(reply)
			if test.want == "" {
				if err != nil {
					t.Fatalf("success rejected: %v", err)
				}
			} else {
				requireTeamsCode(t, err, test.want)
			}
		})
	}
}

func TestTeamsRetryClassificationDoesNotReplayUncertainCreation(t *testing.T) {
	for _, stage := range []string{"guest", "call", "turn", "session", "token", "login"} {
		for _, code := range []string{"NETWORK", "RESPONSE", "HTTP_503", "LIMIT", "API_2", "API_8", "API_11", "API_4", "API_401", "API_1107", "RETRY_REQUIRED"} {
			t.Run(stage+"/"+code, func(t *testing.T) {
				err := &teamsFailure{stage, code}
				want := code == "LIMIT" || ((stage == "call" || stage == "login") && (code == "API_2" || code == "API_8" || code == "API_11")) ||
					((stage == "session" || stage == "token" || stage == "login") && (code == "NETWORK" || code == "RESPONSE" || code == "HTTP_503"))
				if teamsCanRetry(err) != want || isTerminalGroupCredentialError(err) == want {
					t.Fatalf("classification: %s retry=%v", err, teamsCanRetry(err))
				}
			})
		}
	}
}

func TestTeamsReadRecoveryHonorsCooldownAcrossRestart(t *testing.T) {
	p, f := newTeamsFixture(t)
	f.fail, f.failErr = "rapi/okcalls/getAuthToken", &teamsFailure{"request", "HTTP_503"}
	_, err := p.fetch(context.Background(), 1)
	requireTeamsCode(t, err, "HTTP_503")
	before := len(f.requests)
	f.fail = ""
	_, err = reopenTeams(t, p, f, false).fetch(context.Background(), 1)
	requireTeamsCode(t, err, "HTTP_503")
	if len(f.requests) != before {
		t.Fatal("cooldown lost on restart")
	}
	waits := 0
	result := retryTeamsCredentials(context.Background(), func() credentialFetchResult {
		c, err := p.fetch(context.Background(), 1)
		return credentialFetchResult{user: c.Username, err: err}
	}, func(_ context.Context, wait time.Duration) error { waits++; f.shift(wait + time.Second); return nil })
	if result.err != nil || result.user == "" || waits != 1 || f.guestWrites != 1 || f.callWrites != 1 {
		t.Fatalf("recovery=%v waits=%d guest=%d calls=%d", result.err, waits, f.guestWrites, f.callWrites)
	}
}

func TestTeamsAcknowledgedFloodWaitDoesNotCreateAnotherGuest(t *testing.T) {
	p, f := newTeamsFixture(t)
	f.fail, f.failErr = "vchat.startConversation", &teamsDeferredFailure{&teamsFailure{"calls", "API_8"}, 95 * time.Second}
	_, err := p.fetch(context.Background(), 1)
	requireTeamsCode(t, err, "API_8")
	if teamsRetryDelay(err) != 95*time.Second {
		t.Fatal("provider wait dropped by stage mapping")
	}
	f.fail = ""
	f.shift(time.Minute)
	_, err = reopenTeams(t, p, f, false).fetch(context.Background(), 1)
	requireTeamsCode(t, err, "API_8")
	if f.callWrites != 1 {
		t.Fatal("provider wait ignored")
	}
	f.shift(time.Minute)
	if _, err = reopenTeams(t, p, f, false).fetch(context.Background(), 1); err != nil {
		t.Fatal(err)
	}
	if f.guestWrites != 1 || f.callWrites != 2 {
		t.Fatal("did not resume acknowledged failed call with same guest")
	}
}

func TestTeamsHTTPFailureDuringCreationRequiresExplicitRetry(t *testing.T) {
	for _, stage := range []string{"rapi/auth/guest", "vchat.startConversation"} {
		t.Run(stage, func(t *testing.T) {
			p, f := newTeamsFixture(t)
			f.fail, f.failErr = stage, &teamsFailure{"request", "HTTP_503"}
			_, err := p.fetch(context.Background(), 1)
			if teamsCanRetry(err) {
				t.Fatal("unknown write retry allowed")
			}
			before := len(f.requests)
			f.fail = ""
			f.shift(2 * time.Minute)
			_, err = reopenTeams(t, p, f, false).fetch(context.Background(), 1)
			requireTeamsCode(t, err, "RETRY_REQUIRED")
			if len(f.requests) != before {
				t.Fatal("uncertain creation replayed")
			}
			if _, err = reopenTeams(t, p, f, true).fetch(context.Background(), 1); err != nil {
				t.Fatal("manual recovery unavailable", err)
			}
		})
	}
}

func TestTeamsRetryCancellationDoesNotDispatchAnotherRequest(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	calls := 0
	result := retryTeamsCredentials(ctx, func() credentialFetchResult {
		calls++
		return credentialFetchResult{err: &teamsFailure{"token", "NETWORK"}}
	}, func(ctx context.Context, delay time.Duration) error { cancel(); return waitTeamsRetry(ctx, delay) })
	if !errors.Is(result.err, context.Canceled) || calls != 1 {
		t.Fatalf("cancel: %v requests=%d", result.err, calls)
	}
}

func TestTeamsTURNRejectionReplacesOnlyMatchingGroupGeneration(t *testing.T) {
	p, f := newTeamsFixture(t)
	first, err := p.fetch(context.Background(), 1)
	if err != nil {
		t.Fatal(err)
	}
	other, err := p.fetch(context.Background(), 2)
	if err != nil {
		t.Fatal(err)
	}
	err = p.rejectCredentials(context.Background(), 1, first.Username, first.Password)
	requireTeamsCode(t, err, "LIMIT")
	f.shift(2 * time.Minute)
	if err = p.rejectCredentials(context.Background(), 1, first.Username, first.Password); err != nil {
		t.Fatal(err)
	}
	next, err := p.fetch(context.Background(), 1)
	if err != nil || next.Username == first.Username {
		t.Fatal("rejected credentials reused", err)
	}
	if err = p.rejectCredentials(context.Background(), 1, first.Username, first.Password); err != nil {
		t.Fatal(err)
	}
	current, err := p.fetch(context.Background(), 1)
	if err != nil || current.Username != next.Username {
		t.Fatal("late rejection discarded new generation", err)
	}
	retained, err := p.fetch(context.Background(), 2)
	if err != nil || retained.Username != other.Username || f.guestWrites != 3 || f.callWrites != 3 {
		t.Fatal("unaffected group was reset", err)
	}
}

func TestTeamsTURNNonCredentialErrorsDoNotRenewGuest(t *testing.T) {
	for _, message := range []string{"error 438: Stale Nonce", "error 437: Allocation Mismatch", "error 486: Allocation Quota Reached", "error 508: Insufficient Capacity", "TURN Allocate attribute not found", "network timeout", "DTLS handshake timeout"} {
		if teamsTURNRequiresRenewal(errors.New(message)) {
			t.Errorf("unnecessary guest creation for %s", message)
		}
	}
	for _, message := range []string{"TURN Allocate error 401: Unauthorized", "invalid credential", "TURN Allocate auth failed"} {
		if !teamsTURNRequiresRenewal(errors.New(message)) {
			t.Errorf("missed credential refusal %s", message)
		}
	}
}

func TestTeamsLifecycleReusesCacheAndRespectsSleepOfflineGates(t *testing.T) {
	for _, scenario := range []struct {
		name, pause, resume string
		blocked             bool
	}{
		{"balanced sleep", "DEVICE_SLEEP", "DEVICE_WAKE", true},
		{"hold connection", "DEVICE_SLEEP_HOLD", "DEVICE_WAKE", false},
		{"battery pause", "PAUSE", "RESUME", true},
		{"network outage or call suspension", "CONNECTION_OFFLINE", "CONNECTION_ONLINE", true},
		{"network handover", "CONNECTION_NETWORK", "CONNECTION_RECOVERED", false},
		{"screen-off startup", "DEVICE_SLEEP_STARTUP", "DEVICE_WAKE", false},
	} {
		t.Run(scenario.name, func(t *testing.T) {
			p, f := newTeamsFixture(t)
			first, err := p.fetch(context.Background(), 1)
			if err != nil {
				t.Fatal(err)
			}
			policy := newConnectionPolicy("", false)
			policy.command(scenario.pause)
			ctx, cancel := context.WithTimeout(context.Background(), 15*time.Millisecond)
			err = policy.waitAvailable(ctx)
			cancel()
			if (err != nil) != scenario.blocked {
				t.Fatalf("unexpected availability: %v", err)
			}
			if len(f.requests) != 5 {
				t.Fatal("lifecycle command dispatched a request")
			}
			policy.command(scenario.resume)
			if err = policy.waitAvailable(context.Background()); err != nil {
				t.Fatal(err)
			}
			// Also models trusted Wi-Fi/service recovery: reopen with automatic
			// recovery permissions, retaining the per-profile encrypted store.
			cached, err := reopenTeams(t, p, f, false).fetch(context.Background(), 1)
			if err != nil || cached.Username != first.Username || len(f.requests) != 5 {
				t.Fatal("lifecycle recovery replaced valid guest", err)
			}
		})
	}
}

func TestTeamsProviderWaitHints(t *testing.T) {
	now := time.Date(2026, 12, 6, 0, 0, 0, 0, time.UTC)
	for _, test := range []struct {
		value string
		want  time.Duration
	}{
		{"125", 125 * time.Second}, {now.Add(3 * time.Minute).Format(http.TimeFormat), 3 * time.Minute},
		{"invalid", time.Minute}, {"-1", time.Minute},
	} {
		if got := teamsRetryAfter(test.value, now); got != test.want {
			t.Errorf("Retry-After %s: %v", test.value, got)
		}
	}
	err := teamsResponseError(teamsJSON(map[string]any{"error_code": 8, "wait_millis": 95000}))
	if teamsRetryDelay(teamsStageError("call", err)) != 95*time.Second {
		t.Fatal("API wait_millis lost")
	}
}

func TestTeamsExpiredCallsSessionReauthenticatesOnceWithoutNewGuest(t *testing.T) {
	for _, persistent := range []bool{false, true} {
		t.Run(strconv.FormatBool(persistent), func(t *testing.T) {
			p, f := newTeamsFixture(t)
			post := p.post
			refusals := 0
			p.post = func(ctx context.Context, target, contentType string, body []byte, aim string) (map[string]json.RawMessage, time.Time, error) {
				r, date, err := post(ctx, target, contentType, body, aim)
				form, _ := url.ParseQuery(string(body))
				if form.Get("method") == "vchat.startConversation" && (persistent || refusals == 0) {
					refusals++
					return nil, date, &teamsFailure{"calls", "API_102"}
				}
				return r, date, err
			}
			_, err := p.fetch(context.Background(), 1)
			if persistent {
				requireTeamsCode(t, err, "API_102")
			} else if err != nil {
				t.Fatal(err)
			}
			if f.guestWrites != 1 || f.callWrites != 2 {
				t.Fatalf("unbounded session recovery: guest=%d calls=%d", f.guestWrites, f.callWrites)
			}
			logins := 0
			for _, stage := range f.requests {
				if stage == "auth.anonymLogin" {
					logins++
				}
			}
			if logins != 2 {
				t.Fatalf("session was not renewed once: %d", logins)
			}
		})
	}
}
