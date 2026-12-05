package main

import (
	"errors"
	"testing"

	"golang.zx2c4.com/wireguard/tun"
)

type trafficTestTun struct{ tun.Device }

func (*trafficTestTun) Read(_ [][]byte, sizes []int, _ int) (int, error) {
	sizes[0], sizes[1] = 100, 200
	return 2, errors.New("partial read")
}
func (*trafficTestTun) Write(_ [][]byte, _ int) (int, error) { return 1, errors.New("partial write") }

func TestTrafficTunCountsOnlySuccessfulPacketsAndExcludesBufferHeadroom(t *testing.T) {
	stats := NewStats()
	tunnel := &trafficCountingTun{Device: &trafficTestTun{}, stats: stats}
	if n, err := tunnel.Read(nil, make([]int, 2), 16); n != 2 || err == nil {
		t.Fatal("read semantics changed")
	}
	if n, err := tunnel.Write([][]byte{make([]byte, 116), make([]byte, 216)}, 16); n != 1 || err == nil {
		t.Fatal("write semantics changed")
	}
	if stats.TrafficUp.Load() != 300 || stats.TrafficDown.Load() != 100 {
		t.Fatal("wrong direction or partial write counted")
	}
	if stats.TotalBytesUp.Load() != 0 || stats.TotalBytesDown.Load() != 0 {
		t.Fatal("transport accounting changed")
	}
}

func TestTrafficEventAcceptsOnlyCanonicalBoundedNumericCounters(t *testing.T) {
	valid := "TRAFFIC_COUNTERS_V1|1|1000|1024|0"
	if !validTrafficCounters(valid) || safeRuntimeEvent(valid) != valid {
		t.Fatal("valid sample lost")
	}
	for _, invalid := range []string{
		"TRAFFIC_COUNTERS_V1|0|1000|0|0", "TRAFFIC_COUNTERS_V1|1|0|0|0",
		"TRAFFIC_COUNTERS_V1|1|1000|01|0", "TRAFFIC_COUNTERS_V1|1|1000|-1|0",
		"TRAFFIC_COUNTERS_V1|1|1000|9223372036854775808|0", valid + "|private-fixture",
		valid + "\nPrivateKey=fixture",
	} {
		if validTrafficCounters(invalid) || safeRuntimeEvent(invalid) != "" {
			t.Fatal("invalid sample accepted")
		}
	}
}
