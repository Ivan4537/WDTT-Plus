package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"runtime"
	"strconv"
	"strings"
	"testing"
	"time"
)

func TestServerDefaultInterface(t *testing.T) {
	eth := serverNetworkInterface{name: "eth0", up: true, hasIPv4: true}
	for _, test := range []struct {
		name, routes, want string
		interfaces         []serverNetworkInterface
		commandError       bool
	}{
		{"via gateway", "default via 192.0.2.1 dev eth0 proto static", "eth0", []serverNetworkInterface{eth}, false},
		{"direct", "default dev eth0 scope link", "eth0", []serverNetworkInterface{eth}, false},
		{"minimal direct", "default dev eth0", "eth0", []serverNetworkInterface{eth}, false},
		{"LXC without route", "", "eth0", []serverNetworkInterface{{name: "lo", up: true, loopback: true}, eth, {name: "wdtt0", up: true, hasIPv4: true}}, false},
		{"actual name containing at", "default dev wan@home", "wan@home", []serverNetworkInterface{{name: "wan@home", up: true, hasIPv4: true}}, false},
		{"tunnel default", "default dev wg-exit scope link", "wg-exit", []serverNetworkInterface{{name: "wg-exit", up: true, hasIPv4: true}, eth}, false},
		{"missing route device", "default dev absent", "", []serverNetworkInterface{eth}, false},
		{"not ready", "", "", []serverNetworkInterface{{name: "eth0"}}, false},
		{"ambiguous fallback", "", "", []serverNetworkInterface{eth, {name: "eth1", up: true, hasIPv4: true}}, false},
		{"blocked route", "blackhole default", "", []serverNetworkInterface{eth}, false},
		{"own interface", "default dev wdtt0", "", []serverNetworkInterface{{name: "wdtt0", up: true, hasIPv4: true}}, false},
		{"command failure", "RTNETLINK answers: Network is unreachable", "", []serverNetworkInterface{eth}, true},
	} {
		t.Run(test.name, func(t *testing.T) {
			system := serverNetwork{
				run: func(input, name string, args ...string) (string, error) {
					if input != "" || name != "ip" || !reflect.DeepEqual(args, []string{"-4", "route", "show", "default"}) {
						t.Fatalf("unexpected command %s %v", name, args)
					}
					if test.commandError {
						return test.routes, errors.New("injected route error")
					}
					return test.routes, nil
				},
				interfaces: func() ([]serverNetworkInterface, error) { return test.interfaces, nil },
			}
			got, err := system.defaultInterface()
			if got != test.want || (err == nil) != (test.want != "") {
				t.Fatalf("got %q, %v; want %q", got, err, test.want)
			}
		})
	}
}

func TestServerNetworkCommandDoesNotParseDiagnostics(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("shell fixture")
	}
	output, err := serverNetworkCommand("", "sh", "-c", "printf eth0; printf diagnostic >&2")
	if err != nil || output != "eth0" {
		t.Fatalf("stderr became stdout: %q %v", output, err)
	}
	output, err = serverNetworkCommand("", "sh", "-c", "printf eth0; printf denied >&2; exit 1")
	if err == nil || output != "" || !strings.Contains(err.Error(), "denied") {
		t.Fatalf("failed command accepted: %q %v", output, err)
	}
}

func TestServerForwardingRequiresConfirmedValueAndAllowsReadOnlyEnabledSysctl(t *testing.T) {
	for _, test := range []struct {
		name, initial, after  string
		writeError, readError bool
		wantError             bool
		wantWrites            int
	}{
		{"already enabled read only", "1\n", "", true, false, false, 0},
		{"enable", "0\n", "1\n", false, false, false, 1},
		{"denied", "0\n", "", true, false, true, 1},
		{"not applied", "0\n", "0\n", false, false, true, 1},
		{"cannot inspect", "", "", false, true, true, 0},
	} {
		t.Run(test.name, func(t *testing.T) {
			writes := 0
			value := test.initial
			system := serverNetwork{
				readFile: func(path string) ([]byte, error) {
					if path != "/proc/sys/net/ipv4/ip_forward" {
						t.Fatal(path)
					}
					if test.readError {
						return nil, errors.New("denied")
					}
					return []byte(value), nil
				},
				writeFile: func(path string, data []byte, mode os.FileMode) error {
					writes++
					if test.writeError {
						return errors.New("read only")
					}
					value = test.after
					return nil
				},
			}
			if err := system.enableForwarding(); (err != nil) != test.wantError || writes != test.wantWrites {
				t.Fatalf("err=%v writes=%d", err, writes)
			}
		})
	}
}

func TestServerFirewallOwnershipIsExact(t *testing.T) {
	owned := "-A POSTROUTING -s 10.66.66.0/24 -o eth0@if12 -m comment --comment \"WDTT_MANAGED\" -j MASQUERADE"
	for _, test := range []struct {
		line  string
		owned bool
	}{
		{owned, true},
		{strings.Replace(owned, "WDTT_MANAGED", "FOREIGN", 1), false},
		{strings.Replace(owned, "10.66.66.0/24", "10.66.67.0/24", 1), false},
		{strings.Replace(owned, " -j", " -p tcp -j", 1), false},
		{strings.Replace(owned, "MASQUERADE", "ACCEPT", 1), false},
		{strings.Replace(owned, " -o", " ! -o", 1), false},
	} {
		_, got := iptablesChainState(test.line, "POSTROUTING", "wdtt0")
		if (len(got) == 1) != test.owned {
			t.Fatal(test.line)
		}
	}
	if managedNFTExpression([]map[string]any{nftSourceMatch(), nftInterfaceMatch("oifname", "eth0@if12"), {"masquerade": nil}}, "postrouting", "wdtt0") != true {
		t.Fatal("legacy native NFT rule not recognized")
	}
	if managedNFTExpression([]map[string]any{nftSourceMatch(), nftInterfaceMatch("oifname", "eth0"), {"counter": nil}, {"masquerade": nil}}, "postrouting", "wdtt0") {
		t.Fatal("extended foreign rule adopted")
	}
}

func TestServerNFTRejectsUnreadableStateAndFailedWrites(t *testing.T) {
	for _, output := range []string{"permission denied", `{}`, `{"nftables":null}`} {
		system := serverNetwork{run: func(string, string, ...string) (string, error) { return output, nil }}
		if err := system.setupNFT("eth0", "wdtt0"); err == nil {
			t.Fatal("invalid nft state accepted", output)
		}
	}
	mutated := false
	system := serverNetwork{run: func(input, name string, args ...string) (string, error) {
		if input != "" {
			mutated = true
			return "", errors.New("injected batch failure")
		}
		return `{"nftables":[]}`, nil
	}}
	if err := system.setupNFT("eth0", "wdtt0"); err == nil || !mutated {
		t.Fatal("NFT failure was reported as success", err)
	}
	system.run = func(input, name string, args ...string) (string, error) { return `{"nftables":[]}`, nil }
	if err := system.setupNFT("eth0", "wdtt0"); err == nil {
		t.Fatal("NFT success without installed rules was accepted")
	}
}

func serverDeployTestSource(t *testing.T) string {
	t.Helper()
	source, err := os.ReadFile("app/src/main/assets/deploy.sh")
	if err != nil {
		t.Fatal(err)
	}
	end := strings.LastIndex(string(source), "\nmain \"$@\"")
	if end < 0 {
		t.Fatal("deploy entry point not found")
	}
	// Source function definitions only. Replace logging so even error-path tests
	// never create host install logs or invoke the installer entry point.
	return string(source[:end]) + "\nlog_info() { printf '%s\\n' \"$*\"; }; log_warn() { printf '%s\\n' \"$*\" >&2; }; log_error() { printf '%s\\n' \"$*\" >&2; };\n"
}

func TestServerDeployWANDetectionAndFirewallFailures(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("bash fixture")
	}
	source := serverDeployTestSource(t)
	mock := `
ip() {
    case "$*" in
        '-4 route show default') printf '%s\n' "$TEST_ROUTES"; return "${TEST_ROUTE_EXIT:-0}" ;;
        '-4 -o addr show up scope global') printf '%s\n' "$TEST_ADDRESSES" ;;
        'link show dev '*) case "|$TEST_INTERFACES|" in *"|$4|"*) return 0;; *) return 1;; esac ;;
        *) return 1 ;;
    esac
}
`
	for _, test := range []struct {
		name, routes, addresses, interfaces, want string
	}{
		{"via", "default via 192.0.2.1 dev eth0", "", "eth0", "eth0"},
		{"direct", "default dev eth0 scope link", "", "eth0", "eth0"},
		{"LXC fallback", "", "2: eth0@if12 inet 192.0.2.2/24 scope global eth0", "eth0", "eth0"},
		{"actual at name", "", "2: wan@home inet 192.0.2.2/24 scope global wan@home", "wan@home", "wan@home"},
		{"multiple addresses", "", "2: eth0@if12 inet 192.0.2.2/24\n2: eth0@if12 inet 192.0.2.3/24", "eth0", "eth0"},
		{"ambiguous", "", "2: eth0 inet 192.0.2.2/24\n3: eth1 inet 192.0.3.2/24", "eth0|eth1", ""},
		{"not ready", "", "", "eth0", ""},
		{"blocked", "blackhole default", "2: eth0 inet 192.0.2.2/24", "eth0", ""},
		{"own interface", "default dev wdtt0", "", "wdtt0", ""},
	} {
		t.Run(test.name, func(t *testing.T) {
			cmd := exec.Command("bash")
			cmd.Stdin = strings.NewReader(source + mock + "\ndetect_wan_interface\n")
			cmd.Env = append(os.Environ(), "TEST_ROUTES="+test.routes, "TEST_ADDRESSES="+test.addresses, "TEST_INTERFACES="+test.interfaces)
			output, err := cmd.CombinedOutput()
			if strings.TrimSpace(string(output)) != test.want || (err == nil) != (test.want != "") {
				t.Fatalf("output %q err %v; want %q", output, err, test.want)
			}
		})
	}
	for _, function := range []string{"fw_add_masquerade eth0 10.66.66.0/24", "fw_add_forward", "fw_add_input_udp 56000", "fw_add_input_tcp 22", "mirror_port_to_iptables tcp 22 fixture"} {
		for _, backend := range []string{"iptables", "nft", "none"} {
			if (strings.Contains(function, "input") || strings.Contains(function, "mirror")) && backend != "iptables" {
				continue
			}
			cmd := exec.Command("bash")
			cmd.Stdin = strings.NewReader(source + "\niptables() { return 2; }; nft() { return 2; }; FW_BACKEND=" + backend + "; " + function + "\n")
			if output, err := cmd.CombinedOutput(); err == nil {
				t.Fatalf("%s %s returned false success: %s", backend, function, output)
			}
		}
	}
	cmd := exec.Command("bash")
	cmd.Stdin = strings.NewReader(source + mock + "\ndetect_wan_interface\n")
	cmd.Env = append(os.Environ(), "TEST_ROUTE_EXIT=2", "TEST_ROUTES=", "TEST_ADDRESSES=2: eth0 inet 192.0.2.2/24", "TEST_INTERFACES=eth0")
	if output, err := cmd.CombinedOutput(); err == nil || strings.TrimSpace(string(output)) != "" {
		t.Fatalf("failed route lookup was silently accepted: %s %v", output, err)
	}
}

// This helper can only modify an explicitly different network namespace. The
// parent test and ordinary `go test` process never configure host networking.
func requireNATTestNamespace(t *testing.T) *os.File {
	t.Helper()
	current, err := os.Readlink("/proc/self/ns/net")
	// The parent passes its already-open namespace descriptor. Checking another
	// process through /proc can be denied by ptrace/user-namespace restrictions.
	original, fdErr := os.Readlink("/proc/self/fd/3")
	if err != nil || fdErr != nil || !strings.HasPrefix(original, "net:[") || current == original || os.Geteuid() != 0 {
		t.Fatal("network namespace isolation was not established")
	}
	file := os.NewFile(3, "original-test-network-namespace")
	t.Cleanup(func() { _ = file.Close() })
	return file
}

func natTestCommand(t *testing.T, name string, args ...string) string {
	t.Helper()
	output, err := exec.Command(name, args...).CombinedOutput()
	if err != nil {
		t.Fatalf("%s %v: %v\n%s", name, args, err, output)
	}
	return string(output)
}

func startNATTestProcess(t *testing.T, cmd *exec.Cmd) int {
	t.Helper()
	reader, err := cmd.StdoutPipe()
	if err != nil {
		t.Fatal(err)
	}
	var stderr strings.Builder
	cmd.Stderr = &stderr
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = cmd.Process.Kill(); _ = cmd.Wait() })
	ready := make(chan bool, 1)
	go func() {
		scanner := bufio.NewScanner(reader)
		ready <- scanner.Scan() && scanner.Text() == "READY"
	}()
	select {
	case ok := <-ready:
		if !ok {
			t.Fatalf("fixture did not start: %s", stderr.String())
		}
	case <-time.After(5 * time.Second):
		t.Fatal("fixture startup timed out")
	}
	return cmd.Process.Pid
}

func TestServerNATHTTPPeer(t *testing.T) {
	mode := os.Getenv("WDTT_NAT_HTTP_PEER")
	if mode == "" {
		return
	}
	requireNATTestNamespace(t)
	if mode == "listen" {
		listener, err := net.Listen("tcp", "192.0.2.1:18080")
		if err != nil {
			t.Fatal(err)
		}
		fmt.Println("READY")
		server := &http.Server{ReadHeaderTimeout: 3 * time.Second, Handler: http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { fmt.Fprint(w, r.RemoteAddr) })}
		_ = server.Serve(listener)
		return
	}
	client := &http.Client{Timeout: 3 * time.Second, Transport: &http.Transport{Proxy: nil}}
	response, err := client.Get("http://192.0.2.1:18080")
	if err != nil {
		t.Fatal(err)
	}
	defer response.Body.Close()
	body, err := io.ReadAll(response.Body)
	if err != nil || !strings.HasPrefix(string(body), "192.0.2.2:") {
		t.Fatalf("actual MASQUERADE not proven: %q %v", body, err)
	}
}

func TestServerNATNetworkNamespace(t *testing.T) {
	if runtime.GOOS != "linux" {
		t.Skip("Linux network namespace acceptance")
	}
	if os.Getenv("WDTT_NAT_NAMESPACE_CHILD") != "1" {
		for _, tool := range []string{"unshare", "ip", "iptables", "iptables-restore", "nft", "nsenter"} {
			if !commandExists(tool) {
				t.Skip("isolated network test requires " + tool)
			}
		}
		if output, err := exec.Command("unshare", "--user", "--map-root-user", "--net", "true").CombinedOutput(); err != nil {
			t.Skipf("unprivileged namespaces unavailable: %v %s", err, output)
		}
		original, err := os.Open("/proc/self/ns/net")
		if err != nil {
			t.Fatal(err)
		}
		defer original.Close()
		executable, err := os.Executable()
		if err != nil {
			t.Fatal(err)
		}
		cmd := exec.Command("unshare", "--user", "--map-root-user", "--net", executable, "-test.run=^TestServerNATNetworkNamespace$", "-test.v")
		cmd.Env = append(os.Environ(), "WDTT_NAT_NAMESPACE_CHILD=1")
		cmd.ExtraFiles = []*os.File{original}
		if output, err := cmd.CombinedOutput(); err != nil {
			t.Fatalf("isolated acceptance failed: %v\n%s", err, output)
		} else {
			t.Log(string(output))
		}
		return
	}
	originalNamespace := requireNATTestNamespace(t)
	t.Setenv("XTABLES_LOCKFILE", filepath.Join(t.TempDir(), "xtables.lock"))
	wanPID := startNATTestProcess(t, exec.Command("unshare", "--net", "sh", "-c", "echo READY; exec sleep 120"))
	clientPID := startNATTestProcess(t, exec.Command("unshare", "--net", "sh", "-c", "echo READY; exec sleep 120"))
	natTestCommand(t, "ip", "link", "set", "lo", "up")
	for _, pair := range [][3]string{{"eth0", "wan-peer", strconv.Itoa(wanPID)}, {"wdtt0", "client-peer", strconv.Itoa(clientPID)}} {
		natTestCommand(t, "ip", "link", "add", pair[0], "type", "veth", "peer", "name", pair[1])
		natTestCommand(t, "ip", "link", "set", pair[1], "netns", pair[2])
		natTestCommand(t, "ip", "link", "set", pair[0], "up")
	}
	natTestCommand(t, "ip", "addr", "add", "192.0.2.2/24", "dev", "eth0")
	natTestCommand(t, "ip", "addr", "add", "10.66.66.1/24", "dev", "wdtt0")
	peerCommand := func(pid int, args ...string) string {
		return natTestCommand(t, "nsenter", append([]string{"-t", strconv.Itoa(pid), "-n", "ip"}, args...)...)
	}
	peerCommand(wanPID, "link", "set", "wan-peer", "up")
	peerCommand(wanPID, "addr", "add", "192.0.2.1/24", "dev", "wan-peer")
	peerCommand(clientPID, "link", "set", "client-peer", "up")
	peerCommand(clientPID, "addr", "add", "10.66.66.2/24", "dev", "client-peer")
	peerCommand(clientPID, "route", "add", "default", "via", "10.66.66.1")
	if link := natTestCommand(t, "ip", "-o", "link", "show", "eth0"); !strings.Contains(link, "eth0@if") {
		t.Fatal("fixture does not reproduce LXC name@peer", link)
	}
	system := localServerNetwork()
	if got, err := system.defaultInterface(); err != nil || got != "eth0" {
		t.Fatalf("LXC without default: %q %v", got, err)
	}
	natTestCommand(t, "ip", "route", "add", "default", "dev", "eth0")
	if got, err := system.defaultInterface(); err != nil || got != "eth0" {
		t.Fatalf("direct default: %q %v", got, err)
	}
	natTestCommand(t, "ip", "route", "replace", "default", "via", "192.0.2.1", "dev", "eth0")
	executable, _ := os.Executable()
	server := exec.Command("nsenter", "-t", strconv.Itoa(wanPID), "-n", executable, "-test.run=^TestServerNATHTTPPeer$")
	server.Env = append(os.Environ(), "WDTT_NAT_HTTP_PEER=listen")
	server.ExtraFiles = []*os.File{originalNamespace}
	startNATTestProcess(t, server)
	proveTraffic := func(t *testing.T) {
		t.Helper()
		cmd := exec.Command("nsenter", "-t", strconv.Itoa(clientPID), "-n", executable, "-test.run=^TestServerNATHTTPPeer$")
		cmd.Env = append(os.Environ(), "WDTT_NAT_HTTP_PEER=connect")
		cmd.ExtraFiles = []*os.File{originalNamespace}
		if output, err := cmd.CombinedOutput(); err != nil {
			t.Fatalf("real client/router/WAN HTTP failed: %v\n%s", err, output)
		}
	}
	t.Run("iptables repairs stale duplicates and shadowed forward", func(t *testing.T) {
		natTestCommand(t, "iptables", "-A", "FORWARD", "-j", "DROP")
		for _, direction := range []string{"-i", "-o"} {
			natTestCommand(t, "iptables", "-A", "FORWARD", direction, "wdtt0", "-m", "comment", "--comment", serverFirewallComment, "-j", "ACCEPT")
		}
		for _, iface := range []string{"eth0@if12", "eth0", "eth0", "eth0", "eth0", "eth0", "eth0", "eth0"} {
			natTestCommand(t, "iptables", "-t", "nat", "-A", "POSTROUTING", "-s", "10.66.66.0/24", "-o", iface, "-m", "comment", "--comment", serverFirewallComment, "-j", "MASQUERADE")
		}
		foreign := "-A POSTROUTING -s 10.66.66.0/24 -o eth0 -m comment --comment FOREIGN_CONTROL -j MASQUERADE"
		natTestCommand(t, "iptables", strings.Fields("-t nat "+foreign)...)
		natTestCommand(t, "iptables", "-t", "nat", "-A", "POSTROUTING", "-s", "10.66.67.0/24", "-o", "eth0", "-m", "comment", "--comment", serverFirewallComment, "-j", "MASQUERADE")
		if result, err := system.setup("wdtt0"); err != nil || !strings.Contains(result, "✅") {
			t.Fatalf("setup: %q %v", result, err)
		}
		before := natTestCommand(t, "iptables", "-t", "nat", "-S", "POSTROUTING")
		if !strings.Contains(before, foreign) || !strings.Contains(before, "10.66.67.0/24") || strings.Contains(before, "@if") {
			t.Fatal("foreign rules lost or stale LXC rule survived", before)
		}
		if _, err := system.setup("wdtt0"); err != nil {
			t.Fatal(err)
		}
		if after := natTestCommand(t, "iptables", "-t", "nat", "-S", "POSTROUTING"); after != before {
			t.Fatal("repeat changed NAT rules", after)
		}
		proveTraffic(t)
		// A failed atomic restore must not report success or alter old rules.
		natTestCommand(t, "iptables", "-A", "FORWARD", "-i", "wdtt0", "-m", "comment", "--comment", serverFirewallComment, "-j", "ACCEPT")
		before = natTestCommand(t, "iptables", "-S", "FORWARD")
		failure := system
		failure.run = func(input, name string, args ...string) (string, error) {
			if name == "iptables-restore" {
				return "", errors.New("injected restore failure")
			}
			return system.run(input, name, args...)
		}
		if result, err := failure.setup("wdtt0"); err == nil || result != "" {
			t.Fatal("failed restore reported success", result, err)
		}
		if after := natTestCommand(t, "iptables", "-S", "FORWARD"); after != before {
			t.Fatal("failed restore changed rules")
		}
		minimal := system
		minimal.exists = func(name string) bool { return name != "iptables-restore" && system.exists(name) }
		if _, err := minimal.setup("wdtt0"); err != nil {
			t.Fatal("minimal iptables-only repair failed", err)
		}
		proveTraffic(t)
	})
	t.Run("native nft repeats preserve foreign rules and transport traffic", func(t *testing.T) {
		natTestCommand(t, "nft", "flush", "ruleset") // isolated namespace only
		native := system
		native.exists = func(name string) bool { return name == "nft" }
		if result, err := native.setup("wdtt0"); err != nil || !strings.Contains(result, "nft") {
			t.Fatalf("nft setup: %q %v", result, err)
		}
		for i := 0; i < 7; i++ {
			natTestCommand(t, "nft", "add", "rule", "ip", "wdtt", "postrouting", "ip", "saddr", "10.66.66.0/24", "oifname", `"eth0@if12"`, "masquerade")
		}
		natTestCommand(t, "nft", "add", "rule", "ip", "wdtt", "postrouting", "ip", "saddr", "10.66.67.0/24", "masquerade", "comment", `"FOREIGN_CONTROL"`)
		if _, err := native.setup("wdtt0"); err != nil {
			t.Fatal("legacy native cleanup failed", err)
		}
		before := natTestCommand(t, "nft", "-j", "list", "ruleset")
		if !strings.Contains(before, "FOREIGN_CONTROL") || strings.Contains(before, "eth0@if12") {
			t.Fatal("foreign rule lost or stale native rules survived", before)
		}
		if _, err := native.setup("wdtt0"); err != nil {
			t.Fatal(err)
		}
		if after := natTestCommand(t, "nft", "-j", "list", "ruleset"); after != before {
			t.Fatal("native repeat modified rule identities")
		}
		proveTraffic(t)
		// Unknown chain ownership/shape must fail before any nft mutation.
		natTestCommand(t, "nft", "add", "table", "ip", "other")
		state, err := native.nftState()
		if err != nil {
			t.Fatal(err)
		}
		for i := range state {
			if state[i].Chain != nil && state[i].Chain.Name == "postrouting" {
				state[i].Chain.Prio = 101
			}
		}
		if _, err := native.nftPlan(state, "eth0", "wdtt0"); err == nil {
			t.Fatal("incompatible base chain accepted")
		}
	})
	t.Run("Android deploy uses real iptables and native nft", func(t *testing.T) {
		for _, backend := range []string{"iptables", "nft"} {
			natTestCommand(t, "nft", "flush", "ruleset") // isolated namespace only
			cmd := exec.Command("bash")
			cmd.Stdin = strings.NewReader(serverDeployTestSource(t) + "\nFW_BACKEND=" + backend + "\nsetup_nat_and_firewall\n")
			if output, err := cmd.CombinedOutput(); err != nil {
				t.Fatalf("%s deploy failed: %v\n%s", backend, err, output)
			}
			selected := system
			if backend == "nft" {
				selected.exists = func(name string) bool { return name == "nft" }
			}
			if _, err := selected.setup("wdtt0"); err != nil {
				t.Fatal("runtime failed after deploy", err)
			}
			proveTraffic(t)
		}
	})
}

func TestServerNFTPreservesUnknownExpressions(t *testing.T) {
	system := serverNetwork{}
	var state struct {
		NFTables []serverNFTObject `json:"nftables"`
	}
	err := json.Unmarshal([]byte(`{"nftables":[{"table":{"family":"ip","name":"wdtt"}},{"chain":{"family":"ip","table":"wdtt","name":"postrouting","type":"nat","hook":"postrouting","prio":100,"policy":"accept"}},{"rule":{"family":"ip","table":"wdtt","chain":"postrouting","handle":12,"expr":[{"accept":null}]}}]}`), &state)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := system.nftPlan(state.NFTables, "eth0", "wdtt0")
	if err != nil || strings.Contains(plan, "handle 12") || strings.Contains(plan, "flush") || strings.Contains(plan, "delete table") {
		t.Fatal("foreign native rule would be removed", plan, err)
	}
}
