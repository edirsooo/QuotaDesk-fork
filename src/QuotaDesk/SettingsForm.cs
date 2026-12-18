using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>What the settings window can change; supplied by the tray context, which owns the real state.</summary>
internal sealed class SettingsHost
{
    public required AppSettings Settings { get; init; }
    public Action<int> SetPanelColumns { get; init; } = _ => { };
    public bool DemoHardware { get; init; }
    public Action MacChanged { get; init; } = () => { };
#if WITH_CENTRAL
    public CentralSettings Central { get; init; } = new() { Volatile = true };
    /// <summary>"Embaixo" or "À direita", applied to an open Central too; without it the choice is only saved.</summary>
    public Action<string>? SetCardsPosition { get; init; }
#endif
    public required Func<bool> GetTopMost { get; init; }
    public required Action<bool> SetTopMost { get; init; }
    public Action<bool, DockPreferences>? ChangeDock { get; init; }
    public required Action<bool> SetCloseOnClickOutside { get; init; }
    public Action<bool> SetCardsOnly { get; init; } = _ => { };
    public Action<bool> SetModern { get; init; } = _ => { };
    public Action OpenWelcome { get; init; } = () => { };
    public required Action<bool> SetWeather { get; init; }
    public required Func<Task> ChooseCity { get; init; }
    public required Action Refresh { get; init; }
    public required Action OpenCredits { get; init; }
    public required Action TestNotification { get; init; }
    public required Action AppearanceChanged { get; init; }
    /// <summary>Settings → PC changed: start/stop the reading and repaint.</summary>
    public Action PcChanged { get; init; } = () => { };
    public Action ResetPanelSize { get; init; } = () => { };
    public Action TodoChanged { get; init; } = () => { };
    public Action TestChime { get; init; } = () => { };
    public Action OpenTodo { get; init; } = () => { };
    public Action TestPcNotification { get; init; } = () => { };
    public ExtrasHost Extras { get; init; } = new();
    public required Action HidePanel { get; init; }
    public required Action Exit { get; init; }
}

/// <summary>
/// Gear button → Configurações: every option that used to live only in the tray menu, in tabs. Each change saves at once; nothing here touches other tools' configuration.
/// </summary>
internal sealed partial class SettingsForm : DarkForm
{
    private static Color Back => Theme.Modern ? Theme.ModernBg : Color.FromArgb(12, 14, 24);
    private static Color Row => Theme.Modern ? Theme.ModernRaised : Color.FromArgb(22, 25, 40);
    private static Color Accent => Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 200, 220);
    private readonly SettingsHost _host;
    private static bool _previewingNotices;   // "Ouvir os sons dos avisos" is playing
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = Back, AutoScroll = true, Padding = new Padding(24, 8, 22, 16) };
    // Side menu: nine tabs no longer fit in one line; a column reads better and takes the keyboard.
    private readonly Panel _nav = new() { Dock = DockStyle.Left, Width = 178, BackColor = Color.FromArgb(10, 12, 21), Padding = new Padding(0, 14, 0, 0) };
    private readonly Panel _divider = new() { Dock = DockStyle.Left, Width = 1 };
    private readonly Dictionary<(bool Modern, float Size, FontStyle Style), Font> _fonts = [];
    private string _tab = "Geral";
    internal static readonly string[] Tabs = { "Geral", "Aparência", "Som", "Avisos", "Dados", "Provedores", "PC", "Conexões", "Central" };

    public SettingsForm(SettingsHost host) : base("Configurações")
    {
        _host = host;
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        Font = RowFont(10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(860, 600 + TitleBar.LogicalHeight);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        // Dark scroll bar for the list of rows (the default one is a white strip on this window).
        _body.HandleCreated += (_, _) => SetWindowTheme(_body.Handle, "DarkMode_Explorer", null);
        Controls.Add(_body);
        Controls.Add(_divider);   // the menu's edge
        Controls.Add(_nav);
        Bar.SendToBack(); // last in z-order = docked first = on top of everything
        foreach (var name in Tabs.Reverse())
        {
            var item = new NavItem(name) { Dock = DockStyle.Top, Height = 40, TabIndex = Array.IndexOf(Tabs, name), Tag = name };
            item.Click += (_, _) => { if (_tab == name) return; _tab = name; Build(); item.Focus(); };
            _nav.Controls.Add(item);
        }
        Build();
        // The Criativos combo follows services shown or hidden elsewhere (credits dialog, Central) and the mouse wheel on
        // the card while this window is open; unsubscribed on close.
        CreditChoice.ShownChanged += CreditsChangedElsewhere;
        CreditChoice.Changed += CreditsChangedElsewhere;
        CreditChoice.CentralChanged += CreditsChangedElsewhere;
        FormClosed += (_, _) =>
        {
            CreditChoice.ShownChanged -= CreditsChangedElsewhere;
            CreditChoice.Changed -= CreditsChangedElsewhere;
            CreditChoice.CentralChanged -= CreditsChangedElsewhere;
        };
    }

    private bool _creditsRebuildQueued, _appearanceRebuildQueued, _changingCards;
    private Action? _refreshDockOptions;

    internal void RefreshDockOptions() => _refreshDockOptions?.Invoke();

    /// <summary>Rebuilds the Provedores tab once, after the event that changed the services (never inside it).</summary>
    private void CreditsChangedElsewhere()
    {
        if (_tab != "Provedores" || _creditsRebuildQueued || IsDisposed || !IsHandleCreated) return;
        _creditsRebuildQueued = true;
        try
        {
            BeginInvoke(() =>
            {
                _creditsRebuildQueued = false;
                if (IsDisposed || _tab != "Provedores") return;
                // The list and the keyboard stay where they were: several are switched in a row.
                var focused = Toggles(_body).FirstOrDefault(t => t.Focused)?.AccessibleName;
                Rebuild(() => { if (focused is not null) Toggles(_body).FirstOrDefault(t => t.AccessibleName == focused && t.Enabled)?.Focus(); });
            });
        }
        catch (InvalidOperationException) { _creditsRebuildQueued = false; }
    }

    /// <summary>
    /// The cards' position, order or visibility changed in the Central or on the panel: the open Aparência tab shows it,
    /// without saving anything. This window's own changes are already on screen.
    /// </summary>
    internal void RefreshAppearanceCards()
    {
        if (_changingCards || _tab != "Aparência" || _appearanceRebuildQueued || IsDisposed || !IsHandleCreated) return;
        _appearanceRebuildQueued = true;
        try
        {
            BeginInvoke(() =>
            {
                _appearanceRebuildQueued = false;
                if (IsDisposed || _tab != "Aparência") return;
                var selected = _cardList is { IsDisposed: false, SelectedItems.Count: > 0 } before ? (string)before.SelectedItems[0].Tag! : null;
                var focused = _cardList is { IsDisposed: false, Focused: true };
                Rebuild(() =>
                {
                    if (_cardList is not { IsDisposed: false } list) return;
                    foreach (ListViewItem item in list.Items)
                        if ((string)item.Tag! == selected) item.Selected = item.Focused = true;
                    if (focused) list.Focus();
                });
            });
        }
        catch (InvalidOperationException) { _appearanceRebuildQueued = false; }
    }

    /// <summary>The open tab again, scrolled where it was.</summary>
    private void Rebuild(Action restore)
    {
        var at = _body.AutoScrollPosition;
        Build();
        restore();
        _body.AutoScrollPosition = new Point(-at.X, -at.Y);
    }

    /// <summary>A change to the cards made here: the lists are already right, so no rebuild follows it.</summary>
    private void ChangingCards(Action change)
    {
        var was = _changingCards;
        _changingCards = true;
        try { change(); }
        finally { _changingCards = was; }
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string? app, string? ids);

    /// <summary>Previews: switch tab without a click.</summary>
    internal void ShowTab(string name) { _tab = name; Build(); }
    /// <summary>For the previews: the last rows of the tab (the list scrolled to the end).</summary>
    internal void ScrollToEnd() { _body.PerformLayout(); _body.AutoScrollPosition = new Point(0, _body.DisplayRectangle.Height); _body.VerticalScroll.Value = _body.VerticalScroll.Maximum; _body.PerformLayout(); }

    internal void ScrollToActionList()
    {
        _body.PerformLayout();
        var group = _body.Controls.Cast<Control>().FirstOrDefault(c => c.Controls.OfType<ListView>().Any(v => v.AccessibleName == "Atalhos deste PC"));
        if (group != null) _body.AutoScrollPosition = new Point(0, Math.Max(0, group.Top - Px(60)));
    }

    internal ComboBox? FindCreditComboForTests()
    {
        ComboBox? Walk(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is ComboBox cb && cb.Items.Cast<object>().Any(i => i?.ToString() == "Magnific")) return cb;
                if (Walk(c) is { } found) return found;
            }
            return null;
        }
        return Walk(_body);
    }

    internal void RefreshCentralTabs() { if (_tab == "Central") Build(); }

    /// <summary>The style or "only the cards" changed: the open tab is rebuilt after the click that changed it.</summary>
    internal void PanelStyleChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!IsDisposed) Rebuild(() => { }); }); } catch (InvalidOperationException) { }
    }

    // The rows are measured in the monitor's scale as they are built: born or moved to another scale, they are built again.
    private int _builtDpi;
    private void RebuildForDpi()
    {
        if (!IsHandleCreated || _builtDpi == DeviceDpi) return;
        // After the message: Windows applies its own size first.
        try { BeginInvoke(() => { if (!IsDisposed && _builtDpi != DeviceDpi) Rebuild(() => { }); }); } catch (InvalidOperationException) { }
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); FitWorkingArea(); RebuildForDpi(); }

    private void Build()
    {
        _builtDpi = DeviceDpi;
        _refreshDockOptions = null;
        Font = RowFont(10f);
        _body.BackColor = Back;
        _nav.BackColor = Theme.Modern ? Theme.ModernCard : Color.FromArgb(10, 12, 21);
        _nav.AutoScroll = true;
        _divider.BackColor = Theme.Modern ? Theme.ModernEdge : Color.FromArgb(30, 34, 54);
        foreach (var item in _nav.Controls.OfType<NavItem>())
        {
            item.Selected = (string)item.Tag! == _tab;
            item.Font = RowFont(10.5f, item.Selected || !Theme.Modern ? FontStyle.Bold : FontStyle.Regular);
            item.Invalidate();
        }
        _body.SuspendLayout();
        foreach (Control c in _body.Controls.Cast<Control>().ToList()) c.Dispose();
        _body.Controls.Clear();
        var s = _host.Settings;
        var rows = new List<Control>();
        if (Theme.Modern)
            rows.Add(new Label { Text = _tab, Font = RowFont(17f, FontStyle.Bold), Height = Px(56),
                ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft });
        switch (_tab)
        {
            case "Geral":
                if (PublicRelease.Installed)
                {
                    rows.Add(ActionRow("Atualizar QuotaDesk", $"Versão {PublicRelease.Current} · GitHub", "Verificar", async () => await PublicRelease.Check()));
                    rows.Add(ToggleRow("Avisar sobre novas versões", "Consulta o GitHub ao abrir e a cada 12 horas. Só instala com sua confirmação.",
                        s.CheckPublicReleases, on => { s.CheckPublicReleases = on; s.Save(); }));
                }
                rows.Add(ToggleRow("Sempre no topo", "Mantém o painel acima das outras janelas", _host.GetTopMost(), _host.SetTopMost));
                rows.Add(ToggleRow("Fechar ao clicar fora", "Um clique em outra janela esconde o painel. Em tela cheia (F11) ele nunca fecha sozinho",
                    s.CloseOnClickOutside, on => { s.CloseOnClickOutside = on; s.Save(); _host.SetCloseOnClickOutside(on); }));
                rows.Add(ToggleRow("Iniciar com o Windows", "Abre o QuotaDesk na bandeja ao entrar no Windows", Startup.IsEnabled, Startup.Set));
                AddDockRows(rows);
                rows.Add(ToggleRow("Rotina", "Tarefas do dia, lembretes e metas: o cartão Rotina, o personagem da organização e o medidor na barra lateral",
                    s.TodoEnabled, on => { s.TodoEnabled = on; s.Save(); _host.TodoChanged(); }));
                rows.Add(ActionRow("Abrir a rotina", "Criar, editar e marcar tarefas; agendar lembretes", "Abrir", _host.OpenTodo));
                rows.Add(ChoiceRow("Virada do dia da rotina", "Até esta hora, o que você marca de madrugada ainda conta para o dia anterior",
                    ["Meia-noite", "1h", "2h", "3h", "4h", "5h", "6h"], Math.Clamp(s.TodoDayTurnHour, 0, 6),
                    i => { s.TodoDayTurnHour = i; TodoDay.TurnHour = i; s.Save(); _host.TodoChanged(); }));
                rows.Add(ActionRow("Tamanho do painel", "Arraste as bordas ou encaixe com Win + setas: o layout se reorganiza e o painel não fecha ao clicar fora",
                    "Restaurar", _host.ResetPanelSize));
                rows.Add(ActionRow("Boas-vindas", "Refaz as escolhas iniciais: estilo do painel, cidade e ferramentas criativas", "Abrir", () => { Close(); _host.OpenWelcome(); }));
                rows.Add(ActionRow("Minimizar para a bandeja", "Esconde o painel (Esc faz o mesmo)", "Minimizar", () => { _host.HidePanel(); Close(); }));
                rows.Add(ActionRow("Desligar o QuotaDesk", "Fecha o app e o ícone da bandeja", "Desligar", () => { Close(); _host.Exit(); }));
                break;
            case "Aparência":
                rows.Add(ChoiceRow("Modelo de painel", "Escritório: salas voxel com os personagens. Moderno: cartões limpos e minimalistas, sem personagens",
                    ["Escritório", "Moderno"], s.PanelStyle == "modern" ? 1 : 0,
                    i => SaveAppearance(i == 1, s.ModernBackground, s.ModernAccent)));
                // each style shows only what it has. The Moderno has no rooms, characters, pixel signs nor
                // the mono font; what was chosen for the Escritório stays saved for when it comes back.
                if (s.PanelStyle == "modern")
                {
                    AddThemeRows(rows);
                    AddCardRows(rows);
                    break;
                }
                rows.Add(ToggleRow("Só os cartões", "Tira salas e personagens do painel e da Central",
                    s.CardsOnly, on => { s.CardsOnly = on; s.Save(); _host.SetCardsOnly(on); }));
                if (Cast.Available.Count > 1 && !s.CardsOnly)
                {
                    var ids = Cast.Available;
                    var labels = ids.Select(Cast.Label).ToArray();
                    var currentIndex = Math.Max(0, ids.ToList().IndexOf(Cast.Current));
                    rows.Add(ChoiceRow("Elenco de personagens", "Escolhe qual conjunto de personagens aparece nas salas voxel (o botão da barra também alterna)",
                        labels, currentIndex, i =>
                        {
                            Cast.Set(ids[i]);
                            s.CastId = Cast.Current;
                            s.AltCast = Cast.Chosen;
                            s.Save();
                            _host.AppearanceChanged();
                        }));
                }
                rows.Add(ToggleRow("Fonte JetBrains Mono", "Textos de cartões, datas e dicas. Desligada usa a fonte do Windows",
                    s.BundledFont, on => { s.BundledFont = on; s.Save(); Theme.UseBundledFont = on; _host.AppearanceChanged(); }));
                rows.Add(Info("Letreiros pixel", "Título, nomes e percentuais usam a fonte pixel própria do QuotaDesk"));
                AddCardRows(rows);
                break;
            case "Som":
            {
                var rooms = s.PanelStyle != "modern" && !s.CardsOnly;
                var sound = (Panel)ToggleRow(rooms ? "Som do painel" : "Música do painel",
                    rooms ? "Música baixinha e pequenos efeitos dos personagens. Só toca com o painel aberto" : "Música baixinha enquanto o painel ou outra janela do QuotaDesk está aberta",
                    PanelSound.Enabled, on => PanelSound.Enabled = on);
                // The speaker button and the slider can turn it on or off too: the switch follows.
                var toggle = sound.Controls.OfType<ToggleSwitch>().First();
                void Follow() { if (toggle.Checked != PanelSound.Enabled) toggle.Checked = PanelSound.Enabled; }
                PanelSound.Changed += Follow;
                toggle.Disposed += (_, _) => PanelSound.Changed -= Follow;
                rows.Add(sound);
                rows.Add(SoundRow(SoundChannel.Music(hold: false), "Tocar a música", "Desligada, os efeitos continuam (se houver)", () => PanelSound.Music, on => PanelSound.SwitchMusic(on, hold: false)));
                rows.Add(VolumeRow(SoundChannel.Music(hold: false), "Volume da música", "No painel, passe o mouse no alto-falante; na Central, clique nele"));
                var sets = PanelSound.Sets;
                rows.Add(ChoiceRow("Músicas", "Lo-fi e as trilhas de jogo, embaralhadas. No painel, clique direito no alto-falante para pular a música",
                    sets.Select(x => x.Label).ToArray(), Math.Max(0, Array.FindIndex(sets, x => x.Id == PanelSound.Set)), i => PanelSound.Set = sets[i].Id));
                if (rooms)
                {
                    rows.Add(SoundRow(SoundChannel.Effects(hold: false), "Efeitos dos personagens", "Teclado, bocejo, despertador, caneta, miado e a comemoração. Só no Escritório com as salas",
                        () => PanelSound.Effects, on => PanelSound.SwitchEffects(on, hold: false)));
                    rows.Add(VolumeRow(SoundChannel.Effects(hold: false), "Volume dos efeitos", "Separado da música, para nivelar um com o outro"));
                }
                if (!PanelSound.Available)
                    rows.Add(Info("Som indisponível", "O Windows não conseguiu tocar neste computador. Confira o dispositivo de áudio e abra o QuotaDesk de novo"));
                break;
            }
            case "Avisos":
                rows.Add(ToggleRow("Avisar quando a cota renovar", "Balão do Windows quando uma janela de 5 horas, semanal ou mensal renova",
                    s.NotifyRenewals, on => { s.NotifyRenewals = on; s.Save(); }));
                rows.Add(ToggleRow("Avisar quando o plano mudar", "Limite de 5 horas que some ou volta, plano ou franquia novos, ciclo reiniciado e conta sem leitura por 36 h",
                    s.NotifyPlanChanges, on => { s.NotifyPlanChanges = on; s.Save(); }));
                rows.Add(ActionRow("Testar aviso", "Mostra um balão de exemplo agora", "Testar", _host.TestNotification));
                rows.Add(ToggleRow("Som nos lembretes", "Toca um aviso curto quando chega a hora de um lembrete da rotina",
                    s.TodoSound, on => { s.TodoSound = on; s.Save(); }));
                rows.Add(ActionRow("Testar som do lembrete", "Toca o aviso agora", "Tocar", _host.TestChime));
                rows.Add(ToggleRow("Som próprio de cada aviso", "Cota, plano, créditos, leitura, render, PC e atualização: cada um com o seu som",
                    s.NoticeSounds, on => { s.NoticeSounds = on; NoticeSound.Enabled = on; s.Save(); }));
                {
                    int[] levels = [20, 40, 60, 80, 100];
                    rows.Add(ChoiceRow("Volume dos sons de aviso", "Independe do som do painel",
                        levels.Select(v => $"{v}%").ToArray(), Math.Max(0, Array.IndexOf(levels, s.NoticeVolume)),
                        i => { s.NoticeVolume = levels[i]; NoticeSound.Volume = levels[i]; NoticeSound.Reset(); s.Save(); NoticeSound.Play(NoticeSound.Kind.Renewal); }));
                }
                rows.Add(ActionRow("Ouvir os sons dos avisos", string.Join(" · ", Enum.GetValues<NoticeSound.Kind>().Select(NoticeSound.Describe)), "Ouvir", async () =>
                {
                    // a second click while playing took "on" as the value to restore, leaving the notice
                    // sounds on with the switch off. One preview at a time, and the saved setting is restored.
                    if (_previewingNotices) return;
                    _previewingNotices = true;
                    try
                    {
                        NoticeSound.Enabled = true;
                        foreach (var k in Enum.GetValues<NoticeSound.Kind>()) { NoticeSound.Play(k); await Task.Delay(1500); }
                    }
                    finally
                    {
                        NoticeSound.Enabled = s.NoticeSounds;
                        _previewingNotices = false;
                    }
                }));
                rows.Add(Info("Som do Windows junto", "Para ouvir só o som do QuotaDesk: Configurações do Windows → Sistema → Notificações → QuotaDesk → desligue \"Reproduzir um som\""));
                rows.Add(ToggleRow("Avisar créditos vencendo", "Créditos da assinatura que vão sobrar na renovação e leitura de saldo que parou de funcionar: no cartão Criativos e um aviso por ciclo",
                    s.NotifyCreditAlerts, on => { s.NotifyCreditAlerts = on; s.Save(); _host.AppearanceChanged(); }));
                {
                    int[] days = [1, 2, 3, 5, 7];
                    rows.Add(ChoiceRow("Antecedência do aviso de créditos", "Quantos dias antes da renovação o aviso aparece",
                        days.Select(d => d == 1 ? "1 dia" : $"{d} dias").ToArray(), Math.Max(0, Array.IndexOf(days, s.CreditExpiryDays)),
                        i => { s.CreditExpiryDays = days[i]; s.Save(); _host.AppearanceChanged(); }));
                }
                break;
            case "Conexões":   // Telegram and updates
            {
                var x = _host.Extras;
                rows.Add(ToggleRow("Telegram", "Avisos, lembretes da rotina e um resumo diário no seu Telegram, também fora de casa",
                    s.TelegramEnabled, on => { s.TelegramEnabled = on; s.Save(); Build(); }));
                rows.Add(ActionRow("Conectar o bot", TelegramBot.HasToken ? x.TelegramStatus() : "Crie um bot no @BotFather e cole o token", TelegramBot.HasToken ? "Trocar" : "Conectar",
                    async () => { await x.TelegramConnect(this); Build(); }));
                if (s.TelegramEnabled && s.TelegramChat is not null)
                {
                    rows.Add(ToggleRow("Avisos no Telegram", "Cota renovada, plano mudou, créditos vencendo, leitura quebrada, render terminou",
                        s.TelegramAlerts, on => { s.TelegramAlerts = on; s.Save(); }));
                    rows.Add(ToggleRow("Lembretes da rotina no Telegram", "Cada lembrete chega no celular na hora marcada",
                        s.TelegramReminders, on => { s.TelegramReminders = on; s.Save(); }));
                    int[] hours = [-1, 7, 8, 9, 12, 18, 21];
                    rows.Add(ChoiceRow("Resumo do dia", "Cotas, créditos, PC e rotina numa mensagem por dia",
                        hours.Select(h => h < 0 ? "Desligado" : $"{h}h").ToArray(), Math.Max(0, Array.IndexOf(hours, s.TelegramSummaryHour)),
                        i => { s.TelegramSummaryHour = hours[i]; s.TelegramSummaryDay = null; s.Save(); }));
                    rows.Add(ActionRow("Testar o Telegram", "Manda uma mensagem de exemplo com o resumo de agora", "Enviar", x.TelegramTest));
                }
                rows.Add(Info("WhatsApp", "Sem API gratuita para mandar mensagens do PC; o Telegram cobre avisos e resumo"));
                if (AutoUpdater.IsPublisher) rows.Add(Info("Atualizações para os outros PCs", x.UpdateStatus()));
                else
                {
                    rows.Add(ToggleRow("Atualizar pela rede local", "Baixa a versão nova do PC da rede local que publica (assinada) e reinicia quando nada estiver trabalhando",
                        s.AutoUpdate, on => { s.AutoUpdate = on; s.Save(); }));
                    rows.Add(ActionRow("PC que publica as atualizações", s.UpdateSource is { Length: > 0 } src ? src : "não definido (ex.: MeuPC:8790)", "Alterar", () =>
                    {
                        var v = TextPrompt.Ask(this, "Atualização automática", "Nome ou IP do PC que publica as atualizações, com a porta (ex.: MeuPC:8790):", s.UpdateSource ?? "");
                        if (v is null) return;
                        s.UpdateSource = v.Length == 0 ? null : v;
                        s.Save();
                        Build();
                    }));
                    rows.Add(ActionRow("Verificar atualização na rede local", x.UpdateStatus(), "Verificar", async () => { var r = await x.UpdateCheck(); MessageBox.Show(this, r, "QuotaDesk · Atualização"); Build(); }));
                }
                break;
            }
            case "Dados":
                rows.Add(ActionRow("Atualizar cotas agora", "Lê de novo todas as ferramentas (F5 no painel)", "Atualizar", _host.Refresh));
                rows.Add(ActionRow("Histórico e custos", "Gráfico da semana, quanto de cada cota foi usado antes de renovar e quanto custa cada crédito", "Abrir", _host.Extras.OpenHistory));
                if (s.PanelStyle != "modern" && !s.CardsOnly)
                rows.Add(ToggleRow("Clima real na janela", "Open-Meteo; envia só a localização aproximada da cidade",
                    s.WeatherEnabled, on =>
                    {
                        // No city yet: the city is asked first, and the switch then shows what was really saved.
                        if (on && s.Latitude is null) BeginInvoke(async () => { await _host.ChooseCity(); if (!IsDisposed) Build(); });
                        else
                        {
                            _host.SetWeather(on);
                            // Not saved: the switch goes back to the saved value.
                            if (s.WeatherEnabled != on) BeginInvoke(() => { if (!IsDisposed) Build(); });
                        }
                    }));
                if (s.PanelStyle != "modern" && !s.CardsOnly)
                    rows.Add(ActionRow("Cidade do clima", s.City ?? "não definida", "Alterar", async () => { await _host.ChooseCity(); if (!IsDisposed) Build(); }));
                rows.Add(ActionRow("Pasta de dados", "Só um atalho: abre a pasta onde o QuotaDesk guarda configurações e leituras (sem senhas). Nada a configurar", "Abrir", () =>
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ClaudeIntegration.DataDirectory) { UseShellExecute = true }); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                }));
                break;
            case "Provedores":
                rows.Add(ActionRow("Créditos criativos", "Magnific, Higgsfield, Suno, HeyGen e outros: conectar, escolher os do cartão e definir o ciclo", "Configurar",
                    // Not modal: the combo follows through the CreditChoice events (CreditsChangedElsewhere).
                    () => _host.OpenCredits()));
                var shownIds = CreditChoice.Options.ToArray();
                rows.Add(ChoiceRow("Serviço no cartão Criativos", "A roda do mouse no cartão também alterna",
                    shownIds.Select(CreditChoice.Name).ToArray(), CreditChoice.Index, i =>
                    {
                        // By id, as the list was when drawn: services shown or hidden meanwhile do not shift the choice.
                        if (i >= shownIds.Length || !CreditChoice.Options.Contains(shownIds[i])) { BeginInvoke(() => { if (!IsDisposed) Build(); }); return; }
                        if (shownIds[i] == CreditChoice.Selected) return;
                        // Saved first, shown after: a failed write puts the previous service back in the
                        // settings and in the combo, and says so; the card never shows a choice that was not saved.
                        var before = s.CreativeProvider;
                        s.CreativeProvider = shownIds[i];
                        if (!s.Save())
                        {
                            s.CreativeProvider = before;
                            BeginInvoke(() =>
                            {
                                if (IsDisposed) return;
                                Build();
                                MessageBox.Show(this, "Não foi possível salvar a escolha. O serviço anterior continua no cartão Criativos.", "QuotaDesk · Configurações");
                            });
                            return;
                        }
                        CreditChoice.Selected = shownIds[i];
                        _host.AppearanceChanged();
                    }));
                foreach (var service in CreditChoice.Catalog) rows.Add(ServiceRow(service));
                if (ModelChoice.Options.Count > 1)
                    rows.Add(ChoiceRow("Grupo do Antigravity", "Cota mostrada no cartão, na barra lateral e na bandeja",
                        ModelChoice.Options.ToArray(), ModelChoice.Index, i => ModelChoice.Step(i - ModelChoice.Index)));
                break;
            case "Central":
#if WITH_CENTRAL
                rows.Add(Info("Abas ao abrir a Central", "Deixe ao menos uma marcada. Feche e reabra a Central para aplicar."));
                rows.Add(CentralTabList());
#else
                rows.Add(Info("Central", "Indisponível nesta compilação."));
#endif
                break;
            case "PC":
            {
                void Changed() { s.Save(); _host.PcChanged(); }
                Control Limit(string title, string subtitle, int[] values, string unit, Func<int> get, Action<int> set) =>
                    ChoiceRow(title, subtitle, values.Select(v => $"{v} {unit}").ToArray(), Math.Max(0, Array.IndexOf(values, get())), i => { set(values[i]); Changed(); });
                rows.Add(Section("Monitoramento", first: true));
                rows.Add(ToggleRow("Monitorar o computador", "Cartão PC no painel e anel na barra lateral: CPU, GPU, memória, discos e tarefas pesadas",
                    s.PcMonitor, on => { s.PcMonitor = on; Changed(); }));
                AddPcPreferences(rows);
                rows.Add(Section("Avisos"));
                rows.Add(ToggleRow("Avisar problemas do computador", "Só para situação mantida por minutos: calor, memória ou VRAM no limite, pouco espaço em disco",
                    s.NotifyPcAlerts, on => { s.NotifyPcAlerts = on; s.Save(); }));
                rows.Add(ToggleRow("Avisar quando o render terminar", "Balão quando uma renderização ou exportação detectada acaba",
                    s.NotifyRenderDone, on => { s.NotifyRenderDone = on; s.Save(); }));
                rows.Add(ActionRow("Testar aviso de render", "Mostra um balão de exemplo agora", "Testar", _host.TestPcNotification));
                rows.Add(Section("Limites"));
                rows.Add(Limit("Alerta de espaço livre", "No disco principal", [25, 50, 100, 200], "GB", () => s.PcDiskFreeGb, v => s.PcDiskFreeGb = v));
                rows.Add(Limit("Alerta de memória", "RAM ocupada por mais de 2 minutos", [85, 90, 95], "%", () => s.PcRamLimit, v => s.PcRamLimit = v));
                rows.Add(Limit("Alerta de temperatura da GPU", "Mantida por mais de 2 minutos", [80, 85, 90], "°C", () => s.PcGpuTempLimit, v => s.PcGpuTempLimit = v));
                rows.Add(Limit("Alerta de temperatura da CPU", "Mantida por mais de 3 minutos fora de um render (durante o render o calor é esperado)",
                    [90, 95, 97, 100], "°C", () => s.PcCpuTempLimit, v => s.PcCpuTempLimit = v));
                if (!_host.DemoHardware && (MacQuota.Enabled || s.MacMonitor is true))
                {
                    rows.Add(ToggleRow("Monitorar o Mac", "Usa o perfil SSH mac deste computador. Rotina continua disponível no painel.",
                        MacConfig.Present(s), on =>
                        {
                            var before = s.MacMonitor;
                            s.MacMonitor = on;
                            if (s.Save()) _host.MacChanged();
                            else { s.MacMonitor = before; CardCatalog.Warn?.Invoke(CardCatalog.SaveFailedText); }
                            if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) Rebuild(() => { }); });
                        }));
                    // The Mac: address and user from ~/.ssh/config ("Host mac"); the T3 page typed here or found in Tailscale.
                    rows.Add(Section(MacConfig.Name));
                    rows.Add(Info("Endereço do Mac", $"{MacConfig.Host}{(MacConfig.User is { } u ? " · usuário " + u : "")} (do ssh config, alias \"mac\")"));
                    var t3 = MacConfig.Normalize(s.MacT3Url);
                    // An address saved that the Central's tab will not open says why, here and in the tab itself (CentralT3Guide).
                    var t3Shown = t3 is null ? "Automático pelo Tailscale (aba T3 Mac na Central)" : CentralT3Guide.AddressProblem(t3) is { } problem ? t3 + " · " + problem : t3;
                    rows.Add(ActionRow("Endereço do T3 do Mac", t3Shown, "Alterar", () =>
                    {
                        var typed = TextPrompt.Ask(this, "T3 do Mac", $"Endereço do T3 do Mac (ex.: {CentralT3Guide.AddressExample}, com :porta se houver). Vazio = achar pelo Tailscale.", s.MacT3Url ?? "");
                        if (typed is null) return;
                        typed = typed.Trim();
                        // Judged after normalizing (a name without https:// is completed), and saved even when the tab will not open it.
                        var url = typed.Length == 0 ? null : MacConfig.Normalize(typed);
                        if (typed.Length > 0 && url is null)
                        {
                            MessageBox.Show(this, "Endereço inválido.", "QuotaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        var before = s.MacT3Url;
                        s.MacT3Url = url;
                        if (!s.Save())
                        {
                            s.MacT3Url = before;
                            MessageBox.Show(this, "Não foi possível salvar a configuração. Nada mudou.", "QuotaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        Rebuild(() => { });
                        if (CentralT3Guide.AddressProblem(url) is { } refusal)
                            MessageBox.Show(this, refusal + " O endereço foi salvo assim mesmo. Reabra a Central para aplicar.", "QuotaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        else if (url != MacConfig.Normalize(before))
                            MessageBox.Show(this, "Reabra a Central para a aba usar o novo endereço.", "QuotaDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
                }
                rows.Add(Section("Armazenamento"));
                rows.Add(ActionRow("Pasta de revisão (lixeira)", s.CleanupFolder ?? DiskCleanup.DefaultFolder, "Abrir", () =>
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(s.CleanupFolder ?? DiskCleanup.DefaultFolder) { UseShellExecute = true })?.Dispose(); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                }));
                rows.Add(ActionRow("Regras da varredura", "Texto que o Claude segue ao usar o botão da vassoura", "Editar", () =>
                {
                    try
                    {
                        var path = DiskCleanup.EnsureInstructions(s.CleanupFolder ?? DiskCleanup.DefaultFolder);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { }
                }));
                break;
            }
        }
        // Breathing room under the last row, so its button never sits on the window's edge when scrolled to the end.
        rows.Add(new Panel { Height = Px(16), BackColor = Back });
        for (var index = 0; index < rows.Count; index++) rows[index].TabIndex = index;
        rows.Reverse();
        foreach (var row in rows) { row.Dock = DockStyle.Top; _body.Controls.Add(row); }
        _body.ResumeLayout();
        // The rows are added bottom-up, so the last row's button would take the focus and scroll the list to the end:
        // every tab opens at its first row.
        ActiveControl = null;
        _body.AutoScrollPosition = Point.Empty;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = null;
        _body.AutoScrollPosition = Point.Empty;
        FitWorkingArea();
        RebuildForDpi();
    }

    private void FitWorkingArea()
    {
        if (WindowState != FormWindowState.Normal || !IsHandleCreated) return;
        var area = Screen.FromControl(this).WorkingArea;
        var w = Math.Min(Width, Math.Max(1, area.Width - Px(16)));
        var h = Math.Min(Height, Math.Max(1, area.Height - Px(16)));
        if (Width != w || Height != h)
            Bounds = new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    // Rows are built after the window's own scaling ran, so they scale themselves: every measure below is in logical
    // pixels times the monitor's factor, and the fonts are sized in pixels too. Otherwise, on a 150% screen, the text
    // grew and the boxes did not, and the second line of a description was cut off.
    private float S => DeviceDpi / 96f;
    private int Px(float value) => (int)Math.Round(value * S);
    // Fonts stay in points: Windows already sizes a point font for the monitor. Only boxes and gaps need the factor.
    private Font RowFont(float points, FontStyle style = FontStyle.Regular)
    {
        var key = (Theme.Modern, points, style);
        if (!_fonts.TryGetValue(key, out var font))
            _fonts[key] = font = Theme.Modern
                ? new Font(style == FontStyle.Bold ? "Segoe UI Semibold" : "Segoe UI", Math.Max(9.5f, points))
                : new Font(Theme.Mono ?? FontFamily.GenericSansSerif, points, style);
        return font;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
    }

    private void SaveAppearance(bool modern, string? background, string? accent)
    {
        var s = _host.Settings;
        var before = (s.PanelStyle, s.ModernBackground, s.ModernAccent);
        (s.PanelStyle, s.ModernBackground, s.ModernAccent) = (modern ? "modern" : null, background, accent);
        if (s.Save()) { _host.SetModern(modern); return; }
        (s.PanelStyle, s.ModernBackground, s.ModernAccent) = before;
        PanelStyleChanged();
        MessageBox.Show(this, "Não foi possível salvar a aparência. Mantivemos o tema anterior.", "QuotaDesk");
    }

    private void AddThemeRows(List<Control> rows)
    {
        var s = _host.Settings;
        var themes = ModernPalette.Presets;
        var index = Array.FindIndex(themes, t => ModernPalette.Create(t.Background, t.Accent) == Theme.Palette);
        var names = themes.Select(t => t.Name).ToList();
        if (index < 0) { index = names.Count; names.Add("Personalizado"); }
        rows.Add(ChoiceRow("Tema", "Escolha uma combinação ou ajuste as duas cores abaixo. Grafite restaura o padrão.",
            names.ToArray(), index, i =>
            {
                if (i == 0) SaveAppearance(true, null, null);
                else if (i < themes.Length) SaveAppearance(true, themes[i].Background, themes[i].Accent);
            }));
        rows.Add(Picker("Cor de destaque", "Seleção, botões e menus. Tons escuros são clareados para manter a leitura.", true));
        rows.Add(Picker("Cor de fundo", "O painel mantém o modo escuro e ajusta os cartões ao tom escolhido.", false));

        Control Picker(string title, string description, bool accent)
        {
            var color = accent ? Theme.ModernAccent : Theme.ModernBg;
            var row = RowPanel(title, description);
            var button = new DarkButton { Text = "    " + ModernPalette.Hex(color), Font = RowFont(10f),
                Size = new Size(Px(RowControlWidth), Px(38)), AccessibleName = title + " " + ModernPalette.Hex(color),
                Swatch = color };
            button.Click += (_, _) =>
            {
                using var picker = new ColorDialog { Color = color, FullOpen = true, AnyColor = true,
                    CustomColors = themes.Select(t => ColorTranslator.ToWin32(ColorTranslator.FromHtml(accent ? t.Accent : t.Background))).ToArray() };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                var hex = ModernPalette.Hex(picker.Color);
                SaveAppearance(true, accent ? s.ModernBackground : hex, accent ? hex : s.ModernAccent);
            };
            Seat(row, button);
            return row;
        }
    }

    /// <summary>
    /// One settings row: title, up to two lines of description, and on the right a control centred on the row.
    /// 14 px above the title, 4 between title and description, 14 below; 24 between the text and the control.
    /// </summary>
    private Panel RowPanel(string title, string subtitle)
    {
        var headFont = RowFont(11f, Theme.Modern ? FontStyle.Bold : FontStyle.Regular);
        var subFont = RowFont(8.5f);
        // Line heights in logical pixels (11 pt ≈ 14.7 px, 8.5 pt ≈ 11.3 px, both with 1.45 of leading), then scaled:
        // Font.Height answers for the primary screen, not for the monitor this window is on.
        var headHeight = Px(22);
        var subHeight = Px(17) * 2;
        var row = new Panel { BackColor = Back, Height = Px(14) + headHeight + Px(4) + subHeight + Px(14) };
        var head = new Label { Text = title, AutoSize = false, Location = new Point(0, Px(14)), Size = new Size(Px(330), headHeight),
            ForeColor = Theme.Text, Font = headFont };
        var sub = new Label { Text = subtitle, AutoSize = false, Location = new Point(0, Px(14) + headHeight + Px(4)), Size = new Size(Px(330), subHeight),
            ForeColor = Theme.TextDim, Font = subFont, AutoEllipsis = true };   // TextDim: 6.9:1 on this background (TextFaint was 3.9:1)
        row.Controls.Add(sub);
        row.Controls.Add(head);
        if (Theme.Modern)
        {
            row.BackColor = Theme.ModernCard;
            head.UseMnemonic = sub.UseMnemonic = false;
            row.Resize += (_, _) =>
            {
                if (row.Width < Px(260)) return;
                var right = row.Controls.Cast<Control>().FirstOrDefault(c => c != head && c != sub);
                var w = Math.Max(1, row.Width - Px(32) - (right is null ? 0 : right.Width + Px(18)));
                int Measure(Label label) => TextRenderer.MeasureText(label.Text, label.Font, new Size(w, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                head.SetBounds(Px(16), Px(12), w, Math.Max(headHeight, Measure(head)));
                sub.SetBounds(head.Left, head.Bottom + Px(3), w, Math.Max(Px(18), Measure(sub)));
                row.Height = Math.Max(sub.Bottom + Px(12), (right?.Height ?? 0) + Px(20));
            };
            row.Paint += (_, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(Back);
                using var path = Theme.Rounded(new RectangleF(0, Px(3), row.Width, row.Height - Px(6)), Px(11));
                using var fill = new SolidBrush(Theme.ModernCard);
                e.Graphics.FillPath(fill, path);
            };
            return row;
        }
        // Text takes the row minus the control on the right (170 wide) and the gap before it.
        row.Resize += (_, _) => { sub.Width = head.Width = Math.Max(Px(120), row.Width - Px(RowControlWidth + 24)); };
        // A hairline under each row keeps long lists readable.
        row.Paint += (_, e) => { using var line = new Pen(Color.FromArgb(26, 30, 46)); e.Graphics.DrawLine(line, 0, row.Height - 1, row.Width, row.Height - 1); };
        return row;
    }

#if WITH_CENTRAL
    private Control CentralTabList()
    {
        var settings = _host.Central;
        var panel = new Panel { Height = Px(324), BackColor = Back };
        var list = new ListView
        {
            Dock = DockStyle.Top, Height = Px(268), CheckBoxes = true, View = View.Details,
            HeaderStyle = ColumnHeaderStyle.None, MultiSelect = false, FullRowSelect = true,
            HideSelection = false, ShowItemToolTips = true,
            BackColor = Row, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = RowFont(11f), AccessibleName = "Abas ao abrir a Central"
        };
        var column = list.Columns.Add("Aba");
        list.Resize += (_, _) => column.Width = Math.Max(1, list.ClientSize.Width);   // already without the bar
        list.HandleCreated += (_, _) => SetWindowTheme(list.Handle, "DarkMode_Explorer", null);
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = Px(44), ColumnCount = 6, RowCount = 1, BackColor = Back
        };
        panel.Controls.Add(actions);
        panel.Controls.Add(list);

        Button AddAction(string text)
        {
            var button = new DarkButton
            {
                Text = text, Dock = DockStyle.Fill, Margin = new Padding(0, 0, Px(4), Px(4)), Font = RowFont(10f)
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / actions.ColumnCount));
            actions.Controls.Add(button);
            return button;
        }

        var add = AddAction("+ Site");
        var edit = AddAction("Editar");
        var up = AddAction("Subir");
        var down = AddAction("Descer");
        var remove = AddAction("Remover");
        var reset = AddAction("Padrão");
        var loading = false;
        ListViewItem? Selected() => list.SelectedItems.Count > 0 ? list.SelectedItems[0] : null;
        void UpdateActions()
        {
            var selected = Selected();
            up.Enabled = selected is { Index: > 0 };
            down.Enabled = selected is not null && selected.Index < list.Items.Count - 1;
            edit.Enabled = selected is { Tag: CentralTabChoice { IsExtra: true } };
            remove.Enabled = edit.Enabled && !(settings.StartupTabs() is [var only] && only.Id == ((CentralTabChoice)selected!.Tag!).Id);
        }
        void Reload(int index)
        {
            loading = true;
            list.BeginUpdate();
            try
            {
                var visible = settings.StartupTabs().Select(tab => tab.Id).ToHashSet();
                list.Items.Clear();
                foreach (var tab in settings.OrderedTabs())
                    list.Items.Add(tab.Id == CentralForm.HabblaudId
                        // Habblaud: only its place in the row is chosen here; it opens by its own button.
                        ? new ListViewItem("Habblaud (abre pelo botão dele)") { Tag = tab, ToolTipText = "Só a posição: o Habblaud começa minimizado e abre pelo botão dele" }
                        : new ListViewItem(tab.Id == CentralForm.ClaudeWebId ? "Claude na web" : tab.Title) { Tag = tab, Checked = visible.Contains(tab.Id), ToolTipText = tab.Url ?? tab.Title });
            }
            finally { list.EndUpdate(); loading = false; }
            var item = list.Items[Math.Clamp(index, 0, list.Items.Count - 1)];
            item.Selected = true;
            item.Focused = true;
            list.EnsureVisible(item.Index);
            UpdateActions();
        }
        void ReportProblem() => MessageBox.Show(this, CentralSettings.WriteProblem, "QuotaDesk · Central", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        void Move(int step)
        {
            if (Selected() is not { Tag: CentralTabChoice tab } item) return;
            if (settings.MoveTab(tab.Id, step)) Reload(item.Index + step);
            else ReportProblem();
        }
        void EditSite(CentralTabChoice? site)
        {
            if (CentralAddressDialog.Ask(this, false, site?.Title, site?.Url) is not { } entry) return;
            if (!settings.EditSite(site?.Id, entry.Name, entry.Value)) { ReportProblem(); return; }
            Reload(site is null ? int.MaxValue : Selected()?.Index ?? 0);
        }
        add.Click += (_, _) => EditSite(null);
        edit.Click += (_, _) => { if (Selected()?.Tag is CentralTabChoice { IsExtra: true } site) EditSite(site); };
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        remove.Click += (_, _) =>
        {
            if (Selected() is not { Tag: CentralTabChoice { IsExtra: true } choice } item) return;
            if (MessageBox.Show(this, $"Remover a guia “{choice.Title}” da Central?", "QuotaDesk · Central",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (settings.RemoveSite(choice.Id)) Reload(item.Index);
            else ReportProblem();
        };
        reset.Click += (_, _) =>
        {
            if (settings.ChangeNavigation(() =>
            {
                settings.HiddenTabs.Clear();
                settings.HiddenTabs.Add(CentralForm.OrcaId);
                settings.TabOrder.Clear();
                settings.StartupWebTabs.Clear();
            })) Reload(0);
            else ReportProblem();
        };
        list.SelectedIndexChanged += (_, _) => { if (!loading) UpdateActions(); };
        list.ItemCheck += (_, e) =>
        {
            if (loading || e.CurrentValue == e.NewValue) return;
            var choice = (CentralTabChoice)list.Items[e.Index].Tag!;
            var show = e.NewValue == CheckState.Checked;
            if (choice.Id == CentralForm.HabblaudId || (!show && settings.StartupTabs() is [var only] && only.Id == choice.Id))
            {
                e.NewValue = e.CurrentValue;
                return;
            }
            if (show && CentralForm.IsCreativeUrl(choice.Url))
            {
                e.NewValue = e.CurrentValue;
                MessageBox.Show(this, "Use o menu Criativos da Central para abrir esse serviço.", "QuotaDesk · Central");
                return;
            }
            if (!settings.SetStartup(choice.Id, show)) { e.NewValue = e.CurrentValue; ReportProblem(); }
            UpdateActions();
        };
        Reload(0);
        return panel;
    }
#endif

    /// <summary>Aparência, in both styles: where the Central puts the cards, which ones show and in what order.</summary>
    private void AddCardRows(List<Control> rows)
    {
#if WITH_CENTRAL
        var central = _host.Central;
        rows.Add(ChoiceRow("Posição dos cartões na Central", "Automático: à direita na tela deitada, embaixo na tela em pé",
            ["Automático", "Embaixo", "À direita"], central.CardsPosition switch { "bottom" => 1, "right" => 2, _ => 0 }, i =>
            {
                var position = i switch { 1 => "bottom", 2 => "right", _ => "auto" };
                if (_host.SetCardsPosition is { } apply) ChangingCards(() => apply(position));
                else if (!central.TrySetCardsPosition(position)) CardCatalog.Warn?.Invoke(CardCatalog.PositionSaveFailedText);
                // Not saved: the combo goes back to what is kept.
                if (central.CardsPosition != position) RefreshAppearanceCards();
            }));
#endif
        var s = _host.Settings;
        rows.Add(ChoiceRow("Cartões por linha", "Automático usa até três por linha e se adapta à tela. Fileira mantém a disposição antiga.",
            ["Automático", "1 cartão", "2 cartões", "3 cartões", "Fileira"], s.PanelColumns is >= 0 and <= 3 ? s.PanelColumns : 4, index =>
            {
                int before = s.PanelColumns;
                s.PanelColumns = index == 4 ? -1 : index;
                if (s.Save()) _host.SetPanelColumns(s.PanelColumns);
                else
                {
                    s.PanelColumns = before;
                    CardCatalog.Warn?.Invoke(CardCatalog.SaveFailedText);
                    RefreshAppearanceCards();
                }
            }));
        rows.Add(Section("Cartões do painel e da Central"));
        rows.Add(ChoiceRow("Começar com três", "Escolha uma IA para acompanhar com Rotina e Computador. Depois marque os demais cartões que quiser.",
            ["Selecionar…", "Codex", "Claude", "Antigravity"], 0, index =>
            {
                if (index == 0) return;
                if (!CardCatalog.TodoOn || !CardCatalog.PcOn)
                {
                    MessageBox.Show(this, "Ative Rotina em Geral e o monitor do computador em PC para usar o trio.", "QuotaDesk");
                    RefreshAppearanceCards();
                    return;
                }
                var id = index == 1 ? "codex" : index == 2 ? "claude" : "antigravity";
                CardCatalog.SelectCards([id, "todo", "pc"]);
            }));
        rows.Add(CardList());
    }

    internal ListView? CardListForTests => _cardList;
    private ListView? _cardList;

    private Control CardList()
    {
        var pcName = PcText.MachineName(_host.Settings.PcName);
        var panel = new Panel { Height = Px(40 + 154 + 52), BackColor = Back };
        var hint = new Label
        {
            Dock = DockStyle.Top, Height = Px(40), ForeColor = Theme.TextDim, Font = RowFont(8.5f), Text = CardCatalog.DragHint,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var list = _cardList = new ListView
        {
            Dock = DockStyle.Top, Height = Px(154), CheckBoxes = true, View = View.Details,
            HeaderStyle = ColumnHeaderStyle.None, MultiSelect = false, FullRowSelect = true,
            HideSelection = false, ShowItemToolTips = true,
            BackColor = Row, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = RowFont(11f), AccessibleName = "Cartões do painel e da Central"
        };
        var column = list.Columns.Add("Cartão");
        list.Resize += (_, _) => column.Width = Math.Max(1, list.ClientSize.Width);   // already without the bar
        list.HandleCreated += (_, _) => SetWindowTheme(list.Handle, "DarkMode_Explorer", null);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(44), WrapContents = false, BackColor = Back };
        panel.Controls.Add(actions);
        panel.Controls.Add(list);
        panel.Controls.Add(hint);

        Button AddAction(string text)
        {
            var button = new DarkButton
            {
                Text = text, AutoSize = true, MinimumSize = new Size(Px(72), Px(38)),
                Margin = new Padding(0, 0, Px(8), 0), Padding = new Padding(Px(8), 0, Px(8), 0), Font = RowFont(10f)
            };
            actions.Controls.Add(button);
            return button;
        }

        var up = AddAction("Subir");
        var down = AddAction("Descer");
        var rename = AddAction("Renomear");
        var reset = AddAction("Restaurar padrão");
        var loading = false;
        string? SelectedId() => list.SelectedItems.Count > 0 ? (string)list.SelectedItems[0].Tag! : null;
        void UpdateActions()
        {
            var index = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Index : -1;
            rename.Enabled = index >= 0;
            up.Enabled = index > 0;
            down.Enabled = index >= 0 && index < list.Items.Count - 1;
        }
        // The rows are updated in place: this runs from inside the list's own check event too.
        void Fill(string? select)
        {
            if (loading) return;
            loading = true;
            var order = CardCatalog.Order;
            var shown = CardCatalog.Visible();
            while (list.Items.Count > order.Count) list.Items.RemoveAt(list.Items.Count - 1);
            while (list.Items.Count < order.Count) list.Items.Add(new ListViewItem(""));
            for (var i = 0; i < order.Count; i++)
            {
                var id = order[i];
                var available = CardCatalog.IsAvailable(id);
                var off = available ? "" : id == "todo" ? " (desligada em Geral)" : " (desligado em PC)";
                var item = list.Items[i];
                item.Tag = id;
                item.Text = CardCatalog.Name(id, pcName) + off;
                item.ForeColor = available ? Theme.Text : Theme.TextDim;
                item.Checked = shown.Contains(id);
                item.ToolTipText = available ? "Marcado: aparece no painel e na Central" : "Ligue o recurso para o cartão aparecer";
                item.Selected = id == select;
                if (id == select) { item.Focused = true; list.EnsureVisible(i); }
            }
            loading = false;
            UpdateActions();
        }
        void Move(int step)
        {
            if (SelectedId() is not { } id) return;
            ChangingCards(() => CardCatalog.Shift(id, step));
            Fill(id);
        }

        rename.Click += (_, _) =>
        {
            if (SelectedId() is not { } id) return;
            var s = _host.Settings;
            var current = id == "pc" ? s.PcName ?? "" : CardCatalog.Title(id, "");
            var max = id == "pc" ? 14 : 24;
            var wanted = TextPrompt.Ask(this, "Nome do cartão", $"Até {max} caracteres. Deixe em branco para usar {CardCatalog.DefaultName(id)}.", current);
            if (wanted is null) return;
            var clean = wanted.Trim();
            if (clean.Length > max || !CardCatalog.ValidTitle(clean))
            {
                MessageBox.Show(this, $"Use uma única linha com até {max} caracteres.", "QuotaDesk");
                return;
            }
            if (id == "pc")
            {
                var old = s.PcName;
                s.PcName = clean.Length == 0 ? null : clean;
                if (!s.Save()) { s.PcName = old; CardCatalog.Warn?.Invoke(CardCatalog.SaveFailedText); return; }
                pcName = PcText.MachineName(s.PcName);
                _host.PcChanged();
            }
            else ChangingCards(() => CardCatalog.Rename(id, clean));
            Fill(id);
        };
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        reset.Click += (_, _) => { ChangingCards(CardCatalog.Reset); Fill(CardCatalog.Order[0]); };
        list.SelectedIndexChanged += (_, _) => { if (!loading) UpdateActions(); };
        list.ItemCheck += (_, e) =>
        {
            if (loading || e.CurrentValue == e.NewValue) return;
            var id = (string)list.Items[e.Index].Tag!;
            var hide = e.NewValue != CheckState.Checked;
            // Windows replays the first boxes when the list is created: it says what is already so, and that is no choice.
            if (CardCatalog.Visible().Contains(id) != hide) return;
            if (!CardCatalog.IsAvailable(id) || hide && !CardCatalog.CanHide(id))
            {
                e.NewValue = e.CurrentValue;
                if (CardCatalog.IsAvailable(id)) list.Items[e.Index].ToolTipText = CardCatalog.LastOneHint;
                return;
            }
            loading = true;
            var done = false;
            ChangingCards(() => done = CardCatalog.SetHidden(id, hide));
            loading = false;
            if (!done) e.NewValue = e.CurrentValue;   // not saved: the box shows what is kept
        };
        // Dragged on screen or chosen in the Central's gear while this tab is open: the list follows.
        void Follow() { if (!list.IsDisposed) Fill(SelectedId()); }
        CardCatalog.Changed += Follow;
        panel.Disposed += (_, _) => CardCatalog.Changed -= Follow;
        Fill(CardCatalog.Order[0]);
        list.HandleCreated += (_, _) => { try { list.BeginInvoke(() => { if (!list.IsDisposed) Fill(SelectedId() ?? CardCatalog.Order[0]); }); } catch (InvalidOperationException) { } };
        return panel;
    }

    private const int RowControlWidth = 170;

    private void AddDockRows(List<Control> rows)
    {
        var settings = _host.Settings;
        var updating = false;
        void Change(bool visible, DockPreferences options)
        {
            if (!updating) _host.ChangeDock?.Invoke(visible, options);
        }

        var visibleRow = ToggleRow("Mostrar o dock", "Medidores na borda da tela", settings.SideDock,
            on => Change(on, settings.Dock));
        var edges = new[] { DockEdge.Right, DockEdge.Left, DockEdge.Top, DockEdge.Bottom };
        var edgeRow = ChoiceRow("Borda do dock", "Arraste o dock ao longo da borda para mover", edges.Select(DockPreferences.Label).ToArray(),
            Array.IndexOf(edges, settings.Dock.Edge), i => Change(settings.SideDock, settings.Dock with { Edge = edges[i] }));
        var monitors = Array.Empty<DockMonitor>();
        var monitorRow = ChoiceRow("Tela do dock", "Automático usa a tela principal. Se a tela escolhida desconectar, usa a principal", ["Automático"], 0,
            i => Change(settings.SideDock, settings.Dock with { Monitor = i > 0 ? monitors[i - 1].Id : null }));
        var monitor = monitorRow.Controls.OfType<ComboBox>().Single();
        var sizeRow = RowPanel("Tamanho do dock", "Ajuste de 70% a 150%");
        var sizeControls = new Panel { BackColor = Back, Size = new Size(Px(RowControlWidth), Px(42)) };
        var size = new TrackBar
        {
            Minimum = DockPreferences.MinSize / DockPreferences.SizeStep,
            Maximum = DockPreferences.MaxSize / DockPreferences.SizeStep,
            Value = settings.Dock.Size / DockPreferences.SizeStep, LargeChange = 1, SmallChange = 1,
            AutoSize = false, TickStyle = TickStyle.None, BackColor = Back,
            Bounds = new Rectangle(0, Px(5), Px(RowControlWidth - 47), Px(32)), AccessibleName = "Tamanho do dock"
        };
        size.HandleCreated += (_, _) => SetWindowTheme(size.Handle, "DarkMode_Explorer", null);
        var percent = new Label
        {
            Bounds = new Rectangle(Px(RowControlWidth - 47), 0, Px(47), Px(42)), ForeColor = Theme.Text,
            Font = RowFont(10f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleRight
        };
        size.ValueChanged += (_, _) =>
        {
            percent.Text = $"{size.Value * DockPreferences.SizeStep}%";
            Change(settings.SideDock, settings.Dock with { Size = size.Value * DockPreferences.SizeStep });
        };
        sizeControls.Controls.Add(size);
        sizeControls.Controls.Add(percent);
        Seat(sizeRow, sizeControls);
        var autoHideRow = ToggleRow("Ocultar quando não estiver em uso", "Passe o mouse na posição do dock para abrir", settings.Dock.AutoHide,
            on => Change(settings.SideDock, settings.Dock with { AutoHide = on }));
        var visible = visibleRow.Controls.OfType<ToggleSwitch>().Single();
        var edge = edgeRow.Controls.OfType<ComboBox>().Single();
        var autoHide = autoHideRow.Controls.OfType<ToggleSwitch>().Single();
        visible.AccessibleName = "Mostrar o dock";
        edge.AccessibleName = "Borda do dock";
        monitor.AccessibleName = "Tela do dock";
        autoHide.AccessibleName = "Ocultar quando não estiver em uso";

        void Refresh()
        {
            updating = true;
            try
            {
                var options = settings.Dock;
                visible.Checked = settings.SideDock;
                edge.SelectedIndex = Array.IndexOf(edges, options.Edge);
                autoHide.Checked = options.AutoHide;
                size.Value = options.Size / DockPreferences.SizeStep;
                percent.Text = $"{options.Size}%";
                monitors = DockMonitor.Connected();
                var labels = monitors.Select(m => m.Label).Prepend("Automático").ToList();
                var selected = Array.FindIndex(monitors, m => string.Equals(m.Id, options.Monitor, StringComparison.OrdinalIgnoreCase)) + 1;
                if (selected == 0 && options.Monitor is { } missing)
                {
                    labels.Add($"{new DockMonitor(missing, Rectangle.Empty, false).Label} (desconectada)");
                    monitors = [.. monitors, new DockMonitor(missing, Rectangle.Empty, false)];
                    selected = labels.Count - 1;
                }
                if (!labels.SequenceEqual(monitor.Items.Cast<string>()))
                {
                    monitor.Items.Clear();
                    monitor.Items.AddRange(labels.ToArray());
                }
                monitor.SelectedIndex = selected;
            }
            finally { updating = false; }
        }

        _refreshDockOptions = Refresh;
        monitor.DropDown += (_, _) => Refresh();
        Refresh();
        rows.AddRange([visibleRow, edgeRow, monitorRow, sizeRow, autoHideRow]);
    }

    /// <summary>Right-aligned and vertically centred in its row, whatever the row's height.</summary>
    private static void Seat(Panel row, Control control)
    {
        row.Controls.Add(control);
        void Place() => control.Location = new Point(row.Width - control.Width - (Theme.Modern ? (int)Math.Round(16 * row.DeviceDpi / 96f) : 0), (row.Height - control.Height) / 2);
        row.Resize += (_, _) => Place();
        Place();
    }

    private Control Info(string title, string subtitle)
    {
        // No control on the right: the text takes the whole row.
        var row = RowPanel(title, subtitle);
        if (!Theme.Modern) row.Resize += (_, _) => { foreach (Control c in row.Controls) c.Width = Math.Max(Px(120), row.Width); };
        return row;
    }

    /// <summary>A small group title inside a long tab (PC: monitoring, notices, limits, storage).</summary>
    private Control Section(string title, bool first = false)
    {
        var panel = new Panel { BackColor = Back, Height = Px(first ? 30 : 44) };
        var label = new Label { Text = Theme.Modern ? title : title.ToUpperInvariant(), AutoSize = false, Dock = DockStyle.Bottom, Height = Px(22),
            ForeColor = Accent, Font = RowFont(8.5f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, AccessibleRole = AccessibleRole.Grouping };
        panel.Controls.Add(label);
        return panel;
    }

    private Control ToggleRow(string title, string subtitle, bool value, Action<bool> changed)
    {
        var row = RowPanel(title, subtitle);
        var toggle = new ToggleSwitch { AccessibleName = title, Checked = value, Size = new Size(Px(56), Px(30)) };
        toggle.CheckedChanged += (_, _) => changed(toggle.Checked);
        Seat(row, toggle);
        return row;
    }

    /// <summary>A sound's switch, which follows the mixer.</summary>
    private Control SoundRow(SoundChannel channel, string title, string subtitle, Func<bool> value, Action<bool> set)
    {
        var row = (Panel)ToggleRow(title, subtitle, value(), set);
        var toggle = row.Controls.OfType<ToggleSwitch>().First();
        toggle.AccessibleName = channel.Name;
        void Follow() { if (toggle.Checked != value()) toggle.Checked = value(); }
        PanelSound.Changed += Follow;
        toggle.Disposed += (_, _) => PanelSound.Changed -= Follow;
        return row;
    }

    private Control VolumeRow(SoundChannel channel, string title, string subtitle)
    {
        var row = RowPanel(title, subtitle);
        Seat(row, new VolumeSlider(channel) { Size = new Size(Px(RowControlWidth), Px(30)) });
        return row;
    }

    private static IEnumerable<ToggleSwitch> Toggles(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => c is ToggleSwitch t ? [t] : Toggles(c));

    /// <summary>One creative service and the two places it may be shown in. Hiding never disconnects it.</summary>
    private Control ServiceRow(CreditService service)
    {
        var last = CreditChoice.IsShown(service.Id) && CreditChoice.Options.Count == 1;
        var row = RowPanel(service.Name, last ? "O cartão precisa de pelo menos um serviço" : service.Kind switch
        {
            CreditKind.Mcp => "Saldo automático, pela conexão da conta",
            CreditKind.ApiKey => "Saldo automático, pela chave da API",
            _ => "Saldo lido quando você abre o site na Central"
        });
        var seat = new Panel { BackColor = row.BackColor, Size = new Size(Px(RowControlWidth), Px(56)) };
        void Add(string label, int x, bool on, Func<bool, bool> set)
        {
            var width = Px(80);
            seat.Controls.Add(new Label { Text = label, AutoSize = false, Bounds = new Rectangle(x, 0, width, Px(20)), Font = RowFont(8.5f), ForeColor = Theme.TextDim, TextAlign = ContentAlignment.MiddleCenter });
            var toggle = new ToggleSwitch { Checked = on, Bounds = new Rectangle(x + (width - Px(50)) / 2, Px(24), Px(50), Px(27)), AccessibleName = $"{service.Name}: {label}" };
            toggle.CheckedChanged += (_, _) =>
            {
                var saved = set(toggle.Checked);
                CreditsChangedElsewhere();
                if (!saved) BeginInvoke(() => { if (!IsDisposed) MessageBox.Show(this, "Não foi possível salvar a escolha. Nada mudou.", "QuotaDesk · Configurações"); });
            };
            if (label == "Cartão" && on && CreditChoice.Options.Count == 1) toggle.Enabled = false;   // the card keeps at least one
            seat.Controls.Add(toggle);
        }
        Add("Cartão", 0, CreditChoice.IsShown(service.Id), on => CreditChoice.SetShown(service.Id, on));
#if WITH_CENTRAL
        Add("Central", Px(RowControlWidth - 80), CreditChoice.InCentral(service.Id), on => CreditChoice.SetInCentral(service.Id, on));
#endif
        Seat(row, seat);
        return row;
    }

    private Control ActionRow(string title, string subtitle, string button, Action click)
    {
        var row = RowPanel(title, subtitle);
        var b = new DarkButton { Text = button, Size = new Size(Px(RowControlWidth), Px(38)), Font = RowFont(10f, FontStyle.Bold), AccessibleName = $"{button}: {title}" };
        b.Click += (_, _) => click();
        Seat(row, b);
        return row;
    }

    private Control ChoiceRow(string title, string subtitle, string[] options, int selected, Action<int> changed)
    {
        var row = RowPanel(title, subtitle);
        var box = new DarkComboBox { AccessibleName = title, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = Px(RowControlWidth),
            BackColor = Row, ForeColor = Theme.Text, Font = RowFont(10f),
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Px(26) };
        // Owner-drawn so the closed box and its list stay dark (the themed combo ignores BackColor).
        box.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var selected = (e.State & DrawItemState.Selected) != 0;
            using var back = new SolidBrush(selected ? Theme.Modern ? Theme.ModernSelected : Color.FromArgb(0, 120, 140) : Row);
            e.Graphics.FillRectangle(back, e.Bounds);
            TextRenderer.DrawText(e.Graphics, box.Items[e.Index]!.ToString(), box.Font, new Rectangle(e.Bounds.X + Px(8), e.Bounds.Y, e.Bounds.Width - Px(8), e.Bounds.Height),
                Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        box.Items.AddRange(options);
        box.SelectedIndex = Math.Clamp(selected, 0, options.Length - 1);
        box.SelectedIndexChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(box.SelectedIndex); };
        Seat(row, box);
        return row;
    }
}

/// <summary>A pill switch in the panel's cyan.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        Text = "";
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Color.Black);
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        using var track = Theme.Rounded(r, r.Height / 2);
        if (Theme.Modern)
        {
            using var tint = new SolidBrush(!Enabled ? Theme.ModernEdge : Checked ? Theme.ModernAccent : Theme.Mix(Theme.ModernRaised, Theme.ModernDim, .52f));
            g.FillPath(tint, track);
            float inset = Math.Max(2, r.Height * .11f), diameter = r.Height - 2 * inset;
            using var thumb = new SolidBrush(!Enabled ? Theme.ModernDim : Checked ? Theme.ModernBg : Color.White);
            g.FillEllipse(thumb, Checked ? r.Right - diameter - inset : r.Left + inset, r.Y + inset, diameter, diameter);
            if (Focused && ShowFocusCues) g.DrawPath(Pens.White, track);
            return;
        }
        using (var fill = new SolidBrush(Checked ? Color.FromArgb(0, 200, 220) : Color.FromArgb(38, 42, 62))) g.FillPath(fill, track);
        var knob = r.Height - 8;
        var x = Checked ? r.Right - knob - 4 : r.X + 4;
        using var white = new SolidBrush(Checked ? Color.FromArgb(14, 22, 36) : Color.FromArgb(150, 156, 180));
        g.FillEllipse(white, x, r.Y + 4, knob, knob);
    }
}

/// <summary>One entry of the settings side menu: focusable, arrows move between entries, Enter/Space opens it.</summary>
internal sealed class NavItem : Control
{
    private bool _selected, _hover;

    public NavItem(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Text = text;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleName = text;
        AccessibleRole = AccessibleRole.PageTab;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; AccessibleDescription = value ? "selecionada" : null; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); }
    protected override bool IsInputKey(Keys key) => key is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(key);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space) { OnClick(EventArgs.Empty); e.Handled = true; return; }
        if (e.KeyCode is not (Keys.Up or Keys.Down or Keys.Home or Keys.End) || Parent is null) return;
        var items = Parent.Controls.OfType<NavItem>().OrderBy(c => c.Top).ToList();
        var at = items.IndexOf(this);
        var next = e.KeyCode switch { Keys.Home => 0, Keys.End => items.Count - 1, Keys.Up => at - 1, _ => at + 1 };
        if (next < 0 || next >= items.Count) return;
        items[next].Focus();
        items[next].OnClick(EventArgs.Empty);   // like tabs: moving with the arrows opens the page
        e.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        if (Theme.Modern)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.ModernCard);
            using var pill = Theme.Rounded(new RectangleF(9*s, 2*s, Width - 18*s, Height - 4*s), 9*s);
            using var fill = new SolidBrush(_selected ? Theme.ModernSelected : Theme.ModernRaised);
            if (_selected || _hover) g.FillPath(fill, pill);
            if (Focused && ShowFocusCues) { using var pen = new Pen(Theme.ModernAccent, s); g.DrawPath(pen, pill); }
            var bounds = new Rectangle((int)(22*s), 0, Width - (int)(40*s), Height);
            TextRenderer.DrawText(g, Text, Font, bounds, _selected ? Theme.ModernAccent : _hover ? Theme.Text : Theme.TextDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            return;
        }
        var back = _selected ? Color.FromArgb(22, 25, 40) : _hover ? Color.FromArgb(17, 20, 33) : Parent?.BackColor ?? Color.Black;
        g.Clear(back);
        if (_selected)
            using (var bar = new SolidBrush(Color.FromArgb(0, 200, 220))) g.FillRectangle(bar, 0, (int)(6 * s), (int)Math.Max(3, 3 * s), Height - (int)(12 * s));
        var fore = _selected ? Color.FromArgb(0, 214, 235) : _hover ? Theme.Text : Theme.TextDim;
        var text = new Rectangle((int)(20 * s), 0, Width - (int)(24 * s), Height);
        TextRenderer.DrawText(g, Text, Font, text, fore, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
            using (var ring = new Pen(Color.FromArgb(0, 200, 220)) { DashStyle = DashStyle.Dot }) g.DrawRectangle(ring, (int)(4 * s), 2, Width - (int)(8 * s) - 1, Height - 5);
    }
}

/// <summary>The settings button in the app's colours, with a disabled state that is still readable.</summary>
internal sealed class DarkButton : Button
{
    private bool _hover, _down;

    internal Color? Swatch;
    internal bool Highlighted;

    public DarkButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        ForeColor = Theme.Text;
        BackColor = Color.FromArgb(22, 25, 40);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Theme.Modern)
        {
            float scale = DeviceDpi / 96f;
            g.Clear(Parent?.BackColor ?? Theme.ModernBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = Theme.Rounded(new RectangleF(1, 1, Width - 3, Height - 3), 9 * scale);
            using var fill = new SolidBrush(Highlighted || _down || _hover ? Theme.ModernSelected : Theme.ModernRaised);
            using var border = new Pen(Enabled && (Highlighted || Focused && ShowFocusCues || _hover) ? Theme.ModernAccent : Theme.ModernEdge, scale);
            g.FillPath(fill, shape);
            g.DrawPath(border, shape);
            if (Swatch is { } color)
            {
                var dot = new RectangleF(18*scale, Height/2f - 8*scale, 16*scale, 16*scale);
                using var ink = new SolidBrush(color);
                g.FillEllipse(ink, dot);
                g.DrawEllipse(Pens.Gray, dot);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? Highlighted ? Theme.ModernAccent : Theme.Text : Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            return;
        }
        var back = !Enabled ? Color.FromArgb(16, 18, 30) : _down ? Color.FromArgb(0, 70, 84) : _hover ? Color.FromArgb(30, 36, 58) : BackColor;
        g.Clear(back);
        var edge = Enabled ? Color.FromArgb(0, 200, 220) : Color.FromArgb(52, 57, 86);
        using (var pen = new Pen(edge)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        if (Enabled && Focused && ShowFocusCues)
            using (var ring = new Pen(Color.FromArgb(0, 200, 220))) g.DrawRectangle(ring, 2, 2, Width - 5, Height - 5);
        // Disabled text 4.6:1 on its background: dimmer than an active button, never black on black.
        var fore = Enabled ? ForeColor : Color.FromArgb(122, 128, 164);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}
