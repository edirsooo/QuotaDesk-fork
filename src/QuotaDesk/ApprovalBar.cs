using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace AIUsageMonitor;

internal sealed record ApprovalView(string Id, string Title, string Text, string? Warning, bool More, int Others);

/// <summary>
/// Docked top bar inside the Habblaud tab for one-click permission approval.
/// Guards against accidental clicks for 700 ms on any new item or content change and freezes height while hovered.
/// </summary>
internal sealed class ApprovalBar : Panel
{
    private const int GuardMs = 700, NarrowThreshold = 620;

    private enum ButtonRole { Primary, Secondary, Text }

    private sealed class BarButton : Button
    {
        private readonly Func<Color> _surface;
        private readonly ButtonRole _role;
        private bool _hot, _down;

        public BarButton(string text, ButtonRole role, Func<Color> surface)
        {
            _role = role;
            _surface = surface;
            Text = AccessibleName = text;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            TabStop = true;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) _hot = _down = false;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var parentBg = _surface();
            g.Clear(parentBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            var box = new RectangleF(0.75f, 0.75f, Width - 1.5f, Height - 1.5f);
            var radius = Math.Min(8f, box.Height / 2f);
            using var shape = Theme.Rounded(box, radius);

            var (fill, edge, ink) = Colors(parentBg);
            if (fill.A > 0)
            {
                using var brush = new SolidBrush(fill);
                g.FillPath(brush, shape);
                if (Theme.Modern && Enabled && _role != ButtonRole.Text)
                {
                    using var shine = new LinearGradientBrush(box, Color.FromArgb(24, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical);
                    g.FillPath(shine, shape);
                }
            }
            if (edge.A > 0)
            {
                using var pen = new Pen(edge, 1f);
                g.DrawPath(pen, shape);
            }

            using var textBrush = new SolidBrush(ink);
            using var textFmt = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
                Trimming = StringTrimming.EllipsisCharacter
            };
            g.DrawString(Text, Font, textBrush, box, textFmt);

            if (Focused && ShowFocusCues)
            {
                using var focus = new Pen(Color.FromArgb(180, 255, 255, 255), 1f) { DashStyle = DashStyle.Dot };
                using var inner = Theme.Rounded(RectangleF.Inflate(box, -2.5f, -2.5f), Math.Max(2f, radius - 2.5f));
                g.DrawPath(focus, inner);
            }
        }

        private (Color Fill, Color Edge, Color Ink) Colors(Color parentBg)
        {
            if (_role == ButtonRole.Primary)
            {
                if (!Enabled) return (Theme.Modern ? Color.FromArgb(46, 50, 58) : Color.FromArgb(28, 34, 58), Color.Transparent, Theme.Modern ? Color.FromArgb(126, 132, 142) : Color.FromArgb(105, 114, 146));
                var baseBlue = Theme.Modern ? Color.FromArgb(30, 136, 245) : Theme.Blue;
                var fill = _down ? Color.FromArgb(22, 108, 206) : _hot ? Color.FromArgb(54, 158, 255) : baseBlue;
                return (fill, Color.Transparent, Color.White);
            }
            if (_role == ButtonRole.Secondary)
            {
                if (!Enabled) return (Theme.Modern ? Color.FromArgb(34, 37, 42) : Color.FromArgb(20, 24, 44), Theme.Modern ? Color.FromArgb(52, 56, 62) : Color.FromArgb(42, 48, 76), Theme.Modern ? Color.FromArgb(116, 121, 130) : Color.FromArgb(98, 106, 136));
                var fill = Theme.Modern
                    ? (_down ? Color.FromArgb(42, 45, 52) : _hot ? Color.FromArgb(54, 58, 66) : Theme.ModernRaised)
                    : (_down ? Color.FromArgb(22, 27, 50) : _hot ? Color.FromArgb(36, 44, 78) : Color.FromArgb(26, 32, 58));
                var edge = Theme.Modern ? Theme.ModernEdge : Color.FromArgb(66, 76, 114);
                return (fill, edge, Theme.Modern ? Theme.ModernText : Theme.Text);
            }
            // Text button ("Ver no T3" / "Ver tudo no T3")
            if (!Enabled) return (parentBg, Color.Transparent, Theme.Modern ? Color.FromArgb(108, 112, 122) : Color.FromArgb(92, 98, 128));
            var tFill = _down ? (Theme.Modern ? Color.FromArgb(44, 47, 54) : Color.FromArgb(28, 34, 62))
                : _hot ? (Theme.Modern ? Color.FromArgb(38, 41, 48) : Color.FromArgb(24, 30, 56))
                : parentBg;
            var tInk = _hot ? Color.White : (Theme.Modern ? Theme.ModernDim : Theme.TextDim);
            return (tFill, Color.Transparent, tInk);
        }
    }

    private readonly BarButton _allow, _deny, _open;
    private readonly System.Windows.Forms.Timer _guardTimer = new() { Interval = 50 };
    private ApprovalView? _rawView, _view;
    private string? _busyText, _noteText;
    private bool _noteError;
    private int _guardLeft, _lastLayoutWidth = -1, _textBottom, _paintCount;
    private int? _pendingHeight;
    private float _s = 1f;
    private int _hoveredButtons;
    private bool? _mouseOverOverride;

    private Rectangle _titleRect, _badgeRect, _warnRect, _wellRect, _textRect, _statusRect;
    private string _badgeText = "";

    internal event Action<string>? Allowed, Denied, Opened;

    public ApprovalBar()
    {
        Dock = DockStyle.Top;
        Visible = false;
        TabStop = false;
        AccessibleName = "Aprovação pendente";
        AccessibleRole = AccessibleRole.Grouping;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        _allow = new BarButton("Aprovar", ButtonRole.Primary, () => BarBack) { TabIndex = 0 };
        _deny = new BarButton("Recusar", ButtonRole.Secondary, () => BarBack) { TabIndex = 1 };
        _open = new BarButton("Ver no T3", ButtonRole.Text, () => BarBack) { TabIndex = 2 };
        Controls.AddRange([_allow, _deny, _open]);

        _allow.Click += (_, _) => { if (ButtonsReady && _view is { } v) Allowed?.Invoke(v.Id); };
        _deny.Click += (_, _) => { if (ButtonsReady && _view is { } v) Denied?.Invoke(v.Id); };
        _open.Click += (_, _) => { if (ButtonsReady && _view is { } v) Opened?.Invoke(v.Id); };

        foreach (var b in new[] { _allow, _deny, _open })
        {
            b.MouseEnter += (_, _) => _hoveredButtons++;
            b.MouseLeave += (_, _) =>
            {
                _hoveredButtons = Math.Max(0, _hoveredButtons - 1);
                FlushPendingHeight();
            };
        }

        _guardTimer.Tick += (_, _) => TickGuard(_guardTimer.Interval);
        UpdateButtonFonts();
        SyncButtonsEnabled();
    }

    private Color BarBack => Theme.Modern ? Theme.ModernCard : Theme.Panel;
    private Color BarEdge => Theme.Modern ? Theme.ModernEdge : Theme.PanelEdge;
    private Color WellBack => Theme.Modern ? Theme.ModernBg : Theme.Bg;

    internal bool ButtonsReady => _view is not null && _guardLeft <= 0 && string.IsNullOrEmpty(_busyText);
    internal int GuardRemainingMs => _guardLeft;
    internal int PaintCountForTests => _paintCount;
    internal ApprovalView? CurrentViewForTests => _view;
    internal (Rectangle Allow, Rectangle Deny, Rectangle Open) ButtonBoundsForTests => (_allow.Bounds, _deny.Bounds, _open.Bounds);
    internal int TextBottomForTests => _textBottom;

    internal void Put(ApprovalView? view)
    {
        if (view is null)
        {
            if (_rawView is null && !Visible) return;
            _rawView = _view = null;
            _busyText = _noteText = null;
            _noteError = false;
            _guardLeft = 0;
            _pendingHeight = null;
            _guardTimer.Stop();
            SyncButtonsEnabled();
            Visible = false;
            return;
        }
        if (Visible && Equals(_rawView, view)) return;

        _rawView = view;
        var cleanWarn = NoticePopup.CleanText(view.Warning, singleLine: true, maxChars: 240);
        _view = new ApprovalView(
            view.Id,
            NoticePopup.CleanText(view.Title, singleLine: true, maxChars: 200),
            NoticePopup.CleanText(view.Text, singleLine: false, maxChars: 600),
            cleanWarn.Length == 0 ? null : cleanWarn,
            view.More,
            Math.Max(0, view.Others));
        _busyText = _noteText = null;
        _noteError = false;
        _badgeText = _view.Others > 0 ? $"+{_view.Others} esperando" : "";

        var openLabel = _view.More ? "Ver tudo no T3" : "Ver no T3";
        _open.Text = _open.AccessibleName = openLabel;
        AccessibleDescription = _view.Title;

        ArmGuard();
        Visible = true;
        LayoutParts(allowHeightChange: !IsMouseOverButtons());
        Invalidate(true);
    }

    internal void Busy(string text)
    {
        if (_view is null) return;
        var clean = NoticePopup.CleanText(text, singleLine: true, maxChars: 120);
        _busyText = clean.Length == 0 ? "Enviando…" : clean;
        _noteText = null;
        _noteError = false;
        SyncButtonsEnabled();
        LayoutParts(allowHeightChange: !IsMouseOverButtons());
        Invalidate(true);
    }

    internal void Note(string text, bool error)
    {
        if (_view is null) return;
        var clean = NoticePopup.CleanText(text, singleLine: true, maxChars: 160);
        _noteText = clean.Length == 0 ? null : clean;
        _noteError = error;
        _busyText = null;
        SyncButtonsEnabled();
        LayoutParts(allowHeightChange: !IsMouseOverButtons());
        Invalidate(true);
    }

    internal void Fit(float scale)
    {
        scale = Math.Max(0.5f, scale);
        var changed = Math.Abs(_s - scale) > 0.001f;
        _s = scale;
        if (changed) UpdateButtonFonts();
        LayoutParts(allowHeightChange: true);
        Invalidate(true);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) Fit(_s); });
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width != _lastLayoutWidth && _view is not null)
            LayoutParts(allowHeightChange: true);
    }

    private int Px(float v) => (int)Math.Round(v * _s);

    private Font CreateTitleFont() => new("Segoe UI Semibold", 14f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font CreateMetaFont() => new("Segoe UI Semibold", 11.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font CreateWarnFont() => new("Segoe UI Semibold", 12.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font CreateCodeFont() => new("Consolas", 12.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font CreateStatusFont() => new("Segoe UI Semibold", 12f * _s, FontStyle.Regular, GraphicsUnit.Pixel);
    private Font CreateButtonFont() => new("Segoe UI Semibold", 12.5f * _s, FontStyle.Regular, GraphicsUnit.Pixel);

    private void UpdateButtonFonts()
    {
        var oldAllow = _allow.Font;
        var font = CreateButtonFont();
        _allow.Font = font;
        _deny.Font = font;
        _open.Font = font;
        if (oldAllow is not null && !ReferenceEquals(oldAllow, DefaultFont)) oldAllow.Dispose();
    }

    private void ArmGuard()
    {
        _guardLeft = GuardMs;
        SyncButtonsEnabled();
        if (IsHandleCreated) _guardTimer.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_guardLeft > 0) _guardTimer.Start();
    }

    private void TickGuard(int ms)
    {
        if (_guardLeft <= 0) { _guardTimer.Stop(); return; }
        _guardLeft = Math.Max(0, _guardLeft - ms);
        if (_guardLeft == 0)
        {
            _guardTimer.Stop();
            SyncButtonsEnabled();
            Invalidate();
        }
    }

    internal void AdvanceWait(int ms)
    {
        if (ms <= 0 || IsDisposed) return;
        TickGuard(ms);
    }

    private void SyncButtonsEnabled()
    {
        var ready = ButtonsReady;
        _allow.Enabled = ready;
        _deny.Enabled = ready;
        _open.Enabled = ready;
    }

    private bool IsMouseOverButtons()
    {
        if (_mouseOverOverride is { } forced) return forced;
        if (!Visible || !IsHandleCreated) return false;
        if (_hoveredButtons > 0) return true;
        var pt = PointToClient(Cursor.Position);
        return _allow.Bounds.Contains(pt) || _deny.Bounds.Contains(pt) || _open.Bounds.Contains(pt);
    }

    internal void SetMouseOverButtonsForTests(bool? over)
    {
        _mouseOverOverride = over;
        if (over != true) FlushPendingHeight();
    }

    private void FlushPendingHeight()
    {
        if (_pendingHeight is null || IsMouseOverButtons() || IsDisposed) return;
        _pendingHeight = null;
        LayoutParts(allowHeightChange: true);
        Invalidate(true);
    }

    private void LayoutParts(bool allowHeightChange)
    {
        if (_view is null) return;
        var width = Math.Max(Px(240), Width);
        _lastLayoutWidth = width;
        var narrow = width < Px(NarrowThreshold);

        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        var btnH = Px(30);
        var gap = Px(8);
        using var btnFmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        btnFmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
        int BtnWidth(BarButton b, float pad, float minW) =>
            Math.Max(Px(minW), (int)Math.Ceiling(g.MeasureString(b.Text, b.Font, 1000, btnFmt).Width) + Px(pad));

        var wAllow = BtnWidth(_allow, 24, 76);
        var wDeny = BtnWidth(_deny, 22, 72);
        var wOpen = BtnWidth(_open, 16, 76);
        var totalButtonsW = wAllow + gap + wDeny + gap + wOpen;

        var leftX = Px(24);
        var rightPad = Px(16);
        var padY = Px(11);
        var contentW = narrow
            ? Math.Max(Px(120), width - rightPad - leftX)
            : Math.Max(Px(120), width - rightPad - totalButtonsW - Px(20) - leftX);

        var y = padY;
        using var titleFont = CreateTitleFont();
        var titleH = Math.Max(Px(20), (int)Math.Ceiling(titleFont.GetHeight(g)));

        if (!string.IsNullOrEmpty(_badgeText))
        {
            using var metaFont = CreateMetaFont();
            var badgeTextW = (int)Math.Ceiling(g.MeasureString(_badgeText, metaFont, 500, btnFmt).Width);
            var badgeW = badgeTextW + Px(14);
            var badgeH = Px(20);
            var maxTitleW = Math.Max(Px(60), contentW - badgeW - Px(8));
            var measuredTitleW = (int)Math.Ceiling(g.MeasureString(_view.Title, titleFont, maxTitleW, btnFmt).Width);
            var titleW = Math.Min(maxTitleW, measuredTitleW);
            _titleRect = new Rectangle(leftX, y, titleW, titleH);
            _badgeRect = new Rectangle(_titleRect.Right + Px(8), y + Math.Max(0, (titleH - badgeH) / 2), badgeW, badgeH);
        }
        else
        {
            _titleRect = new Rectangle(leftX, y, contentW, titleH);
            _badgeRect = Rectangle.Empty;
        }
        y += titleH + Px(5);

        if (!string.IsNullOrEmpty(_view.Warning))
        {
            using var warnFont = CreateWarnFont();
            var warnH = Math.Max(Px(16), (int)Math.Ceiling(warnFont.GetHeight(g)));
            _warnRect = new Rectangle(leftX, y, contentW, warnH);
            y += warnH + Px(5);
        }
        else _warnRect = Rectangle.Empty;

        using var codeFont = CreateCodeFont();
        var lineH = codeFont.GetHeight(g);
        var wellPadX = Px(8);
        var wellPadY = Px(6);
        var innerCodeW = Math.Max(Px(60), contentW - wellPadX * 2);
        var wantedCodeH = g.MeasureString(_view.Text, codeFont, new SizeF(innerCodeW, 4096), StringFormat.GenericTypographic).Height;
        var textH = Math.Max((int)Math.Ceiling(lineH), (int)Math.Ceiling(Math.Min(wantedCodeH, lineH * 2 + 2)));
        _wellRect = new Rectangle(leftX, y, contentW, textH + wellPadY * 2 + 1);
        _textRect = new Rectangle(leftX + wellPadX, y + wellPadY, innerCodeW, textH + 1);
        y = _wellRect.Bottom;

        var status = _busyText ?? _noteText;
        if (!string.IsNullOrEmpty(status))
        {
            using var statusFont = CreateStatusFont();
            var statusH = Math.Max(Px(16), (int)Math.Ceiling(statusFont.GetHeight(g)));
            _statusRect = new Rectangle(leftX, y + Px(5), contentW, statusH);
            y = _statusRect.Bottom;
        }
        else _statusRect = Rectangle.Empty;

        _textBottom = y;

        int desiredHeight;
        if (narrow)
        {
            y += Px(10);
            desiredHeight = y + btnH + padY;
            if (!allowHeightChange && Height > 0 && desiredHeight != Height)
            {
                _pendingHeight = desiredHeight;
                return;
            }
            if (totalButtonsW <= contentW)
            {
                _allow.SetBounds(leftX, y, wAllow, btnH);
                _deny.SetBounds(_allow.Right + gap, y, wDeny, btnH);
                _open.SetBounds(_deny.Right + gap, y, wOpen, btnH);
            }
            else
            {
                // Keep buttons inside very tight narrow widths without clipping.
                var x = leftX;
                _allow.SetBounds(x, y, Math.Min(wAllow, contentW), btnH);
                x = _allow.Right + gap;
                if (x + wDeny <= width - rightPad)
                {
                    _deny.SetBounds(x, y, wDeny, btnH);
                    x = _deny.Right + gap;
                }
                else
                {
                    y += btnH + Px(6);
                    _deny.SetBounds(leftX, y, Math.Min(wDeny, contentW), btnH);
                    x = _deny.Right + gap;
                }
                if (x + wOpen <= width - rightPad)
                {
                    _open.SetBounds(x, y, wOpen, btnH);
                }
                else
                {
                    y += btnH + Px(6);
                    _open.SetBounds(leftX, y, Math.Min(wOpen, contentW), btnH);
                }
                desiredHeight = y + btnH + padY;
            }
        }
        else
        {
            desiredHeight = Math.Max(padY * 2 + btnH, y + padY);
            if (!allowHeightChange && Height > 0 && desiredHeight != Height)
            {
                _pendingHeight = desiredHeight;
                return;
            }
            var btnY = (desiredHeight - btnH) / 2;
            var bx = width - rightPad - totalButtonsW;
            _allow.SetBounds(bx, btnY, wAllow, btnH);
            _deny.SetBounds(_allow.Right + gap, btnY, wDeny, btnH);
            _open.SetBounds(_deny.Right + gap, btnY, wOpen, btnH);
        }

        _pendingHeight = null;
        if (Height != desiredHeight) Height = desiredHeight;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        _paintCount++;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(BarBack);

        using (var edgePen = new Pen(BarEdge, 1f))
            g.DrawLine(edgePen, 0, Height - 1, Width, Height - 1);

        if (_view is null) return;

        var accentColor = _noteError && !string.IsNullOrEmpty(_noteText)
            ? Theme.Red
            : !string.IsNullOrEmpty(_view.Warning)
                ? Theme.Amber
                : (Theme.Modern ? Color.FromArgb(30, 136, 245) : Theme.Cyan);
        var stripe = new RectangleF(Px(12), Px(11), Math.Max(2f, Px(3)), Math.Max(Px(16), Height - Px(22)));
        using (var stripePath = Theme.Rounded(stripe, stripe.Width / 2f))
        using (var stripeBrush = new SolidBrush(accentColor))
            g.FillPath(stripeBrush, stripePath);

        using var baseFmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter };
        using var singleFmt = new StringFormat(baseFmt) { FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };

        using (var titleFont = CreateTitleFont())
        using (var titleBrush = new SolidBrush(Theme.Modern ? Theme.ModernText : Theme.Text))
            g.DrawString(_view.Title, titleFont, titleBrush, _titleRect, singleFmt);

        if (!_badgeRect.IsEmpty && !string.IsNullOrEmpty(_badgeText))
        {
            using var badgePath = Theme.Rounded(_badgeRect, _badgeRect.Height / 2f);
            using (var badgeFill = new SolidBrush(Theme.Modern ? Theme.ModernRaised : Theme.Track))
                g.FillPath(badgeFill, badgePath);
            using (var badgePen = new Pen(BarEdge, 1f))
                g.DrawPath(badgePen, badgePath);
            using var metaFont = CreateMetaFont();
            using var metaBrush = new SolidBrush(Theme.Modern ? Theme.ModernDim : Theme.TextDim);
            using var centerFmt = new StringFormat(singleFmt) { Alignment = StringAlignment.Center };
            g.DrawString(_badgeText, metaFont, metaBrush, _badgeRect, centerFmt);
        }

        if (!_warnRect.IsEmpty && !string.IsNullOrEmpty(_view.Warning))
        {
            var dotSize = Math.Max(5f, Px(6));
            var dotY = _warnRect.Y + (_warnRect.Height - dotSize) / 2f;
            using (var dotBrush = new SolidBrush(Theme.Amber))
                g.FillEllipse(dotBrush, _warnRect.X, dotY, dotSize, dotSize);
            var textRect = new RectangleF(_warnRect.X + dotSize + Px(6), _warnRect.Y, Math.Max(1, _warnRect.Width - dotSize - Px(6)), _warnRect.Height);
            using var warnFont = CreateWarnFont();
            using var warnBrush = new SolidBrush(Theme.Amber);
            g.DrawString(_view.Warning, warnFont, warnBrush, textRect, singleFmt);
        }

        using (var wellPath = Theme.Rounded(_wellRect, Px(6)))
        {
            using (var wellFill = new SolidBrush(WellBack))
                g.FillPath(wellFill, wellPath);
            using (var wellPen = new Pen(BarEdge, 1f))
                g.DrawPath(wellPen, wellPath);
        }

        using (var codeFont = CreateCodeFont())
        using (var codeBrush = new SolidBrush(Theme.Modern ? Color.FromArgb(212, 216, 224) : Color.FromArgb(204, 212, 234)))
        using (var codeFmt = new StringFormat(baseFmt) { FormatFlags = StringFormatFlags.LineLimit })
            g.DrawString(_view.Text, codeFont, codeBrush, _textRect, codeFmt);

        var status = _busyText ?? _noteText;
        if (!_statusRect.IsEmpty && !string.IsNullOrEmpty(status))
        {
            var statusColor = !string.IsNullOrEmpty(_busyText)
                ? Theme.Amber
                : _noteError ? Theme.Red : Theme.Green;
            using var statusFont = CreateStatusFont();
            using var statusBrush = new SolidBrush(statusColor);
            g.DrawString(status, statusFont, statusBrush, _statusRect, singleFmt);
        }
    }

    internal bool SimulateButton(string which)
    {
        var btn = which.ToLowerInvariant() switch
        {
            "allow" => _allow,
            "deny" => _deny,
            "open" => _open,
            _ => null
        };
        if (btn is null || !btn.Enabled) return false;
        btn.PerformClick();
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _guardTimer.Dispose();
            if (_allow.Font is { } f && !ReferenceEquals(f, DefaultFont)) f.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class ApprovalBarChecks
{
    internal static IEnumerable<(string, bool)> Run()
    {
        var wasModern = Theme.Modern;
        try
        {
            Theme.Modern = true;
            using var bar = new ApprovalBar { Width = 1200 };
            yield return ("barra começa escondida", !bar.Visible);

            var allowed = new List<string>();
            var denied = new List<string>();
            var opened = new List<string>();
            bar.Allowed += id => allowed.Add(id);
            bar.Denied += id => denied.Add(id);
            bar.Opened += id => opened.Add(id);

            var v1 = new ApprovalView("id-1", "Claude · Comando\u202E", "npm \u200Btest\x1B[31m", "Acesso\u2066 local\u2069", true, 2);
            bar.Put(v1);
            var cleanView = bar.CurrentViewForTests;
            yield return ("mostra e limpa bidi/controles",
                bar.Visible && cleanView is not null
                && !cleanView.Title.Contains('\u202E') && !cleanView.Text.Contains('\u200B') && !cleanView.Text.Contains('\x1B')
                && !cleanView.Warning!.Contains('\u2066'));

            // Same Id and content must not repaint or reset guard.
            bar.AdvanceWait(750);
            var paintsBefore = bar.PaintCountForTests;
            bar.Put(new ApprovalView("id-1", "Claude · Comando\u202E", "npm \u200Btest\x1B[31m", "Acesso\u2066 local\u2069", true, 2));
            yield return ("mesmo Id e conteúdo não repinta nem trava de novo", bar.ButtonsReady && bar.PaintCountForTests == paintsBefore);

            // Changed content with same Id re-arms 700 ms guard.
            bar.Put(v1 with { Text = "rm -rf build" });
            yield return ("mudou conteúdo: botões travam 700 ms", !bar.ButtonsReady && bar.GuardRemainingMs == 700 && !bar.SimulateButton("allow") && allowed.Count == 0);
            bar.AdvanceWait(750);
            yield return ("após 700 ms dispara com o Id certo", bar.ButtonsReady && bar.SimulateButton("allow") && allowed.SequenceEqual(["id-1"]));

            // Busy disables buttons; Note restores buttons.
            bar.Busy("Enviando…");
            yield return ("Busy desabilita os botões", !bar.ButtonsReady && !bar.SimulateButton("deny") && denied.Count == 0);
            bar.Note("Falhou ao enviar", error: true);
            yield return ("Note libera os botões de novo", bar.ButtonsReady && bar.SimulateButton("deny") && denied.SequenceEqual(["id-1"]));

            // More changes "Ver no T3" <-> "Ver tudo no T3", and keyboard properties are set.
            var btns = new[] { bar.Controls[0], bar.Controls[1], bar.Controls[2] };
            yield return ("botões focáveis por Tab com AccessibleName",
                btns.All(b => b.TabStop && !string.IsNullOrEmpty(b.AccessibleName))
                && btns[2].AccessibleName == "Ver tudo no T3");
            bar.Put(v1 with { More = false });
            yield return ("More=false usa Ver no T3", btns[2].AccessibleName == "Ver no T3");

            // Wide vs narrow layout (< 620 logical px puts buttons on a row below).
            bar.AdvanceWait(750);
            bar.Width = 1200;
            var wide = bar.ButtonBoundsForTests;
            var wideRight = wide.Allow.Left > 600 && wide.Allow.Top == wide.Deny.Top && wide.Deny.Top == wide.Open.Top;
            bar.Width = 480;
            var narrow = bar.ButtonBoundsForTests;
            var narrowBelow = narrow.Allow.Top > bar.TextBottomForTests && narrow.Allow.Left < 100 && narrow.Open.Right <= 480;
            bar.Fit(1.5f);
            bar.Width = 720;   // 480 logical px at 150%
            var narrowScaled = bar.ButtonBoundsForTests;
            var scaledBelow = narrowScaled.Allow.Top > bar.TextBottomForTests;
            yield return ("largura >=620 à direita; <620 lógicos botões embaixo", wideRight && narrowBelow && scaledBelow);

            // Mouse over buttons freezes height until mouse leaves.
            bar.Fit(1f);
            bar.Width = 1200;
            bar.Put(new ApprovalView("h1", "Título", "echo 1", null, false, 0));
            var baseHeight = bar.Height;
            bar.SetMouseOverButtonsForTests(true);
            bar.Put(new ApprovalView("h2", "Título", "echo linha 1\necho linha 2", "Aviso importante", true, 3));
            var frozen = bar.Height == baseHeight;
            bar.SetMouseOverButtonsForTests(false);
            var thawed = bar.Height > baseHeight;
            yield return ("altura não move com o mouse em cima dos botões", frozen && thawed);

            bar.Put(null);
            yield return ("Put(null) esconde a barra", !bar.Visible);
        }
        finally
        {
            Theme.Modern = wasModern;
        }
    }

    internal static int Shoot(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new List<string>();
        void Check(string name, bool ok) => log.Add((ok ? "ok   " : "FAIL ") + name);
        var wasModern = Theme.Modern;

        using var host = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000),
            AutoScaleMode = AutoScaleMode.None,
            Size = new Size(1900, 500)
        };
        var bar = new ApprovalBar();
        host.Controls.Add(bar);

        host.Shown += (_, _) =>
        {
            try
            {
                var cases = new (string Tag, ApprovalView View, string? Busy, string? Note, bool Err, bool Arm)[]
                {
                    ("aviso", new("a1", "Claude · Permissão de comando", "git push --force-with-lease origin feat/approval-bar", "Pode sobrescrever commits no repositório remoto", true, 2), null, null, false, true),
                    ("longo", new("a2", "Antigravity · " + new string('M', 60), "powershell -NoProfile -Command \"Get-ChildItem -Recurse D:\\Exemplo\\App\\dados | Where-Object { $_.Length -gt 2048 } | Measure-Object -Property Length -Sum\"", null, false, 0), null, null, false, false),
                    ("ocupado", new("a3", "Codex · Rodar script", "python scripts/migrate_db.py --apply", "Altera o banco local", true, 1), "Enviando…", null, false, true),
                    ("erro", new("a4", "Claude · Editar arquivo", "apply_patch CentralHabblaud.cs", null, false, 0), null, "T3 Code não respondeu a tempo.", true, true),
                };

                foreach (var modern in new[] { true, false })
                    foreach (var scale in new[] { 1f, 1.5f })
                        foreach (var logicalW in new[] { 1200, 480 })
                        {
                            Theme.Modern = modern;
                            bar.Fit(scale);
                            host.Width = (int)Math.Round(logicalW * scale);
                            host.BackColor = Theme.Modern ? Theme.ModernBg : Theme.Skin(Color.FromArgb(9, 11, 19));

                            foreach (var (tag, view, busy, note, err, arm) in cases)
                            {
                                bar.Put(view);
                                if (arm) bar.AdvanceWait(750);
                                if (busy is not null) bar.Busy(busy);
                                else if (note is not null) bar.Note(note, err);

                                host.PerformLayout();
                                using var bmp = new Bitmap(bar.Width, bar.Height);
                                bar.DrawToBitmap(bmp, new Rectangle(0, 0, bar.Width, bar.Height));
                                var file = $"barra-{tag}-{(modern ? "moderno" : "voxel")}-{logicalW}-{scale * 100:0}.png";
                                bmp.Save(Path.Combine(folder, file));

                                var bounds = bar.ButtonBoundsForTests;
                                var inside = bounds.Allow.Right <= bar.Width && bounds.Deny.Right <= bar.Width && bounds.Open.Right <= bar.Width
                                    && bounds.Allow.Bottom <= bar.Height && bounds.Open.Bottom <= bar.Height;
                                Check($"{file} ({bar.Width}x{bar.Height})", bar.Width == (int)Math.Round(logicalW * scale) && inside);
                            }
                        }
            }
            catch (Exception ex) { log.Add("FAIL " + ex); }
            finally { Theme.Modern = wasModern; }
            host.Close();
        };

        Application.Run(host);
        File.WriteAllLines(Path.Combine(folder, "barra.txt"), log);
        return log.Any(l => l.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
    }
}
