namespace AIUsageMonitor;

/// <summary>What the Central's footer shows: the rooms with their cards, the cards alone, or nothing.</summary>
internal enum FooterMode { Full, Cards, Hidden }

/// <summary>
/// The Central's quick settings: the gear at the end of the tab row and Ctrl+vírgula open one short menu
/// with what is changed while working (the footer, the cast, the sound, the AI's browser, where the chat sits over a
/// page), the keyboard shortcuts and the way to the full settings. The button beside it switches the characters on
/// and off in one click (Ctrl+Shift+P), keeping the cards.
/// </summary>
internal sealed partial class CentralForm
{
    // Set by the app (fields, not properties: the WinForms designer analyzer leaves them alone).
    internal Func<bool> CardsOnlyGet = () => false;
    internal Action<bool> CardsOnlySet = _ => { };
    internal Action? OpenAppSettings;
    internal Action? OpenPanel;
    // The panel's own actions, so nothing needs the Central closed.
    internal Action? RefreshQuotas, OpenRoutine, OpenCreditsWindow, OpenHistoryWindow, OpenCleanupWindow, OpenTrashWindow, OpenOptimizeWindow;
    internal Func<bool> QuotasRefreshing = () => false;
    internal Func<int> RefreshedForTests = () => 0;
    internal Func<string> QuotasTip = () => "";

    internal void QuotasChanged() { if (!IsDisposed && IsHandleCreated) _strip.QuotasChanged(); }

    /// <summary>The creative services with a logo at the top of this window (the choice is in Configurações, the gear and the row's right click).</summary>
    internal static (string Id, string Title, string Url, Color Accent)[] TopSites => Sites.Where(s => CreditChoice.InCentral(s.Id)).ToArray();

    private void TopSitesChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        ArrangeTitleButtons();
        _shelf?.Invalidate();
    }

    /// <summary>A check for each service, in the given list: at the top of the Central or on the Criativos card.</summary>
    internal static void FillServices(ToolStrip menu, ToolStripItemCollection items, bool central)
    {
        foreach (var service in CreditChoice.Catalog)
        {
            var id = service.Id;
            bool On() => central ? CreditChoice.InCentral(id) : CreditChoice.IsShown(id);
            ToolStripMenuItem item = null!;
            item = AppMenu.Check(menu, service.Name, On(), () =>
            {
                if (!(central ? CreditChoice.SetInCentral(id, !On()) : CreditChoice.SetShown(id, !On())))
                    MessageBox.Show("Não foi possível salvar a escolha. Nada mudou.", "QuotaDesk · Criativos");
                item.Checked = On();
            });
            items.Add(item);
        }
        Refresh();
        if (menu is ToolStripDropDown drop) KeepWhileChoosing(drop);

        // The card keeps at least one service: the last one is not clickable, and says why.
        void Refresh()
        {
            if (central) return;
            foreach (var item in items.OfType<ToolStripMenuItem>())
            {
                item.Enabled = !(item.Checked && CreditChoice.Options.Count == 1);
                item.ToolTipText = item.Enabled ? null : "O cartão precisa de pelo menos um serviço";
            }
        }
        foreach (var item in items.OfType<ToolStripMenuItem>()) item.Click += (_, _) => Refresh();
    }

    // ---------------------------------------------------------------- the cards

    internal bool CardsOnRight => EffectiveCardsPosition == "right";

    /// <summary>
    /// Where the cards are now: the saved choice, or, on "auto", by the shape of the monitor the window is on —
    /// a landscape screen puts them on the right (along the bottom they squeeze the page), a portrait one along the bottom.
    /// </summary>
    internal string EffectiveCardsPosition => _settings.CardsPosition switch
    {
        "right" => "right",
        "bottom" => "bottom",
        _ => CentralSettings.CardsFor(ScreenArea())
    };

    private Rectangle ScreenArea() =>
        (IsHandleCreated ? System.Windows.Forms.Screen.FromControl(this) : System.Windows.Forms.Screen.FromPoint(Cursor.Position)).Bounds;
    /// <summary>Where the cards are, for the texts: "no rodapé" or "à direita".</summary>
    internal string CardsPlace => CardsOnRight ? "à direita" : "no rodapé";
    internal string CardsPosition => _settings.CardsPosition;
    /// <summary>The computer's name on its card, for the lists of cards.</summary>
    internal Func<string?> PcCardName = () => null;

    /// <summary>The cards' position was saved (the app keeps an open settings window up to date).</summary>
    internal Action? CardsPositionChanged;

    /// <summary>"Embaixo" or "À direita", saved first and then applied. False when it could not be saved: nothing moves.</summary>
    internal bool SetCardsPosition(string position)
    {
        var before = _settings.CardsPosition;
        if (!_settings.TrySetCardsPosition(position)) { CardCatalog.Warn?.Invoke(CardCatalog.PositionSaveFailedText); return false; }
        if (before != _settings.CardsPosition) CardsPositionChanged?.Invoke();
        if (_scene is null) return true;
        _scene.Relayout();
        AfterMove();
        _strip.Invalidate();
        return true;
    }

    internal ToolStripMenuItem PositionMenu(ToolStrip parent)
    {
        var position = AppMenu.Submenu(parent, "Posição dos cartões");
        foreach (var (id, name) in new[] { ("auto", "Automático (pela tela)"), ("bottom", "Embaixo"), ("right", "À direita") })
        {
            var target = id;
            position.DropDownItems.Add(AppMenu.Radio(position.DropDown, name, _settings.CardsPosition == id, () => SetCardsPosition(target)));
        }
        // The size the divider gave the cards, in here and not beside this submenu: the gear's menu
        // has no line to spare (it has to fit a 1080 px screen at 150%).
        position.DropDownItems.Add(AppMenu.Separator());
        position.DropDownItems.Add(CardsSizeMenuItem(position.DropDown));
        return position;
    }

    /// <summary>
    /// The size the divider beside the cards was left at, on a side ("right" or "bottom"), as a share
    /// of the window; 0 = automatic. Saved first, as the position is; false when it could not be saved: the cards go back.
    /// </summary>
    internal bool SaveCardsSize(string side, double share)
    {
        if (_settings.TrySetCardsSize(side, share)) return true;
        CardCatalog.Warn?.Invoke(CardCatalog.SizeSaveFailedText);
        return false;
    }

    internal CentralSettings SettingsForTests => _settings;

    /// <summary>The cards have a size chosen with the divider on the side they are on now.</summary>
    internal bool CardsSizeManual => _settings.CardsSize(EffectiveCardsPosition) > 0;

    /// <summary>Back to the automatic size on the side the cards are on (the same as two clicks on the divider).</summary>
    internal bool ResetCardsSize()
    {
        if (!SaveCardsSize(EffectiveCardsPosition, 0)) return false;
        if (_scene is null) return true;
        _scene.Relayout();
        AfterMove();
        return true;
    }

    /// <summary>Under the three positions (the gear's menu and a card's right click): gives the automatic size back; off while it is automatic.</summary>
    internal ToolStripMenuItem CardsSizeMenuItem(ToolStrip parent)
    {
        var manual = CardsSizeManual;
        var item = AppMenu.Item(parent, "Tamanho dos cartões: automático", () => ResetCardsSize(),
            manual ? "Desfaz o tamanho escolhido na barra de divisão (dois cliques nela fazem o mesmo)" : "Já está automático. Para mudar, arraste a barra entre os cartões e a página");
        item.Enabled = manual;
        return item;
    }

    /// <summary>One check per card, kept open while choosing, and the way back to the six in the default order.</summary>
    internal ToolStripMenuItem VisibleCardsMenu(ToolStrip parent)
    {
        var cards = AppMenu.Submenu(parent, "Cartões visíveis");
        var checks = new List<(string Id, ToolStripMenuItem Item)>();
        void Refresh()
        {
            var shown = CardCatalog.Visible();
            foreach (var (id, item) in checks)
            {
                var available = CardCatalog.IsAvailable(id);
                item.Checked = shown.Contains(id);
                var last = item.Checked && !CardCatalog.CanHide(id);
                item.Enabled = available && !last;
                item.ToolTipText = !available ? (id == "todo" ? "A Rotina está desligada em Configurações → Geral" : "O monitor do computador está desligado em Configurações → PC")
                    : last ? CardCatalog.LastOneHint : null;
            }
        }
        foreach (var id in CardCatalog.Order)
        {
            var card = id;
            var item = AppMenu.Check(cards.DropDown, CardCatalog.Name(id, PcCardName()), false, () => { CardCatalog.SetHidden(card, CardCatalog.Visible().Contains(card)); Refresh(); });
            item.Name = KeepOpen + id;
            checks.Add((id, item));
            cards.DropDownItems.Add(item);
        }
        cards.DropDownItems.Add(AppMenu.Separator());
        var reset = AppMenu.Item(cards.DropDown, "Restaurar padrão", () => { CardCatalog.Reset(); Refresh(); }, "Os seis cartões, na ordem de fábrica");
        reset.Name = KeepOpen + "reset";
        cards.DropDownItems.Add(reset);
        Refresh();
        KeepWhileChoosing(cards.DropDown);
        return cards;
    }

    private ContextMenuStrip? _cardMenu;

    /// <summary>The right click on a card of the Central.</summary>
    internal void ShowCardMenu(string id, Point at)
    {
        _cardMenu?.Dispose();
        var menu = _cardMenu = BuildCardMenu(id);
        var area = Screen.FromPoint(at).WorkingArea;
        var size = menu.GetPreferredSize(Size.Empty);
        var location = new Point(Math.Clamp(at.X, area.Left, Math.Max(area.Left, area.Right - size.Width)),
            Math.Clamp(at.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));
        menu.Show(this, PointToClient(location));
    }

    internal ContextMenuStrip BuildCardMenu(string id)
    {
        var menu = AppMenu.Create(_s);
        menu.Items.Add(AppMenu.Heading(menu, CardCatalog.Name(id, PcCardName())));
        var hide = AppMenu.Item(menu, "Esconder este cartão", () => CardCatalog.SetHidden(id, true));
        hide.Enabled = CardCatalog.CanHide(id);
        if (!hide.Enabled) hide.ToolTipText = CardCatalog.LastOneHint;
        menu.Items.Add(hide);
        menu.Items.Add(VisibleCardsMenu(menu));
        menu.Items.Add(PositionMenu(menu));
        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Item(menu, "Restaurar ordem padrão", CardCatalog.ResetOrder));
        KeepWhileChoosing(menu);
        return menu;
    }

    private const string KeepOpen = "keep-";

    /// <summary>Several services can be switched in a row: a click on one closes neither its list nor the menus above it.</summary>
    internal static void KeepWhileChoosing(ToolStripDropDown menu)
    {
        static bool OnService(ToolStripDropDown d) => d.Items.OfType<ToolStripMenuItem>().Any(i => (i.Selected || i.Pressed) &&
            (i.HasDropDownItems ? OnService(i.DropDown) : i.Name?.StartsWith(KeepOpen, StringComparison.Ordinal) == true || CreditChoice.Catalog.Any(s => s.Name == i.Text)));
        menu.Closing += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && OnService(menu)) e.Cancel = true; };
    }

    internal CentralStrip Strip => _strip;

    /// <summary>The accessible mode.</summary>
    internal bool AccessibilityOn => _settings.Accessibility;

    internal void ToggleAccessibility()
    {
        _settings.Accessibility = !_settings.Accessibility;
        if (!_settings.Volatile) _settings.Save();
        _strip.TabStop = _settings.Accessibility;
        if (!_settings.Accessibility && _strip.Focused) _current.View?.Focus();
        _strip.Invalidate();
    }

    internal FooterMode Footer => _scene is not { Visible: true } ? FooterMode.Hidden : Theme.Modern || CardsOnlyGet() ? FooterMode.Cards : FooterMode.Full;

    /// <summary>The footer can show characters: the Escritório style.</summary>
    internal static bool HasCharacters => !Theme.Modern;

    internal void SetFooter(FooterMode mode)
    {
        if (_scene is null) return;
        // In the Moderno only the footer's visibility changes: the Escritório's "only the cards" stays as it was saved.
        if (Theme.Modern && mode == FooterMode.Full) mode = FooterMode.Cards;
        if (!Theme.Modern && mode != FooterMode.Hidden && CardsOnlyGet() != (mode == FooterMode.Cards)) CardsOnlySet(mode == FooterMode.Cards);
        var show = mode != FooterMode.Hidden;
        if (_scene.Visible != show)
        {
            _scene.Visible = show;
            _settings.ShowScene = show;
            if (!_settings.Volatile) _settings.Save();
        }
        AfterMove();
        _strip.Invalidate();
    }

    /// <summary>
    /// One click: characters off (the cards stay) or back on. A hidden footer comes back with them. In the Moderno the
    /// same click (and Ctrl+Shift+P) shows or hides the cards.
    /// </summary>
    internal void ToggleCharacters() => SetFooter(Theme.Modern ? (Footer == FooterMode.Hidden ? FooterMode.Cards : FooterMode.Hidden)
        : Footer == FooterMode.Full ? FooterMode.Cards : FooterMode.Full);

    internal static readonly (string Keys, string What)[] Shortcuts =
    [
        ("Ctrl+T", "abrir uma aba"),
        ("Ctrl+W", "fechar a aba"),
        ("Ctrl+L", "ir para o endereço (no navegador)"),
        ("Ctrl+D", "salvar ou tirar favorito (no navegador)"),
        ("Ctrl+Shift+B", "abrir favoritos"),
        ("Ctrl+H", "abrir histórico"),
        ("Ctrl+N", "nova conversa (no chat)"),
        ("Ctrl+K", "buscar conversas (no chat)"),
        ("F2", "renomear a conversa (na lista)"),
        ("Ctrl+vírgula", "ajustes rápidos da Central, Assistente e robô"),
        ("Ctrl+Shift+P", "personagens ligados ou desligados (no Moderno: cartões da Central)"),
        ("F6", "com o modo acessível: ir para a fileira de abas e botões (setas andam, Enter aperta)"),
        ("Esc", "fechar menus e janelas pequenas"),
    ];

    internal void ShowShortcuts()
    {
        MessageBox.Show(this, string.Join("\n", Shortcuts.Select(s => s.Keys + "  —  " + s.What)), "QuotaDesk · Atalhos da Central",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Keys handled here whatever has the focus (the page passes the ones it does not use).</summary>
    private bool QuickKey(KeyEventArgs e)
    {
        if (e.Control && !e.Shift && e.KeyCode == Keys.Oemcomma) { _strip.ShowQuickSettings(); return true; }
        if (e.Control && e.Shift && e.KeyCode == Keys.P && HasScene) { ToggleCharacters(); return true; }
        if (e.KeyCode == Keys.F6 && !e.Control && !e.Alt && AccessibilityOn) { _strip.Focus(); return true; }   // the row of tabs and buttons, by keyboard
        return false;
    }
}
