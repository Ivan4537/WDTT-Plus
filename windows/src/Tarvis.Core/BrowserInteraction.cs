using System.Security.Cryptography;
using System.Text;

namespace Tarvis.Core;

// Ordinary local browser assistance; no authentication fields or provider API calls.
public static class BrowserInteraction
{
    public static bool TrustedPage(string value) => value.Length <= 16384 && !value.Any(char.IsControl) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host == "wdttplus.ru" || ProviderHost(uri.Host));
    public static bool ProviderHost(string host) => host is "vk.ru" or "vk.com" ||
        host.EndsWith(".vk.ru", StringComparison.Ordinal) || host.EndsWith(".vk.com", StringComparison.Ordinal);
    public static string SessionScope(Guid device, int slot, string binding, string owner = "")
    {
        if (device == Guid.Empty || slot is < 0 or > 2 || binding.Length > 256 || binding.Any(char.IsControl) ||
            owner.Length > 0 && (!Guid.TryParseExact(owner, "D", out var id) || id == Guid.Empty)) throw new ArgumentException();
        string identity = $"{device:D}|{slot}|{binding}" + (owner.Length > 0 ? "|" + owner : "");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }
    public const string CheckboxScript = """
        (() => {
          if (location.protocol !== 'https:' || !/^(?:(?:m|api|id|login|oauth)\.)?vk\.(ru|com)$/.test(location.hostname) || location.port || window.__wdttCheckbox) return;
          window.__wdttCheckbox = true;
          let stopped = false, clicks = 0;
          const attempted = new WeakSet();
          const complex = '[class*="SliderCaptcha"], [class*="Kaleidoscope"], [class*="SwipeButton"], [class*="PuzzleCaptcha"]';
          function visible(node) {
            if (!node || !node.isConnected || node.getClientRects().length === 0) return false;
            const r = node.getBoundingClientRect(); if (r.width <= 4 || r.height <= 4) return false;
            for (let p = node; p; p = p.parentElement) {
              const s = getComputedStyle(p);
              if (s.display === 'none' || ['hidden','collapse'].includes(s.visibility) || Number(s.opacity) === 0 || s.contentVisibility === 'hidden') return false;
            }
            return true;
          }
          function scan() {
            if (stopped || clicks >= 1 || document.visibilityState === 'hidden') return;
            try {
              if (Array.from(document.querySelectorAll(complex)).some(visible)) { stopped = true; return; }
              const input = document.getElementById('not-robot-captcha-checkbox');
              if (!input || input.type !== 'checkbox' || input.checked || input.disabled || input.getAttribute('aria-checked') === 'true' || attempted.has(input)) return;
              const labels = Array.from(input.labels || []);
              const parent = input.closest('label'); if (parent && parent.control === input && !labels.includes(parent)) labels.push(parent);
              const label = labels.find(visible);
              const target = label ? Array.from(label.querySelectorAll('[class*="Checkbox__iconBlock"]')).find(visible) || label : visible(input) ? input : null;
              if (!target) return;
              const root = input.closest('[class*="Captcha"], [class*="captcha"], [id*="captcha"]');
              if (root && Array.from(root.querySelectorAll('[role="alert"]:not(:empty), [class*="CaptchaError"]:not(:empty), [data-testid="captcha-error"]:not(:empty)')).some(n => visible(n) && !n.contains(input))) { stopped = true; return; }
              attempted.add(input); clicks++;
              setTimeout(() => {
                if (stopped || document.visibilityState === 'hidden' || !visible(target) || document.getElementById('not-robot-captcha-checkbox') !== input || input.checked || input.disabled || label && label.control !== input) return;
                if (Array.from(document.querySelectorAll(complex)).some(visible)) return;
                target.click();
              }, 350);
            } catch (_) { stopped = true; }
          }
          for (const event of ['pointerdown','touchstart','keydown']) document.addEventListener(event, e => { if (e.isTrusted) stopped = true; }, true);
          const timer = setInterval(scan, 500);
          window.addEventListener('pagehide', () => { stopped = true; clearInterval(timer); }, {once:true});
          scan();
        })();
        """;
}
