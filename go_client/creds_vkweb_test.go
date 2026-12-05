package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	neturl "net/url"
	"reflect"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
	"unicode/utf8"

	tlsclient "github.com/bogdanfinn/tls-client"
)

// These tests use synthetic responses only, including the final join. No VK
// endpoint, real hash, account, guest session or call is contacted or created.
func TestVKWebGuestUsesPreviewRoomAndReturnedBackend(t *testing.T) {
	for _, wire := range []vkWebWireProfile{currentVKWebGuestProfile, legacyVKWebProfile} {
		t.Run(wire.loginVersion, func(t *testing.T) {
			step := 0
			request := func(data, endpoint string) (map[string]interface{}, error) {
				step++
				u, err := neturl.Parse(endpoint)
				if err != nil {
					t.Fatal(err)
				}
				form, err := neturl.ParseQuery(data)
				if err != nil {
					t.Fatal(err)
				}
				if strings.Contains(form.Get("method"), "start") || form.Get("createJoinLink") != "" || form.Get("auth_token") != "" {
					t.Fatal("guest chain attempted call creation or account authentication")
				}
				switch step {
				case 1:
					if u.Host != "login.vk.ru" || form.Get("version") != wire.loginVersion || form.Get("client_id") != "test-client" || form.Get("client_secret") != "test+secret&" {
						t.Fatal("unexpected guest login contract")
					}
					appID := wire.loginAppID
					if appID == "" {
						appID = "test-client"
					}
					if form.Get("app_id") != appID {
						t.Fatal("missing guest login application context")
					}
					return map[string]interface{}{"data": map[string]interface{}{"access_token": "guest+token&"}}, nil
				case 2, 3:
					if u.Query().Get("v") != wire.apiVersion || form.Get("vk_join_link") != "https://vk.ru/call/join/public-vk-code" || form.Get("access_token") != "guest+token&" {
						t.Fatal("unexpected VK API contract or broken form encoding")
					}
					if step == 2 {
						if u.Path != "/method/calls.getCallPreview" {
							t.Fatalf("path=%s", u.Path)
						}
						return map[string]interface{}{"response": map[string]interface{}{"ok_join_link": "sdk+room&"}}, nil
					}
					if u.Path != "/method/calls.getAnonymousToken" {
						t.Fatalf("path=%s", u.Path)
					}
					return map[string]interface{}{"response": map[string]interface{}{"token": "calls+token&", "api_base_url": "https://eu.calls.okcdn.ru/"}}, nil
				case 4:
					if endpoint != "https://eu.calls.okcdn.ru/fb.do" || form.Get("method") != "auth.anonymLogin" {
						t.Fatal("returned Calls backend was ignored")
					}
					var session map[string]interface{}
					if err := json.Unmarshal([]byte(form.Get("session_data")), &session); err != nil {
						t.Fatal(err)
					}
					if session["version"] != float64(2) || session["auth_token"] != nil {
						t.Fatal("expected guest-only SDK session")
					}
					return map[string]interface{}{"session_key": "session+key&"}, nil
				case 5:
					if endpoint != "https://eu.calls.okcdn.ru/fb.do" || form.Get("joinLink") != "sdk+room&" || form.Get("anonymToken") != "calls+token&" || form.Get("session_key") != "session+key&" || form.Get("method") != "vchat.joinConversationByLink" {
						t.Fatal("join did not use preview room, backend and encoded guest credentials")
					}
					return map[string]interface{}{"turn_server": map[string]interface{}{"username": "turn-user", "credential": "turn-password", "urls": []interface{}{"turn:relay.example:3478?transport=udp"}}}, nil
				default:
					t.Fatal("unexpected extra request")
					return nil, nil
				}
			}
			u, p, addrs, err := runVKWebTokenChain(context.Background(), "public-vk-code", 1, VKCredentials{"test-client", "test+secret&"}, wire, request, nil)
			if err != nil || u != "turn-user" || p != "turn-password" || len(addrs) != 1 || step != 5 {
				t.Fatalf("guest chain failed: %v, requests=%d", err, step)
			}
		})
	}
}

func TestVKWebGuestStopsAtPreviewRejection(t *testing.T) {
	for _, code := range []float64{960, 9005, 14, 29} {
		t.Run(fmt.Sprint(code), func(t *testing.T) {
			step := 0
			request := func(data, endpoint string) (map[string]interface{}, error) {
				step++
				if step == 1 {
					return map[string]interface{}{"data": map[string]interface{}{"access_token": "fake"}}, nil
				}
				if step != 2 {
					t.Fatal("request after preview rejection")
				}
				return map[string]interface{}{"error": map[string]interface{}{"error_code": code, "error_msg": "Call requires auth: anonymous calls are disabled"}}, nil
			}
			_, _, _, err := runVKWebTokenChain(context.Background(), "synthetic", 1, VKCredentials{}, currentVKWebGuestProfile, request, nil)
			if err == nil || step != 2 || !strings.Contains(err.Error(), "calls.getCallPreview") {
				t.Fatalf("preview rejection lost: %v", err)
			}
			if code == 960 || code == 9005 {
				status, message := classifyHashCheckError(err)
				if status != "auth_required" || !strings.Contains(message, fmt.Sprint(code)) {
					t.Fatalf("check result lost auth code: %s %s", status, message)
				}
			}
		})
	}
}

func TestVKWebGuestRejectsIncompletePreviewAndUnsafeBackendBeforeJoin(t *testing.T) {
	for _, test := range []struct {
		name           string
		preview, token map[string]interface{}
		requests       int
	}{
		{"no SDK room", map[string]interface{}{"response": map[string]interface{}{}}, nil, 2},
		{"untrusted backend", map[string]interface{}{"response": map[string]interface{}{"ok_join_link": "room"}}, map[string]interface{}{"response": map[string]interface{}{"token": "fake", "api_base_url": "https://attacker.example"}}, 3},
		{"empty Calls token", map[string]interface{}{"response": map[string]interface{}{"ok_join_link": "room"}}, map[string]interface{}{"response": map[string]interface{}{"token": ""}}, 3},
	} {
		t.Run(test.name, func(t *testing.T) {
			step := 0
			request := func(data, endpoint string) (map[string]interface{}, error) {
				step++
				if step > test.requests {
					t.Fatal("unexpected request after protocol failure")
				}
				if step == 1 {
					return map[string]interface{}{"data": map[string]interface{}{"access_token": "fake"}}, nil
				}
				if step == 2 {
					return test.preview, nil
				}
				return test.token, nil
			}
			_, _, _, err := runVKWebTokenChain(context.Background(), "synthetic", 1, VKCredentials{}, currentVKWebGuestProfile, request, nil)
			if err == nil || step != test.requests {
				t.Fatalf("incomplete chain passed: %v requests=%d", err, step)
			}
		})
	}
}

func TestVKWebCallsEndpointTrustBoundary(t *testing.T) {
	for _, base := range []interface{}{nil, "", "https://calls.okcdn.ru", "https://eu.calls.okcdn.ru/", "https://api.mycdn.me", "https://api.ok.ru/fb.do", "https://calls.okcdn.ru:443/fb.do"} {
		if _, err := vkWebCallsEndpoint(base); err != nil {
			t.Fatalf("rejected supported backend %v: %v", base, err)
		}
	}
	for _, base := range []interface{}{42, "http://calls.okcdn.ru", "https://calls.okcdn.ru.attacker.example", "https://attacker.example/calls.okcdn.ru", "https://user@calls.okcdn.ru", "https://calls.okcdn.ru:8443", "https://calls.okcdn.ru/fb.do?token=x", "https://calls.okcdn.ru/#fragment", "https://calls.okcdn.ru/arbitrary", "https://127.0.0.1"} {
		if _, err := vkWebCallsEndpoint(base); err == nil {
			t.Fatalf("accepted untrusted backend %v", base)
		}
	}
}

func TestVKGuestProviderFallbackIsBounded(t *testing.T) {
	previous := vkCallsPreflightEnabled.Load()
	previousLockout := globalCaptchaLockout.Load()
	vkCallsPreflightEnabled.Store(true)
	globalCaptchaLockout.Store(0)
	t.Cleanup(func() { vkCallsPreflightEnabled.Store(previous); globalCaptchaLockout.Store(previousLockout) })
	for _, webWorks := range []bool{false, true} {
		t.Run(fmt.Sprint(webWorks), func(t *testing.T) {
			var order []string
			providers := vkCredentialProviders{
				modern: func(context.Context, string, int) (string, string, []string, time.Duration, error) {
					order = append(order, "modern")
					return "", "", nil, 0, errors.New("messages.getCallPreview: ANON_BLOCKED: VK API error_code:960 Call requires auth")
				},
				web: func(context.Context, string, int, tlsclient.CookieJar) (string, string, []string, error) {
					order = append(order, "web")
					if webWorks {
						return "u", "p", []string{"turn:relay.example:3478"}, nil
					}
					return "", "", nil, errors.New("calls.getCallPreview: ANON_BLOCKED: VK API error_code:9005 Call requires auth")
				},
				legacy: func(context.Context, string, int, VKCredentials, tlsclient.CookieJar) (string, string, []string, error) {
					t.Fatal("rotated legacy clients after definitive web guest verdict")
					return "", "", nil, nil
				},
			}
			result, err := fetchVkCredsWithProviders(context.Background(), "mock-bounded-guest-"+fmt.Sprint(webWorks), 1, providers)
			if !reflect.DeepEqual(order, []string{"modern", "web"}) {
				t.Fatalf("provider order: %v", order)
			}
			if webWorks && (err != nil || result.Provider != "web-guest") {
				t.Fatalf("web fallback failed: %v", err)
			}
			if !webWorks && !isVKAnonymousDenied(err) {
				t.Fatalf("final rejection lost: %v", err)
			}
		})
	}
}

func TestVKGuestRefusalCacheExpiryScopeAndConcurrentWorkers(t *testing.T) {
	now := time.Now()
	c := vkGuestRefusalCache{entries: make(map[string]vkGuestRefusal)}
	c.put("a", errors.New("ANON_BLOCKED"), now)
	c.put("network", errors.New("timeout"), now)
	if c.get("a", now.Add(59*time.Second)) == nil || c.get("b", now) != nil || c.get("network", now) != nil || c.get("a", now.Add(time.Minute)) != nil {
		t.Fatal("cache scope or expiry incorrect")
	}

	oldLast := globalLastVkFetchTime
	globalLastVkFetchTime = time.Time{}
	link := "mock-18-workers-refusal"
	t.Cleanup(func() {
		globalLastVkFetchTime = oldLast
		anonymousVKRefusals.Lock()
		delete(anonymousVKRefusals.entries, link)
		anonymousVKRefusals.Unlock()
	})
	var fetches atomic.Int32
	var workers sync.WaitGroup
	for range 18 {
		workers.Go(func() {
			_, err := fetchVkCredsSerializedWithFetcher(context.Background(), link, 1, func(context.Context, string, int) (fetchedTurnCredentials, error) {
				fetches.Add(1)
				return fetchedTurnCredentials{}, errors.New("ANON_BLOCKED: VK API error_code:960 Call requires auth")
			})
			if !isVKAnonymousDenied(err) {
				t.Errorf("worker lost rejection: %v", err)
			}
		})
	}
	workers.Wait()
	if fetches.Load() != 1 {
		t.Fatalf("fetches=%d, expected one shared chain for 18 workers", fetches.Load())
	}
}

func TestVKGuestErrorsDoNotMislabelExpiredTokens(t *testing.T) {
	for _, code := range []float64{1114, 1116} {
		err := parseVKCallsAPIError(map[string]interface{}{"error": map[string]interface{}{"error_code": code, "error_msg": "Anonymous token is not valid"}})
		if err == nil || isVKAnonymousDenied(err) || isHashFallbackCredentialError(err) {
			t.Fatalf("token failure mislabeled: %v", err)
		}
	}
	message := sanitizeHashCheckMessage(strings.Repeat("я", 200))
	if !utf8.ValidString(message) || len(message) > 180 {
		t.Fatal("hash check result corrupts UTF-8")
	}
	secret := "do-not-log-this-token"
	err := vkWebTransportError("api.vk.ru", &neturl.Error{Op: "Post", URL: "https://api.vk.ru/?success_token=" + secret, Err: errors.New("network failure")})
	if strings.Contains(err.Error(), secret) {
		t.Fatal("transport error disclosed request token")
	}
}
