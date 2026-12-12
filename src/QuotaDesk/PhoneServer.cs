using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>The last reading of the panel, for the phone page, the Telegram summary and the Central's table.</summary>
internal static class QuotaBoard
{
    private static readonly object Sync = new();
    private static IReadOnlyList<AgentStatus> _agents = [];
    private static PcSnapshot? _pc;
    private static IReadOnlyList<string> _todo = [];
    public static event Action? Updated;

    public static IReadOnlyList<AgentStatus> Agents { get { lock (Sync) return _agents; } }
    public static PcSnapshot? Pc { get { lock (Sync) return _pc; } }
    public static IReadOnlyList<string> Todo { get { lock (Sync) return _todo; } }

    public static void Publish(IReadOnlyList<AgentStatus> agents) { lock (Sync) _agents = agents; Updated?.Invoke(); }
    public static void PublishPc(PcSnapshot? pc) { lock (Sync) _pc = pc; }
    public static void PublishTodo(IReadOnlyList<string> lines) { lock (Sync) _todo = lines; }

    /// <summary>The tightest window of an agent: (label, used %, renews at).</summary>
    public static (string Label, double Used, DateTimeOffset? ResetsAt)? Tightest(AgentStatus a)
    {
        if (a.Id == "antigravity") return ModelChoice.Current(a) is { } m ? (m.Group ?? m.Label, m.UsedPercent, m.ResetsAt) : null;
        var w = a.Quota.Windows.Where(w => w.Kind != WindowKind.Other).OrderBy(w => w.Waiting).ThenByDescending(w => w.UsedPercent).FirstOrDefault();
        return w is null ? null : (w.Kind switch { WindowKind.FiveHour => "5 horas", WindowKind.Weekly => "semanal", WindowKind.Monthly => "mensal", _ => w.Label }, w.UsedPercent, w.ResetsAt);
    }

    /// <summary>Plain-text summary (Telegram, the phone page's title).</summary>
    public static string Summary(DateTimeOffset now)
    {
        var sb = new StringBuilder();
        foreach (var a in Agents)
        {
            if (a.Id == "creative")
            {
                foreach (var (_, q, _) in a.Services ?? [])
                    if (q.Credits is { } c)
                        sb.AppendLine($"🎨 {q.Name}: {CreditFigures.N(c.Available)}" + (c.Allowance is { } t ? $" de {CreditFigures.N(t)}" : "") + " créditos" +
                            (q.RenewsAt is { } r ? $" · renova {r.LocalDateTime:dd/MM}" : "") + (q.Alert is { } al ? $" · ⚠ {al.ToLowerInvariant()}" : ""));
                continue;
            }
            if (Tightest(a) is not { } w) { sb.AppendLine($"• {a.Name}: " + (ModelChoice.Off(a) ? "indisponível" : "sem leitura")); continue; }
            var renew = w.ResetsAt is { } at && at > now ? $" · renova {(at - now).TotalHours switch { < 1 => $"em {(int)(at - now).TotalMinutes} min", < 24 => $"às {at.LocalDateTime:HH:mm}", _ => at.LocalDateTime.ToString("dd/MM HH:mm") }}" : "";
            sb.AppendLine($"{(w.Used >= 90 ? "🔴" : w.Used >= 70 ? "🟡" : "🟢")} {a.Name}: {w.Used:0}% ({w.Label}){renew}");
        }
        if (Pc is { } pc)
        {
            sb.AppendLine($"💻 PC: CPU {pc.CpuPercent:0}%" + (pc.GpuPercent is { } g ? $" · GPU {g:0}%" : "") + $" · RAM {pc.RamPercent:0}%" + (pc.CpuTempC is { } t ? $" · {t:0}°C" : ""));
            if (pc.Task is { } task) sb.AppendLine("🎬 " + task.Line + (task.Eta is { } eta ? $" · falta {PcText.Span(eta)}" : ""));
        }
        foreach (var line in Todo.Take(5)) sb.AppendLine("📝 " + line);
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// A tiny web server on the local network: the phone page with the rooms and the cards (installable on the home
/// screen), and the signed update feed other PCs on the local network read. Raw sockets: no admin rights, no URL reservation.
/// The page needs the key in its address; the update feed is public on the network but signed with the update signing key.
/// </summary>
internal sealed class PhoneServer : IDisposable
{
    private readonly int _port;
    private readonly string _key;
    private readonly Func<Task<byte[]?>> _scene;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private readonly SemaphoreSlim _slots = new(16, 16);   // at most 16 requests at once; the rest are closed at once
    private byte[]? _sceneCache;
    private DateTime _sceneAt;
    public string? Error { get; private set; }

    public PhoneServer(int port, string key, Func<Task<byte[]?>> scene)
    {
        _port = port;
        _key = key;
        _scene = scene;
    }

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>Addresses the phone can open (every IPv4 of an active network card).</summary>
    public static IReadOnlyList<string> Addresses(int port, string key)
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var ip in nic.GetIPProperties().UnicastAddresses)
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address) && !ip.Address.ToString().StartsWith("169.254."))
                        list.Add($"http://{ip.Address}:{port}/?k={key}");
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    public void Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();
            var listener = _listener;
            _ = Task.Run(() => AcceptAsync(listener));
        }
        catch (SocketException ex) { Error = $"A porta {_port} está em uso ou bloqueada ({ex.SocketErrorCode})."; _listener = null; }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        var failures = 0;
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(_stop.Token); failures = 0; }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException ex)
            {
                // A connection reset by the other side while being accepted does not stop the server; a port
                // that keeps failing is given up on, and said so.
                if (_stop.IsCancellationRequested) return;
                if (++failures >= 20) { Error = $"A porta {_port} parou de responder ({ex.SocketErrorCode})."; return; }
                try { await Task.Delay(100 * failures, _stop.Token); }
                catch (Exception stop) when (stop is OperationCanceledException or ObjectDisposedException) { return; }
                continue;
            }
            bool taken;
            try { taken = IsHomeNetwork((client.Client.RemoteEndPoint as IPEndPoint)?.Address) && _slots.Wait(0); }
            catch (ObjectDisposedException) { client.Dispose(); return; }
            if (!taken) { client.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { await ServeAsync(client); }
                finally { try { _slots.Release(); } catch (ObjectDisposedException) { } }
            });
        }
    }

    /// <summary>
    /// Only addresses of a home/office network answer (10.x, 172.16–31.x, 192.168.x, 100.64/10 of a VPN like Tailscale,
    /// link-local and this PC). A port opened on the router by mistake does not expose the page or the feed to the internet.
    /// </summary>
    internal static bool IsHomeNetwork(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ||
               (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 15000;
            try
            {
                var stream = client.GetStream();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                var buffer = new byte[8192];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read), cts.Token);
                    if (n == 0) break;
                    read += n;
                    if (Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n\r\n")) break;
                }
                var head = Encoding.ASCII.GetString(buffer, 0, read);
                var end = head.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) { await Respond(stream, 400, "text/plain", []); return; }
                var lines = head[..end].Split("\r\n");
                var first = lines[0].Split(' ');
                if (first.Length < 2 || first[0] != "GET") { await Respond(stream, 405, "text/plain", "GET only"u8.ToArray()); return; }
                var (status, type, body, cache) = await RouteAsync(first[1], lines, (IPEndPoint)client.Client.LocalEndPoint!, (IPEndPoint)client.Client.RemoteEndPoint!);
                await Respond(stream, status, type, body, cache);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or UriFormatException or ArgumentException) { }
        }
    }

    private static async Task Respond(NetworkStream stream, int status, string type, byte[] body, bool cache = false)
    {
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Error" };
        var header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n" +
            $"Cache-Control: {(cache ? "max-age=3600" : "no-store")}\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
        await stream.WriteAsync(body);
    }

    private static string UnescapeStrict(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '%') continue;
            if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2]))
                throw new UriFormatException("Malformed percent encoding.");
            i += 2;
        }
        return Uri.UnescapeDataString(value);
    }

    internal static (string Path, Dictionary<string, string> Query) Split(string target)
    {
        var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = target.IndexOf('?');
        var rawPath = i < 0 ? target : target[..i];
        var path = UnescapeStrict(rawPath);
        if (i >= 0)
            foreach (var part in target[(i + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0) q[UnescapeStrict(part[..eq])] = UnescapeStrict(part[(eq + 1)..].Replace('+', ' '));
            }
        return (path, q);
    }

    private bool KeyOk(Dictionary<string, string> q) =>
        q.TryGetValue("k", out var k) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(k), Encoding.UTF8.GetBytes(_key));

    internal static bool UpdateHostAllowed(string[] headers, IPEndPoint local, string machine, string suffix)
    {
        var hosts = headers.Skip(1).Where(h => h.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hosts.Length != 1) return false;
        var authority = hosts[0][5..].Trim();
        bool Matches(string name) => string.Equals(authority, $"{name}:{local.Port}", StringComparison.OrdinalIgnoreCase)
            || local.Port == 80 && string.Equals(authority, name, StringComparison.OrdinalIgnoreCase);
        return Matches(local.Address.ToString()) || Matches(machine) || Matches(machine + ".local")
            || suffix.Length > 0 && Matches(machine + "." + suffix)
            || IPAddress.IsLoopback(local.Address) && Matches("localhost");
    }

    internal static bool UpdatePeerAllowed(IPAddress local, IPAddress peer, IPAddress mask, bool tailnet = false)
    {
        if (!IsHomeNetwork(local) || !IsHomeNetwork(peer)) return false;
        if (IPAddress.IsLoopback(local) || IPAddress.IsLoopback(peer))
            return IPAddress.IsLoopback(local) && IPAddress.IsLoopback(peer);
        var a = local.GetAddressBytes();
        var b = peer.GetAddressBytes();
        var m = mask.GetAddressBytes();
        if (a.Length != 4 || b.Length != 4 || m.Length != 4 || a[0] == 169 || b[0] == 169) return false;
        // Tailscale assigns /32s. Its adapter authenticates tailnet peers before these packets arrive.
        if (a[0] == 100 && a[1] is >= 64 and <= 127) return tailnet && b[0] == 100 && b[1] is >= 64 and <= 127;
        return m.Any(value => value != 0) && Enumerable.Range(0, 4).All(i => (a[i] & m[i]) == (b[i] & m[i]));
    }

    private static bool UpdateRequestAllowed(string[] headers, IPEndPoint local, IPEndPoint peer)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            {
                var properties = nic.GetIPProperties();
                var tailnet = nic.Name.Equals("Tailscale", StringComparison.OrdinalIgnoreCase)
                    || nic.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
                foreach (var ip in properties.UnicastAddresses)
                    if (ip.Address.Equals(local.Address) && UpdatePeerAllowed(local.Address, peer.Address, ip.IPv4Mask, tailnet))
                        return UpdateHostAllowed(headers, local, Environment.MachineName, properties.DnsSuffix);
            }
        }
        catch (NetworkInformationException) { }
        return false;
    }

    private async Task<(int, string, byte[], bool)> RouteAsync(string target, string[] headers, IPEndPoint local, IPEndPoint peer)
    {
        string path;
        Dictionary<string, string> q;
        try { (path, q) = Split(target); }
        catch (UriFormatException) { return (400, "text/plain; charset=utf-8", "pedido inválido"u8.ToArray(), false); }
        if (path.StartsWith("/update/", StringComparison.Ordinal))
            return UpdateRequestAllowed(headers, local, peer) ? UpdateFeed.Serve(path) : (403, "text/plain", [], false);
        if (path == "/icon.png") return (200, "image/png", Icon(), true);
        if (!KeyOk(q)) return (403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Acesso não autorizado: chave ausente ou inválida."), false);
        switch (path)
        {
            case "/" or "/index.html":
                return (200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PhonePage.Html.Replace("__KEY__", _key)), false);
            case "/manifest.webmanifest":
                var manifest = JsonSerializer.Serialize(new
                {
                    name = "QuotaDesk", short_name = "QuotaDesk", start_url = "/?k=" + _key, display = "standalone",
                    background_color = "#090a14", theme_color = "#090a14", icons = new[] { new { src = "/icon.png", sizes = "192x192", type = "image/png" } }
                });
                return (200, "application/manifest+json", Encoding.UTF8.GetBytes(manifest), false);
            case "/api/status":
                return (200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(StatusJson(DateTimeOffset.Now)), false);
            case "/scene.png" or "/scene.jpg":
                if (_sceneCache is null || DateTime.UtcNow - _sceneAt > TimeSpan.FromSeconds(15))
                {
                    var png = await _scene().ConfigureAwait(false);
                    if (png is not null) (_sceneCache, _sceneAt) = (png, DateTime.UtcNow);
                }
                return _sceneCache is { } bytes ? (200, "image/jpeg", bytes, false) : (404, "text/plain", "sem imagem"u8.ToArray(), false);
        }
        return (404, "text/plain", "não encontrado"u8.ToArray(), false);
    }

    private static byte[]? _icon;
    private static byte[] Icon()
    {
        if (_icon is not null) return _icon;
        using var bmp = new Bitmap(192, 192);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(9, 10, 20));
            using var icon = TrayIconRenderer.CreateIcon(128, TrayIconRenderer.Logo);
            using var b = icon.ToBitmap();
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.DrawImage(b, new Rectangle(16, 16, 160, 160));
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return _icon = ms.ToArray();
    }

    public static string StatusJson(DateTimeOffset now)
    {
        var agents = QuotaBoard.Agents;
        var list = new List<object>();
        foreach (var a in agents)
        {
            if (a.Id == "creative")
            {
                foreach (var (id, q, _) in a.Services ?? [])
                    list.Add(new
                    {
                        id = "credit:" + id, name = q.Name, kind = "credit", color = Hex(CreditChoice.Service(id)?.Accent ?? Theme.Amber),
                        available = q.Credits?.Available, allowance = q.Credits?.Allowance,
                        used = q.Find(WindowKind.Monthly)?.UsedPercent, renews = q.RenewsAt, alert = q.Alert, severe = q.AlertSevere,
                        at = q.UpdatedAt, stale = q.Stale || q.Credits is { UsedUnconfirmed: true }
                    });
                continue;
            }
            var windows = (a.Id == "antigravity" ? (ModelChoice.Current(a) is { } m ? [m] : Array.Empty<LimitWindow>()) : a.Quota.Windows.Where(w => w.Kind != WindowKind.Other))
                .Select(w => new { label = w.Kind switch { WindowKind.FiveHour => "5 horas", WindowKind.Weekly => "Semanal", WindowKind.Monthly => "Mensal", _ => w.Group ?? w.Label }, used = Math.Round(w.UsedPercent, 1), resets = w.ResetsAt })
                .ToList();
            list.Add(new { id = a.Id, name = a.Name, kind = "ai", color = Hex(Theme.Look(a.Id).Accent), state = a.State.ToString().ToLowerInvariant(), windows, at = a.Quota.UpdatedAt, stale = a.Quota.Stale || a.Quota.Windows.Any(w => w.Waiting), error = ModelChoice.Off(a) ? "indisponível (desativado pelo serviço)" : a.Quota.Error });
        }
        var pc = QuotaBoard.Pc;
        return JsonSerializer.Serialize(new
        {
            at = now,
            cards = list,
            pc = pc is null ? null : new
            {
                cpu = Math.Round(pc.CpuPercent), gpu = pc.GpuPercent is { } g ? Math.Round(g) : (double?)null, ram = Math.Round(pc.RamPercent),
                cpuTemp = pc.CpuTempC, gpuTemp = pc.GpuTempC, verdict = pc.VerdictLabel,
                task = pc.Task is { } t ? new { line = t.Line, progress = t.Progress, eta = t.Eta?.TotalSeconds } : null
            },
            todo = QuotaBoard.Todo
        });
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener?.Stop(); } catch (SocketException) { }
        _listener = null;
        _slots.Dispose();
        _stop.Dispose();
    }
}
