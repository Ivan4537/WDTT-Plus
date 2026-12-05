package main

import "golang.zx2c4.com/wireguard/tun"

func countPlatformTraffic(device tun.Device, counters []*Stats) tun.Device {
	if len(counters) == 0 || counters[0] == nil {
		return device
	}
	return &trafficCountingTun{Device: device, stats: counters[0]}
}
