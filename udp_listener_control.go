// SPDX-FileCopyrightText: 2026 The WDTT Plus contributors
// SPDX-License-Identifier: MIT

package main

import (
	"fmt"
	"net"
	"net/netip"
	"runtime"
	"strconv"

	"golang.org/x/net/ipv4"
	"golang.org/x/net/ipv6"
)

// A wildcard UDP socket must reply from the address that received the packet.
// Otherwise a second VPS address can receive valid WRAP packets while TURN
// drops replies sent from the primary address for which it has no permission.
func enableOpportunisticUDPDestination(conn *net.UDPConn, network string) (int, error) {
	if runtime.GOOS != "linux" {
		return 0, nil
	}
	local := conn.LocalAddr().(*net.UDPAddr)
	if network != "udp6" {
		if err := ipv4.NewPacketConn(conn).SetControlMessage(ipv4.FlagDst|ipv4.FlagInterface, true); err != nil {
			return 0, fmt.Errorf("udp: enable IPv4 destination address: %w", err)
		}
	}
	if local.IP.To4() == nil {
		if err := ipv6.NewPacketConn(conn).SetControlMessage(ipv6.FlagDst|ipv6.FlagInterface, true); err != nil {
			return 0, fmt.Errorf("udp: enable IPv6 destination address: %w", err)
		}
	}
	return len(ipv4.NewControlMessage(ipv4.FlagDst|ipv4.FlagInterface)) +
		len(ipv6.NewControlMessage(ipv6.FlagDst|ipv6.FlagInterface)), nil
}

func opportunisticUDPLocalDestination(control []byte, bound *net.UDPAddr, required bool) (netip.Addr, bool) {
	if !required {
		local, _ := netip.AddrFromSlice(bound.IP)
		local = local.Unmap()
		if local.Is6() && bound.Zone != "" {
			local = local.WithZone(bound.Zone)
		}
		return local, true
	}
	var buffer4 [4]byte
	cm4 := ipv4.ControlMessage{Dst: buffer4[:]}
	if err := cm4.Parse(control); err != nil {
		return netip.Addr{}, false
	}
	local := netip.AddrFrom4(buffer4)
	if !local.IsUnspecified() {
		return local, !local.IsMulticast()
	}
	var buffer6 [16]byte
	cm6 := ipv6.ControlMessage{Dst: buffer6[:]}
	if err := cm6.Parse(control); err != nil {
		return netip.Addr{}, false
	}
	local = netip.AddrFrom16(buffer6).Unmap()
	if local.IsUnspecified() || local.IsMulticast() {
		return netip.Addr{}, false
	}
	if local.IsLinkLocalUnicast() && cm6.IfIndex > 0 {
		local = local.WithZone(strconv.Itoa(cm6.IfIndex))
	}
	return local, true
}

func opportunisticUDPReplyControl(local netip.Addr) []byte {
	if local.Is4() {
		return (&ipv4.ControlMessage{Src: local.AsSlice()}).Marshal()
	}
	index, _ := strconv.Atoi(local.Zone())
	return (&ipv6.ControlMessage{Src: local.AsSlice(), IfIndex: index}).Marshal()
}
