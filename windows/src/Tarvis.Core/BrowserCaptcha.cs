using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tarvis.Core;

// Visibility only. The existing bounded checkbox helper owns the optional click.
public sealed record BrowserCaptcha(string Frame, string State)
{
    public bool Active => State != "clear";
    public bool Manual => State is "manual" or "error";
    public static BrowserCaptcha? Read(string source, string json, string nonce)
    {
        if (json.Length > 512 || !BrowserInteraction.TrustedPage(source) || !BrowserInteraction.ProviderHost(new Uri(source).Host)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            var value = doc.RootElement;
            if (value.GetProperty("kind").GetString() != "wdtt-captcha-view" || value.GetProperty("nonce").GetString() != nonce) return null;
            string frame = value.GetProperty("frame").GetString() ?? "", state = value.GetProperty("state").GetString() ?? "";
            return Regex.IsMatch(frame, "\\A[a-f0-9]{32}\\z") && state is "clear" or "checkbox" or "waiting" or "manual" or "error" ? new(frame, state) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    public static string Script(string nonce) => """
        (() => {
          if (location.protocol !== 'https:' || location.port || !/^(?:(?:m|api|id|login|oauth)\.)?vk\.(ru|com)$/.test(location.hostname) || window.__wdttCaptchaView) return;
          window.__wdttCaptchaView = true;
          const nonce = __NONCE__, frame = Array.from(crypto.getRandomValues(new Uint8Array(16)), v => v.toString(16).padStart(2,'0')).join('');
          let last = '', since = 0, empty = 0, stopped = false, interacted = false, seenWidget = false;
          const complex = '[class*="SliderCaptcha"], [class*="Kaleidoscope"], [class*="SwipeButton"], [class*="PuzzleCaptcha"]';
          function visible(node) {
            if (!node || !node.isConnected || !node.getClientRects().length) return false;
            const r = node.getBoundingClientRect(); if (r.width <= 4 || r.height <= 4) return false;
            for (let p = node; p; p = p.parentElement) {
              const s = getComputedStyle(p);
              if (s.display === 'none' || ['hidden','collapse'].includes(s.visibility) || Number(s.opacity) === 0 || s.contentVisibility === 'hidden') return false;
            }
            return true;
          }
          const first = (selector, root = document) => Array.from(root.querySelectorAll(selector)).find(visible);
          function report(state) {
            if (last === state) return; last = state;
            window.chrome.webview.postMessage({kind:'wdtt-captcha-view', nonce, frame, state});
          }
          function scan() {
            if (stopped) return;
            try {
              const input = document.getElementById('not-robot-captcha-checkbox');
              const labels = input && input.type === 'checkbox' ? Array.from(input.labels || []).filter(visible) : [];
              const checkbox = input && input.type === 'checkbox' && (visible(input) || labels.length > 0);
              const puzzle = first(complex), root = first('[class*="Captcha"], [class*="captcha"], [id*="captcha"]');
              const child = first('iframe[src*="captcha"], iframe[src*="not_robot"]');
              const widget = checkbox || puzzle || root || child;
              const found = widget || !seenWidget && /captcha|not_robot/i.test(location.pathname);
              if (!found) {
                if (!empty) empty = Date.now();
                if (since && Date.now() - empty < 1500) return;
                since = 0; interacted = false; report('clear'); return;
              }
              if (widget) seenWidget = true;
              empty = 0; if (!since) since = Date.now();
              const error = root && Array.from(root.querySelectorAll('[role="alert"]:not(:empty), [class*="CaptchaError"]:not(:empty), [data-testid="captcha-error"]:not(:empty)')).some(n => visible(n) && (!input || !n.contains(input)));
              if (error) report('error');
              else if (puzzle || interacted || Date.now() - since >= 8000) report('manual');
              else report(checkbox ? 'checkbox' : 'waiting');
            } catch (_) { report('error'); }
          }
          for (const name of ['pointerdown','touchstart','keydown']) document.addEventListener(name, event => { if (event.isTrusted && since) { interacted = true; scan(); } }, true);
          const timer = setInterval(scan, 500);
          window.addEventListener('pagehide', () => { stopped = true; clearInterval(timer); report('clear'); }, {once:true});
          scan();
        })();
        """.Replace("__NONCE__", JsonSerializer.Serialize(nonce));
}
