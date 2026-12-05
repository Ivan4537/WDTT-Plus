package main

import (
	"strings"
	"testing"
)

func TestDeployDiagnosticInstallationType(t *testing.T) {
	android := "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\n"
	standalone := "# Managed by WDTT Plus standalone server installer\n"
	owner := "Managed by WDTT Plus standalone server installer\n"
	for _, tc := range []struct{ name, unit, owner, want string }{
		{"android", android, "", "Android Deploy"},
		{"standalone", standalone, owner, "server-installer"},
		{"missing owner", standalone, "", "не определён"},
		{"missing compatibility", "# Managed by WDTT Plus Android deploy\n", "", "не определён"},
		{"conflict", android + standalone, owner, "не определён"},
		{"marker substring", "prefix" + standalone, owner, "не определён"},
		{"foreign", "foreign service", owner, "не определён"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			if got := deploySafeInstallationType(tc.unit, tc.owner); got != tc.want {
				t.Fatalf("got %q, want %q", got, tc.want)
			}
		})
	}
}

func TestDeployDiagnosticSummaryExcludesManagementSecrets(t *testing.T) {
	output := strings.Join([]string{
		"WDTT_LOCAL_PROXY_ACTIVE=1",
		"WDTT_EXTERNAL_PROXY_ROUTE_ACTIVE=0",
		"WDTT_LOCAL_PROXY_PASSWORD_B64=fixture-secret",
		"WDTT_EXTERNAL_PROXY_LOGIN_B64=fixture-user",
		"WDTT_IMPORTED_WG_CONFIG_B64=fixture-private-key",
		"WDTT_OUTBOUND_DETAIL_B64=fixture-sensitive-detail",
		"WDTT_LOCAL_PROXY_PRESENT=not-a-boolean-secret",
		"WDTT_TUN_ACTIVE=1",
	}, "\n")
	got := deploySafeOutboundReportSummary(output)
	if strings.Contains(got, "fixture-") || strings.Contains(got, "secret") {
		t.Fatal("diagnostic summary leaked a management field")
	}
	for _, want := range []string{"WDTT_LOCAL_PROXY_ACTIVE=1", "WDTT_EXTERNAL_PROXY_ROUTE_ACTIVE=0", "WDTT_TUN_ACTIVE=1"} {
		if !strings.Contains(got, want) {
			t.Fatalf("missing safe field %q", want)
		}
	}
}

func TestDeployDiagnosticInstallerMetadataIsBounded(t *testing.T) {
	for _, tc := range []struct{ record, want string }{
		{"installer_version=0.20.3\nserver_version=20\n", "0.20.3"},
		{"installer_version=fixture-secret", "не определена"},
		{"installer_version=0.20.3\ninstaller_version=0.20.3", "не определена"},
		{"server_version=20", "не определена"},
	} {
		if got := deploySafeInstallerVersion(tc.record); got != tc.want {
			t.Fatalf("got %q, want %q", got, tc.want)
		}
	}
	if got := deploySafeOutboundDiagnosticLabel("fixture-secret"); strings.Contains(got, "fixture") {
		t.Fatal("unknown diagnostic mode leaked raw configuration")
	}
}
