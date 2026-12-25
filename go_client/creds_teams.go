package main

// VK Teams is an independent guest credential provider. No personal VK
// session, invitation hash, cookie or private backend is used by this path.
import (
	"bytes"
	"context"
	"crypto/aes"
	"crypto/cipher"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"github.com/google/uuid"
)

const teamsAPI = "https://u.myteam.vmailru.net/api/v149/"
const teamsCallsAPI = "https://calls.okcdn.ru/fb.do"
const teamsApplicationKey = "CIAPPDKGDIHBABABA"

type teamsFailure struct{ Stage, Code string }

func (e *teamsFailure) Error() string { return "TEAMS_" + e.Code + " (" + e.Stage + ")" }

type teamsDeferredFailure struct {
	err  error
	wait time.Duration
}

func (e *teamsDeferredFailure) Error() string { return e.err.Error() }
func (e *teamsDeferredFailure) Unwrap() error { return e.err }

// Only acknowledged temporary refusals may replay creation. A timeout or
// malformed response to guest/call creation has an unknown outcome.
func teamsCanRetry(err error) bool {
	var f *teamsFailure
	if !errors.As(err, &f) {
		return false
	}
	if f.Code == "LIMIT" || f.Code == "HTTP_429" {
		return true
	}
	if (f.Stage == "call" || f.Stage == "login") && (f.Code == "API_2" || f.Code == "API_8" || f.Code == "API_11") {
		return true
	}
	if f.Stage == "guest" || f.Stage == "call" || f.Stage == "turn" {
		return false
	}
	if f.Stage == "session" && (f.Code == "API_408" || f.Code == "API_430" || f.Code == "API_607") {
		return true
	}
	return f.Code == "NETWORK" || f.Code == "RESPONSE" || f.Code == "HTTP_408" || strings.HasPrefix(f.Code, "HTTP_5")
}

func teamsRetryDelay(err error) time.Duration {
	var deferred *teamsDeferredFailure
	if errors.As(err, &deferred) && deferred.wait > 0 {
		return deferred.wait
	}
	return 30 * time.Second
}

func teamsRetryAfter(value string, now time.Time) time.Duration {
	if seconds, err := strconv.ParseInt(value, 10, 32); err == nil && seconds > 0 {
		return time.Duration(seconds) * time.Second
	}
	if at, err := http.ParseTime(value); err == nil && at.After(now) {
		return at.Sub(now)
	}
	return time.Minute
}

// The store is encrypted with a per-profile key supplied over stdin by the
// host. A file lock also serializes independent tunnel/diagnostic processes.
type teamsProvider struct {
	path              string
	key               []byte
	run               string
	allowPendingRetry bool
	post              func(context.Context, string, string, []byte, string) (map[string]json.RawMessage, time.Time, error)
	now               func() time.Time
}
type teamsGuest struct {
	Device       string          `json:"device"`
	Token        string          `json:"token,omitempty"`
	SN           string          `json:"sn,omitempty"`
	AIM          string          `json:"aim,omitempty"`
	CallToken    string          `json:"call_token,omitempty"`
	Session      string          `json:"session,omitempty"`
	Conversation string          `json:"conversation,omitempty"`
	Pending      string          `json:"pending,omitempty"`
	Run          string          `json:"run,omitempty"`
	At           time.Time       `json:"at"`
	Credentials  TurnCredentials `json:"credentials"`
}
type teamsDisk struct {
	Version    int                 `json:"version"`
	Groups     map[int]*teamsGuest `json:"groups"`
	Attempts   []time.Time         `json:"attempts"`
	PauseUntil time.Time           `json:"pause_until"`
	PauseCode  string              `json:"pause_code,omitempty"`
	PauseStage string              `json:"pause_stage,omitempty"`
}

var activeTeams *teamsProvider

func newTeamsProvider(path, encodedKey string, allowPendingRetry bool) (*teamsProvider, error) {
	key, err := base64.RawURLEncoding.DecodeString(encodedKey)
	if err != nil || len(key) != 32 || !filepath.IsAbs(path) {
		return nil, &teamsFailure{"storage", "STORAGE"}
	}
	p := &teamsProvider{path: path, key: key, run: uuid.NewString(), allowPendingRetry: allowPendingRetry, now: time.Now}
	dial := func(ctx context.Context, network, address string) (net.Conn, error) {
		return dialTransport(ctx, net.Dialer{Timeout: 12 * time.Second, KeepAlive: 30 * time.Second}, network, address)
	}
	transport := &http.Transport{Proxy: nil, DialContext: dial, TLSHandshakeTimeout: 12 * time.Second, ResponseHeaderTimeout: 20 * time.Second}
	client := &http.Client{Transport: transport, Timeout: 30 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	p.post = func(ctx context.Context, target, contentType string, body []byte, aim string) (map[string]json.RawMessage, time.Time, error) {
		// Fixed HTTPS destinations only. Never follow API redirects with tokens.
		if target != teamsCallsAPI && !strings.HasPrefix(target, teamsAPI) {
			return nil, time.Time{}, &teamsFailure{"request", "RESPONSE"}
		}
		req, err := http.NewRequestWithContext(ctx, http.MethodPost, target, bytes.NewReader(body))
		if err != nil {
			return nil, time.Time{}, &teamsFailure{"request", "RESPONSE"}
		}
		req.Header.Set("Content-Type", contentType)
		req.Header.Set("Origin", "https://myteam.mail.ru")
		req.Header.Set("Referer", "https://myteam.mail.ru/")
		req.Header.Set("User-Agent", "Mozilla/5.0 (Linux; Android 13) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36")
		if aim != "" {
			req.Header.Set("X-Teams-Aimsid", aim)
		}
		resp, err := client.Do(req)
		if err != nil {
			if ctx.Err() != nil {
				return nil, time.Time{}, ctx.Err()
			}
			return nil, time.Time{}, &teamsFailure{"network", "NETWORK"}
		}
		defer resp.Body.Close()
		date, _ := http.ParseTime(resp.Header.Get("Date"))
		if resp.StatusCode == 429 {
			reference := date
			if reference.IsZero() {
				reference = p.now()
			}
			return nil, date, &teamsDeferredFailure{&teamsFailure{"request", "LIMIT"}, teamsRetryAfter(resp.Header.Get("Retry-After"), reference)}
		}
		if resp.StatusCode < 200 || resp.StatusCode >= 300 {
			return nil, date, &teamsFailure{"request", "HTTP_" + strconv.Itoa(resp.StatusCode)}
		}
		raw, err := io.ReadAll(io.LimitReader(resp.Body, 1024*1024+1))
		if err != nil || len(raw) > 1024*1024 {
			return nil, date, &teamsFailure{"response", "RESPONSE"}
		}
		var result map[string]json.RawMessage
		if json.Unmarshal(raw, &result) != nil || result == nil {
			return nil, date, &teamsFailure{"response", "RESPONSE"}
		}
		if err := teamsResponseError(result); err != nil {
			return nil, date, err
		}
		return result, date, nil
	}
	return p, nil
}

func teamsResponseError(result map[string]json.RawMessage) error {
	if code := teamsNumber(result, "error_code"); code != 0 {
		failure := &teamsFailure{"calls", "API_" + strconv.Itoa(code)}
		if wait := teamsNumber(result, "wait_millis"); wait > 0 && int64(wait) <= int64((1<<63-1)/time.Millisecond) {
			return &teamsDeferredFailure{failure, time.Duration(wait) * time.Millisecond}
		}
		return failure
	}
	response := teamsObject(result, "response")
	// RAPI and WIM use different envelopes and success codes. In particular,
	// RAPI auth/guest returns status.code=20000 on success, not an API error.
	for _, status := range []struct{ code, success int }{
		{teamsNumber(teamsObject(result, "status"), "code"), 20000},
		{teamsNumber(response, "statusCode"), 200},
		{teamsNumber(teamsObject(response, "status"), "code"), 200},
	} {
		if status.code != 0 && status.code != status.success {
			return &teamsFailure{"request", "API_" + strconv.Itoa(status.code)}
		}
	}
	return nil
}

func teamsStageError(stage string, err error) error {
	var failure *teamsFailure
	if errors.As(err, &failure) {
		mapped := &teamsFailure{stage, failure.Code}
		var deferred *teamsDeferredFailure
		if errors.As(err, &deferred) {
			return &teamsDeferredFailure{mapped, deferred.wait}
		}
		return mapped
	}
	return err
}

func teamsObject(value map[string]json.RawMessage, key string) map[string]json.RawMessage {
	var result map[string]json.RawMessage
	_ = json.Unmarshal(value[key], &result)
	return result
}
func teamsString(value map[string]json.RawMessage, key string) string {
	var s string
	_ = json.Unmarshal(value[key], &s)
	return s
}
func teamsNumber(value map[string]json.RawMessage, key string) int {
	var n int
	_ = json.Unmarshal(value[key], &n)
	return n
}

func (p *teamsProvider) read() (teamsDisk, error) {
	d := teamsDisk{Version: 1, Groups: make(map[int]*teamsGuest)}
	info, err := os.Lstat(p.path)
	if os.IsNotExist(err) {
		return d, nil
	}
	if err != nil || !info.Mode().IsRegular() || info.Size() > 256*1024 {
		return d, &teamsFailure{"storage", "STORAGE"}
	}
	data, err := os.ReadFile(p.path)
	if err != nil {
		return d, &teamsFailure{"storage", "STORAGE"}
	}
	block, _ := aes.NewCipher(p.key)
	gcm, _ := cipher.NewGCM(block)
	if len(data) < gcm.NonceSize() {
		return d, &teamsFailure{"storage", "STORAGE"}
	}
	raw, err := gcm.Open(nil, data[:gcm.NonceSize()], data[gcm.NonceSize():], []byte("wdtt-teams-v1"))
	if err != nil || json.Unmarshal(raw, &d) != nil || d.Version != 1 || d.Groups == nil || len(d.Groups) > 16 || len(d.Attempts) > 40 {
		return teamsDisk{}, &teamsFailure{"storage", "STORAGE"}
	}
	return d, nil
}
func (p *teamsProvider) save(d teamsDisk) error {
	raw, err := json.Marshal(d)
	if err != nil {
		return &teamsFailure{"storage", "STORAGE"}
	}
	block, _ := aes.NewCipher(p.key)
	gcm, _ := cipher.NewGCM(block)
	nonce := make([]byte, gcm.NonceSize())
	if _, err = rand.Read(nonce); err != nil {
		return &teamsFailure{"storage", "STORAGE"}
	}
	data := gcm.Seal(nonce, nonce, raw, []byte("wdtt-teams-v1"))
	f, err := os.CreateTemp(filepath.Dir(p.path), ".teams-*")
	if err != nil {
		return &teamsFailure{"storage", "STORAGE"}
	}
	defer os.Remove(f.Name())
	if _, err = f.Write(data); err == nil {
		err = f.Sync()
	}
	closeErr := f.Close()
	if err == nil {
		err = closeErr
	}
	if err == nil {
		err = os.Rename(f.Name(), p.path)
	}
	if err != nil {
		return &teamsFailure{"storage", "STORAGE"}
	}
	if err = syncTeamsDirectory(filepath.Dir(p.path)); err != nil {
		return &teamsFailure{"storage", "STORAGE"}
	}
	return nil
}

// Reserve before dispatch, including on an uncertain response. These are local
// circuit breakers, not a claim about a provider-approved service quota.
func (p *teamsProvider) reserve(ctx context.Context, d *teamsDisk, g *teamsGuest, stage string) error {
	now := p.now()
	recent := make([]time.Time, 0, len(d.Attempts))
	for _, at := range d.Attempts {
		if now.Sub(at) < 10*time.Minute {
			recent = append(recent, at)
		}
	}
	d.Attempts = recent
	if now.Before(d.PauseUntil) || len(recent) >= 40 {
		return &teamsFailure{stage, "LIMIT"}
	}
	if len(recent) > 0 {
		wait := 2*time.Second - now.Sub(recent[len(recent)-1])
		if wait > 0 {
			timer := time.NewTimer(wait)
			defer timer.Stop()
			select {
			case <-ctx.Done():
				return ctx.Err()
			case <-timer.C:
			}
		}
	}
	g.Pending = stage
	g.Run = p.run
	g.At = p.now()
	d.Attempts = append(d.Attempts, g.At)
	return p.save(*d)
}

func (p *teamsProvider) fetch(ctx context.Context, group int) (fetchedTurnCredentials, error) {
	if group < 0 || group > 15 {
		return fetchedTurnCredentials{}, &teamsFailure{"group", "RESPONSE"}
	}
	if err := ctx.Err(); err != nil {
		return fetchedTurnCredentials{}, err
	}
	unlock, err := lockTeamsFile(ctx, p.path+".lock")
	if err != nil {
		if ctx.Err() != nil {
			return fetchedTurnCredentials{}, ctx.Err()
		}
		return fetchedTurnCredentials{}, &teamsFailure{"storage", "STORAGE"}
	}
	defer unlock()
	d, err := p.read()
	if err != nil {
		return fetchedTurnCredentials{}, err
	}
	now := p.now()
	g := d.Groups[group]
	if g != nil && g.Credentials.Username != "" && now.Add(time.Minute).Before(g.Credentials.ExpiresAt) {
		log.Printf("[ВК Teams] Группа %d: сохранённый гостевой доступ", group)
		c := g.Credentials
		return fetchedTurnCredentials{Username: c.Username, Password: c.Password, ServerAddrs: cloneStringSlice(c.ServerAddrs), Lifetime: c.ExpiresAt.Sub(now), Provider: "vk-teams"}, nil
	}
	if now.Before(d.PauseUntil) {
		stage, code := d.PauseStage, d.PauseCode
		if stage == "" || code == "" {
			stage, code = "request", "LIMIT"
		}
		return fetchedTurnCredentials{}, &teamsDeferredFailure{&teamsFailure{stage, code}, d.PauseUntil.Sub(now)}
	}
	if g != nil && g.Pending != "" {
		if !p.allowPendingRetry || g.Run == p.run || now.Sub(g.At) < time.Minute {
			return fetchedTurnCredentials{}, &teamsFailure{g.Pending, "RETRY_REQUIRED"}
		}
		// A fresh explicit Connect operation may start one new attempt after a
		// pause. Automatic service recovery never acknowledges uncertain writes.
		g = nil
	}
	if g == nil || g.Credentials.Username != "" {
		g = &teamsGuest{Device: uuid.NewString(), Conversation: uuid.NewString()}
		d.Groups[group] = g
	}
	err = p.advance(ctx, &d, g)
	var sessionFailure *teamsFailure
	if errors.As(err, &sessionFailure) && sessionFailure.Stage == "call" && sessionFailure.Code == "API_102" {
		// OK documents 102 as an expired session key. The call was rejected,
		// so renew that key once using the existing guest, not a new identity.
		g.Session, g.Pending = "", ""
		if saveErr := p.save(d); saveErr != nil {
			return fetchedTurnCredentials{}, saveErr
		}
		log.Print("[ВК Teams] Сессия сервиса звонков истекла; однократно обновляем её с сохранённым гостевым доступом")
		err = p.advance(ctx, &d, g)
	}
	if err != nil {
		var failure *teamsFailure
		if errors.As(err, &failure) && teamsCanRetry(err) {
			// Pending is cleared only for an acknowledged temporary refusal;
			// ambiguous creation responses are never classified as retryable.
			g.Pending = ""
			wait := teamsRetryDelay(err)
			if wait < 30*time.Second {
				wait = 30 * time.Second
			}
			if failure.Code == "LIMIT" && len(d.Attempts) >= 40 {
				if remaining := d.Attempts[0].Add(10 * time.Minute).Sub(p.now()); remaining > wait {
					wait = remaining
				}
			}
			d.PauseUntil = p.now().Add(wait)
			d.PauseStage, d.PauseCode = failure.Stage, failure.Code
			if saveErr := p.save(d); saveErr != nil {
				return fetchedTurnCredentials{}, saveErr
			}
			err = &teamsDeferredFailure{failure, wait}
		}
		return fetchedTurnCredentials{}, err
	}
	c := g.Credentials
	return fetchedTurnCredentials{Username: c.Username, Password: c.Password, ServerAddrs: cloneStringSlice(c.ServerAddrs), Lifetime: c.ExpiresAt.Sub(p.now()), Provider: "vk-teams"}, nil
}

// Revoke only the exact cached generation rejected by TURN. Healthy sessions
// hold their own credentials and are not closed by this store update.
func (p *teamsProvider) rejectCredentials(ctx context.Context, group int, user, pass string) error {
	unlock, err := lockTeamsFile(ctx, p.path+".lock")
	if err != nil {
		return err
	}
	defer unlock()
	d, err := p.read()
	if err != nil {
		return err
	}
	g := d.Groups[group]
	if g == nil || g.Credentials.Username != user || g.Credentials.Password != pass {
		return nil
	}
	// Avoid minting one guest per failing worker if freshly issued TURN access
	// is rejected repeatedly. A later retry can recover without a manual reset.
	if remaining := g.At.Add(time.Minute).Sub(p.now()); remaining > 0 {
		return &teamsDeferredFailure{&teamsFailure{"turn", "LIMIT"}, remaining}
	}
	g.Credentials.ExpiresAt = p.now()
	return p.save(d)
}

func teamsTURNRequiresRenewal(err error) bool {
	if err == nil {
		return false
	}
	message := strings.ToLower(err.Error())
	return strings.Contains(message, "unauthorized") || strings.Contains(message, "error 401") ||
		strings.Contains(message, "invalid credential") || strings.Contains(message, "turn allocate auth")
}

// Each retry checks the offline/sleep policy in fetch. An injectable wait lets
// tests exercise recovery and cancellation without wall-clock sleeps.
func retryTeamsCredentials(ctx context.Context, fetch func() credentialFetchResult, wait func(context.Context, time.Duration) error) credentialFetchResult {
	for {
		result := fetch()
		if !teamsCanRetry(result.err) {
			return result
		}
		if err := wait(ctx, teamsRetryDelay(result.err)); err != nil {
			return credentialFetchResult{err: err}
		}
	}
}

func waitTeamsRetry(ctx context.Context, delay time.Duration) error {
	timer := time.NewTimer(delay)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		return ctx.Err()
	case <-timer.C:
		return nil
	}
}

func reportTeamsFailure(err error, group int) {
	var failure *teamsFailure
	if !errors.As(err, &failure) {
		return
	}
	prefix := "TEAMS_ERROR"
	if teamsCanRetry(err) {
		prefix = "TEAMS_RETRY"
	}
	fmt.Printf("%s|%s|%s|%d\n", prefix, failure.Code, failure.Stage, group)
}

func (p *teamsProvider) advance(ctx context.Context, d *teamsDisk, g *teamsGuest) error {
	jsonPost := func(stage, path string, value any, aim string) (map[string]json.RawMessage, error) {
		raw, _ := json.Marshal(value)
		r, _, err := p.post(ctx, teamsAPI+path, "application/json", raw, aim)
		return r, teamsStageError(stage, err)
	}
	formPost := func(stage, target string, value url.Values) (map[string]json.RawMessage, time.Time, error) {
		r, date, err := p.post(ctx, target, "application/x-www-form-urlencoded", []byte(value.Encode()), "")
		return r, date, teamsStageError(stage, err)
	}
	requestID := func() string { return uuid.NewString() }
	if g.Token == "" {
		if err := p.reserve(ctx, d, g, "guest"); err != nil {
			return err
		}
		log.Print("[ВК Teams] Получение гостевого доступа")
		r, err := jsonPost("guest", "rapi/auth/guest", map[string]any{"reqId": requestID(), "params": map[string]any{"name": "Guest", "scopes": []string{"calls/probe"}}}, "")
		if err != nil {
			return err
		}
		r = teamsObject(r, "results")
		g.Token = teamsString(r, "token")
		g.SN = teamsString(r, "sn")
		if g.Token == "" || g.SN == "" {
			return &teamsFailure{"guest", "RESPONSE"}
		}
		g.Pending = ""
		if err = p.save(*d); err != nil {
			return err
		}
	}
	if g.AIM == "" {
		r, _, err := formPost("session", teamsAPI+"wim/aim/startSession", url.Values{"ts": {strconv.FormatInt(p.now().Unix(), 10)}, "a": {g.Token}, "userSn": {g.SN}, "k": {"ic1zmlWFTdkiTnkL"}, "view": {"online"}, "clientName": {"webVKTeams"}, "language": {"en-US"}, "deviceId": {g.Device}, "sessionTimeout": {"2592000"}, "assertCaps": {"094613584C7F11D18222444553540000,0946135C4C7F11D18222444553540000"}, "events": {"myInfo,presence,webrtcMsg"}})
		if err != nil {
			return err
		}
		r = teamsObject(teamsObject(r, "response"), "data")
		g.AIM = teamsString(r, "aimsid")
		if g.AIM == "" {
			return &teamsFailure{"session", "RESPONSE"}
		}
		if err = p.save(*d); err != nil {
			return err
		}
	}
	if g.CallToken == "" {
		r, err := jsonPost("token", "rapi/okcalls/getAuthToken", map[string]any{"reqId": requestID(), "aimsid": g.AIM}, g.AIM)
		if err != nil {
			return err
		}
		g.CallToken = teamsString(teamsObject(r, "results"), "token")
		if g.CallToken == "" {
			return &teamsFailure{"token", "RESPONSE"}
		}
		if err = p.save(*d); err != nil {
			return err
		}
	}
	if g.Session == "" {
		data, _ := json.Marshal(map[string]any{"version": 3, "device_id": g.Device, "client_version": "1.1", "client_type": "SDK_JS", "auth_token": g.CallToken})
		r, _, err := formPost("login", teamsCallsAPI, url.Values{"method": {"auth.anonymLogin"}, "application_key": {teamsApplicationKey}, "format": {"JSON"}, "session_data": {string(data)}})
		if err != nil {
			return err
		}
		g.Session = teamsString(r, "session_key")
		if g.Session == "" {
			return &teamsFailure{"login", "RESPONSE"}
		}
		if err = p.save(*d); err != nil {
			return err
		}
	}
	if err := p.reserve(ctx, d, g, "call"); err != nil {
		return err
	}
	r, date, err := formPost("call", teamsCallsAPI, url.Values{"method": {"vchat.startConversation"}, "application_key": {teamsApplicationKey}, "format": {"JSON"}, "session_key": {g.Session}, "anonymToken": {g.CallToken}, "conversationId": {g.Conversation}, "isVideo": {"false"}, "protocolVersion": {"6"}, "createJoinLink": {"true"}})
	if err != nil {
		return err
	}
	c, err := parseTeamsTURN(r, date, p.now())
	if err != nil {
		return err
	}
	g.Credentials = c
	g.Pending = ""
	if err = p.save(*d); err != nil {
		return err
	}
	log.Print("[ВК Teams] Гостевой доступ получен и сохранён. Личный аккаунт не используется.")
	return nil
}

func parseTeamsTURN(r map[string]json.RawMessage, serverDate, now time.Time) (TurnCredentials, error) {
	t := teamsObject(r, "turn_server")
	user := teamsString(t, "username")
	password := teamsString(t, "credential")
	var addresses []string
	_ = json.Unmarshal(t["urls"], &addresses)
	seconds, err := strconv.ParseInt(strings.SplitN(user, ":", 2)[0], 10, 64)
	if serverDate.IsZero() {
		serverDate = now
	}
	lifetime := time.Unix(seconds, 0).Sub(serverDate)
	if err != nil || lifetime <= 2*time.Minute || lifetime > 24*time.Hour {
		return TurnCredentials{}, &teamsFailure{"turn", "RESPONSE"}
	}
	validated, err := validateAuthorizedVKTurn(authorizedVKReply{Username: user, Password: password, Addresses: addresses, Until: now.Add(lifetime).UnixMilli()}, now)
	if err != nil {
		return TurnCredentials{}, &teamsFailure{"turn", "RESPONSE"}
	}
	return TurnCredentials{Username: validated.Username, Password: validated.Password, ServerAddrs: validated.ServerAddrs, ExpiresAt: now.Add(lifetime - time.Minute)}, nil
}
