package main

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestInstallationProbeSeparatesConfigInstallerAndInterface(t *testing.T) {
	for _, tc := range []struct {
		name, trace                   string
		config, installer, iface, any bool
	}{
		{"clean", "", false, false, false, false},
		{"empty-installer", "var/lib/wdtt-server-installer", false, false, false, false},
		{"interface-only", "sys/class/net/wdtt0", false, false, true, true},
		{"empty-config", "etc/wdtt", true, false, false, false},
		{"empty-outbound", "etc/wdtt/outbound", true, false, false, false},
		{"unknown-empty-directory", "etc/wdtt/operator", true, false, false, true},
		{"nested-empty-directory", "etc/wdtt/outbound/operator", true, false, false, true},
		{"installer-state", "var/lib/wdtt-server-installer/ownership", false, true, false, true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			root := t.TempDir()
			if tc.trace != "" {
				p := filepath.Join(root, tc.trace)
				if strings.HasSuffix(p, "ownership") {
					if err := os.MkdirAll(filepath.Dir(p), 0700); err != nil {
						t.Fatal(err)
					}
					if err := os.WriteFile(p, []byte("synthetic-marker"), 0600); err != nil {
						t.Fatal(err)
					}
				} else if err := os.MkdirAll(p, 0700); err != nil {
					t.Fatal(err)
				}
			}
			output := deploySafeExistingInstallAt(context.Background(), filepath.Join(root, "etc/wdtt"), root)
			for key, expected := range map[string]bool{"CONFIG_DIR": tc.config, "INSTALLER_STATE": tc.installer, "INTERFACE": tc.iface, "WDTT_INSTALL_TRACE": tc.any} {
				want := key + "=" + deploySafeFlag(expected)
				if !strings.Contains("\n"+output+"\n", "\n"+want+"\n") {
					t.Fatalf("missing %s: %s", want, output)
				}
			}
			if !strings.Contains(output, "WDTT_UPDATE_BACKUP_STATUS=none") {
				t.Fatal(output)
			}
		})
	}
}

func TestInstallationProbeNeverIgnoresConfigFilesOrLinks(t *testing.T) {
	for _, name := range []string{"passwords.json", "wg-keys.dat", "operator.conf", ".hidden", "outbound/operator.conf", "outbound/.hidden", "outbound"} {
		for _, link := range []bool{false, true} {
			t.Run(fmt.Sprintf("%s/link=%t", name, link), func(t *testing.T) {
				root := t.TempDir()
				config := filepath.Join(root, "etc/wdtt")
				p := filepath.Join(config, name)
				if err := os.MkdirAll(filepath.Dir(p), 0700); err != nil {
					t.Fatal(err)
				}
				var err error
				if link {
					err = os.Symlink("missing", p)
				} else {
					err = os.WriteFile(p, []byte("synthetic-data"), 0600)
				}
				if err != nil {
					t.Fatal(err)
				}
				output := deploySafeExistingInstallAt(context.Background(), config, root)
				if !strings.Contains(output, "WDTT_INSTALL_TRACE=1") {
					t.Fatal(output)
				}
				if link {
					if target, err := os.Readlink(p); err != nil || target != "missing" {
						t.Fatal("link changed", target, err)
					}
				} else if data, err := os.ReadFile(p); err != nil || string(data) != "synthetic-data" {
					t.Fatal("data changed", string(data), err)
				}
			})
		}
	}
}

func TestInstallationProbeDoesNotTrustWritableEmptyDirectories(t *testing.T) {
	for _, name := range []string{"etc/wdtt", "etc/wdtt/outbound"} {
		t.Run(name, func(t *testing.T) {
			root := t.TempDir()
			p := filepath.Join(root, name)
			if err := os.MkdirAll(p, 0700); err != nil {
				t.Fatal(err)
			}
			if err := os.Chmod(p, 0777); err != nil {
				t.Fatal(err)
			}
			output := deploySafeExistingInstallAt(context.Background(), filepath.Join(root, "etc/wdtt"), root)
			if !strings.Contains(output, "WDTT_INSTALL_TRACE=1") {
				t.Fatal(output)
			}
			st, err := os.Lstat(p)
			if err != nil || st.Mode().Perm() != 0777 {
				t.Fatal("permissions changed", err)
			}
		})
	}
}

func TestInstallationProbeSymlinkIsATraceAndBackupNeverGuessedSafe(t *testing.T) {
	root := t.TempDir()
	for _, dir := range []string{"etc", "var/tmp"} {
		if err := os.MkdirAll(filepath.Join(root, dir), 0700); err != nil {
			t.Fatal(err)
		}
	}
	if err := os.Symlink("missing", filepath.Join(root, "etc/wdtt")); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(filepath.Join(root, "var/tmp/wdtt-plus-update-backup"), 0700); err != nil {
		t.Fatal(err)
	}
	output := deploySafeExistingInstallAt(context.Background(), filepath.Join(root, "etc/wdtt"), root)
	for _, want := range []string{"CONFIG_DIR=1", "WDTT_INSTALL_TRACE=1", "WDTT_ANDROID_DEPLOY_MANAGED=0", "WDTT_UPDATE_BACKUP_STATUS=unknown"} {
		if !strings.Contains(output, want) {
			t.Fatal(output)
		}
	}
}

func TestInstallationProbeRecognizesACompleteMarkedInstallation(t *testing.T) {
	root := t.TempDir()
	files := map[string]string{
		"etc/systemd/system/wdtt.service": "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\nExecStart=/usr/local/bin/wdtt-server -config-dir /etc/wdtt\n",
		"usr/local/bin/wdtt-server":       "synthetic-binary", "etc/wdtt/passwords.json": "synthetic-db", "etc/wdtt/wg-keys.dat": "synthetic-key",
	}
	for name, data := range files {
		p := filepath.Join(root, name)
		if err := os.MkdirAll(filepath.Dir(p), 0700); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte(data), 0700); err != nil {
			t.Fatal(err)
		}
	}
	output := deploySafeExistingInstallAt(context.Background(), filepath.Join(root, "etc/wdtt"), root)
	if !strings.Contains(output, "WDTT_ANDROID_DEPLOY_MANAGED=1") {
		t.Fatal(output)
	}
	if err := os.Remove(filepath.Join(root, "etc/wdtt/wg-keys.dat")); err != nil {
		t.Fatal(err)
	}
	output = deploySafeExistingInstallAt(context.Background(), filepath.Join(root, "etc/wdtt"), root)
	if !strings.Contains(output, "WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE=1") || !strings.Contains(output, "WDTT_ANDROID_DEPLOY_MANAGED=0") {
		t.Fatal(output)
	}
}
