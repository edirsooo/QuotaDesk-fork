using System.Diagnostics;

namespace AIUsageMonitor;

/// <summary>
/// the window froze twice (Windows logged "Application Hang", no dump) and user had to end it in the
/// Task Manager. This watcher pings the UI thread every 2 s from a background thread (one ping at a time). Once the
/// window has answered at least once, a ping left unanswered for <see cref="HangSeconds"/> s writes a line to
/// error.log and, at most once per process, a dump (hangs\quotadesk-travou.dmp, overwritten; only the newest kept),
/// written by a second QuotaDesk process on its own thread. When the window answers again it logs how long it was
/// stuck. Costs one sleeping thread and a no-op message every 2 s.
/// </summary>
internal static class UiWatchdog
{
    private const int PingMs = 2000;
    private const int HangSeconds = 12;
    private static long _sentAt;      // when the ping now waiting was posted (0 = none waiting)
    private static int _answered;     // the window answered at least once: armed
    private static int _dumped;

    public static void Start(Control probe)
    {
        if (!probe.IsHandleCreated) _ = probe.Handle;
        var thread = new Thread(() => { PruneStaleDumps(); Loop(probe); }) { IsBackground = true, Name = "UiWatchdog", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    private static void PruneStaleDumps()
    {
        try
        {
            var folder = Path.Combine(ClaudeIntegration.DataDirectory, "hangs");
            var file = Path.Combine(folder, "quotadesk-travou.dmp");
            var info = new FileInfo(file);
            if (!info.Exists) return;
            var age = DateTime.UtcNow - info.LastWriteTimeUtc;
            if (age <= TimeSpan.FromHours(48) && info.Length <= 50L * 1024 * 1024) return;
            // Archive aged or oversized memory dumps cleanly to review trash when available, or shrink marker.
            const string trash = @"C:\LIXEIRA do QuotaDesk";
            if (Directory.Exists(trash))
            {
                var day = Path.Combine(trash, DateTime.Now.ToString("yyyy-MM-dd"));
                var destDir = Path.Combine(day, "QuotaDesk", "hangs");
                Directory.CreateDirectory(destDir);
                var dest = Path.Combine(destDir, $"quotadesk-travou-{info.LastWriteTime:yyyyMMdd-HHmmss}.dmp");
                File.Move(file, dest, overwrite: true);
                File.AppendAllText(Path.Combine(day, "_O QUE ESTÁ AQUI.txt"), $"QuotaDesk\\hangs\\{Path.GetFileName(dest)} — dump antigo de travamento (>48h ou >50 MB), movido pelo UiWatchdog.\r\n", System.Text.Encoding.UTF8);
            }
            else if (age > TimeSpan.FromHours(48))
            {
                File.Move(file, file + ".expirado", overwrite: true);
                File.WriteAllText(file + ".expirado", "expirado (>48h)");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Loop(Control probe)
    {
        var stuck = false;
        var lastLoop = Environment.TickCount64;
        while (true)
        {
            Thread.Sleep(PingMs);
            if (probe.IsDisposed) return;
            var now = Environment.TickCount64;
            // The PC slept (or this thread was starved): that gap is not the window's fault.
            var slept = now - lastLoop > PingMs * 4;
            lastLoop = now;
            var sent = Interlocked.Read(ref _sentAt);
            if (sent == 0)
            {
                if (stuck) { ErrorLog.Note("travamento", "a janela voltou a responder"); stuck = false; }
                Interlocked.Exchange(ref _sentAt, now);
                try { probe.BeginInvoke(() => { Interlocked.Exchange(ref _sentAt, 0); Interlocked.Exchange(ref _answered, 1); }); }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return; }
                continue;
            }
            if (slept) { Interlocked.Exchange(ref _sentAt, now); continue; }   // the wait restarts after a sleep
            var silent = now - sent;
            if (!stuck && Volatile.Read(ref _answered) == 1 && silent >= HangSeconds * 1000L)
            {
                stuck = true;
                ErrorLog.Note("travamento", $"a janela não responde há {silent / 1000} s");
                if (Interlocked.Exchange(ref _dumped, 1) == 0) new Thread(Dump) { IsBackground = true, Name = "UiWatchdogDump" }.Start();
            }
        }
    }

    // The bundled createdump.exe no longer accepts another process's id (.NET 10), so a second QuotaDesk process
    // ("--write-dump <pid> <file>") writes the dump with Windows' dbghelp.
    private static void Dump()
    {
        try
        {
            if (Environment.ProcessPath is not { } exe) return;
            var folder = Path.Combine(ClaudeIntegration.DataDirectory, "hangs");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "quotadesk-travou.dmp");
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("--write-dump");
            info.ArgumentList.Add(Environment.ProcessId.ToString());
            info.ArgumentList.Add(file);
            using var p = Process.Start(info);
            if (p is null) return;
            if (!p.WaitForExit(120_000)) { ErrorLog.Note("travamento", "o retrato passou de 2 min e foi abandonado"); try { p.Kill(); } catch (Exception) { } return; }
            ErrorLog.Note("travamento", p.ExitCode == 0 ? "retrato do travamento salvo em " + file : "o retrato falhou (código " + p.ExitCode + ")");
        }
        catch (Exception ex) { ErrorLog.Write("travamento-dump", ex); }
    }

    [System.Runtime.InteropServices.DllImport("dbghelp.dll", SetLastError = true)]
    private static extern bool MiniDumpWriteDump(IntPtr process, int processId, Microsoft.Win32.SafeHandles.SafeFileHandle file, int type, IntPtr exception, IntPtr user, IntPtr callback);

    /// <summary>Helper mode: writes <paramref name="path"/> for process <paramref name="pidText"/>. 0 = written.</summary>
    public static int WriteDump(string pidText, string path)
    {
        try
        {
            if (!int.TryParse(pidText, out var pid)) return 2;
            using var target = Process.GetProcessById(pid);
            // Only a QuotaDesk is dumped by this mode.
            if (!string.Equals(target.ProcessName, Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase)) return 3;
            // Threads, handles and stacks only by default (protects conversation privacy & keeps dump small).
            // Full private memory heap dump is created only when explicitly enabled via QUOTADESK_FULL_DUMP=1.
            var full = string.Equals(Environment.GetEnvironmentVariable("QUOTADESK_FULL_DUMP"), "1", StringComparison.Ordinal);
#if PRO || SALE || COMMUNITY
            const int type = 0x4 | 0x20 | 0x1000;   // WithHandleData | WithUnloadedModules | WithThreadInfo
            _ = full;
#else
            var type = full
                ? (0x1 | 0x4 | 0x20 | 0x200 | 0x800 | 0x1000)   // opt-in full heap
                : (0x4 | 0x20 | 0x1000);                         // default stack/thread-only (~few MB, no conversation text)
#endif
            var temp = path + ".tmp";
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                if (!MiniDumpWriteDump(target.Handle, pid, fs.SafeFileHandle, type, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)) return 4;
            File.Move(temp, path, overwrite: true);
            return 0;
        }
        catch (Exception) { return 1; }
    }
}
