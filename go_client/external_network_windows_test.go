package main

import (
	"golang.org/x/sys/windows"
	"net"
	"syscall"
	"testing"
)

type testSocketControl struct{ handle windows.Handle }

func (s testSocketControl) Control(fn func(uintptr)) error { fn(uintptr(s.handle)); return nil }
func (s testSocketControl) Read(func(uintptr) bool) error  { panic("not used") }
func (s testSocketControl) Write(func(uintptr) bool) error { panic("not used") }

var _ syscall.RawConn = testSocketControl{}

type forbiddenSocketControl struct{}

func (forbiddenSocketControl) Control(func(uintptr)) error {
	panic("hash check must use normal Windows routing")
}
func (forbiddenSocketControl) Read(func(uintptr) bool) error  { panic("not used") }
func (forbiddenSocketControl) Write(func(uintptr) bool) error { panic("not used") }

func TestWindowsHashCheckUsesCurrentNetworkWithoutChangingSocketInterface(t *testing.T) {
	savedMode, savedResolver := hashCheckSystemNetwork, deviceSystemResolver
	defer func() { hashCheckSystemNetwork, deviceSystemResolver = savedMode, savedResolver }()
	if err := preparePlatformNetwork(true); err != nil {
		t.Fatal(err)
	}
	if deviceSystemResolver != net.DefaultResolver {
		t.Fatal("hash check replaced current Windows resolver")
	}
	for _, network := range []string{"tcp4", "tcp6", "udp4", "udp6"} {
		if err := externalControl(network, "example.com:443", forbiddenSocketControl{}); err != nil {
			t.Fatal(err)
		}
	}
}

func TestWindowsVpnStillRequiresPhysicalUnderlayAfterHashCheck(t *testing.T) {
	savedMode, savedV4, savedResolver := hashCheckSystemNetwork, *underlayV4, deviceSystemResolver
	defer func() { hashCheckSystemNetwork, *underlayV4, deviceSystemResolver = savedMode, savedV4, savedResolver }()
	hashCheckSystemNetwork = true
	*underlayV4 = 0
	if err := preparePlatformNetwork(false); err == nil {
		t.Fatal("VPN accepted without physical underlay")
	}
	if hashCheckSystemNetwork {
		t.Fatal("hash-check route escaped into VPN startup")
	}
}

func TestWindowsUnderlaySocketOptionWithoutSendingTraffic(t *testing.T) {
	interfaces, err := net.Interfaces()
	if err != nil {
		t.Fatal(err)
	}
	var index uint
	for _, item := range interfaces {
		if item.Flags&net.FlagUp != 0 {
			index = uint(item.Index)
			break
		}
	}
	if index == 0 {
		t.Fatal("no interface for socket option acceptance")
	}
	saved := *underlayV4
	*underlayV4 = index
	defer func() { *underlayV4 = saved }()
	for _, kind := range []int{windows.SOCK_STREAM, windows.SOCK_DGRAM} {
		fd, err := windows.Socket(windows.AF_INET, kind, 0)
		if err != nil {
			t.Fatal(err)
		}
		func() {
			defer windows.Closesocket(fd)
			if err := externalControl("tcp4", "192.0.2.1:443", testSocketControl{fd}); err != nil {
				t.Fatal(err)
			}
			actual, err := windows.GetsockoptInt(fd, windows.IPPROTO_IP, ipUnicastIF)
			if err != nil || uint(actual) != index {
				t.Fatalf("getsockopt index=%d want=%d err=%v", actual, index, err)
			}
		}()
	}
}

func TestWindowsExternalIPv6FailsClosedWithoutInterface(t *testing.T) {
	saved := *underlayV6
	*underlayV6 = 0
	defer func() { *underlayV6 = saved }()
	// No system call is made for a disabled family.
	if err := externalControl("tcp6", "[2001:db8::1]:443", testSocketControl{}); err == nil {
		t.Fatal("IPv6 bypass accepted without underlay")
	}
}

func TestWindowsAccessDnsFamiliesStayBoundToTheUplink(t *testing.T) {
	savedMode, savedV4, savedV6, savedDNS := hashCheckSystemNetwork, *underlayV4, *underlayV6, *underlayDNS
	savedResolver, savedDefault := deviceSystemResolver, net.DefaultResolver
	defer func() {
		hashCheckSystemNetwork, *underlayV4, *underlayV6, *underlayDNS = savedMode, savedV4, savedV6, savedDNS
		deviceSystemResolver, net.DefaultResolver = savedResolver, savedDefault
	}()
	*underlayV4 = 12
	for _, value := range []struct {
		dns   string
		v6    uint
		valid bool
	}{
		{"192.0.2.53", 0, true},
		{"2001:db8::53", 12, true},
		{"fe80::53%12", 12, true},
		{"2001:db8::53", 0, false},
		{"127.0.0.1", 12, false},
		{"::1", 12, false},
		{"::", 12, false},
		{"ff02::1", 12, false},
		{"", 12, false},
		{"0.1.1.1", 12, false},
		{"fec0:0:0:ffff::1", 12, false},
		{"fec0:0:0:ffff::2%12", 12, false},
		{"fec0:0:0:ffff::3", 12, false},
	} {
		*underlayV6, *underlayDNS = value.v6, value.dns
		err := preparePlatformNetwork(false)
		if (err == nil) != value.valid {
			t.Errorf("dns=%q v6=%d err=%v", value.dns, value.v6, err)
		}
		if err == nil && (!deviceSystemResolver.PreferGo || deviceSystemResolver.Dial == nil) {
			t.Fatal("DNS escaped the bound Go resolver")
		}
	}
}

func TestWindowsUnderlayRebindCommand(t *testing.T) {
	id, b, err := parseUnderlayCommand("VPN_REBIND_V1|2|34|34|fe80::1%34")
	if err != nil || id != 2 || b != (windowsUnderlay{34, 34, "fe80::1%34"}) {
		t.Fatalf("bad binding: %+v %v", b, err)
	}
	for _, value := range []string{"0|16|0|192.0.2.1", "1|0|0|192.0.2.1", "1|16777216|0|192.0.2.1", "1|16|0|::1", "1|16|0|fe80::1%16", "2|16|0|host", "1|16|0|192.0.2.1|extra", "1|16"} {
		if _, _, err := parseUnderlayCommand("VPN_REBIND_V1|" + value); err == nil {
			t.Errorf("accepted %q", value)
		}
	}
}
