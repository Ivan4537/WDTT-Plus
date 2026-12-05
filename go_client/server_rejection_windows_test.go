package main

import (
	"bytes"
	"log"
	"strings"
	"testing"
)

func TestWindowsConfigDenialPublishesOnlyCanonicalReason(t *testing.T) {
	var output bytes.Buffer
	previous, flags := log.Writer(), log.Flags()
	log.SetOutput(windowsEventWriter{&output})
	log.SetFlags(0)
	t.Cleanup(func() { log.SetOutput(previous); log.SetFlags(flags) })
	for _, tt := range []struct{ response, code string }{
		{"DENIED:wrong_password", "wrong_password"},
		{"DENIED:expired", "expired"},
		{"DENIED:device_mismatch", "device_mismatch"},
		{"DENIED:deactivated", "deactivated"},
		{"DENIED:server_storage", "server_storage"},
		{"DENIED:unknown|private-server-response\nsecret", "denied"},
	} {
		output.Reset()
		config, err := parseConfigResponse(tt.response)
		if config != "" || err == nil || !strings.Contains(err.Error(), "FATAL_AUTH") {
			t.Fatalf("server denial did not terminate registration: config=%q error=%v", config, err)
		}
		if got, want := output.String(), "SERVER_REJECTED_V1|"+tt.code+"\n"; got != want {
			t.Fatalf("denial event: got %q, want %q", got, want)
		}
	}
	output.Reset()
	if got, err := parseConfigResponse("[Interface]\nAddress=10.0.0.2/32"); err != nil || got == "" || output.Len() != 0 {
		t.Fatal("valid configuration was reported as rejection")
	}
}
