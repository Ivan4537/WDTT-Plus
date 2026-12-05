package main

import (
	"context"
	"fmt"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"time"
)

var runtimeServerVersionLine = regexp.MustCompile(`^# WDTT_SERVER_VERSION=([1-9][0-9]{0,3})$`)
var runtimeTelemetryLine = regexp.MustCompile(`^RUNTIME_STATUS_V1\|([1-9][0-9]{0,18})\|([1-9][0-9]{0,18})\|([1-9][0-9]{0,2})\|([0-9]{1,3})\|([0-9]{1,3})\|(unknown|conflict|[1-9][0-9]{0,3})$`)
var runtimePathsLine = regexp.MustCompile(`^RUNTIME_PATHS_V1\|([1-9][0-9]{0,18})\|([1-9][0-9]{0,18})(\|(0|[1-9][0-9]{0,2})){7}$`)
var trafficCountersLine = regexp.MustCompile(`^TRAFFIC_COUNTERS_V1\|[1-9][0-9]{0,18}\|[1-9][0-9]{0,18}(\|(0|[1-9][0-9]{0,18})){2}$`)

func validTrafficCounters(line string) bool {
	if !trafficCountersLine.MatchString(line) {
		return false
	}
	for _, value := range strings.Split(line, "|")[1:] {
		if _, err := strconv.ParseInt(value, 10, 64); err != nil {
			return false
		}
	}
	return true
}

// Only numeric evidence survives parsing; raw GETCONF contains private keys.
func serverVersionFromConfig(config string) int {
	if len(config) > 4096 {
		return 0
	}
	value, count := 0, 0
	for _, line := range strings.Split(config, "\n") {
		line = strings.TrimSpace(line)
		if !strings.HasPrefix(line, "# WDTT_SERVER_VERSION") {
			continue
		}
		count++
		match := runtimeServerVersionLine.FindStringSubmatch(line)
		if match == nil {
			return 0
		}
		value, _ = strconv.Atoi(match[1])
	}
	if count != 1 {
		return 0
	}
	return value
}

type runtimeServerVersion struct {
	mu       sync.Mutex
	version  int
	unknown  bool
	conflict bool
}

func (s *runtimeServerVersion) observe(config string) {
	version := serverVersionFromConfig(config)
	s.mu.Lock()
	defer s.mu.Unlock()
	if version == 0 {
		s.unknown = true
	} else if s.version == 0 {
		s.version = version
	} else if s.version != version {
		s.conflict = true
	}
}

func (s *runtimeServerVersion) snapshot() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.conflict {
		return "conflict"
	}
	if s.version == 0 || s.unknown {
		return "unknown"
	}
	return strconv.Itoa(s.version)
}

func (d *Dispatcher) runtimeTelemetry(sequence uint64, sampledAt int64, requested int) string {
	registered, eligible := 0, 0
	workers := d.workers.Load()
	generation, sleeping := d.wakeGeneration.Load(), d.deviceSleeping.Load()
	if workers != nil {
		for _, worker := range *workers {
			if worker == nil {
				continue
			}
			registered++
			if !sleeping && !d.stalledUserTraffic.Load() && workerEligibleForWakeGeneration(worker, generation, false) &&
				(worker.uplink == nil || !worker.uplink.muted.Load()) {
				eligible++
			}
		}
	}
	return fmt.Sprintf("RUNTIME_STATUS_V1|%d|%d|%d|%d|%d|%s", sequence, sampledAt, requested, registered, eligible, d.serverVersion.snapshot())
}

func runRuntimeTelemetry(ctx context.Context, d *Dispatcher, requested int, interval time.Duration, emit func(string)) {
	ticker := time.NewTicker(interval)
	defer ticker.Stop()
	var sequence uint64
	started := time.Now()
	emitCounters := func() {
		if d.stats != nil {
			elapsed := time.Since(started).Milliseconds()
			if elapsed < 1 {
				elapsed = 1
			}
			emit(fmt.Sprintf("TRAFFIC_COUNTERS_V1|%d|%d|%d|%d", sequence, elapsed, d.stats.TrafficDown.Load(), d.stats.TrafficUp.Load()))
		}
	}
	defer func() { sequence++; emitCounters() }()
	for {
		select {
		case <-ctx.Done():
			return
		case tick := <-ticker.C:
			sequence++
			emit(d.runtimeTelemetry(sequence, tick.Unix(), requested))
			emit(d.runtimePaths(sequence, tick.Unix()))
			emitCounters()
		}
	}
}

func validRuntimeTelemetry(line string) bool {
	parts := runtimeTelemetryLine.FindStringSubmatch(line)
	if parts == nil {
		return false
	}
	sequence, err := strconv.ParseUint(parts[1], 10, 63)
	sampledAt, timeErr := strconv.ParseInt(parts[2], 10, 64)
	requested, _ := strconv.Atoi(parts[3])
	registered, _ := strconv.Atoi(parts[4])
	eligible, _ := strconv.Atoi(parts[5])
	return err == nil && timeErr == nil && sampledAt > 0 && sequence > 0 && requested >= workersPerGroup && requested <= maxClientWorkers && requested%workersPerGroup == 0 &&
		registered <= requested && eligible <= registered &&
		strconv.Itoa(registered) == parts[4] && strconv.Itoa(eligible) == parts[5]
}

// Windows consumes an aggregate of live authenticated workers. A TRY event is
// discovery for a reserve channel, not proof that an existing path disappeared.
func (d *Dispatcher) runtimePaths(sequence uint64, sampledAt int64) string {
	kinds := [7]int{}
	workers := d.workers.Load()
	generation, sleeping := d.wakeGeneration.Load(), d.deviceSleeping.Load()
	if workers != nil && !sleeping {
		for _, worker := range *workers {
			if worker == nil || !workerEligibleForWakeGeneration(worker, generation, false) {
				continue
			}
			index := 6
			switch worker.pathKind {
			case "udp":
				index = 0
			case "tcp":
				index = 1
			case "tls":
				index = 2
			case "tls-front":
				index = 3
			case "h2":
				index = 4
			case "h3":
				index = 5
			}
			kinds[index]++
		}
	}
	return fmt.Sprintf("RUNTIME_PATHS_V1|%d|%d|%d|%d|%d|%d|%d|%d|%d", sequence, sampledAt,
		kinds[0], kinds[1], kinds[2], kinds[3], kinds[4], kinds[5], kinds[6])
}

func validRuntimePaths(line string) bool {
	if !runtimePathsLine.MatchString(line) {
		return false
	}
	parts := strings.Split(line, "|")
	sequence, err := strconv.ParseUint(parts[1], 10, 63)
	sampledAt, timeErr := strconv.ParseInt(parts[2], 10, 64)
	total := 0
	for _, part := range parts[3:] {
		count, _ := strconv.Atoi(part)
		total += count
	}
	return err == nil && timeErr == nil && sequence > 0 && sampledAt > 0 && total <= maxClientWorkers
}
