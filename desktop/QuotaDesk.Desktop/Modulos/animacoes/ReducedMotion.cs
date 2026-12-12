using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace QuotaDesk.Desktop.Modulos.Animacoes;

/// <summary>
/// Detects the system "reduce motion" preference cleanly and cheaply:
/// 1) Queries Avalonia's IPlatformSettings if the runtime version exposes a reduced-motion property.
/// 2) Honours explicit environment flags (GTK_ENABLE_ANIMATIONS=0, QUOTADESK_REDUCE_MOTION=1).
/// 3) When not in read-only/sample mode, reads lightweight OS preferences (Linux GTK/KDE ini, macOS CoreFoundation).
/// Always cached by the caller on startup / visibility change — never called per animation frame.
/// </summary>
internal static class ReducedMotion
{
    private static readonly string[] TrueMeansReduced = ["PrefersReducedMotion", "ReducedMotion", "ReduceMotion", "IsReducedMotionEnabled"];
    private static readonly string[] FalseMeansReduced = ["AnimationsEnabled", "EnableAnimations", "ClientAreaAnimationsEnabled"];

    public static bool Query(Window? window, bool sample)
    {
        if (FromAvalonia(window) is { } avalonia) return avalonia;
        if (FromEnvironment() is { } env) return env;
        if (sample || HostSystem.ReadOnly) return false;
        if (OperatingSystem.IsMacOS() && QueryMacReduceMotion() is { } mac) return mac;
        if (OperatingSystem.IsLinux() && QueryLinuxDesktopConfig() is { } linux) return linux;
        return false;
    }

    /// <summary>
    /// Avalonia 12.2 IPlatformSettings does not expose a reduced-motion property yet; probing by reflection lets us
    /// respect it automatically as soon as an Avalonia update or platform backend provides it.
    /// </summary>
    internal static bool? FromAvalonia(Window? _)
    {
        var settings = Application.Current?.PlatformSettings;
        return settings is null ? null : InspectPlatformSettings(settings);
    }

    internal static bool? InspectPlatformSettings(object settings)
    {
        var type = settings.GetType();
        foreach (var name in TrueMeansReduced)
        {
            var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop?.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0)
            {
                try { if (prop.GetValue(settings) is bool v) return v; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
        foreach (var name in FalseMeansReduced)
        {
            var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop?.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0)
            {
                try { if (prop.GetValue(settings) is bool v) return !v; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
        return null;
    }

    internal static bool? FromEnvironment(Func<string, string?>? getEnv = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        var explicitFlag = getEnv("QUOTADESK_REDUCE_MOTION");
        if (ParseBool(explicitFlag) is { } flag) return flag;

        var gtk = getEnv("GTK_ENABLE_ANIMATIONS");
        if (ParseBool(gtk) is { } gtkEnabled) return !gtkEnabled;

        return null;
    }

    private static bool? QueryLinuxDesktopConfig()
    {
        var configRoot = ConfigRoot();
        if (configRoot is null) return null;

        foreach (var sub in new[] { Path.Combine("gtk-4.0", "settings.ini"), Path.Combine("gtk-3.0", "settings.ini") })
        {
            var file = Path.Combine(configRoot, sub);
            if (TryReadSmall(file) is { } text && ParseGtkSettings(text) is { } reduced)
                return reduced;
        }

        var kde = Path.Combine(configRoot, "kdeglobals");
        if (TryReadSmall(kde) is { } kdeText && ParseKdeGlobals(kdeText) is { } kdeReduced)
            return kdeReduced;

        return null;
    }

    private static string? ConfigRoot()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg)) return xdg;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(home) ? null : Path.Combine(home, ".config");
    }

    private static string? TryReadSmall(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 64 * 1024) return null;
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Parses GTK settings.ini: gtk-enable-animations = false/0 means reduced motion.</summary>
    internal static bool? ParseGtkSettings(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';' or '[') continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            if (!key.Equals("gtk-enable-animations", StringComparison.OrdinalIgnoreCase)) continue;
            var val = line[(eq + 1)..].Trim();
            if (ParseBool(val) is { } enabled) return !enabled;
        }
        return null;
    }

    /// <summary>Parses KDE kdeglobals: [KDE] AnimationDurationFactor=0 means reduced motion.</summary>
    internal static bool? ParseKdeGlobals(string text)
    {
        var inKde = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                inKde = line.Equals("[KDE]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inKde) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            if (!key.Equals("AnimationDurationFactor", StringComparison.OrdinalIgnoreCase)) continue;
            var val = line[(eq + 1)..].Trim();
            if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor))
                return factor <= 0.001;
        }
        return null;
    }

    private static bool? ParseBool(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => null
        };
    }

    // ---------------------------------------------------------------- macOS Universal Access reduceMotion (CoreFoundation)

    private static bool? QueryMacReduceMotion()
    {
        try
        {
            return NativeHandle.Use(CFStringCreateWithCString(IntPtr.Zero, "reduceMotion", KCFStringEncodingUTF8), key =>
                NativeHandle.Use<bool?>(CFStringCreateWithCString(IntPtr.Zero, "com.apple.universalaccess", KCFStringEncodingUTF8), app =>
                {
                    var value = CFPreferencesGetAppBooleanValue(key, app, out var valid);
                    return valid != 0 ? value != 0 : null;
                }, CFRelease, null), CFRelease, null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
    }

    private const uint KCFStringEncodingUTF8 = 0x08000100;
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CoreFoundation)] private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, [MarshalAs(UnmanagedType.LPUTF8Str)] string cStr, uint encoding);
    [DllImport(CoreFoundation)] private static extern byte CFPreferencesGetAppBooleanValue(IntPtr key, IntPtr applicationID, out byte keyExistsAndHasValidFormat);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr cf);
}
