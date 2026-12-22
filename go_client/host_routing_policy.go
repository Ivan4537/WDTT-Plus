package main

import (
	"errors"
	"net/netip"

	"go4.org/netipx"
)

// A local exception belongs to an assigned source address AND its native
// interface, not to an arbitrary RFC1918/public destination on every uplink.
type hostLocalRoute struct {
	Interface uint64
	Source    netip.Addr
	Network   netip.Prefix
}

type hostRoutePlan struct {
	Routes    []netip.Prefix
	Protected []netip.Prefix
	Local     []hostLocalRoute
}

// Keep native LAN routes ahead of our decomposed include/exclude routes, with
// or without application routing. The address policy, not the relay's /0,
// defines what must be blocked outside Wintun. Explicit include lists retain
// their meaning even when they name a directly connected subnet.
func planHostRoutes(prefixes []netip.Prefix, dns []netip.Addr, applications, localBypass bool, local []hostLocalRoute) (hostRoutePlan, error) {
	plan := hostRoutePlan{Protected: prefixes}
	var routes netipx.IPSetBuilder
	if applications {
		routes.AddPrefix(netip.MustParsePrefix("0.0.0.0/0"))
	} else {
		for _, prefix := range prefixes {
			routes.AddPrefix(prefix)
		}
	}
	if localBypass {
		seen := make(map[hostLocalRoute]bool)
		for _, route := range local {
			if route.Interface == 0 || !route.Source.Is4() || !route.Source.IsGlobalUnicast() && !route.Source.IsLinkLocalUnicast() ||
				!route.Network.IsValid() || !route.Network.Addr().Is4() || route.Network.Bits() < 8 ||
				!route.Network.Contains(route.Source) || seen[route] {
				continue
			}
			seen[route] = true
			routes.RemovePrefix(route.Network)
			var allowed netipx.IPSetBuilder
			allowed.AddPrefix(route.Network)
			// The tunnel's DNS IP stays protected for all protocols, even when
			// the resolver happens to sit in an otherwise local subnet.
			for _, address := range dns {
				allowed.Remove(address)
			}
			set, err := allowed.IPSet()
			if err != nil {
				return hostRoutePlan{}, err
			}
			for _, prefix := range set.Prefixes() {
				plan.Local = append(plan.Local, hostLocalRoute{route.Interface, route.Source, prefix})
			}
		}
	}
	for _, address := range dns {
		routes.Add(address)
	}
	set, err := routes.IPSet()
	if err != nil {
		return hostRoutePlan{}, err
	}
	plan.Routes = set.Prefixes()
	if applications && !localBypass {
		// The relay's default route loses to a native on-link subnet. Keep
		// explicit address selections (and DNS) ahead of that subnet, so
		// Windows reaches the relay before it chooses VPN or direct by app.
		var selected netipx.IPSetBuilder
		for _, prefix := range prefixes {
			selected.AddPrefix(prefix)
		}
		for _, address := range dns {
			selected.Add(address)
		}
		var connected netipx.IPSetBuilder
		for _, route := range local {
			if route.Interface != 0 && route.Source.Is4() && route.Source.IsGlobalUnicast() &&
				route.Network.IsValid() && route.Network.Addr().Is4() && route.Network.Bits() >= 8 &&
				route.Network.Contains(route.Source) {
				connected.AddPrefix(route.Network)
			}
		}
		connectedSet, err := connected.IPSet()
		if err != nil {
			return hostRoutePlan{}, err
		}
		selected.Intersect(connectedSet)
		selectedSet, err := selected.IPSet()
		if err != nil {
			return hostRoutePlan{}, err
		}
		// Do not merge these back into /0: their prefix lengths determine
		// route priority against the physical interface.
		plan.Routes = append(plan.Routes, selectedSet.Prefixes()...)
	}
	if len(plan.Routes) > 4096 || len(plan.Local) > 4096 {
		return hostRoutePlan{}, errors.New("too many local routing rules")
	}
	return plan, nil
}
