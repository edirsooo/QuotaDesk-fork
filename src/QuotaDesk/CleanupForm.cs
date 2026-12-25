using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;

namespace AIUsageMonitor;

/// <summary>
/// Limpeza: authorized folders on top, the review list in the middle (grouped by kind, a reason per
/// line, ticks), the selected total and where it goes at the bottom. "Enviar" sends to the Windows Recycle Bin, or to
/// the review folder of a disk that has no Bin — never a permanent delete. Then the report replaces the list.
/// </summary>
internal sealed class CleanupForm : DarkForm
{
    internal static float? ForcedScale;
    private float F => ForcedScale ?? DeviceDpi / 96f;
    private int Px(float v) => (int)Math.Round(v * F);
    private const int W = 960, H = 676, TitleH = TitleBar.LogicalHeight;
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    private readonly Func<string?> _reviewFolder;
    private readonly Action? _askClaude;
    private readonly string? _placesFile;
    private List<CleanupPlace> _places;
    private bool _placesUnreadable;   // the saved list exists but could not be read: nothing is written over it unasked
    private List<PlaceStatus> _status = [];
    private readonly List<CleanupItem> _items = [];
    private readonly Canvas _canvas;
    private readonly CleanupList _list;
    private readonly Button _scan, _open, _send, _bin, _claude, _reviewOpen, _putBack, _all, _none;
    private float _linksLeft = W - 24;
    private List<CleanupSender.Stranded> _stranded = [];   // left half way by a send that was cut
    private bool _returning;
    private readonly ToolTip _tips = new() { InitialDelay = 400, ReshowDelay = 100, AutoPopDelay = 9000 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    private CleanupScan? _run;
    private CancellationTokenSource? _cancel;
    private SendReport? _report;
    private bool _sending, _preparingSend;
    private int _done, _total, _unconfirmedSkipped;
    private string _statusText = "";
    private Color _statusColor = Theme.TextDim;
    private readonly List<(RectangleF Area, Action? Click, string? Tip)> _hits = [];
    private string? _lastTip;
    private Dictionary<string, string>? _mounted;
    private List<VolumePlan> _plan = [];
    private List<VolumePlan>? _planOverride;
    private int _planGen;
    private readonly Dictionary<string, VolumeCache> _volumeCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record VolumeCache(string Root, string Label, bool Ok, long Capacity, long Used, string? Why, DateTime AtUtc);
    private readonly List<Font> _fonts = [];
    private float _fontScale;
    private int _chipRows = 1;
    private float ListTop => _chipRows == 1 ? 104 : 142;
    /// <summary>Room taken from the list by the notice of files to give back, when there is one.</summary>
    private float NoticeHeight => _stranded.Count > 0 ? 46 : 0;

    internal bool ReviewOnly { get; }

    public CleanupForm(Action? askClaude, Func<string?> reviewFolder, string? placesFile = null, bool reviewOnly = false) : base(reviewOnly ? "Limpar · revisar arquivos" : "Limpeza · revisar arquivos")
    {
        ReviewOnly = reviewOnly;
        _askClaude = askClaude;
        _reviewFolder = reviewFolder;
        _placesFile = placesFile;
        _places = CleanupPlaces.Load(placesFile, out _placesUnreadable);
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        KeyPreview = true;

        _canvas =new Canvas { Dock = DockStyle.Fill, BackColor = Surface };
        _canvas.Paint += (_, e) => PaintCanvas(e.Graphics);
        _canvas.MouseClick += (_, e) => { foreach (var (area, click, _) in _hits) if (area.Contains(e.Location)) { click?.Invoke(); break; } };
        _canvas.MouseMove += (_, e) =>
        {
            var hit = _hits.FirstOrDefault(h => h.Area.Contains(e.Location));
            _canvas.Cursor = hit.Click is not null ? Cursors.Hand : Cursors.Default;
            if (hit.Tip != _lastTip) { _lastTip = hit.Tip; _tips.SetToolTip(_canvas, hit.Tip ?? ""); }
        };
        _list = new CleanupList();
        _list.SelectionChanged += () => { UpdatePlan(); _canvas.Invalidate(); };
        _list.FocusChanged += () => _canvas.Invalidate();
        _scan = MakeButton("Procurar", primary: true);
        _open = MakeButton("Abrir local");
        _send = MakeButton("Enviar à Lixeira…", primary: true);
        // Windows draws a disabled button's text in dark grey, unreadable here.
        // the disabled main button loses its teal fill too, so it does not look clickable.
        _send.Paint += (_, e) => DarkPaint.Disabled(_send, e.Graphics, DisabledFill, Theme.Skin(Color.FromArgb(50, 58, 84)), Theme.TextDim);
        _bin = MakeButton("Abrir Lixeira do Windows", link: true);
        _claude = MakeButton("Pedir ao Claude", link: true);
        _reviewOpen = MakeButton("Abrir pasta de revisão", link: true);
        _reviewOpen.Visible = false;
        _claude.Visible = askClaude is not null;
        _putBack = MakeButton("Devolver ao lugar", primary: true);
        _putBack.Visible = false;
        _putBack.Paint += (_, e) => DarkPaint.Disabled(_putBack, e.Graphics, _putBack.BackColor, Theme.Skin(Color.FromArgb(50, 58, 84)), Theme.TextDim);
        _tips.SetToolTip(_putBack, "Devolve cada arquivo à pasta de onde saiu. Nunca grava por cima de outro arquivo e nada é apagado.");
        _tips.SetToolTip(_claude, "O jeito antigo: abre o Claude Code no terminal para procurar e mover para a pasta de revisão.");
        _tips.SetToolTip(_bin, "Abre a Lixeira do Windows. O QuotaDesk não esvazia a Lixeira.");
        _scan.Click += (_, _) => { if (_run is { Done: false }) _cancel?.Cancel(); else if (!_sending && !_returning) StartScan(); };
        _open.Click += (_, _) => OpenLocal();
        _send.Click += async (_, _) => { if (_sending) _cancel?.Cancel(); else await SendAsync(); };
        _bin.Click += (_, _) => DiskCleanup.OpenRecycleBin();
        _claude.Click += (_, _) => _askClaude?.Invoke();
        _reviewOpen.Click += (_, _) => { if (_report?.ReviewFolders.FirstOrDefault() is { } f) Open(f); };
        _putBack.Click += async (_, _) => await PutBackAsync();
        // "Selecionar tudo" / "Limpar seleção", above the list on the right.
        _all = MakeButton("Selecionar tudo", link: true);
        _none = MakeButton("Limpar seleção", link: true);
        _tips.SetToolTip(_all, "Marca todos os itens da lista (os protegidos e pulados continuam de fora). Atalho: Ctrl+A na lista.");
        _tips.SetToolTip(_none, "Desmarca tudo.");
        _all.Click += (_, _) => { if (TicksOpen) _list.SetAll(true); };
        _none.Click += (_, _) => { if (TicksOpen) _list.SetAll(false); };
        _list.CanSetAll = () => TicksOpen;   // Ctrl+A follows the same locks as the two links
        _canvas.Controls.AddRange([_list, _scan, _open, _send, _bin, _claude, _reviewOpen, _putBack, _all, _none]);
        Controls.Add(_canvas);
        _canvas.BringToFront();
        Bar.SendToBack();
        _timer.Tick += (_, _) => Drain();
        Arrange();
        RefreshPlaces();
        Shown += (_, _) =>
        {
            // the buttons born hidden get their window now, on the monitor the window opened on, so Windows
            // does not scale their (already scaled) font a second time when they appear (1.5× bigger links at 150%).
            foreach (var hidden in new Control[] { _all, _none, _reviewOpen, _putBack }) _ = hidden.Handle;
            Arrange();
            if (ForcedScale is not null) return;
            if (_status.Any(s => s.Ready)) StartScan();
            _ = LookForStrandedAsync();
        };
        DpiChanged += (_, _) => Arrange();
        FormClosed += (_, _) => { _cancel?.Cancel(); _timer.Stop(); };
    }

    // ------------------------------------------------------------------ layout

    internal override void RefreshChrome()
    {
        base.RefreshChrome();
        _canvas.BackColor = Surface;
        _list.BackColor = Theme.Skin(Color.FromArgb(14, 17, 30));
        foreach (var button in _canvas.Controls.OfType<Button>())
            if (button.Tag is string style) CleanupForm.StyleButton(button, style);
        _fontScale = 0;
        Arrange();
    }

    private Font UiFont(float px, bool bold = false)
    {
        var family = Theme.UseBundledFont && Theme.Mono is { } mono ? mono : new FontFamily("Segoe UI");
        var font = new Font(family, px * F * (Theme.UseBundledFont && Theme.Mono is not null ? 0.92f : 1f), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        _fonts.Add(font);
        return font;
    }

    private Button MakeButton(string text, bool primary = false, bool link = false)
    {
        var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, TabStop = true, Cursor = Cursors.Hand };
        b.Tag = link ? "link" : primary ? "primary" : "normal";
        StyleButton(b, link ? "link" : primary ? "primary" : "normal");
        return b;
    }

    /// <summary>The cleanup's button styles, shared with the Mac's cleanup: primary, normal, link, danger.</summary>
    internal static void StyleButton(Button b, string style)
    {
        b.FlatAppearance.BorderSize = style == "link" ? 0 : 1;
        b.BackColor = style switch { "primary" => (Theme.Modern ? Theme.ModernSelected : Color.FromArgb(12, 44, 58)), "link" => Surface, "danger" => Color.FromArgb(44, 16, 28), _ => Theme.Skin(Color.FromArgb(22, 26, 44)) };
        b.ForeColor = style switch { "primary" => Theme.Cyan, "link" => LinkInk, "danger" => Color.FromArgb(255, 130, 150), _ => Theme.Text };
        b.FlatAppearance.BorderColor = style switch { "primary" => (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 150, 175)), "danger" => Color.FromArgb(210, 60, 84), _ => Theme.Skin(Color.FromArgb(70, 80, 108)) };
        b.FlatAppearance.MouseOverBackColor = style switch { "primary" => Theme.Skin(Color.FromArgb(16, 62, 80)), "danger" => Color.FromArgb(70, 22, 38), _ => Theme.Skin(Color.FromArgb(30, 36, 60)) };
        b.FlatAppearance.MouseDownBackColor = Theme.Skin(Color.FromArgb(36, 44, 72));
        b.TextAlign = style == "link" ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter;
    }

    internal static Color LinkInk => Theme.Modern ? Theme.ModernAccent : Color.FromArgb(120, 210, 235);
    /// <summary>The fill of a disabled button: the neutral one, never the teal of an active main button.</summary>
    internal static Color DisabledFill => Theme.Skin(Color.FromArgb(22, 26, 44));

    /// <summary>The main button and the one at its left, right-aligned; the main one is as wide as its text (it carries the total).</summary>
    internal static void PlaceFooterButtons(Button main, Button side, float right, float y, float scale, float minMain = 190)
    {
        int P(float v) => (int)Math.Round(v * scale);
        var wMain = Math.Clamp(TextRenderer.MeasureText(main.Text, main.Font).Width / scale + 36, minMain, 420);
        var wSide = Math.Max(124, TextRenderer.MeasureText(side.Text, side.Font).Width / scale + 32);
        main.SetBounds(P(right - wMain), P(y), P(wMain), P(38));
        side.SetBounds(P(right - wMain - 12 - wSide), P(y), P(wSide), P(38));
    }

    /// <summary>
    /// "Selecionar tudo · Limpar seleção" right-aligned on the status line above the list. Returns where the
    /// first link starts (logical), so the status text stops before it. The text is centred in a button sized to it, so
    /// where it sits does not depend on the button's inner padding (which does not follow the scale).
    /// </summary>
    internal static float PlaceSelectionLinks(Button all, Button none, float right, float y, float scale)
    {
        int P(float v) => (int)Math.Round(v * scale);
        all.TextAlign = none.TextAlign = ContentAlignment.MiddleCenter;
        var wNone = LinkTextWidth(none, scale);
        var wAll = LinkTextWidth(all, scale);
        var xNone = right - wNone - LinkMargin;
        var xAll = xNone - LinkGap - wAll;   // the dot sits in the gap between the two texts
        none.SetBounds(P(xNone), P(y), P(wNone + 2 * LinkMargin), P(26));
        all.SetBounds(P(xAll), P(y), P(wAll + 2 * LinkMargin), P(26));
        return xAll + LinkMargin;
    }

    private const float LinkMargin = 10, LinkGap = 22;

    /// <summary>
    /// A button that appears later keeps the font of its kind: if Windows rescaled it when it got its
    /// window (on a 150% monitor), it goes back to the one the layout chose, the same as the visible links.
    /// </summary>
    private void KeepLinkFonts()
    {
        if (!IsHandleCreated) return;
        foreach (var b in new[] { _all, _none, _reviewOpen })
            if (b.Visible && !ReferenceEquals(b.Font, _bin.Font)) b.Font = _bin.Font;
        if (_putBack.Visible && !ReferenceEquals(_putBack.Font, _scan.Font)) _putBack.Font = _scan.Font;
    }

    private static float LinkTextWidth(Button b, float scale) =>
        TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width / scale;

    /// <summary>The dot between the two selection links, centred between their texts.</summary>
    internal static void PaintSelectionDot(Graphics g, Button all, Button none, float scale)
    {
        if (!all.Visible || !none.Visible) return;
        var cx = none.Left / scale + LinkMargin - LinkGap / 2;
        var cy = (none.Top + none.Height / 2f) / scale;
        using var dot = new SolidBrush(Theme.TextFaint);
        g.FillEllipse(dot, cx - 1.5f, cy - 1.5f, 3, 3);
    }

    /// <summary>Everything in logical pixels of a 960×676 window; the monitor's scale multiplies.</summary>
    private void Arrange()
    {
        // Fonts only change with the scale. A control handed a font equal to the one it has keeps the old object,
        // so fonts are never disposed while a control may still hold them.
        if (_fontScale != F)
        {
            _fontScale = F;
            var body = UiFont(13, bold: true);
            var link = UiFont(12.5f);
            _scan.Font = _send.Font = _open.Font = _putBack.Font = body;
            _bin.Font = _claude.Font = _reviewOpen.Font = _all.Font = _none.Font = link;
        }
        var linkFont = _bin.Font;
        Bar.Height = Px(TitleH);
        ClientSize = new Size(Px(W), Px(H));
        _chipRows = ChipRows();
        // Canvas coordinates start under the title bar.
        _scan.SetBounds(Px(W - 24 - 168), Px(34), Px(168), Px(32));
        _list.SetBounds(Px(24), Px(ListTop + NoticeHeight), Px(W - 48), Px(458 - ListTop - NoticeHeight));
        _putBack.SetBounds(Px(W - 24 - 4 - 168), Px(ListTop + 4), Px(168), Px(30));
        _linksLeft = PlaceSelectionLinks(_all, _none, W - 24, ListTop - 29, F);
        _list.Zoom = F;
        PlaceFooterButtons(_send, _open, W - 24, 548, F);
        var x = 15;
        foreach (var b in new[] { _bin, _reviewOpen, _claude })
        {
            if (!b.Visible) continue;
            var w = TextRenderer.MeasureText(b.Text, linkFont).Width / F + 18;
            b.SetBounds(Px(x + 12) - 8, Px(600), Px(w), Px(28));   // its inner padding (8 px, never scaled) ends at the column's margin
            x += (int)w + 8;
        }
        _canvas.Invalidate();
        _list.Invalidate();
    }

    // ------------------------------------------------------------------ places

    private void RefreshPlaces()
    {
        _mounted = Volumes.Mounted();
        _volumeCache.Clear();
        RereadPlaces();
        var before = _places.Select(p => (p.Letter, p.Label)).ToList();
        _status = CleanupPlaces.Resolve(_places, _mounted);
        if (ReviewOnly) _status.RemoveAll(s => !string.Equals(Path.GetPathRoot(s.Path), Path.GetPathRoot(_reviewFolder() ?? DiskCleanup.DefaultFolder), StringComparison.OrdinalIgnoreCase));
        // Saved only when a disk came back with another letter or label, not at every look.
        if (!before.SequenceEqual(_places.Select(p => (p.Letter, p.Label)))) TrySave();
        if (_run is null && _report is null && _items.Count == 0) Idle();
        UpdatePlan();
    }

    /// <summary>A list that could not be read (a file held for a moment, a cut write) is tried again before anything else.</summary>
    private void RereadPlaces()
    {
        if (!_placesUnreadable || ForcedScale is not null) return;
        var read = CleanupPlaces.Load(_placesFile, out var still);
        if (still) return;
        _places = read;
        _placesUnreadable = false;
    }

    /// <summary><paramref name="chosen"/>: the owner added or removed a folder, the only thing that may replace an unreadable list.</summary>
    private void TrySave(bool chosen = false)
    {
        if (ForcedScale is not null || (_placesUnreadable && !chosen)) return;
        try
        {
            if (_placesUnreadable) CleanupPlaces.KeepUnreadable(_placesFile);
            CleanupPlaces.Save(_places, _placesFile);
            _placesUnreadable = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Idle()
    {
        _statusColor = Theme.TextDim;
        _statusText = _placesUnreadable ? "Não consegui ler a lista de pastas. Ela não foi alterada; ao adicionar uma pasta, a lista antiga fica guardada ao lado."
            : _places.Count == 0 ? "Adicione uma pasta para começar. Nada fora das pastas autorizadas é olhado nem mexido."
            : _status.Any(s => s.Ready) ? "Clique em Procurar. Só as pastas acima são olhadas." : "Nenhuma pasta autorizada está disponível agora.";
        _list.EmptyText = _places.Count == 0
            ? ["Nenhuma pasta autorizada ainda.", "Clique em \"+ adicionar pasta\" e escolha onde a limpeza pode procurar", "(por exemplo, a pasta dos vídeos gerados ou a pasta de cache)."]
            : ["Nada procurado ainda."];
    }

    private void AddPlace(CleanupPlace? replacing = null)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = replacing is null ? "Escolha uma pasta onde a limpeza pode procurar" : $"Vincular de novo: {replacing.Name}",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (ReviewOnly && !string.Equals(Path.GetPathRoot(dialog.SelectedPath), Path.GetPathRoot(_reviewFolder() ?? DiskCleanup.DefaultFolder), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Escolha uma pasta no disco da revisão para mover no mesmo disco.", "Limpeza");
            return;
        }
        RereadPlaces();
        var others = replacing is null ? _places : _places.Where(p => p != replacing).ToList();
        var (place, problem) = CleanupPlaces.Create(dialog.SelectedPath, others, _reviewFolder());
        if (place is null) { MessageBox.Show(this, problem, "QuotaDesk · limpeza", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (replacing is not null) _places[_places.IndexOf(replacing)] = place;
        else _places.Add(place);
        TrySave(chosen: true);
        RefreshPlaces();
    }

    private void RemovePlace(CleanupPlace place)
    {
        if (_run is { Done: false } || _sending) return;
        var answer = MessageBox.Show(this, $"Tirar \"{place.Name}\" da limpeza?\n\nNada é apagado: a pasta só deixa de ser procurada.", "QuotaDesk · limpeza",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;
        _places.Remove(place);
        _items.RemoveAll(i => i.PlaceKey == place.Key);
        TrySave(chosen: true);
        RefreshPlaces();
        Rebuild();
    }

    // ------------------------------------------------------------------ scan

    private void StartScan()
    {
        RefreshPlaces();
        var roots = _status.Where(s => s.Ready).Select(s => new CleanupScan.Root(s.Path!, s.Place.Key, s.Place.Volume, s.Place.Name)).ToList();
        if (roots.Count == 0) { Idle(); _canvas.Invalidate(); return; }
        _items.Clear();
        _found = _onlyShown = 0;
        _report = null;
        _reviewOpen.Visible = false;
        _list.ReadOnly = false;
        _list.EmptyText = ["Procurando…"];
        Rebuild();
        _cancel?.Dispose();
        _cancel = new CancellationTokenSource();
        var run = _run = new CleanupScan();
        var token = _cancel.Token;
        Task.Run(() => run.Run(roots, token));
        _scan.Text = "Parar";
        _timer.Start();
        Arrange();
        Drain();
    }

    private bool _listDirty;
    private readonly System.Diagnostics.Stopwatch _rebuildClock = System.Diagnostics.Stopwatch.StartNew();
    private int _found, _onlyShown;
    /// <summary>"3 itens", and how many more are only shown, so a list with rows never says zero alone.</summary>
    private string FoundText => $"{_found:N0} {(_found == 1 ? "item" : "itens")}" + (_onlyShown > 0 ? $" e {_onlyShown:N0} só informação" : "");
    /// <summary>Which list is current: a grouping done in the background is only shown if nothing replaced it meanwhile.</summary>
    private int _listGeneration;
    private bool _grouping;

    /// <summary>Takes what the worker found since the last tick: the first finds show while the scan goes on.</summary>
    private void Drain()
    {
        var run = _run;
        if (run is null) return;
        var added = 0;
        while (added < 20000 && run.Found.TryDequeue(out var item)) { _items.Add(item); added++; if (item.Selectable) _found++; else if (CleanupGate.IsShown(item.Kind)) _onlyShown++; }
        // While the search runs the list is regrouped at most once a second,
        // and the grouping and sorting run off the window's thread: only the finished groups are handed to the list.
        if (added > 0) _listDirty = true;
        if (_listDirty && (run.Done || _rebuildClock.ElapsedMilliseconds >= 1000)) RebuildInBackground();
        var found = FoundText;
        if (!run.Done)
        {
            _statusColor = Theme.TextDim;
            _statusText = $"Procurando… {run.Files:N0} arquivos olhados · {found} · {Shorten(run.Current, 60)}";
        }
        else if (run.Found.IsEmpty)
        {
            // The search may end between the regroup check above and here: the last finds are drawn before the timer
            // stops; a grouping still running hands over the last ones itself when it ends.
            if (_listDirty) RebuildInBackground();
            _timer.Stop();
            _scan.Text = "Procurar de novo";
            var secs = run.Clock.Elapsed.TotalSeconds;
            _statusColor = run.Error is not null || run.Cancelled ? Theme.Amber : Theme.TextDim;
            _statusText = run.Cancelled ? $"Parado: {run.Files:N0} arquivos olhados, {found} até aqui (lista parcial)."
                : run.Error is not null ? $"Parou com erro: {run.Error}"
                : $"Pronto · {run.Files:N0} arquivos olhados em {run.Folders:N0} pastas · {found} · {secs.ToString(secs < 10 ? "0.0" : "0", Pt)} s";
            if (_items.Count == 0) _list.EmptyText = ["Nada para limpar nessas pastas.", "Nenhum cache, render, quadro ou cópia automática foi achado."];
            _list.Invalidate();
            UpdatePlan();   // the end of the search lights "Enviar" even when no new item arrived in the last tick
        }
        _canvas.Invalidate();
    }

    /// <summary>
    /// Groups and sorts a snapshot of the finds on a worker and hands the groups to the list on the window's
    /// thread. One grouping at a time; finds that arrive meanwhile are grouped right after it.
    /// </summary>
    private Dictionary<string, CleanupList.Group> _groupCache = new(StringComparer.Ordinal);

    private void RebuildInBackground()
    {
        if (_grouping) { _listDirty = true; return; }
        _listDirty = false;
        _rebuildClock.Restart();
        _grouping = true;
        var generation = ++_listGeneration;
        var snapshot = _items.ToArray();
        var prevCache = _groupCache;
        Task.Run(() => BuildGroups(snapshot, prevCache)).ContinueWith(task =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    _grouping = false;
                    if (IsDisposed) return;
                    if (task.Status == TaskStatus.RanToCompletion && generation == _listGeneration && _report is null)
                    {
                        _groupCache = task.Result.ToDictionary(g => g.Key, g => g, StringComparer.Ordinal);
                        _list.SetGroups(task.Result);
                        UpdatePlan();
                    }
                    if (_listDirty && _run is { Done: true } && _report is null) RebuildInBackground();   // the last finds of a search that already ended
                });
            }
            catch (InvalidOperationException) { }   // the window closed meanwhile
        }, TaskScheduler.Default);
    }

    private static string Shorten(string path, int max) => path.Length <= max ? path : "…" + path[^(max - 1)..];

    private static readonly Dictionary<string, Color> Accent = new()
    {
        ["render"] = Theme.Cyan, ["frames"] = Theme.Blue, ["premiere"] = Theme.Magenta, ["aftereffects"] = Theme.Purple,
        ["davinci"] = Color.FromArgb(255, 140, 105), ["webtemp"] = Theme.Amber, ["blend"] = Theme.Orange, ["autosave"] = Color.FromArgb(150, 200, 255),
        ["proxy"] = Color.FromArgb(130, 220, 200), ["protected"] = Theme.TextFaint, ["skipped"] = Color.FromArgb(200, 160, 80),
        ["r-recycled"] = Theme.Green, ["r-moved"] = Theme.Cyan, ["r-skipped"] = Theme.Amber, ["r-failed"] = Theme.Red, ["r-unconfirmed"] = Theme.Orange,
    };

    /// <summary>The list, grouped by kind (biggest first inside a group). Protected and skipped come last, closed.</summary>
    private void Rebuild()
    {
        // A grouping still running in the background is older than this one: it is dropped.
        _listGeneration++;
        _listDirty = false;
        var built = BuildGroups(_items, _groupCache);
        _groupCache = built.ToDictionary(g => g.Key, g => g, StringComparer.Ordinal);
        _list.SetGroups(built);
        UpdatePlan();
    }

    /// <summary>
    /// The groups for a set of finds. Pure: reuses unchanged groups by key without re-sorting their items,
    /// so only groups that actually received changes are rebuilt on the worker.
    /// </summary>
    private static List<CleanupList.Group> BuildGroups(IReadOnlyList<CleanupItem> items, IReadOnlyDictionary<string, CleanupList.Group>? previous = null)
    {
        var groups = new List<CleanupList.Group>();
        foreach (var kind in items.GroupBy(i => i.Kind).OrderBy(g => g.Key.Order))
        {
            var bucket = kind.ToList();
            if (previous is not null && previous.TryGetValue(kind.Key.Key, out var cached) && cached.Rows.Count == bucket.Count)
            {
                var same = true;
                var existing = new HashSet<CleanupItem>(cached.Rows.Count);
                foreach (var r in cached.Rows) if (r.Item is not null) existing.Add(r.Item);
                foreach (var it in bucket) if (!existing.Contains(it)) { same = false; break; }
                if (same) { groups.Add(cached); continue; }
            }
            var shown = CleanupGate.IsShown(kind.Key);   // found and measured, without a box
            var note = kind.Key == CleanupKinds.Protected || kind.Key == CleanupKinds.Skipped;
            var selectable = !shown && !note;
            var group = new CleanupList.Group
            {
                Key = kind.Key.Key, Title = kind.Key.Group, Selectable = selectable, Accent = Accent.GetValueOrDefault(kind.Key.Key, Theme.Cyan),
                Collapsed = note,
                Hint = shown ? CleanupGate.Hint : kind.Key == CleanupKinds.Protected ? "achados e deixados de fora de propósito" : kind.Key == CleanupKinds.Skipped ? "em uso, sem permissão ou atalhos" : null,
            };
            var ordered = !note ? bucket.OrderByDescending(i => i.Bytes) : bucket.OrderBy(i => i.Shown, StringComparer.OrdinalIgnoreCase);
            foreach (var item in ordered)
                group.Rows.Add(new CleanupList.Row
                {
                    Item = item, Text = item.Shown, Count = item.Count, Chip = !note ? item.Kind.Chip : item.Why.Contains("·") ? item.Why[(item.Why.LastIndexOf('·') + 1)..].Trim() : kind.Key.Chip,
                    Why = !note ? item.Why : item.Why.Contains("·") ? item.Why[..item.Why.LastIndexOf('·')].Trim() : item.Why,
                    Bytes = item.Bytes, Date = item.NewestUtc == default ? null : item.NewestUtc.ToLocalTime(), Selectable = selectable, FullPath = item.Path,
                    Access = item.LastAccessUtc?.ToLocalTime(),
                });
            groups.Add(group);
        }
        return groups;
    }

    // ------------------------------------------------------------------ selection, plan, send

    private IEnumerable<CleanupItem> Chosen => _items.Where(i => i.Selectable && i.Checked);

    /// <summary>Whether "Selecionar tudo" / "Limpar seleção" may change the ticks now (not while files move or a report shows).</summary>
    private bool TicksOpen => !_list.ReadOnly && _report is null && !_sending && !_returning && !_preparingSend;

    private void UpdatePlan()
    {
        var gen = ++_planGen;
        var chosenList = Chosen.ToList();
        var anyChosen = chosenList.Count > 0;
        if (_planOverride is not null)
        {
            _plan = _planOverride;
        }
        else if (ReviewOnly) _plan = CleanupSender.ReviewPlan(chosenList, DateTime.Today, _mounted, _reviewFolder());
        else if (!anyChosen)
        {
            _plan = [];
        }
        else
        {
            var (cachedPlan, missingOrStale) = BuildCachedPlan(chosenList);
            _plan = cachedPlan;
            if (missingOrStale.Count > 0)
                _ = RefreshVolumeCacheAsync(missingOrStale, _mounted, gen);
        }
        ApplyPlanButtonState(anyChosen);
    }

    private (List<VolumePlan> Plans, List<string> NeedQuery) BuildCachedPlan(List<CleanupItem> chosen)
    {
        var now = DateTime.Now;
        var nowUtc = DateTime.UtcNow;
        var plans = new List<VolumePlan>();
        var need = new List<string>();
        foreach (var group in chosen.GroupBy(i => i.Volume, StringComparer.OrdinalIgnoreCase))
        {
            var bytes = group.Sum(i => i.Bytes);
            var files = group.Sum(i => i.Files.Count);
            if (_mounted is not null && !_mounted.TryGetValue(group.Key, out _))
            {
                plans.Add(new VolumePlan(group.Key, "", "", false, "disco desconectado", null, bytes, files, group.Count(), ""));
                continue;
            }
            if (_volumeCache.TryGetValue(group.Key, out var vc))
            {
                if (nowUtc - vc.AtUtc > TimeSpan.FromSeconds(10)) need.Add(group.Key);
                var ok = vc.Ok;
                var why = vc.Why;
                string? warning = null;
                if (ok && bytes > vc.Capacity)
                {
                    ok = false;
                    why = $"a Lixeira deste disco guarda até {DiskCleanup.Size(vc.Capacity)} e a seleção passa disso (o Windows apagaria de vez)";
                }
                else if (ok && bytes > vc.Capacity - vc.Used)
                    warning = "a Lixeira deste disco vai encher: o Windows apaga de vez os itens mais antigos que já estavam nela";
                plans.Add(new VolumePlan(group.Key, vc.Root, vc.Label, ok, why, warning, bytes, files, group.Count(), CleanupSender.ReviewFolderFor(vc.Root, now)));
            }
            else
            {
                need.Add(group.Key);
                var root = _mounted is not null && _mounted.TryGetValue(group.Key, out var r) ? r : "";
                if (root.Length > 0)
                    plans.Add(new VolumePlan(group.Key, root, "", true, null, null, bytes, files, group.Count(), CleanupSender.ReviewFolderFor(root, now)));
            }
        }
        return (plans, need);
    }

    private async Task RefreshVolumeCacheAsync(List<string> volumes, Dictionary<string, string>? mountedHint, int gen)
    {
        Dictionary<string, string> mounted;
        var updates = new Dictionary<string, VolumeCache>(StringComparer.OrdinalIgnoreCase);
        try
        {
            (mounted, updates) = await Task.Run(() =>
            {
                var m = mountedHint is not null ? new Dictionary<string, string>(mountedHint, StringComparer.OrdinalIgnoreCase) : Volumes.Mounted();
                var map = new Dictionary<string, VolumeCache>(StringComparer.OrdinalIgnoreCase);
                foreach (var vol in volumes)
                {
                    if (!m.TryGetValue(vol, out var root)) continue;
                    var label = Volumes.Label(root);
                    var (ok, cap, used, why) = CleanupSender.RecycleSupport(root, vol);
                    map[vol] = new VolumeCache(root, label, ok, cap, used, why, DateTime.UtcNow);
                }
                return (m, map);
            }).ConfigureAwait(false);
        }
        catch (Exception) { return; }

        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed) return;
                _mounted ??= mounted;
                foreach (var (k, v) in updates) _volumeCache[k] = v;
                if (gen != _planGen || _planOverride is not null) return;
                var chosenList = Chosen.ToList();
                var (fresh, _) = BuildCachedPlan(chosenList);
                _plan = fresh;
                ApplyPlanButtonState(chosenList.Count > 0);
            });
        }
        catch (InvalidOperationException) { }
    }

    private void ApplyPlanButtonState(bool hasChosen)
    {
        // Lit only when a click does something: while a search runs, sending waits for it.
        // And at the end of a search, once its last finds are on the list.
        _putBack.Enabled = !_sending && !_returning;
        var any = hasChosen && !_sending && !_returning && !_preparingSend && _report is null && _run is not { Done: false } && !_grouping;
        _send.ForeColor = any || _sending ? Theme.Cyan : Theme.TextFaint;
        _send.FlatAppearance.BorderColor = any || _sending ? (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 150, 175)) : Theme.Skin(Color.FromArgb(50, 58, 84));
        // The total on the button, as on the Mac.
        _send.Text = _sending ? "Parar" : SendLabel(hasChosen ? Chosen.Sum(i => i.Bytes) : 0, _plan.Count > 0 && _plan.All(p => !p.Recycle));
        if (IsHandleCreated) PlaceFooterButtons(_send, _open, W - 24, 548, F);
        // The button is only interactive when a click does something; "Parar" stays enabled while sending.
        _send.Enabled = _sending || any;
        var why = _sending ? "Para o envio depois do arquivo atual."
            : _run is { Done: false } ? "Aguarde a busca terminar para enviar."
            : !hasChosen ? "Marque ao menos um item para enviar."
            : "";
        _send.AccessibleDescription = why;
        _tips.SetToolTip(_send, why);
        _open.Visible = _send.Visible = _report is null || _sending;
        _all.Visible = _none.Visible = _report is null && _items.Any(i => i.Selectable);
        KeepLinkFonts();
        _all.ForeColor = _none.ForeColor = TicksOpen ? LinkInk : Theme.TextFaint;
        _all.Cursor = _none.Cursor = TicksOpen ? Cursors.Hand : Cursors.Default;
        var canScan = _status.Any(st => st.Ready) || _run is { Done: false };
        _scan.ForeColor = canScan ? Theme.Cyan : Theme.TextFaint;
        _scan.FlatAppearance.BorderColor = canScan ? (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 150, 175)) : Theme.Skin(Color.FromArgb(50, 58, 84));
        _canvas.Invalidate();
    }

    /// <summary>"Enviar 15,6 GB à Lixeira…" with something ticked, the plain words without.</summary>
    internal static string SendLabel(long bytes, bool reviewOnly) =>
        bytes > 0 ? $"Enviar {DiskCleanup.Size(bytes)} à {(reviewOnly ? "revisão" : "Lixeira")}…" : reviewOnly ? "Enviar à revisão…" : "Enviar à Lixeira…";

    private async Task SendAsync()
    {
        var chosen = Chosen.ToList();
        if (chosen.Count == 0 || _report is not null || _run is { Done: false } || _grouping || _sending || _returning || _preparingSend) return;
        _preparingSend = true;
        List<VolumePlan> plan;
        try
        {
            ApplyPlanButtonState(true);
            plan = _planOverride ?? await Task.Run(() => ReviewOnly ? CleanupSender.ReviewPlan(chosen, DateTime.Today, Volumes.Mounted(), _reviewFolder()) : CleanupSender.Plan(chosen, DateTime.Now, _mounted));
        }
        finally { _preparingSend = false; }
        if (IsDisposed) { return; }
        ApplyPlanButtonState(Chosen.Any());
        using (var confirm = CleanupConfirm.For(chosen, plan, F))
            if (confirm.ShowDialog(this) != DialogResult.OK || _returning) return;
        await SendChosenAsync(chosen, plan);
    }

    /// <summary>After the confirmation. Whatever ends the send, the window stops saying that it runs: closing the app looks at it.</summary>
    internal async Task SendChosenAsync(List<CleanupItem> chosen, List<VolumePlan> plan)
    {
        _sending = true;
        SendReport report;
        try
        {
            _list.ReadOnly = true;
            _cancel?.Dispose();
            _cancel = new CancellationTokenSource();
            _done = 0; _total = chosen.Sum(i => i.Files.Count);
            UpdatePlan();
            _statusColor = Theme.Amber;
            _statusText = "Enviando… confiro cada arquivo de novo antes de mexer.";
            _canvas.Invalidate();
            report = await CleanupSender.SendAsync(chosen, CleanupPlaces.Resolve(_places), plan,
                (done, total) => BeginInvoke(() => { _done = done; _total = total; _canvas.Invalidate(); }), _cancel.Token, Handle);
        }
        catch (Exception ex)
        {
            Unexpected(ex);
            _sending = false;
            if (IsDisposed) return;
            _list.ReadOnly = false;
            _statusColor = Theme.Red;
            _statusText = "O envio parou: " + ex.Message;
            UpdatePlan();
            return;
        }
        finally { _sending = false; }
        if (IsDisposed) return;
        ShowReport(report);
    }

    /// <summary>An error nobody expected goes to the log (never from a check, which has a journal of its own).</summary>
    private static void Unexpected(Exception ex)
    {
        if (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException) return;
        if (CleanupSender.JournalPathForTests is null) ErrorLog.Write("limpeza", ex);
    }

    /// <summary>The journal is read off the window's thread; only what can really come back is offered.</summary>
    private async Task LookForStrandedAsync()
    {
        List<CleanupSender.Stranded> found;
        try { found = await Task.Run(CleanupSender.FindStranded); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return; }
        if (!IsDisposed) ShowStranded(found);
    }

    internal void ShowStranded(List<CleanupSender.Stranded> found)
    {
        _stranded = found;
        _putBack.Visible = found.Count > 0;
        KeepLinkFonts();
        ApplyPlanButtonState(Chosen.Any());
        Arrange();
    }

    /// <summary>Only with the click: the files go back to where they were, off the window's thread.</summary>
    internal async Task PutBackAsync()
    {
        if (_returning || _sending || _preparingSend || _stranded.Count == 0) return;
        var (back, kept) = (0, _stranded.Count);
        _returning = true;
        try
        {
            _statusColor = Theme.Amber;
            _statusText = "Devolvendo ao lugar… confiro cada arquivo antes de mexer.";
            ApplyPlanButtonState(Chosen.Any());
            (back, kept) = await CleanupSender.PutBackAsync(_stranded);
        }
        catch (Exception ex) { Unexpected(ex); }
        finally { _returning = false; }
        if (IsDisposed) return;
        await LookForStrandedAsync();
        if (IsDisposed) return;
        _statusColor = kept == 0 ? Theme.Green : Theme.Amber;
        _statusText = (back == 1 ? "1 arquivo voltou ao lugar." : $"{back:N0} arquivos voltaram ao lugar.")
            + (kept == 0 ? "" : kept == 1 ? " 1 não pôde voltar e continua guardado onde estava." : $" {kept:N0} não puderam voltar e continuam guardados onde estavam.");
        ApplyPlanButtonState(Chosen.Any());
    }

    /// <summary>The report takes the list's place: what went where, what stayed and why, what failed.</summary>
    internal void ShowReport(SendReport report)
    {
        _report = report;
        _listGeneration++;   // a grouping of the finds still running must not cover the report
        _list.ReadOnly = true;
        var groups = new List<CleanupList.Group>();
        void Aggregate(SendOutcome outcome, string key, string title, string chipText, string? hint = null)
        {
            var lines = report.Lines.Where(l => l.Outcome == outcome).GroupBy(l => l.Item).ToList();
            if (lines.Count == 0) return;
            var g = new CleanupList.Group { Key = key, Title = title, Selectable = false, Accent = Accent[key], Hint = hint };
            foreach (var item in lines.OrderByDescending(x => x.Sum(l => l.Bytes)))
            {
                var unconfirmed = item.Count(l => l.Why.Length > 0);
                g.Rows.Add(new CleanupList.Row
                {
                    Item = item.Key, Text = item.Key.Shown, Count = $"{item.Count():N0} arquivo{(item.Count() == 1 ? "" : "s")}", Chip = chipText,
                    Why = unconfirmed > 0 ? $"{unconfirmed} saíram sem confirmação da Lixeira." : item.Key.Kind.Chip, Bytes = item.Sum(l => l.Bytes), FullPath = item.Key.Path,
                });
            }
            groups.Add(g);
        }
        void Each(Func<SendLine, bool> pick, string key, string title, string chipText)
        {
            var lines = report.Lines.Where(pick).ToList();
            if (lines.Count == 0) return;
            var g = new CleanupList.Group { Key = key, Title = title, Selectable = false, Accent = Accent[key] };
            foreach (var l in lines.Take(20000))
                g.Rows.Add(new CleanupList.Row { Item = l.Item, Text = Tail(l.Path), Chip = chipText, Why = l.Why, Bytes = l.Bytes, FullPath = l.Path });
            groups.Add(g);
        }
        // Report clearly states where Windows "Restaurar" returns recycled files and where the origin log lives.
        Aggregate(SendOutcome.Recycled, "r-recycled", "Enviados à Lixeira do Windows", "na Lixeira",
            "Restaurar devolve à pasta _QuotaDesk-lixeira-*");
        Aggregate(SendOutcome.Moved, "r-moved", "Movidos para a pasta de revisão do disco", "em revisão");
        Each(l => l.Outcome == SendOutcome.Failed, "r-failed", "Falhas", "falhou");
        // Left the folder without the Bin confirming it: not listed as "stayed where it was".
        Each(l => l.Unconfirmed, "r-unconfirmed", "Destino não confirmado (saíram da pasta; confira a Lixeira)", "conferir");
        Each(l => l.Outcome == SendOutcome.Skipped && !l.Unconfirmed, "r-skipped", "Pulados (ficaram onde estavam)", "ficou");
        _list.EmptyText = ["Nada foi enviado."];
        _list.SetGroups(groups);
        _reviewOpen.Visible = report.ReviewFolders.Count > 0;
        KeepLinkFonts();
        var ok = report.Failed == 0 && report.Skipped == 0 && !report.Stopped && report.Unconfirmed == 0;
        _statusColor = ok ? Theme.Green : Theme.Amber;
        _unconfirmedSkipped = report.Lines.Count(l => l.Unconfirmed);
        // Names only what there is: "as falhas" with none was a search for nothing.
        var skipped = report.Skipped - _unconfirmedSkipped > 0;
        var pending = skipped && report.Failed > 0 ? "os pulados e as falhas" : report.Failed > 0 ? "as falhas" : skipped ? "os pulados" : "";
        _statusText = report.Stopped ? "Parado no meio, a pedido. O que já foi está no relatório."
            : ok ? "Tudo certo: cada arquivo foi conferido no destino."
            : report.Unconfirmed > 0 ? "Terminou com pendências: confira na Lixeira os de destino não confirmado" + (pending.Length > 0 ? $" e veja {pending}." : ".")
            : $"Terminou com pendências: veja {pending}.";
        _scan.Text = "Procurar de novo";
        UpdatePlan();
        Arrange();
    }

    private static string Tail(string path)
    {
        var parts = path.Split('\\');
        return parts.Length <= 3 ? path : "…\\" + string.Join('\\', parts[^3..]);
    }

    private void OpenLocal()
    {
        var row = _list.Current;
        var path = row?.FullPath ?? _status.FirstOrDefault(s => s.Ready)?.Path;
        if (path is null) return;
        try
        {
            if (File.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
            else if (Directory.Exists(path)) Open(path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static void Open(string folder)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>Files are going to the Bin or to the review folder now.</summary>
    internal bool Sending => _sending || _returning;

    /// <summary>The app is closing: like "Parar", and the line says what is being waited for.</summary>
    internal void StopSending()
    {
        if (!Sending) return;
        if (_sending) try { _cancel?.Cancel(); } catch (ObjectDisposedException) { }
        _statusColor = Theme.Amber;
        _statusText = _sending ? "Fechando o QuotaDesk: espero o arquivo atual e devolvo o que não foi enviado."
            : "Fechando o QuotaDesk: espero os arquivos voltarem ao lugar.";
        _canvas.Invalidate();
    }

    /// <summary>A send cannot be left half way unseen: while it runs the window stays (its Stop button ends it cleanly).</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (Sending && e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall or CloseReason.TaskManagerClosing)) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && !Sending) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ painting (logical pixels)

    private void Hit(RectangleF logical, Action? click, string? tip = null) =>
        _hits.Add((new RectangleF(logical.X * F, logical.Y * F, logical.Width * F, logical.Height * F), click, tip));

    private void PaintCanvas(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.ScaleTransform(F, F);
        _hits.Clear();
        var small = Theme.Font("mono", 11.5f, FontStyle.Bold);
        var text = Theme.Font("mono", 12.5f);
        using var dim = new SolidBrush(Theme.TextDim);
        using var ink = new SolidBrush(Theme.Text);
        g.DrawString("PASTAS AUTORIZADAS", small, dim, 24, 14);
        PaintChips(g, Theme.Font("mono", 12f));

        var statusRight = _all.Visible ? _linksLeft - 16 : W - 24;
        using (var status = new SolidBrush(_statusColor)) DrawFit(g, _statusText, text, status, new RectangleF(24, ListTop - 26, statusRight - 24, 20));
        PaintSelectionDot(g, _all, _none, F);

        if (_stranded.Count > 0)
        {
            var band = new RectangleF(24, ListTop, W - 48, 38);
            using (var path = Theme.Rounded(band, 7))
            {
                using (var fill = new SolidBrush(Color.FromArgb(30, Theme.Amber))) g.FillPath(fill, path);
                using var edge = new Pen(Color.FromArgb(120, Theme.Amber), 1f);
                g.DrawPath(edge, path);
            }
            using var amber = new SolidBrush(Theme.Amber);
            DrawFit(g, _stranded.Count == 1 ? "Um envio interrompido deixou 1 arquivo fora do lugar. Nada foi apagado."
                : $"Um envio interrompido deixou {_stranded.Count:N0} arquivos fora do lugar. Nada foi apagado.", text, amber, new RectangleF(36, ListTop, W - 48 - 12 - 168 - 16, 38));
        }

        // The focused line, in full: where it is and why it was suggested.
        var row = _list.Current;
        if (row is not null)
        {
            DrawFit(g, row.FullPath, Theme.Font("mono", 11.5f), dim, new RectangleF(24, 466, W - 48, 18), fromStart: true);
            var why = row.Why + (row.Access is { } a ? $" Último acesso: {a.ToString("dd/MM/yy", Pt)} (só uma dica)." : "");
            using var wrap = new StringFormat { Trimming = StringTrimming.EllipsisWord };
            g.DrawString(why, text, ink, new RectangleF(24, 486, W - 48, 36), wrap);
        }
        else if (_items.Count > 0 && _report is null)
            g.DrawString("Clique numa linha para ver o caminho completo e o motivo. A caixa do grupo marca o grupo todo;\n\"Selecionar tudo\" (acima, à direita) marca a lista inteira de uma vez.", Theme.Font("mono", 11.5f), dim, 24, 466);

        using (var line = new Pen(Theme.Skin(Color.FromArgb(40, 46, 72)))) g.DrawLine(line, 24, 532, W - 24, 532);
        PaintFooter(g);
    }

    /// <summary>How many rows the folder chips take (1 or 2), measured the way <see cref="PaintChips"/> lays them out.</summary>
    private int ChipRows()
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        var font = Theme.Font("mono", 12f);
        float x = 24;
        const float right = W - 24 - 168 - 16;
        var titles = _status.Select(st => (st.Title, Add: false)).Append(("+ adicionar pasta", true));
        foreach (var (title, add) in titles)
        {
            var width = g.MeasureString(title, font).Width + (add ? 20 : 40);
            if (x + width > right && x > 24) return 2;   // a too-long first chip is cut, not moved down
            x += width + 8;
        }
        return 1;
    }

    private void PaintChips(Graphics g, Font font)
    {
        float x = 24, y = 34;
        const float h = 32, right = W - 24 - 168 - 16;
        var chips = _status.Select(s => (s.Title, s.State, Place: (CleanupPlace?)s.Place, Status: (PlaceStatus?)s)).ToList();
        chips.Add(("+ adicionar pasta", PlaceState.Ready, null, null));
        var row = 0;
        // On the second row the last folder chip leaves room for "+N pastas" and "+ adicionar pasta".
        var addRoom = g.MeasureString(chips[^1].Title, font).Width + 20 + 8;
        var reserve = g.MeasureString("+99 pastas", font).Width + 20 + 8 + addRoom;
        // What a click on a folder chip does; the "+N pastas" list offers the same for the folders it hides.
        static Action? ClickOf(PlaceState state, CleanupPlace p, PlaceStatus status, CleanupForm form) => state switch
        {
            PlaceState.Ready => () => Open(status.Path!),
            PlaceState.Disconnected => null,
            _ => () => form.AddPlace(p),
        };
        // "+ adicionar pasta" while a search or a send runs: drawn faint and dashed, with the plain arrow
        // cursor and a tip saying why, instead of looking clickable and ignoring the click.
        var addBusy = _run is { Done: false } || _sending;
        var addColor = addBusy ? Theme.TextFaint : Theme.Cyan;
        Action? addClick = addBusy ? null : () => AddPlace();
        var addTip = !addBusy ? "Escolher outra pasta para a limpeza procurar."
            : _sending ? "Espere o envio terminar: adicionar pasta volta a funcionar quando ele acabar."
            : "Espere a busca terminar (ou clique em Parar): adicionar pasta volta a funcionar quando ela acabar.";
        for (var i = 0; i < chips.Count; i++)
        {
            var (title, state, place, status) = chips[i];
            var adding = place is null;
            var pad = adding ? 20 : 40;
            var width = g.MeasureString(title, font).Width + pad;
            var lastFolder = i == chips.Count - 2;
            float Limit() => row != 1 || adding ? right : lastFolder ? right - addRoom : right - reserve;
            var limit = Limit();
            if (x + width > limit && x > 24)
            {
                if (row == 1)
                {
                    // Out of room on the second row: the rest are counted, and the "add" chip still shows after them.
                    var rest = adding ? 0 : chips.Count - 1 - i;
                    if (rest > 0)
                    {
                        var label = rest == 1 ? "+1 pasta" : $"+{rest} pastas";
                        var restWidth = g.MeasureString(label, font).Width + 20;
                        var restArea = new RectangleF(x, y, restWidth, h);
                        DrawChip(g, font, label, restArea, Theme.TextDim, false, false);
                        var hidden = chips.Skip(i).Take(rest).Where(c => c.Place is not null && c.Status is not null).ToList();
                        Hit(restArea, () => ShowHiddenPlaces(hidden.Select(c => (c.Title, c.Status!, c.Place!, ClickOf(c.State, c.Place!, c.Status!, this))).ToList()),
                            "Ver as outras pastas autorizadas.");
                        x += restWidth + 8;
                    }
                    var addTitle = chips[^1].Title;
                    var addArea = new RectangleF(x, y, g.MeasureString(addTitle, font).Width + 20, h);
                    DrawChip(g, font, addTitle, addArea, addColor, false, addBusy);
                    Hit(addArea, addClick, addTip);
                    break;
                }
                row++; x = 24; y += h + 6;
                limit = Limit();
            }
            // The first chip of a row is checked too: a title longer than the room is cut with "…".
            if (x + width > limit)
            {
                title = FitEnd(g, title, font, limit - x - pad);
                width = limit - x;
            }
            var area = new RectangleF(x, y, width, h);
            var color = adding ? addColor : state switch { PlaceState.Ready => Theme.Text, PlaceState.Disconnected => Theme.TextFaint, _ => Theme.Amber };
            DrawChip(g, font, title, area, color, !adding, adding ? addBusy : state == PlaceState.Disconnected);
            if (adding) Hit(area, addClick, addTip);
            else
            {
                var p = place!;
                var tip = state switch
                {
                    PlaceState.Ready => $"{status!.Path}\nClique para abrir. Disco: {(p.Label.Length > 0 ? p.Label : p.Letter)}.",
                    PlaceState.Disconnected => "O disco desta pasta não está ligado. Ligue e clique em Procurar.",
                    PlaceState.OtherPc => "Pasta vinculada em outro computador. Clique para escolher a pasta de novo neste.",
                    _ => "O disco está ligado, mas a pasta não foi encontrada (mudou de nome?). Clique para escolher de novo.",
                };
                Hit(new RectangleF(area.Right - 26, y, 26, h), () => RemovePlace(p), "Tirar da limpeza (nada é apagado).");
                Hit(new RectangleF(area.X, y, area.Width - 26, h), ClickOf(state, p, status!, this), tip);
            }
            x += width + 8;
        }
        // One row of folders leaves the list higher; two rows push it down.
        if (row + 1 != _chipRows && IsHandleCreated) { _chipRows = row + 1; BeginInvoke(Arrange); }
    }

    /// <summary>Cuts a title at the end with "…" so it fits the given width.</summary>
    private static string FitEnd(Graphics g, string text, Font font, float width)
    {
        if (g.MeasureString(text, font).Width <= width) return text;
        for (var n = text.Length - 1; n > 0; n--)
        {
            var cut = text[..n].TrimEnd() + "…";
            if (g.MeasureString(cut, font).Width <= width) return cut;
        }
        return "…";
    }

    private ContextMenuStrip? _hiddenMenu;

    /// <summary>The folders behind "+N pastas", each with the same action as its chip.</summary>
    private void ShowHiddenPlaces(List<(string Title, PlaceStatus Status, CleanupPlace Place, Action? Click)> hidden)
    {
        if (hidden.Count == 0) return;
        _hiddenMenu?.Dispose();
        var menu = _hiddenMenu = AppMenu.Create(DeviceDpi / 96f);   // the app's menu style
        foreach (var (title, status, place, click) in hidden)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            var text = status.State switch
            {
                PlaceState.Ready => title,
                PlaceState.Disconnected => title + " (disco desligado)",
                PlaceState.OtherPc => title + " (escolher de novo)",
                _ => title + " (não encontrada)",
            };
            var entry = new ToolStripMenuItem(text) { Enabled = click is not null, ToolTipText = status.Path ?? "" };
            if (click is not null) entry.Click += (_, _) => click();
            menu.Items.Add(entry);
            // The "×" of a visible chip, for the hidden ones too.
            var remove = new ToolStripMenuItem("   × Tirar da limpeza (nada é apagado)");
            remove.Click += (_, _) => RemovePlace(place);
            menu.Items.Add(remove);
        }
        menu.Show(Cursor.Position);
    }

    private static void DrawChip(Graphics g, Font font, string text, RectangleF area, Color color, bool closable, bool dashed)
    {
        using (var path = Theme.Rounded(area, 7))
        {
            using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(18, 22, 38)))) g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(dashed ? 90 : 150, color), 1f) { DashStyle = dashed ? DashStyle.Dash : DashStyle.Solid };
            g.DrawPath(pen, path);
        }
        using var ink = new SolidBrush(color);
        using var center = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, ink, new RectangleF(area.X + 10, area.Y, area.Width - 10, area.Height), center);
        if (closable)
        {
            using var x = new Pen(Color.FromArgb(160, Theme.TextDim), 1.4f);
            var cx = area.Right - 14; var cy = area.Y + area.Height / 2;
            g.DrawLine(x, cx - 4, cy - 4, cx + 4, cy + 4);
            g.DrawLine(x, cx - 4, cy + 4, cx + 4, cy - 4);
        }
    }

    private void PaintFooter(Graphics g)
    {
        var big = Theme.Font("mono", 16f, FontStyle.Bold);
        var text = Theme.Font("mono", 12f);
        using var dim = new SolidBrush(Theme.TextDim);
        using var ink = new SolidBrush(Theme.Text);
        using var amber = new SolidBrush(Theme.Amber);
        var area = new RectangleF(24, 576, _open.Left / F - 24 - 16, 18);
        if (_report is { } r)
        {
            var head = r.Moved > 0 && r.Recycled > 0 ? $"{r.Recycled:N0} arquivos na Lixeira · {r.Moved:N0} em revisão"
                : r.Moved > 0 ? $"{r.Moved:N0} arquivos ({DiskCleanup.Size(r.MovedBytes)}) em revisão" : $"{r.Recycled:N0} arquivos ({DiskCleanup.Size(r.RecycledBytes)}) na Lixeira";
            using (var color = new SolidBrush(_statusColor)) g.DrawString(head, big, color, 24, 548);
            // Kept short so the closing sentence fits one line even with every count shown.
            var tail = $"{r.Skipped - _unconfirmedSkipped:N0} pulados · " + (_unconfirmedSkipped > 0 ? $"{_unconfirmedSkipped:N0} destino a conferir · " : "") +
                $"{r.Failed:N0} falhas · enviados: {DiskCleanup.Size(r.RecycledBytes + r.MovedBytes)}. " +
                (r.Recycled > 0 && r.Moved > 0 ? "O espaço volta ao esvaziar a Lixeira e a pasta de revisão." : r.Recycled > 0 ? "O espaço volta ao esvaziar a Lixeira." : "O espaço volta ao apagar a pasta de revisão.");
            DrawFit(g, tail, text, dim, new RectangleF(24, 576, W - 48, 18));
            return;
        }
        if (_sending)
        {
            g.DrawString($"Enviando… {_done:N0} de {_total:N0} arquivos", big, amber, 24, 548);
            DrawFit(g, "Cada arquivo é conferido de novo antes de sair. \"Parar\" termina o lote atual e para.", text, dim, area);
            return;
        }
        var chosen = Chosen.ToList();
        var bytes = chosen.Sum(i => i.Bytes);
        // "marcados", the same word as the Mac and as "Marque o que quer…".
        g.DrawString(chosen.Count == 0 ? "Nada marcado" : $"{chosen.Count:N0} marcado{(chosen.Count == 1 ? "" : "s")} · {DiskCleanup.Size(bytes)}", big, chosen.Count == 0 ? dim : ink, 24, 548);
        string where;
        var warn = false;
        if (chosen.Count == 0) where = "Marque o que quer tirar. Nada aqui é apagado de vez.";
        else if (ReviewOnly) where = "Destino: " + (_reviewFolder() ?? DiskCleanup.DefaultFolder) + " · o espaço permanece ocupado até a revisão";
        else if (_plan.All(p => p.Recycle)) { where = "vão para a Lixeira do Windows (dá para recuperar)"; warn = _plan.Any(p => p.Warning is not null); if (warn) where += " · a Lixeira vai encher"; }
        else
        {
            where = "Destino: " + string.Join(" · ", _plan.Select(p => p.Root.Length == 0 ? "disco desconectado (ficam)"
                : p.Recycle ? $"{p.Root.TrimEnd('\\')} Lixeira do Windows" : $"{p.Root.TrimEnd('\\')} sem Lixeira → pasta de revisão do disco"));
            warn = true;
        }
        DrawFit(g, where, text, warn ? amber : dim, area);
    }

    internal static void DrawFit(Graphics g, string text, Font font, Brush brush, RectangleF area, bool fromStart = false, char separator = '\\')
    {
        if (fromStart && g.MeasureString(text, font).Width > area.Width) text = CleanupList.FitStart(g, text, font, area.Width, separator);
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, area, format);
    }

    private sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; ResizeRedraw = true; }
    }

    // ------------------------------------------------------------------ previews (simulated data, never the user's)

    internal void LoadPreview(List<PlaceStatus> status, List<CleanupItem> items, List<VolumePlan> plan, string statusText)
    {
        _status = status;
        _places = status.Select(s => s.Place).ToList();
        _items.Clear();
        _items.AddRange(items);
        _planOverride = plan;
        _statusText = statusText;
        _scan.Text = "Procurar de novo";
        Rebuild();
        _list.FocusFirstItem();
        Arrange();
    }

    /// <summary>Screens of the cleanup at 100% and 150%, with invented folders and files.</summary>
    public static void Preview(string folder)
    {
        Directory.CreateDirectory(folder);
        var trace = Path.Combine(folder, "QuotaDesk-previa-limpeza.log");
        void Trace(string step) { try { BoundedLog.Append(trace, $"{DateTime.Now:HH:mm:ss.fff} {step}"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Trace("início");
        try { PreviewShots(folder, Trace); }
        catch (Exception ex) { Trace(ex.ToString()); throw; }
        finally { ForcedScale = null; }
    }

    private static void PreviewShots(string folder, Action<string> Trace)
    {
        // The title-bar bin, measuring an invented review folder in %TEMP%.
        var bin = Path.Combine(Path.GetTempPath(), "QuotaDesk-previa", CleanupPlaces.ReviewName);
        foreach (var (rel, size) in new[] { (@"2026-11-20\Exemplo A\_render_final\seg_0001.mp4", 4_000_000), (@"2026-11-20\LEIA-ME.txt", 900), (@"2026-11-19\backup-projeto.zip", 2_500_000) })
        {
            var path = Path.Combine(bin, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) File.WriteAllBytes(path, new byte[size]);
        }
        foreach (var scale in new[] { 1f, 1.5f })
        {
            using var dialog = new CleanupDialog(bin, scale) { StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000), ShowInTaskbar = false };
            dialog.Show();
            for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bmp, new Rectangle(Point.Empty, dialog.Size));
            bmp.Save(Path.Combine(folder, $"lixeira-do-titulo-{(int)(scale * 100)}.png"), ImageFormat.Png);
            dialog.Close();
        }
        var (status, items, plan) = PreviewData();
        foreach (var scale in new[] { 1f, 1.5f })
        {
            ForcedScale = scale;
            var tag = (int)(scale * 100);
            void Shoot(Form form, string name)
            {
                Trace($"foto {name} {tag}");
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-8000, -8000);
                form.ShowInTaskbar = false;
                form.Show();
                for (var i = 0; i < 3; i++) { Application.DoEvents(); Thread.Sleep(30); }
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(folder, $"limpeza-{name}-{tag}.png"), ImageFormat.Png);
                Trace($"salva {name} {tag}");
            }
            var empty = Path.Combine(Path.GetTempPath(), "QuotaDesk-previa-limpeza.json");
            using (var form = new CleanupForm(() => { }, () => null, empty)) { form._places.Clear(); form.RefreshPlaces(); Shoot(form, "1-vazia"); form.Close(); }
            using (var form = new CleanupForm(() => { }, () => null, empty))
            {
                form.LoadPreview(status, items.Select(Clone).ToList(), plan, "Pronto · 52.418 arquivos olhados em 1.204 pastas · 9 itens · 6,4 s");
                Shoot(form, "2-revisao");
                using (var confirm = CleanupConfirm.For(form.Chosen.ToList(), plan, scale)) Shoot(confirm, "3-confirmar");
                var report = new SendReport();
                foreach (var item in form.Chosen)
                {
                    var p = plan.First(v => v.Volume == item.Volume);
                    var n = Math.Max(1, item.Files.Count);
                    for (var i = 0; i < Math.Min(n, 3); i++)
                        report.Add(new SendLine(item.Path + $"\\f{i}", item.Bytes / Math.Min(n, 3), p.Recycle ? SendOutcome.Recycled : SendOutcome.Moved, "", item));
                    if (!p.Recycle) report.ReviewFolders.Add(p.ReviewFolder);
                }
                var first = form.Chosen.First();
                report.Add(new SendLine(first.Path + @"\seg_0183.mp4", 52_000_000, SendOutcome.Skipped, "mudou depois da varredura", first));
                report.Add(new SendLine(first.Path + @"\seg_0184.mp4", 51_000_000, SendOutcome.Skipped, "em uso por outro programa", first));
                form.ShowReport(report);
                form._list.FocusFirstItem();
                Shoot(form, "4-relatorio");
                form.Close();
            }
            // Files a cut send left half way: the notice and its button above the list.
            using (var form = new CleanupForm(() => { }, () => null, empty))
            {
                form.LoadPreview(status, items.Select(Clone).ToList(), plan, "Pronto · 52.418 arquivos olhados em 1.204 pastas · 9 itens · 6,4 s");
                form.ShowStranded(Enumerable.Range(0, 12).Select(n => new CleanupSender.Stranded("previa", $@"D:\Exemplo\{n}.tmp", $@"D:\Exemplo\_QuotaDesk-lixeira-previa\{n}.tmp", default, 1)).ToList());
                Shoot(form, "6-devolver");
                form.Close();
            }
            // Many folders: the chips wrap to a second row, the list moves down, the rest are counted.
            using (var form = new CleanupForm(() => { }, () => null, empty))
            {
                var many = status.ToList();
                foreach (var name in new[] { "Clientes 2026", "Cache do After Effects", "Remotion temporários", "Blender cenas", "Backup HD externo", "Downloads de mídia", "Projetos antigos" })
                {
                    var p = new CleanupPlace { Volume = "vol-" + name, Relative = name, Label = "Dados", Letter = "D:", Pc = Environment.MachineName };
                    many.Add(new PlaceStatus(p, PlaceState.Ready, @"D:\" + name, "D: · " + name));
                }
                form.LoadPreview(many, items.Select(Clone).ToList(), plan, "Pronto · 52.418 arquivos olhados em 1.204 pastas · 9 itens · 6,4 s");
                Shoot(form, "5-muitas-pastas");
                form.Close();
            }
        }
        ForcedScale = null;
    }

    private static CleanupItem Clone(CleanupItem i) => new()
    {
        Kind = i.Kind, Path = i.Path, IsFolder = i.IsFolder, Shown = i.Shown, Count = i.Count, Files = i.Files, Bytes = i.Bytes, NewestUtc = i.NewestUtc,
        LastAccessUtc = i.LastAccessUtc, Why = i.Why, Checked = i.Checked, Selectable = i.Selectable, PlaceKey = i.PlaceKey, Volume = i.Volume,
    };

    internal static (List<PlaceStatus>, List<CleanupItem>, List<VolumePlan>) PreviewData()
    {
        var now = DateTime.UtcNow;
        var e = new CleanupPlace { Volume = "vol-d", Relative = @"Exemplo\Renders", Label = "Dados", Letter = "D:", Pc = Environment.MachineName };
        var f = new CleanupPlace { Volume = "vol-f", Relative = "Renders", Label = "Disco externo", Letter = "F:", Pc = Environment.MachineName };
        var hd = new CleanupPlace { Volume = "vol-x", Relative = "Arquivo", Label = "Arquivo", Letter = "G:", Pc = Environment.MachineName };
        var status = new List<PlaceStatus>
        {
            new(e, PlaceState.Ready, @"D:\Exemplo\Renders", "D: · Renders"),
            new(f, PlaceState.Ready, @"F:\Renders", "F: · Renders"),
            new(hd, PlaceState.Disconnected, null, "HD Arquivo · desconectado"),
        };
        CleanupItem I(CleanupKind kind, CleanupPlace place, string rel, string count, double gb, int days, bool ticked, string why, bool folder = true, int files = 3) => new()
        {
            Kind = kind, Path = (place.Letter + "\\" + place.Relative + "\\" + rel).TrimEnd('\\'), IsFolder = folder, Shown = place.Name + "\\" + rel, Count = count,
            Bytes = (long)(gb * 1073741824), NewestUtc = now.AddDays(-days), Checked = ticked, PlaceKey = place.Key, Volume = place.Volume,
            Files = Enumerable.Range(0, files).Select(n => new CleanFile($"{n}", 1, now)).ToList(),
            Why = why + $" Sem mexer há {days} dias (a idade é só um indício).", LastAccessUtc = now.AddDays(-days + 2),
        };
        var items = new List<CleanupItem>
        {
            I(CleanupKinds.Render, e, @"Exemplo A\_render_final\", "184 arquivos", 9.8, 12, true, "Pedaços usados para montar o vídeo. Há um vídeo mais novo ao lado: Exemplo A final.mp4.", files: 184),
            I(CleanupKinds.Render, f, @"Vídeo v4\_render_\", "62 arquivos", 2.2, 3, false, "Pedaços usados para montar o vídeo. Não achei o vídeo final ao lado: confira antes.", files: 62),
            I(CleanupKinds.Frames, e, @"Vídeo v3\quadros\Vídeo v3_####.png", "2.340 quadros", 4.1, 9, true, "2.340 quadros PNG numerados. Há um vídeo mais novo com o mesmo nome: Vídeo v3.mp4.", false, 2340),
            I(CleanupKinds.Premiere, f, @"Cache\Media Cache Files\", "1.208 arquivos", 1.7, 6, true, CleanupKinds.Premiere.Why, files: 1208),
            I(CleanupKinds.Blend, e, @"cena3d\maquete.blend1", "", 0.37, 15, false, "Cópia automática do Blender; o arquivo maquete.blend original continua.", false, 1),
            I(CleanupKinds.Autosave, e, @"Exemplo A\Adobe Premiere Pro Auto-Save\", "20 arquivos", 0.21, 12, false, CleanupKinds.Autosave.Why, files: 20),
            I(CleanupKinds.Proxy, f, @"Vídeo v4\Proxies\", "48 arquivos", 6.3, 4, false, CleanupKinds.Proxy.Why, files: 48),
            CleanupItem.Note(CleanupKinds.Protected, @"D:\Exemplo\Renders\Exemplo A\Exemplo A final.mp4", "entrega final · protegido", e.Key, @"Renders\Exemplo A\Exemplo A final.mp4", 1_181_116_006, now.AddDays(-11)),
            CleanupItem.Note(CleanupKinds.Skipped, @"F:\Renders\Vídeo v4\_render_\parte_0062.mp4", "em uso por outro programa", f.Key, @"Renders\Vídeo v4\_render_\parte_0062.mp4", 38_000_000, now),
        };
        foreach (var item in items) { CleanupGate.Close(item); item.Checked = item.Selectable; }   // the sample ticks what a person may tick
        var plan = new List<VolumePlan>
        {
            new("vol-d", @"D:\", "Dados", true, null, null, 0, 0, 0, @"C:\QuotaDesk-Revisao\" + DateTime.Now.ToString("yyyy-MM-dd")),
            new("vol-f", @"F:\", "Disco externo", false, "pendrive ou cartão", null, 0, 0, 0, @"F:\QuotaDesk-Revisao\" + DateTime.Now.ToString("yyyy-MM-dd")),
        };
        // The plan totals follow the ticks of the sample.
        plan = plan.Select(p => p with
        {
            Bytes = items.Where(i => i.Checked && i.Selectable && i.Volume == p.Volume).Sum(i => i.Bytes),
            Files = items.Where(i => i.Checked && i.Selectable && i.Volume == p.Volume).Sum(i => i.Files.Count),
            Items = items.Count(i => i.Checked && i.Selectable && i.Volume == p.Volume),
        }).Where(p => p.Items > 0).ToList();
        return (status, items, plan);
    }
}

/// <summary>The question before anything moves: how many, how much, and where each disk's part goes.</summary>
internal sealed class CleanupConfirm : DarkForm
{
    /// <summary>
    /// Also the Mac's questions. <paramref name="ok"/> null: a notice with one button. <paramref name="danger"/>:
    /// red button (a permanent delete). <paramref name="safeDefault"/>: Enter does not confirm, the focus starts on "Voltar".
    /// </summary>
    internal CleanupConfirm(string title, List<(string Text, Color Color)> lines, string? ok, float scale, bool danger = false, bool safeDefault = false, string back = "Voltar", string caption = "Confirmar")
        : base(caption)
    {
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        int Px(float v) => (int)Math.Round(v * scale);
        const int width = 600, margin = 24;
        var family = Theme.UseBundledFont && Theme.Mono is { } mono ? mono : new FontFamily("Segoe UI");
        var k = Theme.UseBundledFont && Theme.Mono is not null ? 0.92f : 1f;
        var head = new Font(family, 17 * scale * k, FontStyle.Bold, GraphicsUnit.Pixel);
        var body = new Font(family, 13 * scale * k, GraphicsUnit.Pixel);
        var bold = new Font(family, 13 * scale * k, FontStyle.Bold, GraphicsUnit.Pixel);
        Bar.Height = Px(TitleBar.LogicalHeight);
        var y = Px(TitleBar.LogicalHeight + 20);
        var titleLabel = new Label { Text = title, Font = head, ForeColor = Theme.Text, AutoSize = false };
        var size = TextRenderer.MeasureText(title, head, new Size(Px(width - 2 * margin), 1000), TextFormatFlags.WordBreak);
        titleLabel.SetBounds(Px(margin), y, Px(width - 2 * margin), size.Height + Px(4));
        Controls.Add(titleLabel);
        y += size.Height + Px(14);
        foreach (var (text, color) in lines)
        {
            var label = new Label { Text = text, Font = body, ForeColor = color, AutoSize = false };
            var s = TextRenderer.MeasureText(text, body, new Size(Px(width - 2 * margin), 1000), TextFormatFlags.WordBreak);
            label.SetBounds(Px(margin), y, Px(width - 2 * margin), s.Height + Px(2));
            Controls.Add(label);
            y += s.Height + Px(10);
        }
        y += Px(10);
        var backButton = new Button { Text = back, Font = bold, FlatStyle = FlatStyle.Flat, BackColor = Theme.Skin(Color.FromArgb(22, 26, 44)), ForeColor = Theme.Text, DialogResult = DialogResult.Cancel };
        backButton.FlatAppearance.BorderColor = Theme.Skin(Color.FromArgb(70, 80, 108));
        var backWidth = Math.Max(Px(110), TextRenderer.MeasureText(back, bold).Width + Px(32));
        backButton.SetBounds(Px(width - margin) - backWidth, y, backWidth, Px(38));
        Controls.Add(backButton);
        CancelButton = backButton;
        if (ok is not null)
        {
            var send = new Button
            {
                Text = ok, Font = bold, FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.OK,
                BackColor = danger ? Color.FromArgb(150, 30, 50) : (Theme.Modern ? Theme.ModernSelected : Color.FromArgb(12, 44, 58)), ForeColor = danger ? Color.White : Theme.Cyan,
            };
            send.FlatAppearance.BorderColor = danger ? Color.FromArgb(210, 60, 84) : (Theme.Modern ? Theme.ModernAccent : Color.FromArgb(0, 150, 175));
            var sendWidth = Math.Max(Px(150), TextRenderer.MeasureText(ok, bold).Width + Px(32));
            send.SetBounds(backButton.Left - Px(12) - sendWidth, y, sendWidth, Px(38));
            Controls.Add(send);
            if (!safeDefault) AcceptButton = send;
        }
        if (safeDefault || ok is null)
        {
            // The safe answer is the one that stands out: a clear 2 px ring, brighter text.
            if (ok is not null)
            {
                backButton.FlatAppearance.BorderSize = 2;
                backButton.FlatAppearance.BorderColor = CleanupForm.LinkInk;
                backButton.ForeColor = Color.White;
            }
            AcceptButton = backButton;
            backButton.TabIndex = 0;
            Shown += (_, _) => backButton.Focus();
        }
        ClientSize = new Size(Px(width), y + Px(38 + margin));
        Disposed += (_, _) => { head.Dispose(); body.Dispose(); bold.Dispose(); };
    }

    public static CleanupConfirm For(IReadOnlyList<CleanupItem> chosen, IReadOnlyList<VolumePlan> plan, float scale)
    {
        var count = chosen.Count;
        var bytes = chosen.Sum(i => i.Bytes);
        var files = chosen.Sum(i => i.Files.Count);
        var bin = plan.Where(p => p.Recycle).ToList();
        var off = plan.Where(p => !p.Recycle && p.Root.Length > 0).ToList();
        var gone = plan.Where(p => p.Root.Length == 0).ToList();
        var itens = count == 1 ? "1 item" : $"{count:N0} itens";
        var title = off.Count == 0 && gone.Count == 0 ? $"Enviar {itens} ({DiskCleanup.Size(bytes)}) para a Lixeira"
            : bin.Count == 0 && gone.Count == 0 ? $"Mover {itens} ({DiskCleanup.Size(bytes)}) para a pasta de revisão do disco"
            : $"Enviar {itens} ({DiskCleanup.Size(bytes)})";
        var lines = new List<(string, Color)>();
        if (bin.Count > 0)
        {
            lines.Add(($"Para a Lixeira do Windows: {(bin.Sum(p => p.Items) is var n && n == 1 ? "1 item" : $"{n:N0} itens")}, {bin.Sum(p => p.Files):N0} arquivos, {DiskCleanup.Size(bin.Sum(p => p.Bytes))} " +
                $"({string.Join(", ", bin.Select(p => p.Root.TrimEnd('\\')))}). Dá para recuperar de lá.", Theme.Text));
            // Explain clearly where Windows "Restaurar" places the file and where the original path is recorded.
            lines.Add(("Ao usar \"Restaurar\" na Lixeira do Windows, o arquivo volta para a pasta _QuotaDesk-lixeira-* no mesmo local; o caminho original fica registrado em limpeza-registro.jsonl.", Theme.TextDim));
        }
        foreach (var p in bin.Where(p => p.Warning is not null))
            lines.Add(($"Atenção em {p.Root.TrimEnd('\\')}: {p.Warning}.", Theme.Amber));
        foreach (var p in off)
            lines.Add(((p.Why == CleanupSender.RequestedReview ? "Revisão no disco selecionado. " : $"{p.Root.TrimEnd('\\')}{(p.Label.Length > 0 ? $" ({p.Label})" : "")} não tem Lixeira do Windows ({p.Why}). ") +
                $"{(p.Items == 1 ? "1 item" : $"{p.Items:N0} itens")} ({DiskCleanup.Size(p.Bytes)}) {(p.Items == 1 ? "será MOVIDO" : "serão MOVIDOS")} para {p.ReviewFolder}, mantendo as pastas, com uma linha em LEIA-ME.txt. " +
                "O espaço só volta quando você apagar de lá.", Theme.Amber));
        foreach (var p in gone)
            lines.Add(($"{(p.Items == 1 ? "1 item está" : $"{p.Items:N0} itens estão")} num disco desconectado: ficam onde estão.", Theme.Amber));
        lines.Add(("Antes de cada arquivo eu confiro de novo: se mudou, está em uso ou saiu da pasta autorizada, ele fica. Nada é apagado de vez.", Theme.TextDim));
        var ok = bin.Count > 0 ? "Enviar para a Lixeira" : "Mover para revisão";
        if (bin.Count > 0 && off.Count > 0) ok = "Enviar";
        return new CleanupConfirm(title, lines, ok, scale);
    }
}
