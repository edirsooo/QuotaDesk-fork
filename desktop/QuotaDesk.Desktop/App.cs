using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>What the command line asked of the app itself (the modes without a window never get here).</summary>
internal sealed record StartOptions
{
    /// <summary>"--oculto": started by the system at login, so the panel stays put away.</summary>
    public bool Central { get; init; }
    public bool Hidden { get; init; }
    /// <summary>"--bandeja" / "--janela": skips the look at the desktop and takes this answer.</summary>
    public bool? Tray { get; init; }
    /// <summary>"--flutuante": the macOS pop-up (no title bar, top of the screen) on any system, to try it out.</summary>
    public bool Popup { get; init; }
    /// <summary>"--home": the picture of a folder of sample data, shown in place of the user's own.</summary>
    public PanelModel? Sample { get; init; }
    public string? SampleHome { get; init; }
    public DateTimeOffset? SampleClock { get; init; }
    public bool IsSample => Sample is not null || SampleHome is not null;
}

/// <summary>
/// The app: one panel window, the tray icon where the desktop has a tray, and the board that keeps the picture.
/// It stays running until "Sair" (or, without a tray, until the window is closed).
/// </summary>
internal sealed class App : Application
{
    /// <summary>Null in the modes without a window (preview, self-test): then nothing of the app is started.</summary>
    public static StartOptions? Start { get; set; }

    private IClassicDesktopStyleApplicationLifetime? _lifetime;
    private Board? _board;
    private PanelWindow? _window;
    private TrayHost? _tray;
    private ConnectWindow? _connect;
    private ModuleHost? _host;
    private volatile bool _leaving;
    private readonly CentralHost _central = new();
    private bool _revealed, _hidden, _watchTray;
    private Loaded? _arrived;
    private IReadOnlyList<Module>? _modules;
    private readonly List<string> _early = [];

    /// <summary>What the app reads before it has something to show: the settings and the board with its first picture.</summary>
    internal sealed record Loaded(AppSettings Settings, Board Board);

    public override void Initialize()
    {
        Name = "QuotaDesk";
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Start is { } start && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Begin(desktop, start);
        base.OnFrameworkInitializationCompleted();
    }

    /// <param name="load">Tests only: what is read, in place of the user's files.</param>
    /// <param name="modules">Tests only: the modules to start, in place of every one of the build.</param>
    private void Begin(IClassicDesktopStyleApplicationLifetime desktop, StartOptions start, Func<Loaded>? load = null, IReadOnlyList<Module>? modules = null)
    {
        _lifetime = desktop;
        _modules = modules;
        _hidden = start.Hidden;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (start.IsSample) HostSystem.ReadOnly = true;
        var tray = start.Tray ?? TrayProbe.Available();
        var mode = !tray ? PanelMode.WindowOnly : OperatingSystem.IsMacOS() || start.Popup ? PanelMode.Popup : PanelMode.WindowWithTray;

        // 01/12/2026: the first reading (settings, logs, the look at Claude's files) can be slow, and the screen does not
        // wait for it: the panel and the tray are made over a picture that says "carregando" and everything that was
        // read is put in place when it arrives (Adopt).
        _window = MakeWindow(mode);
        if (tray)
        {
            try
            {
                _tray = new TrayHost(this);
                _tray.Command += OnCommand;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The icon could not be made after all: the app must still be reachable, so it becomes a plain window.
                ErrorLog.Write("Bandeja", ex);
                _tray = null;
                _window.Command -= OnCommand;
                _window = MakeWindow(mode = PanelMode.WindowOnly);
            }
        }
        _plain = mode == PanelMode.WindowOnly;
        // 01/12/2026: at login the app often comes up before the part of the desktop that hosts the tray (KDE's
        // and Xfce's panel, GNOME's AppIndicator extension), and one look would leave it a plain window for the
        // whole session. Only then (started hidden, nobody chose "--janela"), the tray is looked for a while longer.
        _watchTray = start.Hidden && start.Tray is null && !tray && OperatingSystem.IsLinux();
        desktop.Exit += (_, _) => Leave();

        // macOS: opening the app again while it runs (Finder, Spotlight) starts no second process; the system only
        // tells this one, and the answer is to show the panel.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activation)
            activation.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) _window?.Present(); };

        load ??= () => LoadBoardAsync(start).GetAwaiter().GetResult();
        if (start.SampleHome is not null) Reveal();
        _ = Task.Run(() => Load(load, start.IsSample));
        // Usually the reading is ready before this, and the panel shows up once, in its place and with its cards.
        var waiting = _window;
        _ = Task.Delay(400).ContinueWith(_ => Dispatcher.UIThread.Post(() => { if (_window == waiting) Reveal(); }), TaskScheduler.Default);

        // From here a second start is answered on the screen's thread; one that asked before this point is answered now.
        lock (AskGate) { _ready = true; _closed = false; }
        ShowAsked();
    }

    private static async Task<Loaded> LoadBoardAsync(StartOptions start)
    {
        var sample = start.SampleHome is { } home
            ? await Board.SampleAsync(home, start.SampleClock)
            : start.Sample;
        return new Loaded(Modules.LoadSettings(), sample is null ? new Board() : Board.Fixed(sample));
    }

    private bool _plain;

    private PanelWindow MakeWindow(PanelMode mode)
    {
        var window = new PanelWindow(mode);
        window.View.Model = Modules.Dress(Loading(DateTimeOffset.Now), []);
        window.Command += OnCommand;
        // The board slows down while nobody can see the panel.
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty) SyncVisible();
        };
        return window;
    }

    private void SyncVisible()
    {
        if (_window is { } window) _board?.SetVisible(_central.Active || (window.IsVisible && window.WindowState != WindowState.Minimized));
    }

    /// <summary>The panel before the first reading: the tools' cards, saying that they are being read.</summary>
    internal static PanelModel Loading(DateTimeOffset now)
    {
        AgentStatus Card(string id, string name) =>
            new(id, name, ActivityState.Unknown, false, "carregando…", "", ProviderSnapshot.Unavailable(name, "carregando…"));
        return new PanelModel([Card("codex", "Codex e Work"), Card("claude", "Claude Code"), Card("antigravity", "Antigravity")], now) { Refreshing = true };
    }

    private void Load(Func<Loaded> load, bool sample)
    {
        Loaded loaded;
        try { loaded = load(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // As when the reading was part of the start: without it there is no app.
            ErrorLog.Write("Início: leitura", ex);
            Console.Error.WriteLine("QuotaDesk: " + ex.Message);
            Environment.ExitCode = 1;
            Dispatcher.UIThread.Post(Quit);
            return;
        }
        Interlocked.Exchange(ref _arrived, loaded);
        // Left meanwhile: nobody is going to take it, and what it started (a port, a program) has to end.
        if (_leaving) DropArrived();
        else Dispatcher.UIThread.Post(() => Adopt(sample));
    }

    private void DropArrived() => Interlocked.Exchange(ref _arrived, null)?.Board.Dispose();

    /// <summary>On the screen's thread: the reading arrived, the app gets its settings, its board and its modules.</summary>
    private void Adopt(bool sample)
    {
        if (_leaving || _window is null || Interlocked.Exchange(ref _arrived, null) is not { } loaded) return;
        Modules.UseSettings(loaded.Settings);
        var board = _board = loaded.Board;
        board.Updated += model =>
        {
            Modules.OnModel(model);
            Dispatcher.UIThread.Post(() => Apply(model));
        };
        _host = new ModuleHost(
            _window,
            sample,
            () => _window is not null ? _window.View.Model : board.Current,
            OnCommand,
            Redress,
            (visible, hidden) => _board?.SetIntervals(visible, hidden));
        Modules.Start(_host, _modules);
        Redress();
        _tray?.Update(board.Current);
        var initial = board.Current;
        _ = Task.Run(() => Modules.OnModel(initial));
        Reveal();
        SyncVisible();
        foreach (var what in _early.ToArray()) OnCommand(what);
        _early.Clear();
        if (Start?.Central == true && !sample) OnCommand("central");
    }

    /// <summary>The panel on screen as the start asked, once: when the reading arrives, or before it if that takes long.</summary>
    private void Reveal()
    {
        if (_revealed || _leaving || _window is null) return;
        _revealed = true;
        if (_plain)
        {
            // Without a tray there is nowhere to hide: at login the window just starts minimized.
            // 01/12/2026: minimized AFTER it is shown. Asked before, the request reached no window manager (on X11
            // they only take it for a window that is on screen) and the panel stayed open at every login; seen with
            // openbox in provas\linux-correcoes.txt.
            _window.Show();
            if (_hidden) _window.WindowState = WindowState.Minimized;
            if (_watchTray) WatchForTray();
        }
        else if (!_hidden) _window.Present();
    }

    /// <summary>Looks for the tray again every 3 seconds, for a minute, and takes it when it appears.</summary>
    private void WatchForTray()
    {
        var looks = 0;
        var looking = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            if (_leaving || _tray is not null || looks >= 20) { timer.Stop(); return; }
            if (looking) return;
            looking = true;
            looks++;
            // The look waits on the session bus (2 seconds at most): off the screen's thread, the answer back on it.
            Task.Run(() => TrayProbe.Available(quiet: true)).ContinueWith(look => Dispatcher.UIThread.Post(() =>
            {
                looking = false;
                if (look.Status != TaskStatus.RanToCompletion || !look.Result) return;
                timer.Stop();
                TakeTray();
            }), TaskScheduler.Default);
        };
        timer.Start();
    }

    /// <summary>The tray appeared after the app had started as a plain window: the icon is made and the window obeys it.</summary>
    private void TakeTray()
    {
        if (_leaving || _tray is not null || _window is null || _board is null) return;
        try
        {
            var tray = new TrayHost(this);
            tray.Command += OnCommand;
            tray.Update(_board.Current);
            _tray = tray;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No icon after all: the window stays as it was, the only way to reach the app.
            ErrorLog.Write("Bandeja", ex);
            return;
        }
        // Closing the window now puts it away in place of leaving. The window nobody brought up since the login
        // (still minimized) is put away at once, which is where "--oculto" wanted it.
        var untouched = _window.WindowState == WindowState.Minimized;
        _window.UseTray();
        if (untouched) _window.Hide();
    }

    // 01/12/2026: two starts almost together. The second one's request arrives on a thread of the pool, and it can
    // arrive before this one has a screen; asking for the screen's dispatcher then creates it on that thread, and the
    // start that follows ends with "the calling thread cannot access this object" (both starts gone, no app). So until
    // the panel exists the request is only noted, and Begin answers it when it finishes.
    private static readonly object AskGate = new();
    private static readonly List<TaskCompletionSource<bool>> Asked = [];
    private static bool _ready, _closed;

    /// <summary>
    /// A second start of the app asked this one to show its panel. The answer comes when it was shown (true) or when
    /// the app is leaving and will not show it (false). Safe from any thread, at any moment.
    /// </summary>
    public static Task<bool> RequestShow()
    {
        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (AskGate)
        {
            if (_closed) return Task.FromResult(false);
            Asked.Add(request);
            if (!_ready) return request.Task;
        }
        Dispatcher.UIThread.Post(ShowAsked);
        return request.Task;
    }

    /// <summary>Whether a request to show the panel is waiting for the screen (looked at by the self-test).</summary>
    internal static bool ShowPending { get { lock (AskGate) return Asked.Count > 0; } }

    private static TaskCompletionSource<bool>[] TakeAsked()
    {
        lock (AskGate)
        {
            TaskCompletionSource<bool>[] taken = [.. Asked];
            Asked.Clear();
            return taken;
        }
    }

    /// <summary>On the screen's thread: shows the panel if somebody asked since the last time, and only then says so.</summary>
    private static void ShowAsked()
    {
        var asked = TakeAsked();
        if (asked.Length == 0) return;
        var shown = false;
        try
        {
            if (Current is App { _leaving: false, _window: { } window } app)
            {
                app.Reveal();   // the start's own way of showing, if still due, comes first and not over this one
                window.Present();
                shown = true;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Instância única: pedido", ex); }
        foreach (var request in asked) request.TrySetResult(shown);
    }

    /// <summary>From here on every request, the ones waiting included, hears that the app is leaving.</summary>
    private static void RefuseAsked()
    {
        lock (AskGate) _closed = true;
        foreach (var request in TakeAsked()) request.TrySetResult(false);
    }

    private void Apply(PanelModel model)
    {
        if (_leaving || _window is null) return;
        _window.View.Model = Modules.Dress(model);
        if (_central.Active) _central.Send(CentralHost.Cards(_window.View.Model));
        _tray?.Update(model);
    }

    private void Redress()
    {
        if (_leaving || _window is null || _board is null) return;
        _window.View.Model = Modules.Dress(_board.Current);
        _tray?.RefreshMenu();
    }

    /// <summary>The self-test's way in: the commands of the app over a board of its own.</summary>
    internal static void CommandForTests(Board board, string what)
    {
        if (Current is not App { _board: null } app) return;
        app._board = board;
        try { app.OnCommand(what); } finally { app._board = null; }
    }

    /// <summary>The self-test's way in: the real start over a lifetime, a reading and modules of its own; disposed, it is undone.</summary>
    internal static IDisposable BeginForTests(IClassicDesktopStyleApplicationLifetime desktop, StartOptions start, Func<Loaded> load, IReadOnlyList<Module> modules)
    {
        var app = (App)Current!;
        app.Begin(desktop, start, load, modules);
        return new Ended(app);
    }

    private sealed class Ended(App app) : IDisposable
    {
        public void Dispose()
        {
            app.Leave();
            Dispatcher.UIThread.RunJobs();
            (app._board, app._window, app._tray, app._host, app._connect, app._lifetime, app._modules) = (null, null, null, null, null, null, null);
            (app._leaving, app._revealed, app._hidden, app._watchTray, app._plain) = (false, false, false, false, false);
            app._early.Clear();
            lock (AskGate) (_ready, _closed) = (false, false);
        }
    }

    internal static PanelWindow? WindowForTests => (Current as App)?._window;
    internal static TrayHost? TrayForTests => (Current as App)?._tray;
    internal static void LeaveForTests() => (Current as App)?.Leave();
    internal static void CommandForTests(string what) => (Current as App)?.OnCommand(what);
    internal static bool AdoptedForTests => Current is App { _host: not null };

    private void OnCommand(string what)
    {
        // Before the first reading there are no modules and no board: what needs them is done when they arrive.
        if (_board is null && (what is "connect" or "refresh" or "collect" or "connection-changed"))
        {
            if (!_leaving && !_early.Contains(what)) _early.Add(what);
            return;
        }
        if (Modules.TryHandle(what)) return;
        switch (what)
        {
            case "central":
                if (Start?.IsSample == true) break;
                _central.Open(OnCommand, SyncVisible);
                if (_board is not null) Apply(_board.Current);
                break;
            case "open": _window?.Present(); break;
            case "toggle": _window?.Toggle(); break;
            case "refresh": _board?.RefreshNow(); break;
            case "collect": _board?.CollectSoon(); break;
            case "connection-changed": _board?.ConnectionChanged(); break;
            case "connect": OpenConnect(); break;
            case "autostart": ToggleAutostart(); break;
            case "quit": Quit(); break;
        }
    }

    private void OpenConnect()
    {
        if (_connect is not null) { _connect.Activate(); return; }
        if (_leaving) return;
        _connect = new ConnectWindow(LookAtClaude, ClaudeConnect.Connect, ClaudeConnect.Disconnect);
        _connect.Changed += () => _board?.ConnectionChanged();
        _connect.Closed += (_, _) => _connect = null;
        _connect.Show();
        _connect.Activate();
    }

    /// <summary>Replaced only by the self-test.</summary>
    internal static Func<ClaudeConnect.Status> LookAtClaude { get; set; } = ClaudeConnect.Check;
    internal static ConnectWindow? ConnectForTests => (Current as App)?._connect;

    private void ToggleAutostart() => SlowWork.Shared.Run("Início automático",
        () => (Ok: Autostart.Toggle(out var problem), Problem: problem), (false, null),
        answer =>
        {
            if (_leaving) return;
            if (!answer.Ok && answer.Problem is not null)
                Kit.Notice("Iniciar com o sistema", "Não foi possível mudar o início automático.\n" + answer.Problem);
            _tray?.SyncAutostart();
        });

    private void Quit()
    {
        if (_leaving) return;
        Leave();
        _lifetime?.Shutdown();
    }

    private void Leave()
    {
        if (_leaving) return;
        _leaving = true;
        _central.Stop();
        RefuseAsked();
        if (_host is not null) Modules.Stop(_modules);
        // The last click (a setting, the start with the system), or what a window saves as it closes, may still be on
        // its way to the disk.
        if (!SlowWork.Shared.Finish(TimeSpan.FromSeconds(2))) ErrorLog.Write("Encerramento: gravação", new TimeoutException("a gravação pendente não terminou"));
        try { _connect?.Close(); _window?.Quit(); } catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Encerramento: janelas", ex); }
        try { _tray?.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Encerramento: bandeja", ex); }
        _board?.Dispose();
        DropArrived();
    }
}
