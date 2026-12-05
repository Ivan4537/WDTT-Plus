package main

import (
	"bytes"
	"context"
	"encoding/base64"
	"encoding/json"
	"github.com/pion/dtls/v3"
	"github.com/pion/dtls/v3/pkg/crypto/selfsign"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
	"wdtt.local/pathprobe"
)

func limitsTestDB(t *testing.T) (*PasswordEntry, *accessRuntime, string) {
	t.Helper()
	oldDB, oldFile, oldRuntimes := db, dbFile, accessRuntimes
	t.Cleanup(func() { db, dbFile, accessRuntimes = oldDB, oldFile, oldRuntimes })
	dir := t.TempDir()
	db, dbFile, accessRuntimes = testDatabase("owner", 0), filepath.Join(dir, "passwords.json"), newAccessRuntimeRegistry()
	entry := &PasswordEntry{}
	db.Passwords["client"] = entry
	if err := saveDB(); err != nil {
		t.Fatal(err)
	}
	r, release, ok := acquireAccessWorker(accessIdentity{id: "client", password: "client"})
	if !ok {
		t.Fatal("worker rejected")
	}
	t.Cleanup(release)
	return entry, r, dir
}

func TestClientLimitsDefaultAndOldDatabaseStayUnlimited(t *testing.T) {
	entry, r, _ := limitsTestDB(t)
	for i := 0; i < 100; i++ {
		if err := r.consumeQuota(64000); err != nil {
			t.Fatal(err)
		}
	}
	if entry.Limits.UsedBytes != 0 || entry.Limits.QuotaBytes != 0 {
		t.Fatal("default imposed a limit or counted unlimited history")
	}
	loaded, err := decodeDatabase([]byte(`{"main_password":"owner","passwords":{"client":{}},"devices":{}}`))
	if err != nil || loaded.Passwords["client"].Limits.exhausted() {
		t.Fatal("legacy database changed")
	}
}

func TestQuotaSharedAcrossConcurrentWorkersAndDirections(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "100000"}); err != nil {
		t.Fatal(err)
	}
	var accepted atomic.Int64
	var wg sync.WaitGroup
	for n := 0; n < 36; n++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for i := 0; i < 100; i++ {
				if r.consumeQuota(1000) == nil {
					accepted.Add(1000)
				}
			}
		}()
	}
	wg.Wait()
	if accepted.Load() != 100000 || entry.Limits.UsedBytes != 100000 {
		t.Fatalf("quota not shared: %d / %d", accepted.Load(), entry.Limits.UsedBytes)
	}
	if currentAccessIdentityState(r.identity) != accessIdentityActive {
		t.Fatal("quota leaked into access status / disabled recovery control")
	}
	count := 0
	for _, event := range entry.Limits.Events {
		if event.Code == "quota_exhausted" {
			count++
		}
	}
	if count != 1 {
		t.Fatalf("exhaustion event duplicated: %d", count)
	}
}

func TestQuotaSurvivesRestartAndStatisticsReset(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	_, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "10000000"})
	if err != nil {
		t.Fatal(err)
	}
	if err := r.consumeQuota(1500); err != nil {
		t.Fatal(err)
	}
	if _, err := adminResetTraffic(dir, db); err != nil {
		t.Fatal(err)
	}
	if entry.Limits.UsedBytes != 1500 {
		t.Fatal("statistics reset granted new allowance")
	}
	loaded, err := loadDatabaseFile(dbFile)
	if err != nil {
		t.Fatal(err)
	}
	if err := recoverClientQuotas(loaded); err != nil {
		t.Fatal(err)
	}
	got := loaded.Passwords["client"].Limits.UsedBytes
	if got < 1500 || got > 1500+quotaReservationBytes {
		t.Fatalf("restart counter=%d", got)
	}
	for _, quota := range []string{"0", "10000000"} {
		if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", quota}); err != nil {
			t.Fatal(err)
		}
	}
	if entry.Limits.UsedBytes != 1500 {
		t.Fatal("toggle reset the counter")
	}
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--reset-quota"}); err != nil {
		t.Fatal(err)
	}
	if entry.Limits.UsedBytes != 0 || entry.Limits.ReservedBytes != 0 {
		t.Fatal("explicit reset failed")
	}
}

func TestQuotaPersistenceFailureDoesNotGrantTraffic(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	_, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "10000000"})
	if err != nil {
		t.Fatal(err)
	}
	// Replacing only the test database path with a directory forces an atomic-save failure.
	dbFile = filepath.Join(dir, "unwritable")
	if err := os.Mkdir(dbFile, 0700); err != nil {
		t.Fatal(err)
	}
	if r.consumeQuota(1000) == nil || entry.Limits.UsedBytes != 0 {
		t.Fatal("unpersisted quota was granted")
	}
	if !r.limitStorageFailed.Load() {
		t.Fatal("missing storage warning")
	}
	dbFile = filepath.Join(dir, "passwords.json")
	r.limitStorageRetry.Store(0)
	if err := r.consumeQuota(1000); err != nil {
		t.Fatal(err)
	}
	if r.limitStorageFailed.Load() || entry.Limits.Events[len(entry.Limits.Events)-1].Code != "quota_storage_recovered" {
		t.Fatal("storage recovery not recorded")
	}
	if err := saveTrafficCheckpoint(); err != nil {
		t.Fatal(err)
	}
	loaded, err := loadDatabaseFile(dbFile)
	if err != nil {
		t.Fatal(err)
	}
	if err := recoverClientQuotas(loaded); err != nil {
		t.Fatal(err)
	}
	if loaded.Passwords["client"].Limits.UsedBytes != 1000 {
		t.Fatal("clean checkpoint charged unused reservation")
	}
}

func TestClientLimitsAtomicEditConflictAndRollback(t *testing.T) {
	entry, _, dir := limitsTestDB(t)
	result, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "1000", "--download-kbps", "800", "--expected-revision", "0"})
	if err != nil || result.Password.Limits.Revision != 1 {
		t.Fatal(err)
	}
	_, err = adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "0", "--expected-revision", "0"})
	if err == nil || entry.Limits.QuotaBytes != 1000 {
		t.Fatal("stale edit accepted")
	}
	_, err = adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "-2", "--upload-kbps", "3000"})
	if err == nil || entry.Limits.UploadKbps != 0 {
		t.Fatal("partial invalid edit")
	}
	_, err = adminSetClientLimits(filepath.Join(dir, "passwords.json", "bad"), db, []string{"--password", "client", "--quota-bytes", "0"})
	if err == nil || entry.Limits.QuotaBytes != 1000 {
		t.Fatal("failed save changed runtime policy")
	}
}

func TestLiveRatesPreserveGlobalCeilingAndWakeAfterUnlimited(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	configureAccessRuntime(0, 5)
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--download-kbps", "10000", "--upload-kbps", "800"}); err != nil {
		t.Fatal(err)
	}
	if r.download.rate != 625000 || r.upload.rate != 100000 {
		t.Fatal("wrong units or lost global ceiling")
	}
	if entry.Limits.UploadKbps != 800 {
		t.Fatal("wrong saved speed")
	}
	b := newTokenBucket(1, 65536)
	b.tokens = 0
	done := make(chan error, 1)
	go func() { done <- b.wait(context.Background(), 1000) }()
	b.setRate(0)
	select {
	case err := <-done:
		if err != nil {
			t.Fatal(err)
		}
	case <-time.After(time.Second):
		t.Fatal("unlimited change did not wake worker")
	}
}

func TestQuotaHoldAndTransferPreserveCountersWithoutClientDisclosure(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	_, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "10000", "--upload-kbps", "800"})
	if err != nil {
		t.Fatal(err)
	}
	if err := r.consumeQuota(1000); err != nil {
		t.Fatal(err)
	}
	_, err = adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-hold", "true"})
	if err != nil || r.consumeQuota(1000) == nil || entry.Limits.UsedBytes != 1000 {
		t.Fatal("source kept spending during transfer")
	}
	exported, err := adminExportClientState(dir, db, []string{"--password", "client"})
	if err != nil {
		t.Fatal(err)
	}
	raw, _ := json.Marshal(exported.ClientState)
	target := testDatabase("owner", 0)
	target.Passwords["client"] = &PasswordEntry{}
	result, err := adminImportClientState(t.TempDir(), target, []string{"--password", "client", "--operation-id", "copy", "--state", base64.RawURLEncoding.EncodeToString(raw)})
	if err != nil {
		t.Fatal(err)
	}
	l := result.Password.Limits
	if l.QuotaHeld || l.UsedBytes != 1000 || l.QuotaBytes != 10000 || l.UploadKbps != 800 {
		t.Fatal("transfer lost limits or held target")
	}
	config := buildClientConfig("public", "private", "10.66.66.2", "9000")
	if strings.Contains(config, "quota") || strings.Contains(config, "limits") || strings.Contains(config, "kbps") {
		t.Fatal("management data reached client config")
	}
	if isQuotaDataPacket([]byte("OPAQUEHTTPS|response")) || isQuotaDataPacket([]byte{dtlsKeepaliveByte}) {
		t.Fatal("control channel counted")
	}
	if !isQuotaDataPacket([]byte{4, 0, 0, 0, 1, 2}) {
		t.Fatal("VPN payload not counted")
	}
}

func TestLimitQuickChoicesAndManualUnits(t *testing.T) {
	for _, tc := range []struct {
		value, field string
		want         int64
	}{{"0", "quota", 0}, {"0,8", "down", 800}, {"100", "quota", 100_000_000_000}} {
		got, err := parseClientLimitInput(tc.value, tc.field)
		if err != nil || got != tc.want {
			t.Fatalf("%+v = %d %v", tc, got, err)
		}
	}
	for _, value := range []string{"-1", "NaN", "1e3", "99999999999999999999", "0.0001"} {
		if _, err := parseClientLimitInput(value, "down"); err == nil {
			t.Fatalf("accepted %q", value)
		}
	}
}

func TestImportInstallsLimitsOnAnExistingIdleRuntime(t *testing.T) {
	_, r, dir := limitsTestDB(t)
	state := adminClientState{Version: 1, Password: "client", Limits: ClientLimits{QuotaBytes: 10000, UsedBytes: 200, DownloadKbps: 800}}
	raw, err := json.Marshal(state)
	if err != nil {
		t.Fatal(err)
	}
	_, err = adminImportClientState(dir, db, []string{"--password", "client", "--operation-id", "import", "--state", base64.RawURLEncoding.EncodeToString(raw)})
	if err != nil {
		t.Fatal(err)
	}
	if !r.quotaEnabled.Load() || r.download.rate != 100000 || r.consumeQuota(10001) == nil {
		t.Fatal("imported limits require reconnect or permit unlimited traffic")
	}
}

func TestQuotaReturnMergeIsIdempotentAndUnlimitedReleasesHold(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	_, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "10000", "--quota-used-bytes", "1000", "--quota-hold", "true"})
	if err != nil {
		t.Fatal(err)
	}
	args := []string{"--password", "client", "--operation-id", "return-1", "--down-bytes", "4000", "--up-bytes", "2000", "--quota-used-bytes", "6000"}
	for i := 0; i < 2; i++ {
		if _, err := adminMergeClientTraffic(dir, db, args); err != nil {
			t.Fatal(err)
		}
	}
	if entry.Limits.UsedBytes != 7000 || entry.DownBytes != 4000 || entry.UpBytes != 2000 {
		t.Fatal("retry charged reserve traffic twice")
	}
	args[len(args)-1] = "6001"
	if _, err := adminMergeClientTraffic(dir, db, args); err == nil || entry.Limits.UsedBytes != 7000 {
		t.Fatal("same operation accepted different quota usage")
	}
	_, err = adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "0"})
	if err != nil || entry.Limits.QuotaHeld || r.consumeQuota(1000) != nil {
		t.Fatal("unlimited did not release transfer hold")
	}
	if entry.Limits.UsedBytes != 7000 {
		t.Fatal("unlimited discarded previous usage")
	}
}

func TestPerClientSpeedIsSharedAcrossWorkersButNotDirectionsOrClients(t *testing.T) {
	_, r, dir := limitsTestDB(t)
	_, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--download-kbps", "800"})
	if err != nil {
		t.Fatal(err)
	}
	// Drain the allowed initial burst, then observe aggregate throughput from
	// eight independent workers of the same access (100 kB/s, 80 kB total).
	r.download.mu.Lock()
	r.download.tokens = 0
	r.download.last = time.Now()
	r.download.mu.Unlock()
	ctx, cancel := context.WithTimeout(context.Background(), 4*time.Second)
	defer cancel()
	start := time.Now()
	errors := make(chan error, 8)
	for i := 0; i < 8; i++ {
		go func() { errors <- r.download.wait(ctx, 10000) }()
	}
	// A separate direction and another client's traffic must not wait for it.
	if err := r.upload.wait(ctx, 64000); err != nil {
		t.Fatal(err)
	}
	other, release, ok := acquireAccessWorker(accessIdentity{id: "other", password: "other"})
	if !ok {
		t.Fatal("other client rejected")
	}
	defer release()
	if err := other.download.wait(ctx, 64000); err != nil {
		t.Fatal(err)
	}
	if time.Since(start) > 500*time.Millisecond {
		t.Fatal("unrelated traffic shared the limit")
	}
	for i := 0; i < 8; i++ {
		if err := <-errors; err != nil {
			t.Fatal(err)
		}
	}
	if elapsed := time.Since(start); elapsed < 750*time.Millisecond || elapsed > 3*time.Second {
		t.Fatal("aggregate speed incorrect: " + strconv.FormatFloat(elapsed.Seconds(), 'f', 3, 64))
	}
}

func TestTrafficStatusReportsOwnQuotaAndRecoversWithoutDisconnect(t *testing.T) {
	entry, runtime, dir := limitsTestDB(t)
	db.Passwords["other"] = &PasswordEntry{Limits: ClientLimits{QuotaBytes: 1, UsedBytes: 1}}
	check := func(want string) {
		t.Helper()
		got, ok := clientTrafficStatusResponse(runtime, trafficStatusPrefix+"3")
		if !ok || got != trafficStatusPrefix+"3|"+want {
			t.Fatalf("unexpected own-access availability: %q", got)
		}
		if isQuotaDataPacket([]byte(got)) || currentAccessIdentityState(runtime.identity) != accessIdentityActive {
			t.Fatal("availability disabled the control channel")
		}
	}
	check("available")
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "1000"}); err != nil {
		t.Fatal(err)
	}
	if err := runtime.consumeQuota(1000); err != nil {
		t.Fatal(err)
	}
	check("quota_exhausted")
	if err := runtime.consumeQuota(1); err == nil {
		t.Fatal("quota allowed more data")
	}
	check("quota_exhausted")
	if entry.Limits.UsedBytes != 1000 {
		t.Fatal("control reply consumed quota")
	}
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "2000"}); err != nil {
		t.Fatal(err)
	}
	check("available")
	if err := runtime.consumeQuota(1000); err != nil {
		t.Fatal(err)
	}
	check("quota_exhausted")
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--reset-quota"}); err != nil {
		t.Fatal(err)
	}
	check("available")
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-hold", "true"}); err != nil {
		t.Fatal(err)
	}
	check("paused")
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "0"}); err != nil {
		t.Fatal(err)
	}
	check("available")
}

// Exercises the production connection handler over loopback WRAP + DTLS. The
// WireGuard endpoint is an isolated UDP fixture; no host VPN or provider is used.
func TestTrafficStatusRoundTripWithExhaustedQuotaAndLegacyKeepalive(t *testing.T) {
	for _, mode := range []string{multipathRelayHello, adaptiveTransportHello} {
		t.Run(mode, func(t *testing.T) {
			entry, _, dir := limitsTestDB(t)
			entry.Limits = ClientLimits{QuotaBytes: 8, UsedBytes: 8, ReservedBytes: 8}
			store := newWrapKeyStore()
			if err := store.SetPasswords("owner", []string{"client"}); err != nil {
				t.Fatal(err)
			}
			packets, err := listenWrapped(&net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)}, store)
			if err != nil {
				t.Fatal(err)
			}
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
			defer listener.Close()
			endpoint, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
			if err != nil {
				t.Fatal(err)
			}
			defer endpoint.Close()
			_, pub, err := generateKeyPair()
			if err != nil {
				t.Fatal(err)
			}
			ctx, cancel := context.WithCancel(context.Background())
			defer cancel()
			done := make(chan struct{})
			go func() {
				defer close(done)
				connection, acceptErr := listener.Accept()
				if acceptErr != nil {
					return
				}
				defer connection.Close()
				handleConn(ctx, connection, endpoint.LocalAddr().String(), nil, &wgKeys{serverPublic: pub}, dir)
			}()
			udp, err := net.ListenUDP("udp4", nil)
			if err != nil {
				t.Fatal(err)
			}
			key, err := deriveWrapKey("client")
			if err != nil {
				t.Fatal(err)
			}
			wrapped := &wrapPacketConn{inner: udp, key: key}
			atomic.StoreInt32(&wrapped.selected, 1)
			client, err := dtls.ClientWithOptions(wrapped, listener.Addr(), dtls.WithCertificates(cert),
				dtls.WithInsecureSkipVerify(true), dtls.WithExtendedMasterSecret(dtls.RequireExtendedMasterSecret),
				dtls.WithCipherSuites(dtls.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256))
			if err != nil {
				t.Fatal(err)
			}
			defer func() {
				cancel()
				client.Close()
				listener.Close()
				select {
				case <-done:
				case <-time.After(3 * time.Second):
					t.Error("connection handler did not stop")
				}
			}()
			handshakeCtx, stopHandshake := context.WithTimeout(ctx, 3*time.Second)
			defer stopHandshake()
			if err := client.HandshakeContext(handshakeCtx); err != nil {
				t.Fatal(err)
			}
			write := func(packet []byte) {
				t.Helper()
				client.SetWriteDeadline(time.Now().Add(3 * time.Second))
				if _, err := client.Write(packet); err != nil {
					t.Fatal(err)
				}
			}
			read := func() []byte {
				t.Helper()
				client.SetReadDeadline(time.Now().Add(3 * time.Second))
				buffer := make([]byte, 4096)
				for {
					n, err := client.Read(buffer)
					if err != nil {
						t.Fatal(err)
					}
					if _, _, ack := pathprobe.ParseAck(buffer[:n]); ack {
						continue
					}
					return buffer[:n]
				}
			}
			write([]byte("GETCONF:9000|traffic-status-" + mode + "|client"))
			config := string(read())
			if !strings.Contains(config, trafficStatusCapability) || strings.Contains(config, "quota_exhausted") {
				t.Fatal("GETCONF did not advertise capability or exposed access state")
			}
			write([]byte(mode))
			if mode == adaptiveTransportHello && string(read()) != transportAck {
				t.Fatal("transport negotiation failed")
			}
			write([]byte{dtlsKeepaliveByte})
			if !bytes.Equal(read(), []byte{dtlsKeepaliveByte}) {
				t.Fatal("legacy client received unsolicited status")
			}
			check := func(sequence, state string) {
				t.Helper()
				write([]byte(trafficStatusPrefix + sequence))
				actual := string(read())
				if actual != trafficStatusPrefix+sequence+"|"+state {
					t.Fatalf("wrong traffic availability response: got %q, want %q", actual, trafficStatusPrefix+sequence+"|"+state)
				}
			}
			check("1", "quota_exhausted")
			payload := []byte{4, 0, 0, 0, 1, 2, 3, 4}
			data := payload
			if mode == adaptiveTransportHello {
				data = pathprobe.Frame(nil, payload, pathprobe.Data, 0)
			}
			write(data)
			check("2", "quota_exhausted")
			endpoint.SetReadDeadline(time.Now().Add(25 * time.Millisecond))
			buffer := make([]byte, 64)
			if _, _, err := endpoint.ReadFromUDP(buffer); err == nil {
				t.Fatal("exhausted data reached WireGuard")
			}
			dbMutex.Lock()
			_, err = adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-bytes", "1000"})
			dbMutex.Unlock()
			if err != nil {
				t.Fatal(err)
			}
			check("3", "available")
			if mode == adaptiveTransportHello {
				data = pathprobe.Frame(nil, payload, pathprobe.Data, 1)
			}
			write(data)
			endpoint.SetReadDeadline(time.Now().Add(3 * time.Second))
			n, source, err := endpoint.ReadFromUDP(buffer)
			if err != nil || !bytes.Equal(buffer[:n], payload) {
				t.Fatal("quota restoration did not resume data")
			}
			if _, err := endpoint.WriteToUDP(payload, source); err != nil {
				t.Fatal(err)
			}
			if !bytes.Equal(read(), payload) {
				t.Fatal("download did not resume")
			}
			check("4", "available")
			set := func(args ...string) {
				t.Helper()
				dbMutex.Lock()
				defer dbMutex.Unlock()
				_, e := adminSetClientLimits(dir, db, append([]string{"--password", "client"}, args...))
				if e != nil {
					t.Fatal(e)
				}
			}
			dbMutex.Lock()
			downCap := entry.Limits.DownloadUsedBytes + entry.Limits.unattributed() + int64(len(payload))
			dbMutex.Unlock()
			set("--quota-mode", "split", "--download-quota-bytes", strconv.FormatInt(downCap, 10), "--upload-quota-bytes", "0")
			sendUpload := func(sequence uint64) {
				t.Helper()
				data := payload
				if mode == adaptiveTransportHello {
					data = pathprobe.Frame(nil, payload, pathprobe.Data, sequence)
				}
				write(data)
			}
			receiveUpload := func() *net.UDPAddr {
				t.Helper()
				endpoint.SetReadDeadline(time.Now().Add(3 * time.Second))
				n, a, e := endpoint.ReadFromUDP(buffer)
				if e != nil || !bytes.Equal(buffer[:n], payload) {
					t.Fatal("allowed direction blocked", e)
				}
				return a
			}
			sendUpload(2)
			source = receiveUpload()
			if _, err := endpoint.WriteToUDP(payload, source); err != nil {
				t.Fatal(err)
			}
			if !bytes.Equal(read(), payload) {
				t.Fatal("last allowed download lost")
			}
			check("5", "quota_download_exhausted")
			sendUpload(3)
			source = receiveUpload() // download cap must not stop upload
			if _, err := endpoint.WriteToUDP(payload, source); err != nil {
				t.Fatal(err)
			}
			// Synchronize the downlink reader before lifting its cap below.
			// A control reply travels independently and cannot prove that the
			// previous UDP datagram has already been rejected. A synthetic
			// non-data marker synchronizes this fake WireGuard endpoint.
			barrier := []byte{dtlsKeepaliveByte}
			if _, err := endpoint.WriteToUDP(barrier, source); err != nil {
				t.Fatal(err)
			}
			if !bytes.Equal(read(), barrier) {
				t.Fatal("exhausted download reached client before downlink barrier")
			}
			check("6", "quota_download_exhausted") // dropped download must not precede control reply
			dbMutex.Lock()
			upCap := entry.Limits.UploadUsedBytes + entry.Limits.unattributed()
			dbMutex.Unlock()
			set("--download-quota-bytes", "0", "--upload-quota-bytes", strconv.FormatInt(upCap, 10))
			check("7", "quota_upload_exhausted")
			sendUpload(4)
			check("8", "quota_upload_exhausted")
			endpoint.SetReadDeadline(time.Now().Add(25 * time.Millisecond))
			if _, _, err := endpoint.ReadFromUDP(buffer); err == nil {
				t.Fatal("exhausted upload reached WireGuard")
			}
			set("--upload-quota-bytes", "0")
			check("9", "available")
		})
	}
}

func TestTrafficStatusRejectsInvalidRequestsAndRevokedAccess(t *testing.T) {
	entry, runtime, _ := limitsTestDB(t)
	for _, request := range []string{"", trafficStatusPrefix, trafficStatusPrefix + "0", trafficStatusPrefix + "01",
		trafficStatusPrefix + "-1", trafficStatusPrefix + "1|other", trafficStatusPrefix + "1\n", trafficStatusPrefix + strings.Repeat("9", 80)} {
		if response, ok := clientTrafficStatusResponse(runtime, request); ok || response != "" {
			t.Fatal("invalid request accepted")
		}
	}
	entry.IsDeactivated = true
	if _, ok := clientTrafficStatusResponse(runtime, trafficStatusPrefix+"1"); ok {
		t.Fatal("deactivated access received status")
	}
	entry.IsDeactivated = false
	entry.ExpiresAt = 1
	if _, ok := clientTrafficStatusResponse(runtime, trafficStatusPrefix+"1"); ok {
		t.Fatal("expired access received status")
	}
	delete(db.Passwords, "client")
	if _, ok := clientTrafficStatusResponse(runtime, trafficStatusPrefix+"1"); ok {
		t.Fatal("removed access received status")
	}
}

func TestDirectionalQuotaPreservesUsageAcrossModesAndCrash(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	set := func(args ...string) {
		t.Helper()
		if _, err := adminSetClientLimits(dir, db, append([]string{"--password", "client"}, args...)); err != nil {
			t.Fatal(err)
		}
	}
	set("--quota-bytes", "10000")
	if r.consumeDirectionalQuota(1000, true) != nil || r.consumeDirectionalQuota(2000, false) != nil {
		t.Fatal("initial data rejected")
	}
	set("--quota-mode", "split", "--download-quota-bytes", "1500", "--upload-quota-bytes", "5000")
	if entry.Limits.UsedBytes != 3000 || entry.Limits.DownloadUsedBytes != 1000 || entry.Limits.UploadUsedBytes != 2000 {
		t.Fatal("mode switch reset usage")
	}
	if r.consumeDirectionalQuota(600, true) == nil {
		t.Fatal("download exceeded cap")
	}
	if entry.Limits.trafficStatus() != "quota_download_exhausted" {
		t.Fatal(entry.Limits.trafficStatus())
	}
	if r.consumeDirectionalQuota(1000, false) != nil {
		t.Fatal("download cap blocked upload")
	}
	set("--quota-mode", "total")
	if entry.Limits.UsedBytes != 4500 {
		t.Fatal("split usage lost")
	}
	set("--quota-mode", "split")
	if r.consumeDirectionalQuota(1, true) == nil {
		t.Fatal("switch granted download quota")
	}
	if err := saveDB(); err != nil {
		t.Fatal(err)
	}
	loaded, err := loadDatabaseFile(dbFile)
	if err != nil {
		t.Fatal(err)
	}
	if err = recoverClientQuotas(loaded); err != nil {
		t.Fatal(err)
	}
	l := loaded.Passwords["client"].Limits
	if !l.exhaustedDirection(true) || l.DownloadUsedBytes < 1500 || l.UploadUsedBytes < 3000 {
		t.Fatal("restart granted allowance")
	}
	set("--reset-quota")
	if entry.Limits.UsedBytes != 0 || entry.Limits.DownloadUsedBytes != 0 || entry.Limits.UploadUsedBytes != 0 {
		t.Fatal("explicit reset incomplete")
	}
}

func TestLegacyQuotaUsageIsNeverRegrantedBySplitMode(t *testing.T) {
	entry, r, dir := limitsTestDB(t)
	entry.Limits = ClientLimits{QuotaBytes: 10000, UsedBytes: 4000, ReservedBytes: 4000}
	_, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-mode", "split", "--download-quota-bytes", "5000", "--upload-quota-bytes", "5000"})
	if err != nil {
		t.Fatal(err)
	}
	if r.consumeDirectionalQuota(1000, true) != nil || r.consumeDirectionalQuota(1000, false) != nil {
		t.Fatal("legacy remainder accounting incorrect")
	}
	if r.consumeDirectionalQuota(1, true) == nil || r.consumeDirectionalQuota(1, false) == nil {
		t.Fatal("legacy usage was forgotten")
	}
	if entry.Limits.UsedBytes != 6000 || entry.Limits.unattributed() != 4000 {
		t.Fatal("legacy total fabricated")
	}
	encoded, err := encodeClientTransfer("ABCDEFGHJKLMNPQR", entry)
	if err != nil {
		t.Fatal(err)
	}
	var payload clientTransferPayload
	if json.Unmarshal([]byte(encoded), &payload) != nil || payload.Version != 3 {
		t.Fatal("unsafe transfer version")
	}
	payload.Version = 2
	raw, _ := json.Marshal(payload)
	if _, err := decodeClientTransfer(string(raw)); err == nil {
		t.Fatal("directional quota accepted in old envelope")
	}
}

func TestDirectionalMergeIsIdempotentAndCounterValidationIsAtomic(t *testing.T) {
	entry, _, dir := limitsTestDB(t)
	entry.Limits = ClientLimits{QuotaMode: "split", DownloadQuotaBytes: 1000, UploadQuotaBytes: 2000}
	args := []string{"--password", "client", "--operation-id", "split-return", "--quota-used-bytes", "2000", "--download-used-bytes", "1000", "--upload-used-bytes", "1000"}
	for i := 0; i < 2; i++ {
		if _, err := adminMergeClientTraffic(dir, db, args); err != nil {
			t.Fatal(err)
		}
	}
	if entry.Limits.UsedBytes != 2000 || entry.Limits.DownloadUsedBytes != 1000 || entry.Limits.UploadUsedBytes != 1000 {
		t.Fatal("merge lost or doubled usage")
	}
	args[len(args)-1] = "999"
	if _, err := adminMergeClientTraffic(dir, db, args); err == nil {
		t.Fatal("conflicting idempotence key accepted")
	}
	before := entry.Limits
	if _, err := adminSetClientLimits(dir, db, []string{"--password", "client", "--quota-used-bytes", "1"}); err == nil {
		t.Fatal("inconsistent counters accepted")
	}
	if entry.Limits.UsedBytes != before.UsedBytes {
		t.Fatal("failed edit mutated counters")
	}
}
