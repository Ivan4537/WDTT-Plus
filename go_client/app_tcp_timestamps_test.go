package main

import (
	"encoding/binary"
	"net/netip"
	"testing"
	"time"
)

func timestampTestPacket(reply bool, flags byte, sequence, ack, timestamp, echo uint32, timestamps bool, data string) []byte {
	size := 40
	if timestamps {
		size += 12
	}
	p := make([]byte, size+len(data))
	p[0], p[8], p[9] = 0x45, 64, 6
	binary.BigEndian.PutUint16(p[2:4], uint16(len(p)))
	copy(p[12:20], []byte{10, 0, 0, 2, 198, 18, 0, 1})
	binary.BigEndian.PutUint16(p[20:22], 40000)
	binary.BigEndian.PutUint16(p[22:24], 443)
	if reply {
		copy(p[12:20], []byte{198, 18, 0, 1, 10, 0, 0, 2})
		binary.BigEndian.PutUint16(p[20:22], 443)
		binary.BigEndian.PutUint16(p[22:24], 40000)
	}
	binary.BigEndian.PutUint32(p[24:28], sequence)
	binary.BigEndian.PutUint32(p[28:32], ack)
	p[32], p[33] = byte((size-20)/4<<4), flags
	binary.BigEndian.PutUint16(p[34:36], 65535)
	if timestamps {
		copy(p[40:44], []byte{1, 1, 8, 10})
		binary.BigEndian.PutUint32(p[44:48], timestamp)
		binary.BigEndian.PutUint32(p[48:52], echo)
	}
	copy(p[size:], data)
	binary.BigEndian.PutUint16(p[10:12], applicationChecksum(p[:20]))
	applicationTCPSetChecksum(p)
	return p
}

func timestampTestHandshake(t *testing.T, g *applicationTCPGuard, now time.Time, timestamp uint32, enabled bool) applicationFlow {
	t.Helper()
	syn := timestampTestPacket(false, 2, 100, 0, timestamp, 0, enabled, "")
	flow, ok := parseApplicationFlow(syn)
	if !ok {
		t.Fatal("invalid fixture")
	}
	if accepted, _ := g.accept(flow, syn, now); !accepted {
		t.Fatal("SYN refused")
	}
	g.observe(timestampTestPacket(true, 0x12, 200, 101, 5000, timestamp, enabled, ""), now)
	return flow
}

func TestApplicationRelayRejectsUnsupportedTcpAuthentication(t *testing.T) {
	for _, option := range [][]byte{{19, 18, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1}, {29, 4, 0, 0}} {
		for _, flags := range []byte{2, 0x18} {
			p := timestampTestPacket(false, flags, 100, 0, 0, 0, false, "")
			p = append(p, option...)
			p[32] = byte((20 + len(option)) / 4 << 4)
			binary.BigEndian.PutUint16(p[2:4], uint16(len(p)))
			p[10], p[11] = 0, 0
			binary.BigEndian.PutUint16(p[10:12], applicationChecksum(p[:20]))
			applicationTCPSetChecksum(p)
			flow, ok := parseApplicationFlow(p)
			if !ok || !applicationTCPChecksumValid(p) {
				t.Fatal("invalid packet fixture")
			}
			var guard applicationTCPGuard
			if accepted, _ := guard.accept(flow, p, time.Now()); accepted {
				t.Fatalf("unsupported TCP authentication option %d accepted (flags %x)", option[0], flags)
			}
			if len(guard.flows) != 0 {
				t.Fatal("unverified authentication changed the timestamp state")
			}
		}
	}
}

func TestApplicationTimestampsRejectOldPayloadAndReturnValidAck(t *testing.T) {
	now := time.Now()
	var g applicationTCPGuard
	flow := timestampTestHandshake(t, &g, now, 700000, true)
	p := timestampTestPacket(false, 0x18, 101, 201, 100000, 5000, true, "discard this payload")
	accepted, ack := g.accept(flow, p, now)
	if accepted || len(ack) != 52 || !applicationTCPChecksumValid(ack) || ack[33] != 0x10 || binary.BigEndian.Uint32(ack[24:28]) != 201 || binary.BigEndian.Uint32(ack[28:32]) != 101 {
		t.Fatalf("old segment accepted=%v, bad ACK %x", accepted, ack)
	}
	_, echo, present, valid := applicationTCPTimestamp(ack)
	if !valid || !present || echo != 700000 {
		t.Fatal("ACK lost receiver timestamp echo")
	}
	if accepted, ack := g.accept(flow, timestampTestPacket(false, 0x18, 101, 201, 0, 0, false, "missing option"), now); accepted || len(ack) == 0 {
		t.Fatal("negotiated timestamp was silently removed")
	}
}

func TestApplicationTimestampsPreserveNormalTcpCases(t *testing.T) {
	for _, tc := range []struct {
		name                   string
		recent, value          uint32
		flags                  byte
		timestamps, negotiated bool
	}{
		{"equal", 700000, 700000, 0x18, true, true},
		{"newer", 700000, 700001, 0x18, true, true},
		{"wrap", 0xfffffff0, 12, 0x18, true, true},
		{"reset", 700000, 1, 0x14, true, true},
		{"no-negotiation", 700000, 1, 0x18, true, false},
		{"no-timestamps", 700000, 0, 0x18, false, false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			now := time.Now()
			var g applicationTCPGuard
			flow := timestampTestHandshake(t, &g, now, tc.recent, tc.negotiated)
			p := timestampTestPacket(false, tc.flags, 101, 201, tc.value, 5000, tc.timestamps, "real data")
			if accepted, _ := g.accept(flow, p, now); !accepted {
				t.Fatal("legitimate segment refused")
			}
		})
	}
}

func TestApplicationTimestampsOnlyReceiverEchoAdvancesFloor(t *testing.T) {
	now := time.Now()
	var g applicationTCPGuard
	flow := timestampTestHandshake(t, &g, now, 100, true)
	// An out-of-order segment and its retransmission cannot advance TS.Recent.
	for _, value := range []uint32{300, 200} {
		p := timestampTestPacket(false, 0x18, 401, 201, value, 5000, true, "later data")
		if accepted, _ := g.accept(flow, p, now); !accepted {
			t.Fatal("reordered data refused")
		}
	}
	g.observe(timestampTestPacket(true, 0x10, 201, 501, 5001, 200, true, ""), now)
	if accepted, _ := g.accept(flow, timestampTestPacket(false, 0x18, 501, 201, 150, 5001, true, "old"), now); accepted {
		t.Fatal("receiver-confirmed floor not enforced")
	}
	if accepted, _ := g.accept(flow, timestampTestPacket(false, 0x18, 501, 201, 200, 5001, true, "repeat"), now); !accepted {
		t.Fatal("equal-timestamp retransmission refused")
	}
}

func TestApplicationTimestampsArePerConnectionAndResetWithNewSyn(t *testing.T) {
	now := time.Now()
	var g applicationTCPGuard
	flow := timestampTestHandshake(t, &g, now, 700000, true)
	other := flow
	other.Source = netip.AddrPortFrom(flow.Source.Addr(), flow.Source.Port()+1)
	p := timestampTestPacket(false, 0x18, 101, 201, 1, 5000, true, "unrelated")
	if accepted, _ := g.accept(other, p, now); !accepted {
		t.Fatal("clock leaked across source ports")
	}
	if accepted, _ := g.accept(flow, timestampTestPacket(false, 2, 900, 0, 10, 0, true, ""), now); !accepted {
		t.Fatal("new connection refused")
	}
	g.observe(timestampTestPacket(true, 0x12, 1000, 901, 8000, 10, true, ""), now)
	if accepted, _ := g.accept(flow, timestampTestPacket(false, 0x18, 901, 1001, 11, 8000, true, "real"), now); !accepted {
		t.Fatal("old connection clock survived reuse")
	}
}

func TestApplicationTimestampsIgnoreOldAckAndExpireIdleClock(t *testing.T) {
	now := time.Now()
	var g applicationTCPGuard
	flow := timestampTestHandshake(t, &g, now, 100, true)
	g.observe(timestampTestPacket(true, 0x18, 201, 500, 5001, 200, true, "reply"), now)
	g.observe(timestampTestPacket(true, 0x10, 201, 101, 5002, 100, true, ""), now)
	accepted, ack := g.accept(flow, timestampTestPacket(false, 0x18, 500, 206, 150, 5002, true, "old"), now)
	if accepted || binary.BigEndian.Uint32(ack[28:32]) != 500 {
		t.Fatal("old ACK regressed receiver state")
	}
	// An ACK repeated in response to rejected traffic must not refresh idle
	// timestamp state indefinitely.
	g.observe(ack, now.Add(23*24*time.Hour))
	if accepted, _ := g.accept(flow, timestampTestPacket(false, 0x18, 500, 206, 1, 5002, true, "idle"), now.Add(25*24*time.Hour)); !accepted {
		t.Fatal("24-day idle clock froze connection")
	}
}

func TestApplicationTimestampsCannotLearnFromInvalidSyn(t *testing.T) {
	for _, malformed := range []bool{false, true} {
		var g applicationTCPGuard
		p := timestampTestPacket(false, 2, 100, 0, 900000, 0, true, "")
		flow, _ := parseApplicationFlow(p)
		if malformed {
			p[43] = 9 // A timestamp option must be exactly ten bytes.
			applicationTCPSetChecksum(p)
		} else {
			p[44] ^= 1 // Invalid TCP checksum.
		}
		if accepted, _ := g.accept(flow, p, time.Now()); accepted || len(g.flows) != 0 {
			t.Fatal("invalid SYN established timestamp state")
		}
	}
	var g applicationTCPGuard
	now := time.Now()
	flow := timestampTestHandshake(t, &g, now, 700000, true)
	p := timestampTestPacket(false, 2, 900, 0, 0, 0, false, "")
	p[36] ^= 1
	if accepted, _ := g.accept(flow, p, now); accepted || g.flows[flow] == nil || !g.flows[flow].negotiated {
		t.Fatal("invalid SYN cleared an existing timestamp clock")
	}
}
