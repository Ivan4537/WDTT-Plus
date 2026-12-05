package main

import (
	"bytes"
	"encoding/base64"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
)

func TestWindowsOwnerAndClientStateContract(t *testing.T) {
	var corpus struct {
		State     adminClientState `json:"profile_state"`
		OwnerArgs []string         `json:"owner_args"`
	}
	data, err := os.ReadFile("windows/contracts/admin-v1.json")
	if err != nil {
		t.Fatal(err)
	}
	if err = json.Unmarshal(data, &corpus); err != nil {
		t.Fatal(err)
	}
	config := t.TempDir()
	loaded := &Database{MainPassword: "synthetic-owner-value", DefaultPorts: "56000,56001,9000", MaxPasswords: 10,
		Passwords: map[string]*PasswordEntry{corpus.State.Password: {}}, Devices: make(map[string]*ClientDevice),
		AdminProfile: AdminProfileEntry{DeviceIDs: []string{"owner-device"}}}
	call := func(args ...string) adminResponse {
		t.Helper()
		payload, err := json.Marshal(adminRequest{MainPassword: loaded.MainPassword, Args: args})
		if err != nil {
			t.Fatal(err)
		}
		request, err := readAdminRequest(bytes.NewReader(payload))
		if err != nil {
			t.Fatal(err)
		}
		response, err := executeAdminCommand(config, loaded, request.Args, nil, false)
		if err != nil || !response.OK {
			t.Fatalf("operation failed: %v", err)
		}
		return response
	}
	owner := call(corpus.OwnerArgs...).Server.AdminProfile
	if owner.ProfileName != "Владелец" || !owner.NoDNS || owner.Protocol != "tcp" || owner.VpnDNSCustom != "1.1.1.1,8.8.8.8" ||
		owner.VkHashes != "fixture_owner_hash_1234" || !reflect.DeepEqual(owner.DeviceIDs, []string{"owner-device"}) {
		t.Fatal("owner profile mismatch")
	}
	owner = call("update-admin-profile", "--no-dns=false").Server.AdminProfile
	if owner.NoDNS || owner.ProfileName != "Владелец" || owner.VkHashes == "" {
		t.Fatal("partial update changed untouched fields")
	}
	if len(loaded.Passwords) != 1 || loaded.Passwords[loaded.MainPassword] != nil {
		t.Fatal("owner became a client")
	}
	raw, err := json.Marshal(corpus.State)
	if err != nil {
		t.Fatal(err)
	}
	args := []string{"import-client-state", "--password", corpus.State.Password, "--operation-id", "windows-fixture", "--state", base64.RawURLEncoding.EncodeToString(raw)}
	call(args...)
	call(args...) // explicit same operation is idempotent on the server
	state := call("export-client-state", "--password", corpus.State.Password).ClientState
	delete(state.TrafficImports, "windows-fixture")
	if !reflect.DeepEqual(state, &corpus.State) {
		t.Fatal("client state changed during transfer")
	}
	if loaded.Passwords[corpus.State.Password].DeviceID != "" || len(loaded.Devices) != 0 {
		t.Fatal("history created a live device binding")
	}
	args[4] = "different-operation"
	if _, err := executeAdminCommand(config, loaded, args, nil, false); err == nil {
		t.Fatal("nonempty target accepted a second import")
	}
	args[2] = loaded.MainPassword
	if _, err := executeAdminCommand(config, loaded, args, nil, false); err == nil {
		t.Fatal("owner accepted as client")
	}
}

// The same synthetic request corpus is produced by the Windows command builder.
// This exercises the real server parser/operations using only a temporary DB.
func TestWindowsAdminContract(t *testing.T) {
	var corpus struct {
		Version      int    `json:"version"`
		MainPassword string `json:"main_password"`
		Steps        []struct {
			Kind     string   `json:"kind"`
			Value    string   `json:"value"`
			Password string   `json:"password"`
			Args     []string `json:"args"`
			Count    int      `json:"count"`
		} `json:"steps"`
	}
	data, err := os.ReadFile("windows/contracts/admin-v1.json")
	if err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(data, &corpus); err != nil {
		t.Fatal(err)
	}
	if corpus.Version != 1 || len(corpus.Steps) < 15 {
		t.Fatal("invalid admin corpus")
	}
	configDir := t.TempDir()
	loaded := &Database{MainPassword: corpus.MainPassword, DefaultPorts: "56000,56001,9000", MaxPasswords: 10,
		Passwords: make(map[string]*PasswordEntry), Devices: make(map[string]*ClientDevice)}
	for _, step := range corpus.Steps {
		t.Run(step.Kind, func(t *testing.T) {
			payload, err := json.Marshal(adminRequest{MainPassword: corpus.MainPassword, Args: step.Args})
			if err != nil {
				t.Fatal(err)
			}
			request, err := readAdminRequest(bytes.NewReader(payload))
			if err != nil {
				t.Fatal(err)
			}
			if request.MainPassword != loaded.MainPassword {
				t.Fatal("owner credential mismatch")
			}
			response, err := executeAdminCommand(configDir, loaded, request.Args, nil, false)
			if err != nil || !response.OK {
				t.Fatalf("operation failed: %v", err)
			}
			if len(loaded.Passwords) != step.Count {
				t.Fatal("unexpected client count")
			}
			if _, ownerAsClient := loaded.Passwords[loaded.MainPassword]; ownerAsClient {
				t.Fatal("owner became a client")
			}
			if step.Kind == "list" && len(response.Passwords) != step.Count {
				t.Fatal("list count mismatch")
			}
			if step.Kind == "backup-status" && response.BackupStatus == nil {
				t.Fatal("backup status missing")
			}
			if response.Password != nil {
				expected := step.Password
				if step.Kind == "set-password" {
					expected = step.Value
				}
				if response.Password.Password != expected {
					t.Fatal("client identity mismatch")
				}
				switch step.Kind {
				case "set-label":
					if response.Password.Label != step.Value {
						t.Fatal("label mismatch")
					}
				case "set-hash":
					if response.Password.VkHash != step.Value {
						t.Fatal("hash mismatch")
					}
				case "set-ports":
					if response.Password.Ports != step.Value {
						t.Fatal("ports mismatch")
					}
				case "set-expiry":
					if response.Password.ExpiresAt == 0 {
						t.Fatal("expiry missing")
					}
				case "deactivate":
					if response.Password.Status != "deactivated" {
						t.Fatal("activation mismatch")
					}
				case "activate":
					if response.Password.Status != "active" {
						t.Fatal("activation mismatch")
					}
				}
			}
		})
		if t.Failed() {
			break
		}
	}
}

func TestWindowsMaintenanceContract(t *testing.T) {
	var corpus struct {
		Steps []struct {
			Args []string `json:"args"`
		} `json:"maintenance_steps"`
	}
	data, err := os.ReadFile("windows/contracts/admin-v1.json")
	if err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(data, &corpus); err != nil {
		t.Fatal(err)
	}
	if len(corpus.Steps) != 10 {
		t.Fatal("missing maintenance corpus")
	}
	configDir, loaded := backupTestConfig(t)
	loaded.DNS = "8.8.8.8"
	loaded.MaxPasswords = 10
	loaded.DefaultPorts = "56000,56001,9000"
	loaded.AdminDownBytes = 100
	loaded.AdminUpBytes = 50
	// The server deliberately refuses to delete the last valid recovery copy.
	if _, err := createServerBackup(configDir, loaded, "manual"); err != nil {
		t.Fatal(err)
	}
	var backupID string
	for _, step := range corpus.Steps {
		t.Run(step.Args[0], func(t *testing.T) {
			args := append([]string(nil), step.Args...)
			for i, arg := range args {
				if arg == "20261006T120000Z-012345abcdef" {
					args[i] = backupID
				}
			}
			payload, err := json.Marshal(adminRequest{MainPassword: loaded.MainPassword, Args: args})
			if err != nil {
				t.Fatal(err)
			}
			request, err := readAdminRequest(bytes.NewReader(payload))
			if err != nil {
				t.Fatal(err)
			}
			response, err := executeAdminCommand(configDir, loaded, request.Args, nil, false)
			if err != nil || !response.OK {
				t.Fatalf("maintenance failed: %v", err)
			}
			switch args[0] {
			case "update-settings":
				persisted, err := loadDatabaseFile(filepath.Join(configDir, "passwords.json"))
				if err != nil {
					t.Fatal(err)
				}
				if persisted.DNS != "1.1.1.1,8.8.8.8" || persisted.MaxPasswords != 25 || persisted.DefaultPorts != "57000,57001,9001" || persisted.PublicIP != "vpn.example.org" {
					t.Fatal("settings not persisted")
				}
			case "backup-configure":
				if response.BackupStatus == nil || response.BackupStatus.Policy.Enabled || response.BackupStatus.Policy.IntervalHours != 12 || response.BackupStatus.Policy.RetentionCount != 3 {
					t.Fatal("backup policy mismatch")
				}
			case "backup-create":
				if response.Backup == nil || !response.Backup.Valid {
					t.Fatal("backup not created")
				}
				backupID = response.Backup.ID
			case "backup-verify":
				if response.Backup == nil || response.Backup.ID != backupID || !response.Backup.Valid {
					t.Fatal("backup verification failed")
				}
			case "backup-export":
				if response.BackupDocument == nil || response.BackupDocument.ID != backupID || len(response.BackupDocument.Files) != 3 {
					t.Fatal("backup export mismatch")
				}
			case "backup-delete":
				if response.BackupStatus == nil || response.BackupStatus.ValidCount != 1 {
					t.Fatal("backup not deleted")
				}
			case "reset-traffic":
				if loaded.AdminDownBytes != 0 || loaded.AdminUpBytes != 0 {
					t.Fatal("traffic not reset")
				}
			}
		})
		if t.Failed() {
			break
		}
	}
}
