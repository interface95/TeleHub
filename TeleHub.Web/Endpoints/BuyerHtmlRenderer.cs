using System.Net;
using System.Text;
using TeleHub.Core.Models;

namespace TeleHub.Web.Endpoints;

public static class BuyerHtmlRenderer
{
    public static string Render(
        AccountEntity? account,
        SystemSettingsEntity sys,
        CodePullResponse? ssrData,
        string? bannerMessage,
        int statusCode)
    {
        var phone = account?.Phone ?? "—";
        var country = account?.CountryCode ?? "TG";
        var twoFa = account?.TwoFactorPassword;
        var twoFaDisplay = string.IsNullOrWhiteSpace(twoFa) ? "未设置 / None" : $"2fa：{WebUtility.HtmlEncode(twoFa)}";
        var twoFaRawAttr = WebUtility.HtmlEncode(twoFa ?? "");
        var prefix = WebUtility.HtmlEncode(sys.LinkPrefix.Trim('/'));
        var guid = WebUtility.HtmlEncode(account?.Guid ?? "");
        var minInterval = Math.Max(1, sys.MinIntervalSeconds);

        var codeText = ssrData?.Code is { Length: > 0 } c ? WebUtility.HtmlEncode(c) : "-----";
        var metaText = ssrData is not null
            ? (ssrData.Status == "ready"
                ? $"官方 777000 · {ssrData.AgeSeconds ?? 0} 秒前收到（仅显示 {sys.MaxCodeAgeSeconds}s 内新码）"
                : $"200 no_code · 暂无 {sys.MaxCodeAgeSeconds}s 内新验证码（请先在 Telegram 点击发送验证码后再点获取）")
            : "首屏 0 代理消耗 · 请先在 Telegram 输入上方号码点发码，再点下方按钮获取";

        var bannerHtml = string.IsNullOrWhiteSpace(bannerMessage)
            ? ""
            : $"<div class=\"state-banner\">{statusCode} · {WebUtility.HtmlEncode(bannerMessage)}</div>";

        var disabledAttr = !string.IsNullOrWhiteSpace(bannerMessage) ? " disabled" : "";
        var copyCodeDisabled = ssrData?.Code is null ? " disabled" : "";
        var copyTwoFaDisabled = string.IsNullOrWhiteSpace(twoFa) ? " disabled" : "";

        var effectiveFileLimit = account?.MaxFileDownloads ?? sys.DefaultMaxFileDownloads;
        var usedDownloads = account?.FileDownloadCount ?? 0;
        var remainingDownloads = effectiveFileLimit is > 0
            ? Math.Max(0, effectiveFileLimit.Value - usedDownloads)
            : (effectiveFileLimit == 0 ? 0 : (int?)null);
        var fileQuotaText = effectiveFileLimit switch
        {
            0 => "已停用",
            > 0 => $"剩余 {remainingDownloads} / {effectiveFileLimit.Value} 次",
            _ => "不限次数",
        };
        var fileBtnDisabled = !string.IsNullOrWhiteSpace(bannerMessage) || account is null || remainingDownloads == 0
            ? " disabled"
            : "";
        var fileNameDisplay = account is not null ? $"{WebUtility.HtmlEncode(account.Phone)}.zip" : "session.zip";

        var sb = new StringBuilder();
        sb.Append("""
            <!doctype html>
            <html lang="zh-CN">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta name="robots" content="noindex, nofollow">
              <meta name="referrer" content="no-referrer">
              <title>Telegram 接码 · TeleHub</title>
              <style>
                :root { color-scheme: light dark; --bg: light-dark(#f5f6f8,#141518); --card: light-dark(#ffffff,#1e2025); --sub: light-dark(#f2f4f7,#262930); --ink: light-dark(#15171c,#f1f3f5); --muted: light-dark(#667085,#98a2b3); --line: light-dark(#e4e7ec,#30343d); --accent: #dd704c; --ok: light-dark(#0f7b55,#63d2a8); --ok-bg: light-dark(#008a6014,#46cd981f); }
                * { box-sizing: border-box; margin: 0 }
                body { min-height: 100dvh; display: grid; place-items: center; padding: 18px; background: var(--bg); color: var(--ink); font: 14px/1.6 -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif }
                .card { width: min(440px, 100%); background: var(--card); border: 1px solid var(--line); border-radius: 18px; padding: 24px 22px; box-shadow: 0 12px 36px #0002 }
                .top { display: flex; justify-content: space-between; align-items: center; gap: 10px; margin-bottom: 18px }
                .brand { font-size: 15px; font-weight: 650 }
                .pill { font-size: 12px; padding: 3px 9px; border-radius: 99px; background: var(--ok-bg); color: var(--ok); font-weight: 550 }
                .state-banner { margin-bottom: 14px; padding: 12px 14px; border-radius: 12px; background: #ed575918; border: 1px solid #ed575942; color: light-dark(#9a2228,#f4a09b); font-size: 13px; line-height: 1.55 }
                .box { background: var(--sub); border: 1px solid var(--line); border-radius: 12px; padding: 14px 16px; margin-bottom: 12px }
                .row { display: flex; justify-content: space-between; align-items: center; gap: 12px }
                .row > div:first-child { min-width: 0; flex: 1 }
                .label { font-size: 12px; color: var(--muted) }
                .val { font: 600 17px/1.3 "SFMono-Regular", Consolas, monospace; margin-top: 3px; word-break: break-all }
                .code-area { text-align: center; padding: 20px 16px }
                .code-num { font: 700 38px/1.15 "SFMono-Regular", Consolas, monospace; letter-spacing: 8px; margin: 8px 0 6px; color: var(--ink) }
                .meta { font-size: 12.5px; color: var(--muted) }
                .recent { display: flex; justify-content: center; flex-wrap: wrap; gap: 6px; margin-top: 10px; font-size: 12px; color: var(--muted) }
                .recent span { padding: 2px 7px; border-radius: 6px; background: var(--card); border: 1px solid var(--line); font-family: "SFMono-Regular", Consolas, monospace }
                button { display: inline-flex; align-items: center; justify-content: center; gap: 6px; white-space: nowrap; flex-shrink: 0; border: 1px solid var(--line); background: var(--card); color: var(--ink); border-radius: 9px; min-height: 34px; padding: 0 13px; font-size: 13px; cursor: pointer; font-weight: 550 }
                button svg { width: 15px; height: 15px; flex: none; fill: none; stroke: currentColor; stroke-width: 1.9; stroke-linecap: round; stroke-linejoin: round }
                button:hover:not(:disabled) { border-color: var(--accent); color: var(--accent) }
                button.primary { width: 100%; height: 44px; border: 0; background: var(--accent); color: #fff; font-size: 14.5px; border-radius: 11px; margin-top: 4px }
                button:disabled { opacity: .55; cursor: not-allowed }
                .file-head { display: flex; justify-content: space-between; align-items: center; gap: 10px; margin-bottom: 10px }
                .file-row { display: flex; align-items: center; gap: 11px; flex-wrap: wrap }
                .file-ico { width: 36px; height: 36px; border-radius: 9px; background: #dd704c22; color: var(--accent); display: grid; place-items: center; flex-shrink: 0 }
                .file-ico svg { width: 18px; height: 18px; fill: none; stroke: currentColor; stroke-width: 1.9; stroke-linecap: round; stroke-linejoin: round }
                .file-info { min-width: 0; flex: 1 }
                .file-info .val { font-size: 14.5px; margin-top: 0 }
                .file-info small { display: block; font-size: 12px; color: var(--muted) }
                @media (max-width: 380px) { .file-row button { width: 100% } }
                .steps { margin-top: 16px; padding-top: 14px; border-top: 1px solid var(--line); font-size: 12.5px; color: var(--muted); line-height: 1.75 }
                .toast { margin-top: 10px; min-height: 20px; text-align: center; font-size: 12.5px; color: var(--ok) }
              </style>
            </head>
            <body>
              <main class="card" data-prefix="
            """).Append(prefix).Append("\" data-guid=\"").Append(guid).Append("\" data-interval=\"").Append(minInterval).Append("\" data-twofa=\"").Append(twoFaRawAttr).Append("""
            ">
                <div class="top">
                  <div class="brand">Telegram 接码 / Code</div>
                  <span class="pill">
            """).Append(WebUtility.HtmlEncode(country)).Append("""
            </span>
                </div>
            """).Append(bannerHtml).Append("""
                <div class="box">
                  <div class="row">
                    <div>
                      <div class="label">Phone / 手机号（纯数字可直接粘贴）</div>
                      <div class="val" id="phone-val">
            """).Append(WebUtility.HtmlEncode(phone)).Append("""
            </div>
                    </div>
                    <button id="copy-phone" type="button">复制</button>
                  </div>
                </div>
                <div class="box">
                  <div class="row">
                    <div>
                      <div class="label">2FA / 二步验证密码</div>
                      <div class="val" id="twofa-val">
            """).Append(twoFaDisplay).Append("""
            </div>
                    </div>
                    <button id="copy-twofa" type="button"
            """).Append(copyTwoFaDisabled).Append("""
            >复制</button>
                  </div>
                </div>
                <div class="box code-area">
                  <div class="label">Login Code / 最新官方登录验证码 (777000)</div>
                  <div class="code-num" id="code-val">
            """).Append(codeText).Append("""
            </div>
                  <div class="meta" id="code-meta">
            """).Append(WebUtility.HtmlEncode(metaText)).Append("""
            </div>
                  <div class="recent" id="recent-box" hidden></div>
                  <div style="margin-top:12px">
                    <button id="copy-code" type="button"
            """).Append(copyCodeDisabled).Append("""
            >Copy Code / 复制验证码</button>
                  </div>
                </div>
                <button id="fetch-btn" class="primary" type="button"
            """).Append(disabledAttr).Append("""
            >Get Code / 获取最新验证码</button>
                <div class="box" style="margin-top:12px">
                  <div class="file-head">
                    <div class="label">Original File / 原始协议包</div>
                    <div class="meta" id="file-quota" data-limit="
            """).Append(effectiveFileLimit?.ToString() ?? "").Append("\" data-used=\"").Append(usedDownloads).Append("""
            ">
            """).Append(WebUtility.HtmlEncode(fileQuotaText)).Append("""
            </div>
                  </div>
                  <div class="file-row">
                    <div class="file-ico" aria-hidden="true">
                      <svg viewBox="0 0 24 24"><path d="M14 3H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V9zM14 3v6h6M8 13h8M8 17h5"/></svg>
                    </div>
                    <div class="file-info">
                      <div class="val" id="file-name-val">
            """).Append(fileNameDisplay).Append("""
            </div>
                      <small>含 .session + .json</small>
                    </div>
                    <button id="download-file-btn" type="button"
            """).Append(fileBtnDisabled).Append("""
            ><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 15v4q0 2 2 2h14q2 0 2-2v-4M12 3v12m-5-5 5 5 5-5"/></svg>下载原始文件</button>
                  </div>
                </div>
                <div class="toast" id="toast" role="status"></div>
                <div class="steps">
                  1. 复制上方纯数字手机号到 Telegram 客户端点击发送验证码。<br>
                  2. 点击「获取最新验证码」（仅展示 5 分钟内收到的官方 777000 新码）。<br>
                  3. 若提示输入两步验证密码，复制上方 2fa 密码即可登录。
                </div>
              </main>
              <script>
                'use strict';
                const card = document.querySelector('main.card');
                const prefix = card.dataset.prefix;
                const guid = card.dataset.guid;
                const minInterval = Math.max(1, Number(card.dataset.interval) || 5);
                const twoFa = card.dataset.twofa || '';
                const phone = document.getElementById('phone-val').textContent.trim();
                let currentCode = document.getElementById('code-val').textContent.trim();
                if (currentCode === '-----') currentCode = '';
                let timer = null;
                const $ = id => document.getElementById(id);
                function tip(msg) {
                  $('toast').textContent = msg;
                  setTimeout(() => { if ($('toast').textContent === msg) $('toast').textContent = ''; }, 2400);
                }
                async function copyVal(text, label) {
                  try { await navigator.clipboard.writeText(text); tip('已复制 ' + label); }
                  catch { tip('请手动复制：' + text); }
                }
                $('copy-phone').onclick = () => copyVal(phone, '手机号 ' + phone);
                $('copy-twofa').onclick = () => twoFa && copyVal(twoFa, '2FA 密码');
                $('copy-code').onclick = () => currentCode && copyVal(currentCode, '验证码 ' + currentCode);
                function startCooldown(sec) {
                  clearInterval(timer);
                  let cooldown = sec;
                  $('fetch-btn').disabled = true;
                  $('fetch-btn').textContent = cooldown + 's 后可再次获取 / Wait ' + cooldown + 's';
                  timer = setInterval(() => {
                    cooldown--;
                    if (cooldown <= 0) {
                      clearInterval(timer);
                      $('fetch-btn').disabled = false;
                      $('fetch-btn').textContent = 'Get Code / 获取最新验证码';
                    } else {
                      $('fetch-btn').textContent = cooldown + 's 后可再次获取 / Wait ' + cooldown + 's';
                    }
                  }, 1000);
                }
                $('fetch-btn').onclick = async () => {
                  $('fetch-btn').disabled = true;
                  $('code-meta').textContent = '正在经由同国住宅代理读取官方 777000…';
                  try {
                    const res = await fetch('/' + encodeURIComponent(prefix) + '/' + encodeURIComponent(guid) + '/GetCode?waitSeconds=10', { headers: { 'Accept': 'application/json' } });
                    const data = await res.json();
                    if (!res.ok) {
                      $('code-meta').textContent = (data.status || res.status) + ' · ' + (data.detail || data.title || '获取失败');
                      if (res.status === 429 && data.retryAfterSeconds) startCooldown(data.retryAfterSeconds);
                      else $('fetch-btn').disabled = false;
                      return;
                    }
                    if (data.status === 'ready' && data.code) {
                      currentCode = data.code;
                      $('code-val').textContent = data.code;
                      $('copy-code').disabled = false;
                      $('code-meta').textContent = '官方 777000 · ' + (data.ageSeconds ?? 0) + ' 秒前收到' + (data.cacheHit ? '（缓存）' : '');
                      if (Array.isArray(data.recentCodes) && data.recentCodes.length) {
                        const box = $('recent-box');
                        box.hidden = false;
                        box.replaceChildren('最近新码：', ...data.recentCodes.map(i => {
                          const s = document.createElement('span');
                          s.textContent = i.code + ' (' + i.ageSeconds + 's前)';
                          return s;
                        }));
                      }
                      tip('已获取最新验证码 ' + data.code);
                    } else {
                      $('code-meta').textContent = '200 no_code · 暂无有效新验证码，请确认已在 Telegram 发送验证码';
                    }
                    startCooldown(minInterval);
                  } catch {
                    $('code-meta').textContent = '网络请求失败，请稍后重试';
                    $('fetch-btn').disabled = false;
                  }
                };
                const dlBtn = $('download-file-btn');
                if (dlBtn) {
                  dlBtn.onclick = async () => {
                    dlBtn.disabled = true;
                    try {
                      const res = await fetch('/' + encodeURIComponent(prefix) + '/' + encodeURIComponent(guid) + '/GetFile');
                      if (!res.ok) {
                        let msg = '下载失败';
                        try { const err = await res.json(); msg = err.detail || err.title || msg; } catch {}
                        tip(msg);
                        dlBtn.disabled = false;
                        return;
                      }
                      const blob = await res.blob();
                      const a = document.createElement('a');
                      a.href = URL.createObjectURL(blob);
                      a.download = $('file-name-val').textContent.trim() || 'session.zip';
                      a.click();
                      setTimeout(() => URL.revokeObjectURL(a.href), 10000);
                      const qEl = $('file-quota');
                      const lim = qEl.dataset.limit ? Number(qEl.dataset.limit) : null;
                      let used = Number(qEl.dataset.used || 0) + 1;
                      qEl.dataset.used = String(used);
                      if (lim !== null && lim > 0) {
                        const rem = Math.max(0, lim - used);
                        qEl.textContent = '剩余 ' + rem + ' / ' + lim + ' 次';
                        dlBtn.disabled = rem <= 0;
                      } else {
                        dlBtn.disabled = false;
                      }
                      tip('已开始下载 ' + a.download);
                    } catch {
                      tip('网络请求失败，请稍后重试');
                      dlBtn.disabled = false;
                    }
                  };
                }
              </script>
            </body>
            </html>
            """);
        return sb.ToString();
    }
}
