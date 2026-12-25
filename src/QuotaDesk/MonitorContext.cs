using System.Drawing;
using System.Net.Http;
using System.Windows.Forms;

namespace AIUsageMonitor;

internal sealed partial class MonitorContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private PublicRelease? _availableRelease;
    private readonly System.Windows.Forms.Timer _releaseTimer = new() { Interval = 30000 };
    private readonly MonitorForm _form;
    private readonly DockForm _dock = new();
    private readonly List<IAgentSource> _sources;
    private readonly ClaudeIntegration _claude;
    private readonly CreativeCreditsAgent _credits;
    private readonly System.Windows.Forms.Timer _clockTimer;
    private readonly ToolStripMenuItem _pinItem;
    private readonly ToolStripMenuItem _notifyItem;
    private readonly RenewalWatcher _renewals = new();
    private readonly PlanWatcher _plans = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly SkyService _sky;
    private readonly ToolStripMenuItem _weatherItem;
    private readonly ToolStripMenuItem _cityItem;
    private Icon? _trayIcon;
    private string _trayKey = "";
    private bool _exiting;
    private readonly RegisteredWaitHandle? _showWait, _centralWait;
    public const string ShowSignalName = @"Local\AIUsageMonitor.ShowPanel";
    public const string CentralSignalName = @"Local\AIUsageMonitor.ShowCentral";

    // The thread and context that own the windows, for work arriving before the panel has a handle.
    private readonly int _uiThread = Environment.CurrentManagedThreadId;
    private readonly SynchronizationContext? _uiContext;

    public MonitorContext(EventWaitHandle? showSignal = null, bool openNow = false, EventWaitHandle? centralSignal = null, bool centralNow = false)
    {
        PcPaint.ConfigureShortcuts(_settings.PcShortcuts, RemotePc.Enabled);
        // Establish the available computers before drawing any cards.
        CardCatalog.SetMac(MacConfig.Present(_settings));
        CardCatalog.Load(_settings.CardOrder, _settings.HiddenCards, _settings.CardTitles);
        CardCatalog.Persist = () => PersistCards(_settings);
        // Posted: the warning never opens inside the click or the drag that caused it.
        CardCatalog.Warn = text => _uiContext?.Post(_ => MessageBox.Show(Form.ActiveForm, text, "QuotaDesk"), null);
        // Changed on the panel, in the Central or here: an open settings window follows.
        CardCatalog.Changed += () => _settingsForm?.RefreshAppearanceCards();
        Theme.Configure(_settings);
        _form = new MonitorForm { PanelColumns = _settings.PanelColumns };
        // Creating the first control installs the WinForms context on this thread.
        _uiContext = SynchronizationContext.Current;
        _form.FormClosing += (_, e) =>
        {
            // Closing the panel only hides it; but when Windows asks the app to end (logoff, restart, updates)
            // we must actually exit, or Windows treats QuotaDesk as hung and kills it.
            if (_exiting) return;
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; _form.Hide(); }
            else _exiting = true; // let it close; cleanup runs in FormClosed
        };
        _form.MayCloseForUpdate = () => MayCloseNow(CleanupWorking || _exitWait, _todo);
        // Accepting the request marks the app as leaving; cancelled, the panel's X must hide it again, not close it.
        _form.CloseCancelled = () => { if (!_cleanedUp) _exiting = false; };
        _form.FormClosed += (_, _) => Cleanup();
        _form.VisibleChanged += (_, _) => ApplyForeground();
        _form.RefreshRequested += () => _ = RefreshFromPanelAsync();
        _form.SettingsRequested += OpenSettings;
        _form.HistoryRequested += () => OpenHistory();
        Theme.UseBundledFont = _settings.BundledFont;
        _form.CloseOnClickOutside = _settings.CloseOnClickOutside;
        _form.CardsOnly = _settings.CardsOnly;
        _form.Modern = _settings.PanelStyle == "modern";
        // Playback starts only after an explicit request in this session.
        PanelSound.Configure(_settings.PanelSound, _settings.PanelVolume, _settings.PanelEffects, _settings.MusicSet, false, _settings.EffectsVolume, _settings.MusicRepeat);
        PanelSound.Rooms = !_settings.CardsOnly && _settings.PanelStyle != "modern";
        Cast.Changed += () => { _settings.CastId = Cast.Current; _settings.AltCast = Cast.Chosen; _settings.Save(); };
        // Only real preferences are saved: the Central's wait and the track changes no longer write settings.json.
        PanelSound.Persist += () =>
        {
            (_settings.PanelSound, _settings.PanelVolume, _settings.PanelEffects) = (PanelSound.Enabled, PanelSound.Volume, PanelSound.Effects);
            _settings.MusicSet = PanelSound.Set == "all" ? null : PanelSound.Set;
            (_settings.PanelMusic, _settings.EffectsVolume, _settings.MusicRepeat) = (PanelSound.Music, PanelSound.EffectsVolume, PanelSound.Repeat);
            _settings.Save();
        };
        _sky = new SkyService(_settings);
        _sky.Changed += () => ScheduleUpdate();
        _form.SkyProvider = _sky.Current;
        _ = _form.Handle; // create the handle so background events can marshal to the UI thread

        // Register tools here. Each one supplies an AgentStatus; the UI and the office scene adapt to the count.
        _claude = new ClaudeIntegration();
        _credits = new CreativeCreditsAgent();
        _sources = [new CodexAgent(), _claude, new AntigravityAgent(), _credits];
        _form.CreditsSettingsRequested += OpenCredits;
        _claude.ProviderDiagnostics = () => _sources.Select(s => s.GetStatus(DateTimeOffset.Now)).Select(a => new
        {
            a.Id, state = a.State.ToString(), a.Quota.UpdatedAt, a.Quota.Stale, a.Quota.Error,
            windowCount = a.Quota.Windows.Count,
            windows = a.Quota.Windows.Select(w => new { w.Label, w.UsedPercent, w.ResetsAt })
        }).ToArray();
        _claude.BridgePayload = BuildBridgePayload;
        _claude.BridgeAction = HandleBridgeAction;
        foreach (var source in _sources) source.Changed += ScheduleUpdate;

        // The app's menu style, with the check column for the switches; colours follow the style on opening.
        var menu = AppMenu.Create(_form.DeviceDpi / 96f);
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = true;
        menu.Opening += (_, _) => { menu.BackColor = AppMenu.Colors.Back; menu.ForeColor = AppMenu.Colors.Text; };
        menu.Items.Add("Abrir painel", null, (_, _) => Open());
        menu.Items.Add("Central · T3 Code e sites", null, (_, _) => OpenCentral());
        menu.Items.Add("Rotina · tarefas e lembretes", null, (_, _) => OpenTodo());
        menu.Items.Add("Configurações…", null, (_, _) => OpenSettings());
        menu.Items.Add("Créditos criativos · conectar e configurar", null, (_, _) => OpenCredits());
        _pinItem = new ToolStripMenuItem("Sempre visível", null, (_, _) =>
        {
            _form.TopMost = !_form.TopMost;
            _pinItem!.Checked = _form.TopMost;
            _form.Invalidate();
        });
        menu.Items.Add(_pinItem);
        _notifyItem = new ToolStripMenuItem("Avisar quando a cota renovar", null, (_, _) =>
        {
            _settings.NotifyRenewals = !_settings.NotifyRenewals;
            _settings.Save();
            _notifyItem!.Checked = _settings.NotifyRenewals;
        }) { Checked = _settings.NotifyRenewals };
        menu.Items.Add(_notifyItem);
        var dockItem = new ToolStripMenuItem("Mostrar o dock", null, (_, _) => ChangeDock(!_settings.SideDock, _settings.Dock))
            { Checked = _settings.SideDock };
        menu.Items.Add(dockItem);
        _weatherItem = new ToolStripMenuItem("Clima real na janela (Open-Meteo)", null, (_, _) =>
        {
            if (_settings.Latitude is null) { _ = ChooseCityAsync(); return; }
            _settings.WeatherEnabled = !_settings.WeatherEnabled;
            _settings.Save();
            _sky!.SettingsChanged();
        });
        _cityItem = new ToolStripMenuItem("", null, async (_, _) => await ChooseCityAsync());
        menu.Items.Add(_weatherItem);
        menu.Items.Add(_cityItem);
        menu.Items.Add(new ToolStripSeparator());
        var startupItem = new ToolStripMenuItem("Iniciar com o Windows", null, (sender, _) =>
        {
            var item = (ToolStripMenuItem)sender!;
            Startup.Set(!Startup.IsEnabled);
            item.Checked = Startup.IsEnabled;
        });
        menu.Items.Add(startupItem);
        menu.Items.Add("Histórico e custos", null, (_, _) => OpenHistory());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => Exit());
        menu.Opening += (_, _) => startupItem.Checked = Startup.IsEnabled;
        menu.Opening += (_, _) =>
        {
            _pinItem.Checked = _form.TopMost;
            _notifyItem.Checked = _settings.NotifyRenewals;
            dockItem.Checked = _settings.SideDock;
            _weatherItem.Checked = _settings.WeatherEnabled;
            _cityItem.Text = $"Cidade do clima: {_settings.City ?? "definir…"}";
            // The weather is the rooms' window: without rooms (Moderno, only the cards) it has nothing to show.
            _weatherItem.Visible = _cityItem.Visible = PanelSound.Rooms;
        };

        foreach (var trayItem in menu.Items.OfType<ToolStripMenuItem>()) trayItem.Padding = new Padding(2, 6, 10, 6);
        _icon = new NotifyIcon { Text = "QuotaDesk", ContextMenuStrip = menu, Visible = true };
        if (PublicRelease.Installed)
        {
            var item = new ToolStripMenuItem("Verificar atualização do QuotaDesk…", null, async (_, _) => await PublicRelease.Check());
            menu.Items.Insert(menu.Items.Count - 2, item);
            _releaseTimer.Tick += async (_, _) =>
            {
                _releaseTimer.Interval = 12 * 60 * 60 * 1000;
                if (!_settings.CheckPublicReleases || _exiting) return;
                await PublicRelease.Check(update =>
                {
                    if (_exiting || !_settings.CheckPublicReleases || _availableRelease?.Tag == update.Tag) return;
                    _availableRelease = update;
                    item.Text = $"Atualizar QuotaDesk para {update.Tag}…";
                    ToolToast.Notice(_icon, NoticeKind.PublicRelease, "Nova versão do QuotaDesk",
                        $"{update.Tag} disponível. Clique para revisar e atualizar.", ToolTipIcon.Info);
                });
            };
        }
        // while the Central exists (on screen, minimized, behind other windows or in the tray), the icon brings
        // the Central forward; the panel never opens on top of it. Without the Central, the icon opens the panel.
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            OpenFromShortcut();
        };
        _icon.BalloonTipClicked += (_, _) => OpenNotice(ToolToast.Shown);
        NoticePopup.Clicked = OpenNotice;
#if WITH_CENTRAL
        ApplyHabblaudNotices();
        _t3WaitsTimer = new System.Threading.Timer(_ => T3Waits.Tick(), null, 4000, 2000);
        StartApprovals();
#endif

        // Countdown texts and state timeouts go through the single generation-scoped collector off the UI thread.
        _clockTimer = new System.Windows.Forms.Timer { Interval = 5_000 };
        _clockTimer.Tick += (_, _) => RequestCollect(delayMs: 0, watchdog: true);
        _clockTimer.Start();
        _dock.OpenRequested += () => { if (CentralOpen) { OpenCentral(); return; } UpdateDisplay(); UpdatePc(); _form.ShowCentered(); RefreshStaleSources(TimeSpan.FromSeconds(45)); };
        ModelChoice.Selected = _settings.AntigravityModel;
        CreditChoice.LoadShown(_settings.CreativeServices);
        CreditChoice.LoadCentral(_settings.CentralServices);
        CreditChoice.Selected = CreditChoice.Options.Contains(_settings.CreativeProvider) ? _settings.CreativeProvider! : CreditChoice.Options[0];
        CreditChoice.Persist = PersistCreditChoice;
        CreditChoice.Changed += CreditSelectionChanged;
        CreditChoice.ShownChanged += CreditServicesChanged;
        ModelChoice.Changed += () =>
        {
            // The Antigravity reader picks the active group on a worker thread (and inside its lock): the panel and
            // the tray are only touched on the window's thread.
            void Apply()
            {
                if (_exiting || _form.IsDisposed) return;
                _settings.AntigravityModel = ModelChoice.Selected;
                _settings.Save();
                UpdateDisplay();
            }
            if (_form.IsHandleCreated)
            {
                if (!_form.InvokeRequired) { Apply(); return; }
                try { _form.BeginInvoke(Apply); }
                catch (InvalidOperationException) { }
                return;
            }
            // No window handle yet: the UI thread's own context, never Apply on the worker thread.
            if (Environment.CurrentManagedThreadId == _uiThread) Apply();
            else if (_uiContext is { } ui) ui.Post(_ => Apply(), null);
            else
            {
                // No UI context either: deferred until the window has its handle, then run on its thread.
                // Apply reads the choice at that moment, so a later pick is not overwritten by this one.
                EventHandler? once = null;
                once = (_, _) => { _form.HandleCreated -= once; try { _form.BeginInvoke(Apply); } catch (InvalidOperationException) { } };
                _form.HandleCreated += once;
                if (_form.IsHandleCreated) once(_form, EventArgs.Empty);
            }
        };
        _dock.Configure(_settings.Dock);
        _dock.PreferencesRequested += options => ChangeDock(_settings.SideDock, options);
        _dock.HideRequested += () => ChangeDock(false, _settings.Dock);
        if (_settings.SideDock) _dock.Show();
        _form.PcDetailsRequested += OpenPcDetails;
        _form.PcActionRequested += RunPcAction;
        _form.SweepRequested += OpenCleanupTool;
        _form.TodoToggleRequested += ToggleTodo;
        _form.TodoOpenRequested += OpenTodo;
        _form.CentralRequested += () => OpenCentral();
        FocusTimer.Finished += FocusFinished;
        FocusTimer.Changed += () => { if (!_exiting && !_form.IsDisposed && _form.Visible) _form.InvalidateTodoCard(); };
        _dock.TodoOpenRequested += OpenTodo;
        ApplyTodo();
        if (_settings.PanelFree && _settings is { PanelWidth: > 200, PanelHeight: > 200 })
        {
            var saved = new Rectangle(_settings.PanelX, _settings.PanelY, _settings.PanelWidth, _settings.PanelHeight);
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(Rectangle.Inflate(saved, -40, -40)))) _form.RestoreFreeBounds(saved);
        }
        _form.FreeBoundsChanged += SavePanelBounds;
        _form.EmptyTrashRequested += OpenCleanup;

        _dock.PcDetailsRequested += OpenPcDetails;
        _dock.WatchingChanged += () => { ApplyPcForeground(); ApplyForeground(); };
        _form.VisibleChanged += (_, _) => ApplyPcForeground();
        ApplyPcMonitor();
        _form.MacActionRequested += id =>
        {
            MacUi.Handle(id, CardActionOwner, () => _mac?.Poke());
            if (id == "login") _form.Invalidate();
        };
        StartMac();
        StartExtras();
        if (PublicRelease.Installed) _releaseTimer.Start();
        UpdateDisplay();
        _ = RefreshAllAsync(true);
        if (showSignal is not null)
            _showWait = ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) =>
            {
                try { if (!_exiting) _form.BeginInvoke(OpenFromShortcut); } catch (InvalidOperationException) { }
            }, null, Timeout.Infinite, false);
        if (openNow) _form.BeginInvoke(OpenFromShortcut);
        if (_settings.IsNew) _form.BeginInvoke(OpenWelcome);
        if (centralSignal is not null)
            _centralWait = ThreadPool.RegisterWaitForSingleObject(centralSignal, (_, _) =>
            {
                try { if (!_exiting) _form.BeginInvoke(() => OpenCentral()); } catch (InvalidOperationException) { }
            }, null, Timeout.Infinite, false);
        if (centralNow) _form.BeginInvoke(() => OpenCentral());
    }

    private bool AnyQuotaUiVisible =>
        _form.Visible || _dock.Watching
#if WITH_CENTRAL
        || _central is { IsDisposed: false, Visible: true, WindowState: not FormWindowState.Minimized }
#endif
        ;

    private DateTimeOffset _lastWatchdog = DateTimeOffset.MinValue;
    private ActivityState[]? _lastStates;

    private void ApplyForeground()
    {
        var visible = AnyQuotaUiVisible;
        ApplyMacForeground();
        foreach (var source in _sources) source.SetForeground(visible);
        if (visible) RefreshStaleSources(TimeSpan.FromSeconds(45));
    }

    /// <summary>
    /// Lightweight background check: refreshes any tool that is stale, had an error, crossed a reset window or just
    /// finished working, without spawning processes when everything is fresh and idle.
    /// </summary>
    private void WatchdogRefresh(IReadOnlyList<AgentStatus>? read = null)
    {
        if (_exiting) return;
        var now = DateTimeOffset.Now;
        var statuses = (read is { } r && r.Count == _sources.Count ? _sources.Zip(r) : _sources.Select(s => (s, s.GetStatus(now))))
            .Select(x => (Source: x.Item1, Status: x.Item2)).ToArray();
        var curStates = statuses.Select(x => x.Status.State).ToArray();
        var prevStates = _lastStates;
        _lastStates = curStates;

        // Immediate refresh when any tool transitions out of Working (a task just completed).
        if (prevStates is not null && prevStates.Length == curStates.Length)
        {
            for (var i = 0; i < statuses.Length; i++)
            {
                if (prevStates[i] == ActivityState.Working && curStates[i] != ActivityState.Working)
                {
                    var finished = statuses[i].Source;
                    _ = Task.Run(() => finished.RefreshQuotaAsync(false));   // its first steps read disk or start a process: not on the window's thread
                }
            }
        }

        if (now - _lastWatchdog < TimeSpan.FromSeconds(30)) return;
        _lastWatchdog = now;
        var maxAge = AnyQuotaUiVisible ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(3);
        foreach (var (source, status) in statuses)
        {
            var q = status.Quota;
            var expiredWindow = q.Windows.Any(w => w.Waiting || w.ResetsAt is { } r && r <= now);
            var needsRefresh = expiredWindow
                || status.State == ActivityState.Working
                || q.Stale
                || q.Error is not null
                || q.UpdatedAt is null
                || now - q.UpdatedAt.Value >= maxAge;
            if (needsRefresh) _ = Task.Run(() => source.RefreshQuotaAsync(false));
        }
    }

    private int _staleCheck;
    private bool _lastCentralQuotaVisible;

    /// <summary>
    /// Off the window's thread, one at a time: awaits all triggered refreshes before releasing the gate,
    /// and uses the collector's cached snapshot first to avoid redundant directory walks on UI visibility changes.
    /// </summary>
    private void RefreshStaleSources(TimeSpan maxAge)
    {
        if (_exiting || Interlocked.Exchange(ref _staleCheck, 1) == 1) return;
        var sources = _sources.ToArray();
        var cachedRaw = _lastValidRaw;
        _ = Task.Run(async () =>
        {
            try
            {
                var now = DateTimeOffset.Now;
                var cached = cachedRaw.Count == sources.Length ? cachedRaw : null;
                var refreshes = new List<Task>();
                for (var i = 0; i < sources.Length; i++)
                {
                    if (_exiting) return;
                    var source = sources[i];
                    var q = cached is not null ? cached[i].Quota : source.GetStatus(now).Quota;
                    if (q.Stale || q.Error is not null || q.UpdatedAt is null || now - q.UpdatedAt.Value >= maxAge || q.Windows.Any(w => w.Waiting || w.ResetsAt is { } r && r <= now))
                        refreshes.Add(source.RefreshQuotaAsync(false));
                }
                if (refreshes.Count > 0) await Task.WhenAll(refreshes).ConfigureAwait(false);
            }
            catch (Exception ex) { ErrorLog.Write("refresh", ex); }
            finally { Volatile.Write(ref _staleCheck, 0); }
        });
    }

    // ---------------------------------------------------------------- the computer (CPU, GPU, memory, drives, renders)

    private PcMonitor? _pc;
    private PcDetailsForm? _pcDetails;
    private PcLimits PcLimitsNow => new(_settings.PcGpuTempLimit, _settings.PcCpuTempLimit, _settings.PcRamLimit, _settings.PcDiskFreeGb);

    /// <summary>Starts or stops the reading according to Settings → PC; off means no counters, no timer, no card.</summary>
    private void ApplyPcMonitor()
    {
        ApplyPcName();
        PcPaint.ConfigureShortcuts(_settings.PcShortcuts, RemotePc.Enabled);
        if (_settings.PcMonitor && _pc is null)
        {
            _pc = new PcMonitor(_settings);
            _pc.Changed += () =>
            {
                if (_exiting) return;
                try { _form.BeginInvoke(UpdatePc); } catch (InvalidOperationException) { }
            };
            _pc.Notice += (title, text, warning) =>
            {
                if (_exiting) return;
                try { _form.BeginInvoke(() => { var kind = title.Contains("falhou") ? NoticeKind.RenderFailed : title.Contains("concluída") ? NoticeKind.RenderDone : NoticeKind.PcAlert;
                    NoticeSound.Play(kind == NoticeKind.RenderFailed ? NoticeSound.Kind.RenderFailed : kind == NoticeKind.RenderDone ? NoticeSound.Kind.RenderDone : NoticeSound.Kind.PcAlert);
                    ToolToast.Notice(_icon, kind, "QuotaDesk · " + title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info); ToPhone(title, text); }); }
                catch (InvalidOperationException) { }
            };
            ApplyPcForeground();
        }
        else if (!_settings.PcMonitor && _pc is not null)
        {
            _pc.Dispose();
            _pc = null;
            if (_pcDetails is { IsDisposed: false }) _pcDetails.Close();
        }
        UpdatePc();
    }

    /// <summary>2-second readings only while some QuotaDesk window is showing them.</summary>
    private void ApplyPcForeground()
    {
        if (_pc is null) return;
        _pc.Foreground = _form.Visible || _dock.Watching || _pcDetails is { IsDisposed: false, Visible: true, WindowState: not FormWindowState.Minimized };
    }

    private void UpdatePc()
    {
        if (_exiting || _form.IsDisposed) return;
        var enabled = _pc is not null;
        var current = _pc?.Current;
        // The history is only drawn in open windows; in the tray nothing copies it.
        var watched = _form.Visible || _dock.Watching || _pcDetails is { IsDisposed: false, Visible: true };
        IReadOnlyList<PcSample> history = watched ? _pc?.History() ?? [] : [];
        var limits = PcLimitsNow;
        _form.ShowPc(enabled, current, history, limits);
        QuotaBoard.PublishPc(current);
        _dock.ShowPc(enabled, current, history, limits);
        if (_pcDetails is { IsDisposed: false, Visible: true }) _pcDetails.ShowData(current, history, limits);
    }

    // the Mac's card, beside the computer's. Read over ssh in the background; nothing waits on it.
    private MacMonitor? _mac;

    private void ApplyMacMonitor()
    {
        if (MacConfig.Present(_settings))
        {
            CardCatalog.SetMac(true);
            StartMac();
        }
        else
        {
            var previous = _mac;
            _mac = null;
            previous?.Dispose();
            _form.ShowMac(false, MacState.Unknown);
        }
        UpdateDisplay();
    }

    private void StartMac()
    {
        if (!CardCatalog.MacOn || _mac is not null) return;
        _mac = new MacMonitor
        {
            LimitsProvider = () => PcLimitsNow,
            NotifyAlertsProvider = () => _settings.NotifyPcAlerts
        };
        _mac.Notice += (title, text, warn) =>
        {
            if (_exiting) return;
            try
            {
                _form.BeginInvoke(() =>
                {
                    if (!_settings.NotifyPcAlerts) return;
                    NoticeSound.Play(NoticeSound.Kind.PcAlert);
                    ToolToast.Notice(_icon, NoticeKind.PcAlert, "QuotaDesk · " + title, text, warn ? ToolTipIcon.Warning : ToolTipIcon.Info);
                    ToPhone(title, text);
                });
            }
            catch (InvalidOperationException) { }
        };
        _mac.Changed += () =>
        {
            if (_exiting) return;
            try { _form.BeginInvoke(UpdateMac); } catch (InvalidOperationException) { }
        };
        ApplyMacForeground();
        UpdateMac();
    }

    private void ApplyMacForeground()
    {
        if (_mac is null) return;
        _mac.Foreground = AnyQuotaUiVisible;
    }

    private void UpdateMac()
    {
        if (_exiting || _form.IsDisposed || _mac is null) return;
        MacActions.ForgetLogin();   // Settings → Geral may have switched "Iniciar com o Windows" meanwhile
        _form.ShowMac(true, _mac.Current);
    }

    /// <summary>Remembers where the user left the panel (normal state only; a maximized panel keeps its last free size).</summary>
    private void SavePanelBounds()
    {
        if (_exiting) return;
        if (!_form.FreeSize) { if (_settings.PanelFree) { _settings.PanelFree = false; _settings.Save(); } return; }
        if (_form.WindowState != FormWindowState.Normal) return;
        var b = _form.Bounds;
        if (_settings.PanelFree && (_settings.PanelX, _settings.PanelY, _settings.PanelWidth, _settings.PanelHeight) == (b.X, b.Y, b.Width, b.Height)) return;
        (_settings.PanelFree, _settings.PanelX, _settings.PanelY, _settings.PanelWidth, _settings.PanelHeight) = (true, b.X, b.Y, b.Width, b.Height);
        _settings.Save();
    }

    // ---------------------------------------------------------------- the routine (tasks, reminders, goals)

    private TodoStore? _todo;
    private TodoForm? _todoForm;
    private long _lastCheck;

    /// <summary>Starts or stops the routine according to Settings → Geral.</summary>
    private void ApplyTodo()
    {
        TodoDay.TurnHour = _settings.TodoDayTurnHour;
        if (_settings.TodoEnabled && _todo is null)
        {
            _todo = new TodoStore();
            _todo.Changed += () =>
            {
                if (_exiting) return;
                try { _form.BeginInvoke(UpdateTodo); } catch (InvalidOperationException) { }
            };
        }
        else if (!_settings.TodoEnabled && _todo is not null)
        {
            if (_todoForm is { IsDisposed: false }) _todoForm.Close();
            _todo.Dispose();
            _todo = null;
        }
        UpdateTodo();
    }

    private DateOnly _todoDay;

    private void UpdateTodo()
    {
        if (_exiting || _form.IsDisposed) return;
        // Once per routine day the history older than 120 days is trimmed (the app may stay open for weeks).
        if (_todo is not null && TodoDay.Today != _todoDay) { _todoDay = TodoDay.Today; _todo.Prune(_todoDay); }
        var view = _todo is null ? TodoView.Empty : TodoView.From(_todo, DateTime.Now, _lastCheck);
        _form.ShowTodo(_todo is not null, view);
        PublishTodo(_todo);
        _dock.ShowTodo(_todo is not null, view);
    }

    /// <summary>A task row on the card: check it there and then.</summary>
    private void ToggleTodo(string id)
    {
        if (_todo is null) return;
        var today = TodoDay.Today;
        var item = _todo.All.FirstOrDefault(i => i.Id == id);
        if (item is null) return;
        var wasDone = item.IsDone(today);
        _todo.Toggle(id, today, !wasDone);
        if (!wasDone) { _lastCheck = Environment.TickCount64; TodoEvents.Emit("done", item, _settings.TodoWebhook); }
        UpdateTodo();
    }

    /// <summary>Every tick of the clock: reminders whose time has come ring once — balloon, chime and the outside event.</summary>
    private void RingReminders()
    {
        if (_todo is null || _exiting) return;
        var due = _todo.TakeDueReminders(DateTime.Now);
        if (due.Count == 0) return;
        OrgVoxelOffice.NoteReminder();
        if (_settings.TodoSound) Chime.Play();
        foreach (var item in due) TodoEvents.Emit("reminder", item, _settings.TodoWebhook);
        var title = due.Count == 1 ? $"Lembrete · {due[0].Time}" : $"{due.Count} lembretes";
        ToolToast.Notice(_icon, NoticeKind.Reminder, "QuotaDesk · " + title, string.Join("\n", due.Select(i => i.Text)), ToolTipIcon.Info, 15_000);
        ToPhone(title, string.Join("\n", due.Select(i => i.Text)), reminder: true);
    }

    /// <summary>The focus timer ran out: the chime, a balloon, the character's alarm clock; focus minutes go to the day's total.</summary>
    private void FocusFinished(FocusTimer.Phase phase, int minutes)
    {
        if (_exiting) return;
        if (phase == FocusTimer.Phase.Focus) _todo?.AddFocus(TodoDay.Today, minutes);
        OrgVoxelOffice.NoteReminder();
        if (_settings.TodoSound) Chime.Play();
        var (title, text) = phase == FocusTimer.Phase.Focus
            ? ("Foco concluído", FocusTimer.Current == FocusTimer.Phase.Break ? $"{minutes} min de foco. Agora {FocusTimer.BreakMinutes} min de descanso." : $"{minutes} min de foco. Hora de uma pausa.")
            : ("Descanso terminou", "Pronto para a próxima sessão de foco? Abra a Rotina, aba Foco.");
        ToolToast.Notice(_icon, NoticeKind.Reminder, "QuotaDesk · " + title, text, ToolTipIcon.Info);
    }

    /// <summary>
    /// Every window of the app that exists once is opened and reopened through here: shown, restored when
    /// minimized and really put in front. None of them is forced above other windows; the one clicked comes forward.
    /// </summary>
    internal static void BringWindowToFront(Form form)
    {
        if (form.IsDisposed) return;
        if (!form.Visible) form.Show();
        if (form.IsDisposed) return;
        // SW_RESTORE brings a minimized window back to what it was (full screen stays full screen).
        if (form.WindowState == FormWindowState.Minimized) ShowWindow(form.Handle, 9);
        form.BringToFront();
        form.Activate();
        MonitorForm.BringToForeground(form);
    }

    private void OpenTodo()
    {
        if (_todo is null) return;
        if (_todoForm is not { IsDisposed: false })
        {
            _todoForm = new TodoForm(_todo);
            _todoForm.Checked += () => { _lastCheck = Environment.TickCount64; UpdateTodo(); };
            _todoForm.FormClosed += (_, _) => _todoForm = null;
        }
        BringWindowToFront(_todoForm);
    }

#if WITH_CENTRAL
    private CentralForm? _central;
    private bool CentralInTray => _central is { IsDisposed: false, Visible: false };
    private bool CentralOpen => _central is { IsDisposed: false };

    private CentralSettings? _centralSettings;
    private CentralSettings CentralPreferences => _centralSettings ??= CentralSettings.Load();

    /// <summary>The Central: one window, kept while open and released (browser and agents) when closed.</summary>
    private void OpenCentral(string? tab = null) => _ = OpenCentralAsync(tab);

    private async Task OpenCentralAsync(string? tab = null)
    {
        if (_exiting || _form.IsDisposed) return;
        if (_central is not { IsDisposed: false })
        {
            _central = new CentralForm(CentralPreferences, scene: new PanelScene(_form.SceneStripSizeOf, card => _form.FooterCard = card, (zoom, tick) => _form.SceneStrip(zoom, tick), () => _form.SceneInterval,
                _form.FooterClick, _form.FooterWheel, _form.FooterHot) { Info = _form.FooterInfo, Revision = () => _form.SceneRevision, IsAnimated = () => _form.IsSceneAnimated, Items = () => _form.CardCount, Rooms = () => _form.FooterHasRooms, CardAt = _form.FooterCardAt, CardBounds = _form.FooterCardBounds });
            _central.FormClosed += (_, e) =>
            {
                _central = null;
                _lastCentralQuotaVisible = false;
                _settingsForm?.RefreshCentralTabs();
                // The X of the Central goes back to the panel: closing it must not leave nothing on screen.
                // Not when Windows is shutting down or signing out.
                if (!_exiting && e.CloseReason == CloseReason.UserClosing && !_form.IsDisposed) try { _form.BeginInvoke(Open); } catch (InvalidOperationException) { }
                try { ReleaseAfterCentral(); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            };
            // "To the tray": the Central and the panel leave the screen; the tray icon brings the Central back.
            _central.TrayRequested += () => { _central?.Hide(); if (_form.Visible) _form.Hide(); };
            void CentralVisibilityChanged()
            {
                var shown = _central is { IsDisposed: false, Visible: true, WindowState: not FormWindowState.Minimized };
                if (shown == _lastCentralQuotaVisible) return;
                _lastCentralQuotaVisible = shown;
                ApplyForeground();
            }
            _central.VisibleChanged += (_, _) => CentralVisibilityChanged();
            _central.SizeChanged += (_, _) => CentralVisibilityChanged();   // minimized or restored only, never on drag pixels
            // The Central's gear: the characters on or off (same setting as Settings → Aparência) and the way to the rest.
            _central.CardsOnlyGet = () => _settings.CardsOnly || _settings.PanelStyle == "modern";
            _central.PcCardName = () => PcText.MachineName(_settings.PcName);
            _central.CardsPositionChanged = () => _settingsForm?.RefreshAppearanceCards();
            _central.CardsOnlySet = on => { _settings.CardsOnly = on; _settings.Save(); _form.CardsOnly = on; StyleChanged(); };
            _central.OpenAppSettings = OpenSettings;
            _central.OpenPanel = Open;
            _central.HabblaudNoticesSwitch = HabblaudSwitched;
            _central.ApprovalAnswered = (a, allow) => _ = AnswerApprovalAsync(a, allow);
            _central.ApprovalOpened = () => OpenCentral(_central?.ApprovalShownOnMac == true ? CentralForm.T3MacId : CentralForm.T3Id);
            // What the panel does, also from the Central, without closing it.
            _central.RefreshQuotas = () => _ = RefreshFromPanelAsync();
            _central.QuotasRefreshing = () => _panelRefreshing;
            _central.QuotasTip = () => _form.RefreshTip.Replace(" (F5)", "").Replace("clique ou F5", "clique");   // F5 reloads the page there
            _central.OpenRoutine = OpenTodo;
            _central.OpenCreditsWindow = OpenCredits;
            _central.OpenHistoryWindow = () => OpenHistory();
            _central.OpenCleanupWindow = OpenCleanupTool;
            _central.OpenTrashWindow = OpenCleanup;
            _central.OpenOptimizeWindow = OpenOptimizeWindow;
            // While the Central shows the rooms in its footer, the hidden panel keeps their art.
            _form.SceneBorrowed = () => _central is { IsDisposed: false, Visible: true, SceneShown: true } c && c.WindowState != FormWindowState.Minimized;
            _central.Show();
            _central?.QuotasChanged();   // a reading may be running already
        }
        if (_central is null || _central.IsDisposed) return;
        if (!_central.Visible) _central.Show();
        // Restored before the tab is chosen, so the page is sized for the real window.
        if (_central.WindowState == FormWindowState.Minimized) ShowWindow(_central.Handle, 9);
        if (tab == CentralForm.HabblaudId) _central.OpenHabblaud();
        else if (tab is not null) _central.Select(tab);
        BringWindowToFront(_central);
        ApplyForeground();
        // The Central takes the panel's place (its rooms and cards are along the Central's bottom): one window at a time.
        // Closing the Central leaves QuotaDesk in the tray; the icon opens the panel again.
        if (_form.Visible) _form.Hide();
    }
#else
    private static bool CentralInTray => false;
    private static bool CentralOpen => false;
    private static void OpenCentral(string? tab = null) { }
#endif

    private void ReleaseAfterCentral()
    {
        if (_exiting || _form.IsDisposed) return;
        _form.ReleaseSceneIfHidden();
        _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Optimized, blocking: false));
    }

    private void ApplyPcName()
    {
        var name = PcText.MachineName(_settings.PcName);
        _form.PcName = name;
        _dock.PcName = name;
        if (_pcDetails is { IsDisposed: false }) _pcDetails.PcName = name;
        _form.Invalidate();
    }

    private string CleanupFolderNow => string.IsNullOrWhiteSpace(_settings.CleanupFolder) ? DiskCleanup.DefaultFolder : _settings.CleanupFolder!;

    /// <summary>Broom button: Claude Code does the judging, in a terminal the user watches; QuotaDesk only opens it.</summary>
    private void StartSweep()
    {
        var folder = CleanupFolderNow;
        IWin32Window owner = _cleanupTool is { IsDisposed: false, Visible: true } ? _cleanupTool : _form;   // the panel is hidden while the Central is open
        if (DiskCleanup.FolderProblem(folder) is { } problem)
        {
            MessageBox.Show(owner, problem + "\n\nDefina a pasta de revisão em settings.json (CleanupFolder).", "QuotaDesk · varredura", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!DiskCleanup.HasClaudeCli)
        {
            // No "claude" command on this computer (the desktop app alone does not install it): hand the request
            // over through the clipboard instead of failing.
            var prompt = DiskCleanup.SweepPrompt(folder);
            if (prompt is not null) try { Clipboard.SetText(prompt); } catch (System.Runtime.InteropServices.ExternalException) { prompt = null; }
            MessageBox.Show(owner, prompt is null
                    ? "O comando \"claude\" não está instalado e não consegui copiar o pedido da varredura."
                    : "O comando \"claude\" (Claude Code no terminal) não está instalado neste computador.\n\n" +
                      $"Copiei o pedido da varredura. Abra uma conversa do Claude Code na pasta {Path.GetPathRoot(folder)} e cole (Ctrl+V).\n\n" +
                      "Para o botão abrir sozinho, instale o Claude Code no terminal: npm install -g @anthropic-ai/claude-code",
                "QuotaDesk · varredura", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // The request also goes to the clipboard: if Claude opens without starting (first run, a login screen in the
        // way), pasting it gets the sweep going.
        var request = DiskCleanup.SweepPrompt(folder);
        if (request is not null) try { Clipboard.SetText(request); } catch (System.Runtime.InteropServices.ExternalException) { request = null; }
        var drive = Path.GetPathRoot(folder);
        var answer = MessageBox.Show(owner,
            $"A varredura procura no disco {drive} o que não é mais usado (renders antigos, caches, cópias) para você liberar espaço.\n\n" +
            "Como funciona:\n" +
            "1. Abre uma janela de terminal com o Claude Code, que já começa sozinho. Pode levar alguns minutos e usa a cota do Claude.\n" +
            "2. Ele mostra uma lista do que achou, com tamanho e motivo, e pergunta se pode mover.\n" +
            "3. Você responde ali mesmo, escrevendo. Exemplos: \"pode mover tudo\" ou \"não mova o item 3\".\n" +
            $"4. O que você aprovar vai para {folder}. Nada é apagado: para apagar de vez, use depois a pasta de revisão.\n\n" +
            (request is null ? "" : "Se o Claude abrir parado, sem começar: clique na janela dele, cole com Ctrl+V e aperte Enter (o pedido já está copiado).\n\n") +
            "Abrir agora?",
            "QuotaDesk · varredura", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;
        if (DiskCleanup.StartSweep(folder) is { } error)
            MessageBox.Show(owner, error, "QuotaDesk · varredura", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Broom button: the cleanup window; asking Claude Code (the old sweep) is a small action inside it.</summary>
    private CleanupForm? _cleanupTool;
    private Form CardActionOwner =>
#if WITH_CENTRAL
        _central is { IsDisposed: false, Visible: true } ? _central :
#endif
        _form;
    private void RunPcAction(string action)
    {
        try
        {
            switch (action)
            {
                case "Desktop": PcActions.ShowDesktop(CardActionOwner); break;
                case "Telas": PcActions.ShowDisplays(); break;
                case "Limpar": OpenCleanupTool(false); break;
                case "Sistema":
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:about") { UseShellExecute = true })?.Dispose();
                    break;
                case "Processos":
                    PcProcessesForm.Open(_pc, CardActionOwner);
                    break;
                case RemotePc.Label:
                {
                    var problem = RemotePc.Open(CardActionOwner, (Control.ModifierKeys & Keys.Control) != 0);
                    if (problem is not null) MessageBox.Show(CardActionOwner, problem, "QuotaDesk · PC remoto", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
                }
                case "Otimizar":
                    OpenOptimizeWindow();
                    break;
            }
        }
        catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(_form, ex.Message, action); }
    }

    private void OpenOptimizeWindow()
    {
#if WITH_CENTRAL
        Func<int>? suspendTabs = () => _central is { IsDisposed: false } ? _central.SuspendBackgroundPages() : 0;
        Func<int>? countTabs = () => _central is { IsDisposed: false } ? _central.CountSuspendableBackgroundPages() : 0;
        IWin32Window owner = _central is { IsDisposed: false, Visible: true } ? _central : _form;
#else
        Func<int>? suspendTabs = null;
        Func<int>? countTabs = null;
        IWin32Window owner = _form;
#endif
        PcOptimizeForm.Open(_pc, suspendTabs, countTabs, () => OpenCleanupTool(false), () => PcProcessesForm.Open(_pc, owner), () => CleanupFolderNow, owner);
    }

    private void OpenCleanupTool() => OpenCleanupTool(false);
    private void OpenCleanupTool(bool reviewOnly)
    {
        if (_cleanupTool is { IsDisposed: false } existing && existing.ReviewOnly != reviewOnly)
        {
            BringWindowToFront(existing);
            MessageBox.Show(existing, "Feche a janela de limpeza atual antes de abrir a outra opção.", "Limpeza");
            return;
        }
        if (_cleanupTool is not { IsDisposed: false })
        {
            _cleanupTool = new CleanupForm(reviewOnly ? null : StartSweep, () => CleanupFolderNow, reviewOnly: reviewOnly);
            _cleanupTool.FormClosed += (_, _) => { _cleanupTool = null; UpdatePc(); };
        }
        BringWindowToFront(_cleanupTool);
    }

    /// <summary>Bin button: the dialog measures, lists and asks; it deletes nothing by itself.</summary>
    private void OpenCleanup()
    {
        using var dialog = new CleanupDialog(CleanupFolderNow);
#if WITH_CENTRAL
        Form? owner = _form.Visible ? _form : _central is { IsDisposed: false, Visible: true } ? _central : null;
#else
        Form? owner = _form.Visible ? _form : null;
#endif
        // Above other windows only when its owner already is (the pinned panel); never on its own.
        dialog.TopMost = owner?.TopMost == true;
        dialog.Shown += (_, _) => MonitorForm.BringToForeground(dialog);
        dialog.ShowDialog(owner);
        UpdatePc();
    }

    private void OpenPcDetails()
    {
        if (_pc is null) return;
        if (_pcDetails is { IsDisposed: false }) { BringWindowToFront(_pcDetails); ApplyPcForeground(); return; }
        _pcDetails = new PcDetailsForm { PcName = PcText.MachineName(_settings.PcName) };
        _pcDetails.FormClosed += (_, _) => { _pcDetails = null; ApplyPcForeground(); };
        // Minimized or restored: the faster readings follow what is on screen.
        _pcDetails.SizeChanged += (_, _) => ApplyPcForeground();
        BringWindowToFront(_pcDetails);
        ApplyPcForeground();
        UpdatePc();
    }

    private object BuildBridgePayload(DateTimeOffset now)
    {
        var agents = Collect(_sources);
        var sky = _sky.Current(now.LocalDateTime);
        static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        static object MapWindow(LimitWindow w) => new
        {
            label = w.Label,
            group = w.Group,
            kind = w.Kind switch
            {
                WindowKind.FiveHour => "five_hour",
                WindowKind.Weekly => "weekly",
                WindowKind.Monthly => "monthly",
                _ => "other"
            },
            usedPercent = w.UsedPercent,
            resetsAtMs = w.ResetsAt?.ToUnixTimeMilliseconds(),
            resetEstimated = w.ResetEstimated,
            resetHint = w.ResetHint,
            startsAtMs = w.StartsAt?.ToUnixTimeMilliseconds()
        };

        var providers = agents.Select(a =>
        {
            var look = Theme.Look(a.Id);
            var isAg = a.Id == "antigravity";
            var isCr = a.Id == "creative";
            var selectedGroup = isAg ? ModelChoice.Current(a)?.Group ?? ModelChoice.Selected : null;
            var allWins = a.Quota.Windows.Select(MapWindow).ToArray();
            var visibleWins = isAg && selectedGroup is { Length: > 0 }
                ? a.Quota.Windows.Where(w => (w.Group ?? w.Label) == selectedGroup).Select(MapWindow).ToArray()
                : allWins;
            var credits = a.Quota.Credits is { } c
                ? new
                {
                    available = c.Available,
                    allowance = c.Allowance,
                    used = c.Used,
                    usedEstimated = c.UsedEstimated,
                    availableLine = c.AvailableLine,
                    usedLine = c.UsedLine
                }
                : null;
            return (object)new
            {
                id = a.Id,
                name = a.Name,
                accent = Hex(look.Accent),
                state = a.State switch
                {
                    ActivityState.Working => "working",
                    ActivityState.Waiting => "waiting",
                    ActivityState.Idle => "idle",
                    _ => "unknown"
                },
                stateLabel = StateText.Label(a.State),
                stateEstimated = a.StateEstimated,
                stateDetail = a.StateDetail,
                stateSource = a.StateSource,
                phase = a.Phase,
                tool = a.Tool,
                activityAtMs = a.ActivityAt?.ToUnixTimeMilliseconds(),
                quota = new
                {
                    name = a.Quota.Name,
                    updatedAtMs = a.Quota.UpdatedAt?.ToUnixTimeMilliseconds(),
                    stale = a.Quota.Stale,
                    error = a.Quota.Error,
                    source = a.Quota.Source,
                    note = a.Quota.Note,
                    windows = visibleWins,
                    credits
                },
                allWindows = allWins,
                groups = isAg ? ModelChoice.Options.ToArray() : null,
                selectedGroup,
                selectedService = isCr ? CreditChoice.Selected : null
            };
        }).ToArray();

        return new
        {
            updatedAtMs = now.ToUnixTimeMilliseconds(),
            providers,
            claudeHooks = _claude.GetLiveHookSessions(now).Select(s => new
            {
                sessionId = s.Id,
                state = s.State,
                atMs = s.UpdatedAt,
                detail = s.Detail,
                phase = s.Phase,
                tool = s.Tool
            }).ToArray(),
            sky = new
            {
                city = sky.Place,
                weather = sky.Weather.ToString(),
                weatherLive = sky.WeatherLive,
                temperature = sky.Temperature,
                cloudCover = sky.CloudCover,
                night = sky.Night,
                sunT = sky.SunT,
                moonPhase = sky.MoonPhase
            }
        };
    }

    private bool HandleBridgeAction(System.Text.Json.JsonElement root)
    {
        var action = root.TryGetProperty("action", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.String ? a.GetString() : null;
        if (string.IsNullOrEmpty(action)) return false;
        switch (action)
        {
            case "stepAntigravityGroup":
            {
                var step = root.TryGetProperty("step", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.Number ? s.GetInt32() : 1;
                try { _form.BeginInvoke(() => ModelChoice.Step(step)); } catch (InvalidOperationException) { }
                return true;
            }
            case "selectCreativeProvider":
            {
                var prov = root.TryGetProperty("provider", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.String ? p.GetString() : null;
                if (prov is not null && CreditChoice.Options.Contains(prov))
                {
                    try
                    {
                        _form.BeginInvoke(() =>
                        {
                            CreditChoice.Selected = prov;
                            CreditSelectionChanged();
                        });
                    }
                    catch (InvalidOperationException) { }
                    return true;
                }
                return false;
            }
            case "openCreditsDialog":
            {
                try { _form.BeginInvoke(OpenCredits); } catch (InvalidOperationException) { }
                return true;
            }
            case "refreshQuota":
            {
                _ = RefreshAllAsync(true);
                return true;
            }
            default:
                return false;
        }
    }

    private SettingsForm? _settingsForm;

    private void ChangeDock(bool visible, DockPreferences options)
    {
        var (oldVisible, oldOptions) = (_settings.SideDock, _settings.Dock);
        if (visible == oldVisible && options == oldOptions) return;
        (_settings.SideDock, _settings.Dock) = (visible, options);
        if (_settings.Save())
        {
            _dock.Configure(options);
            if (!visible) _dock.Hide();
            else if (!_dock.Visible) { _dock.Show(); UpdateDisplay(); }
        }
        else (_settings.SideDock, _settings.Dock) = (oldVisible, oldOptions);
        _settingsForm?.RefreshDockOptions();
    }

    /// <summary>The cards' order and hidden ones, kept only if they can be written.</summary>
    internal static bool PersistCards(AppSettings settings)
    {
        var before = (settings.CardOrder, settings.HiddenCards, settings.CardTitles);
        (settings.CardOrder, settings.HiddenCards, settings.CardTitles) = (CardCatalog.OrderSetting, CardCatalog.HiddenSetting, CardCatalog.TitleSetting);
        if (settings.Save()) return true;
        (settings.CardOrder, settings.HiddenCards, settings.CardTitles) = before;
        return false;
    }

    /// <summary>
    /// The style or "only the cards" changed: the characters' effects follow the rooms, and the open
    /// settings window shows the options of the new style at once.
    /// </summary>
    private void StyleChanged()
    {
        PanelSound.Rooms = !_settings.CardsOnly && _settings.PanelStyle != "modern";
        _settingsForm?.PanelStyleChanged();
    }

    /// <summary>Gear button / tray item: one settings window at a time.</summary>
    private void OpenSettings()
    {
        if (_settingsForm is { IsDisposed: false }) { BringWindowToFront(_settingsForm); return; }
        _settingsForm = new SettingsForm(new SettingsHost
        {
            Settings = _settings,
#if WITH_CENTRAL
            Central = CentralPreferences,
#endif
            GetTopMost = () => _form.TopMost,
            SetTopMost = on => { _form.TopMost = on; _form.Invalidate(); },
            SetCloseOnClickOutside = on => _form.CloseOnClickOutside = on,
            SetModern = ApplyModern,
#if WITH_CENTRAL
            SetCardsPosition = position =>
            {
                if (_central is { IsDisposed: false }) _central.SetCardsPosition(position);
                else if (!CentralPreferences.TrySetCardsPosition(position)) CardCatalog.Warn?.Invoke(CardCatalog.PositionSaveFailedText);
            },
#endif
            OpenWelcome = OpenWelcome,
            SetCardsOnly = on =>
            {
                _form.CardsOnly = on;
                StyleChanged();
#if WITH_CENTRAL
                _central?.SceneShapeChanged();
#endif
            },
            ChangeDock = ChangeDock,
            SetWeather = on =>
            {
                if (on && _settings.Latitude is null) { _ = ChooseCityAsync(); return; }
                if (!on) _cityLookup++;   // a city still being looked up no longer turns it back on
                var was = _settings.WeatherEnabled;
                _settings.WeatherEnabled = on;
                if (!_settings.Save()) { _settings.WeatherEnabled = was; return; }   // the switch shows the saved value again
                _sky.SettingsChanged();
            },
            ChooseCity = ChooseCityAsync,
            Refresh = () => _ = RefreshFromPanelAsync(),
            OpenCredits = OpenCredits,
            TestNotification = () => ToolToast.Show(_icon, "codex", "QuotaDesk · aviso de teste",
                "Assim aparece o aviso quando uma cota renova, com o ícone da ferramenta.", ToolTipIcon.Info, 6_000),
            AppearanceChanged = () => { _form.Invalidate(); UpdateDisplay(); },
            SetPanelColumns = value => _form.PanelColumns = value,
            MacChanged = ApplyMacMonitor,
            PcChanged = ApplyPcMonitor,
            ResetPanelSize = () => _form.ResetSize(),
            TodoChanged = ApplyTodo,
            TestChime = Chime.Play,
            OpenTodo = OpenTodo,
            TestPcNotification = () => ToolToast.Notice(_icon, NoticeKind.RenderDone, "QuotaDesk · Renderização concluída",
                "Assim aparece o aviso quando um render termina (exemplo).", ToolTipIcon.Info, 6_000),
            HidePanel = () => _form.Hide(),
            Extras = Extras,
            Exit = Exit
        });
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        BringWindowToFront(_settingsForm);
    }

    /// <summary>
    /// The shown services and the selection, written together before the change is announced. A failed
    /// write puts the settings back; CreditChoice then restores its own state and the dialog says so.
    /// </summary>
    private bool PersistCreditChoice() => PersistCreditChoice(_settings);

    internal static bool PersistCreditChoice(AppSettings settings)
    {
        var before = (settings.CreativeServices, settings.CreativeProvider, settings.CentralServices);
        settings.CreativeServices = CreditChoice.ShownSetting;
        settings.CentralServices = CreditChoice.CentralSetting;
        settings.CreativeProvider = CreditChoice.Selected;
        if (settings.Save()) return true;
        (settings.CreativeServices, settings.CreativeProvider, settings.CentralServices) = before;
        return false;
    }

    // Already written by PersistCreditChoice: only the screen follows.
    private void CreditServicesChanged() => UpdateDisplay();

    private void CreditSelectionChanged() => ApplyCreditSelectionChanged(_settings, UpdateDisplay);

    internal static bool ApplyCreditSelectionChanged(AppSettings settings, Action redraw)
    {
        // PersistCreditChoice (from CreditsDialog.ToggleShown) and SettingsForm may have saved this choice already: skip a
        // second Save and double redraw while keeping wheel/dock selection changes saving immediately.
        if (string.Equals(settings.CreativeProvider, CreditChoice.Selected, StringComparison.Ordinal)) return false;
        settings.CreativeProvider = CreditChoice.Selected;
        settings.Save();
        redraw();
        return true;
    }

    private CreditsDialog? _creditsDialog;

    /// <summary>
    /// "Conexões e assinaturas": one window, not modal. Modal and always on top, it covered the Central
    /// and blocked it and Configurações until closed.
    /// </summary>
    private void OpenCredits()
    {
        if (_exiting) return;
        if (_creditsDialog is not { IsDisposed: false })
        {
            _creditsDialog = new CreditsDialog(_credits, id => OpenCentral(id)) { StartPosition = FormStartPosition.CenterScreen };
            _creditsDialog.FormClosed += (_, _) => { _creditsDialog = null; if (!_exiting) UpdateDisplay(); };
        }
        BringWindowToFront(_creditsDialog);
    }

    private void ApplyModern(bool on)
    {
        Theme.Configure(_settings);
        _form.Modern = on;
        _form.Invalidate();
        foreach (var window in Application.OpenForms.OfType<DarkForm>().ToArray())
            window.RefreshChrome();
        StyleChanged();
        UpdateDisplay();
#if WITH_CENTRAL
        if (_central is { IsDisposed: false } open) open.SkinChanged();
        _central?.SceneShapeChanged();
#endif
    }

    private WelcomeForm? _welcome;

    /// <summary>The first window of a new installation; Configurações → Geral opens it again.</summary>
    private void OpenWelcome()
    {
        if (_welcome is { IsDisposed: false }) { BringWindowToFront(_welcome); return; }
        _settings.IsNew = false;
        _settings.Save();   // once only, even if the window is closed halfway
        _welcome = new WelcomeForm(new WelcomeHost
        {
            Modern = _settings.PanelStyle == "modern", City = _settings.City,
            SetModern = on => { _settings.PanelStyle = on ? "modern" : null; _settings.Save(); ApplyModern(on); },
            SetCast = id => { Cast.Set(id); _settings.CastId = Cast.Current; _settings.AltCast = Cast.Chosen; _settings.Save(); _form.Invalidate(); UpdateDisplay(); },
            SetCity = ApplyCityAsync,
            ConnectAccounts = _ => OpenCredits(),
        });
        _welcome.FormClosed += (_, _) => { _welcome = null; UpdateDisplay(); };
        BringWindowToFront(_welcome);
    }

    private int _cityLookup;   // the current city lookup; older answers are ignored

    private async Task ChooseCityAsync()
    {
        using var dialog = new CityDialog(_settings.City ?? "");
        var owner = Form.ActiveForm ?? (_settingsForm is { IsDisposed: false, Visible: true } ? _settingsForm : null);
        dialog.TopMost = owner?.TopMost == true;
        dialog.Shown += (_, _) => MonitorForm.BringToForeground(dialog);
        if (dialog.ShowDialog(owner) != DialogResult.OK || dialog.City.Length == 0) return;
        if (await ApplyCityAsync(dialog.City) is { Ok: false, Text.Length: > 0 } failed) MessageBox.Show(failed.Text, "QuotaDesk");
    }

    /// <summary>Looks the city up and keeps it. Ok false with no text: another lookup took its place.</summary>
    private async Task<(bool Ok, string Text)> ApplyCityAsync(string city)
    {
        // Each lookup has a number: turning the weather off, or asking for another city, while this one is
        // still answering makes its result stale, so it no longer switches the weather back on.
        var lookup = ++_cityLookup;
        try
        {
            var found = await SkyService.GeocodeAsync(city);
            if (lookup != _cityLookup) return (false, "");
            if (found is null) return (false, $"Não encontrei \"{city}\". Tente \"Cidade, UF\".");
            var before = (_settings.City, _settings.Latitude, _settings.Longitude, _settings.WeatherEnabled);
            (_settings.City, _settings.Latitude, _settings.Longitude) = found.Value;
            _settings.WeatherEnabled = true;
            if (!_settings.Save())
            {
                // Not written: the saved values come back, so the screen does not show a city that is not kept.
                (_settings.City, _settings.Latitude, _settings.Longitude, _settings.WeatherEnabled) = before;
                return (false, "Não foi possível salvar a cidade nas configurações. Confira a permissão da pasta do QuotaDesk.");
            }
            _sky.SettingsChanged();
            return (true, _settings.City ?? city);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return (false, "Não foi possível consultar a cidade agora (sem internet?).");
        }
    }

    private async Task RefreshAllAsync(bool force)
    {
        await Task.WhenAll(_sources.Select(s => s.RefreshQuotaAsync(force)));
        ScheduleUpdate();
    }

    private bool _panelRefreshing;

    /// <summary>
    /// The panel's refresh button: asks every tool for a new reading, then reports in the button's tooltip what each
    /// one returned. Claude's quota comes only from files the Claude app/statusLine write, so QuotaDesk can reread
    /// them but cannot make the Claude app take a new sample; the report says so when its data is old.
    /// </summary>
    private async Task RefreshFromPanelAsync()
    {
        if (_panelRefreshing || _exiting) return;
        _panelRefreshing = true;
        _form.SetRefreshing(true);
#if WITH_CENTRAL
        _central?.QuotasChanged();
#endif
        try { await Task.WhenAll(RefreshAllAsync(true), Task.Delay(700)); }
        catch (Exception) { /* each source already reports its own errors in its status */ }
        finally { _panelRefreshing = false; }
        if (_exiting || _form.IsDisposed) return;
        IReadOnlyList<AgentStatus>? fresh = null;
        IReadOnlyDictionary<string, ReadHealth.State>? health = null;
        try
        {
            (fresh, health) = await Task.Run(() => (Collect(_sources), ReadHealthSnapshot()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException) { }
        if (_exiting || _form.IsDisposed) return;
        if (fresh is not null && health is not null)
        {
            _lastValidRaw = fresh;
            _lastHealth = health;
            ApplySnapshot(_lastValidRaw, _lastHealth, DateTimeOffset.Now);
        }
        else UpdateDisplay();
        var now = DateTimeOffset.Now;
        var lines = new List<string> { $"Atualizado às {now.LocalDateTime:HH:mm:ss} (clique ou F5 para repetir)" };
        foreach (var a in _lastValidRaw)
        {
            var name = a.Id == "creative" ? a.Quota.Name : a.Name;
            var at = a.Quota.UpdatedAt is { } u ? ReadingLine.Full(u, now).ToLower() + (a.Id == "creative" && ReadingLine.FromPage(a.Quota) ? " · só muda abrindo o site na Central" : "") : "sem leitura";
            var line = a.Quota.Error is { Length: > 0 } err && a.Quota.Windows.Count == 0 ? $"{name}: {err}" : $"{name}: {at}";
            if (a.Id == "claude" && (a.Quota.Stale || a.Quota.UpdatedAt is null || now - a.Quota.UpdatedAt > TimeSpan.FromMinutes(20)))
                line += " · para atualizar sozinho, deixe o T3 Code aberto; sem ele, clique com o botão direito no ícone do Claude na bandeja";
            lines.Add(line);
        }
        _form.SetRefreshing(false, string.Join("\n", lines));
#if WITH_CENTRAL
        _central?.QuotasChanged();
#endif
    }

    private readonly object _collectSync = new();
    private long _collectGen;
    private long _appliedGen;
    private bool _collectRunning;
    private bool _collectQueued;
    private bool _collectWatchdog;
    private int _collectDelayMs = 250;
    private IReadOnlyList<AgentStatus> _lastValidRaw = [];
    private IReadOnlyDictionary<string, ReadHealth.State> _lastHealth = new Dictionary<string, ReadHealth.State>();

    private static IReadOnlyDictionary<string, ReadHealth.State> ReadHealthSnapshot()
    {
        var map = new Dictionary<string, ReadHealth.State>(StringComparer.Ordinal);
        foreach (var id in CreditChoice.All) map[id] = HealthOf(id);
        return map;
    }

    // the health files were opened and parsed every 5 s and change a few times a day. Each one is read again
    // only when its date or size changed, and one written in the last seconds is never kept. Anything unexpected (no
    // file, no access) goes the way it always did, through ReadHealth.Load.
    private static readonly Dictionary<string, (DateTime Written, long Length, ReadHealth.State State)> HealthSeen = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Checks only: how many times a health file was really read.</summary>
    internal static int HealthReads { get; private set; }

    internal static ReadHealth.State HealthOf(string id, string? root = null)
    {
        (DateTime Written, long Length)? stamp = null;
        try
        {
            var info = new FileInfo(Path.Combine(root ?? Path.Combine(ClaudeIntegration.DataDirectory, "credits"), id + "-health.json"));
            if (info.Exists) stamp = (info.LastWriteTimeUtc, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        var key = root + "|" + id;
        lock (HealthSeen)
            if (stamp is { } seen && HealthSeen.TryGetValue(key, out var kept) && kept.Written == seen.Written && kept.Length == seen.Length) return kept.State;
        HealthReads++;
        var state = ReadHealth.Load(id, root);
        lock (HealthSeen)
        {
            if (stamp is { } read && DateTime.UtcNow - read.Written > TimeSpan.FromSeconds(5)) HealthSeen[key] = (read.Written, read.Length, state);
            else HealthSeen.Remove(key);
        }
        return state;
    }

    /// <summary>Coalesces clock ticks and file/hook events into a single generation-ordered off-UI collector.</summary>
    private void ScheduleUpdate() => RequestCollect(delayMs: 250, watchdog: false);

    private void RequestCollect(int delayMs, bool watchdog = false)
    {
        lock (_collectSync)
        {
            if (_exiting) return;
            _collectGen++;
            _collectWatchdog |= watchdog;
            if (_collectRunning)
            {
                _collectQueued = true;
                _collectDelayMs = Math.Min(_collectDelayMs, delayMs);
                return;
            }
            _collectRunning = true;
            _collectDelayMs = delayMs;
            _ = Task.Run(RunCollectLoopAsync);
        }
    }

    private async Task RunCollectLoopAsync()
    {
        while (true)
        {
            int delay;
            lock (_collectSync)
            {
                if (_exiting || _form.IsDisposed) { _collectRunning = false; return; }
                delay = _collectDelayMs;
                _collectDelayMs = 250;
                _collectQueued = false;
            }
            if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);

            long gen;
            bool watchdog;
            lock (_collectSync)
            {
                if (_exiting || _form.IsDisposed) { _collectRunning = false; return; }
                gen = _collectGen;
                watchdog = _collectWatchdog;
                _collectWatchdog = false;
            }

            IReadOnlyList<AgentStatus>? raw = null;
            IReadOnlyDictionary<string, ReadHealth.State>? health = null;
            var now = DateTimeOffset.Now;
            try
            {
                raw = _sources.Select(s => s.GetStatus(now)).ToList();
                health = ReadHealthSnapshot();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {
                raw = null;
                health = null;
            }

            if (_exiting || _form.IsDisposed)
            {
                lock (_collectSync) _collectRunning = false;
                return;
            }

            try
            {
                _form.BeginInvoke(() =>
                {
                    if (_exiting || _form.IsDisposed || gen < _appliedGen) return;
                    _appliedGen = gen;
                    if (raw is not null && health is not null)
                    {
                        _lastValidRaw = raw;
                        _lastHealth = health;
                    }
                    if (_lastValidRaw.Count > 0)
                    {
                        ApplySnapshot(_lastValidRaw, _lastHealth, DateTimeOffset.Now);
                        if (watchdog && raw is not null)
                        {
                            RingReminders();
                            UpdateTodo();
                            WatchdogRefresh(raw);
                        }
                    }
                });
            }
            catch (InvalidOperationException) { lock (_collectSync) _collectRunning = false; return; }

            lock (_collectSync)
            {
                if (!_collectQueued || _exiting || _form.IsDisposed) { _collectRunning = false; return; }
            }
        }
    }

    public static IReadOnlyList<AgentStatus> Collect(IEnumerable<IAgentSource> sources)
    {
        var now = DateTimeOffset.Now;
        return sources.Select(s => s.GetStatus(now)).Select(a => a with { Quota = a.Quota.WithRenewals(now) }).ToList();
    }

    /// <summary>Redraws from the last valid snapshot without hitting sources/disk on UI; triggers off-UI read if none yet.</summary>
    private void UpdateDisplay()
    {
        if (_exiting) return;
        if (_lastValidRaw.Count > 0) ApplySnapshot(_lastValidRaw, _lastHealth, DateTimeOffset.Now);
        else RequestCollect(delayMs: 0);
    }

    private void ApplySnapshot(IReadOnlyList<AgentStatus> rawSource, IReadOnlyDictionary<string, ReadHealth.State> health, DateTimeOffset at)
    {
        if (_exiting) return;
        var raw = rawSource.Select(a =>
        {
            if (a.Id == "antigravity" && a.AllWindows is { } all)
                a = a with { Quota = a.Quota with { Windows = ModelChoice.Narrow(all) } };
            else if (a.Id == "creative" && a.AllServices is { } allServices)
            {
                var shown = CreditChoice.Options.Select(id => allServices.FirstOrDefault(s => s.Id == id)).Where(s => s.Id is not null).ToList();
                var selected = allServices.FirstOrDefault(s => s.Id == CreditChoice.Selected);
                a = a with { Quota = selected.Id is null ? a.Quota : selected.Snapshot, Services = shown };
            }
            return a with { Quota = a.Quota.WithRenewals(at) };
        }).ToList();
        NotifyPlanChanges(raw);
        var now = DateTimeOffset.Now;
        var agents = raw.Select(a => AnnotateCredits(_plans.Annotate(a, now), now, health)).ToList();
        _form.ShowData(agents);
        if (_dock.Visible) _dock.ShowData(agents);
        UpdateTray(agents);
        NotifyRenewals(agents);
        AfterDisplay(agents, now, health);
    }

    private void NotifyPlanChanges(IReadOnlyList<AgentStatus> agents)
    {
        var changes = _plans.Check(agents, DateTimeOffset.Now);
        if (changes.Count == 0) return;
        // The new plan may come with new windows: read everything again right away.
        _ = RefreshAllAsync(true);
        if (!_settings.NotifyPlanChanges) return;
        var (title, text) = PlanWatcher.Summarize(changes);
        NoticeSound.Play(NoticeSound.Kind.PlanChange);
        ToolToast.Notice(_icon, NoticeKind.PlanChange, title, text, ToolTipIcon.Warning, 15_000);
        ToPhone(title.Replace("QuotaDesk · ", ""), text);
    }

    private void NotifyRenewals(IReadOnlyList<AgentStatus> agents)
    {
        var renewals = _renewals.Check(agents, DateTimeOffset.Now);
        if (renewals.Count == 0) return;
        // An exact reset time just passed: read the new window right away.
        if (renewals.Any(r => r.AtExactTime)) _ = RefreshAllAsync(true);
        if (!_settings.NotifyRenewals) return;
        var (title, text) = RenewalWatcher.Describe(renewals);
        // One tool renewed: the notification carries its logo.
        NoticeSound.Play(NoticeSound.Kind.Renewal);
        ToolToast.Notice(_icon, NoticeKind.Renewal, title, text, ToolTipIcon.Info, 10_000, ToolToast.Single(renewals.Select(r => r.AgentId)));
        ToPhone(title, text);
    }

    internal static double? Tightest(AgentStatus agent) => agent.Id == "antigravity" ? ModelChoice.Current(agent)?.RemainingPercent :
        agent.Quota.Windows.Where(w => (agent.Id == "antigravity" || w.Kind != WindowKind.Other) && (w.ResetsAt is null || w.ResetsAt > DateTimeOffset.Now || w.ResetEstimated))
            .OrderBy(w => w.Waiting).ThenBy(w => w.RemainingPercent).Select(w => (double?)w.RemainingPercent).FirstOrDefault();

    private void UpdateTray(IReadOnlyList<AgentStatus> agents)
    {
        var gauges = agents.Select(a => new TrayIconRenderer.Gauge(Theme.Look(a.Id).Accent, Tightest(a), a.State == ActivityState.Working)).ToList();
        var size = SystemInformation.SmallIconSize.Width;
        var key = size + "|" + string.Join(";", gauges.Select(g => $"{g.Remaining:0}"));
        if (key != _trayKey)
        {
            _trayKey = key;
            var old = _trayIcon;
            _trayIcon = TrayIconRenderer.CreateIcon(size, gauges);
            _icon.Icon = _trayIcon;
            old?.Dispose();
        }

        static string Short(AgentStatus a)
        {
            var parts = new List<string>();
            if (a.Quota.Find(WindowKind.FiveHour) is { } f) parts.Add($"5h {f.RemainingPercent}%");
            if (a.Quota.Find(WindowKind.Weekly) is { } w) parts.Add($"sem {w.RemainingPercent}%");
            if (a.Id == "creative")
                parts.Add(a.Quota.Find(WindowKind.Monthly) is { } month ? $"{a.Quota.Name} {month.RemainingPercent}%" : $"{a.Quota.Name} sem cota");
            if (a.Id == "antigravity" && ModelChoice.Current(a) is { } model)
            {
                if (model.Group is { } group) parts.Insert(0, group);
                else parts.Add($"{model.Label} {model.RemainingPercent}%");
            }
            var staleShown = (a.Quota.Stale || a.Quota.Windows.Any(w => w.Waiting)) && a.Quota.Windows.Any(w => !w.Renewed);
            var quota = parts.Count > 0 ? string.Join(" · ", parts) + (staleShown ? " (antigo)" : "") : ModelChoice.Off(a) ? "indisponível" : "sem dados";
            return $"{a.Name.Replace(" Code", "").Replace(" e Work", "")}: {quota} · {StateText.Label(a.State).ToLowerInvariant()}";
        }
        var tooltip = "QuotaDesk (% restante)\n" + string.Join("\n", agents.Select(Short));
        _icon.Text = tooltip.Length <= 127 ? tooltip : tooltip[..127];
    }

    /// <summary>Tray icon, balloon, a second launch, the dock: the Central when it exists, otherwise the panel.</summary>
    /// <summary>A click on a notice, Windows' or ours: Habblaud's opens its tab, the others open the app.</summary>
    private void OpenNotice(NoticeKind? kind)
    {
        if (_exiting) return;
        if (kind == NoticeKind.PublicRelease) { _availableRelease?.Offer(); return; }
#if WITH_CENTRAL
        if (kind == NoticeKind.Habblaud) { OpenCentral(CentralForm.HabblaudId); return; }
#endif
        ShowMain();
    }

    private void ShowMain()
    {
        if (CentralOpen) OpenCentral();
        else Open();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);

    private void Open()
        => OpenPanelAt(centered: false);

    private void OpenFromShortcut()
    {
        if (CentralOpen) OpenCentral();
        else OpenPanelAt(centered: true);
    }

    private void OpenPanelAt(bool centered)
    {
        UpdateDisplay();
        UpdatePc();
        UpdateTodo();
        if (centered) _form.ShowCentered(); else _form.ShowNearTray();
        RefreshStaleSources(TimeSpan.FromSeconds(45));
    }

    private bool _exitWait;

    private bool CleanupWorking => CleanupSender.Busy || _cleanupTool is { IsDisposed: false, Sending: true };

    /// <summary>
    /// A cleanup sending files is asked to stop and waited for: on "stop" it puts back what was in the staging
    /// folder, which quitting in the middle would leave there. No time limit: the window stays alive, in front and saying
    /// what it waits for, and the app only closes when the work has really ended.
    /// </summary>
    private async void Exit()
    {
        if (!CleanupWorking && !_exitWait && _todo is not { Unsaved: true }) { FinishExit(); return; }
        if (_cleanupTool is { IsDisposed: false } tool)
        {
            tool.StopSending();
            BringWindowToFront(tool);
        }
        if (_exitWait) return;   // already waiting: the click only shows why
        _exitWait = true;
        try
        {
            await CleanupSender.EndedAsync(() => _cleanupTool is { IsDisposed: false, Sending: true });
            // The routine shows a change that could not be saved (disk full, file held): closing would lose it in silence.
            if (_todo is { } todo && !await todo.MayLeaveAsync(AskUnsaved)) return;
        }
        finally { _exitWait = false; }
        FinishExit();
    }

    /// <summary>An installer asks nobody: with a cleanup under way or a routine change that cannot be saved now, the app stays open.</summary>
    internal static bool MayCloseNow(bool working, TodoStore? todo) => !working && (todo is not { Unsaved: true } || todo.Flush(1500));

    /// <summary>True = try again; false = stay open; null = close anyway.</summary>
    private bool? AskUnsaved()
    {
        var retry = new TaskDialogButton("Tentar de novo");
        var stay = new TaskDialogButton("Continuar aberto");
        var leave = new TaskDialogButton("Sair e perder");
        var page = new TaskDialogPage
        {
            Caption = "QuotaDesk · Rotina",
            Heading = "Ainda falta gravar mudanças da Rotina",
            Text = "O arquivo de tarefas não pôde ser gravado: outro programa pode estar usando ele, ou o disco está cheio. Saindo agora, as últimas mudanças se perdem.",
            Icon = TaskDialogIcon.Warning,
            AllowCancel = true,
            Buttons = { retry, stay, leave },
            DefaultButton = retry,
        };
        var answer = _form is { IsDisposed: false, Visible: true } ? TaskDialog.ShowDialog(_form, page) : TaskDialog.ShowDialog(page);
        return answer == retry ? true : answer == leave ? null : false;
    }

    private void FinishExit()
    {
        _exiting = true;
        if (!_form.IsDisposed) _form.Close();
        Cleanup();
    }

    private bool _cleanedUp;

    private void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        _exiting = true;
        // First, while Windows still gives time: what was clicked in the routine and is not on disk yet.
        _todo?.Dispose();
        // Windows is shutting down: a short chance to put the staged files back. What does not fit is
        // offered back by the cleanup window the next time it opens.
        if (_cleanupTool is { IsDisposed: false } sending) sending.StopSending();
        CleanupSender.WaitCurrent(3000);
        NoticePopup.Clicked = null;
        NoticePopup.CloseAll();
        PanelSound.Close();
        _releaseTimer.Dispose();
        _clockTimer.Stop();
        CreditChoice.Changed -= CreditSelectionChanged;
        CreditChoice.ShownChanged -= CreditServicesChanged;
        CreditChoice.Persist = null;
        _showWait?.Unregister(null);
        _centralWait?.Unregister(null);
#if WITH_CENTRAL
        _habblaudTimer?.Dispose();
        _t3WaitsTimer?.Dispose();
        _approvalsTimer?.Dispose();
        if (_central is { IsDisposed: false }) _central.Close();
#endif
        _icon.Visible = false;
        _pc?.Dispose();
        _mac?.Dispose();
        StopExtras();
        if (_pcDetails is { IsDisposed: false }) _pcDetails.Dispose();
        if (_todoForm is { IsDisposed: false }) _todoForm.Dispose();
        if (_creditsDialog is { IsDisposed: false }) _creditsDialog.Dispose();
        _dock.Dispose();
        foreach (var source in _sources) source.Dispose();
        _sky.Dispose();
        _icon.Dispose();
        _trayIcon?.Dispose();
        _clockTimer.Dispose();
        ExitThread();
    }
}

/// <summary>"Iniciar com o Windows": a per-user Run entry (HKCU), off unless the user turns it on.</summary>
internal static class Startup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "QuotaDesk";

    public static bool IsEnabled
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(Name) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
        if (enabled) key.SetValue(Name, WindowsLaunch.LoginCommand(Environment.ProcessPath!));
        else key.DeleteValue(Name, false);
    }

    public static void MigrateLoginCommand()
    {
        if (Environment.ProcessPath is not { } exe) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key, writable: true);
            if (key is not null && WindowsLaunch.IsLegacyLogin(key.GetValue(Name) as string, exe))
                key.SetValue(Name, WindowsLaunch.LoginCommand(exe));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ErrorLog.Write("iniciar com o Windows", ex);
        }
    }
}

/// <summary>Minimal dark input box for the weather city.</summary>
internal sealed class CityDialog : Form
{
    private readonly TextBox _box;
    public string City => _box.Text.Trim();

    public CityDialog(string current)
    {
        // Laid out in 96 DPI and scaled by Windows to the screen.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "QuotaDesk · cidade do clima";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(380, 150);
        var label = new Label { Text = "Cidade (ex.: Cidade Exemplo). Envia só a localização aproximada ao Open-Meteo.", Location = new Point(16, 14), Size = new Size(350, 40) };
        _box = new TextBox { Text = current, Location = new Point(16, 58), Width = 348, BackColor = Color.FromArgb(20, 24, 38), ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        var ok = new Button { Text = "Salvar", DialogResult = DialogResult.OK, Location = new Point(196, 102), Size = new Size(80, 30), FlatStyle = FlatStyle.Flat, BackColor = Theme.Blue, ForeColor = Color.White };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Location = new Point(284, 102), Size = new Size(80, 30), FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text };
        Controls.AddRange([label, _box, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
        ResumeLayout(false);
        PerformLayout();
    }
}

internal sealed class NeonMenuRenderer : ToolStripProfessionalRenderer
{
    public NeonMenuRenderer() : base(new NeonColors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Selected ? Theme.Cyan : Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        using var brush = new SolidBrush(Theme.Cyan);
        var r = e.ImageRectangle;
        e.Graphics.FillEllipse(brush, r.X + r.Width / 2 - 3, r.Y + r.Height / 2 - 3, 6, 6);
    }

    private sealed class NeonColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Panel;
        public override Color MenuBorder => Theme.Purple;
        public override Color MenuItemBorder => Color.FromArgb(90, Theme.Cyan);
        public override Color MenuItemSelected => Color.FromArgb(34, 38, 70);
        public override Color SeparatorDark => Theme.PanelEdge;
        public override Color SeparatorLight => Theme.Panel;
        public override Color CheckBackground => Theme.Panel;
        public override Color CheckSelectedBackground => Theme.Panel;
        public override Color CheckPressedBackground => Theme.Panel;
        public override Color ImageMarginGradientBegin => Theme.Panel;
        public override Color ImageMarginGradientMiddle => Theme.Panel;
        public override Color ImageMarginGradientEnd => Theme.Panel;
    }
}
