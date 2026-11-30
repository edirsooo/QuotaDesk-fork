using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// The voice of the Central's voice conversation: the agents' answers read aloud with the same voice as
/// the Edge reader. Where that is not available the page speaks with Windows' own
/// voice instead.
/// </summary>
internal sealed class VoiceSpeaker : IDisposable
{
    public const string DefaultVoice = "pt-BR-AntonioNeural";
    private readonly object _sync = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private Process? _worker;
    private bool? _available;
    private System.Threading.Timer? _idle;
    private int _id;

    private static string Script => Path.Combine(AppContext.BaseDirectory, "central", "falar.py");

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
            var process = new Process { StartInfo = info };
            process.Start();
            ChildJob.Add(process);
            _ = Task.Run(async () =>
            {
                try { while (await process.StandardError.ReadLineAsync() is not null) { } }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
            if (await ReadAsync(process, 20) is not { } ready || !ready.TryGetProperty("ready", out var ok) || ok.ValueKind != JsonValueKind.True)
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

    /// <summary>Starts the voice's worker ahead of the first answer (the voice conversation just opened).</summary>
    public async Task WarmAsync()
    {
        await _turn.WaitAsync();
        try { _idle?.Dispose(); _idle = null; await EnsureAsync(); }
        finally
        {
            _idle = new System.Threading.Timer(_ => Close(), null, TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);
            _turn.Release();
        }
    }

    /// <summary>The text as mp3, in base64. Null with a reason when it could not be done.</summary>
    public async Task<(string? Mp3, string? Error)> SpeakAsync(string text, string voice = DefaultVoice, string rate = "+10%")
    {
        await _turn.WaitAsync();
        try
        {
            _idle?.Dispose(); _idle = null;
            if (await EnsureAsync() is not { } worker) return (null, "A voz do Edge (edge-tts) não está disponível neste computador.");
            var id = Interlocked.Increment(ref _id);
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, text, voice, rate }));
            await worker.StandardInput.FlushAsync();
            if (await ReadAsync(worker, 30) is not { } answer) { Close(); return (null, "A voz demorou demais para responder."); }
            if (answer.TryGetProperty("error", out var error)) return (null, "A voz falhou: " + error.GetString());
            return answer.TryGetProperty("mp3", out var mp3) && mp3.GetString() is { Length: > 0 } data ? (data, null) : (null, "A voz não devolveu áudio.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            Close();
            return (null, "A voz falhou: " + ex.Message);
        }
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
}
