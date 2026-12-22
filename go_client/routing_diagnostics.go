package main

import "fmt"

// Bounded client-owned fields only; resolver/provider error strings never
// cross this wire boundary. Domain is the validated original profile rule.
type routingDiagnostic struct {
	Code, Domain                               string
	Rules, Domains, Addresses, Routes, Skipped int
}

func (event routingDiagnostic) line() string {
	if event.Code == "plan" {
		return fmt.Sprintf("ROUTING_PLAN_V1|%d|%d|%d|%d|%d", event.Rules, event.Domains, event.Addresses, event.Routes, event.Skipped)
	}
	return fmt.Sprintf("ROUTING_DOMAIN_V1|%s|%s|%d", event.Code, event.Domain, event.Addresses)
}

func (failure *routingFailure) line() string {
	domain := failure.Domain
	if domain == "" {
		domain = "-"
	}
	return fmt.Sprintf("VPN_ROUTING_ERROR_V1|%s|%s|%d", failure.Code, domain, failure.Count)
}
