package main

import (
	"os"
	"path/filepath"
)

type serverManagementPaths struct{ lock, appTransaction, manualTransaction string }

var productionServerManagementPaths = serverManagementPaths{
	"/run/lock/wdtt-plus-update.lock",
	"/var/tmp/wdtt-plus-update-backup",
	"/var/lib/wdtt-server-installer/transaction",
}

func adminCommandReadOnly(args []string) bool {
	if len(args) == 0 {
		return false
	}
	switch args[0] {
	case "list", "presence", "details", "export-client-state", "backup-status", "backup-list", "backup-verify", "backup-export", "safe-inspect":
		return true
	}
	return false
}

func guardServerManagement(paths serverManagementPaths) (func(), error) {
	unlock, err := lockServerManagementFile(paths.lock)
	if err != nil {
		return nil, newAdminCommandError("operation_in_progress", "Другая операция сервера выполняется или файл блокировки небезопасен. Обновите состояние; данные не изменены.")
	}
	for _, path := range []string{paths.appTransaction, paths.manualTransaction} {
		// A leftover journal, including committed or corrupt state, requires
		// explicit recovery by the deployment client before another write.
		if _, err := os.Lstat(path); !os.IsNotExist(err) {
			unlock()
			return nil, newAdminCommandError("operation_in_progress", "На сервере осталось незавершённое обновление или восстановление. Завершите его в установщике или в приложении, затем обновите состояние. Данные не изменены.")
		}
	}
	return unlock, nil
}

func guardAdminCommand(configDir string, args []string) (func(), error) {
	if adminCommandReadOnly(args) || filepath.Clean(configDir) != "/etc/wdtt" {
		// The three managed installers share only this canonical config path.
		// Custom server instances do not share its service or deploy journal.
		return func() {}, nil
	}
	return guardServerManagement(productionServerManagementPaths)
}

// Hold this for the daemon lifetime and for an offline write. It covers the
// startup/shutdown interval in which admin.sock is not available yet.
func lockDatabaseWriter(configDir string) (func(), error) {
	if err := ensurePrivateDatabaseDirectory(configDir); err != nil {
		return nil, err
	}
	unlock, err := lockServerManagementFile(filepath.Join(configDir, ".database.lock"))
	if err != nil {
		return nil, newAdminCommandError("server_running", "База уже используется сервером или другой командой. Offline-запись и второй экземпляр сервера запрещены; данные не изменены.")
	}
	return unlock, nil
}
