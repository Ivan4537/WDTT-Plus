package main

import (
	"encoding/json"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"runtime"
	"strings"
	"testing"
)

// This fixture models kernel side effects and keeps every mutation in memory.
// No test command can reach the host's firewall, interfaces or sysctls.
type networkLeaseFixture struct {
	t                *testing.T
	system           serverNetwork
	config           string
	values           map[string]string
	rules            map[string][][]string
	interfacePresent bool
	alias            string
	failWrite        string
}

func newNetworkLeaseFixture(t *testing.T) *networkLeaseFixture {
	f := &networkLeaseFixture{t: t, config: t.TempDir(), interfacePresent: true, values: map[string]string{}, rules: map[string][][]string{}}
	if err := os.Chmod(f.config, 0700); err != nil {
		t.Fatal(err)
	}
	for _, key := range []string{"/proc/sys/net/ipv4/ip_forward", "/proc/sys/net/ipv4/conf/all/forwarding", "/proc/sys/net/ipv4/conf/default/forwarding", "/proc/sys/net/ipv4/conf/eth0/forwarding"} {
		f.values[key] = "0"
	}
	f.values["/proc/sys/net/ipv4/conf/all/accept_redirects"] = "1"
	f.rules["filter/INPUT"] = [][]string{{"-s", "192.0.2.50/32", "-p", "tcp", "--dport", "22", "-j", "ACCEPT"}, {"-j", "DROP"}}
	f.system = serverNetwork{
		run: f.run, exists: func(name string) bool { return name == "iptables" },
		interfaces: func() ([]serverNetworkInterface, error) {
			a := []serverNetworkInterface{{name: "eth0", index: 1, up: true, hasIPv4: true}}
			if f.interfacePresent {
				a = append(a, serverNetworkInterface{name: "wdtt0", index: 2, up: true, hasIPv4: true})
			}
			return a, nil
		},
		readFile: func(path string) ([]byte, error) {
			if path == "/sys/class/net/wdtt0/ifalias" {
				return []byte(f.alias), nil
			}
			v, ok := f.values[path]
			if !ok {
				return nil, os.ErrNotExist
			}
			return []byte(v + "\n"), nil
		},
		writeFile: func(path string, value []byte, mode os.FileMode) error {
			if f.failWrite == path {
				return errors.New("injected write failure")
			}
			v := strings.TrimSpace(string(value))
			f.values[path] = v
			if path == "/proc/sys/net/ipv4/ip_forward" {
				for k := range f.values {
					if strings.HasSuffix(k, "/forwarding") {
						f.values[k] = v
					}
				}
				if v == "1" {
					f.values["/proc/sys/net/ipv4/conf/all/accept_redirects"] = "0"
				} else {
					f.values["/proc/sys/net/ipv4/conf/all/accept_redirects"] = "1"
				}
			}
			return nil
		},
	}
	return f
}

func (f *networkLeaseFixture) run(input, name string, args ...string) (string, error) {
	if input != "" {
		f.t.Fatalf("unexpected batch %s %v", name, args)
	}
	if name == "ip" {
		switch strings.Join(args, " ") {
		case "-4 route show default", "-4 route show table all":
			return "default via 192.0.2.1 dev eth0", nil
		case "link del dev wdtt0":
			f.interfacePresent = false
			return "", nil
		case "-j link show dev wdtt0":
			data, err := json.Marshal([]map[string]any{{"ifindex": 2, "ifalias": f.alias}})
			return string(data), err
		}
		if len(args) == 7 && strings.Join(args[:6], " ") == "link set dev wdtt0 alias" {
			f.alias = args[6]
			return "", nil
		}
		if len(args) == 6 && strings.Join(args[:5], " ") == "link set dev wdtt0 alias" {
			f.alias = args[5]
			return "", nil
		}
	}
	if name == "iptables" {
		table := "filter"
		a := append([]string(nil), args...)
		if len(a) >= 2 && a[0] == "-w" {
			a = a[2:]
		}
		if len(a) >= 2 && a[0] == "-t" {
			table = a[1]
			a = a[2:]
		}
		if len(a) >= 1 && a[0] == "-S" {
			var out []string
			for _, chain := range []string{"INPUT", "OUTPUT", "FORWARD", "POSTROUTING"} {
				if len(a) > 1 && a[1] != chain {
					continue
				}
				for _, r := range f.rules[table+"/"+chain] {
					out = append(out, "-A "+chain+" "+strings.Join(r, " "))
				}
			}
			return strings.Join(out, "\n"), nil
		}
		if len(a) > 2 && (a[0] == "-I" || a[0] == "-D") {
			key := table + "/" + a[1]
			r := a[2:]
			if a[0] == "-I" && r[0] == "1" {
				r = r[1:]
			}
			if a[0] == "-I" {
				f.rules[key] = append([][]string{append([]string(nil), r...)}, f.rules[key]...)
				return "", nil
			}
			for i, item := range f.rules[key] {
				if reflect.DeepEqual(item, r) {
					f.rules[key] = append(f.rules[key][:i], f.rules[key][i+1:]...)
					return "", nil
				}
			}
			return "", errors.New("rule not found")
		}
	}
	f.t.Fatalf("unexpected network command %s %v", name, args)
	return "", nil
}

func (f *networkLeaseFixture) start() *serverNetworkLease {
	f.t.Helper()
	old := serverNetworkInputPorts
	serverNetworkInputPorts = [2]int{56000, 56001}
	defer func() { serverNetworkInputPorts = old }()
	if err := f.system.checkpointNetwork(f.config, "eth0", "iptables"); err != nil {
		f.t.Fatal(err)
	}
	if err := f.system.enableForwarding(); err != nil {
		f.t.Fatal(err)
	}
	if err := f.system.setupIPTables("eth0", "wdtt0"); err != nil {
		f.t.Fatal(err)
	}
	if err := f.system.setupServerInput("iptables", [2]int{56000, 56001}); err != nil {
		f.t.Fatal(err)
	}
	s, err := readServerNetworkLease(f.config)
	if err != nil {
		f.t.Fatal(err)
	}
	s.Process = "999999999:1:00000000-0000-0000-0000-000000000000"
	return s
}

func TestNetworkLeaseRollbackPreservesSshAndRestoresOnlyOwnedChanges(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	before := append([][]string(nil), f.rules["filter/INPUT"]...)
	s := f.start()
	if len(f.rules["filter/INPUT"]) != 4 {
		t.Fatal("UDP permits not added")
	}
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(before, f.rules["filter/INPUT"]) || len(f.rules["nat/POSTROUTING"]) != 0 || len(f.rules["filter/FORWARD"]) != 0 {
		t.Fatal("foreign rules changed or owned rules left behind", f.rules)
	}
	if f.interfacePresent || f.values["/proc/sys/net/ipv4/ip_forward"] != "0" {
		t.Fatal("initial network not restored")
	}
	if _, err := os.Stat(networkLeasePath(f.config)); !errors.Is(err, os.ErrNotExist) {
		t.Fatal("completed journal still active")
	}
}

func TestNetworkLeasePreservesPreexistingForwardingAndRules(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	f.values["/proc/sys/net/ipv4/ip_forward"] = "1"
	f.rules["nat/POSTROUTING"] = [][]string{networkRules("eth0", [2]int{})[0]}
	s := f.start()
	if !s.Existing[0] {
		t.Fatal("existing rule was not recorded")
	}
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
	if f.values["/proc/sys/net/ipv4/ip_forward"] != "1" || len(f.rules["nat/POSTROUTING"]) != 1 {
		t.Fatal("preexisting network was removed")
	}
}

func TestNetworkLeaseRestoresDistinctPerInterfaceForwarding(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	f.values["/proc/sys/net/ipv4/conf/eth0/forwarding"] = "1"
	f.values["/proc/sys/net/ipv4/conf/default/forwarding"] = "1"
	s := f.start()
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
	if f.values["/proc/sys/net/ipv4/ip_forward"] != "0" || f.values["/proc/sys/net/ipv4/conf/eth0/forwarding"] != "1" || f.values["/proc/sys/net/ipv4/conf/default/forwarding"] != "1" {
		t.Fatal("individual forwarding lost", f.values)
	}
}

func TestNetworkLeaseUnavailableMSSDoesNotBlockVPNOrRecovery(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	run := f.system.run
	f.system.run = func(input, name string, args ...string) (string, error) {
		if name == "iptables" && strings.Contains(strings.Join(args, " "), "-t mangle") {
			return "", errors.New("mangle unavailable")
		}
		return run(input, name, args...)
	}
	s := f.start()
	if !s.SkipMSS {
		t.Fatal("optional MSS not disabled")
	}
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
	if f.interfacePresent || f.values["/proc/sys/net/ipv4/ip_forward"] != "0" {
		t.Fatal("optional MSS blocked recovery")
	}
}

func TestDeployServiceMigrationRemovesOnlyKnownHooks(t *testing.T) {
	source, err := os.ReadFile("app/src/main/assets/deploy.sh")
	if err != nil {
		t.Fatal(err)
	}
	function := "secure_wdtt_service() {" + strings.SplitN(strings.SplitN(string(source), "secure_wdtt_service() {", 2)[1], "# Updating an established", 2)[0]
	for _, extra := range []string{"", " --manage-input=false", " \\\n -max-passwords 77"} {
		for _, changed := range []bool{false, true} {
			t.Run(map[bool]string{false: "canonical", true: "changed-since-backup"}[changed], func(t *testing.T) {
				dir := t.TempDir()
				unit := "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\n[Service]\n" +
					"ExecStartPre=-/usr/bin/env bash -c \"ip link show wdtt0 >/dev/null 2>&1 && ip link del wdtt0 2>/dev/null || true\"\n"
				permit := func(protocol, port string) string {
					return "iptables -C INPUT -p " + protocol + " --dport " + port + " -m comment --comment WDTT_MANAGED -j ACCEPT 2>/dev/null || iptables -I INPUT -p " + protocol + " --dport " + port + " -m comment --comment WDTT_MANAGED -j ACCEPT;"
				}
				unit += "ExecStartPre=-/usr/bin/env bash -c \"if command -v iptables >/dev/null 2>&1; then " + permit("udp", "56000") + " " + permit("udp", "56001") + " " + permit("tcp", "2222") + " fi\"\n"
				custom := "ExecStartPre=/bin/echo operator-hook\nEnvironment=OPERATOR=keep\n"
				start := "ExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:56000 -config-dir /etc/wdtt -wg-port 56001" + extra
				unit += custom + start + "\n"
				for _, name := range []string{"unit", "before"} {
					if err := os.WriteFile(filepath.Join(dir, name), []byte(unit), 0600); err != nil {
						t.Fatal(err)
					}
				}
				if changed {
					if err := os.WriteFile(filepath.Join(dir, "before"), []byte("different"), 0600); err != nil {
						t.Fatal(err)
					}
				}
				cmd := exec.Command("bash", "-c", "set -euo pipefail\nWDTT_SYSTEMD_UNIT_PATH=$1/unit\nWDTT_SERVICE_BASELINE=$1/before\nWDTT_EXPECTED_UNIT=$1/expected\nsystemctl() { :; }\n"+function+"\nsecure_wdtt_service\n", "fixture", dir)
				output, err := cmd.CombinedOutput()
				actual, _ := os.ReadFile(filepath.Join(dir, "unit"))
				if changed {
					if err == nil || string(actual) != unit {
						t.Fatal("changed unit overwritten", err, string(output))
					}
					return
				}
				if err != nil {
					t.Fatal(err, string(output))
				}
				suffix := " -manage-input"
				if extra != "" {
					suffix = ""
				}
				if strings.Contains(string(actual), "iptables") || strings.Contains(string(actual), "ip link del") || !strings.Contains(string(actual), custom) || !strings.Contains(string(actual), start+suffix+"\n") {
					t.Fatal("unsafe migration", string(actual))
				}
				expected, _ := os.ReadFile(filepath.Join(dir, "expected"))
				if string(expected) != string(actual) {
					t.Fatal("unbound unit result")
				}
			})
		}
	}
}

func TestNetworkLeaseKeepsForwardingWhenAnotherManagerChangesNetwork(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	s := f.start()
	foreign := []string{"-p", "udp", "--dport", "5353", "-j", "ACCEPT"}
	f.rules["filter/INPUT"] = append(f.rules["filter/INPUT"], foreign)
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
	if f.values["/proc/sys/net/ipv4/ip_forward"] != "1" || !reflect.DeepEqual(f.rules["filter/INPUT"][2], foreign) {
		t.Fatal("foreign change not preserved")
	}
}

func TestNetworkLeaseDoesNotDeleteReplacementInterfaceAndCanResume(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	s := f.start()
	alias := f.alias
	f.alias = "foreign VPN"
	if err := f.system.cleanupNetworkLease(f.config, s, false); err == nil {
		t.Fatal("foreign interface accepted")
	}
	if !f.interfacePresent {
		t.Fatal("foreign interface deleted")
	}
	if _, err := os.Stat(networkLeasePath(f.config)); err != nil {
		t.Fatal("recovery journal lost")
	}
	f.alias = alias
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
}

func TestNetworkLeaseForwardingRestoreIsResumable(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	s := f.start()
	f.failWrite = "/proc/sys/net/ipv4/conf/eth0/forwarding"
	if err := f.system.cleanupNetworkLease(f.config, s, false); err == nil {
		t.Fatal("failure hidden")
	}
	s, err := readServerNetworkLease(f.config)
	if err != nil || !s.Restoring {
		t.Fatal("restore phase lost", err)
	}
	s.Process = "999999999:1:00000000-0000-0000-0000-000000000000"
	f.failWrite = ""
	if err := f.system.cleanupNetworkLease(f.config, s, false); err != nil {
		t.Fatal(err)
	}
}

func TestNetworkLeaseRefusesActiveOwnerAndUnsafeJournal(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	s := f.start()
	s.Process = serverProcessIdentity(os.Getpid())
	if err := f.system.cleanupNetworkLease(f.config, s, false); err == nil {
		t.Fatal("active daemon cleanup allowed")
	}
	path := networkLeasePath(f.config)
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(path, 0644); err != nil {
		t.Fatal(err)
	}
	if _, err := readServerNetworkLease(f.config); err == nil {
		t.Fatal("public journal accepted")
	}
	os.Remove(path)
	target := filepath.Join(f.config, "other")
	os.WriteFile(target, data, 0600)
	os.Symlink(target, path)
	if _, err := readServerNetworkLease(f.config); err == nil {
		t.Fatal("symlink accepted")
	}
}

func TestNetworkLeaseCheckpointPrecedesFirewallMutation(t *testing.T) {
	f := newNetworkLeaseFixture(t)
	if err := f.system.checkpointNetwork(f.config, "eth0", "iptables"); err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(networkLeasePath(f.config))
	if err != nil {
		t.Fatal(err)
	}
	var s serverNetworkLease
	if err := json.Unmarshal(data, &s); err != nil {
		t.Fatal(err)
	}
	if s.Alias != f.alias || s.Interface != 2 || f.values["/proc/sys/net/ipv4/ip_forward"] != "0" || len(f.rules["filter/INPUT"]) != 2 {
		t.Fatal("network changed before checkpoint")
	}
}

func TestNetworkLeaseNamespace(t *testing.T) {
	if runtime.GOOS != "linux" {
		t.Skip("Linux network namespace")
	}
	if os.Getenv("WDTT_LEASE_NAMESPACE_CHILD") != "1" {
		for _, tool := range []string{"unshare", "ip", "iptables", "nft"} {
			if !commandExists(tool) {
				t.Skip("isolated test requires " + tool)
			}
		}
		if out, err := exec.Command("unshare", "--user", "--map-root-user", "--net", "true").CombinedOutput(); err != nil {
			t.Skipf("isolated namespaces unavailable: %s", out)
		}
		original, err := os.Open("/proc/self/ns/net")
		if err != nil {
			t.Fatal(err)
		}
		defer original.Close()
		binary, err := os.Executable()
		if err != nil {
			t.Fatal(err)
		}
		cmd := exec.Command("unshare", "--user", "--map-root-user", "--net", binary, "-test.run=^TestNetworkLeaseNamespace$", "-test.v")
		cmd.Env = append(os.Environ(), "WDTT_LEASE_NAMESPACE_CHILD=1")
		cmd.ExtraFiles = []*os.File{original}
		if out, err := cmd.CombinedOutput(); err != nil {
			t.Fatalf("isolated lease acceptance: %v\n%s", err, out)
		} else {
			t.Log(string(out))
		}
		return
	}
	requireNATTestNamespace(t) // Refuse all firewall mutations in the caller's namespace.
	t.Setenv("XTABLES_LOCKFILE", filepath.Join(t.TempDir(), "xtables.lock"))
	natTestCommand(t, "ip", "link", "set", "lo", "up")
	natTestCommand(t, "ip", "link", "add", "eth0", "type", "dummy")
	natTestCommand(t, "ip", "link", "set", "eth0", "up")
	natTestCommand(t, "ip", "addr", "add", "192.0.2.2/24", "dev", "eth0")
	natTestCommand(t, "ip", "route", "add", "default", "via", "192.0.2.1")
	for _, scenario := range []string{"iptables", "nft", "nft-with-foreign-set"} {
		t.Run(scenario, func(t *testing.T) {
			backend := scenario
			if scenario == "nft-with-foreign-set" {
				backend = "nft"
			}
			natTestCommand(t, "nft", "flush", "ruleset") // Only this verified disposable network namespace.
			natTestCommand(t, "ip", "link", "add", "wdtt0", "type", "dummy")
			natTestCommand(t, "ip", "link", "set", "wdtt0", "up")
			natTestCommand(t, "ip", "addr", "add", "10.66.66.1/24", "dev", "wdtt0")
			system := localServerNetwork()
			system.exists = func(name string) bool {
				if backend == "nft" {
					return name == "nft"
				}
				return commandExists(name)
			}
			if err := system.writeFile("/proc/sys/net/ipv4/ip_forward", []byte("0\n"), 0644); err != nil {
				t.Fatal(err)
			}
			var before string
			if backend == "iptables" {
				natTestCommand(t, "iptables", "-A", "INPUT", "-s", "192.0.2.50", "-p", "tcp", "--dport", "22", "-j", "ACCEPT")
				natTestCommand(t, "iptables", "-A", "INPUT", "-j", "DROP")
				before = natTestCommand(t, "iptables", "-S", "INPUT")
			} else {
				natTestCommand(t, "nft", "add", "table", "inet", "foreign")
				natTestCommand(t, "nft", "add", "chain", "inet", "foreign", "input", "{ type filter hook input priority 10; policy drop; }")
				natTestCommand(t, "nft", "add", "rule", "inet", "foreign", "input", "ip", "saddr", "192.0.2.50", "tcp", "dport", "22", "accept")
				before = natTestCommand(t, "nft", "-j", "list", "table", "inet", "foreign")
			}
			config := t.TempDir()
			os.Chmod(config, 0700)
			old := serverNetworkInputPorts
			serverNetworkInputPorts = [2]int{56000, 56001}
			defer func() { serverNetworkInputPorts = old }()
			if err := system.checkpointNetwork(config, "eth0", backend); err != nil {
				t.Fatal(err)
			}
			if _, err := system.setup("wdtt0"); err != nil {
				t.Fatal(err)
			}
			if err := system.setupServerInput(backend, serverNetworkInputPorts); err != nil {
				t.Fatal(err)
			}
			if err := system.setupServerMSS(backend, serverNetworkInputPorts); err != nil {
				t.Fatal(err)
			}
			state, err := readServerNetworkLease(config)
			if err != nil {
				t.Fatal(err)
			}
			if backend == "nft" {
				objects, err := system.nftState()
				if err != nil {
					t.Fatal(err)
				}
				for i, expr := range networkNFTExpressions("eth0", state.InputPorts) {
					found := false
					family, chain := networkNFTLocation(i)
					for _, o := range objects {
						if r := o.Rule; r != nil && r.Family == family && r.Table == "wdtt" && r.Chain == chain && sameNetworkExpression(r.Expr, expr) {
							found = true
						}
					}
					if !found {
						t.Fatalf("actual nft expression %d did not match recovery plan: %v", i, objects)
					}
				}
			}
			if scenario == "nft-with-foreign-set" {
				natTestCommand(t, "nft", "add", "set", "inet", "wdtt", "operator", "{ type ipv4_addr; }")
				natTestCommand(t, "nft", "add", "element", "inet", "wdtt", "operator", "{ 192.0.2.50 }")
			}
			if err := system.cleanupNetworkLease(config, state, true); err != nil {
				t.Fatal(err)
			}
			var after string
			if backend == "iptables" {
				after = natTestCommand(t, "iptables", "-S", "INPUT")
			} else {
				after = natTestCommand(t, "nft", "-j", "list", "table", "inet", "foreign")
			}
			if before != after {
				t.Fatal("foreign SSH policy changed", before, after)
			}
			expectedForward := "0"
			if scenario == "nft-with-foreign-set" {
				expectedForward = "1"
				set := natTestCommand(t, "nft", "list", "set", "inet", "wdtt", "operator")
				if !strings.Contains(set, "192.0.2.50") {
					t.Fatal("foreign set lost", set)
				}
			}
			if v, _ := os.ReadFile("/proc/sys/net/ipv4/ip_forward"); strings.TrimSpace(string(v)) != expectedForward {
				t.Fatal("incorrect forwarding recovery", string(v), expectedForward)
			}
		})
	}
}
