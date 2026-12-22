package main

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestCollectedActionUnitDoesNotBlockRecovery(t *testing.T) {
	id := "12345678-1234-1234-1234-123456789abc"
	for _, description := range []string{"", "wdtt-update-work-" + id + "-1.service", marker + " " + id} {
		owned, e := actionUnitOwned(description, "not-found", id)
		if e != nil || owned {
			t.Fatal("collected unit must allow checked rollback", e)
		}
	}
	owned, e := actionUnitOwned(marker+" "+id, "loaded", id)
	if e != nil || !owned {
		t.Fatal("owned running action must be stopped before rollback")
	}
	for _, load := range []string{"loaded", "", "error"} {
		if _, e := actionUnitOwned("foreign unit", load, id); e == nil {
			t.Fatal("ambiguous/foreign unit accepted")
		}
	}
}

func TestUnitPreservesCustomSettingsAndChangesOnlySelectedPorts(t *testing.T) {
	raw := []byte("# custom\r\n[Service]\nEnvironment=KEEP=1\nExecStart=/usr/local/bin/wdtt-server -listen '0.0.0.0:1000' --wg-port=1001 -config-dir /etc/wdtt -dns 9.9.9.9\nExecStartPre=/bin/echo keep\n")
	out, e := unitBytes(raw, "1", "2000", "2001")
	if e != nil {
		t.Fatal(e)
	}
	for _, part := range []string{"# custom\r\n", "Environment=KEEP=1", "-listen '0.0.0.0:2000'", "--wg-port=2001", "-dns 9.9.9.9", "-manage-input", "ExecStartPre=/bin/echo keep"} {
		if !strings.Contains(string(out), part) {
			t.Fatalf("missing preserved setting: %s", part)
		}
	}
	again, e := unitBytes(out, "1", "2000", "2001")
	if e != nil || string(again) != string(out) {
		t.Fatal("unit rewrite is not idempotent", e)
	}
}
func TestUnsafeOrAmbiguousUnitsFailClosed(t *testing.T) {
	for _, command := range []string{
		"ExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:1 -wg-port 2 \\",
		"ExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:1 -listen 0.0.0.0:2 -wg-port 3",
		"ExecStart=/usr/local/bin/wdtt-server -wg-port 3",
		"ExecStart=/usr/local/bin/wdtt-server -listen '0.0.0.0:1 -wg-port 2",
		"ExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:1 -wg-port 2\nExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:1 -wg-port 2",
	} {
		t.Run(command, func(t *testing.T) {
			if _, e := unitBytes([]byte(command+"\n"), "1", "2000", "2001"); e == nil {
				t.Fatal("unsafe unit accepted")
			}
		})
	}
}
func TestOnlyExactHistoricalHooksAreRemoved(t *testing.T) {
	exact := `ExecStartPre=-/usr/bin/env bash -c "ip link show wdtt0 >/dev/null 2>&1 && ip link del wdtt0 2>/dev/null || true"`
	if !oldHook(exact) || oldHook(exact+" # custom") || oldHook(strings.ReplaceAll(exact, "wdtt0", "other0")) {
		t.Fatal("hook ownership check changed")
	}
	prefix := `ExecStartPre=-/usr/bin/env bash -c "if command -v iptables >/dev/null 2>&1; then `
	for i, protocol := range []string{"udp", "udp", "tcp"} {
		if i > 0 {
			prefix += " "
		}
		prefix += "iptables -C INPUT -p " + protocol + " --dport 123 -m comment --comment WDTT_MANAGED -j ACCEPT 2>/dev/null || iptables -I INPUT -p " + protocol + " --dport 123 -m comment --comment WDTT_MANAGED -j ACCEPT;"
	}
	prefix += ` fi"`
	if !oldHook(prefix) || oldHook(strings.Replace(prefix, "--dport 123", "--dport 124", 1)) {
		t.Fatal("input hook matching changed")
	}
}
func TestJSONRejectsDuplicateNestedFieldsTrailingDataAndInvalidUTF8(t *testing.T) {
	for _, b := range [][]byte{[]byte(`{"a":1,"a":2}`), []byte(`{"passwords":{"x":{"p":1,"p":2}}}`), []byte(`{} {}`), []byte(`[]`), {123, 34, 120, 34, 58, 34, 255, 34, 125}} {
		if _, e := object(b); e == nil {
			t.Fatalf("unsafe JSON accepted: %q", b)
		}
	}
	if _, e := object([]byte(`{"passwords":{"a":{}},"devices":{},"unknown":{"preserve":[1234567890123456789]}}`)); e != nil {
		t.Fatal(e)
	}
}
func TestBotChangePreservesUnknownValuesWholeTreeAndRollbackInputs(t *testing.T) {
	root := t.TempDir()
	config := filepath.Join(root, "config")
	backup := filepath.Join(root, "backup")
	os.Mkdir(config, 0700)
	os.Mkdir(backup, 0700)
	old := []byte(`{"main_password":"synthetic-owner","admin_id":"1","bot_token":"1:old","passwords":{"x":{"unknown":1234567890123456789}},"devices":{},"custom":{"keep":true}}`)
	for _, dir := range []string{config, backup} {
		os.WriteFile(filepath.Join(dir, "passwords.json"), old, 0600)
		os.WriteFile(filepath.Join(dir, "wg-keys.dat"), []byte("synthetic-key"), 0600)
	}
	request := filepath.Join(root, "request")
	os.WriteFile(request, []byte(`{"admin_id":"2","bot_token":"2:new"}`), 0600)
	if e := botSettings(config, request, backup, "0"); e != nil {
		t.Fatal(e)
	}
	now, e := loadObject(filepath.Join(config, "passwords.json"), 64000000, 0077)
	if e != nil {
		t.Fatal(e)
	}
	prior, _ := object(old)
	for _, k := range []string{"main_password", "passwords", "devices", "custom"} {
		if !equalJSON(now[k], prior[k]) {
			t.Fatal("changed preserved data", k)
		}
	}
	if now["admin_id"] != "2" || now["bot_token"] != "2:new" {
		t.Fatal("requested settings not applied")
	}
	b, _ := os.ReadFile(filepath.Join(backup, "passwords.json"))
	if string(b) != string(old) {
		t.Fatal("backup changed")
	}
	os.WriteFile(filepath.Join(config, "wg-keys.dat"), []byte("different"), 0600)
	if e = botSettings(config, request, backup, "0"); e == nil {
		t.Fatal("foreign configuration change accepted")
	}
}
func TestBotResetBlankKeepsOldSettingsAndRejectsBadRequests(t *testing.T) {
	for _, request := range []string{`{"admin_id":"","bot_token":"","disable":true}`, `{"admin_id":"","bot_token":""}`, `{"admin_id":"2","bot_token":"2:new"}`} {
		root := t.TempDir()
		config := filepath.Join(root, "config")
		backup := filepath.Join(root, "backup")
		os.Mkdir(config, 0700)
		os.Mkdir(backup, 0700)
		os.WriteFile(filepath.Join(config, "passwords.json"), []byte(`{"main_password":"new","passwords":{},"devices":{}}`), 0600)
		os.WriteFile(filepath.Join(backup, "passwords.json"), []byte(`{"main_password":"old","admin_id":"1","bot_token":"1:old"}`), 0600)
		path := filepath.Join(root, "request")
		os.WriteFile(path, []byte(request), 0600)
		if e := botSettings(config, path, backup, "1"); e != nil {
			t.Fatal(e)
		}
		current, _ := loadObject(filepath.Join(config, "passwords.json"), 64000000, 0077)
		if current["main_password"] != "new" {
			t.Fatal("reset changed password")
		}
		if request == `{"admin_id":"","bot_token":""}` && current["bot_token"] != "1:old" {
			t.Fatal("blank reset lost old settings")
		}
	}
	for _, request := range []string{`{"admin_id":"-1","bot_token":"1:x"}`, `{"admin_id":"2","bot_token":""}`, `{"admin_id":"2","bot_token":"2:x","disable":true}`, `{"admin_id":"","bot_token":"","disable":"false"}`, `{"admin_id":"2","admin_id":"3","bot_token":"2:x"}`} {
		root := t.TempDir()
		path := filepath.Join(root, "request")
		os.WriteFile(path, []byte(request), 0600)
		if e := botSettings(root, path, "", "1"); e == nil {
			t.Fatal("bad bot request accepted")
		}
	}
}
func TestSavedSettingsRejectUnsafePortsAndLimit(t *testing.T) {
	for _, data := range []string{`{"default_ports":"1,1,3","dns":"1.1.1.1"}`, `{"default_ports":"1,2,65536","dns":"1.1.1.1"}`, `{"default_ports":"1,2,3","dns":"bad"}`, `{"default_ports":"1,2,3","dns":"1.1.1.1","max_passwords":1.5}`} {
		path := filepath.Join(t.TempDir(), "data")
		os.WriteFile(path, []byte(data), 0600)
		if e := savedSettings(path); e == nil {
			t.Fatal("unsafe settings accepted")
		}
	}
	if _, e := integer(json.Number("123456"), 1, 1000000); e != nil {
		t.Fatal(e)
	}
}

func TestRecoveryLinkRejectsForeignObjectsAndSymlinkedParents(t *testing.T) {
	root := t.TempDir()
	unit := filepath.Join(root, "runtime", unitName)
	for _, kind := range []string{"absent", "owned", "foreign", "file", "directory", "linked-parent", "linked-parent-owned"} {
		t.Run(kind, func(t *testing.T) {
			dir := filepath.Join(root, kind)
			if e := os.Mkdir(dir, 0700); e != nil {
				t.Fatal(e)
			}
			link := filepath.Join(dir, unitName)
			var e error
			switch kind {
			case "owned":
				e = os.Symlink(unit, link)
			case "foreign":
				e = os.Symlink(filepath.Join(root, "foreign-unit"), link)
			case "file":
				e = os.WriteFile(link, []byte("foreign"), 0600)
			case "directory":
				e = os.Mkdir(link, 0700)
			case "linked-parent", "linked-parent-owned":
				parent := filepath.Join(dir, "wants")
				e = os.Symlink(root, parent)
				link = filepath.Join(parent, unitName)
				if e == nil && kind == "linked-parent-owned" {
					e = os.Symlink(unit, filepath.Join(root, unitName))
				}
			}
			if e != nil {
				t.Fatal(e)
			}
			e = recoveryLink(link, unit)
			wantSafe := kind == "absent" || kind == "owned"
			if (e == nil) != wantSafe {
				t.Fatalf("recovery link accepted=%v, want %v", e == nil, wantSafe)
			}
		})
	}
}
