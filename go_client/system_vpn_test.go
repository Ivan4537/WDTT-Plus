package main

import (
	"net/netip"
	"testing"
)

func TestSystemVPNRejectsUnsafeServerConfiguration(t *testing.T) {
	valid := func() *wgQuickConfig {
		return &wgQuickConfig{
			endpoint: "127.0.0.1:9000", addresses: []netip.Addr{netip.MustParseAddr("10.66.66.2")},
			dns: []netip.Addr{netip.MustParseAddr("1.1.1.1")}, allowedIPs: []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}, mtu: 1280,
		}
	}
	if err := validateSystemVPNConfig(valid(), "127.0.0.1:9000"); err != nil {
		t.Fatal(err)
	}
	cases := map[string]func(*wgQuickConfig){
		"external endpoint":    func(c *wgQuickConfig) { c.endpoint = "203.0.113.1:9000" },
		"other local endpoint": func(c *wgQuickConfig) { c.endpoint = "127.0.0.1:9001" },
		"unspecified address":  func(c *wgQuickConfig) { c.addresses[0] = netip.IPv4Unspecified() },
		"loopback address":     func(c *wgQuickConfig) { c.addresses[0] = netip.MustParseAddr("127.0.0.2") },
		"multicast address":    func(c *wgQuickConfig) { c.addresses[0] = netip.MustParseAddr("224.0.0.1") },
		"ipv6 address":         func(c *wgQuickConfig) { c.addresses[0] = netip.MustParseAddr("2001:db8::1") },
		"multiple addresses":   func(c *wgQuickConfig) { c.addresses = append(c.addresses, c.addresses[0]) },
		"no address":           func(c *wgQuickConfig) { c.addresses = nil },
		"partial routing":      func(c *wgQuickConfig) { c.allowedIPs[0] = netip.MustParsePrefix("10.0.0.0/8") },
		"ipv6 default":         func(c *wgQuickConfig) { c.allowedIPs = append(c.allowedIPs, netip.MustParsePrefix("::/0")) },
		"noncanonical default": func(c *wgQuickConfig) { c.allowedIPs[0] = netip.MustParsePrefix("1.2.3.4/0") },
		"low mtu":              func(c *wgQuickConfig) { c.mtu = 576 },
		"jumbo mtu":            func(c *wgQuickConfig) { c.mtu = 9000 },
		"no DNS":               func(c *wgQuickConfig) { c.dns = nil },
		"localhost DNS":        func(c *wgQuickConfig) { c.dns[0] = netip.MustParseAddr("127.0.0.1") },
		"own address DNS":      func(c *wgQuickConfig) { c.dns[0] = c.addresses[0] },
		"IPv6 DNS":             func(c *wgQuickConfig) { c.dns[0] = netip.MustParseAddr("2606:4700:4700::1111") },
	}
	for name, change := range cases {
		t.Run(name, func(t *testing.T) {
			c := valid()
			change(c)
			if err := validateSystemVPNConfig(c, "127.0.0.1:9000"); err == nil {
				t.Fatal("unsafe configuration accepted")
			}
		})
	}
	if err := validateSystemVPNConfig(nil, "127.0.0.1:9000"); err == nil {
		t.Fatal("nil configuration accepted")
	}
}
