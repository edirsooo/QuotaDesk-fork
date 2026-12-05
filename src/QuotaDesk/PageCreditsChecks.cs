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

    /// <summary>
    /// Simulates a Flow page that never rests (its text changes ten times a second) and shows the balance only in the
    /// account menu. It counts how many times the whole page's text was asked for.
    /// </summary>
    private const string FlowPage = """
        <!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><title>Flow de teste</title></head><body>
        <h1>Flow</h1><button id="conta">Conta</button><div id="menu"></div><div id="ruido"></div>
        <script>
          let asked = 0, left = 85;
          const text = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'innerText');
          Object.defineProperty(document.body, 'innerText', { get() { asked++; return text.get.call(this); } });
          window.asked = () => asked;
          setInterval(() => document.getElementById('ruido').textContent = String(Date.now()), 100);
          document.getElementById('conta').addEventListener('click', () => {
            document.getElementById('menu').innerHTML = '<p>' + left + ' créditos do Google Flow</p><p>Redefinição do limite de uso: 20 de dez., 21:30</p>';
            left -= 5;
          });
        </script></body></html>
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

                // Flow's reader keeps the pace of the others: the page's text at most every 4 s (it was read
                // half a second after the page went quiet: on this page never, on a calmer one twice a second), a click
                // read about a second later, and nothing while the tab is not on screen.
                var flowSite = Path.Combine(work, "flow");
                var flowFile = Path.Combine(work, "leitura-flow", "flow-reading.json");
                Directory.CreateDirectory(flowSite);
                File.WriteAllText(Path.Combine(flowSite, "index.html"), FlowPage, Encoding.UTF8);
                core.SetVirtualHostNameToFolderMapping("flow.google.com", flowSite, CoreWebView2HostResourceAccessKind.DenyCors);
                await FlowCredits.WatchInto(core, flowFile);
                messages.Clear();
                int Sent() => messages.Count(m => m.Contains("\"flow\"", StringComparison.Ordinal));
                async Task<int> Asked() => int.TryParse(await core.ExecuteScriptAsync("window.asked ? window.asked() : -1"), out var n) ? n : -1;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                core.Navigate("https://flow.google.com/index.html");
                await Task.Delay(6500);
                var quiet = await Asked();
                Check("Flow na página: página que não para é lida, e poucas vezes (era nunca; sem limite seriam dezenas)",
                    quiet is >= 1 and <= 3 && Sent() == 0 && FlowCredits.Load(flowFile) is null, $"{quiet} leituras em {clock.ElapsedMilliseconds} ms, {Sent()} mensagens");
                var click = System.Diagnostics.Stopwatch.StartNew();
                await core.ExecuteScriptAsync("document.getElementById('conta').click()");
                var seen = await Until(() => FlowCredits.Load(flowFile) is { Available: 85 });
                var took = click.ElapsedMilliseconds;
                var flowRead = FlowCredits.Load(flowFile);
                Check("Flow na página: o menu da conta aberto por um clique é lido, com a data", seen && flowRead?.ResetsAt?.LocalDateTime is { Month: 12, Day: 20, Hour: 21, Minute: 30 },
                    $"{flowRead} em {took} ms");
                await core.ExecuteScriptAsync("document.getElementById('conta').click()");
                Check("Flow na página: o saldo novo atualiza a leitura", await Until(() => FlowCredits.Load(flowFile) is { Available: 80 }), FlowCredits.Load(flowFile)?.ToString());
                await Task.Delay(5000);
                var busy = await Asked();
                Check("Flow na página: uma mensagem por saldo novo e o texto da página no máximo a cada 4 s (mais uma leitura por clique)",
                    Sent() == 2 && busy >= 3 && busy <= 3 + 2 + clock.Elapsed.TotalSeconds / 4, $"{busy} leituras em {clock.ElapsedMilliseconds} ms, {Sent()} mensagens");
                // Out of the screen (another tab of the Central in front): the menu changes and nothing is read until it is back.
                view.Visible = false;
                await Task.Delay(800);
                var leaving = await Asked();
                await core.ExecuteScriptAsync("document.getElementById('conta').click()");
                await Task.Delay(6000);
                var hidden = await Asked();
                var away = FlowCredits.Load(flowFile) is { Available: 80 } && Sent() == 2;
                view.Visible = true;
                var back = await Until(() => FlowCredits.Load(flowFile) is { Available: 75 });
                Check("Flow na página: fora da tela nada é lido; de volta, o saldo é lido logo", away && hidden == leaving && back, $"fora={away} leituras {leaving}→{hidden} volta={back}");
            }
            catch (Exception ex) { log.AppendLine("FAIL Firefly na página: " + ex); }
            finally { form.Close(); }
        };
        Application.Run(form);
        return log.ToString();
    }
}
#endif
