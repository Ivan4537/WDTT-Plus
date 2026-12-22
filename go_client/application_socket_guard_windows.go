package main

import (
	"context"
	"errors"
	"net"
	"net/netip"
	"sync"
	"syscall"

	"github.com/tailscale/wf"
	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

// Re-injected packets can reach ALE as System instead of the transport process.
// Only a live, exclusively bound relay socket gets a soft permit in our own
// sublayer. Other applications, destinations, ports and firewalls stay protected.
type hostRouteGuard struct {
	*wf.Session
	provider wf.ProviderID
	sublayer wf.SublayerID
	mu       sync.Mutex
	closed   bool
	failed   chan struct{}
	failure  error
	stranded []net.Conn
}

func (g *hostRouteGuard) Close() error {
	g.mu.Lock()
	defer g.mu.Unlock()
	if g.closed {
		return nil
	}
	g.closed = true
	err := g.Session.Close()
	if err == nil {
		for _, c := range g.stranded {
			c.Close()
		}
		g.stranded = nil
	}
	// If BFE cannot confirm deletion, retain exclusive sockets until this
	// runtime exits and Windows tears down both its sockets and dynamic session.
	return err
}

func (g *hostRouteGuard) permitRelay(index uint32, protocol uint8, port uint16, target netip.AddrPort) (wf.RuleID, error) {
	luid, err := winipcfg.LUIDFromIndex(index)
	if err != nil {
		return wf.RuleID{}, err
	}
	guid, err := windows.GenerateGUID()
	if err != nil {
		return wf.RuleID{}, err
	}
	id := wf.RuleID(guid)
	g.mu.Lock()
	defer g.mu.Unlock()
	if g.closed || g.failure != nil {
		return wf.RuleID{}, errors.New("application route guard unavailable")
	}
	match := func(field wf.FieldID, value any) *wf.Match {
		return &wf.Match{Field: field, Op: wf.MatchTypeEqual, Value: value}
	}
	err = g.AddRule(&wf.Rule{
		ID: id, Name: "TARVIS live relay socket", Provider: g.provider,
		Sublayer: g.sublayer, Layer: wf.LayerALEAuthConnectV4,
		Action: wf.ActionPermit, Weight: 2, // Below the DNS deny (4).
		Conditions: []*wf.Match{
			match(wf.FieldALEAppID, "System"),
			match(wf.FieldIPLocalInterface, uint64(luid)),
			match(wf.FieldIPProtocol, protocol),
			match(wf.FieldIPLocalPort, port),
			match(wf.FieldIPRemoteAddress, target.Addr()),
			match(wf.FieldIPRemotePort, target.Port()),
		},
	})
	if err != nil {
		return wf.RuleID{}, err
	}
	return id, nil
}

func (g *hostRouteGuard) releaseRelay(id wf.RuleID, c net.Conn) error {
	g.mu.Lock()
	if !g.closed {
		if err := g.DeleteRule(id); err != nil {
			if c != nil {
				g.stranded = append(g.stranded, c)
			}
			if g.failure == nil {
				g.failure = err
				close(g.failed)
			}
			g.mu.Unlock()
			return err
		}
	}
	g.mu.Unlock()
	if c != nil {
		return c.Close()
	}
	return nil
}

type guardedRelayConn struct {
	net.Conn
	guard *hostRouteGuard
	rule  wf.RuleID
	once  sync.Once
	err   error
}

func (c *guardedRelayConn) Close() error {
	c.once.Do(func() { c.err = c.guard.releaseRelay(c.rule, c.Conn) })
	return c.err
}

func (c *guardedRelayConn) CloseWrite() error {
	if half, ok := c.Conn.(interface{ CloseWrite() error }); ok {
		return half.CloseWrite()
	}
	return errors.New("relay half-close unavailable")
}

const soExclusiveAddrUse = ^windows.SO_REUSEADDR // Winsock SO_EXCLUSIVEADDRUSE.

func (g *hostRouteGuard) dialContext(ctx context.Context, network, address string) (net.Conn, error) {
	target, err := netip.ParseAddrPort(address)
	if err != nil || !target.Addr().Is4() || target.Addr().IsUnspecified() || target.Port() == 0 || target.Port() == 53 {
		return nil, errors.New("invalid application relay destination")
	}
	protocol, kind := uint8(6), windows.SOCK_STREAM
	if network == "udp4" {
		protocol, kind = 17, windows.SOCK_DGRAM
	} else if network != "tcp4" {
		return nil, errors.New("invalid application relay network")
	}
	// Go binds after Control, including for ConnectEx. Reserve an OS-selected
	// ephemeral port first, then transfer it to an exclusive dial socket. A
	// competing bind makes the dial fail; it never falls back to another port.
	reservation, err := windows.Socket(windows.AF_INET, kind, int(protocol))
	if err != nil {
		return nil, err
	}
	reserved := true
	defer func() {
		if reserved {
			windows.Closesocket(reservation)
		}
	}()
	if err = windows.SetsockoptInt(reservation, windows.SOL_SOCKET, soExclusiveAddrUse, 1); err != nil {
		return nil, err
	}
	if err = windows.Bind(reservation, &windows.SockaddrInet4{}); err != nil {
		return nil, err
	}
	local, err := windows.Getsockname(reservation)
	if err != nil {
		return nil, err
	}
	port := local.(*windows.SockaddrInet4).Port
	dialer := net.Dialer{}
	if protocol == 6 {
		dialer.LocalAddr = &net.TCPAddr{Port: port}
	} else {
		dialer.LocalAddr = &net.UDPAddr{Port: port}
	}
	var rule wf.RuleID
	dialer.Control = func(network, address string, raw syscall.RawConn) error {
		if err := externalControl(network, address, raw); err != nil {
			return err
		}
		var optionErr error
		if err := raw.Control(func(fd uintptr) {
			optionErr = windows.SetsockoptInt(windows.Handle(fd), windows.SOL_SOCKET, soExclusiveAddrUse, 1)
		}); err != nil {
			return err
		}
		if optionErr != nil {
			return optionErr
		}
		var err error
		rule, err = g.permitRelay(uint32(*underlayV4), protocol, uint16(port), target)
		if err != nil {
			return err
		}
		reserved = false
		return windows.Closesocket(reservation)
	}
	c, err := dialer.DialContext(ctx, network, address)
	if err != nil {
		if !rule.IsZero() {
			g.releaseRelay(rule, nil)
		}
		return nil, err
	}
	return &guardedRelayConn{Conn: c, guard: g, rule: rule}, nil
}
