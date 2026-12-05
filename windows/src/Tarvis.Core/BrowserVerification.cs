using System.Text.Json;

namespace Tarvis.Core;

// Presentation only. Never collect page text, URLs, account data or CAPTCHA proofs.
public static class BrowserVerification
{
    public static string? Read(string source, string json, string nonce)
    {
        if (json.Length > 512 || !BrowserInteraction.TrustedPage(source) || !BrowserInteraction.ProviderHost(new Uri(source).Host)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            var root = doc.RootElement;
            if (root.GetProperty("kind").GetString() != "wdtt-verification" || root.GetProperty("nonce").GetString() != nonce) return null;
            int? code = root.GetProperty("code").ValueKind == JsonValueKind.Null ? null : root.GetProperty("code").GetInt32();
            if (code is <= 0 or > 999999) return null;
            return root.GetProperty("status").GetString() switch
            {
                "accepted" when code == null => "ВК подтвердил CAPTCHA. Продолжаем вход.",
                "rejected" => "ВК не принял CAPTCHA" + (code is int value ? " (код " + value + ")" : "") + ". Можно пройти проверку вручную в этом окне. Если ВК просит подождать, повторите позже; автоматического повтора нет.",
                "http" when code is >= 400 and <= 599 => "Запрос проверки ВК завершился ошибкой HTTP " + code + ". Причина может быть в доступности сервера, ограничении запросов или сети. Автоматического повтора нет.",
                "network" when code == null => "Запрос проверки ВК не получил ответ. Проверьте сеть. По этому результату нельзя отличить недоступность ВК от сетевой блокировки.",
                _ => null
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException) { return null; }
    }

    public static string Script(string nonce) => """
        (() => {
          if (location.protocol !== 'https:' || location.port || !/^(?:(?:m|api|id|login|oauth)\.)?vk\.(ru|com)$/.test(location.hostname) || window.__wdttVerification) return;
          window.__wdttVerification = true;
          const nonce = __NONCE__;
          const report = (status, code = null) => {
            if (code !== null && (!Number.isSafeInteger(code) || code <= 0 || code > 999999)) code = null;
            window.chrome.webview.postMessage({kind:'wdtt-verification', nonce, status, code});
          };
          const check = raw => {
            try { const u = new URL(raw, location.href); return u.protocol === 'https:' && !u.port && !u.username && !u.password && /^(id|api)\.vk\.(ru|com)$/.test(u.hostname) && u.pathname.endsWith('/captchaNotRobot.check'); }
            catch (_) { return false; }
          };
          const inspect = json => {
            if (json?.error) report('rejected', Number.isSafeInteger(json.error.error_code) ? json.error.error_code : null);
            else if (typeof json?.response?.success_token === 'string' && json.response.success_token.length > 0) report('accepted');
          };
          const original = window.fetch;
          if (original) window.fetch = function(input) {
            const result = original.apply(this, arguments);
            if (check(typeof input === 'string' || input instanceof URL ? input : input?.url)) {
              result.then(response => {
                if (!response.ok) report('http', response.status);
                else response.clone().json().then(inspect).catch(() => {});
              }, () => report('network')).catch(() => {});
            }
            return result;
          };
          const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send, checks = new WeakMap();
          XMLHttpRequest.prototype.open = function(method, url) { checks.delete(this); if (check(url)) checks.set(this, {}); return open.apply(this, arguments); };
          XMLHttpRequest.prototype.send = function() {
            const request = checks.get(this);
            if (request) {
              this.addEventListener('load', () => {
                try {
                  if (checks.get(this) !== request) return;
                  if (this.status >= 400) report('http', this.status);
                  else inspect(this.responseType === 'json' ? this.response : JSON.parse(this.responseText));
                } catch (_) {}
              }, {once:true});
              for (const event of ['error','timeout']) this.addEventListener(event, () => { if (checks.get(this) === request) report('network'); }, {once:true});
            }
            return send.apply(this, arguments);
          };
        })();
        """.Replace("__NONCE__", JsonSerializer.Serialize(nonce));
}
