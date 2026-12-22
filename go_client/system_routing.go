package main

import (
	"context"
	"errors"
	"net/netip"
	"regexp"
	"strings"
	"sync"
	"time"

	"go4.org/netipx"
)

type systemRouting struct {
	Mode             string              `json:"mode"`
	Rules            []string            `json:"rules"`
	DNS              string              `json:"dns"`
	Applications     *applicationRouting `json:"applications,omitempty"`
	MobileHostVPN    bool                `json:"mobile_host_vpn,omitempty"`
	MobileHotspot    bool                `json:"mobile_hotspot,omitempty"`
	SharingInterface string              `json:"sharing_interface,omitempty"`
}

var exactRoutingDomain = regexp.MustCompile(`^[A-Za-z0-9](?:[A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$`)

func routingRule(value string) ([]netip.Prefix, string, error) {
	bad := errors.New("invalid routing rule")
	if value == "" || value != strings.TrimSpace(value) || len(value) > 253 {
		return nil, "", bad
	}
	if address, err := netip.ParseAddr(value); err == nil && address.Is4() {
		return []netip.Prefix{netip.PrefixFrom(address, 32)}, "", nil
	}
	if prefix, err := netip.ParsePrefix(value); err == nil && prefix.Addr().Is4() {
		return []netip.Prefix{prefix.Masked()}, "", nil
	}
	if parts := strings.Split(value, "-"); len(parts) == 2 {
		first, e1 := netip.ParseAddr(parts[0])
		last, e2 := netip.ParseAddr(parts[1])
		if e1 == nil && e2 == nil && first.Is4() && last.Is4() && first.Compare(last) <= 0 {
			return netipx.IPRangeFrom(first, last).Prefixes(), "", nil
		}
		if e1 == nil && e2 == nil {
			return nil, "", bad
		}
	}
	if strings.ContainsAny(value, ":/*") || !strings.Contains(value, ".") || !exactRoutingDomain.MatchString(value) || strings.Trim(value, "0123456789.") == "" {
		return nil, "", bad
	}
	for _, label := range strings.Split(value, ".") {
		if label == "" || len(label) > 63 || strings.HasPrefix(label, "-") || strings.HasSuffix(label, "-") {
			return nil, "", bad
		}
	}
	return nil, strings.ToLower(value), nil
}

func validateSystemRouting(value *systemRouting) error {
	if value == nil {
		return nil
	}
	if value.Mode != "all" && value.Mode != "include" && value.Mode != "exclude" || len(value.Rules) > 128 || value.Mode == "all" && len(value.Rules) != 0 {
		return errors.New("invalid routing mode")
	}
	if err := validateApplicationRouting(value.Applications); err != nil {
		return err
	}
	if value.MobileHostVPN && !value.MobileHotspot {
		return errors.New("host VPN requires a mobile hotspot")
	}
	if value.MobileHotspot && (value.SharingInterface != "" || !value.MobileHostVPN &&
		(value.Mode != "include" || value.Applications != nil && value.Applications.Mode != "all")) {
		return errors.New("invalid mobile hotspot routing")
	}
	if value.MobileHotspot && !value.MobileHostVPN {
		resolvers := strings.Split(value.DNS, ",")
		if value.DNS == "" || len(value.Rules) != len(resolvers) {
			return errors.New("mobile hotspot requires DNS host routes")
		}
		for i, resolver := range resolvers {
			if value.Rules[i] != resolver+"/32" {
				return errors.New("mobile hotspot permits only DNS host routes")
			}
		}
	}
	if value.SharingInterface != "" && (!sharingInterfaceID.MatchString(value.SharingInterface) || value.Mode != "all" || len(value.Rules) != 0 ||
		value.Applications != nil && value.Applications.Mode != "all") {
		return errors.New("VPN sharing requires full routing")
	}
	length := 0
	for _, rule := range value.Rules {
		length += len(rule)
		if _, _, err := routingRule(rule); err != nil {
			return err
		}
	}
	if length > 12000 {
		return errors.New("too many routing rules")
	}
	if value.DNS != "" {
		if len(strings.Split(value.DNS, ",")) > 4 {
			return errors.New("too many DNS addresses")
		}
		for _, item := range strings.Split(value.DNS, ",") {
			ip, err := netip.ParseAddr(item)
			if err != nil || !ip.Is4() || !ip.IsGlobalUnicast() || ip.IsLoopback() {
				return errors.New("invalid VPN DNS")
			}
		}
	}
	return nil
}

// The /0 fallback belongs to WinRT sharing. Host routing uses only its
// effective prefixes, with two /1 routes when the policy covers all IPv4.
func mobileHostRoutes(prefixes []netip.Prefix, dns []netip.Addr) []netip.Prefix {
	if len(prefixes) == 1 && prefixes[0] == netip.MustParsePrefix("0.0.0.0/0") {
		return []netip.Prefix{netip.MustParsePrefix("0.0.0.0/1"), netip.MustParsePrefix("128.0.0.0/1")}
	}
	resolvers := make(map[netip.Prefix]bool, len(dns))
	for _, address := range dns {
		resolvers[netip.PrefixFrom(address, 32)] = true
	}
	routes := make([]netip.Prefix, 0, len(prefixes))
	for _, prefix := range prefixes {
		if !resolvers[prefix] {
			routes = append(routes, prefix)
		}
	}
	return routes
}

// Domains are resolved on the physical-interface resolver before changing routes.
// Like Android's address routing, this is a connection-time IPv4 snapshot.
// Only confirmed DNS NODATA can be skipped, with a diagnostic. DNS failures
// abort before routes/filters change; an empty effective list is never /0.
func systemRoutePrefixes(ctx context.Context, value *systemRouting, dns []netip.Addr, resolve func(context.Context, string) ([]netip.Addr, error), reports ...func(routingDiagnostic)) ([]netip.Prefix, error) {
	if err := validateSystemRouting(value); err != nil {
		return nil, err
	}
	if value == nil || value.Mode == "all" || len(value.Rules) == 0 {
		return []netip.Prefix{netip.MustParsePrefix("0.0.0.0/0")}, nil
	}
	var selected netipx.IPSetBuilder
	var domains []string
	for _, rule := range value.Rules {
		prefixes, domain, _ := routingRule(rule)
		for _, prefix := range prefixes {
			selected.AddPrefix(prefix)
		}
		if domain != "" {
			domains = append(domains, domain)
		}
	}
	deadline, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()
	type resolution struct {
		addresses []netip.Addr
		err       error
	}
	resolved := make([]resolution, len(domains))
	var wait sync.WaitGroup
	sem := make(chan struct{}, 4)
	for index, domain := range domains {
		wait.Add(1)
		go func(index int, domain string) {
			defer wait.Done()
			select {
			case sem <- struct{}{}:
			case <-deadline.Done():
				resolved[index].err = deadline.Err()
				return
			}
			defer func() { <-sem }()
			resolved[index].addresses, resolved[index].err = resolve(deadline, domain)
		}(index, domain)
	}
	wait.Wait()
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	emit := func(event routingDiagnostic) {
		for _, report := range reports {
			if report != nil {
				report(event)
			}
		}
	}
	var failure *routingFailure
	skipped := 0
	unique := make(map[netip.Addr]bool)
	for index, domain := range domains {
		result := resolved[index]
		code, count := "ok", 0
		switch {
		case errors.Is(result.err, errRoutingNoIPv4):
			code = "no_ipv4"
			skipped++
		case result.err != nil:
			code = routingFailureCode(result.err)
		case len(result.addresses) > 64:
			code, count = "address_limit", len(result.addresses)
		default:
			for _, ip := range result.addresses {
				if ip.Is4() && ip.IsGlobalUnicast() && !ip.IsLoopback() {
					selected.Add(ip)
					unique[ip] = true
					count++
				}
			}
			if count == 0 {
				code = "dns_error" // An unclassified empty response is not proof of NODATA.
			}
		}
		emit(routingDiagnostic{Code: code, Domain: domain, Addresses: count})
		if code != "ok" && code != "no_ipv4" && failure == nil {
			failure = &routingFailure{Code: code, Domain: domain, Count: count}
		}
	}
	set, err := selected.IPSet()
	if err != nil {
		return nil, err
	}
	if failure == nil && len(set.Prefixes()) == 0 {
		failure = &routingFailure{Code: "empty_rules"}
	}
	var result netipx.IPSetBuilder
	if value.Mode == "exclude" {
		result.AddPrefix(netip.MustParsePrefix("0.0.0.0/0"))
		result.RemoveSet(set)
	} else {
		result.AddSet(set)
	}
	// DNS stays on the tunnel even when its IP was explicitly excluded.
	for _, address := range dns {
		result.Add(address)
	}
	set, err = result.IPSet()
	if err != nil {
		return nil, err
	}
	prefixes := set.Prefixes()
	emit(routingDiagnostic{Code: "plan", Rules: len(value.Rules), Domains: len(domains), Addresses: len(unique), Routes: len(prefixes), Skipped: skipped})
	if failure != nil {
		return nil, failure
	}
	if len(prefixes) > 4096 {
		return nil, &routingFailure{Code: "route_limit", Count: len(prefixes)}
	}
	return prefixes, nil
}
