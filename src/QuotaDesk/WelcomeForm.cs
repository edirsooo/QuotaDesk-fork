using System.Drawing.Drawing2D;
using System.Reflection;

namespace AIUsageMonitor;

/// <summary>What the first window can change; the tray context owns the real state.</summary>
internal sealed class WelcomeHost
{
    public bool Modern { get; init; }
    public string? City { get; init; }
    public Action<bool> SetModern { get; init; } = _ => { };
    public Action<string> SetCast { get; init; } = _ => { };
    /// <summary>Looks a city up and keeps it. Ok = saved; Text = its full name, or why it was not.</summary>
    public Func<string, Task<(bool Ok, string Text)>> SetCity { get; init; } = _ => Task.FromResult((false, ""));
    /// <summary>Opens the window that connects the accounts, over this one.</summary>
    public Action<IWin32Window> ConnectAccounts { get; init; } = _ => { };
}

/// <summary>
/// The first window of a new installation: look, city and creative tools. Every choice is optional, saved at once and
/// also in Configurações, as the last line of each step says. Nothing is read from another computer.
/// </summary>
internal sealed class WelcomeForm : DarkForm
{
    internal const int Steps = 4;
    private static Color Accent => Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 200, 220);
    private static readonly Color Dim = Color.FromArgb(160, 168, 186);
    private readonly WelcomeHost _host;
    private readonly Panel _page = new() { Dock = DockStyle.Fill };
    private readonly Panel _foot = new() { Dock = DockStyle.Bottom };
    private readonly HashSet<string> _services = CreditChoice.Options.ToHashSet();
    private readonly List<Font> _fonts = [];
    private bool _modern, _busy;
    private string _cast = Cast.Current, _city, _savedCity, _cityNote = "";
    private bool _cityOk, _toolsSeen;
    private int _step, _builtDpi;

    public WelcomeForm(WelcomeHost host) : base("Boas-vindas")
    {
        _host = host;
        _modern = host.Modern;
        AutoScaleMode = AutoScaleMode.None;   // Build measures everything from the screen scale
        _city = _savedCity = host.City ?? "";
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Controls.Add(_page);
        Controls.Add(_foot);
        Bar.SendToBack();
        Build();
    }

    internal void ShowStep(int step) { _step = Math.Clamp(step, 0, Steps - 1); Build(); }
    internal int Step => _step;
    internal string CityNote => _cityNote;

    private float S => DeviceDpi / 96f;
    private int Px(float v) => (int)MathF.Round(v * S);
    private Font F(float size, FontStyle style = FontStyle.Regular)
    {
        var f = new Font("Segoe UI", size * 0.75f, style);   // points: Windows scales it, once
        _fonts.Add(f);
        return f;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (_builtDpi != DeviceDpi) Build(); }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); BeginInvoke(() => { if (!IsDisposed) { Build(); CenterToScreen(); } }); }   // after Windows applied its own size

    private void Build()
    {
        _builtDpi = DeviceDpi;
        SuspendLayout();
        Bar.Height = Px(TitleBar.LogicalHeight);
        Size = new Size(Px(720), Px(560 + TitleBar.LogicalHeight));
        _foot.Height = Px(72);
        foreach (var panel in new[] { _page, _foot })
        {
            foreach (Control c in panel.Controls.Cast<Control>().ToArray()) c.Dispose();
            panel.Controls.Clear();
        }
        foreach (var f in _fonts) f.Dispose();
        _fonts.Clear();
        switch (_step) { case 0: BuildLook(); break; case 1: BuildCity(); break; case 2: BuildCards(); break; default: BuildTools(); break; }
        var next = Button(_step == Steps - 1 || _step == 2 && !CardCatalog.Visible().Contains("creative") ? "Concluir" : "Continuar", true);
        next.Location = new Point(Px(720 - 32 - 150), Px(16));
        next.Click += (_, _) => Next();
        _foot.Controls.Add(next);
        if (_step > 0)
        {
            var back = Button("Voltar", false);
            back.Location = new Point(Px(32), Px(16));
            back.Click += (_, _) => ShowStep(_step - 1);
            _foot.Controls.Add(back);
        }
        _foot.Controls.Add(Text($"{_step + 1} de {(_step == 2 && !CardCatalog.Visible().Contains("creative") ? 3 : Steps)}", 300, 16, 120, 38, F(13), Dim, ContentAlignment.MiddleCenter));
        ResumeLayout(true);
    }

    private Label Text(string text, int x, int y, int w, int h, Font font, Color color, ContentAlignment align = ContentAlignment.TopLeft) =>
        new PlainLabel { Text = text, AutoSize = false, Location = new Point(Px(x), Px(y)), Size = new Size(Px(w), Px(h)), Font = font, ForeColor = color, BackColor = Color.Transparent, TextAlign = align, UseMnemonic = false };

    private Button Button(string text, bool primary)
    {
        var b = new Button { Text = text, Size = new Size(Px(150), Px(40)), FlatStyle = FlatStyle.Flat, Font = F(14, FontStyle.Bold), ForeColor = primary ? Theme.Skin(Color.FromArgb(8, 16, 22)) : Theme.Text, BackColor = primary ? Accent : Theme.Skin(Color.FromArgb(34, 38, 52)), UseMnemonic = false };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    private void Head(string title, string subtitle)
    {
        _page.Controls.Add(Text(title, 32, 22, 656, 38, F(25, FontStyle.Bold), Theme.Text));
        _page.Controls.Add(Text(subtitle, 32, 64, 656, 44, F(14), Dim));
    }

    private void Note(string text) => _page.Controls.Add(Text(text, 32, 450, 656, 30, F(13), Dim, ContentAlignment.MiddleLeft));

    private void BuildLook()
    {
        Head("Como você quer o painel?", "Escolha um estilo para começar.");
        var office = new LookCard(false, S) { Location = new Point(Px(32), Px(112)), Size = new Size(Px(318), Px(246)), Checked = !_modern, Font = F(15, FontStyle.Bold), AccessibleName = "Estilo Escritório" };
        var modern = new LookCard(true, S) { Location = new Point(Px(370), Px(112)), Size = new Size(Px(318), Px(246)), Checked = _modern, Font = F(15, FontStyle.Bold), AccessibleName = "Estilo Moderno" };
        office.Click += (_, _) => PickLook(false);
        modern.Click += (_, _) => PickLook(true);
        _page.Controls.Add(office);
        _page.Controls.Add(modern);
        if (!_modern && Cast.Available.Count > 1)
        {
            _page.Controls.Add(Text("Personagens", 32, 384, 120, 36, F(14), Theme.Text, ContentAlignment.MiddleLeft));
            var x = 152;
            foreach (var id in Cast.Available)
            {
                var pick = id;
                var b = Button(Cast.Label(id), id == _cast);
                b.Location = new Point(Px(x), Px(384));
                b.Size = new Size(Px(172), Px(36));
                b.Click += (_, _) => { _cast = pick; _host.SetCast(pick); Build(); };
                _page.Controls.Add(b);
                x += 182;
            }
        }
        Note("Dá para trocar quando quiser em Configurações → Aparência.");
    }

    private void PickLook(bool modern)
    {
        if (_modern == modern) return;
        _modern = modern;
        _host.SetModern(modern);
        Build();
    }

    private void BuildCity()
    {
        Head("Onde você está?", "A cidade acerta o céu, o clima e a luz do dia das salas. É opcional.");
        _page.Controls.Add(Text("Cidade", 32, 130, 300, 22, F(13), Dim));
        var frame = new Panel { Location = new Point(Px(32), Px(156)), Size = new Size(Px(490), Px(40)), BackColor = Theme.Skin(Color.FromArgb(22, 25, 40)), Padding = new Padding(Px(12), Px(10), Px(12), 0) };
        var box = new TextBox { Text = _city, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = frame.BackColor, ForeColor = Theme.Text, Font = F(16), PlaceholderText = "Ex.: Cidade Exemplo", MaxLength = 80, AccessibleName = "Cidade" };
        box.TextChanged += (_, _) => _city = box.Text;
        box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = SaveCityAsync(); } };
        frame.Controls.Add(box);
        _page.Controls.Add(frame);
        var save = Button(_busy ? "Procurando…" : "Usar cidade", false);
        save.Location = new Point(Px(538), Px(156));
        save.Enabled = !_busy;
        save.Click += (_, _) => _ = SaveCityAsync();
        _page.Controls.Add(save);
        _page.Controls.Add(Text(_cityNote, 32, 208, 656, 46, F(14), _cityOk ? Color.FromArgb(110, 220, 150) : Color.FromArgb(255, 170, 130)));
        _page.Controls.Add(Text("Só o nome digitado e a localização aproximada vão para o serviço de clima Open-Meteo. O QuotaDesk não usa a localização do Windows.", 32, 270, 656, 50, F(13), Dim));
        // the city lives in Configurações → Dados, and only in the Escritório (the Moderno has no weather).
        Note(_modern ? "O clima aparece no estilo Escritório; lá dá para trocar em Configurações → Dados." : "Dá para trocar ou desligar em Configurações → Dados.");
    }

    internal async Task<bool> SaveCityAsync()
    {
        var wanted = _city.Trim();
        if (_busy) return false;
        if (wanted.Length == 0) { (_cityOk, _cityNote) = (false, "Digite uma cidade ou clique em Continuar para deixar sem clima."); Build(); return false; }
        _busy = true;
        (_cityOk, _cityNote) = (true, "");
        Build();
        try { (_cityOk, _cityNote) = await _host.SetCity(wanted); if (_cityOk) _city = _savedCity = _cityNote; }
        finally { _busy = false; }
        if (_cityOk) _cityNote = "Pronto: " + _cityNote;
        if (!IsDisposed && _step == 1) Build();
        return _cityOk;
    }

    // A new installation starts with local tools. Choosing fewer never removes an account or its history.
    private void BuildCards()
    {
        Head("O que fica no seu painel?", "Marque o que usa. Você pode começar só com uma IA, Rotina e este computador.");
        var chosen = CardCatalog.Visible().ToHashSet();
        var checks = new Dictionary<string, DarkCheckBox>();
        var count = Text("", 32, 388, 656, 44, F(14, FontStyle.Bold), Accent, ContentAlignment.MiddleLeft);
        void RefreshChoices()
        {
            chosen = CardCatalog.Visible().ToHashSet();
            foreach (var (id, button) in checks)
            {
                button.Checked = chosen.Contains(id);
                button.Enabled = CardCatalog.IsAvailable(id) && (!button.Checked || chosen.Count > 1);
            }
            if (_foot.Controls.OfType<Button>().FirstOrDefault() is { } next)
                next.Text = chosen.Contains("creative") ? "Continuar" : "Concluir";
            if (_foot.Controls.OfType<Label>().FirstOrDefault() is { } counter)
                counter.Text = chosen.Contains("creative") ? $"3 de {Steps}" : "3 de 3";
            count.Text = chosen.Count == 1 ? "1 cartão visível" : $"{chosen.Count} cartões visíveis";
        }
        var i = 0;
        foreach (var id in CardCatalog.Order)
        {
            var name = CardCatalog.Name(id, "Este computador");
            var button = new DarkCheckBox
            {
                Text = name, AccessibleName = name, Checked = chosen.Contains(id), AutoCheck = false, AutoEllipsis = true,
                Location = new Point(Px(i % 2 == 0 ? 32 : 370), Px(110 + i / 2 * 54)),
                Size = new Size(Px(316), Px(46)), Font = F(16), ForeColor = Theme.Text, UseMnemonic = false
            };
            button.Click += (_, _) => { CardCatalog.SetHidden(id, chosen.Contains(id)); RefreshChoices(); };
            checks[id] = button;
            _page.Controls.Add(button);
            i++;
        }
        var minimal = Button("Codex, Rotina e PC", false);
        minimal.Location = new Point(Px(32), Px(340));
        minimal.Width = Px(208);
        minimal.Enabled = CardCatalog.TodoOn && CardCatalog.PcOn;
        minimal.Click += (_, _) => { CardCatalog.SelectCards(["codex","todo","pc"]); RefreshChoices(); };
        var all = Button("Mostrar todos", false);
        all.Location = new Point(Px(252), Px(340));
        all.Click += (_, _) => { CardCatalog.SelectCards(CardCatalog.All); RefreshChoices(); };
        _page.Controls.AddRange([minimal, all, count]);
        RefreshChoices();
        Note("Em Configurações → Aparência, ajuste os nomes, a ordem e os cartões por linha.");
    }

    private void BuildTools()
    {
        _toolsSeen = true;
        Head("Quais ferramentas criativas você usa?", "As marcadas aparecem no cartão Criativos. Você entra com as suas próprias contas.");
        for (var i = 0; i < CreditChoice.Catalog.Count; i++)
        {
            var service = CreditChoice.Catalog[i];
            int x = i % 2 == 0 ? 32 : 370, y = 116 + i / 2 * 52;
            var check = new DarkCheckBox { Text = service.Name, Checked = _services.Contains(service.Id), Location = new Point(Px(x), Px(y)), Size = new Size(Px(160), Px(40)), Font = F(15), ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, UseMnemonic = false };
            check.CheckedChanged += (_, _) => { if (check.Checked) _services.Add(service.Id); else _services.Remove(service.Id); };
            _page.Controls.Add(check);
            _page.Controls.Add(Text(How(service.Kind), x + 164, y, 154, 40, F(13), Dim, ContentAlignment.MiddleLeft));
        }
        var connect = Button("Conectar contas", false);
        connect.Location = new Point(Px(32), Px(396));
        connect.Click += (_, _) => { Keep(); _host.ConnectAccounts(this); };
        _page.Controls.Add(connect);
        _page.Controls.Add(Text("Sem conexão automática: abra o site na Central e o saldo é lido dali, ou digite à mão.", 198, 394, 490, 44, F(13), Dim, ContentAlignment.MiddleLeft));
        Note("Dá para mudar depois em Configurações → Provedores.");
    }

    internal static string How(CreditKind kind) => kind switch { CreditKind.Mcp => "conecta a conta", CreditKind.ApiKey => "chave da API", _ => "lê do site" };

    /// <summary>The marked services go to the card. At least one stays: with none marked, nothing changes.</summary>
    internal void Keep()
    {
        if (_services.Count == 0) return;
        foreach (var id in CreditChoice.All.Where(_services.Contains)) CreditChoice.SetShown(id, true);
        foreach (var id in CreditChoice.All.Where(id => !_services.Contains(id))) CreditChoice.SetShown(id, false);
    }

    private async void Next()
    {
        if (_busy) return;
        // a city typed and not saved yet is saved on Continuar (it used to be lost); if it is not found,
        // the note says so and the step stays, so the person can fix it or clear the box to go on without weather.
        if (_step == 1 && _city.Trim() is { Length: > 0 } wanted && !string.Equals(wanted, _savedCity.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            if (IsDisposed) return;
            if (!await SaveCityAsync())
            {
                // Revisão without internet the step would hold with no way out; say how to go on.
                if (!IsDisposed && _step == 1 && _cityNote.Length > 0) { _cityNote += " Para seguir sem clima, apague a cidade."; Build(); }
                return;
            }
            if (IsDisposed) return;
        }
        if (_step == 2 && !CardCatalog.Visible().Contains("creative")) { Close(); return; }
        if (_step < Steps - 1) { ShowStep(_step + 1); return; }
        Keep();
        Close();
    }

    /// <summary>closing with X or Esc keeps the tools already marked (only Concluir did).</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel && _toolsSeen && e.CloseReason == CloseReason.UserClosing) Keep();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { foreach (var f in _fonts) f.Dispose(); _fonts.Clear(); }
    }

    /// <summary>One of the two looks: a small picture, its name and a line about it.</summary>
    private sealed class LookCard : RadioButton
    {
        private readonly bool _modern;
        private readonly float _s;
        private readonly Bitmap? _room;

        public LookCard(bool modern, float s)
        {
            (_modern, _s) = (modern, s);
            AutoCheck = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
            if (modern) return;
            var assembly = Assembly.GetExecutingAssembly();
            var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(".voxel-office-day.png", StringComparison.Ordinal));
            using var stream = name is null ? null : assembly.GetManifestResourceStream(name);
            if (stream is not null) _room = new Bitmap(stream);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Theme.Skin(Color.FromArgb(22, 25, 36)));
            int P(float v) => (int)MathF.Round(v * _s);
            var picture = new Rectangle(P(12), P(12), Width - P(24), P(138));
            if (_room is not null)
            {
                // The middle of the room, filling the frame without stretching.
                var ratio = picture.Width / (float)picture.Height;
                var h = Math.Min(_room.Height, (int)(_room.Width / ratio));
                var w = Math.Min(_room.Width, (int)(h * ratio));
                g.DrawImage(_room, picture, new Rectangle((_room.Width - w) / 2, (_room.Height - h) / 2, w, h), GraphicsUnit.Pixel);
            }
            else
            {
                using var back = new SolidBrush(Color.FromArgb(30, 32, 36));
                g.FillRectangle(back, picture);
                Color[] tones = [Color.FromArgb(60, 150, 255), Color.FromArgb(255, 120, 60), Color.FromArgb(70, 190, 110)];
                for (var i = 0; i < 3; i++)
                {
                    var card = new Rectangle(picture.X + P(14 + i * 91), picture.Y + P(16), P(82), P(106));
                    using var fill = new SolidBrush(Color.FromArgb(44, 47, 52));
                    using var tone = new SolidBrush(tones[i]);
                    using var rest = new SolidBrush(Theme.Skin(Color.FromArgb(76, 80, 88)));
                    g.FillRectangle(fill, card);
                    g.FillRectangle(tone, card.X, card.Y, P(30), P(3));
                    g.FillEllipse(tone, card.X + P(10), card.Y + P(16), P(18), P(18));
                    g.FillRectangle(rest, card.X + P(36), card.Y + P(22), P(36), P(5));
                    for (var k = 0; k < 2; k++)
                    {
                        g.FillRectangle(rest, card.X + P(10), card.Y + P(54 + k * 22), P(62), P(6));
                        g.FillRectangle(tone, card.X + P(10), card.Y + P(54 + k * 22), P(24 + 14 * ((i + k) % 3)), P(6));
                    }
                }
            }
            TextRenderer.DrawText(g, _modern ? "Moderno" : "Escritório", Font, new Rectangle(P(14), P(160), Width - P(28), P(26)), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            using var small = new Font("Segoe UI", 13 * _s, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, _modern ? "Só os cartões, limpo e discreto, sem personagens" : "Salas com personagens, céu e clima da sua cidade", small, new Rectangle(P(14), P(188), Width - P(28), P(46)), Dim, TextFormatFlags.Left | TextFormatFlags.WordBreak);
            using var pen = new Pen(Checked || Focused ? Accent : Theme.Skin(Color.FromArgb(52, 58, 76)), Checked ? P(3) : P(1)) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void Dispose(bool disposing) { if (disposing) _room?.Dispose(); base.Dispose(disposing); }
    }
}
