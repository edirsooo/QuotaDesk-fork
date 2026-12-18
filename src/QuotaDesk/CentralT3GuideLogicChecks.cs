using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The Central's T3 rules that need no window (CentralT3Guide), so they also run on
/// the Mac: the Mac's address with an explicit port is one T3 and the same name on another port is another, an address
/// the tab refuses is told apart and explained, every state that is not "ready" (of this PC's T3 and of the Mac's) has
/// its words and next step, the two tabs have names that tell them apart, and the T3 page follows the Central's colours
/// unless the person chose to leave it to T3; the notice loaded again tries the T3 again, and a PC with a Mac and no
/// address its tab opens still has that tab (to say why).
/// </summary>
internal static class CentralT3GuideLogicChecks
{
    private const string Mac = "mac-mini.exemplo.ts.net", Second = Mac + ":8443";

    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        // ---- the address: the port is part of which T3 it is
        yield return ("endereço: a porta padrão fica implícita e a explícita é conservada",
            CentralT3Guide.Authority("https://" + Mac + "/") == Mac && CentralT3Guide.Authority("https://" + Mac + ":443/x") == Mac
            && CentralT3Guide.Authority("https://" + Second + "/") == Second && CentralT3Guide.Authority("https://MAC-MINI.Exemplo.TS.net:8443/a/b?c#d") == Second);
        yield return ("endereço: o mesmo nome em outra porta é outro T3 (uma conta na 8443, outra na 443)",
            CentralT3Guide.Authority("https://" + Second) != CentralT3Guide.Authority("https://" + Mac)
            && CentralT3Guide.Authority("https://" + Mac + ":9443") != CentralT3Guide.Authority("https://" + Second));
        var refused = new[] { "http://" + Second, "https://exemplo.com:8443/", "https://x.ts.net.evil.com/", "https://a:b@" + Second, "https://" + Mac + ":0/",
            "https://" + Mac + ":65536/", "https://-a.ts.net/", "https://ts.net/", "javascript:alert(1)", "file:///C:/x", Second, "", "   ", null };
        yield return ("endereço: nada que não seja https de um nome do Tailscale abre a aba", refused.All(a => CentralT3Guide.Authority(a) is null));
        yield return ("endereço: o motivo da recusa bate com a regra (Ok só quando a aba abre)",
            new[] { "https://" + Mac, "https://" + Second + "/" }.All(a => CentralT3Guide.Judge(a) == CentralT3Guide.Address.Ok)
            && refused.All(a => CentralT3Guide.Judge(a) != CentralT3Guide.Address.Ok)
            && CentralT3Guide.Judge(null) == CentralT3Guide.Address.Empty && CentralT3Guide.Judge("  ") == CentralT3Guide.Address.Empty
            && CentralT3Guide.Judge("http://" + Second) == CentralT3Guide.Address.NotHttps
            && CentralT3Guide.Judge("https://mac.exemplo:8443/") == CentralT3Guide.Address.NotTailscale
            && CentralT3Guide.Judge("https://a:b@" + Second) == CentralT3Guide.Address.Invalid
            && CentralT3Guide.Judge("https://" + Mac + ":0/") == CentralT3Guide.Address.Invalid
            && CentralT3Guide.Judge("javascript:alert(1)") == CentralT3Guide.Address.Invalid);
        yield return ("endereço: o aviso é curto, em português e só aparece quando a aba não abre",
            CentralT3Guide.AddressProblem("https://" + Second) is null && CentralT3Guide.AddressProblem("") is null && CentralT3Guide.AddressProblem(null) is null
            && CentralT3Guide.AddressProblem("http://" + Second) is { Length: < 110 } notHttps && notHttps.Contains("https://", StringComparison.Ordinal)
            && CentralT3Guide.AddressProblem("https://mac.exemplo/") is { Length: < 110 } notTs && notTs.Contains(".ts.net", StringComparison.Ordinal)
            && CentralT3Guide.AddressProblem("https://" + Mac + ":0/") is { Length: < 140 } bad && bad.Contains(":porta", StringComparison.Ordinal));
        yield return ("endereço: um nome sem https:// é completado e então aceito (o item julga o endereço já normalizado)",
            MacConfig.Normalize(Second) is { } typedSecond && CentralT3Guide.AddressProblem(typedSecond) is null && CentralT3Guide.Authority(typedSecond) == Second
            && MacConfig.Normalize(Mac) is { } typedMac && CentralT3Guide.Authority(typedMac) == Mac
            && CentralT3Guide.AddressProblem(Second) is not null);
        yield return ("endereço: o exemplo mostrado é um que a aba abre, com porta", CentralT3Guide.Authority(CentralT3Guide.AddressExample) is { } example && example.EndsWith(":8443", StringComparison.Ordinal));

        // ---- which T3 a computer is offered
        yield return ("abas: o T3 do Mac só onde há Mac e endereço bom",
            CentralT3Guide.Mac(true, "https://" + Second) == CentralT3Guide.MacDoor.Ready && CentralT3Guide.Mac(true, "https://" + Mac) == CentralT3Guide.MacDoor.Ready
            && CentralT3Guide.Mac(true, null) == CentralT3Guide.MacDoor.NoAddress && CentralT3Guide.Mac(true, "http://" + Second) == CentralT3Guide.MacDoor.BadAddress
            && CentralT3Guide.Mac(true, "https://mac.exemplo") == CentralT3Guide.MacDoor.BadAddress && CentralT3Guide.Mac(false, "https://" + Second) == CentralT3Guide.MacDoor.NoMac);
        yield return ("abas: os dois nomes embutidos se distinguem", CentralT3Guide.LocalName != CentralT3Guide.MacName
            && CentralT3Guide.LocalName.Contains("este PC", StringComparison.Ordinal) && CentralT3Guide.MacName.Contains("Mac", StringComparison.Ordinal));

        // ---- the Mac's tab that cannot open: why and what to do
        var doors = new[] { CentralT3Guide.MacDoor.NoAddress, CentralT3Guide.MacDoor.BadAddress };
        yield return ("T3 do Mac sem abrir: título e próximo passo em Configurações, sempre", doors.All(d =>
            CentralT3Guide.MacNotice(d, "http://" + Second) is { Title.Length: > 0 and < 40, Message.Length: > 0 and < 330 } n
            && n.Message.Contains("Configurações → PC", StringComparison.Ordinal) && n.Message.Contains("reabra a Central", StringComparison.Ordinal)));
        yield return ("T3 do Mac sem abrir: o endereço recusado diz o motivo certo",
            CentralT3Guide.MacNotice(CentralT3Guide.MacDoor.BadAddress, "http://" + Second).Message.Contains("https://", StringComparison.Ordinal)
            && CentralT3Guide.MacNotice(CentralT3Guide.MacDoor.BadAddress, "https://mac.exemplo").Message.Contains(".ts.net", StringComparison.Ordinal)
            && CentralT3Guide.MacNotice(CentralT3Guide.MacDoor.NoAddress, null).Message.Contains("Tailscale", StringComparison.Ordinal));
        yield return ("T3 do Mac pronto: nenhum aviso; sem Mac: a aba é a deste PC",
            CentralT3Guide.MacNotice(CentralT3Guide.MacDoor.Ready, "https://" + Second) is { Title: "", Message: "" }
            && CentralT3Guide.MacNotice(CentralT3Guide.MacDoor.NoMac, null).Message.Contains(CentralT3Guide.LocalName, StringComparison.Ordinal));
        var down = CentralT3Guide.MacDown("T3 Mac (Bruno)", "https://" + Second + "/");
        yield return ("T3 do Mac fora do ar: diz o nome da aba, o endereço com a porta e o que conferir",
            down.Title == "T3 Mac (Bruno) não respondeu" && down.Message.Contains(Second, StringComparison.Ordinal) && down.Message.Contains("porta", StringComparison.Ordinal)
            && down.Message.Contains("conta certa do Mac", StringComparison.Ordinal) && down.Message.Contains("Tentar de novo", StringComparison.Ordinal) && down.Message.Length < 330);
        yield return ("T3 do Mac fora do ar: só o que significa «ninguém respondeu»",
            new[] { "ServerUnreachable", "Timeout", "HostNameNotResolved", "ConnectionReset", "Disconnected", "CannotConnect" }.All(s => CentralT3Guide.IsDown(false, s, 0))
            && new[] { 502, 503, 504 }.All(h => CentralT3Guide.IsDown(true, "Unknown", h))
            && !new[] { "OperationCanceled", "ConnectionAborted", "Unknown", "CertificateExpired", null }.Any(s => CentralT3Guide.IsDown(false, s, 0))
            && !CentralT3Guide.IsDown(true, "Unknown", 200) && !CentralT3Guide.IsDown(true, "Unknown", 404) && !CentralT3Guide.IsDown(true, "Unknown", 500)
            && !CentralT3Guide.IsDown(true, "CannotConnect", 200));
        // ---- the notice shown in the place of the page
        var page = CentralT3Guide.Page(down.Title, "a <b> & \"c\"", "https://" + Second + "/algum/caminho?x=1");
        yield return ("aviso na aba: português, sem script, sem nada de fora, e o texto não vira marcação",
            page.Contains("lang='pt-BR'", StringComparison.Ordinal) && page.Contains("a &lt;b&gt; &amp; &quot;c&quot;", StringComparison.Ordinal)
            && !page.Contains("<script", StringComparison.OrdinalIgnoreCase) && !page.Contains("src=", StringComparison.OrdinalIgnoreCase)
            && !page.Contains("url(", StringComparison.OrdinalIgnoreCase) && !page.Contains("@import", StringComparison.OrdinalIgnoreCase));
        yield return ("aviso na aba: «Tentar de novo» volta só para o próprio T3, com a porta",
            page.Contains("href='https://" + Second + "/'", StringComparison.Ordinal) && page.Split("href=").Length == 2 && page.Contains("Tentar de novo", StringComparison.Ordinal));
        yield return ("aviso na aba: sem endereço bom não há link", !CentralT3Guide.Page("t", "m", "http://" + Second).Contains("href=", StringComparison.Ordinal)
            && !CentralT3Guide.Page("t", "m", null).Contains("href=", StringComparison.Ordinal));
        yield return ("aviso na aba: escuro como a Central por padrão, claro quando ela é clara",
            page.Contains("content='dark'", StringComparison.Ordinal) && CentralT3Guide.Page("t", "m", null, dark: false).Contains("content='light'", StringComparison.Ordinal));

        // ---- the notice is a page of the tab (reload, the address box, the way to the Configurações)
        const string Data = "data:text/html;charset=utf-8;base64,PGh0bWw+";
        yield return ("aviso na aba: só passa quando a Central acabou de pedir",
            CentralT3Guide.Navigation(true, false, Data, false) == CentralT3Guide.NoticeNav.Show && CentralT3Guide.Navigation(true, true, Data, false) == CentralT3Guide.NoticeNav.Show
            && CentralT3Guide.Navigation(true, false, "about:blank", true) == CentralT3Guide.NoticeNav.Show && CentralT3Guide.Navigation(false, false, Data, false) == CentralT3Guide.NoticeNav.Refuse);
        yield return ("aviso na aba: recarregar (botão, F5, Ctrl+R) tenta o T3 de novo em vez de morrer no filtro",
            CentralT3Guide.Navigation(false, true, Data, false) == CentralT3Guide.NoticeNav.Retry && CentralT3Guide.Navigation(false, true, "DATA:TEXT/HTML,x", false) == CentralT3Guide.NoticeNav.Retry
            && CentralT3Guide.Navigation(false, true, "about:blank", true) == CentralT3Guide.NoticeNav.Retry);
        yield return ("aviso na aba: «Tentar de novo» e qualquer site seguem como navegação comum",
            CentralT3Guide.Navigation(false, true, "https://" + Second + "/", true) == CentralT3Guide.NoticeNav.Web && CentralT3Guide.Navigation(true, false, "https://" + Second + "/", true) == CentralT3Guide.NoticeNav.Web
            && CentralT3Guide.Navigation(false, false, "https://exemplo.com/", true) == CentralT3Guide.NoticeNav.Web && CentralT3Guide.Navigation(false, false, "about:blank", true) == CentralT3Guide.NoticeNav.Web);
        yield return ("aviso na aba: o que o filtro recusava continua recusado, com ou sem aviso",
            new[] { "chrome-extension://abc/x.html", "edge://settings", "data:image/png;base64,AA", "data:application/pdf,x", "javascript:alert(1)", null }
                .All(u => CentralT3Guide.Navigation(false, false, u, false) == CentralT3Guide.NoticeNav.Refuse && CentralT3Guide.Navigation(false, true, u, false) == CentralT3Guide.NoticeNav.Refuse
                    && CentralT3Guide.Navigation(true, false, u, false) == CentralT3Guide.NoticeNav.Refuse));
        yield return ("aviso na aba: o link das Configurações só vale com o aviso na tela e não é endereço de T3 nenhum",
            CentralT3Guide.Navigation(false, true, CentralT3Guide.SettingsLink, true) == CentralT3Guide.NoticeNav.Settings
            && CentralT3Guide.Navigation(false, false, CentralT3Guide.SettingsLink, true) == CentralT3Guide.NoticeNav.Web
            && CentralT3Guide.Navigation(false, true, CentralT3Guide.SettingsLink + "/x", true) == CentralT3Guide.NoticeNav.Web
            && CentralT3Guide.SettingsLink.StartsWith("https://central.quotadesk/", StringComparison.Ordinal) && CentralT3Guide.Authority(CentralT3Guide.SettingsLink) is null);
        // The tab's filter, as CentralForm keeps it: the permit is used once, and the notice is "on screen" from the
        // navigation that showed it until the next one that is let through.
        static (bool Next, bool Showing, CentralT3Guide.NoticeNav Step) Filter((bool Next, bool Showing) tab, string uri, bool allowed)
        {
            var step = CentralT3Guide.Navigation(tab.Next, tab.Showing, uri, allowed);
            return (false, step == CentralT3Guide.NoticeNav.Show || (tab.Showing && step is not CentralT3Guide.NoticeNav.Web), step);
        }
        var shown = Filter((Next: true, Showing: false), Data, false);          // the Mac did not answer: the notice
        var again = Filter((shown.Next, shown.Showing), Data, false);           // the person presses reload (or F5)
        var retry = Filter((again.Next, again.Showing), "https://" + Second + "/", true);   // which is the Mac's address once more
        var later = Filter((retry.Next, retry.Showing), Data, false);           // a stray data: page afterwards is nobody's
        yield return ("aviso na aba: Mac de volta, recarregar o aviso abre o T3 (antes o recarregar era recusado para sempre)",
            shown is { Step: CentralT3Guide.NoticeNav.Show, Showing: true, Next: false } && again is { Step: CentralT3Guide.NoticeNav.Retry, Showing: true }
            && retry is { Step: CentralT3Guide.NoticeNav.Web, Showing: false } && later is { Step: CentralT3Guide.NoticeNav.Refuse, Showing: false });
        yield return ("aviso na aba: a caixa de endereço mostra o T3 (com a porta) ou nada, nunca o «data:» do aviso",
            CentralT3Guide.NoticeAddress("https://" + Second + "/a/b?c") == "https://" + Second + "/" && CentralT3Guide.NoticeAddress("https://" + Mac) == "https://" + Mac + "/"
            && CentralT3Guide.NoticeAddress(null) == "" && CentralT3Guide.NoticeAddress("http://" + Second) == "" && CentralT3Guide.NoticeAddress("https://mac.exemplo/") == "");

        // ---- with a Mac but no address the tab opens, the Mac's tab is there to say why
        yield return ("abas: com Mac e sem endereço que a aba abra, a aba do Mac existe para explicar",
            CentralT3Guide.ExplainsMac(true, CentralT3Guide.MacDoor.NoAddress) && CentralT3Guide.ExplainsMac(true, CentralT3Guide.MacDoor.BadAddress)
            && !CentralT3Guide.ExplainsMac(true, CentralT3Guide.MacDoor.Ready) && !CentralT3Guide.ExplainsMac(true, CentralT3Guide.MacDoor.NoMac)
            && !CentralT3Guide.ExplainsMac(false, CentralT3Guide.MacDoor.NoAddress) && !CentralT3Guide.ExplainsMac(false, CentralT3Guide.MacDoor.BadAddress));
        var addresses = new[] { null, "", "http://" + Second, "https://mac.exemplo:8443/", "https://" + Mac, "https://" + Second + "/" };
        yield return ("abas: a aba que só explica nunca existe junto com a que abre o T3 do Mac",
            new[] { false, true }.All(mac => addresses.All(a => !(CentralT3Guide.Mac(mac, a) == CentralT3Guide.MacDoor.Ready && CentralT3Guide.ExplainsMac(true, CentralT3Guide.Mac(mac, a))))));
        var fixes = doors.Select(d => (Notice: CentralT3Guide.MacNotice(d, "http://" + Second), Door: d)).Select(n => CentralT3Guide.Page(n.Notice.Title, n.Notice.Message, null, settings: true)).ToArray();
        yield return ("aviso sem endereço: na aba, com o caminho para as Configurações e sem «Tentar de novo»", fixes.All(f =>
            f.Contains("href='" + CentralT3Guide.SettingsLink + "'", StringComparison.Ordinal) && f.Contains(System.Net.WebUtility.HtmlEncode("Abrir Configurações"), StringComparison.Ordinal)
            && f.Split("href=").Length == 2 && !f.Contains("Tentar de novo", StringComparison.Ordinal) && !f.Contains("<script", StringComparison.OrdinalIgnoreCase)
            && f.Contains(System.Net.WebUtility.HtmlEncode("reabra a Central"), StringComparison.Ordinal)));
        yield return ("aviso fora do ar: continua só com «Tentar de novo» (o link das Configurações é pedido à parte)",
            !page.Contains(CentralT3Guide.SettingsLink, StringComparison.Ordinal)
            && CentralT3Guide.Page("t", "m", "https://" + Second, settings: true).Split("href=").Length == 3);

        // ---- this PC's own T3: every state that is not "ready"
        var states = Enum.GetValues<CentralT3Discovery.T3State>().Where(s => s != CentralT3Discovery.T3State.Ready).ToArray();
        string[] steps = ["Verificar de novo", "Abra o app do T3 Code"];
        yield return ($"T3 deste PC: os {states.Length} estados que não são «pronto» têm título e próximo passo, com ou sem detalhe", states.Length == 5 && states.All(s =>
            new[] { null, "", "O registro do servidor do T3 não pôde ser lido." }.All(detail =>
                CentralT3Guide.Local(s, detail) is { Title.Length: > 0 and < 45, Message.Length: > 0 } t && steps.Any(step => t.Message.Contains(step, StringComparison.Ordinal)))));
        yield return ("T3 deste PC: os títulos distinguem os estados", states.Select(s => CentralT3Guide.Local(s, null).Title).Distinct().Count() == states.Length);
        yield return ("T3 deste PC: fechado e não instalado mantêm os títulos de sempre",
            CentralT3Guide.Local(CentralT3Discovery.T3State.NotInstalled, "x").Title == "T3 Code não encontrado"
            && CentralT3Guide.Local(CentralT3Discovery.T3State.NotRunning, "O T3 Code está instalado, mas não está aberto.") is { Title: "O T3 Code está fechado" } closed
            && closed.Message.EndsWith("não está aberto.", StringComparison.Ordinal));
        yield return ("T3 deste PC: aberto para a rede explica como fechar, sem frase repetida",
            CentralT3Guide.Local(CentralT3Discovery.T3State.Stale, CentralT3Discovery.NetworkHelp) is { Title: "O T3 está aberto para a rede" } open
            && open.Message == CentralT3Discovery.NetworkHelp);
        yield return ("T3 deste PC: o detalhe da busca vem antes do próximo passo",
            CentralT3Guide.Local(CentralT3Discovery.T3State.Stale, "Porta do T3 inválida.").Message.StartsWith("Porta do T3 inválida. ", StringComparison.Ordinal)
            && CentralT3Guide.Local(CentralT3Discovery.T3State.Ready, "x") is { Title: "", Message: "" });

        // ---- the colours of the T3 page
        yield return ("tema: sem escolha (ou com valor estranho) o T3 acompanha o QuotaDesk",
            CentralT3Guide.Theme(null) == CentralT3Guide.Follow && CentralT3Guide.Theme("") == CentralT3Guide.Follow && CentralT3Guide.Theme("dark") == CentralT3Guide.Follow
            && CentralT3Guide.Theme(CentralT3Guide.Own) == CentralT3Guide.Own && CentralT3Guide.Follow != CentralT3Guide.Own);
        yield return ("tema: Central escura pede escuro, clara pede claro",
            CentralT3Guide.Scheme(null, 23, 25, 29) == "dark" && CentralT3Guide.Scheme(CentralT3Guide.Follow, 0, 0, 0) == "dark" && CentralT3Guide.Scheme(CentralT3Guide.Follow, 40, 44, 60) == "dark"
            && CentralT3Guide.Scheme(CentralT3Guide.Follow, 246, 247, 249) == "light" && CentralT3Guide.Scheme(CentralT3Guide.Follow, 255, 255, 255) == "light");
        yield return ("tema: «deixar o T3 decidir» não pede nada", CentralT3Guide.Scheme(CentralT3Guide.Own, 23, 25, 29) is null && CentralT3Guide.Scheme(CentralT3Guide.Own, 255, 255, 255) is null);
        using var darkArgs = JsonDocument.Parse(CentralT3Guide.MediaArgs("dark"));
        using var noneArgs = JsonDocument.Parse(CentralT3Guide.MediaArgs(null));
        using var oddArgs = JsonDocument.Parse(CentralT3Guide.MediaArgs("sepia"));
        static (string Name, string Value, int Count) Feature(JsonDocument d) =>
            (d.RootElement.GetProperty("features")[0].GetProperty("name").GetString()!, d.RootElement.GetProperty("features")[0].GetProperty("value").GetString()!, d.RootElement.GetProperty("features").GetArrayLength());
        yield return ("tema: o pedido ao navegador só fala de claro ou escuro, e vazio desfaz",
            Feature(darkArgs) == ("prefers-color-scheme", "dark", 1) && Feature(noneArgs) == ("prefers-color-scheme", "", 1) && Feature(oddArgs).Value == ""
            && darkArgs.RootElement.GetProperty("media").GetString() == "" && darkArgs.RootElement.EnumerateObject().Count() == 2);
    }
}
