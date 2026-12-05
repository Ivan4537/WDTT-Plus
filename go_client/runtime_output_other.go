//go:build !windows

package main

import (
	"fmt"
	"time"
)

func printPlatformHashCheckStart(index int, hash string) {
	fmt.Printf("HASH_CHECK_START|%d|%s\n", index, hash)
}
func printPlatformHashCheck(index int, hash, status, message string) {
	fmt.Printf("HASH_CHECK|%d|%s|%s|%s\n", index, hash, status, message)
}

func configurePlatformLogs()                              {}
func configurePlatformTelemetry(*Dispatcher, int)         {}
func observePlatformServerConfig(*Dispatcher, string)     {}
func reportPlatformServerRejection(string)                {}
func validatePlatformMode(string, bool) error             { return nil }
func validatePlatformWGEndpoint(string) error             { return nil }
func platformRequiresFrontend() bool                      { return false }
func configurePlatformRouting(value *systemRouting) error { return validateSystemRouting(value) }

func platformCaptchaRequest(mode string, timeout time.Duration) (string, time.Duration) {
	return mode, timeout
}
