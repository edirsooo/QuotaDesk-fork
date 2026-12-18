using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// The official T3 Code web interface, served by the T3 desktop app the user already has open. One host per window: a state screen (not found, closed, error) with four actions, and
/// the page itself once the server is verified. The page gets its own WebView2 profile (one per environment GUID), no
/// host objects, and stays inside the verified origin: other pages, frames and requests are refused.  its
/// main document may send the few messages of CentralT3Bridge (the folder window and the preferences shared with the app).
///  it works as in T3's own window (CentralT3Policy and CentralT3Tools): links the user clicks open in the
/// system browser, files are saved through "Salvar como", T3's page may use the microphone and the clipboard. A watch
/// closes the page as soon as the verified T3 instance stops owning the port, and every callback only touches the attempt
/// it belongs to. Pairing is typed by the user on T3's own screen: nothing here reads, stores or logs a code, a QR, a
/// cookie or a session.
/// </summary>
internal sealed partial class CentralT3Host : Panel
{
    internal const string DownloadUrl = "https://t3.codes/download";

    private readonly Panel _state = new() { Dock = DockStyle.Fill };
    private readonly Label _title = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _message = new() { AutoSize = false, TextAlign = ContentAlignment.TopCenter };
    private readonly PillButton _open = Pill("Abrir T3 Code"), _retry = Pill("Verificar de novo"), _download = Pill("Baixar T3 Code");
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 3000 };
    private readonly CancellationTokenSource _closing = new();
    private WebView2? _view;
    private CentralT3Discovery.T3Found? _found;
    private Task? _attempt;
    private int _generation;
    private bool _checking;
    private float _s = 1;

    /// <summary>A line about the connection, for a status bar (the proof window shows it).</summary>
    internal event Action<string>? StatusChanged;
    /// <summary>The profile root; a check passes a throwaway one.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal string ProfileRoot { get; init; } = Path.Combine(ClaudeIntegration.DataDirectory, "central-t3");
    internal bool HasPage => _view is not null;
    internal Uri? Origin => _found?.Origin;
    internal bool IsSuspended { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal DateTime LastSeen { get; set; } = DateTime.Now;

    internal bool Rest(bool suspend)
    {
        try
        {
            if (_view?.CoreWebView2 is not { } core) return false;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            if (suspend && !IsSuspended) { _ = SuspendCoreAsync(core); return true; }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        return false;
    }

    private async Task SuspendCoreAsync(CoreWebView2 core)
    {
        try
        {
            var done = await core.TrySuspendAsync();
            if (!Gone && done && ReferenceEquals(_view?.CoreWebView2, core) && (!Visible || FindForm() is { WindowState: FormWindowState.Minimized }))
                IsSuspended = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    internal void Wake()
    {
        IsSuspended = false;
        LastSeen = DateTime.Now;
        try
        {
            if (_view?.CoreWebView2 is not { } core) return;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            if (core.IsSuspended) core.Resume();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    public CentralT3Host()
    {
        BackColor = Theme.Modern ? Theme.ModernBg : Theme.Skin(Color.FromArgb(9, 11, 19));
        _state.BackColor = BackColor;
        _title.ForeColor = Theme.Modern ? Theme.ModernText : Theme.Text;
        _message.ForeColor = Theme.Modern ? Theme.ModernDim : Theme.TextDim;
        _state.Controls.AddRange([_title, _message, _open, _retry, _download]);
        _state.Resize += (_, _) => LayoutState();
        Controls.Add(_state);
        _open.Click += (_, _) => OpenDesktop();
        _retry.Click += (_, _) => _ = ConnectAsync();
        _download.Click += (_, _) => OpenOutsideByClick(DownloadUrl);
        // A page whose process could not be waited on (no access) is looked at every tick, in sight or not, as before.
        _watch.Tick += (_, _) => { if (_urgent || WatchDue(InSight || (_found is not null && !ExitArmed), DateTime.UtcNow - _watched)) _ = WatchAsync(); };
        ShowState("Procurando o T3 Code…", "Conferindo se o app do T3 Code está aberto neste computador.", busy: true);
    }

    // out of sight (another tab in front, the Central in the tray or minimized) the watch looks every 15 s
    // instead of every 3 s. The verified T3 process ending still closes the page at once (WatchExit), and coming back
    // on screen looks right away.
    private DateTime _watched;
    private static readonly TimeSpan WatchUnseen = TimeSpan.FromSeconds(15);
    private bool InSight => Visible && FindForm() is { WindowState: not FormWindowState.Minimized };
    internal static bool WatchDue(bool inSight, TimeSpan sinceLast) => inSight || sinceLast >= WatchUnseen;

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Wake();
        if (!Visible || Gone || !_watch.Enabled || DateTime.UtcNow - _watched < TimeSpan.FromSeconds(3)) return;
        if (_found is not null) _ = WatchAsync();
        // No page: after whoever showed it had the chance to start its own attempt (Activate shows "Procurando…").
        else if (IsHandleCreated) BeginInvoke(() => { if (!Gone && Visible && _found is null) _ = WatchAsync(); });
    }

    private CancellationTokenSource? _exitWatch;
    private volatile CancellationTokenSource? _exitArmedFor;
    /// <summary>The wait on the verified process is in place: its end wakes the watch at once.</summary>
    private bool ExitArmed => _exitArmedFor is { } armed && ReferenceEquals(armed, _exitWatch);
    private bool _urgent, _watchAgain;

    /// <summary>
    /// The verified T3 process ending runs the watch now, without waiting for its next tick. The watch
    /// itself still decides: this only wakes it, and keeps it at every tick until the page is closed.
    /// </summary>
    private void WatchExit(CentralT3Discovery.T3Found found)
    {
        StopExitWatch();
        if (found.Pid <= 0 || found.Pid == Environment.ProcessId || !IsHandleCreated) return;
        var stop = _exitWatch = new CancellationTokenSource();
        var token = stop.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var process = Process.GetProcessById(found.Pid);
                _ = process.SafeHandle;   // no access throws here, before the wait counts as in place
                _exitArmedFor = stop;
                await process.WaitForExitAsync(token).ConfigureAwait(false);
            }
            catch (ArgumentException) { }   // already gone: the watch says so
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return; }   // no access: the timer goes on alone
            if (token.IsCancellationRequested) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (Gone || token.IsCancellationRequested || !ReferenceEquals(_found, found)) return;
                    _urgent = true;
                    _ = WatchAsync(must: true);
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        });
    }

    private void StopExitWatch()
    {
        _urgent = false;
        if (_exitWatch is not { } stop) return;
        _exitWatch = null;
        stop.Cancel();
    }

    internal static PillButton Pill(string text)
    {
        var b = new PillButton { Text = text, AccessibleName = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, Cursor = Cursors.Hand,
            BackColor = Theme.Modern ? Theme.ModernRaised : Theme.Skin(Color.FromArgb(22, 27, 42)), ForeColor = Theme.Modern ? Theme.ModernText : Theme.Text };
        b.FlatAppearance.BorderColor = Theme.Modern ? Theme.ModernEdge : Theme.Skin(Color.FromArgb(60, 68, 90));
        b.FlatAppearance.MouseOverBackColor = Theme.Modern ? Color.FromArgb(48, 52, 58) : Theme.Skin(Color.FromArgb(32, 40, 62));
        return b;
    }

    /// <summary>Only a new scale places things again (the state screen already follows its own size).</summary>
    internal void Fit(float scale) { if (scale == _s) return; _s = scale; LayoutState(); }

    private void LayoutState()
    {
        int P(float v) => (int)Math.Round(v * _s);
        var width = Math.Min(_state.Width - P(40), P(480));
        var x = (_state.Width - width) / 2;
        var buttons = new[] { _open, _retry, _download }.Where(b => b.Visible).ToArray();
        var h = P(38);
        var block = P(34) + P(14) + P(60) + P(20) + buttons.Length * (h + P(8));
        var y = Math.Max(P(20), (_state.Height - block) / 2);
        _title.Font = Theme.Font(Theme.Modern ? "display" : "mono", 20f * _s, FontStyle.Bold);
        _message.Font = Theme.Modern ? new Font("Segoe UI", 13f * _s, GraphicsUnit.Pixel) : Theme.Font("mono", 13f * _s);
        _title.SetBounds(x, y, width, P(34));
        _message.SetBounds(x, y + P(48), width, P(60));
        var by = y + P(48) + P(60) + P(20);
        foreach (var b in buttons)
        {
            b.Font = Theme.Font(Theme.Modern ? "display" : "mono", 13.5f * _s, FontStyle.Bold);
            b.SetBounds(x + P(40), by, width - P(80), h);
            by += h + P(8);
        }
    }

    private void ShowState(string title, string message, bool busy = false, bool canOpen = false, bool canDownload = false)
    {
        _title.Text = title;
        _message.Text = message;
        _open.Visible = canOpen && !busy;
        _retry.Visible = !busy;
        _download.Visible = canDownload && !busy;
        _state.Visible = true;
        _state.BringToFront();
        LayoutState();
        StatusChanged?.Invoke(title);
    }

    private bool Gone => IsDisposed || _closing.IsCancellationRequested;

    /// <summary>Shows the page, or starts finding the server; a healthy page is only shown (its draft stays).</summary>
    internal void Activate()
    {
        if (_view is not null || _attempt is { IsCompleted: false }) return;
        _ = ConnectAsync();
    }

    /// <summary>One attempt at a time: a second click waits for the one running.</summary>
    internal Task ConnectAsync(bool quiet = false)
    {
        if (_attempt is { IsCompleted: false } running) return running;
        return _attempt = ConnectCoreAsync(quiet);
    }

    private async Task ConnectCoreAsync(bool quiet)
    {
        if (Gone) return;
        if (_view is null && !quiet) ShowState("Procurando o T3 Code…", "Conferindo se o app do T3 Code está aberto neste computador.", busy: true);
        CentralT3Discovery.T3Found found;
        // away from the window's thread (its first part reads two files, the process and the TCP table).
        var token = _closing.Token;
        try { found = await Task.Run(() => Find(token)); }
        catch (OperationCanceledException) { return; }
        if (Gone) return;
        if (found.State != CentralT3Discovery.T3State.Ready || found.Origin is null)
        {
            DropView();
            _found = null;
            var installed = File.Exists(CentralT3Discovery.DesktopExe);
            // Every state that is not "ready" has its title and next step in CentralT3Guide (checked on the Mac too).
            var (title, message) = CentralT3Guide.Local(found.Origin is null && found.State == CentralT3Discovery.T3State.Ready ? CentralT3Discovery.T3State.Stale : found.State, found.Detail);
            ShowState(title, message, canOpen: installed, canDownload: !installed);
            if (found.State != CentralT3Discovery.T3State.NotInstalled) KeepLooking(slower: quiet && found.State != CentralT3Discovery.T3State.NotRunning);   // it connects once the app opens or settles
            return;
        }
        // Another origin, environment or instance than the page on screen: the page and its filters are made anew.
        if (_found is not { } old || old.Origin != found.Origin || old.EnvironmentId != found.EnvironmentId || old.Pid != found.Pid || old.PidStart != found.PidStart)
            DropView();
        _found = found;
        StatusChanged?.Invoke($"T3 Code {found.ServerVersion} · ambiente {found.EnvironmentId.ToString()[..8]}… · {found.Origin.Authority} (só neste PC)");
        if (_view is null) await OpenViewAsync(found);
        if (!Gone && _view is not null) { KeepLooking(slower: false); if (ReferenceEquals(_found, found)) WatchExit(found); }
    }

    /// <summary>Every 3 s: the verified instance must keep the port (page open), or the app may have opened (page closed).</summary>
    private async Task WatchAsync(bool must = false)
    {
        if (Gone) return;
        if (_checking) { _watchAgain |= must; return; }
        _checking = true;
        _watched = DateTime.UtcNow;
        try
        {
            if (_found is { } found)
            {
                // the sheet's date is read together with the owner, away from the window's thread.
                var sheet = LookFile;
                var (owned, stamp) = await Task.Run(() => (Owned(found), CentralT3Look.Stamp(sheet)));
                if (Gone || !ReferenceEquals(_found, found)) return;
                if (owned) { await FollowLookAsync(stamp); return; }
                DropView();
                _found = null;
                ShowState("O T3 Code fechou ou mudou", "A página foi fechada por segurança. Assim que o T3 Code estiver aberto de novo, a Central volta sozinha.", canOpen: File.Exists(CentralT3Discovery.DesktopExe));
                _watch.Start();   // keeps looking: a new port or a reopened app is found and verified anew
                return;
            }
            // Waiting for the app: try again quietly.
            if (_attempt is not { IsCompleted: false } && File.Exists(Path.Combine(CentralT3Discovery.Home, "userdata", "server-runtime.json")))
                await ConnectAsync(quiet: true);
        }
        finally
        {
            _checking = false;
            if (_watchAgain) { _watchAgain = false; if (!Gone) _ = WatchAsync(); }
        }
    }

    private async Task OpenViewAsync(CentralT3Discovery.T3Found found)
    {
        var generation = ++_generation;
        var origin = found.Origin!;
        var profile = Path.Combine(ProfileRoot, found.EnvironmentId.ToString("D"));
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor, Visible = false };
        view.GotFocus += (_, _) => AppMenu.DismissActiveForWebViewFocus();
        Controls.Add(view);
        _view = view;
        bool Alive() => !Gone && generation == _generation;
        try
        {
            // The Mac's Tailscale name may be read from "tailscale status" (slow): off the UI thread.
            var macUrl = await Task.Run(() => MacConfig.T3Url);
            var browserArgs = CentralT3Policy.BrowserArgumentsFor(macUrl);
            if (!Alive()) return;
            var env = await CoreWebView2Environment.CreateAsync(null, profile, new CoreWebView2EnvironmentOptions(browserArgs));
            if (!Alive()) return;
            await view.EnsureCoreWebView2Async(env);
            if (!Alive() || view.CoreWebView2 is not { } core) return;
            // Only a page or browser process that is gone closes the page (a GPU hiccup does not lose the draft).
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
                var kind = e.ProcessFailedKind;
                BeginInvoke(() => Fell(kind, generation));
            };
            await ForgetDenialsAsync(core, origin);
            if (!Alive()) return;
            await CentralForm.PreferSchemeAsync(core, Scheme?.Invoke());   // The Central's colours, while T3's theme is "System"
            core.NavigationStarting += (_, _) => _ = CentralForm.PreferSchemeAsync(core, Scheme?.Invoke());   // again on each load: asked of the browser, not kept by T3
            if (!Alive()) return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Policy.NoBlankWindow);
            if (!Alive()) return;
            await DressAsync(core, origin, Alive);
            if (Alive()) await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Look.WorkspaceScript(origin));
            if (!Alive()) return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Sync.Script(origin));
            if (!Alive()) return;
            await CentralT3FileLinks.InstallAsync(core, origin, CentralT3Policy.EnvironmentHostOf(macUrl),
                () => Alive() && view.Visible, OpenLocalFile, OpenAssetTab,
                text => BeginInvoke(() => { if (Alive() && view.Visible) Tell(FindForm(), text, false); }));
            if (!Alive()) return;
            // The owner is checked again after the slow start: no await may come between this and the first navigation.
            if (!await Task.Run(() => Owned(found)) || !Alive())
            {
                if (Alive()) { DropView(); _found = null; ShowState("O T3 Code mudou durante a conexão", "A Central tenta de novo sozinha."); KeepLooking(); }
                return;
            }
            // All filters go in before the first navigation (CentralT3Tools, CentralT3Policy).
            Protect(core, origin, Alive);
            Listen(core, origin, generation);
            AddMenu(core, origin, Alive);
            core.NavigationStarting += (_, e) =>
            {
                if (CentralT3Policy.MayNavigate(origin, e.Uri, Asked(e.Uri))) return;
                e.Cancel = true;
                if (!e.IsRedirected) OpenPopup(core, origin, Alive, e.Uri, e.IsUserInitiated, core.Source);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;   // never a second browser window: the app stays, files get their own window, links leave
                OpenPopup(core, origin, Alive, e.Uri, e.IsUserInitiated, e.OriginalSourceFrameInfo?.Source);
            };
            var shown = false;
            core.SourceChanged += (_, _) =>
            {
                if (Alive()) ExecutorChanged?.Invoke(T3Executor.Read(core.Source, origin));
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!Alive()) return;
                if (!e.IsSuccess && !shown && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    // The first page did not load: the state screen with its buttons stays, and a new click starts over.
                    DropView();
                    _found = null;
                    var again = MayComeBack(_comebacks, DateTime.UtcNow);
                    ShowState("O T3 Code não carregou", "O servidor respondeu, mas a página não abriu. " + (again ? "A Central tenta de novo sozinha." : "Clique em Verificar de novo."));
                    if (again) KeepLooking();
                    return;
                }
                if (!e.IsSuccess) return;
                shown = true; view.Tag = true;
                view.Visible = true;
                view.BringToFront();
                _state.Visible = false;
            };
            _ready = generation;   // filters in place: only now may the pairing screen be asked for
            _going = new Uri(origin.ToString()).AbsoluteUri;
            core.Navigate(_going);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotImplementedException or WebView2RuntimeNotFoundException)
        {
            if (generation != _generation) return;
            DropView();
            _found = null;
            if (Gone) return;
            var noRuntime = ex is WebView2RuntimeNotFoundException;
            ShowState("O navegador embutido não abriu", noRuntime ? "Instale o \"Microsoft Edge WebView2 Runtime\" e tente de novo." : "A Central tenta de novo sozinha.");
            if (!noRuntime) KeepLooking();
        }
    }

    private string? _lookId, _look;
    private DateTime _lookStamp;

    /// <summary>The sidebar's look (CentralT3Look): set before the first page, and again in place when the sheet changes.</summary>
    private async Task DressAsync(CoreWebView2 core, Uri origin, Func<bool> alive, bool now = false)
    {
        var stamp = CentralT3Look.Stamp(LookFile);
        if (CentralT3Look.Load(LookFile) is not { } css) return;   // being written: the next watch reads it
        if (now && css == _look) { _lookStamp = stamp; return; }
        var script = CentralT3Look.Script(origin, css);
        var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        if (!alive()) return;
        var old = _lookId;
        (_lookId, _look) = (id, null);
        if (now && old is not null) core.RemoveScriptToExecuteOnDocumentCreated(old);
        if (now) await core.ExecuteScriptAsync(script);
        // Only now is it on: a failure leaves the older stamp, and the next watch (3 s) tries again.
        if (alive()) (_look, _lookStamp) = (css, stamp);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal string LookFile { get; init; } = CentralT3Look.UserFile;

    private async Task FollowLookAsync(DateTime stamp)
    {
        if (_ready != _generation || _view?.CoreWebView2 is not { } core || _found?.Origin is not { } origin) return;
        if (stamp == _lookStamp) return;
        var generation = _generation;
        try { await DressAsync(core, origin, () => !Gone && generation == _generation, now: true); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private int _ready = -1;

    /// <summary>The proof window's "Tela de pareamento": T3's own /pair screen, without any fragment.</summary>
    internal void OpenPairing()
    {
        if (_ready != _generation) return;
        if (_found?.Origin is { } o && _view?.CoreWebView2 is { } core) Go(core, new Uri(o, "/pair").ToString());
    }

    internal void FocusPage() { if (_view is { Visible: true } v) v.Focus(); }

    /// <summary>What the page is told the system prefers ("dark", "light", null = T3 decides); the Central gives it.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string?>? Scheme { get; set; }

    internal void PreferScheme(string? scheme)
    {
        try { if (_view is { IsDisposed: false } v) _ = CentralForm.PreferSchemeAsync(v.CoreWebView2, scheme); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    private void OpenDesktop()
    {
        if (!StartDesktop()) return;
        ShowState("Abrindo o T3 Code…", "A Central se conecta assim que o app estiver pronto.", busy: true);
        KeepLooking(slower: false);
        _retry.Visible = true;
        LayoutState();
    }

    /// <summary>The fixed download page or a link of the page, only on the user's click.</summary>
    private static void OpenOutsideByClick(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void DropView()
    {
        _generation++;
        _watch.Stop();
        StopExitWatch();
        StopSync();
        _going = null;
        _hungSince = _hungLast = default;
        foreach (var window in _fetching.ToArray()) window.Dispose();
        _fetching.Clear();
        _viewer?.Dispose();
        _viewer = null;
        if (_view is not { } view) return;
        _view = null;
        if (!Gone) ExecutorChanged?.Invoke(null);
        Controls.Remove(view);
        try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing.Cancel();
            DropView();
            _watch.Dispose();
            _closing.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---------------------------------------------------------------- the tab's icon

    private static readonly Lazy<Image?> AppIcon = new(() =>
    {
        try
        {
            if (!File.Exists(CentralT3Discovery.DesktopExe)) return null;
            using var icon = Icon.ExtractAssociatedIcon(CentralT3Discovery.DesktopExe);
            return icon?.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException) { return null; }
    });

    internal WebView2? ViewForTests => _view;

    /// <summary>T3's own app icon when installed; else a quiet "T3" tile.</summary>
    internal static void PaintIcon(Graphics g, RectangleF box) => PaintIcon(g, box, null, null);

    /// <summary>Draws T3's icon rounded to match the top bar, optionally dimmed/monochrome when hidden.</summary>
    internal static void PaintIcon(Graphics g, RectangleF box, float? gray, float? cornerRadius = null)
    {
        var r = cornerRadius ?? Math.Min(5f, box.Width * 0.28f);
        if (AppIcon.Value is { } icon)
        {
            CreativeLogos.DrawRounded(g, icon, box, r, gray);
            return;
        }
        using var tile = Theme.Rounded(box, r);
        var bg = gray is { } level ? Color.FromArgb((int)Math.Clamp(34 * level, 12, 60), (int)Math.Clamp(36 * level, 12, 60), (int)Math.Clamp(40 * level, 14, 65)) : Color.FromArgb(18, 18, 20);
        using (var fill = new SolidBrush(bg)) g.FillPath(fill, tile);
        var fg = gray is { } fgLevel ? Color.FromArgb((int)Math.Clamp(235 * fgLevel, 110, 240), Color.White) : Color.White;
        using var ink = new SolidBrush(fg);
        using var font = new Font("Segoe UI", box.Height * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("T3", font, ink, box, format);
    }
}

/// <summary>The Central's side of the T3 tab.</summary>
internal sealed partial class CentralForm
{
    private CentralT3Host? _t3Host;
    internal CentralT3Host? T3HostForTests => _t3Host;

    /// <summary>Where the T3 page keeps its sign-in; a check sets a throwaway folder.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? T3ProfileRoot { get; set; }

    private void ShowT3()
    {
        LandFloat();
        if (_t3Host is null)
        {
            _t3Host = T3ProfileRoot is { } root
                ? new CentralT3Host { Dock = DockStyle.Fill, Visible = false, ProfileRoot = root, OpenLocalFile = OpenLocalT3File, OpenAssetTab = OpenT3Asset }
                : new CentralT3Host { Dock = DockStyle.Fill, Visible = false, SyncFolder = Path.GetDirectoryName(CentralT3Look.UserFile), OpenLocalFile = OpenLocalT3File, OpenAssetTab = OpenT3Asset };
            _t3Host.ExecutorChanged += id => { _localRoute = id; _strip.Invalidate(); };
            _t3Host.Scheme = () => T3Scheme;
            _ = IdentifyEnvironmentsAsync();
            _host.Controls.Add(_t3Host);
            FormClosed += (_, _) => _t3Host?.Dispose();
        }
        if (_failure is not null) _host.Controls.Remove(_failure);
        _t3Host.Fit(_s);
        _t3Host.Wake();
        // T3 comes in front first, then what was there leaves: no empty frame and no jump of the old page.
        _t3Host.Visible = true;
        _t3Host.BringToFront();
        _t3Host.Activate();
        if (!_strip.AddressFocused) _t3Host.FocusPage();   // before the others go, or the keyboard would land on some button
        if (_orcaHost is not null) _orcaHost.Visible = false;
        foreach (var other in _tabs) if (other.View is { } v) v.Visible = false;
        _habblaud?.Put(false);
    }
}
