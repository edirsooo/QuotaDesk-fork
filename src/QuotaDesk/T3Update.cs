using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>
/// T3 Code's updates seen from the QuotaDesk. The PC's T3 downloads by itself into
/// %LOCALAPPDATA%\t3code-updater\pending (an installer + update-info.json with its sha512): this reads that folder, the
/// installed version, the newest release (latest.yml of the GitHub release, no API key) and the Mac's version over the
/// SSH the app already uses. Installing is always the user's click, after a warning: the PC's T3 is closed, its downloaded
/// installer (sha512 checked first) runs silently, T3 is opened again;
/// the Mac's service is updated by T3's own "t3 update --yes".
/// </summary>
internal static class T3Update
{
    internal sealed record State(Version? Installed, Version? Downloaded, Version? Latest, Version? Mac)
    {
        /// <summary>The PC has a newer installer already downloaded: a click installs it.</summary>
        internal bool PcReady => Installed is { } i && Downloaded is { } d && d > i;
        /// <summary>A newer release exists but the PC's T3 has not downloaded it yet (it does that by itself).</summary>
        internal bool PcWaiting => !PcReady && Installed is { } i && Latest is { } l && l > i;
        internal bool MacReady => Mac is { } m && Latest is { } l && l > m;
        internal bool Any => PcReady || MacReady;
        internal static readonly State None = new(null, null, null, null);
    }

    internal static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static string PendingFolder => Path.Combine(Local, "t3code-updater", "pending");

    private static readonly Regex VersionText = new(@"\d+\.\d+\.\d+", RegexOptions.Compiled);

    /// <summary>"0.1.15", "v0.1.15", "T3-Code-0.1.15-x64.exe", "0.1.13.0": the first x.y.z found; null when none.</summary>
    internal static Version? Parse(string? text)
    {
        if (text is null) return null;
        var m = VersionText.Match(text);
        return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
    }

    /// <summary>The newest version of a list of names (the Mac's runtime/versions folder).</summary>
    internal static Version? Newest(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim()).Where(l => l.Length > 0 && VersionText.IsMatch(l) && !l.Contains(' ')).Select(Parse).OfType<Version>().OrderDescending().FirstOrDefault();

    /// <summary>"version: '0.1.15'" of an electron-updater latest.yml.</summary>
    internal static Version? ParseLatest(string? yml)
    {
        if (yml is null) return null;
        var m = Regex.Match(yml, @"^version:\s*['""]?([0-9][0-9.]*)", RegexOptions.Multiline);
        return m.Success ? Parse(m.Groups[1].Value) : null;
    }

    internal sealed record Pending(string File, Version Version, string Sha512);

    /// <summary>The installer the T3 already downloaded (its info file names it and gives its sha512); null when there is none.</summary>
    internal static Pending? ReadPending(string? folder = null)
    {
        try
        {
            folder ??= PendingFolder;
            var info = Path.Combine(folder, "update-info.json");
            if (!File.Exists(info) || new FileInfo(info).Length > 16 * 1024) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(info));
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("fileName", out var nameElement) || nameElement.GetString() is not { Length: > 0 } name ||
                !doc.RootElement.TryGetProperty("sha512", out var shaElement) || shaElement.GetString() is not { Length: > 0 } sha) return null;
            if (name != Path.GetFileName(name) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            var file = Path.Combine(folder, name);
            return File.Exists(file) && Parse(name) is { } v ? new(file, v, sha) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static Version? InstalledPc()
    {
        try { return File.Exists(CentralT3Discovery.DesktopExe) ? Parse(FileVersionInfo.GetVersionInfo(CentralT3Discovery.DesktopExe).FileVersion) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    internal static async Task<Version?> LatestAsync(CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://github.com/pingdotgg/t3code/releases/latest/download/latest.yml");
            request.Headers.UserAgent.ParseAdd("QuotaDesk");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return text.Length < 64 * 1024 ? ParseLatest(text) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { return null; }
    }

    private const string MacVersions = "ls \"$HOME/.t3/runtime/versions\" 2>/dev/null";

    internal static async Task<Version?> MacAsync(CancellationToken token)
    {
        if (!MacQuota.Enabled) return null;
        var (ok, output, _) = await MacMonitor.RunSshAsync(MacVersions + "\necho @@END", TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        return ok ? Newest(output.Split('\n').Where(l => !l.StartsWith("@@", StringComparison.Ordinal))) : null;
    }

    internal static async Task<State> CheckAsync(CancellationToken token)
    {
        var installed = InstalledPc();
        var downloaded = ReadPending()?.Version;
        var latest = await LatestAsync(token).ConfigureAwait(false);
        var mac = await MacAsync(token).ConfigureAwait(false);
        return new(installed, downloaded, latest ?? downloaded, mac);
    }

    // ---------------------------------------------------------------- installing

    /// <summary>The sha512 of the installer, in base64, like electron-updater writes it.</summary>
    internal static async Task<bool> Sha512MatchesAsync(string file, string expected, CancellationToken token)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var hash = await SHA512.HashDataAsync(stream, token).ConfigureAwait(false);
        return string.Equals(Convert.ToBase64String(hash), expected, StringComparison.Ordinal);
    }

    private static IEnumerable<Process> T3Processes() =>
        Process.GetProcessesByName("T3 Code (Beta)").Where(p =>
        {
            try { return p.MainModule?.FileName is { } f && f.StartsWith(CentralT3Discovery.InstallFolder, StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
        });

    /// <summary>Closes the PC's T3, installs the downloaded version and opens T3 again.</summary>
    internal static async Task<(bool Ok, string Message)> InstallPcAsync(Action<string> say, CancellationToken token)
    {
        var pending = ReadPending();
        if (pending is null) return (false, "O instalador baixado pelo T3 não está mais na pasta de atualização.");
        say("Conferindo o instalador…");
        if (!await Sha512MatchesAsync(pending.File, pending.Sha512, token).ConfigureAwait(false))
            return (false, "O instalador baixado não confere com a soma SHA-512. Nada foi instalado.");
        say("Fechando o T3 Code…");
        foreach (var p in T3Processes().ToList())
        {
            try { p.Kill(entireProcessTree: true); await p.WaitForExitAsync(token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
        await Task.Delay(800, token).ConfigureAwait(false);
        say("Instalando a " + pending.Version + "…");
        try
        {
            using var installer = Process.Start(new ProcessStartInfo(pending.File, "--updated /S") { UseShellExecute = false, CreateNoWindow = true })
                ?? throw new InvalidOperationException("sem processo");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMinutes(6));
            await installer.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            if (installer.ExitCode != 0) return (false, $"O instalador terminou com código {installer.ExitCode}. Abra o T3 Code e use o botão dele.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        { return (false, "O instalador não terminou. Abra o T3 Code e use o botão dele."); }
        var now = InstalledPc();
        if (now is null || now < pending.Version) return (false, $"A versão instalada continua {now}. Abra o T3 Code e use o botão dele.");
        var launchNote = "";
        say("Abrindo o T3 Code…");
        try
        {
            var start = new ProcessStartInfo(CentralT3Discovery.DesktopExe) { UseShellExecute = false };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { launchNote += " O T3 Code não abriu sozinho."; }
        return (true, $"T3 do PC atualizado para {now}.{launchNote}");
    }

    /// <summary>The Mac's own "t3 update --yes": downloads the newest t3, switches the background service to it and restarts it.</summary>
    internal static async Task<(bool Ok, string Message)> UpdateMacAsync(Action<string> say, CancellationToken token)
    {
        say("Atualizando o T3 do Mac…");
        const string script = "T3=\"$HOME/.t3/runtime/versions/$(ls \"$HOME/.t3/runtime/versions\" | sort -V | tail -1)/t3\"\n" +
            "\"$T3\" update --yes 2>&1 | tail -n 6\n" +
            "echo @@VERSIONS\n" + MacVersions + "\necho @@END";
        var (ok, output, error) = await MacMonitor.RunSshAsync(script, TimeSpan.FromMinutes(5), token).ConfigureAwait(false);
        if (!ok) return (false, "Não deu para atualizar o Mac: " + (error.Length > 0 ? error : "sem resposta") + ".");
        var after = Newest(output[(output.IndexOf("@@VERSIONS", StringComparison.Ordinal) is var at and >= 0 ? at : 0)..].Split('\n').Where(l => !l.StartsWith("@@", StringComparison.Ordinal)));
        return after is null ? (false, "O Mac respondeu, mas não deu para conferir a versão.") : (true, $"T3 do Mac na versão {after}. O serviço reiniciou; a aba T3 reconecta sozinha.");
    }

    // ---------------------------------------------------------------- texts

    internal static string Tip(State s)
    {
        var parts = new List<string>();
        if (s.PcReady) parts.Add($"PC {s.Installed} → {s.Downloaded} (baixada)");
        else if (s.PcWaiting) parts.Add($"PC {s.Installed} → {s.Latest} (o T3 ainda vai baixar)");
        if (s.MacReady) parts.Add($"Mac {s.Mac} → {s.Latest}");
        return parts.Count == 0 ? "T3 em dia" : "Atualização do T3: " + string.Join(" · ", parts);
    }

    internal static IEnumerable<(string Name, bool Ok)> Checks()
    {
        yield return ("Atualização do T3: versão lida do nome do instalador", Parse("T3-Code-0.1.15-x64.exe") == new Version(0, 1, 15) && Parse("0.1.13.0") == new Version(0, 1, 13) && Parse("sem") is null);
        yield return ("Atualização do T3: latest.yml entrega a versão", ParseLatest("version: '0.1.15'\nfiles:\n  - url: x") == new Version(0, 1, 15) && ParseLatest("lixo") is null);
        yield return ("Atualização do T3: pasta do Mac, a maior versão vence (0.1.9 < 0.1.13)", Newest(["0.1.9", "0.1.13", "", "x y"]) == new Version(0, 1, 13) && Newest([]) is null);
        var s = new State(new(0, 1, 13), new(0, 1, 15), new(0, 1, 15), new(0, 1, 13));
        yield return ("Atualização do T3: PC e Mac com versão nova pedem clique", s.PcReady && s.MacReady && s.Any && !s.PcWaiting);
        var s2 = new State(new(0, 1, 15), new(0, 1, 15), new(0, 1, 15), new(0, 1, 15));
        yield return ("Atualização do T3: em dia não mostra nada", !s2.Any && !s2.PcWaiting && Tip(s2) == "T3 em dia");
        var s3 = new State(new(0, 1, 13), null, new(0, 1, 15), null);
        yield return ("Atualização do T3: nova mas ainda não baixada só avisa", !s3.PcReady && s3.PcWaiting && !s3.Any && Tip(s3).Contains("ainda vai baixar"));
        var dir = Path.Combine(Path.GetTempPath(), "qd-t3upd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "update-info.json"), """{"fileName":"T3-Code-0.1.15-x64.exe","sha512":"abc"}""");
            yield return ("Atualização do T3: info sem o instalador ao lado não vale", ReadPending(dir) is null);
            File.WriteAllText(Path.Combine(dir, "T3-Code-0.1.15-x64.exe"), "x");
            yield return ("Atualização do T3: instalador baixado é lido (versão e sha512)", ReadPending(dir) is { Sha512: "abc" } p && p.Version == new Version(0, 1, 15));
            File.WriteAllText(Path.Combine(dir, "update-info.json"), """{"fileName":"..\\x.exe","sha512":"abc"}""");
            yield return ("Atualização do T3: nome com caminho é recusado", ReadPending(dir) is null);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
