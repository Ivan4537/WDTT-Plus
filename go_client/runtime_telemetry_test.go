package main

import (
	"context"
	"encoding/base64"
	"reflect"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestOptionalServerVersionCommentPreservesWireGuardConfigParsing(t *testing.T) {
	key := base64.StdEncoding.EncodeToString(make([]byte, 32))
	config := "[Interface]\nPrivateKey = " + key + "\nAddress = 10.66.66.2/32\nDNS = 1.1.1.1\n[Peer]\nPublicKey = " + key + "\nAllowedIPs = 0.0.0.0/0\nEndpoint = 127.0.0.1:9000"
	before, beforeError := parseWgQuickConfig(config)
	after, afterError := parseWgQuickConfig("# WDTT_SERVER_VERSION=20\n" + config)
	if beforeError != nil || afterError != nil || !reflect.DeepEqual(before, after) {
		t.Fatal("optional comment changed connection configuration")
	}
}

func TestServerVersionRequiresOneCanonicalConfigMarker(t *testing.T) {
	for _, tt := range []struct {
		config string
		want   int
	}{
		{"# WDTT_SERVER_VERSION=20\n[Interface]\nPrivateKey = private-test", 20},
		{"  # WDTT_SERVER_VERSION=19\r\n[Interface]", 19},
		{"[Interface]\nPrivateKey = private-test", 0},
		{"# WDTT_SERVER_VERSION=0", 0},
		{"# WDTT_SERVER_VERSION=020", 0},
		{"# WDTT_SERVER_VERSION=10000", 0},
		{"# WDTT_SERVER_VERSION=20\n# WDTT_SERVER_VERSION=20", 0},
		{"# WDTT_SERVER_VERSION=20\n# WDTT_SERVER_VERSION=19", 0},
		{"PrivateKey = # WDTT_SERVER_VERSION=20", 0},
		{"# WDTT_SERVER_VERSION=20 secret=private-test", 0},
		{strings.Repeat("x", 4097), 0},
	} {
		if got := serverVersionFromConfig(tt.config); got != tt.want {
			t.Errorf("version result=%d expected=%d", got, tt.want)
		}
	}
}

func TestRuntimeServerVersionNeverGuessesLocalVersionAndDetectsConflict(t *testing.T) {
	var evidence runtimeServerVersion
	if evidence.snapshot() != "unknown" {
		t.Fatal("version guessed before config")
	}
	evidence.observe("# WDTT_SERVER_VERSION=19")
	evidence.observe("# WDTT_SERVER_VERSION=19")
	if evidence.snapshot() != "19" {
		t.Fatal("server version replaced with local version")
	}
	evidence.observe("# WDTT_SERVER_VERSION=20")
	evidence.observe("# WDTT_SERVER_VERSION=19")
	if evidence.snapshot() != "conflict" {
		t.Fatal("conflicting versions accepted")
	}
	var mixed runtimeServerVersion
	mixed.observe("[Interface]")
	mixed.observe("# WDTT_SERVER_VERSION=20")
	if mixed.snapshot() != "unknown" {
		t.Fatal("legacy worker evidence discarded")
	}
}

func TestRuntimeTelemetryUsesRegisteredWakeVerifiedUnmutedSlots(t *testing.T) {
	d := &Dispatcher{}
	first, second, third := &WorkerSlot{}, &WorkerSlot{}, &WorkerSlot{uplink: &uplinkQuality{}}
	third.uplink.muted.Store(true)
	workers := []*WorkerSlot{first, second, third, nil}
	d.workers.Store(&workers)
	d.serverVersion.observe("# WDTT_SERVER_VERSION=20")
	check := func(want string) {
		t.Helper()
		line := d.runtimeTelemetry(1, 2000000000, 9)
		if line != want || !validRuntimeTelemetry(line) {
			t.Fatalf("telemetry=%s expected=%s", line, want)
		}
	}
	check("RUNTIME_STATUS_V1|1|2000000000|9|3|2|20")
	d.wakeGeneration.Store(2)
	first.WakeVerifiedGeneration.Store(2)
	check("RUNTIME_STATUS_V1|1|2000000000|9|3|1|20")
	d.deviceSleeping.Store(true)
	check("RUNTIME_STATUS_V1|1|2000000000|9|3|0|20")
	d.deviceSleeping.Store(false)
	d.stalledUserTraffic.Store(true)
	check("RUNTIME_STATUS_V1|1|2000000000|9|3|0|20")
	workers = []*WorkerSlot{first}
	d.workers.Store(&workers)
	d.stalledUserTraffic.Store(false)
	check("RUNTIME_STATUS_V1|1|2000000000|9|1|1|20")
}

func TestRuntimeTelemetryBoundaryRejectsInvalidCountsTimeAndSecrets(t *testing.T) {
	for _, line := range []string{
		"RUNTIME_STATUS_V1|0|2000000000|9|1|1|20",
		"RUNTIME_STATUS_V1|1|0|9|1|1|20",
		"RUNTIME_STATUS_V1|9223372036854775808|2000000000|9|1|1|20",
		"RUNTIME_STATUS_V1|1|9223372036854775808|9|1|1|20",
		"RUNTIME_STATUS_V1|1|2000000000|10|1|1|20",
		"RUNTIME_STATUS_V1|1|2000000000|9|10|1|20",
		"RUNTIME_STATUS_V1|1|2000000000|9|1|2|20",
		"RUNTIME_STATUS_V1|1|2000000000|9|01|1|20",
		"RUNTIME_STATUS_V1|1|2000000000|9|1|1|020",
		"RUNTIME_STATUS_V1|1|2000000000|9|1|1|private-test",
		"RUNTIME_STATUS_V1|1|2000000000|9|1|1|20\nPrivateKey=private-test",
		"provider RUNTIME_STATUS_V1|1|2000000000|9|1|1|20",
	} {
		if validRuntimeTelemetry(line) || safeRuntimeEvent(line) != "" {
			t.Fatal("invalid telemetry accepted")
		}
	}
	for _, version := range []string{"20", "unknown", "conflict"} {
		line := "RUNTIME_STATUS_V1|1|2000000000|9|3|2|" + version
		if safeRuntimeEvent(line) != line {
			t.Fatal("safe telemetry dropped")
		}
	}
}

func TestRuntimeTelemetryHeartbeatStopsWithDispatcherContext(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	d := &Dispatcher{}
	var mu sync.Mutex
	var samples []string
	done := make(chan struct{})
	first := make(chan struct{}, 1)
	go func() {
		defer close(done)
		runRuntimeTelemetry(ctx, d, 9, time.Millisecond, func(line string) {
			mu.Lock()
			samples = append(samples, line)
			mu.Unlock()
			select {
			case first <- struct{}{}:
			default:
			}
		})
	}()
	select {
	case <-first:
	case <-time.After(time.Second):
		cancel()
		t.Fatal("no heartbeat")
	}
	cancel()
	select {
	case <-done:
	case <-time.After(time.Second):
		t.Fatal("telemetry did not stop")
	}
	mu.Lock()
	defer mu.Unlock()
	if len(samples) == 0 {
		t.Fatal("no bounded heartbeat")
	}
	for _, line := range samples {
		if !validRuntimeTelemetry(line) && !validRuntimePaths(line) {
			t.Fatal("invalid sample")
		}
	}
}

func TestRuntimePathsDescribeLiveWorkersRatherThanLastReserveProbe(t *testing.T) {
	d := &Dispatcher{}
	udp, tcp := &WorkerSlot{pathKind: "udp"}, &WorkerSlot{pathKind: "tcp"}
	workers := []*WorkerSlot{udp, tcp, nil}
	d.workers.Store(&workers)
	want := "RUNTIME_PATHS_V1|1|2000000000|1|1|0|0|0|0|0"
	if got := d.runtimePaths(1, 2000000000); got != want || safeRuntimeEvent(got) != got {
		t.Fatalf("paths=%s", got)
	}
	d.wakeGeneration.Store(2)
	udp.WakeVerifiedGeneration.Store(2)
	if got := d.runtimePaths(2, 2000000000); got != "RUNTIME_PATHS_V1|2|2000000000|1|0|0|0|0|0|0" {
		t.Fatalf("stale worker counted: %s", got)
	}
	d.deviceSleeping.Store(true)
	if got := d.runtimePaths(3, 2000000000); got != "RUNTIME_PATHS_V1|3|2000000000|0|0|0|0|0|0|0" {
		t.Fatalf("sleep counted: %s", got)
	}
}

func TestRuntimePathsRejectSecretsOverflowAndInvalidCounts(t *testing.T) {
	for _, line := range []string{
		"RUNTIME_PATHS_V1|1|2000000000|99|99|0|0|0|0|0",
		"RUNTIME_PATHS_V1|1|2000000000|01|0|0|0|0|0|0",
		"RUNTIME_PATHS_V1|1|2000000000|1|0|0|0|0|0|private-test",
		"RUNTIME_PATHS_V1|0|2000000000|1|0|0|0|0|0|0",
		"RUNTIME_PATHS_V1|9223372036854775808|2000000000|1|0|0|0|0|0|0",
		"RUNTIME_PATHS_V1|1|2000000000|1|0|0|0|0|0|0\nPrivateKey=secret-test",
	} {
		if validRuntimePaths(line) || safeRuntimeEvent(line) != "" {
			t.Fatal("invalid path telemetry accepted")
		}
	}
}
