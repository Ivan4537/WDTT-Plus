package main

import (
	"encoding/binary"
	"sync"
	"time"
)

// The relay's TCP stack negotiates timestamps but does not reject old TSval.
// Keep a conservative PAWS floor from the SYN and the receiver's own timestamp
// echoes. Do not predict its receive window or update the floor from arbitrary
// data packets: reordered segments must remain acceptable to the TCP receiver.
type applicationTCPGuard struct {
	sync.Mutex
	flows map[applicationFlow]*applicationTCPClock
}

type applicationTCPClock struct {
	sequence   uint32
	recent     uint32
	negotiated bool
	seen       time.Time
	reply      []byte
	ack        uint32
	next       uint32
}

const applicationTCPClockLimit = 8192

func applicationTCPTimestamp(packet []byte) (value, echo uint32, present, valid bool) {
	offset := int(packet[0]&15) * 4
	end := offset + int(packet[offset+12]>>4)*4
	for i := offset + 20; i < end; {
		switch packet[i] {
		case 0:
			return value, echo, present, true
		case 1:
			i++
		default:
			if i+1 >= end || packet[i+1] < 2 || i+int(packet[i+1]) > end {
				return 0, 0, false, false
			}
			// This relay has no TCP MD5 or TCP-AO keys. Never turn an
			// unverified authenticated segment into ordinary TCP payload.
			if packet[i] == 19 || packet[i] == 29 {
				return 0, 0, false, false
			}
			if packet[i] == 8 {
				if packet[i+1] != 10 || present {
					return 0, 0, false, false
				}
				value = binary.BigEndian.Uint32(packet[i+2 : i+6])
				echo = binary.BigEndian.Uint32(packet[i+6 : i+10])
				present = true
			}
			i += int(packet[i+1])
		}
	}
	return value, echo, present, true
}

// Caller has already validated the IPv4/TCP header bounds. Only a valid SYN
// may establish a clock; malformed/checksum-invalid packets cannot poison it.
func (g *applicationTCPGuard) accept(flow applicationFlow, packet []byte, now time.Time) (bool, []byte) {
	packet = packet[:int(binary.BigEndian.Uint16(packet[2:4]))]
	offset := int(packet[0]&15) * 4
	flags := packet[offset+13]
	value, _, present, valid := applicationTCPTimestamp(packet)
	if !valid {
		return false, nil
	}
	g.Lock()
	defer g.Unlock()
	clock := g.flows[flow]
	sequence := binary.BigEndian.Uint32(packet[offset+4 : offset+8])
	if flags&0x12 == 2 && (clock == nil || clock.sequence != sequence) {
		if !applicationTCPChecksumValid(packet) {
			return false, nil
		}
		if !present {
			delete(g.flows, flow)
			return true, nil
		}
		if g.flows == nil {
			g.flows = make(map[applicationFlow]*applicationTCPClock)
		}
		if len(g.flows) >= applicationTCPClockLimit {
			for key, previous := range g.flows {
				if now.Sub(previous.seen) > 5*time.Minute {
					delete(g.flows, key)
				}
			}
			if len(g.flows) >= applicationTCPClockLimit && clock == nil {
				return false, nil
			}
		}
		g.flows[flow] = &applicationTCPClock{sequence: sequence, recent: value, seen: now}
		return true, nil
	}
	if clock == nil || !clock.negotiated || flags&4 != 0 {
		return true, nil
	}
	// Signed serial arithmetic also accepts a normal 32-bit timestamp wrap.
	// RFC 7323 does not use timestamps to validate RSTs. A connection without
	// negotiated timestamps keeps its ordinary TCP behavior.
	if !present {
		return false, append([]byte(nil), clock.reply...)
	}
	if int32(value-clock.recent) < 0 {
		if now.Sub(clock.seen) > 24*24*time.Hour {
			delete(g.flows, flow)
			return true, nil
		}
		return false, append([]byte(nil), clock.reply...)
	}
	return true, nil
}

func (g *applicationTCPGuard) observe(packet []byte, now time.Time) {
	flow, ok := parseApplicationFlow(packet)
	if !ok || flow.Protocol != 6 {
		return
	}
	packet = packet[:int(binary.BigEndian.Uint16(packet[2:4]))]
	flow.Source, flow.Target = flow.Target, flow.Source
	offset := int(packet[0]&15) * 4
	flags := packet[offset+13]
	if flags&0x14 != 0x10 {
		return
	}
	_, echo, present, valid := applicationTCPTimestamp(packet)
	if !valid {
		return
	}
	g.Lock()
	defer g.Unlock()
	clock := g.flows[flow]
	if clock == nil {
		return
	}
	if flags&2 != 0 {
		if binary.BigEndian.Uint32(packet[offset+8:offset+12]) != clock.sequence+1 {
			return
		}
		if !present {
			delete(g.flows, flow)
			return
		}
		clock.negotiated = true
	}
	if !clock.negotiated || !present {
		return
	}
	if int32(echo-clock.recent) > 0 {
		clock.recent, clock.seen = echo, now
	}
	ack := binary.BigEndian.Uint32(packet[offset+8 : offset+12])
	if len(clock.reply) != 0 && int32(ack-clock.ack) < 0 {
		return
	}
	reply := applicationTCPAck(packet)
	next := binary.BigEndian.Uint32(reply[offset+4 : offset+8])
	if len(clock.reply) != 0 && int32(next-clock.next) < 0 {
		binary.BigEndian.PutUint32(reply[offset+4:offset+8], clock.next)
		applicationTCPSetChecksum(reply)
	} else {
		clock.next = next
	}
	clock.reply, clock.ack = reply, ack
}

func applicationTCPChecksumValid(packet []byte) bool {
	offset := int(packet[0]&15) * 4
	pseudo := make([]byte, 12+len(packet)-offset)
	copy(pseudo, packet[12:20])
	pseudo[9] = 6
	binary.BigEndian.PutUint16(pseudo[10:12], uint16(len(packet)-offset))
	copy(pseudo[12:], packet[offset:])
	return applicationChecksum(packet[:offset]) == 0 && applicationChecksum(pseudo) == 0
}

// A PAWS rejection sends the receiver's last ACK, never the rejected payload.
// Remove data and SYN/FIN while retaining the advertised window and TS echo.
func applicationTCPAck(packet []byte) []byte {
	offset := int(packet[0]&15) * 4
	end := offset + int(packet[offset+12]>>4)*4
	value, echo, present, _ := applicationTCPTimestamp(packet)
	size := offset + 20
	if present {
		size += 12
	}
	reply := make([]byte, size)
	copy(reply, packet[:offset+20])
	sequence := binary.BigEndian.Uint32(reply[offset+4:offset+8]) + uint32(len(packet)-end)
	if reply[offset+13]&2 != 0 {
		sequence++
	}
	if reply[offset+13]&1 != 0 {
		sequence++
	}
	binary.BigEndian.PutUint32(reply[offset+4:offset+8], sequence)
	reply[offset+13] = 0x10
	reply[offset+12] = byte((size - offset) / 4 << 4)
	if present {
		copy(reply[offset+20:], []byte{1, 1, 8, 10})
		binary.BigEndian.PutUint32(reply[offset+24:offset+28], value)
		binary.BigEndian.PutUint32(reply[offset+28:offset+32], echo)
	}
	reply[offset+18], reply[offset+19] = 0, 0
	binary.BigEndian.PutUint16(reply[2:4], uint16(len(reply)))
	reply[10], reply[11] = 0, 0
	binary.BigEndian.PutUint16(reply[10:12], applicationChecksum(reply[:offset]))
	applicationTCPSetChecksum(reply)
	return reply
}

func applicationTCPSetChecksum(packet []byte) {
	offset := int(packet[0]&15) * 4
	packet[offset+16], packet[offset+17] = 0, 0
	pseudo := make([]byte, 12+len(packet)-offset)
	copy(pseudo, packet[12:20])
	pseudo[9] = 6
	binary.BigEndian.PutUint16(pseudo[10:12], uint16(len(packet)-offset))
	copy(pseudo[12:], packet[offset:])
	binary.BigEndian.PutUint16(packet[offset+16:offset+18], applicationChecksum(pseudo))
}
