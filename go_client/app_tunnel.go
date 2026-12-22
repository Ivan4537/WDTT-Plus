package main

import (
	"context"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"sync"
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
	"gvisor.dev/gvisor/pkg/waiter"
)

// Only explicitly classified IPv4 TCP/UDP bypass WireGuard. The direct relay
// belongs to the service child and uses its existing bound underlay dialer.
// No global app/firewall exemption or localhost proxy is opened.
type applicationTunnel struct {
	tun.Device
	ctx          context.Context
	cancel       context.CancelFunc
	policy       *applicationRouting
	destinations *netipx.IPSet
	owner        func(applicationFlow) string
	dial         func(context.Context, string, string) (net.Conn, error)
	stack        *stack.Stack
	link         *channel.Endpoint
	writeMu      sync.Mutex
	mu           sync.Mutex
	connections  map[net.Conn]struct{}
	udp          map[applicationFlow]chan []byte
	slots        chan struct{}
	once         sync.Once
	decisions    map[applicationFlow]applicationFlowDecision
	timestamps   applicationTCPGuard
}

type applicationFlowDecision struct {
	direct   bool
	sequence uint32
	seen     time.Time
}

func (t *applicationTunnel) direct(flow applicationFlow, packet []byte) bool {
	if flow.Protocol != 6 {
		return t.classify(flow)
	}
	offset := int(packet[0]&15) * 4
	syn := packet[offset+13]&0x12 == 2
	sequence := binary.BigEndian.Uint32(packet[offset+4 : offset+8])
	now := time.Now()
	decision, exists := t.decisions[flow]
	if exists && syn && sequence != decision.sequence {
		exists = false
	}
	if !exists {
		if len(t.decisions) >= 8192 {
			for key, previous := range t.decisions {
				if now.Sub(previous.seen) > 5*time.Minute {
					delete(t.decisions, key)
				}
			}
			if len(t.decisions) >= 8192 {
				return false
			}
		}
		// Existing TCP connections and unresolved SYNs stay protected. A later
		// owner-table refresh must not move an established stream mid-flight.
		decision = applicationFlowDecision{direct: syn && t.classify(flow), sequence: sequence}
	}
	decision.seen = now
	t.decisions[flow] = decision
	return decision.direct
}

func (t *applicationTunnel) classify(flow applicationFlow) bool {
	path := t.owner(flow)
	// Do not move system/unidentified traffic off the protected route, even
	// when an address is excluded. DNS/fragments never reach this classifier.
	if path == "" {
		return false
	}
	return t.destinations != nil && !t.destinations.Contains(flow.Target.Addr()) || applicationDirect(t.policy, path)
}

func newApplicationTunnel(ctx context.Context, device tun.Device, mtu int, policy *applicationRouting, prefixes []netip.Prefix, owner func(applicationFlow) string, dial func(context.Context, string, string) (net.Conn, error)) (*applicationTunnel, error) {
	if err := validateApplicationRouting(policy); err != nil {
		return nil, err
	}
	if len(prefixes) == 0 || len(prefixes) > 4096 {
		return nil, errors.New("invalid application address policy")
	}
	var selected netipx.IPSetBuilder
	for _, prefix := range prefixes {
		if !prefix.IsValid() || !prefix.Addr().Is4() {
			return nil, errors.New("invalid application address prefix")
		}
		selected.AddPrefix(prefix)
	}
	destinations, err := selected.IPSet()
	if err != nil {
		return nil, err
	}
	ctx, cancel := context.WithCancel(ctx)
	t := &applicationTunnel{Device: device, ctx: ctx, cancel: cancel, policy: policy, destinations: destinations, owner: owner, dial: dial,
		connections: make(map[net.Conn]struct{}), udp: make(map[applicationFlow]chan []byte), slots: make(chan struct{}, 512), decisions: make(map[applicationFlow]applicationFlowDecision)}
	t.stack = stack.New(stack.Options{NetworkProtocols: []stack.NetworkProtocolFactory{ipv4.NewProtocol}, TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol}})
	t.link = channel.New(256, uint32(mtu), "")
	if err := t.stack.CreateNIC(1, t.link); err != nil {
		cancel()
		t.stack.Close()
		t.link.Close()
		return nil, errors.New("application routing interface failed")
	}
	t.stack.SetPromiscuousMode(1, true)
	t.stack.SetSpoofing(1, true)
	t.stack.SetRouteTable([]tcpip.Route{{Destination: header.IPv4EmptySubnet, NIC: 1}})
	t.stack.SetTransportProtocolHandler(tcp.ProtocolNumber, tcp.NewForwarder(t.stack, 0, 128, t.forwardTCP).HandlePacket)
	go func() {
		for {
			packet := t.link.ReadContext(ctx)
			if packet == nil {
				return
			}
			view := packet.ToView()
			_, _ = t.Write([][]byte{view.AsSlice()}, 0)
			view.Release()
			packet.DecRef()
		}
	}()
	context.AfterFunc(ctx, func() { _ = t.Close() })
	return t, nil
}

func (t *applicationTunnel) Read(bufs [][]byte, sizes []int, offset int) (int, error) {
	for {
		n, err := t.Device.Read(bufs, sizes, offset)
		kept := 0
		for i := 0; i < n; i++ {
			packet := bufs[i][offset : offset+sizes[i]]
			flow, ok := parseApplicationFlow(packet)
			if ok && t.direct(flow, packet) {
				if flow.Protocol == 17 {
					t.forwardUDP(flow, packet)
				} else {
					if accepted, ack := t.timestamps.accept(flow, packet, time.Now()); !accepted {
						if len(ack) != 0 {
							_, _ = t.Write([][]byte{ack}, 0)
						}
						continue
					}
					p := stack.NewPacketBuffer(stack.PacketBufferOptions{Payload: buffer.MakeWithData(append([]byte(nil), packet...))})
					t.link.InjectInbound(header.IPv4ProtocolNumber, p)
					p.DecRef()
				}
				continue
			}
			if kept != i {
				copy(bufs[kept][offset:], packet)
			}
			sizes[kept] = sizes[i]
			kept++
		}
		if kept > 0 || err != nil {
			return kept, err
		}
		if t.ctx.Err() != nil {
			return 0, io.EOF
		}
	}
}

func (t *applicationTunnel) Write(bufs [][]byte, offset int) (int, error) {
	t.writeMu.Lock()
	defer t.writeMu.Unlock()
	for _, packet := range bufs {
		t.timestamps.observe(packet[offset:], time.Now())
	}
	return t.Device.Write(bufs, offset)
}
func (t *applicationTunnel) remember(conn net.Conn) bool {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.ctx.Err() != nil {
		conn.Close()
		return false
	}
	t.connections[conn] = struct{}{}
	return true
}
func (t *applicationTunnel) forget(conn net.Conn) {
	conn.Close()
	t.mu.Lock()
	delete(t.connections, conn)
	t.mu.Unlock()
}

func (t *applicationTunnel) forwardTCP(request *tcp.ForwarderRequest) {
	select {
	case t.slots <- struct{}{}:
	default:
		request.Complete(true)
		return
	}
	go func() {
		defer func() { <-t.slots }()
		id := request.ID()
		ctx, cancel := context.WithTimeout(t.ctx, 15*time.Second)
		outside, err := t.dial(ctx, "tcp4", net.JoinHostPort(id.LocalAddress.String(), portString(id.LocalPort)))
		cancel()
		if err != nil {
			request.Complete(true)
			return
		}
		if !t.remember(outside) {
			request.Complete(true)
			return
		}
		defer t.forget(outside)
		var queue waiter.Queue
		endpoint, failure := request.CreateEndpoint(&queue)
		if failure != nil {
			request.Complete(true)
			return
		}
		request.Complete(false)
		inside := gonet.NewTCPConn(&queue, endpoint)
		if !t.remember(inside) {
			return
		}
		defer t.forget(inside)
		finished := make(chan struct{}, 1)
		go func() { relayApplicationStream(outside, inside); finished <- struct{}{} }()
		relayApplicationStream(inside, outside)
		<-finished
	}()
}

func portString(port uint16) string {
	var b [5]byte
	i := len(b)
	for {
		i--
		b[i] = byte(port%10) + '0'
		port /= 10
		if port == 0 {
			return string(b[i:])
		}
	}
}
func relayApplicationStream(dst, src net.Conn) {
	buf := make([]byte, 32*1024)
	for {
		src.SetReadDeadline(time.Now().Add(3 * time.Minute))
		n, err := src.Read(buf)
		if n > 0 {
			dst.SetWriteDeadline(time.Now().Add(30 * time.Second))
			if _, failure := dst.Write(buf[:n]); failure != nil {
				dst.Close()
				src.Close()
				return
			}
		}
		if err != nil {
			if err == io.EOF {
				if half, ok := dst.(interface{ CloseWrite() error }); ok {
					half.CloseWrite()
					return
				}
			}
			dst.Close()
			src.Close()
			return
		}
	}
}

func (t *applicationTunnel) forwardUDP(flow applicationFlow, packet []byte) {
	offset := int(packet[0]&15) * 4
	length := int(binary.BigEndian.Uint16(packet[offset+4 : offset+6]))
	if length < 8 || offset+length > len(packet) {
		return
	}
	payload := append([]byte(nil), packet[offset+8:offset+length]...)
	t.mu.Lock()
	ch := t.udp[flow]
	if ch == nil {
		if len(t.udp) >= 256 || t.ctx.Err() != nil {
			t.mu.Unlock()
			return
		}
		ch = make(chan []byte, 32)
		t.udp[flow] = ch
		go t.relayUDP(flow, ch)
	}
	select {
	case ch <- payload:
	default:
	}
	t.mu.Unlock()
}

func (t *applicationTunnel) relayUDP(flow applicationFlow, ch chan []byte) {
	defer func() { t.mu.Lock(); delete(t.udp, flow); t.mu.Unlock() }()
	ctx, cancel := context.WithTimeout(t.ctx, 10*time.Second)
	outside, err := t.dial(ctx, "udp4", flow.Target.String())
	cancel()
	if err != nil {
		return
	}
	if !t.remember(outside) {
		return
	}
	defer t.forget(outside)
	stop := make(chan struct{})
	go func() {
		defer close(stop)
		buf := make([]byte, 65507)
		for {
			outside.SetReadDeadline(time.Now().Add(60 * time.Second))
			n, err := outside.Read(buf)
			if err != nil {
				return
			}
			packet := applicationUDPReply(flow, buf[:n])
			if _, err = t.Write([][]byte{packet}, 0); err != nil {
				return
			}
		}
	}()
	for {
		select {
		case <-t.ctx.Done():
			return
		case <-stop:
			return
		case payload := <-ch:
			outside.SetWriteDeadline(time.Now().Add(10 * time.Second))
			if _, err = outside.Write(payload); err != nil {
				return
			}
		}
	}
}

func applicationChecksum(value []byte) uint16 {
	var sum uint32
	for len(value) >= 2 {
		sum += uint32(binary.BigEndian.Uint16(value))
		value = value[2:]
	}
	if len(value) > 0 {
		sum += uint32(value[0]) << 8
	}
	for sum>>16 != 0 {
		sum = (sum & 65535) + (sum >> 16)
	}
	return ^uint16(sum)
}
func applicationUDPReply(flow applicationFlow, payload []byte) []byte {
	packet := make([]byte, 28+len(payload))
	packet[0] = 0x45
	packet[8] = 64
	packet[9] = 17
	binary.BigEndian.PutUint16(packet[2:4], uint16(len(packet)))
	source, target := flow.Target.Addr().As4(), flow.Source.Addr().As4()
	copy(packet[12:16], source[:])
	copy(packet[16:20], target[:])
	binary.BigEndian.PutUint16(packet[10:12], applicationChecksum(packet[:20]))
	binary.BigEndian.PutUint16(packet[20:22], flow.Target.Port())
	binary.BigEndian.PutUint16(packet[22:24], flow.Source.Port())
	binary.BigEndian.PutUint16(packet[24:26], uint16(8+len(payload)))
	copy(packet[28:], payload)
	pseudo := make([]byte, 12+8+len(payload))
	copy(pseudo, packet[12:20])
	pseudo[9] = 17
	binary.BigEndian.PutUint16(pseudo[10:12], uint16(8+len(payload)))
	copy(pseudo[12:], packet[20:])
	checksum := applicationChecksum(pseudo)
	if checksum == 0 {
		checksum = 65535
	}
	binary.BigEndian.PutUint16(packet[26:28], checksum)
	return packet
}

func (t *applicationTunnel) Close() error {
	var err error
	t.once.Do(func() {
		t.cancel()
		err = t.Device.Close()
		t.mu.Lock()
		for conn := range t.connections {
			conn.Close()
		}
		t.mu.Unlock()
		t.stack.Close()
		t.link.Close()
	})
	return err
}
