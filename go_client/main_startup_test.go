package main

import (
	"encoding/base64"
	"encoding/json"
	"strings"
	"testing"
)

func TestDecodeNativeStartupSecrets(t *testing.T) {
	want := nativeStartupSecrets{
		VKHashes:             "https://example.invalid/join/test",
		ConnectionPassword:   "connection-secret",
		CustomVKClientID:     "1234567",
		CustomVKClientSecret: "client-secret",
		SocksUsername:        "local-user",
		SocksPassword:        "local-password",
		TeamsStore:           "/local/private/guest.enc",
		TeamsKey:             "fixture-key",
		TeamsRetryPending:    true,
	}
	raw, err := json.Marshal(want)
	if err != nil {
		t.Fatal(err)
	}
	payload := base64.RawURLEncoding.EncodeToString(raw)

	got, err := decodeNativeStartupSecrets(payload)
	if err != nil {
		t.Fatalf("decodeNativeStartupSecrets: %v", err)
	}
	if got != want {
		t.Fatalf("decoded secrets = %#v, want %#v", got, want)
	}
}

func TestDecodeNativeStartupSecretsRejectsInvalidInput(t *testing.T) {
	for _, payload := range []string{"", "%%%", strings.Repeat("A", base64.RawURLEncoding.EncodedLen(32*1024)+1)} {
		if _, err := decodeNativeStartupSecrets(payload); err == nil {
			t.Fatalf("decodeNativeStartupSecrets(%q) succeeded", payload)
		}
	}
}

func TestDecodeNativeStartupSecretsSizeBoundary(t *testing.T) {
	// Combined address and application rules share one bounded stdin message.
	// Valid JSON at the decoded limit must fit the scanner and round-trip;
	// adding one decoded byte must fail before parsing it.
	const limit = 32 * 1024
	raw, err := json.Marshal(nativeStartupSecrets{ConnectionPassword: "boundary"})
	if err != nil {
		t.Fatal(err)
	}
	raw = append(raw, []byte(strings.Repeat(" ", limit-len(raw)))...)
	got, err := decodeNativeStartupSecrets(base64.RawURLEncoding.EncodeToString(raw))
	if err != nil || got.ConnectionPassword != "boundary" {
		t.Fatalf("configuration at limit rejected: %v", err)
	}
	raw = append(raw, ' ')
	if _, err := decodeNativeStartupSecrets(base64.RawURLEncoding.EncodeToString(raw)); err == nil {
		t.Fatal("configuration above decoded limit accepted")
	}
}
