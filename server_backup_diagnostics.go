package main

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// A support check must never call ensureServerBackupLayout: it creates/chmods
// directories. Read only bounded metadata; don't decode credential-bearing snapshots.
func diagnosticBackupParentsSafe(path string) bool {
	for parent := filepath.Dir(path); ; parent = filepath.Dir(parent) {
		info, err := os.Lstat(parent)
		if err != nil || !info.IsDir() || info.Mode()&os.ModeSymlink != 0 {
			return false
		}
		if parent == filepath.Dir(parent) {
			return true
		}
	}
}

func diagnosticBackupErrorCode(value string) string {
	text := strings.ToLower(value)
	switch {
	case text == "":
		return "нет"
	case strings.Contains(text, "permission denied"), strings.Contains(text, "нет прав"):
		return "недостаточно прав"
	case strings.Contains(text, "no space left"), strings.Contains(text, "места"):
		return "нет места"
	case strings.Contains(text, "timeout"), strings.Contains(text, "deadline"):
		return "тайм-аут"
	default:
		return "ошибка зафиксирована (произвольный текст скрыт)"
	}
}

func diagnosticBackupTime(value int64) string {
	if value <= 0 || value > 253402300799 {
		return "не зафиксировано"
	}
	return time.Unix(value, 0).UTC().Format(time.RFC3339)
}

func serverBackupDiagnosticLine(configDir string) string {
	unavailable := func() string {
		return deploySafeDiagLine("INFO", "Пользовательские резервные копии", "сведения недоступны",
			"Метаданные отсутствуют, повреждены или имеют небезопасный тип. Диагностика не создаёт каталоги и не меняет права.", "")
	}
	policy := defaultServerBackupPolicy()
	policyPath := filepath.Join(configDir, serverBackupPolicyFile)
	if !diagnosticBackupParentsSafe(policyPath) {
		return unavailable()
	}
	data, _, err := readBoundedRegularFile(policyPath, 64<<10)
	if err == nil {
		if decodeSingleJSONDocument(data, &policy) != nil {
			return unavailable()
		}
		policy, err = normalizeServerBackupPolicy(policy)
		if err != nil {
			return unavailable()
		}
	} else if !os.IsNotExist(err) {
		return unavailable()
	}
	root := serverBackupRoot(configDir)
	statePath := filepath.Join(root, serverBackupStateFile)
	var state serverBackupRuntimeState
	if info, err := os.Lstat(root); os.IsNotExist(err) {
		return deploySafeDiagLine("INFO", "Пользовательские резервные копии", "каталог копий отсутствует",
			fmt.Sprintf("Резервирование включено=%t; интервал=%d ч; хранить=%d. Копии и время последнего успеха не подтверждены.", policy.Enabled, policy.IntervalHours, policy.RetentionCount), "")
	} else if err != nil || !info.IsDir() || info.Mode()&os.ModeSymlink != 0 {
		return unavailable()
	}
	if !diagnosticBackupParentsSafe(statePath) {
		return unavailable()
	}
	data, _, err = readBoundedRegularFile(statePath, 64<<10)
	if err == nil {
		if decodeSingleJSONDocument(data, &state) != nil {
			return unavailable()
		}
	} else if !os.IsNotExist(err) {
		return unavailable()
	}
	if state.LastAttemptAt < 0 || state.LastAttemptAt > 253402300799 || state.LastSuccessAt < 0 || state.LastSuccessAt > 253402300799 {
		return unavailable()
	}
	snapshots := filepath.Join(root, serverBackupSnapshotDir)
	count, limited := 0, false
	info, err := os.Lstat(snapshots)
	if err == nil {
		if !info.IsDir() || info.Mode()&os.ModeSymlink != 0 {
			return unavailable()
		}
		directory, err := os.Open(snapshots)
		if err != nil {
			return unavailable()
		}
		entries, readErr := directory.ReadDir(101)
		directory.Close()
		if readErr != nil && readErr != io.EOF {
			return unavailable()
		}
		limited = len(entries) > 100
		for _, entry := range entries {
			id := strings.TrimSuffix(entry.Name(), ".wdtt-snapshot")
			if entry.Type().IsRegular() && strings.HasSuffix(entry.Name(), ".wdtt-snapshot") && serverBackupIDPattern.MatchString(id) {
				count++
			}
		}
	} else if !os.IsNotExist(err) {
		return unavailable()
	}
	next := "выключено"
	if policy.Enabled {
		next = diagnosticBackupTime(nextServerBackupRunAt(policy, state, time.Now().Unix()))
	}
	return deploySafeDiagLine("INFO", "Пользовательские резервные копии", "метаданные без проверки содержимого",
		fmt.Sprintf("Включено=%t; интервал=%d ч; хранить=%d; найдено файлов=%d; ограничение списка=%t. Последняя попытка=%s; успех=%s; следующая=%s; ошибка=%s. Исправность содержимого и число исправных копий не проверяются; полный запрос доступен в управлении копиями.",
			policy.Enabled, policy.IntervalHours, policy.RetentionCount, count, limited,
			diagnosticBackupTime(state.LastAttemptAt), diagnosticBackupTime(state.LastSuccessAt), next, diagnosticBackupErrorCode(state.LastError)), "")
}
