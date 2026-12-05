package main

import (
	"bytes"
	"os"
	"strings"
	"testing"

	"github.com/tailscale/wf"
	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wintun"
)

// Opt-in integration check on an isolated Windows lab. It never opens a port,
// changes routes/ICS, or permits traffic. Existing sharing leases are refused.
func TestSharingGuardPersistentRulesLifecycle(t *testing.T) {
	id := os.Getenv("WDTT_SHARING_GUARD_TEST_INTERFACE")
	if id == "" {
		t.Skip("requires an isolated Windows test interface")
	}
	if !sharingInterfaceID.MatchString(id) {
		t.Fatal("invalid fixture interface")
	}
	owner := []byte("TARVIS_SHARE_V1\n" + strings.ToLower(id))
	rules := func() []*wf.Rule {
		t.Helper()
		s, err := wf.New(&wf.Options{Name: "TARVIS guard integration test"})
		if err != nil {
			t.Fatal("open WFP engine:", err)
		}
		defer s.Close()
		all, err := s.Rules()
		if err != nil {
			t.Fatal("enumerate WFP rules:", err)
		}
		var result []*wf.Rule
		for _, r := range all {
			if r.Provider == sharingProvider && bytes.Equal(r.ProviderData, owner) {
				result = append(result, r)
			}
		}
		return result
	}
	if len(rules()) != 0 {
		t.Fatal("interface already has sharing protection; fixture refused")
	}
	defer func() {
		if err := updateSharingGuard(sharingGuardRequest{Interface: id, Release: true}); err != nil {
			t.Error("fixture cleanup:", err)
		}
	}()
	request := sharingGuardRequest{Interface: id, Subnets: []string{"192.168.250.0/24"}}
	for n := 0; n < 2; n++ {
		if err := updateSharingGuard(request); err != nil {
			t.Fatal(err)
		}
		current := rules()
		if len(current) != 7 {
			t.Fatalf("persistent rules after helper exit: got %d, expected 7", len(current))
		}
		for _, r := range current {
			if !r.Persistent || r.Action != wf.ActionBlock || r.Sublayer != sharingSublayer {
				t.Fatal("unexpected guard policy")
			}
		}
	}
	invalid := request
	invalid.VPNIndex = 0xffffff
	if err := updateSharingGuard(invalid); err == nil {
		t.Fatal("invalid tunnel accepted")
	}
	if len(rules()) != 7 {
		t.Fatal("failed replacement changed the previous protection")
	}
	if err := updateSharingGuard(sharingGuardRequest{Interface: id, Release: true}); err != nil {
		t.Fatal(err)
	}
	if len(rules()) != 0 {
		t.Fatal("owned fixture filters remain")
	}
}

// Automated opt-in acceptance on a disposable Windows VM. Both adapters have
// fresh random GUIDs and no addresses, routes, ICS or listening applications.
func TestSharingGuardCleanInstallationLifecycle(t *testing.T) {
	if os.Getenv("TARVIS_GUARD_LIFECYCLE_TEST") != "1" {
		t.Skip("requires an isolated elevated Windows lab and pinned Wintun DLL")
	}
	session, err := wf.New(&wf.Options{Name: "TARVIS cleanup lifecycle test"})
	if err != nil {
		t.Fatal(err)
	}
	defer session.Close()
	providers, err := session.Providers()
	if err != nil {
		t.Fatal(err)
	}
	for _, provider := range providers {
		if provider.ID == sharingProvider {
			t.Fatal("existing sharing provider; clean lab required")
		}
	}
	assertAbsent := func() {
		t.Helper()
		values, err := session.Providers()
		if err != nil {
			t.Fatal(err)
		}
		for _, value := range values {
			if value.ID == sharingProvider {
				t.Fatal("empty sharing provider remains")
			}
		}
		layers, err := session.Sublayers(sharingProvider)
		if err != nil || len(layers) != 0 {
			t.Fatal("sharing sublayers remain:", err)
		}
	}
	cleanup := sharingGuardRequest{Interface: emptySharingInterface, Release: true}
	if err := updateSharingGuard(cleanup); err != nil {
		t.Fatal(err)
	}
	assertAbsent()
	// An interrupted setup may leave only its provider. Cleanup must not create
	// a sublayer just to remove it, and a repeated cleanup must remain a no-op.
	if err := session.AddProvider(&wf.Provider{ID: sharingProvider, Name: "TARVIS VPN sharing", Persistent: true}); err != nil {
		t.Fatal(err)
	}
	if err := updateSharingGuard(cleanup); err != nil {
		t.Fatal(err)
	}
	assertAbsent()
	var ids []string
	for i := 0; i < 2; i++ {
		id, err := windows.GenerateGUID()
		if err != nil {
			t.Fatal(err)
		}
		text := strings.Trim(id.String(), "{}")
		adapter, err := wintun.CreateAdapter("TARVIS guard test "+text[:8], "TARVIS test", &id)
		if err != nil {
			t.Fatal(err)
		}
		defer adapter.Close()
		ids = append(ids, text)
	}
	defer func() {
		for _, id := range ids {
			if err := updateSharingGuard(sharingGuardRequest{Interface: id, Release: true}); err != nil {
				t.Error("fixture cleanup:", err)
			}
		}
	}()
	count := func() int {
		t.Helper()
		values, err := session.Rules()
		if err != nil {
			t.Fatal(err)
		}
		n := 0
		for _, value := range values {
			if value.Provider == sharingProvider {
				n++
			}
		}
		return n
	}
	for cycle := 0; cycle < 3; cycle++ {
		for _, id := range ids {
			if err := updateSharingGuard(sharingGuardRequest{Interface: id, Subnets: []string{"192.168.250.0/24"}}); err != nil {
				t.Fatal(err)
			}
		}
		if n := count(); n != 14 {
			t.Fatalf("two protected fixtures: %d rules", n)
		}
		if err := updateSharingGuard(cleanup); err == nil || count() != 14 {
			t.Fatal("installer cleanup must retain active protection")
		}
		for repeat := 0; repeat < 2; repeat++ {
			if err := updateSharingGuard(sharingGuardRequest{Interface: ids[0], Release: true}); err != nil || count() != 7 {
				t.Fatal("release affected the other lease:", err)
			}
		}
		if err := updateSharingGuard(sharingGuardRequest{Interface: ids[1], Release: true}); err != nil {
			t.Fatal(err)
		}
		assertAbsent()
		if err := updateSharingGuard(cleanup); err != nil {
			t.Fatal(err)
		}
		assertAbsent()
	}
}
