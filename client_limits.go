package main

import (
	"bytes"
	"errors"
	"flag"
	"io"
	"log"
	"strconv"
	"strings"
	"sync/atomic"
	"time"
)

const maxClientQuotaBytes int64 = 1_000_000_000_000_000
const maxClientCounterBytes int64 = 1<<61 - 1
const maxClientRateKbps int64 = 10_000_000
const quotaReservationBytes int64 = 1024 * 1024

// ClientLimits is management-only data. Never include it in connection documents,
// GETCONF, transport policy frames or a client-facing error. The separate
// opt-in traffic status exposes only availability, never this management data.
type ClientLimits struct {
	Version               int                `json:"version,omitempty"`
	QuotaMode             string             `json:"quota_mode,omitempty"`
	DownloadQuotaBytes    int64              `json:"download_quota_bytes,omitempty"`
	UploadQuotaBytes      int64              `json:"upload_quota_bytes,omitempty"`
	DownloadUsedBytes     int64              `json:"download_used_bytes,omitempty"`
	UploadUsedBytes       int64              `json:"upload_used_bytes,omitempty"`
	DownloadReservedBytes int64              `json:"download_reserved_bytes,omitempty"`
	UploadReservedBytes   int64              `json:"upload_reserved_bytes,omitempty"`
	QuotaHeld             bool               `json:"quota_held,omitempty"`
	QuotaBytes            int64              `json:"quota_bytes"`
	DownloadKbps          int64              `json:"download_kbps"`
	UploadKbps            int64              `json:"upload_kbps"`
	UsedBytes             int64              `json:"used_bytes"`
	ReservedBytes         int64              `json:"reserved_bytes,omitempty"`
	Revision              int64              `json:"revision"`
	Events                []ClientLimitEvent `json:"events,omitempty"`
}

type ClientLimitEvent struct {
	At    int64  `json:"at"`
	Level string `json:"level"`
	Code  string `json:"code"`
}

func (l ClientLimits) validate() error {
	if (l.QuotaMode != "" && l.QuotaMode != "total" && l.QuotaMode != "split") ||
		l.DownloadQuotaBytes < 0 || l.DownloadQuotaBytes > maxClientQuotaBytes || l.UploadQuotaBytes < 0 || l.UploadQuotaBytes > maxClientQuotaBytes ||
		l.DownloadUsedBytes < 0 || l.UploadUsedBytes < 0 || l.DownloadUsedBytes > l.UsedBytes || l.UploadUsedBytes > l.UsedBytes-l.DownloadUsedBytes ||
		l.DownloadReservedBytes < 0 || l.UploadReservedBytes < 0 || l.DownloadReservedBytes > l.ReservedBytes || l.UploadReservedBytes > l.ReservedBytes-l.DownloadReservedBytes {
		return errors.New("недопустимый режим или направленные счётчики квоты")
	}
	if l.QuotaBytes < 0 || l.QuotaBytes > maxClientQuotaBytes || l.UsedBytes < 0 || l.ReservedBytes < 0 ||
		l.UsedBytes > maxClientCounterBytes || l.ReservedBytes > maxClientCounterBytes || l.Revision < 0 ||
		l.DownloadKbps < 0 || l.DownloadKbps > maxClientRateKbps || l.UploadKbps < 0 || l.UploadKbps > maxClientRateKbps || len(l.Events) > 50 {
		return errors.New("недопустимые параметры квоты или скорости клиента")
	}
	for _, event := range l.Events {
		if event.At < 0 || len(event.Code) > 64 || (event.Level != "info" && event.Level != "warning" && event.Level != "error") {
			return errors.New("недопустимая запись журнала ограничений")
		}
	}
	return nil
}

func (l ClientLimits) split() bool { return l.QuotaMode == "split" }
func (l ClientLimits) quotaEnabled() bool {
	return l.QuotaHeld || (!l.split() && l.QuotaBytes > 0) || (l.split() && (l.DownloadQuotaBytes > 0 || l.UploadQuotaBytes > 0))
}

// Old records contain an exact total but no direction. Charge that unknown
// remainder to either directional cap; never guess a direction or grant it again.
func (l ClientLimits) unattributed() int64 {
	return l.UsedBytes - l.DownloadUsedBytes - l.UploadUsedBytes
}
func (l ClientLimits) directional(download bool) (int64, int64) {
	if !l.split() {
		return l.QuotaBytes, l.UsedBytes
	}
	if download {
		return l.DownloadQuotaBytes, l.DownloadUsedBytes + l.unattributed()
	}
	return l.UploadQuotaBytes, l.UploadUsedBytes + l.unattributed()
}
func (l ClientLimits) exhaustedDirection(download bool) bool {
	cap, used := l.directional(download)
	return cap > 0 && used >= cap
}
func (l ClientLimits) exhausted() bool {
	return l.exhaustedDirection(true) || l.exhaustedDirection(false)
}
func (l ClientLimits) trafficStatus() string {
	if l.QuotaHeld {
		return "paused"
	}
	down, up := l.exhaustedDirection(true), l.exhaustedDirection(false)
	if down && up {
		if l.split() {
			return "quota_both_exhausted"
		}
		return "quota_exhausted"
	}
	if down {
		return "quota_download_exhausted"
	}
	if up {
		return "quota_upload_exhausted"
	}
	return "available"
}
func (l *ClientLimits) checkpoint() {
	l.ReservedBytes = l.UsedBytes
	l.DownloadReservedBytes = l.DownloadUsedBytes
	l.UploadReservedBytes = l.UploadUsedBytes
}

func (l *ClientLimits) recordCreation() {
	if l.quotaEnabled() || l.DownloadKbps > 0 || l.UploadKbps > 0 {
		l.event("limits_updated", "info")
	}
}

// Called under dbMutex by periodic/final statistics persistence. All forwarded
// packets already have their usage charged, so unused reservations can be
// released atomically with the exact checkpoint. Never use for a reservation.
func saveTrafficCheckpoint() error {
	for _, entry := range db.Passwords {
		if entry != nil {
			entry.Limits.checkpoint()
		}
	}
	return saveDB()
}

func (l *ClientLimits) event(code, level string) {
	l.Events = append(append([]ClientLimitEvent(nil), l.Events...), ClientLimitEvent{At: time.Now().Unix(), Level: level, Code: code})
	if len(l.Events) > 50 {
		l.Events = l.Events[len(l.Events)-50:]
	}
}

// Reserve before forwarding, so a crash cannot restore already granted quota.
// Uncheckpointed reservations are conservatively charged on startup: at most
// 1 MiB total, or 1 MiB per direction in split mode.
// Neither a statistics reset nor disabling/enabling limits clears this counter.
func recoverClientQuotas(loaded *Database) error {
	for _, entry := range loaded.Passwords {
		if entry == nil {
			continue
		}
		if err := entry.Limits.validate(); err != nil {
			return err
		}
		if entry.Limits.ReservedBytes > entry.Limits.UsedBytes {
			entry.Limits.UsedBytes = entry.Limits.ReservedBytes
			entry.Limits.DownloadUsedBytes = max(entry.Limits.DownloadUsedBytes, entry.Limits.DownloadReservedBytes)
			entry.Limits.UploadUsedBytes = max(entry.Limits.UploadUsedBytes, entry.Limits.UploadReservedBytes)
			entry.Limits.event("quota_recovered", "warning")
		}
	}
	return nil
}

var errAccessUnavailable = errors.New("connection unavailable")

// Control messages remain usable for profile recovery and management. The
// untrusted client cannot send VPN data through these bounded, validated RPCs.
func isQuotaDataPacket(packet []byte) bool {
	return (len(packet) >= 4 && packet[0] >= 1 && packet[0] <= 4 && packet[1] == 0 && packet[2] == 0 && packet[3] == 0) ||
		bytes.HasPrefix(packet, []byte(updateAPKChunkResponsePrefix))
}

// Compatibility helper for callers/tests that account upload.
func (r *accessRuntime) consumeQuota(size int) error { return r.consumeDirectionalQuota(size, false) }
func (r *accessRuntime) consumeDirectionalQuota(size int, download bool) error {
	if r == nil || size <= 0 || r.identity.isMain || !r.quotaEnabled.Load() {
		return nil
	}
	if time.Now().UnixNano() < r.limitStorageRetry.Load() {
		return errAccessUnavailable
	}
	dbMutex.Lock()
	defer dbMutex.Unlock()
	entry := db.Passwords[r.identity.password]
	if entry == nil || entry.IsDeactivated || isPasswordExpired(entry) {
		return errAccessUnavailable
	}
	l := &entry.Limits
	if l.QuotaHeld {
		return errAccessUnavailable
	}
	if !l.quotaEnabled() {
		return nil
	}
	cap, spent := l.directional(download)
	n := int64(size)
	denied := cap > 0 && n > cap-spent
	if denied {
		n = max(int64(0), cap-spent)
	}
	if n == 0 {
		return errAccessUnavailable
	}
	if n > maxClientCounterBytes-l.UsedBytes {
		return errAccessUnavailable
	}
	old := *l
	l.UsedBytes += n
	if download {
		l.DownloadUsedBytes += n
	} else {
		l.UploadUsedBytes += n
	}
	// Reserve each direction before granting bytes, including an uncapped
	// direction in split mode. Total remains the exact sum plus legacy usage.
	needSave := l.UsedBytes > l.ReservedBytes || (l.split() && ((download && l.DownloadUsedBytes > l.DownloadReservedBytes) || (!download && l.UploadUsedBytes > l.UploadReservedBytes)))
	if needSave {
		reserve := max(quotaReservationBytes, n)
		if cap > 0 {
			reserve = min(reserve, max(int64(0), cap-spent))
		}
		if !l.split() {
			l.DownloadReservedBytes = l.DownloadUsedBytes
			l.UploadReservedBytes = l.UploadUsedBytes
			l.ReservedBytes = min(l.QuotaBytes, old.UsedBytes+reserve)
		} else {
			if download {
				l.DownloadReservedBytes = max(l.DownloadReservedBytes, old.DownloadUsedBytes+reserve)
			} else {
				l.UploadReservedBytes = max(l.UploadReservedBytes, old.UploadUsedBytes+reserve)
			}
			l.ReservedBytes = max(l.ReservedBytes, l.unattributed()+max(l.DownloadReservedBytes, l.DownloadUsedBytes)+max(l.UploadReservedBytes, l.UploadUsedBytes))
		}
		if l.ReservedBytes > maxClientCounterBytes {
			*l = old
			return errAccessUnavailable
		}
		if err := saveDB(); err != nil {
			*l = old
			r.noteLimitStorageFailure()
			return errAccessUnavailable
		}
		if r.limitStorageFailed.Swap(false) {
			l.event("quota_storage_recovered", "info")
		}
	}
	atomic.StoreInt32(&dbTrafficDirty, 1)
	code := ""
	if cap > 0 && spent < cap && spent+n >= cap {
		code = "quota_exhausted"
	} else if cap > 0 && spent < cap-cap/10 && spent+n >= cap-cap/10 {
		code = "quota_near_limit"
	}
	if code != "" {
		if l.split() {
			if download {
				code = "download_" + code
			} else {
				code = "upload_" + code
			}
		}
		level := "info"
		if strings.HasSuffix(code, "exhausted") {
			level = "warning"
		}
		l.event(code, level)
		log.Printf("[LIMITS] %s %s client=%s", level, code, maskPassword(r.identity.password))
	}
	if denied {
		return errAccessUnavailable
	}
	return nil
}

func (r *accessRuntime) noteLimitStorageFailure() {
	r.limitStorageRetry.Store(time.Now().Add(time.Second).UnixNano())
	if !r.limitStorageFailed.Swap(true) {
		log.Printf("[LIMITS] error quota_storage_failed client=%s", maskPassword(r.identity.password))
		if entry := db.Passwords[r.identity.password]; entry != nil {
			entry.Limits.event("quota_storage_failed", "error")
		}
	}
}

// Called with dbMutex held; registry never acquires dbMutex while locked.
func syncClientLimitsLocked(password string, entry *PasswordEntry) {
	accessRuntimes.mu.Lock()
	defer accessRuntimes.mu.Unlock()
	for _, r := range accessRuntimes.items {
		if r.identity.isMain || r.identity.password != password {
			continue
		}
		l := ClientLimits{}
		if entry != nil {
			l = entry.Limits
		}
		global := accessRuntimes.clientMbps * 1_000_000 / 8
		rate := func(kbps int64) float64 {
			local := float64(kbps) * 1000 / 8
			if global > 0 && (local == 0 || global < local) {
				return global
			}
			return local
		}
		r.download.setRate(rate(l.DownloadKbps))
		r.upload.setRate(rate(l.UploadKbps))
		r.quotaEnabled.Store(l.quotaEnabled())

	}
}

func prepareAccessLimits(r *accessRuntime) {
	if r == nil || r.identity.isMain {
		return
	}
	dbMutex.Lock()
	syncClientLimitsLocked(r.identity.password, db.Passwords[r.identity.password])
	dbMutex.Unlock()
}

func (b *tokenBucket) setRate(rate float64) {
	if b == nil {
		return
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.rate == rate {
		return
	}
	b.refill(time.Now())
	b.rate = rate
	b.enabled.Store(rate > 0)
	b.burst = max(64*1024, min(2*1024*1024, rate/4))
	b.tokens = min(b.tokens, b.burst)
}

func adminSetClientLimits(configDir string, loaded *Database, args []string) (adminResponse, error) {
	fs := flag.NewFlagSet("set-client-limits", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	password := fs.String("password", "", "пароль клиента")
	mode := fs.String("quota-mode", "", "total или split")
	dq := fs.Int64("download-quota-bytes", -1, "квота скачивания")
	uq := fs.Int64("upload-quota-bytes", -1, "квота отдачи")
	du := fs.Int64("download-used-bytes", -1, "расход скачивания при переносе")
	uu := fs.Int64("upload-used-bytes", -1, "расход отдачи при переносе")
	quota := fs.Int64("quota-bytes", -1, "общая квота, 0 = без ограничений")
	down := fs.Int64("download-kbps", -1, "скорость скачивания, 0 = без ограничений")
	up := fs.Int64("upload-kbps", -1, "скорость отдачи, 0 = без ограничений")
	expected := fs.Int64("expected-revision", -1, "редакция ограничений")
	held := fs.String("quota-hold", "", "приостановить расход на время переноса: true/false")
	used := fs.Int64("quota-used-bytes", -1, "восстановить расход при переносе")
	reset := fs.Bool("reset-quota", false, "начать новый отсчёт квоты")
	if err := fs.Parse(args); err != nil {
		return adminResponse{}, err
	}
	if fs.NArg() != 0 || *expected < -1 {
		return adminResponse{}, errors.New("некорректные параметры изменения ограничений")
	}
	entry, err := requireAdminPassword(loaded, *password)
	if err != nil {
		return adminResponse{}, err
	}
	previous := entry.Limits
	if *expected >= 0 && previous.Revision != *expected {
		return adminResponse{}, newAdminCommandError("state_conflict", "Ограничения уже изменены. Откройте карточку заново.")
	}
	updated := previous
	if *mode != "" {
		updated.QuotaMode = *mode
	}
	if *dq >= 0 {
		updated.DownloadQuotaBytes = *dq
	}
	if *uq >= 0 {
		updated.UploadQuotaBytes = *uq
	}
	if *du >= 0 {
		updated.DownloadUsedBytes = *du
	}
	if *uu >= 0 {
		updated.UploadUsedBytes = *uu
	}
	if *dq < -1 || *uq < -1 || *du < -1 || *uu < -1 {
		return adminResponse{}, errors.New("некорректные направленные значения")
	}
	if *held != "" {
		if *held != "true" && *held != "false" {
			return adminResponse{}, errors.New("quota-hold должен быть true или false")
		}
		updated.QuotaHeld = *held == "true"
	}
	if *used < -1 || (*used >= 0 && *reset) {
		return adminResponse{}, errors.New("некорректный расход квоты")
	}
	if *used >= 0 {
		updated.UsedBytes = *used
		updated.ReservedBytes = *used
	}
	if *quota < -1 || *down < -1 || *up < -1 {
		return adminResponse{}, errors.New("значения не могут быть отрицательными")
	}
	if *quota >= 0 {
		updated.QuotaBytes = *quota
		if ((!updated.split() && updated.QuotaBytes == 0) || (updated.split() && updated.DownloadQuotaBytes == 0 && updated.UploadQuotaBytes == 0)) && *held == "" {
			updated.QuotaHeld = false
		}
	}
	if *down >= 0 {
		updated.DownloadKbps = *down
	}
	if *up >= 0 {
		updated.UploadKbps = *up
	}
	if (*quota >= 0 || *dq >= 0 || *uq >= 0 || *mode != "") && *held == "" && ((!updated.split() && updated.QuotaBytes == 0) || (updated.split() && updated.DownloadQuotaBytes == 0 && updated.UploadQuotaBytes == 0)) {
		updated.QuotaHeld = false
	}
	if *reset {
		if *held == "" {
			updated.QuotaHeld = false
		}
		updated.UsedBytes = 0
		updated.DownloadUsedBytes = 0
		updated.UploadUsedBytes = 0
	}
	updated.checkpoint()
	if err := updated.validate(); err != nil {
		return adminResponse{}, err
	}
	if updated.QuotaMode != previous.QuotaMode || updated.DownloadQuotaBytes != previous.DownloadQuotaBytes || updated.UploadQuotaBytes != previous.UploadQuotaBytes || updated.DownloadUsedBytes != previous.DownloadUsedBytes || updated.UploadUsedBytes != previous.UploadUsedBytes || updated.QuotaBytes != previous.QuotaBytes || updated.DownloadKbps != previous.DownloadKbps || updated.UploadKbps != previous.UploadKbps || *reset || updated.QuotaHeld != previous.QuotaHeld || updated.UsedBytes != previous.UsedBytes {
		updated.Revision++
		updated.event("limits_updated", "info")
		if updated.QuotaHeld != previous.QuotaHeld {
			if updated.QuotaHeld {
				updated.event("quota_held", "info")
			} else {
				updated.event("quota_resumed", "info")
			}
		}
		if *reset {
			updated.event("quota_reset", "info")
		}
		if updated.exhausted() && !previous.exhausted() {
			updated.event("quota_exhausted", "warning")
		}
		if !updated.exhausted() && previous.exhausted() {
			updated.event("quota_available", "info")
		}
		updated.checkpoint()
		entry.Limits = updated
		if err := saveAdminDB(configDir, loaded); err != nil {
			entry.Limits = previous
			return adminResponse{}, err
		}
		if loaded == db {
			syncClientLimitsLocked(*password, entry)
		}
		log.Printf("[LIMITS] info limits_updated client=%s", maskPassword(*password))
	}
	return adminResponse{OK: true, Message: "Ограничения клиента сохранены", Password: ptrAdminPasswordInfo(buildAdminPasswordInfo(loaded, *password, entry))}, nil
}

// Keep dependencies explicit for integrations which use the same flag contract.
func clientLimitsCreateFlags(fs *flag.FlagSet) (*int64, *int64, *int64) {
	return fs.Int64("quota-bytes", 0, "квота трафика в байтах"), fs.Int64("download-kbps", 0, "скачивание в кбит/с"), fs.Int64("upload-kbps", 0, "отдача в кбит/с")
}

const trafficStatusCapability = "# WDTT_TRAFFIC_STATUS=1\n"
const trafficStatusPrefix = "WDTT_TRAFFIC_STATUS1|"

// This opt-in control reply describes only this authenticated access. Quota
// amounts, usage, speed limits and administrative events never leave the server.
func clientTrafficStatusResponse(r *accessRuntime, request string) (string, bool) {
	if r == nil || !strings.HasPrefix(request, trafficStatusPrefix) {
		return "", false
	}
	sequence := strings.TrimPrefix(request, trafficStatusPrefix)
	n, err := strconv.ParseUint(sequence, 10, 63)
	if err != nil || n == 0 || strconv.FormatUint(n, 10) != sequence {
		return "", false
	}
	dbMutex.Lock()
	defer dbMutex.Unlock()
	state := "available"
	if !r.identity.isMain {
		entry := db.Passwords[r.identity.password]
		if entry == nil || entry.IsDeactivated || isPasswordExpired(entry) {
			return "", false
		}
		state = entry.Limits.trafficStatus()
	}
	return trafficStatusPrefix + sequence + "|" + state, true
}

// Version 2 state must never be imported by a server that would discard direction.
func clientStateVersion(l ClientLimits) int {
	if l.split() || l.DownloadQuotaBytes != 0 || l.UploadQuotaBytes != 0 || l.DownloadUsedBytes != 0 || l.UploadUsedBytes != 0 {
		return 2
	}
	return 1
}

func adminClientLimits(l ClientLimits) ClientLimits { l.Version = 2; return l }
