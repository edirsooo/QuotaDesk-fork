using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace QuotaDesk.Desktop.Modulos.Animacoes;

/// <summary>Display geometry in physical screen pixels, decoupled from Avalonia's Screen for pure testing.</summary>
internal readonly record struct DisplayArea(PixelRect Bounds, PixelRect WorkingArea, double Scaling, bool IsPrimary);

/// <summary>Pointer information reported by the platform, if available.</summary>
internal readonly record struct PointerHint(PixelPoint? PixelPosition, double? AcrossScreen, int? DisplayIndex);

/// <summary>
/// Anchors the pop-up panel near the pointer/tray icon under the menu bar, respecting the working area across
/// multiple monitors. In non-popup mode or under Wayland, returns null so the window manager decides.
/// </summary>
internal sealed class PanelPlacer : IPanelPlacer
{
    public PixelPoint? Place(Window panel, Size size, bool popup)
    {
        if (!popup) return null;
        var isWayland = IsWaylandSession();
        if (isWayland) return null;

        var screens = panel.Screens.All;
        if (screens.Count == 0)
        {
            if (panel.Screens.Primary is not { } primary) return null;
            screens = [primary];
        }

        var displays = new DisplayArea[screens.Count];
        for (var i = 0; i < screens.Count; i++)
        {
            var s = screens[i];
            displays[i] = new DisplayArea(s.Bounds, s.WorkingArea, s.Scaling <= 0 ? 1.0 : s.Scaling, s.IsPrimary);
        }

        var pointer = QueryPlatformPointer(displays);
        return ComputePosition(displays, size, popup, isWayland, pointer);
    }

    /// <summary>
    /// Pure placement rule: picks the target monitor (pointer monitor if known, otherwise primary), anchors horizontally
    /// centred on the pointer (or top-right if unknown) and vertically below the top bar (or above a bottom taskbar),
    /// and clamps cleanly inside <see cref="DisplayArea.WorkingArea"/> with safety margins.
    /// </summary>
    public static PixelPoint? ComputePosition(IReadOnlyList<DisplayArea> displays, Size panelSize, bool popup,
        bool isWayland, PointerHint? pointer)
    {
        if (!popup || isWayland || displays.Count == 0) return null;

        var target = PickDisplay(displays, pointer);
        var scale = target.Scaling > 0 ? target.Scaling : 1.0;
        var area = target.WorkingArea.Width > 0 && target.WorkingArea.Height > 0 ? target.WorkingArea : target.Bounds;
        var width = (int)Math.Ceiling(panelSize.Width * scale);
        var height = (int)Math.Ceiling(panelSize.Height * scale);
        var gapX = (int)Math.Round(8 * scale);
        var gapY = (int)Math.Round(6 * scale);

        int x;
        if (pointer?.AcrossScreen is { } across && double.IsFinite(across))
        {
            x = (int)Math.Round(area.X + Math.Clamp(across, 0.0, 1.0) * area.Width - width / 2.0);
        }
        else if (pointer?.PixelPosition is { } px && Contains(target.Bounds, px))
        {
            x = px.X - width / 2;
        }
        else
        {
            // Fallback when the pointer is not available: right edge, where menu-bar / tray icons live.
            x = area.Right - width - gapX;
        }

        // Default: just under the top menu bar. If the pointer is in a bottom taskbar strip, open just above it.
        var bottomStrip = (int)Math.Round(48 * scale);
        var nearBottom = pointer?.PixelPosition is { } p && Contains(target.Bounds, p)
            && p.Y >= area.Bottom - bottomStrip && area.Bottom < target.Bounds.Bottom + bottomStrip
            && p.Y > area.Y + area.Height / 2;

        var y = nearBottom ? area.Bottom - height - gapY : area.Y + gapY;

        x = ClampAxis(x, width, area.X, area.Right, gapX);
        y = ClampAxis(y, height, area.Y, area.Bottom, gapY);
        return new PixelPoint(x, y);
    }

    private static int ClampAxis(int pos, int span, int start, int end, int gap)
    {
        var available = end - start;
        if (span >= available) return start;
        var min = start + gap;
        var max = end - span - gap;
        if (max < min) return start + (available - span) / 2;
        return Math.Clamp(pos, min, max);
    }

    private static DisplayArea PickDisplay(IReadOnlyList<DisplayArea> displays, PointerHint? pointer)
    {
        if (pointer?.DisplayIndex is { } idx && idx >= 0 && idx < displays.Count)
            return displays[idx];

        if (pointer?.PixelPosition is { } px)
        {
            for (var i = 0; i < displays.Count; i++)
                if (Contains(displays[i].Bounds, px))
                    return displays[i];
            for (var i = 0; i < displays.Count; i++)
                if (Contains(displays[i].WorkingArea, px))
                    return displays[i];
        }

        for (var i = 0; i < displays.Count; i++)
            if (displays[i].IsPrimary)
                return displays[i];

        return displays[0];
    }

    private static bool Contains(PixelRect rect, PixelPoint p) =>
        p.X >= rect.X && p.X < rect.Right && p.Y >= rect.Y && p.Y < rect.Bottom;

    internal static bool IsWaylandSession(Func<string, string?>? getEnv = null)
    {
        if (!OperatingSystem.IsLinux()) return false;
        getEnv ??= Environment.GetEnvironmentVariable;
        var session = getEnv("XDG_SESSION_TYPE");
        if (string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase)) return true;
        var wayland = getEnv("WAYLAND_DISPLAY");
        var x11 = getEnv("DISPLAY");
        return !string.IsNullOrWhiteSpace(wayland) && string.IsNullOrWhiteSpace(x11);
    }

    private static PointerHint? QueryPlatformPointer(IReadOnlyList<DisplayArea> displays)
    {
        if (OperatingSystem.IsMacOS()) return QueryMacPointer(displays);
        if (OperatingSystem.IsLinux()) return QueryX11Pointer();
        return null;
    }

    // ---------------------------------------------------------------- Linux X11 pointer (libX11, already required by Avalonia)

    internal static PointerHint? QueryX11Pointer()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))) return null;
        try
        {
            return NativeHandle.Use<PointerHint?>(XOpenDisplay(IntPtr.Zero), dpy =>
                XQueryPointer(dpy, XDefaultRootWindow(dpy), out _, out _, out var rootX, out var rootY, out _, out _, out _) != 0
                    ? new PointerHint(new PixelPoint(rootX, rootY), null, null)
                    : null, dpy => _ = XCloseDisplay(dpy), null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
    }

    private const string LibX11 = "libX11.so.6";

    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr display);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(LibX11)]
    private static extern int XQueryPointer(IntPtr display, IntPtr w, out IntPtr rootReturn, out IntPtr childReturn,
        out int rootX, out int rootY, out int winX, out int winY, out uint mask);

    // ---------------------------------------------------------------- macOS pointer across multiple displays (CoreGraphics)

    private static PointerHint? QueryMacPointer(IReadOnlyList<DisplayArea> displays)
    {
        try
        {
            // "Create" rule: the event is ours to release.
            if (NativeHandle.Use<CGPoint?>(CGEventCreate(IntPtr.Zero), ev => CGEventGetLocation(ev), CFRelease, null) is not { } at)
                return null;

            var mainId = CGMainDisplayID();
            var mainBounds = CGDisplayBounds(mainId);
            var hitDisplay = mainId;
            var hitBounds = mainBounds;

            var ids = new uint[1];
            if (CGGetDisplaysWithPoint(at, 1, ids, out var count) == 0 && count > 0)
            {
                hitDisplay = ids[0];
                hitBounds = CGDisplayBounds(hitDisplay);
            }

            if (hitBounds.Width <= 0) return null;
            var across = Math.Clamp((at.X - hitBounds.X) / hitBounds.Width, 0.0, 1.0);

            var displayIndex = MatchMacDisplay(displays, hitDisplay == mainId, hitBounds, mainBounds);
            return new PointerHint(null, across, displayIndex);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
    }

    internal static int? MatchMacDisplay(IReadOnlyList<DisplayArea> displays, bool isMain, CGRect target, CGRect main)
    {
        if (displays.Count == 0) return null;
        if (isMain)
        {
            for (var i = 0; i < displays.Count; i++)
                if (displays[i].IsPrimary) return i;
            return 0;
        }

        // Match secondary monitor by relative centre position from primary (works regardless of point vs pixel units).
        var primaryIndex = 0;
        for (var i = 0; i < displays.Count; i++)
            if (displays[i].IsPrimary) { primaryIndex = i; break; }

        var primary = displays[primaryIndex];
        if (main.Width <= 0 || main.Height <= 0 || primary.Bounds.Width <= 0 || primary.Bounds.Height <= 0)
            return null;

        var targetRelX = (target.X + target.Width / 2.0 - (main.X + main.Width / 2.0)) / main.Width;
        var targetRelY = (target.Y + target.Height / 2.0 - (main.Y + main.Height / 2.0)) / main.Height;

        var bestIndex = -1;
        var bestDist = double.PositiveInfinity;
        var primaryCx = primary.Bounds.X + primary.Bounds.Width / 2.0;
        var primaryCy = primary.Bounds.Y + primary.Bounds.Height / 2.0;

        for (var i = 0; i < displays.Count; i++)
        {
            if (i == primaryIndex) continue;
            var b = displays[i].Bounds;
            var relX = (b.X + b.Width / 2.0 - primaryCx) / primary.Bounds.Width;
            var relY = (b.Y + b.Height / 2.0 - primaryCy) / primary.Bounds.Height;
            var dx = relX - targetRelX;
            var dy = relY - targetRelY;
            var dist = dx * dx + dy * dy;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIndex = i;
            }
        }
        return bestIndex >= 0 ? bestIndex : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGPoint { public double X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGRect { public double X, Y, Width, Height; }

    // Plain blittable structs by value: the runtime applies each ABI itself (two doubles come back in d0-d1 / xmm0-xmm1,
    // four in d0-d3 on arm64 and through the hidden pointer on x64). CGDirectDisplayID, uint32_t and CGError are 32-bit.
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CoreGraphics)] private static extern IntPtr CGEventCreate(IntPtr source);
    [DllImport(CoreGraphics)] private static extern CGPoint CGEventGetLocation(IntPtr e);
    [DllImport(CoreGraphics)] private static extern uint CGMainDisplayID();
    [DllImport(CoreGraphics)] private static extern CGRect CGDisplayBounds(uint display);
    [DllImport(CoreGraphics)] private static extern int CGGetDisplaysWithPoint(CGPoint point, uint maxDisplays, [Out] uint[] displays, out uint matchingCount);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr cf);
}
