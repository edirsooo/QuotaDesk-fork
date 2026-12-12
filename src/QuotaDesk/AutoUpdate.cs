using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Updates for other PCs on the local network without sending a package.
/// One PC publishes each build (--publish-update) as a manifest signed with the update key, and serves it on
/// the local network (PhoneServer). The other reads it every few hours, checks the signature and every file's SHA-256, and
/// swaps the whole folder while the app restarts (the previous folder is kept as "QuotaDesk.anterior").
/// </summary>
internal static class UpdateFeed
{
    internal sealed record FileEntry(string P, string H, long S);
    internal sealed record Manifest(string Product, string Version, string Build, List<FileEntry> Files);

    /// <summary>Public key for LAN updates: supports dedicated UpdateSigningKey metadata with SigningKey fallback for older peers.</summary>
    private const string SigningKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEFDJPcEf08KNzZBFvVCpkhea9H0ZL+H/siDE5u68U3JccbqRl4GY17OQLHu74tPi34oTlKdlOxaHDAXgB5TGM4Q==";
    private static string? UpdateSigningKey =>
        typeof(UpdateFeed).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateSigningKey")?.Value;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    /// <summary>The feed sits beside the publishing install (..\update-feed), never inside it.</summary>
    public static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "update-feed"));
    public static bool Available => File.Exists(Path.Combine(Folder, "manifest.json")) && File.Exists(Path.Combine(Folder, "manifest.sig"));

    /// <summary>Same files as the package for another PC: binaries, fonts, the Central's page and scripts. No personal data.</summary>
    public static bool Shipped(string rel)
    {
        rel = rel.Replace('\\', '/');
        if (rel.Contains("..") || Path.IsPathRooted(rel) || rel.StartsWith('/')) return false;
        var parts = rel.Split('/');
        var ext = Path.GetExtension(rel).ToLowerInvariant();
        if (parts.Length == 1)
            return ext == ".dll" || rel is "QuotaDesk.exe" or "createdump.exe" or "QuotaDesk.deps.json" or "QuotaDesk.runtimeconfig.json" or "claude-statusline.ps1";
        if (parts.Length == 2 && parts[0] == "fonts") return ext is ".ttf" or ".otf" || parts[1].StartsWith("OFL-");
        if (parts.Length == 2 && parts[0] == "central") return ext is ".html" or ".py" or ".js" or ".css";   // the pages load their scripts and styles
        if (parts.Length == 2 && parts[0] == "integrations") return ext == ".py";
        return false;
    }

    public static string Sha(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    /// <summary>--publish-update &lt;app folder&gt; &lt;private key file&gt;: writes the signed manifest beside the app folder.</summary>
    public static int Publish(string appDir, string keyFile, TextWriter log)
    {
        appDir = Path.GetFullPath(appDir);
        if (!File.Exists(Path.Combine(appDir, "QuotaDesk.exe"))) { log.WriteLine("Pasta do app sem QuotaDesk.exe."); return 2; }
        if (!File.Exists(keyFile)) { log.WriteLine("Chave de assinatura não encontrada: a atualização não foi publicada."); return 3; }
        var files = Directory.GetFiles(appDir, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Rel: Path.GetRelativePath(appDir, f).Replace('\\', '/')))
            .Where(f => Shipped(f.Rel))
            .OrderBy(f => f.Rel, StringComparer.Ordinal)
            .Select(f => new FileEntry(f.Rel, Sha(f.Full), new FileInfo(f.Full).Length)).ToList();
        var version = FileVersionInfo.GetVersionInfo(Path.Combine(appDir, "QuotaDesk.exe")).ProductVersion ?? "0";
        var manifest = new Manifest("QuotaDesk", version.Split('+')[0], DateTime.UtcNow.ToString("yyyyMMddHHmmss"), files);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(File.ReadAllText(keyFile).Trim()), out _);
        var sig = key.SignData(bytes, HashAlgorithmName.SHA256);
        var folder = Path.GetFullPath(Path.Combine(appDir, "..", "update-feed"));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "manifest.json.tmp"), bytes);
        File.WriteAllText(Path.Combine(folder, "manifest.sig.tmp"), Convert.ToBase64String(sig));
        File.Move(Path.Combine(folder, "manifest.json.tmp"), Path.Combine(folder, "manifest.json"), overwrite: true);
        File.Move(Path.Combine(folder, "manifest.sig.tmp"), Path.Combine(folder, "manifest.sig"), overwrite: true);
        File.WriteAllText(Path.Combine(folder, "app-folder.txt"), appDir);
        log.WriteLine($"Atualização publicada: versão {manifest.Version}, build {manifest.Build}, {files.Count} arquivos.");
        return 0;
    }

    public static Manifest? Verify(byte[] manifest, string signature)
    {
        try
        {
            var pubKey = !string.IsNullOrWhiteSpace(UpdateSigningKey) ? UpdateSigningKey! : SigningKey;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pubKey), out _);
            if (!key.VerifyData(manifest, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256)) return null;
            var m = JsonSerializer.Deserialize<Manifest>(manifest, Json);
            return m is { Product: "QuotaDesk", Files.Count: > 10 } && m.Files.All(f => Shipped(f.P) && f.H.Length == 64) ? m : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException) { return null; }
    }

    private static (byte[] Bytes, Manifest Parsed, string AppDir)? _served;

    /// <summary>The /update/ part of the home server: the manifest, its signature and the files it lists (nothing else).</summary>
    public static (int, string, byte[], bool) Serve(string path)
    {
        try
        {
            var folder = Folder;
            var manifestFile = Path.Combine(folder, "manifest.json");
            if (!File.Exists(manifestFile)) return (404, "text/plain", "sem atualização publicada"u8.ToArray(), false);
            var bytes = File.ReadAllBytes(manifestFile);
            if (_served is not { } s || !s.Bytes.AsSpan().SequenceEqual(bytes))
            {
                var parsed = JsonSerializer.Deserialize<Manifest>(bytes, Json)!;
                var appDir = File.Exists(Path.Combine(folder, "app-folder.txt")) ? File.ReadAllText(Path.Combine(folder, "app-folder.txt")).Trim() : AppContext.BaseDirectory;
                _served = s = (bytes, parsed, appDir);
            }
            if (path == "/update/manifest.json") return (200, "application/json", bytes, false);
            if (path == "/update/manifest.sig") return (200, "text/plain", File.ReadAllBytes(Path.Combine(folder, "manifest.sig")), false);
            if (path.StartsWith("/update/f/", StringComparison.Ordinal))
            {
                var rel = path["/update/f/".Length..];
                if (!Shipped(rel) || s.Parsed.Files.FirstOrDefault(f => f.P == rel) is not { } entry) return (404, "text/plain", "não listado"u8.ToArray(), false);
                var file = Path.Combine(s.AppDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file)) return (404, "text/plain", "ausente"u8.ToArray(), false);
                return (200, "application/octet-stream", File.ReadAllBytes(file), false);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NullReferenceException) { }
        return (404, "text/plain", "não encontrado"u8.ToArray(), false);
    }
}

/// <summary>The receiving side: checks the source, downloads what changed, swaps the folder and restarts.</summary>
internal sealed class AutoUpdater : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Func<bool> _canRestart;
    private readonly Action<string, string> _notice;
    private readonly Func<Action, bool> _exit;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(3) };
    private readonly CancellationTokenSource _stop = new();
    public string Status { get; private set; } = "Ainda não verificado.";
    public static string StatePath => Path.Combine(ClaudeIntegration.DataDirectory, "update-state.json");

    private sealed record State(string? Installed, string? Pending, DateTimeOffset? CheckedAt, string? PendingDll = null);

    public AutoUpdater(AppSettings settings, Func<bool> canRestart, Action<string, string> notice, Func<Action, bool> exit)
    {
        _settings = settings;
        _canRestart = canRestart;
        _notice = notice;
        _exit = exit;
    }

    /// <summary>The publishing PC (with the feed beside its install) never updates itself.</summary>
    public static bool IsPublisher => UpdateFeed.Available;

    public void Start()
    {
        AnnounceFinished();
        _ = LoopAsync();
    }

    private static State LoadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new(null, null, null) : new(null, null, null); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(null, null, null); }
    }

    private static void SaveState(State s)
    {
        try { Directory.CreateDirectory(ClaudeIntegration.DataDirectory); File.WriteAllText(StatePath, JsonSerializer.Serialize(s)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>First start after a swap: says so once.</summary>
    private void AnnounceFinished()
    {
        var s = LoadState();
        if (s.Pending is not { } build) return;
        var dll = Path.Combine(AppContext.BaseDirectory, "QuotaDesk.dll");
        // The swap may have failed (folder in use): only the new files prove the update arrived.
        if (s.PendingDll is { } want && File.Exists(dll) && UpdateFeed.Sha(dll) != want) return;
        SaveState(s with { Installed = build, Pending = null, PendingDll = null });
        _notice("QuotaDesk atualizado", "A versão nova chegou de outro PC da rede local e já está rodando. A anterior ficou guardada em QuotaDesk.anterior.");
    }

    private async Task LoopAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), _stop.Token);
            while (!_stop.IsCancellationRequested)
            {
                // A package made for another PC brings the address of the publishing PC beside the exe.
                if (string.IsNullOrWhiteSpace(_settings.UpdateSource) && File.Exists(Path.Combine(AppContext.BaseDirectory, "update-source.txt")))
                {
                    _settings.UpdateSource = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "update-source.txt")).Trim();
                    _settings.Save();
                }
                // The distributed edition is updated from its releases: a home feed carries someone else's edition.
                await Task.Delay(TimeSpan.FromHours(3), _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    public static string Normalize(string source)
    {
        source = source.Trim();
        if (!source.Contains("://")) source = "http://" + source;
        var uri = new Uri(source);
        var port = uri.IsDefaultPort ? 8790 : uri.Port;
        return $"{uri.Scheme}://{uri.Host}:{port}/update/";
    }

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Returns a line for the settings page. One check at a time (the timer and the button never overlap).</summary>
    public async Task<string> CheckAsync(CancellationToken token, bool applyNow = true, bool dryRun = false)
    {
        if (!await _one.WaitAsync(0, token).ConfigureAwait(false)) return Status = "Já estou verificando a atualização: espere um instante.";
        try { return await Task.Run(() => CheckOnceAsync(token, applyNow, dryRun), token).ConfigureAwait(false); }
        finally { _one.Release(); }
    }

    /// <summary>A build older than the one installed is never applied (an old feed or a replayed manifest).</summary>
    internal static bool IsOlder(string candidate, string? installed) =>
        installed is { Length: > 0 } && string.CompareOrdinal(candidate, installed) < 0;

    /// <summary>When this program was compiled (UTC, same format as a feed's build).</summary>
    internal static string? OwnBuild => typeof(AutoUpdater).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildStamp")?.Value;

    internal static string? Newest(string? a, string? b) => IsOlder(a ?? "", b) ? b : a ?? b;

    private volatile bool _applying;

    /// <summary>A window where something may be half written holds the update: any window of the program counts, known or
    /// not, except the ones that only show things. Asking each screen for its drafts always left one out.</summary>
    internal static Form? InputWindow(IEnumerable<Form> open) => open.FirstOrDefault(f => !f.IsDisposed && f.Visible
        && f is not (MonitorForm or DockForm or QuotaFlyout or PcFlyout or InfoPopup or NoticePopupForm or VolumePopup));

    private async Task<string> CheckOnceAsync(CancellationToken token, bool applyNow, bool dryRun)
    {
        if (_applying) return Status;   // already downloaded and waiting: the folder it waits with is not touched again
        string? scratch = null;
        try
        {
            var root = Normalize(_settings.UpdateSource ?? "");
            var bytes = await _http.GetByteArrayAsync(root + "manifest.json", token).ConfigureAwait(false);
            var sig = await _http.GetStringAsync(root + "manifest.sig", token).ConfigureAwait(false);
            if (UpdateFeed.Verify(bytes, sig) is not { } manifest) return Status = "A atualização recebida não tem a assinatura do QuotaDesk: ignorada.";
            var state = LoadState() with { CheckedAt = DateTimeOffset.Now };
            // A fresh install has no saved state, and an old feed would replace it: the build's own stamp also counts.
            var floor = Newest(state.Installed, OwnBuild);
            if (IsOlder(manifest.Build, floor))
                return Status = $"O PC que publica tem uma versão mais antiga (build {manifest.Build}) que a instalada aqui ({floor}): nada a fazer.";
            var here = AppContext.BaseDirectory.TrimEnd('\\', '/');
            var changed = manifest.Files.Where(f =>
            {
                var local = Path.Combine(here, f.P.Replace('/', Path.DirectorySeparatorChar));
                return !File.Exists(local) || new FileInfo(local).Length != f.S || UpdateFeed.Sha(local) != f.H;
            }).ToList();
            if (changed.Count == 0)
            {
                if (!dryRun) SaveState(state with { Installed = manifest.Build });
                return Status = $"Em dia: versão {manifest.Version} (build {manifest.Build}), conferida {DateTime.Now:dd/MM HH:mm}.";
            }
            // A dry run (--check-update, another process) never shares the folder a waiting update is about to install.
            var stage = dryRun ? Path.Combine(Path.GetTempPath(), "qd-check-update-" + Guid.NewGuid().ToString("N")) : here + ".novo-" + manifest.Build;
            if (dryRun) scratch = stage;
            if (Directory.Exists(stage)) Directory.Delete(stage, true);   // a half-finished download of this same build
            CopyTree(here, stage);
            var buffer = new byte[65536];
            foreach (var f in changed)
            {
                var dest = Path.Combine(stage, f.P.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var net = await _http.GetStreamAsync(root + "f/" + Uri.EscapeDataString(f.P).Replace("%2F", "/"), token).ConfigureAwait(false))
                await using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
                {
                    int n;
                    while ((n = await net.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        hasher.AppendData(buffer, 0, n);
                        await fs.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                    }
                }
                if (Convert.ToHexString(hasher.GetHashAndReset()) != f.H) { Directory.Delete(stage, true); return Status = $"Arquivo corrompido no download ({f.P}): tento de novo mais tarde."; }
            }
            if (!dryRun) SaveState(state with { Pending = manifest.Build, PendingDll = manifest.Files.FirstOrDefault(f => f.P == "QuotaDesk.dll")?.H });
            Status = $"Versão {manifest.Version} (build {manifest.Build}) baixada: {changed.Count} arquivo(s) novos.";
            if (applyNow)
            {
                // Apart from this check: the button that asks for it is in a window that itself holds the update.
                _applying = true;
                Status = Waiting;
                _ = Task.Run(async () =>
                {
                    try { await ApplyWhenFreeAsync(here, stage, _stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { _applying = false; }
                    catch (Exception ex)
                    {
                        Status = $"A versão nova foi baixada, mas não entrou ({ex.GetType().Name}): tento de novo mais tarde.";
                        _applying = false;
                    }
                });
            }
            return Status;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UriFormatException or UnauthorizedAccessException)
        {
            return Status = $"Sem contato com {_settings.UpdateSource} ({ex.GetType().Name}). O PC que publica precisa estar ligado, com o QuotaDesk aberto, na mesma rede.";
        }
        finally
        {
            // Whatever the result, what a dry run downloaded goes away with it.
            try { if (scratch is not null && Directory.Exists(scratch)) Directory.Delete(scratch, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    internal const string Waiting = "Versão nova baixada: entra sozinha quando a Central e as outras janelas do QuotaDesk estiverem fechadas, sem foco, render ou limpeza em andamento.";

    /// <summary>Waits until no conversation of the Central is working, then hands over to the swap script and quits.</summary>
    private async Task ApplyWhenFreeAsync(string here, string stage, CancellationToken token)
    {
        while (!_canRestart())
        {
            Status = Waiting;
            await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
        }
        var psi = SwapStartInfo(here, stage);
        // A conversation, a draft or something unsaved may appear meanwhile: the swap only starts with the app
        // agreeing, at that instant, to close. Quitting may still wait for a cleanup, so the swap script has no time limit.
        _notice("Atualizando o QuotaDesk", "Versão nova recebida de outro PC da rede local. O QuotaDesk fecha e abre de novo em alguns segundos.");
        await Task.Delay(1500, token).ConfigureAwait(false);
        while (!_exit(() => Process.Start(psi))) await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
    }

    internal static ProcessStartInfo SwapStartInfo(string here, string stage)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        // Only compiled script text is executable. Pass paths separately, including any PowerShell metacharacters.
        const string command = "& {\n" + SwapScript + "\n} -Wait $env:QD_SWAP_PID -Dest $env:QD_SWAP_DEST -New $env:QD_SWAP_STAGE -Old $env:QD_SWAP_OLD -Exe $env:QD_SWAP_EXE";
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) })
            psi.ArgumentList.Add(arg);
        psi.Environment["QD_SWAP_PID"] = Environment.ProcessId.ToString();
        psi.Environment["QD_SWAP_DEST"] = here;
        psi.Environment["QD_SWAP_STAGE"] = stage;
        psi.Environment["QD_SWAP_OLD"] = here + ".anterior";
        psi.Environment["QD_SWAP_EXE"] = Path.Combine(here, "QuotaDesk.exe");
        return psi;
    }

    // Waits for the app to close, keeps the current folder as .anterior and puts the new one in its place; on any
    // failure the old folder comes back and logs the failure. Then it opens the app again.
    internal const string SwapScript = """
param([int]$Wait, [string]$Dest, [string]$New, [string]$Old, [string]$Exe)
$ErrorActionPreference = 'Stop'
try { Wait-Process -Id $Wait -ErrorAction SilentlyContinue } catch { }
Start-Sleep -Milliseconds 800
$moved = $false
try {
  if (Test-Path -LiteralPath $Old) { Remove-Item -LiteralPath $Old -Recurse -Force }
  for ($i = 0; $i -lt 20; $i++) { try { Move-Item -LiteralPath $Dest -Destination $Old; $moved = $true; break } catch { Start-Sleep -Milliseconds 500 } }
  if (-not $moved) { throw 'pasta em uso' }
  Move-Item -LiteralPath $New -Destination $Dest
} catch {
  try {
    $log = Join-Path $env:LOCALAPPDATA 'AIUsageMonitor\error.log'
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding UTF8 -Value ("[" + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + "] atualizacao: " + $_.Exception.Message)
  } catch { }
  if ($moved -and -not (Test-Path -LiteralPath $Dest)) { Move-Item -LiteralPath $Old -Destination $Dest }
}
Start-Process -FilePath $Exe -ArgumentList '--open'
""";

    public void Dispose()
    {
        _stop.Cancel();
        _http.Dispose();
    }
}
