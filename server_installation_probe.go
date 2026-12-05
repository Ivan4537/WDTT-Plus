package main

import (
	"context"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"syscall"
)

// Same additive trace contract as Android's SSH probe. Symlinks are traces,
// never permission to manage an installation. Empty installer directories are
// not installation state, nor is the exact empty config/outbound layout left
// by historical status checks. Any unreadable input makes the inspection fail.
func deploySafeExistingInstallAt(ctx context.Context, configDir, root string) string {
	path := func(name string) string { return filepath.Join(root, name) }
	present := func(name string) (bool, error) {
		_, err := os.Lstat(name)
		if os.IsNotExist(err) {
			return false, nil
		}
		return err == nil, err
	}
	regular := func(name string, nonempty, executable bool) bool {
		st, err := os.Lstat(name)
		return err == nil && st.Mode().IsRegular() && (!nonempty || st.Size() > 0) && (!executable || st.Mode().Perm()&0111 != 0)
	}
	directory := func(name string) bool {
		st, err := os.Lstat(name)
		return err == nil && st.IsDir()
	}
	configDirectorySafe := func(name string) bool {
		st, err := os.Lstat(name)
		if err != nil || !st.IsDir() || st.Mode()&(os.ModeSetuid|os.ModeSetgid|os.ModeSticky) != 0 || st.Mode().Perm()&0022 != 0 {
			return false
		}
		stat, ok := st.Sys().(*syscall.Stat_t)
		return ok && stat.Uid == uint32(os.Geteuid())
	}
	read := func(name string) (string, error) {
		if !regular(name, false, false) {
			return "", nil
		}
		f, err := os.Open(name)
		if err != nil {
			return "", err
		}
		defer f.Close()
		data, err := io.ReadAll(io.LimitReader(f, 16385))
		if len(data) > 16384 {
			return "", fmt.Errorf("oversized installation marker")
		}
		return string(data), err
	}
	unit := path("etc/systemd/system/wdtt.service")
	binary := path("usr/local/bin/wdtt-server")
	installer := path("var/lib/wdtt-server-installer")
	ownership := filepath.Join(installer, "ownership")
	transaction := filepath.Join(installer, "transaction")
	passwords := filepath.Join(configDir, "passwords.json")
	keys := filepath.Join(configDir, "wg-keys.dat")
	preserved := filepath.Join(configDir, ".android-deploy-preserved")
	flags := make(map[string]bool)
	inputs := map[string]string{
		"SERVICE": unit, "BINARY": binary, "CONFIG_DIR": configDir,
		"ACCESS_DB": passwords, "WG_KEYS": keys,
		"INTERFACE":      path("sys/class/net/wdtt0"),
		"RUNTIME_SOCKET": path("run/wdtt/admin.sock"),
		"SYSCTL":         path("etc/sysctl.d/99-wdtt.conf"),
		"ownership":      ownership, "transaction": transaction,
	}
	for key, name := range inputs {
		value, err := present(name)
		if err != nil {
			return "error: не удалось проверить объекты установки"
		}
		flags[key] = value
	}
	for _, name := range []string{path("lib/systemd/system/wdtt.service"), path("run/systemd/system/wdtt.service")} {
		value, err := present(name)
		if err != nil {
			return "error: не удалось проверить службы"
		}
		flags["SERVICE_ALTERNATE"] = flags["SERVICE_ALTERNATE"] || value
	}
	if exists, err := present(installer); err != nil {
		return "error: не удалось проверить установщик"
	} else if exists {
		flags["INSTALLER_STATE"] = true
		if directory(installer) {
			f, err := os.Open(installer)
			if err != nil {
				return "error: не удалось прочитать каталог установщика"
			}
			_, err = f.ReadDir(1)
			f.Close()
			if err != nil && err != io.EOF {
				return "error: не удалось прочитать каталог установщика"
			}
			flags["INSTALLER_STATE"] = err != io.EOF
		}
	}
	unitText, err := read(unit)
	if err != nil {
		return "error: не удалось прочитать метку службы"
	}
	ownerText, err := read(ownership)
	if err != nil {
		return "error: не удалось прочитать владельца установки"
	}
	line := func(text, value string) bool {
		for _, item := range strings.Split(text, "\n") {
			if item == value {
				return true
			}
		}
		return false
	}
	flags["WDTT_STANDALONE_MANAGED"] = line(ownerText, "Managed by WDTT Plus standalone server installer") && line(unitText, "# Managed by WDTT Plus standalone server installer")
	androidMarker := line(unitText, "# Managed by WDTT Plus Android deploy") && line(unitText, "# WDTT deploy compatibility: 1")
	noManual := !flags["ownership"] && !flags["transaction"]
	shape := regular(unit, false, false) && regular(binary, false, true) && directory(configDir) &&
		regular(passwords, true, false) && regular(keys, true, false) &&
		regexp.MustCompile(`(?m)^ExecStart=/usr/local/bin/wdtt-server([\t ]|$)`).MatchString(unitText) &&
		regexp.MustCompile(`(^|[\t ])-config-dir[\t ]+/etc/wdtt([\t \r\n]|$)`).MatchString(unitText)
	flags["WDTT_ANDROID_DEPLOY_MANAGED"] = noManual && androidMarker && shape
	flags["WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE"] = noManual && shape &&
		!regexp.MustCompile(`(?m)^# WDTT deploy compatibility:`).MatchString(unitText) && strings.Contains(unitText, "wdtt0")
	preservedText, err := read(preserved)
	if err != nil {
		return "error: не удалось проверить сохранённые данные"
	}
	var onlyData, onlyDatabase bool
	configState := flags["CONFIG_DIR"]
	if directory(configDir) {
		entries, err := os.ReadDir(configDir)
		if err != nil {
			return "error: не удалось проверить каталог данных"
		}
		onlyData, onlyDatabase = true, true
		configState = !configDirectorySafe(configDir)
		for _, entry := range entries {
			if entry.Name() != "outbound" || !configDirectorySafe(filepath.Join(configDir, "outbound")) {
				configState = true
			} else {
				f, err := os.Open(filepath.Join(configDir, "outbound"))
				if err != nil {
					return "error: не удалось проверить каталог выхода"
				}
				_, err = f.ReadDir(1)
				f.Close()
				if err != nil && err != io.EOF {
					return "error: не удалось проверить каталог выхода"
				}
				configState = configState || err != io.EOF
			}
			if entry.Name() != "passwords.json" && entry.Name() != "wg-keys.dat" && entry.Name() != ".android-deploy-preserved" {
				onlyData = false
			}
			if entry.Name() != "passwords.json" {
				onlyDatabase = false
			}
		}
	}
	mode := func(name string, want os.FileMode) bool {
		st, err := os.Lstat(name)
		return err == nil && st.Mode().Perm() == want
	}
	preservedExists, err := present(preserved)
	if err != nil {
		return "error: не удалось проверить метку сохранённых данных"
	}
	if noManual && !flags["SERVICE"] && !flags["BINARY"] && directory(configDir) && regular(passwords, true, false) && regular(keys, true, false) {
		configInfo, _ := os.Lstat(configDir)
		passwordInfo, _ := os.Lstat(passwords)
		keyInfo, _ := os.Lstat(keys)
		flags["WDTT_ANDROID_DATA_PRESERVED"] = configInfo.Mode().Perm() == 0700 && passwordInfo.Mode().Perm() == 0600 && keyInfo.Mode().Perm() == 0600 &&
			(strings.TrimRight(preservedText, "\n") == "Preserved by WDTT Plus Android deploy" || (!preservedExists && onlyData))
	}
	flags["WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE"] = noManual && androidMarker && !flags["WDTT_ANDROID_DEPLOY_MANAGED"] &&
		(!flags["BINARY"] || regular(binary, false, false)) && (!flags["CONFIG_DIR"] || directory(configDir)) &&
		(!flags["ACCESS_DB"] || regular(passwords, false, false)) && (!flags["WG_KEYS"] || regular(keys, false, false))
	if noManual && !flags["SERVICE"] && !flags["BINARY"] && directory(configDir) && regular(passwords, true, false) &&
		!flags["WG_KEYS"] && onlyDatabase && mode(configDir, 0700) && mode(passwords, 0600) {
		flags["WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE"] = true
	}
	trace := configState
	for _, key := range []string{"SERVICE", "SERVICE_ALTERNATE", "BINARY", "ACCESS_DB", "WG_KEYS", "INSTALLER_STATE", "INTERFACE", "RUNTIME_SOCKET", "SYSCTL"} {
		trace = trace || flags[key]
	}
	flags["WDTT_INSTALL_TRACE"] = trace
	lines := []string{"WDTT_INSTALL_PROBE_VERSION=2"}
	for _, key := range []string{"SERVICE", "SERVICE_ALTERNATE", "BINARY", "CONFIG_DIR", "ACCESS_DB", "WG_KEYS", "INSTALLER_STATE", "INTERFACE", "RUNTIME_SOCKET", "SYSCTL", "WDTT_STANDALONE_MANAGED", "WDTT_ANDROID_DEPLOY_MANAGED", "WDTT_LEGACY_ANDROID_DEPLOY_CANDIDATE", "WDTT_ANDROID_DATA_PRESERVED", "WDTT_INCOMPLETE_ANDROID_DEPLOY_CANDIDATE", "WDTT_INSTALL_TRACE"} {
		lines = append(lines, key+"="+deploySafeFlag(flags[key]))
	}
	lines = append(lines, "ACTIVE="+deploySafeServiceState(ctx, "wdtt.service", false))
	backup, err := present(path("var/tmp/wdtt-plus-update-backup"))
	if err != nil {
		return "error: не удалось проверить страховочную копию"
	}
	if backup {
		// The full checksum/transaction audit is performed only by the direct
		// SSH deployment client. A relay inspection must not guess it is safe.
		lines = append(lines, "WDTT_UPDATE_BACKUP_STATUS=unknown", "WDTT_UPDATE_BACKUP_DIAGNOSTIC=ssh_verification_required")
	} else {
		lines = append(lines, "WDTT_UPDATE_BACKUP_STATUS=none")
	}
	return strings.Join(lines, "\n")
}
