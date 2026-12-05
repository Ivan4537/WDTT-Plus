package main

import (
	"context"
	"errors"
	"net/netip"
	"reflect"
	"testing"
)

func TestRoutingRangeAndMaskedCIDR(t *testing.T) {
	prefixes, _, err := routingRule("192.0.2.1-192.0.2.6")
	if err != nil {
		t.Fatal(err)
	}
	var result []string
	for _, prefix := range prefixes {
		result = append(result, prefix.String())
	}
	if !reflect.DeepEqual(result, []string{"192.0.2.1/32", "192.0.2.2/31", "192.0.2.4/31", "192.0.2.6/32"}) {
		t.Fatal(result)
	}
	prefixes, _, err = routingRule("192.0.2.55/24")
	if err != nil || prefixes[0].String() != "192.0.2.0/24" {
		t.Fatal(prefixes, err)
	}
}
func TestRoutingRejectsInvalidInputs(t *testing.T) {
	for _, input := range []string{"", "1.2.3", "192.168.01.1", "192.0.2.1/33", "192.0.2.9-192.0.2.1", "*.example.com", "https://example.com", "example.com/path", "-example.com", "example..com", "::1", "example.com\n"} {
		if _, _, err := routingRule(input); err == nil {
			t.Errorf("accepted %q", input)
		}
	}
}
func TestRoutingIncludeExcludeAndDNSProtection(t *testing.T) {
	for _, mode := range []string{"include", "exclude"} {
		prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: mode, Rules: []string{"192.0.2.0/24", "example.com"}}, []netip.Addr{netip.MustParseAddr("192.0.2.53")}, func(context.Context, string) ([]netip.Addr, error) {
			return []netip.Addr{netip.MustParseAddr("198.51.100.10")}, nil
		})
		if err != nil {
			t.Fatal(err)
		}
		contains := func(value string) bool {
			address := netip.MustParseAddr(value)
			for _, prefix := range prefixes {
				if prefix.Contains(address) {
					return true
				}
			}
			return false
		}
		if !contains("192.0.2.53") {
			t.Fatal("DNS escaped VPN")
		}
		if contains("192.0.2.1") != (mode == "include") || contains("198.51.100.10") != (mode == "include") || contains("203.0.113.10") != (mode == "exclude") {
			t.Fatal(prefixes)
		}
	}
}
func TestRoutingUnresolvedDomainIsNotSilentBypass(t *testing.T) {
	_, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: "include", Rules: []string{"example.com"}}, nil, func(context.Context, string) ([]netip.Addr, error) { return nil, errors.New("synthetic network error") })
	if err == nil {
		t.Fatal("unresolved domain accepted")
	}
}
func TestRoutingEmptyListMatchesAndroidFullIPv4(t *testing.T) {
	for _, mode := range []string{"all", "include", "exclude"} {
		prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: mode}, nil, nil)
		if err != nil || len(prefixes) != 1 || prefixes[0].String() != "0.0.0.0/0" {
			t.Fatal(prefixes, err)
		}
	}
}
