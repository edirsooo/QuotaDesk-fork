using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

internal sealed record CentralT3Asset(Uri Address, CoreWebView2Environment Environment);

internal static class CentralT3FileLinks
{
    private static readonly HashSet<string> PreviewTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".pdf", ".svg", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".avif", ".ico"
    };

    private static readonly Lazy<string> PageScript = new(() =>
    {
        using var stream = typeof(CentralT3FileLinks).Assembly.GetManifestResourceStream("t3.file-links.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    internal static Uri? AssetAddress(Uri origin, string? macHost, string? address)
    {
        if (address is not { Length: > 0 and < 8192 } || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
        if (!CentralT3Discovery.SameOrigin(origin, address) &&
            (macHost is null || !CentralT3Policy.ToEnvironment(macHost, address))) return null;
        if (!CentralT3Policy.IsFile(uri, address)) return null;
        var parts = uri.AbsolutePath.Split('/');
        if (parts.Length < 5 || !parts[3].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ||
            parts.Skip(3).Any(part =>
            {
                var decoded = Uri.UnescapeDataString(part);
                return decoded.Length == 0 || decoded is "." or ".." || decoded.Any(char.IsControl) ||
                    decoded.Contains('/') || decoded.Contains('\\');
            })) return null;
        return uri;
    }

    internal static async Task InstallAsync(CoreWebView2 core, Uri origin, string? macHost, Func<bool> alive,
        Action<CentralPath, bool> openLocal, Action<CentralT3Asset> openAsset, Action<string> tell)
    {
        var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var options = JsonSerializer.Serialize(new
        {
            origin = origin.GetLeftPart(UriPartial.Authority), macHost, capability
        });
        await core.AddScriptToExecuteOnDocumentCreatedAsync(PageScript.Value + "(" + options + ");");
        core.Settings.IsWebMessageEnabled = true;
        core.WebMessageReceived += (_, e) =>
        {
            if (!alive() || !CentralT3Policy.IsAppPage(origin, e.Source) || !CentralT3Policy.IsAppPage(origin, core.Source)) return;
            string message;
            try { message = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (message.Length > 48_000 || !message.StartsWith(capability, StringComparison.Ordinal)) return;
            try
            {
                using var json = JsonDocument.Parse(message[capability.Length..]);
                var args = json.RootElement;
                if (args.ValueKind != JsonValueKind.Array || args.GetArrayLength() != 3 ||
                    args[0].ValueKind != JsonValueKind.Number || !args[0].TryGetInt32(out var id) ||
                    args[1].ValueKind != JsonValueKind.String || args[2].ValueKind != JsonValueKind.String) return;
                var action = args[1].GetString();
                var value = args[2].GetString();
                void Reply(string result) => core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "qd-t3-file-result", id, result }));

                if (action == "asset")
                {
                    var asset = AssetAddress(origin, macHost, value);
                    if (asset is not null) openAsset(new(asset, core.Environment));
                    else tell("O T3 não disponibilizou uma URL de arquivo neste ambiente. Use a opção Baixar na conversa, quando disponível.");
                    Reply("done");
                    return;
                }
                if (action is not ("inspect" or "tab" or "outside")) return;

                // Revalidate on click. Empty cwd means the page cannot resolve a relative path into this PC.
                var local = CentralPath.Resolve(value, "");
                if (local is not null && IsLocalDrive(local.Path) && (Directory.Exists(local.Path) || File.Exists(local.Path)))
                {
                    Reply("local");
                    if (action != "inspect") openLocal(local, action == "outside");
                }
                else Reply("remote");
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or
                COMException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        };
    }

    internal static bool CanPreview(CentralPath path) => PreviewTypes.Contains(path.Extension);

    private static bool IsLocalDrive(string path) =>
        new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom;
}

internal sealed partial class CentralForm
{
    private void OpenLocalT3File(CentralPath file, bool outside)
    {
        var directory = Directory.Exists(file.Path);
        if (directory || !CentralT3FileLinks.CanPreview(file)) RevealPath(file.Path, select: !directory);
        else if (outside) Process.Start(new ProcessStartInfo(file.Path) { UseShellExecute = true })?.Dispose();
        else OpenPreview(file);
    }

    private void OpenT3Asset(CentralT3Asset asset)
    {
        var tab = AddTab(null, select: false);
        tab.T3Asset = asset;
        tab.Title = Uri.UnescapeDataString(asset.Address.Segments[^1]);
        Select(tab);
    }

    private void ConfigureT3Asset(CentralTab tab, CoreWebView2 core, CentralT3Asset asset)
    {
        var address = asset.Address;
        var prefix = string.Join('/', address.AbsolutePath.Split('/').Take(4)) + "/";
        bool SameAssetFamily(string url) => CentralT3FileLinks.AssetAddress(address, null, url) is { } u &&
            u.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal);
        void Unavailable()
        {
            if (ReferenceEquals(_current, tab)) ShowFailure("Arquivo do T3 indisponível. Volte à conversa e abra o link de novo, ou use Baixar.");
        }
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.IsScriptEnabled = false;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => { e.SavesInProfile = false; e.State = CoreWebView2PermissionState.Deny; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != address.AbsoluteUri;
        core.FrameNavigationStarting += (_, e) => e.Cancel = !(SameAssetFamily(e.Uri) || e.Uri == "about:blank" ||
            e.Uri.StartsWith("chrome-extension://mhjfbmdgcfjbbpaeojofohoefgiehjai/", StringComparison.Ordinal));
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var url = e.Request.Uri;
            if ((e.Request.Method is "GET" or "HEAD" && SameAssetFamily(url)) || url.StartsWith("data:", StringComparison.Ordinal) ||
                url.StartsWith("chrome-extension://mhjfbmdgcfjbbpaeojofohoefgiehjai/", StringComparison.Ordinal)) return;
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
        };
        var downloadAsked = false;
        core.DownloadStarting += (_, e) =>
        {
            e.Handled = true;
            e.Cancel = true;
            if (downloadAsked || e.DownloadOperation.Uri != address.AbsoluteUri || !ReferenceEquals(_current, tab)) return;
            downloadAsked = true;
            var name = CentralT3Policy.SafeName(e.ResultFilePath);
            var deferral = e.GetDeferral();
            void Ask()
            {
                try
                {
                    var path = !IsDisposed && ReferenceEquals(_current, tab) && tab.View is { IsDisposed: false }
                        ? CentralT3Host.AskWhereDialog(this, name) : null;
                    if (path is not null && tab.View is { IsDisposed: false })
                    {
                        e.ResultFilePath = path;
                        e.Cancel = false;
                        e.Handled = false;
                    }
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
                finally { Complete(); }
            }
            void Complete()
            {
                try { deferral.Complete(); }
                catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            }
            try { BeginInvoke(Ask); }
            catch (InvalidOperationException) { Complete(); }
        };
        core.NavigationCompleted += (_, e) => { if (!e.IsSuccess && e.HttpStatusCode >= 400) Unavailable(); };
        core.Navigate(address.AbsoluteUri);
    }
}
