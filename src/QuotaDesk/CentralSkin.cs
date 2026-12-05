using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// 
/// the Central's own pages (chat, Arsenal, changes, previews) follow the panel model. In the modern panel a small script
/// rewrites their style sheets the way <see cref="Theme.Skin"/> treats the native chrome: navy-tinted greys become neutral
/// greys, the monospace interface face becomes the Windows one (code blocks stay monospace). Saturated colours — each
/// tool's accent, alerts — pass unchanged. Switching back restores every original value, without reloading the page.
/// </summary>
internal static class CentralSkin
{
    private static readonly List<WeakReference<CoreWebView2>> Cores = [];
    // keyed weakly. A plain dictionary kept every page ever opened alive (each conversation switched, each
    // Central closed), with the handlers that hold its tab and window; nothing ever removed an entry.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2, string> ScriptIds = new();

    private const string Script = """
        (() => {
          const h = location.hostname;
          if (!/\.quotadesk$/.test(h) || /^(media|teste)\./.test(h)) return;
          let on = __ON__;
          const saved = new Map();
          const HEX = /#([0-9a-f]{6}|[0-9a-f]{3})\b/gi;
          const RGB = /rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([\d.]+%?)\s*)?\)/gi;
          const MONO = /(["']?JB["']?\s*,\s*)?["']?Cascadia Mono["']?\s*,\s*Consolas\s*,\s*monospace/gi;
          const SANS = '"Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif';
          const CODE = /(^|[\s,>+~])(code|pre|kbd|samp|textarea\.code)\b|\.(code|diff|hl|mono-keep|line-num|tok)/i;
          const neutral = (r, g, b) => {
            const mx = Math.max(r, g, b), mn = Math.min(r, g, b);
            if (mx - mn >= 70 || b < r) return null;
            let l = .2126 * r + .7152 * g + .0722 * b;
            if (l < 60) l = l * .75 + 12;
            const v = Math.round(Math.min(255, l));
            return [Math.min(255, v + 1), v, Math.max(0, v - 1)];
          };
          const hex2 = n => n.toString(16).padStart(2, '0');
          const colors = v => v.replace(HEX, (m, x) => {
            if (x.length === 3) x = x.split('').map(c => c + c).join('');
            const n = neutral(parseInt(x.slice(0, 2), 16), parseInt(x.slice(2, 4), 16), parseInt(x.slice(4, 6), 16));
            return n ? '#' + n.map(hex2).join('') : m;
          }).replace(RGB, (m, r, g, b, a) => {
            const n = neutral(+r, +g, +b);
            return !n ? m : a !== undefined ? `rgba(${n[0]}, ${n[1]}, ${n[2]}, ${a})` : `rgb(${n[0]}, ${n[1]}, ${n[2]})`;
          });
          const visit = (rules, fn) => { for (const r of rules) { if (r.style) fn(r); if (r.cssRules) visit(r.cssRules, fn); } };
          const apply = () => {
            for (const sheet of document.styleSheets) {
              let rules; try { rules = sheet.cssRules; } catch (_) { continue; }
              visit(rules, rule => {
                const st = rule.style;
                let orig = saved.get(rule);
                if (!orig) {
                  orig = [];
                  for (let i = 0; i < st.length; i++) orig.push([st[i], st.getPropertyValue(st[i]), st.getPropertyPriority(st[i])]);
                  saved.set(rule, orig);
                }
                const keepMono = CODE.test(rule.selectorText || '');
                for (const [p, v, prio] of orig) {
                  let nv = v;
                  if (on) {
                    nv = colors(v);
                    if (!keepMono && (p === 'font-family' || p === 'font' || p === '--mono')) nv = nv.replace(MONO, SANS);
                  }
                  if (nv !== st.getPropertyValue(p)) st.setProperty(p, nv, prio);
                }
              });
            }
            document.documentElement.classList.toggle('qd-modern', on);
            // Code keeps a monospace face (it inherited the interface one from the body).
            let keep = document.getElementById('qd-modern-code');
            if (on && !keep && document.head) {
              keep = document.createElement('style'); keep.id = 'qd-modern-code';
              keep.textContent = 'html.qd-modern :is(pre, code, kbd, samp, pre *, code *) { font-family: "Cascadia Mono", Consolas, monospace !important; }';
              document.head.appendChild(keep);
            }
          };
          window.__qdSkin = v => { on = !!v; apply(); };
          if (document.readyState !== 'loading') apply(); else document.addEventListener('DOMContentLoaded', apply);
          addEventListener('load', apply);
        })();
        """;

    private static string ScriptFor(bool on) => Script.Replace("__ON__", on ? "true" : "false");

    /// <summary>Every Central page that loads in <paramref name="core"/> follows the panel model.</summary>
    public static void Watch(CoreWebView2 core)
    {
        lock (Cores) Cores.Add(new WeakReference<CoreWebView2>(core));
        Register(core);
    }

    private static async void Register(CoreWebView2 core)
    {
        try
        {
            if (ScriptIds.TryGetValue(core, out var old)) core.RemoveScriptToExecuteOnDocumentCreated(old);
            ScriptIds.AddOrUpdate(core, await core.AddScriptToExecuteOnDocumentCreatedAsync(ScriptFor(Theme.Modern)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    }

    /// <summary>The model changed: open pages switch now, new ones start with it.</summary>
    public static void Changed()
    {
        List<CoreWebView2> alive = [];
        lock (Cores)
        {
            Cores.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var w in Cores) if (w.TryGetTarget(out var c)) alive.Add(c);
        }
        foreach (var core in alive)
        {
            Register(core);
            try { _ = core.ExecuteScriptAsync($"window.__qdSkin && window.__qdSkin({(Theme.Modern ? "true" : "false")})"); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        }
    }
}
