//go:build !windows

package main

import "errors"

func runSharingGuard() error { return errors.New("VPN sharing is Windows-only") }
