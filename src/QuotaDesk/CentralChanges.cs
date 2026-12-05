using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

internal sealed record ChangePart(string Diff, string Label, bool Clipped);
internal sealed record ResponseFile(string Path, string Kind, ChangePart[] Parts, bool Clipped)
{
    private const int MaxText = 384_000;
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    internal static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static ResponseFile[] Read(JsonElement message, string cwd)
    {
        if (!message.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return [];
        var result = new List<ResponseFile>();
        int remaining = MaxText;
        foreach (var file in files.EnumerateArray().Take(128))
        {
            var path = Text(file, "path");
            if (path is null || path.Length > 2048 || CentralPath.Resolve(path, cwd) is null) continue;
            var parts = new List<ChangePart>();
            var clipped = Flag(file, "clipped");
            if (file.TryGetProperty("parts", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in data.EnumerateArray().Take(32))
                {
                    var diff = Text(part, "diff");
                    if (diff is null) continue;
                    int size = Math.Min(diff.Length, Math.Min(48_000, remaining));
                    if (size == 0 && diff.Length != 0) { clipped = true; break; }
                    var label = Text(part, "label") ?? "Mudança";
                    parts.Add(new(diff[..size], label[..Math.Min(180, label.Length)], size < diff.Length || Flag(part, "clipped")));
                    remaining -= size;
                }
                clipped |= data.GetArrayLength() > 32;
            }
            var kind = Text(file, "kind") switch
            {
                "add" => "add", "update" => "update", "delete" => "delete", "write" => "write", _ => "delivery"
            };
            result.Add(new(path, kind, [.. parts], clipped));
        }
        return [.. result];
    }
}

internal sealed partial class CentralForm
{
    private const string ChangesOrigin = "https://mudancas.quotadesk/";
    private const string ChangesPage = ChangesOrigin + "diff-view.html";
    private static readonly SemaphoreSlim ThumbnailSlots = new(2);

    private void OpenChanges(CentralTab source, JsonElement message, string cwd)
    {
        var files = ResponseFile.Read(message, cwd).Where(file => file.Kind != "delivery").ToArray();
        if (files.Length == 0) { Post(source, new { t = "hint", text = "Nenhum diff disponível." }); return; }
        var path = ResponseFile.Text(message, "path");
        var tab = new CentralTab
        {
            Id = "changes" + ++_extra, Title = "Mudanças", Url = "about:blank", Closable = true,
            DiffJson = JsonSerializer.Serialize(new { t = "diffData", files, path }, ResponseFile.Wire)
        };
        _tabs.Add(tab);
        Select(tab);
    }

    private static void ConfigureChanges(CentralTab tab, CoreWebView2 core, string json)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping("mudancas.quotadesk", Path.Combine(AppContext.BaseDirectory, "central"),
            CoreWebView2HostResourceAccessKind.Deny);
        CentralSkin.Watch(core);
        core.NavigationStarting += (_, e) => { if (e.Uri != ChangesPage) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += (_, e) =>
        {
            if (e.Source != ChangesPage) return;
            try
            {
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                if (ResponseFile.Text(message.RootElement, "t") != "ready") return;
                tab.PageReady = true;
                PostDirect(tab, json);   // this page never has lines waiting
            }
            catch (JsonException) { }
        };
        core.Navigate(ChangesPage);
    }

    private async Task SendThumbnailAsync(CentralTab tab, string cwd, string? path, string? request)
    {
        if (request is null || request.Length > 16) return;
        var file = CentralPath.Resolve(path, cwd);
        if (file is null || !ThumbnailSlots.Wait(0))
        {
            Post(tab, new { t = "fileThumb", request });
            return;
        }
        string? url;
        try { url = await Task.Run(() => ThumbnailUrl(file)); }
        finally { ThumbnailSlots.Release(); }
        Post(tab, new { t = "fileThumb", request, url });
    }

    private static string? ThumbnailUrl(CentralPath file)
    {
        const int maxBytes = 192 * 1024;
        var mime = file.Extension.ToLowerInvariant() switch
        {
            ".png" => "png", ".jpg" or ".jpeg" => "jpeg", ".gif" => "gif", ".webp" => "webp", _ => null
        };
        if (mime is null) return null;
        try
        {
            var root = Path.GetPathRoot(file.Path);
            if (root is null || new DriveInfo(root).DriveType != DriveType.Fixed) return null;
            FileSystemInfo? entry = new FileInfo(file.Path);
            while (entry is not null)
            {
                if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                entry = entry is FileInfo info ? info.Directory : ((DirectoryInfo)entry).Parent;
            }
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length is < 12 or > maxBytes) return null;
            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            var data = bytes.AsSpan();
            bool valid = mime switch
            {
                "png" => data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
                "jpeg" => data[0] == 255 && data[1] == 216 && data[2] == 255,
                "gif" => data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8),
                "webp" => data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8),
                _ => false
            };
            return valid ? $"data:image/{mime};base64," + Convert.ToBase64String(bytes) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }
}
