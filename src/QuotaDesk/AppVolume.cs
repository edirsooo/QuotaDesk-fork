using System.Runtime.InteropServices;

namespace AIUsageMonitor;

/// <summary>
/// QuotaDesk's own line in the Windows volume mixer. Windows keeps one level per program and per output and
/// MCI never touches it: with it at zero the music "plays" in silence, while Habblaud, which sounds in the WebView2
/// process, is still heard. Only this process' sessions are ever read or changed.
/// </summary>
internal static class AppVolume
{
    internal enum State { Unknown, Heard, Silent }

    /// <summary>The level under which nothing is heard: zero in the mixer.</summary>
    internal static bool IsSilent(float level, bool muted) => muted || level < 0.005f;

    /// <summary>What the mixer says for this process on the default output. Unknown before the first sound.</summary>
    public static State Read() => Visit(restore: false);

    /// <summary>Asked by the user: sessions of this process at zero or muted go back to full. A level above zero is left as it is.</summary>
    public static State Restore() => Visit(restore: true);

    /// <summary>For the check only: this process' line at a level.</summary>
    internal static State SetForTests(float level) => Visit(restore: false, level);

    private static State Visit(bool restore, float? put = null)
    {
        object? enumerator = null, device = null, manager = null, sessions = null;
        try
        {
            enumerator = new DeviceEnumerator();
            if (((IDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0, 1, out var d) != 0) return State.Unknown;   // eRender, eMultimedia
            device = d;
            var iid = typeof(ISessionManager2).GUID;
            if (d.Activate(ref iid, 23, IntPtr.Zero, out manager) != 0) return State.Unknown;
            if (((ISessionManager2)manager).GetSessionEnumerator(out var list) != 0) return State.Unknown;
            sessions = list;
            if (list.GetCount(out var count) != 0) return State.Unknown;
            var state = State.Unknown;
            for (var i = 0; i < count; i++)
            {
                if (list.GetSession(i, out var session) != 0) continue;
                try
                {
                    if (session is not ISessionControl2 control || session is not ISimpleVolume volume) continue;
                    if (control.GetProcessId(out var pid) != 0 || pid != (uint)Environment.ProcessId) continue;
                    if (volume.GetMasterVolume(out var level) != 0 || volume.GetMute(out var muted) != 0) continue;
                    if (put is { } wanted) { var context = Guid.Empty; if (volume.SetMasterVolume(wanted, ref context) == 0) level = wanted; }
                    if (restore && IsSilent(level, muted))
                    {
                        var context = Guid.Empty;
                        if (level < 0.005f && volume.SetMasterVolume(1f, ref context) == 0) level = 1f;
                        if (muted && volume.SetMute(false, ref context) == 0) muted = false;
                    }
                    if (IsSilent(level, muted)) state = State.Silent;
                    else if (state == State.Unknown) state = State.Heard;
                }
                finally { Marshal.ReleaseComObject(session); }
            }
            return state;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { return State.Unknown; }
        finally { foreach (var o in new[] { sessions, manager, device, enumerator }) if (o is not null) Marshal.ReleaseComObject(o); }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class DeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice { [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result); }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    // The first methods are only there to keep the order of the table: none of them is called.
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl2
    {
        void Slot1(); void Slot2(); void Slot3(); void Slot4(); void Slot5(); void Slot6(); void Slot7(); void Slot8(); void Slot9(); void Slot10(); void Slot11();
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
