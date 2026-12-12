using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AIUsageMonitor;

/// <summary>
/// The app's pop-up menus, all alike.
/// Segoe UI at a readable size, 36 px rows, headings in normal case, a check or a round mark drawn on the left for
/// what is on, a soft rounded highlight under the pointer, and the window's corners rounded by Windows 11 itself
/// (anti-aliased). Two palettes: the Moderno's graphite glass and the Escritório's navy with its cyan.
/// The state is also set in <see cref="ToolStripMenuItem.Checked"/>, so the Narrator says it, with the text clean.
/// </summary>
internal static class AppMenu
{
    internal sealed record Palette(Color Back, Color Border, Color Text, Color TextDim, Color Hover, Color Accent, Color OnAccent);

    internal static Palette Modern => new(Theme.ModernCard, Theme.ModernEdge, Theme.ModernText,
        Theme.ModernDim, Theme.ModernSelected, Theme.ModernAccent, Theme.ModernBg);
    internal static readonly Palette Office = new(Color.FromArgb(32, 38, 54), Color.FromArgb(66, 80, 112), Color.FromArgb(236, 240, 255),
        Color.FromArgb(178, 188, 214), Color.FromArgb(47, 58, 78), Color.FromArgb(104, 224, 235), Color.FromArgb(10, 24, 32));

    internal static Palette Colors => Theme.Modern ? Modern : Office;

    private enum Mark { Check, Radio }

    /// <summary>A new menu in the current style, sized for a monitor's scale (DeviceDpi / 96 of the window that opens it).</summary>
    public static ContextMenuStrip Create(float scale)
    {
        var p = Colors;
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = true, ShowCheckMargin = false, ShowItemToolTips = true,
            BackColor = p.Back, ForeColor = p.Text, Renderer = new MenuRenderer(),
            Font = new Font("Segoe UI", 11f), Padding = new Padding(0, Px(6, scale), 0, Px(6, scale)),
            ImageScalingSize = new Size(Px(18, scale), Px(18, scale)),
            MinimumSize = new Size(Px(260, scale), 0),
            Tag = scale,
        };
        Round(menu);
        AttachDismiss(menu);
        return menu;
    }

    /// <summary>A submenu: same look as its parent.</summary>
    public static ToolStripMenuItem Submenu(ToolStrip parent, string text)
    {
        var scale = ScaleOf(parent);
        var item = Item(parent, text, null);
        var drop = (ToolStripDropDownMenu)item.DropDown;
        drop.ShowImageMargin = true;
        drop.ShowCheckMargin = false;
        drop.BackColor = Colors.Back;
        drop.Renderer = new MenuRenderer();
        drop.Font = parent.Font;
        drop.Padding = new Padding(0, Px(6, scale), 0, Px(6, scale));
        drop.ImageScalingSize = new Size(Px(18, scale), Px(18, scale));
        drop.MinimumSize = new Size(Px(220, scale), 0);
        drop.Tag = scale;
        item.DropDownOpening += (_, _) =>
        {
            if (item.Owner is not { } owner) return;
            var bounds = owner.RectangleToScreen(item.Bounds);
            var area = Screen.FromRectangle(bounds).WorkingArea;
            var roomRight = area.Right - bounds.Right;
            var roomLeft = bounds.Left - area.Left;
            item.DropDownDirection = roomRight < drop.PreferredSize.Width && roomLeft > roomRight
                ? ToolStripDropDownDirection.Left : ToolStripDropDownDirection.Right;
        };
        Round(drop);
        return item;
    }

    /// <summary>A plain action. <paramref name="dim"/>: a secondary one, in the quieter colour.</summary>
    public static ToolStripMenuItem Item(ToolStrip menu, string text, Action? act, string? tip = null, bool dim = false)
    {
        var scale = ScaleOf(menu);
        var item = new ToolStripMenuItem(text.Replace("&", "&&", StringComparison.Ordinal))
        {
            ForeColor = dim ? Colors.TextDim : Colors.Text, ToolTipText = tip, AccessibleName = text,
            Padding = new Padding(Px(2, scale), Px(7, scale), Px(10, scale), Px(7, scale)),
        };
        if (act is not null) item.Click += (_, _) => act();
        return item;
    }

    /// <summary>An on/off switch: a drawn check box on the left.</summary>
    public static ToolStripMenuItem Check(ToolStrip menu, string text, bool on, Action act, string? tip = null) => Marked(menu, text, on, act, tip, Mark.Check);

    /// <summary>One choice of several: a round mark on the left.</summary>
    public static ToolStripMenuItem Radio(ToolStrip menu, string text, bool on, Action act, string? tip = null) => Marked(menu, text, on, act, tip, Mark.Radio);

    private static ToolStripMenuItem Marked(ToolStrip menu, string text, bool on, Action act, string? tip, Mark mark)
    {
        var item = Item(menu, text, act, tip);
        item.Checked = on;
        item.Tag = mark;   // drawn by the renderer, centred on the text's line
        item.AccessibleRole = mark == Mark.Radio ? AccessibleRole.RadioButton : AccessibleRole.CheckButton;
        return item;
    }

    /// <summary>A group title, in normal case and semibold, quieter than the items.</summary>
    public static ToolStripLabel Heading(ToolStrip menu, string text)
    {
        var scale = ScaleOf(menu);
        return new ToolStripLabel(text)
        {
            ForeColor = Colors.TextDim, Font = new Font("Segoe UI Semibold", 9.5f),
            Padding = new Padding(Px(2, scale), Px(8, scale), 0, Px(2, scale)), AccessibleRole = AccessibleRole.StaticText,
        };
    }

    public static ToolStripSeparator Separator() => new() { Margin = new Padding(0, 3, 0, 3) };

    private static float ScaleOf(ToolStrip menu) => menu.Tag is float s ? s : menu.DeviceDpi / 96f;
    private static int Px(float v, float scale) => (int)Math.Round(v * scale);

    // ---------------------------------------------------------------- the marks

    private static readonly Dictionary<(Mark, bool, int, bool), Bitmap> Glyphs = [];

    private static ModernPalette? _glyphPalette;

    private static Bitmap Glyph(Mark mark, bool on, int size)
    {
        if (_glyphPalette != Theme.Palette)
        {
            foreach (var bitmap in Glyphs.Values) bitmap.Dispose();
            Glyphs.Clear();
            _glyphPalette = Theme.Palette;
        }
        var key = (mark, on, size, Theme.Modern);
        if (Glyphs.TryGetValue(key, out var cached)) return cached;
        var p = Colors;
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var s = size / 18f;
        var box = new RectangleF(2.5f * s, 2.5f * s, 13f * s, 13f * s);
        if (mark == Mark.Check)
        {
            using var path = Theme.Rounded(box, 3.5f * s);
            if (on)
            {
                using (var fill = new SolidBrush(p.Accent)) g.FillPath(fill, path);
                using var tick = new Pen(p.OnAccent, 1.9f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(tick, [new PointF(5.6f * s, 9.3f * s), new PointF(8f * s, 11.7f * s), new PointF(12.6f * s, 6.6f * s)]);
            }
            else
                using (var edge = new Pen(p.TextDim, 1.4f * s)) g.DrawPath(edge, path);
        }
        else
        {
            using var ring = new Pen(on ? p.Accent : p.TextDim, (on ? 1.8f : 1.4f) * s);
            g.DrawEllipse(ring, box);
            if (on)
                using (var dot = new SolidBrush(p.Accent)) g.FillEllipse(dot, 6.2f * s, 6.2f * s, 5.6f * s, 5.6f * s);
        }
        return Glyphs[key] = bmp;
    }

    // ---------------------------------------------------------------- rounded window

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>True once Windows rounded a menu (Windows 11): the renderer then leaves the edge to Windows.</summary>
    private static bool _dwmCorners;

    private static void Round(ToolStripDropDown drop)
    {
        void Apply()
        {
            var round = 2;   // DWMWCP_ROUND
            var ok = DwmSetWindowAttribute(drop.Handle, 33, ref round, sizeof(int)) == 0;
            var border = ColorTranslator.ToWin32(Colors.Border);
            if (ok) DwmSetWindowAttribute(drop.Handle, 34, ref border, sizeof(int));
            _dwmCorners = ok;
        }
        if (drop.IsHandleCreated) Apply(); else drop.HandleCreated += (_, _) => Apply();
    }

    // ---------------------------------------------------------------- outside-click & WebView2 dismiss guard

    internal static void AttachDismiss(ContextMenuStrip menu) => DismissGuard.Attach(menu);

    /// <summary>Dismisses any open AppMenu when an embedded WebView2 receives focus.</summary>
    internal static void DismissActiveForWebViewFocus() => DismissGuard.DismissAll(ToolStripDropDownCloseReason.AppFocusChange);

    internal static bool HasActiveMenuForTests => DismissGuard.HasActive;

    internal static bool HandleOutsideClickForTests(Point screenPoint) => DismissGuard.HandleOutsideClick(screenPoint);

    internal static bool HandleExternalFocusForTests(IntPtr hwnd) => DismissGuard.HandleExternalFocus(hwnd);

    private static class DismissGuard
    {
        private const uint EventSystemForeground = 0x0003;
        private const uint EventObjectFocus = 0x8005;
        private const uint WinEventOutOfContext = 0x0000;
        private const int ObjIdCursor = -9;
        private const int ObjIdCaret = -8;

        private const int WmLButtonDown = 0x0201;
        private const int WmRButtonDown = 0x0204;
        private const int WmMButtonDown = 0x0207;
        private const int WmNcLButtonDown = 0x00A1;
        private const int WmNcRButtonDown = 0x00A4;
        private const int WmNcMButtonDown = 0x00A7;
        private const int WmParentNotify = 0x0210;
        private const int WmMouseActivate = 0x0021;

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        private sealed class ClickFilter : IMessageFilter
        {
            public bool PreFilterMessage(ref Message m)
            {
                if (_open.Count == 0 || _dismissing) return false;
                var msg = m.Msg;
                if (msg == WmParentNotify)
                {
                    var sub = unchecked((int)(m.WParam.ToInt64() & 0xFFFF));
                    if (sub is not (WmLButtonDown or WmRButtonDown or WmMButtonDown)) return false;
                }
                else if (msg is not (WmLButtonDown or WmRButtonDown or WmMButtonDown or WmNcLButtonDown or WmNcRButtonDown or WmNcMButtonDown or WmMouseActivate))
                    return false;

                if (IsHandleInMenuTree(m.HWnd)) return false;
                var pt = msg is WmLButtonDown or WmRButtonDown or WmMButtonDown ? ScreenPoint(m.HWnd, m.LParam) : Cursor.Position;
                HandleOutsideClick(pt);
                return false;
            }
        }

        private static readonly List<ContextMenuStrip> _open = [];
        private static readonly HashSet<Form> _owners = [];
        private static readonly ClickFilter _filter = new();
        // Pinned delegates so GC never collects callbacks while WinEvent hooks are live.
        private static readonly WinEventDelegate _fgProc = OnWinEvent;
        private static readonly WinEventDelegate _focusProc = OnWinEvent;
        private static IntPtr _fgHook;
        private static IntPtr _focusHook;
        private static System.Windows.Forms.Timer? _mouseTimer;
        private static int _prevButtons;
        private static bool _filterAdded;
        private static bool _dismissing;

        internal static bool HasActive
        {
            get
            {
                Prune();
                return _open.Count > 0;
            }
        }

        internal static void Attach(ContextMenuStrip menu)
        {
            menu.Opened += (_, _) => Register(menu);
            menu.Closed += (_, _) => Unregister(menu);
            menu.Disposed += (_, _) => Unregister(menu);
        }

        private static void Register(ContextMenuStrip menu)
        {
            if (menu.IsDisposed) return;
            Prune();
            if (!_open.Contains(menu)) _open.Add(menu);
            // Release stray capture on a custom strip (e.g. tab right-click inside OnMouseDown).
            if (menu.SourceControl is { IsDisposed: false, Capture: true } src) src.Capture = false;
            var owner = menu.SourceControl?.FindForm() ?? Form.ActiveForm;
            if (owner is { IsDisposed: false } && _owners.Add(owner))
            {
                owner.Deactivate += OnOwnerDismiss;
                owner.LocationChanged += OnOwnerDismiss;
                owner.SizeChanged += OnOwnerDismiss;
                owner.Disposed += OnOwnerDisposed;
            }
            if (owner is null && !menu.IsDisposed && menu.IsHandleCreated)
            {
                var fg = GetForegroundWindow();
                if (fg != IntPtr.Zero)
                {
                    GetWindowThreadProcessId(fg, out var fgPid);
                    if (fgPid == Environment.ProcessId) SetForegroundWindow(menu.Handle);
                }
            }
            StartWatch();
        }

        private static void Unregister(ContextMenuStrip menu)
        {
            _open.Remove(menu);
            Prune();
            if (_open.Count == 0) StopWatch();
        }

        private static void StartWatch()
        {
            if (!_filterAdded)
            {
                Application.AddMessageFilter(_filter);
                _filterAdded = true;
            }
            if (_fgHook == IntPtr.Zero)
                _fgHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _fgProc, 0, 0, WinEventOutOfContext);
            if (_focusHook == IntPtr.Zero)
                _focusHook = SetWinEventHook(EventObjectFocus, EventObjectFocus, IntPtr.Zero, _focusProc, 0, 0, WinEventOutOfContext);
            _prevButtons = CurrentButtonsMask();
            if (_mouseTimer is null)
            {
                _mouseTimer = new System.Windows.Forms.Timer { Interval = 25 };
                _mouseTimer.Tick += (_, _) => PollMouseClick();
            }
            if (!_mouseTimer.Enabled) _mouseTimer.Start();
        }

        private static void StopWatch()
        {
            _mouseTimer?.Stop();
            if (_fgHook != IntPtr.Zero) { UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
            if (_focusHook != IntPtr.Zero) { UnhookWinEvent(_focusHook); _focusHook = IntPtr.Zero; }
            if (_filterAdded)
            {
                Application.RemoveMessageFilter(_filter);
                _filterAdded = false;
            }
            foreach (var f in _owners.ToArray()) UnhookOwner(f);
            _owners.Clear();
        }

        private static void UnhookOwner(Form f)
        {
            if (f.IsDisposed) return;
            f.Deactivate -= OnOwnerDismiss;
            f.LocationChanged -= OnOwnerDismiss;
            f.SizeChanged -= OnOwnerDismiss;
            f.Disposed -= OnOwnerDisposed;
        }

        private static void OnOwnerDisposed(object? sender, EventArgs e)
        {
            if (sender is Form f) _owners.Remove(f);
        }

        private static void OnOwnerDismiss(object? sender, EventArgs e)
        {
            if (_open.Count > 0) DismissAll(ToolStripDropDownCloseReason.AppFocusChange);
        }

        private static void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_open.Count == 0 || _dismissing || hwnd == IntPtr.Zero) return;
            if (eventType == EventObjectFocus && (idObject == ObjIdCursor || idObject == ObjIdCaret)) return;
            HandleExternalFocus(hwnd);
        }

        private static void PollMouseClick()
        {
            if (_open.Count == 0 || _dismissing) { StopWatch(); return; }
            var now = CurrentButtonsMask();
            var newlyPressed = now & ~_prevButtons;
            _prevButtons = now;
            if (newlyPressed == 0) return;
            HandleOutsideClick(Cursor.Position);
        }

        private static int CurrentButtonsMask() =>
            ((GetAsyncKeyState(0x01) & 0x8000) != 0 ? 1 : 0) |
            ((GetAsyncKeyState(0x02) & 0x8000) != 0 ? 2 : 0) |
            ((GetAsyncKeyState(0x04) & 0x8000) != 0 ? 4 : 0);

        private static Point ScreenPoint(IntPtr hwnd, IntPtr lParam)
        {
            var raw = lParam.ToInt64();
            var pt = new Point(unchecked((short)(raw & 0xFFFF)), unchecked((short)((raw >> 16) & 0xFFFF)));
            var ctrl = Control.FromHandle(hwnd);
            return ctrl is not null ? ctrl.PointToScreen(pt) : Cursor.Position;
        }

        internal static bool HandleOutsideClick(Point screenPoint)
        {
            Prune();
            if (_open.Count == 0 || PointInsideMenuTree(screenPoint)) return false;
            DismissAll(ToolStripDropDownCloseReason.AppClicked);
            return true;
        }

        internal static bool HandleExternalFocus(IntPtr hwnd)
        {
            Prune();
            if (_open.Count == 0 || hwnd == IntPtr.Zero || IsHandleInMenuTree(hwnd)) return false;
            DismissAll(ToolStripDropDownCloseReason.AppFocusChange);
            return true;
        }

        internal static void DismissAll(ToolStripDropDownCloseReason reason)
        {
            if (_dismissing) return;
            Prune();
            if (_open.Count == 0) { StopWatch(); return; }
            _dismissing = true;
            try
            {
                foreach (var menu in _open.ToArray())
                {
                    if (!menu.IsDisposed && menu.Visible) menu.Close(reason);
                }
                _open.Clear();
                StopWatch();
            }
            finally { _dismissing = false; }
        }

        private static void Prune() => _open.RemoveAll(m => m.IsDisposed || !m.Visible);

        private static bool PointInsideMenuTree(Point screenPoint)
        {
            foreach (var menu in _open)
            {
                if (IsPointInDropDown(menu, screenPoint)) return true;
            }
            return false;
        }

        private static bool IsPointInDropDown(ToolStripDropDown drop, Point screenPoint)
        {
            if (drop.IsDisposed || !drop.Visible) return false;
            if (drop.Bounds.Contains(screenPoint)) return true;
            foreach (ToolStripItem item in drop.Items)
            {
                if (item is ToolStripDropDownItem { HasDropDownItems: true, DropDown: { Visible: true } sub } && IsPointInDropDown(sub, screenPoint))
                    return true;
            }
            return false;
        }

        private static bool IsHandleInMenuTree(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            foreach (var menu in _open)
            {
                if (IsHandleInDropDown(menu, hwnd)) return true;
            }
            return false;
        }

        private static bool IsHandleInDropDown(ToolStripDropDown drop, IntPtr hwnd)
        {
            if (drop.IsDisposed || !drop.Visible || !drop.IsHandleCreated) return false;
            if (hwnd == drop.Handle || IsChild(drop.Handle, hwnd)) return true;
            foreach (ToolStripItem item in drop.Items)
            {
                if (item is ToolStripDropDownItem { HasDropDownItems: true, DropDown: { Visible: true } sub } && IsHandleInDropDown(sub, hwnd))
                    return true;
            }
            return false;
        }
    }

    /// <summary>Paints the menus with the palette of the style on screen.</summary>
    internal sealed class MenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var fill = new SolidBrush(Colors.Back);
            e.Graphics.FillRectangle(fill, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (_dwmCorners) return;   // Windows draws the rounded edge in the border colour
            using var edge = new Pen(Colors.Border);
            e.Graphics.DrawRectangle(edge, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var s = e.ToolStrip?.Tag is float f ? f : 1f;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new RectangleF(5 * s, 1, e.Item.Width - 10 * s, e.Item.Height - 2);
            using var path = Theme.Rounded(box, 7 * s);
            using var fill = new SolidBrush(Colors.Hover);
            g.FillPath(fill, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is ToolStripMenuItem)
            {
                var text = e.TextRectangle;
                text.Y = (e.Item.Height - text.Height) / 2;
                e.TextRectangle = text;
            }
            e.TextColor = !e.Item.Enabled ? Color.FromArgb(130, Colors.TextDim) : e.Item.Selected && e.Item is ToolStripMenuItem ? Colors.Text : e.Item.ForeColor;
            base.OnRenderItemText(e);
            // The check or round mark, in the margin, on the same line as the text (an image sat a few pixels lower).
            if (e.Item is ToolStripMenuItem { Tag: Mark mark } item && e.ToolStrip is not null)
            {
                var size = e.ToolStrip.ImageScalingSize.Width;
                var glyph = Glyph(mark, item.Checked, size);
                var x = Math.Max(0, (e.TextRectangle.X - size) / 2 - 1);
                var y = e.TextRectangle.Y + (e.TextRectangle.Height - size) / 2;
                e.Graphics.DrawImage(glyph, x, y, size, size);
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // The marks are the items' images; a check column only exists in menus that also show logos (Criativos).
            if (e.ToolStrip is not ToolStripDropDownMenu { ShowCheckMargin: true }) return;
            var size = Math.Min(e.ImageRectangle.Width, e.ImageRectangle.Height);
            var glyph = Glyph(Mark.Check, true, Math.Max(12, size));
            e.Graphics.DrawImage(glyph, e.ImageRectangle.X + (e.ImageRectangle.Width - glyph.Width) / 2, e.ImageRectangle.Y + (e.ImageRectangle.Height - glyph.Height) / 2);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var s = e.ToolStrip?.Tag is float f ? f : 1f;
            using var line = new Pen(Colors.Border);
            var y = e.Item.Height / 2;
            e.Graphics.DrawLine(line, 12 * s, y, e.Item.Width - 12 * s, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Selected == true ? Colors.Text : Colors.TextDim;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderLabelBackground(ToolStripItemRenderEventArgs e) { }
    }
}
