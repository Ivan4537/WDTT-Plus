package main

import (
	"bytes"
	"errors"
	"net/netip"
	"os"
	"strings"

	"github.com/tailscale/wf"
	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

var sharingProvider = wf.ProviderID{Data1: 0x8bb170a5, Data2: 0xdb5c, Data3: 0x48f4, Data4: [8]byte{0xa5, 0xd5, 0x1d, 0x62, 0x3e, 0x9c, 0x2c, 0xd7}}
var sharingSublayer = wf.SublayerID{Data1: 0xde9289e3, Data2: 0x62d6, Data3: 0x4ff4, Data4: [8]byte{0x89, 0xc1, 0x25, 0x49, 0xd8, 0xfb, 0xc9, 0x45}}

// Windows confines tethered traffic to the selected public NIC. Install
// its fallback only after that NIC and the downstream DHCP socket exist.
// The Wintun owner removes the adapter and this active-store route on exit.
const mobileFallbackMetric = 60000

func addMobileDefault(luid winipcfg.LUID) error {
	fallback := netip.MustParsePrefix("0.0.0.0/0")
	routes, err := winipcfg.GetIPForwardTable2(windows.AF_INET)
	if err != nil {
		return err
	}
	preferred := false
	existing := false
	for _, row := range routes {
		if row.DestinationPrefix.Prefix() != fallback {
			continue
		}
		if row.InterfaceLUID == luid {
			if row.Metric != mobileFallbackMetric || row.NextHop.Addr() != netip.IPv4Unspecified() {
				return errors.New("mobile hotspot default route already in use")
			}
			existing = true
			continue
		}
		info, err := row.InterfaceLUID.IPInterface(windows.AF_INET)
		if err == nil && uint64(info.Metric)+uint64(row.Metric) < mobileFallbackMetric {
			preferred = true
		}
	}
	if !preferred {
		return errors.New("mobile hotspot requires a preferred host default route")
	}
	if existing {
		return nil
	}
	return luid.AddRoute(fallback, netip.IPv4Unspecified(), mobileFallbackMetric)
}

func runSharingGuard() error {
	request, err := readSharingGuardRequest(os.Stdin)
	if err != nil {
		return err
	}
	return updateSharingGuard(request)
}

// Persistent deny-only filters survive both the tunnel and service processes.
// No provider service association: stopping the service must not disable them.
// Replacement adds every new restriction before removing old owned filters.
// A partial failure can interrupt sharing but cannot open a direct fallback.
func openSharingLayer(create bool) (_ *wf.Session, result error) {
	session, err := wf.New(&wf.Options{Name: "TARVIS VPN sharing protection"})
	if err != nil {
		return nil, err
	}
	defer func() {
		if result != nil {
			session.Close()
		}
	}()
	providers, err := session.Providers()
	if err != nil {
		return nil, err
	}
	exists := false
	for _, provider := range providers {
		if provider.ID == sharingProvider {
			exists = true
			if provider.Name != "TARVIS VPN sharing" || !provider.Persistent || provider.ServiceName != "" {
				return nil, errors.New("VPN sharing provider mismatch")
			}
		}
	}
	if !exists && !create {
		session.Close()
		return nil, nil
	}
	if !exists {
		if err = session.AddProvider(&wf.Provider{ID: sharingProvider, Name: "TARVIS VPN sharing", Persistent: true}); err != nil {
			return nil, err
		}
	}
	sublayers, err := session.Sublayers(sharingProvider)
	if err != nil {
		return nil, err
	}
	found := false
	for _, layer := range sublayers {
		if layer.ID == sharingSublayer {
			found = true
		}
	}
	if !found && create {
		if err = session.AddSublayer(&wf.Sublayer{ID: sharingSublayer, Name: "TARVIS VPN sharing", Provider: sharingProvider, Persistent: true, Weight: 65533}); err != nil {
			return nil, err
		}
	}
	return session, nil
}

// Remove only our unused permanent containers. WFP itself rejects deletion of
// an in-use sublayer/provider, so a concurrent writer cannot lose its filters.
func removeEmptySharingLayer(session *wf.Session, requireEmpty bool) error {
	rules, err := session.Rules()
	if err != nil {
		return err
	}
	for _, rule := range rules {
		if rule.Provider == sharingProvider || rule.Sublayer == sharingSublayer {
			if requireEmpty {
				return errors.New("VPN sharing protection still in use")
			}
			return nil
		}
	}
	layers, err := session.Sublayers(sharingProvider)
	if err != nil {
		return err
	}
	for _, layer := range layers {
		if layer.ID != sharingSublayer || layer.Name != "TARVIS VPN sharing" || !layer.Persistent {
			return errors.New("VPN sharing sublayer mismatch")
		}
	}
	for _, layer := range layers {
		if err = session.DeleteSublayer(layer.ID); err != nil {
			return err
		}
	}
	return session.DeleteProvider(sharingProvider)
}

func updateSharingGuard(request sharingGuardRequest) error {
	session, err := openSharingLayer(!request.Release)
	if err != nil || session == nil {
		return err
	}
	defer session.Close()
	all, err := session.Rules()
	if err != nil {
		return err
	}
	owner := []byte("TARVIS_SHARE_V1\n" + strings.ToLower(request.Interface))
	var previous []*wf.Rule
	for _, rule := range all {
		if rule.Provider == sharingProvider && rule.Sublayer == sharingSublayer && bytes.Equal(rule.ProviderData, owner) {
			previous = append(previous, rule)
		}
	}
	if request.Release {
		for _, rule := range previous {
			if err = session.DeleteRule(rule.ID); err != nil {
				return err
			}
		}
		return removeEmptySharingLayer(session, request.Interface == emptySharingInterface)
	}
	guid, err := windows.GUIDFromString("{" + request.Interface + "}")
	if err != nil {
		return err
	}
	private, err := winipcfg.LUIDFromGUID(&guid)
	if err != nil {
		// A removed private adapter cannot forward packets. Its persistent
		// restrictions remain, including subnet guards across re-enumeration.
		if len(previous) > 0 && request.VPNIndex == 0 {
			// The controller disabled our public ICS role before pausing. No
			// private adapter remains to serve DNS. Retain forward/subnet guards,
			// release only the active host DNS restrictions of this lease.
			for _, rule := range previous {
				if rule.Action == wf.ActionPermit || rule.Layer == wf.LayerALEAuthConnectV4 || rule.Layer == wf.LayerALEAuthConnectV6 {
					if err = session.DeleteRule(rule.ID); err != nil {
						return err
					}
				}
			}
			return nil
		}
		return errors.New("VPN sharing interface unavailable")
	}
	if guid == systemVPNAdapterGUID {
		return errors.New("VPN sharing requires a downstream interface")
	}
	var tunnel uint64
	privateInfo, err := private.Interface()
	if err != nil {
		return err
	}
	if request.VPNIndex != 0 {
		luid, err := winipcfg.LUIDFromIndex(request.VPNIndex)
		if err != nil {
			return err
		}
		id, err := luid.GUID()
		if err != nil || *id != systemVPNAdapterGUID || luid == private {
			return errors.New("VPN sharing tunnel mismatch")
		}
		tunnel = uint64(luid)
	}
	match := func(field wf.FieldID, op wf.MatchType, value any) *wf.Match {
		return &wf.Match{Field: field, Op: op, Value: value}
	}
	add := func(layer wf.LayerID, conditions ...*wf.Match) error {
		id, err := windows.GenerateGUID()
		if err != nil {
			return err
		}
		return session.AddRule(&wf.Rule{ID: wf.RuleID(id), Name: "TARVIS VPN sharing: prevent direct forwarding", Provider: sharingProvider,
			Sublayer: sharingSublayer, Layer: layer, Weight: 10, Action: wf.ActionBlock, Persistent: true, ProviderData: owner, Conditions: conditions})
	}
	if request.HostVPN {
		// Soft permits in the host guard's sublayer for the identified AP only.
		// These control flows cannot open an uplink on the physical adapter.
		permit := func(layer wf.LayerID, protocol uint8, local, remote uint16, peer netip.Prefix) error {
			id, err := windows.GenerateGUID()
			if err != nil {
				return err
			}
			conditions := []*wf.Match{match(wf.FieldIPLocalInterface, wf.MatchTypeEqual, uint64(private)),
				match(wf.FieldIPProtocol, wf.MatchTypeEqual, protocol), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, local),
				match(wf.FieldIPRemoteAddress, wf.MatchTypeEqual, peer)}
			if remote != 0 {
				conditions = append(conditions, match(wf.FieldIPRemotePort, wf.MatchTypeEqual, remote))
			}
			return session.AddRule(&wf.Rule{ID: wf.RuleID(id), Name: "TARVIS hotspot DHCP/DNS", Provider: sharingProvider,
				Sublayer: sharingSublayer, Layer: layer, Weight: 20, Action: wf.ActionPermit, ProviderData: owner, Conditions: conditions})
		}
		lan := netip.MustParsePrefix(request.Subnets[0])
		for _, layer := range []wf.LayerID{wf.LayerALEAuthConnectV4, wf.LayerALEAuthRecvAcceptV4} {
			for _, proto := range []uint8{6, 17} {
				if err := permit(layer, proto, 53, 0, lan); err != nil {
					return err
				}
			}
			for _, peer := range []netip.Prefix{lan, netip.MustParsePrefix("0.0.0.0/32"), netip.MustParsePrefix("255.255.255.255/32")} {
				if err := permit(layer, 17, 67, 68, peer); err != nil {
					return err
				}
			}
		}
	}
	conditions := []*wf.Match{match(wf.FieldSourceInterfaceIndex, wf.MatchTypeEqual, privateInfo.InterfaceIndex)}
	if tunnel != 0 {
		conditions = append(conditions, match(wf.FieldIPForwardInterface, wf.MatchTypeNotEqual, tunnel))
	}
	if err = add(wf.LayerIPForwardV4, conditions...); err != nil {
		return err
	}
	if err = add(wf.LayerIPForwardV6, match(wf.FieldSourceInterfaceIndex, wf.MatchTypeEqual, privateInfo.InterfaceIndex)); err != nil {
		return err
	}
	for _, value := range request.Subnets {
		prefix := netip.MustParsePrefix(value)
		conditions = []*wf.Match{match(wf.FieldIPSourceAddress, wf.MatchTypeEqual, prefix)}
		if tunnel != 0 {
			conditions = append(conditions, match(wf.FieldIPForwardInterface, wf.MatchTypeNotEqual, tunnel))
		}
		if err = add(wf.LayerIPForwardV4, conditions...); err != nil {
			return err
		}
	}
	// In mobile mode WinRT selects the public interface and the configured
	// DNS resolvers have explicit tunnel routes. Preserve other host VPNs'
	// DNS policies; restrict forwarding from the private interface above.
	// ICS uses a local DNS forwarder. A forwarded-data guard alone would not
	// cover its queries after a tunnel crash. While active, constrain host DNS
	// to the tunnel; only the installed native transport may resolve underlay.
	// The combined mobile mode enforces host DNS in its dynamic host guard.
	// While paused, stop new DNS requests from the private interface instead.
	if tunnel != 0 && !request.Mobile {
		executable, err := os.Executable()
		if err != nil {
			return err
		}
		app, err := wf.AppID(executable)
		if err != nil {
			return err
		}
		for _, layer := range []wf.LayerID{wf.LayerALEAuthConnectV4, wf.LayerALEAuthConnectV6} {
			for _, protocol := range []uint8{6, 17} {
				conditions = []*wf.Match{match(wf.FieldIPProtocol, wf.MatchTypeEqual, protocol), match(wf.FieldIPRemotePort, wf.MatchTypeEqual, uint16(53)), match(wf.FieldALEAppID, wf.MatchTypeNotEqual, app)}
				if layer == wf.LayerALEAuthConnectV4 {
					conditions = append(conditions, match(wf.FieldIPLocalInterface, wf.MatchTypeNotEqual, tunnel))
				}
				if err = add(layer, conditions...); err != nil {
					return err
				}
			}
		}
	} else if tunnel == 0 {
		for _, layer := range []wf.LayerID{wf.LayerALEAuthRecvAcceptV4, wf.LayerALEAuthRecvAcceptV6} {
			for _, protocol := range []uint8{6, 17} {
				if err = add(layer, match(wf.FieldIPLocalInterface, wf.MatchTypeEqual, uint64(private)),
					match(wf.FieldIPProtocol, wf.MatchTypeEqual, protocol), match(wf.FieldIPLocalPort, wf.MatchTypeEqual, uint16(53))); err != nil {
					return err
				}
			}
		}
	}
	// Open the fallback only after installing private-interface forwarding restrictions.
	if request.Mobile && tunnel != 0 {
		if err = addMobileDefault(winipcfg.LUID(tunnel)); err != nil {
			return err
		}
	}
	for _, rule := range previous {
		if err = session.DeleteRule(rule.ID); err != nil {
			return err
		}
	}
	return nil
}
