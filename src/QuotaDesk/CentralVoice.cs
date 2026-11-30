using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The microphone of the Central's chats. The page records the voice; this turns it into text on this computer with
/// the faster-whisper already installed in the user's Python (<c>central\transcrever.py</c>, kept open while in use
/// and closed after five idle minutes, so the model is not left in memory). Nothing is sent anywhere. Where that is
/// not available, the microphone button opens Windows' own voice typing (Win+H) on the message box instead.
/// </summary>
internal sealed class VoiceTranscriber : IDisposable
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly string _folder = Path.Combine(ClaudeIntegration.DataDirectory, "central-anexos");
    private Process? _worker;
    private bool? _available;
    private bool _cpuOnly;
    private System.Threading.Timer? _idle;
    private int _id;

    private static string Script => Path.Combine(AppContext.BaseDirectory, "central", "transcrever.py");

    /// <summary>Null until the first use: whether local transcription works on this computer.</summary>
    public bool? Available => _available;

    private async Task<Process?> EnsureAsync()
    {
        lock (_sync) if (_worker is { HasExited: false } alive) return alive;
        if (_available == false || !File.Exists(Script)) { _available = false; return null; }
        try
        {
            var info = new ProcessStartInfo("python")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
            };
            info.ArgumentList.Add("-X"); info.ArgumentList.Add("utf8"); info.ArgumentList.Add(Script);
            if (_cpuOnly) info.ArgumentList.Add("--cpu");
            var process = new Process { StartInfo = info };
            process.Start();
            ChildJob.Add(process);   // the transcriber ends with the app
            _ = Task.Run(async () =>
            {
                try { while (await process.StandardError.ReadLineAsync() is not null) { } }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
            var first = await ReadAsync(process, 40);
            if (first is not { } ready || !ready.TryGetProperty("ready", out var ok) || ok.ValueKind != JsonValueKind.True)
            {
                Kill(process);
                _available = false;
                return null;
            }
            lock (_sync) _worker = process;
            _available = true;
            return process;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { _available = false; return null; }
    }

    private static async Task<JsonElement?> ReadAsync(Process process, int seconds)
    {
        try
        {
            var read = process.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(seconds))) != read || read.Result is not { Length: > 0 } line || line[0] != '{') return null;
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.Clone();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or JsonException) { return null; }
    }

    /// <summary>The words in a recording (webm, wav, mp3…). Null text with a reason when it could not be done.</summary>
    /// <remarks>Slow: it took too long (a busy computer); the caller may offer Windows' voice typing for now.</remarks>
    public async Task<(string? Text, string? Error, bool Slow)> TranscribeAsync(byte[] audio, string extension, string language = "pt", bool fast = false)
    {
        await _turn.WaitAsync();
        string? path = null;
        try
        {
            _idle?.Dispose(); _idle = null;
            bool fresh; lock (_sync) fresh = _worker is null;
            if (await EnsureAsync() is not { } worker) return (null, "A transcrição local não está disponível neste computador.", false);
            Directory.CreateDirectory(_folder);
            path = Path.Combine(_folder, "voz-" + Guid.NewGuid().ToString("N")[..12] + extension);
            await File.WriteAllBytesAsync(path, audio);
            var id = Interlocked.Increment(ref _id);
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, path, language, fast }));
            await worker.StandardInput.FlushAsync();
            // The first request also loads the model. Past the limit the worker is closed and the next one stays on
            // the processor: a graphics card shared with a render can stall instead of failing.
            if (await ReadAsync(worker, fresh ? 90 : 60) is not { } answer)
            {
                Close();
                _cpuOnly = true;
                return (null, "A transcrição demorou demais (o computador está ocupado) e foi encerrada.", true);
            }
            if (answer.TryGetProperty("error", out var error)) return (null, "Não foi possível transcrever: " + error.GetString(), false);
            return (answer.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "", null, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        {
            Close();
            return (null, "Não foi possível transcrever: " + ex.Message, false);
        }
        finally
        {
            if (path is not null) try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _idle = new System.Threading.Timer(_ => Close(), null, TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);
            _turn.Release();
        }
    }

    /// <summary>Opens the worker and loads the model ahead of the first words (the voice conversation just opened),
    /// so the first sentence is not also the one that waits for the model.</summary>
    public async Task WarmAsync()
    {
        await _turn.WaitAsync();
        try
        {
            _idle?.Dispose(); _idle = null;
            if (await EnsureAsync() is not { } worker) return;
            var id = Interlocked.Increment(ref _id);
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, warm = true }));
            await worker.StandardInput.FlushAsync();
            if (await ReadAsync(worker, 90) is null) { Close(); _cpuOnly = true; }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { Close(); }
        finally
        {
            _idle = new System.Threading.Timer(_ => Close(), null, TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);
            _turn.Release();
        }
    }

    private void Close()
    {
        Process? old; lock (_sync) { old = _worker; _worker = null; }
        if (old is null) return;
        try { old.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
        Kill(old);
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
        process.Dispose();
    }

    public void Dispose() { _idle?.Dispose(); Close(); }

    // ---------------------------------------------------------------- Windows' voice typing (Win+H)

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public KeyInput Key; public long Padding; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput { public ushort Vk; public ushort Scan; public uint Flags; public uint Time; public nint Extra; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    /// <summary>Opens Windows' voice typing over whatever has the keyboard (the message box, focused by the page).</summary>
    public static void WindowsDictation()
    {
        const ushort win = 0x5B, h = 0x48;
        const uint up = 2;
        Input Key(ushort vk, uint flags) => new() { Type = 1, Key = new KeyInput { Vk = vk, Flags = flags } };
        var keys = new[] { Key(win, 0), Key(h, 0), Key(h, up), Key(win, up) };
        SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>());
    }
}
