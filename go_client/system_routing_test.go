package main

import (
	"context"
	"errors"
	"fmt"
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

func TestRoutingConfirmedNoIPv4DoesNotDiscardOtherRules(t *testing.T) {
	for _, mode := range []string{"include", "exclude"} {
		var events []routingDiagnostic
		prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: mode, Rules: []string{"working.example.test", "empty.example.test"}}, nil,
			func(_ context.Context, domain string) ([]netip.Addr, error) {
				if domain == "empty.example.test" {
					return nil, errRoutingNoIPv4
				}
				return []netip.Addr{netip.MustParseAddr("192.0.2.10")}, nil
			}, func(event routingDiagnostic) { events = append(events, event) })
		if err != nil || len(prefixes) == 0 {
			t.Fatal(mode, prefixes, err)
		}
		if hostPrefixesContain(prefixes, "192.0.2.10") != (mode == "include") {
			t.Fatal("working rule changed")
		}
		if events[1].Code != "no_ipv4" || events[len(events)-1].Skipped != 1 || events[len(events)-1].Routes != len(prefixes) {
			t.Fatal(events)
		}
	}
}

func TestRoutingNoWorkingRulesNeverBecomesFullVPNOrDNSOnly(t *testing.T) {
	for _, mode := range []string{"include", "exclude"} {
		prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: mode, Rules: []string{"empty.example.test"}}, []netip.Addr{netip.MustParseAddr("9.9.9.9")},
			func(context.Context, string) ([]netip.Addr, error) { return nil, errRoutingNoIPv4 })
		var failure *routingFailure
		if prefixes != nil || !errors.As(err, &failure) || failure.Code != "empty_rules" {
			t.Fatal(mode, prefixes, err)
		}
	}
}

func TestRoutingDNSFailuresRemainAtomicAndIdentifyTheRule(t *testing.T) {
	for _, kind := range []string{"timeout", "not_found", "dns_error", "empty", "address_limit"} {
		t.Run(kind, func(t *testing.T) {
			prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: "include", Rules: []string{"working.example.test", "broken.example.test"}}, nil,
				func(_ context.Context, domain string) ([]netip.Addr, error) {
					if domain == "working.example.test" {
						return []netip.Addr{netip.MustParseAddr("192.0.2.10")}, nil
					}
					if kind == "empty" {
						return nil, nil
					}
					if kind == "address_limit" {
						return make([]netip.Addr, 65), nil
					}
					return nil, &routingFailure{Code: kind}
				})
			var failure *routingFailure
			if prefixes != nil || !errors.As(err, &failure) || failure.Domain != "broken.example.test" {
				t.Fatal(prefixes, err)
			}
			want := kind
			if kind == "empty" {
				want = "dns_error"
			}
			if failure.Code != want {
				t.Fatal(failure)
			}
		})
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

func TestRoutingAggregateRouteLimitIsAtomicAndReported(t *testing.T) {
	rules := make([]string, 128)
	answers := make(map[string][]netip.Addr)
	for i := range rules {
		rules[i] = fmt.Sprintf("d%d.example.test", i)
		for j := 0; j < 64; j++ {
			answers[rules[i]] = append(answers[rules[i]], netip.AddrFrom4([4]byte{198, 18, byte(i), byte(2*j + 1)}))
		}
	}
	var plan routingDiagnostic
	prefixes, err := systemRoutePrefixes(context.Background(), &systemRouting{Mode: "include", Rules: rules},
		[]netip.Addr{netip.MustParseAddr("9.9.9.9")},
		func(_ context.Context, domain string) ([]netip.Addr, error) { return answers[domain], nil },
		func(report routingDiagnostic) {
			if report.Code == "plan" {
				plan = report
			}
		})
	var failure *routingFailure
	if prefixes != nil || !errors.As(err, &failure) || failure.Code != "route_limit" || failure.Count != 8193 {
		t.Fatalf("prefixes=%d error=%v", len(prefixes), err)
	}
	if plan.Addresses != 8192 || plan.Routes != failure.Count || plan.Skipped != 0 {
		t.Fatal(plan)
	}
}
