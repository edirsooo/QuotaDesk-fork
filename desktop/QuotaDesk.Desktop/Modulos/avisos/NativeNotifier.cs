using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace QuotaDesk.Desktop.Modulos.Avisos;

/// <summary>
/// Sends native desktop notifications without ever invoking a shell:
/// - Linux: notify-send with ArgumentList and "--" before title/body;
/// - macOS: osascript with a fixed AppleScript receiving title and body through argv.
/// Every child process runs with a strict timeout and is killed and reaped if it hangs.
/// </summary>
internal static class NativeNotifier
{
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 1000;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(4);

    // Fixed AppleScript: user or quota text is never interpolated into the script source.
    internal const string MacScriptLine1 = "on run argv";
    // Counted from the end: right whether or not osascript hands the "--" over as the first item of argv.
    internal const string MacScriptLine2 = "display notification (item -1 of argv) with title (item -2 of argv)";
    internal const string MacScriptLine3 = "end run";

    // Part of macOS. Never looked up on PATH, where another program could answer by the same name.
    internal const string MacExecutable = "/usr/bin/osascript";

    public static string SanitizeTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "QuotaDesk";
        var sb = new StringBuilder(Math.Min(raw.Length, MaxTitleLength + 1));
        var lastWasSpace = false;
        foreach (var ch in raw)
        {
            if (ch == '\0') continue;
            var normalized = ch is '\r' or '\n' or '\t' ? ' ' : ch;
            if (char.IsControl(normalized)) continue;
            if (normalized == ' ')
            {
                if (sb.Length == 0 || lastWasSpace) continue;
                lastWasSpace = true;
            }
            else
            {
                lastWasSpace = false;
            }
            sb.Append(normalized);
            if (sb.Length > MaxTitleLength) break;
        }
        var text = sb.ToString().Trim();
        if (text.Length == 0) return "QuotaDesk";
        return text.Length <= MaxTitleLength ? text : text[..(MaxTitleLength - 1)].TrimEnd() + "…";
    }

    public static string SanitizeBody(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(Math.Min(raw.Length, MaxBodyLength + 1));
        var prevCr = false;
        foreach (var ch in raw)
        {
            if (ch == '\0') continue;
            if (ch == '\r')
            {
                sb.Append('\n');
                prevCr = true;
            }
            else if (ch == '\n')
            {
                if (!prevCr) sb.Append('\n');
                prevCr = false;
            }
            else
            {
                prevCr = false;
                if (ch == '\t') sb.Append(' ');
                else if (!char.IsControl(ch)) sb.Append(ch);
            }
            if (sb.Length > MaxBodyLength) break;
        }
        var text = sb.ToString().Trim();
        return text.Length <= MaxBodyLength ? text : text[..(MaxBodyLength - 1)].TrimEnd() + "…";
    }

    public static ProcessStartInfo BuildLinuxStartInfo(string title, string text, string executable)
    {
        var psi = BaseStartInfo(executable);
        psi.ArgumentList.Add("-a");
        psi.ArgumentList.Add("QuotaDesk");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add("quotadesk");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(SanitizeTitle(title));
        psi.ArgumentList.Add(SanitizeBody(text));
        return psi;
    }

    public static ProcessStartInfo BuildMacStartInfo(string title, string text)
    {
        var psi = BaseStartInfo(MacExecutable);
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(MacScriptLine1);
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(MacScriptLine2);
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(MacScriptLine3);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(SanitizeTitle(title));
        psi.ArgumentList.Add(SanitizeBody(text));
        return psi;
    }

    public static ProcessStartInfo? BuildForCurrentPlatform(string title, string text, string? pathEnv = null)
    {
        if (OperatingSystem.IsLinux())
        {
            var exe = FindExecutable("notify-send", pathEnv);
            return exe is null ? null : BuildLinuxStartInfo(title, text, exe);
        }
        if (OperatingSystem.IsMacOS()) return File.Exists(MacExecutable) ? BuildMacStartInfo(title, text) : null;
        return null;
    }

    public static Task<bool> TrySendAsync(NoticeMessage message, CancellationToken ct) =>
        TrySendAsync(message, DefaultTimeout, ct);

    public static async Task<bool> TrySendAsync(NoticeMessage message, TimeSpan timeout, CancellationToken ct)
    {
        var psi = BuildForCurrentPlatform(message.Title, message.Text);
        if (psi is null) return false;
        return await RunProcessAsync(psi, timeout, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a child process with ArgumentList, drains stdout/stderr to avoid pipe deadlocks, enforces a hard timeout,
    /// and guarantees the process tree is terminated and reaped on timeout or cancellation. Never throws.
    /// The same limit covers the drains: a grandchild that keeps the pipe open after the child left cannot hold the caller.
    /// </summary>
    public static async Task<bool> RunProcessAsync(ProcessStartInfo psi, TimeSpan timeout, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        Process? process = null;
        StreamReader? output = null, error = null;
        try
        {
            process = new Process { StartInfo = psi };
            if (!process.Start()) return false;
            try { process.StandardInput.Close(); } catch (Exception) { }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);

            var drains = Task.WhenAll(
                DrainQuietlyAsync(output = process.StandardOutput, linked.Token),
                DrainQuietlyAsync(error = process.StandardError, linked.Token));
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                KillAndReap(process);
                return false;
            }
            // The child already answered: an open pipe does not turn a delivered notice into a failed one.
            try { await drains.WaitAsync(linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            if (process is not null) KillAndReap(process);
            return false;
        }
        finally
        {
            // Process.Dispose leaves the streams it handed out open.
            output?.Dispose();
            error?.Dispose();
            process?.Dispose();
        }
    }

    public static string? FindExecutable(string name, string? pathEnv = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
            return IsExecutableFile(name) ? name : null;

        var rawPath = pathEnv ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        foreach (var dir in rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(trimmed)) continue; // "." or a relative entry depends on the current folder
            string candidate;
            try { candidate = Path.Combine(trimmed, name); }
            catch (ArgumentException) { continue; }
            if (IsExecutableFile(candidate)) return candidate;
        }
        return null;
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (OperatingSystem.IsWindows()) return true;
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static ProcessStartInfo BaseStartInfo(string fileName) => new()
    {
        FileName = fileName,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };

    private static async Task DrainQuietlyAsync(StreamReader reader, CancellationToken ct)
    {
        try { await reader.BaseStream.CopyToAsync(Stream.Null, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
    }

    private static void KillAndReap(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(500);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or AggregateException) { }
    }
}
