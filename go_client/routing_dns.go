package main

import (
	"context"
	"crypto/rand"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"strings"
	"time"

	"golang.org/x/net/dns/dnsmessage"
)

// Only a complete NOERROR response with a relevant SOA proves NODATA. In
// particular, net.DNSError.IsNotFound also covers NXDOMAIN and is not proof.
var errRoutingNoIPv4 = errors.New("DNS confirmed no IPv4 records")

type routingFailure struct {
	Code, Domain string
	Count        int
}

func (e *routingFailure) Error() string { return "routing " + e.Code + ": " + e.Domain }

func routingFailureCode(err error) string {
	var failure *routingFailure
	if errors.As(err, &failure) {
		return failure.Code
	}
	var network net.Error
	if errors.Is(err, context.DeadlineExceeded) || errors.As(err, &network) && network.Timeout() {
		return "timeout"
	}
	return "dns_error"
}

type routingDNSDial func(context.Context, string, string) (net.Conn, error)

// Use the very same selected physical DNS/interface as the Windows resolver;
// never introduce a public resolver or a route through another VPN here.
func lookupRoutingIPv4(ctx context.Context, domain, server string, dial routingDNSDial) ([]netip.Addr, error) {
	current := strings.ToLower(strings.TrimSuffix(domain, "."))
	seen := make(map[string]bool)
	for depth := 0; depth < 16; depth++ {
		if seen[current] {
			return nil, &routingFailure{Code: "dns_error"}
		}
		seen[current] = true
		name, err := dnsmessage.NewName(current + ".")
		if err != nil {
			return nil, &routingFailure{Code: "dns_error"}
		}
		var random [2]byte
		if _, err = rand.Read(random[:]); err != nil {
			return nil, err
		}
		id := binary.BigEndian.Uint16(random[:])
		query, err := (&dnsmessage.Message{Header: dnsmessage.Header{ID: id, RecursionDesired: true},
			Questions: []dnsmessage.Question{{Name: name, Type: dnsmessage.TypeA, Class: dnsmessage.ClassINET}}}).Pack()
		if err != nil {
			return nil, err
		}
		response, err := exchangeRoutingDNS(ctx, server, query, false, dial)
		if err != nil {
			return nil, err
		}
		var parser dnsmessage.Parser
		header, err := parser.Start(response)
		if err != nil || header.ID != id || !header.Response || header.OpCode != 0 {
			return nil, &routingFailure{Code: "dns_error"}
		}
		if header.Truncated {
			response, err = exchangeRoutingDNS(ctx, server, query, true, dial)
			if err != nil {
				return nil, err
			}
		}
		addresses, next, err := parseRoutingDNS(response, id, current)
		if err != nil || len(addresses) != 0 {
			return addresses, err
		}
		current = next
	}
	return nil, &routingFailure{Code: "dns_error"}
}

func exchangeRoutingDNS(ctx context.Context, server string, query []byte, tcp bool, dial routingDNSDial) ([]byte, error) {
	network := "udp4"
	if tcp {
		network = "tcp4"
	}
	var last error
	for attempt := 0; attempt < 2; attempt++ {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		conn, err := dial(ctx, network, server)
		if err != nil {
			return nil, err
		}
		stop := context.AfterFunc(ctx, func() { conn.Close() })
		deadline := time.Now().Add(3 * time.Second)
		if until, ok := ctx.Deadline(); ok && until.Before(deadline) {
			deadline = until
		}
		err = conn.SetDeadline(deadline)
		packet := query
		if tcp {
			packet = binary.BigEndian.AppendUint16(nil, uint16(len(query)))
			packet = append(packet, query...)
		}
		if err == nil {
			var written int
			written, err = conn.Write(packet)
			if err == nil && written != len(packet) {
				err = io.ErrShortWrite
			}
		}
		var response []byte
		if err == nil && tcp {
			var size [2]byte
			_, err = io.ReadFull(conn, size[:])
			if err == nil {
				response = make([]byte, binary.BigEndian.Uint16(size[:]))
				_, err = io.ReadFull(conn, response)
			}
		} else if err == nil {
			response = make([]byte, 65535)
			var count int
			count, err = conn.Read(response)
			response = response[:count]
		}
		stop()
		conn.Close()
		if ctx.Err() != nil {
			return nil, ctx.Err()
		}
		if err == nil {
			return response, nil
		}
		last = err
		if routingFailureCode(err) != "timeout" || tcp {
			break
		}
	}
	return nil, last
}

func parseRoutingDNS(packet []byte, id uint16, domain string) ([]netip.Addr, string, error) {
	bad := &routingFailure{Code: "dns_error"}
	var message dnsmessage.Message
	if message.Unpack(packet) != nil || message.ID != id || !message.Response || message.Truncated || message.OpCode != 0 ||
		len(message.Questions) != 1 || message.Questions[0].Type != dnsmessage.TypeA || message.Questions[0].Class != dnsmessage.ClassINET ||
		!strings.EqualFold(message.Questions[0].Name.String(), domain+".") {
		return nil, "", bad
	}
	if message.RCode == dnsmessage.RCodeNameError {
		return nil, "", &routingFailure{Code: "not_found"}
	}
	if message.RCode != dnsmessage.RCodeSuccess {
		return nil, "", bad
	}
	current := domain + "."
	seen := make(map[string]bool)
	complete := false
	for depth := 0; depth < 16; depth++ {
		if seen[current] {
			return nil, "", bad
		}
		seen[current] = true
		var addresses []netip.Addr
		next := ""
		for _, answer := range message.Answers {
			if answer.Header.Class != dnsmessage.ClassINET || !strings.EqualFold(answer.Header.Name.String(), current) {
				continue
			}
			switch body := answer.Body.(type) {
			case *dnsmessage.AResource:
				addresses = append(addresses, netip.AddrFrom4(body.A))
			case *dnsmessage.CNAMEResource:
				target := strings.ToLower(body.CNAME.String())
				if next != "" && next != target {
					return nil, "", bad
				}
				next = target
			}
		}
		if len(addresses) != 0 {
			if next != "" {
				return nil, "", bad
			}
			return addresses, "", nil
		}
		if next == "" {
			complete = true
			break
		}
		current = next
	}
	if !complete {
		return nil, "", bad
	}
	for _, authority := range message.Authorities {
		zone := strings.ToLower(authority.Header.Name.String())
		if _, ok := authority.Body.(*dnsmessage.SOAResource); ok && authority.Header.Class == dnsmessage.ClassINET &&
			(zone == "." || current == zone || strings.HasSuffix(current, "."+zone)) {
			return nil, "", errRoutingNoIPv4
		}
	}
	if current != domain+"." {
		_, next, err := routingRule(strings.TrimSuffix(current, "."))
		if err == nil && next != "" {
			return nil, next, nil
		}
	}
	return nil, "", bad
}
