package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestBackupDiagnosticDoesNotCreateOrChmodDirectories(t *testing.T) {
	parent := t.TempDir()
	config := filepath.Join(parent, "config")
	if err := os.Mkdir(config, 0755); err != nil {
		t.Fatal(err)
	}
	output := serverBackupDiagnosticLine(config)
	if !strings.Contains(output, "каталог копий отсутствует") {
		t.Fatal(output)
	}
	if _, err := os.Lstat(serverBackupRoot(config)); !os.IsNotExist(err) {
		t.Fatal("diagnostic created backup layout")
	}
	info, _ := os.Stat(config)
	if info.Mode().Perm() != 0755 {
		t.Fatal("diagnostic changed permissions")
	}
}

func TestBackupDiagnosticReportsOnlyMetadataAndDoesNotAssertFileIntegrity(t *testing.T) {
	parent := t.TempDir()
	config := filepath.Join(parent, "config")
	root := serverBackupRoot(config)
	if err := os.Mkdir(config, 0755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "snapshots"), 0755); err != nil {
		t.Fatal(err)
	}
	policy := []byte(`{"enabled":true,"interval_hours":24,"retention_count":14}`)
	state := []byte(`{"last_attempt_at":1700000000,"last_success_at":1699990000,"last_error":"password=fixture-secret private-key=fixture-key"}`)
	if err := os.WriteFile(filepath.Join(config, serverBackupPolicyFile), policy, 0600); err != nil {
		t.Fatal(err)
	}
	statePath := filepath.Join(root, serverBackupStateFile)
	if err := os.WriteFile(statePath, state, 0600); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "snapshots", "20261006T120000Z-123456abcdef.wdtt-snapshot"), []byte("deliberately invalid contents"), 0600); err != nil {
		t.Fatal(err)
	}
	output := serverBackupDiagnosticLine(config)
	if !strings.Contains(output, "найдено файлов=1") || !strings.Contains(output, "число исправных копий не проверяются") {
		t.Fatal(output)
	}
	if strings.Contains(output, "fixture-") || strings.Contains(output, "deliberately") {
		t.Fatal("metadata diagnostic leaked arbitrary content")
	}
	info, _ := os.Stat(root)
	if info.Mode().Perm() != 0755 {
		t.Fatal("diagnostic changed permissions")
	}
	unchanged, _ := os.ReadFile(statePath)
	if string(unchanged) != string(state) {
		t.Fatal("diagnostic changed state")
	}
}

func TestBackupDiagnosticRejectsMetadataSymlink(t *testing.T) {
	config := filepath.Join(t.TempDir(), "config")
	if err := os.Mkdir(config, 0700); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink("/missing", filepath.Join(config, serverBackupPolicyFile)); err != nil {
		t.Fatal(err)
	}
	if output := serverBackupDiagnosticLine(config); !strings.Contains(output, "сведения недоступны") {
		t.Fatal(output)
	}
}

func TestBackupDiagnosticRejectsInvalidStateTime(t *testing.T) {
	config := filepath.Join(t.TempDir(), "config")
	if err := os.Mkdir(config, 0700); err != nil {
		t.Fatal(err)
	}
	root := serverBackupRoot(config)
	if err := os.MkdirAll(root, 0700); err != nil {
		t.Fatal(err)
	}
	for _, state := range []string{`{"last_success_at":9223372036854775807}`, `{"last_attempt_at":-1}`} {
		if err := os.WriteFile(filepath.Join(root, serverBackupStateFile), []byte(state), 0600); err != nil {
			t.Fatal(err)
		}
		if output := serverBackupDiagnosticLine(config); !strings.Contains(output, "сведения недоступны") {
			t.Fatal(output)
		}
	}
}
