package main

import (
	"net/netip"

	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

// Only an active on-link route matching the interface's assigned prefix can
// create an implicit LAN exception. A gateway/default/static Internet route
// alone is not evidence of a local network. Read before creating our Wintun.
func nativeHostLocalRoutes() ([]hostLocalRoute, error) {
	adapters, err := winipcfg.GetAdaptersAddresses(windows.AF_INET, winipcfg.GAAFlagDefault)
	if err != nil {
		return nil, err
	}
	routes, err := winipcfg.GetIPForwardTable2(windows.AF_INET)
	if err != nil {
		return nil, err
	}
	onlink := make(map[winipcfg.LUID]map[netip.Prefix]bool)
	for _, route := range routes {
		if route.NextHop.Addr() != netip.IPv4Unspecified() || route.Loopback || route.ValidLifetime == 0 {
			continue
		}
		if onlink[route.InterfaceLUID] == nil {
			onlink[route.InterfaceLUID] = make(map[netip.Prefix]bool)
		}
		onlink[route.InterfaceLUID][route.DestinationPrefix.Prefix().Masked()] = true
	}
	var result []hostLocalRoute
	for _, adapter := range adapters {
		if adapter.OperStatus != winipcfg.IfOperStatusUp || adapter.IfType == winipcfg.IfTypeSoftwareLoopback || adapter.LUID == 0 {
			continue
		}
		id, err := windows.GUIDFromString(adapter.AdapterName())
		if err != nil || id == systemVPNAdapterGUID {
			continue
		}
		for address := adapter.FirstUnicastAddress; address != nil; address = address.Next {
			ip, ok := netip.AddrFromSlice(address.Address.IP())
			if !ok || !ip.Is4() || address.OnLinkPrefixLength > 32 || address.DadState != windows.IpDadStatePreferred {
				continue
			}
			prefix := netip.PrefixFrom(ip, int(address.OnLinkPrefixLength)).Masked()
			if onlink[adapter.LUID][prefix] {
				result = append(result, hostLocalRoute{uint64(adapter.LUID), ip, prefix})
			}
		}
	}
	return result, nil
}
