package main

import (
	"context"
	"io"
	"log"
	"strings"
	"sync"
	"testing"
	"time"
)

type telemetryCapture struct {
	mu    sync.Mutex
	text  strings.Builder
	ready chan struct{}
	once  sync.Once
}

func (c *telemetryCapture) Write(data []byte) (int, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	n, err := c.text.Write(data)
	c.once.Do(func() { close(c.ready) })
	return n, err
}

func TestWindowsTelemetryHookStopsAndNeverEmitsConfigSecrets(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	d := &Dispatcher{ctx: ctx}
	capture := &telemetryCapture{ready: make(chan struct{})}
	oldWriter, oldFlags := log.Writer(), log.Flags()
	log.SetOutput(windowsEventWriter{capture})
	log.SetFlags(0)
	defer func() { cancel(); d.wg.Wait(); log.SetOutput(oldWriter); log.SetFlags(oldFlags) }()
	observePlatformServerConfig(d, "# WDTT_SERVER_VERSION=19\nPrivateKey = private-config-secret\nEndpoint = private-server.invalid:9000")
	configurePlatformTelemetry(d, 9)
	select {
	case <-capture.ready:
	case <-time.After(3 * time.Second):
		t.Fatal("Windows hook did not emit")
	}
	cancel()
	done := make(chan struct{})
	go func() { d.wg.Wait(); close(done) }()
	select {
	case <-done:
	case <-time.After(time.Second):
		t.Fatal("Windows hook did not stop")
	}
	log.SetOutput(io.Discard)
	capture.mu.Lock()
	text := capture.text.String()
	capture.mu.Unlock()
	if strings.Contains(text, "secret") || strings.Contains(text, "invalid") || strings.Contains(text, "PrivateKey") {
		t.Fatal("config reached runtime output")
	}
	seenStatus, seenPaths := false, false
	for _, line := range strings.Split(strings.TrimSpace(text), "\n") {
		switch {
		case validRuntimeTelemetry(line):
			if !strings.HasSuffix(line, "|9|0|0|19") {
				t.Fatal("incorrect Windows worker evidence")
			}
			seenStatus = true
		case validRuntimePaths(line):
			if !strings.HasSuffix(line, "|0|0|0|0|0|0|0") {
				t.Fatal("unexpected active Windows paths")
			}
			seenPaths = true
		default:
			t.Fatal("incorrect Windows evidence")
		}
	}
	if !seenStatus || !seenPaths {
		t.Fatal("Windows hook must report worker and path evidence")
	}
}
