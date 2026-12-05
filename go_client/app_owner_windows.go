package main

import (
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

var appIPHelper = windows.NewLazySystemDLL("iphlpapi.dll")
var appTCPTable = appIPHelper.NewProc("GetExtendedTcpTable")
var appUDPTable = appIPHelper.NewProc("GetExtendedUdpTable")

type appOwnerTable struct {
	sync.Mutex
	exactSource bool
	at          time.Time
	tcp, udp    []byte
}

func readAppOwnerTable(proc *windows.LazyProc, class uintptr) []byte {
	var size uint32
	r, _, _ := proc.Call(0, uintptr(unsafe.Pointer(&size)), 0, windows.AF_INET, class, 0)
	if r != uintptr(windows.ERROR_INSUFFICIENT_BUFFER) || size < 4 || size > 8*1024*1024 {
		return nil
	}
	for attempt := 0; attempt < 3; attempt++ {
		buf := make([]byte, size)
		r, _, _ = proc.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&size)), 0, windows.AF_INET, class, 0)
		if r == 0 {
			return buf[:size]
		}
		if r != uintptr(windows.ERROR_INSUFFICIENT_BUFFER) || size > 8*1024*1024 {
			return nil
		}
	}
	return nil
}

func readAppOwnerSnapshot(protocol byte) []byte {
	if protocol == 17 {
		return readAppOwnerTable(appUDPTable, 1) // UDP_TABLE_OWNER_PID
	}
	return readAppOwnerTable(appTCPTable, 5) // TCP_TABLE_OWNER_PID_ALL
}

func (table *appOwnerTable) lookupOwner(flow applicationFlow, readSnapshot func(byte) []byte) uint32 {
	if table.exactSource {
		// With a hotspot, a stale hit can misidentify forwarded traffic, and
		// a stale miss can pin a new TCP connection to the VPN on its first
		// SYN. Decide from a fresh snapshot of the relevant protocol.
		owner, _ := applicationOwnerPID(readSnapshot(flow.Protocol), flow, true)
		return owner
	}

	table.Lock()
	defer table.Unlock()
	if time.Since(table.at) > 100*time.Millisecond {
		table.tcp = readSnapshot(6)
		table.udp = readSnapshot(17)
		table.at = time.Now()
	}
	snapshot := &table.tcp
	if flow.Protocol == 17 {
		snapshot = &table.udp
	}
	owner, ambiguous := applicationOwnerPID(*snapshot, flow, false)
	if owner == 0 && !ambiguous {
		*snapshot = readSnapshot(flow.Protocol)
		owner, _ = applicationOwnerPID(*snapshot, flow, false)
	}
	return owner
}

func (table *appOwnerTable) path(flow applicationFlow) string {
	owner := table.lookupOwner(flow, readAppOwnerSnapshot)
	if owner == 0 {
		return ""
	}
	var session uint32
	if windows.ProcessIdToSessionId(owner, &session) != nil || session == 0 {
		return ""
	}
	process, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, owner)
	if err != nil {
		return ""
	}
	defer windows.CloseHandle(process)
	path := make([]uint16, 32768)
	size := uint32(len(path))
	if windows.QueryFullProcessImageName(process, 0, &path[0], &size) != nil {
		return ""
	}
	result := windows.UTF16ToString(path[:size])
	// The service's HTTPS diagnostics must traverse the VPN in either mode.
	// Never classify the application's own control/diagnostic sockets as bypass.
	if executable, err := os.Executable(); err == nil {
		if strings.EqualFold(result, executable) || strings.EqualFold(result, filepath.Join(filepath.Dir(executable), "Tarvis.Service.exe")) {
			return ""
		}
	}
	return result
}
