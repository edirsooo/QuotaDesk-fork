using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// What the Central decides and says about its T3 pages, without a window or a
/// browser, so it also runs on the Mac (CentralT3GuideLogicChecks). Three subjects: the Mac's address (https, a Tailscale
/// name, the port when it has one: a second macOS account serves its own T3 on another port), which T3 tabs a computer
/// is offered and what the person reads when one of them cannot open, and the colours the T3 page is told to prefer.
/// Nothing here reads a file, a setting or the network.
/// </summary>
internal static class CentralT3Guide
{
    /// <summary>The built-in names that tell the two T3 apart (the Mac's tab keeps the name the person gave it).</summary>
    internal const string LocalName = "T3 · este PC", MacName = "T3 · Mac";

    // ---------------------------------------------------------------- the Mac's address

    internal enum Address { Empty, Ok, Invalid, NotHttps, NotTailscale }

    /// <summary>
    /// Canonical HTTPS authority of the Mac's T3 ("name.ts.net" or "name.ts.net:8443"; the default port is implicit), or
    /// null when the built-in tab does not open that address. Two addresses are the same T3 only with the same authority.
    /// </summary>
    internal static string? Authority(string? t3Url)
    {
        if (!Uri.TryCreate(t3Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.UserInfo.Length > 0 || u.Port is < 1 or > 65535) return null;
        var h = u.IdnHost.ToLowerInvariant();
        if (!h.EndsWith(".ts.net", StringComparison.Ordinal) || h.Length is < 12 or > 120 || h.Split('.').Any(l => l.Length == 0 || l[0] == '-' || l[^1] == '-' || !l.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))) return null;
        return u.IsDefaultPort ? h : FormattableString.Invariant($"{h}:{u.Port}");
    }

    /// <summary>Why <see cref="Authority"/> refuses an address; Ok exactly when it accepts it.</summary>
    internal static Address Judge(string? t3Url)
    {
        if (string.IsNullOrWhiteSpace(t3Url)) return Address.Empty;
        if (Authority(t3Url) is not null) return Address.Ok;
        if (!Uri.TryCreate(t3Url.Trim(), UriKind.Absolute, out var u) || u.Host.Length == 0) return Address.Invalid;
        if (u.Scheme != Uri.UriSchemeHttps) return Address.NotHttps;
        return u.UserInfo.Length == 0 && !u.IdnHost.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase) ? Address.NotTailscale : Address.Invalid;
    }

    internal const string AddressExample = "https://nome-do-mac.exemplo.ts.net:8443";
    private const string WhereToFix = "Configurações → PC → Endereço do T3 do Mac";

    /// <summary>What the address item says about an address it saved but the tab will not open; null when it opens (or is empty).</summary>
    internal static string? AddressProblem(string? t3Url) => Judge(t3Url) switch
    {
        Address.NotHttps => "A aba do T3 do Mac só abre endereço que começa com https://.",
        Address.NotTailscale => "A aba do T3 do Mac só abre nome do Tailscale (termina em .ts.net).",
        Address.Invalid => "A aba do T3 do Mac não abre este endereço. Use " + AddressExample.Replace(":8443", "", StringComparison.Ordinal) + ", com :porta se houver.",
        _ => null
    };

    // ---------------------------------------------------------------- which T3 a computer is offered

    internal enum MacDoor { Ready, NoMac, NoAddress, BadAddress }

    /// <summary>The Mac's tab opens only on a computer that reaches the Mac and knows a good address for its T3.</summary>
    internal static MacDoor Mac(bool macEnabled, string? t3Url) =>
        !macEnabled ? MacDoor.NoMac : Judge(t3Url) switch { Address.Ok => MacDoor.Ready, Address.Empty => MacDoor.NoAddress, _ => MacDoor.BadAddress };

    /// <summary>
    /// A computer that reaches the Mac but has no address its tab opens still has that tab, with
    /// only the reason in it. Before, nothing was in the tab row and, with one T3 tab (the default), no T3 tab at all.
    /// </summary>
    internal static bool ExplainsMac(bool adopted, MacDoor door) => adopted && door is MacDoor.NoAddress or MacDoor.BadAddress;

    /// <summary>The Mac's tab cannot open on this computer: what is wrong and where to fix it. Empty when it can.</summary>
    internal static (string Title, string Message) MacNotice(MacDoor door, string? t3Url) => door switch
    {
        MacDoor.NoAddress => ("T3 do Mac sem endereço",
            $"O QuotaDesk não achou o T3 do Mac pelo Tailscale. Em {WhereToFix}, informe o endereço (ex.: {AddressExample}) e reabra a Central."),
        MacDoor.BadAddress => ("Endereço do T3 do Mac não serve",
            $"{AddressProblem(t3Url) ?? "A aba do T3 do Mac não abre este endereço."} Corrija em {WhereToFix} (ex.: {AddressExample}) e reabra a Central."),
        MacDoor.NoMac => ("Este PC não usa o T3 do Mac", "Aqui a aba do T3 é a deste computador (" + LocalName + ")."),
        _ => ("", "")
    };

    /// <summary>The Mac's page did not load (Mac off, out of Tailscale, T3 closed in that account, wrong port).</summary>
    internal static (string Title, string Message) MacDown(string name, string? t3Url) =>
        ($"{name} não respondeu",
         $"Não deu para abrir {Authority(t3Url) ?? "o endereço configurado"}. Confira se o Mac está ligado e no Tailscale, se o T3 está aberto na conta certa do Mac e se a porta do endereço é a dessa conta. Depois clique em Tentar de novo.");

    /// <summary>
    /// A navigation to the Mac's T3 that ended with nobody answering: the name could not be found or reached, the
    /// connection dropped or timed out, or Tailscale answered for a T3 that is not running (502 to 504). A navigation
    /// cancelled, replaced by another or turned into a download is not one (status by the browser's own name).
    /// </summary>
    internal static bool IsDown(bool success, string? status, int http) =>
        http is >= 502 and <= 504 || (!success && status is "ServerUnreachable" or "Timeout" or "HostNameNotResolved" or "ConnectionReset" or "Disconnected" or "CannotConnect");

    /// <summary>
    /// Every state of this computer's T3 that is not "ready": a title and, always, the next step (the buttons under it
    /// are Abrir T3 Code, Baixar T3 Code and Verificar de novo).
    /// </summary>
    internal static (string Title, string Message) Local(CentralT3Discovery.T3State state, string? detail)
    {
        var why = (detail ?? "").Trim();
        return state switch
        {
            CentralT3Discovery.T3State.NotInstalled => ("T3 Code não encontrado", "Instale o T3 Code para usar suas conversas aqui, no celular e no app, todas juntas. Depois clique em Verificar de novo."),
            CentralT3Discovery.T3State.NotRunning => ("O T3 Code está fechado", ("Abra o app do T3 Code; a Central se conecta a ele sozinha. " + why).TrimEnd()),
            _ when why == CentralT3Discovery.NetworkHelp => ("O T3 está aberto para a rede", why),
            CentralT3Discovery.T3State.Incompatible => ("Versão do T3 Code não reconhecida", Step(why, "Atualize o QuotaDesk e o T3 Code e clique em Verificar de novo.")),
            CentralT3Discovery.T3State.Mismatch => ("Outro programa respondeu no lugar do T3", Step(why, "Feche o T3 Code, abra de novo e clique em Verificar de novo.")),
            CentralT3Discovery.T3State.Ready => ("", ""),
            _ => ("Não deu para conectar ao T3 Code", Step(why, "Feche o T3 Code, abra de novo e clique em Verificar de novo."))
        };
    }

    private static string Step(string why, string next) =>
        why.Length == 0 ? next : why.Contains("Verificar de novo", StringComparison.Ordinal) ? why : why.TrimEnd('.', ' ') + ". " + next;

    /// <summary>
    /// A notice shown in the place of a T3 page that did not open: plain HTML in the Central's colours, nothing loaded
    /// from outside, no script; the links go back to the T3's own address and, when asked for, to the Configurações
    /// (<see cref="SettingsLink"/>, which the tab never loads).
    /// </summary>
    internal static string Page(string title, string message, string? retryUrl, bool dark = true, bool settings = false)
    {
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        var (back, text, dim, pill) = dark ? ("#17191d", "#f2f3f5", "#a9aeb8", "#2a2e36") : ("#f6f7f9", "#1b1d21", "#5b616c", "#e3e6ec");
        var page = new StringBuilder("<!doctype html><html lang='pt-BR'><meta charset='utf-8'><meta name='color-scheme' content='" + (dark ? "dark" : "light") + "'><title>")
            .Append(E(title)).Append("</title><body style='margin:0;background:").Append(back).Append(";color:").Append(text)
            .Append(";font:16px/1.5 system-ui,Segoe UI,sans-serif'><div style='max-width:34em;margin:18vh auto 0;padding:0 2em'><h2 style='font-weight:600;margin:0 0 .6em'>")
            .Append(E(title)).Append("</h2><p style='margin:0;color:").Append(dim).Append("'>").Append(E(message)).Append("</p>");
        void Link(string href, string label) =>
            page.Append("<p style='margin:1.6em 0 0'><a href='").Append(E(href))
                .Append("' style='display:inline-block;padding:.5em 1.1em;border-radius:999px;text-decoration:none;background:").Append(pill).Append(";color:").Append(text)
                .Append("'>").Append(E(label)).Append("</a></p>");
        if (Authority(retryUrl) is not null) Link(new Uri(retryUrl!).GetLeftPart(UriPartial.Authority) + "/", "Tentar de novo");
        if (settings) Link(SettingsLink, "Abrir Configurações");
        return page.Append("</div></body></html>").ToString();
    }

    // ---------------------------------------------------------------- the notice as a page of the tab ()

    /// <summary>
    /// What the notice's "Abrir Configurações" asks for. Never loaded: the tab's filter turns it into the
    /// Configurações window. A name of the Central's own, which the history never keeps and no site answers for.
    /// </summary>
    internal const string SettingsLink = "https://central.quotadesk/configuracoes-t3";

    internal enum NoticeNav { Web, Show, Retry, Settings, Refuse }

    /// <summary>
    /// What a tab's filter does with a navigation. The notice is a page given as text, which the browser names
    /// "data:text/html…" (or about:blank): let through only when the Central has just asked for it
    /// (<paramref name="expected"/>, used once). While it is the page on screen (<paramref name="showing"/>), loading it
    /// again (the reload button, F5, Ctrl+R) means "try again", not a navigation to refuse in silence, and its link to
    /// the Configurações opens them. Everything else is as before: <paramref name="allowed"/> or refused.
    /// </summary>
    internal static NoticeNav Navigation(bool expected, bool showing, string? uri, bool allowed)
    {
        var text = uri is not null && (uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) || uri == "about:blank");
        if (expected && text) return NoticeNav.Show;
        if (showing && text) return NoticeNav.Retry;
        if (showing && uri == SettingsLink) return NoticeNav.Settings;
        return allowed ? NoticeNav.Web : NoticeNav.Refuse;
    }

    /// <summary>What the tab's address box shows while the notice is the page: the T3's own address, never the notice's.</summary>
    internal static string NoticeAddress(string? t3Url) => Authority(t3Url) is null ? "" : new Uri(t3Url!).GetLeftPart(UriPartial.Authority) + "/";

    // ---------------------------------------------------------------- the colours of the T3 page

    /// <summary>CentralSettings.T3Theme: the T3 page prefers the Central's colours (default), or T3 is left alone.</summary>
    internal const string Follow = "follow", Own = "t3";

    internal static string Theme(string? saved) => saved == Own ? Own : Follow;

    /// <summary>
    /// What the page is told the system prefers ("dark" or "light"), from the Central's background; null leaves the page
    /// alone. T3 only asks the system while its own theme is "System", so a theme the person picked in T3 stays.
    /// </summary>
    internal static string? Scheme(string? mode, int r, int g, int b) =>
        Theme(mode) == Own ? null : (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0 < 0.5 ? "dark" : "light";

    /// <summary>The argument of the browser's Emulation.setEmulatedMedia for that preference; an empty value undoes it.</summary>
    internal static string MediaArgs(string? scheme) =>
        JsonSerializer.Serialize(new { media = "", features = new[] { new { name = "prefers-color-scheme", value = scheme is "dark" or "light" ? scheme : "" } } });
}
