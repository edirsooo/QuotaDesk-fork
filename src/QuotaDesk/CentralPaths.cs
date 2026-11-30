using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

internal sealed record CentralPath(string Path, int? Line)
{
    private static readonly Regex Drive = new(@"^[A-Za-z]:[\\/]");
    private static readonly Regex LineSuffix = new(@":([0-9]+)$");
    private static readonly Regex Device = new(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] Invalid = ['<', '>', ':', '"', '|', '?', '*'];
    private static readonly HashSet<string> PreviewTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".avif", ".ico", ".svg",
        ".pdf", ".html", ".htm", ".mp4", ".webm", ".ogv", ".mov", ".m4v"
    };
    // Shell associations for these types can run code or follow another target.
    private static readonly HashSet<string> RevealTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psd1", ".psm1", ".ps1xml", ".lnk", ".pif", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".hta", ".scr", ".msi", ".msp", ".msix", ".appx", ".appinstaller",
        ".reg", ".cpl", ".dll", ".ocx", ".sys", ".drv", ".url", ".website", ".scf", ".inf", ".sct", ".msc",
        ".application", ".xbap", ".jar", ".py", ".pyw", ".pl", ".rb", ".sh", ".msh", ".mht", ".mhtml",
        ".library-ms", ".search-ms", ".settingcontent-ms", ".diagcab", ".rdp"
    };

    public string Extension => System.IO.Path.GetExtension(Path);
    public bool Markdown => Extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
        Extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    public bool CanPreview => PreviewTypes.Contains(Extension);
    public bool RevealOnly => Extension.Length == 0 || RevealTypes.Contains(Extension);

    public static CentralPath? Resolve(string? value, string cwd, int? line = null)
    {
        var raw = value?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.Length > 32767 || raw.Any(char.IsControl)) return null;
        if (raw.StartsWith('<') && raw.EndsWith('>')) raw = raw[1..^1];
        if (raw.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[8..];
            if (raw.Contains('#') || raw.Contains('?')) return null;
            raw = Uri.UnescapeDataString(raw);
            if (!Drive.IsMatch(raw)) return null;
        }
        var suffix = LineSuffix.Match(raw);
        if (suffix.Success && suffix.Index > 1)
        {
            if (!int.TryParse(suffix.Groups[1].Value, out var parsed) || parsed < 1) return null;
            line ??= parsed;
            raw = raw[..suffix.Index];
        }
        bool absolute = Drive.IsMatch(raw);
        if ((!absolute && (raw.StartsWith('\\') || raw.StartsWith('/') || !Drive.IsMatch(cwd))) ||
            raw.Length == 0 || raw.Any(char.IsControl)) return null;
        var tail = absolute ? raw[3..] : raw;
        if (tail.IndexOfAny(Invalid) >= 0 || tail.Split('\\', '/').Any(part =>
            Device.IsMatch(part) || (part is not ("." or "..") && (part.EndsWith(' ') || part.EndsWith('.'))))) return null;
        try
        {
            var full = absolute ? System.IO.Path.GetFullPath(raw) : System.IO.Path.GetFullPath(raw, cwd);
            return new(System.IO.Path.TrimEndingDirectorySeparator(full), line is > 0 ? line : null);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }
}

internal sealed partial class CentralForm
{
    private const string DocumentOrigin = "https://documentos.quotadesk/";
    private const string DocumentPage = DocumentOrigin + "doc-preview.html";
    private const int DocumentLimit = 1024 * 1024;

    private static int? ReadPathLine(JsonElement message) =>
        message.TryGetProperty("line", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var line) && line > 0 ? line : null;

    private async Task ClassifyPathsAsync(CentralTab tab, JsonElement message, string cwd, string? codexCwd)
    {
        if (!message.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Array ||
            !message.TryGetProperty("request", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var request)) return;
        var links = new List<(string Path, string Agent)>();
        foreach (var item in paths.EnumerateArray().Take(32))
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String) continue;
            var agent = item.TryGetProperty("agent", out var a) && a.ValueKind == JsonValueKind.String && a.GetString() == "codex" ? "codex" : "";
            links.Add((path.GetString()!, agent));
        }
        var folders = await Task.Run(() => links.Select(link =>
        {
            var resolved = CentralPath.Resolve(link.Path, link.Agent == "codex" ? codexCwd ?? cwd : cwd);
            return resolved is not null && Directory.Exists(resolved.Path);
        }).ToArray());
        Post(tab, new { t = "pathTypes", request, folders });
    }

    private void HandlePath(CentralTab tab, string cwd, string? value, string? action, int? line)
    {
        if (action is not (null or "open" or "copy" or "reveal")) return;
        var resolved = CentralPath.Resolve(value, cwd, line);
        if (resolved is null) { Post(tab, new { t = "hint", text = "Caminho local inválido ou sem pasta de trabalho." }); return; }
        var path = resolved.Path;
        try
        {
            if (action == "copy")
            {
                Clipboard.SetText(path);
                Post(tab, new { t = "hint", kind = "ok", text = "Caminho copiado." });
                return;
            }
            var folder = Directory.Exists(path);
            if (!folder && !File.Exists(path))
            {
                Post(tab, new { t = "hint", text = "Arquivo ou pasta indisponível: " + path });
                return;
            }
            if (action == "reveal" || folder || resolved.RevealOnly)
                RevealPath(path, select: !folder || (action == "reveal" && path != Path.GetPathRoot(path)));
            else
            {
                if (resolved.CanPreview) OpenPreview(resolved);
                else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
        {
            Post(tab, new { t = "hint", text = "Não foi possível abrir ou copiar o caminho: " + ex.Message });
        }
    }

    private static void RevealPath(string path, bool select)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        { UseShellExecute = false };
        if (select) info.Arguments = "/select,\"" + path + "\"";
        else info.ArgumentList.Add(path);
        Process.Start(info)?.Dispose();
    }

    private void OpenPreview(CentralPath preview)
    {
        var tab = new CentralTab
        {
            Id = "preview" + ++_extra, Title = Path.GetFileName(preview.Path), Url = "about:blank",
            Preview = preview, Closable = true
        };
        _tabs.Add(tab);
        Select(tab);
    }

    private void ConfigurePreview(CentralTab tab, CoreWebView2 core, CentralPath preview)
    {
        var cwd = Path.GetDirectoryName(preview.Path)!;
        var host = preview.Markdown ? "documentos.quotadesk" : $"{tab.Id}.arquivos.quotadesk";
        var origin = $"https://{host}/";
        // A video is played by a small page of its own and its bytes are handed over in pieces: the folder mapping
        // does not answer the "from byte N" requests a player makes, and the preview ended in "could not load".
        var media = MediaTypes.Contains(preview.Extension);
        var url = preview.Markdown ? DocumentPage : media ? origin + "tocar.html" : origin + Uri.EscapeDataString(Path.GetFileName(preview.Path));
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsWebMessageEnabled = preview.Markdown;
        core.Settings.IsScriptEnabled = preview.Markdown;
        // (A mapped folder answers by itself and the request never reaches this app, so a video's host is left unmapped.)
        if (!media) core.SetVirtualHostNameToFolderMapping(host, preview.Markdown ? Path.Combine(AppContext.BaseDirectory, "central") : cwd,
            CoreWebView2HostResourceAccessKind.DenyCors);
        if (preview.Markdown) CentralSkin.Watch(core);
        core.NavigationStarting += (_, e) => { if (!SamePreviewPage(e.Uri, url)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) =>
        {
            bool pdfViewer = preview.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) &&
                (e.Uri == "about:blank" || e.Uri.StartsWith("chrome-extension://mhjfbmdgcfjbbpaeojofohoefgiehjai/", StringComparison.Ordinal));
            if (!pdfViewer && !e.Uri.StartsWith(origin, StringComparison.Ordinal)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (Web(e.Request.Uri) && !e.Request.Uri.StartsWith(origin, StringComparison.Ordinal))
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            else if (media)
            {
                try { e.Response = e.Request.Uri == url ? PlayerPage(core, preview)
                        : e.Request.Uri.StartsWith(origin + "video.", StringComparison.Ordinal) ? MediaPiece(core, preview, e.Request.Headers)
                        : core.Environment.CreateWebResourceResponse(null, 404, "Not Found", ""); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
                {
                    e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                }
            }
        };
        if (preview.Markdown)
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source == DocumentPage) OnDocumentMessage(tab, preview, cwd, e.WebMessageAsJson);
            };
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled && ReferenceEquals(_current, tab))
                ShowFailure("Não foi possível carregar a prévia de " + tab.Title + ".");
        };
        core.Navigate(url);
    }

    private static readonly HashSet<string> MediaTypes = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".webm", ".ogv", ".mov", ".m4v" };
    private const long MediaPieceBytes = 8 * 1024 * 1024;   // only for "bytes=a-", where no end was asked

    private static CoreWebView2WebResourceResponse PlayerPage(CoreWebView2 core, CentralPath preview)
    {
        var html = "<!doctype html><meta charset=utf-8><title>" + System.Net.WebUtility.HtmlEncode(Path.GetFileName(preview.Path)) + "</title>" +
            "<style>html,body{height:100%;margin:0;background:#070b18}body{display:flex;align-items:center;justify-content:center}" +
            "video{max-width:100%;max-height:100%;outline:0;border-radius:10px;background:#000}</style>" +
            "<video controls preload=metadata src=\"video" + preview.Extension.ToLowerInvariant() + "\"></video>";
        return core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html; charset=utf-8\nCache-Control: no-store");
    }

    /// <summary>
    /// The piece of the file the player asked for: "a-b" and "-n" exactly, "a-" a few megabytes at a time; without
    /// "Range", the whole file. Always a stream read by WebView2 itself (never loaded into memory). .
    /// </summary>
    private static CoreWebView2WebResourceResponse MediaPiece(CoreWebView2 core, CentralPath preview, CoreWebView2HttpRequestHeaders headers)
    {
        var type = preview.Extension.ToLowerInvariant() switch { ".webm" => "video/webm", ".ogv" => "video/ogg", _ => "video/mp4" };
        var range = headers.Contains("Range") ? headers.GetHeader("Range") : null;
        // One stream is opened and measured, and the same one is served: the size cannot change between the two.
        var file = new FileStream(preview.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        try
        {
            var length = file.Length;
            if (range is null || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                return core.Environment.CreateWebResourceResponse(file, 200, "OK", $"Content-Type: {type}\nContent-Length: {length}\nAccept-Ranges: bytes\nCache-Control: no-store");
            long from, to;
            var ends = range[6..].Split(',')[0].Split('-');
            if (ends[0].Trim().Length == 0 && ends.Length > 1 && long.TryParse(ends[1], out var suffix))   // "-n": exactly the last n bytes
                (from, to) = (Math.Max(0, length - suffix), length - 1);
            else if (long.TryParse(ends[0], out var first))
            {
                // "a-b" is served exactly as asked; "a-" may be one piece at a time.
                if (ends.Length > 1 && long.TryParse(ends[1], out var last)) (from, to) = (first, Math.Min(last, length - 1));
                else (from, to) = (first, Math.Min(length - 1, first + MediaPieceBytes - 1));
            }
            else (from, to) = (length, -1);
            if (length == 0 || from >= length || from > to)
            {
                file.Dispose();
                return core.Environment.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{length}");
            }
            // The piece is read by WebView2 from the file as it plays, not copied into memory here on the UI thread.
            var piece = new FileSlice(file, from, to - from + 1);
            return core.Environment.CreateWebResourceResponse(piece, 206, "Partial Content",
                $"Content-Type: {type}\nContent-Length: {to - from + 1}\nAccept-Ranges: bytes\nCache-Control: no-store\nContent-Range: bytes {from}-{to}/{length}");
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>A read-only window of a file stream: <c>count</c> bytes from <c>start</c>; closing it closes the file.</summary>
    private sealed class FileSlice : Stream
    {
        private readonly FileStream _file;
        private readonly long _start, _count;
        private long _position;

        public FileSlice(FileStream file, long start, long count)
        {
            (_file, _start, _count) = (file, start, count);
            _file.Seek(start, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _count;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var left = _count - _position;
            if (left <= 0 || buffer.Length == 0) return 0;
            if (buffer.Length > left) buffer = buffer[..(int)left];
            if (_file.Position != _start + _position) _file.Seek(_start + _position, SeekOrigin.Begin);
            var read = _file.Read(buffer);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch { SeekOrigin.Current => _position + offset, SeekOrigin.End => _count + offset, _ => offset };
            if (target < 0) throw new IOException("Posição antes do início do trecho.");
            _position = Math.Min(target, _count);
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _file.Dispose();
            base.Dispose(disposing);
        }
    }

    private static bool SamePreviewPage(string actual, string expected) =>
        Uri.TryCreate(actual, UriKind.Absolute, out var location) && new Uri(expected).Equals(location);

    private void OnDocumentMessage(CentralTab tab, CentralPath preview, string cwd, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            string? Text(string key) => m.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            switch (Text("t"))
            {
                case "ready":
                    tab.PageReady = true;
                    Post(tab, new { t = "documentInfo", title = tab.Title, path = preview.Path });
                    using (var stream = File.OpenRead(preview.Path))
                    {
                        if (stream.Length > DocumentLimit)
                        {
                            Post(tab, new { t = "hint", text = "Arquivo grande demais para a prévia. Use Abrir no editor." });
                            break;
                        }
                        using var reader = new StreamReader(stream);
                        var buffer = new char[DocumentLimit + 1];
                        var count = reader.ReadBlock(buffer);
                        if (count > DocumentLimit) Post(tab, new { t = "hint", text = "Arquivo grande demais para a prévia. Use Abrir no editor." });
                        else Post(tab, new { t = "document", text = new string(buffer, 0, count), line = preview.Line });
                    }
                    break;
                case "editor":
                    var editor = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
                    editor.ArgumentList.Add(preview.Path);
                    Process.Start(editor)?.Dispose();
                    break;
                case "reveal":
                    HandlePath(tab, cwd, preview.Path, "reveal", null);
                    break;
                case "openPath":
                    HandlePath(tab, cwd, Text("path"), Text("action"), ReadPathLine(m));
                    break;
                case "classifyPaths":
                    _ = ClassifyPathsAsync(tab, m, cwd, null);
                    break;
                case "openExternal":
                    if (Web(Text("url"))) AddTab(Text("url"));
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or JsonException)
        {
            Post(tab, new { t = "hint", text = "Não foi possível acessar o documento: " + ex.Message });
        }
    }
}
