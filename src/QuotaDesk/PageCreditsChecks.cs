#if WITH_CENTRAL
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// The page reader in a real browser: a page served as firefly.adobe.com from a
/// local folder, full of generic "generative" text and never still, whose balance only appears after a click, inside
/// five shadow roots. Reads into a folder of its own: the user's readings are never touched, nothing goes to Adobe.
/// </summary>
internal static class PageCreditsChecks
{
    private const string Page = """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><title>Firefly de teste</title></head><body>
        <h1>IA generativa</h1><button id="perfil">Perfil</button><div id="feed"></div><div id="host"></div><div id="ruido"></div>
        <script>
          for (let i = 0; i < 140; i++) {
            const p = document.createElement('p');
            p.textContent = i % 4 === 0 ? 'Modelo generativo ' + (i + 2) : 'Crie com IA generativa';
            document.getElementById('feed').append(p);
          }
          setInterval(() => document.getElementById('ruido').textContent = String(Date.now()), 300);
          let inner = null, left = 4000;
          document.getElementById('perfil').addEventListener('click', () => {
            if (!inner) {
              let at = document.getElementById('host');
              for (let i = 0; i < 5; i++) { const root = at.attachShadow({ mode: 'open' }); const d = document.createElement('div'); root.append(d); at = d; }
              inner = at;
            } else left -= 10;
            inner.innerHTML = '<p>Recursos premium</p><p>' + left + '/4000 créditos restantes</p><p>Próxima redefinição: 20 de dezembro de %YEAR%</p><button>Comprar</button>';
          });
        </script></body></html>
        """;

    /// <summary>A page with two same-origin frames: a price frame (never read) before the account's own widget.</summary>
    private const string Framed = """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><title>Conta de teste</title></head><body>
        <h1>Conta</h1><iframe src="/pricing/index.html"></iframe><iframe src="/checkout/index.html"></iframe>
        <iframe id="conta" src="/account-widget/index.html"></iframe></body></html>
        """;

    private static string Frame(string text) => "<!doctype html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"></head><body><p>" + text + "</p></body></html>";

    public static string Run(string folder)
    {
        var log = new StringBuilder();
        void Check(string name, bool ok, string? detail = null) => log.AppendLine((ok ? "ok   " : "FAIL ") + name + (ok || detail is null ? "" : "  → " + detail));
        var work = Path.Combine(folder, "firefly-" + DateTime.Now.ToString("HHmmssfff"));
        var site = Path.Combine(work, "site");
        var root = Path.Combine(work, "leitura");
        Directory.CreateDirectory(site);
        var now = DateTime.Now;
        var reset = new DateTime(now.Month == 12 && now.Day >= 20 ? now.Year + 1 : now.Year, 12, 20);
        File.WriteAllText(Path.Combine(site, "index.html"), Page.Replace("%YEAR%", reset.Year.ToString()), Encoding.UTF8);
        File.WriteAllText(Path.Combine(site, "conta.html"), Framed, Encoding.UTF8);
        foreach (var (name, text) in new[] { ("pricing", "9999/9999 créditos restantes"), ("checkout", "9999/9999 créditos restantes"), ("account-widget", "1200/2000 créditos restantes") })
        {
            Directory.CreateDirectory(Path.Combine(site, name));
            File.WriteAllText(Path.Combine(site, name, "index.html"), Frame(text), Encoding.UTF8);
        }
        using var form = new Form
        {
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Size = new Size(900, 700),
            Location = new Point(Screen.PrimaryScreen!.Bounds.X, Screen.PrimaryScreen.Bounds.Bottom + 3000)
        };
        using var view = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(view);
        form.Shown += async (_, _) =>
        {
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(work, "perfil"),
                    new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion"));
                await view.EnsureCoreWebView2Async(environment);
                var core = view.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping("firefly.adobe.com", site, CoreWebView2HostResourceAccessKind.DenyCors);
                var messages = new List<string>();
                core.WebMessageReceived += (_, e) => messages.Add(e.WebMessageAsJson);
                await PageCredits.Watch(core, root);
                core.Navigate("https://firefly.adobe.com/index.html");
                async Task<bool> Until(Func<bool> test, int seconds = 20) { for (var i = 0; i < seconds * 5; i++) { if (test()) return true; await Task.Delay(200); } return false; }
                await Task.Delay(6000);
                Check("Firefly na página: sem o menu do perfil, nada é gravado", PageCredits.Load("firefly", root) is null);
                await core.ExecuteScriptAsync("document.getElementById('perfil').click()");
                var read = await Until(() => PageCredits.Load("firefly", root) is { Available: 4000 });
                var first = PageCredits.Load("firefly", root);
                Check("Firefly na página: lê 4000/4000 dentro de 5 níveis de Shadow DOM, com texto genérico e página mexendo",
                    read && first is { Total: 4000 }, first?.ToString());
                Check("Firefly na página: lê a data de redefinição", first?.ResetsAt?.LocalDateTime.Date == reset, first?.ResetsAt?.ToString());
                await core.ExecuteScriptAsync("document.getElementById('perfil').click()");
                Check("Firefly na página: o saldo novo atualiza a leitura", await Until(() => PageCredits.Load("firefly", root) is { Available: 3990, Total: 4000 }),
                    PageCredits.Load("firefly", root)?.ToString());

                messages.Clear();
                core.Navigate("https://firefly.adobe.com/conta.html");
                var framed = await Until(() => PageCredits.Load("firefly", root) is { Available: 1200, Total: 2000 });
                await Task.Delay(5000);
                Check("página com quadros: lê o saldo do quadro permitido do mesmo site", framed, PageCredits.Load("firefly", root)?.ToString());
                Check("página com quadros: o texto dos quadros de preços e de pagamento nunca é enviado",
                    messages.Count > 0 && !messages.Any(m => m.Contains("9999")) && PageCredits.Load("firefly", root) is { Available: 1200 },
                    string.Join(" | ", messages));

                // A single-page app moves to the price page without reloading: nothing more leaves it.
                await core.ExecuteScriptAsync("history.pushState({}, '', '/pricing')");
                await Task.Delay(1500);
                messages.Clear();
                await core.ExecuteScriptAsync("document.body.insertAdjacentHTML('beforeend', '<p>8888/8888 créditos restantes</p>'); document.body.click()");
                await Task.Delay(6000);
                Check("endereço trocado para /pricing sem recarregar: nada é lido",
                    messages.Count == 0 && PageCredits.Load("firefly", root) is { Available: 1200 }, string.Join(" | ", messages));

                messages.Clear();
                core.Navigate("https://firefly.adobe.com/pricing/index.html");
                await Task.Delay(7000);
                Check("página principal em /pricing: nada é lido",
                    messages.Count == 0 && PageCredits.Load("firefly", root) is { Available: 1200 }, string.Join(" | ", messages));
            }
            catch (Exception ex) { log.AppendLine("FAIL Firefly na página: " + ex); }
            finally { form.Close(); }
        };
        Application.Run(form);
        return log.ToString();
    }
}
#endif
