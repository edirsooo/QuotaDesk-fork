using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// What the T3 page may do in the Central: pure
/// decisions, tested without a browser. The page keeps to the verified origin; links the user clicks go to the system
/// browser, files are saved only through "Salvar como", the microphone and the clipboard belong to T3's own page only.
/// Pairing, sign-in of external agents and raw server files never take the place of the app.
/// </summary>
internal static class CentralT3Policy
{
    /// <summary>
    /// What "Parear de novo" asks for: everything a working day in T3 uses. Left out on purpose: access:* (creating and
    /// revoking other clients, approving external agents), relay:* (T3 Connect) and environment:maintain (server update).
    /// </summary>
    internal static readonly string[] Scopes =
    [
        "orchestration:read", "orchestration:operate", "filesystem:read", "filesystem:write", "source-control:write",
        "terminal:read", "terminal:operate", "settings:write", "providers:manage", "preview:operate", "diagnostics:read"
    ];

    internal const string Label = "QuotaDesk Central";

    /// <summary>
    /// Keeps T3's own pairing form on screen while the current session is still valid: with any token in the fragment T3
    /// shows the form, refuses this one and waits for the user's. Never a code: real ones have 12 characters of an
    /// alphabet without "I" or "O". The old session is only replaced when the new code is accepted.
    /// </summary>
    internal const string PairingPath = "/pair#token=COLE-O-CODIGO-AQUI";

    internal enum Popup { Refuse, Browser, App, File }

    private static readonly string[] NotPages = ["/api", "/pair", "/oauth", "/connect-agent", "/guest", "/ws", "/mcp", "/.well-known"];

    private static string PathOf(Uri u) => Uri.UnescapeDataString(u.AbsolutePath).Replace('\\', '/');

    private static bool Under(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);

    private static bool Plain(string path) =>
        !path.Contains("..", StringComparison.Ordinal) && !path.Contains("//", StringComparison.Ordinal) && !path.Contains('%');

    /// <summary>A file T3's server hands out (image, PDF, attachment): it has its own window, never the app's place.</summary>
    internal static bool IsFile(Uri origin, string? address) =>
        CentralT3Discovery.SameOrigin(origin, address) && PathOf(new Uri(address!)) is var p
        && !p.Split('/').Contains("..") && p.StartsWith("/api/assets/", StringComparison.Ordinal);

    /// <summary>A page of the app itself: not the server's calls, nor pairing, nor the approval screens of outside agents.</summary>
    internal static bool IsAppPage(Uri origin, string? address) =>
        CentralT3Discovery.SameOrigin(origin, address) && PathOf(new Uri(address!)) is var path && Plain(path) && !NotPages.Any(root => Under(path, root));

    /// <summary>The app may go to /pair by itself (session ended), but a link may not bring a code along.</summary>
    internal static bool MayNavigate(Uri origin, string? address, bool byCentral)
    {
        if (!CentralT3Discovery.SameOrigin(origin, address)) return false;
        if (byCentral || IsAppPage(origin, address)) return true;
        var u = new Uri(address!);
        return PathOf(u) is "/pair" && u.Query.Length == 0 && u.Fragment.Length == 0;
    }

    /// <summary>A link that may leave for the system browser: plain web, no password, not this server by any of its names, no pairing code.</summary>
    internal static bool MayOpenOutside(Uri origin, string? address)
    {
        if (address is not { Length: > 0 and < 4096 } || !Uri.TryCreate(address, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (u.UserInfo.Length > 0 || u.Host.Length == 0) return false;
        if (u.Port == origin.Port) return false;   // by whatever name (localhost, 127.0.0.1.nip.io...): nothing on this server's port leaves
        var tail = u.Query + u.Fragment;
        return !(Under(PathOf(u), "/pair") && (tail.Contains("token=", StringComparison.OrdinalIgnoreCase) || tail.Contains("code=", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// A preview written by an agent is a frame of this very server: it may only send a clicked link to the browser. The
    /// app's place and the file window belong to T3's own page.
    /// </summary>
    internal static Popup ForPopup(Uri origin, string? address, bool userInitiated, string? from)
    {
        if (!userInitiated) return Popup.Refuse;
        var own = IsAppPage(origin, from);
        if (IsFile(origin, address)) return own ? Popup.File : Popup.Refuse;
        if (IsAppPage(origin, address)) return own ? Popup.App : Popup.Refuse;
        return MayOpenOutside(origin, address) ? Popup.Browser : Popup.Refuse;
    }

    private static bool OwnBlob(Uri origin, string address) =>
        address.StartsWith("blob:", StringComparison.Ordinal) && CentralT3Discovery.SameOrigin(origin, address[5..]);

    internal static bool MayFrame(Uri origin, string? address) =>
        address is "about:blank" or "about:srcdoc" || CentralT3Discovery.SameOrigin(origin, address) || (address is not null && OwnBlob(origin, address));

    internal static bool MayRequest(Uri origin, string? address) =>
        address is not null && (CentralT3Discovery.SameOrigin(origin, address) || address.StartsWith("data:", StringComparison.Ordinal) || OwnBlob(origin, address)
            || (EnvironmentHost is { } host && ToEnvironment(host, address)));

    /// <summary>
    /// T3's "Adicionar ambiente" (Settings → Connections) makes the page read the other computer's T3 itself
    /// (https://&lt;name&gt;.ts.net/.well-known/t3/environment, then its API). Under the rule above that failed with "Transport
    /// error" (no name resolves but 127.0.0.1, and every other address was answered 403). The one exception: the Mac's own
    /// Tailscale name (MacConfig.T3Url), https only, nothing else, and never for navigation, windows or frames.
    /// </summary>
    internal static string? EnvironmentHost { get; private set; }

    /// <summary>A Tailscale (MagicDNS) name, lowercase letters/digits/hyphens, as the Mac's T3 address gives it; anything else → null.</summary>
    internal static string? EnvironmentHostOf(string? t3Url)
    {
        if (!Uri.TryCreate(t3Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.UserInfo.Length > 0 || !u.IsDefaultPort) return null;
        var h = u.IdnHost.ToLowerInvariant();
        if (!h.EndsWith(".ts.net", StringComparison.Ordinal) || h.Length is < 12 or > 120 || h.Split('.').Any(l => l.Length == 0 || l[0] == '-' || l[^1] == '-' || !l.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))) return null;
        return h;
    }

    internal static bool ToEnvironment(string host, string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo.Length == 0
        && string.Equals(u.IdnHost, host, StringComparison.OrdinalIgnoreCase);

    /// <summary>The browser arguments of a T3 page: <see cref="BrowserArguments"/> plus the Mac's name, when it has one; also fixes <see cref="EnvironmentHost"/>.</summary>
    internal static string BrowserArgumentsFor(string? macT3Url)
    {
        EnvironmentHost = EnvironmentHostOf(macT3Url);
        return EnvironmentHost is { } h ? BrowserArguments.Replace("EXCLUDE 127.0.0.1", "EXCLUDE 127.0.0.1 , EXCLUDE " + h, StringComparison.Ordinal) : BrowserArguments;
    }

    /// <summary>
    /// What may be saved, always asking where: this server's files and what T3's page itself made. Never data: nor
    /// blob:null, which a preview can start by itself with any name and content.
    /// </summary>
    internal static bool MaySave(Uri origin, string? address) =>
        address is not null && (CentralT3Discovery.SameOrigin(origin, address) || OwnBlob(origin, address));

    /// <summary>
    /// WebSockets and WebRTC are not seen by the request filter: the browser of this profile only finds 127.0.0.1 (links
    /// that leave go to the system browser, another process).
    /// </summary>
    internal const string BrowserArguments = "--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\" --webrtc-ip-handling-policy=disable_non_proxied_udp";

    /// <summary>
    /// T3 opens an empty window before asking for a provider's sign-in page; here that window would lead nowhere and hide
    /// the real one. Told there is none, T3 opens the address itself, which goes to the system browser. Only T3's own page.
    /// </summary>
    internal const string NoBlankWindow = "if(window===window.top){const o=window.open;window.open=function(u,...r){const a=String(u??'').trim();return a===''||a.toLowerCase()==='about:blank'?null:o.call(window,u,...r)}}";

    /// <summary>The kinds that follow this rule; the answer is never kept in the profile.</summary>
    internal static readonly CoreWebView2PermissionKind[] PermissionKinds =
    [
        CoreWebView2PermissionKind.Microphone, CoreWebView2PermissionKind.ClipboardRead, CoreWebView2PermissionKind.LocalFonts,
        CoreWebView2PermissionKind.MultipleAutomaticDownloads, CoreWebView2PermissionKind.Autoplay
    ];

    internal static bool MayUse(Uri origin, string? address, CoreWebView2PermissionKind kind) =>
        PermissionKinds.Contains(kind) && CentralT3Discovery.SameOrigin(origin, address);

    /// <summary>The right-click items that make sense inside the page (the others lead nowhere here).</summary>
    internal static bool KeepMenuItem(string name) => name is
        "undo" or "redo" or "cut" or "copy" or "paste" or "pasteAndMatchStyle" or "selectAll" or "copyImage" or "copyLinkLocation"
        or "saveImageAs" or "saveMediaAs" or "saveLinkAs" || name.StartsWith("spell", StringComparison.OrdinalIgnoreCase);

    /// <summary>A file name proposed by the page, safe for "Salvar como".</summary>
    internal static string SafeName(string? proposed)
    {
        var name = Path.GetFileName((proposed ?? "").Replace('/', '\\'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length > 120)
        {
            var extension = Path.GetExtension(name);
            name = name[..80].TrimEnd() + (extension.Length <= 20 ? extension : "");
        }
        return name.Length == 0 ? "arquivo" : name;
    }

    /// <summary>
    /// The console that makes a new code, opened by the user's click: T3's own command line prints it and only the user
    /// reads it. Nothing here starts hidden, reads its output or keeps the code. Null when the launcher is not there.
    /// </summary>
    internal static string? PairCommand(string launcher) =>
        launcher.IndexOfAny(['"', '%', '!', '^', '&', '|', '<', '>']) >= 0 || !File.Exists(launcher) ? null
        : $"/d /s /k \"\"{launcher}\" pair --label \"{Label}\" --ttl 10m {string.Join(" ", Scopes.Select(s => "--scope " + s))}\"";
}
