package main

import (
	"encoding/binary"
	"net/netip"
	"testing"
	"time"
)

func TestHotspotApplicationOwnerUsesFreshSnapshot(t *testing.T) {
	flow := applicationFlow{
		Protocol: 6,
		Source:   netip.MustParseAddrPort("10.0.0.2:32000"),
		Target:   netip.MustParseAddrPort("198.18.0.1:443"),
	}
	const pid = 321
	opening := make([]byte, 28)
	binary.LittleEndian.PutUint32(opening[0:4], 1)
	binary.LittleEndian.PutUint32(opening[4:8], mibTCPStateSynSent)
	local, peer := flow.Source.Addr().As4(), flow.Target.Addr().As4()
	copy(opening[8:12], local[:])
	binary.BigEndian.PutUint16(opening[12:14], flow.Source.Port())
	copy(opening[16:20], peer[:])
	binary.BigEndian.PutUint16(opening[20:22], flow.Target.Port())
	binary.LittleEndian.PutUint32(opening[24:28], pid)
	empty := make([]byte, 4)

	cases := []struct {
		name           string
		cached, actual []byte
		owner          uint32
	}{
		{"new_local_connection", empty, opening, pid},
		{"expired_socket_cannot_own_forwarded_traffic", opening, empty, 0},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			table := &appOwnerTable{exactSource: true, at: time.Now(), tcp: tc.cached}
			reads := 0
			owner := table.lookupOwner(flow, func(protocol byte) []byte {
				reads++
				if protocol != flow.Protocol {
					t.Fatalf("read snapshot for protocol %d", protocol)
				}
				return tc.actual
			})
			if owner != tc.owner || reads != 1 {
				t.Fatalf("found owner %d after %d reads, want owner %d and one fresh read", owner, reads, tc.owner)
			}
		})
	}
}
