package main

import (
	"context"
	"testing"
	"time"
)

func TestRebindRetiresOldSessionsAndWaitsForCurrentRegistration(t *testing.T) {
	a := newConnectionPolicy("", false)
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	acquire := func() *connectionLease {
		t.Helper()
		l, err := a.acquire(ctx, []connectionPath{{endpoint: turnEndpoint{Transport: turnTransportUDP}}})
		if err != nil {
			t.Fatal(err)
		}
		return l
	}
	old := acquire()
	oldCtx, stop := context.WithCancel(ctx)
	defer stop()
	old.bind(stop)
	if !old.accept() {
		t.Fatal("initial registration failed")
	}
	a.command("CONNECTION_OFFLINE")
	if oldCtx.Err() != nil {
		t.Fatal("ordinary pause interrupted a working path")
	}
	a.command("CONNECTION_ONLINE")
	probe := acquire()
	binding, confirmed := 0, 0
	a.rebind(func() { binding = 1 }, func() { confirmed = 1 })
	probeCtx, stopProbe := context.WithCancel(ctx)
	defer stopProbe()
	probe.bind(stopProbe)
	if oldCtx.Err() == nil || probeCtx.Err() == nil || probe.accept() || binding != 1 {
		t.Fatal("old lease survived rebind")
	}
	old.registered()
	old.finish(context.Canceled, false)
	probe.finish(context.Canceled, false)
	if confirmed != 0 || a.failures != 0 || a.active != 0 || a.pending != 0 || len(a.leases) != 0 {
		t.Fatal("stale registration or failure counted")
	}
	intermediate := acquire()
	if !intermediate.accept() {
		t.Fatal("registration failed")
	}
	a.rebind(func() { binding = 2 }, func() { confirmed++ })
	intermediate.registered()
	intermediate.finish(nil, true)
	current := acquire()
	current.registered()
	if confirmed != 0 || binding != 2 || !current.accept() {
		t.Fatal("premature confirmation")
	}
	current.registered()
	current.registered()
	current.finish(nil, true)
	if confirmed != 1 || len(a.leases) != 0 {
		t.Fatal("expected a single confirmation")
	}
}

func TestRebindHasOnlyOneEarlyRetryAfterPathFailure(t *testing.T) {
	a := newConnectionPolicy("", false)
	a.rebind(func() {}, func() {})
	path := connectionPath{endpoint: turnEndpoint{Transport: turnTransportUDP}}
	for attempt := 1; attempt <= 2; attempt++ {
		lease, err := a.acquire(t.Context(), []connectionPath{path})
		if err != nil {
			t.Fatal(err)
		}
		lease.finish(context.DeadlineExceeded, false)
		delay := time.Until(a.excluded[path.key()])
		if delay <= 0 || attempt == 1 && delay > 3*time.Second || attempt == 2 && delay < 80*time.Second {
			t.Fatalf("attempt %d, cooldown %v", attempt, delay)
		}
		delete(a.excluded, path.key())
	}
}
