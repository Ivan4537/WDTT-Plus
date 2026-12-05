package main

import "golang.zx2c4.com/wireguard/tun"

// Observe only IP packets on WireGuard's inner side. TURN framing, WireGuard
// handshakes/keepalives and application traffic bypassing this tunnel are excluded.
// Embedding preserves the underlying device's events, batching and lifecycle.
type trafficCountingTun struct {
	tun.Device
	stats *Stats
}

func (t *trafficCountingTun) Read(bufs [][]byte, sizes []int, offset int) (int, error) {
	n, err := t.Device.Read(bufs, sizes, offset)
	var bytes int64
	for i := 0; i < n; i++ {
		bytes += int64(sizes[i])
	}
	t.stats.TrafficUp.Add(bytes)
	return n, err
}

func (t *trafficCountingTun) Write(bufs [][]byte, offset int) (int, error) {
	n, err := t.Device.Write(bufs, offset)
	var bytes int64
	for i := 0; i < n; i++ {
		bytes += int64(len(bufs[i]) - offset)
	}
	t.stats.TrafficDown.Add(bytes)
	return n, err
}
