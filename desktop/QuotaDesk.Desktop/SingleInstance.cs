using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using AIUsageMonitor;

namespace QuotaDesk.Desktop;

/// <summary>
/// One QuotaDesk per user. Named events, which the Windows app uses, do not exist outside Windows: here the first
/// instance keeps a file locked (the system frees the lock when the process ends, however it ends) and listens on a
/// local socket beside it; a second start finds the lock taken, asks the first to show its panel and leaves.
/// 01/12/2026: the request is a whole line ("abrir") and so is the answer, sent only after the panel was shown: "ok",
/// or "saindo" when the first one is leaving. Nothing else counts as having been heard.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    internal enum Heard
    {
        /// <summary>Nobody listening (or the line was cut): the lock may be about to be freed.</summary>
        Nobody,
        /// <summary>The panel was shown.</summary>
        Shown,
        /// <summary>It is leaving: the lock will be free in a moment.</summary>
        Leaving,
        /// <summary>It took the connection and did not answer in time.</summary>
        Silent
    }

    private const int LongestLine = 32;

    /// <summary>Connecting, sending and waiting for the answer, all together.</summary>
    internal static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(5);
    /// <summary>How long a start insists while the other one is leaving.</summary>
    private static readonly TimeSpan LeavingLimit = TimeSpan.FromSeconds(8);
    /// <summary>How long it insists with the lock taken and nobody listening (two starts almost together).</summary>
    private static readonly TimeSpan NobodyLimit = TimeSpan.FromSeconds(1.5);

    private readonly FileStream _lock;
    private readonly Socket? _listener;
    private readonly string _socketPath;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(FileStream held, Socket? listener, string socketPath)
    {
        _lock = held;
        _listener = listener;
        _socketPath = socketPath;
    }

    internal static string SocketPath(string folder)
    {
        var path = Path.Combine(folder, "quotadesk-desktop.sock");
        // macOS limits sockaddr_un to 104 bytes, including the terminator.
        if (Encoding.UTF8.GetByteCount(path) <= 100) return path;
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(folder))))[..20];
        var name = ".qd-" + id + ".sock";
        if (OperatingSystem.IsMacOS())
        {
            // The per-user Darwin directory is independent of the launching shell's TMPDIR.
            var buffer = new byte[1024];
            var count = (int)ConfStr(65537, buffer, (nuint)buffer.Length);
            if (count > 1 && count <= buffer.Length)
            {
                var local = Path.Combine(Encoding.UTF8.GetString(buffer, 0, count - 1), name);
                if (Encoding.UTF8.GetByteCount(local) <= 100) return local;
            }
        }
        if (OperatingSystem.IsLinux()) return "\0qd-" + id;
        var temp = Path.Combine(Path.GetTempPath(), name);
        if (Encoding.UTF8.GetByteCount(temp) <= 100) return temp;
        // TMPDIR itself can be a long directory (test runs, sandboxed apps).
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(user, name);
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "confstr")]
    private static extern nuint ConfStr(int key, [System.Runtime.InteropServices.Out] byte[] value, nuint size);

    internal static string LockPath(string folder) => Path.Combine(folder, "quotadesk-desktop.lock");

    /// <summary>
    /// The lock, or null when another instance keeps it (that one was asked to show its panel, and
    /// <paramref name="answered"/> says whether it said that it did). One that is leaving is waited for, and its lock taken.
    /// <paramref name="showRequested"/> is called, on a thread of the pool, each time a later start asks; its task ends
    /// with true when the panel was shown and false when the app is leaving. It can be called before the app has a
    /// screen, so it must not touch one.
    /// </summary>
    public static SingleInstance? TryAcquire(string folder, Func<Task<bool>> showRequested, out bool answered)
    {
        answered = false;
        Directory.CreateDirectory(folder);
        var socketPath = SocketPath(folder);
        Stopwatch? leaving = null, nobody = null;
        var silent = false;
        FileStream held;
        while (true)
        {
            try
            {
                held = new FileStream(LockPath(folder), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException)
            {
                if (silent) return null;
                var heard = Ask(socketPath, AnswerLimit);
                if (heard == Heard.Shown) { answered = true; return null; }
                // The other one may be on its way in (lock taken, socket a moment later) or on its way out (lock about
                // to be freed): both are looked at again, the lock first.
                if (heard == Heard.Leaving) leaving ??= Stopwatch.StartNew();
                if (heard == Heard.Nobody) nobody ??= Stopwatch.StartNew();
                // No answer in all that time: it may have ended with the request in its hands, so the lock is tried once more.
                silent = heard == Heard.Silent;
                if (silent) continue;
                if (leaving is not null ? leaving.Elapsed >= LeavingLimit : nobody is null || nobody.Elapsed >= NobodyLimit) return null;
                Thread.Sleep(120);
            }
        }

        Socket? listener = null;
        try
        {
            // The lock is ours, so a socket file still there is from a run that ended without cleaning up.
            if (File.Exists(socketPath)) File.Delete(socketPath);
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            listener.Listen(4);
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Without the socket the lock still keeps one instance; a second start just cannot bring the panel up.
            ErrorLog.Write("Instância única: socket", ex);
            listener?.Dispose();
            listener = null;
        }
        var instance = new SingleInstance(held, listener, socketPath);
        if (listener is not null) _ = Task.Run(() => instance.AcceptLoopAsync(showRequested));
        return instance;
    }

    private async Task AcceptLoopAsync(Func<Task<bool>> showRequested)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptAsync(_stop.Token);
                // Each one on its own: a program that connects and says nothing does not hold the others.
                _ = Task.Run(() => AnswerAsync(client, showRequested));
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (_stop.IsCancellationRequested) return; }
        }
    }

    private static async Task AnswerAsync(Socket client, Func<Task<bool>> showRequested)
    {
        using (client)
        using (var limit = new CancellationTokenSource(AnswerLimit))
        {
            try
            {
                if (await ReadLineAsync(client, limit.Token) != "abrir") return;
                // While the screen does not answer nothing is said: the other side must not believe it was heard.
                var shown = await showRequested().WaitAsync(limit.Token);
                await SendLineAsync(client, shown ? "ok" : "saindo", limit.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            // A request that could not be passed on must not end the listening for the next ones.
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Instância única: pedido", ex); }
        }
    }

    /// <summary>Asks the instance that is running to show its panel, and waits for what it says.</summary>
    internal static Heard Ask(string socketPath, TimeSpan limit) => Task.Run(() => AskAsync(socketPath, limit)).GetAwaiter().GetResult();

    private static async Task<Heard> AskAsync(string socketPath, TimeSpan limit)
    {
        using var deadline = new CancellationTokenSource(limit);
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), deadline.Token);
            await SendLineAsync(socket, "abrir", deadline.Token);
            return await ReadLineAsync(socket, deadline.Token) switch { "ok" => Heard.Shown, "saindo" => Heard.Leaving, _ => Heard.Nobody };
        }
        catch (OperationCanceledException) { return Heard.Silent; }
        catch (Exception ex) when (ex is SocketException or IOException or ArgumentException) { return Heard.Nobody; }
    }

    /// <summary>A stream has no messages: what was sent as one piece can arrive in several, so it is read up to the line's end.</summary>
    internal static async Task<string?> ReadLineAsync(Socket socket, CancellationToken stop)
    {
        var line = new byte[LongestLine];
        for (var length = 0; length < line.Length;)
        {
            var read = await socket.ReceiveAsync(line.AsMemory(length), SocketFlags.None, stop);
            if (read == 0) return null;
            length += read;
            var end = Array.IndexOf(line, (byte)'\n', 0, length);
            if (end >= 0) return Encoding.ASCII.GetString(line, 0, end);
        }
        return null;
    }

    internal static async Task SendLineAsync(Socket socket, string line, CancellationToken stop)
    {
        ReadOnlyMemory<byte> left = Encoding.ASCII.GetBytes(line + "\n");
        while (left.Length > 0) left = left[await socket.SendAsync(left, SocketFlags.None, stop)..];
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Dispose();
        try { if (_listener is not null && File.Exists(_socketPath)) File.Delete(_socketPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _lock.Dispose();
    }
}
