package main

import (
	"bytes"
	"context"
	"io"
	"net"
	"net/netip"
	"sync"

	"golang.zx2c4.com/wireguard/conn"
)

// Only the embedded WireGuard device and its dispatcher share these datagrams.
// The public transport keeps using its selected physical interface.
type relayPacketIO interface {
	ReadFrom([]byte) (int, net.Addr, error)
	WriteTo([]byte, net.Addr) (int, error)
}

type relayBinding struct {
	receive chan []byte
	done    chan struct{}
}

type embeddedRelay struct {
	ctx      context.Context
	address  *net.UDPAddr
	endpoint conn.StdNetEndpoint
	upstream chan []byte
	mu       sync.RWMutex
	binding  *relayBinding
}

func newEmbeddedRelay(ctx context.Context, addr netip.AddrPort) *embeddedRelay {
	return &embeddedRelay{
		ctx: ctx, address: net.UDPAddrFromAddrPort(addr),
		endpoint: conn.StdNetEndpoint{AddrPort: addr}, upstream: make(chan []byte),
	}
}

func (r *embeddedRelay) Open(port uint16) ([]conn.ReceiveFunc, uint16, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.binding != nil {
		return nil, 0, conn.ErrBindAlreadyOpen
	}
	if r.ctx.Err() != nil {
		return nil, 0, net.ErrClosed
	}
	b := &relayBinding{receive: make(chan []byte), done: make(chan struct{})}
	r.binding = b
	receive := func(bufs [][]byte, sizes []int, endpoints []conn.Endpoint) (int, error) {
		select {
		case <-b.done:
			return 0, net.ErrClosed
		case <-r.ctx.Done():
			return 0, net.ErrClosed
		case packet := <-b.receive:
			if len(bufs[0]) < len(packet) {
				return 0, io.ErrShortBuffer
			}
			sizes[0] = copy(bufs[0], packet)
			endpoints[0] = &r.endpoint
			return 1, nil
		}
	}
	if port == 0 {
		port = r.endpoint.Port()
	}
	return []conn.ReceiveFunc{receive}, port, nil
}

func (r *embeddedRelay) Close() error {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.binding != nil {
		close(r.binding.done)
		r.binding = nil
	}
	return nil
}

func (r *embeddedRelay) current() *relayBinding {
	r.mu.RLock()
	defer r.mu.RUnlock()
	return r.binding
}

func (r *embeddedRelay) ParseEndpoint(s string) (conn.Endpoint, error) {
	addr, err := netip.ParseAddrPort(s)
	if err != nil || addr != r.endpoint.AddrPort {
		return nil, conn.ErrWrongEndpointType
	}
	return &r.endpoint, nil
}

func (r *embeddedRelay) BatchSize() int       { return 1 }
func (r *embeddedRelay) SetMark(uint32) error { return nil }

func (r *embeddedRelay) Send(bufs [][]byte, ep conn.Endpoint) error {
	if ep != &r.endpoint {
		return conn.ErrWrongEndpointType
	}
	b := r.current()
	if b == nil {
		return net.ErrClosed
	}
	for _, packet := range bufs {
		select {
		case <-r.ctx.Done():
			return net.ErrClosed
		case <-b.done:
			return net.ErrClosed
		case r.upstream <- bytes.Clone(packet):
		}
	}
	return nil
}

func (r *embeddedRelay) ReadFrom(buf []byte) (int, net.Addr, error) {
	select {
	case <-r.ctx.Done():
		return 0, nil, net.ErrClosed
	case packet := <-r.upstream:
		if len(buf) < len(packet) {
			return 0, nil, io.ErrShortBuffer
		}
		return copy(buf, packet), r.address, nil
	}
}

func (r *embeddedRelay) WriteTo(packet []byte, _ net.Addr) (int, error) {
	b := r.current()
	if b == nil {
		return 0, net.ErrClosed
	}
	select {
	case <-r.ctx.Done():
		return 0, net.ErrClosed
	case <-b.done:
		return 0, net.ErrClosed
	case b.receive <- bytes.Clone(packet):
		return len(packet), nil
	}
}
