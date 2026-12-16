using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>Local view of T3 work inside the embedded Habblaud. No server writes or new web permissions.</summary>
internal static class HabblaudOffice
{
    private static readonly Lazy<string> PageScript = new(() =>
    {
        using var stream = typeof(HabblaudOffice).Assembly.GetManifestResourceStream("habblaud.office.js");
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    internal static async Task InstallAsync(CoreWebView2 core, Uri origin)
    {
        if (origin != HabblaudClient.Local) return;
        try
        {
            if (!CentralT3Discovery.SameOrigin(origin, core.Source) || PageScript.Value.Length == 0) return;
            const string mac = "Mac";
            var pc = PcText.MachineName();
            await core.ExecuteScriptAsync(PageScript.Value + "(" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority))
                + "," + JsonSerializer.Serialize(pc) + "," + JsonSerializer.Serialize(mac) + ");");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException) { }
    }

    internal static string Read(Uri origin)
    {
        if (origin != HabblaudClient.Local) return HabblaudNotices.ReadBoth;
        var items = MacMirror.T3Activity.Take(256).Select(a => new
        {
            session = a.Session, parentSession = a.ParentSession, provider = a.Provider, state = a.State, started = a.Started
        });
        return "(()=>{try{if(window===top && location.origin===" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority))
            + " && location.pathname==='/')window[Symbol.for('quotadesk.office')]?.(" + JsonSerializer.Serialize(items) + "," + CentralSkin.PaletteJson() + "," + OpenBotActivity.Read()
            + ")}catch{}return " + HabblaudNotices.ReadBoth + "})()";
    }
}
