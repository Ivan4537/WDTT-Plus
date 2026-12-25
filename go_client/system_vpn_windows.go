package main

import (
	"context"
	"crypto/sha256"
	_ "embed"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"

	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wintun"
	"golang.zx2c4.com/wireguard/conn"
	"golang.zx2c4.com/wireguard/device"
	"golang.zx2c4.com/wireguard/tun"
	"golang.zx2c4.com/wireguard/windows/tunnel/firewall"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

//go:embed wintun-artifacts.json
var wintunArtifacts []byte

const systemVPNName = "TARVIS"

var systemVPNAdapterGUID = windows.GUID{Data1: 0x7a93b42e, Data2: 0xae22, Data3: 0x42ea, Data4: [8]byte{0xb2, 0x3c, 0xb4, 0x6e, 0x09, 0xc1, 0x51, 0x76}}

func platformVPNCapability() string {
	return "|vpn=1|routing=1|captcha=1|apps=2|lan=1|sharing=1|mobile=1|mobile_host=4"
}

// Hold a non-write/non-delete-shared handle until the tunnel closes. Wintun's
// loader searches the application directory and System32, never the CWD/PATH.
func verifyWintunDLL() (*os.File, error) {
	var manifest struct {
		DLL map[string]string `json:"dll"`
	}
	if json.Unmarshal(wintunArtifacts, &manifest) != nil || manifest.DLL[runtime.GOARCH] == "" {
		return nil, errors.New("unsupported Wintun architecture")
	}
	executable, err := os.Executable()
	if err != nil {
		return nil, err
	}
	path := filepath.Join(filepath.Dir(executable), "wintun.dll")
	name, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return nil, err
	}
	handle, err := windows.CreateFile(name, windows.GENERIC_READ, windows.FILE_SHARE_READ, nil,
		windows.OPEN_EXISTING, windows.FILE_ATTRIBUTE_NORMAL|windows.FILE_FLAG_OPEN_REPARSE_POINT, 0)
	if err != nil {
		return nil, err
	}
	file := os.NewFile(uintptr(handle), path)
	var info windows.ByHandleFileInformation
	if err = windows.GetFileInformationByHandle(handle, &info); err != nil || info.FileAttributes&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 {
		file.Close()
		return nil, errors.New("unsafe Wintun file")
	}
	hash := sha256.New()
	_, err = io.Copy(hash, io.LimitReader(file, 4*1024*1024))
	if err != nil || hex.EncodeToString(hash.Sum(nil)) != manifest.DLL[runtime.GOARCH] {
		file.Close()
		return nil, errors.New("Wintun integrity mismatch")
	}
	return file, nil
}

func runPlatformVPN(ctx context.Context, raw, endpoint string, bind conn.Bind, counters ...*Stats) (result error) {
	stage := "configuration"
	defer func() {
		if result != nil && ctx.Err() == nil {
			var routing *routingFailure
			if errors.As(result, &routing) {
				fmt.Fprintln(os.Stdout, routing.line())
			} else {
				fmt.Fprintf(os.Stdout, "VPN_ERROR_V1|%s\n", stage)
			}
		}
	}()
	config, err := parseWgQuickConfig(raw)
	if err != nil {
		return errors.New("invalid WireGuard configuration")
	}
	if err = validatePlatformWGEndpoint(config.endpoint); err != nil {
		return err
	}
	if err = validateSystemVPNConfig(config, endpoint); err != nil {
		return err
	}
	if platformRouting != nil && platformRouting.DNS != "" {
		config.dns = nil
		for _, value := range strings.Split(platformRouting.DNS, ",") {
			config.dns = append(config.dns, netip.MustParseAddr(value))
		}
		if err = validateSystemVPNConfig(config, endpoint); err != nil {
			return err
		}
	}
	stage = "routing_dns"
	fmt.Fprintln(os.Stdout, "ROUTING_BEGIN_V1")
	prefixes, err := systemRoutePrefixes(ctx, platformRouting, config.dns, func(ctx context.Context, domain string) ([]netip.Addr, error) {
		return lookupRoutingIPv4(ctx, domain, net.JoinHostPort(*underlayDNS, "53"), externalDialer(net.Dialer{}).DialContext)
	}, func(event routingDiagnostic) { fmt.Fprintln(os.Stdout, event.line()) })
	if err != nil {
		return err
	}
	addressPrefixes := prefixes
	sharing := platformRouting != nil && platformRouting.SharingInterface != ""
	mobile := platformRouting != nil && platformRouting.MobileHotspot
	hostMobile := mobile && platformRouting.MobileHostVPN
	applications := platformRouting != nil && platformRouting.Applications != nil && platformRouting.Applications.Mode != "all"
	if applications && !hostMobile {
		// In ordinary VPN both policies are evaluated in the application relay.
		prefixes = []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}
	}
	var hostPlan *hostRoutePlan
	if !sharing && !mobile {
		stage = "route"
		local, localErr := nativeHostLocalRoutes()
		if localErr != nil {
			return errors.New("local network discovery failed")
		}
		localBypass := platformRouting == nil || platformRouting.Mode != "include" || len(platformRouting.Rules) == 0
		plan, planErr := planHostRoutes(addressPrefixes, config.dns, applications, localBypass, local)
		if planErr != nil {
			return planErr
		}
		hostPlan = &plan
		prefixes = plan.Routes
	}
	customHostGuard := hostPlan != nil && (applications || len(hostPlan.Local) != 0)
	split := len(prefixes) != 1 || prefixes[0] != netip.MustParsePrefix("0.0.0.0/0")
	if err = ctx.Err(); err != nil {
		return err
	}
	stage = "driver"
	dll, err := verifyWintunDLL()
	if err != nil {
		return err
	}
	defer dll.Close()
	stage = "adapter"
	// Fail closed on a name collision; never reuse or flush another adapter.
	if existing, openErr := wintun.OpenAdapter(systemVPNName); openErr == nil {
		existing.Close()
		return errors.New("VPN adapter already exists")
	}
	tun.WintunTunnelType = "TARVIS"
	guid := systemVPNAdapterGUID
	adapter, err := tun.CreateTUNWithRequestedGUID(systemVPNName, &guid, config.mtu)
	if err != nil {
		return errors.New("Wintun adapter creation failed")
	}
	defer adapter.Close()
	luid := winipcfg.LUID(adapter.(*tun.NativeTun).LUID())
	stage = "firewall"
	// All filters live in a dynamic WFP session. Windows removes them if this
	// service child crashes; no persistent/global firewall policy is modified.
	// The official exception matches executable AND inherited service SID.
	// No process-wide exceptions for DNS server IPs: even an explicitly bound
	// DNS socket must use the VPN. Only this service child may use underlay DNS.
	if err = firewall.EnableFirewall(uint64(luid), split || sharing || hostMobile || customHostGuard, nil); err != nil {
		return errors.New("VPN firewall requires a configured service SID")
	}
	defer firewall.DisableFirewall()
	// Mobile tethering owns forwarding on the private NIC. Applying the
	// ordinary host split guard here also blocks DNS and IPv6 on unrelated
	// host adapters, including another VPN used by desktop applications.
	var hostGuard *hostRouteGuard
	if (split || sharing || customHostGuard) && !mobile {
		private := uint64(0)
		if sharing {
			id, guidErr := windows.GUIDFromString("{" + platformRouting.SharingInterface + "}")
			if guidErr != nil {
				return errors.New("VPN sharing interface invalid")
			}
			binding, bindErr := winipcfg.LUIDFromGUID(&id)
			if bindErr != nil || binding == luid {
				return errors.New("VPN sharing interface unavailable")
			}
			private = uint64(binding)
		}
		protected := prefixes
		var local []hostLocalRoute
		if hostPlan != nil {
			protected, local = hostPlan.Protected, hostPlan.Local
		}
		sockets, _ := ctx.Value(transportGuardKey{}).(*hostRouteGuard)
		if sockets == nil {
			sockets = &hostRouteGuard{}
		}
		guard, err := enableRouteGuardWithLocal(sockets, uint64(luid), protected, private, false, local)
		if err != nil {
			return errors.New("split routing firewall failed")
		}
		defer guard.Close()
		hostGuard = guard
	}
	stage = "wireguard"
	var wgAdapter tun.Device = adapter
	if applications {
		stage = "applications"
		owners := &appOwnerTable{exactSource: hostMobile}
		if hostMobile {
			// Windows applies the host's address routes. The fallback used by
			// tethering also carries destinations outside those routes. Never
			// use the host address exclusions to relay that traffic directly.
			addressPrefixes = []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}
		}
		dial := externalDialer(net.Dialer{}).DialContext
		if hostGuard != nil {
			dial = hostGuard.dialContext
		}
		wgAdapter, err = newApplicationTunnel(ctx, adapter, config.mtu, platformRouting.Applications, addressPrefixes, owners.path, dial)
		if err != nil {
			return errors.New("application routing startup failed")
		}
		defer wgAdapter.Close()
	}
	wg := device.NewDevice(countPlatformTraffic(wgAdapter, counters), bind, device.NewLogger(device.LogLevelSilent, ""))
	defer wg.Close()
	if err = wg.IpcSet(config.ipcRequest()); err != nil {
		return errors.New("WireGuard configuration failed")
	}
	if err = wg.Up(); err != nil {
		return errors.New("WireGuard startup failed")
	}
	// Only a newly created adapter is changed. Closing its owning Wintun handle
	// removes that adapter and its routes; physical DNS/defaults stay untouched.
	stage = "interface"
	ipif, err := luid.IPInterface(windows.AF_INET)
	if err != nil {
		return errors.New("VPN IPv4 interface unavailable")
	}
	ipif.UseAutomaticMetric = false
	ipif.Metric = 0
	ipif.NLMTU = uint32(config.mtu)
	ipif.DadTransmits = 0
	ipif.RouterDiscoveryBehavior = winipcfg.RouterDiscoveryDisabled
	if err = ipif.Set(); err != nil {
		return errors.New("VPN interface configuration failed")
	}
	stage = "address"
	if err = luid.SetIPAddressesForFamily(windows.AF_INET, []netip.Prefix{netip.PrefixFrom(config.addresses[0], 32)}); err != nil {
		return errors.New("VPN address configuration failed")
	}
	stage = "route"
	if hostMobile || sharing {
		// A resolver can also be on the physical link. Pin it to Wintun.
		// WinRT first receives the same DNS-only source used by devices-only sharing.
		// Keep host policy on the original network until this tunnel has returned data.
		seen := make(map[netip.Addr]bool)
		for _, ip := range config.dns {
			if seen[ip] {
				continue
			}
			seen[ip] = true
			if err = luid.AddRoute(netip.PrefixFrom(ip, 32), netip.IPv4Unspecified(), 0); err != nil {
				return err
			}
			defer luid.DeleteRoute(netip.PrefixFrom(ip, 32), netip.IPv4Unspecified())
		}
	}
	iface, err := luid.Interface()
	if err != nil {
		return errors.New("VPN interface index unavailable")
	}
	if hostMobile {
		stage = "tunnel_dns"
		if err = verifyMobileDNS(ctx, iface.InterfaceIndex, config.addresses[0], config.dns, false); err != nil {
			return err
		}
	}
	stage = "dns"
	if err = luid.SetDNS(windows.AF_INET, config.dns, nil); err != nil {
		return errors.New("VPN DNS configuration failed")
	}
	defer luid.FlushDNS(windows.AF_INET)
	stage = "route"
	if hostMobile {
		fmt.Fprintf(os.Stdout, "MOBILE_TUN_V1|%d\n", iface.InterfaceIndex)
		select {
		case <-ctx.Done():
			return nil
		case <-time.After(125 * time.Second):
			return errors.New("hotspot activation timeout")
		case <-activateMobileHost:
		}
		// The service has checked the private NIC, installed its forwarding guards
		// and created the fallback on our Wintun. Protect the host before switching it.
		stage = "firewall"
		guard, err := enableRouteGuard(uint64(luid), prefixes, 0, true)
		if err != nil {
			return err
		}
		defer guard.Close()
		mobileHostGuard.Store(guard)
		defer mobileHostGuard.CompareAndSwap(guard, nil)
		stage = "host_route"
		// Keep the separate fallback used by WinRT/ICS. Apply host destinations
		// as routes through Wintun only after Windows has bound the hotspot.
		hostRoutes := mobileHostRoutes(prefixes, config.dns)
		removeHostRoutes, err := addMobileHostRoutes(luid, hostRoutes)
		if err != nil {
			return err
		}
		defer removeHostRoutes()
		if err = waitForMobileHostRoutes(ctx, luid, iface.InterfaceIndex, config.dns, hostRoutes, !split); err != nil {
			return err
		}
		stage = "host_dns"
		if err = verifyMobileDNS(ctx, iface.InterfaceIndex, config.addresses[0], config.dns, true); err != nil {
			return err
		}
	} else {
		// Keep the default for ICS. Prefer the tunnel over even a low-metric
		// PPP default when Windows re-evaluates the host routes.
		if sharing {
			prefixes = append(prefixes, mobileHostRoutes(prefixes, config.dns)...)
		}
		for _, prefix := range prefixes {
			if err = luid.AddRoute(prefix, netip.IPv4Unspecified(), 0); err != nil {
				return errors.New("VPN route configuration failed")
			}
			defer luid.DeleteRoute(prefix, netip.IPv4Unspecified())
		}
	}
	if err = ctx.Err(); err != nil {
		return err
	}
	fmt.Fprintln(os.Stdout, "VPN_REBIND_V1")
	fmt.Fprintf(os.Stdout, "VPN_READY_V1|%d|ipv4|dns=1|firewall=1|ipv6=blocked\n", iface.InterfaceIndex)
	var guardFailed <-chan struct{}
	if hostGuard != nil {
		guardFailed = hostGuard.failed
	}
	select {
	case <-ctx.Done():
		return nil
	case <-guardFailed:
		stage = "firewall"
		return errors.New("application relay guard cleanup failed")
	}
}
