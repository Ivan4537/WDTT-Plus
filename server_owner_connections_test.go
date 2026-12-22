package main

import (
	"bytes"
	"context"
	"fmt"
	"net"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/pion/dtls/v3"
	"github.com/pion/dtls/v3/pkg/crypto/selfsign"
	"wdtt.local/pathprobe"
)

const ownerWirePassword = "owner-wire-fixture"
const clientWirePassword = "client-wire-fixture"

// Uses the production WRAP/DTLS handler and an isolated UDP echo instead of a
// host WireGuard interface. No VPN, firewall, provider or external account is used.
func ownerWireServer(t *testing.T) func(string) *dtls.Conn {
	t.Helper()
	oldDB, oldFile, oldRuntime := db, dbFile, accessRuntimes
	t.Cleanup(func() { db, dbFile, accessRuntimes = oldDB, oldFile, oldRuntime })
	db = testDatabase(ownerWirePassword, 0)
	db.Passwords[clientWirePassword] = &PasswordEntry{}
	dbFile = filepath.Join(t.TempDir(), "passwords.json")
	accessRuntimes = newAccessRuntimeRegistry()
	configureAccessRuntime(1, 0)
	keys := newWrapKeyStore()
	if err := keys.SetPasswords(ownerWirePassword, []string{clientWirePassword}); err != nil {
		t.Fatal(err)
	}
	packets, err := listenWrapped(&net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)}, keys)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { packets.Close() })
	cert, err := selfsign.GenerateSelfSigned()
	if err != nil {
		t.Fatal(err)
	}
	listener, err := dtls.NewListenerWithOptions(packets, dtls.WithCertificates(cert),
		dtls.WithExtendedMasterSecret(dtls.RequireExtendedMasterSecret),
		dtls.WithCipherSuites(dtls.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { listener.Close() })
	endpoint, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	echoDone := make(chan struct{})
	go func() {
		defer close(echoDone)
		buffer := make([]byte, 4096)
		for {
			n, remote, err := endpoint.ReadFromUDP(buffer)
			if err != nil {
				return
			}
			_, _ = endpoint.WriteToUDP(buffer[:n], remote)
		}
	}()
	t.Cleanup(func() { endpoint.Close(); <-echoDone })
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan struct{})
	go func() {
		defer close(done)
		var workers sync.WaitGroup
		defer workers.Wait()
		for {
			connection, err := listener.Accept()
			if err != nil {
				return
			}
			workers.Add(1)
			go func() {
				defer workers.Done()
				defer connection.Close()
				stop := context.AfterFunc(ctx, func() { connection.Close() })
				defer stop()
				handleConn(ctx, connection, endpoint.LocalAddr().String(), nil,
					&wgKeys{serverPublic: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="}, filepath.Dir(dbFile))
			}()
		}
	}()
	t.Cleanup(func() {
		cancel()
		listener.Close()
		select {
		case <-done:
		case <-time.After(5 * time.Second):
			t.Error("owner connection handlers did not stop")
		}
	})
	return func(password string) *dtls.Conn {
		t.Helper()
		udp, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
		if err != nil {
			t.Fatal(err)
		}
		key, err := deriveWrapKey(password)
		if err != nil {
			t.Fatal(err)
		}
		wrapped := &wrapPacketConn{inner: udp, key: key}
		atomic.StoreInt32(&wrapped.selected, 1)
		client, err := dtls.ClientWithOptions(wrapped, listener.Addr(), dtls.WithCertificates(cert),
			dtls.WithInsecureSkipVerify(true), dtls.WithExtendedMasterSecret(dtls.RequireExtendedMasterSecret),
			dtls.WithCipherSuites(dtls.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256))
		if err != nil {
			udp.Close()
			t.Fatal(err)
		}
		t.Cleanup(func() { client.Close() })
		hctx, stop := context.WithTimeout(ctx, 3*time.Second)
		defer stop()
		if err := client.HandshakeContext(hctx); err != nil {
			t.Fatal(err)
		}
		return client
	}
}

type ownerWireClient struct {
	connection *dtls.Conn
	config     string
	mode       string
	sequence   uint64
}

func ownerWireRead(t *testing.T, client *dtls.Conn) []byte {
	t.Helper()
	packet, err := ownerWireReceive(client)
	if err != nil {
		t.Fatal(err)
	}
	return packet
}

func ownerWireReceive(client *dtls.Conn) ([]byte, error) {
	_ = client.SetReadDeadline(time.Now().Add(3 * time.Second))
	buffer := make([]byte, 4096)
	for {
		n, err := client.Read(buffer)
		if err != nil {
			return nil, err
		}
		if _, _, ack := pathprobe.ParseAck(buffer[:n]); !ack {
			return buffer[:n], nil
		}
	}
}

func ownerWireWrite(t *testing.T, client *dtls.Conn, packet []byte) {
	t.Helper()
	_ = client.SetWriteDeadline(time.Now().Add(3 * time.Second))
	if _, err := client.Write(packet); err != nil {
		t.Fatal(err)
	}
}

func ownerWireStart(t *testing.T, dial func(string) *dtls.Conn, password, device, session, mode string) *ownerWireClient {
	t.Helper()
	client := dial(password)
	request := "GETCONF:9000|" + device + "|" + password
	if session != "" {
		request += "||" + session + "|" + (pathprobe.Worker{Slot: 1, Attempt: 1}).String()
	}
	ownerWireWrite(t, client, []byte(request))
	config := string(ownerWireRead(t, client))
	if !strings.Contains(config, "[Interface]") || !strings.Contains(config, "[Peer]") {
		t.Fatal("device did not receive its WireGuard configuration")
	}
	if mode != "" {
		ownerWireWrite(t, client, []byte(mode))
		if mode == adaptiveTransportHello && string(ownerWireRead(t, client)) != transportAck {
			t.Fatal("adaptive transport was not acknowledged")
		}
	}
	return &ownerWireClient{connection: client, config: config, mode: mode}
}

func (client *ownerWireClient) exchange(t *testing.T, label string) {
	t.Helper()
	if err := client.exchangePacket(label); err != nil {
		t.Fatal(err)
	}
}

func (client *ownerWireClient) exchangePacket(label string) error {
	payload := append([]byte{4, 0, 0, 0}, []byte(label)...)
	packet := payload
	if client.mode == adaptiveTransportHello {
		packet = pathprobe.Frame(nil, payload, pathprobe.Data, client.sequence)
		client.sequence++
	}
	_ = client.connection.SetWriteDeadline(time.Now().Add(3 * time.Second))
	if _, err := client.connection.Write(packet); err != nil {
		return err
	}
	response, err := ownerWireReceive(client.connection)
	if err != nil {
		return err
	}
	if !bytes.Equal(response, payload) {
		return fmt.Errorf("device received another connection's data")
	}
	return nil
}

func ownerWireConfigValue(config, prefix string) string {
	for _, line := range strings.Split(config, "\n") {
		if strings.HasPrefix(line, prefix) {
			return strings.TrimSpace(strings.TrimPrefix(line, prefix))
		}
	}
	return ""
}

func TestOwnerConnectionsAcrossClientProtocols(t *testing.T) {
	for _, scenario := range []struct {
		name, modeA, modeB string
		legacyFirst        bool
	}{
		{"multipath", multipathRelayHello, multipathRelayHello, false},
		{"adaptive", adaptiveTransportHello, adaptiveTransportHello, false},
		{"mixed_transports", multipathRelayHello, adaptiveTransportHello, false},
		{"legacy_then_modern", adaptiveTransportHello, "", true},
		{"modern_then_legacy", adaptiveTransportHello, "", false},
	} {
		t.Run(scenario.name, func(t *testing.T) {
			dial := ownerWireServer(t)
			const androidID = "0123456789abcdef"
			const windowsID = "94c9bc25-7318-468a-8d81-9fb34a05d289"
			var first, second *ownerWireClient
			startA := func() {
				first = ownerWireStart(t, dial, ownerWirePassword, androidID, "android-session-0001", scenario.modeA)
				first.exchange(t, "first-start")
			}
			startB := func() {
				session := "windows-session-0001"
				if scenario.modeB == "" {
					session = ""
				}
				second = ownerWireStart(t, dial, ownerWirePassword, windowsID, session, scenario.modeB)
				second.exchange(t, "second-start")
			}
			if scenario.legacyFirst {
				startB()
				startA()
			} else {
				startA()
				startB()
			}
			for _, prefix := range []string{"Address =", "PrivateKey ="} {
				if ownerWireConfigValue(first.config, prefix) == ownerWireConfigValue(second.config, prefix) {
					t.Fatal("different devices share a WireGuard identity or IP")
				}
			}
			results := make(chan error, 2)
			for index, client := range []*ownerWireClient{first, second} {
				go func() {
					for round := 0; round < 8; round++ {
						if err := client.exchangePacket(fmt.Sprintf("device-%d-packet-%d", index, round)); err != nil {
							results <- err
							return
						}
					}
					results <- nil
				}()
			}
			for range 2 {
				if err := <-results; err != nil {
					t.Error(err)
				}
			}
			if t.Failed() {
				return
			}
			reconnected := ownerWireStart(t, dial, ownerWirePassword, androidID, "android-session-0002", scenario.modeA)
			reconnected.exchange(t, "first-reconnected")
			second.exchange(t, "second-survived-reconnection")
			for _, prefix := range []string{"Address =", "PrivateKey ="} {
				if ownerWireConfigValue(first.config, prefix) != ownerWireConfigValue(reconnected.config, prefix) {
					t.Fatal("reconnection changed the existing device's WireGuard identity")
				}
			}
			probe := append([]byte{4, 0, 0, 0}, []byte("old-generation-must-not-echo")...)
			if first.mode == adaptiveTransportHello {
				probe = pathprobe.Frame(nil, probe, pathprobe.Data, first.sequence)
			}
			_ = first.connection.SetWriteDeadline(time.Now().Add(time.Second))
			if _, err := first.connection.Write(probe); err == nil {
				_ = first.connection.SetReadDeadline(time.Now().Add(time.Second))
				buffer := make([]byte, 4096)
				for {
					n, err := first.connection.Read(buffer)
					if err != nil {
						break
					}
					// An ACK queued before eviction is not evidence that the old
					// generation can still forward a new application packet.
					if _, _, ack := pathprobe.ParseAck(buffer[:n]); ack {
						continue
					}
					t.Fatal("old generation forwarded data after its device reconnected")
				}
			}
		})
	}
}

func TestOwnerDevicesDoNotRelaxClientPasswordBinding(t *testing.T) {
	dial := ownerWireServer(t)
	first := ownerWireStart(t, dial, ownerWirePassword, "owner-android", "owner-session-A-0001", adaptiveTransportHello)
	second := ownerWireStart(t, dial, ownerWirePassword, "owner-windows", "owner-session-B-0001", multipathRelayHello)
	client := ownerWireStart(t, dial, clientWirePassword, "bound-client-device", "client-session-0001", adaptiveTransportHello)
	denied := dial(clientWirePassword)
	ownerWireWrite(t, denied, []byte("GETCONF:9000|another-client-device|"+clientWirePassword+"||client-session-0002"))
	if string(ownerWireRead(t, denied)) != "DENIED:device_mismatch" {
		t.Fatal("a client password was allowed on another device")
	}
	first.exchange(t, "owner-android")
	second.exchange(t, "owner-windows")
	client.exchange(t, "original-client")
}
