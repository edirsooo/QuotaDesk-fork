namespace QuotaDesk.Desktop.Modulos.Animacoes;

/// <summary>The one way this module holds a native object or connection: whatever was opened is given back, even on failure.</summary>
internal static class NativeHandle
{
    public static T Use<T>(IntPtr handle, Func<IntPtr, T> use, Action<IntPtr> release, T none)
    {
        if (handle == IntPtr.Zero) return none;
        try { return use(handle); }
        finally { release(handle); }
    }
}
