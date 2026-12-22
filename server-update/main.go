// TARVIS server operation supervisor. This standalone Linux tool is bundled
// with the installers; the VPS needs neither Python nor a Go toolchain.
package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"syscall"
	"time"
)

const marker = "TARVIS server operation supervisor, format 2"
const base = "/var/lib/wdtt-server-installer/update-runtime"
const unitName = "wdtt-update-recovery.service"

var idPattern = regexp.MustCompile(`^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`)
var hashPattern = regexp.MustCompile(`^[0-9a-f]{64}$`)
var incomplete = errors.New("protected server operation incomplete; inspect its state")

type state struct {
	ID           string  `json:"id"`
	Phase        string  `json:"phase"`
	Boot         string  `json:"boot"`
	Heartbeat    float64 `json:"heartbeat"`
	Lease        float64 `json:"lease_mono"`
	CreatedMono  float64 `json:"created_mono"`
	Created      float64 `json:"created"`
	Sequence     int     `json:"sequence"`
	Exit         int     `json:"exit"`
	RecoveryExit int     `json:"recovery_exit"`
	RecoveryHash string  `json:"recovery_sha256"`
	StepHash     string  `json:"step_sha256"`
	GuardReady   bool    `json:"guard_ready"`
	WorkerPID    int     `json:"worker_pid"`
	WorkerStart  string  `json:"worker_start"`
	ChildPID     int     `json:"child_pid"`
	ChildStart   string  `json:"child_start"`
}
type supervisor struct{ root, testRoot, self string }

func fail() error            { return incomplete }
func terminal(s string) bool { return s == "complete" || s == "recovered" }
func digest(b []byte) string { h := sha256.Sum256(b); return hex.EncodeToString(h[:]) }
func mono() float64 {
	b, e := os.ReadFile("/proc/uptime")
	if e != nil {
		return 0
	}
	f := strings.Fields(string(b))
	if len(f) == 0 {
		return 0
	}
	n, _ := strconv.ParseFloat(f[0], 64)
	return n
}
func (s *supervisor) boot() string {
	if s.testRoot != "" {
		return "test-boot"
	}
	b, _ := os.ReadFile("/proc/sys/kernel/random/boot_id")
	return strings.TrimSpace(string(b))
}
func parents(p string) error {
	if !filepath.IsAbs(p) || filepath.Clean(p) != p {
		return fail()
	}
	for p != "/" {
		i, e := os.Lstat(p)
		if e == nil && i.Mode()&os.ModeSymlink != 0 {
			return fail()
		}
		if e != nil && !os.IsNotExist(e) {
			return fail()
		}
		p = filepath.Dir(p)
	}
	return nil
}
func safe(p string, mode os.FileMode, dir bool) error {
	if e := parents(p); e != nil {
		return e
	}
	i, e := os.Lstat(p)
	if e != nil {
		return e
	}
	st, ok := i.Sys().(*syscall.Stat_t)
	if !ok || int(st.Uid) != os.Geteuid() || i.Mode().Perm() != mode || i.IsDir() != dir || (!dir && (!i.Mode().IsRegular() || st.Nlink != 1)) {
		return fail()
	}
	return nil
}
func syncDir(p string) error {
	f, e := os.Open(p)
	if e != nil {
		return e
	}
	defer f.Close()
	return f.Sync()
}
func atomic(p string, b []byte, mode os.FileMode) error {
	if _, e := os.Lstat(p); e == nil {
		if e = safe(p, mode, false); e != nil {
			return e
		}
	} else if !os.IsNotExist(e) {
		return e
	}
	f, e := os.CreateTemp(filepath.Dir(p), ".operation-new-")
	if e != nil {
		return e
	}
	defer os.Remove(f.Name())
	defer f.Close()
	if e = f.Chmod(mode); e != nil {
		return e
	}
	if _, e = f.Write(b); e != nil {
		return e
	}
	if e = f.Sync(); e != nil {
		return e
	}
	if e = f.Close(); e != nil {
		return e
	}
	if e = os.Rename(f.Name(), p); e != nil {
		return e
	}
	return syncDir(filepath.Dir(p))
}
func lockFile(p string) (*os.File, error) {
	f, e := os.OpenFile(p, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if e == nil {
		f.Close()
	} else if !os.IsExist(e) {
		return nil, e
	}
	if e = safe(p, 0600, false); e != nil {
		return nil, e
	}
	f, e = os.Open(p)
	if e != nil {
		return nil, e
	}
	if e = syscall.Flock(int(f.Fd()), syscall.LOCK_EX); e != nil {
		f.Close()
		return nil, e
	}
	return f, nil
}
func (s *supervisor) lock() (*os.File, error) {
	if e := safe(s.root, 0700, true); e != nil {
		return nil, e
	}
	return lockFile(filepath.Join(s.root, "lock"))
}
func (s *supervisor) job(id string) (string, error) {
	if !idPattern.MatchString(id) {
		return "", fail()
	}
	p := filepath.Join(s.root, id)
	return p, safe(p, 0700, true)
}
func (s *supervisor) read(id string) (state, error) {
	var v state
	p, e := s.job(id)
	if e != nil {
		return v, e
	}
	p = filepath.Join(p, "state.json")
	if e = safe(p, 0600, false); e != nil {
		return v, e
	}
	b, e := os.ReadFile(p)
	if e != nil || len(b) > 16384 {
		return v, fail()
	}
	d := json.NewDecoder(bytes.NewReader(b))
	d.DisallowUnknownFields()
	if e = d.Decode(&v); e != nil {
		return v, e
	}
	if d.Decode(new(any)) != io.EOF {
		return v, fail()
	}
	valid := map[string]bool{"armed": true, "queued": true, "running": true, "waiting": true, "recovering": true, "recovery_failed": true, "complete": true, "recovered": true}
	if v.ID != id || !valid[v.Phase] || (v.Boot != "test-boot" && !idPattern.MatchString(v.Boot)) || !hashPattern.MatchString(v.RecoveryHash) || v.Sequence < 0 || v.Sequence > 10000 || v.Lease < 0 || v.CreatedMono < 0 {
		return v, fail()
	}
	return v, nil
}
func (s *supervisor) save(v state) error {
	b, e := json.Marshal(v)
	if e != nil {
		return e
	}
	return atomic(filepath.Join(s.root, v.ID, "state.json"), b, 0600)
}
func source(p string) ([]byte, error) {
	if e := safe(p, 0600, false); e != nil {
		return nil, e
	}
	i, e := os.Stat(p)
	if e != nil || i.Size() < 1 || i.Size() > 4*1024*1024 {
		return nil, fail()
	}
	return os.ReadFile(p)
}
func stamp(v *state) { v.Lease = mono(); v.Heartbeat = float64(time.Now().Unix()) }
func run(limit time.Duration, name string, args ...string) error {
	ctx, cancel := context.WithTimeout(context.Background(), limit)
	defer cancel()
	return exec.CommandContext(ctx, name, args...).Run()
}
func output(limit time.Duration, name string, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), limit)
	defer cancel()
	b, e := exec.CommandContext(ctx, name, args...).Output()
	return strings.TrimSpace(string(b)), e
}
func recoveryLink(link, unit string) error {
	if e := parents(filepath.Dir(link)); e != nil {
		return e
	}
	if _, e := os.Lstat(link); e == nil {
		target, e := os.Readlink(link)
		if e != nil || target != unit {
			return fail()
		}
	} else if !os.IsNotExist(e) {
		return e
	}
	return nil
}
func (s *supervisor) setup() error {
	if e := parents(s.root); e != nil {
		return e
	}
	parent := filepath.Dir(s.root)
	if e := os.MkdirAll(parent, 0700); e != nil {
		return e
	}
	if e := safe(parent, 0700, true); e != nil {
		return e
	}
	if e := os.MkdirAll(s.root, 0700); e != nil {
		return e
	}
	if e := safe(s.root, 0700, true); e != nil {
		return e
	}
	if e := syncDir(parent); e != nil {
		return e
	}
	if e := syncDir(filepath.Dir(parent)); e != nil {
		return e
	}
	p := filepath.Join(s.root, "marker")
	if _, e := os.Lstat(p); e == nil {
		if e = safe(p, 0600, false); e != nil {
			return e
		}
		b, _ := os.ReadFile(p)
		if string(b) != marker {
			return fail()
		}
	} else if os.IsNotExist(e) {
		entries, e := os.ReadDir(s.root)
		if e != nil || len(entries) != 0 {
			return fail()
		}
		if e = atomic(p, []byte(marker), 0600); e != nil {
			return e
		}
	} else {
		return e
	}
	binary, e := os.ReadFile(s.self)
	if e != nil {
		return e
	}
	runtime := filepath.Join(s.root, "runtime")
	if e = atomic(runtime, binary, 0700); e != nil {
		return e
	}
	if s.testRoot != "" {
		return nil
	}
	unit := filepath.Join(s.root, unitName)
	for _, link := range []string{"/etc/systemd/system/" + unitName, "/etc/systemd/system/multi-user.target.wants/" + unitName} {
		if e := recoveryLink(link, unit); e != nil {
			return e
		}
	}
	if _, e := os.Lstat(unit); e == nil {
		if e = safe(unit, 0600, false); e != nil {
			return e
		}
		b, _ := os.ReadFile(unit)
		if !bytes.HasPrefix(b, []byte("# "+marker+"\n")) {
			return fail()
		}
	} else if !os.IsNotExist(e) {
		return e
	}
	text := fmt.Sprintf("# %s\n[Unit]\nDescription=TARVIS interrupted server update recovery\nAfter=local-fs.target network-online.target\nWants=network-online.target\n[Service]\nType=oneshot\nExecStart=%s boot\nTimeoutStartSec=900\nUMask=0077\nStandardOutput=null\nStandardError=null\n[Install]\nWantedBy=multi-user.target\n", marker, runtime)
	if e = atomic(unit, []byte(text), 0600); e != nil {
		return e
	}
	if e = run(30*time.Second, "systemctl", "enable", unit); e != nil {
		return e
	}
	if e = run(30*time.Second, "systemctl", "daemon-reload"); e != nil {
		return e
	}
	if e = syncDir("/etc/systemd/system"); e != nil {
		return e
	}
	return syncDir("/etc/systemd/system/multi-user.target.wants")
}
func (s *supervisor) command(id, role string, sequence int) []string {
	args := []string{filepath.Join(s.root, id, "runtime")}
	if s.testRoot != "" {
		args = append(args, "--test-root", s.testRoot)
	}
	args = append(args, role, id)
	if sequence >= 0 {
		args = append(args, strconv.Itoa(sequence))
	}
	return args
}
func (s *supervisor) spawn(id, role string, sequence int) error {
	args := s.command(id, role, sequence)
	if s.testRoot != "" {
		c := exec.Command(args[0], args[1:]...)
		c.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
		if e := c.Start(); e != nil {
			return e
		}
		go c.Wait()
		return nil
	}
	name := "wdtt-update-" + role + "-" + id
	if sequence >= 0 {
		name += "-" + strconv.Itoa(sequence)
	}
	maximum := "600"
	restart := []string{}
	if role == "guard" {
		maximum = "2100"
		restart = []string{"--property=Restart=on-failure", "--property=RestartSec=2"}
	}
	flags := []string{"--quiet", "--collect", "--unit=" + name, "--property=Type=exec", "--property=UMask=0077", "--property=Description=" + marker + " " + id, "--property=StandardOutput=null", "--property=StandardError=null", "--property=KillMode=control-group", "--property=RuntimeMaxSec=" + maximum}
	flags = append(flags, restart...)
	flags = append(flags, args...)
	return run(30*time.Second, "systemd-run", flags...)
}
func (s *supervisor) arm(id, recovery string) error {
	if !idPattern.MatchString(id) {
		return fail()
	}
	callback, e := source(recovery)
	if e != nil {
		return e
	}
	if e = s.setup(); e != nil {
		return e
	}
	lock, e := s.lock()
	if e != nil {
		return e
	}
	defer lock.Close()
	active := filepath.Join(s.root, "active")
	if _, e := os.Lstat(active); e == nil {
		if e = safe(active, 0600, false); e != nil {
			return e
		}
		b, _ := os.ReadFile(active)
		old, e := s.read(string(b))
		if e != nil || !terminal(old.Phase) {
			return fail()
		}
	} else if !os.IsNotExist(e) {
		return e
	}
	job := filepath.Join(s.root, id)
	if e = os.Mkdir(job, 0700); e != nil {
		return e
	}
	if e = atomic(filepath.Join(job, "recovery.sh"), callback, 0600); e != nil {
		return e
	}
	binary, e := os.ReadFile(s.self)
	if e != nil {
		return e
	}
	if e = atomic(filepath.Join(job, "runtime"), binary, 0700); e != nil {
		return e
	}
	v := state{ID: id, Phase: "armed", Boot: s.boot(), CreatedMono: mono(), Created: float64(time.Now().Unix()), RecoveryHash: digest(callback)}
	stamp(&v)
	if e = s.save(v); e != nil {
		return e
	}
	if e = atomic(active, []byte(id), 0600); e != nil {
		return e
	}
	lock.Close()
	if e = s.spawn(id, "guard", -1); e != nil {
		s.recover(id)
		return e
	}
	end := time.Now().Add(15 * time.Second)
	for {
		v, e = s.read(id)
		if e != nil {
			return e
		}
		if v.GuardReady {
			break
		}
		if time.Now().After(end) {
			s.recover(id)
			return fail()
		}
		time.Sleep(50 * time.Millisecond)
	}
	fmt.Println("WDTT_OPERATION_ARMED=" + id)
	return nil
}
func (s *supervisor) submit(id, path string) error {
	b, e := source(path)
	if e != nil {
		return e
	}
	lock, e := s.lock()
	if e != nil {
		return e
	}
	defer lock.Close()
	v, e := s.read(id)
	if e != nil {
		return e
	}
	if (v.Phase != "armed" && v.Phase != "waiting") || mono()-v.Lease > 120 || v.Boot != s.boot() {
		return fail()
	}
	v.Sequence++
	if e = atomic(filepath.Join(s.root, id, fmt.Sprintf("step-%d.sh", v.Sequence)), b, 0600); e != nil {
		return e
	}
	v.Phase = "queued"
	v.StepHash = digest(b)
	stamp(&v)
	if e = s.save(v); e != nil {
		return e
	}
	if e = s.spawn(id, "work", v.Sequence); e != nil {
		v.Phase = "recovering"
		s.save(v)
		return e
	}
	lock.Close()
	return s.observe(id, v.Sequence)
}
func (s *supervisor) observe(id string, sequence int) error {
	end := time.Now().Add(660 * time.Second)
	position := int64(0)
	path := filepath.Join(s.root, id, fmt.Sprintf("output-%d", sequence))
	delay := 250 * time.Millisecond
	if s.testRoot != "" {
		delay = 50 * time.Millisecond
	}
	for time.Now().Before(end) {
		v, e := s.read(id)
		if e != nil {
			return e
		}
		if _, e = os.Lstat(path); e == nil {
			if e = safe(path, 0600, false); e != nil {
				return e
			}
			f, e := os.Open(path)
			if e != nil {
				return e
			}
			i, e := f.Stat()
			if e != nil || i.Size() > 1024*1024 || i.Size() < position {
				f.Close()
				return fail()
			}
			f.Seek(position, io.SeekStart)
			n, e := io.CopyN(os.Stdout, f, i.Size()-position)
			position += n
			f.Close()
			if e != nil {
				return e
			}
		} else if !os.IsNotExist(e) {
			return e
		}
		if v.Phase == "waiting" && v.Exit == 0 {
			return nil
		}
		if terminal(v.Phase) || v.Phase == "recovering" || v.Phase == "recovery_failed" {
			return fail()
		}
		time.Sleep(delay)
	}
	return fail()
}
func processStart(pid int) (string, error) {
	b, e := os.ReadFile(fmt.Sprintf("/proc/%d/stat", pid))
	if e != nil {
		return "", e
	}
	n := strings.LastIndex(string(b), ")")
	if n < 0 {
		return "", fail()
	}
	f := strings.Fields(string(b[n+1:]))
	if len(f) < 20 || f[0] == "Z" {
		return "", fail()
	}
	return f[19], nil
}

// Every action/callback has a separate process group; timeout/recovery kills
// descendants too. systemd additionally owns the entire production cgroup.
func waitProcess(c *exec.Cmd, limit time.Duration) int {
	done := make(chan error, 1)
	go func() { done <- c.Wait() }()
	select {
	case e := <-done:
		if e == nil {
			return 0
		}
		if x, ok := e.(*exec.ExitError); ok {
			return max(1, x.ExitCode())
		}
		return 125
	case <-time.After(limit):
		syscall.Kill(-c.Process.Pid, syscall.SIGKILL)
		<-done
		return 124
	}
}
func (s *supervisor) work(id string, sequence int) error {
	lock, e := s.lock()
	if e != nil {
		return e
	}
	defer lock.Close()
	v, e := s.read(id)
	if e != nil {
		return e
	}
	if v.Phase != "queued" || v.Sequence != sequence {
		return fail()
	}
	path := filepath.Join(s.root, id, fmt.Sprintf("step-%d.sh", sequence))
	b, e := source(path)
	if e != nil || digest(b) != v.StepHash {
		return fail()
	}
	v.Phase = "running"
	stamp(&v)
	v.WorkerPID = os.Getpid()
	v.WorkerStart, e = processStart(v.WorkerPID)
	if e != nil {
		return e
	}
	if e = s.save(v); e != nil {
		return e
	}
	lock.Close()
	log, e := os.OpenFile(filepath.Join(s.root, id, fmt.Sprintf("output-%d", sequence)), os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if e != nil {
		return e
	}
	defer log.Close()
	c := exec.Command("/bin/bash", path)
	c.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	c.Stdout = log
	c.Stderr = log
	code := 125
	if e = c.Start(); e == nil {
		l, e := s.lock()
		if e != nil {
			syscall.Kill(-c.Process.Pid, syscall.SIGKILL)
			c.Wait()
			return e
		}
		v, e = s.read(id)
		if e != nil || v.Phase != "running" {
			l.Close()
			syscall.Kill(-c.Process.Pid, syscall.SIGKILL)
			c.Wait()
			return fail()
		}
		v.ChildPID = c.Process.Pid
		v.ChildStart, _ = processStart(v.ChildPID)
		e = s.save(v)
		l.Close()
		if e != nil {
			syscall.Kill(-c.Process.Pid, syscall.SIGKILL)
			c.Wait()
			return e
		}
		code = waitProcess(c, 540*time.Second)
	}
	log.Close()
	l, e := s.lock()
	if e != nil {
		return e
	}
	defer l.Close()
	v, e = s.read(id)
	if e != nil {
		return e
	}
	if v.Phase != "running" {
		return fail()
	}
	v.Phase = "recovering"
	if code == 0 {
		v.Phase = "waiting"
	}
	v.Exit = code
	stamp(&v)
	return s.save(v)
}
func (s *supervisor) finish(id string) error {
	l, e := s.lock()
	if e != nil {
		return e
	}
	defer l.Close()
	v, e := s.read(id)
	if e != nil {
		return e
	}
	if v.Phase != "complete" {
		if v.Phase != "waiting" || v.Exit != 0 {
			return fail()
		}
		v.Phase = "complete"
		if e = s.save(v); e != nil {
			return e
		}
	}
	fmt.Println("WDTT_OPERATION_COMPLETE=" + id)
	return nil
}

func actionUnitOwned(description, loadState, id string) (bool, error) {
	// --collect removes a finished transient unit. systemctl then reports its
	// default description (the unit name), rather than an empty description.
	if loadState == "not-found" {
		return false, nil
	}
	if loadState != "loaded" || description != marker+" "+id {
		return false, fail()
	}
	return true, nil
}

func (s *supervisor) recover(id string) error {
	job, e := s.job(id)
	if e != nil {
		return e
	}
	r, e := lockFile(filepath.Join(job, "recovery.lock"))
	if e != nil {
		return e
	}
	defer r.Close()
	l, e := s.lock()
	if e != nil {
		return e
	}
	v, e := s.read(id)
	if e != nil {
		l.Close()
		return e
	}
	if terminal(v.Phase) {
		l.Close()
		return nil
	}
	v.Phase = "recovering"
	e = s.save(v)
	l.Close()
	if e != nil {
		return e
	}
	if s.testRoot != "" {
		for _, p := range []struct {
			pid   int
			start string
		}{{v.ChildPID, v.ChildStart}, {v.WorkerPID, v.WorkerStart}} {
			if p.pid > 0 && p.pid != os.Getpid() {
				if start, e := processStart(p.pid); e == nil && start == p.start {
					syscall.Kill(-p.pid, syscall.SIGKILL)
				}
			}
		}
	} else {
		name := fmt.Sprintf("wdtt-update-work-%s-%d", id, v.Sequence)
		description, _ := output(15*time.Second, "systemctl", "show", "-p", "Description", "--value", name)
		loadState, _ := output(15*time.Second, "systemctl", "show", "-p", "LoadState", "--value", name)
		owned, err := actionUnitOwned(description, loadState, id)
		if err != nil {
			return err
		}
		if owned {
			if e = run(40*time.Second, "systemctl", "stop", name); e != nil {
				return e
			}
		}
	}
	callback := filepath.Join(job, "recovery.sh")
	b, e := source(callback)
	if e != nil || digest(b) != v.RecoveryHash {
		return fail()
	}
	p := filepath.Join(job, "recovery-output")
	if _, e := os.Lstat(p); e == nil {
		if e = safe(p, 0600, false); e != nil {
			return e
		}
	} else if !os.IsNotExist(e) {
		return e
	}
	log, e := os.OpenFile(p, os.O_WRONLY|os.O_CREATE|os.O_TRUNC, 0600)
	if e != nil {
		return e
	}
	c := exec.Command("/bin/bash", callback)
	c.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	c.Stdout = log
	c.Stderr = log
	code := 125
	if e = c.Start(); e == nil {
		code = waitProcess(c, 600*time.Second)
	}
	log.Close()
	l, e = s.lock()
	if e != nil {
		return e
	}
	defer l.Close()
	v, e = s.read(id)
	if e != nil {
		return e
	}
	v.Phase = "recovery_failed"
	if code == 0 {
		v.Phase = "recovered"
	}
	v.RecoveryExit = code
	if e = s.save(v); e != nil {
		return e
	}
	if code != 0 {
		return fail()
	}
	return nil
}
func (s *supervisor) guard(id string) error {
	l, e := s.lock()
	if e != nil {
		return e
	}
	v, e := s.read(id)
	if e != nil {
		l.Close()
		return e
	}
	v.GuardReady = true
	e = s.save(v)
	l.Close()
	if e != nil {
		return e
	}
	delay := 2 * time.Second
	if s.testRoot != "" {
		delay = 50 * time.Millisecond
	}
	for {
		v, e = s.read(id)
		if e != nil {
			return e
		}
		if terminal(v.Phase) || v.Phase == "recovery_failed" {
			return nil
		}
		expired := mono()-v.CreatedMono > 1800 || v.Heartbeat <= 0
		lease := 610.
		if v.Phase == "armed" || v.Phase == "waiting" {
			lease = 120
		}
		expired = expired || mono()-v.Lease > lease
		if v.Phase == "running" && v.WorkerPID > 0 {
			start, e := processStart(v.WorkerPID)
			expired = expired || e != nil || start != v.WorkerStart
		}
		if expired || v.Phase == "recovering" || v.Boot != s.boot() {
			return s.recover(id)
		}
		time.Sleep(delay)
	}
}
func (s *supervisor) recoverBoot() error {
	l, e := s.lock()
	if e != nil {
		return e
	}
	p := filepath.Join(s.root, "active")
	if _, e = os.Lstat(p); os.IsNotExist(e) {
		l.Close()
		return nil
	}
	if e = safe(p, 0600, false); e != nil {
		l.Close()
		return e
	}
	b, e := os.ReadFile(p)
	l.Close()
	if e != nil {
		return e
	}
	return s.recover(string(b))
}
func mainErr(args []string) error {
	syscall.Umask(0077)
	if len(args) > 0 && args[0] == "util" {
		return utility(args[1:])
	}
	s := &supervisor{root: base}
	var e error
	s.self, e = os.Executable()
	if e != nil {
		return e
	}
	if len(args) > 1 && args[0] == "--test-root" {
		p := args[1]
		real, e := filepath.EvalSymlinks(p)
		if e != nil || real != p || !strings.HasPrefix(p, "/tmp/") || p == "/tmp/" {
			return fail()
		}
		s.testRoot = p
		s.root = filepath.Join(p, base)
		args = args[2:]
	} else if os.Geteuid() != 0 {
		return fail()
	}
	if len(args) == 0 {
		return fail()
	}
	switch args[0] {
	case "arm":
		if len(args) == 3 {
			return s.arm(args[1], args[2])
		}
	case "step":
		if len(args) == 3 {
			return s.submit(args[1], args[2])
		}
	case "work":
		if len(args) == 3 {
			n, e := strconv.Atoi(args[2])
			if e != nil || n < 1 {
				return fail()
			}
			return s.work(args[1], n)
		}
	case "guard":
		if len(args) == 2 {
			return s.guard(args[1])
		}
	case "finish":
		if len(args) == 2 {
			return s.finish(args[1])
		}
	case "recover":
		if len(args) == 2 {
			return s.recover(args[1])
		}
	case "status":
		if len(args) == 2 {
			v, e := s.read(args[1])
			if e == nil {
				fmt.Println("WDTT_OPERATION_STATUS=" + v.Phase)
			}
			return e
		}
	case "boot":
		if len(args) == 1 {
			return s.recoverBoot()
		}
	}
	return fail()
}
func main() {
	if e := mainErr(os.Args[1:]); e != nil {
		fmt.Fprintln(os.Stderr, "error: protected server operation incomplete; inspect its state")
		os.Exit(1)
	}
}
