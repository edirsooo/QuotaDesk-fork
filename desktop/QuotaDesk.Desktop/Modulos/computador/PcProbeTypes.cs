using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AIUsageMonitor;

namespace QuotaDesk.Desktop.Modulos.Computador;

/// <summary>Raw platform readings before verdict, alerts and heavy-task rules are applied.</summary>
internal sealed record RawReading(
    double? CpuPercent,
    double? CpuMhz,
    double? CpuTempC,
    GpuReading? Gpu,
    double? RamUsedGb,
    double? RamTotalGb,
    IReadOnlyList<DiskReading> Disks,
    bool? OnBattery = null,
    int? BatteryPercent = null);

/// <summary>Optional GPU metrics; null fields mean unavailable on this machine (shown as "--").</summary>
internal sealed record GpuReading(
    string? Name,
    double? UtilizationPercent,
    double? TempC,
    double? VramUsedMb,
    double? VramTotalMb,
    double? Watts);

/// <summary>Cumulative CPU ticks from Linux /proc/stat.</summary>
internal readonly record struct LinuxCpuTicks(
    ulong User,
    ulong Nice,
    ulong System,
    ulong Idle,
    ulong Iowait,
    ulong Irq,
    ulong SoftIrq,
    ulong Steal)
{
    public ulong IdleTotal => Idle + Iowait;
    public ulong Total => User + Nice + System + Idle + Iowait + Irq + SoftIrq + Steal;
}

/// <summary>Cumulative CPU ticks from macOS host_statistics(HOST_CPU_LOAD_INFO).</summary>
internal readonly record struct MacCpuTicks(uint User, uint System, uint Idle, uint Nice);

/// <summary>
/// Resolves a safe card title without ever calling <c>PcText.MachineName()</c> without an argument (which touches the
/// Windows Registry and throws PlatformNotSupportedException on macOS/Linux) and without exposing personal machine names
/// in previews or reports.
/// </summary>
internal static class PcMachineName
{
    public const string DefaultTitle = "Computador";
    private static readonly Regex LetterSpaceDigits = new(@"\b([A-Za-z]) (\d+)\b", RegexOptions.CultureInvariant);

    /// <summary>Returns "Computador" in preview/sample modes; otherwise an explicit user nickname or clean hardware model.</summary>
    public static string Resolve(string? configuredName, bool isPreviewOrSample, Func<string?>? modelReader = null)
    {
        if (isPreviewOrSample) return DefaultTitle;
        if (!string.IsNullOrWhiteSpace(configuredName))
            return PcText.MachineName(configuredName);
        var model = CleanHardwareModel(modelReader?.Invoke());
        return model ?? DefaultTitle;
    }

    /// <summary>What firmware writes when nobody filled the field in.</summary>
    private static readonly HashSet<string> Blanks = new(StringComparer.OrdinalIgnoreCase)
    {
        "None", "Not Specified", "Not Applicable", "Not Available", "Unknown", "Undefined", "Type1Family", "Type1ProductConfigId"
    };

    /// <summary>Lenovo writes a factory code ("21AH00BPUS") in product_name and the name people know in product_family.</summary>
    public static bool IsLenovo(string? vendor) => vendor?.Trim().StartsWith("LENOVO", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The whole words that fit the card's title ("ThinkPad T14 Gen 3" is "ThinkPad T14").</summary>
    private static string CutAtWord(string text)
    {
        while (text.Length > 14 && text.LastIndexOf(' ') is > 0 and var at) text = text[..at].TrimEnd();
        return text;
    }

    /// <summary>Normalizes a firmware/hardware model string (never a hostname) into a short card title, or null if generic.</summary>
    public static string? CleanHardwareModel(string? raw, string? vendor = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (!string.IsNullOrWhiteSpace(vendor) && text.StartsWith(vendor.Trim(), StringComparison.OrdinalIgnoreCase))
            text = text[vendor.Trim().Length..].Trim();
        text = LetterSpaceDigits.Replace(text, "$1$2");
        if (IsLenovo(vendor)) text = CutAtWord(text);
        if (text.Length is < 3 or > 14 || Blanks.Contains(text)) return null;
        if (text.Contains("System", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("O.E.M", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Default", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("To Be Filled", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Standard PC", StringComparison.OrdinalIgnoreCase))
            return null;
        return text;
    }
}

/// <summary>
/// Bounded external command runner used only as a slow fallback or optional tool probe (e.g. nvidia-smi).
/// Always enforces a strict timeout, forces invariant locale (LC_ALL=C) and never throws.
/// </summary>
internal static class ExternalCommand
{
    /// <summary>More than any tool asked here writes; one that does not stop writing must not fill the memory.</summary>
    private const int MaxOutput = 256 * 1024;

    public static string? Run(string fileName, string[] args, int timeoutMs = 1500)
    {
        if (!Path.IsPathFullyQualified(fileName) || timeoutMs <= 0) return null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.Environment["LC_ALL"] = "C";
            psi.Environment["LANG"] = "C";
            foreach (var arg in args) psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi);
            if (process is null) return null;

            using var deadline = new CancellationTokenSource(timeoutMs);
            try
            {
                var output = ReadBounded(process.StandardOutput, deadline);
                var error = ReadBounded(process.StandardError, deadline);
                Task.WhenAll(process.WaitForExitAsync(deadline.Token), output, error)
                    .WaitAsync(deadline.Token).GetAwaiter().GetResult();
                return process.ExitCode == 0 ? output.Result : null;
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
                // A grandchild may still hold the other end of the pipes: this end is closed in any case, off this thread
                // because closing can wait for the read it interrupts.
                var (output, error) = (process.StandardOutput, process.StandardError);
                _ = Task.Run(() =>
                {
                    try { output.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
                    try { error.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
                });
                return null;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Everything the tool wrote; past <see cref="MaxOutput"/> the run is called off, as when the time is over.</summary>
    private static async Task<string> ReadBounded(StreamReader reader, CancellationTokenSource deadline)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) > 0)
        {
            text.Append(buffer, 0, read);
            if (text.Length <= MaxOutput) continue;
            deadline.Cancel();
            deadline.Token.ThrowIfCancellationRequested();
        }
        return text.ToString();
    }

    public static bool TryParseDouble(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = text.Trim();
        if (clean.Equals("[N/A]", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("[Not Supported]", StringComparison.OrdinalIgnoreCase))
            return false;
        return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }
}
