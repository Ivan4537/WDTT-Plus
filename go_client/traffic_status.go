package main

import (
	"fmt"
	"log"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

const trafficStatusPrefix = "WDTT_TRAFFIC_STATUS1|"
const trafficStatusPollInterval = 5 * time.Second

type trafficStatusTracker struct {
	mu            sync.Mutex
	nextPoll      time.Time
	requested     uint64
	accepted      uint64
	state         string
	blocked       atomic.Bool
	uploadBlocked atomic.Bool
}

func (s *trafficStatusTracker) blocksPacket(packet []byte) bool {
	// Recovery/management RPCs share the worker queue with WireGuard. Never
	// suspend them with VPN payloads: they are the path out of a blocked quota.
	return s.uploadBlocked.Load() && len(packet) >= 4 && packet[0] >= 1 && packet[0] <= 4 &&
		packet[1] == 0 && packet[2] == 0 && packet[3] == 0
}

func supportsTrafficStatus(config string) bool {
	count := 0
	for _, line := range strings.Split(config, "\n") {
		if strings.HasPrefix(strings.TrimSpace(line), "# WDTT_TRAFFIC_STATUS") {
			if strings.TrimSpace(line) != "# WDTT_TRAFFIC_STATUS=1" {
				return false
			}
			count++
		}
	}
	return count == 1
}

// One poll for the whole dispatcher, regardless of how many workers it has.
func (s *trafficStatusTracker) request(now time.Time) string {
	s.mu.Lock()
	defer s.mu.Unlock()
	if now.Before(s.nextPoll) {
		return ""
	}
	s.nextPoll = now.Add(trafficStatusPollInterval)
	s.requested++
	return fmt.Sprintf("%s%d", trafficStatusPrefix, s.requested)
}

func parseTrafficStatus(packet []byte) (uint64, string, bool) {
	if len(packet) > 80 || !strings.HasPrefix(string(packet), trafficStatusPrefix) {
		return 0, "", false
	}
	parts := strings.Split(strings.TrimPrefix(string(packet), trafficStatusPrefix), "|")
	if len(parts) != 2 {
		return 0, "", false
	}
	sequence, err := strconv.ParseUint(parts[0], 10, 63)
	if err != nil || sequence == 0 || strconv.FormatUint(sequence, 10) != parts[0] {
		return 0, "", false
	}
	switch parts[1] {
	case "available", "quota_exhausted", "quota_download_exhausted", "quota_upload_exhausted", "quota_both_exhausted", "paused":
		return sequence, parts[1], true
	}
	return 0, "", false
}

func (d *Dispatcher) handleTrafficStatus(packet []byte) bool {
	if !strings.HasPrefix(string(packet), trafficStatusPrefix) {
		return false
	}
	sequence, state, valid := parseTrafficStatus(packet)
	s := &d.trafficStatus
	s.mu.Lock()
	defer s.mu.Unlock()
	if !valid || sequence <= s.accepted || sequence > s.requested {
		return true
	}
	s.accepted = sequence
	if state != s.state {
		s.state = state
		s.blocked.Store(state != "available")
		s.uploadBlocked.Store(state == "quota_exhausted" || state == "quota_both_exhausted" || state == "quota_upload_exhausted" || state == "paused")
		d.resetUserTrafficHealth()
		log.Printf("TRAFFIC_STATUS_V1|%s", state)
	}
	return true
}
