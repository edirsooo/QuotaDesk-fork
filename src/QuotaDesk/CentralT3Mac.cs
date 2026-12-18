using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// The T3 on the Mac dressed like the T3 on this PC: before each load of the "T3 Mac" tab, its
/// page gets this PC's sidebar sheet (CentralT3Look), T3's interface preferences (client-settings.json, without what
/// belongs to one window: CentralT3Sync.Apart) and the theme and sidebar keys (the newest of the app's and the Central's
/// sincronia files). This PC is the model: what is changed on the Mac's page lasts until the next load. Only T3's own
/// localStorage keys and a style sheet, only on the Mac's origin; nothing here reads or writes a session or a cookie.
/// Server settings are configured separately.
/// </summary>
internal static class CentralT3Mac
{
    internal static string Script(Uri origin, string? settingsFile, string? appSide, string? centralSide)
    {
        string? prefs = null;
        try { if (settingsFile is not null && File.Exists(settingsFile)) prefs = CentralT3Sync.ForPage(File.ReadAllText(settingsFile)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var theme = new Dictionary<string, CentralT3Sync.Entry>();
        foreach (var file in new[] { appSide, centralSide })
        {
            string? text = null;
            try { if (file is not null && File.Exists(file)) text = File.ReadAllText(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            foreach (var (key, entry) in CentralT3Sync.Read(text))
                if (!theme.TryGetValue(key, out var known) || entry.Time > known.Time) theme[key] = entry;
        }
        var values = theme.ToDictionary(p => p.Key, p => p.Value.Value);
        return "(()=>{try{if(window.top!==window||location.origin!==" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority)) + ")return;" +
            "const L=window.localStorage,CFG=" + JsonSerializer.Serialize(CentralT3Sync.SettingsKey) + ",F=" + (prefs ?? "null") + ",T=" + JsonSerializer.Serialize(values) + ";" +
            "if(F){let p={};try{p=JSON.parse(L.getItem(CFG))||{}}catch{}const s=JSON.stringify({...p,...F});if(L.getItem(CFG)!==s)L.setItem(CFG,s)}" +
            "for(const k of Object.keys(T)){const v=T[k];if(v===null)L.removeItem(k);else if(L.getItem(k)!==v)L.setItem(k,v)}" +
            "}catch{}})()";
    }
}

internal sealed partial class CentralForm
{
    /// <summary>Before the first navigation of the "T3 Mac" tab: the same look and preferences as the T3 of this PC.</summary>
    private async Task DressT3MacAsync(CoreWebView2 core, Func<bool> alive)
    {
        if (_t3MacUrl.Value is not { } url) return;
        var origin = new Uri(url);
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Mac.Script(origin,
                Path.Combine(CentralT3Discovery.Home, "userdata", "client-settings.json"),
                Path.Combine(CentralT3Look.PersonalizationDir, "sincronia-app.json"),
                Path.Combine(CentralT3Look.PersonalizationDir, "sincronia-central.json")));
            if (CentralT3Look.Load(CentralT3Look.UserFile) is { Length: > 0 } css)
                await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Look.Script(origin, css));
            var macHost = CentralT3Policy.EnvironmentHostOf(url);
            if (macHost is not null && alive())
                await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Look.WorkspaceScript(origin));
            if (macHost is not null && alive())
                await CentralT3FileLinks.InstallAsync(core, origin, macHost,
                    () => alive() && _current.Id == T3MacId, OpenLocalT3File, OpenT3Asset,
                    text => BeginInvoke(() =>
                    {
                        if (alive() && _current.Id == T3MacId)
                            MessageBox.Show(this, text, "T3 Code", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    // ---------------------------------------------------------------- the Mac's T3 per account: notices and colours

    /// <summary>The Mac's tab cannot open on this PC (no address, or one the tab refuses): why, where to fix it, and the page that fixes it.</summary>
    private void ExplainT3Mac()
    {
        var (title, message) = CentralT3Guide.MacNotice(CentralT3Guide.Mac(_macHere.Value, _t3MacUrl.Value), _t3MacUrl.Value);
        if (title.Length == 0) (title, message) = ("T3 do Mac indisponível", "O acesso ao Mac mudou com a Central aberta. Reabra a Central; se continuar, confira o endereço.");
        if (MessageBox.Show(this, message + "\n\nAbrir as Configurações agora?", title, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            OpenAppSettings?.Invoke();
    }

    /// <summary>What the T3 pages are told the system prefers, from the Central's own background (null: T3 decides).</summary>
    internal string? T3Scheme => CentralT3Guide.Scheme(_settings.T3Theme, BackColor.R, BackColor.G, BackColor.B);

    /// <summary>
    /// Tells one page which colours to prefer (the browser's own emulation, only this view: the Mac's tab shares its
    /// profile with the other sites). T3 follows it while its theme is "System"; a theme picked in T3 is not touched, and
    /// no file or key of T3 is written.
    /// </summary>
    internal static async Task PreferSchemeAsync(CoreWebView2? core, string? scheme)
    {
        if (core is null) return;
        try { await core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia", CentralT3Guide.MediaArgs(scheme)); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException) { }
    }

    /// <summary>The choice changed in Configurações: the open T3 pages follow at once.</summary>
    internal void ApplyT3Theme()
    {
        var scheme = T3Scheme;
        try { _ = PreferSchemeAsync(T3MacCore, scheme); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        _t3Host?.PreferScheme(scheme);
    }

    /// <summary>The Mac's page did not load: the reason and the next step in the tab itself, in the place of the browser's error page.</summary>
    private void ShowT3MacDown(CentralTab tab, CoreWebView2 core)
    {
        var (title, message) = CentralT3Guide.MacDown(T3MacName, _t3MacUrl.Value);
        ShowT3MacPage(tab, core, title, message, _t3MacUrl.Value, settings: false);
    }

    /// <summary>
    /// The Mac's tab on a PC that reaches the Mac but has no address the tab opens. The reason and
    /// where to fix it are the page of the tab (with the way to the Configurações), not only a box behind the T3 icon.
    /// </summary>
    private void ShowT3MacNotice(CentralTab tab, CoreWebView2 core)
    {
        var (title, message) = CentralT3Guide.MacNotice(CentralT3Guide.Mac(true, _t3MacUrl.Value), _t3MacUrl.Value);
        ShowT3MacPage(tab, core, title, message, null, settings: true);
    }

    private void ShowT3MacPage(CentralTab tab, CoreWebView2 core, string title, string message, string? retryUrl, bool settings)
    {
        try
        {
            tab.NoticeNext = true;   // the one page not from the web this tab may show (see the navigation filter)
            // The Central's own page: in the Central's colours whatever the T3 was told to prefer.
            core.NavigateToString(CentralT3Guide.Page(title, message, retryUrl, CentralT3Guide.Scheme(null, BackColor.R, BackColor.G, BackColor.B) != "light", settings));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException) { tab.NoticeNext = false; }
    }

    /// <summary>
    /// The notice asked to load again (the reload button, F5, Ctrl+R): the T3's address once more,
    /// or the same notice where there is no address to try (it changes when the Central is opened again).
    /// </summary>
    private void RetryT3Mac(CentralTab tab, CoreWebView2 core)
    {
        if (tab.Id != T3MacId) return;
        if (T3MacNoticeOnly) { ShowT3MacNotice(tab, core); return; }
        try { core.Navigate(T3MacUrl); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException) { }
    }
}
