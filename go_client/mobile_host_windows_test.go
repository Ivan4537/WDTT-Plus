package main

import (
	"context"
	"net/netip"
	"os"
	"strconv"
	"testing"
	"time"
)

func TestMobileDNSRefusesUnboundProbe(t *testing.T) {
	if verifyMobileDNS(context.Background(), 0, netip.MustParseAddr("192.0.2.2"), []netip.Addr{netip.MustParseAddr("192.0.2.3")}, true) == nil {
		t.Fatal("missing interface accepted")
	}
}

// Optional native check on a selected laboratory NIC. No routes, adapters or
// DNS settings are changed. An already cancelled attempt must also finish promptly.
func TestMobileDNSOnSelectedWindowsInterface(t *testing.T) {
	value := os.Getenv("WDTT_TEST_MOBILE_DNS_IFINDEX")
	if value == "" {
		t.Skip("no test interface selected")
	}
	i, err := strconv.ParseUint(value, 10, 24)
	if err != nil {
		t.Fatal(err)
	}
	source := netip.MustParseAddr(os.Getenv("WDTT_TEST_MOBILE_DNS_SOURCE"))
	servers := []netip.Addr{netip.MustParseAddr(os.Getenv("WDTT_TEST_MOBILE_DNS_SERVER"))}
	if err := verifyMobileDNS(context.Background(), uint32(i), source, servers, true); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	start := time.Now()
	if verifyMobileDNS(ctx, uint32(i), source, servers, true) == nil || time.Since(start) > time.Second {
		t.Fatal("cancellation ignored")
	}
}
