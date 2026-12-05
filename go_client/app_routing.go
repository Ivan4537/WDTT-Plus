package main

import (
	"encoding/binary"
	"errors"
	"net/netip"
	"strings"
)

type applicationRouting struct {
	Mode  string   `json:"mode"`
	Paths []string `json:"paths"`
}

func validateApplicationRouting(value *applicationRouting) error {
	if value == nil {
		return nil
	}
	if value.Mode != "all" && value.Mode != "exclude" && value.Mode != "include" || len(value.Paths) > 32 || value.Mode == "all" && len(value.Paths) != 0 {
		return errors.New("invalid application routing")
	}
	total := 0
	for _, path := range value.Paths {
		total += len(path)
		if len(path) < 7 || len(path) > 1024 || !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) || path[1:3] != `:\` || !strings.HasSuffix(strings.ToLower(path), ".exe") || strings.ContainsAny(path, "\x00\r\n*?<>|\"") || strings.Contains(path[2:], ":") {
			return errors.New("invalid executable path")
		}
		for _, component := range strings.Split(path[3:], `\`) {
			if component == "" || component == "." || component == ".." || strings.TrimRight(component, ". ") != component {
				return errors.New("invalid executable path")
			}
		}
	}
	if total > 6000 || value.Mode != "all" && len(value.Paths) == 0 {
		return errors.New("empty or oversized application routing")
	}
	return nil
}

// Unknown owners, fragments, DNS and non-TCP/UDP stay on the protected path.
// Never infer ownership from an executable's base name or an ambiguous UDP port.
func applicationDirect(value *applicationRouting, path string) bool {
	if value == nil || value.Mode == "all" || path == "" {
		return false
	}
	selected := false
	for _, candidate := range value.Paths {
		if strings.EqualFold(candidate, path) {
			selected = true
			break
		}
	}
	return value.Mode == "exclude" && selected || value.Mode == "include" && !selected
}

type applicationFlow struct {
	Protocol       byte
	Source, Target netip.AddrPort
}

func parseApplicationFlow(packet []byte) (applicationFlow, bool) {
	if len(packet) < 28 || packet[0]>>4 != 4 {
		return applicationFlow{}, false
	}
	header := int(packet[0]&15) * 4
	total := int(binary.BigEndian.Uint16(packet[2:4]))
	if header < 20 || total > len(packet) || total < header+8 || binary.BigEndian.Uint16(packet[6:8])&0x3fff != 0 || packet[9] != 6 && packet[9] != 17 {
		return applicationFlow{}, false
	}
	if packet[9] == 6 && (total < header+20 || int(packet[header+12]>>4)*4 < 20 || header+int(packet[header+12]>>4)*4 > total) {
		return applicationFlow{}, false
	}
	source := netip.AddrFrom4([4]byte(packet[12:16]))
	target := netip.AddrFrom4([4]byte(packet[16:20]))
	sp, dp := binary.BigEndian.Uint16(packet[header:header+2]), binary.BigEndian.Uint16(packet[header+2:header+4])
	if sp == 0 || dp == 0 || dp == 53 || !target.IsGlobalUnicast() || target.IsLoopback() {
		return applicationFlow{}, false
	}
	return applicationFlow{packet[9], netip.AddrPortFrom(source, sp), netip.AddrPortFrom(target, dp)}, true
}

// IP Helper's IPv4 owner tables store address/port bytes in network order,
// despite the surrounding DWORD fields being little-endian.
const mibTCPStateSynSent = 3

func applicationOwnerPID(buf []byte, flow applicationFlow, exactSource bool) (uint32, bool) {
	width, offset := 24, 4
	if flow.Protocol == 17 {
		width, offset = 12, 0
	} else if flow.Protocol != 6 {
		return 0, false
	}
	if len(buf) < 4 {
		return 0, false
	}
	count := int(binary.LittleEndian.Uint32(buf[:4]))
	if count > (len(buf)-4)/width {
		return 0, false
	}
	var owner uint32
	for i := 0; i < count; i++ {
		row := buf[4+i*width : 4+(i+1)*width]
		local := netip.AddrFrom4([4]byte(row[offset : offset+4]))
		if binary.BigEndian.Uint16(row[offset+4:offset+6]) != flow.Source.Port() || !local.IsUnspecified() && local != flow.Source.Addr() {
			continue
		}
		if flow.Protocol == 6 && (netip.AddrFrom4([4]byte(row[12:16])) != flow.Target.Addr() || binary.BigEndian.Uint16(row[16:18]) != flow.Target.Port()) {
			continue
		}
		if exactSource && (local.IsUnspecified() || flow.Protocol == 6 && binary.LittleEndian.Uint32(row[:4]) != mibTCPStateSynSent) {
			// A wildcard UDP bind or a TCP row outside SYN_SENT cannot prove
			// that the packet was created by a local application.
			return 0, true
		}
		pid := binary.LittleEndian.Uint32(row[width-4:])
		if pid == 0 || owner != 0 && owner != pid {
			return 0, true
		}
		owner = pid
	}
	return owner, false
}
