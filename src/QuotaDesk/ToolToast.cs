using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

/// <summary>
/// A Windows notification that carries the logo of the tool it is about (the quota that renewed, the plan that
/// changed) instead of the generic "i". Windows Forms' NotifyIcon only offers the stock icons, so the balloon is sent
/// straight to the shell for the same tray icon; when that is not possible the stock balloon is shown.
/// </summary>
internal static class ToolToast
{
    private const int NIM_MODIFY = 1, NIF_INFO = 0x10, NIIF_USER = 4, NIIF_LARGE_ICON = 0x20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    private static IntPtr _lastIcon;

    /// <summary>What the notice on screen is about: the click on it opens that.</summary>
    internal static NoticeKind? Shown { get; private set; }

    /// <summary>
    /// Shows the notification with the logo of <paramref name="toolId"/> (codex, claude, antigravity, creative); with no
    /// tool, or if the shell refuses, the stock balloon with <paramref name="fallback"/>. True = the logo was used.
    /// </summary>
    public static bool Show(NotifyIcon tray, string? toolId, string title, string text, ToolTipIcon fallback, int milliseconds = 10_000)
    {
        Shown = null;
        if (toolId is not null && MonitorForm.LogoFor(toolId) is not null) NoticePopup.ShowIfHeld(() => LogoBitmap(toolId), null, title, text);
        else NoticePopup.ShowIfHeld(() => KindBitmap(NoticeKind.Info, 64), null, title, text);
        if (toolId is not null && Identity(tray) is { } identity && Logo(toolId) is var logo && logo != IntPtr.Zero)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = identity.Window, uID = identity.Id, uFlags = NIF_INFO, szTip = "",
                szInfo = text.Length > 255 ? text[..255] : text, szInfoTitle = title.Length > 63 ? title[..63] : title,
                uTimeoutOrVersion = milliseconds, dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON, hBalloonIcon = logo,
            };
            if (Shell_NotifyIcon(NIM_MODIFY, ref data))
            {
                // The shell copies the picture while it shows the notification: the previous one can go now.
                if (_lastIcon != IntPtr.Zero) DestroyIcon(_lastIcon);
                _lastIcon = logo;
                return true;
            }
            DestroyIcon(logo);
        }
        tray.ShowBalloonTip(milliseconds, title, text, fallback);
        return false;
    }

    /// <summary>The tool every one of these belongs to, or null when they are about different tools.</summary>
    public static string? Single(IEnumerable<string> toolIds)
    {
        var distinct = toolIds.Distinct().Take(2).ToList();
        return distinct.Count == 1 ? distinct[0] : null;
    }

    /// <summary>The window and number NotifyIcon registered its tray icon with (private to Windows Forms).</summary>
    private static (IntPtr Window, uint Id)? Identity(NotifyIcon tray)
    {
        try
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var fields = typeof(NotifyIcon).GetFields(flags);
            var window = fields.Select(f => f.GetValue(tray)).OfType<NativeWindow>().FirstOrDefault();
            var id = fields.FirstOrDefault(f => f.Name is "_id" or "id")?.GetValue(tray);
            if (window is null || window.Handle == IntPtr.Zero || id is null) return null;
            return (window.Handle, Convert.ToUInt32(id));
        }
        catch (Exception ex) when (ex is InvalidCastException or FieldAccessException or OverflowException or FormatException) { return null; }
    }

    /// <summary>
    /// Every QuotaDesk notice with its own pixel icon,
    /// so the kind is recognised at a glance in the banner and in the Windows notification list.
    /// </summary>
    public static bool Notice(NotifyIcon tray, NoticeKind kind, string title, string text, ToolTipIcon fallback, int milliseconds = 12_000, string? toolId = null)
    {
        if (toolId is not null) return Show(tray, toolId, title, text, fallback, milliseconds);
        Shown = kind;
        NoticePopup.ShowIfHeld(() => KindBitmap(kind, 64), kind, title, text);
        if (Identity(tray) is { } identity)
        {
            var icon = KindIcon(kind);
            var data = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = identity.Window, uID = identity.Id, uFlags = NIF_INFO, szTip = "",
                szInfo = text.Length > 255 ? text[..255] : text, szInfoTitle = title.Length > 63 ? title[..63] : title,
                uTimeoutOrVersion = milliseconds, dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON, hBalloonIcon = icon,
            };
            if (Shell_NotifyIcon(NIM_MODIFY, ref data))
            {
                if (_lastIcon != IntPtr.Zero) DestroyIcon(_lastIcon);
                _lastIcon = icon;
                return true;
            }
            DestroyIcon(icon);
        }
        tray.ShowBalloonTip(milliseconds, title, text, fallback);
        return false;
    }

    private static IntPtr KindIcon(NoticeKind kind)
    {
        using var bitmap = KindBitmap(kind, 64);
        return bitmap.GetHicon();
    }

    /// <summary>The notice icon: a dark rounded tile with a 12x12 pixel glyph in the colour of the kind.</summary>
    internal static Bitmap KindBitmap(NoticeKind kind, int size)
    {
        var (color, rows) = Glyph(kind);
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var u = size / 64f;
        using (var tile = Theme.Rounded(new RectangleF(1 * u, 1 * u, 62 * u, 62 * u), 14 * u))
        {
            using (var back = new SolidBrush(Color.FromArgb(14, 17, 30))) g.FillPath(back, tile);
            using var edge = new Pen(Color.FromArgb(200, color), Math.Max(1f, 2.5f * u));
            g.DrawPath(edge, tile);
        }
        g.SmoothingMode = SmoothingMode.None;
        var cell = Math.Max(1, (int)Math.Floor(3.5f * u));
        var x0 = (size - cell * 12) / 2;
        var y0 = (size - cell * 12) / 2;
        using var ink = new SolidBrush(color);
        for (var y = 0; y < 12; y++)
            for (var x = 0; x < 12; x++)
                if (rows[y][x] == '#') g.FillRectangle(ink, x0 + x * cell, y0 + y * cell, cell, cell);
        return bitmap;
    }

    private static (Color Color, string[] Rows) Glyph(NoticeKind kind) => kind switch
    {
        NoticeKind.Renewal => (Theme.Cyan, new[]
        {
            "...#####.#..", "..##...####.", ".##.....###.", ".#.....####.", "##..........", "##..........",
            "##..........", "##........##", ".#........#.", ".##......##.", "..###..###..", "...######...",
        }),
        NoticeKind.PlanChange => (Theme.Purple, new[]
        {
            ".........#..", ".........##.", "############", ".........##.", ".........#..", "............",
            "..#.........", ".##.........", "############", ".##.........", "..#.........", "............",
        }),
        NoticeKind.CreditsExpiring => (Theme.Amber, new[]
        {
            "############", ".##########.", "..#......#..", "..##....##..", "...##..##...", "....####....",
            "....####....", "...##..##...", "..##....##..", "..#.####.#..", ".##########.", "############",
        }),
        NoticeKind.ReadingBroken => (Theme.Red, new[]
        {
            ".....##.....", "....####....", "....####....", "...##..##...", "...##..##...", "..###..###..",
            "..###..###..", ".####..####.", ".##########.", "#####..#####", "############", "............",
        }),
        NoticeKind.RenderDone => (Theme.Green, new[]
        {
            "............", "..........##", ".........###", "........###.", ".......###..", "##....###...",
            "###..###....", ".######.....", "..####......", "...##.......", "............", "............",
        }),
        NoticeKind.RenderFailed => (Theme.Red, new[]
        {
            "##........##", "###......###", ".###....###.", "..###..###..", "...######...", "....####....",
            "....####....", "...######...", "..###..###..", ".###....###.", "###......###", "##........##",
        }),
        NoticeKind.PcAlert => (Theme.Orange, new[]
        {
            "...#.##.#...", "...#.##.#...", "..########..", "###......###", "..#.####.#..", "###.####.###",
            "..#.####.#..", "###......###", "..########..", "...#.##.#...", "...#.##.#...", "............",
        }),
        NoticeKind.Reminder => (Theme.Blue, new[]
        {
            ".....##.....", "....####....", "...######...", "..########..", "..########..", "..########..",
            "..########..", ".##########.", "############", "............", "....####....", ".....##.....",
        }),
        NoticeKind.PublicRelease => (Theme.Blue, new[]
        {
            ".....##.....", "....####....", "...######...", "..########..", ".###.##.###.", "..#..##..#..",
            ".....##.....", ".....##.....", ".....##.....", "............", ".##########.", ".##########.",
        }),
        NoticeKind.Updated => (Theme.Cyan, new[]
        {
            "....####....", "....####....", "....####....", "....####....", ".##########.", "..########..",
            "...######...", "....####....", ".....##.....", "............", "############", "############",
        }),
        NoticeKind.Habblaud => (Theme.Amber, new[]
        {
            "....####....", "...######...", "...######...", "...######...", "....####....", ".....##.....",
            "..########..", ".##########.", ".##.####.##.", ".##.####.##.", "....#..#....", "...##..##...",
        }),
        _ => (Theme.Cyan, new[]
        {
            ".....##.....", ".....##.....", "............", "....###.....", ".....##.....", ".....##.....",
            ".....##.....", ".....##.....", ".....##.....", "....####....", "............", "............",
        }),
    };

    private static IntPtr Logo(string toolId)
    {
        if (MonitorForm.LogoFor(toolId) is null) return IntPtr.Zero;
        using var bitmap = LogoBitmap(toolId);
        return bitmap.GetHicon();
    }

    private static Bitmap LogoBitmap(string toolId)
    {
        var bitmap = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            MonitorForm.PaintLogoTile(g, toolId, new RectangleF(1, 1, 62, 62), 14, 6);
        }
        return bitmap;
    }
}

/// <summary>What a notice is about: picks its icon (and, for most, its sound).</summary>
internal enum NoticeKind { Renewal, PlanChange, CreditsExpiring, ReadingBroken, RenderDone, RenderFailed, PcAlert, Updated, Reminder, Info, Habblaud, PublicRelease }

/// <summary>
/// The app's identity in Windows (AppUserModelID): without it the notification list shows a blue square with a white
/// "?" instead of the QuotaDesk logo. Registered for the current user only (HKCU), no admin rights.
/// </summary>
internal static class AppIdentity
{
    public const string Id = "QuotaDesk.App";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    public static void Register()
    {
        try { _ = SetCurrentProcessExplicitAppUserModelID(Id); }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return; }
        try
        {
            var folder = ClaudeIntegration.DataDirectory;
            Directory.CreateDirectory(folder);
            var png = Path.Combine(folder, "quotadesk-notificacoes.png");
            using (var logo = TrayIconRenderer.Render(256, TrayIconRenderer.Logo)) logo.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{Id}");
            key.SetValue("DisplayName", "QuotaDesk");
            key.SetValue("IconUri", png);
            key.SetValue("IconBackgroundColor", "FF0B0D18");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ExternalException or ArgumentException) { }
    }
}
