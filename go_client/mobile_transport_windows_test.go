package main

import (
	"os"
	"strconv"
	"testing"

	"github.com/tailscale/wf"
	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

// Opt-in on the Windows stand. Only permits for this test process and the
// service SID are created, in a disposable sublayer without any block rules.
func TestMobileTransportRebind(t *testing.T) {
	readIndex := func(name string) uint {
		value := os.Getenv(name)
		if value == "" {
			t.Skip("requires two lab interfaces")
		}
		index, err := strconv.ParseUint(value, 10, 24)
		if err != nil || index == 0 {
			t.Fatal("invalid interface")
		}
		return uint(index)
	}
	a, b := readIndex("TARVIS_TEST_FIRST_IF"), readIndex("TARVIS_TEST_SECOND_IF")
	if a == b {
		t.Fatal("requires different adapters")
	}
	session, err := wf.New(&wf.Options{Name: "TARVIS transport test", Dynamic: true})
	if err != nil {
		t.Fatal(err)
	}
	defer session.Close()
	id, err := windows.GenerateGUID()
	if err != nil {
		t.Fatal(err)
	}
	sub := wf.SublayerID(id)
	if err := session.AddSublayer(&wf.Sublayer{ID: sub, Name: "TARVIS transport test", Weight: 1}); err != nil {
		t.Fatal(err)
	}
	guard := &hostRouteGuard{Session: session, sublayer: sub}
	defer liveUnderlay.Store(liveUnderlay.Load())
	move := func(index, v6 uint) {
		t.Helper()
		next := windowsUnderlay{index, v6, "192.0.2.1"}
		old := currentUnderlay()
		liveUnderlay.Store(&next)
		if err := guard.ensureMobileTransport(next); err != nil {
			t.Fatal(err)
		}
		if old != next && guard.ensureMobileTransport(old) == nil {
			t.Fatal("stale dial accepted")
		}
		rules, err := session.Rules()
		if err != nil {
			t.Fatal(err)
		}
		luid, err := winipcfg.LUIDFromIndex(uint32(index))
		if err != nil {
			t.Fatal(err)
		}
		count := 0
		for _, r := range rules {
			if r.Sublayer != sub {
				continue
			}
			count++
			correct := false
			for _, m := range r.Conditions {
				if m.Field == wf.FieldIPLocalInterface && m.Value == uint64(luid) {
					correct = true
				}
			}
			if !correct || r.Action != wf.ActionPermit || len(r.Conditions) != 4 {
				t.Fatal("incorrect transport permit")
			}
		}
		want := 4
		if v6 != 0 {
			want = 8
		}
		if count != want {
			t.Fatalf("got %d filters, want %d", count, want)
		}
	}
	move(a, a)
	move(b, 0)
	move(a, a)
}
