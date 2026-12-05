package main

import (
	"regexp"
	"strings"
)

func deploySafeInstallationType(unit, ownership string) string {
	hasLine := func(text, marker string) bool {
		for _, line := range strings.Split(text, "\n") {
			if strings.TrimSuffix(line, "\r") == marker {
				return true
			}
		}
		return false
	}
	android := hasLine(unit, "# Managed by WDTT Plus Android deploy") &&
		hasLine(unit, "# WDTT deploy compatibility: 1")
	standalone := hasLine(unit, "# Managed by WDTT Plus standalone server installer") &&
		hasLine(ownership, "Managed by WDTT Plus standalone server installer")
	switch {
	case android && !standalone:
		return "Android Deploy"
	case standalone && !android:
		return "server-installer"
	default:
		return "не определён"
	}
}

func deploySafeInstallationTypeOnHost() string {
	unit, _ := deploySafeReadRegularFile("/etc/systemd/system/wdtt.service", 64*1024, false)
	ownership, _ := deploySafeReadRegularFile("/var/lib/wdtt-server-installer/ownership", 16*1024, false)
	return deploySafeInstallationType(unit, ownership)
}

func deploySafeInstallerVersion(ownership string) string {
	version := ""
	for _, line := range strings.Split(ownership, "\n") {
		if value, ok := strings.CutPrefix(line, "installer_version="); ok {
			if version != "" || len(value) > 32 || !regexp.MustCompile(`^[0-9]+\.[0-9]+\.[0-9]+$`).MatchString(value) {
				return "не определена"
			}
			version = value
		}
	}
	if version == "" {
		return "не определена"
	}
	return version
}

func deploySafeInstallationMetadataOnHost() string {
	switch deploySafeInstallationTypeOnHost() {
	case "Android Deploy":
		return "Контракт Android Deploy=1 (маркер установленной службы)."
	case "server-installer":
		record, _ := deploySafeReadRegularFile("/var/lib/wdtt-server-installer/ownership", 16*1024, false)
		return "Версия установившего server-installer=" + deploySafeInstallerVersion(record)
	default:
		return "Метаданные не подтверждены маркерами владельца."
	}
}

func deploySafeOutboundDiagnosticLabel(mode string) string {
	switch mode {
	case "direct", "external_proxy", "tun_interface", "warp_free", "imported_wg", "wireguard_vps":
		return deploySafeModeLabel(mode)
	default:
		return "неизвестный режим"
	}
}

// Diagnostic reports never reuse credentials or opaque profile data from the
// management snapshot. Only these closed-state fields are safe to share.
func deploySafeOutboundReportSummary(output string) string {
	flags := map[string]bool{
		"WDTT_HAS_PROFILE":         true,
		"WDTT_LOCAL_PROXY_PRESENT": true, "WDTT_LOCAL_PROXY_ACTIVE": true, "WDTT_LOCAL_PROXY_SERVICE_ENABLED": true,
		"WDTT_EXTERNAL_PROXY_PRESENT": true, "WDTT_EXTERNAL_PROXY_ACTIVE": true, "WDTT_EXTERNAL_PROXY_ROUTE_ACTIVE": true,
		"WDTT_EXTERNAL_PROXY_SERVICE_ACTIVE": true, "WDTT_EXTERNAL_PROXY_SERVICE_ENABLED": true,
		"WDTT_WG_PRESENT": true, "WDTT_WG_ACTIVE": true, "WDTT_WARP_PRESENT": true,
		"WDTT_WG_INTERFACE_ACTIVE": true, "WDTT_WG_SERVICE_ACTIVE": true,
		"WDTT_WG_POLICY_RULE_ACTIVE": true, "WDTT_WG_DEFAULT_ROUTE_ACTIVE": true, "WDTT_WG_NAT_ACTIVE": true,
		"WDTT_TUN_PRESENT": true, "WDTT_TUN_ACTIVE": true,
	}
	lines := []string{}
	for _, line := range strings.Split(output, "\n") {
		key, value, ok := strings.Cut(line, "=")
		if ok && flags[key] && (value == "0" || value == "1") {
			lines = append(lines, line)
		}
	}
	return strings.Join(lines, "\n")
}
