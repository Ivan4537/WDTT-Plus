package main

import (
	"context"
	"errors"
	"fmt"
	neturl "net/url"
	"strings"
	"sync"
	"time"
)

// The guest contract served by calls.vk.ru on 2026-12-02 (calls_landing.45cc4365.js).
// Login's version is independent of the VK API and media protocol versions.
const vkWebGuestAPIVersion = "5.231"
const vkWebGuestLoginVersion = "5.226"
const vkWebGuestLandingAppID = "51542479"

type vkWebWireProfile struct {
	apiVersion    string
	loginVersion  string
	loginAppID    string
	strictPreview bool
}

var currentVKWebGuestProfile = vkWebWireProfile{
	apiVersion: vkWebGuestAPIVersion, loginVersion: vkWebGuestLoginVersion, loginAppID: vkWebGuestLandingAppID, strictPreview: true,
}

var legacyVKWebProfile = vkWebWireProfile{apiVersion: "5.275", loginVersion: "1"}

// Public application credential distributed in the official web guest client;
// this is not a user's access token or an authenticated account session.
var currentVKWebGuestCredentials = VKCredentials{ClientID: "6287487", ClientSecret: "QbYic1K3lEV5kTGiqlq2"}

type vkWebRequest func(data, endpoint string) (map[string]interface{}, error)
type vkWebCaptchaSolver func(attempt int, challenge *VkCaptchaError) (string, error)

func vkWebAPIEndpoint(method, clientID string, wire vkWebWireProfile) string {
	return "https://api.vk.ru/method/" + method + "?" + (neturl.Values{
		"v": {wire.apiVersion}, "client_id": {clientID},
	}).Encode()
}

// The token may select a regional Calls backend. Do not send guest/session
// credentials to an arbitrary URL, non-TLS endpoint or redirected request.
func vkWebCallsEndpoint(raw interface{}) (string, error) {
	if raw == nil || raw == "" {
		return "https://calls.okcdn.ru/fb.do", nil
	}
	base, ok := raw.(string)
	if !ok {
		return "", errors.New("VK_WEB_PROTOCOL: invalid api_base_url type")
	}
	u, err := neturl.Parse(base)
	if err != nil {
		return "", errors.New("VK_WEB_PROTOCOL: invalid api_base_url")
	}
	host := strings.ToLower(u.Hostname())
	trusted := host == "calls.okcdn.ru" || strings.HasSuffix(host, ".calls.okcdn.ru") ||
		host == "api.mycdn.me" || host == "api.ok.ru"
	if u.Scheme != "https" || !trusted || u.User != nil || u.Opaque != "" ||
		u.RawQuery != "" || u.Fragment != "" || (u.Port() != "" && u.Port() != "443") ||
		(u.Path != "" && u.Path != "/" && u.Path != "/fb.do") {
		return "", errors.New("VK_WEB_PROTOCOL: unsupported api_base_url")
	}
	u.Path, u.RawPath = "/fb.do", ""
	return u.String(), nil
}

func isVKAnonymousDenied(err error) bool {
	return err != nil && strings.Contains(err.Error(), "ANON_BLOCKED")
}

// A rejection applies to the complete anonymous provider chain for this link,
// not to the user's account or to every call. Share it across worker groups so
// 18 streams do not repeat the same failed guest login. A new process starts fresh.
type vkGuestRefusal struct {
	err   error
	until time.Time
}

type vkGuestRefusalCache struct {
	sync.Mutex
	entries map[string]vkGuestRefusal
}

var anonymousVKRefusals = vkGuestRefusalCache{entries: make(map[string]vkGuestRefusal)}

func (c *vkGuestRefusalCache) get(link string, now time.Time) error {
	c.Lock()
	defer c.Unlock()
	entry := c.entries[link]
	if now.Before(entry.until) {
		return entry.err
	}
	delete(c.entries, link)
	return nil
}

func (c *vkGuestRefusalCache) put(link string, err error, now time.Time) {
	if !isVKAnonymousDenied(err) {
		return
	}
	c.Lock()
	defer c.Unlock()
	for key, entry := range c.entries {
		if !now.Before(entry.until) {
			delete(c.entries, key)
		}
	}
	if len(c.entries) >= 256 {
		// Bound memory even when a caller supplies many distinct invalid links.
		for key := range c.entries {
			delete(c.entries, key)
			break
		}
	}
	c.entries[link] = vkGuestRefusal{err: fmt.Errorf("VK guest access rejected (cached for up to 60s): %w", err), until: now.Add(time.Minute)}
}

func vkWebTransportError(domain string, err error) error {
	// url.Error includes the full URL, which may contain a CAPTCHA token.
	var urlErr *neturl.Error
	for errors.As(err, &urlErr) {
		err = urlErr.Err
	}
	if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
		return err
	}
	return fmt.Errorf("VK HTTPS %s: %w", domain, err)
}
