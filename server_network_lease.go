package main

// The daemon journals only its own network changes. Recovery never loads a
// host-wide firewall dump or restores another application's configuration.
import (
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"syscall"
)

const serverNetworkStateName = ".network-state.json"

var serverNetworkConfigDir = "/etc/wdtt"
var serverNetworkInputPorts [2]int
var networkInterfaceName = regexp.MustCompile(`^[A-Za-z0-9_.:@+-]{1,15}$`)

type serverNetworkLease struct {
	Format        int               `json:"format"`
	Process       string            `json:"process"`
	Backend       string            `json:"backend"`
	External      string            `json:"external"`
	Interface     int               `json:"interface_index"`
	Alias         string            `json:"interface_alias"`
	Existing      [7]bool           `json:"existing_rules"`
	InputPorts    [2]int            `json:"input_ports"`
	CreatedNFT    [6]bool           `json:"created_nft_containers"`
	ForwardBefore string            `json:"forward_before"`
	ConfBefore    map[string]string `json:"conf_before"`
	Foreign       string            `json:"foreign_network"`
	Restoring     bool              `json:"restoring_forwarding,omitempty"`
	SkipMSS       bool              `json:"skip_mss,omitempty"`
}

func ensureServerInterfaceAvailable() error {
	interfaces, err := net.Interfaces()
	if err != nil {
		return err
	}
	for _, iface := range interfaces {
		if iface.Name == wgIfaceName {
			return errors.New("интерфейс wdtt0 уже существует; неизвестный интерфейс не удаляется")
		}
	}
	return nil
}

func serverProcessIdentity(pid int) string {
	data, err := os.ReadFile(fmt.Sprintf("/proc/%d/stat", pid))
	if err != nil {
		return ""
	}
	end := strings.LastIndex(string(data), ") ")
	if end < 0 {
		return ""
	}
	fields := strings.Fields(string(data)[end+2:])
	boot, err := os.ReadFile("/proc/sys/kernel/random/boot_id")
	if err != nil || len(fields) <= 19 {
		return ""
	}
	return fmt.Sprintf("%d:%s:%s", pid, fields[19], strings.TrimSpace(string(boot)))
}

func networkLeasePath(config string) string { return filepath.Join(config, serverNetworkStateName) }

func readServerNetworkLease(config string) (*serverNetworkLease, error) {
	abs, err := filepath.Abs(config)
	if err != nil {
		return nil, err
	}
	real, err := filepath.EvalSymlinks(abs)
	if errors.Is(err, os.ErrNotExist) {
		return nil, nil
	}
	if err != nil || real != abs {
		return nil, errors.New("небезопасный каталог сетевого журнала WDTT")
	}
	directory, err := os.Stat(abs)
	if err != nil {
		return nil, err
	}
	owner, ok := directory.Sys().(*syscall.Stat_t)
	if !ok || !directory.IsDir() || directory.Mode().Perm()&0022 != 0 || int(owner.Uid) != os.Geteuid() {
		return nil, errors.New("небезопасные права каталога сетевого журнала WDTT")
	}
	path := networkLeasePath(config)
	info, err := os.Lstat(path)
	if errors.Is(err, os.ErrNotExist) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	stat, ok := info.Sys().(*syscall.Stat_t)
	if !ok || !info.Mode().IsRegular() || info.Mode().Perm() != 0600 || stat.Nlink != 1 || int(stat.Uid) != os.Geteuid() || info.Size() > 16384 {
		return nil, errors.New("небезопасный журнал сетевого состояния WDTT")
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, err
	}
	var state serverNetworkLease
	decoder := json.NewDecoder(strings.NewReader(string(data)))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&state); err != nil {
		return nil, err
	}
	if decoder.Decode(new(any)) != io.EOF {
		return nil, errors.New("лишние данные в сетевом журнале WDTT")
	}
	if state.Format != 1 || (state.Backend != "iptables" && state.Backend != "nft") || !networkInterfaceName.MatchString(state.External) ||
		state.Interface <= 0 || !regexp.MustCompile(`^wdtt-plus:[0-9a-f]{32}$`).MatchString(state.Alias) ||
		!regexp.MustCompile(`^[0-9]+:[0-9]+:[0-9a-f-]+$`).MatchString(state.Process) ||
		(state.ForwardBefore != "0" && state.ForwardBefore != "1") || !regexp.MustCompile(`^[0-9a-f]{64}$`).MatchString(state.Foreign) {
		return nil, errors.New("неподдерживаемый журнал сетевого состояния WDTT")
	}
	for key, value := range state.ConfBefore {
		parts := strings.Split(key, "/")
		if len(parts) != 2 || !networkInterfaceName.MatchString(parts[0]) ||
			(parts[1] != "forwarding" && key != "all/accept_redirects") || (value != "0" && value != "1") {
			return nil, errors.New("неподдерживаемый сетевой параметр в журнале WDTT")
		}
	}
	if state.ForwardBefore == "0" && (state.ConfBefore["all/forwarding"] != "0" || state.ConfBefore["default/forwarding"] == "" || state.ConfBefore["all/accept_redirects"] == "") {
		return nil, errors.New("неполное исходное состояние IPv4 forwarding")
	}
	if state.InputPorts != [2]int{} && (state.InputPorts[0] < 1 || state.InputPorts[0] > 65535 || state.InputPorts[1] < 1 || state.InputPorts[1] > 65535 || state.InputPorts[0] == state.InputPorts[1]) {
		return nil, errors.New("неподдерживаемые порты в журнале WDTT")
	}
	return &state, nil
}

func networkRules(external string, ports [2]int) [][]string {
	comment := []string{"-m", "comment", "--comment", serverFirewallComment}
	rules := [][]string{
		append(append([]string{"-s", serverNATSubnet(), "-o", external}, comment...), "-j", "MASQUERADE"),
		append(append([]string{"-i", wgIfaceName}, comment...), "-j", "ACCEPT"),
		append(append([]string{"-o", wgIfaceName}, comment...), "-j", "ACCEPT"),
	}
	if ports != [2]int{} {
		for _, port := range ports {
			rules = append(rules, append(append([]string{"-p", "udp", "--dport", strconv.Itoa(port)}, comment...), "-j", "ACCEPT"))
		}
		for _, direction := range []string{"-s", "-d"} {
			rule := []string{direction, serverNATSubnet(), "-p", "tcp", "-m", "tcp", "--tcp-flags", "SYN,RST", "SYN"}
			rules = append(rules, append(append(rule, comment...), "-j", "TCPMSS", "--clamp-mss-to-pmtu"))
		}
	}
	return rules
}

func networkNFTExpressions(external string, ports [2]int) [][]map[string]any {
	rules := [][]map[string]any{
		{nftSourceMatch(), nftInterfaceMatch("oifname", external), {"masquerade": nil}},
		{nftInterfaceMatch("iifname", wgIfaceName), {"accept": nil}},
		{nftInterfaceMatch("oifname", wgIfaceName), {"accept": nil}},
	}
	if ports != [2]int{} {
		for _, port := range ports {
			rules = append(rules, []map[string]any{{"match": map[string]any{"op": "==", "left": map[string]any{"payload": map[string]any{"protocol": "udp", "field": "dport"}}, "right": float64(port)}}, {"accept": nil}})
		}
		for _, field := range []string{"saddr", "daddr"} {
			source := nftSourceMatch()
			source["match"].(map[string]any)["left"] = map[string]any{"payload": map[string]any{"protocol": "ip", "field": field}}
			rules = append(rules, []map[string]any{source,
				{"match": map[string]any{"op": "in", "left": map[string]any{"payload": map[string]any{"protocol": "tcp", "field": "flags"}}, "right": "syn"}},
				{"mangle": map[string]any{"key": map[string]any{"tcp option": map[string]any{"name": "maxseg", "field": "size"}}, "value": map[string]any{"rt": map[string]any{"key": "mtu"}}}}})
		}
	}
	return rules
}

func networkRuleLocation(index int) (string, string) {
	if index >= 5 {
		return "mangle", "FORWARD"
	}
	if index == 0 {
		return "nat", "POSTROUTING"
	}
	if index >= 3 {
		return "filter", "INPUT"
	}
	return "filter", "FORWARD"
}

func networkNFTLocation(index int) (string, string) {
	if index >= 5 {
		return "inet", "mss"
	}
	if index == 0 {
		return "ip", "postrouting"
	}
	if index >= 3 {
		return "inet", "input"
	}
	return "inet", "forward"
}

// This fingerprint is deliberately conservative. If another manager changes
// interfaces, routes or firewall while WDTT runs, never disable its forwarding.
func (system serverNetwork) foreignNetworkFingerprint(backend string) (string, error) {
	var values []string
	interfaces, err := system.interfaces()
	if err != nil {
		return "", err
	}
	for _, iface := range interfaces {
		if iface.name != wgIfaceName {
			values = append(values, fmt.Sprintf("%d:%s", iface.index, iface.name))
		}
	}
	routes, err := system.run("", "ip", "-4", "route", "show", "table", "all")
	if err != nil {
		return "", err
	}
	for _, line := range strings.Split(routes, "\n") {
		if !strings.Contains(" "+line+" ", " dev "+wgIfaceName+" ") {
			values = append(values, line)
		}
	}
	if backend == "iptables" {
		for _, table := range []string{"filter", "nat", "mangle"} {
			output, err := system.run("", "iptables", "-w", "5", "-t", table, "-S")
			if err != nil {
				if table == "mangle" {
					values = append(values, "mangle/unavailable")
					continue
				}
				return "", err
			}
			values = append(values, table)
			for _, line := range strings.Split(output, "\n") {
				if !strings.Contains(line, serverFirewallComment) {
					values = append(values, line)
				}
			}
		}
	} else {
		state, err := system.nftState()
		if err != nil {
			return "", err
		}
		for _, object := range state {
			if object.Rule != nil && object.Rule.Comment == serverFirewallComment && object.Rule.Table == "wdtt" {
				continue
			}
			// Our own empty tables/chains may appear after the checkpoint.
			if object.Table != nil && object.Table.Name == "wdtt" {
				continue
			}
			if object.Chain != nil && object.Chain.Table == "wdtt" {
				continue
			}
			data, err := json.Marshal(object)
			if err != nil {
				return "", err
			}
			values = append(values, string(data))
		}
	}
	return fmt.Sprintf("%x", sha256.Sum256([]byte(strings.Join(values, "\n")))), nil
}

func (system serverNetwork) checkpointNetwork(config, external, backend string) error {
	previous, err := readServerNetworkLease(config)
	if err != nil {
		return err
	}
	identity := serverProcessIdentity(os.Getpid())
	if previous != nil {
		if previous.Process != identity {
			return errors.New("найден незавершённый сетевой журнал; сначала выполните безопасное восстановление")
		}
		if previous.External != external || previous.Backend != backend {
			return errors.New("сеть изменилась во время запуска WDTT")
		}
		// Kernel/userspace fallback can recreate only our own TUN; retain the
		// original firewall/forwarding baseline while updating its new identity.
		interfaces, err := system.interfaces()
		if err != nil {
			return err
		}
		for _, iface := range interfaces {
			if iface.name == wgIfaceName {
				previous.Interface = iface.index
			}
		}
		data, err := json.Marshal(previous)
		if err != nil {
			return err
		}
		if err := writeSyncedFileAtomically(networkLeasePath(config), data, 0600); err != nil {
			return err
		}
		_, err = system.run("", "ip", "link", "set", "dev", wgIfaceName, "alias", previous.Alias)
		return err
	}
	state := serverNetworkLease{Format: 1, Process: identity, Backend: backend, External: external, InputPorts: serverNetworkInputPorts, ConfBefore: map[string]string{}}
	interfaces, err := system.interfaces()
	if err != nil {
		return err
	}
	for _, iface := range interfaces {
		if iface.name == wgIfaceName {
			state.Interface = iface.index
		}
	}
	if state.Interface == 0 {
		return errors.New("интерфейс WDTT не найден перед настройкой сети")
	}
	forward, err := system.readFile("/proc/sys/net/ipv4/ip_forward")
	if err != nil {
		return err
	}
	state.ForwardBefore = strings.TrimSpace(string(forward))
	if state.ForwardBefore != "0" && state.ForwardBefore != "1" {
		return errors.New("неизвестное состояние IPv4 forwarding")
	}
	if state.ForwardBefore == "0" {
		for _, name := range []string{"all", "default"} {
			data, err := system.readFile("/proc/sys/net/ipv4/conf/" + name + "/forwarding")
			if err != nil {
				return err
			}
			state.ConfBefore[name+"/forwarding"] = strings.TrimSpace(string(data))
		}
		for _, iface := range interfaces {
			if iface.name == wgIfaceName {
				continue
			}
			data, err := system.readFile("/proc/sys/net/ipv4/conf/" + iface.name + "/forwarding")
			if err != nil {
				return err
			}
			state.ConfBefore[iface.name+"/forwarding"] = strings.TrimSpace(string(data))
		}
		data, err := system.readFile("/proc/sys/net/ipv4/conf/all/accept_redirects")
		if err != nil {
			return err
		}
		state.ConfBefore["all/accept_redirects"] = strings.TrimSpace(string(data))
	}
	state.Foreign, err = system.foreignNetworkFingerprint(backend)
	if err != nil {
		return err
	}
	if backend == "iptables" {
		for i, rule := range networkRules(external, state.InputPorts) {
			if i >= 5 && state.SkipMSS {
				state.Existing[i] = true
				continue
			}
			table, chain := networkRuleLocation(i)
			output, err := system.run("", "iptables", "-w", "5", "-t", table, "-S", chain)
			if err != nil {
				if i >= 5 {
					state.SkipMSS = true
					state.Existing[5], state.Existing[6] = true, true
					continue
				}
				return err
			}
			for _, line := range strings.Split(output, "\n") {
				if sameNetworkRule(iptablesRuleWords(line, chain), rule) {
					state.Existing[i] = true
				}
			}
		}
	} else {
		objects, err := system.nftState()
		if err != nil {
			return err
		}
		state.CreatedNFT = [6]bool{true, true, true, true, state.InputPorts != [2]int{}, state.InputPorts != [2]int{}}
		for _, object := range objects {
			if t := object.Table; t != nil && t.Name == "wdtt" {
				if t.Family == "ip" {
					state.CreatedNFT[0] = false
				}
				if t.Family == "inet" {
					state.CreatedNFT[1] = false
				}
			}
			if c := object.Chain; c != nil && c.Table == "wdtt" {
				if c.Family == "ip" && c.Name == "postrouting" {
					state.CreatedNFT[2] = false
				}
				if c.Family == "inet" && c.Name == "forward" {
					state.CreatedNFT[3] = false
				}
				if c.Family == "inet" && c.Name == "input" {
					state.CreatedNFT[4] = false
				}
				if c.Family == "inet" && c.Name == "mss" {
					state.CreatedNFT[5] = false
				}
			}
		}
		for i, expression := range networkNFTExpressions(external, state.InputPorts) {
			family, chain := networkNFTLocation(i)
			for _, object := range objects {
				if r := object.Rule; r != nil && r.Family == family && r.Chain == chain && r.Table == "wdtt" && (r.Comment == "" || r.Comment == serverFirewallComment) && sameNetworkExpression(r.Expr, expression) {
					state.Existing[i] = true
				}
			}
		}
	}
	var nonce [16]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		return err
	}
	state.Alias = "wdtt-plus:" + hex.EncodeToString(nonce[:])
	data, err := json.Marshal(state)
	if err != nil {
		return err
	}
	// Persist ownership before setting the alias, forwarding, or firewall rules.
	if err := writeSyncedFileAtomically(networkLeasePath(config), data, 0600); err != nil {
		return err
	}
	_, err = system.run("", "ip", "link", "set", "dev", wgIfaceName, "alias", state.Alias)
	return err
}

func sameNetworkRule(a, b []string) bool {
	normalize := func(words []string) string {
		var out []string
		udp := false
		for i := 0; i < len(words); i++ {
			if words[i] == "-p" && i+1 < len(words) && words[i+1] == "udp" {
				udp = true
			}
			if udp && words[i] == "-m" && i+1 < len(words) && words[i+1] == "udp" {
				i++
				continue
			}
			out = append(out, words[i])
		}
		return strings.Join(out, "\x00")
	}
	return normalize(a) == normalize(b)
}
func sameNetworkExpression(a, b []map[string]any) bool {
	x, _ := json.Marshal(a)
	y, _ := json.Marshal(b)
	return string(x) == string(y)
}

func (system serverNetwork) cleanupNetworkLease(config string, state *serverNetworkLease, stoppingOwner bool) error {
	// Do not run against a daemon that could still add rules or replace its TUN.
	pid, err := strconv.Atoi(strings.SplitN(state.Process, ":", 2)[0])
	if err != nil {
		return err
	}
	if current := serverProcessIdentity(pid); current != "" && current == state.Process && (!stoppingOwner || current != serverProcessIdentity(os.Getpid())) {
		return errors.New("служба WDTT ещё использует сеть")
	}
	if state.Backend == "iptables" {
		for i, rule := range networkRules(state.External, state.InputPorts) {
			if state.Existing[i] {
				continue
			}
			table, chain := networkRuleLocation(i)
			output, err := system.run("", "iptables", "-w", "5", "-t", table, "-S", chain)
			if err != nil {
				return err
			}
			for _, line := range strings.Split(output, "\n") {
				if sameNetworkRule(iptablesRuleWords(line, chain), rule) {
					if _, err := system.run("", "iptables", append([]string{"-w", "5", "-t", table, "-D", chain}, rule...)...); err != nil {
						return err
					}
				}
			}
		}
	} else {
		objects, err := system.nftState()
		if err != nil {
			return err
		}
		var batch strings.Builder
		for i, expression := range networkNFTExpressions(state.External, state.InputPorts) {
			if state.Existing[i] {
				continue
			}
			for _, object := range objects {
				if r := object.Rule; r != nil && r.Table == "wdtt" && r.Comment == serverFirewallComment && sameNetworkExpression(r.Expr, expression) {
					family, chain := networkNFTLocation(i)
					if r.Family == family && r.Chain == chain && r.Handle != 0 {
						fmt.Fprintf(&batch, "delete rule %s wdtt %s handle %d\n", family, chain, r.Handle)
					}
				}
			}
		}
		if batch.Len() != 0 {
			if _, err := system.run(batch.String(), "nft", "-f", "-"); err != nil {
				return err
			}
		}
		if err := system.removeEmptyNetworkContainers(state); err != nil {
			return err
		}
	}
	interfaces, err := system.interfaces()
	if err != nil {
		return err
	}
	for _, iface := range interfaces {
		if iface.name != wgIfaceName {
			continue
		}
		// Query the current network namespace, rather than a sysfs mount that
		// can belong to another namespace in containers.
		link, err := system.run("", "ip", "-j", "link", "show", "dev", wgIfaceName)
		var identity []struct {
			Index int    `json:"ifindex"`
			Alias string `json:"ifalias"`
		}
		if err != nil || json.Unmarshal([]byte(link), &identity) != nil || len(identity) != 1 || iface.index != state.Interface || identity[0].Index != state.Interface || identity[0].Alias != state.Alias {
			return errors.New("интерфейс wdtt0 изменён извне; автоматическое удаление остановлено")
		}
		if _, err := system.run("", "ip", "link", "del", "dev", wgIfaceName); err != nil {
			return err
		}
	}
	if state.ForwardBefore == "0" {
		foreign, err := system.foreignNetworkFingerprint(state.Backend)
		if err != nil {
			return err
		}
		unchanged := foreign == state.Foreign
		for key, before := range state.ConfBefore {
			value, err := system.readFile("/proc/sys/net/ipv4/conf/" + key)
			expected := "1"
			if key == "all/accept_redirects" {
				expected = "0"
			}
			if err != nil || strings.TrimSpace(string(value)) != expected && (!state.Restoring || strings.TrimSpace(string(value)) != before) {
				unchanged = false
			}
		}
		if unchanged {
			state.Restoring = true
			data, err := json.Marshal(state)
			if err != nil {
				return err
			}
			if err := writeSyncedFileAtomically(networkLeasePath(config), data, 0600); err != nil {
				return err
			}
			if err := system.writeFile("/proc/sys/net/ipv4/ip_forward", []byte("0\n"), 0644); err != nil {
				return err
			}
			for key, value := range state.ConfBefore {
				// ip_forward already restored all/forwarding. Writing it again
				// can reset individual interfaces after their own values return.
				if key == "all/forwarding" {
					continue
				}
				if err := system.writeFile("/proc/sys/net/ipv4/conf/"+key, []byte(value+"\n"), 0644); err != nil {
					return err
				}
			}
		} else {
			if state.Restoring {
				return errors.New("сеть изменилась во время восстановления IPv4 forwarding; журнал сохранён")
			}
			log.Print("[NAT] IPv4 forwarding сохранён: настройки сети изменены вне WDTT")
		}
	}
	return os.Remove(networkLeasePath(config))
}

func cleanupServerNetwork(config string) error {
	state, err := readServerNetworkLease(config)
	if err != nil || state == nil {
		return err
	}
	return localServerNetwork().cleanupNetworkLease(config, state, false)
}

func (system serverNetwork) setupServerInput(backend string, ports [2]int) error {
	if ports == [2]int{} {
		return nil
	}
	if backend == "iptables" {
		for _, rule := range networkRules("unused", ports)[3:5] {
			output, err := system.run("", "iptables", "-w", "5", "-S", "INPUT")
			if err != nil {
				return err
			}
			found := false
			for _, line := range strings.Split(output, "\n") {
				if sameNetworkRule(iptablesRuleWords(line, "INPUT"), rule) {
					found = true
				}
			}
			if !found {
				if _, err := system.run("", "iptables", append([]string{"-w", "5", "-I", "INPUT", "1"}, rule...)...); err != nil {
					return err
				}
			}
		}
		return nil
	}
	objects, err := system.nftState()
	if err != nil {
		return err
	}
	chain := false
	for _, object := range objects {
		if c := object.Chain; c != nil && c.Family == "inet" && c.Table == "wdtt" && c.Name == "input" {
			if c.Type != "filter" || c.Hook != "input" || c.Prio != 0 || c.Policy != "accept" {
				return errors.New("несовместимая цепочка nft inet/wdtt/input")
			}
			chain = true
		}
	}
	var batch strings.Builder
	if !chain {
		batch.WriteString("add chain inet wdtt input { type filter hook input priority 0; policy accept; }\n")
	}
	for i, expression := range networkNFTExpressions("unused", ports)[3:5] {
		found := false
		for _, object := range objects {
			if r := object.Rule; r != nil && r.Family == "inet" && r.Table == "wdtt" && r.Chain == "input" && (r.Comment == "" || r.Comment == serverFirewallComment) && sameNetworkExpression(r.Expr, expression) {
				found = true
			}
		}
		if !found {
			fmt.Fprintf(&batch, "insert rule inet wdtt input udp dport %d accept comment %q\n", ports[i], serverFirewallComment)
		}
	}
	if batch.Len() != 0 {
		_, err = system.run(batch.String(), "nft", "-f", "-")
	}
	return err
}

// Keep Android's scoped MSS adjustment without leaving untracked firewall rules.
// Kernel support is optional, just as it was in the deploy script.
func (system serverNetwork) setupServerMSS(backend string, ports [2]int) error {
	if backend == "iptables" {
		for _, rule := range networkRules("unused", ports)[5:] {
			output, err := system.run("", "iptables", "-w", "5", "-t", "mangle", "-S", "FORWARD")
			if err != nil {
				return err
			}
			found := false
			for _, line := range strings.Split(output, "\n") {
				if sameNetworkRule(iptablesRuleWords(line, "FORWARD"), rule) {
					found = true
				}
			}
			if !found {
				if _, err := system.run("", "iptables", append([]string{"-w", "5", "-t", "mangle", "-I", "FORWARD", "1"}, rule...)...); err != nil {
					return err
				}
			}
		}
		return nil
	}
	objects, err := system.nftState()
	if err != nil {
		return err
	}
	chain := false
	for _, object := range objects {
		if c := object.Chain; c != nil && c.Family == "inet" && c.Table == "wdtt" && c.Name == "mss" {
			if c.Type != "filter" || c.Hook != "forward" || c.Prio != -150 || c.Policy != "accept" {
				return errors.New("несовместимая цепочка nft inet/wdtt/mss")
			}
			chain = true
		}
	}
	var batch strings.Builder
	if !chain {
		batch.WriteString("add chain inet wdtt mss { type filter hook forward priority -150; policy accept; }\n")
	}
	for i, expression := range networkNFTExpressions("unused", ports)[5:] {
		found := false
		for _, object := range objects {
			if r := object.Rule; r != nil && r.Family == "inet" && r.Table == "wdtt" && r.Chain == "mss" && (r.Comment == "" || r.Comment == serverFirewallComment) && sameNetworkExpression(r.Expr, expression) {
				found = true
			}
		}
		if !found {
			field := "saddr"
			if i == 1 {
				field = "daddr"
			}
			fmt.Fprintf(&batch, "insert rule inet wdtt mss ip %s %s tcp flags syn tcp option maxseg size set rt mtu comment %q\n", field, serverNATSubnet(), serverFirewallComment)
		}
	}
	if batch.Len() != 0 {
		_, err = system.run(batch.String(), "nft", "-f", "-")
	}
	return err
}

func (system serverNetwork) removeEmptyNetworkContainers(state *serverNetworkLease) error {
	objects, err := system.nftState()
	if err != nil {
		return err
	}
	for i, pair := range [][2]string{{"ip", "postrouting"}, {"inet", "forward"}, {"inet", "input"}, {"inet", "mss"}} {
		if !state.CreatedNFT[i+2] {
			continue
		}
		present, empty := false, true
		for _, object := range objects {
			if c := object.Chain; c != nil && c.Family == pair[0] && c.Table == "wdtt" && c.Name == pair[1] {
				present = true
			}
			if r := object.Rule; r != nil && r.Family == pair[0] && r.Table == "wdtt" && r.Chain == pair[1] {
				empty = false
			}
		}
		if present && empty {
			if _, err := system.run("", "nft", "delete", "chain", pair[0], "wdtt", pair[1]); err != nil {
				return err
			}
		}
	}
	for i, family := range []string{"ip", "inet"} {
		if !state.CreatedNFT[i] {
			continue
		}
		// Read the complete object list, including sets/maps unknown to the
		// server's rule inspector. An administrator's set must preserve its table.
		current, err := system.nftState()
		if err != nil {
			return err
		}
		present := false
		for _, object := range current {
			if t := object.Table; t != nil && t.Family == family && t.Name == "wdtt" {
				present = true
			}
		}
		if !present {
			continue
		}
		raw, err := system.run("", "nft", "-j", "list", "table", family, "wdtt")
		if err != nil {
			return err
		}
		var table struct {
			Objects []map[string]json.RawMessage `json:"nftables"`
		}
		if err := json.Unmarshal([]byte(raw), &table); err != nil {
			return err
		}
		empty := true
		count := 0
		for _, object := range table.Objects {
			for key := range object {
				switch key {
				case "metainfo":
				case "table":
					count++
				default:
					empty = false
				}
			}
		}
		if empty && count == 1 {
			if _, err := system.run("", "nft", "delete", "table", family, "wdtt"); err != nil {
				return err
			}
		}
	}
	return nil
}
