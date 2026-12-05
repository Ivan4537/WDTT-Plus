package main

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"
)

// This probe accepts only short-lived TURN credentials, never account tokens.
// Allocate authenticates a real relay connection. It sends no media/user data
// and Close sends a zero-lifetime Refresh to release the allocation.
type hashTURNProbeInput struct {
	Username    string   `json:"username"`
	Password    string   `json:"password"`
	Addresses   []string `json:"addresses"`
	StreamFirst bool     `json:"stream_first"`
	SNI         string   `json:"sni"`
}

type hashTURNError struct{ code string }

func (e *hashTURNError) Error() string { return e.code }

func hashTURNCandidates(addresses []string, streamOnly bool) []turnEndpoint {
	all := sessionTURNCandidatesWithPreference(addresses, 0, nil, true)
	order := []turnTransport{turnTransportUDP, turnTransportTLS, turnTransportTCP}
	if streamOnly {
		order = []turnTransport{turnTransportTLS, turnTransportTCP}
	}
	result := make([]turnEndpoint, 0, 3)
	for _, transport := range order {
		for _, endpoint := range all {
			if endpoint.Transport == transport {
				result = append(result, endpoint)
				break
			}
		}
	}
	return result
}

func probeHashTURN(ctx context.Context, input hashTURNProbeInput) (string, error) {
	if len(input.Username) == 0 || len(input.Username) > 4096 || len(input.Password) == 0 || len(input.Password) > 8192 ||
		strings.ContainsAny(input.Username+input.Password, "\r\n\x00") || len(input.Addresses) == 0 || len(input.Addresses) > 32 {
		return "", &hashTURNError{"TURN_RESPONSE"}
	}
	sni, err := normalizeTURNFrontSNI(input.SNI)
	if err != nil {
		return "", &hashTURNError{"TURN_RESPONSE"}
	}
	candidates := hashTURNCandidates(input.Addresses, input.StreamFirst)
	if len(candidates) == 0 {
		return "", &hashTURNError{"TURN_RESPONSE"}
	}
	creds := &Credentials{User: input.Username, Pass: input.Password, TurnURLs: input.Addresses}
	for _, endpoint := range candidates {
		if err := ctx.Err(); err != nil {
			return "", err
		}
		attempt, cancel := context.WithTimeout(ctx, 8*time.Second)
		_, relay, err := openTURNAllocation(attempt, endpoint, &net.UDPAddr{IP: net.IPv4zero}, creds, 0, sni, input.StreamFirst)
		if err == nil {
			_ = relay.Close()
			cancel()
			return endpoint.label(), nil
		}
		cancel()
		if ctx.Err() != nil {
			return "", ctx.Err()
		}
		if isAuthError(err) {
			return "", &hashTURNError{"TURN_AUTH"}
		}
		if strings.Contains(err.Error(), "486") || strings.Contains(strings.ToLower(err.Error()), "quota") {
			return "", &hashTURNError{"TURN_LIMIT"}
		}
	}
	return "", &hashTURNError{"TURN_UNREACHABLE"}
}

func hashTURNCode(err error) string {
	if err == nil {
		return ""
	}
	var typed *hashTURNError
	if errors.As(err, &typed) {
		return typed.code
	}
	if errors.Is(err, context.Canceled) {
		return "CHECK_CANCELLED"
	}
	return "TURN_UNREACHABLE"
}

func runTURNCheckCLI() bool {
	if len(os.Args) != 2 || os.Args[1] != "-turn-check-stdin" {
		return false
	}
	// Bounded one-shot stdin, with no credential-bearing diagnostics or argv.
	scanner := bufio.NewScanner(os.Stdin)
	scanner.Buffer(make([]byte, 4096), 65536)
	input := hashTURNProbeInput{}
	if !scanner.Scan() || json.Unmarshal(scanner.Bytes(), &input) != nil {
		fmt.Println("TURN_CHECK_RESULT_V1|TURN_RESPONSE|")
		return true
	}
	setupPlatformNetwork()
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	ctx, cancel := context.WithTimeout(ctx, 28*time.Second)
	defer cancel()
	path, err := probeHashTURN(ctx, input)
	fmt.Printf("TURN_CHECK_RESULT_V1|%s|%s\n", hashTURNCode(err), path)
	return true
}
