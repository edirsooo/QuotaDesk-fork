using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// Finds the "Orca Web" page the user's own Orca desktop app serves. Read-only: it reads
/// the runtime file (process and websocket port only, never its token), checks that the process is alive and is the
/// installed Orca.exe, then asks the page itself on 127.0.0.1 (short timeout, size cap) and requires its title.
/// </summary>
internal static class CentralOrcaDiscovery
{
    internal enum OrcaState { NotInstalled, NotRunning, Stale, Ready }
    internal sealed record OrcaFound(OrcaState State, string Detail, Uri? Origin = null, int Pid = 0, string? RuntimeId = null);

    internal const string DownloadUrl = "https://github.com/stablyai/orca/releases/latest";
    internal static string InstallFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "orca");
    internal static string DesktopExe => Path.Combine(InstallFolder, "Orca.exe");
    internal static string Cli => Path.Combine(InstallFolder, "resources", "bin", "orca.exe");
    internal static string UserDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "orca");
    internal static string RuntimeFile => Path.Combine(UserDataFolder, "orca-runtime.json");
    internal static bool Installed => File.Exists(DesktopExe);

    // the tab can show an Orca that runs on another machine (the always-on VPS, over Tailscale) instead of
    // this computer's desktop app. Only a private/Tailscale address; the pairing link comes from that machine over SSH.
    internal static string RemoteFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageMonitor", "orca-remoto.json");
    internal sealed record Remote(Uri Origin, string SshHost, string Name);
    private static readonly System.Text.RegularExpressions.Regex SafeSshHost = new("^[A-Za-z0-9._-]{1,64}$");

    internal static Remote? ReadRemote() => File.Exists(RemoteFile) ? ParseRemote(SafeRead(RemoteFile)) : null;

    private static string SafeRead(string path)
    {
        try { return new FileInfo(path).Length > 16 * 1024 ? "" : File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    internal static Remote? ParseRemote(string json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject o) return null;
            if (o["ativo"] is JsonValue a && a.TryGetValue<bool>(out var on) && !on) return null;
            var url = o["origem"]?.GetValue<string>();
            var ssh = o["ssh"]?.GetValue<string>() ?? "";
            var name = o["nome"]?.GetValue<string>() ?? "servidor";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp || u.UserInfo.Length > 0 || u.Port is <= 0 or > 65535) return null;
            if (!IPAddress.TryParse(u.Host, out var ip) || !PrivateOrTailscale(ip)) return null;
            if (ssh.Length > 0 && !SafeSshHost.IsMatch(ssh)) return null;
            return new(new Uri($"http://{u.Host}:{u.Port}/"), ssh, name.Length > 40 ? name[..40] : name);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    internal static bool PrivateOrTailscale(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return false;
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    internal static async Task<bool> RemoteAnswersAsync(Uri origin, CancellationToken token)
    {
        try
        {
            using var answer = await Http.GetAsync(origin, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) return false;
            var buffer = new byte[64 * 1024];
            await using var body = await answer.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var read = 0;
            while (read < buffer.Length && await body.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false) is var n and > 0) read += n;
            return Encoding.UTF8.GetString(buffer, 0, read).Contains("<title>Orca Web</title>", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException) { return false; }
    }

    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(4) };

    internal static bool IsSafeProfileId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
        if (id is "." or "..") return false;
        if (id.Contains("..", StringComparison.Ordinal) || id.IndexOfAny(['/', '\\']) >= 0) return false;
        return id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>
    /// Resolves the active Orca profile SQLite database path from orca-profile-index.json (falling back to local-default).
    /// Path traversal or invalid profile IDs are rejected and never leave the profiles directory.
    /// </summary>
    internal static string? ResolveProfileDatabase(string? userDataDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(userDataDir) ? UserDataFolder : userDataDir;
        var profileId = "local-default";
        var indexPath = Path.Combine(dir, "orca-profile-index.json");
        try
        {
            if (File.Exists(indexPath))
            {
                using var stream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length <= 256 * 1024)
                {
                    using var doc = JsonDocument.Parse(stream);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("activeProfileId", out var prop)
                        && prop.ValueKind == JsonValueKind.String
                        && prop.GetString() is { } candidate
                        && IsSafeProfileId(candidate))
                    {
                        profileId = candidate;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        try
        {
            var profilesRoot = Path.GetFullPath(Path.Combine(dir, "profiles"));
            var dbPath = Path.GetFullPath(Path.Combine(profilesRoot, profileId, "profile-state.db"));
            var prefix = profilesRoot.EndsWith(Path.DirectorySeparatorChar) ? profilesRoot : profilesRoot + Path.DirectorySeparatorChar;
            return dbPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? dbPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    internal static async Task<OrcaFound> FindAsync(CancellationToken token = default)
    {
        try { return await FindCoreAsync(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return new(OrcaState.Stale, "Falha ao procurar o Orca: " + ex.GetType().Name); }
    }

    private static async Task<OrcaFound> FindCoreAsync(CancellationToken token)
    {
        if (ReadRemote() is { } remote)
            return await RemoteAnswersAsync(remote.Origin, token).ConfigureAwait(false)
                ? new(OrcaState.Ready, "", remote.Origin, -1, "remoto:" + remote.Name)
                : new(OrcaState.Stale, $"O Orca em \"{remote.Name}\" não respondeu. Confira se o Tailscale está ligado.");
        if (!Installed) return new(OrcaState.NotInstalled, "O Orca não foi encontrado neste computador.");
        if (!File.Exists(RuntimeFile)) return new(OrcaState.NotRunning, "O Orca está instalado, mas não está aberto.");
        string json;
        using (var stream = new FileStream(RuntimeFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length > 16 * 1024) return new(OrcaState.Stale, "O registro do Orca está estranho.");
            using var reader = new StreamReader(stream);
            json = await reader.ReadToEndAsync(token).ConfigureAwait(false);
        }
        if (ReadRuntime(json) is not { } runtime) return new(OrcaState.Stale, "O registro do Orca não pôde ser lido.");
        if (!Alive(runtime.Pid)) return new(OrcaState.NotRunning, "O Orca está instalado, mas não está aberto.");
        var origin = new Uri($"http://127.0.0.1:{runtime.Port}/");
        using var answer = await Http.GetAsync(origin, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!answer.IsSuccessStatusCode) return new(OrcaState.Stale, "O Orca respondeu, mas sem a página web.");
        var buffer = new byte[64 * 1024];
        await using var body = await answer.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var read = 0;
        while (read < buffer.Length && await body.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false) is var n and > 0) read += n;
        if (!System.Text.Encoding.UTF8.GetString(buffer, 0, read).Contains("<title>Orca Web</title>", StringComparison.Ordinal))
            return new(OrcaState.Stale, "Outro programa está na porta do Orca.");
        return new(OrcaState.Ready, "", origin, runtime.Pid, runtime.Id);
    }

    internal sealed record Runtime(string Id, int Pid, int Port);

    /// <summary>Process and websocket port; the token in the same file is never read into anything.</summary>
    internal static Runtime? ReadRuntime(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!r.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var p) || p <= 0) return null;
            var id = r.TryGetProperty("runtimeId", out var rid) && rid.ValueKind == JsonValueKind.String ? rid.GetString() ?? "" : "";
            if (!r.TryGetProperty("transports", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            foreach (var t in list.EnumerateArray())
            {
                if (!t.TryGetProperty("kind", out var kind) || kind.GetString() != "websocket") continue;
                if (!t.TryGetProperty("endpoint", out var ep) || !Uri.TryCreate(ep.GetString(), UriKind.Absolute, out var u)) continue;
                // Loopback, or every interface after a network pairing: the page is always asked on this computer.
                if (u.Scheme is not ("ws" or "wss") || u.Host is not ("127.0.0.1" or "0.0.0.0" or "localhost" or "[::1]" or "[::]")) continue;
                if (u.Port is > 0 and < 65536) return new(id, p, u.Port);
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    internal static bool Alive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return false;
            string? path = null;
            try { path = process.MainModule?.FileName; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            return path is null ? process.ProcessName.Equals("Orca", StringComparison.OrdinalIgnoreCase) : string.Equals(Path.GetFullPath(path), Path.GetFullPath(DesktopExe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// A pairing link for this page, from Orca's own command line ("orca pair"). An unused offer is reused by Orca. The
    /// link lives only in memory, goes to the page in the address fragment (never sent to any server) and is not logged.
    /// </summary>
    internal static async Task<string?> PairingLinkAsync(Uri origin, CancellationToken token)
    {
        ProcessStartInfo start;
        if (ReadRemote() is { } remote && remote.Origin == origin)
        {
            if (remote.SshHost.Length == 0) return null;
            var ssh = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
            if (!File.Exists(ssh)) return null;
            start = new ProcessStartInfo(ssh) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-o", "BatchMode=yes", "-o", "ConnectTimeout=8", remote.SshHost, $"~/bin/orca pair --address {origin.Host} --json" }) start.ArgumentList.Add(a);
        }
        else
        {
            if (!File.Exists(Cli)) return null;
            start = new ProcessStartInfo(Cli) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = InstallFolder };
            foreach (var a in new[] { "pair", "--address", "127.0.0.1", "--json" }) start.ArgumentList.Add(a);
        }
        using var process = Process.Start(start);
        if (process is null) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        _ = process.StandardError.ReadToEndAsync(limit.Token);
        try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } throw; }
        return WebLink(origin, await output.ConfigureAwait(false));
    }

    /// <summary>Only Orca's own web page on this very origin, with the pairing in the fragment.</summary>
    internal static string? WebLink(Uri origin, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var r) || !r.TryGetProperty("webClientUrl", out var w)) return null;
            if (!Uri.TryCreate(w.GetString(), UriKind.Absolute, out var u)) return null;
            if (u.Scheme != Uri.UriSchemeHttp || u.Port != origin.Port || u.UserInfo.Length > 0 || u.Query.Length > 0 || u.Fragment.Length < 2) return null;
            if (u.Host is not ("127.0.0.1" or "localhost") && !System.Net.IPAddress.TryParse(u.Host, out _)) return null;
            return new UriBuilder(u) { Host = origin.Host }.Uri.AbsoluteUri;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Bidirectional real-time visual-preference bridge between Orca Desktop (stablyai/orca 1.4.287) and Orca Web inside
/// QuotaDesk's Central. Reads Desktop's SQLite WAL profile database read-only (never touches tokens, keys,
/// cookies, accounts or sessions), preserves concurrent edits via baseline diffing, applies UI zoom to WebView2, and
/// forwards RPC-supported theme/card updates natively while persisting all Web customizations across app updates.
/// </summary>
internal static class CentralOrcaSync
{
    internal const int MaxValue = 128_000;
    internal const int MaxFileBytes = 1_000_000;
    internal const string BridgeSymbol = "quotadesk.orca.ponte";
    private const string DbQuery = "SELECT domain, payload, updated_at, content_hash FROM profile_state_documents WHERE domain IN ('settings', 'ui')";
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static readonly string[] SettingsKeys =
    [
        // Font sizes and typography
        "terminalFontSize", "nativeChatAppearance", "editorFontSize",
        "appFontFamily", "terminalFontFamily", "editorFontFamily",
        "terminalFontWeight", "terminalFontWeightBold", "terminalLineHeight",
        "terminalLigatures", "codeFontSmoothing",
        // Themes and colors
        "theme", "pluginAppTheme", "pluginAppThemeLight", "pluginAppThemeDark", "pluginIconTheme",
        "editorThemeLight", "editorThemeDark",
        "terminalThemeDark", "terminalThemeLight", "terminalUseSeparateLightTheme",
        "terminalCustomThemes", "terminalColorOverrides", "terminalColorOverridesLight",
        "terminalDividerColorDark", "terminalDividerColorLight", "terminalDividerThicknessPx",
        "terminalInactivePaneOpacity", "terminalActivePaneOpacity",
        "terminalCursorStyle", "terminalCursorBlink",
        // Sidebar and UI appearance
        "leftSidebarAppearanceMode", "leftSidebarTintColor", "leftSidebarTintOpacity",
        "reduceVisualEffects", "windowBackgroundBlur",
        "compactWorktreeCards", "worktreeCardDetailsRow", "experimentalNewWorktreeCardStyle",
        "uiLanguage", "nativeChatComposerDetails", "nativeChatMarkNewMessages",
        "editorWordWrap", "editorMinimapEnabled"
    ];

    // besides zoom, the sidebar layout (project order, collapsed groups, filters, card and status-bar
    // choices) follows the desktop too, so the Central's Orca looks like the app. Only visual choices: no window
    // bounds, ids of sessions, accounts or anything private.
    internal static readonly string[] UiNumberKeys = ["uiZoomLevel", "editorFontZoomLevel"];
    internal static readonly string[] UiBoolKeys =
    [
        "hideDefaultBranchWorkspace", "hideSleepingWorkspaces", "hideDetachedHeadWorkspaces", "hideCliCreatedWorkspaces",
        "hideBotCreatedWorkspaces", "hideAutomationGeneratedWorkspaces", "hideWorkspacesFromOtherDevices",
        "alwaysShowDefaultBranchWorkspace", "showActiveOnly", "showSleepingWorkspaces", "sidebarProjectsFirst",
        "showAgentModels", "statusBarVisible", "agentsCompactMode"
    ];
    internal static readonly string[] UiStringKeys =
    [
        "groupBy", "sortBy", "projectOrderBy", "agentActivityDisplayMode", "statusBarUsageMode",
        "usagePercentageDisplay", "activityBarPosition"
    ];
    internal static readonly string[] UiJsonKeys =
    [
        "collapsedGroups", "manualRepoOrder", "filterRepoIds", "statusBarItems", "worktreeCardProperties",
        "workspaceStatuses", "botSidebarView", "statusBarUsageFormat"
    ];
    internal static readonly string[] UiKeys = [.. UiNumberKeys, .. UiBoolKeys, .. UiStringKeys, .. UiJsonKeys];
    internal static readonly string[] RpcThemeKeys = ["terminalThemeDark", "terminalThemeLight", "terminalUseSeparateLightTheme"];

    private static readonly HashSet<string> SettingsKeySet = new(SettingsKeys, StringComparer.Ordinal);
    private static readonly HashSet<string> UiKeySet = new(UiKeys, StringComparer.Ordinal);
    private static readonly HashSet<string> UiNumberKeySet = new(UiNumberKeys, StringComparer.Ordinal);
    private static readonly HashSet<string> UiBoolKeySet = new(UiBoolKeys, StringComparer.Ordinal);
    private static readonly HashSet<string> UiStringKeySet = new(UiStringKeys, StringComparer.Ordinal);
    private static readonly HashSet<string> NullableSettingsKeys = new(
        ["pluginAppTheme", "pluginAppThemeLight", "pluginAppThemeDark", "pluginIconTheme", "editorThemeLight", "editorThemeDark"],
        StringComparer.Ordinal);
    private static readonly HashSet<string> BoolSettingsKeys = new(
        [
            "terminalUseSeparateLightTheme", "terminalCursorBlink", "reduceVisualEffects", "windowBackgroundBlur",
            "compactWorktreeCards", "worktreeCardDetailsRow", "experimentalNewWorktreeCardStyle",
            "nativeChatComposerDetails", "nativeChatMarkNewMessages", "editorWordWrap", "editorMinimapEnabled"
        ],
        StringComparer.Ordinal);
    private static readonly HashSet<string> JsonContainerSettingsKeys = new(
        ["terminalCustomThemes", "terminalColorOverrides", "terminalColorOverridesLight"],
        StringComparer.Ordinal);
    private static readonly string[] AllPrefixedKeys =
        [.. SettingsKeys.Select(k => "s:" + k), .. UiKeys.Select(k => "u:" + k)];

    internal readonly record struct Entry(string? Value, long Time);

    internal sealed record ProfileSnapshot(
        Dictionary<string, string?> Values,
        long SettingsUpdatedAt,
        long UiUpdatedAt,
        string Signature,
        bool HasSettings = true,
        bool HasUi = true);

    internal sealed record ReconcileResult(
        Dictionary<string, string?> Baseline,
        Dictionary<string, Entry> Central,
        Dictionary<string, string?> ToWeb,
        bool CentralChanged,
        bool BaselineChanged);

    internal static bool AllowedKey(string prefixedKey) =>
        prefixedKey.StartsWith("s:", StringComparison.Ordinal) ? SettingsKeySet.Contains(prefixedKey[2..]) :
        prefixedKey.StartsWith("u:", StringComparison.Ordinal) && UiKeySet.Contains(prefixedKey[2..]);

    internal static bool IsUiKey(string prefixedKey) => prefixedKey.StartsWith("u:", StringComparison.Ordinal);

    internal static double ZoomFactorFromLevel(double level) =>
        double.IsFinite(level) ? Math.Pow(1.2, Math.Clamp(level, -3.0, 5.0)) : 1.0;

    internal static double ZoomLevelFromFactor(double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return 0.0;
        var level = Math.Log(factor, 1.2);
        var snapped = Math.Round(level * 2.0) / 2.0;
        return Math.Clamp(snapped == 0 ? 0.0 : snapped, -3.0, 5.0);
    }

    internal static string FormatNumber(double value)
    {
        var clean = value == 0 ? 0.0 : value;
        if (Math.Truncate(clean) == clean && clean >= long.MinValue && clean <= long.MaxValue)
            return ((long)clean).ToString(CultureInfo.InvariantCulture);
        return Math.Round(clean, 6).ToString("G15", CultureInfo.InvariantCulture);
    }

    internal static string CanonicalJson(JsonNode? node) => SerializeNode(CanonicalizeNode(node));

    private static string SerializeNode(JsonNode? node) => node is null ? "null" : node.ToJsonString(Relaxed);

    private static JsonNode? CanonicalizeNode(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
                var sorted = new JsonObject();
                foreach (var prop in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                    sorted[prop.Key] = CanonicalizeNode(prop.Value);
                return sorted;
            case JsonArray arr:
                var copy = new JsonArray();
                foreach (var item in arr)
                    copy.Add(CanonicalizeNode(item));
                return copy;
            case JsonValue val:
                if (val.GetValueKind() == JsonValueKind.Number && val.TryGetValue<double>(out var d) && double.IsFinite(d))
                {
                    var clean = d == 0 ? 0.0 : d;
                    if (Math.Truncate(clean) == clean && clean >= long.MinValue && clean <= long.MaxValue)
                        return JsonValue.Create((long)clean);
                    return JsonValue.Create(Math.Round(clean, 6));
                }
                return val.DeepClone();
            default:
                return node.DeepClone();
        }
    }

    private static bool TryFiniteNumber(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number) return false;
        if (!value.TryGetValue(out number) && !double.TryParse(value.ToJsonString(),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)) return false;
        return double.IsFinite(number);
    }

    private static bool TryValidNativeChatAppearance(JsonNode? node)
    {
        if (node is not JsonObject obj) return false;
        foreach (var (key, val) in obj)
        {
            switch (key)
            {
                case "fontSize":
                    if (!TryFiniteNumber(val, out var fs) || fs < 12 || fs > 20) return false;
                    break;
                case "codeFontSize":
                    if (!TryFiniteNumber(val, out var cfs) || cfs < 10 || cfs > 18) return false;
                    break;
                case "contrast":
                    if (!TryFiniteNumber(val, out var ct) || ct < 50 || ct > 150) return false;
                    break;
                case "width":
                    if (val is not JsonValue wv || wv.GetValueKind() != JsonValueKind.String || wv.GetValue<string>() is not ("comfortable" or "wide" or "full")) return false;
                    break;
                case "fontFamily":
                    if (val is not JsonValue fv || fv.GetValueKind() != JsonValueKind.String || fv.GetValue<string>().Length > 256) return false;
                    break;
                case "matchTerminalInterface":
                    if (val is not JsonValue mv || mv.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    internal static bool TryNormalize(string prefixedKey, bool present, JsonNode? node, out string? canonical)
    {
        canonical = null;
        if (!AllowedKey(prefixedKey)) return false;
        if (!present) return true;

        if (IsUiKey(prefixedKey))
        {
            var name = prefixedKey[2..];
            if (UiNumberKeySet.Contains(name))
            {
                if (!TryFiniteNumber(node, out var n)) return false;
                if (name == "uiZoomLevel" && n is < -3 or > 5) return false;
                if (name == "editorFontZoomLevel" && n is < -10 or > 20) return false;
                canonical = FormatNumber(n);
                return true;
            }
            if (UiBoolKeySet.Contains(name))
            {
                if (node is not JsonValue ub || ub.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return false;
            }
            else if (UiStringKeySet.Contains(name))
            {
                if (node is not JsonValue us || us.GetValueKind() != JsonValueKind.String || us.GetValue<string>().Length > 64) return false;
            }
            else if (node is not (JsonObject or JsonArray))
            {
                return false;
            }
            var uiJson = CanonicalJson(node);
            if (uiJson.Length > MaxValue) return false;
            canonical = uiJson;
            return true;
        }

        var key = prefixedKey[2..];
        if (node is null)
        {
            if (!NullableSettingsKeys.Contains(key)) return false;
            canonical = "null";
            return true;
        }

        switch (key)
        {
            case "terminalFontSize":
            case "editorFontSize":
                if (!TryFiniteNumber(node, out var fontPx) || fontPx is < 6 or > 72) return false;
                break;
            case "terminalLineHeight":
                if (!TryFiniteNumber(node, out var lh) || lh is < 1 or > 3) return false;
                break;
            case "terminalFontWeight":
            case "terminalFontWeightBold":
                if (!TryFiniteNumber(node, out var fw) || fw is < 100 or > 900) return false;
                break;
            case "terminalDividerThicknessPx":
                if (!TryFiniteNumber(node, out var px) || px is < 1 or > 32) return false;
                break;
            case "terminalInactivePaneOpacity":
            case "terminalActivePaneOpacity":
            case "leftSidebarTintOpacity":
                if (!TryFiniteNumber(node, out var op) || op is < 0 or > 1) return false;
                break;
            case "theme":
                if (node is not JsonValue tv || tv.GetValueKind() != JsonValueKind.String || tv.GetValue<string>() is not ("system" or "light" or "dark")) return false;
                break;
            case "nativeChatAppearance":
                if (!TryValidNativeChatAppearance(node)) return false;
                break;
            default:
                if (BoolSettingsKeys.Contains(key))
                {
                    if (node is not JsonValue bv || bv.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return false;
                }
                else if (JsonContainerSettingsKeys.Contains(key))
                {
                    if (node is not (JsonObject or JsonArray)) return false;
                }
                else
                {
                    if (node is not JsonValue sv || sv.GetValueKind() != JsonValueKind.String || sv.GetValue<string>().Length > 1024) return false;
                }
                break;
        }

        var json = CanonicalJson(node);
        if (json.Length > MaxValue) return false;
        canonical = json;
        return true;
    }

    internal static Dictionary<string, Entry> ReadEntries(string? text)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxFileBytes) return entries;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root) return entries;
            foreach (var (key, node) in root)
            {
                if (!AllowedKey(key) || node is not JsonObject o) continue;
                if (o["t"] is not JsonValue t || !t.TryGetValue<long>(out var time) || time <= 0) continue;
                if (!o.ContainsKey("v") || o["v"] is null)
                {
                    entries[key] = new Entry(null, time);
                    continue;
                }
                if (o["v"] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.TryGetValue<string>(out var raw) && raw.Length <= MaxValue)
                {
                    JsonNode? parsed;
                    try { parsed = JsonNode.Parse(raw); }
                    catch (JsonException) { continue; }
                    if (TryNormalize(key, true, parsed, out var canon))
                        entries[key] = new Entry(canon, time);
                }
            }
        }
        catch (JsonException) { }
        return entries;
    }

    internal static string WriteEntries(Dictionary<string, Entry> entries)
    {
        var root = new JsonObject();
        foreach (var (key, e) in entries.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!AllowedKey(key) || e.Time <= 0) continue;
            root[key] = new JsonObject { ["v"] = e.Value, ["t"] = e.Time };
        }
        return root.ToJsonString(Relaxed);
    }

    internal static Dictionary<string, string?>? ReadBaseline(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxFileBytes) return null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root) return null;
            var map = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, node) in root)
            {
                if (!AllowedKey(key) || node is null) continue;
                if (node is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.TryGetValue<string>(out var raw) && raw.Length <= MaxValue)
                {
                    JsonNode? parsed;
                    try { parsed = JsonNode.Parse(raw); }
                    catch (JsonException) { continue; }
                    if (TryNormalize(key, true, parsed, out var canon))
                        map[key] = canon;
                }
            }
            return map;
        }
        catch (JsonException) { return null; }
    }

    internal static string WriteBaseline(Dictionary<string, string?> baseline)
    {
        var root = new JsonObject();
        foreach (var (key, val) in baseline.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!AllowedKey(key) || val is null) continue;
            root[key] = val;
        }
        return root.ToJsonString(Relaxed);
    }

    internal static ProfileSnapshot? ReadProfileDb(string? dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return null;
        try
        {
            var rows = T3Waits.Ask(dbPath, DbQuery, 4);
            if (rows is null && !File.Exists(dbPath + "-wal"))
                rows = AskImmutable(dbPath, DbQuery, 4);
            if (rows is null) return null;

            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            long settingsUpdatedAt = 0, uiUpdatedAt = 0;
            string settingsHash = "", uiHash = "";
            bool hasSettings = false, hasUi = false;

            foreach (var row in rows)
            {
                var domain = row[0];
                var payload = row[1];
                _ = long.TryParse(row[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var updated);
                var hash = row[3];
                if (domain == "settings" && TryParseDomainObject(payload) is { } sObj)
                {
                    hasSettings = true;
                    settingsUpdatedAt = updated;
                    settingsHash = hash;
                    foreach (var key in SettingsKeys)
                    {
                        if (!sObj.ContainsKey(key)) continue;
                        if (TryNormalize("s:" + key, true, sObj[key], out var canon))
                            values["s:" + key] = canon;
                    }
                }
                else if (domain == "ui" && TryParseDomainObject(payload) is { } uObj)
                {
                    hasUi = true;
                    uiUpdatedAt = updated;
                    uiHash = hash;
                    foreach (var key in UiKeys)
                    {
                        if (!uObj.ContainsKey(key)) continue;
                        if (TryNormalize("u:" + key, true, uObj[key], out var canon))
                            values["u:" + key] = canon;
                    }
                }
            }

            if (!hasSettings && !hasUi) return null;
            var signature = $"{settingsUpdatedAt}:{settingsHash}|{uiUpdatedAt}:{uiHash}";
            return new ProfileSnapshot(values, settingsUpdatedAt, uiUpdatedAt, signature, hasSettings, hasUi);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static JsonObject? TryParseDomainObject(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > MaxFileBytes * 4) return null;
        try { return JsonNode.Parse(payload) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static List<string[]>? AskImmutable(string path, string query, int columns)
    {
        var uri = new Uri(Path.GetFullPath(path)).AbsoluteUri + "?immutable=1";
        var db = IntPtr.Zero;
        var statement = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(Encoding.UTF8.GetBytes(uri + "\0"), out db, 0x41 /* READONLY | URI */, IntPtr.Zero) != 0) return null;
            sqlite3_busy_timeout(db, 200);
            if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(query + "\0"), -1, out statement, IntPtr.Zero) != 0) return null;
            var rows = new List<string[]>();
            int step;
            while ((step = sqlite3_step(statement)) == 100)
            {
                var row = new string[columns];
                for (var i = 0; i < columns; i++) row[i] = Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i)) ?? "";
                rows.Add(row);
            }
            return step == 101 ? rows : null;
        }
        finally
        {
            if (statement != IntPtr.Zero) sqlite3_finalize(statement);
            if (db != IntPtr.Zero) sqlite3_close_v2(db);
        }
    }

#if QUOTADESK_CORE
    private const string SqliteDll = HostSystem.Sqlite;
    static CentralOrcaSync() => HostSystem.UseSystemSqlite();
#else
    private const string SqliteDll = "winsqlite3.dll";
#endif
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(SqliteDll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int sqlite3_close_v2(IntPtr db);

    /// <summary>
    /// Merges Desktop DB state, optional sincronia-app.json, persisted Web edits (sincronia-central.json) and the prior
    /// Desktop baseline without overwriting concurrent edits on untouched keys.
    /// </summary>
    internal static ReconcileResult Reconcile(
        ProfileSnapshot? desktopDb,
        Dictionary<string, Entry> appSide,
        Dictionary<string, Entry> central,
        Dictionary<string, string?>? baseline,
        bool initialHydration,
        long nowMs)
    {
        var hadBase = baseline is not null;
        var newBaseline = new Dictionary<string, string?>(StringComparer.Ordinal);
        var newCentral = new Dictionary<string, Entry>(central, StringComparer.Ordinal);
        var toWeb = new Dictionary<string, string?>(StringComparer.Ordinal);
        var centralChanged = false;
        var baselineChanged = !hadBase && desktopDb is not null;

        foreach (var k in AllPrefixedKeys)
        {
            var uiKey = IsUiKey(k);
            var dbCovers = desktopDb is not null && (uiKey ? desktopDb.HasUi : desktopDb.HasSettings);
            var hasPrevCentral = central.TryGetValue(k, out var prevCentral);
            var baseVal = hadBase && baseline!.TryGetValue(k, out var bv) ? bv : null;

            string? deskVal = null;
            long deskTime = 0;
            var deskChanged = false;
            if (dbCovers)
            {
                deskVal = desktopDb!.Values.GetValueOrDefault(k);
                if (deskVal is not null) newBaseline[k] = deskVal;
                var domainTime = uiKey ? desktopDb.UiUpdatedAt : desktopDb.SettingsUpdatedAt;
                if (!hadBase)
                {
                    if (deskVal is not null)
                    {
                        deskChanged = true;
                        deskTime = domainTime > 0 ? domainTime : 1;
                        baselineChanged = true;
                    }
                }
                else if (!string.Equals(deskVal, baseVal, StringComparison.Ordinal))
                {
                    deskChanged = true;
                    deskTime = Math.Max(domainTime, nowMs);
                    baselineChanged = true;
                }
            }
            else if (baseVal is not null)
            {
                newBaseline[k] = baseVal;
            }

            Entry? winner = hasPrevCentral ? prevCentral : null;
            if (deskChanged && (!winner.HasValue || deskTime >= winner.Value.Time))
                winner = new Entry(deskVal, deskTime);

            if (appSide.TryGetValue(k, out var appEntry) && (!winner.HasValue || appEntry.Time > winner.Value.Time))
                winner = appEntry;

            if (winner is { } w)
            {
                if (!hasPrevCentral || prevCentral != w)
                {
                    newCentral[k] = w;
                    centralChanged = true;
                }
                if (initialHydration)
                {
                    if (w.Value is not null || hasPrevCentral) toWeb[k] = w.Value;
                }
                else
                {
                    var differs = !hasPrevCentral
                        ? w.Value is not null
                        : !string.Equals(prevCentral.Value, w.Value, StringComparison.Ordinal);
                    if (differs) toWeb[k] = w.Value;
                }
            }
        }

        return new ReconcileResult(newBaseline, newCentral, toWeb, centralChanged, baselineChanged);
    }

    private static readonly Regex SafePluginPart = new("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeTokenName = new("^--[a-z0-9-]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeTokenValue = new(@"^[#A-Za-z0-9(),.%\s/+-]{1,96}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Orca Web cannot load the desktop's installed theme plugins, so a "plugin:<id>/<theme>" app theme falls
    /// back to the default there. This reads that theme's color tokens from the installed plugin (data only, size and
    /// format checked, never leaving the plugins folder) and returns them as CSS for the Central's page.
    /// </summary>
    internal static string? PluginThemeCss(string? canonicalRef, string pluginsRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(canonicalRef) || canonicalRef == "null") return null;
            if (JsonNode.Parse(canonicalRef) is not JsonValue rv || rv.GetValueKind() != JsonValueKind.String) return null;
            var raw = rv.GetValue<string>();
            if (!raw.StartsWith("plugin:", StringComparison.Ordinal)) return null;
            var parts = raw[7..].Split('/');
            if (parts.Length != 2 || !SafePluginPart.IsMatch(parts[0]) || !SafePluginPart.IsMatch(parts[1]) || parts[0].Contains("..")) return null;
            var root = Path.GetFullPath(pluginsRoot);
            var pluginDir = Path.GetFullPath(Path.Combine(root, parts[0]));
            if (!pluginDir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
            var currentFile = Path.Combine(pluginDir, "current");
            if (File.Exists(currentFile))
            {
                var version = File.ReadAllText(currentFile).Trim();
                if (!SafePluginPart.IsMatch(version) || version.Contains("..")) return null;
                pluginDir = Path.Combine(pluginDir, version);
            }
            var manifestPath = Path.Combine(pluginDir, "orca-plugin.json");
            if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length > 256_000) return null;
            if (JsonNode.Parse(File.ReadAllText(manifestPath)) is not JsonObject manifest) return null;
            if (manifest["contributes"]?["themes"] is not JsonArray themes) return null;
            string? rel = null;
            foreach (var t in themes)
                if (t?["id"]?.GetValue<string>() == parts[1]) { rel = t["path"]?.GetValue<string>(); break; }
            if (string.IsNullOrWhiteSpace(rel) || rel.Contains("..") || Path.IsPathRooted(rel)) return null;
            var themePath = Path.GetFullPath(Path.Combine(pluginDir, rel));
            if (!themePath.StartsWith(Path.GetFullPath(pluginDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
            if (!File.Exists(themePath) || new FileInfo(themePath).Length > 256_000) return null;
            if (JsonNode.Parse(File.ReadAllText(themePath))?["tokens"] is not JsonObject tokens) return null;
            var css = new StringBuilder(":root,:root.dark,:root.light,html,body{");
            var count = 0;
            foreach (var (name, value) in tokens)
            {
                if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.String) continue;
                var text = v.GetValue<string>();
                if (!SafeTokenName.IsMatch(name) || !SafeTokenValue.IsMatch(text)) continue;
                css.Append(name).Append(':').Append(text).Append("!important;");
                if (++count >= 200) break;
            }
            return count == 0 ? null : css.Append('}').ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static string BuildThemeScript(string? css) =>
        "(()=>{try{const id='quotadesk-tema-orca';let s=document.getElementById(id);const css=" + JsonSerializer.Serialize(css ?? "") +
        ";if(!css){if(s)s.remove();return}if(!s){s=document.createElement('style');s.id=id;(document.head||document.documentElement).appendChild(s)}" +
        "else if(s.parentNode&&s!==s.parentNode.lastElementChild)s.parentNode.appendChild(s);if(s.textContent!==css)s.textContent=css}catch{}})()";

    internal static string BuildApplyScript(Dictionary<string, string?> patch)
    {
        var sSet = new JsonObject();
        var sUnset = new JsonArray();
        var uSet = new JsonObject();
        foreach (var (prefixed, canon) in patch)
        {
            if (!AllowedKey(prefixed)) continue;
            var name = prefixed[2..];
            if (IsUiKey(prefixed))
            {
                if (canon is null) { if (UiNumberKeySet.Contains(name)) uSet[name] = 0; }
                else
                {
                    try { uSet[name] = JsonNode.Parse(canon); }
                    catch (JsonException) { }
                }
            }
            else if (canon is null)
            {
                sUnset.Add(name);
            }
            else
            {
                try { sSet[name] = JsonNode.Parse(canon); }
                catch (JsonException) { }
            }
        }
        return $"window[Symbol.for({JsonSerializer.Serialize(BridgeSymbol)})]?.apply({sSet.ToJsonString(Relaxed)},{sUnset.ToJsonString(Relaxed)},{uSet.ToJsonString(Relaxed)})";
    }

    internal static string Script(Uri origin) => PageScript
        .Replace("@ORIGEM@", JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority)))
        .Replace("@SYM@", JsonSerializer.Serialize(BridgeSymbol))
        .Replace("@SKEYS@", JsonSerializer.Serialize(SettingsKeys))
        .Replace("@UKEYS@", JsonSerializer.Serialize(UiKeys))
        .Replace("@UNUM@", JsonSerializer.Serialize(UiNumberKeys))
        .Replace("@RPCTHEME@", JsonSerializer.Serialize(RpcThemeKeys));

    // (Orca 1.4.299): window.api methods with no web implementation are callable Proxies whose every
    // property (".bind" included) is another stub, and calling a stub returns a Promise. "v.bind(x)" therefore handed the
    // page a Promise instead of a function and crashed it ("Orca web hit a renderer error"). Always bind through the real
    // Function.prototype.bind (bindTo), never through the value's own ".bind".
    private const string PageScript = """
        (()=>{try{
        if(window.top!==window||location.origin!==@ORIGEM@)return;
        const K=Symbol.for(@SYM@);if(window[K])return;
        const web=window.chrome&&window.chrome.webview;if(!web)return;
        const post=web.postMessage.bind(web),say=m=>{try{post(JSON.stringify(m))}catch{}};
        const FB=Function.prototype.bind,bindTo=(f,t)=>Reflect.apply(FB,f,[t]);
        const S_KEYS=new Set(@SKEYS@),U_KEYS=new Set(@UKEYS@),U_NUM=new Set(@UNUM@),RPC_THEME=new Set(@RPCTHEME@);
        const uOk=(k,v)=>U_NUM.has(k)?(typeof v==='number'&&Number.isFinite(v)):(v!==undefined&&v!==null&&(typeof v==='boolean'||typeof v==='string'||typeof v==='object'));
        const S_STORE='orca.web.settings.v1',U_STORE='orca.web.ui.v1',ENV_STORE='orca.web.runtimeEnvironment.v1';
        const L=window.localStorage,P=Storage.prototype,put=P.setItem,get=P.getItem;
        const sListeners=new Set(),uListeners=new Set();
        const overlayS=Object.create(null),unsetS=new Set(),overlayU=Object.create(null);
        let lastUi=null,zoomLevel=0,on=false,applying=false,apiSeen=false,hiTimer=null,rawApi=null;

        const readJson=k=>{try{const r=get.call(L,k);if(!r)return null;const o=JSON.parse(r);return o&&typeof o==='object'&&!Array.isArray(o)?o:null}catch{return null}};
        const initU=readJson(U_STORE);
        if(initU){if(typeof initU.uiZoomLevel==='number'&&Number.isFinite(initU.uiZoomLevel))zoomLevel=initU.uiZoomLevel;if('activeView'in initU||'sidebarWidth'in initU)lastUi=initU}
        const setCssZoom=z=>{try{const f=Math.pow(1.2,Math.max(-3,Math.min(5,Number(z)||0)));document.documentElement.style.setProperty('--ui-zoom-factor',String(f))}catch{}};
        const writeSettings=(sMap,uArr)=>{const cur=readJson(S_STORE)||{};let ch=false;
          for(const k of Object.keys(sMap))if(JSON.stringify(cur[k])!==JSON.stringify(sMap[k])||!(k in cur)){cur[k]=sMap[k];ch=true}
          for(const k of uArr)if(k in cur){delete cur[k];ch=true}
          if(ch)try{put.call(L,S_STORE,JSON.stringify(cur))}catch{}};
        const writeUi=uMap=>{const cur=readJson(U_STORE);
          if(cur){let ch=false;const base={...cur};
            for(const k of Object.keys(uMap))if(JSON.stringify(base[k])!==JSON.stringify(uMap[k])||!(k in base)){base[k]=uMap[k];ch=true}
            if(ch)try{put.call(L,U_STORE,JSON.stringify(base))}catch{}}
          if(lastUi)lastUi={...lastUi,...uMap};else if(cur&&('activeView'in cur||'sidebarWidth'in cur))lastUi={...cur,...uMap}};
        const applySettingsOverlay=res=>{if(!res||typeof res!=='object')return res;const out={...res};
          for(const k of Object.keys(overlayS))out[k]=overlayS[k];for(const k of unsetS)delete out[k];return out};
        const applyUiOverlay=res=>{if(!res||typeof res!=='object')return res;const out={...res};
          for(const k of Object.keys(overlayU))out[k]=overlayU[k];
          if(typeof out.uiZoomLevel==='number'&&Number.isFinite(out.uiZoomLevel)){zoomLevel=out.uiZoomLevel;setCssZoom(zoomLevel)}
          return out};
        const forwardRpc=(api,patch)=>{if(!patch||!Object.keys(patch).length)return;try{
          const call=api&&api.runtimeEnvironments&&api.runtimeEnvironments.call;if(typeof call!=='function')return;
          const env=readJson(ENV_STORE),id=env&&typeof env.id==='string'?env.id.trim():'';if(!id)return;
          Promise.resolve(call({selector:id,method:'settings.update',params:patch,timeoutMs:15000})).catch(()=>{})}catch{}};
        const reportSettings=(api,updates)=>{if(applying||!updates||typeof updates!=='object')return;
          const sSet={},sUnset=[],rpc={};
          for(const k of Object.keys(updates)){if(!S_KEYS.has(k))continue;const v=updates[k];
            if(v===undefined){delete overlayS[k];unsetS.add(k);sUnset.push(k)}
            else{unsetS.delete(k);overlayS[k]=v;sSet[k]=v;if(RPC_THEME.has(k))rpc[k]=v}}
          if(on&&(Object.keys(sSet).length||sUnset.length))say({t:'set',s:sSet,u:sUnset});
          if(Object.keys(rpc).length)forwardRpc(api,rpc)};
        const reportUi=(api,updates)=>{if(applying||!updates||typeof updates!=='object')return;
          const uPatch={};
          for(const k of Object.keys(updates)){if(!U_KEYS.has(k))continue;const v=updates[k];
            if(uOk(k,v)){overlayU[k]=v;uPatch[k]=v;
              if(k==='uiZoomLevel'){zoomLevel=v;setCssZoom(v);try{if(typeof api?.ui?.setZoomLevel==='function')api.ui.setZoomLevel(v)}catch{}}}}
          if(Object.keys(uPatch).length){if(lastUi)lastUi={...lastUi,...uPatch};if(on)say({t:'ui',u:uPatch})}};
        const emitUi=uPatch=>{const cur=lastUi||readJson(U_STORE);
          const full=cur&&('activeView'in cur||'sidebarWidth'in cur)?{...cur,...uPatch}:null;
          if(!full)return;lastUi=full;for(const cb of[...uListeners])try{cb(full)}catch{}};

        const apiCache=new WeakMap();
        const wrapApi=raw=>{if(!raw||typeof raw!=='object')return raw;const hit=apiCache.get(raw);if(hit)return hit;
          let sP=null,uP=null;
          const p=new Proxy(raw,{get(target,prop,receiver){
            if(prop==='settings'){if(sP)return sP;const orig=Reflect.get(target,'settings',receiver);if(!orig||typeof orig!=='object')return orig;
              sP=new Proxy(orig,{get(st,sp){
                if(sp==='get')return async()=>applySettingsOverlay(await orig.get());
                if(sp==='getSync')return()=>applySettingsOverlay(orig.getSync());
                if(sp==='set')return async updates=>{reportSettings(raw,updates);const res=await orig.set(updates);return applySettingsOverlay(res)};
                if(sp==='onChanged')return cb=>{const un=typeof orig.onChanged==='function'?orig.onChanged(cb):()=>{};
                  if(typeof cb==='function')sListeners.add(cb);return()=>{if(typeof cb==='function')sListeners.delete(cb);try{un()}catch{}}};
                const v=Reflect.get(st,sp,st);return typeof v==='function'?bindTo(v,st):v}});
              return sP}
            if(prop==='ui'){if(uP)return uP;const orig=Reflect.get(target,'ui',receiver);if(!orig||typeof orig!=='object')return orig;
              uP=new Proxy(orig,{get(ut,up){
                if(up==='get')return async()=>{const res=await orig.get();const m=applyUiOverlay(res);
                  if(m&&typeof m==='object'&&('activeView'in m||'sidebarWidth'in m))lastUi=m;return m};
                if(up==='set')return async updates=>{reportUi(raw,updates);return await orig.set(updates)};
                if(up==='setWithAck')return async updates=>{reportUi(raw,updates);return await orig.setWithAck(updates)};
                if(up==='setPersistedUIWithAck')return(updates,...rest)=>{reportUi(raw,updates);return orig.setPersistedUIWithAck(updates,...rest)};
                if(up==='getZoomLevel')return()=>typeof overlayU.uiZoomLevel==='number'?overlayU.uiZoomLevel:(typeof orig.getZoomLevel==='function'?orig.getZoomLevel():zoomLevel);
                if(up==='setZoomLevel')return level=>{if(typeof orig.setZoomLevel==='function')orig.setZoomLevel(level);
                  if(!applying&&typeof level==='number'&&Number.isFinite(level)){zoomLevel=level;overlayU.uiZoomLevel=level;setCssZoom(level);if(on)say({t:'zoom',z:level})}};
                if(up==='onStateChanged')return cb=>{const un=typeof orig.onStateChanged==='function'?orig.onStateChanged(cb):()=>{};
                  if(typeof cb==='function')uListeners.add(cb);return()=>{if(typeof cb==='function')uListeners.delete(cb);try{un()}catch{}}};
                const v=Reflect.get(ut,up,ut);return typeof v==='function'?bindTo(v,ut):v}});
              return uP}
            return Reflect.get(target,prop,receiver)}});
          apiCache.set(raw,p);return p};

        rawApi=window.api;let wrappedApi=rawApi?wrapApi(rawApi):undefined;
        try{Object.defineProperty(window,'api',{configurable:true,enumerable:true,
          get(){return wrappedApi},
          set(v){rawApi=v;wrappedApi=v&&typeof v==='object'?wrapApi(v):v;if(wrappedApi&&!apiSeen){apiSeen=true;if(!on)say({t:'pronta'})}}})}
        catch{if(rawApi&&typeof rawApi==='object')wrappedApi=wrapApi(rawApi)}

        const apply=(sSet,sUnset,uSet)=>{applying=true;try{
          const sPatch={};let hasS=false;
          if(sSet&&typeof sSet==='object')for(const k of Object.keys(sSet))if(S_KEYS.has(k)){unsetS.delete(k);overlayS[k]=sSet[k];sPatch[k]=sSet[k];hasS=true}
          if(Array.isArray(sUnset))for(const k of sUnset)if(S_KEYS.has(k)){delete overlayS[k];unsetS.add(k);sPatch[k]=undefined;hasS=true}
          if(hasS){writeSettings(sSet||{},sUnset||[]);for(const cb of[...sListeners])try{cb(sPatch)}catch{}}
          if(uSet&&typeof uSet==='object'){const uPatch={};let hasU=false;
            for(const k of Object.keys(uSet))if(U_KEYS.has(k)){const v=uSet[k];
              if(uOk(k,v)){overlayU[k]=v;uPatch[k]=v;hasU=true;
                if(k==='uiZoomLevel'){zoomLevel=v;setCssZoom(v);try{if(typeof rawApi?.ui?.setZoomLevel==='function')rawApi.ui.setZoomLevel(v)}catch{}}}}
            if(hasU){writeUi(uPatch);emitUi(uPatch)}}
        }finally{applying=false}};

        const setZoom=level=>{if(typeof level!=='number'||!Number.isFinite(level))return;applying=true;try{
          zoomLevel=level;overlayU.uiZoomLevel=level;setCssZoom(level);
          try{if(typeof rawApi?.ui?.setZoomLevel==='function')rawApi.ui.setZoomLevel(level)}catch{}
          const uPatch={uiZoomLevel:level};writeUi(uPatch);emitUi(uPatch);
        }finally{applying=false}};

        Object.defineProperty(window,K,{value:Object.freeze({apply,setZoom,liga:()=>{on=true;if(hiTimer){clearTimeout(hiTimer);hiTimer=null}}})});
        const start=()=>{let left=120;const hi=()=>{if(on||--left<0)return;say({t:'pronta'});hiTimer=setTimeout(hi,1500)};hi()};
        document.readyState==='loading'?document.addEventListener('DOMContentLoaded',start,{once:true}):start();
        }catch{}})()
        """;
}

/// <summary>
/// Orca inside the Central: the official "Orca Web" page the Orca app serves, in a WebView2 of its own
/// (central-orca). Like the T3 tab: a state screen until the app answers, the page stays on its own origin, links leave
/// for the system browser, and the page closes when that Orca instance ends. The first time, the page is paired with
/// Orca's own "orca pair" (the browser keeps its device key, so it happens once).
/// </summary>
internal sealed class CentralOrcaHost : Panel
{
    private const string Bridge = "window[Symbol.for('" + CentralOrcaSync.BridgeSymbol + "')]";

    private readonly Panel _state = new() { Dock = DockStyle.Fill };
    private readonly Label _title = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _message = new() { AutoSize = false, TextAlign = ContentAlignment.TopCenter };
    private readonly PillButton _open = CentralT3Host.Pill("Abrir o Orca"), _retry = CentralT3Host.Pill("Verificar de novo"), _download = CentralT3Host.Pill("Baixar o Orca");
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 3000 };
    private readonly CancellationTokenSource _closing = new();
    private readonly Queue<DateTime> _falls = new();
    private readonly List<FileSystemWatcher> _syncWatchers = [];
    private FileSystemWatcher? _profileWatcher;
    private string? _watchedProfileDir;
    private System.Windows.Forms.Timer? _syncSoon;
    private Dictionary<string, CentralOrcaSync.Entry> _central = new(StringComparer.Ordinal);
    private Dictionary<string, string?>? _baseline;
    private (long DbLen, long DbTicks, long WalLen, long WalTicks, long ShmTicks, long AppTicks) _lastStamps;
    private string? _lastThemeCss;
    private long _lastDbPollTicks;
    private int _syncPage = -1;
    private bool _applyingZoom;
    private double _lastZoomAppliedFactor = 1.0;
    private WebView2? _view;
    private CentralOrcaDiscovery.OrcaFound? _found;
    private Task? _attempt;
    private int _generation, _paired = -1;
    private bool _checking;
    private DateTime _watched;
    private float _s = 1;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string ProfileRoot { get; init; } = Path.Combine(ClaudeIntegration.DataDirectory, "central-orca");
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? SyncFolder { get; init; } = Path.Combine(ClaudeIntegration.DataDirectory, "central-orca-sync");
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string OrcaUserDataDir { get; init; } = CentralOrcaDiscovery.UserDataFolder;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<CancellationToken, Task<CentralOrcaDiscovery.OrcaFound>>? Finder { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<CentralOrcaDiscovery.OrcaFound, bool>? StillAlive { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool AutoPair { get; init; } = true;
    internal bool HasPage => _view is not null;

    private string AppSide => Path.Combine(SyncFolder!, "sincronia-app.json");
    private string CentralSide => Path.Combine(SyncFolder!, "sincronia-central.json");
    private string BaselineFile => Path.Combine(SyncFolder!, "sincronia-baseline.json");

    public CentralOrcaHost()
    {
        BackColor = Theme.Modern ? Theme.ModernBg : Theme.Skin(Color.FromArgb(9, 11, 19));
        _state.BackColor = BackColor;
        _title.ForeColor = Theme.Modern ? Theme.ModernText : Theme.Text;
        _message.ForeColor = Theme.Modern ? Theme.ModernDim : Theme.TextDim;
        _state.Controls.AddRange([_title, _message, _open, _retry, _download]);
        _state.Resize += (_, _) => LayoutState();
        Controls.Add(_state);
        _open.Click += (_, _) => OpenDesktop();
        _retry.Click += (_, _) => _ = ConnectAsync();
        _download.Click += (_, _) => OpenOutside(CentralOrcaDiscovery.DownloadUrl);
        _watch.Tick += (_, _) => { if (InSight || DateTime.UtcNow - _watched >= TimeSpan.FromSeconds(15)) _ = WatchAsync(); };
        ShowState("Procurando o Orca…", "Conferindo se o app do Orca está aberto neste computador.", busy: true);
    }

    private bool Gone => IsDisposed || _closing.IsCancellationRequested;
    private bool InSight => Visible && FindForm() is { WindowState: not FormWindowState.Minimized };

    internal void Fit(float scale) { if (scale == _s) return; _s = scale; LayoutState(); }

    private void LayoutState()
    {
        int P(float v) => (int)Math.Round(v * _s);
        var width = Math.Min(_state.Width - P(40), P(480));
        var x = (_state.Width - width) / 2;
        var buttons = new[] { _open, _retry, _download }.Where(b => b.Visible).ToArray();
        var h = P(38);
        var block = P(34) + P(14) + P(60) + P(20) + buttons.Length * (h + P(8));
        var y = Math.Max(P(20), (_state.Height - block) / 2);
        _title.Font = Theme.Font(Theme.Modern ? "display" : "mono", 20f * _s, FontStyle.Bold);
        _message.Font = Theme.Modern ? new Font("Segoe UI", 13f * _s, GraphicsUnit.Pixel) : Theme.Font("mono", 13f * _s);
        _title.SetBounds(x, y, width, P(34));
        _message.SetBounds(x, y + P(48), width, P(60));
        var by = y + P(48) + P(60) + P(20);
        foreach (var b in buttons)
        {
            b.Font = Theme.Font(Theme.Modern ? "display" : "mono", 13.5f * _s, FontStyle.Bold);
            b.SetBounds(x + P(40), by, width - P(80), h);
            by += h + P(8);
        }
    }

    private void ShowState(string title, string message, bool busy = false, bool canOpen = false, bool canDownload = false)
    {
        _title.Text = title;
        _message.Text = message;
        _open.Visible = canOpen && !busy;
        _retry.Visible = !busy;
        _download.Visible = canDownload && !busy;
        _state.Visible = true;
        _state.BringToFront();
        LayoutState();
    }

    internal void Activate()
    {
        if (_view is not null || _attempt is { IsCompleted: false }) return;
        _ = ConnectAsync();
    }

    internal void FocusPage() { if (_view is { Visible: true } v) v.Focus(); }

    private Task ConnectAsync(bool quiet = false)
    {
        if (_attempt is { IsCompleted: false } running) return running;
        return _attempt = ConnectCoreAsync(quiet);
    }

    private async Task ConnectCoreAsync(bool quiet)
    {
        if (Gone) return;
        if (_view is null && !quiet) ShowState("Procurando o Orca…", "Conferindo se o app do Orca está aberto neste computador.", busy: true);
        CentralOrcaDiscovery.OrcaFound found;
        try
        {
            var token = _closing.Token;
            found = Finder is { } f ? await f(token) : await Task.Run(() => CentralOrcaDiscovery.FindAsync(token));
        }
        catch (OperationCanceledException) { return; }
        if (Gone) return;
        try
        {
            var diag = Path.Combine(Path.GetDirectoryName(CentralOrcaDiscovery.RemoteFile)!, "orca-conexao.txt");
            File.WriteAllText(diag, $"{DateTime.Now:dd/MM HH:mm:ss} {found.State} {found.Origin} remoto={File.Exists(CentralOrcaDiscovery.RemoteFile)} {found.Detail}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (found.State != CentralOrcaDiscovery.OrcaState.Ready || found.Origin is null)
        {
            DropView();
            _found = null;
            var installed = Finder is not null || CentralOrcaDiscovery.Installed;
            var (title, message) = found.State switch
            {
                CentralOrcaDiscovery.OrcaState.NotInstalled => ("Orca não encontrado", "Instale o Orca para usar seus agentes e worktrees aqui dentro."),
                CentralOrcaDiscovery.OrcaState.NotRunning => ("O Orca está fechado", "Abra o app do Orca; a Central se conecta a ele sozinha."),
                _ => ("Não deu para conectar ao Orca", found.Detail)
            };
            ShowState(title, message, canOpen: installed, canDownload: !installed);
            if (installed) _watch.Start();
            return;
        }
        if (_found is not { } old || old.Origin != found.Origin || old.Pid != found.Pid || old.RuntimeId != found.RuntimeId) DropView();
        _found = found;
        if (_view is null) await OpenViewAsync(found);
        if (!Gone) _watch.Start();
    }

    private async Task WatchAsync()
    {
        if (Gone || _checking) return;
        _checking = true;
        _watched = DateTime.UtcNow;
        try
        {
            if (_found is { } found)
            {
                var same = found.Pid == -1 && StillAlive is null
                    ? CentralOrcaDiscovery.ReadRemote() is { } rm && rm.Origin == found.Origin && await CentralOrcaDiscovery.RemoteAnswersAsync(found.Origin!, _closing.Token)
                    : await Task.Run(() => StillAlive is { } check ? check(found) : CentralOrcaDiscovery.Alive(found.Pid) && SameRuntime(found));
                if (Gone || !ReferenceEquals(_found, found)) return;
                if (same)
                {
                    if (InSight) FollowSync(forceDb: false);
                    return;
                }
                DropView();
                _found = null;
                ShowState("O Orca fechou ou mudou", "A página foi fechada. Assim que o Orca estiver aberto de novo, a Central volta sozinha.", canOpen: Finder is not null || CentralOrcaDiscovery.Installed);
                _watch.Start();
                return;
            }
            if (_attempt is not { IsCompleted: false } && (Finder is not null || File.Exists(CentralOrcaDiscovery.RuntimeFile) || File.Exists(CentralOrcaDiscovery.RemoteFile))) await ConnectAsync(quiet: true);
        }
        finally { _checking = false; }
    }

    private static bool SameRuntime(CentralOrcaDiscovery.OrcaFound found)
    {
        try
        {
            using var stream = new FileStream(CentralOrcaDiscovery.RuntimeFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return CentralOrcaDiscovery.ReadRuntime(reader.ReadToEnd()) is { } r && r.Pid == found.Pid && r.Id == found.RuntimeId && r.Port == found.Origin!.Port;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }   // being written: the next look decides
    }

    private async Task OpenViewAsync(CentralOrcaDiscovery.OrcaFound found)
    {
        var generation = ++_generation;
        var origin = found.Origin!;
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor, Visible = false };
        view.GotFocus += (_, _) => AppMenu.DismissActiveForWebViewFocus();
        view.ZoomFactorChanged += (_, _) => OnNativeZoomChanged(view, generation);
        Controls.Add(view);
        _view = view;
        bool Alive() => !Gone && generation == _generation;
        try
        {
            // A remote Orca (VPS on Tailscale) is the one other address this page may reach besides this computer.
            var args = origin.IsLoopback ? CentralT3Policy.BrowserArguments
                : CentralT3Policy.BrowserArguments.Replace("EXCLUDE 127.0.0.1", "EXCLUDE 127.0.0.1 , EXCLUDE " + origin.Host, StringComparison.Ordinal);
            var env = await CoreWebView2Environment.CreateAsync(null, ProfileRoot, new CoreWebView2EnvironmentOptions(args));
            if (!Alive()) return;
            await view.EnsureCoreWebView2Async(env);
            if (!Alive() || view.CoreWebView2 is not { } core) return;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsWebMessageEnabled = true;
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
                BeginInvoke(() => Fell(generation));
            };
            ListenSync(core, origin, generation);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Policy.NoBlankWindow);
            if (!Alive()) return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralOrcaSync.Script(origin));
            if (!Alive()) return;
            core.PermissionRequested += (_, e) =>
            {
                e.State = CentralT3Policy.MayUse(origin, e.Uri, e.PermissionKind) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                e.SavesInProfile = false;
            };
            core.NavigationStarting += (_, e) =>
            {
                if (CentralT3Discovery.SameOrigin(origin, e.Uri)) return;
                e.Cancel = true;
                if (e.IsUserInitiated && !e.IsRedirected && CentralT3Policy.MayOpenOutside(origin, e.Uri)) OpenOutside(e.Uri);
            };
            core.FrameNavigationStarting += (_, e) =>
            {
                if (!CentralT3Discovery.SameOrigin(origin, e.Uri) && !e.Uri.StartsWith("about:", StringComparison.Ordinal)) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;   // never a second browser window: links leave for the system browser
                if (e.IsUserInitiated && CentralT3Policy.MayOpenOutside(origin, e.Uri)) OpenOutside(e.Uri);
            };
            var shown = false;
            core.NavigationCompleted += async (_, e) =>
            {
                if (!Alive()) return;
                if (!e.IsSuccess)
                {
                    if (shown || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    DropView();
                    _found = null;
                    ShowState("O Orca não carregou", "O app respondeu, mas a página não abriu. A Central tenta de novo sozinha.");
                    _watch.Start();
                    return;
                }
                shown = true;
                view.Visible = true;
                view.BringToFront();
                _state.Visible = false;
                await PairIfNeededAsync(core, origin, generation);
            };
            core.Navigate(origin.AbsoluteUri);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotImplementedException or WebView2RuntimeNotFoundException)
        {
            if (generation != _generation) return;
            DropView();
            _found = null;
            if (Gone) return;
            var noRuntime = ex is WebView2RuntimeNotFoundException;
            ShowState("O navegador embutido não abriu", noRuntime ? "Instale o \"Microsoft Edge WebView2 Runtime\" e tente de novo." : "A Central tenta de novo sozinha.");
            if (!noRuntime) _watch.Start();
        }
    }

    /// <summary>A page that has never been paired asks Orca for a link once per page; a paired one keeps its own.</summary>
    private async Task PairIfNeededAsync(CoreWebView2 core, Uri origin, int generation)
    {
        if (!AutoPair || _paired == generation) return;
        try
        {
            // A remote page (VPS) falls back to "this computer" (127.0.0.1) on its own; it counts as paired only when the
            // saved environment points at the remote machine itself.
            var remote = CentralOrcaDiscovery.ReadRemote() is { } rm && rm.Origin == origin;
            var stored = await core.ExecuteScriptAsync(remote
                ? $"(window.localStorage.getItem('orca.web.runtimeEnvironment.v1')||'').includes({JsonSerializer.Serialize(origin.Host)})"
                : "window.localStorage.getItem('orca.web.runtimeEnvironment.v1')!==null");
            if (Gone || generation != _generation || stored == "true") return;
            _paired = generation;
            var link = await CentralOrcaDiscovery.PairingLinkAsync(origin, _closing.Token);
            if (Gone || generation != _generation || link is null) return;
            core.Navigate(link);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or OperationCanceledException or IOException or System.ComponentModel.Win32Exception) { }
    }

    private void ListenSync(CoreWebView2 core, Uri origin, int generation)
    {
        core.WebMessageReceived += (_, e) =>
        {
            if (Gone || generation != _generation || !CentralT3Discovery.SameOrigin(origin, e.Source)) return;
            string text;
            try { text = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (text.Length > CentralOrcaSync.MaxValue * 4) return;
            try
            {
                using var doc = JsonDocument.Parse(text);
                HeardSync(core, doc.RootElement, generation);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        };
    }

    private void HeardSync(CoreWebView2 core, JsonElement m, int generation)
    {
        if (!m.TryGetProperty("t", out var typeProp) || typeProp.ValueKind != JsonValueKind.String) return;
        switch (typeProp.GetString())
        {
            case "pronta":
                if (SyncFolder is null) return;
                StartSync();
                TakeAllSync(core, generation);
                break;
            case "set":
                if (SyncFolder is null || _syncPage != generation) return;
                var sChanges = new List<(string Key, bool Present, JsonNode? Node)>();
                if (m.TryGetProperty("s", out var sObj) && sObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in sObj.EnumerateObject())
                        sChanges.Add(("s:" + p.Name, true, JsonNode.Parse(p.Value.GetRawText())));
                }
                if (m.TryGetProperty("u", out var uArr) && uArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in uArr.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { } name)
                            sChanges.Add(("s:" + name, false, null));
                }
                KeepBatch(sChanges, applyZoom: false);
                break;
            case "ui":
                if (SyncFolder is null || _syncPage != generation) return;
                if (m.TryGetProperty("u", out var uiObj) && uiObj.ValueKind == JsonValueKind.Object)
                {
                    var uChanges = new List<(string Key, bool Present, JsonNode? Node)>();
                    foreach (var p in uiObj.EnumerateObject())
                        uChanges.Add(("u:" + p.Name, true, JsonNode.Parse(p.Value.GetRawText())));
                    KeepBatch(uChanges, applyZoom: true);
                }
                break;
            case "zoom":
                if (SyncFolder is null || _syncPage != generation) return;
                if (m.TryGetProperty("z", out var zProp) && zProp.ValueKind == JsonValueKind.Number)
                    KeepBatch([("u:uiZoomLevel", true, JsonNode.Parse(zProp.GetRawText()))], applyZoom: true);
                break;
        }
    }

    private void StartSync()
    {
        if (_syncSoon is not null || SyncFolder is null) return;
        _syncSoon = new System.Windows.Forms.Timer { Interval = 150 };
        _syncSoon.Tick += (_, _) =>
        {
            _syncSoon?.Stop();
            FollowSync(forceDb: true);
        };
        try
        {
            Directory.CreateDirectory(SyncFolder);
            WatchFile(SyncFolder, "sincronia-app.json");
            WatchFile(OrcaUserDataDir, "orca-profile-index.json");
            EnsureProfileWatcher(CentralOrcaDiscovery.ResolveProfileDatabase(OrcaUserDataDir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void WatchFile(string dir, string filter)
    {
        if (!Directory.Exists(dir)) return;
        var watcher = new FileSystemWatcher(dir, filter)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            SynchronizingObject = this
        };
        void Soon() { if (Gone || _syncSoon is null) return; _syncSoon.Stop(); _syncSoon.Start(); }
        watcher.Changed += (_, _) => Soon();
        watcher.Created += (_, _) => Soon();
        watcher.Renamed += (_, _) => Soon();
        watcher.EnableRaisingEvents = true;
        _syncWatchers.Add(watcher);
    }

    private void EnsureProfileWatcher(string? dbPath)
    {
        var dir = dbPath is null ? null : Path.GetDirectoryName(dbPath);
        if (dir is null || string.Equals(dir, _watchedProfileDir, StringComparison.OrdinalIgnoreCase) && _profileWatcher is not null) return;
        _profileWatcher?.Dispose();
        _profileWatcher = null;
        _watchedProfileDir = null;
        if (!Directory.Exists(dir)) return;
        try
        {
            var watcher = new FileSystemWatcher(dir, "profile-state.db*")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                SynchronizingObject = this
            };
            void Soon() { if (Gone || _syncSoon is null) return; _syncSoon.Stop(); _syncSoon.Start(); }
            watcher.Changed += (_, _) => Soon();
            watcher.Created += (_, _) => Soon();
            watcher.Renamed += (_, _) => Soon();
            watcher.EnableRaisingEvents = true;
            _profileWatcher = watcher;
            _watchedProfileDir = dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void StopSync()
    {
        foreach (var watcher in _syncWatchers) watcher.Dispose();
        _syncWatchers.Clear();
        _profileWatcher?.Dispose();
        _profileWatcher = null;
        _watchedProfileDir = null;
        _syncSoon?.Dispose();
        _syncSoon = null;
        _syncPage = -1;
    }

    private (long DbLen, long DbTicks, long WalLen, long WalTicks, long ShmTicks, long AppTicks) CaptureStamps(string? dbPath)
    {
        static (long Len, long Ticks) Info(string? p)
        {
            if (string.IsNullOrEmpty(p)) return (-1, 0);
            try { var fi = new FileInfo(p); return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : (-1, 0); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (-1, 0); }
        }
        var db = Info(dbPath);
        var wal = Info(dbPath is null ? null : dbPath + "-wal");
        var shm = Info(dbPath is null ? null : dbPath + "-shm");
        var app = Info(SyncFolder is null ? null : AppSide);
        return (db.Len, db.Ticks, wal.Len, wal.Ticks, shm.Ticks, app.Ticks);
    }

    private void TakeAllSync(CoreWebView2 core, int generation)
    {
        if (SyncFolder is null || Gone || generation != _generation) return;
        var dbPath = CentralOrcaDiscovery.ResolveProfileDatabase(OrcaUserDataDir);
        EnsureProfileWatcher(dbPath);
        var desktopDb = CentralOrcaSync.ReadProfileDb(dbPath);
        var appSide = CentralOrcaSync.ReadEntries(ReadText(AppSide));
        _baseline = CentralOrcaSync.ReadBaseline(ReadText(BaselineFile));
        _central = CentralOrcaSync.ReadEntries(ReadText(CentralSide));
        var res = CentralOrcaSync.Reconcile(desktopDb, appSide, _central, _baseline, initialHydration: true, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _baseline = res.Baseline;
        _central = res.Central;
        if (res.BaselineChanged) WriteText(BaselineFile, CentralOrcaSync.WriteBaseline(_baseline));
        if (res.CentralChanged) WriteText(CentralSide, CentralOrcaSync.WriteEntries(_central));
        if (res.ToWeb.Count > 0) ApplyToPage(core, res.ToWeb);
        _lastThemeCss = null;
        ApplyPluginTheme(core);
        Tell(core, $"{Bridge}?.liga()");
        _syncPage = generation;
        _lastStamps = CaptureStamps(dbPath);
        _lastDbPollTicks = Environment.TickCount64;
    }

    private void FollowSync(bool forceDb)
    {
        if (SyncFolder is null || Gone || _syncPage != _generation || _view?.CoreWebView2 is not { } core) return;
        var dbPath = CentralOrcaDiscovery.ResolveProfileDatabase(OrcaUserDataDir);
        EnsureProfileWatcher(dbPath);
        var stamps = CaptureStamps(dbPath);
        var ticks = Environment.TickCount64;
        if (!forceDb && stamps == _lastStamps && ticks - _lastDbPollTicks < 5000) return;
        _lastStamps = stamps;
        _lastDbPollTicks = ticks;

        var desktopDb = CentralOrcaSync.ReadProfileDb(dbPath);
        var appSide = CentralOrcaSync.ReadEntries(ReadText(AppSide));
        var res = CentralOrcaSync.Reconcile(desktopDb, appSide, _central, _baseline, initialHydration: false, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _baseline = res.Baseline;
        _central = res.Central;
        if (res.BaselineChanged) WriteText(BaselineFile, CentralOrcaSync.WriteBaseline(_baseline));
        if (res.CentralChanged) WriteText(CentralSide, CentralOrcaSync.WriteEntries(_central));
        if (res.ToWeb.Count > 0) ApplyToPage(core, res.ToWeb);
        ApplyPluginTheme(core);
    }

    /// <summary>The desktop's plugin app theme painted on the page (Orca Web cannot load plugins itself).</summary>
    private void ApplyPluginTheme(CoreWebView2 core)
    {
        // Orca Web resets plugin themes it cannot load back to null, so the desktop value (baseline) leads here.
        string? Pick(string k) =>
            _baseline is not null && _baseline.TryGetValue(k, out var b) && b is not null && b != "null" ? b
            : _central.TryGetValue(k, out var c) ? c.Value : null;
        var theme = Pick("s:theme");
        var key = theme == "\"light\"" ? "s:pluginAppThemeLight" : "s:pluginAppThemeDark";
        var themeRef = Pick(key);
        if (themeRef is null || themeRef == "null") themeRef = Pick("s:pluginAppTheme");
        var css = CentralOrcaSync.PluginThemeCss(themeRef, Path.Combine(OrcaUserDataDir, "plugins")) ?? "";
        if (css == _lastThemeCss) return;
        _lastThemeCss = css;
        Tell(core, CentralOrcaSync.BuildThemeScript(css));
    }

    private void ApplyToPage(CoreWebView2 core, Dictionary<string, string?> patch)
    {
        if (patch.TryGetValue("u:uiZoomLevel", out var zRaw))
        {
            double level = 0;
            if (zRaw is not null && zRaw != "null")
                _ = double.TryParse(zRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out level);
            ApplyZoomFactor(level);
        }
        Tell(core, CentralOrcaSync.BuildApplyScript(patch));
    }

    private void KeepBatch(IEnumerable<(string Key, bool Present, JsonNode? Node)> changes, bool applyZoom)
    {
        if (SyncFolder is null || _syncPage != _generation) return;
        var changed = false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (key, present, node) in changes)
        {
            if (!CentralOrcaSync.TryNormalize(key, present, node, out var canon)) continue;
            // The web page cannot load desktop plugins and clears a plugin theme on its own: not a user edit.
            if (key.StartsWith("s:pluginAppTheme", StringComparison.Ordinal) && (canon is null || canon == "null")
                && _central.TryGetValue(key, out var was) && was.Value is { } wv && wv.StartsWith("\"plugin:", StringComparison.Ordinal))
                continue;
            if (applyZoom && key == "u:uiZoomLevel")
            {
                double level = 0;
                if (canon is not null) _ = double.TryParse(canon, NumberStyles.Float, CultureInfo.InvariantCulture, out level);
                ApplyZoomFactor(level);
            }
            if (_central.TryGetValue(key, out var prev) && string.Equals(prev.Value, canon, StringComparison.Ordinal))
                continue;
            var time = prev.Time > 0 ? Math.Max(now, prev.Time + 1) : now;
            _central[key] = new CentralOrcaSync.Entry(canon, time);
            changed = true;
        }
        if (changed) WriteText(CentralSide, CentralOrcaSync.WriteEntries(_central));
    }

    private void ApplyZoomFactor(double level)
    {
        if (_view is not { IsDisposed: false } view) return;
        var target = CentralOrcaSync.ZoomFactorFromLevel(level);
        if (Math.Abs(view.ZoomFactor - target) < 0.002) return;
        _lastZoomAppliedFactor = target;
        _applyingZoom = true;
        try { view.ZoomFactor = target; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        finally { _applyingZoom = false; }
    }

    private void OnNativeZoomChanged(WebView2 view, int generation)
    {
        if (Gone || generation != _generation || _applyingZoom || _syncPage != generation) return;
        var factor = view.ZoomFactor;
        if (Math.Abs(factor - _lastZoomAppliedFactor) < 0.002) return;
        _lastZoomAppliedFactor = factor;
        var level = CentralOrcaSync.ZoomLevelFromFactor(factor);
        var canon = CentralOrcaSync.FormatNumber(level);
        KeepBatch([("u:uiZoomLevel", true, JsonValue.Create(level))], applyZoom: false);
        if (view.CoreWebView2 is { } core)
            Tell(core, $"{Bridge}?.setZoom({canon})");
    }

    private static void Tell(CoreWebView2 core, string script)
    {
        try { _ = core.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    private static string? ReadText(string file)
    {
        for (var left = 3; left > 0; left--)
        {
            try
            {
                if (new FileInfo(file) is not { Exists: true, Length: <= CentralOrcaSync.MaxFileBytes }) return null;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(20); }
        }
        return null;
    }

    private static bool WriteText(string file, string text)
    {
        var temp = file + "." + Environment.ProcessId + ".qd.tmp";
        for (var left = 4; left > 0; left--)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                File.Move(temp, file, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(25); }
        }
        return false;
    }

    private void Fell(int generation)
    {
        if (Gone || generation != _generation) return;
        DropView();
        _found = null;
        var now = DateTime.UtcNow;
        while (_falls.Count > 0 && now - _falls.Peek() > TimeSpan.FromMinutes(1)) _falls.Dequeue();
        _falls.Enqueue(now);
        var again = _falls.Count <= 3;
        ShowState("A página do Orca parou", again ? "A Central abre de novo sozinha." : "Clique em Verificar de novo.");
        if (again) _ = ConnectAsync(quiet: true);
    }

    private void OpenDesktop()
    {
        var exe = CentralOrcaDiscovery.DesktopExe;
        if (!File.Exists(exe)) return;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return; }
        ShowState("Abrindo o Orca…", "A Central se conecta assim que o app estiver pronto.", busy: true);
        _retry.Visible = true;
        LayoutState();
        _watch.Start();
    }

    private static void OpenOutside(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void DropView()
    {
        _generation++;
        _watch.Stop();
        StopSync();
        if (_view is not { } view) return;
        _view = null;
        Controls.Remove(view);
        try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing.Cancel();
            DropView();
            _watch.Dispose();
            _closing.Dispose();
        }
        base.Dispose(disposing);
    }

    private static readonly Lazy<Image?> AppIcon = new(() =>
    {
        try
        {
            if (!File.Exists(CentralOrcaDiscovery.DesktopExe)) return null;
            using var icon = Icon.ExtractAssociatedIcon(CentralOrcaDiscovery.DesktopExe);
            return icon?.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException) { return null; }
    });

    internal WebView2? ViewForTests => _view;

    internal void NotifyNativeZoomForTests(double factor)
    {
        if (_view is not { IsDisposed: false } view) return;
        view.ZoomFactor = factor;
        OnNativeZoomChanged(view, _generation);
    }

    /// <summary>Orca's own app icon when installed; else a quiet "O" tile.</summary>
    internal static void PaintIcon(Graphics g, RectangleF box) => PaintIcon(g, box, null, null);

    /// <summary>Draws Orca's icon rounded to match the top bar, optionally dimmed/monochrome when hidden.</summary>
    internal static void PaintIcon(Graphics g, RectangleF box, float? gray, float? cornerRadius = null)
    {
        var r = cornerRadius ?? Math.Min(5f, box.Width * 0.28f);
        if (AppIcon.Value is { } icon)
        {
            CreativeLogos.DrawRounded(g, icon, box, r, gray);
            return;
        }
        using var tile = Theme.Rounded(box, r);
        var bg = gray is { } level ? Color.FromArgb((int)Math.Clamp(34 * level, 12, 60), (int)Math.Clamp(36 * level, 12, 60), (int)Math.Clamp(40 * level, 14, 65)) : Color.FromArgb(18, 18, 20);
        using (var fill = new SolidBrush(bg)) g.FillPath(fill, tile);
        var fg = gray is { } fgLevel ? Color.FromArgb((int)Math.Clamp(235 * fgLevel, 110, 240), Color.White) : Color.White;
        using var ink = new SolidBrush(fg);
        using var font = new Font("Segoe UI", box.Height * 0.52f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("O", font, ink, box, format);
    }
}

/// <summary>The Central's side of the Orca tab: shown when Orca is installed, beside T3.</summary>
internal sealed partial class CentralForm
{
    public const string OrcaId = "orca";
    private CentralOrcaHost? _orcaHost;
    internal CentralOrcaHost? OrcaHostForTests => _orcaHost;

    /// <summary>Where the Orca page keeps its pairing; a check sets a throwaway folder.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? OrcaProfileRoot { get; set; }

    private void ShowOrca()
    {
        LandFloat();
        if (_orcaHost is null)
        {
            _orcaHost = OrcaProfileRoot is { } root
                ? new CentralOrcaHost { Dock = DockStyle.Fill, Visible = false, ProfileRoot = root, SyncFolder = Path.Combine(root, "sync") }
                : new CentralOrcaHost { Dock = DockStyle.Fill, Visible = false };
            _host.Controls.Add(_orcaHost);
            FormClosed += (_, _) => _orcaHost?.Dispose();
        }
        if (_failure is not null) _host.Controls.Remove(_failure);
        _orcaHost.Fit(_s);
        _orcaHost.Visible = true;
        _orcaHost.BringToFront();
        _orcaHost.Activate();
        if (!_strip.AddressFocused) _orcaHost.FocusPage();
        if (_t3Host is not null) _t3Host.Visible = false;
        foreach (var other in _tabs) if (other.View is { } v) v.Visible = false;
        if (_arsenal?.View is { } arsenalView) arsenalView.Visible = false;
        _habblaud?.Put(false);
    }
}

/// <summary>What needs no window and no Orca running.</summary>
internal static class CentralOrcaChecks
{
    private static bool PluginThemeCssCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), "qd-orca-tema-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "local.teste", "v1");
            Directory.CreateDirectory(Path.Combine(dir, "themes"));
            File.WriteAllText(Path.Combine(root, "local.teste", "current"), "v1");
            File.WriteAllText(Path.Combine(dir, "orca-plugin.json"), """{"contributes":{"themes":[{"id":"t-dark","path":"themes/dark.json"},{"id":"fora","path":"../../x.json"}]}}""");
            File.WriteAllText(Path.Combine(dir, "themes", "dark.json"), """{"tokens":{"--background":"#0c0c0e","--primary":"#ff8a1f","--x":"url(javascript:alert(1))","bad":"#fff","--y":"red;}body{display:none"}}""");
            var css = CentralOrcaSync.PluginThemeCss("\"plugin:local.teste/t-dark\"", root);
            return css is not null && css.Contains("--background:#0c0c0e!important") && css.Contains("--primary:#ff8a1f!important")
                && !css.Contains("javascript") && !css.Contains("bad") && !css.Contains("display:none")
                && CentralOrcaSync.PluginThemeCss("\"plugin:local.teste/fora\"", root) is null
                && CentralOrcaSync.PluginThemeCss("\"plugin:../x/t-dark\"", root) is null
                && CentralOrcaSync.PluginThemeCss("\"Builtin Dark\"", root) is null
                && CentralOrcaSync.PluginThemeCss("null", root) is null;
        }
        catch { return false; }
    }

    internal static IEnumerable<(string, bool)> Run()
    {
        var o = new Uri("http://127.0.0.1:6768/");
        var file = """{"runtimeId":"r1","pid":42,"transports":[{"kind":"named-pipe","endpoint":"\\\\.\\pipe\\x"},{"kind":"websocket","endpoint":"ws://0.0.0.0:6768"}],"authToken":"segredo"}""";
        yield return ("Orca: lê processo e porta do registro (rede ou só este PC)", CentralOrcaDiscovery.ReadRuntime(file) is { Pid: 42, Port: 6768, Id: "r1" }
            && CentralOrcaDiscovery.ReadRuntime(file.Replace("0.0.0.0", "127.0.0.1")) is { Port: 6768 });
        yield return ("Orca: registro de outra máquina ou quebrado é recusado", CentralOrcaDiscovery.ReadRuntime(file.Replace("0.0.0.0", "192.168.0.9")) is null
            && CentralOrcaDiscovery.ReadRuntime("{") is null && CentralOrcaDiscovery.ReadRuntime("""{"pid":0,"transports":[]}""") is null);
        string Pair(string url) => "{\"ok\":true,\"result\":{\"webClientUrl\":\"" + url + "\"}}";
        yield return ("Orca: o pareamento só vai para a própria página, no fragmento", CentralOrcaDiscovery.WebLink(o, Pair("http://192.168.0.5:6768/web-index.html#abcdef")) == "http://127.0.0.1:6768/web-index.html#abcdef");
        yield return ("Orca: link de outra porta, com query ou sem código é recusado",
            CentralOrcaDiscovery.WebLink(o, Pair("http://127.0.0.1:9999/web-index.html#abc")) is null
            && CentralOrcaDiscovery.WebLink(o, Pair("http://127.0.0.1:6768/web-index.html?code=abc")) is null
            && CentralOrcaDiscovery.WebLink(o, Pair("https://127.0.0.1:6768/web-index.html#abc")) is null
            && CentralOrcaDiscovery.WebLink(o, Pair("http://127.0.0.1:6768/web-index.html")) is null
            && CentralOrcaDiscovery.WebLink(o, Pair("http://evil.test:6768/x#abc")) is null);
        var before = CentralSettings.OrcaInstalled;
        var beforeHabblaud = CentralSettings.HabblaudInstalled;
        try
        {
            CentralSettings.OrcaInstalled = () => true;
            var fresh = new CentralSettings { Volatile = true, T3Adopted = true };
            var ordered = new CentralSettings { Volatile = true, T3Adopted = true, TabOrder = ["extra-x", "t3"] };
            yield return ("Orca: com o Orca instalado, a aba vem logo depois do T3", fresh.StartupTabs().Select(t => t.Id).Take(2).SequenceEqual(["t3", "orca"])
                && ordered.OrderedTabs().Select(t => t.Id).SkipWhile(id => id != "t3").Take(2).SequenceEqual(["t3", "orca"]));
            var hidden = new CentralSettings { Volatile = true, T3Adopted = true, HiddenTabs = ["orca"] };
            yield return ("Orca: escondida nas Configurações, não abre", hidden.StartupTabs().All(t => t.Id != "orca") && hidden.OrderedTabs().Any(t => t.Id == "orca"));
            CentralSettings.HabblaudInstalled = () => true;
            var moved = new CentralSettings { Volatile = true, T3Adopted = true, TabOrder = ["habblaud", "t3", "orca"] };
            yield return ("Ordem: T3, Orca e Habblaud por padrão; Habblaud não abre sozinho",
                fresh.OrderedTabs().Select(t => t.Id).Take(3).SequenceEqual(["t3", "orca", "habblaud"]) && fresh.StartupTabs().All(t => t.Id != "habblaud")
                && ordered.OrderedTabs().Select(t => t.Id).SkipWhile(id => id != "t3").Take(3).SequenceEqual(["t3", "orca", "habblaud"]));
            yield return ("Ordem: o Habblaud movido nas Configurações fica onde foi posto", moved.OrderedTabs().Select(t => t.Id).Take(3).SequenceEqual(["habblaud", "t3", "orca"]));
            CentralSettings.HabblaudInstalled = () => false;
            CentralSettings.OrcaInstalled = () => false;
            yield return ("Orca: sem o Orca, nenhuma aba dele", fresh.OrderedTabs().All(t => t.Id != "orca"));
        }
        finally { CentralSettings.OrcaInstalled = before; CentralSettings.HabblaudInstalled = beforeHabblaud; }

        var pageScript = CentralOrcaSync.Script(o);
        yield return ("Orca sincronia: ponte não usa o .bind do próprio método (stub do Orca 1.4.299 derrubava a página)",
            !System.Text.RegularExpressions.Regex.IsMatch(pageScript, @"\bv\.bind\(")
            && pageScript.Contains("bindTo=(f,t)=>Reflect.apply(FB,f,[t])", StringComparison.Ordinal)
            && pageScript.Contains("bindTo(v,st)", StringComparison.Ordinal) && pageScript.Contains("bindTo(v,ut)", StringComparison.Ordinal));

        foreach (var item in SyncUnitChecks()) yield return item;
    }

    private static IEnumerable<(string, bool)> SyncUnitChecks()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "quotadesk-orca-sync-" + Guid.NewGuid().ToString("N")[..8]);
        var userData = Path.Combine(tempDir, "orca-user");
        Directory.CreateDirectory(Path.Combine(userData, "profiles", "local-default"));
        Directory.CreateDirectory(Path.Combine(userData, "profiles", "work-1"));

        var missingIdx = CentralOrcaDiscovery.ResolveProfileDatabase(userData);
        yield return ("Orca sincronia: sem índice de perfil cai em local-default",
            missingIdx is not null && missingIdx.EndsWith(Path.Combine("profiles", "local-default", "profile-state.db"), StringComparison.OrdinalIgnoreCase));

        File.WriteAllText(Path.Combine(userData, "orca-profile-index.json"), """{"activeProfileId":"work-1"}""");
        var customIdx = CentralOrcaDiscovery.ResolveProfileDatabase(userData);
        yield return ("Orca sincronia: índice aponta o perfil ativo",
            customIdx is not null && customIdx.EndsWith(Path.Combine("profiles", "work-1", "profile-state.db"), StringComparison.OrdinalIgnoreCase));

        File.WriteAllText(Path.Combine(userData, "orca-profile-index.json"), """{"activeProfileId":"../evil"}""");
        var evilIdx = CentralOrcaDiscovery.ResolveProfileDatabase(userData);
        yield return ("Orca sincronia: perfil com travessia de pasta é recusado",
            !CentralOrcaDiscovery.IsSafeProfileId("../evil") && !CentralOrcaDiscovery.IsSafeProfileId("a\\b")
            && evilIdx is not null && !evilIdx.Contains("evil", StringComparison.OrdinalIgnoreCase));

        yield return ("Orca sincronia: lista branca aceita visual e recusa segredos ou fora da faixa",
            CentralOrcaSync.TryNormalize("s:terminalFontSize", true, JsonValue.Create(16), out var tfs) && tfs == "16"
            && CentralOrcaSync.TryNormalize("s:nativeChatAppearance", true, JsonNode.Parse("""{"fontSize":16,"codeFontSize":14}"""), out var nca)
            && nca == """{"codeFontSize":14,"fontSize":16}"""
            && CentralOrcaSync.TryNormalize("s:pluginAppTheme", true, null, out var pat) && pat == "null"
            && CentralOrcaSync.TryNormalize("u:uiZoomLevel", true, JsonValue.Create(1.5), out var uz) && uz == "1.5"
            && !CentralOrcaSync.TryNormalize("s:orca.web.runtimeEnvironment.v1", true, JsonValue.Create("x"), out _)
            && !CentralOrcaSync.TryNormalize("s:authToken", true, JsonValue.Create("segredo"), out _)
            && !CentralOrcaSync.TryNormalize("s:nativeChatAppearance", true, JsonNode.Parse("""{"fontSize":16,"authToken":"teste"}"""), out _)
            && !CentralOrcaSync.TryNormalize("s:opencodeSessionCookie", true, JsonValue.Create("x"), out _)
            && !CentralOrcaSync.TryNormalize("s:workspaceDir", true, JsonValue.Create("c:\\x"), out _)
            && !CentralOrcaSync.TryNormalize("s:codexManagedAccounts", true, JsonNode.Parse("[]"), out _)
            && !CentralOrcaSync.TryNormalize("s:claudeManagedAccounts", true, JsonNode.Parse("[]"), out _)
            && !CentralOrcaSync.TryNormalize("s:terminalFontSize", true, JsonValue.Create(999), out _)
            && !CentralOrcaSync.TryNormalize("u:uiZoomLevel", true, JsonValue.Create(99), out _)
            && CentralOrcaSync.TryNormalize("u:collapsedGroups", true, JsonNode.Parse("""["project:a"]"""), out var cg) && cg == """["project:a"]"""
            && CentralOrcaSync.TryNormalize("u:groupBy", true, JsonValue.Create("repo"), out var gb) && gb == "\"repo\""
            && CentralOrcaSync.TryNormalize("u:hideDefaultBranchWorkspace", true, JsonValue.Create(true), out var hd) && hd == "true"
            && !CentralOrcaSync.TryNormalize("u:hideDefaultBranchWorkspace", true, JsonValue.Create("sim"), out _)
            && !CentralOrcaSync.TryNormalize("u:windowBounds", true, JsonNode.Parse("""{"x":1}"""), out _)
            && !CentralOrcaSync.TryNormalize("u:collapsedGroups", true, JsonValue.Create(3), out _)
            && !CentralOrcaSync.TryNormalize("s:theme", true, JsonValue.Create("hack"), out _)
            && !CentralOrcaSync.TryNormalize("s:terminalFontSize", true, null, out _));
        yield return ("Orca: tema de plugin vira CSS seguro (só cores, sem sair da pasta)", PluginThemeCssCheck());
        yield return ("Orca remoto: só endereço privado/Tailscale e host SSH simples",
            CentralOrcaDiscovery.ParseRemote("""{"origem":"http://100.64.0.42:6768","ssh":"servidor-exemplo","nome":"Servidor exemplo"}""") is { } okR
                && okR.Origin.AbsoluteUri == "http://100.64.0.42:6768/" && okR.SshHost == "servidor-exemplo"
            && CentralOrcaDiscovery.ParseRemote("""{"origem":"http://8.8.8.8:6768","ssh":"x"}""") is null
            && CentralOrcaDiscovery.ParseRemote("""{"origem":"http://100.64.0.42:6768","ssh":"x; rm -rf ~"}""") is null
            && CentralOrcaDiscovery.ParseRemote("""{"origem":"https://exemplo.com/","ssh":"x"}""") is null
            && CentralOrcaDiscovery.ParseRemote("""{"ativo":false,"origem":"http://100.64.0.42:6768","ssh":"x"}""") is null);

        var rawMap = new Dictionary<string, CentralOrcaSync.Entry>(StringComparer.Ordinal)
        {
            ["s:terminalFontSize"] = new("18", 12345),
            ["s:editorFontSize"] = new(null, 12346),
            ["s:pluginAppTheme"] = new("null", 12347),
            ["s:nativeChatAppearance"] = new("""{"codeFontSize":14,"fontSize":16}""", 12348),
            ["u:uiZoomLevel"] = new("0.5", 12349)
        };
        var serialized = CentralOrcaSync.WriteEntries(rawMap);
        var roundTrip = CentralOrcaSync.ReadEntries(serialized);
        yield return ("Orca sincronia: ida e volta preserva unset (null), JSON null e objetos canônicos",
            roundTrip.Count == 5
            && roundTrip["s:terminalFontSize"] == new CentralOrcaSync.Entry("18", 12345)
            && roundTrip["s:editorFontSize"] == new CentralOrcaSync.Entry(null, 12346)
            && roundTrip["s:pluginAppTheme"] == new CentralOrcaSync.Entry("null", 12347)
            && roundTrip["s:nativeChatAppearance"].Value == """{"codeFontSize":14,"fontSize":16}"""
            && roundTrip["u:uiZoomLevel"].Value == "0.5");

        yield return ("Orca sincronia: conversão de zoom vai e volta com limite [-3, 5]",
            Math.Abs(CentralOrcaSync.ZoomFactorFromLevel(1) - 1.2) < 0.0001
            && CentralOrcaSync.ZoomLevelFromFactor(1.2) == 1.0
            && CentralOrcaSync.ZoomLevelFromFactor(Math.Pow(1.2, -3)) == -3.0
            && CentralOrcaSync.ZoomLevelFromFactor(100.0) == 5.0
            && CentralOrcaSync.ZoomLevelFromFactor(0.01) == -3.0);

        // Concurrency & reconciliation rules
        var db1 = new CentralOrcaSync.ProfileSnapshot(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["s:terminalFontSize"] = "16",
                ["s:theme"] = "\"system\"",
                ["s:editorFontSize"] = "15",
                ["s:nativeChatAppearance"] = """{"codeFontSize":14,"fontSize":16}""",
                ["u:uiZoomLevel"] = "1"
            },
            SettingsUpdatedAt: 1000, UiUpdatedAt: 1000, Signature: "s1");

        var r1 = CentralOrcaSync.Reconcile(db1, new(), new(), null, initialHydration: true, nowMs: 2000);
        yield return ("Orca sincronia: hidratação inicial traz fontes e zoom do Desktop",
            r1.ToWeb["s:terminalFontSize"] == "16"
            && r1.ToWeb["s:nativeChatAppearance"] == """{"codeFontSize":14,"fontSize":16}"""
            && r1.ToWeb["u:uiZoomLevel"] == "1"
            && r1.BaselineChanged);

        // Concurrent edit: Web edits terminalFontSize to 18; Desktop edits theme to "dark" while DB still has terminalFontSize = 16
        var webEdited = new Dictionary<string, CentralOrcaSync.Entry>(r1.Central, StringComparer.Ordinal)
        {
            ["s:terminalFontSize"] = new("18", 2500)
        };
        var db2 = new CentralOrcaSync.ProfileSnapshot(
            new Dictionary<string, string?>(db1.Values, StringComparer.Ordinal) { ["s:theme"] = "\"dark\"" },
            SettingsUpdatedAt: 3000, UiUpdatedAt: 1000, Signature: "s2");
        var r2 = CentralOrcaSync.Reconcile(db2, new(), webEdited, r1.Baseline, initialHydration: false, nowMs: 3000);
        yield return ("Orca sincronia: edição concorrente na Web não é apagada por outra troca no Desktop",
            r2.Central["s:terminalFontSize"].Value == "18"
            && !r2.ToWeb.ContainsKey("s:terminalFontSize")
            && r2.ToWeb["s:theme"] == "\"dark\"");

        // Newer Desktop edit on terminalFontSize (16 -> 20) wins
        var db3 = new CentralOrcaSync.ProfileSnapshot(
            new Dictionary<string, string?>(db2.Values, StringComparer.Ordinal) { ["s:terminalFontSize"] = "20" },
            SettingsUpdatedAt: 4000, UiUpdatedAt: 1000, Signature: "s3");
        var r3 = CentralOrcaSync.Reconcile(db3, new(), r2.Central, r2.Baseline, initialHydration: false, nowMs: 4000);
        yield return ("Orca sincronia: edição mais nova do Desktop no mesmo campo vence",
            r3.ToWeb["s:terminalFontSize"] == "20" && r3.Central["s:terminalFontSize"].Value == "20");

        // Reset to default (editorFontSize removed from Desktop DB)
        var db4Values = new Dictionary<string, string?>(db3.Values, StringComparer.Ordinal);
        db4Values.Remove("s:editorFontSize");
        var db4 = db3 with { Values = db4Values, SettingsUpdatedAt = 5000, Signature = "s4" };
        var r4 = CentralOrcaSync.Reconcile(db4, new(), r3.Central, r3.Baseline, initialHydration: false, nowMs: 5000);
        yield return ("Orca sincronia: remoção no Desktop vira unset na Web",
            r4.ToWeb.TryGetValue("s:editorFontSize", out var resetVal) && resetVal is null
            && r4.Central["s:editorFontSize"].Value is null);

        // Echo suppression: Desktop DB confirming Web's RPC value ("Nord") does not bounce back to Web
        var webRpc = new Dictionary<string, CentralOrcaSync.Entry>(r4.Central, StringComparer.Ordinal)
        {
            ["s:terminalThemeDark"] = new("\"Nord\"", 5500)
        };
        var db5Values = new Dictionary<string, string?>(db4.Values, StringComparer.Ordinal) { ["s:terminalThemeDark"] = "\"Nord\"" };
        var db5 = db4 with { Values = db5Values, SettingsUpdatedAt = 6000, Signature = "s5" };
        var r5 = CentralOrcaSync.Reconcile(db5, new(), webRpc, r4.Baseline, initialHydration: false, nowMs: 6000);
        yield return ("Orca sincronia: confirmação do Desktop ao que veio por RPC não gera eco",
            !r5.ToWeb.ContainsKey("s:terminalThemeDark") && r5.Baseline["s:terminalThemeDark"] == "\"Nord\"");

        // sincronia-app.json newer timestamp wins
        var appNewer = new Dictionary<string, CentralOrcaSync.Entry>(StringComparer.Ordinal)
        {
            ["s:appFontFamily"] = new("\"Inter\"", 7000)
        };
        var r6 = CentralOrcaSync.Reconcile(db5, appNewer, r5.Central, r5.Baseline, initialHydration: false, nowMs: 6500);
        yield return ("Orca sincronia: arquivo sincronia-app.json mais recente vence",
            r6.ToWeb["s:appFontFamily"] == "\"Inter\"");

        // Real SQLite WAL DB test
        var sqlDb = Path.Combine(tempDir, "wal-profile.db");
        var sqlOk = T3Waits.Create(sqlDb, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE profile_state_documents (
                domain TEXT PRIMARY KEY NOT NULL, payload TEXT NOT NULL,
                domain_version INTEGER NOT NULL, revision INTEGER NOT NULL,
                updated_at INTEGER NOT NULL, content_hash TEXT NOT NULL
            );
            INSERT INTO profile_state_documents VALUES (
                'settings',
                '{"terminalFontSize":17,"nativeChatAppearance":{"fontSize":18,"codeFontSize":15},"authToken":"nao-ler"}',
                1, 10, 8888, 'h1'
            );
            INSERT INTO profile_state_documents VALUES (
                'ui',
                '{"uiZoomLevel":1.5,"editorFontZoomLevel":2,"activeView":"terminal"}',
                1, 11, 8889, 'h2'
            );
            """);
        var snap = sqlOk ? CentralOrcaSync.ReadProfileDb(sqlDb) : null;
        var sqlUpdate = sqlOk && T3Waits.Create(sqlDb, """
            INSERT OR REPLACE INTO profile_state_documents VALUES (
                'settings',
                '{"terminalFontSize":21,"nativeChatAppearance":{"fontSize":19,"codeFontSize":15}}',
                1, 12, 9999, 'h3'
            );
            """);
        var snap2 = sqlUpdate ? CentralOrcaSync.ReadProfileDb(sqlDb) : null;
        var corruptDb = Path.Combine(tempDir, "corrupt.db");
        File.WriteAllText(corruptDb, "not sqlite");
        yield return ("Orca sincronia: lê SQLite WAL somente leitura, acompanha updates e ignora banco quebrado",
            snap is not null
            && snap.Values["s:terminalFontSize"] == "17"
            && snap.Values["s:nativeChatAppearance"] == """{"codeFontSize":15,"fontSize":18}"""
            && snap.Values["u:uiZoomLevel"] == "1.5"
            && snap.Values["u:editorFontZoomLevel"] == "2"
            && !snap.Values.ContainsKey("s:authToken")
            && snap2 is not null && snap2.Values["s:terminalFontSize"] == "21"
            && CentralOrcaSync.ReadProfileDb(corruptDb) is null
            && CentralOrcaSync.ReadProfileDb(Path.Combine(tempDir, "missing.db")) is null);
    }

    internal static int RunLiveSyncCheck(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new StringBuilder();
        var failed = 0;
        void Check(string name, bool ok) { log.AppendLine((ok ? "ok   " : "FAIL ") + name); if (!ok) failed++; }

        const string MockPage = """
            <!doctype html>
            <html>
            <head><meta charset="utf-8"><title>Orca Web</title></head>
            <body>
            <div id="app">Orca Mock</div>
            <script>
            (() => {
              const ENV_KEY = 'orca.web.runtimeEnvironment.v1';
              const S_KEY = 'orca.web.settings.v1';
              const U_KEY = 'orca.web.ui.v1';
              if (!localStorage.getItem(ENV_KEY)) {
                localStorage.setItem(ENV_KEY, JSON.stringify({ id: 'env-test-1', deviceToken: 'secret-token', runtimeId: 'test-rt' }));
              }
              if (!localStorage.getItem(S_KEY)) {
                localStorage.setItem(S_KEY, JSON.stringify({ theme: 'system', terminalFontSize: 14, branchPrefix: 'git-username' }));
              }
              if (!localStorage.getItem(U_KEY)) {
                localStorage.setItem(U_KEY, JSON.stringify({ activeView: 'terminal', sidebarWidth: 280, uiZoomLevel: 0, editorFontZoomLevel: 0 }));
              }

              window.__settingsEvents = [];
              window.__uiEvents = [];
              window.__rpcCalls = [];
              window.__appliedSettings = null;
              window.__hydratedUi = null;

              const readJson = (k) => { try { return JSON.parse(localStorage.getItem(k) || '{}'); } catch { return {}; } };
              let z = readJson(U_KEY).uiZoomLevel || 0;

              const rawApi = {
                settings: {
                  get: async () => readJson(S_KEY),
                  getSync: () => readJson(S_KEY),
                  set: async (updates) => {
                    const cur = readJson(S_KEY);
                    const next = { ...cur };
                    for (const k of Object.keys(updates || {})) {
                      if (updates[k] === undefined) delete next[k];
                      else next[k] = updates[k];
                    }
                    localStorage.setItem(S_KEY, JSON.stringify(next));
                    window.__appliedSettings = next;
                    return next;
                  },
                  onChanged: () => () => {}
                },
                ui: {
                  get: async () => readJson(U_KEY),
                  set: async (updates) => {
                    const cur = readJson(U_KEY);
                    const next = { ...cur, ...updates };
                    localStorage.setItem(U_KEY, JSON.stringify(next));
                    window.__hydratedUi = next;
                    return next;
                  },
                  setWithAck: async (updates) => rawApi.ui.set(updates),
                  setPersistedUIWithAck: (updates) => ({ request: rawApi.ui.set(updates) }),
                  getZoomLevel: () => z,
                  setZoomLevel: (lvl) => { z = lvl; },
                  onStateChanged: () => () => {}
                },
                runtimeEnvironments: {
                  call: async (req) => { window.__rpcCalls.push(req); return { ok: true }; }
                }
              };

              // Mirrors Orca Web 1.4.299 (Ho/Uo in web-*.js): a missing method is a callable Proxy whose every property
              // (".bind" too) is another stub; calling "on*" returns an unsubscribe, anything else a Promise.
              function stub(path) {
                return new Proxy(() => void 0, {
                  get(_, r) { if (r !== 'then') return stub([...path, String(r)]); },
                  apply() { const n = path.at(-1) ?? ''; return n.startsWith('on') ? () => {} : Promise.resolve(undefined); }
                });
              }
              function go(target, path) {
                return new Proxy(target, {
                  get(e, n, r) {
                    if (n in e) {
                      const v = Reflect.get(e, n, r);
                      return v && typeof v === 'object' && !Array.isArray(v) ? go(v, [...path, String(n)]) : v;
                    }
                    return stub([...path, String(n)]);
                  }
                });
              }

              window.__ORCA_WEB_CLIENT__ = true;
              window.api = go(rawApi, []);

              window.api.settings.onChanged((patch) => {
                window.__settingsEvents.push(patch);
                const cur = window.__appliedSettings || {};
                const next = { ...cur };
                for (const k of Object.keys(patch)) {
                  if (patch[k] === undefined) delete next[k];
                  else next[k] = patch[k];
                }
                window.__appliedSettings = next;
              });

              window.api.ui.onStateChanged((fullUi) => {
                window.__uiEvents.push(fullUi);
                window.__hydratedUi = fullUi;
              });

              Promise.all([window.api.settings.get(), window.api.ui.get()]).then(([s, u]) => {
                window.__appliedSettings = s;
                window.__hydratedUi = u;
                window.__booted = true;
              });
            })();
            </script>
            </body>
            </html>
            """;

        using var server = new HttpListener();
        var port = 0;
        for (var p = 46768; p < 46800 && port == 0; p++)
            try { server.Prefixes.Clear(); server.Prefixes.Add($"http://127.0.0.1:{p}/"); server.Start(); port = p; }
            catch (HttpListenerException) { }
        if (port == 0)
        {
            File.WriteAllText(Path.Combine(folder, "orca-live-check.txt"), "FAIL não abriu servidor loopback\n1 FALHA(S)");
            return 1;
        }

        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext call;
                try { call = await server.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(MockPage);
                    call.Response.ContentType = "text/html; charset=utf-8";
                    call.Response.OutputStream.Write(bytes);
                    call.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException) { }
            }
        });

        var userDataDir = Path.Combine(folder, "orca-user-data");
        var profileDir = Path.Combine(userDataDir, "profiles", "local-default");
        Directory.CreateDirectory(profileDir);
        File.WriteAllText(Path.Combine(userDataDir, "orca-profile-index.json"), """{"activeProfileId":"local-default"}""");
        var dbPath = Path.Combine(profileDir, "profile-state.db");

        static void WriteDb(string path, string settingsJson, long settingsAt, string uiJson, long uiAt)
        {
            var sql = $"""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS profile_state_documents (
                    domain TEXT PRIMARY KEY NOT NULL, payload TEXT NOT NULL,
                    domain_version INTEGER NOT NULL, revision INTEGER NOT NULL,
                    updated_at INTEGER NOT NULL, content_hash TEXT NOT NULL
                );
                INSERT OR REPLACE INTO profile_state_documents VALUES ('settings', '{settingsJson.Replace("'", "''")}', 1, 1, {settingsAt}, 'hs{settingsAt}');
                INSERT OR REPLACE INTO profile_state_documents VALUES ('ui', '{uiJson.Replace("'", "''")}', 1, 2, {uiAt}, 'hu{uiAt}');
                """;
            T3Waits.Create(path, sql);
        }

        WriteDb(
            dbPath,
            """{"terminalFontSize":16,"nativeChatAppearance":{"fontSize":16,"codeFontSize":14},"theme":"dark","editorFontSize":15}""",
            1000,
            """{"uiZoomLevel":1,"editorFontZoomLevel":0,"activeView":"terminal","sidebarWidth":280}""",
            1000);

        var syncDir = Path.Combine(folder, "sync");
        var wvProfile = Path.Combine(folder, "wv-profile");
        var origin = new Uri($"http://127.0.0.1:{port}/");
        var found = new CentralOrcaDiscovery.OrcaFound(CentralOrcaDiscovery.OrcaState.Ready, "", origin, Environment.ProcessId, "test-rt");

        using var form = new Form { Size = new Size(900, 700), StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ShowInTaskbar = false };
        var host = new CentralOrcaHost
        {
            Dock = DockStyle.Fill,
            ProfileRoot = wvProfile,
            SyncFolder = syncDir,
            OrcaUserDataDir = userDataDir,
            AutoPair = false,
            Finder = _ => Task.FromResult(found),
            StillAlive = _ => true
        };
        form.Controls.Add(host);

        async Task<string> Js(string code) =>
            host.ViewForTests?.CoreWebView2 is { } c ? await c.ExecuteScriptAsync(code) : "";

        async Task<bool> Soon(Func<Task<bool>> ok, int attempts = 80)
        {
            for (var i = 0; i < attempts; i++)
            {
                if (await ok()) return true;
                await Task.Delay(100);
            }
            return await ok();
        }

        async Task<bool> Until(Func<bool> ok, int ms = 8000)
        {
            for (var left = ms; left > 0; left -= 100)
            {
                if (ok()) return true;
                await Task.Delay(100);
            }
            return ok();
        }

        async Task Scene()
        {
            host.Fit(1);
            host.Activate();
            Check("live: página Orca Web abre", await Soon(() => Task.FromResult(host.ViewForTests is { Visible: true, CoreWebView2: not null }), 200));

            // 1. Initial hydration from temp Desktop DB
            Check("live: boot e hidratação inicial (fontes, tema e zoom)", await Soon(async () =>
                await Js("window.__booted===true&&window.__appliedSettings?.terminalFontSize===16&&window.__appliedSettings?.nativeChatAppearance?.fontSize===16&&window.__appliedSettings?.nativeChatAppearance?.codeFontSize===14&&window.__appliedSettings?.theme==='dark'&&window.__appliedSettings?.editorFontSize===15&&window.__hydratedUi?.uiZoomLevel===1") == "true"
                && Math.Abs((host.ViewForTests?.ZoomFactor ?? 0) - 1.2) < 0.01
                && await Js("getComputedStyle(document.documentElement).getPropertyValue('--ui-zoom-factor').trim()") == "\"1.2\""));

            // 1b. methods with no web implementation stay callable through the bridge (Orca 1.4.299 crash).
            Check("live: método sem versão web continua função pela ponte (ui e settings)", await Js("""
                (() => { try {
                  const { onTerminalPaneMoveToNewTabRequest: t, replyTerminalPaneMoveToNewTab: n } = window.api.ui;
                  const s = window.api.settings.onSomethingNew;
                  if (typeof t !== 'function' || typeof n !== 'function' || typeof s !== 'function') return false;
                  const un = t(() => {}), un2 = s(() => {});
                  return typeof un === 'function' && typeof un2 === 'function' && n() instanceof Promise;
                } catch { return false; } })()
                """) == "true");

            // 2. Live Desktop DB update -> Web without reload
            await Js("window.__reloaded=1");
            WriteDb(
                dbPath,
                """{"terminalFontSize":20,"nativeChatAppearance":{"fontSize":19,"codeFontSize":16},"theme":"dark","editorFontSize":15}""",
                2000,
                """{"uiZoomLevel":1.5,"editorFontZoomLevel":0,"activeView":"terminal","sidebarWidth":280}""",
                2000);
            var expectedZoom15 = Math.Pow(1.2, 1.5);
            Check("live: troca de fonte e zoom no Desktop chega na Web sem recarregar", await Soon(async () =>
                await Js($"window.__reloaded===1&&window.__appliedSettings?.terminalFontSize===20&&window.__appliedSettings?.nativeChatAppearance?.fontSize===19&&window.__hydratedUi?.activeView==='terminal'&&window.__hydratedUi?.uiZoomLevel===1.5") == "true"
                && Math.Abs((host.ViewForTests?.ZoomFactor ?? 0) - expectedZoom15) < 0.01));

            // 3. Live Web edit -> sincronia-central.json + ZoomFactor + native RPC forwarding
            await Js("""
                (async () => {
                  await window.api.settings.set({ terminalFontSize: 18, terminalThemeDark: 'Nord', nativeChatAppearance: { fontSize: 17, codeFontSize: 15 } });
                  await window.api.ui.set({ uiZoomLevel: 0.5, editorFontZoomLevel: 2 });
                  window.__webSetDone = true;
                })()
                """);
            var centralFile = Path.Combine(syncDir, "sincronia-central.json");
            var expectedZoom05 = Math.Pow(1.2, 0.5);
            Check("live: edição na Web grava sincronia-central.json, ajusta ZoomFactor e encaminha tema via RPC",
                await Soon(async () => await Js("window.__webSetDone===true") == "true")
                && await Until(() =>
                {
                    if (!File.Exists(centralFile)) return false;
                    var e = CentralOrcaSync.ReadEntries(File.ReadAllText(centralFile));
                    return e.TryGetValue("s:terminalFontSize", out var tfs) && tfs.Value == "18"
                        && e.TryGetValue("s:terminalThemeDark", out var ttd) && ttd.Value == "\"Nord\""
                        && e.TryGetValue("s:nativeChatAppearance", out var nca) && nca.Value == """{"codeFontSize":15,"fontSize":17}"""
                        && e.TryGetValue("u:uiZoomLevel", out var uz) && uz.Value == "0.5"
                        && e.TryGetValue("u:editorFontZoomLevel", out var ez) && ez.Value == "2";
                })
                && Math.Abs((host.ViewForTests?.ZoomFactor ?? 0) - expectedZoom05) < 0.01
                && await Soon(async () => await Js("window.__rpcCalls.some(c=>c.method==='settings.update'&&c.selector==='env-test-1'&&c.params?.terminalThemeDark==='Nord')") == "true"));

            // 4. Concurrent Desktop edit to theme: "light" while DB still has terminalFontSize: 20 preserves Web's 18
            WriteDb(
                dbPath,
                """{"terminalFontSize":20,"nativeChatAppearance":{"fontSize":19,"codeFontSize":16},"theme":"light","editorFontSize":15}""",
                3000,
                """{"uiZoomLevel":1.5,"editorFontZoomLevel":0,"activeView":"terminal","sidebarWidth":280}""",
                2000);
            Check("live: troca concorrente de tema no Desktop preserva fonte editada na Web",
                await Soon(async () => await Js("window.__appliedSettings?.theme==='light'") == "true")
                && await Js("""
                    (() => {
                      const s = JSON.parse(localStorage.getItem('orca.web.settings.v1') || '{}');
                      return window.__appliedSettings?.terminalFontSize === 18
                        && window.__appliedSettings?.nativeChatAppearance?.fontSize === 17
                        && s.terminalFontSize === 18
                        && s.nativeChatAppearance?.fontSize === 17;
                    })()
                    """) == "true");

            // 5. Subsequent Desktop edit to terminalFontSize: 22 overrides Web to 22 live
            WriteDb(
                dbPath,
                """{"terminalFontSize":22,"nativeChatAppearance":{"fontSize":19,"codeFontSize":16},"theme":"light","editorFontSize":15}""",
                4000,
                """{"uiZoomLevel":1.5,"editorFontZoomLevel":0,"activeView":"terminal","sidebarWidth":280}""",
                2000);
            Check("live: troca posterior no Desktop no mesmo campo sobrescreve Web ao vivo",
                await Soon(async () => await Js("window.__appliedSettings?.terminalFontSize===22") == "true"));

            // 6. Reset/unset (editorFontSize removed in Desktop DB) clears editorFontSize in Web
            WriteDb(
                dbPath,
                """{"terminalFontSize":22,"nativeChatAppearance":{"fontSize":19,"codeFontSize":16},"theme":"light"}""",
                5000,
                """{"uiZoomLevel":1.5,"editorFontZoomLevel":0,"activeView":"terminal","sidebarWidth":280}""",
                2000);
            Check("live: remoção no Desktop limpa editorFontSize na Web",
                await Soon(async () => await Js("window.__appliedSettings?.editorFontSize===undefined&&!('editorFontSize' in JSON.parse(localStorage.getItem('orca.web.settings.v1')||'{}'))") == "true")
                && await Soon(async () =>
                {
                    await Js("window.api.settings.get().then(s=>{window.__checkedNoEditorFont=!('editorFontSize' in s)})");
                    return await Js("window.__checkedNoEditorFont===true") == "true";
                }));

            // 7. sincronia-app.json live update delivers to Web
            var appSide = Path.Combine(syncDir, "sincronia-app.json");
            File.WriteAllText(appSide + ".tmp", """{"s:appFontFamily":{"v":"\"Inter\"","t":9999999999999}}""");
            File.Move(appSide + ".tmp", appSide, overwrite: true);
            Check("live: sincronia-app.json entrega fonte de interface na Web ao vivo",
                await Soon(async () => await Js("window.__appliedSettings?.appFontFamily==='Inter'") == "true"));

            // 8. Native WebView2 ZoomFactor change updates sincronia-central.json and Web uiZoomLevel
            await Task.Delay(150);
            host.NotifyNativeZoomForTests(1.44);
            Check("live: zoom nativo do WebView2 atualiza sincronia-central.json e Web",
                await Until(() =>
                {
                    var e = CentralOrcaSync.ReadEntries(File.ReadAllText(centralFile));
                    return e.TryGetValue("u:uiZoomLevel", out var z) && z.Value == "2";
                })
                && await Soon(async () => await Js("window.api.ui.getZoomLevel()===2&&window.__hydratedUi?.uiZoomLevel===2") == "true")
                && Math.Abs((host.ViewForTests?.ZoomFactor ?? 0) - 1.44) < 0.01
                && await Js("getComputedStyle(document.documentElement).getPropertyValue('--ui-zoom-factor').trim()") == "\"1.44\"");

            // 9. Reload / localStorage reset persistence (simulating Orca Web update)
            await Js("""
                (() => {
                  window.__beforeReload = 1;
                  localStorage.removeItem('orca.web.settings.v1');
                  localStorage.removeItem('orca.web.ui.v1');
                })()
                """);
            host.ViewForTests!.CoreWebView2.Reload();
            Check("live: reload após limpar localStorage restaura todas as customizações",
                await Soon(async () =>
                    await Js("window.__beforeReload===undefined&&window.__booted===true&&window.__appliedSettings?.terminalFontSize===22&&window.__appliedSettings?.nativeChatAppearance?.fontSize===17&&window.__appliedSettings?.terminalThemeDark==='Nord'&&window.__appliedSettings?.appFontFamily==='Inter'&&window.__appliedSettings?.theme==='light'&&window.__hydratedUi?.uiZoomLevel===2&&window.__hydratedUi?.editorFontZoomLevel===2&&window.api.ui.getZoomLevel()===2") == "true"
                    && Math.Abs((host.ViewForTests?.ZoomFactor ?? 0) - 1.44) < 0.01
                    && await Js("getComputedStyle(document.documentElement).getPropertyValue('--ui-zoom-factor').trim()") == "\"1.44\"", 120));

            // 10. Pairing key untouched and never leaked
            var envStored = await Js("localStorage.getItem('orca.web.runtimeEnvironment.v1')");
            var centralText = File.ReadAllText(centralFile);
            var baselineText = File.ReadAllText(Path.Combine(syncDir, "sincronia-baseline.json"));
            Check("live: pareamento preservado e nenhum token vaza na sincronia",
                envStored.Contains("secret-token", StringComparison.Ordinal)
                && !centralText.Contains("secret-token", StringComparison.Ordinal)
                && !centralText.Contains("runtimeEnvironment", StringComparison.Ordinal)
                && !baselineText.Contains("secret-token", StringComparison.Ordinal));

            // 10. Read-only check against real installed Orca profile DB (if present on disk)
            var realDb = CentralOrcaDiscovery.ResolveProfileDatabase();
            if (realDb is not null && File.Exists(realDb))
            {
                var realSnap = CentralOrcaSync.ReadProfileDb(realDb);
                Check("live: leitura somente leitura do banco real do Orca instalado",
                    realSnap is not null && realSnap.HasSettings && realSnap.HasUi && realSnap.Values.ContainsKey("s:terminalFontSize"));
            }
            else
            {
                Check("live: banco real ausente (ok fora de ambiente com Orca)", true);
            }
        }

        form.Shown += async (_, _) =>
        {
            try { await Scene(); }
            catch (Exception ex) { Check("live: exceção na cena: " + ex.GetType().Name + " " + ex.Message, false); }
            File.WriteAllText(Path.Combine(folder, "orca-live-check.txt"), log.ToString() + (failed == 0 ? "TUDO OK" : $"{failed} FALHA(S)"));
            form.Close();
        };
        Application.Run(form);
        server.Stop();
        return failed == 0 ? 0 : 1;
    }
}
