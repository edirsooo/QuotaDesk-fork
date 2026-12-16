using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuotaDesk.Desktop;

internal static class MacDisplay
{
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    [DllImport(CoreVideo)] private static extern int CVDisplayLinkCreateWithActiveCGDisplays(out IntPtr link);
    [DllImport(CoreVideo)] private static extern void CVDisplayLinkRelease(IntPtr link);

    // A virtual screen can report awake before CoreVideo has an active display.
    // Probe the same API as Avalonia before its one-shot platform initialization.
    private static bool Ready()
    {
        int result = CVDisplayLinkCreateWithActiveCGDisplays(out var link);
        if (result == 0) CVDisplayLinkRelease(link);
        return result != -6661;
    }

    internal static void Prepare(bool hidden)
    {
        if (Ready()) return;
        // Login must not wake a sleeping display. A manual open may wake it briefly.
        while (hidden && !App.ShowPending)
        {
            Thread.Sleep(1000);
            if (Ready()) return;
        }
        using var wake = Process.Start(new ProcessStartInfo("/usr/bin/caffeinate", "-u -t 8")
            { UseShellExecute = false });
        for (var i = 0; i < 60; i++)
        {
            Thread.Sleep(100);
            if (Ready()) return;
        }
    }
}
