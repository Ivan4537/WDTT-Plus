package main

import (
	"context"
	"errors"
	"flag"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"strings"
	"syscall"
	"time"

	tlsclient "github.com/bogdanfinn/tls-client"
	"golang.org/x/sys/windows"
)

var underlayV4 = flag.Uint("underlay-v4", 0, "physical IPv4 interface index (required on Windows)")
var underlayV6 = flag.Uint("underlay-v6", 0, "physical IPv6 interface index; zero disables external IPv6")
var underlayDNS = flag.String("underlay-dns", "", "literal access-interface DNS address")

// ws2ipdef.h: both families use option 31, with different byte ordering.
const ipUnicastIF = 31
const ipv6UnicastIF = 31

// Windows must select its interface before doing any network work. Android keeps
// its existing early resolver setup through external_network_other.go.
func setupPlatformNetwork() {}

var hashCheckSystemNetwork bool

func preparePlatformNetwork(checkOnly bool) error {
	// Hash checks exit before any VPN/transport startup. Use the current Windows
	// network (including a user's other VPN); do not bypass its routing or DNS.
	hashCheckSystemNetwork = checkOnly
	if checkOnly {
		deviceSystemResolver = net.DefaultResolver
		return nil
	}
	if *underlayV4 == 0 || *underlayV4 > 0xffffff || *underlayV6 > 0xffffff {
		return errors.New("invalid Windows underlay interface")
	}
	ip, err := netip.ParseAddr(*underlayDNS)
	if err != nil || ip.IsLoopback() || ip.IsUnspecified() || ip.IsMulticast() ||
		ip.Is4() && ip.As4()[0] == 0 || ip.Is6() && (*underlayV6 == 0 || windowsPlaceholderDNS(ip)) {
		return errors.New("access-interface DNS address required")
	}
	// PreferGo is mandatory: Windows DNS APIs are outside socket Control.
	// This resolver keeps UDP -> TCP fallback within the selected interface.
	resolver := &net.Resolver{PreferGo: true, Dial: func(ctx context.Context, network, _ string) (net.Conn, error) {
		return externalDialer(net.Dialer{Timeout: 1800 * time.Millisecond}).DialContext(ctx, network, net.JoinHostPort(ip.String(), "53"))
	}}
	deviceSystemResolver = resolver
	net.DefaultResolver = resolver
	return nil
}

func windowsPlaceholderDNS(ip netip.Addr) bool {
	if !ip.Is6() {
		return false
	}
	value := ip.As16()
	return value[15] >= 1 && value[15] <= 3 && ip.WithZone("").Compare(netip.MustParseAddr("fec0:0:0:ffff::1")) >= 0 &&
		ip.WithZone("").Compare(netip.MustParseAddr("fec0:0:0:ffff::3")) <= 0
}

func platformStdinClosed(cancel context.CancelFunc) { cancel() }

func externalControl(network, address string, raw syscall.RawConn) error {
	if hashCheckSystemNetwork {
		return nil
	}
	// Explicit local IPC/test endpoints never traverse a physical interface.
	// External hostnames have already been resolved by net.Dialer at this point.
	if host, _, err := net.SplitHostPort(address); err == nil {
		if ip := net.ParseIP(host); ip != nil && ip.IsLoopback() {
			return nil
		}
	}
	var socketErr error
	err := raw.Control(func(fd uintptr) {
		switch {
		case strings.HasSuffix(network, "4"):
			var option uint32
			option, socketErr = underlayIPv4Option(uint32(*underlayV4))
			if socketErr == nil {
				socketErr = windows.SetsockoptInt(windows.Handle(fd), windows.IPPROTO_IP, ipUnicastIF, int(option))
			}
		case strings.HasSuffix(network, "6"):
			if *underlayV6 == 0 {
				socketErr = errors.New("underlay IPv6 unavailable")
				return
			}
			socketErr = windows.SetsockoptInt(windows.Handle(fd), windows.IPPROTO_IPV6, ipv6UnicastIF, int(*underlayV6))
		default:
			socketErr = errors.New("unclassified external socket family")
		}
	})
	if err != nil {
		return err
	}
	return socketErr
}

func externalDialer(value net.Dialer) *net.Dialer {
	value.Control = externalControl
	return &value
}

func externalTLSOptions(options ...tlsclient.HttpClientOption) []tlsclient.HttpClientOption {
	// tls-client's own H3 sockets bypass WithDialer. MASQUE's explicit H3 path
	// remains supported through externalListenUDP. No unbound implicit fallback.
	return append(options, tlsclient.WithDialer(*externalDialer(net.Dialer{Timeout: 20 * time.Second, KeepAlive: 30 * time.Second})), tlsclient.WithDisableHttp3())
}

func externalListenUDP(ctx context.Context) (*net.UDPConn, error) {
	config := net.ListenConfig{Control: externalControl}
	conn, err := config.ListenPacket(ctx, "udp4", "0.0.0.0:0")
	if err != nil {
		return nil, err
	}
	udp, ok := conn.(*net.UDPConn)
	if !ok {
		conn.Close()
		return nil, errors.New("external socket is not UDP")
	}
	return udp, nil
}

// An ambient proxy could point straight back into WDTT. Windows transport has
// no environment-selected control proxy; loopback WARP relay is separately explicit.
func externalHTTPProxy(*http.Request) (*url.URL, error) { return nil, nil }

func platformAddressInUse(err error) bool { return errors.Is(err, windows.WSAEADDRINUSE) }
