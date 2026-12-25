using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// "Créditos e contas": the app's dark window. Services on the left with a short state; on the right the
/// chosen one's balance and renewal, where the figures came from and when, and the one action that fits its state.
/// The manual cycle stays folded under "Ajustar ciclo" and shows only the fields the service actually uses.
/// Every measure below is in logical pixels times the monitor's factor (<see cref="Px"/>).
/// </summary>
internal sealed class CreditsDialog : DarkForm
{
    /// <summary>Previews: the scale of another monitor without moving the window there.</summary>
    internal static float? ForcedScale;
    private float F { get; set; } = 1f;
    private int Px(float v) => (int)Math.Round(v * F);

    private const float WindowWidth = 820, BodyHeight = 584, FooterHeight = 56, ListWidth = 280, Pad = 28;
    private static Color ListBack => Theme.Modern ? Theme.ModernBg : Theme.Skin(Color.FromArgb(9, 11, 19));
    private static Color Hairline => Theme.Modern ? Theme.ModernEdge : Theme.Skin(Color.FromArgb(30, 36, 54));
    private static Color CardBack => Theme.Modern ? Theme.ModernCard : Theme.Skin(Color.FromArgb(17, 20, 34));
    private static Color CardEdge => Theme.Modern ? Theme.ModernEdge : Theme.Skin(Color.FromArgb(38, 45, 70));
    private static Color FieldBack => Theme.Modern ? Theme.ModernRaised : Theme.Skin(Color.FromArgb(20, 24, 40));
    private static Color FieldEdge => Theme.Modern ? Theme.ModernEdge : Theme.Skin(Color.FromArgb(52, 62, 90));
    private static Color SoftGreen => Theme.Mix(Theme.Green, Theme.TextDim, 0.45f);
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    [Flags] private enum CycleUse { None = 0, Allowance = 1, Dates = 2, Repeat = 4, CycleOnly = 8, All = 15 }
    internal enum ButtonLook { Primary, Secondary, Ghost, Danger, Link }
    private sealed record Act(string Text, ButtonLook Look, Action Run, bool Enabled = true);
    private sealed record Note(string Text, Color Color, bool Transient = false);
    private sealed record Model(string Id, string Name, string Subtitle,
        string? Available, string? AvailableOf, string? Renew, string? RenewNote, bool Dim,
        double? UsedPercent, string? UsageLine, string? EmptyTitle, string? EmptyText,
        string? Source, Color SourceDot, string? State, Color StateColor);

    private readonly CreativeCreditsAgent _agent;
    private readonly Action<string>? _openSite;
    private readonly ServiceList _list;
    private readonly DetailView _view;
    private readonly Panel _detail = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface, TabIndex = 1 };
    private readonly Panel _footer = new() { Dock = DockStyle.Bottom, BackColor = Surface, TabIndex = 2 };
    // Informative notes use TextDim for readable contrast.
    private readonly Label _footNote = Lbl("A consulta é só de saldo: nada é gerado nem gasto.", Theme.TextDim);
    private readonly DialogButton _close = new("Fechar", ButtonLook.Secondary);
    private readonly Label _keyLabel = Lbl("Chave da API do ElevenLabs (permissão User → Read)");
    private readonly Field _key = new(true, "Cole aqui a chave");
    private readonly DialogButton _primary = new("", ButtonLook.Primary), _second = new("", ButtonLook.Ghost), _third = new("", ButtonLook.Ghost);
    private readonly Panel _rule1 = Rule(), _rule2 = Rule();
    private readonly ToggleSwitch _shown = new() { AccessibleName = "Mostrar no cartão Criativos" };
    private readonly Label _shownLabel = Lbl("Mostrar no cartão Criativos", Theme.Text);
    private readonly DialogButton _cycleButton = new("Ajustar ciclo", ButtonLook.Link);
    private readonly Label _cycleHint = Lbl("", Theme.TextDim);
    private readonly Label _allowLabel = Lbl("Franquia"), _startLabel = Lbl("Início do ciclo"), _endLabel = Lbl("Próxima renovação");
    // masked while typing; same look.
    private readonly Field _allow = new(false, "ex.: 4.000", MaskKind.Integer, MaskOptions.Decimals),
        _start = new(false, DatePlaceholder, MaskKind.DateTime), _end = new(false, DatePlaceholder, MaskKind.DateTime);
    private const string DatePlaceholder = "dd/mm/aaaa hh:mm";
    private readonly ToggleSwitch _repeat = new() { AccessibleName = "Repetir o ciclo todo mês" }, _cycleOnly = new() { AccessibleName = "Saldo sem créditos extras" };
    private readonly Label _repeatLabel = Lbl("Repetir mensal", Theme.Text), _cycleOnlyLabel = Lbl("Sem extras", Theme.Text);
    private readonly DialogButton _saveCycle = new("Salvar ciclo", ButtonLook.Secondary);
    private readonly System.Windows.Forms.Timer _confirmTimer = new() { Interval = 6000 };
    private readonly ToolTip _tips = new() { InitialDelay = 450, AutoPopDelay = 9000 };
    private readonly Dictionary<string, Note> _notes = [];
    private readonly Dictionary<string, (string Text, Color Color)> _states = [];
    private readonly List<Font> _fonts = [];
    private string _id;
    private bool _keyOpen, _cycleOpen, _loading, _keyBusy;
    private CancellationTokenSource? _connecting;
    private string? _connectingId, _alreadyId;
    private string? _armed;   // "disconnect:magnific": a destructive action waiting for its second click
    private Act?[] _acts = [null, null, null];

    /// <param name="openSite">Opens a service's tab in the Central (the services read from their page).</param>
    public CreditsDialog(CreativeCreditsAgent agent, Action<string>? openSite = null) : base("Créditos e contas")
    {
        _agent = agent;
        _openSite = openSite;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        AllowMinimize();
        KeyPreview = true;
        _id = CreditChoice.All.Contains(CreditChoice.Selected) ? CreditChoice.Selected : CreditChoice.All[0];
        _list = new ServiceList(this) { Dock = DockStyle.Left, TabIndex = 0 };
        _view = new DetailView(this);

        var order = new Control[] { _view, _keyLabel, _key, _primary, _second, _third, _rule1, _shown, _shownLabel, _rule2, _cycleButton, _cycleHint,
            _allowLabel, _allow, _startLabel, _start, _endLabel, _end, _repeat, _repeatLabel, _cycleOnly, _cycleOnlyLabel, _saveCycle };
        for (var i = 0; i < order.Length; i++) order[i].TabIndex = i;
        _detail.Controls.AddRange(order);
        _footer.Controls.AddRange([_footNote, _close]);
        Controls.Add(_detail);
        Controls.Add(_list);
        Controls.Add(_footer);
        Bar.SendToBack();   // last in z-order = docked first = the title bar on top of everything
        _footer.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Hairline, TabStop = false });
        _detail.HandleCreated += (_, _) => SetWindowTheme(_detail.Handle, "DarkMode_Explorer", null);
        _detail.ClientSizeChanged += (_, _) => LayoutDetail();

        _list.SelectedChanged += () => Choose(_list.Selected);
        _list.Activate += () => { if (_primary.Visible && _primary.Enabled) _primary.PerformClick(); };
        _primary.Click += (_, _) => Run(0);
        _second.Click += (_, _) => Run(1);
        _third.Click += (_, _) => Run(2);
        _close.Click += (_, _) => Close();
        CancelButton = _close;
        _key.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = SaveKeyAsync(_id); } };
        _shown.CheckedChanged += (_, _) => { if (!_loading) ToggleShown(); };
        PairLabel(_shown, _shownLabel);
        PairLabel(_repeat, _repeatLabel);
        PairLabel(_cycleOnly, _cycleOnlyLabel);
        _cycleButton.Click += (_, _) =>
        {
            _cycleOpen = !_cycleOpen;
            Render();
            if (_cycleOpen) _detail.ScrollControlIntoView(_saveCycle);
        };
        _saveCycle.Click += (_, _) => SaveCycle();
        foreach (var field in new[] { _allow, _start, _end })
            field.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveCycle(); } };
        _confirmTimer.Tick += (_, _) => Disarm();
        DpiChanged += (_, _) => ApplyScale();
        _agent.Changed += OnAgentChanged;
        // Not modal: Configurações, the card's wheel and the Central change services while this is open.
        CreditChoice.ShownChanged += OnAgentChanged;
        CreditChoice.CentralChanged += OnAgentChanged;
        FormClosed += (_, _) =>
        {
            _agent.Changed -= OnAgentChanged;
            CreditChoice.ShownChanged -= OnAgentChanged;
            CreditChoice.CentralChanged -= OnAgentChanged;
            _connecting?.Cancel();
            _confirmTimer.Stop();
        };

        ApplyScale();
        _list.Choose(_id, raise: false);
        LoadFields();
        Render();
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string? app, string? ids);

    private static Label Lbl(string text, Color? color = null) =>
        new() { Text = text, AutoSize = false, ForeColor = color ?? Theme.TextDim, BackColor = Surface, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };

    private static Panel Rule() => new() { BackColor = Hairline, Height = 1, TabStop = false };

    /// <summary>The label next to a switch toggles it too, and lights up while the switch has the keyboard focus.</summary>
    private static void PairLabel(ToggleSwitch toggle, Label label)
    {
        label.Cursor = Cursors.Hand;
        label.Click += (_, _) => { toggle.Focus(); toggle.Checked = !toggle.Checked; };
        toggle.GotFocus += (_, _) => label.ForeColor = Theme.Cyan;
        toggle.LostFocus += (_, _) => label.ForeColor = Theme.Text;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _agent.Changed -= OnAgentChanged;
            CreditChoice.ShownChanged -= OnAgentChanged;
            CreditChoice.CentralChanged -= OnAgentChanged;
            _confirmTimer.Dispose();
            _tips.Dispose();
            _connecting?.Dispose();
            foreach (var font in _fonts) font.Dispose();
            _fonts.Clear();
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyScale();   // the monitor the window was created on decides the scale
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = _list;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode != Keys.Escape) return;
        e.Handled = e.SuppressKeyPress = true;
        Close();
    }

    private void OnAgentChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => { if (!IsDisposed) Render(); })); }
        catch (InvalidOperationException) { }
    }

    /// <summary>Picks the service shown when the dialog opens (tests and the Central's menu).</summary>
    public void SelectService(string id)
    {
        if (CreditChoice.All.Contains(id)) _list.Choose(id);
    }

    private void Choose(string id)
    {
        if (id == _id && _list.Selected == id && _view.Model?.Id == id) return;
        _id = id;
        _keyOpen = _cycleOpen = false;
        _armed = null;
        _confirmTimer.Stop();
        foreach (var transient in _notes.Where(n => n.Value.Transient).Select(n => n.Key).ToList()) _notes.Remove(transient);
        _detail.AutoScrollPosition = Point.Empty;
        LoadFields();
        Render();
    }

    // ------------------------------------------------------------------ scale and fonts

    private static FontFamily Family() =>
        Theme.UseBundledFont && Theme.Mono is { } mono ? mono : SegoeFamily.Value;
    private static readonly Lazy<FontFamily> SegoeFamily = new(() =>
    {
        try { return new FontFamily("Segoe UI"); } catch (ArgumentException) { return FontFamily.GenericSansSerif; }
    });

    // Cached per size and kept until the window is disposed: WinForms ignores a Font equal in value to the current one,
    // so a font replaced on a new pass could still be in use.
    private Font UiFont(float px, FontStyle style = FontStyle.Regular)
    {
        var size = (float)Math.Round(px * F, 2);
        var font = _fonts.FirstOrDefault(f => f.Size == size && f.Style == style && f.FontFamily.Name == Family().Name);
        if (font is null) _fonts.Add(font = new Font(Family(), size, style, GraphicsUnit.Pixel));
        return font;
    }

    private static readonly Dictionary<(float, FontStyle, string), Font> Logical = [];
    /// <summary>Fonts in logical pixels for the painted parts (drawn under a scale transform).</summary>
    private static Font LFont(float px, FontStyle style = FontStyle.Regular)
    {
        var family = Family();
        var key = (px, style, family.Name);
        if (!Logical.TryGetValue(key, out var font)) Logical[key] = font = new Font(family, px, style, GraphicsUnit.Pixel);
        return font;
    }

    private Size WorkingSize()
    {
        try { return (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.PrimaryScreen)?.WorkingArea.Size ?? Size.Empty; }
        catch (ArgumentException) { return Size.Empty; }
    }

    // Fit the whole layout, not just the outer frame, when a high DPI screen is short or narrow.
    // Retain the original scale where it fits. The detail panel already scrolls on very short screens.
    internal static float FitScale(float requested, Size area)
    {
        if (area.Width <= 0 || area.Height <= 0) return requested;
        var fit = Math.Min(area.Width / (WindowWidth + 16), area.Height / (TitleBar.LogicalHeight + BodyHeight + FooterHeight + 16));
        return Math.Min(requested, Math.Max(1f, fit));
    }

    internal override void RefreshChrome()
    {
        base.RefreshChrome();
        _list.BackColor = ListBack;
        _footer.BackColor = _detail.BackColor = _view.BackColor = Surface;
        foreach (var parent in new Control[] { _detail, _footer, _view })
            foreach (Control control in parent.Controls)
            {
                control.BackColor = control is Panel and not Field ? Hairline : Surface;
                if (control is Label) control.ForeColor = Theme.TextDim;
            }
        foreach (var label in new[] { _shownLabel, _repeatLabel, _cycleOnlyLabel }) label.ForeColor = Theme.Text;
        foreach (var field in new[] { _key, _allow, _start, _end })
        {
            field.Box.BackColor = FieldBack;
            field.Box.ForeColor = Theme.Text;
        }
        ApplyScale();
        Render();
    }

    private void ApplyScale()
    {
        var area = WorkingSize();
        F = ForcedScale ?? FitScale(DeviceDpi / 96f, area);
        var height = Px(TitleBar.LogicalHeight + BodyHeight + FooterHeight);
        if (ForcedScale is null && area.Height > Px(16)) height = Math.Min(height, area.Height - Px(16));
        ClientSize = new Size(Px(WindowWidth), height);
        Bar.Height = Px(TitleBar.LogicalHeight);
        _list.Width = Px(ListWidth);
        _footer.Height = Px(FooterHeight);
        var text = UiFont(13);
        var bold = UiFont(13, FontStyle.Bold);
        var small = UiFont(11.5f);
        _primary.Font = bold;
        foreach (var b in new[] { _second, _third, _close, _saveCycle, _cycleButton }) b.Font = text;
        foreach (var l in new[] { _keyLabel, _allowLabel, _startLabel, _endLabel, _cycleHint, _footNote }) l.Font = small;
        foreach (var l in new[] { _shownLabel, _repeatLabel, _cycleOnlyLabel }) l.Font = text;
        foreach (var f in new[] { _key, _allow, _start, _end }) f.Box.Font = text;
        LayoutFooter();
        LayoutDetail();
        Invalidate(true);
    }

    private void LayoutFooter()
    {
        var h = Px(36);
        var w = Math.Max(Px(110), _close.PreferredWidth(F));
        _close.Bounds = new Rectangle(_footer.Width - Px(Pad) - w, (_footer.Height - h) / 2, w, h);
        _footNote.Bounds = new Rectangle(Px(20), 1, Math.Max(0, _close.Left - Px(40)), _footer.Height - 1);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_footer is not null && _close is not null) LayoutFooter();
    }

    // ------------------------------------------------------------------ what each service shows and offers

    private CycleUse Uses(string id) => CreditChoice.Kind(id) switch
    {
        CreditKind.Mcp => CycleUse.All,
        // The API gives the allowance and the renewal; the cycle is only for the page reading used while there is no key.
        CreditKind.ApiKey => _agent.HasApiKey(id) ? CycleUse.None : CycleUse.Allowance | CycleUse.Dates | CycleUse.Repeat,
        // Flow's page gives the renewal, not the allowance.
        _ when id == "flow" => CycleUse.Allowance,
        _ => CycleUse.Allowance | CycleUse.Dates | CycleUse.Repeat
    };

    private (string Text, Color Color) ComputeState(string id, ProviderSnapshot snap, CreditCheck check)
    {
        if (_connectingId == id) return ("Conectando…", Theme.Cyan);
        if (check.Running) return ("Consultando…", Theme.Cyan);
        switch (CreditChoice.Kind(id))
        {
            case CreditKind.Mcp:
                if (!_agent.IsConnected(id)) return ("Desconectado", Theme.TextDim);
                return check.LastFailed ? ("Falhou", Theme.Red) : ("Conectado", Theme.Green);
            case CreditKind.ApiKey:
                if (!_agent.HasApiKey(id)) return ("Sem chave", Theme.Amber);
                return check.LastFailed ? ("Falhou", Theme.Red) : ("Conectado", Theme.Green);
            default:
                // TextDim, not TextFaint: >= 4.5:1 also on the selected row's fill.
                if (snap.UpdatedAt is null) return ("Sem leitura", Theme.TextDim);
                return snap.Stale ? ("Leitura antiga", Theme.Amber) : ("Pela Central", SoftGreen);
        }
    }

    internal (string Text, Color Color) ListState(string id) =>
        _states.TryGetValue(id, out var state) ? state : ("", Theme.TextFaint);

    private static string Upper(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Pt) + s[1..];

    private static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.LocalDateTime;
        var days = (now.LocalDateTime.Date - local.Date).Days;
        var time = local.ToString("HH:mm", Pt);
        return days == 0 ? $"hoje às {time}" : days == 1 ? $"ontem às {time}" : $"{local.ToString("dd/MM", Pt)} às {time}";
    }

    private static string Until(DateTimeOffset at, DateTimeOffset now)
    {
        var days = (at.LocalDateTime.Date - now.LocalDateTime.Date).Days;
        return at <= now ? "já renovou" : days == 0 ? $"hoje às {at.LocalDateTime.ToString("HH:mm", Pt)}" : days == 1 ? "amanhã" : $"em {days} dias";
    }

    private Model BuildModel(string id)
    {
        var now = DateTimeOffset.Now;
        var kind = CreditChoice.Kind(id);
        var name = CreditChoice.Name(id);
        var snap = _agent.Snapshot(id, now);
        var check = _agent.Check(id);
        var hasKey = kind == CreditKind.ApiKey && _agent.HasApiKey(id);
        var connected = kind == CreditKind.Mcp ? _agent.IsConnected(id) : hasKey;
        var plan = snap.Plan is { Length: > 0 } p ? $"Plano {Upper(p)} · " : "";
        var subtitle = kind switch
        {
            CreditKind.Mcp => connected ? plan + "conta conectada pelo login oficial" : "conexão oficial pelo login no navegador",
            CreditKind.ApiKey => hasKey ? plan + "API oficial · chave protegida no Windows" : "API oficial · precisa de uma chave",
            _ when id == "flow" => "lido da página do Flow na Central",
            _ => $"lido da página do {name} na Central"
        };

        string? available = null, of = null, renew = null, renewNote = null, usage = null, emptyTitle = null, emptyText = null, source = null;
        double? percent = null;
        var c = snap.Credits;
        if (c is not null && snap.UpdatedAt is not null)
        {
            available = CreditFigures.N(c.Available);
            of = c.Allowance is { } total ? $"de {CreditFigures.N(total)}" : null;
            if (snap.RenewsAt is { } renews) { renew = renews.LocalDateTime.ToString("dd/MM", Pt); renewNote = Until(renews, now); }
            else { renew = "—"; renewNote = "não informada"; }
            if (c.Used is { } used && c.Allowance is { } whole && whole > 0)
            {
                percent = Math.Clamp(used / whole * 100, 0, 100);
                usage = $"{(c.UsedMinimum ? "Mínimo de " : "")}{percent:0}% usados no ciclo · {CreditFigures.N(used)} de {CreditFigures.N(whole)}" + (c.UsedUnconfirmed ? " (última leitura, não confirmado)" : c.UsedMinimum ? " (com extras)" : c.UsedEstimated ? " (estimativa)" : "");
            }
        }
        else
        {
            (emptyTitle, emptyText) = kind switch
            {
                CreditKind.Mcp when !connected => ("Conta não conectada", "Conecte para ver o saldo e a renovação aqui e no cartão. Nenhuma senha fica no QuotaDesk."),
                CreditKind.Mcp => ("Ainda sem leitura", "Consulte o saldo para ver os créditos e a renovação."),
                CreditKind.ApiKey when !hasKey => ("Sem chave da API", "Com a chave, o saldo e a renovação vêm da API oficial. Ela é conferida antes de ser salva."),
                CreditKind.ApiKey => ("Ainda sem leitura", "Consulte o saldo para ver os créditos e a renovação."),
                _ when id == "flow" => ("Ainda sem leitura", "Abra a aba Flow na Central e o menu da conta: o saldo e a renovação são lidos de lá."),
                _ => ("Ainda sem leitura", $"Abra a aba {name} na Central, entre na conta e deixe à vista onde aparecem os créditos.")
            };
        }
        var dot = Theme.TextFaint;
        if (snap.UpdatedAt is { } at)
        {
            var origin = kind == CreditKind.Mcp ? "MCP oficial" : snap.Source?.StartsWith("API", StringComparison.Ordinal) == true ? "API oficial" : "página na Central";
            var fine = check.OkAt is not null && !check.LastFailed && !check.Running && _connectingId != id && !_notes.ContainsKey(id);
            source = $"{(fine ? "Atualizado" : "Leitura de")} {When(at, now)} · {origin}";
            dot = snap.Stale ? Theme.Amber : Theme.Green;
        }

        // One line about what is happening now, most urgent first; a note from the last action stays until the next one.
        string? state = null;
        var color = Theme.TextDim;
        if (_alreadyId == id && !check.Running) _alreadyId = null;
        if (_connectingId == id) (state, color) = ("Aguardando a autorização no navegador… Entre na conta e autorize o QuotaDesk.", Theme.Cyan);
        else if (check.Running)
            (state, color) = (_keyBusy && kind == CreditKind.ApiKey ? "Conferindo a chave…" : _alreadyId == id ? "Já em andamento: consultando…" : "Consultando…", Theme.Cyan);
        else if (_notes.TryGetValue(id, out var note)) (state, color) = (note.Text, note.Color);
        else if (check.LastFailed) (state, color) = ($"Falhou às {check.FailedAt!.Value.LocalDateTime.ToString("HH:mm", Pt)}: {check.Reason}", Theme.Red);
        else if (check.OkAt is { } ok && source is null) (state, color) = ($"Atualizado às {ok.LocalDateTime.ToString("HH:mm", Pt)}", Theme.Green);
        else if (available is not null && kind == CreditKind.Mcp && !connected) (state, color) = ("Conta desconectada: o saldo acima é da última leitura.", Theme.Amber);
        else if (available is not null && kind == CreditKind.Page && snap.Stale) (state, color) = ($"Leitura antiga: abra a aba {name} na Central para atualizar.", Theme.Amber);
        else if (available is not null && kind == CreditKind.Page) (state, color) = ($"Atualiza sozinho enquanto a aba {name} da Central mostra o saldo.", Theme.TextDim);

        return new(id, name, Upper(subtitle), available, of, renew, renewNote, snap.Stale, percent, usage, emptyTitle, emptyText, source, dot, state, color);
    }

    private Act Confirmable(string action, string text, string armedText, string warning, Func<Task> run)
    {
        var key = action + ":" + _id;
        return _armed == key
            ? new(armedText, ButtonLook.Danger, () => { Disarm(); _ = run(); })
            : new(text, ButtonLook.Ghost, () => Arm(key, warning));
    }

    private Act?[] Actions(string id)
    {
        var kind = CreditChoice.Kind(id);
        var running = _agent.Check(id).Running;
        var canOpen = _openSite is not null;
        if (_connectingId == id) return [new("Cancelar conexão", ButtonLook.Secondary, () => _connecting?.Cancel()), null, null];
        switch (kind)
        {
            case CreditKind.Mcp:
                if (!_agent.IsConnected(id)) return [new("Conectar conta", ButtonLook.Primary, () => _ = ConnectAsync(id), _connecting is null), null, null];
                return [new(running ? "Consultando…" : "Consultar saldo", ButtonLook.Primary, () => _ = RefreshAsync(id), !running),
                    Confirmable("disconnect", "Desconectar…", "Confirmar: desconectar",
                        "Remove o acesso salvo neste PC. Clique de novo para confirmar.", () => ForgetAsync(id)), null];
            case CreditKind.ApiKey:
                if (_keyOpen) return [new("Conferir e salvar", ButtonLook.Primary, () => _ = SaveKeyAsync(id), !running),
                    new("Cancelar", ButtonLook.Ghost, CloseKey), new("Criar chave", ButtonLook.Ghost, OpenKeysPage)];
                if (!_agent.HasApiKey(id)) return [new("Colar chave…", ButtonLook.Primary, OpenKey),
                    canOpen ? new("Abrir na Central", ButtonLook.Ghost, () => OpenCentral(id)) : null, null];
                return [new(running ? "Consultando…" : "Consultar saldo", ButtonLook.Primary, () => _ = RefreshAsync(id), !running),
                    new("Trocar chave", ButtonLook.Ghost, OpenKey, !running),
                    Confirmable("remove-key", "Remover chave…", "Confirmar: remover",
                        "A chave sai deste PC e o saldo deixa de ser lido. Clique de novo para confirmar.", () => ForgetAsync(id))];
            default:
                var read = _agent.Snapshot(id, DateTimeOffset.Now).UpdatedAt is not null;
                return [new("Abrir na Central", ButtonLook.Primary, () => OpenCentral(id), canOpen),
                    read ? Confirmable("forget", "Esquecer leitura…", "Confirmar: esquecer",
                        "A leitura salva sai do cartão até a página mostrar o saldo de novo. Clique de novo para confirmar.", () => ForgetAsync(id)) : null, null];
        }
    }

    private void Run(int index)
    {
        if (index < _acts.Length && _acts[index] is { Enabled: true } act) act.Run();
    }

    private void Arm(string key, string warning)
    {
        _armed = key;
        _notes[_id] = new(warning, Theme.Amber, Transient: true);
        _confirmTimer.Stop();
        _confirmTimer.Start();
        Render();
    }

    private void Disarm()
    {
        _confirmTimer.Stop();
        if (_armed is null) return;
        var id = _armed[(_armed.IndexOf(':') + 1)..];
        _armed = null;
        if (_notes.TryGetValue(id, out var note) && note.Transient) _notes.Remove(id);
        if (!IsDisposed) Render();
    }

    // ------------------------------------------------------------------ painting state into the controls

    private void LoadFields()
    {
        _loading = true;
        var cycle = _agent.GetCycle(_id);
        _allow.Text = cycle.Allowance is { } a ? CreditFigures.N(a) : "";
        _start.Text = cycle.StartsAt?.LocalDateTime.ToString("dd/MM/yyyy HH:mm", Pt) ?? "";
        _end.Text = cycle.ResetsAt?.LocalDateTime.ToString("dd/MM/yyyy HH:mm", Pt) ?? "";
        // an empty field shows in grey what the service gave; the hint line above says
        // the grey dates are the service's ("(serviço)" after the date does not fit the box at 100%).
        var service = _agent.ServiceCycle(_id, DateTimeOffset.Now);
        string Example(DateTimeOffset? d) => d is { } v ? v.LocalDateTime.ToString("dd/MM/yyyy HH:mm", Pt) : DatePlaceholder;
        _start.Box.PlaceholderText = Example(service.Start);
        _end.Box.PlaceholderText = Example(service.End);
        _allow.Box.PlaceholderText = service.Allowance is { } total ? CreditFigures.N(total) : "ex.: 4.000";
        string Tip(string what, string? value) => value is null ? "" : $"{what} lida do serviço: {value}. Deixe vazio para usar a do serviço.";
        _tips.SetToolTip(_start.Box, Tip("Data", service.Start is { } s0 ? Example(s0) : null));
        _tips.SetToolTip(_end.Box, Tip("Data", service.End is { } e0 ? Example(e0) : null));
        _tips.SetToolTip(_allow.Box, Tip("Franquia", service.Allowance is { } t0 ? CreditFigures.N(t0) : null));
        _repeat.Checked = cycle.RepeatMonthly;
        _cycleOnly.Checked = cycle.BalanceIsCycleOnly;
        _key.Text = "";
        _loading = false;
    }

    private void Render()
    {
        if (IsDisposed) return;
        var now = DateTimeOffset.Now;
        foreach (var id in CreditChoice.All) _states[id] = ComputeState(id, _agent.Snapshot(id, now), _agent.Check(id));
        _view.Model = BuildModel(_id);
        _acts = Actions(_id);
        var buttons = new[] { _primary, _second, _third };
        for (var i = 0; i < 3; i++)
        {
            var act = _acts[i];
            buttons[i].Visible = act is not null;
            if (act is null) continue;
            buttons[i].Text = act.Text;
            buttons[i].Look = act.Look;
            buttons[i].Enabled = act.Enabled;
            buttons[i].AccessibleName = act.Text;
            buttons[i].Invalidate();
        }
        _loading = true;
        _shown.Checked = CreditChoice.IsShown(_id);
        _loading = false;
        _cycleButton.Expanded = _cycleOpen;
        // an allowance saved here that the service now replaces says so (Higgsfield: 1.200 saved, 3.000 read).
        var fromService = _agent.ServiceCycle(_id, now);
        _cycleHint.Text = _id == "flow" ? "O Flow informa saldo e renovação; digite a franquia."
            : fromService.Allowance is { } st && _agent.GetCycle(_id).Allowance is { } mine && mine != st
                ? $"Franquia {CreditFigures.N(mine)} salva aqui: substituída pelo serviço ({CreditFigures.N(st)})."
            : fromService.Start is not null || fromService.End is not null || fromService.Allowance is not null
                ? "Em cinza, o que o serviço informa. Campo vazio = vale o do serviço."
                : "Só se o serviço não informar. Campo vazio = não informado.";
        _tips.SetToolTip(_cycleButton, "Franquia e datas do ciclo, para quando o serviço não as informa.");
        _tips.SetToolTip(_repeat, "Repete o ciclo todo mês a partir da renovação.");
        _tips.SetToolTip(_repeatLabel, "Repete o ciclo todo mês a partir da renovação.");
        _tips.SetToolTip(_cycleOnly, "Marque quando o saldo do serviço não inclui créditos extras ou acumulados: assim o uso do ciclo é estimado pelo saldo.");
        _tips.SetToolTip(_cycleOnlyLabel, "Marque quando o saldo do serviço não inclui créditos extras ou acumulados: assim o uso do ciclo é estimado pelo saldo.");
        LayoutDetail();
        _view.Invalidate();
        _list.Invalidate();
        _list.AccessibleName = $"Serviços: {CreditChoice.Name(_id)}, {ListState(_id).Text}";
    }

    private int TextWidth(Label label) => TextRenderer.MeasureText(label.Text, label.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + Px(8);

    private void LayoutDetail()
    {
        if (_view?.Model is null || _detail is null) return;
        _detail.SuspendLayout();
        var oy = _detail.AutoScrollPosition.Y;
        var x = Px(Pad);
        var w = Math.Max(Px(240), _detail.ClientSize.Width - 2 * Px(Pad));
        var y = Px(24);
        void Place(Control c, int left, int top, int width, int height) => c.Bounds = new Rectangle(left, top + oy, width, height);
        // A label's letters start a little inside it: moved back, they line up with the field below.
        void PlaceText(Label l, int left, int top, int width, int height) { var inset = (int)Math.Ceiling(l.Font.Height / 6f); Place(l, left - inset, top, width + inset, height); }

        Place(_view, x, y, w, _view.MeasureHeight(w));
        y += _view.Height + Px(20);

        _keyLabel.Visible = _key.Visible = _keyOpen;
        if (_keyOpen)
        {
            PlaceText(_keyLabel, x, y, w, Px(18));
            y += Px(24);
            Place(_key, x, y, w, Px(38));
            y += Px(38) + Px(14);
        }

        var bx = x;
        var buttons = new[] { _primary, _second, _third };
        for (var i = 0; i < buttons.Length; i++)
        {
            // By what was asked for and not by Visible: before the window is on screen every child answers
            // "not visible", and the three buttons stayed piled at the corner of the panel until the next reading.
            if (i >= _acts.Length || _acts[i] is null) continue;
            var b = buttons[i];
            var bw = Math.Max(b.Look == ButtonLook.Primary ? Px(150) : Px(96), b.PreferredWidth(F));
            Place(b, bx, y, bw, Px(38));
            bx += bw + Px(10);
        }
        y += Px(38) + Px(18);

        // One row: the card switch on the left, the folded cycle on the right.
        Place(_rule1, x, y, w, 1);
        y += Px(8);
        var uses = Uses(_id);
        var cycle = uses != CycleUse.None && !_keyOpen;
        Place(_shown, x, y + Px(9), Px(46), Px(26));
        Place(_shownLabel, x + Px(58), y, TextWidth(_shownLabel), Px(44));
        _cycleButton.Visible = cycle;
        if (cycle)
        {
            var cw = _cycleButton.PreferredWidth(F);
            Place(_cycleButton, x + w - cw, y + Px(5), cw, Px(34));
        }
        y += Px(44);

        var open = cycle && _cycleOpen;
        var dates = open && uses.HasFlag(CycleUse.Dates);
        _rule2.Visible = _cycleHint.Visible = open;
        _allowLabel.Visible = _allow.Visible = open;
        _startLabel.Visible = _start.Visible = _endLabel.Visible = _end.Visible = dates;
        var repeats = open && uses.HasFlag(CycleUse.Repeat);
        var cycleOnly = open && uses.HasFlag(CycleUse.CycleOnly);
        _repeat.Visible = _repeatLabel.Visible = repeats;
        _cycleOnly.Visible = _cycleOnlyLabel.Visible = cycleOnly;
        _saveCycle.Visible = open;
        if (open)
        {
            Place(_rule2, x, y + Px(4), w, 1);
            y += Px(16);
            PlaceText(_cycleHint, x, y, w, Px(18));
            y += Px(18) + Px(12);
            var gap = Px(12);
            var aw = dates ? Px(132) : Px(180);
            var dw = (w - aw - 2 * gap) / 2;
            PlaceText(_allowLabel, x, y, aw, Px(18));
            Place(_allow, x, y + Px(22), aw, Px(38));
            if (dates)
            {
                PlaceText(_startLabel, x + aw + gap, y, dw, Px(18));
                Place(_start, x + aw + gap, y + Px(22), dw, Px(38));
                PlaceText(_endLabel, x + aw + gap + dw + gap, y, dw, Px(18));
                Place(_end, x + aw + gap + dw + gap, y + Px(22), dw, Px(38));
            }
            y += Px(22) + Px(38) + Px(16);
            // The switches, then the save button at the right end of the same row.
            var tx = x;
            foreach (var (toggle, label, shown) in new[] { (_repeat, _repeatLabel, repeats), (_cycleOnly, _cycleOnlyLabel, cycleOnly) })
            {
                if (!shown) continue;   // the same: what was asked for, not what the screen already shows
                Place(toggle, tx, y + Px(8), Px(40), Px(22));
                var lw = TextWidth(label) - Px(4);
                Place(label, tx + Px(50), y, lw, Px(38));
                tx += Px(50) + lw + Px(14);
            }
            var sw = Math.Max(Px(130), _saveCycle.PreferredWidth(F));
            Place(_saveCycle, x + w - sw, y, sw, Px(38));
            y += Px(38);
        }
        y += Px(24);
        _detail.AutoScrollMinSize = new Size(0, y);
        _detail.ResumeLayout(false);
    }

    // ------------------------------------------------------------------ actions

    private async Task RefreshAsync(string id)
    {
        _notes.Remove(id);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var task = _agent.RefreshOneAsync(id, timeout.Token);
        Render();
        CreditRefreshResult result;
        try { result = await task; }
        catch (OperationCanceledException) { return; }   // the app is closing
        if (IsDisposed) return;
        if (result == CreditRefreshResult.AlreadyRunning) _alreadyId = id;
        else if (result == CreditRefreshResult.NotAvailable) _notes[id] = new("Conecte a conta antes de consultar o saldo.", Theme.Amber);
        Render();
    }

    private async Task ConnectAsync(string id)
    {
        if (_connecting is not null) return;
        _connecting = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _connectingId = id;
        _notes.Remove(id);
        Render();
        try
        {
            await _agent.ConnectAsync(id, _connecting.Token);
        }
        catch (OperationCanceledException) { _notes[id] = new("Conexão cancelada ou tempo esgotado. Você pode tentar de novo.", Theme.Amber); }
        catch (CreditConnectionException ex) { _notes[id] = new(ex.Message, Theme.Red); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or JsonException or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception)
        { _notes[id] = new("Não foi possível concluir a autorização. Tente conectar de novo.", Theme.Red); }
        finally
        {
            _connecting.Dispose();
            _connecting = null;
            _connectingId = null;
            if (!IsDisposed) Render();
        }
    }

    private void OpenKey()
    {
        _keyOpen = true;
        _notes.Remove(_id);
        _key.Text = "";
        Render();
        _key.Box.Focus();
    }

    private void CloseKey()
    {
        _keyOpen = false;
        _key.Text = "";
        Render();
        _primary.Focus();
    }

    private static void OpenKeysPage()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ElevenLabsApi.KeysPage) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private async Task SaveKeyAsync(string id)
    {
        if (_keyBusy) return;
        var key = _key.Text.Trim();
        if (key.Length == 0)
        {
            _notes[id] = new("Cole a chave no campo acima.", Theme.Amber);
            Render();
            _key.Box.Focus();
            return;
        }
        var had = _agent.HasApiKey(id);
        var kept = had ? " A chave anterior continua salva." : "";
        _keyBusy = true;
        _notes.Remove(id);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var task = _agent.SaveApiKeyAsync(id, key, timeout.Token);
            Render();
            await task;
            if (IsDisposed) return;
            _keyOpen = false;
            _notes[id] = new($"Chave conferida e salva às {DateTime.Now.ToString("HH:mm", Pt)}.", Theme.Green);
        }
        catch (CreditConnectionException ex) { _notes[id] = new(ex.Message + kept, Theme.Red); }
        catch (OperationCanceledException) { _notes[id] = new("O ElevenLabs não respondeu a tempo." + kept, Theme.Red); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or System.Security.Cryptography.CryptographicException)
        { _notes[id] = new("Não foi possível conferir a chave agora." + kept, Theme.Red); }
        finally
        {
            _keyBusy = false;
            if (!IsDisposed)
            {
                _key.Text = "";
                Render();
                if (_keyOpen) _key.Box.Focus(); else _primary.Focus();
            }
        }
    }

    private async Task ForgetAsync(string id)
    {
        var kind = CreditChoice.Kind(id);
        try
        {
            await _agent.DisconnectAsync(id);
            _notes[id] = kind switch
            {
                CreditKind.Mcp => new("Desconectado deste PC. Para revogar o acesso de vez, use a segurança da conta no site do serviço.", Theme.TextDim),
                CreditKind.ApiKey => new("Chave removida deste PC.", Theme.TextDim),
                _ => new("Leitura esquecida.", Theme.TextDim)
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        { _notes[id] = new(ex is IOException { Message.Length: > 0 } io && io.Message.StartsWith("Não", StringComparison.Ordinal) ? io.Message : "Não foi possível concluir agora. Tente de novo.", Theme.Red); }
        if (!IsDisposed) Render();
    }

    private void OpenCentral(string id)
    {
        // The window stays: not modal, the Central simply comes to the front over it.
        _openSite?.Invoke(id);
    }

    private void ToggleShown()
    {
        if (!CreditChoice.SetShown(_id, _shown.Checked))
        {
            // Not written: the box shows the saved state again and nothing else changed.
            _loading = true;
            _shown.Checked = CreditChoice.IsShown(_id);
            _loading = false;
            _notes[_id] = new("Não foi possível salvar. Confira a permissão da pasta do QuotaDesk.", Theme.Amber, Transient: true);
        }
        else if (!_shown.Checked && CreditChoice.IsShown(_id))
        {
            _loading = true;
            _shown.Checked = true;
            _loading = false;
            _notes[_id] = new("O cartão precisa de pelo menos um serviço.", Theme.Amber, Transient: true);
        }
        _list.Reload();
        Render();
    }

    private static bool TryNumber(string text, out double? value)
    {
        value = null;
        text = text.Trim();
        if (text.Length == 0) return true;
        if (!double.TryParse(text, NumberStyles.Number, Pt, out var n) || !double.IsFinite(n) || n <= 0) return false;
        value = n;
        return true;
    }

    private static readonly string[] DateFormats = ["dd/MM/yyyy HH:mm", "d/M/yyyy H:mm", "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yy HH:mm", "dd/MM/yy", "d/M/yy"];
    /// <summary>
    /// A cycle date as typed. digits alone too ("291226", "29122026", "291226 0513", "29122026 0513").
    /// A date without a time takes <paramref name="timeIfMissing"/> or, with no service time known, 00:00.
    /// </summary>
    internal static bool TryDate(string text, out DateTimeOffset? value, TimeSpan? timeIfMissing = null)
    {
        value = null;
        text = text.Trim();
        if (text.Length == 0) return true;
        bool hasTime;
        if (DateTime.TryParseExact(text, DateFormats, Pt, DateTimeStyles.AllowWhiteSpaces, out var d)) hasTime = text.Contains(':');
        else if (!InputMask.TryParseDateTime(text, out d, out hasTime)) return false;
        // Revisão a year the mask could not mean ("29/12/2605", "20/02/6122" from 2026-12-29) is refused.
        if (d.Year is < 2000 or > 2100) return false;
        if (!hasTime && timeIfMissing is { } time) d = d.Date + time;
        value = new DateTimeOffset(d);
        return true;
    }

    private void SaveCycle()
    {
        var uses = Uses(_id);
        var old = _agent.GetCycle(_id);
        void Fail(string message, Field field)
        {
            _notes[_id] = new(message, Theme.Red);
            Render();
            field.Box.Focus();
        }
        // Enter saves before the field is left: the two-digit year and the bare hour are completed first.
        foreach (var field in new[] { _allow, _start, _end }) InputMask.Complete(field.Box);
        if (!TryNumber(_allow.Text, out var allowance)) { Fail("Franquia: use um número maior que zero, como 4.000.", _allow); return; }
        DateTimeOffset? start = old.StartsAt, end = old.ResetsAt;
        if (uses.HasFlag(CycleUse.Dates))
        {
            var service = _agent.ServiceCycle(_id, DateTimeOffset.Now);
            var serviceTime = (service.End ?? service.Start) is { } st ? new TimeSpan(st.LocalDateTime.Hour, st.LocalDateTime.Minute, 0) : (TimeSpan?)null;
            if (!TryDate(_start.Text, out start, serviceTime)) { Fail("Início do ciclo: use dd/mm/aaaa hh:mm (ou só os números).", _start); return; }
            if (!TryDate(_end.Text, out end, serviceTime)) { Fail("Próxima renovação: use dd/mm/aaaa hh:mm (ou só os números).", _end); return; }
            // only the renewal typed is enough when the service gave the cycle's start (and the other way round).
            if (start is null && end is { } until && service.Start is { } from && from < until) start = from;
            if (end is null && start is { } since && service.End is { } to && to > since) end = to;
            if (start is null && end is not null) { Fail("Preencha também o Início do ciclo (ex.: um mês antes da renovação).", _start); return; }
            if (start is not null && end is null) { Fail("Preencha também a Próxima renovação.", _end); return; }
        }
        try
        {
            _agent.SaveCycle(_id, new CreditCycleSettings
            {
                Allowance = allowance,
                StartsAt = start,
                ResetsAt = end,
                BalanceIsCycleOnly = uses.HasFlag(CycleUse.CycleOnly) ? _cycleOnly.Checked : old.BalanceIsCycleOnly,
                RepeatMonthly = uses.HasFlag(CycleUse.Repeat) ? _repeat.Checked : old.RepeatMonthly
            });
            _notes[_id] = new($"Ciclo salvo às {DateTime.Now.ToString("HH:mm", Pt)}.", Theme.Green);
            LoadFields();
        }
        catch (ArgumentException ex) { _notes[_id] = new(ex.Message, Theme.Red); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _notes[_id] = new("Não foi possível salvar o ciclo.", Theme.Red); }
        Render();
    }

    // ------------------------------------------------------------------ logos

    private static readonly Lazy<Image> MagnificLogo = new(() => MonitorForm.LoadLogo("magnific-logo.png"));
    private static readonly Lazy<Image> HiggsfieldLogo = new(() => MonitorForm.LoadLogo("higgsfield-logo.png"));
    // The same drawn tile the card uses for Flow (it has no icon file).
    private static readonly Lazy<Image> FlowLogo = new(() =>
    {
        var bmp = new Bitmap(128, 128);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Skin(Color.FromArgb(16, 24, 48)));
        var accent = Color.FromArgb(138, 180, 255);
        using (var frame = Theme.Rounded(new RectangleF(22, 30, 84, 68), 14))
        using (var pen = new Pen(accent, 8f)) g.DrawPath(pen, frame);
        using var play = new SolidBrush(accent);
        g.FillPolygon(play, [new PointF(52, 46), new PointF(82, 64), new PointF(52, 82)]);
        return bmp;
    });

    private static void PaintLogo(Graphics g, string id, RectangleF box, float radius)
    {
        Image logo;
        try
        {
            logo = CreativeLogos.Get(id) ?? id switch { "magnific" => MagnificLogo.Value, "higgsfield" => HiggsfieldLogo.Value, "flow" => FlowLogo.Value, _ => MonitorForm.ServiceTile(id) };
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { logo = MonitorForm.ServiceTile(id); }
        CreativeLogos.DrawRounded(g, logo, box, radius);   // smooth corners
    }

    // ------------------------------------------------------------------ the painted parts

    private static readonly Bitmap MeasureBitmap = new(1, 1);
    private static readonly Graphics Measurer = Graphics.FromImage(MeasureBitmap);
    private static readonly StringFormat Tight = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat Wrap = new(StringFormat.GenericTypographic) { Trimming = StringTrimming.Word };

    private static float Ascent(Font f) => f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);

    /// <summary>Header, figures and the reading's origin and state of the chosen service.</summary>
    private sealed class DetailView : Control
    {
        private readonly CreditsDialog _d;
        public Model? Model;

        public DetailView(CreditsDialog dialog)
        {
            _d = dialog;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            BackColor = Surface;
        }

        public int MeasureHeight(int width) => Model is null ? 0 : (int)Math.Ceiling(Draw(null, Model, width / _d.F) * _d.F);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Surface);
            if (Model is null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.ScaleTransform(_d.F, _d.F);
            Draw(g, Model, Width / _d.F);
        }

        /// <summary>Texts that do not fit their place (self-test).</summary>
        public List<string> Overflows()
        {
            var list = new List<string>();
            if (Model is not { } m) return list;
            var w = Width / _d.F;
            if (Measurer.MeasureString(m.Subtitle, LFont(12), PointF.Empty, Tight).Width > w - 58) list.Add("subtítulo cortado: " + m.Subtitle);
            if (m.Source is { } s && Measurer.MeasureString(s, LFont(12), PointF.Empty, Tight).Width > w - 14) list.Add("origem cortada: " + s);
            if (Measurer.MeasureString(m.Name, LFont(19, FontStyle.Bold), PointF.Empty, Tight).Width > w - 58) list.Add("nome cortado");
            return list;
        }

        /// <summary>Paints (or, without a Graphics, only measures) in logical pixels; returns the height used.</summary>
        private static float Draw(Graphics? g, Model m, float w)
        {
            var mg = g ?? Measurer;
            if (g is not null)
            {
                PaintLogo(g, m.Id, new RectangleF(0, 0, 44, 44), 10);
                using var ink = new SolidBrush(Theme.Text);
                using var dim = new SolidBrush(Theme.TextDim);
                g.DrawString(m.Name, LFont(19, FontStyle.Bold), ink, new RectangleF(58, 2, w - 58, 26), Tight);
                g.DrawString(m.Subtitle, LFont(12), dim, new RectangleF(58, 28, w - 58, 18), Tight);
            }
            float y = 44 + 18;
            if (m.Available is not null)
            {
                var cw = (w - 12) / 2;
                if (g is not null)
                {
                    Card(g, new RectangleF(0, y, cw, 84), "DISPONÍVEIS", m.Available, m.AvailableOf, m.Dim);
                    Card(g, new RectangleF(cw + 12, y, cw, 84), "RENOVAÇÃO", m.Renew ?? "—", m.RenewNote, m.Dim);
                }
                y += 84;
                if (m.UsedPercent is { } percent)
                {
                    y += 16;
                    if (g is not null)
                    {
                        using var track = Theme.Rounded(new RectangleF(0, y, w, 6), 3);
                        using (var back = new SolidBrush(Theme.Track)) g.FillPath(back, track);
                        var fill = (float)(w * percent / 100);
                        if (fill >= 3)
                        {
                            using var bar = Theme.Rounded(new RectangleF(0, y, fill, 6), 3);
                            using var accent = new SolidBrush(m.Dim ? Theme.Mix(CreditChoice.Service(m.Id).Accent, Theme.TextFaint, .5f) : CreditChoice.Service(m.Id).Accent);
                            g.FillPath(accent, bar);
                        }
                        using var dim = new SolidBrush(Theme.TextDim);
                        g.DrawString(m.UsageLine, LFont(12), dim, new RectangleF(0, y + 14, w, 18), Tight);
                    }
                    y += 14 + 18;
                }
            }
            else
            {
                var textHeight = mg.MeasureString(m.EmptyText ?? "", LFont(12), new SizeF(w - 36, 200), Wrap).Height;
                var h = Math.Max(84, 16 + 20 + 6 + textHeight + 16);
                if (g is not null)
                {
                    var card = new RectangleF(0.5f, y + 0.5f, w - 1, h - 1);
                    using var path = Theme.Rounded(card, 8);
                    using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(14, 17, 29)))) g.FillPath(back, path);
                    using (var edge = new Pen(CardEdge) { DashStyle = DashStyle.Dash }) g.DrawPath(edge, path);
                    using var ink = new SolidBrush(Theme.Text);
                    using var dim = new SolidBrush(Theme.TextDim);
                    g.DrawString(m.EmptyTitle, LFont(14, FontStyle.Bold), ink, new RectangleF(18, y + 16, w - 36, 20), Tight);
                    g.DrawString(m.EmptyText, LFont(12), dim, new RectangleF(18, y + 42, w - 36, textHeight + 2), Wrap);
                }
                y += h;
            }
            if (m.Source is not null || m.State is not null) y += 16;
            if (m.Source is not null)
            {
                if (g is not null)
                {
                    using (var dot = new SolidBrush(m.SourceDot)) g.FillEllipse(dot, 0, y + 4, 8, 8);
                    using var dim = new SolidBrush(Theme.TextDim);
                    g.DrawString(m.Source, LFont(12), dim, new RectangleF(16, y, w - 16, 18), Tight);
                }
                y += 22;
            }
            if (m.State is not null)
            {
                var h = mg.MeasureString(m.State, LFont(12), new SizeF(w, 200), Wrap).Height;
                if (g is not null)
                {
                    using var ink = new SolidBrush(m.StateColor);
                    g.DrawString(m.State, LFont(12), ink, new RectangleF(0, y, w, h + 2), Wrap);
                }
                y += h;
            }
            return y;
        }

        private static void Card(Graphics g, RectangleF r, string label, string value, string? suffix, bool dim)
        {
            using (var path = Theme.Rounded(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 8))
            {
                using (var back = new SolidBrush(CardBack)) g.FillPath(back, path);
                using var edge = new Pen(CardEdge);
                g.DrawPath(edge, path);
            }
            using (var faint = new SolidBrush(Theme.TextDim)) // readable label contrast
                g.DrawString(label, LFont(10.5f, FontStyle.Bold), faint, new RectangleF(r.X + 16, r.Y + 14, r.Width - 32, 16), Tight);
            var inner = r.Width - 32;
            var valueFont = LFont(26, FontStyle.Bold);
            var small = LFont(12);
            float Width(string s, Font f) => g.MeasureString(s, f, PointF.Empty, Tight).Width;
            var gap = 8f;
            if (Width(value, valueFont) + (suffix is null ? 0 : gap + Width(suffix, small)) > inner) valueFont = LFont(21, FontStyle.Bold);
            var top = r.Y + 36;
            var vw = Math.Min(inner, Width(value, valueFont));
            using (var ink = new SolidBrush(dim ? Theme.TextDim : Theme.Text))
                g.DrawString(value, valueFont, ink, new RectangleF(r.X + 16, top, inner, valueFont.Size * 1.4f), Tight);
            if (suffix is null) return;
            var baseline = top + Ascent(valueFont);
            using var soft = new SolidBrush(Theme.TextDim);
            g.DrawString(suffix, small, soft, new RectangleF(r.X + 16 + vw + gap, baseline - Ascent(small), Math.Max(0, inner - vw - gap), 18), Tight);
        }
    }

    /// <summary>The services, grouped by whether they are on the Criativos card. Arrows, Home and End move; Enter runs the action.</summary>
    private sealed class ServiceList : Control
    {
        private readonly CreditsDialog _d;
        private readonly List<(string? Header, string? Id)> _rows = [];
        private string _selected = "";
        private int _hover = -1;
        public event Action? SelectedChanged;
        public event Action? Activate;
        public string Selected => _selected;
        public IReadOnlyList<string> Ids => _rows.Where(r => r.Id is not null).Select(r => r.Id!).ToList();

        public ServiceList(CreditsDialog dialog)
        {
            _d = dialog;
            SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            BackColor = ListBack;
            AccessibleRole = AccessibleRole.List;
            AccessibleName = "Serviços";
            Reload();
        }

        public void Reload()
        {
            _rows.Clear();
            var shown = CreditChoice.Options;
            _rows.Add(("NO CARTÃO", null));
            foreach (var id in shown) _rows.Add((null, id));
            var rest = CreditChoice.All.Where(id => !shown.Contains(id)).ToList();
            if (rest.Count > 0)
            {
                _rows.Add(("FORA DO CARTÃO", null));
                foreach (var id in rest) _rows.Add((null, id));
            }
            Invalidate();
        }

        public void Choose(string id, bool raise = true)
        {
            if (id == _selected) return;
            _selected = id;
            Invalidate();
            if (raise) SelectedChanged?.Invoke();
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }

        private IEnumerable<(int Index, RectangleF Box)> Boxes()
        {
            float y = 14;
            for (var i = 0; i < _rows.Count; i++)
            {
                var h = _rows[i].Header is not null ? (i == 0 ? 26f : 34f) : 40f;
                yield return (i, new RectangleF(0, y, ListWidth, h));
                y += h;
            }
        }

        /// <summary>Height the rows need, in pixels (self-test).</summary>
        public int ContentHeight => (int)Math.Ceiling((Boxes().Last().Box.Bottom + 12) * _d.F);

        protected override bool IsInputKey(Keys keyData) =>
            (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Enter || base.IsInputKey(keyData);

        internal void Key(Keys key) => OnKeyDown(new KeyEventArgs(key));

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var ids = Ids;
            var i = ids.ToList().IndexOf(_selected);
            switch (e.KeyCode)
            {
                case Keys.Up: if (i > 0) Choose(ids[i - 1]); break;
                case Keys.Down: if (i < ids.Count - 1) Choose(ids[i + 1]); break;
                case Keys.Home: Choose(ids[0]); break;
                case Keys.End: Choose(ids[^1]); break;
                case Keys.Enter: Activate?.Invoke(); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = e.SuppressKeyPress = true;
        }

        private int Hit(Point p)
        {
            var y = p.Y / _d.F;
            foreach (var (index, box) in Boxes())
                if (y >= box.Top && y < box.Bottom) return _rows[index].Id is null ? -1 : index;
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            var hit = Hit(e.Location);
            if (e.Button == MouseButtons.Left && hit >= 0) Choose(_rows[hit].Id!);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hover = Hit(e.Location);
            Cursor = hover >= 0 ? Cursors.Hand : Cursors.Default;
            if (hover != _hover) { _hover = hover; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(ListBack);
            using (var edge = new Pen(Hairline)) g.DrawLine(edge, Width - 1, 0, Width - 1, Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.ScaleTransform(_d.F, _d.F);
            var name = LFont(13);
            var small = LFont(11);
            foreach (var (index, box) in Boxes())
            {
                var (header, id) = _rows[index];
                if (header is not null)
                {
                    using var faint = new SolidBrush(Theme.TextDim); // readable header contrast
                    g.DrawString(header, LFont(10.5f, FontStyle.Bold), faint, new RectangleF(20, box.Bottom - 20, ListWidth - 40, 16), Tight);
                    continue;
                }
                var selected = id == _selected;
                var row = new RectangleF(8, box.Y + 2, ListWidth - 17, box.Height - 4);
                if (selected || index == _hover)
                {
                    using var path = Theme.Rounded(row, 7);
                    using var fill = new SolidBrush(selected ? Theme.Skin(Color.FromArgb(25, 30, 50)) : Theme.Skin(Color.FromArgb(17, 20, 33)));
                    g.FillPath(fill, path);
                    if (selected && Focused && ShowFocusCues)
                        using (var ring = new Pen(Color.FromArgb(170, Theme.Cyan), 1.4f)) g.DrawPath(ring, path);
                }
                if (selected)
                    using (var bar = new SolidBrush(CreditChoice.Service(id!).Accent)) g.FillRectangle(bar, row.X, row.Y + 9, 3, row.Height - 18);
                PaintLogo(g, id!, new RectangleF(20, box.Y + 9, 22, 22), 5);
                var (state, color) = _d.ListState(id!);
                var stateWidth = g.MeasureString(state, small, PointF.Empty, Tight).Width;
                var stateLeft = ListWidth - 22 - stateWidth;
                using (var ink = new SolidBrush(color))
                    g.DrawString(state, small, ink, new RectangleF(stateLeft, box.Y + 13, stateWidth + 2, 16), Tight);
                using var text = new SolidBrush(selected ? Theme.Text : Theme.Label);
                g.DrawString(CreditChoice.Name(id!), selected ? LFont(13, FontStyle.Bold) : name, text,
                    new RectangleF(52, box.Y + 11, Math.Max(0, stateLeft - 52 - 8), 20), Tight);
            }
        }
    }

    /// <summary>The window's buttons, drawn in the panel's colours, with a focus ring for the keyboard.</summary>
    private sealed class DialogButton : Button
    {
        private bool _hover, _down;
        public ButtonLook Look;
        /// <summary>Link look: the chevron points down while its section is open.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Expanded { get => _expanded; set { _expanded = value; Invalidate(); } }
        private bool _expanded;

        public DialogButton(string text, ButtonLook look)
        {
            Text = text;
            Look = look;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            BackColor = Surface;
            ForeColor = Theme.Text;
        }

        public int PreferredWidth(float scale) =>
            Look == ButtonLook.Link
                // The text ends exactly at the button's right edge, the margin of the fields under it.
                ? TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + (int)Math.Ceiling(27 * scale)
                : TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + (int)Math.Round(36 * scale);

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Surface);
            var u = Height / 38f;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color? fill = null, edge = null;
            var ink = Theme.Text;
            switch (Look)
            {
                case ButtonLook.Primary:
                    fill = Enabled ? Theme.Mix(Surface, Theme.Cyan, _down ? .34f : _hover ? .27f : .19f) : Theme.Skin(Color.FromArgb(22, 26, 42));
                    edge = Enabled ? Theme.Cyan : Theme.Skin(Color.FromArgb(44, 52, 78));
                    ink = Enabled ? Theme.Text : Theme.TextDim;
                    break;
                case ButtonLook.Secondary:
                    fill = _down ? Theme.Skin(Color.FromArgb(34, 40, 62)) : _hover ? Theme.Skin(Color.FromArgb(28, 33, 52)) : Theme.Skin(Color.FromArgb(22, 26, 42));
                    edge = FieldEdge;
                    ink = Enabled ? Theme.Text : Theme.TextFaint;
                    break;
                case ButtonLook.Ghost:
                case ButtonLook.Link:
                    fill = _hover || _down ? Theme.Skin(Color.FromArgb(22, 26, 42)) : null;
                    ink = !Enabled ? Theme.TextFaint : _hover ? Theme.Text : Theme.Label;
                    break;
                case ButtonLook.Danger:
                    fill = Theme.Mix(Surface, Theme.Red, _hover ? .24f : .16f);
                    edge = Theme.Red;
                    ink = Theme.Mix(Theme.Red, Theme.Text, .45f);
                    break;
            }
            using var path = Theme.Rounded(r, 7 * u);
            if (fill is { } f) using (var brush = new SolidBrush(f)) g.FillPath(brush, path);
            if (edge is { } c) using (var pen = new Pen(c, Math.Max(1f, u))) g.DrawPath(pen, path);
            if (Focused && ShowFocusCues)
            {
                using var ring = new Pen(Color.FromArgb(210, Theme.Cyan), Math.Max(1.2f, 1.5f * u));
                using var inner = Theme.Rounded(RectangleF.Inflate(r, -3 * u, -3 * u), 5 * u);
                g.DrawPath(ring, Look is ButtonLook.Ghost or ButtonLook.Link ? path : inner);
            }
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            if (Look == ButtonLook.Link)
            {
                // A chevron drawn, not typed: the bundled font may not carry the triangle glyphs.
                var cx = 15 * u;
                var cy = Height / 2f;
                var arm = 3.6f * u;
                using (var pen = new Pen(ink, Math.Max(1.4f, 1.6f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (_expanded) g.DrawLines(pen, [new PointF(cx - arm, cy - arm / 2), new PointF(cx, cy + arm / 2), new PointF(cx + arm, cy - arm / 2)]);
                    else g.DrawLines(pen, [new PointF(cx - arm / 2, cy - arm), new PointF(cx + arm / 2, cy), new PointF(cx - arm / 2, cy + arm)]);
                }
                TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(26 * u), 0, Width - (int)(26 * u), Height), ink, flags | TextFormatFlags.Right | TextFormatFlags.NoPadding);
                return;
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink, flags | TextFormatFlags.HorizontalCenter);
        }
    }

    /// <summary>A dark text box with a rounded border that lights up while typing.</summary>
    private sealed class Field : Panel
    {
        // Created before the base constructor runs: Text is overridden and must find it.
        public readonly TextBox Box = new() { BorderStyle = BorderStyle.None, BackColor = FieldBack, ForeColor = Theme.Text };

        public Field(bool password, string placeholder, MaskKind mask = MaskKind.None, MaskOptions options = MaskOptions.None)
        {
            Box.UseSystemPasswordChar = password;
            Box.PlaceholderText = placeholder;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Surface;
            Cursor = Cursors.IBeam;
            Controls.Add(Box);
            InputMask.Attach(Box, mask, options);
            Box.GotFocus += (_, _) => Invalidate();
            Box.LostFocus += (_, _) => Invalidate();
            Box.FontChanged += (_, _) => Place();
            Click += (_, _) => Box.Focus();
            Resize += (_, _) => Place();
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public override string Text { get => Box.Text; set => Box.Text = value; }

        private void Place()
        {
            var pad = Math.Max(6, (int)Math.Round(Height * 0.3f));
            var h = Box.PreferredHeight;
            Box.SetBounds(pad, Math.Max(0, (Height - h) / 2), Math.Max(10, Width - 2 * pad), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Surface);
            var u = Height / 38f;
            using var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 7 * u);
            using (var back = new SolidBrush(FieldBack)) g.FillPath(back, path);
            using var edge = new Pen(Box.Focused ? Theme.Cyan : FieldEdge, Math.Max(1f, u));
            g.DrawPath(edge, path);
        }
    }

    // ------------------------------------------------------------------ self-tests and previews

    internal string SelectedId => _id;
    internal bool ShownChecked => _shown.Checked;
    internal void SetShownForTests(bool shown) => _shown.Checked = shown;
    internal void ListKey(Keys key) => _list.Key(key);
    internal void PressKey(Keys key) => OnKeyDown(new KeyEventArgs(key));
    internal void ClickPrimary() => _primary.PerformClick();
    internal void OpenPanels(bool key, bool cycle) { _keyOpen = key; _cycleOpen = cycle; Render(); }
    internal IReadOnlyList<string> ListedIds => _list.Ids;
    /// <summary>Self-tests: the cycle's boxes (franquia, início, renovação), to type in, and Salvar ciclo.</summary>
    internal TextBox[] CycleBoxes => [_allow.Box, _start.Box, _end.Box];
    internal void SaveCycleForTests() => SaveCycle();
    internal string? NoteText => _notes.TryGetValue(_id, out var n) ? n.Text : null;
    internal string CycleHint => _cycleHint.Text;
    internal string? StateLine => _view.Model?.State;

    /// <summary>The action buttons in order, whether the key box is on screen and which cycle fields are.</summary>
    internal (string? Primary, string[] Others, bool KeyField, string[] CycleFields) Describe() =>
        (_primary.Visible ? _primary.Text : null,
         new[] { _second, _third }.Where(b => b.Visible).Select(b => b.Text).ToArray(),
         _key.Visible,
         new (Control C, string Name)[] { (_allow, "franquia"), (_start, "início"), (_end, "renovação"), (_repeat, "repetir"), (_cycleOnly, "sem extras") }
            .Where(p => p.C.Visible).Select(p => p.Name).ToArray());

    /// <summary>Margins, overlaps, cut texts and rows that do not fit, in the current state (empty when all is well).</summary>
    internal List<string> LayoutProblems()
    {
        var problems = new List<string>();
        var visible = _detail.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 0).ToList();
        var left = Px(Pad) - Px(8) - 1;
        var right = _detail.ClientSize.Width - Px(Pad) + 1;
        string Who(Control c) => c is Label l ? "rótulo «" + l.Text + "»" : c is Button b ? "botão «" + b.Text + "»" : c.GetType().Name;
        foreach (var c in visible)
            if (c.Left < left || c.Right > right) problems.Add($"{Who(c)} fora da margem ({c.Left}..{c.Right} de {left}..{right})");
        for (var i = 0; i < visible.Count; i++)
            for (var j = i + 1; j < visible.Count; j++)
                if (visible[i].Bounds.IntersectsWith(visible[j].Bounds)) problems.Add($"{Who(visible[i])} sobrepõe {Who(visible[j])}");
        foreach (var b in visible.OfType<DialogButton>())
        {
            var need = TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | (b.Look == ButtonLook.Link ? TextFormatFlags.NoPadding : 0)).Width + Px(b.Look == ButtonLook.Link ? 26 : 16);
            if (need > b.Width) problems.Add($"texto cortado em {Who(b)}");
        }
        foreach (var l in visible.OfType<Label>())
        {
            var size = TextRenderer.MeasureText(l.Text, l.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (size.Width > l.Width || size.Height > l.Height) problems.Add($"texto cortado em {Who(l)}");
        }
        var close = TextRenderer.MeasureText(_close.Text, _close.Font).Width + Px(16);
        if (close > _close.Width || _close.Right > _footer.Width - Px(Pad) + 1) problems.Add("botão Fechar fora do rodapé");
        if (TextRenderer.MeasureText(_footNote.Text, _footNote.Font).Width > _footNote.Width) problems.Add("nota do rodapé cortada");
        if (_list.ContentHeight > _list.Height) problems.Add($"lista de serviços não cabe ({_list.ContentHeight} > {_list.Height})");
        if (!_cycleOpen && _detail.AutoScrollMinSize.Height > _detail.ClientSize.Height) problems.Add("detalhe precisa rolar com o ciclo fechado");
        problems.AddRange(_view.Overflows());
        return problems;
    }

    /// <summary>
    /// PNGs of the window in its main states at 100% and 150%, with SIMULATED data in a folder of its own under the
    /// temp folder (the user's readings, keys and connections are never touched; nothing is queried).
    /// </summary>
    internal static void RenderPreviews(string folder)
    {
        Directory.CreateDirectory(folder);
        var data = Path.Combine(Path.GetTempPath(), "QuotaDesk-previa-creditos");
        var empty = Path.Combine(data, "vazio");
        var full = Path.Combine(data, "com-leituras");
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(full);
        var now = DateTimeOffset.Now;
        void Reading(string id, CreditBalanceFacts facts, DateTimeOffset at) =>
            File.WriteAllText(Path.Combine(full, id + "-reading.json"), JsonSerializer.Serialize(new CreditReading(facts, at)));
        void Page(string id, PageCredits.Reading reading) => File.WriteAllText(PageCredits.PathFor(id, full), JsonSerializer.Serialize(reading));
        Reading("magnific", new CreditBalanceFacts(1240, 4000, 2760, "pro", false, now.AddDays(-28), now.AddDays(2)), now.AddMinutes(-3));
        Reading("higgsfield", new CreditBalanceFacts(300, 1200, 900, null, false, now.AddDays(-12), now.AddDays(18)), now.AddMinutes(-4));
        Reading("elevenlabs", new CreditBalanceFacts(41_000, 100_000, 59_000, "creator", false, now.AddDays(-21), now.AddDays(9)) { CycleSource = "API do ElevenLabs" }, now.AddMinutes(-2));
        ApiKeyStore.Save(full, "elevenlabs", "sk_previa_simulada_0000000000");
        Page("suno", new PageCredits.Reading(470, 2500, now.AddDays(1.4), now.AddMinutes(-20)));
        Page("heygen", new PageCredits.Reading(120, null, null, now.AddHours(-40)));
        File.WriteAllText(Path.Combine(full, "flow-reading.json"), JsonSerializer.Serialize(new FlowCredits.Reading(180, now.AddDays(6), now.AddMinutes(-15))));

        var saved = CreditChoice.Selected;
        using var emptyAgent = new CreativeCreditsAgent(empty, poll: false);
        using var fullAgent = new CreativeCreditsAgent(full, poll: false) { ConnectedOverride = _ => true };
        fullAgent.SetCheck("magnific", now.AddMinutes(-3), null, null);
        fullAgent.SetCheck("higgsfield", now.AddMinutes(-64), now.AddMinutes(-4), "o serviço não respondeu");
        fullAgent.SetCheck("elevenlabs", now.AddMinutes(-2), null, null);
        var shots = new (string Name, CreativeCreditsAgent Agent, string Id, bool Key, bool Cycle)[]
        {
            ("magnific-conectado", fullAgent, "magnific", false, false),
            ("magnific-ajustar-ciclo", fullAgent, "magnific", false, true),
            ("magnific-desconectado", emptyAgent, "magnific", false, false),
            ("higgsfield-falhou", fullAgent, "higgsfield", false, false),
            ("elevenlabs-sem-chave", emptyAgent, "elevenlabs", false, false),
            ("elevenlabs-colar-chave", emptyAgent, "elevenlabs", true, false),
            ("elevenlabs-conectado", fullAgent, "elevenlabs", false, false),
            ("flow-sem-leitura", emptyAgent, "flow", false, false),
            ("flow-ajustar-ciclo", fullAgent, "flow", false, true),
            ("suno-pela-central", fullAgent, "suno", false, false),
            ("suno-ajustar-ciclo", fullAgent, "suno", false, true),
            ("heygen-leitura-antiga", fullAgent, "heygen", false, false),
        };
        var report = new List<string>();
        try
        {
            foreach (var scale in new[] { 1f, 1.5f })
                foreach (var (name, agent, id, key, cycle) in shots)
                {
                    ForcedScale = scale;
                    using var dialog = new CreditsDialog(agent, _ => { })
                    {
                        StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false
                    };
                    dialog.Show();
                    dialog.SelectService(id);
                    dialog.OpenPanels(key, cycle);
                    Application.DoEvents();
                    using var bmp = new Bitmap(dialog.Width, dialog.Height);
                    dialog.DrawToBitmap(bmp, new Rectangle(Point.Empty, dialog.Size));
                    bmp.Save(Path.Combine(folder, $"{name}-{(int)(scale * 100)}.png"), ImageFormat.Png);
                    var problems = dialog.LayoutProblems();
                    report.Add($"{name} {(int)(scale * 100)}%: " + (problems.Count == 0 ? "ok" : string.Join("; ", problems)));
                    dialog.Close();
                }
        }
        finally
        {
            ForcedScale = null;
            CreditChoice.Selected = saved;
        }
        File.WriteAllLines(Path.Combine(folder, "conferencia-layout.txt"), report);
    }
}
