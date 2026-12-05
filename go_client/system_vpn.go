package main

import (
	"errors"
	"net/netip"
)

// Windows owns only this adapter's addresses, routes and DNS. Server-supplied
// shell directives and interface names never become operating-system commands.
func validateSystemVPNConfig(config *wgQuickConfig, endpoint string) error {
	if config == nil || config.endpoint != endpoint || len(config.addresses) != 1 ||
		!config.addresses[0].Is4() || !config.addresses[0].IsGlobalUnicast() ||
		config.mtu < 1280 || config.mtu > 1500 {
		return errors.New("invalid system VPN interface")
	}
	if len(config.allowedIPs) != 1 || config.allowedIPs[0] != netip.MustParsePrefix("0.0.0.0/0") {
		return errors.New("system VPN requires the IPv4 default route")
	}
	if len(config.dns) < 1 || len(config.dns) > 4 {
		return errors.New("invalid system VPN DNS")
	}
	for _, ip := range config.dns {
		if !ip.Is4() || !ip.IsGlobalUnicast() || ip == config.addresses[0] {
			return errors.New("invalid system VPN DNS address")
		}
	}
	return nil
}
