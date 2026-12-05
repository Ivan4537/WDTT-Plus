package main

import (
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"os"
	"time"
)

// Provider errors may contain freshly issued tokens unknown to the UI redactor.
// Only stable machine events cross the Windows log boundary in this milestone.
type windowsEventWriter struct{ output io.Writer }

func (w windowsEventWriter) Write(data []byte) (int, error) {
	if line := safeRuntimeEvent(string(data)); line != "" {
		_, err := fmt.Fprintln(w.output, line)
		return len(data), err
	}
	return len(data), nil
}
func configurePlatformLogs() {
	log.SetOutput(windowsEventWriter{os.Stderr})
	// Sent before startup secrets or any network access. The service verifies
	// the native protocol/version before releasing the START_CONFIG frame.
	fmt.Fprintln(os.Stdout, runtimeInfoLine())
}
func configurePlatformTelemetry(d *Dispatcher, requested int) {
	d.wg.Add(1)
	go func() {
		defer d.wg.Done()
		runRuntimeTelemetry(d.ctx, d, requested, time.Second, func(line string) { log.Print(line) })
	}()
}
func observePlatformServerConfig(d *Dispatcher, config string) { d.serverVersion.observe(config) }
func reportPlatformServerRejection(reason string) {
	log.Print("SERVER_REJECTED_V1|" + serverRejectionCode(reason))
}
func printPlatformHashCheckStart(index int, _ string) { fmt.Printf("HASH_CHECK_START_V1|%d\n", index) }
func printPlatformHashCheck(index int, _, status, _ string) {
	fmt.Printf("HASH_CHECK_V1|%d|%s\n", index, status)
}
func validatePlatformMode(mode string, checking bool) error {
	return nil
}
func validatePlatformWGEndpoint(endpoint string) error {
	host, _, err := net.SplitHostPort(endpoint)
	ip := net.ParseIP(host)
	if err != nil || ip == nil || !ip.IsLoopback() {
		return errors.New("WireGuard endpoint must be local transport")
	}
	return nil
}
func platformRequiresFrontend() bool {
	return false
}
func platformCaptchaRequest(mode string, timeout time.Duration) (string, time.Duration) {
	if mode == "auto" {
		return mode, timeout
	}
	return "manual", 195 * time.Second
}
