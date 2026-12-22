package main

import (
	"context"
	"net/netip"
	"testing"
)

func hostPrefixesContain(prefixes []netip.Prefix, address string) bool {
	ip := netip.MustParseAddr(address)
	for _, prefix := range prefixes {
		if prefix.Contains(ip) {
			return true
		}
	}
	return false
}

func TestHostRoutingKeepsNativeLANWithEitherApplicationPolicy(t *testing.T) {
	local := []hostLocalRoute{
		{22, netip.MustParseAddr("192.168.1.47"), netip.MustParsePrefix("192.168.1.0/24")},
		{23, netip.MustParseAddr("10.77.0.2"), netip.MustParsePrefix("10.77.0.0/24")},
		{17, netip.MustParseAddr("26.167.96.119"), netip.MustParsePrefix("26.0.0.0/8")},
	}
	for _, addressMode := range []string{"all", "exclude"} {
		for _, appMode := range []string{"all", "include", "exclude"} {
			t.Run(addressMode+"/"+appMode, func(t *testing.T) {
				routing := &systemRouting{Mode: addressMode, Applications: &applicationRouting{Mode: appMode}}
				if appMode != "all" {
					routing.Applications.Paths = []string{`C:\Programs\Chosen.exe`}
				}
				if addressMode == "exclude" {
					routing.Rules = []string{"192.168.0.0/16", "10.77.0.0/24"}
				}
				dns := []netip.Addr{netip.MustParseAddr("9.9.9.9")}
				prefixes, err := systemRoutePrefixes(context.Background(), routing, dns, nil)
				if err != nil {
					t.Fatal(err)
				}
				plan, err := planHostRoutes(prefixes, dns, appMode != "all", true, local)
				if err != nil {
					t.Fatal(err)
				}
				for i, target := range []string{"192.168.1.20", "10.77.0.10", "26.20.30.40"} {
					if hostPrefixesContain(plan.Routes, target) {
						t.Fatalf("native LAN %s captured by tunnel routes", target)
					}
					found := false
					for _, permit := range plan.Local {
						if permit.Network.Contains(netip.MustParseAddr(target)) {
							found = true
							if permit.Interface != local[i].Interface || permit.Source != local[i].Source {
								t.Fatal("LAN permit lost its interface/source binding")
							}
						}
					}
					if !found {
						t.Fatalf("native LAN %s still blocked outside the tunnel", target)
					}
				}
				for _, target := range []string{"8.8.8.8", "9.9.9.9", "203.0.113.1", "10.88.0.1"} {
					if !hostPrefixesContain(plan.Routes, target) || !hostPrefixesContain(plan.Protected, target) {
						t.Fatalf("VPN destination %s lost route or firewall protection", target)
					}
				}
				if hostPrefixesContain(plan.Protected, "192.168.1.20") != (addressMode == "all") {
					t.Fatal("relay default replaced the original address exclusions in the guard")
				}
			})
		}
	}
}

func TestHostRoutingProtectsDNSInsideLAN(t *testing.T) {
	dns := []netip.Addr{netip.MustParseAddr("192.168.1.1")}
	for _, apps := range []bool{false, true} {
		prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: "exclude", Rules: []string{"192.168.0.0/16"}}, dns, nil)
		if err != nil {
			t.Fatal(err)
		}
		plan, err := planHostRoutes(prefixes, dns, apps, true,
			[]hostLocalRoute{{22, netip.MustParseAddr("192.168.1.47"), netip.MustParsePrefix("192.168.1.0/24")}})
		if err != nil {
			t.Fatal(err)
		}
		if !hostPrefixesContain(plan.Routes, dns[0].String()) || !hostPrefixesContain(plan.Protected, dns[0].String()) {
			t.Fatal("local DNS lost protected tunnel route")
		}
		for _, permit := range plan.Local {
			if permit.Network.Contains(dns[0]) {
				t.Fatal("LAN exception bypasses protection for the VPN DNS IP")
			}
		}
		if hostPrefixesContain(plan.Routes, "192.168.1.20") {
			t.Fatal("DNS host route also captured unrelated LAN hosts")
		}
	}
}

func TestHostRoutingPreservesExcludedLANBehindAnotherGateway(t *testing.T) {
	// These subnets have more-specific native routes via another gateway/NIC,
	// not an assigned on-link address. They must not depend on implicit LAN permits.
	dns := []netip.Addr{netip.MustParseAddr("9.9.9.9")}
	prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: "exclude", Rules: []string{"192.168.0.0/16", "10.77.0.0/24"}}, dns, nil)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := planHostRoutes(prefixes, dns, true, true, nil)
	if err != nil {
		t.Fatal(err)
	}
	for _, target := range []string{"192.168.20.10", "10.77.0.10"} {
		if hostPrefixesContain(plan.Protected, target) {
			t.Fatalf("excluded routed LAN %s is blocked by the application relay's default", target)
		}
		for _, prefix := range plan.Routes {
			if prefix.Contains(netip.MustParseAddr(target)) && prefix.Bits() >= 16 {
				t.Fatalf("relay route overrides a native LAN route: %s", prefix)
			}
		}
	}
	if !hostPrefixesContain(plan.Protected, "8.8.8.8") || !hostPrefixesContain(plan.Protected, "9.9.9.9") {
		t.Fatal("preserving native exclusions removed Internet/DNS protection")
	}
}

func TestHostRoutingDoesNotInventLANOrBypassExplicitInclude(t *testing.T) {
	lan := hostLocalRoute{17, netip.MustParseAddr("26.167.96.119"), netip.MustParsePrefix("26.0.0.0/8")}
	for _, apps := range []bool{false, true} {
		plan, err := planHostRoutes([]netip.Prefix{netip.MustParsePrefix("26.0.0.0/8")}, nil, apps, false, []hostLocalRoute{lan})
		if err != nil || len(plan.Local) != 0 || !hostPrefixesContain(plan.Routes, "26.20.30.40") || !hostPrefixesContain(plan.Protected, "26.20.30.40") {
			t.Fatalf("explicit include list was bypassed: %v", err)
		}
	}
	plan, err := planHostRoutes([]netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}, nil, true, true, nil)
	if err != nil || len(plan.Local) != 0 || !hostPrefixesContain(plan.Routes, "26.20.30.40") || !hostPrefixesContain(plan.Routes, "192.168.1.20") {
		t.Fatalf("unattached destinations were treated as LAN: %v", err)
	}
}

func TestHostRoutingCannotPromoteDefaultOrInvalidLocalRoutes(t *testing.T) {
	plan, err := planHostRoutes([]netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}, nil, true, true, []hostLocalRoute{
		{17, netip.MustParseAddr("26.167.96.119"), netip.MustParsePrefix("0.0.0.0/0")},
		{17, netip.MustParseAddr("26.167.96.119"), netip.MustParsePrefix("0.0.0.0/1")},
		{0, netip.MustParseAddr("192.168.1.47"), netip.MustParsePrefix("192.168.1.0/24")},
		{22, netip.MustParseAddr("192.168.2.47"), netip.MustParsePrefix("192.168.1.0/24")},
		{1, netip.MustParseAddr("127.0.0.1"), netip.MustParsePrefix("127.0.0.0/8")},
		{17, netip.MustParseAddr("2001:db8::1"), netip.MustParsePrefix("2001:db8::/64")},
	})
	if err != nil || len(plan.Local) != 0 || len(plan.Routes) != 1 || plan.Routes[0].Bits() != 0 {
		t.Fatalf("invalid LAN route weakened the full tunnel: %+v %v", plan, err)
	}
}

func TestHostRoutingExplicitApplicationsReachRelayBeforeNativeSubnet(t *testing.T) {
	lan := hostLocalRoute{22, netip.MustParseAddr("192.168.1.47"), netip.MustParsePrefix("192.168.1.0/24")}
	for _, selected := range []string{"192.168.1.20/32", "192.168.1.0/24", "192.168.0.0/16"} {
		t.Run(selected, func(t *testing.T) {
			dns := netip.MustParseAddr("192.168.1.1")
			plan, err := planHostRoutes([]netip.Prefix{netip.MustParsePrefix(selected)}, []netip.Addr{dns}, true, false, []hostLocalRoute{lan})
			if err != nil {
				t.Fatal(err)
			}
			for _, target := range []netip.Addr{netip.MustParseAddr("192.168.1.20"), dns} {
				best := -1
				for _, route := range plan.Routes {
					if route.Contains(target) && route.Bits() > best {
						best = route.Bits()
					}
				}
				if best < lan.Network.Bits() {
					t.Fatalf("native subnet wins over relay for %s: %+v", target, plan.Routes)
				}
			}
			if len(plan.Local) != 0 {
				t.Fatal("explicit selection acquired an implicit LAN bypass")
			}
		})
	}
}
