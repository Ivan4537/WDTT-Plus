package main

import (
	"bytes"
	"log"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestTrafficStatusRequiresExplicitAuthenticatedCapability(t *testing.T) {
	for _, config := range []string{"[Interface]", "# WDTT_TRAFFIC_STATUS=0", "# WDTT_TRAFFIC_STATUS=1 extra",
		"# WDTT_TRAFFIC_STATUS=1\n# WDTT_TRAFFIC_STATUS=1", "PrivateKey=# WDTT_TRAFFIC_STATUS=1"} {
		if supportsTrafficStatus(config) {
			t.Fatal("legacy or invalid capability accepted")
		}
	}
	if !supportsTrafficStatus("# WDTT_TRAFFIC_STATUS=1\n[Interface]") {
		t.Fatal("capability not detected")
	}
}

func TestTrafficStatusPollIsSharedAndBoundedAcrossWorkers(t *testing.T) {
	var tracker trafficStatusTracker
	now := time.Unix(100, 0)
	var wg sync.WaitGroup
	requests := make(chan string, 108)
	for i := 0; i < 108; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			if request := tracker.request(now); request != "" {
				requests <- request
			}
		}()
	}
	wg.Wait()
	close(requests)
	if len(requests) != 1 || <-requests != trafficStatusPrefix+"1" {
		t.Fatal("workers flooded status requests")
	}
	if tracker.request(now.Add(4*time.Second)) != "" || tracker.request(now.Add(5*time.Second)) != trafficStatusPrefix+"2" {
		t.Fatal("status poll is unbounded or never retries")
	}
}

func TestTrafficStatusBlocksOnlyDataAndResumesWatchdogWithFreshEvidence(t *testing.T) {
	d := &Dispatcher{}
	now := time.Unix(100, 0)
	d.trafficStatus.request(now)
	var output bytes.Buffer
	previous := log.Writer()
	log.SetOutput(&output)
	t.Cleanup(func() { log.SetOutput(previous) })
	d.noteUserTrafficSent(now)
	if !d.handleTrafficStatus([]byte(trafficStatusPrefix+"1|quota_exhausted")) || !d.trafficStatus.blocked.Load() {
		t.Fatal("exhaustion was not applied")
	}
	d.noteUserTrafficSent(now)
	if _, stalled := d.claimStalledUserTraffic(now.Add(time.Minute), 45*time.Second); stalled {
		t.Fatal("known quota triggered transport recovery")
	}
	d.noteUserTrafficResponse() // A delayed data packet or keepalive cannot clear the quota.
	if !d.trafficStatus.blocked.Load() {
		t.Fatal("data response cleared authoritative quota")
	}
	d.trafficStatus.request(now.Add(5 * time.Second))
	d.handleTrafficStatus([]byte(trafficStatusPrefix + "2|quota_exhausted"))
	if strings.Count(output.String(), "TRAFFIC_STATUS_V1|quota_exhausted") != 1 {
		t.Fatal("repeated state flooded logs")
	}
	d.trafficStatus.request(now.Add(10 * time.Second))
	d.handleTrafficStatus([]byte(trafficStatusPrefix + "3|available"))
	d.handleTrafficStatus([]byte(trafficStatusPrefix + "2|quota_exhausted"))
	if d.trafficStatus.blocked.Load() {
		t.Fatal("old worker response restored stale quota state")
	}
	if _, stalled := d.claimStalledUserTraffic(now.Add(time.Minute), 45*time.Second); stalled {
		t.Fatal("pre-resume watchdog was retained")
	}
	d.noteUserTrafficSent(now.Add(time.Minute))
	if _, stalled := d.claimStalledUserTraffic(now.Add(2*time.Minute), 45*time.Second); !stalled {
		t.Fatal("real failures no longer detected after resume")
	}
	if strings.Count(output.String(), "TRAFFIC_STATUS_V1|available") != 1 {
		t.Fatal("resume not logged")
	}
}

func TestTrafficStatusRejectsMalformedUnsolicitedAndFutureReplies(t *testing.T) {
	d := &Dispatcher{}
	for _, packet := range []string{trafficStatusPrefix + "1|quota_exhausted", trafficStatusPrefix + "0|available",
		trafficStatusPrefix + "01|available", trafficStatusPrefix + "1|unknown", trafficStatusPrefix + "1|available\nsecret",
		trafficStatusPrefix + "1|available|extra", trafficStatusPrefix + strings.Repeat("9", 80)} {
		d.handleTrafficStatus([]byte(packet))
		if d.trafficStatus.state != "" {
			t.Fatal("unrequested or malformed state applied")
		}
	}
	d.trafficStatus.request(time.Now())
	d.handleTrafficStatus([]byte(trafficStatusPrefix + "2|quota_exhausted"))
	if d.trafficStatus.blocked.Load() {
		t.Fatal("future sequence accepted")
	}
	if d.handleTrafficStatus([]byte{4, 0, 0, 0}) {
		t.Fatal("VPN data consumed as control")
	}
}

func TestTrafficStatusKeepsRecoveryControlPacketsUsable(t *testing.T) {
	var tracker trafficStatusTracker
	tracker.blocked.Store(true)
	tracker.uploadBlocked.Store(true)
	for _, packet := range [][]byte{
		[]byte(opaqueHTTPSRequestPrefix + "fixture"),
		[]byte(updateMetadataRequestPrefix + "fixture"),
		[]byte(trafficStatusPrefix + "1"), {keepaliveByte},
	} {
		if tracker.blocksPacket(packet) {
			t.Fatal("quota blocked recovery/control RPC")
		}
	}
	for _, kind := range []byte{1, 2, 3, 4} {
		if !tracker.blocksPacket([]byte{kind, 0, 0, 0, 1}) {
			t.Fatal("quota did not suspend queued WireGuard packet")
		}
	}
}

func TestDownloadQuotaDoesNotBlockUploadOrRecovery(t *testing.T) {
	d := &Dispatcher{}
	d.trafficStatus.request(time.Now())
	if !d.handleTrafficStatus([]byte(trafficStatusPrefix + "1|quota_download_exhausted")) {
		t.Fatal("status ignored")
	}
	if !d.trafficStatus.blocked.Load() || d.trafficStatus.blocksPacket([]byte{4, 0, 0, 0, 1}) {
		t.Fatal("download limit blocked upload")
	}
	d.trafficStatus.request(time.Now().Add(trafficStatusPollInterval))
	d.handleTrafficStatus([]byte(trafficStatusPrefix + "2|quota_upload_exhausted"))
	if !d.trafficStatus.blocksPacket([]byte{4, 0, 0, 0, 1}) || d.trafficStatus.blocksPacket([]byte(opaqueHTTPSRequestPrefix+"fixture")) {
		t.Fatal("upload/control policy incorrect")
	}
}
