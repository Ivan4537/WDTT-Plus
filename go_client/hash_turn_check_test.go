package main

import (
	"context"
	"errors"
	"github.com/pion/turn/v5"
	"net"
	"sync/atomic"
	"testing"
	"time"
)

func hashCheckTURNFixture(t *testing.T, tcp bool) (string, *atomic.Int32, *atomic.Int32) {
	t.Helper()
	created, deleted := &atomic.Int32{}, &atomic.Int32{}
	relay := &turn.RelayAddressGeneratorStatic{RelayAddress: net.ParseIP("127.0.0.1"), Address: "127.0.0.1"}
	config := turn.ServerConfig{Realm: "check.test", LoggerFactory: &NullLoggerFactory{},
		AuthHandler: func(r *turn.RequestAttributes) (string, []byte, bool) {
			return r.Username, turn.GenerateAuthKey(r.Username, r.Realm, "fixture-pass"), true
		},
		EventHandler: turn.EventHandler{
			OnAllocationCreated: func(net.Addr, net.Addr, string, string, string, net.Addr, int) { created.Add(1) },
			OnAllocationDeleted: func(net.Addr, net.Addr, string, string, string) { deleted.Add(1) },
		},
	}
	var address string
	if tcp {
		listener, err := net.Listen("tcp4", "127.0.0.1:0")
		if err != nil {
			t.Fatal(err)
		}
		address = listener.Addr().String()
		config.ListenerConfigs = []turn.ListenerConfig{{Listener: listener, RelayAddressGenerator: relay}}
	} else {
		listener, err := net.ListenPacket("udp4", "127.0.0.1:0")
		if err != nil {
			t.Fatal(err)
		}
		address = listener.LocalAddr().String()
		config.PacketConnConfigs = []turn.PacketConnConfig{{PacketConn: listener, RelayAddressGenerator: relay}}
	}
	server, err := turn.NewServer(config)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = server.Close() })
	return address, created, deleted
}

func TestHashTURNCheckAuthenticatesAndReleasesUDPAndTCP(t *testing.T) {
	for _, tcp := range []bool{false, true} {
		t.Run(map[bool]string{false: "udp", true: "tcp"}[tcp], func(t *testing.T) {
			address, created, deleted := hashCheckTURNFixture(t, tcp)
			ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
			defer cancel()
			path, err := probeHashTURN(ctx, hashTURNProbeInput{Username: "fixture-user", Password: "fixture-pass", Addresses: []string{address}, StreamFirst: tcp})
			if err != nil || path != map[bool]string{false: "UDP", true: "TCP"}[tcp] {
				t.Fatalf("path=%s error=%v", path, err)
			}
			if created.Load() != 1 || deleted.Load() != 1 {
				t.Fatalf("allocation leaked: created=%d deleted=%d", created.Load(), deleted.Load())
			}
		})
	}
}

func TestHashTURNCheckRejectionIsNotAClosedHash(t *testing.T) {
	address, _, _ := hashCheckTURNFixture(t, false)
	ctx, cancel := context.WithTimeout(context.Background(), 500*time.Millisecond)
	defer cancel()
	_, err := probeHashTURN(ctx, hashTURNProbeInput{Username: "fixture-user", Password: "wrong", Addresses: []string{address}})
	if err == nil {
		t.Fatal("invalid credentials accepted")
	}
	if code := hashTURNCode(err); code != "TURN_AUTH" && code != "TURN_UNREACHABLE" {
		t.Fatalf("unexpected classification: %s", code)
	}
}

func TestTURNQuotaClassificationIgnoresEndpointDigits(t *testing.T) {
	for _, message := range []string{
		"TURN UDP Allocate 127.0.0.1:54861: read udp 127.0.0.1:48612: connection refused",
		"TURN UDP Allocate 127.0.0.1:486: Allocate error response (error 441: Wrong Credentials)",
		"Allocate error response (error 4860: unknown)",
	} {
		if isTURNQuotaError(errors.New(message)) {
			t.Fatalf("endpoint or unrelated code classified as quota: %s", message)
		}
	}
	for _, message := range []string{"Allocate error response (error 486: )", "Allocation Quota Reached"} {
		if !isTURNQuotaError(errors.New(message)) {
			t.Fatalf("quota refusal was not recognized: %s", message)
		}
	}
	if isTURNQuotaError(nil) {
		t.Fatal("nil error classified as quota")
	}
}

func TestHashTURNCheckCancellationDoesNotWaitForTURNTimeout(t *testing.T) {
	blackhole, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer blackhole.Close()
	ctx, cancel := context.WithCancel(context.Background())
	go func() { time.Sleep(30 * time.Millisecond); cancel() }()
	start := time.Now()
	_, err = probeHashTURN(ctx, hashTURNProbeInput{Username: "fixture-user", Password: "fixture-pass", Addresses: []string{blackhole.LocalAddr().String()}})
	if hashTURNCode(err) != "CHECK_CANCELLED" || time.Since(start) > time.Second {
		t.Fatalf("cancellation was not prompt: %v", err)
	}
}

func TestHashTURNCheckCandidateBudgetAndStreamOnlyPolicy(t *testing.T) {
	urls := []string{"turn:a.example:3478", "turns:b.example:443", "turn:c.example:3478?transport=tcp", "turn:d.example:3478"}
	for _, stream := range []bool{false, true} {
		candidates := hashTURNCandidates(urls, stream)
		if len(candidates) > 3 || len(candidates) == 0 {
			t.Fatal("unbounded or empty candidate set")
		}
		for _, endpoint := range candidates {
			if stream && endpoint.Transport == turnTransportUDP {
				t.Fatal("UDP attempted in stream-only mode")
			}
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	_, err := probeHashTURN(ctx, hashTURNProbeInput{Username: "fixture", Password: "fixture", Addresses: []string{"turn.example:3478"}})
	if hashTURNCode(err) != "CHECK_CANCELLED" {
		t.Fatalf("cancelled check opened a connection: %v", err)
	}
}

func TestHashTURNCheckBatchStopsAccountRequestsAfterLimitAndCapsAtFour(t *testing.T) {
	for _, limited := range []bool{false, true} {
		requests, probes := 0, 0
		runHashChecksUsing(context.Background(), []string{"a", "b", "c", "d", "e"}, false, "",
			func(context.Context, string, int) (string, string, []string, error) {
				requests++
				if limited {
					return "", "", nil, &authorizedVKError{code: "LIMITED"}
				}
				return "fixture", "fixture", []string{"turn.example:3478"}, nil
			}, func(context.Context, hashTURNProbeInput) (string, error) { probes++; return "UDP", nil })
		if limited && (requests != 1 || probes != 0) {
			t.Fatalf("limit was retried: requests=%d probes=%d", requests, probes)
		}
		if !limited && (requests != 4 || probes != 4) {
			t.Fatalf("four-hash cap violated: requests=%d probes=%d", requests, probes)
		}
	}
}
