package main

import (
	"net/netip"
	"reflect"
	"testing"
)

func TestMobileHostAcceptsHostRulesWithAnIndependentHotspot(t *testing.T) {
	for _, tc := range []struct {
		r     systemRouting
		valid bool
	}{
		{systemRouting{Mode: "all", MobileHotspot: true, MobileHostVPN: true}, true},
		{systemRouting{Mode: "all", MobileHostVPN: true}, false},
		{systemRouting{Mode: "all", MobileHotspot: true}, false},
		{systemRouting{Mode: "include", DNS: "1.0.0.1", Rules: []string{"203.0.113.0/24"}, MobileHotspot: true, MobileHostVPN: true}, true},
		{systemRouting{Mode: "exclude", Rules: []string{"example.org"}, MobileHotspot: true, MobileHostVPN: true,
			Applications: &applicationRouting{Mode: "include", Paths: []string{`C:\Apps\browser.exe`}}}, true},
		{systemRouting{Mode: "all", MobileHotspot: true, MobileHostVPN: true,
			Applications: &applicationRouting{Mode: "exclude", Paths: []string{`C:\Apps\browser.exe`}}}, true},
		{systemRouting{Mode: "all", MobileHotspot: true, MobileHostVPN: true, SharingInterface: "a165a15b-5bad-4a38-a31a-bb2f706216f5"}, false},
	} {
		if got := validateSystemRouting(&tc.r) == nil; got != tc.valid {
			t.Errorf("accepted %v for %+v", got, tc.r)
		}
	}
}

func TestMobileHostAcceptsAllAddressAndApplicationCombinations(t *testing.T) {
	for _, addressMode := range []string{"all", "include", "exclude"} {
		for _, applicationMode := range []string{"all", "include", "exclude"} {
			r := &systemRouting{Mode: addressMode, MobileHotspot: true, MobileHostVPN: true,
				Applications: &applicationRouting{Mode: applicationMode}}
			if addressMode != "all" {
				r.Rules = []string{"203.0.113.0/24"}
			}
			if applicationMode != "all" {
				r.Applications.Paths = []string{`C:\Apps\browser.exe`}
			}
			if err := validateSystemRouting(r); err != nil {
				t.Errorf("%s/%s: %v", addressMode, applicationMode, err)
			}
		}
	}
}

func TestMobileHostRoutesKeepHotspotFallbackSeparate(t *testing.T) {
	parse := netip.MustParsePrefix
	dns := []netip.Addr{netip.MustParseAddr("1.0.0.1")}
	host := []netip.Prefix{parse("1.0.0.1/32"), parse("203.0.113.0/24"), parse("198.51.100.0/24")}
	if actual := mobileHostRoutes(host, dns); !reflect.DeepEqual(actual, host[1:]) {
		t.Fatalf("split host routes: %v", actual)
	}
	expected := []netip.Prefix{parse("0.0.0.0/1"), parse("128.0.0.0/1")}
	if actual := mobileHostRoutes([]netip.Prefix{parse("0.0.0.0/0")}, dns); !reflect.DeepEqual(actual, expected) {
		t.Fatalf("full host routes: %v", actual)
	}
}

func TestMobileHotspotLeavesHostDefaultIntact(t *testing.T) {
	r := &systemRouting{Mode: "include", DNS: "1.0.0.1", Rules: []string{"1.0.0.1/32"}, MobileHotspot: true}
	if err := validateSystemRouting(r); err != nil {
		t.Fatal(err)
	}
	for _, rule := range []string{"0.0.0.0/0", "1.1.1.1/32", "example.com"} {
		r.Rules = []string{rule}
		if validateSystemRouting(r) == nil {
			t.Fatalf("accepted host policy %q", rule)
		}
	}
}
