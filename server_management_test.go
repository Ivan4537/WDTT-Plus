package main

import (
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
)

func TestRestartCannotRestoreStaleSettingsFromAnotherInstaller(t *testing.T) {
	previousDB, previousPath, previousLimit := db, dbFile, maxGeneratedPasswords
	defer func() { db, dbFile, maxGeneratedPasswords = previousDB, previousPath, previousLimit }()
	stored := testDatabase("current-owner", 1)
	stored.DNS, stored.MaxPasswords = "9.9.9.9", 123
	stored.AdminID, stored.BotToken = "", "" // explicitly removed by an administrator
	dir := t.TempDir()
	if err := persistDatabaseFile(filepath.Join(dir, "passwords.json"), stored); err != nil {
		t.Fatal(err)
	}
	maxGeneratedPasswords = 7 // old unit command-line default
	if err := initDB(dir, "stale-owner", "stale-admin", "stale-token", "8.8.8.8"); err != nil {
		t.Fatal(err)
	}
	if db.MainPassword != "current-owner" || db.AdminID != "" || db.BotToken != "" || db.DNS != "9.9.9.9" || db.MaxPasswords != 123 || maxGeneratedPasswords != 123 {
		t.Fatal("existing database was overwritten by stale startup parameters")
	}
}

func TestServerPreservesCompatibleExtensionFieldsAcrossMutations(t *testing.T) {
	data := []byte(`{"main_password":"owner","passwords":{"client":{"label":"old","extension":{"keep":true},"traffic":[{"date":"2026-01-01","future_counter":9}],"bind_history":[{"device_id":"phone","status":"active","future_event":"keep"}],"traffic_imports":{"op":{"future_import":true}}}},"devices":{"phone":{"device_id":"phone","future_device":"keep"}},"admin_profile":{"future_profile":"keep"},"admin_traffic":[{"date":"2026-01-01","future_owner":true}],"future_database":{"keep":true}}`)
	loaded, err := decodeDatabase(data)
	if err != nil {
		t.Fatal(err)
	}
	loaded.Passwords["renamed"] = loaded.Passwords["client"]
	delete(loaded.Passwords, "client")
	loaded.Passwords["renamed"].Label = "new"
	path := filepath.Join(t.TempDir(), "passwords.json")
	if err := persistDatabaseFile(path, loaded); err != nil {
		t.Fatal(err)
	}
	reread, err := loadDatabaseFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if _, resurrected := reread.Passwords["client"]; resurrected {
		t.Fatal("deleted client resurrected")
	}
	entry := reread.Passwords["renamed"]
	if entry.Label != "new" || len(entry.ExtraFields) == 0 || len(entry.Traffic[0].ExtraFields) == 0 || len(entry.BindHistory[0].ExtraFields) == 0 || len(entry.TrafficImports["op"].ExtraFields) == 0 || len(reread.ExtraFields) == 0 || len(reread.AdminProfile.ExtraFields) == 0 || len(reread.Devices["phone"].ExtraFields) == 0 || len(reread.AdminTraffic[0].ExtraFields) == 0 {
		t.Fatal("a compatible extension was lost during read-modify-write")
	}
	// A real zero value must win even if an extension map was constructed by code.
	entry.ExtraFields["label"] = json.RawMessage(`"obsolete"`)
	entry.Label = ""
	raw, err := json.Marshal(entry)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(raw), "obsolete") {
		t.Fatal("extension overrode a known zero value")
	}
}

func TestManagementClientsSeeEachOthersStateAndRejectStaleSettings(t *testing.T) {
	oldDB, oldFile, oldKeys := db, dbFile, serverWrapKeys
	defer func() { db, dbFile, serverWrapKeys = oldDB, oldFile, oldKeys }()
	dir := t.TempDir()
	db = testDatabase("owner", 0)
	dbFile = filepath.Join(dir, "passwords.json")
	serverWrapKeys = newWrapKeyStore()
	if err := saveDB(); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	if err := startAdminSocket(ctx, dir, nil); err != nil {
		t.Fatal(err)
	}
	request := func(args ...string) adminResponse {
		t.Helper()
		reply, err := callAdminSocket(dir, adminRequest{MainPassword: "owner", Args: args})
		if err != nil {
			t.Fatal(err)
		}
		return reply
	}
	before := request("list")
	if !before.OK || before.Server.SettingsRevision == "" {
		t.Fatal("missing settings token")
	}
	androidCreated := request("create", "--label", "Android", "--days", "0")
	windowsList := request("list")
	if !androidCreated.OK || len(windowsList.Passwords) != 1 || windowsList.Passwords[0].Label != "Android" {
		t.Fatal("another client cannot see created client")
	}
	// Client-list and traffic updates do not invalidate a network settings form.
	first := request("update-settings", "--dns", "8.8.8.8", "--limit", "73", "--ports", "57000,57001,9000", "--public-ip", "auto", "--expected-settings", before.Server.SettingsRevision)
	if !first.OK {
		t.Fatal(first.Message)
	}
	stale := request("update-settings", "--dns", "1.1.1.1", "--limit", "10", "--ports", "56000,56001,9000", "--public-ip", "auto", "--expected-settings", before.Server.SettingsRevision)
	if stale.OK || stale.Code != "state_conflict" {
		t.Fatal("stale settings were accepted")
	}
	after := request("list")
	if after.Server.DNS != "8.8.8.8" || after.Server.MaxPasswords != 73 || len(after.Passwords) != 1 {
		t.Fatal("stale client overwrote current server state")
	}
	// Android's full client card must not overwrite Windows' newer label/hash/ports.
	client := after.Passwords[0]
	changed := request("set-label", "--password", client.Password, "--label", "Windows")
	if !changed.OK {
		t.Fatal(changed.Message)
	}
	staleClient := request("update-client", "--password", client.Password, "--label", "Android", "--vk-hash", "", "--ports", "56000,56001,9000", "--expected-client", client.Revision)
	if staleClient.OK || staleClient.Code != "state_conflict" {
		t.Fatal("stale client form overwrote another client's update")
	}
	// Manual offline changes must never replace a live daemon's database.
	saved, err := os.ReadFile(dbFile)
	if err != nil {
		t.Fatal(err)
	}
	if code := runAdminCLI([]string{"--config-dir", dir, "--offline", "set-limit", "--value", "1"}); code == 0 {
		t.Fatal("offline mutation was allowed with active admin socket")
	}
	unchanged, err := os.ReadFile(dbFile)
	if err != nil || !reflect.DeepEqual(saved, unchanged) {
		t.Fatal("offline command changed live data")
	}
}

func TestManagementGuardHonorsAllDeploymentJournalsAndSharedLock(t *testing.T) {
	dir := t.TempDir()
	paths := serverManagementPaths{filepath.Join(dir, "lock"), filepath.Join(dir, "app"), filepath.Join(dir, "manual")}
	release, err := guardServerManagement(paths)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := guardServerManagement(paths); err == nil {
		t.Fatal("overlapping management acquired the deploy lock")
	}
	release()
	for _, journal := range []string{paths.appTransaction, paths.manualTransaction} {
		if err := os.Mkdir(journal, 0700); err != nil {
			t.Fatal(err)
		}
		if _, err := guardServerManagement(paths); err == nil {
			t.Fatal("pending deploy did not block management")
		}
		os.Remove(journal)
	}
	os.Remove(paths.lock)
	if err := os.Symlink(filepath.Join(dir, "victim"), paths.lock); err != nil {
		t.Fatal(err)
	}
	if _, err := guardServerManagement(paths); err == nil {
		t.Fatal("unsafe lock accepted")
	}
	if _, err := os.Lstat(filepath.Join(dir, "victim")); !os.IsNotExist(err) {
		t.Fatal("symlink target was touched")
	}
}

func TestOfflineWriteIsBlockedDuringDaemonStartupBeforeSocketExists(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "passwords.json")
	if err := persistDatabaseFile(path, testDatabase("owner", 1)); err != nil {
		t.Fatal(err)
	}
	before, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	release, err := lockDatabaseWriter(dir)
	if err != nil {
		t.Fatal(err)
	}
	defer release()
	if _, err := lockDatabaseWriter(dir); err == nil {
		t.Fatal("second database writer was allowed")
	}
	if code := runAdminCLI([]string{"--config-dir", dir, "--offline", "set-limit", "--value", "1"}); code == 0 {
		t.Fatal("offline write raced with server startup")
	}
	after, err := os.ReadFile(path)
	if err != nil || !reflect.DeepEqual(before, after) {
		t.Fatal("database was changed without writer lock")
	}
}
