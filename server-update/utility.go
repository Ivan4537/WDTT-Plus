package main

import (
	"bytes"
	"crypto/subtle"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode/utf8"
)

// The native equivalents of the existing installer checks accept only fixed
// operations. No expression, Python source, shell text or path from JSON runs.
func jsonValue(d *json.Decoder, depth int) (any, error) {
	if depth > 128 {
		return nil, fail()
	}
	t, e := d.Token()
	if e != nil {
		return nil, e
	}
	switch t {
	case json.Delim('{'):
		m := map[string]any{}
		for d.More() {
			key, e := d.Token()
			if e != nil {
				return nil, e
			}
			k, ok := key.(string)
			if !ok {
				return nil, fail()
			}
			if _, ok = m[k]; ok {
				return nil, fail()
			}
			v, e := jsonValue(d, depth+1)
			if e != nil {
				return nil, e
			}
			m[k] = v
		}
		end, e := d.Token()
		if e != nil || end != json.Delim('}') {
			return nil, fail()
		}
		return m, nil
	case json.Delim('['):
		a := []any{}
		for d.More() {
			v, e := jsonValue(d, depth+1)
			if e != nil {
				return nil, e
			}
			a = append(a, v)
		}
		end, e := d.Token()
		if e != nil || end != json.Delim(']') {
			return nil, fail()
		}
		return a, nil
	}
	switch t.(type) {
	case string, json.Number, bool, nil:
		return t, nil
	}
	return nil, fail()
}
func object(b []byte) (map[string]any, error) {
	if !utf8.Valid(b) {
		return nil, fail()
	}
	d := json.NewDecoder(bytes.NewReader(b))
	d.UseNumber()
	v, e := jsonValue(d, 0)
	if e != nil {
		return nil, e
	}
	if _, e = d.Token(); e != io.EOF {
		return nil, fail()
	}
	m, ok := v.(map[string]any)
	if !ok {
		return nil, fail()
	}
	return m, nil
}
func privateBytes(p string, limit int64, mask os.FileMode) ([]byte, error) {
	if e := parents(p); e != nil {
		return nil, e
	}
	i, e := os.Lstat(p)
	if e != nil {
		return nil, e
	}
	st, ok := i.Sys().(*syscall.Stat_t)
	if !ok || !i.Mode().IsRegular() || st.Nlink != 1 || int(st.Uid) != os.Geteuid() || i.Mode().Perm()&mask != 0 || i.Size() < 1 || i.Size() > limit {
		return nil, fail()
	}
	return os.ReadFile(p)
}
func loadObject(p string, limit int64, mask os.FileMode) (map[string]any, error) {
	b, e := privateBytes(p, limit, mask)
	if e != nil {
		return nil, e
	}
	return object(b)
}
func jsonBytes(v any) ([]byte, error) {
	var b bytes.Buffer
	e := json.NewEncoder(&b)
	e.SetEscapeHTML(false)
	if err := e.Encode(v); err != nil {
		return nil, err
	}
	return bytes.TrimSuffix(b.Bytes(), []byte("\n")), nil
}
func equalJSON(a, b any) bool {
	x, e := jsonBytes(a)
	if e != nil {
		return false
	}
	y, e := jsonBytes(b)
	return e == nil && bytes.Equal(x, y)
}
func stdinObject() (map[string]any, error) {
	b, e := io.ReadAll(io.LimitReader(os.Stdin, 65537))
	if e != nil || len(b) > 65536 {
		return nil, fail()
	}
	raw, e := base64.StdEncoding.Strict().DecodeString(strings.TrimSpace(string(b)))
	if e != nil {
		return nil, e
	}
	if !utf8.Valid(raw) {
		return nil, fail()
	}
	d := json.NewDecoder(bytes.NewReader(raw))
	d.UseNumber()
	v, err := jsonValue(d, 0)
	if err != nil {
		return nil, err
	}
	if _, err = d.Token(); err != io.EOF {
		return nil, fail()
	}
	if text, ok := v.(string); ok {
		return map[string]any{"main_password": text}, nil
	}
	value, ok := v.(map[string]any)
	if !ok {
		return nil, fail()
	}
	return value, nil
}
func integer(v any, min, max int64) (int64, error) {
	n, ok := v.(json.Number)
	if !ok {
		return 0, fail()
	}
	i, e := strconv.ParseInt(string(n), 10, 64)
	if e != nil || i < min || i > max {
		return 0, fail()
	}
	return i, nil
}
func port(p string) bool {
	if !regexp.MustCompile(`^[0-9]+$`).MatchString(p) {
		return false
	}
	n, e := strconv.Atoi(p)
	return e == nil && n > 0 && n <= 65535
}
func verifyReset(path string) error {
	data, e := loadObject(path, 5000000, 0077)
	if e != nil {
		return e
	}
	request, e := stdinObject()
	if e != nil {
		return e
	}
	password, ok := data["main_password"].(string)
	provided, ok2 := request["main_password"].(string)
	if !ok || !ok2 {
		return fail()
	}
	result := "invalid"
	if subtle.ConstantTimeCompare([]byte(password), []byte(provided)) == 1 {
		result = "ok"
	}
	fmt.Println("WDTT_DEPLOY_PASSWORD=" + result)
	return nil
}
func savedSettings(path string) error {
	data, e := loadObject(path, 64000000, 0077)
	if e != nil {
		return e
	}
	ps, ok := data["default_ports"].(string)
	dns, ok2 := data["dns"].(string)
	if !ok || !ok2 {
		return fail()
	}
	ports := strings.Split(ps, ",")
	addresses := strings.Split(dns, ",")
	if len(ports) != 3 || !port(ports[0]) || !port(ports[1]) || !port(ports[2]) || ports[0] == ports[1] || len(addresses) < 1 || len(addresses) > 4 {
		return fail()
	}
	for _, a := range addresses {
		if net.ParseIP(a) == nil {
			return fail()
		}
	}
	limit := int64(50)
	if v, ok := data["max_passwords"]; ok {
		limit, e = integer(v, 1, 1000000)
		if e != nil {
			return e
		}
	}
	p, _ := strconv.Atoi(ports[0])
	w, _ := strconv.Atoi(ports[1])
	fmt.Printf("%d %d %d %s\n", p, w, limit, dns)
	return nil
}
func treeInventory(root string) (map[string]bool, error) {
	result := map[string]bool{}
	e := filepath.WalkDir(root, func(p string, _ os.DirEntry, e error) error {
		if e != nil {
			return e
		}
		i, e := os.Lstat(p)
		if e != nil {
			return e
		}
		if !i.IsDir() && !i.Mode().IsRegular() {
			return fail()
		}
		if st, ok := i.Sys().(*syscall.Stat_t); !ok || (!i.IsDir() && st.Nlink != 1) {
			return fail()
		}
		if p != root {
			relative, _ := filepath.Rel(root, p)
			result[relative] = i.IsDir()
		}
		return nil
	})
	return result, e
}
func verifyTree(before, after string) error {
	a, e := treeInventory(before)
	if e != nil {
		return e
	}
	b, e := treeInventory(after)
	if e != nil || len(a) != len(b) {
		return fail()
	}
	for name, dir := range a {
		if v, ok := b[name]; !ok || v != dir {
			return fail()
		}
		if !dir && name != "passwords.json" {
			x, e := os.ReadFile(filepath.Join(before, name))
			if e != nil {
				return e
			}
			y, e := os.ReadFile(filepath.Join(after, name))
			if e != nil || !bytes.Equal(x, y) {
				return fail()
			}
		}
	}
	return nil
}
func botSettings(root, requestPath, baseline, reinstall string) error {
	request, e := loadObject(requestPath, 2048, 0077)
	if e != nil {
		return e
	}
	if len(request) < 2 || len(request) > 3 {
		return fail()
	}
	for k := range request {
		if k != "admin_id" && k != "bot_token" && k != "disable" {
			return fail()
		}
	}
	admin, ok := request["admin_id"].(string)
	token, ok2 := request["bot_token"].(string)
	if !ok || !ok2 {
		return fail()
	}
	disable := false
	if v, ok := request["disable"]; ok {
		disable, ok = v.(bool)
		if !ok {
			return fail()
		}
	}
	if disable && (admin != "" || token != "") {
		return fail()
	}
	if admin != "" || token != "" {
		id, e := strconv.ParseInt(admin, 10, 64)
		if e != nil || id <= 0 || !regexp.MustCompile(`^[0-9]{1,19}$`).MatchString(admin) || len(token) > 256 || !regexp.MustCompile(`^[0-9]+:[A-Za-z0-9_-]+$`).MatchString(token) {
			return fail()
		}
	}
	path := filepath.Join(root, "passwords.json")
	current, e := loadObject(path, 64000000, 0077)
	if e != nil {
		return e
	}
	expected := map[string]any{}
	for k, v := range current {
		expected[k] = v
	}
	var old map[string]any
	if baseline != "" {
		old, e = loadObject(filepath.Join(baseline, "passwords.json"), 64000000, 0077)
		if e != nil {
			return e
		}
		if reinstall != "1" {
			if e = verifyTree(baseline, root); e != nil {
				return e
			}
			if !equalJSON(current, old) {
				return fail()
			}
		}
	}
	if disable {
		expected["admin_id"] = ""
		expected["bot_token"] = ""
	} else if admin != "" && token != "" {
		expected["admin_id"] = admin
		expected["bot_token"] = token
	} else if old != nil && reinstall == "1" {
		for _, k := range []string{"admin_id", "bot_token"} {
			if v, ok := old[k]; ok {
				if _, ok = v.(string); !ok {
					return fail()
				}
				expected[k] = v
			}
		}
	}
	if !equalJSON(current, expected) {
		b, e := jsonBytes(expected)
		if e != nil {
			return e
		}
		if e = atomic(path, b, 0600); e != nil {
			return e
		}
	}
	actual, e := loadObject(path, 64000000, 0077)
	if e != nil || !equalJSON(actual, expected) {
		return fail()
	}
	if old != nil && reinstall != "1" {
		return verifyTree(baseline, root)
	}
	return nil
}
func stoppedRead(root, binary string) error {
	request, e := stdinObject()
	if e != nil {
		return e
	}
	data, e := loadObject(filepath.Join(root, "passwords.json"), 5000000, 0077)
	if e != nil {
		return e
	}
	password, ok := data["main_password"].(string)
	provided, ok2 := request["main_password"].(string)
	if !ok || !ok2 {
		return fail()
	}
	if subtle.ConstantTimeCompare([]byte(password), []byte(provided)) != 1 {
		fmt.Println(`{"ok":false}`)
		return nil
	}
	raw, ok := request["args"].([]any)
	if !ok {
		return fail()
	}
	args := []string{}
	for _, a := range raw {
		v, ok := a.(string)
		if !ok {
			return fail()
		}
		args = append(args, v)
	}
	if !(len(args) == 1 && args[0] == "list") && !(len(args) == 3 && args[0] == "backup-export" && args[1] == "--id") {
		return fail()
	}
	command := exec.Command(binary, append([]string{"admin", "--config-dir", root, "--offline"}, args...)...)
	command.Stdout = os.Stdout
	command.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	if e = command.Start(); e != nil {
		return e
	}
	code := waitProcess(command, 90*time.Second)
	if code > 1 {
		return fail()
	}
	return nil
}

var legacyInput = func() *regexp.Regexp {
	prefix := `ExecStartPre=-/usr/bin/env bash -c "if command -v iptables >/dev/null 2>&1; then `
	pattern := regexp.QuoteMeta(prefix)
	for i, protocol := range []string{"udp", "udp", "tcp"} {
		if i > 0 {
			pattern += ` `
		}
		half := `iptables -C INPUT -p ` + protocol + ` --dport `
		pattern += regexp.QuoteMeta(half) + `([1-9][0-9]{0,4})` + regexp.QuoteMeta(` -m comment --comment WDTT_MANAGED -j ACCEPT 2>/dev/null || iptables -I INPUT -p `+protocol+` --dport `) + `([1-9][0-9]{0,4})` + regexp.QuoteMeta(` -m comment --comment WDTT_MANAGED -j ACCEPT;`)
	}
	return regexp.MustCompile(`^` + pattern + regexp.QuoteMeta(` fi"`) + `$`)
}()

func oldHook(line string) bool {
	if line == `ExecStartPre=-/usr/bin/env bash -c "ip link show wdtt0 >/dev/null 2>&1 && ip link del wdtt0 2>/dev/null || true"` {
		return true
	}
	m := legacyInput.FindStringSubmatch(line)
	return len(m) == 7 && m[1] == m[2] && m[3] == m[4] && m[5] == m[6]
}
func replaceFlag(line, name, value string, listen bool) (string, int, error) {
	re := regexp.MustCompile(`(^|[\t ])(--?` + name + `(?:=|[\t ]+))(["']?)([^\s"']+)(["']?)`)
	matches := re.FindAllStringSubmatchIndex(line, -1)
	if len(matches) != 1 {
		return "", len(matches), fail()
	}
	m := matches[0]
	part := func(n int) string {
		if m[2*n] < 0 {
			return ""
		}
		return line[m[2*n]:m[2*n+1]]
	}
	if part(3) != part(5) {
		return "", 0, fail()
	}
	address := part(4)
	if listen {
		i := strings.LastIndex(address, ":")
		if i < 0 || !regexp.MustCompile(`^[0-9]+$`).MatchString(address[i+1:]) {
			return "", 0, fail()
		}
		value = address[:i+1] + value
	} else if !regexp.MustCompile(`^[0-9]+$`).MatchString(address) {
		return "", 0, fail()
	}
	return line[:m[0]] + part(1) + part(2) + part(3) + value + part(5) + line[m[1]:], 1, nil
}
func unitBytes(raw []byte, apply, dtls, wg string) ([]byte, error) {
	if !utf8.Valid(raw) {
		return nil, fail()
	}
	text := string(raw)
	if !strings.Contains(text, "# Managed by WDTT Plus Android deploy\n") {
		text = "# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\n" + text
	}
	var result strings.Builder
	starts := 0
	for _, line := range strings.SplitAfter(text, "\n") {
		if line == "" {
			continue
		}
		value := strings.TrimRight(line, "\r\n")
		if oldHook(value) {
			continue
		}
		start := strings.HasPrefix(value, "ExecStart=/usr/local/bin/wdtt-server ")
		if start && !strings.HasSuffix(value, `\`) && !regexp.MustCompile(`(?:^|\s)--?manage-input(?:[=\s]|$)`).MatchString(value) {
			line = value + " -manage-input\n"
		}
		if start && apply == "1" {
			starts++
			if strings.HasSuffix(value, `\`) || !port(dtls) || !port(wg) || dtls == wg {
				return nil, fail()
			}
			var e error
			line, _, e = replaceFlag(line, "listen", dtls, true)
			if e != nil {
				return nil, e
			}
			line, _, e = replaceFlag(line, "wg-port", wg, false)
			if e != nil {
				return nil, e
			}
		}
		result.WriteString(line)
	}
	if apply == "1" && starts != 1 {
		return nil, fail()
	}
	return []byte(result.String()), nil
}
func safeUnit(args []string) error {
	if len(args) != 7 {
		return fail()
	}
	source, target, baseline, expected, apply, dtls, wg := args[0], args[1], args[2], args[3], args[4], args[5], args[6]
	raw, e := privateBytes(source, 262144, 0)
	if e != nil {
		return e
	}
	if baseline != "" {
		b, e := privateBytes(baseline, 262144, 0)
		if e != nil || !bytes.Equal(b, raw) {
			return fail()
		}
	}
	data, e := unitBytes(raw, apply, dtls, wg)
	if e != nil {
		return e
	}
	if e = safe(target, 0600, false); e != nil {
		return e
	}
	f, e := os.OpenFile(target, os.O_WRONLY|os.O_TRUNC, 0600)
	if e != nil {
		return e
	}
	if _, e = f.Write(data); e == nil {
		e = f.Sync()
	}
	f.Close()
	if e != nil {
		return e
	}
	if expected != "" {
		if e = parents(expected); e != nil {
			return e
		}
		f, e = os.OpenFile(expected, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
		if e != nil {
			return e
		}
		if _, e = f.Write(data); e == nil {
			e = f.Sync()
		}
		f.Close()
		if e != nil {
			return e
		}
	}
	return nil
}
func utility(args []string) error {
	if len(args) == 0 {
		return fail()
	}
	switch args[0] {
	case "unit":
		return safeUnit(args[1:])
	case "verify-reset":
		if len(args) == 2 {
			return verifyReset(args[1])
		}
	case "saved-settings":
		if len(args) == 2 {
			return savedSettings(args[1])
		}
	case "bot":
		if len(args) == 5 {
			return botSettings(args[1], args[2], args[3], args[4])
		}
	case "stopped-read":
		if len(args) == 3 {
			return stoppedRead(args[1], args[2])
		}
	}
	return fail()
}
