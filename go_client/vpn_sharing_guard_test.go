package main

import (
	"strings"
	"testing"
)

func TestSharingGuardRejectsAmbiguousOrUnboundedCommands(t *testing.T) {
	const id = "a165a15b-5bad-4a38-a31a-bb2f706216f5"
	for _, body := range []string{
		``, `{}`, `{"interface":"` + id + `","vpn_index":-1}`,
		`{"interface":"` + id + `","vpn_index":16777216}`,
		`{"interface":"` + id + `","vpn_index":2,"release":true}`,
		`{"interface":"` + id + `","action":"delete-all"}`,
		`{"interface":"` + id + `"} {}`,
		`{"interface":"` + id + `","subnets":["0.0.0.0/0"]}`,
		`{"interface":"` + id + `","subnets":["192.168.1.5/24"]}`,
		`{"interface":"` + id + `","subnets":["203.0.113.0/24"]}`,
		`{"interface":"` + id + `","subnets":["10.0.0.0/8"]}`,
		`{"interface":"` + id + `","subnets":["fd00::/64"]}`,
		`{"interface":"` + emptySharingInterface + `"}`,
		`{"interface":"` + emptySharingInterface + `","release":true,"subnets":["192.168.42.0/24"]}`,
		`{"interface":"` + emptySharingInterface + `","release":true,"mobile":true}`,
		strings.Repeat(" ", 4097),
	} {
		if _, err := readSharingGuardRequest(strings.NewReader(body)); err == nil {
			t.Fatalf("accepted malformed guard request %q", body[:min(len(body), 100)])
		}
	}
	for _, body := range []string{
		`{"interface":"` + id + `","subnets":["192.168.42.0/24"]}`,
		`{"interface":"` + id + `","vpn_index":12,"subnets":["10.0.1.0/24","192.168.50.0/30"]}`,
		`{"interface":"` + id + `","release":true}`,
		`{"interface":"` + emptySharingInterface + `","release":true}`,
	} {
		if _, err := readSharingGuardRequest(strings.NewReader(body)); err != nil {
			t.Fatalf("rejected valid request: %v", err)
		}
	}
}

func TestSharingStartupCannotRelaxAddressOrApplicationRouting(t *testing.T) {
	valid := &systemRouting{Mode: "all", SharingInterface: "a165a15b-5bad-4a38-a31a-bb2f706216f5"}
	if err := validateSystemRouting(valid); err != nil {
		t.Fatal(err)
	}
	for _, value := range []*systemRouting{
		{Mode: "exclude", SharingInterface: valid.SharingInterface},
		{Mode: "all", SharingInterface: "not-a-guid"},
		{Mode: "all", SharingInterface: valid.SharingInterface, Applications: &applicationRouting{Mode: "exclude", Paths: []string{`C:\fixture.exe`}}},
	} {
		if err := validateSystemRouting(value); err == nil {
			t.Fatal("sharing accepted split routing")
		}
	}
}
