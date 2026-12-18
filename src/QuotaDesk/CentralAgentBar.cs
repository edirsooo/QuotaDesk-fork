using System.Drawing.Drawing2D;

namespace AIUsageMonitor;

/// <summary>
/// Square title-bar dock button for one of the local coding agents (T3 Code, Orca).
/// Matches <see cref="HabblaudButton"/> and <see cref="CreativeShelf"/> visually: color + bottom dot when its tab
/// is visible in the strip, highlight ring when currently selected, and dimmed monochrome when hidden (with the
/// live session preserved underneath).
/// </summary>
internal sealed class AgentIconButton : Control
{
    private readonly string _title;
    private readonly Action<Graphics, RectangleF, float?, float> _paint;
    private readonly ToolTip _tips = new() { InitialDelay = 300, ReshowDelay = 80, AutoPopDelay = 8000 };
    private bool _open, _front, _hasSession, _hot;
    private int _tile = 26;
    private float _s = 1;
    private string _tip = "";

    /// <summary>A program that is opened (Antigravity, Wispr Flow), not a tab: the tip says so.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Launcher { get; init; }

    internal AgentIconButton(string title, Action<Graphics, RectangleF, float?, float> paint)
    {
        _title = title;
        _paint = paint;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        SetState(open: false, front: false, hasSession: false);
    }

    internal static int WidthFor(float scale) => (int)Math.Round(34 * scale);

    internal string TipForTests => _tip;
    internal bool OpenForTests => _open;
    internal bool FrontForTests => _front;
    internal bool SessionForTests => _hasSession;

    internal void Fit(int left, int barHeight, float scale)
    {
        var tile = (int)Math.Round(26 * scale);
        var bounds = new Rectangle(left, 0, WidthFor(scale), barHeight);
        if (tile == _tile && Math.Abs(scale - _s) < 0.001f && bounds == Bounds) return;
        (_s, _tile) = (scale, tile);
        Bounds = bounds;
        Invalidate();
    }

    internal void SetState(bool open, bool front, bool hasSession)
    {
        var tip = Launcher ? _title + (open ? " · aberto (clique para trazer à frente)" : " · clique para abrir") : _title + (open
            ? " · aba visível (clique para ocultar mantendo a sessão)"
            : hasSession
                ? " · oculta (sessão ativa · clique para mostrar)"
                : " · clique para mostrar a aba");
        if (tip == _tip && open == _open && front == _front && hasSession == _hasSession) return;
        (_open, _front, _hasSession, _tip) = (open, front, hasSession, tip);
        AccessibleName = tip;
        _tips.SetToolTip(this, tip);
        Invalidate();
    }

    // The right click only opens the menu: it never also hides or shows the tab.
    private bool _right;
    protected override void OnMouseDown(MouseEventArgs e) { _right = e.Button != MouseButtons.Left; base.OnMouseDown(e); }
    protected override void OnClick(EventArgs e) { if (_right) { _right = false; return; } base.OnClick(e); }
    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var box = new RectangleF((float)Math.Round(4 * _s) + 0.5f, (Height - _tile) / 2f, _tile - 1, _tile - 1);
        var radius = _tile * 0.28f;
        _paint(g, box, _open ? null : _hot ? 0.9f : 0.62f, radius);
        using var tile = Theme.Rounded(box, radius);
        if (_front)
        {
            using var edge = new Pen(Color.FromArgb(235, 240, 242, 246), Math.Max(1.4f, 1.5f * _s));
            using var ring = Theme.Rounded(RectangleF.Inflate(box, 2 * _s, 2 * _s), radius + 2 * _s);
            g.DrawPath(edge, ring);
        }
        else if (_hot)
        {
            using var edge = new Pen(Color.FromArgb(140, 200, 206, 222), Math.Max(1f, _s));
            g.DrawPath(edge, tile);
        }
        if (_open)
        {
            var dot = 3.2f * _s;
            using var fill = new SolidBrush(Color.FromArgb(235, 240, 242, 246));
            g.FillEllipse(fill, box.X + box.Width / 2f - dot / 2f, Math.Min(Height - dot - 1, box.Bottom + 3.5f * _s), dot, dot);
        }
        if (Focused && ShowFocusCues)
        {
            using var focus = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, _s)) { DashStyle = DashStyle.Dot };
            using var ring = Theme.Rounded(RectangleF.Inflate(box, 2.5f, 2.5f), radius + 2);
            g.DrawPath(focus, ring);
        }
    }
}

/// <summary>Subtle vertical divider separating the T3 / Orca / Habblaud dock from creative tools.</summary>
internal sealed class TitleBarDivider : Control
{
    private float _s = 1;

    internal TitleBarDivider()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = false;
        AccessibleRole = AccessibleRole.Separator;
    }

    internal void Fit(int left, int barHeight, float scale)
    {
        var w = Math.Max(6, (int)Math.Round(10 * scale));
        var bounds = new Rectangle(left, 0, w, barHeight);
        if (Math.Abs(scale - _s) < 0.001f && bounds == Bounds) return;
        _s = scale;
        Bounds = bounds;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var h = 18f * _s;
        var y = (Height - h) / 2f;
        var x = Width / 2f;
        using var pen = new Pen(Theme.Modern ? Color.FromArgb(72, 220, 224, 234) : Theme.Skin(Color.FromArgb(115, 82, 96, 134)), Math.Max(1f, 1.2f * _s))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(pen, x, y, x, y + h);
    }
}

internal sealed partial class CentralForm
{
    private AgentIconButton? _t3Button;
    private AgentIconButton? _orcaButton;
    private AgentIconButton? _claudeWebButton, _chatGptButton, _openBotButton;
    private TitleBarDivider? _agentDivider;

    // claude.ai and chatgpt.com as fixed tabs, right after Habblaud, to use only the web chat.
    // Sign-in stays with him, in the shared browser profile. A hidden page is parked (kept alive), not thrown away.
    public const string ClaudeWebId = "claudeai";
    public const string ChatGptId = "chatgpt";
    private static readonly CentralTabChoice ClaudeWebChoice = new(ClaudeWebId, "Claude", Theme.Orange, "https://claude.ai/");
    private static readonly CentralTabChoice ChatGptChoice = new(ChatGptId, "ChatGPT", Color.FromArgb(236, 238, 242), "https://chatgpt.com/");
    // OpenBot's web app (openbot.run/app) as one more fixed tab, right after Habblaud; sign-in is his.
    public const string OpenBotId = "openbot";
    private static readonly CentralTabChoice OpenBotChoice = new(OpenBotId, "OpenBot", Color.FromArgb(212, 172, 242), "https://openbot.run/app");
    internal static readonly CentralTabChoice[] WebChatChoices = [ClaudeWebChoice, ChatGptChoice, OpenBotChoice];
    internal static bool IsWebChatId(string id) => id is ClaudeWebId or ChatGptId or OpenBotId;
    private readonly Dictionary<string, CentralTab> _hiddenPages = new(StringComparer.Ordinal);
    private bool UsesWebChats => !_settings.Volatile || _settings.OfflinePreview;
    private static bool IsParkable(string id) => id is T3MacId || IsWebChatId(id);

    private static Image? _openBotLogo;
    private static bool _openBotLooked;

    /// <summary>OpenBot's own tile (lilac with its two eyes), from the installed app; drawn by hand when it is not installed.</summary>
    internal static void PaintOpenBot(Graphics g, RectangleF box, float? gray, float radius)
    {
        if (!_openBotLooked)
        {
            _openBotLooked = true;
            try
            {
                var file = Path.Combine(T3Update.Local, "Programs", "OpenBot", "resources", "icons", "icon-production.png");
                if (File.Exists(file))
                {
                    using var source = Image.FromFile(file);
                    var made = new Bitmap(128, 128, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var tg = Graphics.FromImage(made)) { tg.InterpolationMode = InterpolationMode.HighQualityBicubic; tg.DrawImage(source, new Rectangle(0, 0, 128, 128)); }
                    _openBotLogo = made;
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or UnauthorizedAccessException) { _openBotLogo = null; }
        }
        if (_openBotLogo is { } logo) { CreativeLogos.DrawRounded(g, logo, box, radius, gray); return; }
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var tile = Theme.Rounded(box, radius))
        using (var fill = new SolidBrush(gray is null ? Color.FromArgb(212, 172, 242) : Color.FromArgb(150, 150, 156))) g.FillPath(fill, tile);
        var eye = box.Width * 0.22f;
        using (var ink = new SolidBrush(Color.FromArgb(6, 4, 10)))
        {
            g.FillEllipse(ink, box.X + box.Width * 0.18f, box.Y + box.Height * 0.36f, eye, eye);
            g.FillEllipse(ink, box.Right - box.Width * 0.18f - eye, box.Y + box.Height * 0.36f, eye, eye);
        }
        g.Restore(state);
    }

    private static readonly Dictionary<string, Image> WebChatTiles = new(StringComparer.Ordinal);

    /// <summary>The logo on its white tile, drawn like the other icons on top: in colour when the tab is shown,
    /// dimmed black and white when it is not.</summary>
    private static void PaintWebChat(Graphics g, string logoId, RectangleF box, float? gray, float radius)
    {
        Image? tile;
        lock (WebChatTiles)
        {
            if (!WebChatTiles.TryGetValue(logoId, out tile))
            {
                if ((logoId == WisprToolId ? WisprIcon() : MonitorForm.LogoFor(logoId)) is not { } logo) return;
                var made = new Bitmap(128, 128, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var tg = Graphics.FromImage(made))
                {
                    tg.Clear(Color.FromArgb(248, 248, 248));
                    tg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    tg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    tg.DrawImage(logo, new Rectangle(14, 14, 100, 100));
                }
                WebChatTiles[logoId] = tile = made;
            }
        }
        CreativeLogos.DrawRounded(g, tile, box, radius, gray);
    }
    private ContextMenuStrip? _agentIconMenu;
    private bool _hasOrcaAtStart;

    private bool HasT3 => _settings.T3Adopted || FindPage(T3Id) is not null;
    private bool HasOrca => _orcaButton is not null || _hasOrcaAtStart || CentralSettings.OrcaInstalled() || FindPage(OrcaId) is not null;

    internal AgentIconButton? T3Tile => _t3Button;
    internal AgentIconButton? OrcaTile => _orcaButton;
    internal TitleBarDivider? AgentDividerForTests => _agentDivider;

    private void SetUpAgentBar()
    {
        _hasOrcaAtStart = CentralSettings.OrcaInstalled();
        if (HasT3)
        {
            _t3Button = new AgentIconButton("T3 Code", (g, box, gray, radius) => CentralT3Host.PaintIcon(g, box, gray, radius));
            _t3Button.Click += (_, _) => ToggleAgentTab(T3ButtonId);
            _t3Button.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(T3ButtonId, _t3Button, e.Location); };
            Bar.Controls.Add(_t3Button);
        }
        if (HasOrca)
        {
            _orcaButton = new AgentIconButton("Orca", (g, box, gray, radius) => CentralOrcaHost.PaintIcon(g, box, gray, radius));
            _orcaButton.Click += (_, _) => ToggleAgentTab(OrcaId);
            _orcaButton.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(OrcaId, _orcaButton, e.Location); };
            Bar.Controls.Add(_orcaButton);
        }
        if (UsesWebChats)
        {
            _claudeWebButton = new AgentIconButton("Claude (claude.ai)", (g, box, gray, radius) => PaintWebChat(g, "claude", box, gray, radius));
            _claudeWebButton.Click += (_, _) => ToggleAgentTab(ClaudeWebId);
            _claudeWebButton.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(ClaudeWebId, _claudeWebButton, e.Location); };
            Bar.Controls.Add(_claudeWebButton);
            _chatGptButton = new AgentIconButton("ChatGPT (chatgpt.com)", (g, box, gray, radius) => PaintWebChat(g, "codex", box, gray, radius));
            _chatGptButton.Click += (_, _) => ToggleAgentTab(ChatGptId);
            _chatGptButton.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(ChatGptId, _chatGptButton, e.Location); };
            Bar.Controls.Add(_chatGptButton);
            _openBotButton = new AgentIconButton("OpenBot (openbot.run)", (g, box, gray, radius) => PaintOpenBot(g, box, gray, radius));
            _openBotButton.Click += (_, _) => ToggleAgentTab(OpenBotId);
            _openBotButton.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(OpenBotId, _openBotButton, e.Location); };
            Bar.Controls.Add(_openBotButton);
        }
        if (HasT3 || HasOrca || HasHabblaud || UsesWebChats)
        {
            _agentDivider = new TitleBarDivider();
            Bar.Controls.Add(_agentDivider);
        }
        SetUpBarTools();
        FormClosed += (_, _) =>
        {
            _agentIconMenu?.Dispose(); _agentIconMenu = null;
            foreach (var parked in _hiddenPages.Values)
                try { parked.View?.Dispose(); parked.View = null; } catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
            _hiddenPages.Clear();
        };
        UpdateAgentIconStates();
    }

    internal void SyncAgentDividerVisibility()
    {
        if (_agentDivider is null) return;
        _agentDivider.Visible = AnyAgentIcon() && ((_shelf?.Visible ?? false) || _wisprButton is { Visible: true });
    }

    private IEnumerable<(string Id, Control Icon)> OrderedAgentIcons()
    {
        foreach (var tool in _settings.OrderedTools())
        {
            Control? icon = tool.Id switch
            {
                T3Id => _t3Button,
                ClaudeWebId => _claudeWebButton,
                ChatGptId => _chatGptButton,
                OpenBotId => _openBotButton,
                AntigravityToolId => _antigravityButton,
                OrcaId => _orcaButton,
                HabblaudId when HasHabblaud => _habblaudButton,
                _ => null
            };
            if (icon is not null) yield return (tool.Id, icon);
        }
    }

    /// <summary>Restore icons in their chosen order when space returns. A small window never changes the saved list.</summary>
    private int ArrangeAgentIcons(int startX, int barHeight, float scale)
    {
        var x = startX;
        var any = false;
        var limit = TitleToolsRight - Px(12);
        var shelfNeeds = _shelf is not null && TopSites.Length > 0 ? (int)Math.Round(20 * scale) : 0;
        var agentLimit = limit - shelfNeeds - (shelfNeeds > 0 || _wisprButton != null && ToolOn(WisprToolId) ? Px(14) : 0);
        var icons = OrderedAgentIcons().ToArray();
        int WidthOf(Control icon) => icon is HabblaudButton ? HabblaudButton.WidthFor(scale) : AgentIconButton.WidthFor(scale);
        var remaining = icons.Where(t => ToolOn(t.Id)).Sum(t => WidthOf(t.Icon));
        var showUpdate = false;
        foreach (var (id, icon) in icons)
        {
            var enabled = ToolOn(id);
            if (enabled) remaining -= WidthOf(icon);
            var fits = enabled && x + WidthOf(icon) <= agentLimit;
            icon.Visible = fits;
            if (!fits) continue;
            switch (icon)
            {
                case AgentIconButton agent: agent.Fit(x, barHeight, scale); break;
                case HabblaudButton hab: hab.Fit(x, barHeight, scale); break;
            }
            x = icon.Right;
            any = true;
            if (id == T3Id && _t3Update.Any && _updatePill is { } pill)
            {
                pill.Fit(x, barHeight, scale);
                showUpdate = pill.Right + remaining <= agentLimit;
                if (showUpdate) x = pill.Right;
            }
        }
        if (_updatePill != null) _updatePill.Visible = showUpdate;
        var beforeDivider = x;
        if (_agentDivider is not null && any)
        {
            _agentDivider.Fit(x, barHeight, scale);
            x = _agentDivider.Right + Px(4);
        }
        // The creative tools: Wispr Flow first, then the sites (the shelf). (CEN-01): nothing goes behind
        // the window's own buttons. In a narrow window Wispr steps out first, and the shelf keeps at least the room
        // of its "…" (with every site in it) instead of a zero-width row.
        if (_wisprButton is { } wispr)
        {
            var show = ToolOn(WisprToolId);
            if (show)
            {
                wispr.Fit(x, barHeight, scale);
                show = wispr.Right + shelfNeeds <= limit;
            }
            wispr.Visible = show;
            if (show) x = wispr.Right;
        }
        if (_agentDivider is not null)
        {
            _agentDivider.Visible = any && ((_shelf?.Visible ?? false) || _wisprButton is { Visible: true } || shelfNeeds > 0);
            if (!_agentDivider.Visible) x = beforeDivider;
        }
        return x;
    }

    private bool AnyAgentIcon() =>
        new Control?[] { _t3Button, _claudeWebButton, _chatGptButton, _antigravityButton, _orcaButton, HasHabblaud ? _habblaudButton : null, _openBotButton }.Any(c => c is { Visible: true });

    private void UpdateAgentIconStates()
    {
        if (IsDisposed) return;
        _t3Button?.SetState(IsAgentVisible(T3ButtonId), _current.Id == T3ButtonId, HasAgentSession(T3ButtonId));
        _orcaButton?.SetState(IsAgentVisible(OrcaId), _current.IsOrca, _orcaHost?.ViewForTests is not null);
        _claudeWebButton?.SetState(IsAgentVisible(ClaudeWebId), _current.Id == ClaudeWebId, HasAgentSession(ClaudeWebId));
        _chatGptButton?.SetState(IsAgentVisible(ChatGptId), _current.Id == ChatGptId, HasAgentSession(ChatGptId));
        _openBotButton?.SetState(IsAgentVisible(OpenBotId), _current.Id == OpenBotId, HasAgentSession(OpenBotId));
        _antigravityButton?.SetState(Running("Antigravity"), false, false);
        _wisprButton?.SetState(Running("Wispr Flow"), false, false);
    }

    /// <summary>The T3 icon opens the Mac's T3 when it opens; otherwise (no address, a notice only, a check) the local one.</summary>
    private string T3ButtonId => UsesT3Mac ? T3MacId : T3Id;

    internal static bool IsTopAgentId(string id) => id is T3Id or T3MacId or OrcaId or HabblaudId || IsWebChatId(id);

    internal bool IsAgentVisible(string id) => FindPage(id) is not null;

    internal bool HasAgentSession(string id) => id switch
    {
        T3Id => _t3Host?.ViewForTests is not null,
        T3MacId or ClaudeWebId or ChatGptId or OpenBotId => (FindPage(id) ?? _hiddenPages.GetValueOrDefault(id))?.View is not null,
        OrcaId => _orcaHost?.ViewForTests is not null,
        HabblaudId => _habblaud is { HasPage: true },
        _ => false
    };

    /// <summary>Same for every icon on top (T3, Orca, Habblaud, Claude, ChatGPT): one click hides the tab, the next brings it back.</summary>
    internal void ToggleAgentTab(string id) => SetAgentVisible(id, !IsAgentVisible(id));

    /// <summary>
    /// Shows or hides T3 Code, Orca or Habblaud in the tab strip without closing its underlying host/WebView
    /// session. When shown back, the tab returns to its ordered T3 → Orca → Habblaud position.
    /// </summary>
    internal void SetAgentVisible(string id, bool visible)
    {
        if (!IsTopAgentId(id)) return;
        if (visible)
        {
            if (id == HabblaudId && !HasHabblaud) return;
            if (id == OrcaId && !HasOrca) return;
            if (id is T3Id or T3MacId && !HasT3) return;
            if (id == T3MacId && !HasT3MacTab) { ExplainT3Mac(); return; }
            if (IsWebChatId(id) && !UsesWebChats) return;
            if (id is T3Id or T3MacId or OrcaId && _settings.HiddenTabs.RemoveAll(h => h == id) > 0 && !_settings.Volatile)
                _settings.Save();
            if (FindPage(id) is { } existing)
            {
                Select(existing);
                UpdateAgentIconStates();
                return;
            }
            CentralTab tab;
            if (id == HabblaudId) tab = AddHabblaudTab();
            else if (IsWebChatId(id))
            {
                // Right after the T3 / Orca / Habblaud tabs, Claude, ChatGPT, OpenBot; a parked page comes back as it was.
                tab = _hiddenPages.Remove(id, out var parked) ? parked
                    : CreateTab(id switch { ClaudeWebId => ClaudeWebChoice, ChatGptId => ChatGptChoice, _ => OpenBotChoice });
                _tabs.Insert(SlotFor(id), tab);
                _strip.Arrange();
            }
            else if (id == T3MacId && _hiddenPages.Remove(id, out var parkedMac))
            {
                tab = parkedMac;
                _tabs.Insert(_tabs.FindIndex(t => t.IsT3) is var at and >= 0 ? at : SlotFor(T3Id), tab);
                _strip.Arrange();
            }
            else
            {
                var choice = id == T3MacId ? T3MacChoice : id == T3Id ? LocalT3Choice : FixedTabs.First(f => f.Id == id);
                tab = CreateTab(choice);
                // T3 Mac goes right before T3 (este PC) (or where T3 would be).
                _tabs.Insert(id == T3MacId ? (_tabs.FindIndex(t => t.IsT3) is var localPc and >= 0 ? localPc : SlotFor(T3Id)) : SlotFor(id), tab);
                _strip.Arrange();
            }
            Select(tab);
            UpdateAgentIconStates();
            return;
        }

        if (FindPage(id) is not { } open)
        {
            UpdateAgentIconStates();
            return;
        }
        if (id is T3Id or T3MacId or OrcaId && !_settings.HiddenTabs.Contains(id))
        {
            _settings.HiddenTabs.Add(id);
            if (!_settings.Volatile) _settings.Save();
        }
        // Never leave the tab strip empty if the user hides the only open agent tab.
        if (_tabs.Count == 1)
        {
            var fallback = NewSiteTab(BrowserTestFolder is not null ? "about:blank" : HomeUrl);
            _tabs.Add(fallback);
        }
        CentralTab? next = null;
        if (ReferenceEquals(_current, open))
        {
            if (open.IsHabblaud && HabblaudReturn() is { } hr && !ReferenceEquals(hr, open) && _tabs.Contains(hr))
                next = hr;
            else
                next = _tabs.FirstOrDefault(t => !ReferenceEquals(t, open) && !t.IsHabblaud)
                    ?? _tabs.FirstOrDefault(t => !ReferenceEquals(t, open));
        }
        _tabs.Remove(open);
        if (IsParkable(id) && open.View is { } parkedView)
        {
            // Out of the row but alive (its sign-in and the conversation on screen stay); out of sight too.
            parkedView.Visible = false;
            _hiddenPages[id] = open;
        }
        else
        {
            var oldIcon = open.Icon;
            open.Icon = null;
            oldIcon?.Dispose();
        }
        if (next is not null) Select(next);
        else
        {
            _strip.Arrange();
            UpdateAgentIconStates();
            PaintHabblaud();
        }
    }

    private void ShowAgentIconMenu(string id, Control owner, Point at)
    {
        _agentIconMenu?.Dispose();
        var menu = AppMenu.Create(_s);
        if (id is AntigravityToolId or WisprToolId)
        {
            menu.Items.Add(AppMenu.Heading(menu, id == WisprToolId ? "Wispr Flow" : "Antigravity"));
            menu.Items.Add(AppMenu.Item(menu, "Abrir o programa", () => LaunchTool(id)));
        }
        else if (IsTopAgentId(id))
        {
            var label = id switch { T3Id => HasT3MacTab ? CentralT3Guide.LocalName : "T3 Code", T3MacId => SingleT3 ? "T3" : T3MacName, OrcaId => "Orca", ClaudeWebId => "Claude (claude.ai)", ChatGptId => "ChatGPT (chatgpt.com)", OpenBotId => "OpenBot (openbot.run)", _ => "Habblaud" };
            menu.Items.Add(AppMenu.Heading(menu, label));
            var shown = IsAgentVisible(id);
            menu.Items.Add(AppMenu.Item(menu, shown ? "Ocultar aba (manter sessão)" : "Mostrar aba",
                () => SetAgentVisible(id, !shown),
                "Mantém a página e a sessão abertas em segundo plano"));
            if (id == T3MacId)
            {
                var localPc = IsAgentVisible(T3Id);
                menu.Items.Add(AppMenu.Item(menu, localPc ? "Ocultar " + CentralT3Guide.LocalName : "Mostrar " + CentralT3Guide.LocalName,
                    () => SetAgentVisible(T3Id, !localPc), "O T3 que roda neste computador, numa aba ao lado"));
            }
            if (id is T3Id or T3MacId) AddT3Items(menu, id);
        }
        var moving = id == T3MacId ? T3Id : id;
        var shownTools = OrderedAgentIcons().Where(t => ToolOn(t.Id)).Select(t => t.Id).ToList();
        var index = shownTools.IndexOf(moving);
        if (index >= 0 && shownTools.Count > 1)
        {
            menu.Items.Add(AppMenu.Separator());
            void MoveTo(string neighbor)
            {
                if (_settings.MoveTool(moving, neighbor)) ApplyBarTools(); else ReportBarProblem();
            }
            if (index > 0) menu.Items.Add(AppMenu.Item(menu, "Mover para a esquerda", () => MoveTo(shownTools[index - 1])));
            if (index + 1 < shownTools.Count) menu.Items.Add(AppMenu.Item(menu, "Mover para a direita", () => MoveTo(shownTools[index + 1])));
        }
        // the bar is editable: every tool on or off, from any icon, the divider or the gear.
        if (menu.Items.Count > 0) menu.Items.Add(AppMenu.Separator());
        FillBarTools(menu, menu.Items);
        KeepWhileChoosing(menu);
        _agentIconMenu = menu;
        menu.Show(owner, at);
    }

    /// <summary>Verifies the chosen order, divider and available space before the library.</summary>
    internal bool AgentsGroupInRow
    {
        get
        {
            var icons = OrderedAgentIcons().Select(t => t.Icon).Where(c => c.Visible).ToArray();
            if (icons.Length == 0) return true;
            if (icons[0].Left < Bar.TitleEnd()) return false;
            for (var i = 1; i < icons.Length; i++)
                if (icons[i].Left < icons[i - 1].Right) return false;
            var groupRight = icons[^1].Right;
            if (_agentDivider is { Visible: true } div)
            {
                if (div.Left < groupRight) return false;
                if (_shelf is { Visible: true } shelf && shelf.Left < div.Right) return false;
            }
            if (_shelf is { Visible: true } cr && cr.Right > TitleToolsRight) return false;
            return true;
        }
    }
}
