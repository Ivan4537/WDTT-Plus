//go:build !windows

package main

import "golang.zx2c4.com/wireguard/tun"

// Android's existing transport and accounting remain unchanged.
func countPlatformTraffic(device tun.Device, _ []*Stats) tun.Device { return device }
