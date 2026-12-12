using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// Extended navigation asks for each new origin. Page interaction uses the same policy in every chat.
/// </summary>
internal sealed partial class CentralForm
{
    internal bool AiFree => _settings.AiFree;
    internal bool AiEverywhere => _settings.AiEverywhere;
    /// <summary>Test hook: answers the questions. ("site", host) or ("ask", button) → 0 no, 1 yes, 2 every site.</summary>
    internal Func<string, string, int>? FreeHook;

    internal void ToggleFree()
    {
        _settings.AiFree = !_settings.AiFree;
        AccessChanged();
    }

    internal void ToggleEverywhere()
    {
        _settings.AiEverywhere = !_settings.AiEverywhere;
        _settings.AiGlobalConsentRecorded = true;
        AccessChanged();
    }

    private void AccessChanged()
    {
        if (!_settings.Volatile) _settings.Save();
        BrowserBridge.SiteFree = _settings.AiFree;
        foreach (var panel in _sitePanels)
        {
            EndTurn(panel);
            if (panel.Server is { } server) server.Names = AiFree ? CentralBrowserServer.ToolNames : CentralBrowserServer.SiteToolNames;
            panel.Tab.Chat?.PayWith(panel.Tab.Chat.SiteKey);   // the next message opens the tool again, with the new instructions
        }
        _strip.Arrange();
        _strip.Invalidate();
        PostFloat();
    }

    private int AskUser(string kind, string what, string heading, string text, bool everywhere)
    {
        if (FreeHook is { } hook) return hook(kind, what);
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return 0;
        var yes = new TaskDialogButton(kind == "site" ? "Permitir neste site" : "Permitir desta vez");
        var all = new TaskDialogButton("Permitir em todos os sites");
        var no = new TaskDialogButton("Não");
        var page = new TaskDialogPage { Caption = "QuotaDesk", Heading = heading, Text = text, Icon = TaskDialogIcon.ShieldBlueBar, AllowCancel = true, DefaultButton = no };
        page.Buttons.Add(yes);
        if (everywhere) page.Buttons.Add(all);
        page.Buttons.Add(no);
        _confirming = true;
        try
        {
            var answer = TaskDialog.ShowDialog(this, page);
            return answer == yes ? 1 : everywhere && answer == all ? 2 : 0;
        }
        finally { _confirming = false; }
    }

    private BrowserToolResult? AllowOrigin(string? origin)
    {
        if (origin is null) return BrowserToolResult.Fail("Esta página não tem um endereço http ou https que a IA possa usar.");
        if (SiteAllowed(origin)) return null;
        var host = new Uri(origin).Host;
        if (_settings.AiBlocked.Contains(origin, StringComparer.Ordinal))
            return BrowserToolResult.Fail($"O usuário desligou a IA em {host}. Só ele liga de novo.");
        switch (AskUser("site", host, $"A IA pode usar {host}?", "Ela poderá ler, escrever e clicar neste site, com a conta em que você estiver. Pagamentos e senhas continuam com você.", everywhere: true))
        {
            case 1: if (!_settings.AiSites.Contains(origin, StringComparer.Ordinal)) _settings.AiSites.Add(origin); break;
            case 2: _settings.AiGlobalConsentRecorded = _settings.AiEverywhere = true; break;
            default: return BrowserToolResult.Fail($"O usuário não permitiu o uso de {host}. Não tente de novo sem ele pedir.");
        }
        if (!_settings.Volatile) _settings.Save();
        _strip.Arrange();
        _strip.Invalidate();
        PostFloat();
        return null;
    }

    private async Task<BrowserToolResult> FreeToolAsync(CoreWebView2 core, string tool, JsonObject args, CancellationToken token, Func<bool> standing, BrowserToolResult gone)
    {
        if (tool == "browser_open")
        {
            var url = Arg(args, "url").Trim();
            if (!AllowedUrl(url)) return BrowserToolResult.Fail("Só endereços http:// ou https:// podem ser abertos.");
            var destination = OriginOf(url);
            if (AllowOrigin(destination) is { } denied) return denied;
            return await PageToolAsync(core, tool, args, token, () => standing() && SiteAllowed(destination), gone);
        }
        var origin = OriginOf(core.Source);
        if (AllowOrigin(origin) is { } refused) return refused;
        bool Granted() => standing() && OriginOf(core.Source) == origin && SiteAllowed(origin);
        if (!Granted()) return gone;
        if (tool == "browser_back") return await PageToolAsync(core, tool, args, token, Granted, gone);
        return await SiteToolAsync(core, tool, args, token, Granted, gone);
    }
}
