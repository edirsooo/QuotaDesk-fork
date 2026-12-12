using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIUsageMonitor;

namespace QuotaDesk.Desktop;

/// <summary>
/// The secret of this installation that Claude Code's hooks carry in "Authorization". Random, kept in a file of the data
/// folder that only the user can read, and (necessarily) written in the hooks of ~/.claude/settings.json.
/// </summary>
internal static class ClaudeSecret
{
    public const int Length = 64;   // 32 random bytes, in hexadecimal

    public static string FilePath(string dataDirectory) => Path.Combine(dataDirectory, "claude-hooks.key");

    /// <summary>Null when there is none yet, or when what is there is not one.</summary>
    public static string? Read(string dataDirectory)
    {
        try
        {
            var path = FilePath(dataDirectory);
            if (!File.Exists(path) || new FileInfo(path).Length > 256) return null;
            var text = File.ReadAllText(path).Trim();
            return text.Length == Length && text.All(char.IsAsciiHexDigitLower) ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string Create(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var secret = Convert.ToHexStringLower(RandomBytes(Length / 2));
        SettingsFile.Replace(FilePath(dataDirectory), Encoding.ASCII.GetBytes(secret + "\n"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return secret;
    }

    /// <summary>
    /// From the system's own generator. Outside Windows it is read from the kernel: .NET's RandomNumberGenerator (and its
    /// SHA-256) load OpenSSL on Linux and end the whole process when it is not installed (seen in debian:bookworm-slim).
    /// </summary>
    internal static byte[] RandomBytes(int count)
    {
        if (OperatingSystem.IsWindows()) return RandomNumberGenerator.GetBytes(count);
        var bytes = new byte[count];
        using var source = new FileStream("/dev/urandom", FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0);
        source.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Compared without stopping at the first difference. Only the length, which is not secret, can end it earlier.</summary>
    public static bool Matches(string? sent, string? expected)
    {
        if (expected is null) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent ?? ""), Encoding.UTF8.GetBytes(expected));
    }
}

/// <summary>
/// Claude Code's source on macOS and Linux (01/12/2026). The state and the quotas are the app's own ClaudeIntegration (the
/// Windows app's file, linked and unchanged); the door is this one. ClaudeIntegration answers any local program, as the
/// Windows app always did. Here the port is taken first, so its own receiver finds it taken and never starts, and only
/// a POST to /claude/&lt;event&gt; with the secret of this installation reaches it.
/// </summary>
internal sealed partial class ClaudeReceiver : IAgentSource
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ClaudeIntegration _inner;
    private readonly string _dataDirectory;
    private readonly ConcurrentDictionary<string, bool> _asked = new(StringComparer.Ordinal);

    /// <summary>The one of the running app; null in the modes that open no port.</summary>
    public static ClaudeReceiver? Current { get; private set; }

    public int Port { get; }
    public bool Listening { get; }
    public string Id => _inner.Id;
    public event Action? Changed { add => _inner.Changed += value; remove => _inner.Changed -= value; }

    public ClaudeReceiver() : this(ClaudeIntegration.Port, HostSystem.DataDirectory) => Current = this;

    /// <summary>Tests: another port (0 = any free one).</summary>
    internal ClaudeReceiver(int port, string dataDirectory)
    {
        _dataDirectory = dataDirectory;
        _listener = new TcpListener(IPAddress.Loopback, port);
        Port = port;
        try
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Listening = true;
        }
        catch (SocketException) { }

        try
        {
            _inner = new ClaudeIntegration();
            // Only when the port was freed between the two tries, or in a test on another port: the linked receiver must not stay open.
            if (_inner.ListenerError.Length == 0) ListenerOf(_inner).Stop();
            SetListenerError(_inner, Listening ? "" : $"Porta local {port} ocupada: hooks do Claude indisponíveis.");
        }
        catch { _listener.Stop(); throw; }
        if (Listening) _ = Task.Run(AcceptLoopAsync);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Apply")]
    private static extern int Apply(ClaudeIntegration source, string eventName, byte[] body);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ListenerError")]
    private static extern void SetListenerError(ClaudeIntegration source, string value);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_listener")]
    private static extern ref TcpListener ListenerOf(ClaudeIntegration source);

    public AgentStatus GetStatus(DateTimeOffset now) => _inner.GetStatus(now);
    public Task RefreshQuotaAsync(bool force) => _inner.RefreshQuotaAsync(force);
    public void SetForeground(bool visible) => ((IAgentSource)_inner).SetForeground(visible);

    /// <summary>
    /// Whether whoever answers at the port now is this very object: asked through the network, with a new number each time,
    /// so "the port opened" is not taken for "what goes there comes here". Not on the screen's thread.
    /// </summary>
    public bool Verify() => VerifyAt(Port);

    internal bool VerifyAt(int port)
    {
        if (!Listening || _stop.IsCancellationRequested) return false;
        var number = Convert.ToHexStringLower(ClaudeSecret.RandomBytes(16));
        _asked[number] = false;
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(2) };
            using var answer = http.Send(new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{Identity}{number}"));
            // The answer is not what counts (anybody can answer): the number has to have arrived here.
            return answer.IsSuccessStatusCode && _asked.TryGetValue(number, out var arrived) && arrived;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException) { return false; }
        finally { _asked.TryRemove(number, out _); }
    }

    private const string Identity = "/quotadesk/identity/";

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => HandleAsync(client));
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { break; }
            catch (SocketException) { if (!_stop.IsCancellationRequested) await Task.Delay(200); }
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var (status, answer) = await AnswerAsync(stream, timeout.Token);
                if (status == 0) return;
                var content = Encoding.ASCII.GetBytes(answer);
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Refused")}\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, timeout.Token);
                await stream.WriteAsync(content, timeout.Token);
                if (status != 200) await DrainAsync(client, stream);
            }
            catch (Exception ex) when (ex is IOException or SocketException or JsonException or OperationCanceledException or InvalidOperationException or FormatException or OverflowException)
            {
                // Hooks are observational: a malformed request only closes its own connection.
            }
        }
    }

    /// <summary>A refusal leaves the body unread; closing then would reset the connection and the sender would never see the answer.</summary>
    private static async Task DrainAsync(TcpClient client, NetworkStream stream)
    {
        client.Client.Shutdown(SocketShutdown.Send);
        using var brief = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var waste = new byte[8192];
        for (var total = 0; total < MaxBody;)
        {
            var n = await stream.ReadAsync(waste, brief.Token);
            if (n == 0) return;
            total += n;
        }
    }

    private async Task<(int Status, string Answer)> AnswerAsync(NetworkStream stream, CancellationToken token)
    {
        if (await ReadHeaderAsync(stream, token) is not { } header) return (0, "");
        var lines = header.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length < 2) return (400, "{}");
        string? Header(string name) => lines.Skip(1).FirstOrDefault(x => x.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();

        // A web page can reach 127.0.0.1 too (DNS rebinding, a plain form post): refused as in the Windows app.
        if (Header("Host") is { } host && !LocalHost().IsMatch(host)) return (403, "{}");
        if (Header("Origin") is { Length: > 0 } origin && WebOrigin().IsMatch(origin) && !LocalOrigin().IsMatch(origin)) return (403, "{}");

        if (request[0] == "GET" && request[1].StartsWith(Identity, StringComparison.Ordinal))
            return (_asked.TryUpdate(request[1][Identity.Length..], true, false) ? 200 : 404, "{}");

        if (request[0] != "POST" || !request[1].StartsWith("/claude/", StringComparison.Ordinal)) return (404, "{}");
        // Before the body is read or the event looked at.
        var sent = Header("Authorization");
        var bearer = sent is not null && sent.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? sent[7..].Trim() : "";
        if (!ClaudeSecret.Matches(bearer, ClaudeSecret.Read(_dataDirectory))) return (401, "{}");

        byte[] body;
        if (string.Equals(Header("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase)) body = await ReadChunkedAsync(stream, token);
        else
        {
            var length = int.TryParse(Header("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            if (length > MaxBody) return (413, "{}");
            body = new byte[length];
            await stream.ReadExactlyAsync(body, token);
        }
        return (Apply(_inner, request[1]["/claude/".Length..], body), "{}");
    }

    private const int MaxBody = 4_000_000;

    private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new List<byte>(1024);
        var one = new byte[1];
        while (header.Count < 16384)
        {
            if (await stream.ReadAsync(one, token) == 0) return null;
            header.Add(one[0]);
            var n = header.Count;
            if (n >= 4 && header[n - 4] == 13 && header[n - 3] == 10 && header[n - 2] == 13 && header[n - 1] == 10)
                return Encoding.ASCII.GetString(header.ToArray(), 0, n - 4);
        }
        return null;
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 1024)
        {
            if (await stream.ReadAsync(one, token) == 0) throw new IOException("closed");
            if (one[0] == 10) break;
            if (one[0] != 13) bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static async Task<byte[]> ReadChunkedAsync(NetworkStream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        while (true)
        {
            var size = int.Parse((await ReadLineAsync(stream, token)).Split(';')[0].Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            if (size == 0) { await ReadLineAsync(stream, token); break; }
            if (size < 0 || buffer.Length + size > MaxBody) throw new InvalidOperationException("too large");
            var chunk = new byte[size];
            await stream.ReadExactlyAsync(chunk, token);
            buffer.Write(chunk);
            await ReadLineAsync(stream, token);
        }
        return buffer.ToArray();
    }

    [GeneratedRegex(@"^(127\.0\.0\.1|localhost|\[::1\])(:\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalHost();

    [GeneratedRegex("^https?://", RegexOptions.IgnoreCase)]
    private static partial Regex WebOrigin();

    [GeneratedRegex(@"^https?://(127\.0\.0\.1|localhost)(:\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalOrigin();

    public void Dispose()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        _stop.Cancel();
        _listener.Stop();
        _inner.Dispose();
    }
}
