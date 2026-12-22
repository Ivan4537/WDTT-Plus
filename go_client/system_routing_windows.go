package main

import (
	"net/netip"
	"os"

	"github.com/tailscale/wf"
	"golang.org/x/sys/windows"
)

var platformRouting *systemRouting

func configurePlatformRouting(value *systemRouting) error {
	if err := validateSystemRouting(value); err != nil {
		return err
	}
	platformRouting = value
	return nil
}

// This dynamic session protects VPN destinations outside the tunnel. Native LAN
// exceptions are soft, interface/source/destination scoped; no broad hard
// permits for ordinary applications. The upstream WireGuard session owns
// the transport executable + service SID exception at a higher sublayer weight.
func enableSplitGuard(luid uint64, prefixes []netip.Prefix) (_ *hostRouteGuard, result error) {
	return enableRouteGuard(luid, prefixes, 0, false)
}

func enableRouteGuard(luid uint64, prefixes []netip.Prefix, private uint64, mobileHost bool) (_ *hostRouteGuard, result error) {
	return enableRouteGuardWithLocal(luid, prefixes, private, mobileHost, nil)
}

func enableRouteGuardWithLocal(luid uint64, prefixes []netip.Prefix, private uint64, mobileHost bool, local []hostLocalRoute) (_ *hostRouteGuard, result error) {
	session, err := wf.New(&wf.Options{Name: "TARVIS split routing", Dynamic: true})
	if err != nil {
		return nil, err
	}
	defer func() {
		if result != nil {
			session.Close()
		}
	}()
	var provider wf.ProviderID
	var sublayer wf.SublayerID
	if mobileHost {
		// The service can identify the private NIC only after WinRT starts it.
		// Its narrow DHCP/DNS permits must share the sublayer of our host
		// denies. The denies themselves are dynamic and die with Wintun.
		anchor, openErr := openSharingLayer(true)
		if openErr != nil {
			return nil, openErr
		}
		anchor.Close()
		provider, sublayer = sharingProvider, sharingSublayer
	} else {
		guid, err := windows.GenerateGUID()
		if err != nil {
			return nil, err
		}
		provider = wf.ProviderID(guid)
		if err = session.AddProvider(&wf.Provider{ID: provider, Name: "TARVIS split routing"}); err != nil {
			return nil, err
		}
		guid, err = windows.GenerateGUID()
		if err != nil {
			return nil, err
		}
		sublayer = wf.SublayerID(guid)
		if err = session.AddSublayer(&wf.Sublayer{ID: sublayer, Name: "TARVIS split routing", Provider: provider, Weight: 65534}); err != nil {
			return nil, err
		}
	}
	add := func(layer wf.LayerID, action wf.Action, weight uint64, conditions ...*wf.Match) error {
		id, err := windows.GenerateGUID()
		if err != nil {
			return err
		}
		return session.AddRule(&wf.Rule{ID: wf.RuleID(id), Name: "TARVIS route protection", Provider: provider, Layer: layer, Sublayer: sublayer, Weight: weight, Action: action, Conditions: conditions})
	}
	match := func(field wf.FieldID, op wf.MatchType, value any) *wf.Match {
		return &wf.Match{Field: field, Op: op, Value: value}
	}
	if mobileHost {
		executable, err := os.Executable()
		if err != nil {
			return nil, err
		}
		for _, family := range []struct {
			index  uint
			layers [2]wf.LayerID
		}{
			{*underlayV4, [2]wf.LayerID{wf.LayerALEAuthConnectV4, wf.LayerALEAuthRecvAcceptV4}},
			{*underlayV6, [2]wf.LayerID{wf.LayerALEAuthConnectV6, wf.LayerALEAuthRecvAcceptV6}},
		} {
			if family.index == 0 {
				continue
			}
			transport, err := mobileHostTransportMatch(executable, uint32(family.index))
			if err != nil {
				return nil, err
			}
			for _, layer := range family.layers {
				for _, protocol := range []uint8{6, 17} {
					if err := add(layer, wf.ActionPermit, 30, append(transport, match(wf.FieldIPProtocol, wf.MatchTypeEqual, protocol))...); err != nil {
						return nil, err
					}
				}
			}
		}
	}
	outside := match(wf.FieldIPLocalInterface, wf.MatchTypeNotEqual, luid)
	nonloop := match(wf.FieldFlags, wf.MatchTypeFlagsNoneSet, uint32(wf.ConditionFlagIsLoopback))
	for _, layer := range []wf.LayerID{wf.LayerALEAuthConnectV4, wf.LayerALEAuthRecvAcceptV4} {
		for _, route := range local {
			// This only skips our own lower-weight destination denies. Other
			// firewalls keep their authority; DNS blocks below have priority.
			if err = add(layer, wf.ActionPermit, 3,
				match(wf.FieldIPLocalInterface, wf.MatchTypeEqual, route.Interface),
				match(wf.FieldIPLocalAddress, wf.MatchTypeEqual, route.Source),
				match(wf.FieldIPRemoteAddress, wf.MatchTypeEqual, route.Network)); err != nil {
				return nil, err
			}
		}
		if private != 0 {
			// Only local ICS DNS/DHCP control sockets on the downstream NIC.
			// Ordinary traffic on that NIC remains subject to the VPN guard.
			for _, protocol := range []uint8{6, 17} {
				if err = add(layer, wf.ActionPermit, 20, match(wf.FieldIPLocalInterface, wf.MatchTypeEqual, private),
					match(wf.FieldIPProtocol, wf.MatchTypeEqual, protocol), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, uint16(53))); err != nil {
					return nil, err
				}
			}
			if err = add(layer, wf.ActionPermit, 20, match(wf.FieldIPLocalInterface, wf.MatchTypeEqual, private),
				match(wf.FieldIPProtocol, wf.MatchTypeEqual, uint8(17)), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, uint16(67)),
				match(wf.FieldIPRemotePort, wf.MatchTypeEqual, uint16(68))); err != nil {
				return nil, err
			}
		}
		// Only DHCP IPv4 control packets are exempted within this sublayer.
		localPort, remotePort := uint16(68), uint16(67)
		if layer == wf.LayerALEAuthRecvAcceptV4 {
			localPort, remotePort = 68, 67
		}
		if err = add(layer, wf.ActionPermit, 10, match(wf.FieldIPProtocol, wf.MatchTypeEqual, uint8(17)), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, localPort), match(wf.FieldIPRemotePort, wf.MatchTypeEqual, remotePort)); err != nil {
			return nil, err
		}
		for _, prefix := range prefixes {
			if err = add(layer, wf.ActionBlock, 1, outside, nonloop, match(wf.FieldIPRemoteAddress, wf.MatchTypeEqual, prefix)); err != nil {
				return nil, err
			}
		}
	}
	for _, protocol := range []uint8{6, 17} {
		if err = add(wf.LayerALEAuthConnectV4, wf.ActionBlock, 4, outside, nonloop, match(wf.FieldIPProtocol, wf.MatchTypeEqual, protocol), match(wf.FieldIPRemotePort, wf.MatchTypeEqual, uint16(53))); err != nil {
			return nil, err
		}
	}
	for _, layer := range []wf.LayerID{wf.LayerALEAuthConnectV6, wf.LayerALEAuthRecvAcceptV6} {
		// Preserve DHCPv6 and IPv6 link control; no user IPv6 data path is offered.
		if err = add(layer, wf.ActionPermit, 10, match(wf.FieldIPProtocol, wf.MatchTypeEqual, uint8(17)), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, uint16(546)), match(wf.FieldIPRemotePort, wf.MatchTypeEqual, uint16(547))); err != nil {
			return nil, err
		}
		for _, kind := range []uint16{133, 134, 135, 136, 137} {
			// ICMP type/code alias IP local/remote port at the ALE layers.
			if err = add(layer, wf.ActionPermit, 10, match(wf.FieldIPProtocol, wf.MatchTypeEqual, uint8(58)), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, kind), match(wf.FieldIPRemotePort, wf.MatchTypeEqual, uint16(0))); err != nil {
				return nil, err
			}
		}
		if err = add(layer, wf.ActionBlock, 1, nonloop); err != nil {
			return nil, err
		}
	}
	return &hostRouteGuard{Session: session, provider: provider, sublayer: sublayer, failed: make(chan struct{})}, nil
}
