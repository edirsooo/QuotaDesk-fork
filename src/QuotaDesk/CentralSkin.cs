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
    private const string Script = """
        (() => {
          if (!['central', 'documentos', 'mudancas'].some(h => location.origin === 'https://' + h + '.quotadesk')) return;
          const initial = __PALETTE__;
          if (window.__qdSkin) { window.__qdSkin(initial); return; }
          let palette = initial;
          let on = !!palette;
          const saved = new WeakMap();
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
          let styled = false;
          const apply = () => {
            // Changes between two modern palettes only need to update the seven CSS variables.
            if (styled !== on) updateSheets();
            styled = on;
            document.documentElement.classList.toggle('qd-modern', on);
            for (const key of ['bg','card','raised','edge','text','dim','accent']) {
              const prop = '--qd-' + key;
              if (on) document.documentElement.style.setProperty(prop, palette[key]);
              else document.documentElement.style.removeProperty(prop);
            }
          };
          const updateSheets = () => {
            for (const sheet of document.styleSheets) {
              if (sheet.href?.endsWith('/modern.css')) continue;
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
          };
          window.__qdSkin = v => { palette = v; on = !!v; if (document.documentElement) apply(); };
          if (document.readyState !== 'loading') apply(); else document.addEventListener('DOMContentLoaded', apply);
        })();
        """;

    internal static string PaletteJson() => Theme.Modern ? System.Text.Json.JsonSerializer.Serialize(new
        {
            bg = ModernPalette.Hex(Theme.ModernBg), card = ModernPalette.Hex(Theme.ModernCard),
            raised = ModernPalette.Hex(Theme.ModernRaised), edge = ModernPalette.Hex(Theme.ModernEdge),
            text = ModernPalette.Hex(Theme.ModernText), dim = ModernPalette.Hex(Theme.ModernDim),
            accent = ModernPalette.Hex(Theme.ModernAccent)
        }) : "null";

    private static string ScriptForCurrentTheme() => Script.Replace("__PALETTE__", PaletteJson());

    // Use the current model at navigation time. Re-registering asynchronous startup scripts
    // on each palette change could leave a stale script installed after two quick changes.
    public static void Watch(CoreWebView2 core)
    {
        lock (Cores)
        {
            Cores.RemoveAll(w => !w.TryGetTarget(out _));
            Cores.Add(new(core));
        }
        core.DOMContentLoaded += (_, _) => Apply(core);
    }

    private static async void Apply(CoreWebView2 core)
    {
        try { await core.ExecuteScriptAsync(ScriptForCurrentTheme()); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    }

    public static void Changed()
    {
        List<CoreWebView2> alive = [];
        lock (Cores)
        {
            Cores.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var w in Cores) if (w.TryGetTarget(out var c)) alive.Add(c);
        }
        foreach (var core in alive) Apply(core);
    }
}
