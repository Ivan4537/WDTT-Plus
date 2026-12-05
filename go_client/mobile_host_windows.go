package main

import (
	"context"
	"errors"
	"net"
	"net/netip"
	"strings"
	"syscall"
	"time"

	"github.com/tailscale/wf"
	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

func addMobileHostRoutes(luid winipcfg.LUID, prefixes []netip.Prefix) (func(), error) {
	var added []netip.Prefix
	remove := func() {
		for _, prefix := range added {
			_ = luid.DeleteRoute(prefix, netip.IPv4Unspecified())
		}
	}
	for _, prefix := range prefixes {
		if err := luid.AddRoute(prefix, netip.IPv4Unspecified(), 0); err != nil {
			remove()
			return nil, err
		}
		added = append(added, prefix)
	}
	return remove, nil
}

func mobileRouteSelected(index uint32, ip netip.Addr) bool {
	var selected uint32
	return ip.Is4() && windows.GetBestInterfaceEx(&windows.SockaddrInet4{Addr: ip.As4()}, &selected) == nil && selected == index
}

func mobileHostRoutesSelected(index uint32, dns []netip.Addr) bool {
	// Query both halves independently from DNS. An explicit DNS host route
	// can work even when Windows still sends general traffic elsewhere.
	if !mobileRouteSelected(index, netip.AddrFrom4([4]byte{9, 9, 9, 9})) ||
		!mobileRouteSelected(index, netip.AddrFrom4([4]byte{208, 200, 1, 1})) {
		return false
	}
	for _, ip := range dns {
		if !mobileRouteSelected(index, ip) {
			return false
		}
	}
	return true
}

// Match only the installed transport running with the WDTT service SID, on
// the interface already selected for its outer sockets. A soft permit here
// stops our own block in this sublayer and leaves other firewalls authoritative.
func mobileHostTransportMatch(executable string, index uint32) ([]*wf.Match, error) {
	luid, err := winipcfg.LUIDFromIndex(index)
	if err != nil {
		return nil, err
	}
	app, err := wf.AppID(executable)
	if err != nil {
		return nil, err
	}
	sid, _, _, err := windows.LookupSID("", `NT SERVICE\Tarvis.Service`)
	if err != nil {
		return nil, err
	}
	dacl, err := windows.ACLFromEntries([]windows.EXPLICIT_ACCESS{{
		AccessPermissions: 1, // FWP_ACTRL_MATCH_FILTER
		AccessMode:        windows.GRANT_ACCESS,
		Trustee: windows.TRUSTEE{
			TrusteeForm:  windows.TRUSTEE_IS_SID,
			TrusteeType:  windows.TRUSTEE_IS_GROUP,
			TrusteeValue: windows.TrusteeValueFromSID(sid),
		},
	}}, nil)
	if err != nil {
		return nil, err
	}
	sd, err := windows.NewSecurityDescriptor()
	if err != nil {
		return nil, err
	}
	if err = sd.SetDACL(dacl, true, false); err != nil {
		return nil, err
	}
	return []*wf.Match{
		{Field: wf.FieldALEAppID, Op: wf.MatchTypeEqual, Value: app},
		{Field: wf.FieldALEUserID, Op: wf.MatchTypeEqual, Value: sd},
		{Field: wf.FieldIPLocalInterface, Op: wf.MatchTypeEqual, Value: uint64(luid)},
	}, nil
}

func waitForMobileHostRoutes(ctx context.Context, luid winipcfg.LUID, index uint32, dns []netip.Addr, expected []netip.Prefix, full bool) error {
	ctx, cancel := context.WithTimeout(ctx, 3*time.Second)
	defer cancel()
	tick := time.NewTicker(150 * time.Millisecond)
	defer tick.Stop()
	for ctx.Err() == nil {
		if full {
			if mobileHostRoutesSelected(index, dns) {
				return nil
			}
		} else if mobileSelectedRoutesPresent(luid, index, dns, expected) {
			return nil
		}
		select {
		case <-ctx.Done():
		case <-tick.C:
		}
	}
	return ctx.Err()
}

func mobileSelectedRoutesPresent(luid winipcfg.LUID, index uint32, dns []netip.Addr, expected []netip.Prefix) bool {
	routes, err := winipcfg.GetIPForwardTable2(windows.AF_INET)
	if err != nil {
		return false
	}
	installed := make(map[netip.Prefix]bool)
	for _, route := range routes {
		if route.InterfaceLUID == luid && route.Metric == 0 && route.NextHop.Addr() == netip.IPv4Unspecified() {
			installed[route.DestinationPrefix.Prefix()] = true
		}
	}
	for _, prefix := range expected {
		if !installed[prefix] {
			return false
		}
	}
	for _, address := range dns {
		if !mobileRouteSelected(index, address) {
			return false
		}
	}
	return true
}

// Test the configured resolver through the actual WireGuard data path. Both source
// and interface are fixed; a successful probe on the physical NIC would be misleading.
func verifyMobileDNS(ctx context.Context, index uint32, source netip.Addr, servers []netip.Addr, requireHostRoute bool) error {
	option, err := underlayIPv4Option(index)
	if err != nil || !source.Is4() || len(servers) == 0 {
		return errors.New("missing tunnel DNS binding")
	}
	control := func(_, _ string, raw syscall.RawConn) error {
		var optErr error
		if err := raw.Control(func(fd uintptr) {
			optErr = windows.SetsockoptInt(windows.Handle(fd), windows.IPPROTO_IP, ipUnicastIF, int(option))
		}); err != nil {
			return err
		}
		return optErr
	}
	ctx, cancel := context.WithTimeout(ctx, 18*time.Second)
	defer cancel()
	ready := make(chan struct{}, 1)
	for _, server := range servers {
		if !server.Is4() {
			return errors.New("non-IPv4 tunnel DNS server")
		}
		go func(server netip.Addr) {
			resolver := &net.Resolver{PreferGo: true, Dial: func(c context.Context, network, _ string) (net.Conn, error) {
				d := net.Dialer{Control: control}
				if strings.HasPrefix(network, "tcp") {
					d.LocalAddr = &net.TCPAddr{IP: net.IP(source.AsSlice())}
					network = "tcp4"
				} else {
					d.LocalAddr = &net.UDPAddr{IP: net.IP(source.AsSlice())}
					network = "udp4"
				}
				return d.DialContext(c, network, netip.AddrPortFrom(server, 53).String())
			}}
			for ctx.Err() == nil {
				attempt, finish := context.WithTimeout(ctx, 3*time.Second)
				var answers []*net.NS
				var err error
				if !requireHostRoute || mobileRouteSelected(index, server) {
					answers, err = resolver.LookupNS(attempt, ".")
				}
				finish()
				if err == nil && len(answers) != 0 {
					select {
					case ready <- struct{}{}:
					default:
					}
					return
				}
				select {
				case <-ctx.Done():
					return
				case <-time.After(350 * time.Millisecond):
				}
			}
		}(server)
	}
	select {
	case <-ready:
		return ctx.Err()
	case <-ctx.Done():
		return ctx.Err()
	}
}
