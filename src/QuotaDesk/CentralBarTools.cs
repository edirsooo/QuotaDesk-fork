using System.Diagnostics;
using System.Drawing.Drawing2D;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>"Atualizar T3": the pill beside the T3 icon, only while a newer T3 waits for a click.</summary>
internal sealed class T3UpdateButton : Control
{
    private float _s = 1;
    private bool _hot;
    private readonly ToolTip _tips = new() { InitialDelay = 250, AutoPopDelay = 9000 };
    private string _text = "Atualizar T3";

    internal T3UpdateButton()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        Visible = false;
    }

    internal string PillText => _text;

    internal void SetText(string text, string tip)
    {
        _text = text;
        AccessibleName = tip;
        _tips.SetToolTip(this, tip);
        Invalidate();
    }

    private Font PillFont => Theme.Font("mono", 9.5f * _s, FontStyle.Bold);

    internal void Fit(int left, int barHeight, float scale)
    {
        _s = scale;
        using var font = PillFont;
        var width = TextRenderer.MeasureText(_text, font).Width + (int)Math.Round(22 * scale);
        var bounds = new Rectangle(left + (int)Math.Round(2 * scale), 0, width, barHeight);
        if (bounds != Bounds) Bounds = bounds;
        Invalidate();
    }

    private bool _right;
    protected override void OnMouseDown(MouseEventArgs e) { _right = e.Button != MouseButtons.Left; base.OnMouseDown(e); }
    protected override void OnClick(EventArgs e) { if (_right) { _right = false; return; } base.OnClick(e); }
    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); return; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var h = (int)Math.Round(22 * _s);
        var box = new RectangleF(0.5f, (Height - h) / 2f, Width - 2, h);
        using var path = Theme.Rounded(box, h / 2f);
        using (var fill = new SolidBrush(_hot ? Color.FromArgb(255, 196, 92) : Color.FromArgb(240, 170, 60))) g.FillPath(fill, path);
        using var font = PillFont;
        TextRenderer.DrawText(g, _text, font, Rectangle.Round(box), Color.FromArgb(34, 26, 8), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues)
        {
            using var focus = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, _s)) { DashStyle = DashStyle.Dot };
            g.DrawPath(focus, path);
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) _tips.Dispose(); base.Dispose(disposing); }
}

/// <summary>
/// The Central's top bar as the user wants it: each tool can be on or off (right click on the bar's
/// icons or the divider, or the gear → "Ferramentas da barra"), the agentic AIs first (T3, Claude, Codex, Antigravity,
/// Orca, Habblaud), the divider, then the creative tools (Wispr Flow and the sites: Magnific, Higgsfield…). The choice is
/// saved (central.json: BarHidden); Orca starts off. Also here: the single "T3" tab and the T3 update notice.
/// </summary>
internal sealed partial class CentralForm
{
    internal const string AntigravityToolId = "antigravity", WisprToolId = "wispr";

    internal sealed record BarTool(string Id, string Name, string Tip, bool Creative = false);

    /// <summary>In the order they stand on the bar (the creative sites follow, from the Criativos choice).</summary>
    internal static readonly BarTool[] BarTools =
    [
        new(T3Id, "T3 Code", "Abre a aba do T3"),
        new(ClaudeWebId, "Claude (claude.ai)", "Chat do Claude no navegador"),
        new(ChatGptId, "Codex / ChatGPT (chatgpt.com)", "Chat do ChatGPT no navegador"),
        new(AntigravityToolId, "Antigravity (Gemini)", "Abre o aplicativo Antigravity"),
        new(OrcaId, "Orca", "Começa desligado; ligue aqui se quiser de volta"),
        new(HabblaudId, "Habblaud", "O agente que usa o navegador"),
        new(OpenBotId, "OpenBot (openbot.run)", "OpenBot no navegador, numa aba"),
        new(WisprToolId, "Wispr Flow", "Abre o aplicativo Wispr Flow", Creative: true),
    ];

    private AgentIconButton? _antigravityButton, _wisprButton;
    private T3UpdateButton? _updatePill;
    private T3Update.State _t3Update = T3Update.State.None;
    private System.Windows.Forms.Timer? _t3UpdateTimer;
    private readonly CancellationTokenSource _t3UpdateClosing = new();
    private bool _t3UpdateChecking, _t3UpdateRunning;

    internal static string AntigravityExe => Path.Combine(T3Update.Local, "Programs", "antigravity", "Antigravity.exe");
    internal static string WisprExe => Path.Combine(T3Update.Local, "WisprFlow", "Wispr Flow.exe");

    internal bool ToolOn(string id) => !_settings.BarHidden.Contains(id);

    internal bool ToolPresent(string id) => id switch
    {
        T3Id => HasT3,
        ClaudeWebId or ChatGptId or OpenBotId => UsesWebChats,
        AntigravityToolId => File.Exists(AntigravityExe),
        OrcaId => HasOrca,
        HabblaudId => HasHabblaud,
        WisprToolId => File.Exists(WisprExe),
        _ => false
    };

    internal void SetToolOn(string id, bool on)
    {
        if (BarTools.All(t => t.Id != id)) return;
        if (!_settings.ChangeNavigation(() =>
        {
            if (on) _settings.BarHidden.RemoveAll(x => x == id);
            else if (!_settings.BarHidden.Contains(id)) _settings.BarHidden.Add(id);
        })) { ReportBarProblem(); return; }
        ApplyBarTools();
    }

    private void ReportBarProblem() =>
        MessageBox.Show(this, CentralSettings.WriteProblem, "QuotaDesk · Central", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    /// <summary>Shows or hides each icon by the saved choice and arranges the bar again.</summary>
    internal void ApplyBarTools()
    {
        if (IsDisposed) return;
        if (_t3Button is not null) _t3Button.Visible = ToolOn(T3Id);
        if (_orcaButton is not null) _orcaButton.Visible = ToolOn(OrcaId);
        if (_claudeWebButton is not null) _claudeWebButton.Visible = ToolOn(ClaudeWebId);
        if (_chatGptButton is not null) _chatGptButton.Visible = ToolOn(ChatGptId);
        if (_openBotButton is not null) _openBotButton.Visible = ToolOn(OpenBotId);
        if (_antigravityButton is not null) _antigravityButton.Visible = ToolOn(AntigravityToolId);
        if (_wisprButton is not null) _wisprButton.Visible = ToolOn(WisprToolId);
        if (HasHabblaud) _habblaudButton.Visible = ToolOn(HabblaudId);
        if (IsHandleCreated) ArrangeTitleButtons();
    }

    private static readonly Dictionary<string, DateTime> LauncherSeen = new();
    private static readonly Dictionary<string, bool> LauncherUp = new();

    private static bool Running(string processName)
    {
        lock (LauncherSeen)
        {
            if (LauncherSeen.TryGetValue(processName, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(4)) return LauncherUp[processName];
            bool up;
            try { var all = Process.GetProcessesByName(processName); up = all.Length > 0; foreach (var p in all) p.Dispose(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { up = false; }
            LauncherSeen[processName] = DateTime.UtcNow;
            return LauncherUp[processName] = up;
        }
    }

    private void LaunchTool(string id)
    {
        var path = id == AntigravityToolId ? AntigravityExe : WisprExe;
        try
        {
            if (!File.Exists(path)) { MessageBox.Show(this, "O programa não foi encontrado neste computador.", "QuotaDesk · Ferramentas"); return; }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) })?.Dispose();
            lock (LauncherSeen) LauncherSeen.Clear();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        { MessageBox.Show(this, "Não foi possível abrir o programa: " + ex.Message, "QuotaDesk · Ferramentas"); }
    }

    private AgentIconButton MakeLauncher(string id, string title, Action<Graphics, RectangleF, float?, float> paint)
    {
        var button = new AgentIconButton(title, paint) { Launcher = true };
        button.Click += (_, _) => LaunchTool(id);
        button.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(id, button, e.Location); };
        Bar.Controls.Add(button);
        return button;
    }

    private void SetUpBarTools()
    {
        if (File.Exists(AntigravityExe))
            _antigravityButton = MakeLauncher(AntigravityToolId, "Antigravity", (g, box, gray, radius) => PaintWebChat(g, "antigravity", box, gray, radius));
        if (File.Exists(WisprExe))
            _wisprButton = MakeLauncher(WisprToolId, "Wispr Flow", (g, box, gray, radius) => PaintWebChat(g, WisprToolId, box, gray, radius));
        _updatePill = new T3UpdateButton();
        _updatePill.Click += (_, _) => _ = UpdateAllAsync();
        _updatePill.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowUpdateMenu(); };
        Bar.Controls.Add(_updatePill);
        if (_agentDivider is null && (_antigravityButton is not null || _wisprButton is not null))
        {
            _agentDivider = new TitleBarDivider();
            Bar.Controls.Add(_agentDivider);
        }
        if (_agentDivider is { } divider)
            divider.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu("", divider, e.Location); };
        FormClosed += (_, _) =>
        {
            _t3UpdateClosing.Cancel();
            _t3UpdateTimer?.Dispose();
        };
        ApplyBarTools();
        StartT3UpdateWatch();
    }

    /// <summary>Wispr Flow's own icon (its .ico), kept for the bar; null when it cannot be read.</summary>
    private static Image? WisprIcon()
    {
        try
        {
            var file = Path.Combine(T3Update.Local, "WisprFlow", "app.ico");
            if (!File.Exists(file)) file = WisprExe;
            using var icon = file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? new Icon(file, new Size(128, 128)) : Icon.ExtractAssociatedIcon(file);
            return icon?.ToBitmap();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }

    // ---------------------------------------------------------------- the menu: which tools are on the bar

    /// <summary>The checks of every tool of the bar (agentic AIs, then the creative ones), kept open while choosing.</summary>
    internal void FillBarTools(ToolStrip menu, ToolStripItemCollection items)
    {
        var tools = _settings.OrderedTools();
        items.Add(AppMenu.Heading(menu, "Assistentes"));
        foreach (var tool in tools.Where(t => !t.Creative && ToolPresent(t.Id))) items.Add(ToolCheck(menu, tool));
        if (_settings.BarOrder.Count > 0)
            items.Add(AppMenu.Item(menu, "Restaurar ordem dos ícones", () =>
            {
                if (_settings.ChangeNavigation(_settings.BarOrder.Clear)) ApplyBarTools(); else ReportBarProblem();
            }));
        items.Add(AppMenu.Separator());
        items.Add(AppMenu.Heading(menu, "Criativas (depois da divisória)"));
        foreach (var tool in tools.Where(t => t.Creative && ToolPresent(t.Id))) items.Add(ToolCheck(menu, tool));
        var sites = AppMenu.Submenu(menu, "Magnific, Higgsfield e demais sites");
        FillServices(sites.DropDown, sites.DropDownItems, central: true);
        items.Add(sites);
    }

    private ToolStripMenuItem ToolCheck(ToolStrip menu, BarTool tool)
    {
        ToolStripMenuItem item = null!;
        item = AppMenu.Check(menu, tool.Name, ToolOn(tool.Id), () => { SetToolOn(tool.Id, !ToolOn(tool.Id)); item.Checked = ToolOn(tool.Id); }, tool.Tip);
        item.Name = KeepOpen + "tool-" + tool.Id;
        return item;
    }

    /// <summary>The gear's submenu.</summary>
    internal ToolStripMenuItem BarToolsMenu(ToolStrip parent)
    {
        var sub = AppMenu.Submenu(parent, "Ferramentas da barra do topo");
        FillBarTools(sub.DropDown, sub.DropDownItems);
        KeepWhileChoosing(sub.DropDown);
        return sub;
    }

    // ---------------------------------------------------------------- one T3 tab

    internal bool SingleT3 => _settings.SingleT3 && UsesT3Mac;

    /// <summary>
    /// One "T3" tab: the Mac's page (T3 Connect shows this PC in it); the PC's own tab is parked, never closed. Off: both
    /// tabs again. Nothing is deleted either way.
    /// </summary>
    internal void SetSingleT3(bool on)
    {
        if (!UsesT3Mac) return;
        _settings.SingleT3 = on;
        if (!_settings.Volatile) _settings.Save();
        if (on)
        {
            // The Mac's tab first: hiding the only tab left would open a fallback "Nova aba".
            if (!IsAgentVisible(T3MacId)) SetAgentVisible(T3MacId, true);
            if (IsAgentVisible(T3Id)) SetAgentVisible(T3Id, false);
        }
        else
        {
            var wasCurrent = _current.Id;
            if (!IsAgentVisible(T3Id)) SetAgentVisible(T3Id, true);
            if (FindPage(wasCurrent) is { } back) Select(back);
        }
        if (FindPage(T3MacId) is { } mac) mac.Title = on ? "T3" : T3MacName;
        _strip.Invalidate();
        UpdateAgentIconStates();
    }

    /// <summary>The T3's own page where T3 Connect and the other environments are chosen.</summary>
    internal void OpenT3Environments()
    {
        if (!UsesT3Mac) return;
        if (!IsAgentVisible(T3MacId)) SetAgentVisible(T3MacId, true);
        if (FindPage(T3MacId) is not { } tab) return;
        Select(tab);
        if (tab.View?.CoreWebView2 is { } core)
            try { core.Navigate(new Uri(new Uri(T3MacUrl), "/settings/connections").AbsoluteUri); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UriFormatException) { }
    }

    private void AddT3Items(ContextMenuStrip menu, string id)
    {
        AddLiveTools(menu, id);
        // The T3 page in the Central's colours (while T3's own theme is "System") or left to T3.
        var follows = CentralT3Guide.Theme(_settings.T3Theme) == CentralT3Guide.Follow;
        menu.Items.Add(AppMenu.Check(menu, "Cores do T3 acompanham o QuotaDesk", follows, () => SetT3Theme(follows ? CentralT3Guide.Own : CentralT3Guide.Follow),
            "Ligado: o T3 usa o claro ou escuro da Central enquanto o tema dele estiver em Sistema. Desligado: o T3 decide"));
        if (!UsesT3Mac) return;
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Heading(menu, "Uma aba só para o T3"));
        var single = SingleT3;
        menu.Items.Add(AppMenu.Item(menu, single ? "Voltar às duas abas (T3 e T3 (este PC))" : "Usar uma aba só (T3 vê o Mac e o Pc)",
            () => SetSingleT3(!single),
            single ? "A aba do Pc volta ao lado da do Mac" : "Esconde a aba do Pc (a sessão continua viva); antes, entre no T3 Connect na aba T3"));
        menu.Items.Add(AppMenu.Item(menu, "Abrir Ambientes do T3 (entrar no T3 Connect)…", OpenT3Environments,
            "Abre Configurações → Conexões da aba T3: entre com a conta do T3 Connect para o PC aparecer ali"));
    }

    /// <summary>Saves the T3 colours choice and tells the open T3 pages at once; nothing changes when it cannot be saved.</summary>
    private void SetT3Theme(string theme)
    {
        var before = _settings.T3Theme;
        _settings.T3Theme = CentralT3Guide.Theme(theme);
        if (!_settings.Volatile && !_settings.Save()) { _settings.T3Theme = before; ReportBarProblem(); return; }
        ApplyT3Theme();
    }

    // ---------------------------------------------------------------- the update notice

    private void StartT3UpdateWatch()
    {
        if (_settings.Volatile) return;
        _t3UpdateTimer = new System.Windows.Forms.Timer { Interval = 6000 };
        _t3UpdateTimer.Tick += (_, _) =>
        {
            _t3UpdateTimer!.Interval = (int)TimeSpan.FromMinutes(30).TotalMilliseconds;
            _ = CheckT3UpdateAsync();
        };
        _t3UpdateTimer.Start();
    }

    internal async Task CheckT3UpdateAsync()
    {
        if (_t3UpdateChecking || _t3UpdateRunning || IsDisposed) return;
        _t3UpdateChecking = true;
        try
        {
            var state = await Task.Run(() => T3Update.CheckAsync(_t3UpdateClosing.Token));
            if (IsDisposed || !IsHandleCreated) return;
            _t3Update = state;
            ShowUpdatePill();
        }
        catch (OperationCanceledException) { }
        finally { _t3UpdateChecking = false; }
    }

    private void ShowUpdatePill()
    {
        if (_updatePill is null) return;
        var show = _t3Update.Any && ToolOn(T3Id);
        _updatePill.SetText("Atualizar T3", T3Update.Tip(_t3Update) + "\nClique: atualiza o PC e o Mac de uma vez (pede confirmação). Clique direito: escolher um só.");
        if (_updatePill.Visible != show) { _updatePill.Visible = show; ArrangeTitleButtons(); }
        else if (show) ArrangeTitleButtons();
    }

    private void ShowUpdateMenu()
    {
        _agentIconMenu?.Dispose();
        var menu = _agentIconMenu = AppMenu.Create(_s);
        menu.Items.Add(AppMenu.Heading(menu, "Atualização do T3 " + (_t3Update.Latest?.ToString() ?? "")));
        if (_t3UpdateRunning) { menu.Items.Add(AppMenu.Item(menu, "Atualizando agora…", null, dim: true)); }
        else
        {
            if (_t3Update.PcReady && _t3Update.MacReady)
                menu.Items.Add(AppMenu.Item(menu, "Atualizar os dois (PC e Mac)", () => BeginInvoke(() => _ = UpdateAllAsync()),
                    "Primeiro o Mac, depois o PC; uma pergunta só."));
            if (_t3Update.PcReady)
                menu.Items.Add(AppMenu.Item(menu, $"T3 do PC: instalar a {_t3Update.Downloaded} (fecha e reabre o T3 Code)", () => BeginInvoke(() => _ = UpdatePcAsync()),
                    $"Hoje na {_t3Update.Installed}. A versão nova já foi baixada pelo T3."));
            if (_t3Update.MacReady)
                menu.Items.Add(AppMenu.Item(menu, $"T3 do Mac: atualizar para a {_t3Update.Latest} (reinicia o serviço do Mac)", () => BeginInvoke(() => _ = UpdateMacAsync()),
                    $"Hoje na {_t3Update.Mac}. Usa o 't3 update' do próprio T3, pelo SSH."));
            menu.Items.Add(AppMenu.Item(menu, "Conferir de novo", () => _ = CheckT3UpdateAsync()));
        }
        menu.Show(_updatePill!, new Point(0, _updatePill!.Height));
    }

    private bool ConfirmUpdate(string what, string effect)
    {
        var busy = AllPages.Any(Occupied);
        var text = $"{what}\n\n{effect}" + (busy ? "\n\nHá conversa respondendo agora na Central: ela será interrompida." : "") + "\n\nContinuar?";
        return MessageBox.Show(this, text, "QuotaDesk · Atualizar o T3", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void Say(string text) { if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { _updatePill?.SetText(text, text); ArrangeTitleButtons(); }); }

    private const string UpdateTitle = "QuotaDesk · Atualizar o T3";
    private const string PcEffect = "O T3 Code será fechado e aberto de novo (as conversas que estiverem rodando nele são interrompidas e voltam a ser lidas depois).";
    private const string MacEffect = "O serviço do T3 no Mac reinicia: as sessões que estiverem rodando lá são interrompidas e voltam depois. A aba T3 reconecta sozinha.";

    /// <summary>Installs on this PC, no questions (the callers ask). Null = cancelled because the Central is closing.</summary>
    private async Task<(bool Ok, string Message)?> RunPcCoreAsync()
    {
        _t3UpdateRunning = true;
        try
        {
            var result = await Task.Run(() => T3Update.InstallPcAsync(Say, _t3UpdateClosing.Token));
            if (result.Ok && !IsDisposed) { await Task.Delay(8000); if (!IsDisposed) _ = _t3Host?.ConnectAsync(quiet: true); }
            return result;
        }
        catch (OperationCanceledException) { return null; }
        finally { _t3UpdateRunning = false; }
    }

    private async Task<(bool Ok, string Message)?> RunMacCoreAsync()
    {
        _t3UpdateRunning = true;
        try { return await Task.Run(() => T3Update.UpdateMacAsync(Say, _t3UpdateClosing.Token)); }
        catch (OperationCanceledException) { return null; }
        finally { _t3UpdateRunning = false; }
    }

    private async Task FinishUpdateAsync(bool ok, string message)
    {
        if (IsDisposed) return;
        await CheckT3UpdateAsync();
        MessageBox.Show(this, message, UpdateTitle, MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private async Task UpdatePcAsync()
    {
        if (_t3UpdateRunning || !_t3Update.PcReady) return;
        if (!ConfirmUpdate($"Instalar o T3 {_t3Update.Downloaded} neste PC?", PcEffect)) return;
        if (await RunPcCoreAsync() is { } r) await FinishUpdateAsync(r.Ok, r.Message);
    }

    private async Task UpdateMacAsync()
    {
        if (_t3UpdateRunning || !_t3Update.MacReady) return;
        if (!ConfirmUpdate($"Atualizar o T3 do Mac para a {_t3Update.Latest}?", MacEffect)) return;
        if (await RunMacCoreAsync() is { } r) await FinishUpdateAsync(r.Ok, r.Message);
    }

    /// <summary>"um botão só": the pill's click updates everything that waits (PC and Mac), one question, one answer.</summary>
    private async Task UpdateAllAsync()
    {
        if (_t3UpdateRunning) return;
        var (pc, mac) = (_t3Update.PcReady, _t3Update.MacReady);
        if (pc && !mac) { await UpdatePcAsync(); return; }
        if (mac && !pc) { await UpdateMacAsync(); return; }
        if (!pc) return;
        if (!ConfirmUpdate($"Atualizar o T3 do PC ({_t3Update.Installed} → {_t3Update.Downloaded}) e do Mac ({_t3Update.Mac} → {_t3Update.Latest})?",
                PcEffect + "\n\n" + MacEffect)) return;
        var lines = new List<string>();
        var allOk = true;
        if (await RunMacCoreAsync() is not { } m) return;
        (allOk, lines) = (m.Ok, [m.Message]);
        if (await RunPcCoreAsync() is not { } p) return;
        allOk &= p.Ok;
        lines.Add(p.Message);
        await FinishUpdateAsync(allOk, string.Join("\n\n", lines));
    }

    // ---------------------------------------------------------------- checks (pure)

    internal static IEnumerable<(string Name, bool Ok)> BarToolChecks()
    {
        var groups = BarTools.Select(t => t.Creative).ToList();
        yield return ("Barra: ferramentas sem repetição", BarTools.Select(t => t.Id).Distinct().Count() == BarTools.Length);
        yield return ("Barra: IA agêntica vem antes das criativas", groups.IndexOf(true) > groups.LastIndexOf(false));
        yield return ("Barra: T3, Claude, Codex e Antigravity abrem o grupo, nessa ordem",
            BarTools.Take(4).Select(t => t.Id).SequenceEqual([T3Id, ClaudeWebId, ChatGptId, AntigravityToolId]));
        yield return ("Barra: Wispr Flow é das criativas", BarTools.Any(t => t.Id == WisprToolId && t.Creative));
        var ids = BarTools.Select(t => t.Id).ToList();
        yield return ("Barra: OpenBot logo depois do Habblaud, como aba de site que guarda a sessão",
            ids.IndexOf(OpenBotId) == ids.IndexOf(HabblaudId) + 1 && IsTopAgentId(OpenBotId) && IsParkable(OpenBotId) && OpenBotChoice.Url == "https://openbot.run/app");
        var fresh = new CentralSettings { Volatile = true };
        var first = fresh.ApplyBarDefaults();
        yield return ("Barra: Orca, Antigravity e Wispr começam desligados, e só uma vez",
            first && fresh.BarHidden.SequenceEqual([OrcaId, AntigravityToolId, WisprToolId]) && fresh.HiddenTabs.Contains(OrcaId) && !fresh.ApplyBarDefaults());
        var older = new CentralSettings { Volatile = true, BarDefaultsApplied = true, BarHidden = [OrcaId] };
        yield return ("Barra: quem já tinha a barra perde Antigravity e Wispr uma vez",
            older.ApplyBarDefaults() && older.BarHidden.SequenceEqual([OrcaId, AntigravityToolId, WisprToolId]) && !older.ApplyBarDefaults());
        fresh.BarHidden.Clear();
        yield return ("Barra: ligar de novo não é desfeito na próxima abertura", !fresh.ApplyBarDefaults() && fresh.BarHidden.Count == 0);
        var json = System.Text.Json.JsonSerializer.Serialize(new CentralSettings { BarHidden = [WisprToolId], BarDefaultsApplied = true, SingleT3 = true });
        var back = CentralSettings.FromJson(json);
        yield return ("Barra: a escolha é salva e lida de volta", back.BarHidden.SequenceEqual([WisprToolId]) && back.BarDefaultsApplied && back.SingleT3);
        yield return ("Barra: arquivo antigo sem a escolha abre com lista vazia", CentralSettings.FromJson("{}").BarHidden is { Count: 0 });
    }
}
