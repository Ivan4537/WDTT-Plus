package main

import (
	"context"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"strings"
	"testing"

	"golang.org/x/net/dns/dnsmessage"
)

func routingDNSResponse(t *testing.T, name string) dnsmessage.Message {
	t.Helper()
	return dnsmessage.Message{Header: dnsmessage.Header{ID: 42, Response: true, RecursionAvailable: true},
		Questions: []dnsmessage.Question{{Name: dnsmessage.MustNewName(name + "."), Type: dnsmessage.TypeA, Class: dnsmessage.ClassINET}}}
}
func routingSOA(zone string) dnsmessage.Resource {
	return dnsmessage.Resource{Header: dnsmessage.ResourceHeader{Name: dnsmessage.MustNewName(zone), Class: dnsmessage.ClassINET},
		Body: &dnsmessage.SOAResource{NS: dnsmessage.MustNewName("ns.example.test."), MBox: dnsmessage.MustNewName("hostmaster.example.test.")}}
}
func routingA(name string) dnsmessage.Resource {
	return dnsmessage.Resource{Header: dnsmessage.ResourceHeader{Name: dnsmessage.MustNewName(name), Class: dnsmessage.ClassINET},
		Body: &dnsmessage.AResource{A: [4]byte{192, 0, 2, 10}}}
}
func routingCNAME(name, next string) dnsmessage.Resource {
	return dnsmessage.Resource{Header: dnsmessage.ResourceHeader{Name: dnsmessage.MustNewName(name), Class: dnsmessage.ClassINET},
		Body: &dnsmessage.CNAMEResource{CNAME: dnsmessage.MustNewName(next)}}
}

func TestRoutingDNSDistinguishesConfirmedNODATAFromFailures(t *testing.T) {
	for _, kind := range []string{"nodata", "nxdomain", "servfail", "empty", "referral", "unrelated_soa", "wrong_id", "wrong_question", "truncated"} {
		t.Run(kind, func(t *testing.T) {
			message := routingDNSResponse(t, "video.example.test")
			message.Authorities = []dnsmessage.Resource{routingSOA("example.test.")}
			switch kind {
			case "nxdomain":
				message.RCode = dnsmessage.RCodeNameError
			case "servfail":
				message.RCode = dnsmessage.RCodeServerFailure
			case "empty":
				message.Authorities = nil
			case "referral":
				message.Authorities = []dnsmessage.Resource{{Header: dnsmessage.ResourceHeader{Name: dnsmessage.MustNewName("example.test."), Class: dnsmessage.ClassINET}, Body: &dnsmessage.NSResource{NS: dnsmessage.MustNewName("ns.example.test.")}}}
			case "unrelated_soa":
				message.Authorities = []dnsmessage.Resource{routingSOA("unrelated.test.")}
			case "wrong_id":
				message.ID++
			case "wrong_question":
				message.Questions[0].Name = dnsmessage.MustNewName("unrelated.test.")
			case "truncated":
				message.Truncated = true
			}
			packet, err := message.Pack()
			if err != nil {
				t.Fatal(err)
			}
			_, _, err = parseRoutingDNS(packet, 42, "video.example.test")
			if err == nil || errors.Is(err, errRoutingNoIPv4) != (kind == "nodata") {
				t.Fatalf("kind=%s error=%v", kind, err)
			}
			if kind == "nxdomain" && routingFailureCode(err) != "not_found" {
				t.Fatal(err)
			}
		})
	}
}

func TestRoutingDNSFollowsOnlyTheRequestedCNAMEChain(t *testing.T) {
	message := routingDNSResponse(t, "video.example.test")
	message.Answers = []dnsmessage.Resource{routingA("unrelated.test."), routingCNAME("video.example.test.", "cdn.example.test."), routingA("cdn.example.test.")}
	packet, err := message.Pack()
	if err != nil {
		t.Fatal(err)
	}
	addresses, next, err := parseRoutingDNS(packet, 42, "video.example.test")
	if err != nil || next != "" || len(addresses) != 1 || addresses[0] != netip.MustParseAddr("192.0.2.10") {
		t.Fatal(addresses, next, err)
	}
	message.Answers = message.Answers[:2]
	packet, _ = message.Pack()
	addresses, next, err = parseRoutingDNS(packet, 42, "video.example.test")
	if err != nil || len(addresses) != 0 || next != "cdn.example.test" {
		t.Fatal(addresses, next, err)
	}
	message.Authorities = []dnsmessage.Resource{routingSOA("example.test.")}
	packet, _ = message.Pack()
	_, _, err = parseRoutingDNS(packet, 42, "video.example.test")
	if !errors.Is(err, errRoutingNoIPv4) {
		t.Fatal(err)
	}
	message.Answers = append(message.Answers, routingCNAME("cdn.example.test.", "video.example.test."))
	packet, _ = message.Pack()
	_, _, err = parseRoutingDNS(packet, 42, "video.example.test")
	if err == nil || errors.Is(err, errRoutingNoIPv4) {
		t.Fatal("CNAME loop accepted as NODATA", err)
	}
}

func TestRoutingDNSTruncatedUDPRetriesTCPOnTheSameResolver(t *testing.T) {
	var networks []string
	dial := func(_ context.Context, network, address string) (net.Conn, error) {
		if address != "192.0.2.53:53" {
			t.Errorf("unexpected resolver %s", address)
		}
		networks = append(networks, network)
		client, server := net.Pipe()
		go func() {
			defer server.Close()
			query := make([]byte, 4096)
			var n int
			if network == "tcp4" {
				var size [2]byte
				if _, err := io.ReadFull(server, size[:]); err != nil {
					return
				}
				n = int(binary.BigEndian.Uint16(size[:]))
				if _, err := io.ReadFull(server, query[:n]); err != nil {
					return
				}
			} else {
				n, _ = server.Read(query)
			}
			var request dnsmessage.Message
			if request.Unpack(query[:n]) != nil {
				return
			}
			response := dnsmessage.Message{Header: dnsmessage.Header{ID: request.ID, Response: true}, Questions: request.Questions}
			if network == "udp4" {
				response.Truncated = true
			} else {
				response.Answers = []dnsmessage.Resource{routingA(request.Questions[0].Name.String())}
			}
			packet, _ := response.Pack()
			if network == "tcp4" {
				packet = append(binary.BigEndian.AppendUint16(nil, uint16(len(packet))), packet...)
			}
			server.Write(packet)
		}()
		return client, nil
	}
	addresses, err := lookupRoutingIPv4(context.Background(), "video.example.test", "192.0.2.53:53", dial)
	if err != nil || len(addresses) != 1 || strings.Join(networks, ",") != "udp4,tcp4" {
		t.Fatal(addresses, networks, err)
	}
}

func TestRoutingDNSCancellationClosesPendingSocket(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	var peer net.Conn
	dial := func(context.Context, string, string) (net.Conn, error) {
		client, server := net.Pipe()
		peer = server
		go func() { defer server.Close(); buffer := make([]byte, 4096); server.Read(buffer); cancel() }()
		return client, nil
	}
	_, err := lookupRoutingIPv4(ctx, "video.example.test", "192.0.2.53:53", dial)
	if peer != nil {
		peer.Close()
	}
	if !errors.Is(err, context.Canceled) {
		t.Fatal(err)
	}
}
