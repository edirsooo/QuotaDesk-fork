using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Finds the T3 Code server the user's own T3 desktop app already runs. Read-only: it reads two small files of the
/// T3 home, checks that the process named there is alive, is the official T3 executable and is the one listening on
/// exactly 127.0.0.1:port, then asks the server's public descriptor (no cookie, no redirect, short timeout, size cap)
/// and requires the same environment id as the local file. It never reads tokens, sessions or conversations, never
/// starts T3 and never scans ports. Hardened after the Codex audit of (AUDITORIA-FASE0-CODEX.md).
/// </summary>
internal static class CentralT3Discovery
{
    internal enum T3State { NotInstalled, NotRunning, Stale, Incompatible, Mismatch, Ready }

    internal sealed record T3Found(T3State State, string Detail, Uri? Origin = null, Guid EnvironmentId = default, string? ServerVersion = null, int Protocol = 0, int Pid = 0, DateTime PidStart = default);

    /// <summary>The server version the plan's contracts were checked against; another one is flagged for review.</summary>
    internal const string CheckedVersion = "0.1.13";

    internal static string Home =>
        Environment.GetEnvironmentVariable("T3CODE_HOME") is { Length: > 0 } home ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".t3");

    internal static string InstallFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "t3code");
    internal static string DesktopExe => Path.Combine(InstallFolder, "T3 Code (Beta).exe");

    internal static async Task<T3Found> FindAsync(CancellationToken token = default)
    {
        try { return await FindCoreAsync(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return new(T3State.Stale, "Falha ao procurar o T3: " + ex.GetType().Name); }
    }

    private static async Task<T3Found> FindCoreAsync(CancellationToken token)
    {
        var userdata = Path.Combine(Home, "userdata");
        var runtimeFile = Path.Combine(userdata, "server-runtime.json");
        if (!File.Exists(runtimeFile))
            return File.Exists(DesktopExe) || Directory.Exists(Home)
                ? new(T3State.NotRunning, "O T3 Code está instalado, mas não está aberto.")
                : new(T3State.NotInstalled, "O T3 Code não foi encontrado neste computador.");

        Runtime runtime;
        try { runtime = ReadRuntime(ReadSmall(runtimeFile, 16 * 1024)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        { return new(T3State.Stale, "O registro do servidor do T3 não pôde ser lido."); }
        if (CheckOrigin(runtime) is { } bad) return new(T3State.Stale, bad);

        // The local environment id is required: without it nothing proves which environment answers.
        Guid expected;
        try
        {
            if (!TryEnvironmentId(ReadSmall(Path.Combine(userdata, "environment-id"), 256), out expected))
                return new(T3State.Stale, "O identificador do ambiente local do T3 é inválido.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(T3State.Stale, "O identificador do ambiente local do T3 não pôde ser lido."); }

        // The process named in the file must be the T3 desktop executable and the one listening on exactly
        // 127.0.0.1:port (the address the window navigates to).
        var identity = ProcessIdentity(runtime.Pid);
        if (identity.Error is { } why) return new(T3State.NotRunning, why);
        switch (ListenerOwner(runtime.Port))
        {
            case { Failed: true }: return new(T3State.Stale, "Não foi possível conferir quem usa a porta do T3.");
            case { Exposed: true }: return new(T3State.Mismatch, NetworkHelp);
            case { Pid: null }: return new(T3State.NotRunning, $"Nada escuta em 127.0.0.1:{runtime.Port}.");
            case { Pid: var owner } when owner != runtime.Pid: return new(T3State.Mismatch, $"A porta {runtime.Port} pertence a outro processo.");
        }

        var origin = new Uri($"http://127.0.0.1:{runtime.Port}");
        Descriptor descriptor;
        try { descriptor = await DescribeAsync(origin, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or FormatException)
        { return new(T3State.NotRunning, "O servidor do T3 não respondeu como esperado."); }

        if (descriptor.Protocol != 2)
            return new(T3State.Incompatible, $"Protocolo do T3 desconhecido ({descriptor.Protocol}); conferir o plano antes de usar.");
        if (descriptor.EnvironmentId != expected)
            return new(T3State.Mismatch, "O servidor na porta não é o ambiente deste computador.");
        // The port may have been taken over while the descriptor was read: the owner is checked again.
        if (ListenerOwner(runtime.Port).Pid != runtime.Pid || ProcessIdentity(runtime.Pid).Start != identity.Start)
            return new(T3State.Mismatch, "O dono da porta mudou durante a verificação.");
        var version = descriptor.ServerVersion == CheckedVersion ? CheckedVersion
            : descriptor.ServerVersion is { } v && IsVersion(v) ? v : "?";
        var detail = version == CheckedVersion ? "Servidor do T3 Code encontrado." : $"Servidor do T3 Code {version} encontrado (versão nova: conferir o plano).";
        return new(T3State.Ready, detail, origin, expected, version, descriptor.Protocol, runtime.Pid, identity.Start);
    }

    /// <summary>True while the same T3 instance (pid and start time) still owns the port.</summary>
    internal static bool StillOwned(T3Found found)
    {
        if (found.Origin is not { } o || found.Pid <= 0) return false;
        if (ListenerOwner(o.Port) is not { Failed: false, Exposed: false } l || l.Pid != found.Pid) return false;
        if (ProcessIdentity(found.Pid) is not { Error: null } id || id.Start != found.PidStart) return false;
        // The published record and environment must still be the ones verified.
        try
        {
            var userdata = Path.Combine(Home, "userdata");
            var runtime = ReadRuntime(ReadSmall(Path.Combine(userdata, "server-runtime.json"), 16 * 1024));
            if (runtime.Pid != found.Pid || runtime.Port != o.Port || CheckOrigin(runtime) is not null) return false;
            return TryEnvironmentId(ReadSmall(Path.Combine(userdata, "environment-id"), 256), out var env) && env == found.EnvironmentId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        { return false; }
    }

    // ---------------------------------------------------------------- pieces (also used by the checks)

    internal sealed record Runtime(int Version, int Pid, string Host, int Port, string Origin, string? ServerVersion);

    private static string ReadSmall(string path, int max)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > max) throw new IOException("arquivo grande demais");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static Runtime ReadRuntime(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new FormatException("raiz");
        int Int(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : throw new FormatException(name);
        string Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and < 200 } s ? s : throw new FormatException(name);
        // T3 0.1.15 no longer writes "host": the origin's own host stands for it,
        // and CheckOrigin still demands 127.0.0.1.
        var origin = Str("origin");
        var host = r.TryGetProperty("host", out _) ? Str("host") : Uri.TryCreate(origin, UriKind.Absolute, out var o) ? o.Host : throw new FormatException("host");
        return new(Int("version"), Int("pid"), host, Int("port"), origin,
            r.TryGetProperty("serverVersion", out var sv) && sv.ValueKind == JsonValueKind.String ? sv.GetString() : null);
    }

    /// <summary>What to do instead of "Network access": the phone has ways in that leave T3 answering only this PC.</summary>
    internal const string NetworkHelp = "O T3 está com o acesso à rede (Network access) ligado, e a Central só abre o T3 que atende apenas este PC. "
        + "No T3, abra Settings → Sharing & access e desligue Network access. Para usar no celular junto, ligue ali o T3 Connect ou o Tailscale HTTPS. Depois clique em Verificar de novo.";

    internal static string? CheckOrigin(Runtime runtime)
    {
        if (runtime.Version != 1) return $"Versão do registro do T3 desconhecida ({runtime.Version}).";
        if (runtime.Pid <= 0) return "PID do T3 inválido.";
        if (runtime.Port is < 1024 or > 65535) return "Porta do T3 inválida.";
        if (runtime.Host != "127.0.0.1") return NetworkHelp;
        if (!Uri.TryCreate(runtime.Origin, UriKind.Absolute, out var origin)) return "Endereço do T3 inválido.";
        if (origin.Scheme != Uri.UriSchemeHttp || origin.UserInfo.Length > 0 || origin.Host != "127.0.0.1" || origin.Port != runtime.Port
            || origin.AbsolutePath != "/" || origin.Query.Length > 0 || origin.Fragment.Length > 0)
            return "Endereço do T3 diferente do esperado.";
        return null;
    }

    /// <summary>The environment id must be a whole GUID (the profile folder is named after it, so ids never collide).</summary>
    internal static bool TryEnvironmentId(string? text, out Guid id) =>
        Guid.TryParseExact(text?.Trim(), "D", out id) && id != Guid.Empty;

    private static bool IsVersion(string v) => v.Length <= 24 && v.All(c => char.IsAsciiDigit(c) || c is '.' or '-' or '+' || char.IsAsciiLetterLower(c));

    internal static bool SameOrigin(Uri origin, string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == origin.Scheme && u.Host == origin.Host && u.Port == origin.Port && u.UserInfo.Length == 0;

    internal sealed record Descriptor(Guid EnvironmentId, string? ServerVersion, int Protocol);

    internal static Descriptor ReadDescriptor(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new JsonException("raiz");
        if (!r.TryGetProperty("environmentId", out var e) || e.ValueKind != JsonValueKind.String || !TryEnvironmentId(e.GetString(), out var id))
            throw new JsonException("environmentId");
        return new(id,
            r.TryGetProperty("serverVersion", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null,
            r.TryGetProperty("orchestrationProtocolVersion", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : 0);
    }

    internal static Guid? LocalEnvironment()
    {
        try
        {
            return TryEnvironmentId(ReadSmall(Path.Combine(Home, "userdata", "environment-id"), 256), out var id) ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    internal static async Task<Descriptor> DescribeAsync(Uri origin, CancellationToken token)
    {
        using var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false, UseDefaultCredentials = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 64 * 1024 };
        using var response = await http.GetAsync(new Uri(origin, "/.well-known/t3/environment"), HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("HTTP " + (int)response.StatusCode);
        return ReadDescriptor(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
    }

    internal sealed record Identity(string? Error, DateTime Start);

    /// <summary>The process must be exactly the T3 desktop executable; its start time tells a reused PID apart.</summary>
    internal static Identity ProcessIdentity(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var path = p.MainModule?.FileName ?? "";
            if (!IsT3Server(path))
                return new($"O processo {pid} não é o T3 Code instalado.", default);
            return new(null, p.StartTime);
        }
        catch (ArgumentException) { return new("O T3 Code registrado já fechou (registro antigo).", default); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return new("Não foi possível conferir o processo do T3 (sem acesso).", default); }
    }

    /// <summary>
    /// The desktop executable, or the server it installs and keeps running on its own:
    /// exactly ~\.t3\runtime\versions\&lt;versão&gt;\t3.exe, nothing deeper and no other name.
    /// </summary>
    internal static bool IsT3Server(string path, string? home = null)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var full = Path.GetFullPath(path);
        if (string.Equals(full, Path.GetFullPath(DesktopExe), StringComparison.OrdinalIgnoreCase)) return true;
        var versions = Path.GetFullPath(Path.Combine(home ?? Home, "runtime", "versions"));
        var folder = Path.GetDirectoryName(full);
        return string.Equals(Path.GetFileName(full), "t3.exe", StringComparison.OrdinalIgnoreCase) && folder is not null
            && string.Equals(Path.GetDirectoryName(folder), versions, StringComparison.OrdinalIgnoreCase) && IsVersion(Path.GetFileName(folder));
    }

    // ---------------------------------------------------------------- who listens on a port (IPv4)

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    private const int AfInet = 2, TcpTableOwnerPidListener = 3;
    private const uint ErrorInsufficientBuffer = 122;

    internal readonly record struct Listener(int? Pid, bool Exposed, bool Failed);

    internal static Listener ListenerOwner(int port)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
            if (size <= 0) return new(null, false, true);
            size += 16 * 24;   // room for rows added between the two calls
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var result = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
                if (result == ErrorInsufficientBuffer) continue;
                if (result != 0) return new(null, false, true);
                var count = Marshal.ReadInt32(buffer);
                var rows = new List<(IPAddress Address, int Port, int Pid)>(count);
                for (var i = 0; i < count; i++)
                {
                    var row = buffer + 4 + i * 24;   // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, owningPid
                    var raw = Marshal.ReadInt32(row + 8);
                    rows.Add((new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row + 4))), ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF), Marshal.ReadInt32(row + 20)));
                }
                return Pick(rows, port);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return new(null, false, true);
    }

    /// <summary>
    /// The owner of exactly 127.0.0.1:port. A wildcard or LAN listener on the same port marks it as exposed;
    /// two different owners make it ambiguous (no owner).
    /// </summary>
    internal static Listener Pick(IEnumerable<(IPAddress Address, int Port, int Pid)> rows, int port)
    {
        var onPort = rows.Where(r => r.Port == port).ToList();
        var exposed = onPort.Any(r => !r.Address.Equals(IPAddress.Loopback));
        var exact = onPort.Where(r => r.Address.Equals(IPAddress.Loopback)).Select(r => r.Pid).Distinct().ToList();
        return new(exact.Count == 1 ? exact[0] : null, exposed, false);
    }
}
