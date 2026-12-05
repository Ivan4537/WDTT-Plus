package main

import (
	"context"
	"encoding/binary"
	"io"
	"net"
	"net/netip"
	"os"
	"testing"
	"time"

	"go4.org/netipx"

	"golang.zx2c4.com/wireguard/tun"
	"gvisor.dev/gvisor/pkg/buffer"
	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/link/channel"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
)

func TestApplicationRoutingPolicy(t *testing.T) {
	for _, mode := range []string{"exclude", "include"} {
		policy := &applicationRouting{Mode: mode, Paths: []string{`C:\Programs\Chosen.exe`}}
		if err := validateApplicationRouting(policy); err != nil {
			t.Fatal(err)
		}
		if applicationDirect(policy, "") {
			t.Fatal("unknown owner bypassed VPN")
		}
		if applicationDirect(policy, `c:\programs\chosen.EXE`) != (mode == "exclude") {
			t.Fatal("selected application policy")
		}
		if applicationDirect(policy, `C:\Other\Chosen.exe`) != (mode == "include") {
			t.Fatal("base name must not match")
		}
	}
	for _, path := range []string{`Chosen.exe`, `C:\..\Chosen.exe`, `C:\Programs\Chosen.exe:stream`, `\\host\Chosen.exe`, `C:\Programs\*\Chosen.exe`} {
		if validateApplicationRouting(&applicationRouting{Mode: "exclude", Paths: []string{path}}) == nil {
			t.Fatalf("accepted invalid path %q", path)
		}
	}
}

func TestCombinedApplicationAndAddressPolicies(t *testing.T) {
	for _, addressMode := range []string{"include", "exclude"} {
		for _, appMode := range []string{"include", "exclude"} {
			policy := &applicationRouting{Mode: appMode, Paths: []string{`C:\Programs\Chosen.exe`}}
			prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: addressMode, Rules: []string{"192.0.2.0/24"}, Applications: policy}, nil, nil)
			if err != nil {
				t.Fatal(err)
			}
			var builder netipx.IPSetBuilder
			for _, prefix := range prefixes {
				builder.AddPrefix(prefix)
			}
			selected, err := builder.IPSet()
			if err != nil {
				t.Fatal(err)
			}
			for _, owner := range []string{`C:\Programs\Chosen.exe`, `C:\Other.exe`, ""} {
				for _, address := range []string{"192.0.2.1", "198.51.100.1"} {
					flow := applicationFlow{Protocol: 17, Target: netip.AddrPortFrom(netip.MustParseAddr(address), 443)}
					bridge := &applicationTunnel{policy: policy, destinations: selected, owner: func(applicationFlow) string { return owner }}
					appVPN := owner == `C:\Programs\Chosen.exe` && appMode == "include" || owner != `C:\Programs\Chosen.exe` && appMode == "exclude"
					addressVPN := address == "192.0.2.1" && addressMode == "include" || address != "192.0.2.1" && addressMode == "exclude"
					wantDirect := owner != "" && !(appVPN && addressVPN)
					if bridge.classify(flow) != wantDirect {
						t.Fatalf("address=%s app=%s owner=%q target=%s", addressMode, appMode, owner, address)
					}
				}
			}
		}
	}
}

func TestApplicationTCPDecisionDoesNotChangeMidstream(t *testing.T) {
	path := ""
	bridge := &applicationTunnel{policy: &applicationRouting{Mode: "exclude", Paths: []string{`C:\Programs\Chosen.exe`}}, owner: func(applicationFlow) string { return path }, decisions: make(map[applicationFlow]applicationFlowDecision)}
	packet := make([]byte, 40)
	packet[0] = 0x45
	packet[9] = 6
	packet[3] = 40
	packet[12] = 10
	packet[15] = 2
	packet[16] = 198
	packet[17] = 18
	packet[19] = 1
	packet[20] = 0x80
	packet[23] = 0xbb
	packet[32] = 0x50
	packet[33] = 2
	flow, ok := parseApplicationFlow(packet)
	if !ok {
		t.Fatal("test SYN invalid")
	}
	if bridge.direct(flow, packet) {
		t.Fatal("unknown owner bypass")
	}
	path = `C:\Programs\Chosen.exe`
	if bridge.direct(flow, packet) {
		t.Fatal("SYN retransmission changed route")
	}
	packet[33] = 0x10
	if bridge.direct(flow, packet) {
		t.Fatal("existing stream changed route")
	}
	packet[33] = 2
	packet[27] = 1
	if !bridge.direct(flow, packet) {
		t.Fatal("new connection did not adopt identified owner")
	}
}

func TestApplicationUDPPacketProtection(t *testing.T) {
	flow := applicationFlow{17, netip.MustParseAddrPort("198.18.0.1:443"), netip.MustParseAddrPort("10.0.0.2:32000")}
	packet := applicationUDPReply(flow, []byte("test"))
	parsed, ok := parseApplicationFlow(packet)
	if !ok || parsed.Target != flow.Source || parsed.Source != flow.Target {
		t.Fatal("packet tuple")
	}
	if applicationChecksum(packet[:20]) != 0 {
		t.Fatal("IP checksum")
	}
	for _, mutate := range []func([]byte){func(b []byte) { b[6] = 0x20 }, func(b []byte) { b[22] = 0; b[23] = 53 }, func(b []byte) { b[0] = 0x65 }, func(b []byte) { b[2] = 0xff }} {
		bad := append([]byte(nil), packet...)
		mutate(bad)
		if _, ok := parseApplicationFlow(bad); ok {
			t.Fatal("unclassified packet must stay VPN")
		}
	}
}

type applicationTestTun struct {
	input  chan []byte
	output func([]byte)
	ctx    context.Context
}

func (t *applicationTestTun) File() *os.File           { return nil }
func (t *applicationTestTun) Name() (string, error)    { return "test", nil }
func (t *applicationTestTun) MTU() (int, error)        { return 1280, nil }
func (t *applicationTestTun) Events() <-chan tun.Event { return nil }
func (t *applicationTestTun) BatchSize() int           { return 1 }
func (t *applicationTestTun) Close() error             { return nil }
func (t *applicationTestTun) Read(bufs [][]byte, sizes []int, offset int) (int, error) {
	select {
	case <-t.ctx.Done():
		return 0, io.EOF
	case packet := <-t.input:
		sizes[0] = copy(bufs[0][offset:], packet)
		return 1, nil
	}
}
func (t *applicationTestTun) Write(bufs [][]byte, offset int) (int, error) {
	for _, packet := range bufs {
		t.output(append([]byte(nil), packet[offset:]...))
	}
	return len(bufs), nil
}

func TestApplicationTunnelTCPRelay(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	go func() {
		conn, err := listener.Accept()
		if err == nil {
			defer conn.Close()
			io.Copy(conn, conn)
		}
	}()
	client := stack.New(stack.Options{NetworkProtocols: []stack.NetworkProtocolFactory{ipv4.NewProtocol}, TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol}})
	defer client.Close()
	link := channel.New(128, 1280, "")
	defer link.Close()
	client.CreateNIC(1, link)
	client.AddProtocolAddress(1, tcpip.ProtocolAddress{Protocol: ipv4.ProtocolNumber, AddressWithPrefix: tcpip.AddressWithPrefix{Address: tcpip.AddrFrom4([4]byte{10, 0, 0, 2}), PrefixLen: 32}}, stack.AddressProperties{})
	client.SetRouteTable([]tcpip.Route{{Destination: header.IPv4EmptySubnet, NIC: 1}})
	device := &applicationTestTun{input: make(chan []byte, 128), ctx: ctx, output: func(value []byte) {
		pkt := stack.NewPacketBuffer(stack.PacketBufferOptions{Payload: buffer.MakeWithData(value)})
		link.InjectInbound(ipv4.ProtocolNumber, pkt)
		pkt.DecRef()
	}}
	bridge, err := newApplicationTunnel(ctx, device, 1280, &applicationRouting{Mode: "exclude", Paths: []string{`C:\Programs\Chosen.exe`}}, []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}, func(applicationFlow) string { return `C:\Programs\Chosen.exe` }, func(ctx context.Context, network, address string) (net.Conn, error) {
		return (&net.Dialer{}).DialContext(ctx, network, listener.Addr().String())
	})
	if err != nil {
		t.Fatal(err)
	}
	defer bridge.Close()
	go func() {
		for {
			pkt := link.ReadContext(ctx)
			if pkt == nil {
				return
			}
			view := pkt.ToView()
			value := append([]byte(nil), view.AsSlice()...)
			view.Release()
			pkt.DecRef()
			select {
			case device.input <- value:
			case <-ctx.Done():
				return
			}
		}
	}()
	go func() {
		bufs := [][]byte{make([]byte, 65535)}
		for {
			if _, err := bridge.Read(bufs, make([]int, 1), 0); err != nil {
				return
			}
		}
	}()
	conn, err := gonet.DialContextTCP(ctx, client, tcpip.FullAddress{Addr: tcpip.AddrFrom4([4]byte{198, 18, 0, 1}), Port: 443}, ipv4.ProtocolNumber)
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	conn.SetDeadline(time.Now().Add(3 * time.Second))
	if _, err = conn.Write([]byte("application relay")); err != nil {
		t.Fatal(err)
	}
	reply := make([]byte, 17)
	if _, err = io.ReadFull(conn, reply); err != nil {
		t.Fatal(err)
	}
	if string(reply) != "application relay" {
		t.Fatalf("bad echo %q", reply)
	}
}

func TestApplicationTunnelUDPRelay(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	echo, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer echo.Close()
	go func() {
		buf := make([]byte, 1024)
		n, peer, err := echo.ReadFrom(buf)
		if err == nil {
			echo.WriteTo(buf[:n], peer)
		}
	}()
	output := make(chan []byte, 2)
	device := &applicationTestTun{input: make(chan []byte, 2), ctx: ctx, output: func(value []byte) { output <- value }}
	bridge, err := newApplicationTunnel(ctx, device, 1280, &applicationRouting{Mode: "exclude", Paths: []string{`C:\Programs\Chosen.exe`}}, []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}, func(applicationFlow) string { return `C:\Programs\Chosen.exe` }, func(ctx context.Context, network, address string) (net.Conn, error) {
		return (&net.Dialer{}).DialContext(ctx, network, echo.LocalAddr().String())
	})
	if err != nil {
		t.Fatal(err)
	}
	defer bridge.Close()
	flow := applicationFlow{17, netip.MustParseAddrPort("10.0.0.2:32000"), netip.MustParseAddrPort("198.18.0.1:443")}
	packet := applicationUDPReply(applicationFlow{17, flow.Target, flow.Source}, []byte("datagram"))
	device.input <- packet
	go func() { bridge.Read([][]byte{make([]byte, 65535)}, make([]int, 1), 0) }()
	select {
	case reply := <-output:
		if string(reply[28:]) != "datagram" || applicationChecksum(reply[:20]) != 0 {
			t.Fatal("invalid UDP relay reply")
		}
	case <-ctx.Done():
		t.Fatal("UDP relay timeout")
	}
}

func TestApplicationOwnerTableRequiresExactLocalSocketForSharing(t *testing.T) {
	flow := applicationFlow{17, netip.MustParseAddrPort("10.0.0.2:32000"), netip.MustParseAddrPort("198.18.0.1:443")}
	table := make([]byte, 16)
	binary.LittleEndian.PutUint32(table, 1)
	binary.BigEndian.PutUint16(table[8:], 32000)
	binary.LittleEndian.PutUint32(table[12:], 321)
	if pid, ambiguous := applicationOwnerPID(table, flow, true); pid != 0 || !ambiguous {
		t.Fatal("an unrelated wildcard socket could capture hotspot UDP")
	}
	ip := flow.Source.Addr().As4()
	copy(table[4:8], ip[:])
	if pid, ambiguous := applicationOwnerPID(table, flow, true); pid != 321 || ambiguous {
		t.Fatal("exact local UDP socket was not recognized")
	}
	copy(table[4:8], []byte{192, 168, 137, 22})
	if pid, _ := applicationOwnerPID(table, flow, true); pid != 0 {
		t.Fatal("an address mismatch permitted a bypass")
	}
}

func TestApplicationOwnerTableRequiresMatchingOpeningTCPFlowForSharing(t *testing.T) {
	flow := applicationFlow{6, netip.MustParseAddrPort("10.0.0.2:32000"), netip.MustParseAddrPort("198.18.0.1:443")}
	table := make([]byte, 28)
	binary.LittleEndian.PutUint32(table, 1)
	local, remote := flow.Source.Addr().As4(), flow.Target.Addr().As4()
	copy(table[8:12], local[:])
	binary.BigEndian.PutUint16(table[12:], flow.Source.Port())
	copy(table[16:20], remote[:])
	binary.BigEndian.PutUint16(table[20:], flow.Target.Port())
	binary.LittleEndian.PutUint32(table[24:], 321)
	if pid, _ := applicationOwnerPID(table, flow, true); pid != 0 {
		t.Fatal("a non-opening socket permitted bypass")
	}
	binary.LittleEndian.PutUint32(table[4:], mibTCPStateSynSent)
	if pid, ambiguous := applicationOwnerPID(table, flow, true); pid != 321 || ambiguous {
		t.Fatal("opening local TCP socket was not recognized")
	}
	flow.Target = netip.MustParseAddrPort("198.18.0.2:443")
	if pid, _ := applicationOwnerPID(table, flow, true); pid != 0 {
		t.Fatal("a different peer permitted bypass")
	}
}

func TestApplicationOwnerTableRejectsAmbiguousPorts(t *testing.T) {
	flow := applicationFlow{17, netip.MustParseAddrPort("10.0.0.2:32000"), netip.MustParseAddrPort("198.18.0.1:443")}
	table := make([]byte, 28)
	binary.LittleEndian.PutUint32(table, 2)
	for _, offset := range []int{4, 16} {
		binary.BigEndian.PutUint16(table[offset+4:], 32000)
		binary.LittleEndian.PutUint32(table[offset+8:], 321)
	}
	if pid, ambiguous := applicationOwnerPID(table, flow, false); pid != 321 || ambiguous {
		t.Fatal("same owner bind")
	}
	binary.LittleEndian.PutUint32(table[24:], 322)
	if pid, ambiguous := applicationOwnerPID(table, flow, false); pid != 0 || !ambiguous {
		t.Fatal("ambiguous UDP ownership allowed bypass")
	}
	for length := 0; length < 28; length++ {
		if pid, _ := applicationOwnerPID(table[:length], flow, false); pid != 0 {
			t.Fatal("truncated table")
		}
	}
}
